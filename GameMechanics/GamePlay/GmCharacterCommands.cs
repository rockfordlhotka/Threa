using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Effects;
using GameMechanics.Effects.Behaviors;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.GamePlay;

// The game master's small changes to a character at their table (from the GM's character modal
// and the GM table), each a command that loads, changes and saves the stored character in one
// unit of work, so no other save lands in between and nothing is saved from an old copy. The
// table's game master (or an administrator) only. The caller reloads its copy afterwards (the
// modal runs them through its ICharacterOwner.ChangeAndReloadAsync) and publishes the update.

/// <summary>A character's health pool.</summary>
public enum HealthPool
{
    Fatigue,
    Vitality
}

/// <summary>Shared by the GM commands: one unit of work on a character at the table.</summary>
public static class GmCharacterChange
{
    /// <summary>The message when the character isn't (or is no longer) at the table.</summary>
    public const string NotAtTable = "This character is no longer at the table.";

    /// <summary>
    /// Loads character <paramref name="characterId"/> (which must be at table
    /// <paramref name="tableId"/>), runs <paramref name="change"/> on it and saves it if anything
    /// changed, all in one unit of work. With <paramref name="syncClock"/> (a change timed from
    /// now: an effect, a wound's healing) the character's clock is first brought up to the table's.
    /// </summary>
    internal static Task RunAsync(Guid tableId, int characterId, Func<CharacterEdit, Task> change,
        IDataPortal<CharacterEdit> characterPortal, ITableDal tableDal, IUnitOfWork unitOfWork, bool syncClock = false) =>
        unitOfWork.RunAsync(async () =>
        {
            if (!(await tableDal.GetTableCharactersAsync(tableId)).Exists(tc => tc.CharacterId == characterId))
                throw new InvalidOperationException(NotAtTable);
            var character = await characterPortal.FetchAsync(characterId);
            if (syncClock)
            {
                // A character's clock can lag the table's (it's synced as time passes): an effect
                // timed from the old clock would expire early
                var now = CharacterChronicle.TableTime(await tableDal.GetTableAsync(tableId));
                if (character.CurrentGameTimeSeconds < now)
                    character.CurrentGameTimeSeconds = now;
            }
            await change(character);
            if (character.IsDirty)
                character = await character.SaveAsync();
        });
}

/// <summary>
/// The game master deals damage to, or heals, a character's FAT or VIT: the amount goes into
/// the pool's pending damage or healing, applied at the end of the round.
/// </summary>
[Serializable]
public class PoolAdjuster : CommandBase<PoolAdjuster>
{
    /// <summary>The message for an amount below 1.</summary>
    public const string AmountTooSmall = "The amount must be at least 1.";

    /// <summary>Who may do what with this object: see GameMechanics.Security.AccessChecks.</summary>
    [Csla.ObjectAuthorizationRules]
    public static void AddObjectAuthorizationRules(Csla.Rules.IAddObjectAuthorizationRulesContext context)
    {
        Csla.Rules.BusinessRules.AddRule(typeof(PoolAdjuster), new GameMechanics.Security.TableAccessRule(Csla.Rules.AuthorizationActions.EditObject, GameMechanics.Security.TableAccess.GameMaster, criteriaIndex: 0));
    }

    /// <summary>
    /// Adds <paramref name="amount"/> (1 or more) to <paramref name="pool"/>'s pending damage
    /// (<paramref name="damage"/>) or pending healing.
    /// </summary>
    [Execute]
    private Task ExecuteAsync(Guid tableId, int characterId, HealthPool pool, bool damage, int amount,
        [Inject] IDataPortal<CharacterEdit> characterPortal, [Inject] ITableDal tableDal, [Inject] IUnitOfWork unitOfWork)
    {
        if (amount < 1)
            throw new InvalidOperationException(AmountTooSmall);
        return GmCharacterChange.RunAsync(tableId, characterId, character =>
        {
            if (pool == HealthPool.Fatigue)
            {
                if (damage) character.Fatigue.PendingDamage += amount;
                else character.Fatigue.PendingHealing += amount;
            }
            else
            {
                if (damage) character.Vitality.PendingDamage += amount;
                else character.Vitality.PendingHealing += amount;
            }
            return Task.CompletedTask;
        }, characterPortal, tableDal, unitOfWork);
    }
}

