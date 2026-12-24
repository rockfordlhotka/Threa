using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Combat;
using GameMechanics.GamePlay;
using GameMechanics.Items;
using GameMechanics.Messaging;
using GameMechanics.Powers;
using GameMechanics.Time;
using Microsoft.Extensions.Logging;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Agents;

/// <summary>A FAT or VIT pool.</summary>
public sealed record AgentPool(int Value, int Max, int PendingDamage, int PendingHealing);

/// <summary>An NPC at the table, as the agent running it sees it. <see cref="Side"/> is what the
/// disposition means for the fight: "Party" (Friendly: on the party's side), "None" (Neutral: on
/// nobody's side) or "Against party" (Hostile); <see cref="Disposition"/> is the enum's name
/// (design/NPC_DISPOSITION.md). <see cref="AgentControlled"/>: true, the NPC is the agent's to run;
/// false, the GM runs it instead (the action tools refuse to act for it; the agent may still read
/// its sheet and surroundings).</summary>
/// <param name="WoundedLocations">How many body locations carry wounds (one wound record per
/// location; <see cref="TotalWounds"/> counts the wounds themselves, several of which can sit on one
/// location). <see cref="IsPassedOut"/>: the NPC is unconscious (it can't act, and nothing wakes it
/// but the GM).</param>
/// <param name="Plan">What the plan it follows is for (<see cref="NpcPlans"/>); null when it follows none.</param>
public sealed record AgentNpcSummary(
    int Id,
    string Name,
    string Species,
    string Disposition,
    bool VisibleToPlayers,
    AgentPool Fatigue,
    AgentPool Vitality,
    int ActionPoints,
    int ActionPointMax,
    int WoundedLocations,
    int TotalWounds,
    string? Wounds,
    string? Effects,
    string? Concentrating,
    bool IsDead = false,
    bool IsPassedOut = false,
    string? Side = null,
    bool AgentControlled = true,
    string? Plan = null);

/// <summary>
/// A player character at the table, in brief. <see cref="AgentObservedCharacter"/> has what can be
/// seen of them. <see cref="WoundedLocations"/> counts the body locations carrying wounds (one wound
/// record per location); <see cref="TotalWounds"/> counts the wounds themselves, several of which can
/// sit on one location. The condition is what anyone at the table could see - dead, passed out, or
/// unable to act - never their pools' exact values (finding 4).
/// </summary>
public sealed record AgentPlayerCharacter(
    int Id,
    string Name,
    string Species,
    int WoundedLocations,
    int TotalWounds,
    bool IsDead,
    bool IsPassedOut,
    bool CanAct);

/// <summary>
/// What an NPC can learn about a player character by looking at them: appearance, visible wounds,
/// and the gear they wear or hold. Nothing from their sheet (attributes, skills, pools, notes),
/// and no implants.
/// </summary>
public sealed record AgentObservedCharacter(
    int Id,
    string Name,
    string Species,
    string? Height,
    string? Weight,
    string? Skin,
    string? Hair,
    string? Description,
    string? ImageUrl,
    int WoundedLocations,
    int TotalWounds,
    string? Wounds,
    bool IsDead,
    bool IsPassedOut,
    bool CanAct,
    IReadOnlyList<AgentItem> VisibleGear);

/// <summary>The table, its clock and who is at it.</summary>
public sealed record AgentTableState(
    Guid TableId,
    string Name,
    string Status,
    bool InCombat,
    int Round,
    long GameTimeSeconds,
    string GameTime,
    IReadOnlyList<AgentNpcSummary> Npcs,
    IReadOnlyList<AgentPlayerCharacter> PlayerCharacters,
    int PendingAttacksOnNpcs,
    AgentRoundTimeline? Timeline,
    IReadOnlyList<AgentExtendedAction>? ExtendedActions = null);

/// <summary>A character acting in a phase: bought back, held regular action, or extra action.</summary>
public sealed record AgentPhaseSlot(string Phase, int CharacterId, string Name, string Kind);

/// <summary>
/// Where the round is (design/TIME_SYSTEM.md, "The Round Timeline"). Stage is Start, BuyBackCall
/// (phase 0: declare buy-backs), Timeline (the GM plays phases) or BuyForwardCall (declare whether
/// you act in CallPhase). Phases are named around the primary phase: "P-2", "P", "P+1".
/// Everyone may take their regular action in P, so P isn't in the schedule.
/// </summary>
public sealed record AgentRoundTimeline(
    string Stage,
    string Description,
    string? CurrentPhase,
    string? NextPhase,
    string? CallPhase,
    IReadOnlyList<int> NpcsDeclared,
    IReadOnlyList<AgentPhaseSlot> Schedule);

public sealed record AgentAttribute(string Name, int Value);

/// <summary>A skill and its ability score (AS = attribute + level - 5 + modifiers), and how long using it takes
/// (<see cref="Combat.ActionDuration.Rounds"/>: 0 one action, 1 a full round, N rounds; design/ACTIONS.md "How Long an Action Takes").</summary>
public sealed record AgentSkill(string Id, string Name, int Level, int AbilityScore, string Category, int TakesRounds = 0);

public sealed record AgentItem(string Name, string Slot, string ItemType, string? DamageType);

/// <summary>An effect on the NPC, as its agent sees it. <c>Suppressed</c> (design/POWERS.md "Built (stage 11)";
/// review finding 6): why the effect is suppressed now - the tag suppressed by which effect, or the source cut
/// off - null when it isn't; a suppressed effect stays on the character but does nothing while suppressed.</summary>
public sealed record AgentEffect(string Name, string Type, string? Description, string? Location, string? Suppressed = null);

