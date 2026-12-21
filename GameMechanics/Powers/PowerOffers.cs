using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Messaging;
using GameMechanics.Security;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Powers;

/// <summary>
/// A power cast on someone else, waiting for its target's answer (design/POWERS.md "Built (stage 5c)", decision 76): what
/// it would put on them is held until they (or the GM) accept it, or resist it as a resisted power attack (Rocky
/// 2026-12-15: not wanting it is resisting it, never a free decline).
/// </summary>
public sealed record PowerOffer
{
    public Guid OfferId { get; init; } = Guid.NewGuid();
    public Guid TableId { get; init; }
    public int CasterId { get; init; }
    public string CasterName { get; init; } = "";
    public int TargetId { get; init; }
    public string TargetName { get; init; } = "";

    /// <summary>The target's player (0 for an NPC): who answers it besides the GM.</summary>
    public int TargetPlayerId { get; init; }
    public bool TargetIsNpc { get; init; }

    /// <summary>Its lines go only to the GM (a hidden NPC is in it, or a hidden NPC cast it).</summary>
    public bool GmOnly { get; init; }

    public string PowerName { get; init; } = "";

    /// <summary>The power's settings as cast (its effect template, its healing, what power poured in buys).</summary>
    public PowerSettings Power { get; init; } = new();

    /// <summary>The cast's roll: healing by SV is read from it.</summary>
    public CastRoll Roll { get; init; } = new(true, 0, "");

    /// <summary>The caster's sustained concentration the effect is linked to, or null; ended when nothing lands.</summary>
    public Guid? SustainId { get; init; }

    /// <summary>When it was cast (the table's clock): what lands is timed from it, or the target's clock if later.</summary>
    public long CastAt { get; init; }

    /// <summary>The power poured in (X and the pump, as paid).</summary>
    public int Points { get; init; }

    /// <summary>The X paid (before the roll): a power that buys range reaches farther with it, resisted too.</summary>
    public int X { get; init; }

    /// <summary>The caster is an NPC the players can't see: its target's player isn't told who cast it.</summary>
    public bool CasterHidden { get; init; }

    /// <summary>A subtle cast (decision 39): the target isn't told who cast it, and its effect names no source.</summary>
    public bool Subtle { get; init; }

    /// <summary>The name of the effect it puts on the target (its template's), or null when it puts none on.</summary>
    public string? EffectName { get; init; }

    public DateTime OfferedAt { get; init; } = DateTime.UtcNow;

    /// <summary>Who the target's player is told cast it: the caster, or "Someone" for a subtle cast or a hidden NPC.</summary>
    public string FromName => Subtle || CasterHidden ? "Someone" : CasterName;

    /// <summary>The healing it gives at once, by the cast's SV (and power poured in that buys healing); 0 for none.</summary>
    public int Healing => Power.Outcome.Healing != PowerHealing.AtOnceBySV
        ? 0
        : PowerCasting.HealingAtOnce(Power, Roll.SuccessValue,
            Points > 0 && PowerCasting.BuysNow(Power).HasFlag(PowerPumpBuys.Healing) ? Points : 0);

    /// <summary>What accepting it does, in words ("Blessed", "heals 3 FAT and VIT").</summary>
    public IReadOnlyList<string> What
    {
        get
        {
            var what = new List<string>();
            if (EffectName != null)
                what.Add(Power.Lasting.Kind == PowerLastingKind.Sustained ? $"{EffectName} (while it is sustained)" : EffectName);
            if (Power.Outcome.Healing == PowerHealing.AtOnceBySV)
                what.Add(Healing > 0 ? $"heals {Healing} FAT and VIT" : "no healing at this SV");
            if (Power.Outcome.DispelTags is { Count: > 0 } dispelTags)
                what.Add($"removes {string.Join(" or ", dispelTags)} effects");
            if (PowerScales.Reported(Power) && PowerScales.Read(Power.Outcome.Scale, Roll.SuccessValue) is { } reading)
                what.Add(reading.Text);
            return what;
        }
    }

    /// <summary>The offer as its target reads it: "Alia casts Bless on you: Blessed."</summary>
    public string Describe() => $"{FromName} casts {PowerName} on {TargetName}: {string.Join("; ", What)}.";
}