/// <summary>
/// The game master removes an effect (a wound, a buff, any effect) from a character. Removing one
/// that's already gone does nothing (<see cref="Removed"/> is false).
/// </summary>
[Serializable]
public class EffectRemover : CommandBase<EffectRemover>
{
    /// <summary>Who may do what with this object: see GameMechanics.Security.AccessChecks.</summary>
    [Csla.ObjectAuthorizationRules]
    public static void AddObjectAuthorizationRules(Csla.Rules.IAddObjectAuthorizationRulesContext context)
    {
        Csla.Rules.BusinessRules.AddRule(typeof(EffectRemover), new GameMechanics.Security.TableAccessRule(Csla.Rules.AuthorizationActions.EditObject, GameMechanics.Security.TableAccess.GameMaster, criteriaIndex: 0));
    }

    public static readonly PropertyInfo<bool> RemovedProperty = RegisterProperty<bool>(nameof(Removed));
    /// <summary>Whether the effect was there and was removed.</summary>
    public bool Removed
    {
        get => ReadProperty(RemovedProperty);
        private set => LoadProperty(RemovedProperty, value);
    }

    public static readonly PropertyInfo<IReadOnlyList<int>> LinkedEffectsRemovedFromProperty = RegisterProperty<IReadOnlyList<int>>(nameof(LinkedEffectsRemovedFrom));
    /// <summary>
    /// The other characters at the table that changed: the removed effect was a sustained
    /// concentration, and its linked effects were removed from them (the caller publishes their
    /// updates too).
    /// </summary>
    public IReadOnlyList<int> LinkedEffectsRemovedFrom
    {
        get => ReadProperty(LinkedEffectsRemovedFromProperty) ?? [];
        private set => LoadProperty(LinkedEffectsRemovedFromProperty, value);
    }

    /// <summary>
    /// Removes effect <paramref name="effectId"/> from character <paramref name="characterId"/>. A
    /// sustained concentration's linked effects come off the other characters at the table too
    /// (<see cref="LinkedEffectCleanup"/>). A post-use concentration removed this way gives its
    /// interruption penalty, as any early end does.
    /// </summary>
    [Execute]
    private Task ExecuteAsync(Guid tableId, int characterId, Guid effectId,
        [Inject] IDataPortal<CharacterEdit> characterPortal, [Inject] ITableDal tableDal, [Inject] IUnitOfWork unitOfWork) =>
        ExecuteAsync(tableId, characterId, effectId, true, characterPortal, tableDal, unitOfWork);

    /// <summary>
    /// As above; without <paramref name="interruptionPenalty"/> the GM waives a post-use
    /// concentration's interruption penalty (the removal is a correction, not an interruption).
    /// </summary>
    [Execute]
    private Task ExecuteAsync(Guid tableId, int characterId, Guid effectId, bool interruptionPenalty,
        [Inject] IDataPortal<CharacterEdit> characterPortal, [Inject] ITableDal tableDal, [Inject] IUnitOfWork unitOfWork) =>
        GmCharacterChange.RunAsync(tableId, characterId, async character =>
        {
            // An interrupted post-use concentration's penalty is timed from now: bring a lagging
            // clock up to the table's first (only then: the clock is synced for timed changes only)
            if (interruptionPenalty && character.Effects.FirstOrDefault(e => e.Id == effectId) is { EffectType: EffectType.Concentration })
            {
                var now = CharacterChronicle.TableTime(await tableDal.GetTableAsync(tableId));
                if (character.CurrentGameTimeSeconds < now)
                    character.CurrentGameTimeSeconds = now;
            }

            // Through the effect's behavior, so removing it does what ending it does (e.g. an
            // interrupted concentration)
            Removed = character.Effects.RemoveEffect(effectId, interruptionPenalty);

            // A sustained concentration ended: its linked effects come off its targets at the
            // table now, in the same unit of work (the character itself is saved by RunAsync)
            if (LinkedEffectCleanup.HasPending(character))
                LinkedEffectsRemovedFrom = await RemoveLinkedEffectsAsync(tableId, character, characterPortal, tableDal);
        }, characterPortal, tableDal, unitOfWork);

    // Loads the other characters at the table, removes the caster's linked effects and saves the
    // ones that changed; returns their ids
    private static async Task<IReadOnlyList<int>> RemoveLinkedEffectsAsync(Guid tableId, CharacterEdit caster,
        IDataPortal<CharacterEdit> characterPortal, ITableDal tableDal)
    {
        var others = new List<CharacterEdit>();
        foreach (var tc in await tableDal.GetTableCharactersAsync(tableId))
        {
            if (tc.CharacterId != caster.Id)
                others.Add(await characterPortal.FetchAsync(tc.CharacterId));
        }
        LinkedEffectCleanup.Apply(caster, others);

        var changed = new List<int>();
        foreach (var other in others.Where(o => o.IsDirty))
        {
            var saved = await other.SaveAsync();
            changed.Add(saved.Id);
        }
        return changed;
    }
}