/// <summary>An NPC's full sheet. <c>Stance</c>: Normal, ParryMode, DodgeFocus or BlockWithShield (set_stance).
/// <c>LastConcentrationCheck</c>: the roll of its last skill used with pre-use concentration, made when that
/// concentration completed (or why it wasn't rolled), with its game time; null if none yet. <c>Size</c> (stage 20): its
/// species' size, Tiny, Small, Medium, Large or Huge: the target size TV modifier against a ranged attack on it
/// (Tiny +2, Small +1, Large -1, Huge -2) and its token's footprint (0.5, 0.75, 1, 2, 3 m) unless the GM sized it.
/// The GM's notes (<c>Aliases</c>, <c>Notes</c> and <c>TemplateNotes</c>, null when blank): the NPC's aliases and the
/// GM's session notes (a spawned NPC's <c>Notes</c> carries them), and the GM's tactics and spawn-condition notes -
/// the NPC's own <c>TemplateNotes</c>, or for an NPC spawned from a template the source template's (the spawner
/// clears <c>TemplateNotes</c> on spawn; a deleted template or a read failure gives null). Play the NPC from these;
/// they are the GM's notes, never something the NPC says aloud.</summary>
public sealed record AgentNpcDetail(
    AgentNpcSummary Summary,
    int DamageClass,
    string? Description,
    IReadOnlyList<AgentAttribute> Attributes,
    IReadOnlyList<AgentSkill> Skills,
    IReadOnlyList<AgentItem> Equipped,
    IReadOnlyList<AgentEffect> ActiveEffects,
    string Stance,
    string? LastConcentrationCheck = null,
    string Size = "Medium",
    IReadOnlyList<AgentPowerPool>? PowerPools = null,
    IReadOnlyList<AgentPower>? Powers = null,
    IReadOnlyList<AgentItemPool>? ItemPools = null,
    IReadOnlyList<AgentCounterable>? Counters = null,
    IReadOnlyList<AgentSource>? Sources = null,
    string? Aliases = null,
    string? Notes = null,
    string? TemplateNotes = null);

/// <summary>One of an NPC's power pools (design/POWERS.md stage 2; FAT and VIT are <see cref="AgentPool"/>): a school's mana (<c>Kind</c> "mana:fire"), how much is in it and its max.</summary>
public sealed record AgentPowerPool(string Kind, string Name, int Current, int Max);

/// <summary>
/// A power the NPC can activate (design/POWERS.md "Built (stage 12)"; <c>activate_power</c>,
/// design/NPC_AGENT_MCP.md "7. Powers"): <c>Powers.PowerCasting.Powers</c>' list, as the Magic tab lists it -
/// <c>Schools</c> the schools whose mana its costs draw on (their ids, the part after "mana:" in its
/// PowerPools' Kind; an any-one-school {M} cost draws on any school, so it names none), its cost in words
/// (<see cref="PowerCasting.DescribeCost"/>), <c>TV</c> the number its check is against (null: no roll;
/// <see cref="PowerCasting.DescribeCheck"/> says it in words; null also for a check against the target's
/// defense or resistance, which has no fixed TV), <c>AnySchoolDamage</c> what each school's
/// color gives an any-one-school mana's damage when the power deals damage and asks mana of any one school
/// (decision 51, stage 10c; null otherwise), its speed (Instant, a reaction too, or
/// Sorcery), how long it takes (<see cref="Combat.ActionDuration.Rounds"/>: 0 one action, 1 a full round,
/// N rounds), its delivery and reach (<see cref="PowerCasting.DescribeReach"/>) and what it does (its effect
/// by name, its damage, its healing, what it dispels). <c>Ritual</c>: it is begun as an extended action,
/// not cast (<c>activate_power</c> begins it). <c>NotCastable</c>: why it can't be cast now - the refusal
/// the Magic tab shows (a power not built for this path yet, suppression on the character, pools or sources
/// it can't pay, blocked requirements, ...); null when it can.
/// </summary>
public sealed record AgentPower(
    string Id,
    string Name,
    int Level,
    string Category,
    IReadOnlyList<string> Tags,
    IReadOnlyList<string> Schools,
    IReadOnlyList<string>? AnySchoolDamage,
    string Cost,
    int? TV,
    string Check,
    string Speed,
    int TakesRounds,
    string Delivery,
    string Reach,
    string? Effect,
    string? Damage,
    string? Healing,
    IReadOnlyList<string> DispelTags,
    bool Ritual,
    string? NotCastable);

