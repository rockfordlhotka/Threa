using Csla;
using GameMechanics.Combat;
using GameMechanics.Items;
using GameMechanics.Map;
using GameMechanics.Messaging;
using Microsoft.AspNetCore.Components;

namespace Threa.Client.Components.Pages.GamePlay;

/// <summary>
/// Picking a target on the battle map (design/BATTLE_MAP.md "Client": clicking a token offers the
/// existing actions): a token clicked on the Map tab shows what the map says about it and offers a
/// melee and a ranged attack, built and checked as the Actions tab builds them
/// (<see cref="AttackOptions"/>, <see cref="AttackOptions.WithMap"/>), and started through the same
/// <see cref="InitiateTargeting"/>. The map's refusals (no line of sight, out of range, out of
/// reach) are shown and the attack isn't offered; only the GM can allow it, from the GM table.
/// </summary>
public partial class Play
{
    [Microsoft.AspNetCore.Components.Inject] private MapQueries MapTargetQueries { get; set; } = default!;
    [Microsoft.AspNetCore.Components.Inject] private IDataPortal<CharacterInventory> MapInventoryPortal { get; set; } = default!;
    [Microsoft.AspNetCore.Components.Inject] private IDataPortal<ItemTemplateCatalog> MapCatalogPortal { get; set; } = default!;

    private sealed record MapAttackOption(string Label, TargetingAttackerData Attack);

    private sealed record MapTargetChoice(int CharacterId, string Name, MapTargetFacts Facts, List<MapAttackOption> Attacks);

    private MapTargetChoice? mapTarget;
    private string? mapTargetError;
    private bool mapTargetBusy;
    // Stage 16: what firing blind at a spot came to (a refusal, or a shot that hit nothing)
    private string? mapBlindMessage;
    [Microsoft.AspNetCore.Components.Inject] private BlindAttacks BlindAttackService { get; set; } = default!;

    /// <summary>
    /// Firing blind (stage 16, design/BATTLE_MAP.md "Light in the rules"): the player picked a spot on the Map tab (the
    /// area circle's "Fire blind here"). With a ranged weapon it's a shot (+4 TV), else a melee strike at a spot in reach
    /// (+2 TV): whoever's token holds the spot is attacked, through the same targeting as any attack (the title says
    /// "Firing blind"); with nobody there the attack is still made, paid and missed, and the GM is told.
    /// </summary>
    private async Task OnMapFireBlindAsync(MapPoint spot)
    {
        mapBlindMessage = null;
        if (character == null || table == null || mapTargetBusy || !Threa.Client.Components.Shared.Combat.CombatView.CanAct(character))
            return;
        mapTargetBusy = true;
        try
        {
            var inventory = await MapInventoryPortal.FetchAsync(character.Id);
            var catalog = await MapCatalogPortal.FetchAsync();
            var options = AttackOptions.ForCharacter(character, inventory.Equipped.ToList(), catalog.Templates);
            var actionType = options.RangedWeapons.Count > 0 ? TargetingActionType.RangedAttack : TargetingActionType.MeleeAttack;
            var blind = await MapTargetQueries.PlanBlindAttackAsync(table.Id, character.Id, spot);
            // Stage 17: a strike with the melee weapon that reaches the spot
            var build = actionType == TargetingActionType.RangedAttack ? options.Build(actionType) : options.BuildMelee(options.MeleeWeaponFor(blind.Facts));
            var attack = options.AimBlind(build, blind, spot);
            if (attack.IsRefusedByMap)
            {
                mapBlindMessage = attack.MapRefusal;
                return;
            }
            // Who is there is found server-side (never told to the player first); a miss pays on the stored
            // character, so it runs through the owner, which reloads
            var (tableId, characterId, name) = (table.Id, character.Id, character.Name);
            BlindAttackOutcome? outcome = null;
            await ((Threa.Services.ICharacterOwner)this).ChangeAndReloadAsync(async () =>
                outcome = await BlindAttackService.FireAsync(tableId, characterId, name, attack, spot));
            if (outcome?.Interaction is { } interaction)
            {
                HandleTargetingStarted((interaction, outcome.QueuePosition,
                    actionType == TargetingActionType.MeleeAttack ? attack.AvailableWeapons : null));
                return;
            }
            mapBlindMessage = outcome?.Refusal ?? outcome?.Message;
        }
        catch (Exception ex)
        {
            mapBlindMessage = $"The attack couldn't be made: {Threa.Services.UserErrors.Describe(ex)}";
        }
        finally
        {
            mapTargetBusy = false;
        }
    }