/// <summary>
/// The game master gives a character a wound, or changes one: its location, severity,
/// description, AS penalty, damage per tick and healing time (from now, the table's time).
/// </summary>
[Serializable]
public class WoundSetter : CommandBase<WoundSetter>
{
    /// <summary>The message when the wound being changed has been removed meanwhile.</summary>
    public const string WoundGone = "That wound has been removed meanwhile.";

    /// <summary>Who may do what with this object: see GameMechanics.Security.AccessChecks.</summary>
    [Csla.ObjectAuthorizationRules]
    public static void AddObjectAuthorizationRules(Csla.Rules.IAddObjectAuthorizationRulesContext context)
    {
        Csla.Rules.BusinessRules.AddRule(typeof(WoundSetter), new GameMechanics.Security.TableAccessRule(Csla.Rules.AuthorizationActions.EditObject, GameMechanics.Security.TableAccess.GameMaster, criteriaIndex: 0));
    }

    /// <summary>
    /// Adds a wound (<paramref name="woundId"/> null) or changes wound <paramref name="woundId"/>.
    /// <paramref name="healingSeconds"/>: how long until it's healed, from now. For a new wound,
    /// 0 means it heals only when the GM says so (the wound form's "0 = manual healing only"), and
    /// null means its severity's usual healing time. A changed wound's healing changes only with
    /// <paramref name="changeHealing"/> (the GM changed it): restarted from now, or with null or 0
    /// it heals only when the GM says so.
    /// </summary>
    [Execute]
    private Task ExecuteAsync(Guid tableId, int characterId, Guid? woundId, string location, string severity,
        string? description, int asPenalty, int fatDamagePerTick, int vitDamagePerTick, long? healingSeconds, bool changeHealing,
        [Inject] IDataPortal<CharacterEdit> characterPortal, [Inject] IChildDataPortal<EffectRecord> effectPortal,
        [Inject] ITableDal tableDal, [Inject] IUnitOfWork unitOfWork) =>
        GmCharacterChange.RunAsync(tableId, characterId, character =>
        {
            if (woundId is Guid id)
            {
                var wound = character.Effects.FirstOrDefault(e => e.Id == id && e.EffectType == EffectType.Wound)
                    ?? throw new InvalidOperationException(WoundGone);
                var state = WoundState.Deserialize(wound.BehaviorState);
                // As a new wound stores them, so the edit is the one that counts when it ticks
                WoundBehavior.SetCustomWound(state, severity, description, asPenalty, fatDamagePerTick, vitDamagePerTick);
                if (changeHealing)
                {
                    // The wound's own expiry is what counts (the old state field only for wounds
                    // without one), so set that
                    var now = character.CurrentGameTimeSeconds;
                    wound.CreatedAtEpochSeconds = now;
                    wound.ExpiresAtEpochSeconds = healingSeconds is long heal && heal > 0 ? now + heal : null;
                    state.ExpiryTimeSeconds = null;
                }
                wound.BehaviorState = state.Serialize();
                wound.Location = location;
                wound.Name = $"Wound: {location}";
                wound.Description = description;
            }
            else
            {
                WoundBehavior.CreateCustomWound(character, effectPortal, location, severity, description,
                    asPenalty, fatDamagePerTick, vitDamagePerTick, healingSeconds);
            }
            return Task.CompletedTask;
        }, characterPortal, tableDal, unitOfWork, syncClock: true);
}

/// <summary>
/// The game master puts an effect on a character, or changes one: its name, description, state
/// (modifiers, damage or healing per tick) and duration (from now, the table's time).
/// </summary>
[Serializable]
public class EffectSetter : CommandBase<EffectSetter>
{
    /// <summary>The message when the effect being changed has been removed meanwhile.</summary>
    public const string EffectGone = "That effect has been removed meanwhile.";

    /// <summary>Who may do what with this object: see GameMechanics.Security.AccessChecks.</summary>
    [Csla.ObjectAuthorizationRules]
    public static void AddObjectAuthorizationRules(Csla.Rules.IAddObjectAuthorizationRulesContext context)
    {
        Csla.Rules.BusinessRules.AddRule(typeof(EffectSetter), new GameMechanics.Security.TableAccessRule(Csla.Rules.AuthorizationActions.EditObject, GameMechanics.Security.TableAccess.GameMaster, criteriaIndex: 0));
    }