/// <summary>
/// A pool an NPC's item holds (design/POWERS.md "Built (stage 2c)"; <c>get_npc</c>'s ItemPools,
/// <c>get_inventory</c>'s per item): a battery, charges or a light's fuel - <c>Kind</c> as an item power names
/// it (<c>item:battery</c>, <c>item:charges</c>), its name, how much it holds now and full, and how it recharges
/// (<c>Recharge</c>: "1 every 10 min", "2 every 1 h from City grid"; null when the pool never recharges, and
/// <c>RechargeSource</c> the outside source it recharges from - null without one).
/// </summary>
public sealed record AgentItemPool(string Item, string Kind, string Name, long Current, int Max,
    string? Recharge = null, string? RechargeSource = null)
{
    /// <summary>
    /// Builds it from an item's pool as it stands (<see cref="ItemPools.Of"/>), said by <paramref name="itemName"/>,
    /// for <paramref name="npc"/>: how it recharges in words (<see cref="Every"/>; null when the pool never
    /// recharges), the source it recharges from by its id, and the source's name as the
    /// NPC carries it for the words.
    /// </summary>
    public static AgentItemPool From(string itemName, ItemPoolState pool, CharacterEdit npc)
    {
        var definition = pool.Definition;
        var source = string.IsNullOrEmpty(definition.RechargeSource) ? null : definition.RechargeSource;
        string? recharge = null;
        if (definition.Recharge == ItemPoolRecharge.OverTime && definition.RechargeAmount > 0 && definition.RechargeSeconds > 0)
        {
            recharge = Every(definition.RechargeAmount, definition.RechargeSeconds);
            if (source != null)
                recharge += $" from {npc.SourceName(source) ?? source}";
        }
        return new AgentItemPool(itemName, PowerPools.Item(definition.Kind), pool.Name, pool.Current, pool.Max,
            recharge, source);
    }

    /// <summary>
    /// A recharge rate in words, exactly (review finding 4: nothing rounded away): "1 every 10 min", "2 every 1 h 30 s".
    /// </summary>
    public static string Every(int amount, long seconds)
    {
        var parts = new List<string>();
        long h = seconds / 3600, m = seconds % 3600 / 60, s = seconds % 60;
        if (h > 0)
            parts.Add($"{h} h");
        if (m > 0)
            parts.Add($"{m} min");
        if (s > 0 || parts.Count == 0)
            parts.Add($"{s} s");
        return $"{amount} every {string.Join(" ", parts)}";
    }
}

/// <summary>
/// A power the NPC could counter now (design/POWERS.md "Built (stage 5e)"; <c>counter_power</c>): someone
/// else's cast waiting for its answer - an offer not yet answered, or a power attack whose exchange hasn't
/// resolved - or a hidden NPC's cast the GM's agent may know of. <c>Kind</c>: Offer or Attack; <c>Id</c> the
/// offer's or the exchange's. The countered cast's total isn't shown (the counter is rolled first).
/// </summary>
public sealed record AgentCounterable(string Kind, Guid Id, int CasterId, string CasterName, string PowerName,
    int TargetId, string TargetName);

/// <summary>
/// An outside source an NPC can draw on (design/POWERS.md "Built (stage 2d)"; <c>get_npc</c>'s Sources): its
/// library name, its limit at the table (<c>Max</c>; null: unlimited, decision 23's default) and how much is left
/// of it (<c>Current</c>, recharging over time worked out when read; null with no limit), whether it's cut off
/// for the NPC now (its table's outage, or the GM's cut-off for it alone), how the table's state recharges it
/// (<c>Recharge</c>: "2 every 1 h"; null when unlimited or it doesn't recharge), and what of the NPC's draws on
/// it (<c>DrawnBy</c>, as short labels: "power: &lt;power name&gt;", "item power: &lt;item name&gt; - &lt;effect
/// name&gt;", "recharge: &lt;item name&gt; &lt;pool name&gt;").
/// </summary>
public sealed record AgentSource(string Id, string Name, int? Max, int? Current, bool CutOff,
    string? Recharge = null, IReadOnlyList<string>? DrawnBy = null);

/// <summary>An instant the NPC could cast as a defense in the exchange (design/POWERS.md "Built (stage 5e)":
/// <c>defend</c> with <c>DefenseType.Power</c>), its skill and the mana it asks of any one school (0 without).</summary>
public sealed record AgentReaction(string SkillId, string Name, int AnyMana);

/// <summary>
/// A running extended action at the table (design/POWERS.md "Built (stage 8a)"; <c>get_table_state</c>'s
/// ExtendedActions). The agent acts for the GM (design/NPC_AGENT_MCP.md "7. Powers"), so it sees the GM's
/// view: the action's TV even when it's hidden from players, and the risk track with how much a failed step
/// adds. <c>StepTV</c> is the step TV now (risen for every step taken); <c>CalledCharacterId</c> is whose
/// step the GM has called for (<c>take_step</c>). <c>PowerSkillId</c>: the power a ritual was begun from.
/// </summary>
public sealed record AgentExtendedAction(
    int Id,
    string Name,
    string Kind,
    string Status,
    int TV,
    int StepTV,
    int RunningAV,
    int Risk,
    int RiskPerFailure,
    int PowerHeld,
    int SourcePowerHeld,
    IReadOnlyList<string> Skills,
    IReadOnlyList<AgentExtendedParticipant> Participants,
    int StepsTaken,
    int? CalledCharacterId,
    int? LeaderId,
    int? TargetId,
    string? TargetName,
    string? PowerSkillId);

/// <summary>One who takes part in an extended action.</summary>
public sealed record AgentExtendedParticipant(int CharacterId, string Name);

/// <summary>An attack on one of the table's NPCs that is waiting for, or going through, its defense. <c>SuggestedCover</c>:
/// the cover the battle map suggests for the NPC against it (a ranged attack's; <c>defend</c>'s default), with
/// <c>CoverNote</c> saying who is in the line of fire when that is the reason (stage 18). <c>ResistWith</c>: a resisted power
/// (powers stage 5b) the NPC resists with that attribute or skill instead of defending (<c>defend</c> rolls it, free).</summary>
public sealed record AgentPendingAttack(
    Guid InteractionId,
    int AttackerId,
    string AttackerName,
    int DefenderId,
    string DefenderName,
    string State,
    string ActionType,
    string? WeaponName,
    bool AttackerConfirmed,
    bool DefenderConfirmed,
    DateTime CreatedAt,
    string SuggestedCover = "None",
    string? CoverNote = null,
    string? ResistWith = null,
    IReadOnlyList<AgentReaction>? Reactions = null);

