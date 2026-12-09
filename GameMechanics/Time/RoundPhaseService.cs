using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Csla;
using GameMechanics.GamePlay;
using GameMechanics.Messaging;

namespace GameMechanics.Time;

/// <summary>
/// The GM's control of a round's timeline, and characters' declarations, independent of any UI
/// (design/TIME_SYSTEM.md, "The Round Timeline"). The GM calls for buy-backs, plays the phases
/// from the earliest bought-back one through P, calls for buy-forwards before each later phase,
/// and ends the round. Closing a call charges what was bought and logs who acts where.
/// </summary>
/// <remarks>
/// Nothing stops a character acting outside their phase: the GM runs the table, so the app shows
/// everyone the current phase and who is in it, and leaves the rest to the GM.
/// </remarks>
public class RoundPhaseService
{
    private readonly RoundPhaseTracker _tracker;
    private readonly IDataPortal<TableEdit> _tablePortal;
    private readonly IDataPortal<TableCharacterList> _characterListPortal;
    private readonly IDataPortal<CharacterEdit> _characterPortal;
    private readonly TableTimeService _tableTime;
    private readonly ITimeEventPublisher _publisher;
    private readonly IActivityLogService _activityLog;
    private readonly Threa.Dal.IUnitOfWork _unitOfWork;

    public RoundPhaseService(
        RoundPhaseTracker tracker,
        IDataPortal<TableEdit> tablePortal,
        IDataPortal<TableCharacterList> characterListPortal,
        IDataPortal<CharacterEdit> characterPortal,
        TableTimeService tableTime,
        ITimeEventPublisher publisher,
        IActivityLogService activityLog,
        Threa.Dal.IUnitOfWork unitOfWork)
    {
        _unitOfWork = unitOfWork;
        _tracker = tracker;
        _tablePortal = tablePortal;
        _characterListPortal = characterListPortal;
        _characterPortal = characterPortal;
        _tableTime = tableTime;
        _publisher = publisher;
        _activityLog = activityLog;
    }

    /// <summary>The table's timeline, or null when the table isn't in combat.</summary>
    public async Task<RoundPhaseState?> GetAsync(Guid tableId)
    {
        var table = await _tablePortal.FetchAsync(tableId);
        return table.IsInCombat ? _tracker.Get(tableId, table.CurrentRound) : null;
    }

    #region GM

    /// <summary>GM: opens phase 0, where everyone declares at once how far they buy back.</summary>
    public Task<RoundPhaseResult> CallForBuyBacksAsync(Guid tableId, string source = TableTimeService.GmSource) =>
        GmStepAsync(tableId, source, round => _tracker.CallForBuyBacks(tableId, round),
            _ => "Phase 0: declare buy-backs");

    /// <summary>GM: closes phase 0, charges the buy-backs and reveals them.</summary>
    public async Task<RoundPhaseResult> CloseBuyBacksAsync(Guid tableId, string source = TableTimeService.GmSource)
    {
        var (table, error) = await FetchInCombatAsync(tableId);
        if (error != null)
            return error;

        var result = _tracker.CloseBuyBacks(tableId, table!.CurrentRound);
        if (!result.Succeeded)
            return result;

        var names = await GetNamesAsync(tableId);
        var charged = await ChargeAsync(tableId, table.CurrentRound, source, names,
            result.Value.Select(d => (d.CharacterId, -d.Phases, d.Phases, d.CostType)));

        var state = _tracker.Get(tableId, table.CurrentRound);
        var bought = state.Schedule.Where(s => s.Kind == PhaseSlotKind.BoughtBack)
            .Select(s => $"{names.Describe(s.CharacterId)} at {RoundPhaseState.FormatPhase(s.Phase)}")
            .ToList();
        Log(tableId, bought.Count == 0
            ? "Buy-backs closed: nobody bought back"
            : $"Buy-backs closed: {string.Join(", ", bought)}", source);

        await PublishChargedAsync(tableId, charged);
        return new RoundPhaseResult(state, null);
    }