    /// <summary>
    /// Adds an effect of <paramref name="effectType"/> (<paramref name="effectId"/> null; its source
    /// is "GM") or changes effect <paramref name="effectId"/> (its type stays). A
    /// <paramref name="durationSeconds"/> of null: it lasts until removed. A changed effect's
    /// timing changes only with <paramref name="changeDuration"/> (the GM changed the duration):
    /// it then runs from now.
    /// </summary>
    [Execute]
    private Task ExecuteAsync(Guid tableId, int characterId, Guid? effectId, EffectType effectType, string name,
        string? description, string behaviorState, long? durationSeconds, bool changeDuration,
        [Inject] IDataPortal<CharacterEdit> characterPortal, [Inject] IChildDataPortal<EffectRecord> effectPortal,
        [Inject] ITableDal tableDal, [Inject] IUnitOfWork unitOfWork) =>
        SetAsync(tableId, characterId, effectId, effectType, name, description, behaviorState, durationSeconds,
            changeDuration, changeNextEffect: false, nextEffectJson: null, characterPortal, effectPortal, tableDal, unitOfWork);

    /// <summary>
    /// As the other overload, and the effect's next effect becomes <paramref name="nextEffectJson"/>
    /// (a <see cref="NextEffect"/> as JSON; null: nothing follows): the effect that starts when this
    /// one ends by running its course.
    /// </summary>
    [Execute]
    private Task ExecuteAsync(Guid tableId, int characterId, Guid? effectId, EffectType effectType, string name,
        string? description, string behaviorState, long? durationSeconds, bool changeDuration, string? nextEffectJson,
        [Inject] IDataPortal<CharacterEdit> characterPortal, [Inject] IChildDataPortal<EffectRecord> effectPortal,
        [Inject] ITableDal tableDal, [Inject] IUnitOfWork unitOfWork) =>
        SetAsync(tableId, characterId, effectId, effectType, name, description, behaviorState, durationSeconds,
            changeDuration, changeNextEffect: true, nextEffectJson, characterPortal, effectPortal, tableDal, unitOfWork);

    /// <summary>
    /// As the other overloads, and a new effect (<paramref name="effectId"/> null) plays
    /// <paramref name="mapEffect"/> in <paramref name="mapEffectColor"/> at the character's token on the
    /// table's active scene once it's saved (design/BATTLE_MAP.md "Built (stage 25)": the GM's effect
    /// form with a template's map effect; a name that plays at a point, else nothing plays). The map
    /// effect never fails the change.
    /// </summary>
    [Execute]
    private Task ExecuteAsync(Guid tableId, int characterId, Guid? effectId, EffectType effectType, string name,
        string? description, string behaviorState, long? durationSeconds, bool changeDuration, string? nextEffectJson,
        string? mapEffect, string? mapEffectColor,
        [Inject] IDataPortal<CharacterEdit> characterPortal, [Inject] IChildDataPortal<EffectRecord> effectPortal,
        [Inject] ITableDal tableDal, [Inject] IUnitOfWork unitOfWork, [Inject(AllowNull = true)] Map.MapEffectPublisher? mapEffects) =>
        SetAsync(tableId, characterId, effectId, effectType, name, description, behaviorState, durationSeconds,
            changeDuration, changeNextEffect: true, nextEffectJson, characterPortal, effectPortal, tableDal, unitOfWork,
            effectId == null ? mapEffects : null, mapEffect, mapEffectColor);

    /// <summary>
    /// Puts a new effect made from <paramref name="template"/> (its type, name, description, state,
    /// duration and next effect) on character <paramref name="characterId"/> at the table: what the
    /// GM's effect form does with a template. For a battle map trigger the GM set up
    /// (design/BATTLE_MAP.md "Built (stage 9)", <c>SceneTriggers</c>): the trigger's prompt is the GM's
    /// to apply, an automatic trigger the GM made automatic, so the caller has checked who may. The
    /// template's map effect (stage 25) plays at the character's token once it's saved, given
    /// <paramref name="mapEffects"/>; it never fails the change.
    /// </summary>
    /// <param name="powerTags">The power the template is put on by (a power's place's trigger: design/POWERS.md
    /// "Built (stage 11)"), or null: a new effect made from the template records no tags in its state, and is
    /// never suppressed or dispelled by tag.</param>
    /// <param name="powerSources">The outside sources the power's cost drew on (source ids), or null: none.</param>
    internal static Task ApplyTemplateAsync(Guid tableId, int characterId, EffectTemplateDto template,
        IDataPortal<CharacterEdit> characterPortal, IChildDataPortal<EffectRecord> effectPortal,
        ITableDal tableDal, IUnitOfWork unitOfWork, Map.MapEffectPublisher? mapEffects = null,
        IReadOnlyList<string>? powerTags = null, IReadOnlyList<string>? powerSources = null) =>
        SetAsync(tableId, characterId, null, template.EffectType, template.Name, template.Description,
            // The template's state as stored (as EffectTemplate.ToNextEffect takes it)
            template.StateJson ?? new Effects.EffectState().Serialize(),
            EffectTemplate.DurationSecondsOf(template.DurationType, template.DefaultDurationValue), changeDuration: true,
            changeNextEffect: true, NextEffect.ToJson(template.NextEffect), characterPortal, effectPortal, tableDal, unitOfWork,
            mapEffects, template.MapEffect, template.MapEffectColor, powerTags, powerSources);