/// <summary>
/// Thrown when an agent asks about a character that isn't one of its table's NPCs.
/// </summary>
public sealed class AgentAccessException(string message) : Exception(message);

/// <summary>
/// What an AI agent running a table's NPCs can read: the table and its clock, the NPCs (in full),
/// the player characters (only what can be seen of them), and attacks on the NPCs.
/// Everything is scoped to one table; the MCP endpoint gets the table from the agent key.
/// </summary>
public class NpcAgentView
{
    private readonly IDataPortal<TableEdit> _tablePortal;
    private readonly IDataPortal<TableCharacterList> _characterListPortal;
    private readonly IDataPortal<CharacterEdit> _characterPortal;
    private readonly ICharacterItemDal _itemDal;
    private readonly ICharacterDal _characters;
    private readonly ITargetingInteractionManager _targeting;
    private readonly IGameTimeFormatService _timeFormat;
    private readonly RoundPhaseTracker _roundPhases;
    private readonly ISkillDal _skillDal;
    private readonly IEffectTemplateDal _templateDal;
    private readonly IMagicSchoolDal _schools;
    private readonly Map.MapQueries _map;
    private readonly PowerCounterService _counters;
    private readonly ExtendedActionService _extendedActions;
    private readonly ILogger<NpcAgentView>? _logger;

    private readonly NpcPlanBook _plans;

    public NpcAgentView(
        IDataPortal<TableEdit> tablePortal,
        IDataPortal<TableCharacterList> characterListPortal,
        IDataPortal<CharacterEdit> characterPortal,
        ICharacterItemDal itemDal,
        ICharacterDal characters,
        ITargetingInteractionManager targeting,
        IGameTimeFormatService timeFormat,
        RoundPhaseTracker roundPhases,
        ISkillDal skillDal,
        IEffectTemplateDal templateDal,
        Threa.Dal.IMagicSchoolDal schools,
        Map.MapQueries map,
        PowerCounterService counters,
        ExtendedActionService extendedActions,
        NpcPlanBook plans,
        ILogger<NpcAgentView>? logger = null)
    {
        _tablePortal = tablePortal;
        _characterListPortal = characterListPortal;
        _characterPortal = characterPortal;
        _itemDal = itemDal;
        _characters = characters;
        _targeting = targeting;
        _timeFormat = timeFormat;
        _roundPhases = roundPhases;
        _skillDal = skillDal;
        _templateDal = templateDal;
        _schools = schools;
        _map = map;
        _counters = counters;
        _extendedActions = extendedActions;
        _plans = plans;
        _logger = logger;
    }

    /// <summary>The table, its clock, its NPCs and player characters, and its running extended actions.</summary>
    public async Task<AgentTableState> GetTableStateAsync(Guid tableId)
    {
        var table = await _tablePortal.FetchAsync(tableId);
        var characters = await _characterListPortal.FetchAsync(tableId);
        var npcs = characters.Where(c => c.IsNpc).ToList();
        // The table's running extended actions, the GM's view (the agent acts for the GM, design/NPC_AGENT_MCP.md
        // "7. Powers"): the hidden TV and the risk included
        var actions = await _extendedActions.GetForTableAsync(tableId);

        return new AgentTableState(
            table.Id,
            table.Name,
            table.StatusDisplay,
            table.IsInCombat,
            table.CurrentRound,
            table.CurrentTimeSeconds,
            _timeFormat.FormatFull(table.CurrentTimeSeconds),
            npcs.Select(Summarize).ToList(),
            characters.Where(c => !c.IsNpc)
                .Select(c => new AgentPlayerCharacter(c.CharacterId, c.CharacterName, c.Species,
                    c.WoundCount, c.TotalWounds, c.IsDead, c.IsPassedOut,
                    // Finding 4: the "can't act" flag, from the stored state (the exact pools stay the
                    // player's secret: only the flag anyone at the table could see)
                    CharacterEdit.CannotActReasonFor(c.CharacterName, c.IsDead, c.IsPassedOut, c.FatValue, c.VitValue) is null))
                .ToList(),
            PendingAttacks(npcs.Where(c => c.AgentControlled)).Count(),
            table.IsInCombat ? Timeline(_roundPhases.Get(tableId, table.CurrentRound), characters) : null,
            actions.Select(ToAgentExtendedAction).ToList());
    }

    private static AgentExtendedAction ToAgentExtendedAction(ExtendedAction action)
    {
        return new AgentExtendedAction(
            action.Id,
            action.Name,
            action.Kind.ToString(),
            action.Status.ToString(),
            action.TV,
            ExtendedActions.StepTVNow(action),
            action.RunningAV,
            action.Risk,
            action.RiskPerFailure,
            action.PowerHeld,
            action.SourcePowerHeld,
            action.Skills,
            action.Participants.Select(p => new AgentExtendedParticipant(p.CharacterId, p.Name)).ToList(),
            action.Steps.Count,
            action.CalledCharacterId,
            action.LeaderId,
            action.TargetId,
            action.TargetName,
            action.PowerSkillId);
    }

