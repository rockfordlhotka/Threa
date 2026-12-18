using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Combat;
using GameMechanics.Map;
using GameMechanics.Messaging;
using GameMechanics.Security;
using Microsoft.Extensions.Logging;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Powers;

/// <summary>What a counter is cast against: a power waiting for its target's answer, or a power attack's exchange.</summary>
public enum CounterableKind
{
    /// <summary>A cast on someone else waiting for its target to accept or resist it (stage 5c, <see cref="PowerOffer"/>).</summary>
    Offer,

    /// <summary>A power attack whose exchange hasn't resolved (stages 5a, 5b).</summary>
    Attack
}

/// <summary>
/// A power someone else cast that can be countered now (design/POWERS.md "Built (stage 5e)"): what it is, who cast it and
/// on whom. Its total isn't shown: the counter is rolled first.
/// </summary>
public sealed record CounterableCast(CounterableKind Kind, Guid Id, int CasterId, string CasterName, string PowerName,
    int TargetId, string TargetName)
{
    /// <summary>"Alia's Bolt on Bo".</summary>
    public string Describe() => $"{CasterName}'s {PowerName} on {TargetName}";
}

/// <summary>What a counter came to.</summary>
/// <param name="Cast">Whether the counter was cast (paid and rolled); false: refused, nothing paid (the message says why).</param>
/// <param name="Stopped">Whether it stopped the countered power.</param>
/// <param name="Message">For the counterer's player and the table's log.</param>
public sealed record CounterOutcome(bool Cast, bool Stopped, string Message);

/// <summary>
/// Countering someone else's power with an instant (design/POWERS.md "Built (stage 5e)"; decision 33): while a power waits
/// (an offer not yet answered, a power attack whose exchange hasn't resolved), anyone at its table but its caster may cast
/// an instant against it (<see cref="PowerCastingService.ReactAsync"/>, paid and rolled whatever the roll). Its total at
/// least the countered cast's stops it: the offer is withdrawn (<see cref="PowerOfferService.WithdrawAsync"/>) or the
/// exchange called off (<see cref="ExchangePayments.CancelAsync"/>); nothing of it lands, and both casts stay spent.
/// A subtle cast goes unnoticed (decision 39) and can't be countered; with a battle map up the counterer must see its
/// caster. A scoped service.
/// </summary>
public class PowerCounterService
{
    private readonly IDataPortal<CharacterEdit> _characterPortal;
    private readonly IUnitOfWork _unitOfWork;
    private readonly PowerCastingService _casting;
    private readonly PowerOfferTracker _offers;
    private readonly PowerOfferService _offerService;
    private readonly ITargetingInteractionManager _targeting;
    private readonly ExchangePayments _exchange;
    private readonly ITableDal _tableDal;
    private readonly ICharacterDal _characterDal;
    private readonly MapQueries _mapQueries;
    private readonly IActivityLogService _activityLog;
    private readonly ApplicationContext _applicationContext;
    private readonly ILogger<PowerCounterService> _logger;

    public PowerCounterService(IDataPortal<CharacterEdit> characterPortal, IUnitOfWork unitOfWork, PowerCastingService casting,
        PowerOfferTracker offers, PowerOfferService offerService, ITargetingInteractionManager targeting,
        ExchangePayments exchange, ITableDal tableDal, ICharacterDal characterDal, MapQueries mapQueries,
        IActivityLogService activityLog, ApplicationContext applicationContext, ILogger<PowerCounterService> logger)
    {
        _characterPortal = characterPortal;
        _unitOfWork = unitOfWork;
        _casting = casting;
        _offers = offers;
        _offerService = offerService;
        _targeting = targeting;
        _exchange = exchange;
        _tableDal = tableDal;
        _characterDal = characterDal;
        _mapQueries = mapQueries;
        _activityLog = activityLog;
        _applicationContext = applicationContext;
        _logger = logger;
    }

    // A countered cast as found: what it is, its table, its total (never shown before the counter is rolled), and whether
    // its lines are the GM's only
    private sealed record Countered(CounterableCast Cast, Guid TableId, int Total, bool GmOnly);