    /// <summary>GM: plays the next phase: the next bought-back phase, then P, then a phase
    /// called with <see cref="CallForBuyForwardsAsync"/>.</summary>
    public async Task<RoundPhaseResult> PlayNextPhaseAsync(Guid tableId, string source = TableTimeService.GmSource)
    {
        var names = await GetNamesAsync(tableId);
        return await GmStepAsync(tableId, source, round => _tracker.PlayNextPhase(tableId, round), state =>
        {
            int phase = state.CurrentPhase!.Value;
            var acting = state.InPhase(phase).Select(s => names.Describe(s.CharacterId)).ToList();
            return phase == 0
                ? "Primary phase P: everyone may take their regular action"
                : $"Phase {RoundPhaseState.FormatPhase(phase)}: {string.Join(", ", acting)}";
        });
    }

    /// <summary>GM: after P (or a later phase), asks who acts in the next phase.</summary>
    public Task<RoundPhaseResult> CallForBuyForwardsAsync(Guid tableId, string source = TableTimeService.GmSource) =>
        GmStepAsync(tableId, source, round => _tracker.CallForBuyForwards(tableId, round),
            state => $"Who acts in {RoundPhaseState.FormatPhase(state.CallPhase!.Value)}? Declare now");

    /// <summary>GM: closes a buy-forward call, charges the extra actions and reveals who acts.</summary>
    public async Task<RoundPhaseResult> CloseBuyForwardsAsync(Guid tableId, string source = TableTimeService.GmSource)
    {
        var (table, error) = await FetchInCombatAsync(tableId);
        if (error != null)
            return error;

        int phase = _tracker.Get(tableId, table!.CurrentRound).CallPhase ?? 0;
        var result = _tracker.CloseBuyForwards(tableId, table.CurrentRound);
        if (!result.Succeeded)
            return result;

        var names = await GetNamesAsync(tableId);
        var charged = await ChargeAsync(tableId, table.CurrentRound, source, names,
            result.Value.Select(d => (d.CharacterId, phase, 1, d.CostType)));

        var state = _tracker.Get(tableId, table.CurrentRound);
        var acting = state.InPhase(phase)
            .Select(s => $"{names.Describe(s.CharacterId)} ({(s.Kind == PhaseSlotKind.Held ? "held" : "extra")})")
            .ToList();
        Log(tableId, acting.Count == 0
            ? $"Nobody acts in {RoundPhaseState.FormatPhase(phase)}"
            : $"{RoundPhaseState.FormatPhase(phase)}: {string.Join(", ", acting)}", source);

        await PublishChargedAsync(tableId, charged);
        return new RoundPhaseResult(state, null);
    }

    /// <summary>GM: ends the round: end-of-round processing on every character (through
    /// <see cref="TableTimeService.AdvanceRoundsAsync"/>), and the next round's timeline starts.</summary>
    public Task<TableTimeResult> EndRoundAsync(Guid tableId, string source = TableTimeService.GmSource) =>
        _tableTime.AdvanceRoundsAsync(tableId, 1, source);

    #endregion

    #region Declarations

    /// <summary>
    /// A character's phase 0 declaration: buy back <paramref name="phases"/> phases (0 = don't).
    /// The character must be at the table and able to pay, keeping enough for the action.
    /// Declarations stay hidden until the GM closes phase 0.
    /// </summary>
    public async Task<RoundPhaseResult> DeclareBuyBackAsync(Guid tableId, int characterId, int phases, ActionCostType costType)
    {
        var check = await CheckBuyBackAsync(tableId, characterId, phases, costType);
        if (!check.Succeeded)
            return check;
        return _tracker.DeclareBuyBack(tableId, check.State.Round, new BuyBackDeclaration(characterId, phases, costType));
    }