    private static AgentRoundTimeline Timeline(RoundPhaseState state, TableCharacterList characters)
    {
        // ASCII minus for agents: "P-2"
        static string? Phase(int? p) => p is { } v ? RoundPhaseState.FormatPhase(v).Replace('−', '-') : null;
        string Name(int id) => characters.FirstOrDefault(c => c.CharacterId == id)?.CharacterName ?? $"#{id}";
        var npcIds = characters.Where(c => c.IsNpc).Select(c => c.CharacterId).ToHashSet();

        return new AgentRoundTimeline(
            state.Stage.ToString(),
            state.Describe().Replace('−', '-'),
            Phase(state.CurrentPhase),
            Phase(state.NextPhase),
            Phase(state.CallPhase),
            state.DeclaredCharacterIds.Where(npcIds.Contains).ToList(),
            state.Schedule.Select(s => new AgentPhaseSlot(Phase(s.Phase)!, s.CharacterId, Name(s.CharacterId), s.Kind.ToString())).ToList());
    }

    /// <summary>
    /// One NPC's full sheet: attributes, skills with ability scores, equipped items, active effects, its powers
    /// (design/POWERS.md "Built (stage 12)"), the pools its items hold and the powers it could counter now, and
    /// the GM's notes: <c>Aliases</c>, <c>Notes</c> (the GM's session notes) and <c>TemplateNotes</c> (its own, or
    /// its source template's for an NPC spawned from one - the spawner clears them on spawn).
    /// </summary>
    /// <exception cref="AgentAccessException">The character isn't an NPC at this table.</exception>
    public async Task<AgentNpcDetail> GetNpcAsync(Guid tableId, int characterId)
    {
        var info = await GetNpcInfoAsync(tableId, characterId);
        var npc = await _characterPortal.FetchAsync(characterId);
        var equipped = await _itemDal.GetEquippedItemsWithTemplatesAsync(characterId);
        // Task C finding 8: the NPC's items are read once and shared by the pools and the sources below,
        // and the loaded character stands where CounterableAsync would fetch it again
        var items = await _itemDal.GetCharacterItemsAsync(characterId);

        return new AgentNpcDetail(
            Summarize(info),
            npc.DamageClass,
            string.IsNullOrWhiteSpace(npc.Description) ? null : npc.Description,
            npc.AttributeList.Select(a => new AgentAttribute(a.Name, a.Value)).ToList(),
            npc.Skills
                .OrderBy(s => s.Category.ToString()).ThenBy(s => s.Name)
                .Select(s => new AgentSkill(s.Id, s.Name, s.Level, s.AbilityScore, s.Category.ToString(),
                    SkillCheckContext.TakesRoundsOf(npc, s.Id, s.Name)))
                .ToList(),
            equipped.Select(ToAgentItem).ToList(),
            npc.Effects
                .Where(e => e.IsActive)
                .Select(e => new AgentEffect(e.Name, e.EffectType.ToString(), NullIfBlank(e.Description), NullIfBlank(e.Location),
                    Powers.PowerSuppression.SuppressionReason(npc, e)))
                .ToList(),
            Effects.Behaviors.CombatStanceBehavior.GetStance(npc).ToString(),
            npc.LastConcentrationCheck is { Length: > 0 } check
                ? npc.LastConcentrationCheckAt is { } at ? $"{check} (at {_timeFormat.FormatFull(at)})" : check
                : null,
            Reference.SpeciesSizes.Name(npc.SpeciesSize),
            npc.Pools.Select(p => new AgentPowerPool(p.Kind, p.Name, p.Current, p.Max)).ToList(),
            await BuildPowersAsync(npc),
            await BuildItemPoolsAsync(npc, items),
            (await _counters.CounterableAsync(npc))
                .Select(c => new AgentCounterable(c.Kind.ToString(), c.Id, c.CasterId, c.CasterName,
                    c.PowerName, c.TargetId, c.TargetName))
                .ToList(),
            await BuildSourcesAsync(npc, items),
            NullIfBlank(npc.Aliases),
            NullIfBlank(npc.Notes),
            await TemplateNotesAsync(npc));
    }

    // The GM's "tactics, spawn conditions" notes (design/NPC_AGENT_MCP.md): the NPC's own TemplateNotes; for an
    // NPC spawned from a template (NpcSpawner clears TemplateNotes on spawn and keeps SourceTemplateId), the
    // source template's. A deleted template or a read failing just gives null: the sheet is the agent's to read,
    // and a note missing never fails it
    private async Task<string?> TemplateNotesAsync(CharacterEdit npc)
    {
        if (!string.IsNullOrWhiteSpace(npc.TemplateNotes))
            return npc.TemplateNotes;
        if (npc.SourceTemplateId is not { } templateId)
            return null;
        try
        {
            return NullIfBlank((await _characters.GetCharacterAsync(templateId)).TemplateNotes);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger?.LogWarning(ex, "Reading the source template {TemplateId} of NPC {NpcId} failed: its TemplateNotes are left out",
                templateId, npc.Id);
            return null;
        }
    }