    /// <summary>
    /// The powers <paramref name="counterId"/> can counter now: at its table, cast by someone else, not subtle, and (for a
    /// caller who isn't staff) not cast by or on an NPC the players can't see. Empty when it isn't at a table.
    /// </summary>
    public async Task<IReadOnlyList<CounterableCast>> CounterableAsync(int counterId)
    {
        // Only for a character the caller may read
        _ = await _characterPortal.FetchAsync(counterId);
        return await CounterablesForAsync(counterId);
    }

    /// <summary>
    /// As <see cref="CounterableAsync(int)"/>, for a character the caller has loaded already (get_npc fetches
    /// the NPC once and passes it in - task C finding 8): the load is only the read's access check, so the
    /// loaded character stands in for it.
    /// </summary>
    public Task<IReadOnlyList<CounterableCast>> CounterableAsync(CharacterEdit counter) =>
        CounterablesForAsync(counter.Id);

    private async Task<IReadOnlyList<CounterableCast>> CounterablesForAsync(int counterId)
    {
        var table = await _tableDal.GetTableForCharacterAsync(counterId);
        if (table == null)
            return [];
        var found = new List<CounterableCast>();
        foreach (var candidate in await CandidatesAsync(table.Id))
            if (candidate.Cast.CasterId != counterId)
                found.Add(candidate.Cast);
        return found;
    }

    /// <summary>
    /// <paramref name="counterId"/> counters <paramref name="kind"/> <paramref name="id"/> with the instant
    /// <paramref name="request"/> names. Refused (nothing paid) when it can't be countered or the instant can't be cast;
    /// otherwise the counter is paid and rolled, and its total at least the countered cast's stops it. A counter that comes
    /// too late (the offer was answered, the exchange resolved) stays spent and stops nothing. Logged at the table.
    /// </summary>
    public async Task<CounterOutcome> CounterAsync(int counterId, CounterableKind kind, Guid id, CastRequest request)
    {
        var table = await _tableDal.GetTableForCharacterAsync(counterId);
        if (table == null)
            return new CounterOutcome(false, false, "Only a character at a table can counter a power.");
        var countered = (await CandidatesAsync(table.Id)).FirstOrDefault(c => c.Cast.Kind == kind && c.Cast.Id == id);
        if (countered == null)
            return new CounterOutcome(false, false, "That power can't be countered now: it has landed, been answered or ended.");
        if (countered.Cast.CasterId == counterId)
            return new CounterOutcome(false, false, "A caster doesn't counter their own power.");
        if (ThreaPrincipal.IsStaff(_applicationContext.User) && !ThreaPrincipal.IsAdministrator(_applicationContext.User)
            && !await AccessChecks.IsTableGameMasterAsync(_applicationContext, table.Id)
            && (await _characterDal.GetCharacterAsync(counterId)).PlayerId != ThreaPrincipal.PlayerId(_applicationContext.User))
            return new CounterOutcome(false, false, "Only this table's GM can counter for that character.");

        // With a battle map up, the counterer must see the caster (range isn't checked)
        MapTargetFacts facts;
        try
        {
            facts = await _mapQueries.GetFactsAsync(table.Id, counterId, countered.Cast.CasterId);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not Csla.Security.SecurityException)
        {
            _logger.LogWarning(ex, "Reading the map for character {CounterId}'s counter failed", counterId);
            facts = MapTargetFacts.Unknown;
        }
        if (facts.Known && !facts.CanSee)
            return new CounterOutcome(false, false, $"You can't see {countered.Cast.CasterName}.");

        ReactionRoll roll;
        string counterName;
        bool counterHidden;
        try
        {
            (roll, counterName, counterHidden) = await _unitOfWork.RunAsync(async () =>
            {
                var counterer = await _characterPortal.FetchAsync(counterId);
                var cast = await _casting.ReactAsync(counterer, request);
                counterer = await counterer.SaveAsync();
                return (cast, counterer.Name, ActivityLogVisibility.HiddenFromPlayers(counterer));
            });
        }
        catch (PowerCastRefusedException ex)
        {
            return new CounterOutcome(false, false, ex.Message);
        }

        var stops = roll.Total >= countered.Total;
        var against = $"{roll.Total} against {countered.Total}";
        string result;
        var stopped = false;
        if (!stops)
            result = $"{countered.Cast.PowerName} goes on";
        else if (kind == CounterableKind.Offer)
        {
            var (withdrawn, sustain) = await _offerService.WithdrawAsync(id);
            stopped = withdrawn;
            result = withdrawn
                ? $"{countered.Cast.PowerName} is stopped: nothing lands{(sustain != null ? $"; {sustain}" : "")}"
                : $"too late: {countered.Cast.PowerName} was already answered";
        }
        else
        {
            // Called off by this counter only if it was still open (someone else may have ended it meanwhile)
            var open = _targeting.GetInteraction(id) is { State: not (TargetingState.Resolved or TargetingState.Cancelled) };
            var cancelled = open
                ? await _exchange.CancelAsync(id, $"{counterName} countered it with {roll.PowerName}.")
                : new ExchangeStepResult(false, null);
            stopped = cancelled.Done && _targeting.GetInteraction(id) is not { State: TargetingState.Resolved };
            result = cancelled.Done
                ? $"{countered.Cast.PowerName} is stopped: nothing lands"
                : $"too late: {countered.Cast.PowerName} had already ended";
        }

        var line = $"{counterName} counters {countered.Cast.Describe()} with {roll.Describe()}: {against}, {result}.";
        if (roll.ConcentrationNote is { } broke)
            line += $" {broke}";
        _activityLog.Publish(new ActivityLogMessage
        {
            TableId = table.Id,
            Message = line,
            Source = counterName,
            Category = ActivityCategory.Effect,
            GmOnly = countered.GmOnly || counterHidden
        });
        return new CounterOutcome(true, stopped, line);
    }