    /// <summary>
    /// Whether <see cref="DeclareBuyBackAsync"/> would accept this declaration now, without
    /// making it (an NPC agent's proposal is checked before the GM sees it).
    /// </summary>
    public async Task<RoundPhaseResult> CheckBuyBackAsync(Guid tableId, int characterId, int phases, ActionCostType costType)
    {
        var (table, error) = await FetchInCombatAsync(tableId);
        if (error != null)
            return error;
        var state = _tracker.Get(tableId, table!.CurrentRound);
        if (state.Stage != RoundStage.BuyBackCall)
            return new RoundPhaseResult(state, "Buy-backs aren't being called.");
        if (phases < 0)
            return new RoundPhaseResult(state, "Phases bought back can't be negative.");

        var (character, notAtTable) = await FetchAtTableAsync(tableId, characterId, state);
        if (notAtTable != null)
            return notAtTable;

        if (phases > 0 && character!.CannotActReason is { } cannotAct)
            return new RoundPhaseResult(state, $"{cannotAct}.");
        int max = RoundPhaseCosts.MaxBuyBack(character!, costType);
        if (phases > max)
            return new RoundPhaseResult(state, max == 0
                ? Combat.FullRoundActions.HeldRefusal(character!) ?? $"{character!.Name} can't afford to buy back any phases."
                : $"{character!.Name} can buy back at most {max} phase{(max == 1 ? "" : "s")}.");

        return new RoundPhaseResult(state, null);
    }

    /// <summary>
    /// A character's declaration in a buy-forward call: act in the called phase with their held
    /// regular action (free, once a round), or with an extra action (1 AP + 1 FAT, or 2 AP).
    /// Hidden until the GM closes the call.
    /// </summary>
    public async Task<RoundPhaseResult> DeclareBuyForwardAsync(Guid tableId, int characterId, PhaseSlotKind kind, ActionCostType costType)
    {
        var check = await CheckBuyForwardAsync(tableId, characterId, kind, costType);
        if (!check.Succeeded)
            return check;
        return _tracker.DeclareBuyForward(tableId, check.State.Round, new BuyForwardDeclaration(characterId, kind, costType));
    }

    /// <summary>
    /// Whether <see cref="DeclareBuyForwardAsync"/> would accept this declaration now, without
    /// making it.
    /// </summary>
    public async Task<RoundPhaseResult> CheckBuyForwardAsync(Guid tableId, int characterId, PhaseSlotKind kind, ActionCostType costType)
    {
        var (table, error) = await FetchInCombatAsync(tableId);
        if (error != null)
            return error;
        var state = _tracker.Get(tableId, table!.CurrentRound);
        if (state.Stage != RoundStage.BuyForwardCall)
            return new RoundPhaseResult(state, "Buy-forwards aren't being called.");
        if (kind == PhaseSlotKind.BoughtBack)
            return new RoundPhaseResult(state, "A buy-forward is a held or an extra action.");
        if (kind == PhaseSlotKind.Held && _tracker.HasHeldAction(tableId, state.Round, characterId))
            return new RoundPhaseResult(state, "The regular action has already been held to an earlier phase.");

        var (character, notAtTable) = await FetchAtTableAsync(tableId, characterId, state);
        if (notAtTable != null)
            return notAtTable;

        if (character!.CannotActReason is { } cannotAct)
            return new RoundPhaseResult(state, $"{cannotAct}.");
        int units = kind == PhaseSlotKind.Extra ? 1 : 0;
        if (!RoundPhaseCosts.CanAfford(character, units, costType))
            return new RoundPhaseResult(state, Combat.FullRoundActions.HeldRefusal(character) ?? (kind == PhaseSlotKind.Extra
                ? $"{character.Name} can't afford an extra action."
                : $"{character.Name} can't afford an action."));

        return new RoundPhaseResult(state, null);
    }

    /// <summary>Withdraws a character's declaration in the open call.</summary>
    public async Task<RoundPhaseResult> WithdrawAsync(Guid tableId, int characterId)
    {
        var (table, error) = await FetchInCombatAsync(tableId);
        if (error != null)
            return error;
        return _tracker.Withdraw(tableId, table!.CurrentRound, characterId);
    }

    /// <summary>The character's own declaration in the open call, for the declarer's eyes only.</summary>
    public async Task<object?> GetOwnDeclarationAsync(Guid tableId, int characterId)
    {
        var table = await _tablePortal.FetchAsync(tableId);
        return table.IsInCombat ? _tracker.GetOwnDeclaration(tableId, table.CurrentRound, characterId) : null;
    }

    #endregion