    // The NPC's powers (PowerCasting.Powers), as the Magic tab lists them, each with why it can't be cast now
    private async Task<IReadOnlyList<AgentPower>> BuildPowersAsync(CharacterEdit npc)
    {
        var powers = PowerCasting.Powers(npc);
        var result = new List<AgentPower>();
        // Decision 51 (stage 10c): the schools' colors' damage types, for the powers that deal damage and ask
        // mana of any one school - read once before the loop, and only when some power needs it;
        // only the active schools are listed. A read failing leaves the powers without their any-school
        // colors (every power's damage type stands as its own): the sheet is the agent's to read, and the
        // schools' read failing never fails it
        List<MagicSchoolDefinition>? schools = null;
        if (powers.Any(p => !string.IsNullOrWhiteSpace(p.Power.Outcome.DamageType) && PowerCasting.AnyManaAmount(p.Power) > 0))
        {
            try
            {
                schools = (await _schools.GetAllSchoolsAsync()).Where(s => s.IsActive).ToList();
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger?.LogWarning(ex, "The schools couldn't be read for {Npc}'s powers: the powers' any-school colors are left out",
                    npc.Name);
            }
        }
        foreach (var power in powers)
        {
            var settings = power.Power;
            string? effect = null;
            if (settings.Outcome.EffectTemplateId is { } templateId)
                effect = await _templateDal.GetTemplateAsync(templateId) is { IsActive: true } template
                    ? template.Name
                    : "(deleted)";
            string? damage = settings.Outcome.DamageType == null
                ? null
                : settings.Outcome.BaseDamage > 0
                    ? $"{settings.Outcome.DamageType}, {settings.Outcome.BaseDamage} base"
                    : settings.Outcome.DamageType;
            // Decision 51 (stage 10c): what each school's color gives the damage of a power that asks mana of any
            // one school and deals damage - the color's damage type when it sets one, the power's own otherwise
            // (the schools read once above)
            IReadOnlyList<string>? anySchoolDamage = null;
            if (schools != null && !string.IsNullOrWhiteSpace(settings.Outcome.DamageType) && PowerCasting.AnyManaAmount(settings) > 0)
            {
                // Only the schools this caster could pay the mana:any cost from (the same list
                // the any-school choice offers, PowerCasting.AnySchoolPools) - a school whose pool can't hold what
                // it would pay is not a choice, so its color says nothing here. Null when no such school sets a
                // damage type: the color paid sets nothing, and an empty list would say there
                // is nothing to say
                var payable = PowerCasting
                    .AnySchoolPools(npc, AnySchoolPayment.For(settings, new CastRequest { SkillId = power.Skill.Id }))
                    .Select(p => p.SchoolId)
                    .Where(id => id != null)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                var colors = schools
                    .Where(s => !string.IsNullOrWhiteSpace(s.DamageType) && payable.Contains(s.Id))
                    .OrderBy(s => s.DisplayOrder)
                    .Select(s => $"{s.Name} — {s.DamageType!.Trim()} damage")
                    .ToList();
                anySchoolDamage = colors.Count == 0 ? null : colors;
            }
            string? healing = settings.Outcome.Healing switch
            {
                PowerHealing.AtOnceBySV => "heals by its SV, at once",
                PowerHealing.LikeMedical => "heals like medical treatment (a concentration)",
                _ => null
            };
            result.Add(new AgentPower(
                power.Skill.Id,
                power.Name,
                power.Skill.Level,
                power.Skill.Category.ToString(),
                settings.Tags,
                // Review finding 9: the schools the agent picks powers by - its mana costs' schools, as ids
                // (the part after "mana:" in its PowerPools' Kind); {M} draws on any school, so it names none
                settings.PoolCosts.Where(c => c.Amount > 0)
                    .Select(c => PowerPools.SchoolOf(c.Pool))
                    .Where(id => id != null && id != PowerPools.AnySchoolId)
                    .Distinct()
                    .Select(id => id!)
                    .ToList(),
                anySchoolDamage,
                PowerCasting.DescribeCost(npc, settings),
                // Task C finding 7: the TV is the number a fixed-TV check is against; a check against the
                // target's defense or resistance has no fixed TV of its own (the Check says it in words)
                settings.Check.Kind == PowerCheckKind.FixedTV ? settings.Check.TV : null,
                PowerCasting.DescribeCheck(settings),
                settings.Speed == PowerSpeed.Instant ? "Instant (a reaction: a defense, a counter)" : "Sorcery",
                power.TakesRounds,
                settings.Delivery.Kind.ToString(),
                PowerCasting.DescribeReach(settings),
                effect,
                damage,
                healing,
                settings.Outcome.DispelTags,
                PowerCasting.IsRitual(settings),
                NotCastableNow(npc, power)));
        }
        return result;
    }

    // Why the power can't be cast now, as the Magic tab's list and cast screen say it (design/POWERS.md
    // "Built (stage 11)" and "Built (stage 12)"), or null when it can: a power not built for this path yet,
    // suppression on the character, pools or sources it can't pay, blocked requirements. A ritual's begin is
    // never refused for its pools (each step's costs are the stepper's own); its suppression is what stops it.
    private static string? NotCastableNow(CharacterEdit npc, CastablePower power)
    {
        var settings = power.Power;
        if (PowerCasting.IsRitual(settings))
            return PowerSuppression.Refusal(npc, power.Name, settings, sourceId => npc.SourceName(sourceId));
        var request = new CastRequest { SkillId = power.Skill.Id };
        var targetIsCaster = settings.Delivery.Kind == PowerDeliveryKind.Self;
        return PowerCasting.Refusal(npc, power, request, targetIsCaster,
            (sourceId, amount) => npc.SourceSpendRefusal(sourceId, npc.SourceName(sourceId) ?? sourceId, amount),
            sourceId => npc.SourceName(sourceId));
    }