    // The table's powers that can be countered now, as the caller may know of them
    private async Task<IReadOnlyList<Countered>> CandidatesAsync(Guid tableId)
    {
        // The table's GM and its NPC agent (stage 12: the agent acts for the GM) see every cast, hidden NPCs included
        var staff = ThreaPrincipal.IsStaff(_applicationContext.User)
            || ThreaPrincipal.AgentTableId(_applicationContext.User) == tableId;
        var found = new List<Countered>();
        foreach (var offer in _offers.ForTable(tableId))
        {
            // A subtle cast goes unnoticed (decision 39); a hidden NPC's is known only to the GM
            if (offer.Subtle || !staff && (offer.GmOnly || offer.CasterHidden))
                continue;
            found.Add(new Countered(new CounterableCast(CounterableKind.Offer, offer.OfferId, offer.CasterId, offer.CasterName,
                offer.PowerName, offer.TargetId, offer.TargetName), tableId, offer.Roll.Total, offer.GmOnly));
        }

        foreach (var interaction in _targeting.GetOpenInteractionsForTable(tableId))
        {
            if (interaction.State is TargetingState.Resolved or TargetingState.Cancelled
                || interaction.AttackerData is not { ActionType: TargetingActionType.PowerAttack, PowerAttack: { } cast })
                continue;
            var hidden = await HiddenAsync(interaction.AttackerId) || await HiddenAsync(interaction.DefenderId);
            if (hidden && !staff)
                continue;
            found.Add(new Countered(new CounterableCast(CounterableKind.Attack, interaction.InteractionId,
                interaction.AttackerId, interaction.AttackerName, cast.PowerName, interaction.DefenderId,
                interaction.DefenderName), tableId, cast.AV, hidden));
        }
        return found;
    }

    // An NPC the players can't see (unknown characters count as seen: they're gone)
    private async Task<bool> HiddenAsync(int characterId)
    {
        try
        {
            var row = await _characterDal.GetCharacterAsync(characterId);
            return row.IsNpc && !row.VisibleToPlayers;
        }
        catch (NotFoundException)
        {
            return false;
        }
    }
}
