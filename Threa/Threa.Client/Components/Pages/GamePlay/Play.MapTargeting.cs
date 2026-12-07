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

    private async Task OnMapTokenClickedAsync(SceneTokenInfo token)
    {
        mapTargetError = null;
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

        var attacks = new List<MapAttackOption>
        {
            new($"Melee ({options.DefaultMeleeWeapon.Name})", options.WithMap(options.BuildMelee(), facts, targetName))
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
