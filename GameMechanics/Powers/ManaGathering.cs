using System;
using System.Linq;
using System.Threading.Tasks;
using System.Text.Json;
using Csla;
using GameMechanics.Effects;
using GameMechanics.Effects.Behaviors;
using GameMechanics.Reference;
using Threa.Dal.Dto;

namespace GameMechanics.Powers;

/// <summary>What a gathering carries while it runs (its concentration's payload).</summary>
public sealed class ManaGatheringPayload
{
    /// <summary>The pool's kind ("mana:fire").</summary>
    public string Kind { get; set; } = "";

    /// <summary>The pool's name ("Fire Mana"), for the messages.</summary>
    public string PoolName { get; set; } = "";

    /// <summary>How much the roll brought within reach (its RVe, up to the room in the pool then).</summary>
    public int Planned { get; set; }

    /// <summary>How much has come in so far, a minute each.</summary>
    public int Gathered { get; set; }

    /// <summary>Why it stopped before the plan was gathered (too tired, the pool full), or null.</summary>
    public string? StoppedBecause { get; set; }

    public string Serialize() => JsonSerializer.Serialize(this);

    public static ManaGatheringPayload? FromJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;
        try
        {
            return JsonSerializer.Deserialize<ManaGatheringPayload>(json);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>A gathering started: the roll, and what comes of it.</summary>
/// <param name="Message">For the character's player and the table's log.</param>
/// <param name="AbilityScore">The mana skill's AS.</param>
/// <param name="Roll">The 4dF+ roll.</param>
/// <param name="TargetValue">The TV, with the place's lean.</param>
/// <param name="Planned">The mana it will bring in, a minute each (0: nothing, a minute spent trying).</param>
/// <param name="ConcentrationNote">The concentration it ended, or null.</param>
public sealed record ManaGatheringStart(string Message, int AbilityScore, int Roll, int TargetValue, int Planned,
    string? ConcentrationNote)
{
    /// <summary>The success value (roll total minus TV).</summary>
    public int SuccessValue => AbilityScore + Roll - TargetValue;
}

/// <summary>
/// Gathering mana (design/POWERS.md "Built (stage 2b)"; decisions 44 and 48; Rocky 2026-12-13): the only way mana comes
/// back. The school's mana skill is rolled once, at the start, against <see cref="GameRules.ManaGatheringTV"/> plus the
/// place's lean for that school (the GM's, on the table: <see cref="GamePlay.ManaLeanSetter"/>). A success brings its
/// RVe in mana within reach (up to the room in the pool), and the character then concentrates while it comes in: 1 mana
/// a minute, for 1 FAT each ("Reclaim RVe at 1/min for a cost of 1 FAT"). A failure spends a minute gathering nothing.
/// Not in a fight. It is a casting-time concentration (<see cref="ConcentrationType"/>), so anything that breaks
/// concentration stops it; what came in stays. It stops on its own before the FAT would run out, or when the pool is
/// full.
/// </summary>
public static class ManaGathering
{
    /// <summary>The concentration's type (<see cref="ConcentrationState.ConcentrationType"/>), also its deferred action's.</summary>
    public const string ConcentrationType = "ManaGathering";

    /// <summary>Why the character can't gather pool <paramref name="kind"/> now, or null if it can.</summary>
    public static string? Refusal(CharacterEdit character, string kind, bool inCombat)
    {
        if (inCombat)
            return "Mana can't be gathered in a fight: it takes minutes of calm.";
        if (character.CannotActReason is { } cannotAct)
            return $"{cannotAct}: {character.Name} can't gather mana.";
        var pool = character.Pool(kind);
        if (pool == null)
            return $"{character.Name} has no {PowerPools.Describe(kind)} pool.";
        if (AbilityScore(character, pool) == null)
            return $"{character.Name} doesn't have the {pool.Name} skill to gather it.";
        // One at a time: starting again would re-roll a failure without spending its minute
        if (IsGathering(character))
            return $"{character.Name} is already gathering mana.";
        if (pool.Current >= pool.Max)
            return $"{character.Name}'s {pool.Name} is full.";
        if (FatigueLeft(character) <= 1)
            return $"{character.Name} is too tired to gather mana (each mana costs 1 FAT).";
        return null;
    }

    /// <summary>The TV for gathering <paramref name="pool"/> with the place's <paramref name="lean"/> (its mana skill's own TV, else <see cref="GameRules.ManaGatheringTV"/>).</summary>
    public static int TargetValue(CharacterEdit character, PoolState pool, int lean) =>
        (character.SkillDefinitions.FirstOrDefault(s => s.Id == pool.SkillId)?.DefaultTV ?? GameRules.ManaGatheringTV) + lean;

    /// <summary>The mana skill's AS, or null when the character doesn't have it.</summary>
    public static int? AbilityScore(CharacterEdit character, PoolState pool) =>
        character.Skills?.FirstOrDefault(s => s.Id == pool.SkillId)?.AbilityScore;

    /// <summary>
    /// Starts gathering pool <paramref name="kind"/>: ends any other concentration (an action does), rolls the mana
    /// skill and starts the gathering's concentration, on <paramref name="character"/> (the caller saves it).
    /// </summary>
    /// <param name="lean">The place's lean on this school's TV (<see cref="GamePlay.TableEdit.ManaLean"/>).</param>
    /// <exception cref="InvalidOperationException"><see cref="Refusal"/> refuses it.</exception>
    public static ManaGatheringStart Start(CharacterEdit character, string kind, int lean, bool inCombat,
        IDiceRoller dice, IChildDataPortal<EffectRecord> effectPortal)
    {
        if (Refusal(character, kind, inCombat) is { } refusal)
            throw new InvalidOperationException(refusal);
        var pool = character.Pool(kind)!;
        var abilityScore = AbilityScore(character, pool)
            ?? throw new InvalidOperationException($"{character.Name} doesn't have {pool.Name}.");
        var tv = TargetValue(character, pool, lean);

        var broke = Combat.CombatService.EndConcentrationForAction(character, "Gathering mana");
        var roll = dice.Roll4dFPlus();
        var sv = abilityScore + roll - tv;
        var rve = ResultValues.GetResult(sv).RVe;
        var planned = sv >= 0 ? Math.Clamp(rve, 0, pool.Max - pool.Current) : 0;

        var payload = new ManaGatheringPayload { Kind = kind, PoolName = pool.Name, Planned = planned };
        var state = new ConcentrationState
        {
            ConcentrationType = ConcentrationType,
            // A minute a mana; a failure spends one minute trying
            TotalRequired = Math.Max(1, planned) * GameRules.RoundsPerMinute,
            CurrentProgress = 0,
            RoundsPerTick = 1,
            DeferredActionType = ConcentrationType,
            DeferredActionPayload = payload.Serialize()
        };
        var effect = effectPortal.CreateChild(EffectType.Concentration, $"Gathering {pool.Name}", null, (int?)null,
            state.Serialize());
        effect.Description = Describe(payload, state);
        character.Effects.AddEffect(effect);

        var rolled = $"{pool.Name} {abilityScore} {(roll < 0 ? "-" : "+")} {Math.Abs(roll)} = {abilityScore + roll} vs TV {tv}";
        var message = planned > 0
            ? $"{character.Name} gathers {pool.Name} ({rolled}, SV {Signed(sv)}): {planned} mana over {Minutes(planned)}, 1 FAT each."
            : sv >= 0
                ? $"{character.Name} reaches for {pool.Name} ({rolled}, SV {Signed(sv)}) but none comes: a minute spent."
                : $"{character.Name} fails to gather {pool.Name} ({rolled}, SV {Signed(sv)}): a minute spent.";
        return new ManaGatheringStart(message, abilityScore, roll, tv, planned, broke);
    }

    /// <summary>
    /// A round of gathering (<see cref="ConcentrationBehavior"/>'s tick): at the end of each minute 1 mana comes in and
    /// 1 FAT goes (into the pending pool, as a sustained drain does). It completes when the plan is gathered, the time
    /// is up, the pool is full or the FAT would run out.
    /// </summary>
    internal static EffectTickResult Tick(EffectRecord effect, CharacterEdit character, ConcentrationState state)
    {
        var payload = ManaGatheringPayload.FromJson(state.DeferredActionPayload);
        if (payload == null)
            return EffectTickResult.ExpireEarly("Invalid gathering state");

        state.CurrentProgress += 1;
        // Passed out (or worse): it stops (passing out doesn't remove a concentration by itself)
        if (character.CannotActReason != null)
            payload.StoppedBecause = "unable to go on";
        else if (state.CurrentProgress % GameRules.RoundsPerMinute == 0 && payload.Gathered < payload.Planned)
        {
            if (FatigueLeft(character) <= 1)
                payload.StoppedBecause = "too tired to go on";
            else if (character.RestorePool(payload.Kind, 1) == 0)
                payload.StoppedBecause = "the pool is full";
            else
            {
                character.Fatigue.PendingDamage += 1;
                payload.Gathered += 1;
            }
        }
        state.DeferredActionPayload = payload.Serialize();
        effect.Description = Describe(payload, state);
        effect.BehaviorState = state.Serialize();

        if (payload.StoppedBecause != null || state.CurrentProgress >= state.TotalRequired)
            return EffectTickResult.CompleteEarly(CompletionMessage(character, payload));
        return EffectTickResult.Continue();
    }

    /// <summary>Whether the character is gathering mana now.</summary>
    public static bool IsGathering(CharacterEdit character) => GatheringEffect(character) != null;

    private static EffectRecord? GatheringEffect(CharacterEdit character) => character.Effects
        .FirstOrDefault(e => e.EffectType == EffectType.Concentration
            && ConcentrationState.FromJson(e.BehaviorState)?.ConcentrationType == ConcentrationType);

    /// <summary>
    /// A fight starts: a gathering under way stops (it is never done in a fight), and what came in stays. Returns the
    /// log line, or null when the character wasn't gathering.
    /// </summary>
    public static string? StopForCombat(CharacterEdit character)
    {
        if (GatheringEffect(character) is not { } effect)
            return null;
        var payload = ManaGatheringPayload.FromJson(ConcentrationState.FromJson(effect.BehaviorState)?.DeferredActionPayload);
        character.Effects.RemoveEffect(effect.Id);
        // The interruption's result isn't for the time system: this line says it
        character.LastConcentrationResult = null;
        return payload == null
            ? $"{character.Name} stops gathering mana: a fight starts."
            : $"{character.Name} stops gathering {payload.PoolName}, a fight starting: {payload.Gathered} of {payload.Planned} gathered.";
    }

    /// <summary>The log line when a gathering ends on its own.</summary>
    public static string CompletionMessage(CharacterEdit character, ManaGatheringPayload payload) =>
        payload.Planned == 0
            ? $"{character.Name}'s minute gathering {payload.PoolName} brings nothing."
            : payload.StoppedBecause != null
                ? $"{character.Name} stops gathering {payload.PoolName} ({payload.StoppedBecause}): {payload.Gathered} of {payload.Planned} gathered."
                : $"{character.Name} finishes gathering {payload.PoolName}: {payload.Gathered} gathered.";

    /// <summary>The log line when a gathering is broken off (what came in stays).</summary>
    public static string InterruptionMessage(string characterName, ManaGatheringPayload? payload) =>
        payload == null
            ? $"{characterName}'s gathering was interrupted."
            : $"{characterName}'s gathering of {payload.PoolName} was interrupted: {payload.Gathered} of {payload.Planned} gathered.";

    /// <summary>The effect's description: what is coming in, and how far along.</summary>
    public static string Describe(ManaGatheringPayload payload, ConcentrationState state) =>
        payload.Planned == 0
            ? $"Gathering {payload.PoolName}: nothing comes ({MinutesLeft(state)} left)"
            : $"Gathering {payload.PoolName}: {payload.Gathered}/{payload.Planned} ({MinutesLeft(state)} left)";

    /// <summary>The FAT the character has once the pending damage lands.</summary>
    private static int FatigueLeft(CharacterEdit character) => character.Fatigue.Value - character.Fatigue.PendingDamage;

    private static string MinutesLeft(ConcentrationState state)
    {
        var rounds = Math.Max(0, state.TotalRequired - state.CurrentProgress);
        var minutes = (rounds + GameRules.RoundsPerMinute - 1) / GameRules.RoundsPerMinute;
        return minutes == 1 ? "1 minute" : $"{minutes} minutes";
    }

    private static string Minutes(int count) => count == 1 ? "1 minute" : $"{count} minutes";

    private static string Signed(int value) => value >= 0 ? $"+{value}" : value.ToString();
}

/// <summary>
/// Gathering mana on the stored character (<see cref="ManaGathering"/>): the Play page's Gather, through its owner. Loads
/// the character and its table (the lean, whether it's in a fight), starts it and saves, in one unit of work.
/// </summary>
public class ManaGatheringService
{
    private readonly IDataPortal<CharacterEdit> _characterPortal;
    private readonly Threa.Dal.ITableDal _tableDal;
    private readonly Threa.Dal.IUnitOfWork _unitOfWork;
    private readonly IDiceRoller _dice;
    private readonly IChildDataPortal<EffectRecord> _effectPortal;

    public ManaGatheringService(IDataPortal<CharacterEdit> characterPortal, Threa.Dal.ITableDal tableDal,
        Threa.Dal.IUnitOfWork unitOfWork, IDiceRoller dice, IChildDataPortal<EffectRecord> effectPortal)
    {
        _characterPortal = characterPortal;
        _tableDal = tableDal;
        _unitOfWork = unitOfWork;
        _dice = dice;
        _effectPortal = effectPortal;
    }

    /// <summary>
    /// Starts the stored character gathering pool <paramref name="kind"/> (a mana pool, "mana:fire").
    /// </summary>
    /// <param name="soloInCombat">Solo play's own combat mode, for a character at no table (a table's says at one).</param>
    /// <exception cref="InvalidOperationException">It can't (<see cref="ManaGathering.Refusal"/>).</exception>
    public Task<ManaGatheringStart> StartAsync(int characterId, string kind, bool soloInCombat = false) =>
        _unitOfWork.RunAsync(async () =>
        {
            var character = await _characterPortal.FetchAsync(characterId);
            var table = await _tableDal.GetTableForCharacterAsync(characterId);
            var schoolId = PowerPools.SchoolOf(kind) ?? "";
            var lean = table?.ManaLeans != null && table.ManaLeans.TryGetValue(schoolId, out var l) ? l : 0;
            var start = ManaGathering.Start(character, kind, lean, table != null ? table.IsInCombat : soloInCombat,
                _dice, _effectPortal);
            character = await character.SaveAsync();
            return start;
        });
}