/// <summary>Making offers (stage 5c): which casts on someone else wait for an answer, and the offer itself.</summary>
public static class PowerOffers
{
    /// <summary>
    /// Whether a success of <paramref name="power"/> on someone else has something to hold for their answer: an effect,
    /// healing at once, or what its dispel tags remove from them (review finding 1: a dispel-only power waits for the
    /// answer too, so its removal lands when the target accepts). Healing like treatment (the caster's concentration)
    /// isn't asked, as medical treatment isn't.
    /// </summary>
    public static bool Holds(PowerSettings power) =>
        power.Outcome.EffectTemplateId != null || power.Outcome.Healing == PowerHealing.AtOnceBySV
        || power.Outcome.DispelTags.Count > 0;

    /// <summary>The offer for a successful cast of <paramref name="power"/> by <paramref name="caster"/> on
    /// <paramref name="target"/> (as stored).</summary>
    public static PowerOffer Make(Guid tableId, CharacterEdit caster, Character target, CastablePower power, CastRoll roll,
        Guid? sustainId, long castAt, int points, int x, bool subtle, string? effectName, bool gmOnly) =>
        Make(tableId, caster, (target.Id, target.Name, target.PlayerId, target.IsNpc), power, roll, sustainId, castAt, points,
            x, subtle, effectName, gmOnly);

    /// <summary>The same, for a target loaded (a full-round cast completing in the time system).</summary>
    public static PowerOffer Make(Guid tableId, CharacterEdit caster, CharacterEdit target, CastablePower power, CastRoll roll,
        Guid? sustainId, long castAt, int points, int x, bool subtle, string? effectName, bool gmOnly) =>
        Make(tableId, caster, (target.Id, target.Name, target.PlayerId, target.IsNpc), power, roll, sustainId, castAt, points,
            x, subtle, effectName, gmOnly);

    private static PowerOffer Make(Guid tableId, CharacterEdit caster, (int Id, string Name, int PlayerId, bool IsNpc) target,
        CastablePower power, CastRoll roll, Guid? sustainId, long castAt, int points, int x, bool subtle, string? effectName,
        bool gmOnly) => new()
    {
        X = x,
        CasterHidden = Messaging.ActivityLogVisibility.HiddenFromPlayers(caster),
        TableId = tableId,
        CasterId = caster.Id,
        CasterName = caster.Name,
        TargetId = target.Id,
        TargetName = target.Name,
        TargetPlayerId = target.PlayerId,
        TargetIsNpc = target.IsNpc,
        GmOnly = gmOnly,
        PowerName = power.Name,
        Power = power.Power,
        Roll = roll,
        SustainId = sustainId,
        CastAt = castAt,
        Points = points,
        Subtle = subtle,
        EffectName = effectName
    };
}

/// <summary>
/// The open offers (<see cref="PowerOffer"/>), in memory; a singleton. Each is answered once: <see cref="Take"/> removes it.
/// An app restart loses them (the cast stays spent; a sustained concentration is ended by the caster or the GM).
/// </summary>
public class PowerOfferTracker
{
    /// <summary>An offer was made, answered or dropped: table id, offer id.</summary>
    public event Action<Guid, Guid>? Changed;

    private readonly object _lock = new();
    private readonly Dictionary<Guid, PowerOffer> _offers = [];

    public PowerOffer Add(PowerOffer offer)
    {
        lock (_lock)
            _offers[offer.OfferId] = offer;
        Raise(offer);
        return offer;
    }

    public PowerOffer? Get(Guid offerId)
    {
        lock (_lock)
            return _offers.GetValueOrDefault(offerId);
    }

    /// <summary>A table's open offers, oldest first.</summary>
    public IReadOnlyList<PowerOffer> ForTable(Guid tableId)
    {
        lock (_lock)
            return _offers.Values.Where(o => o.TableId == tableId).OrderBy(o => o.OfferedAt).ToList();
    }

    /// <summary>The open offers waiting for <paramref name="characterId"/>, oldest first.</summary>
    public IReadOnlyList<PowerOffer> WaitingFor(int characterId)
    {
        lock (_lock)
            return _offers.Values.Where(o => o.TargetId == characterId).OrderBy(o => o.OfferedAt).ToList();
    }