    // Stage 22: characters whose hidden tokens this character's side found by searching: targets like any other
    private IReadOnlySet<int> foundTargetIds = new HashSet<int>();

    private async Task LoadFoundTargetsAsync()
    {
        if (table == null || character == null)
            return;
        try
        {
            foundTargetIds = await MapTargetQueries.FoundCharacterIdsAsync(table.Id, character.Id);
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Reading what {CharacterId} found on the map failed", character.Id);
        }
    }

    private async Task OnMapTokenClickedAsync(SceneTokenInfo token)
    {
        mapTargetError = null;
        // A hidden token the map shows as found (stage 22) is a target too
        if (token.Found && token.CharacterId is { } foundId && !foundTargetIds.Contains(foundId))
            await LoadFoundTargetsAsync();
        // Only another character this player may attack (the Actions tab's targets: not hidden NPCs)
        var target = token.CharacterId is { } id ? GetAvailableTargets().FirstOrDefault(t => t.CharacterId == id) : null;
        if (target == null)
        {
            mapTarget = null;
            return;
        }
        try
        {
            mapTarget = await BuildMapTargetAsync(target.CharacterId, target.CharacterName);
        }
        catch (Exception ex)
        {
            mapTarget = null;
            errorMessage = $"Couldn't read the map: {Threa.Services.UserErrors.Describe(ex)}";
        }
    }

    // The attacks on the target with the map's facts, from the character and its equipment as stored now
    private async Task<MapTargetChoice?> BuildMapTargetAsync(int targetId, string targetName)
    {
        if (character == null || table == null)
            return null;
        var inventory = await MapInventoryPortal.FetchAsync(character.Id);
        var catalog = await MapCatalogPortal.FetchAsync();
        var options = AttackOptions.ForCharacter(character, inventory.Equipped.ToList(), catalog.Templates);
        var facts = await MapTargetQueries.GetFactsAsync(table.Id, character.Id, targetId);

        // Stage 17: the melee weapon that reaches the target (the default one if it does)
        var melee = options.MeleeWeaponFor(facts);
        var attacks = new List<MapAttackOption>
        {
            new($"Melee ({melee.Name})", options.WithMap(options.BuildMelee(melee), facts, targetName))
        };
        if (options.RangedWeapons.Count > 0)
        {
            var ranged = options.WithMap(options.Build(TargetingActionType.RangedAttack), facts, targetName);
            var range = ranged.MapRangeCategory is { } category && category != RangeCategory.OutOfRange ? $", {category}" : "";
            attacks.Add(new($"Ranged ({ranged.WeaponName}{range})", ranged));
        }
        return new MapTargetChoice(targetId, targetName, facts, attacks);
    }

    private async Task AttackMapTargetAsync(TargetingActionType actionType)
    {
        if (mapTarget == null || mapTargetBusy || !Threa.Client.Components.Shared.Combat.CombatView.CanAct(character))
            return;
        mapTargetBusy = true;
        try
        {
            // Built again: the character, its equipment and the tokens may have changed since the click
            var fresh = await BuildMapTargetAsync(mapTarget.CharacterId, mapTarget.Name);
            var attack = fresh?.Attacks.FirstOrDefault(a => a.Attack.ActionType == actionType)?.Attack;
            if (fresh == null || attack == null)
                return;
            mapTarget = fresh;
            if (attack.IsRefusedByMap)
            {
                mapTargetError = attack.MapRefusal;
                return;
            }
            targetingAttackerWeapons = actionType == TargetingActionType.MeleeAttack ? attack.AvailableWeapons : null;
            await InitiateTargeting(actionType, fresh.CharacterId, fresh.Name, attack);
            // Started: the card goes (a failure keeps it, with the error)
            mapTarget = null;
        }
        catch (Exception ex)
        {
            mapTargetError = $"The attack couldn't be started: {Threa.Services.UserErrors.Describe(ex)}";
        }
        finally
        {
            mapTargetBusy = false;
        }
    }
}