    private static Task SetAsync(Guid tableId, int characterId, Guid? effectId, EffectType effectType, string name,
        string? description, string behaviorState, long? durationSeconds, bool changeDuration,
        bool changeNextEffect, string? nextEffectJson,
        IDataPortal<CharacterEdit> characterPortal, IChildDataPortal<EffectRecord> effectPortal,
        ITableDal tableDal, IUnitOfWork unitOfWork,
        Map.MapEffectPublisher? mapEffects = null, string? mapEffect = null, string? mapEffectColor = null,
        IReadOnlyList<string>? powerTags = null, IReadOnlyList<string>? powerSources = null) =>
        unitOfWork.RunAsync(async () =>
        {
            var added = await ChangeAsync(tableId, characterId, effectId, effectType, name, description, behaviorState,
                durationSeconds, changeDuration, changeNextEffect, nextEffectJson, characterPortal, effectPortal, tableDal, unitOfWork,
                powerTags, powerSources);
            // Stage 25: the new effect's map effect at the token, queued only once the character is saved (a
            // failed save throws past this, so a caller that catches it and commits plays nothing), and played
            // once the unit commits (never failing it)
            if (added && mapEffects != null)
                await mapEffects.PlayOnCharacterAfterCommitAsync(unitOfWork, tableId, characterId, mapEffect, mapEffectColor);
        });

    // Makes the change and saves the character; true when it added a new effect
    private static async Task<bool> ChangeAsync(Guid tableId, int characterId, Guid? effectId, EffectType effectType, string name,
        string? description, string behaviorState, long? durationSeconds, bool changeDuration,
        bool changeNextEffect, string? nextEffectJson,
        IDataPortal<CharacterEdit> characterPortal, IChildDataPortal<EffectRecord> effectPortal,
        ITableDal tableDal, IUnitOfWork unitOfWork,
        IReadOnlyList<string>? powerTags = null, IReadOnlyList<string>? powerSources = null)
    {
        var added = false;
        await GmCharacterChange.RunAsync(tableId, characterId, async character =>
        {
            var now = character.CurrentGameTimeSeconds;
            if (effectId is Guid id)
            {
                var effect = character.Effects.FirstOrDefault(e => e.Id == id)
                    ?? throw new InvalidOperationException(EffectGone);
                effect.Name = name;
                effect.Description = description;
                effect.BehaviorState = behaviorState;
                if (changeNextEffect)
                    effect.NextEffect = NextEffect.FromJson(nextEffectJson);
                // A new duration runs from now; otherwise the effect keeps the time it has left
                if (changeDuration)
                {
                    effect.CreatedAtEpochSeconds = now;
                    effect.ExpiresAtEpochSeconds = durationSeconds.HasValue ? now + durationSeconds.Value : null;
                }
            }
            else
            {
                // Stage 11: a new effect made from a power's place records what put it on (the power's tags and
                // the outside sources its cost drew on) in its state; a GM's own effect has none
                var state = Effects.EffectState.WithPower(behaviorState, powerTags, powerSources);
                var effect = await effectPortal.CreateChildAsync(effectType, name, (string?)null, durationSeconds, state, now);
                effect.Description = description;
                effect.Source = "GM";
                effect.NextEffect = NextEffect.FromJson(nextEffectJson);
                character.Effects.AddEffect(effect);
                added = true;
            }
        }, characterPortal, tableDal, unitOfWork, syncClock: true);
        return added;
    }
}

/// <summary>
/// The game master sets how much of each currency a character holds (amounts below 0 count as
/// 0; currencies not given stay as they are).
/// </summary>
[Serializable]
public class WalletSetter : CommandBase<WalletSetter>
{
    /// <summary>Who may do what with this object: see GameMechanics.Security.AccessChecks.</summary>
    [Csla.ObjectAuthorizationRules]
    public static void AddObjectAuthorizationRules(Csla.Rules.IAddObjectAuthorizationRulesContext context)
    {
        Csla.Rules.BusinessRules.AddRule(typeof(WalletSetter), new GameMechanics.Security.TableAccessRule(Csla.Rules.AuthorizationActions.EditObject, GameMechanics.Security.TableAccess.GameMaster, criteriaIndex: 0));
    }