    /// <summary>Removes the offer and returns it (null when it was already answered or dropped): its one answer.</summary>
    public PowerOffer? Take(Guid offerId)
    {
        PowerOffer? taken;
        lock (_lock)
        {
            if (!_offers.Remove(offerId, out taken))
                return null;
        }
        Raise(taken);
        return taken;
    }

    private void Raise(PowerOffer offer)
    {
        try
        {
            Changed?.Invoke(offer.TableId, offer.OfferId);
        }
        catch
        {
            // A listener's failure isn't the offer's
        }
    }
}

/// <summary>How a target answers an offer (Rocky 2026-12-15: there is no free decline; not wanting it is resisting it).</summary>
public enum PowerOfferChoice
{
    /// <summary>It lands as cast.</summary>
    Accept,

    /// <summary>The target resists it, as a resisted power attack (stage 5b): the cast's total against their resistance roll.</summary>
    Resist
}

/// <summary>
/// The result of answering an offer: the log line (or why it couldn't be answered), and, for a resisted one, the targeted
/// exchange the target resists in.
/// </summary>
public sealed record PowerOfferAnswer(bool Answered, string Message, bool TargetChanged = false, Guid? InteractionId = null);

/// <summary>
/// Reading and answering offers (stage 5c; a scoped service): the target's player answers their character's, the
/// table's NPC agent its NPCs' (<c>answer_power_offer</c>), the table's GM anyone's at their table. Accepting lands it on the target as stored, as the caller (who may change it); a
/// sustained concentration with nothing to sustain is then ended on the caster. Resisting starts a resisted power
/// attack. The answer is logged at the table.
/// </summary>
public class PowerOfferService
{
    private readonly PowerOfferTracker _tracker;
    private readonly ApplicationContext _applicationContext;
    private readonly IDataPortal<CharacterEdit> _characterPortal;
    private readonly IUnitOfWork _unitOfWork;
    private readonly PowerCastResolver _resolver;
    private readonly ITableDal _tableDal;
    private readonly IActivityLogService _activityLog;
    private readonly ITimeEventPublisher _publisher;
    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<PowerOfferService> _logger;
    private readonly Combat.ExchangePayments _exchange;

    public PowerOfferService(PowerOfferTracker tracker, ApplicationContext applicationContext,
        IDataPortal<CharacterEdit> characterPortal, IUnitOfWork unitOfWork, PowerCastResolver resolver, ITableDal tableDal,
        IActivityLogService activityLog, ITimeEventPublisher publisher, IServiceScopeFactory scopes,
        ILogger<PowerOfferService> logger, Combat.ExchangePayments exchange)
    {
        _exchange = exchange;
        _tracker = tracker;
        _applicationContext = applicationContext;
        _characterPortal = characterPortal;
        _unitOfWork = unitOfWork;
        _resolver = resolver;
        _tableDal = tableDal;
        _activityLog = activityLog;
        _publisher = publisher;
        _scopes = scopes;
        _logger = logger;
    }

    /// <summary>
    /// The offers waiting for <paramref name="characterId"/> that the caller may answer: its player's (the Play page's
    /// dialog), or, unless <paramref name="ownOnly"/>, any at a table the caller runs. Offers whose target or caster has
    /// left the table are dropped first.
    /// </summary>
    public async Task<IReadOnlyList<PowerOffer>> GetWaitingForAsync(int characterId, bool ownOnly = false)
    {
        var waiting = _tracker.WaitingFor(characterId);
        if (waiting.Count == 0)
            return [];
        var seen = new List<PowerOffer>();
        foreach (var offer in waiting)
        {
            if (!IsOwn(offer) && (ownOnly || !await IsGmAsync(offer.TableId)))
                continue;
            if (await StillAtTableAsync(offer))
                seen.Add(offer);
        }
        return seen;
    }

    /// <summary>A table's open offers, for its GM (empty for anyone else).</summary>
    public async Task<IReadOnlyList<PowerOffer>> GetTableOffersAsync(Guid tableId)
    {
        if (!await IsGmAsync(tableId))
            return [];
        var open = new List<PowerOffer>();
        foreach (var offer in _tracker.ForTable(tableId))
            if (await StillAtTableAsync(offer))
                open.Add(offer);
        return open;
    }

