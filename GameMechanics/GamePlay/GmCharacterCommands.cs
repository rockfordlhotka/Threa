using System;
using System.Linq;
using System.Threading.Tasks;
using Csla;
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
    /// <paramref name="tableId"/>), with its clock brought up to the table's, runs
    /// <paramref name="change"/> on it and saves it, all in one unit of work.
    /// </summary>
    internal static Task RunAsync(Guid tableId, int characterId, Func<CharacterEdit, Task> change,
        IDataPortal<CharacterEdit> characterPortal, ITableDal tableDal, IUnitOfWork unitOfWork) =>
        unitOfWork.RunAsync(async () =>
        {
            if (!(await tableDal.GetTableCharactersAsync(tableId)).Exists(tc => tc.CharacterId == characterId))
                throw new InvalidOperationException(NotAtTable);
            var character = await characterPortal.FetchAsync(characterId);
            // A character's clock can lag the table's (it's synced as time passes): an effect timed
            // from the old clock would expire early
            var now = CharacterChronicle.TableTime(await tableDal.GetTableAsync(tableId));
            if (character.CurrentGameTimeSeconds < now)
                character.CurrentGameTimeSeconds = now;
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
            throw new ArgumentOutOfRangeException(nameof(amount), amount, "The amount must be at least 1.");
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

    /// <summary>Removes effect <paramref name="effectId"/> from character <paramref name="characterId"/>.</summary>
    [Execute]
    private Task ExecuteAsync(Guid tableId, int characterId, Guid effectId,
        [Inject] IDataPortal<CharacterEdit> characterPortal, [Inject] ITableDal tableDal, [Inject] IUnitOfWork unitOfWork) =>
        GmCharacterChange.RunAsync(tableId, characterId, character =>
        {
            var effect = character.Effects.FirstOrDefault(e => e.Id == effectId);
            if (effect != null)
                character.Effects.Remove(effect);
            Removed = effect != null;
            return Task.CompletedTask;
        }, characterPortal, tableDal, unitOfWork);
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
    /// <paramref name="healingSeconds"/>: how long until it's healed, from now; null for a new
    /// wound means its severity's usual healing time, for a changed one that it keeps healing as
    /// it was.
    /// </summary>
    [Execute]
    private Task ExecuteAsync(Guid tableId, int characterId, Guid? woundId, string location, string severity,
        string? description, int asPenalty, int fatDamagePerTick, int vitDamagePerTick, long? healingSeconds,
        [Inject] IDataPortal<CharacterEdit> characterPortal, [Inject] IChildDataPortal<EffectRecord> effectPortal,
        [Inject] ITableDal tableDal, [Inject] IUnitOfWork unitOfWork) =>
        GmCharacterChange.RunAsync(tableId, characterId, character =>
        {
            if (woundId is Guid id)
            {
                var wound = character.Effects.FirstOrDefault(e => e.Id == id && e.EffectType == EffectType.Wound)
                    ?? throw new InvalidOperationException(WoundGone);
                var state = WoundState.Deserialize(wound.BehaviorState);
                state.Severity = severity;
                state.Description = description;
                state.CustomASPenalty = asPenalty;
                state.FatDamagePerTick = fatDamagePerTick;
                state.VitDamagePerTick = vitDamagePerTick;
                wound.BehaviorState = state.Serialize();
                // A healing time restarts healing from now. The wound's own expiry is what counts
                // (the old state field only for wounds without one), so set that; without a
                // healing time the wound heals as it already did
                if (healingSeconds is long heal && heal > 0)
                {
                    var now = character.CurrentGameTimeSeconds;
                    wound.CreatedAtEpochSeconds = now;
                    wound.ExpiresAtEpochSeconds = now + heal;
                    state.ExpiryTimeSeconds = null;
                    wound.BehaviorState = state.Serialize();
                }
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
        }, characterPortal, tableDal, unitOfWork);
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
    /// <paramref name="durationSeconds"/> of null: it lasts until removed.
    /// </summary>
    [Execute]
    private Task ExecuteAsync(Guid tableId, int characterId, Guid? effectId, EffectType effectType, string name,
        string? description, string behaviorState, long? durationSeconds,
        [Inject] IDataPortal<CharacterEdit> characterPortal, [Inject] IChildDataPortal<EffectRecord> effectPortal,
        [Inject] ITableDal tableDal, [Inject] IUnitOfWork unitOfWork) =>
        GmCharacterChange.RunAsync(tableId, characterId, async character =>
        {
            var now = character.CurrentGameTimeSeconds;
            if (effectId is Guid id)
            {
                var effect = character.Effects.FirstOrDefault(e => e.Id == id)
                    ?? throw new InvalidOperationException(EffectGone);
                effect.Name = name;
                effect.Description = description;
                effect.BehaviorState = behaviorState;
                // A new duration runs from now
                if (durationSeconds.HasValue)
                {
                    effect.CreatedAtEpochSeconds = now;
                    effect.ExpiresAtEpochSeconds = now + durationSeconds.Value;
                }
                else
                {
                    effect.ExpiresAtEpochSeconds = null;
                }
            }
            else
            {
                var effect = await effectPortal.CreateChildAsync(effectType, name, (string?)null, durationSeconds, behaviorState, now);
                effect.Description = description;
                effect.Source = "GM";
                character.Effects.AddEffect(effect);
            }
        }, characterPortal, tableDal, unitOfWork);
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
/// The game master reveals an NPC at their table to the players, or hides it.
/// </summary>
[Serializable]
public class NpcVisibilitySetter : CommandBase<NpcVisibilitySetter>
{
    /// <summary>Who may do what with this object: see GameMechanics.Security.AccessChecks.</summary>
    [Csla.ObjectAuthorizationRules]
    public static void AddObjectAuthorizationRules(Csla.Rules.IAddObjectAuthorizationRulesContext context)
    {
        Csla.Rules.BusinessRules.AddRule(typeof(NpcVisibilitySetter), new GameMechanics.Security.TableAccessRule(Csla.Rules.AuthorizationActions.EditObject, GameMechanics.Security.TableAccess.GameMaster, criteriaIndex: 0));
    }

    /// <summary>Makes NPC <paramref name="characterId"/> visible to the players, or hides it.</summary>
    [Execute]
    private Task ExecuteAsync(Guid tableId, int characterId, bool visible,
        [Inject] ICharacterDal characterDal, [Inject] ITableDal tableDal, [Inject] IUnitOfWork unitOfWork) =>
        unitOfWork.RunAsync(async () =>
        {
            if (!(await tableDal.GetTableCharactersAsync(tableId)).Exists(tc => tc.CharacterId == characterId))
                throw new InvalidOperationException(GmCharacterChange.NotAtTable);
            var character = await characterDal.GetCharacterAsync(characterId);
            if (!character.IsNpc)
                throw new InvalidOperationException($"{character.Name} isn't an NPC: players' characters are always visible.");
            character.VisibleToPlayers = visible;
            await characterDal.SaveCharacterAsync(character);
        });
}