    // The outside sources the NPC can draw on (design/POWERS.md "Built (stage 2d)"): the ones its powers' costs,
    // its items' powers' costs and its items' pools' recharge name, as they stand at its table for it (its own
    // cut-offs included), each with what of the NPC's draws on it (DrawnBy: its own powers, then its items'
    // powers, then its items' pools' recharge)
    private async Task<IReadOnlyList<AgentSource>> BuildSourcesAsync(CharacterEdit npc, List<CharacterItem> items)
    {
        var ids = new List<string>();
        var drawnBy = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        void Draw(string id, string label)
        {
            if (!ids.Contains(id))
                ids.Add(id);
            if (!drawnBy.TryGetValue(id, out var labels))
                drawnBy[id] = labels = [];
            if (!labels.Contains(label))
                labels.Add(label);
        }
        foreach (var power in PowerCasting.Powers(npc))
            foreach (var cost in power.Power.PoolCosts)
                if (PowerPools.SourceOf(cost.Pool) is { } id)
                    Draw(id, $"power: {power.Name}");
        foreach (var item in items)
            foreach (var effect in item.Template?.Effects ?? [])
                if (effect.IsActive && effect.Power != null)
                    foreach (var cost in effect.Power.PoolCosts)
                        if (PowerPools.SourceOf(cost.Pool) is { } id)
                            Draw(id, $"item power: {ItemName(item)} - {effect.Name}");
        foreach (var item in items)
            foreach (var pool in item.Template?.Pools ?? [])
                if (!string.IsNullOrEmpty(pool.RechargeSource))
                    Draw(pool.RechargeSource, $"recharge: {ItemName(item)} {ItemPoolKinds.Describe(pool.Kind)}");

        var now = npc.CurrentGameTimeSeconds;
        return ids.Select(id =>
        {
            var state = npc.TableSource(id);
            // The table's state recharge in words (null: unlimited, or it doesn't recharge)
            string? recharge = state?.Max != null && state.RechargeAmount > 0 && state.RechargeSeconds > 0
                ? AgentItemPool.Every(state.RechargeAmount, state.RechargeSeconds)
                : null;
            return new AgentSource(id, npc.SourceName(id) ?? id, state?.Max, PowerSources.Current(state, now),
                npc.IsCutOffFrom(id), recharge, drawnBy.GetValueOrDefault(id));
        }).ToList();
    }

    // The pools the NPC's items hold (design/POWERS.md "Built (stage 2c)"), equipped first; the items are
    // read once by get_npc and passed in (task C finding 8)
    private async Task<IReadOnlyList<AgentItemPool>> BuildItemPoolsAsync(CharacterEdit npc, List<CharacterItem> items)
    {
        return items
            .OrderByDescending(i => i.IsEquipped)
            .SelectMany(i => ItemPools.Of(i, i.Template, npc)
                .Select(p => AgentItemPool.From(ItemName(i), p, npc)))
            .ToList();
    }

    /// <summary>
    /// Attacks on the table's NPCs that haven't finished: waiting for the NPC's defense, or for
    /// either side to confirm. Oldest first.
    /// </summary>
    public async Task<IReadOnlyList<AgentPendingAttack>> GetPendingAttacksAsync(Guid tableId)
    {
        var characters = await _characterListPortal.FetchAsync(tableId);
        var result = new List<AgentPendingAttack>();
        // A GM-run NPC (AgentControlled false) is not the agent's: the GM answers for it, so its
        // attacks are left out of the agent's list (design/NPC_AGENT_MCP.md "NPC generation")
        foreach (var i in PendingAttacks(characters.Where(c => c.IsNpc && c.AgentControlled)).OrderBy(i => i.CreatedAt))
        {
            // Powers stage 5e (design/POWERS.md "Built (stage 12)"): the instants the NPC could cast as the
            // defense (defend with the instant), when that defense is available against this attack
            IReadOnlyList<AgentReaction>? reactions = null;
            try
            {
                reactions = await DefendReactionsAsync(tableId, i);
            }
            catch (Exception ex) when (Gone.IsGone(ex))
            {
                // Review finding 5: the NPC is gone (deleted since the table was read; the data portal wraps
                // the fetch's failures, so the NotFoundException comes under them - the shared helper): there
                // is nothing for its agent to defend, so its attack is left out rather than breaking the list
                continue;
            }
            catch (Exception ex)
            {
                // Task C finding 4: one attack's reaction read failing for any other reason doesn't fail the
                // whole get_pending_attacks: the attack is listed without its reactions, and the failure is logged
                _logger?.LogWarning(ex, "Reading the defense reactions of the attack on NPC {DefenderId} at table {TableId} failed; listing the attack without them",
                    i.DefenderId, tableId);
            }
            result.Add(new AgentPendingAttack(
                i.InteractionId,
                i.AttackerId,
                i.AttackerName,
                i.DefenderId,
                i.DefenderName,
                i.State.ToString(),
                i.AttackerData.ActionType.ToString(),
                i.AttackerData.WeaponName,
                i.AttackerConfirmed,
                i.DefenderConfirmed,
                i.CreatedAt,
                // Stage 18: the cover the map suggests against it (`defend`'s default), and why when it is people in the way
                Map.MapTargeting.DefenderCover(i.AttackerData).ToString(),
                Map.MapTargeting.DefenderCoverNote(i.AttackerData) is { Length: > 0 } note ? note : null,
                // Powers stage 5b: a resisted power is rolled against what the NPC resists with, not defended
                i.AttackerData.PowerAttack?.ResistWith,
                reactions));
        }
        return result;
    }