    /// <summary>
    /// Answers offer <paramref name="offerId"/>, as the target's player or the table's GM. Accepted, it lands on the
    /// target as stored (its effect timed from the cast, healing by the cast's SV), unless the target has died. Resisted,
    /// it becomes a resisted power attack (<see cref="ResistedAttack"/>): the target's resistance roll against the cast's
    /// total, in a targeted exchange the caster's side of which was cast already; a hit lands what accepting would have.
    /// </summary>
    public async Task<PowerOfferAnswer> AnswerAsync(Guid offerId, PowerOfferChoice choice)
    {
        if (_tracker.Get(offerId) is not { } offer)
            return new PowerOfferAnswer(false, "That power is no longer waiting for an answer.");
        if (!IsOwn(offer) && !await IsGmAsync(offer.TableId))
            return new PowerOfferAnswer(false, offer.TargetIsNpc
                ? $"Only the table's NPC agent or the GM can answer for {offer.TargetName}."
                : $"Only {offer.TargetName}'s player or the GM can answer that.");
        // A GM-run NPC (AgentControlled false) is not the agent's to answer for (design/NPC_AGENT_MCP.md
        // "NPC generation"): the GM answers for it, as for any NPC it runs
        if (ThreaPrincipal.AgentTableId(_applicationContext.User) is { } agentTable
            && agentTable == offer.TableId && offer.TargetIsNpc
            && !await AgentRunAsync(offer.TargetId))
            return new PowerOfferAnswer(false, $"{offer.TargetName} is run by the GM, not the agent.");
        if (!await StillAtTableAsync(offer))
            return new PowerOfferAnswer(false, $"{offer.PowerName} lapsed: {offer.TargetName} or its caster left the table.");
        if (_tracker.Take(offerId) is not { } taken)
            return new PowerOfferAnswer(false, "That power was already answered.");

        var who = IsOwn(taken) ? taken.TargetName : $"The GM, for {taken.TargetName},";
        // A sustained power whose concentration ended meanwhile has nothing to land (an effect linked to it would never end)
        if (taken.SustainId != null && !await StillSustainedAsync(taken))
        {
            string Lapsed(string from) => $"{from}'s {taken.PowerName} on {taken.TargetName} lapses: it is no longer sustained";
            Log(taken, Lapsed);
            return new PowerOfferAnswer(true, Said(taken, Lapsed));
        }
        return choice == PowerOfferChoice.Resist
            ? await ResistAsync(taken, who)
            : await AcceptAsync(taken, who);
    }

    private async Task<PowerOfferAnswer> AcceptAsync(PowerOffer taken, string who)
    {
        CastLanding? landed = null;
        Func<string, string> line;
        try
        {
            landed = await _unitOfWork.RunAsync(async () =>
            {
                var target = await _characterPortal.FetchAsync(taken.TargetId);
                if (target.IsDead)
                    return null;
                var result = await _resolver.LandAsync(target, taken.PowerName, taken.Power, taken.CasterName,
                    taken.Roll, taken.SustainId, taken.CastAt, taken.Points, taken.Subtle);
                if (target.IsDirty)
                    target = await target.SaveAsync();
                return result;
            });
            var parts = landed?.All.ToList();
            line = landed == null
                ? from => $"{who} accepts {from}'s {taken.PowerName}, but {taken.TargetName} is dead: nothing lands"
                : from => $"{who} accepts {from}'s {taken.PowerName}" + (parts!.Count > 0 ? $": {string.Join("; ", parts)}" : "");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Accepted power {Power} from character {CasterId} didn't land on character {TargetId}",
                taken.PowerName, taken.CasterId, taken.TargetId);
            line = from => $"{who} accepts {from}'s {taken.PowerName}, but it didn't land (GM: apply it by hand)";
        }

