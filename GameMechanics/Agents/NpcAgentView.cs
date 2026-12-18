using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Csla;
using GameMechanics.GamePlay;
using GameMechanics.Messaging;
using GameMechanics.Time;
using Threa.Dal;

namespace GameMechanics.Agents;

/// <summary>A FAT or VIT pool.</summary>
public sealed record AgentPool(int Value, int Max, int PendingDamage, int PendingHealing);

/// <summary>An NPC at the table, as the agent running it sees it.</summary>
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
    int WoundCount,
    string? Wounds,
    string? Effects,
    string? Concentrating,
    bool IsDead = false);

/// <summary>
/// A player character at the table, in brief. <see cref="AgentObservedCharacter"/> has what can be
/// seen of them.
/// </summary>
public sealed record AgentPlayerCharacter(int Id, string Name, string Species, int WoundCount);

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
    int WoundCount,
    string? Wounds,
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
    AgentRoundTimeline? Timeline);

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
/// (Tiny +2, Small +1, Large -1, Huge -2) and its token's footprint (0.5, 0.75, 1, 2, 3 m) unless the GM sized it.</summary>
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
    IReadOnlyList<AgentPowerPool>? PowerPools = null);

/// <summary>One of an NPC's power pools (design/POWERS.md stage 2; FAT and VIT are <see cref="AgentPool"/>): a school's mana (<c>Kind</c> "mana:fire"), how much is in it and its max.</summary>
public sealed record AgentPowerPool(string Kind, string Name, int Current, int Max);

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
    string? ResistWith = null);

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
    private readonly ITargetingInteractionManager _targeting;
    private readonly IGameTimeFormatService _timeFormat;
    private readonly RoundPhaseTracker _roundPhases;

    public NpcAgentView(
        IDataPortal<TableEdit> tablePortal,
        IDataPortal<TableCharacterList> characterListPortal,
        IDataPortal<CharacterEdit> characterPortal,
        ICharacterItemDal itemDal,
        ITargetingInteractionManager targeting,
        IGameTimeFormatService timeFormat,
        RoundPhaseTracker roundPhases)
    {
        _tablePortal = tablePortal;
        _characterListPortal = characterListPortal;
        _characterPortal = characterPortal;
        _itemDal = itemDal;
        _targeting = targeting;
        _timeFormat = timeFormat;
        _roundPhases = roundPhases;
    }

    /// <summary>The table, its clock, its NPCs and player characters.</summary>
    public async Task<AgentTableState> GetTableStateAsync(Guid tableId)
    {
        var table = await _tablePortal.FetchAsync(tableId);
        var characters = await _characterListPortal.FetchAsync(tableId);
        var npcs = characters.Where(c => c.IsNpc).ToList();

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
                .Select(c => new AgentPlayerCharacter(c.CharacterId, c.CharacterName, c.Species, c.WoundCount))
                .ToList(),
            PendingAttacks(npcs).Count(),
            table.IsInCombat ? Timeline(_roundPhases.Get(tableId, table.CurrentRound), characters) : null);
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
    /// One NPC's full sheet: attributes, skills with ability scores, equipped items, active effects.
    /// </summary>
    /// <exception cref="AgentAccessException">The character isn't an NPC at this table.</exception>
    public async Task<AgentNpcDetail> GetNpcAsync(Guid tableId, int characterId)
    {
        var info = await GetNpcInfoAsync(tableId, characterId);
        var npc = await _characterPortal.FetchAsync(characterId);
        var equipped = await _itemDal.GetEquippedItemsWithTemplatesAsync(characterId);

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
            npc.Pools.Select(p => new AgentPowerPool(p.Kind, p.Name, p.Current, p.Max)).ToList());
    }

    /// <summary>
    /// Attacks on the table's NPCs that haven't finished: waiting for the NPC's defense, or for
    /// either side to confirm. Oldest first.
    /// </summary>
    public async Task<IReadOnlyList<AgentPendingAttack>> GetPendingAttacksAsync(Guid tableId)
    {
        var characters = await _characterListPortal.FetchAsync(tableId);
        return PendingAttacks(characters.Where(c => c.IsNpc))
            .OrderBy(i => i.CreatedAt)
            .Select(i => new AgentPendingAttack(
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
                i.AttackerData.PowerAttack?.ResistWith))
            .ToList();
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
            NullIfBlank(info.WoundSummary),
            equipped
                .Where(i => IsVisibleSlot(i.EquippedSlot))
                .Select(ToAgentItem)
                .ToList());
    }

    /// <summary>Worn or held: a body slot, not an implant (implant slots start at 100).</summary>
    private static bool IsVisibleSlot(Threa.Dal.Dto.EquipmentSlot slot) =>
        slot != Threa.Dal.Dto.EquipmentSlot.None && (int)slot < 100;

    private static AgentItem ToAgentItem(Threa.Dal.Dto.CharacterItem i) => new(
        i.CustomName ?? i.Template?.Name ?? "(unknown item)",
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

    private static AgentNpcSummary Summarize(TableCharacterInfo c) => new(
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
        NullIfBlank(c.WoundSummary),
        NullIfBlank(c.EffectSummary),
        c.IsConcentrating ? c.ConcentrationName : null,
        c.IsDead);

    private static string? NullIfBlank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;
}