    // The NPC's instants it could defend with, null when the defense isn't available (an attacker it can't see:
    // passive only; a medical action; no AP or FAT for it)
    private async Task<IReadOnlyList<AgentReaction>?> DefendReactionsAsync(Guid tableId, TargetingInteraction interaction)
    {
        var npc = await _characterPortal.FetchAsync(interaction.DefenderId);
        var options = await DefenseOptions.ForCharacterAsync(npc, _itemDal, _skillDal);
        options = options.AgainstUnseenAttacker(
            await _map.AttackerUnseenAsync(tableId, interaction.DefenderId, interaction.AttackerId));
        return options.GetAvailable(interaction.AttackerData.ActionType).Contains(DefenseType.Power)
            ? options.Reactions.Select(r => new AgentReaction(r.SkillId, r.Name, r.AnyMana)).ToList()
            : null;
    }

    /// <summary>
    /// What can be seen of a player character at the table: appearance, visible wounds, and the
    /// gear in their equipment slots (implants excluded).
    /// </summary>
    /// <exception cref="AgentAccessException">The character isn't a player character at this table.</exception>
    public async Task<AgentObservedCharacter> ObservePlayerCharacterAsync(Guid tableId, int characterId)
    {
        var characters = await _characterListPortal.FetchAsync(tableId);
        var info = characters.FirstOrDefault(c => c.CharacterId == characterId && !c.IsNpc)
            ?? throw new AgentAccessException($"Character {characterId} is not a player character at this table.");

        var pc = await _characterPortal.FetchAsync(characterId);
        var equipped = await _itemDal.GetEquippedItemsWithTemplatesAsync(characterId);

        return new AgentObservedCharacter(
            info.CharacterId,
            pc.Name,
            pc.Species,
            NullIfBlank(pc.Height),
            NullIfBlank(pc.Weight),
            NullIfBlank(pc.SkinDescription),
            NullIfBlank(pc.HairDescription),
            NullIfBlank(pc.Description),
            NullIfBlank(pc.ImageUrl),
            info.WoundCount,
            info.TotalWounds,
            NullIfBlank(info.WoundSummary),
            // Finding 4: dead, down and unable to act - what anyone at the table could see, not the
            // character's sheet (the pools stay theirs)
            pc.IsDead,
            pc.IsPassedOut,
            pc.CanAct,
            equipped
                .Where(i => IsVisibleSlot(i.EquippedSlot))
                .Select(ToAgentItem)
                .ToList());
    }

    /// <summary>Worn or held: a body slot, not an implant (implant slots start at 100).</summary>
    private static bool IsVisibleSlot(Threa.Dal.Dto.EquipmentSlot slot) =>
        slot != Threa.Dal.Dto.EquipmentSlot.None && (int)slot < 100;

    private static string ItemName(CharacterItem i) => i.CustomName ?? i.Template?.Name ?? "(unknown item)";

    private static AgentItem ToAgentItem(Threa.Dal.Dto.CharacterItem i) => new(
        ItemName(i),
        i.EquippedSlot.ToString(),
        i.Template?.ItemType.ToString() ?? "",
        i.Template?.DamageType);

    private async Task<TableCharacterInfo> GetNpcInfoAsync(Guid tableId, int characterId)
    {
        var characters = await _characterListPortal.FetchAsync(tableId);
        return characters.FirstOrDefault(c => c.CharacterId == characterId && c.IsNpc)
            ?? throw new AgentAccessException($"Character {characterId} is not an NPC at this table.");
    }

    private IEnumerable<TargetingInteraction> PendingAttacks(IEnumerable<TableCharacterInfo> npcs) =>
        npcs.SelectMany(n => _targeting.GetPendingInteractionsForDefender(n.CharacterId))
            .Where(i => i.State != TargetingState.Resolved && i.State != TargetingState.Cancelled);

    private AgentNpcSummary Summarize(TableCharacterInfo c) => new(
        c.CharacterId,
        c.CharacterName,
        c.Species,
        c.Disposition.ToString(),
        c.VisibleToPlayers,
        new AgentPool(c.FatValue, c.FatMax, c.FatPendingDamage, c.FatPendingHealing),
        new AgentPool(c.VitValue, c.VitMax, c.VitPendingDamage, c.VitPendingHealing),
        c.ActionPoints,
        c.ActionPointMax,
        c.WoundCount,
        c.TotalWounds,
        NullIfBlank(c.WoundSummary),
        NullIfBlank(c.EffectSummary),
        c.IsConcentrating ? c.ConcentrationName : null,
        c.IsDead,
        c.IsPassedOut,
        SideOf(c.Disposition),
        c.AgentControlled,
        _plans.For(c.TableId, c.CharacterId)?.Goal);

    private static string? NullIfBlank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;

    // What the disposition means for the fight (design/NPC_DISPOSITION.md): the agent plays the side
    private static string SideOf(Threa.Dal.Dto.NpcDisposition disposition) => disposition switch
    {
        Threa.Dal.Dto.NpcDisposition.Friendly => "Party",
        Threa.Dal.Dto.NpcDisposition.Neutral => "None",
        _ => "Against party"
    };
}