        // Nothing to sustain: the caster's concentration ends, so it drains nothing
        if (taken.SustainId != null && landed?.EffectLanded != true)
        {
            var dropped = await DropSustainAsync(taken);
            var landedLine = line;
            line = from => $"{landedLine(from)}; {dropped}";
        }
        Log(taken, line);
        // The GM's eyes only (the third review's finding 2): the landing's GM notes (a dispel's "still
        // sustains"), logged GM-only, never in the acceptance line the players see
        if (landed is { GmNotes.Count: > 0 })
            foreach (var note in landed.GmNotes)
                Publish(taken.TableId, note, taken.CasterName, gmOnly: true);
        if (landed != null)
            await PublishAsync(taken.TableId, taken.TargetId, $"{taken.PowerName} accepted");
        return new PowerOfferAnswer(true, Said(taken, line), landed != null);
    }

    private async Task<PowerOfferAnswer> ResistAsync(PowerOffer taken, string who)
    {
        var attack = ResistedAttack(taken);
        try
        {
            // The caster's side was cast and paid already: confirmed for the caster, whose aftermath (a sustained
            // concentration with nothing to sustain) is applied as a principal for the caster only
            var (interaction, _) = await _exchange.StartPowerAttackAsync(ThreaPrincipal.ForCharacter(taken.CasterId),
                taken.TableId, taken.CasterId, taken.CasterName, taken.TargetId, taken.TargetName, attack);
            string Resists(string from) =>
                $"{who} resists {from}'s {taken.PowerName} ({attack.PowerAttack!.ResistWith} against AV {taken.Roll.Total})";
            Log(taken, Resists);
            return new PowerOfferAnswer(true, Said(taken, Resists), InteractionId: interaction.InteractionId);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Resisting power {Power} from character {CasterId} on character {TargetId} wasn't started",
                taken.PowerName, taken.CasterId, taken.TargetId);
            // Answered all the same (the exchange may have started before it failed, so it isn't offered again): nothing
            // lands, its concentration has nothing to sustain, and the GM is told
            var dropped = taken.SustainId != null ? $"; {await DropSustainAsync(taken)}" : "";
            Publish(taken.TableId,
                $"{who} resists {taken.CasterName}'s {taken.PowerName}, but the resistance roll couldn't be started (GM: settle it by hand){dropped}.",
                taken.CasterName, gmOnly: true);
            // Answered (taken): asking again would find nothing
            return new PowerOfferAnswer(true, $"Resisting {taken.PowerName} couldn't be started; the GM settles it.");
        }
    }

    /// <summary>
    /// Withdraws offer <paramref name="offerId"/> unanswered: a counter stopped it (design/POWERS.md "Built (stage 5e)").
    /// Nothing lands, and a sustained concentration it was linked to ends (as the caster only). The caller checks who may
    /// and logs it. Returns whether it was still waiting (false: it was answered or dropped first), and what became of
    /// the concentration (null without one).
    /// </summary>
    public async Task<(bool Withdrawn, string? SustainNote)> WithdrawAsync(Guid offerId)
    {
        if (_tracker.Take(offerId) is not { } taken)
            return (false, null);
        return (true, taken.SustainId != null ? await DropSustainAsync(taken) : null);
    }

    /// <summary>The power the target <paramref name="offer"/> waits for resists, as a power attack's side (stage 5b):
    /// AV the cast's total, resisted with the power's own resistance (default <see cref="DefaultResistWith"/>), a hit
    /// putting its effect on (sustained, when it is) and giving its healing.</summary>
    public static TargetingAttackerData ResistedAttack(PowerOffer offer)
    {
        // Its reach with the X paid, as the cast was checked against
        var range = Math.Max(0, PowerCasting.RangeWith(offer.Power, offer.X));
        return new TargetingAttackerData
        {
            ActionType = TargetingActionType.PowerAttack,
            SkillName = offer.PowerName,
            WeaponName = offer.PowerName,
            WeaponDamageClass = 1,
            AttackerCharacterId = offer.CasterId,
            Reach = range <= 0 ? GameRules.MeleeReach : range,
            PowerAttack = new PowerAttackData
            {
                PowerName = offer.PowerName,
                AV = offer.Roll.Total,
                RollText = offer.Roll.Text,
                DealsDamage = false,
                EffectTemplateId = offer.Power.Outcome.EffectTemplateId,
                EffectName = offer.EffectName,
                DurationPoints = offer.Points > 0 && PowerCasting.BuysNow(offer.Power).HasFlag(PowerPumpBuys.Duration) ? offer.Points : 0,
                Range = range,
                CastAt = offer.CastAt,
                ResistWith = ResistWithOf(offer),
                Scale = offer.Power.Outcome.Scale,
                ScaleReported = PowerScales.Reported(offer.Power),
                ScaleSV = offer.Roll.SuccessValue,
                SustainId = offer.SustainId,
                Healing = offer.Healing,
                // Stage 11: as the cast would have: what the power removes when its hit lands, and what the
                // effect it puts on carries
                DispelTags = offer.Power.Outcome.DispelTags,
                PowerTags = offer.Power.Tags,
                PowerSources = PowerSuppression.SourceIdsOf(offer.Power)
            }
        };
    }

    /// <summary>What a target resists a power with when the power names nothing (Focus: willpower).</summary>
    public const string DefaultResistWith = "WIL";

    /// <summary>What the target of <paramref name="offer"/> resists it with: the power's own, else <see cref="DefaultResistWith"/>.</summary>
    public static string ResistWithOf(PowerOffer offer) =>
        string.IsNullOrWhiteSpace(offer.Power.Check.ResistWith) ? DefaultResistWith : offer.Power.Check.ResistWith.Trim();

    // Whether the target character is the agent's to answer for (true when it's gone: the offer then
    // lapses on its own read, as it always has)
    private async Task<bool> AgentRunAsync(int characterId)
    {
        try
        {
            return (await _characterPortal.FetchAsync(characterId)).AgentControlled;
        }
        catch (Exception ex) when (Gone.IsGone(ex))
        {
            return true;
        }
    }

    // The target's own answerer: its player for a player's character, the table's NPC agent for an NPC (Rocky 2026-12-15)
    private bool IsOwn(PowerOffer offer) =>
        ThreaPrincipal.AgentTableId(_applicationContext.User) is { } agentTable
            ? agentTable == offer.TableId && offer.TargetIsNpc
            : !offer.TargetIsNpc && ThreaPrincipal.PlayerId(_applicationContext.User) == offer.TargetPlayerId;

    private Task<bool> IsGmAsync(Guid tableId) => AccessChecks.IsTableGameMasterAsync(_applicationContext, tableId);

    // Whether the offer's target and caster are both still at its table; one that isn't is dropped
    private async Task<bool> StillAtTableAsync(PowerOffer offer)
    {
        List<TableCharacter> roster;
        try
        {
            roster = await _tableDal.GetTableCharactersAsync(offer.TableId);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Reading table {TableId}'s roster for power offers failed", offer.TableId);
            return true;
        }
        if (roster.Exists(tc => tc.CharacterId == offer.TargetId) && roster.Exists(tc => tc.CharacterId == offer.CasterId))
            return true;
        if (_tracker.Take(offer.OfferId) is { } dropped)
        {
            var sustain = dropped.SustainId != null ? $"; {await DropSustainAsync(dropped)}" : "";
            Log(dropped, from => $"{from}'s {dropped.PowerName} on {dropped.TargetName} lapses: one of them left the table{sustain}");
        }
        return false;
    }

    // Whether the caster still has the sustained concentration the offer's effect links to, read as a principal for the
    // caster only (whoever answers may not read the caster); when it can't be read, it is taken as still sustained
    private async Task<bool> StillSustainedAsync(PowerOffer offer)
    {
        try
        {
            return await AsCharacter.RunAsync(_scopes, offer.CasterId, async services =>
            {
                var caster = await services.GetRequiredService<IDataPortal<CharacterEdit>>().FetchAsync(offer.CasterId);
                return caster.Effects.Any(e => e.Id == offer.SustainId);
            });
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Reading character {CasterId}'s sustained concentration for a power offer failed", offer.CasterId);
            return true;
        }
    }

    // Ends the caster's sustained concentration (nothing to sustain), as a principal for the caster only: whoever answered
    // may not change the caster
    private async Task<string> DropSustainAsync(PowerOffer offer)
    {
        try
        {
            var dropped = await AsCharacter.RunAsync(_scopes, offer.CasterId, async services =>
            {
                var unitOfWork = services.GetRequiredService<IUnitOfWork>();
                var portal = services.GetRequiredService<IDataPortal<CharacterEdit>>();
                return await unitOfWork.RunAsync(async () =>
                {
                    var caster = await portal.FetchAsync(offer.CasterId);
                    var result = PowerCastResolver.DropSustain(caster, offer.SustainId);
                    if (caster.IsDirty)
                        caster = await caster.SaveAsync();
                    return result;
                });
            });
            if (dropped != null)
                await PublishAsync(offer.TableId, offer.CasterId, "Nothing to sustain");
            return dropped ?? "nothing to sustain";
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Character {CasterId}'s sustained concentration with nothing to sustain wasn't ended", offer.CasterId);
            return "still sustained with nothing to sustain (GM: end it)";
        }
    }

    // The table's lines, given the line for a caster's name: a GM-only offer's names the caster; a subtle cast's names no
    // caster for the players, and the GM gets who cast it too
    private void Log(PowerOffer offer, Func<string, string> line)
    {
        if (offer.GmOnly)
            Publish(offer.TableId, line(offer.CasterName) + ".", offer.TargetName, gmOnly: true);
        else if (offer.Subtle)
        {
            Publish(offer.TableId, line(offer.FromName) + ".", "Unseen", gmOnly: false);
            Publish(offer.TableId, $"({offer.CasterName} cast it) {line(offer.FromName)}.", offer.CasterName, gmOnly: true);
        }
        else
            Publish(offer.TableId, line(offer.CasterName) + ".", offer.TargetName, gmOnly: false);
    }

    // The line as the answerer reads it: the target's player is told only who they may know cast it, the GM the caster
    private string Said(PowerOffer offer, Func<string, string> line) =>
        line(IsOwn(offer) ? offer.FromName : offer.CasterName) + ".";

    private void Publish(Guid tableId, string message, string source, bool gmOnly) =>
        _activityLog.Publish(new ActivityLogMessage
        {
            TableId = tableId,
            Message = message,
            Source = source,
            Category = ActivityCategory.Effect,
            GmOnly = gmOnly
        });

    // Tells the pages showing the character to reload it (a failure only logs)
    private async Task PublishAsync(Guid tableId, int characterId, string description)
    {
        try
        {
            if (!_publisher.IsConnected)
                await _publisher.ConnectAsync();
            await _publisher.PublishCharacterUpdateAsync(new CharacterUpdateMessage
            {
                CharacterId = characterId,
                UpdateType = CharacterUpdateType.EffectAdded,
                CampaignId = tableId.ToString(),
                Description = description
            });
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Publishing the update of character {CharacterId} failed", characterId);
        }
    }
}