    /// <summary>
    /// Sets the amount of each currency in <paramref name="currencyCodes"/> to the amount at the
    /// same position in <paramref name="amounts"/>.
    /// </summary>
    [Execute]
    private Task ExecuteAsync(Guid tableId, int characterId, string[] currencyCodes, int[] amounts,
        [Inject] IDataPortal<CharacterEdit> characterPortal, [Inject] ITableDal tableDal, [Inject] IUnitOfWork unitOfWork)
    {
        if (currencyCodes.Length != amounts.Length)
            throw new ArgumentException("Each currency needs an amount.", nameof(amounts));
        return GmCharacterChange.RunAsync(tableId, characterId, character =>
        {
            for (int i = 0; i < currencyCodes.Length; i++)
            {
                var entry = character.Wallet.FirstOrDefault(w => w.CurrencyCode == currencyCodes[i]);
                if (entry != null)
                    entry.Amount = Math.Max(0, amounts[i]);
            }
            return Task.CompletedTask;
        }, characterPortal, tableDal, unitOfWork);
    }
}

/// <summary>
/// The game master sets how much is in one of a character's power pools (not FAT and VIT: those are PoolAdjuster's) (design/POWERS.md "Pools", stage 2: a school's
/// mana), within 0 and the pool's max (<see cref="CharacterEdit.SetPool"/>).
/// </summary>
[Serializable]
public class PowerPoolSetter : CommandBase<PowerPoolSetter>
{
    /// <summary>Who may do what with this object: see GameMechanics.Security.AccessChecks.</summary>
    [Csla.ObjectAuthorizationRules]
    public static void AddObjectAuthorizationRules(Csla.Rules.IAddObjectAuthorizationRulesContext context)
    {
        Csla.Rules.BusinessRules.AddRule(typeof(PowerPoolSetter), new GameMechanics.Security.TableAccessRule(Csla.Rules.AuthorizationActions.EditObject, GameMechanics.Security.TableAccess.GameMaster, criteriaIndex: 0));
    }

    /// <summary>Sets pool <paramref name="kind"/> ("mana:fire") to <paramref name="amount"/>.</summary>
    [Execute]
    private Task ExecuteAsync(Guid tableId, int characterId, string kind, int amount,
        [Inject] IDataPortal<CharacterEdit> characterPortal, [Inject] ITableDal tableDal, [Inject] IUnitOfWork unitOfWork) =>
        GmCharacterChange.RunAsync(tableId, characterId, character =>
        {
            character.SetPool(kind, amount);
            return Task.CompletedTask;
        }, characterPortal, tableDal, unitOfWork);
}

/// <summary>
/// The game master sets what an item holds of one of its pools (design/POWERS.md "Built (stage 2c)"): a light's fuel as
/// its burn time in game seconds (design/BATTLE_MAP.md stage 14: refilling a lantern's oil, new batteries, a fresh torch;
/// lit, the light lasts that long from now instead; 0 burns it out, lit or not: a torch is used up, one from its stack,
/// anything else is empty), a battery or an enchantment's charges 0 to its full amount
/// (<see cref="Items.ItemManagementService.SetPoolAsync"/>).
/// </summary>
[Serializable]
public class ItemPoolSetter : CommandBase<ItemPoolSetter>
{
    /// <summary>Who may do what with this object: see GameMechanics.Security.AccessChecks.</summary>
    [Csla.ObjectAuthorizationRules]
    public static void AddObjectAuthorizationRules(Csla.Rules.IAddObjectAuthorizationRulesContext context)
    {
        Csla.Rules.BusinessRules.AddRule(typeof(ItemPoolSetter), new GameMechanics.Security.TableAccessRule(Csla.Rules.AuthorizationActions.EditObject, GameMechanics.Security.TableAccess.GameMaster, criteriaIndex: 0));
    }

    /// <summary>Sets item <paramref name="itemId"/>'s pool <paramref name="kind"/> to <paramref name="amount"/> (fuel: seconds).</summary>
    [Execute]
    private Task ExecuteAsync(Guid tableId, int characterId, Guid itemId, string kind, int amount,
        [Inject] IDataPortal<CharacterEdit> characterPortal, [Inject] ITableDal tableDal, [Inject] IUnitOfWork unitOfWork,
        [Inject] Items.ItemManagementService items) =>
        GmCharacterChange.RunAsync(tableId, characterId, async character =>
        {
            var result = await items.SetPoolAsync(character, itemId, kind, amount);
            if (!result.Success)
                throw new InvalidOperationException(result.ErrorMessage);
        }, characterPortal, tableDal, unitOfWork, syncClock: true);
}