    private async Task<RoundPhaseResult> GmStepAsync(Guid tableId, string source,
        Func<int, RoundPhaseResult> step, Func<RoundPhaseState, string> logMessage)
    {
        var (table, error) = await FetchInCombatAsync(tableId);
        if (error != null)
            return error;
        var result = step(table!.CurrentRound);
        if (result.Succeeded)
            Log(tableId, logMessage(result.State), source);
        return result;
    }

    private async Task<(TableEdit? table, RoundPhaseResult? error)> FetchInCombatAsync(Guid tableId)
    {
        var table = await _tablePortal.FetchAsync(tableId);
        if (table.Status != Threa.Dal.Dto.TableStatus.Active || !table.IsInCombat)
            return (null, new RoundPhaseResult(_tracker.Get(tableId, table.CurrentRound),
                "The round timeline runs only while an active table is in combat."));
        return (table, null);
    }

    private async Task<(CharacterEdit? character, RoundPhaseResult? error)> FetchAtTableAsync(
        Guid tableId, int characterId, RoundPhaseState state)
    {
        var list = await _characterListPortal.FetchAsync(tableId);
        if (!list.Any(c => c.CharacterId == characterId))
            return (null, new RoundPhaseResult(state, "That character isn't at this table."));
        return (await _characterPortal.FetchAsync(characterId), null);
    }

    /// <summary>
    /// Charges each declaration. One the character can no longer pay for (they spent AP after
    /// declaring) is taken off the schedule and logged.
    /// </summary>
    private async Task<List<int>> ChargeAsync(Guid tableId, int round, string source, Names names,
        IEnumerable<(int CharacterId, int Phase, int Units, ActionCostType CostType)> charges)
    {
        var charged = new List<int>();
        var messages = new List<string>();
        // Each load and save in one transaction, so a player's save can't land in between (and
        // the charge isn't refused as stale). The log is written after: nothing that publishes
        // runs inside the unit.
        await _unitOfWork.RunAsync(async () =>
        {
            foreach (var (characterId, phase, units, costType) in charges)
            {
                try
                {
                    var character = await _characterPortal.FetchAsync(characterId);
                    if (!RoundPhaseCosts.CanAfford(character, units, costType))
                    {
                        _tracker.Unschedule(tableId, round, phase, characterId);
                        messages.Add(character.CannotActReason is { } cannotAct
                            ? $"{cannotAct}, so won't act in {RoundPhaseState.FormatPhase(phase)}"
                            : $"{names.Describe(characterId)} can no longer pay for {RoundPhaseState.FormatPhase(phase)} and won't act there");
                        continue;
                    }
                    RoundPhaseCosts.Charge(character, units, costType);
                    await _characterPortal.UpdateAsync(character);
                    charged.Add(characterId);
                }
                catch (Exception ex)
                {
                    _tracker.Unschedule(tableId, round, phase, characterId);
                    messages.Add($"Error: couldn't charge {names.Describe(characterId)}: {ex.Message}");
                }
            }
        });
        foreach (var message in messages)
            Log(tableId, message, source);
        return charged;
    }

    private async Task PublishChargedAsync(Guid tableId, List<int> characterIds)
    {
        if (characterIds.Count == 0)
            return;
        // Headless callers have no page that connected the publisher
        if (!_publisher.IsConnected)
            await _publisher.ConnectAsync();
        foreach (var id in characterIds)
            await _publisher.PublishCharacterUpdateAsync(new CharacterUpdateMessage
            {
                CharacterId = id,
                CampaignId = tableId.ToString(),
                UpdateType = CharacterUpdateType.StatsChanged,
                Description = "Paid for time in the round"
            });
    }

    private async Task<Names> GetNamesAsync(Guid tableId)
    {
        var list = await _characterListPortal.FetchAsync(tableId);
        return new Names(list.ToDictionary(c => c.CharacterId,
            // The log is shared with players: hidden NPCs aren't named
            c => c.IsNpc && !c.VisibleToPlayers ? "a hidden NPC" : c.CharacterName));
    }

    private sealed class Names(Dictionary<int, string> names)
    {
        public string Describe(int characterId) => names.GetValueOrDefault(characterId, $"character {characterId}");
    }

    private void Log(Guid tableId, string message, string source) =>
        _activityLog.Publish(tableId, message, source, ActivityCategory.Combat);
}