/// <summary>
/// Runs work in a new scope as a server-made principal, apart from the caller's async flow (so neither its
/// principal, which CSLA would use and change, nor its unit of work comes along): the shared
/// <see cref="ApplicationContext"/> user is never swapped (a cast's completion runs as the time system's
/// server, not as the GM's circuit). Only for a change the caller's own rules were
/// checked for: a cast's sustained concentration read, or ended when its offer lands nothing or lapses, or a
/// full-round cast's completion reading the map with the rights the cast started with.
/// </summary>
internal static class AsCharacter
{
    public static Task<T> RunAsync<T>(IServiceScopeFactory scopes, int characterId, Func<IServiceProvider, Task<T>> work) =>
        RunAsAsync(scopes, ThreaPrincipal.ForCharacter(characterId), work);

    /// <summary>
    /// As <see cref="RunAsync"/>, for a principal the caller makes itself: a full-round cast's completion reads
    /// the map with the rights the cast started with - the cast completion's principal for its caster, <see
    /// cref="ThreaPrincipal.ForCastCompletion"/>, carrying the staff rights when the cast started with them
    /// (design/POWERS.md "Built (stage 10c)").
    /// </summary>
    public static async Task<T> RunAsAsync<T>(IServiceScopeFactory scopes, IPrincipal principal, Func<IServiceProvider, Task<T>> work)
    {
        async Task<T> Run()
        {
            await using var scope = scopes.CreateAsyncScope();
            scope.ServiceProvider.GetRequiredService<ApplicationContext>().User = principal;
            return await work(scope.ServiceProvider);
        }
        Task<T> task;
        if (ExecutionContext.IsFlowSuppressed())
            task = Task.Run(Run);
        else
            using (ExecutionContext.SuppressFlow())
                task = Task.Run(Run);
        return await task;
    }
}