/// <summary>
/// The game master takes an enchantment off one of a character's items (design/POWERS.md decision 24, "Built
/// (stage 9)"): its effect comes off the character if it is on, its charges level is removed when the
/// enchantment held one, and the item is no longer enchanted. The command's loaded character goes to
/// <see cref="Items.ItemManagementService.RemoveEnchantmentAsync(CharacterEdit, Guid)"/>, changed in memory
/// and saved by the command (as <see cref="ItemPoolSetter"/> passes its character to
/// <see cref="Items.ItemManagementService.SetPoolAsync"/>), not fetched and saved a second time inside it.
/// An enchanted item then enchants again, or moves through the sockets as any item does.
/// </summary>
[Serializable]
public class ItemEnchantmentRemover : CommandBase<ItemEnchantmentRemover>
{
    /// <summary>Who may do what with this object: see GameMechanics.Security.AccessChecks.</summary>
    [Csla.ObjectAuthorizationRules]
    public static void AddObjectAuthorizationRules(Csla.Rules.IAddObjectAuthorizationRulesContext context)
    {
        Csla.Rules.BusinessRules.AddRule(typeof(ItemEnchantmentRemover), new GameMechanics.Security.TableAccessRule(Csla.Rules.AuthorizationActions.EditObject, GameMechanics.Security.TableAccess.GameMaster, criteriaIndex: 0));
    }

    /// <summary>Takes the enchantment off item <paramref name="itemId"/> of character <paramref name="characterId"/>
    /// (its effect off the character if it is on, its charges level removed).</summary>
    [Execute]
    private Task ExecuteAsync(Guid tableId, int characterId, Guid itemId,
        [Inject] IDataPortal<CharacterEdit> characterPortal, [Inject] ITableDal tableDal, [Inject] IUnitOfWork unitOfWork,
        [Inject] Items.ItemManagementService items) =>
        GmCharacterChange.RunAsync(tableId, characterId, async character =>
        {
            var result = await items.RemoveEnchantmentAsync(character, itemId);
            if (!result.Success)
                throw new InvalidOperationException(result.ErrorMessage);
        }, characterPortal, tableDal, unitOfWork, syncClock: true);
}

/// <summary>
/// The game master reveals an NPC at their table to the players, or hides it.
/// </summary>
[Serializable]
public class NpcVisibilitySetter : CommandBase<NpcVisibilitySetter>
{
    /// <summary>Who may do what with this object: see GameMechanics.Security.AccessChecks.</summary>
    [Csla.ObjectAuthorizationRules]
    public static void AddObjectAuthorizationRules(Csla.Rules.IAddObjectAuthorizationRulesContext context)
    {
        // The table's GM (or an administrator), and - finding 5 - the table's NPC agent revealing one
        // of its own NPCs after an approved `reveal` proposal (never hiding one: only the GM may)
        Csla.Rules.BusinessRules.AddRule(typeof(NpcVisibilitySetter), new GameMechanics.Security.NpcRevealRule(Csla.Rules.AuthorizationActions.EditObject));
    }

    /// <summary>Makes NPC <paramref name="characterId"/> visible to the players, or hides it.</summary>
    [Execute]
    private async Task ExecuteAsync(Guid tableId, int characterId, bool visible,
        [Inject] ICharacterDal characterDal, [Inject] ITableDal tableDal, [Inject] IUnitOfWork unitOfWork,
        [Inject] ISceneDal sceneDal, [Inject] ISceneExplorationDal explorationDal,
        [Inject(AllowNull = true)] GameMechanics.Map.SceneVisionCache? visionCache,
        [Inject(AllowNull = true)] GameMechanics.Messaging.IMapUpdateService? mapUpdates)
    {
        await unitOfWork.RunAsync(async () =>
        {
            if (!(await tableDal.GetTableCharactersAsync(tableId)).Exists(tc => tc.CharacterId == characterId))
                throw new InvalidOperationException(GmCharacterChange.NotAtTable);
            var character = await characterDal.GetCharacterAsync(characterId);
            if (!character.IsNpc)
                throw new InvalidOperationException($"{character.Name} isn't an NPC: players' characters are always visible.");
            var hidesAgain = character.VisibleToPlayers && !visible;
            character.VisibleToPlayers = visible;
            await characterDal.SaveCharacterAsync(character);
            // Stage 22: hidden again, what players' characters found of it by searching is forgotten (each of its tokens
            // on the table's scenes)
            if (hidesAgain)
                await GameMechanics.Map.SceneFinds.ForgetCharacterAsync(sceneDal, explorationDal, unitOfWork, visionCache, tableId, characterId);
        });
        // The same flag hides its token on the players' maps (design/BATTLE_MAP.md "Tokens")
        GameMechanics.Messaging.MapUpdateServiceExtensions.CharactersChanged(mapUpdates, tableId);
    }
}

/// <summary>
/// The game master switches who runs an NPC at their table: the table's NPC agent
/// (<see cref="Threa.Dal.Dto.Character.AgentControlled"/> true, the default) or the GM (false: the
/// agent's tools then refuse to act for it, and the GM runs it - design/NPC_AGENT_MCP.md "NPC
/// generation"). One field in one unit of work on the stored character, like <see cref="NpcVisibilitySetter"/>.
/// </summary>
[Serializable]
public class NpcAgentRunSetter : CommandBase<NpcAgentRunSetter>
{
    /// <summary>Who may do what with this object: see GameMechanics.Security.AccessChecks.</summary>
    [Csla.ObjectAuthorizationRules]
    public static void AddObjectAuthorizationRules(Csla.Rules.IAddObjectAuthorizationRulesContext context)
    {
        Csla.Rules.BusinessRules.AddRule(typeof(NpcAgentRunSetter), new GameMechanics.Security.TableAccessRule(Csla.Rules.AuthorizationActions.EditObject, GameMechanics.Security.TableAccess.GameMaster, criteriaIndex: 0));
    }

    /// <summary>Makes NPC <paramref name="characterId"/> agent-run (<paramref name="agentControlled"/> true) or GM-run.</summary>
    [Execute]
    private async Task ExecuteAsync(Guid tableId, int characterId, bool agentControlled,
        [Inject] ICharacterDal characterDal, [Inject] ITableDal tableDal, [Inject] IUnitOfWork unitOfWork,
        [Inject] GameMechanics.Agents.NpcDispositionNotifier notifier)
    {
        await unitOfWork.RunAsync(async () =>
        {
            if (!(await tableDal.GetTableCharactersAsync(tableId)).Exists(tc => tc.CharacterId == characterId))
                throw new InvalidOperationException(GmCharacterChange.NotAtTable);
            var character = await characterDal.GetCharacterAsync(characterId);
            if (!character.IsNpc)
                throw new InvalidOperationException($"{character.Name} isn't an NPC: only NPCs are run by the agent or the GM.");
            character.AgentControlled = agentControlled;
            await characterDal.SaveCharacterAsync(character);
        });
        // Wake the NPC agent's turn watcher, as a side change does: an NPC handed back to the agent
        // mid-phase is its to act for now
        notifier.Notify(tableId);
    }
}

/// <summary>
/// The game master changes an NPC's disposition at their table (design/NPC_DISPOSITION.md):
/// Hostile, Neutral or Friendly. The NPC agent proposes the same change (`set_disposition`),
/// which the GM approves or rejects; both go through <see cref="NpcDispositionService"/>, which
/// saves the NPC, tells the table's log and wakes the NPC agent watcher.
/// </summary>
[Serializable]
public class NpcDispositionSetter : CommandBase<NpcDispositionSetter>
{
    /// <summary>Who may do what with this object: see GameMechanics.Security.AccessChecks.</summary>
    [Csla.ObjectAuthorizationRules]
    public static void AddObjectAuthorizationRules(Csla.Rules.IAddObjectAuthorizationRulesContext context)
    {
        Csla.Rules.BusinessRules.AddRule(typeof(NpcDispositionSetter), new GameMechanics.Security.TableAccessRule(Csla.Rules.AuthorizationActions.EditObject, GameMechanics.Security.TableAccess.GameMaster, criteriaIndex: 0));
    }

    public static readonly PropertyInfo<NpcDispositionChange?> ChangeProperty = RegisterProperty<NpcDispositionChange?>(nameof(Change));
    /// <summary>What the change came to (the service's result): null until it runs.</summary>
    public NpcDispositionChange? Change
    {
        get => ReadProperty(ChangeProperty);
        private set => LoadProperty(ChangeProperty, value);
    }

    /// <summary>Sets NPC <paramref name="characterId"/>'s disposition to <paramref name="disposition"/>.</summary>
    [Execute]
    private async Task ExecuteAsync(Guid tableId, int characterId, NpcDisposition disposition,
        [Inject] NpcDispositionService dispositions)
    {
        Change = await dispositions.SetAsync(tableId, characterId, disposition, null);
    }

    /// <summary>
    /// As above, publishing the character update under the calling page's <paramref name="sourceId"/>
    /// (the page reloaded the NPC itself, so it skips its own update).
    /// </summary>
    [Execute]
    private async Task ExecuteAsync(Guid tableId, int characterId, NpcDisposition disposition, string sourceId,
        [Inject] NpcDispositionService dispositions)
    {
        Change = await dispositions.SetAsync(tableId, characterId, disposition, null, sourceId);
    }
}
