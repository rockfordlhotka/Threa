using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Combat;
using GameMechanics.Effects;
using GameMechanics.Effects.Behaviors;
using GameMechanics.Items;
using GameMechanics.Map;
using GameMechanics.Security;
using GameMechanics.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Powers;

/// <summary>A cast's roll: its SV (0 without a check) and how it reads.</summary>
/// <param name="Total">The roll's total (AS + boost + penalty + 4dF+): a power attack's AV (stage 5a); 0 without a roll.</param>
public sealed record CastRoll(bool Succeeded, int SuccessValue, string Text, int Total = 0);

/// <summary>What landed on a cast's target: the parts of the message, and whether its effect went on.</summary>
/// <param name="Reading">The power's RV reading told for the GM (stage 5d, <see cref="PowerScales.ReportedText"/>), kept out
/// of <paramref name="Parts"/> so a subtle cast's players' line (<see cref="PowerCastResolver.SeenOf"/>) never shows it.</param>
public sealed record CastLanding(List<string> Parts, bool EffectLanded, string? Reading = null)
{
    /// <summary>The parts with the reading: the caster's and the GM's line.</summary>
    public IEnumerable<string> All => Reading == null ? Parts : Parts.Append(Reading);

    /// <summary>
    /// Lines for the GM's eyes only (the third review's finding 2), kept out of <see cref="Parts"/> so the
    /// line the cast publishes never shows them: a dispel's "still sustains" note ("&lt;caster&gt; still sustains
    /// &lt;effect&gt;, which was dispelled: end it."), which the caller logs GM-only. Empty when there are none.
    /// </summary>
    public IReadOnlyList<string> GmNotes { get; init; } = [];
}

/// <summary>A full-round cast's completion (<see cref="PowerCastResolver.CompleteAsync"/>): the table's log line,
/// and the notes for the GM's eyes only (the third review's finding 2: a dispel's "still sustains" note goes on
/// the GM channel, never the line the players see).</summary>
public sealed record CastCompletion(string Line, IReadOnlyList<string> GmNotes);

/// <summary>
/// Rolls a cast and makes what it does happen (design/POWERS.md "Stage 3a"), on characters in memory: the caller loads
/// and saves them. Used by <see cref="PowerCastingService"/> (a cast now) and <see cref="FullRoundActionCompleter"/> (a
/// cast that took a full round or longer, completing in the time system).
/// </summary>
public class PowerCastResolver
{
    private readonly IDiceRoller _dice;
    private readonly IChildDataPortal<EffectRecord> _effectPortal;
    private readonly IEffectTemplateDal _templateDal;
    private readonly CombatService _combat;
    private readonly MapQueries _mapQueries;
    private readonly PowerOfferTracker _offers;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IPowerSourceDal _sourceDal;

    public PowerCastResolver(IDiceRoller dice, IChildDataPortal<EffectRecord> effectPortal, IEffectTemplateDal templateDal,
        CombatService combat, MapQueries mapQueries, PowerOfferTracker offers, IUnitOfWork unitOfWork,
        IPowerSourceDal sourceDal)
    {
        _offers = offers;
        _unitOfWork = unitOfWork;
        _dice = dice;
        _effectPortal = effectPortal;
        _templateDal = templateDal;
        _combat = combat;
        _mapQueries = mapQueries;
        _sourceDal = sourceDal;
    }

    /// <summary>
    /// The roll: no check just works (SV 0); a fixed-TV check rolls the power's skill AS + <paramref name="boost"/> +
    /// <paramref name="multipleActionPenalty"/> + 4dF+ against its TV.
    /// </summary>
    /// <param name="extraTV">What the cast's action options add to the TV (<see cref="PowerOptions.ExtraTV"/>).</param>
    public CastRoll Roll(CastablePower power, int boost, int multipleActionPenalty, int extraTV = 0)
    {
        if (power.Power.Check.Kind == PowerCheckKind.None)
            return new CastRoll(true, 0, "no roll");
        var abilityScore = power.Skill.AbilityScore + boost + multipleActionPenalty;
        var roll = _dice.Roll4dFPlus();
        var tv = power.Power.Check.TV + Math.Max(0, extraTV);
        var sv = abilityScore + roll - tv;
        var text = $"{power.Name} {abilityScore} {(roll < 0 ? "-" : "+")} {Math.Abs(roll)} = {abilityScore + roll} vs TV {tv}, SV {PowerCasting.Signed(sv)}";
        return new CastRoll(sv >= 0, sv, text, abilityScore + roll);
    }

    /// <summary>
    /// Pays up to <paramref name="amount"/> power (X before the roll, the pump after a success) on the caster in memory,
    /// Driving when FAT runs short (<see cref="PowerPaying.Pay"/>); <paramref name="what"/> names it in the message.
    /// </summary>
    public PowerPaid PayPower(CharacterEdit caster, string what, int amount, string? pool, int driveVitality, int maxDrives,
        int drivesBefore)
    {
        var paid = PowerPaying.Pay(caster, amount, pool, driveVitality, maxDrives, drivesBefore, _dice, _effectPortal);
        if (amount > 0)
        {
            var from = pool == null ? "FAT" : caster.Pool(pool)?.Name ?? PowerPools.Describe(pool);
            paid.Parts.Add(paid.Amount >= amount
                ? $"{what} {paid.Amount} ({from})"
                : $"{what} {paid.Amount} of {amount} ({from} ran short)");
        }
        return paid;
    }

    /// <summary>
    /// What a cast does to its caster once rolled: a failure's penalty (-1 AS for <paramref name="failRounds"/> rounds,
    /// the concentration interruption's debuff); a success that heals like treatment starts the caster's treatment
    /// concentration; a sustained power with an effect starts the caster's sustained concentration, whose id the
    /// target's effect is linked by (<see cref="LandAsync"/>; once it lands the message says so, <see cref="SustainNote"/>).
    /// Returns the parts of the message, and that id.
    /// </summary>
    public (List<string> Parts, Guid? SustainId) OnCaster(CharacterEdit caster, CastablePower power, CastRoll roll,
        int targetId, string targetName, int failRounds)
    {
        var parts = new List<string>();
        if (!roll.Succeeded)
        {
            if (failRounds > 0 && caster.Effects.ApplyConcentrationInterruption(power.Name, new InterruptionDebuffConfig
            {
                Name = $"{power.Name} failed",
                Description = $"Casting {power.Name} failed: -1 to all ability scores for {failRounds} rounds.",
                DurationRounds = failRounds,
                GlobalAsPenalty = -1
            }) != null)
                parts.Add($"-1 to all AS for {failRounds} rounds");
            // A bad failure (decision 42, stage 5d): the RV chart's AV penalty from the power's scale
            var penalty = PowerScales.FailurePenalty(power.Power.Outcome.Scale, roll.SuccessValue);
            if (DebuffBehavior.ApplyAttackPenalty(caster, _effectPortal, penalty.AttackPenalty, penalty.Rounds,
                    $"{power.Name} backlash", power.Name, $"Casting {power.Name} failed badly: {penalty.Text}.") != null)
                parts.Add(penalty.Text);
            return (parts, null);
        }

        if (power.Power.Outcome.Healing == PowerHealing.LikeMedical)
        {
            var rounds = Math.Max(1, power.Definition.PostUseConcentrationRounds);
            _combat.StartTreatment(caster, targetId, targetName, power.Name, roll.SuccessValue, rounds);
            var amount = HealingTable.Amount(roll.SuccessValue);
            parts.Add(amount > 0
                ? $"{amount} FAT and VIT healing for {targetName} in {rounds} round{(rounds == 1 ? "" : "s")} while {caster.Name} concentrates"
                : "no healing at this SV");
        }

        Guid? sustainId = null;
        // A sustained effect, or a sustained place (stage 7: its region lasts while this holds)
        if (power.Power.Lasting.Kind == PowerLastingKind.Sustained
            && (power.Power.Outcome.EffectTemplateId != null || PowerCasting.IsPlace(power.Power)))
        {
            var (fat, vit) = PowerCasting.SustainDrain(power.Power.Lasting.SustainTier);
            var concentration = _effectPortal.CreateChild(EffectType.Concentration, $"Sustaining: {power.Name}", null, (int?)null,
                ConcentrationBehavior.CreateSustainedConcentrationState(power.Name, [], fat, vit));
            concentration.Description = $"Sustaining {power.Name} on {targetName}: {fat} FAT{(vit > 0 ? $" + {vit} VIT" : "")} a round";
            if (caster.Effects.AddEffect(concentration))
                sustainId = concentration.Id;
        }
        return (parts, sustainId);
    }

    /// <summary>
    /// What a successful cast does to its target: the power's effect (from its template, its source the caster, timed
    /// from the target's clock; a sustained one lasts while the caster's concentration <paramref name="sustainId"/>
    /// holds, linked to it, so breaking it removes the effect) and healing at once by the SV (the healing table, into
    /// the pending pools), timed from <paramref name="now"/> (the cast's moment). Returns the parts of the message and
    /// whether the effect went on: a sustained power whose effect didn't is no longer sustained (<see cref="DropSustain"/>).
    /// </summary>
    /// <param name="points">The power poured in (X and the pump, as paid): each point buys what the power's
    /// <see cref="PowerCasting.BuysNow"/> says (+1 healing, +1 of the effect's duration unit).</param>
    /// <param name="subtle">A subtle cast (decision 39): the effect doesn't name its caster as its source.</param>
    public Task<CastLanding> LandAsync(CharacterEdit target, CastablePower power, string casterName, CastRoll roll,
        Guid? sustainId, long now, int points = 0, bool subtle = false,
        IReadOnlyCollection<CharacterEdit>? loadedCharacters = null) =>
        LandAsync(target, power.Name, power.Power, casterName, roll, sustainId, now, points, subtle, loadedCharacters);

    /// <summary>
    /// <see cref="LandAsync(CharacterEdit, CastablePower, string, CastRoll, Guid?, long, int, bool)"/> for a power known
    /// by its name and settings (an accepted offer, stage 5c, which keeps those rather than the caster's skill).
    /// </summary>
    public async Task<CastLanding> LandAsync(CharacterEdit target, string powerName, PowerSettings settings, string casterName,
        CastRoll roll, Guid? sustainId, long now, int points = 0, bool subtle = false,
        IReadOnlyCollection<CharacterEdit>? loadedCharacters = null)
    {
        var power = new { Name = powerName, Power = settings };
        var buys = points > 0 ? PowerCasting.BuysNow(power.Power) : PowerPumpBuys.None;
        var parts = new List<string>();
        // The GM's eyes only (the third review's finding 2): a dispel's "still sustains" notes go on the GM
        // channel, never into the cast line the landing publishes to the players
        var gmNotes = new List<string>();
        var landed = false;
        if (!roll.Succeeded)
            return new CastLanding(parts, landed);
        if (target.CurrentGameTimeSeconds < now)
            target.CurrentGameTimeSeconds = now;

        // Dispel (stage 11): what the power's tags remove goes first, so the effect it puts on stays whatever
        // its tags are; the cast's own roll decided it (no roll per effect). A sustained effect removed from a
        // character it isn't on: the GM is told when its caster isn't loaded in this unit of work (review
        // finding 4), as a sustained power's "nothing to sustain" is
        if (settings.Outcome.DispelTags is { Count: > 0 } dispelTags)
        {
            var dispel = PowerDispel.RemoveTagged(target, dispelTags, loadedCharacters);
            foreach (var name in dispel.Removed)
                parts.Add($"{powerName} removes {name} from {target.Name}");
            gmNotes.AddRange(dispel.GmNotes);
        }

        if (power.Power.Outcome.EffectTemplateId is int templateId)
        {
            // A deleted template (or one taken out of use) is gone
            var template = await _templateDal.GetTemplateAsync(templateId) is { IsActive: true } active ? active : null;
            if (template == null)
                parts.Add("its effect was deleted (GM: put it on by hand)");
            else
            {
                var times = PowerScales.DurationTimes(power.Power.Outcome.Scale, roll.SuccessValue);
                // Stage 11: the effect carries the power's tags and the outside sources its cost drew on, so
                // suppression and dispel can read them back off the effect
                var effect = PowerEffects.Create(_effectPortal, template, subtle ? UnknownSource : casterName, sustainId, now,
                    buys.HasFlag(PowerPumpBuys.Duration) ? points : 0, out var longer, times,
                    settings.Tags, PowerSuppression.SourceIdsOf(settings));
                landed = target.Effects.AddEffect(effect);
                var lasting = new List<string>();
                if (times > 1 && sustainId == null && PowerEffects.IsTimed(template))
                    lasting.Add($"{template.DefaultDurationValue * times} {template.DurationType.ToString().ToLowerInvariant()}, {power.Power.Outcome.Scale} {times}");
                if (longer)
                    lasting.Add($"{PowerCasting.Signed(points)} {template.DurationType.ToString().ToLowerInvariant()}");
                parts.Add(landed
                    ? $"{template.Name} on {target.Name}{(lasting.Count > 0 ? $" ({string.Join("; ", lasting)})" : "")}"
                    : $"{template.Name} doesn't take on {target.Name}");
            }
        }

        if (power.Power.Outcome.Healing == PowerHealing.AtOnceBySV)
        {
            var amount = HealingTable.ApplyAmount(target, PowerCasting.HealingAtOnce(power.Power, roll.SuccessValue,
                buys.HasFlag(PowerPumpBuys.Healing) ? points : 0));
            parts.Add(amount > 0 ? $"{target.Name} heals {amount} FAT and VIT" : "no healing at this SV");
        }

        // A reading the app doesn't apply itself (stage 5d): told, for the GM to apply
        return new CastLanding(parts, landed, PowerScales.ReportedText(power.Power, roll.SuccessValue)) { GmNotes = gmNotes };
    }

    /// <summary>The source a subtle cast's effect shows (decision 39: not its caster).</summary>
    public const string UnknownSource = "unknown";

    /// <summary>
    /// What players see of a subtle cast (decision 39): what landed on the target, without the caster; null when nothing
    /// landed (a failure, or nothing to see).
    /// </summary>
    public static string? SeenOf(string targetName, CastLanding landing) =>
        landing.Parts.Count == 0 ? null : $"Something takes hold of {targetName}: {string.Join("; ", landing.Parts)}.";

    /// <summary>How a sustained power's drain reads in the message: "sustained for 1 FAT + 1 VIT a round".</summary>
    public static string SustainNote(CastablePower power)
    {
        var (fat, vit) = PowerCasting.SustainDrain(power.Power.Lasting.SustainTier);
        return $"sustained for {fat} FAT{(vit > 0 ? $" + {vit} VIT" : "")} a round";
    }

    /// <summary>
    /// Ends the caster's sustained concentration <paramref name="sustainId"/> when there is nothing to sustain (its
    /// effect didn't go on), so it drains nothing. Returns the part of the message, or null when there was none.
    /// </summary>
    public static string? DropSustain(CharacterEdit caster, Guid? sustainId)
    {
        if (sustainId is not Guid id || !caster.Effects.RemoveEffect(id))
            return null;
        // Nothing was linked to it: no removals to carry out, nothing for the time system to report
        caster.LastConcentrationResult = null;
        return "nothing to sustain";
    }

    /// <summary>
    /// A cast that took a full round or longer completes (<see cref="FullRoundActionCompleter"/>, from the time system
    /// and solo play): rolled now (the power's AS as it stands, the boost and penalty stored when it started) and
    /// landed on the target in memory, found in <paramref name="others"/> (the characters the time system has loaded,
    /// which it saves). Nothing more is paid but the pump on a success (with its Drives, from the AP the casting held).
    /// Returns the log line and the notes for the GM's eyes only (the third review's finding 2).
    /// </summary>
    public async Task<CastCompletion> CompleteAsync(CharacterEdit caster, FullRoundActionPayload payload,
        IReadOnlyDictionary<int, CharacterEdit>? others)
    {
        CastCompletion Line(string text) => new(text, []);
        var cast = payload.Cast;
        var name = cast?.SkillName is { Length: > 0 } n ? n : payload.Name;
        if (cast == null)
            return Line($"{caster.Name}'s casting of {name} completes, but what it was can't be read: nothing happens.");
        if (caster.CannotActReason is { } cannotAct)
            return Line($"{caster.Name}'s casting of {name} completes: not cast ({cannotAct}).");
        var power = PowerCasting.Find(caster, cast.SkillId);
        if (power == null)
            return Line($"{caster.Name}'s casting of {name} completes: not cast ({caster.Name} no longer has the power).");
        // Suppressed on the character now (stage 11): the casting completes as a broken one would - nothing cast,
        // nothing of its further cost paid (as the paths above, the held AP is the completion's to deal with).
        // The source is said by its name: what the caster carries, and the library's for any it doesn't
        // (the third review's finding 6)
        if (PowerSuppression.Refusal(caster, power.Name, power.Power,
                await PowerSuppression.MissingSourceNamesAsync(caster, power.Power, _sourceDal.GetSourceAsync))
                is { } suppressed)
            return Line($"{caster.Name}'s casting of {name} completes: not cast ({suppressed}).");
        var target = cast.TargetId == caster.Id ? caster : others?.GetValueOrDefault(cast.TargetId);
        if (target == null)
            return Line($"{caster.Name}'s casting of {name} completes, but {cast.TargetName} isn't here: nothing happens.");
        if (!ReferenceEquals(target, caster))
        {
            if (target.IsDead)
                return Line($"{caster.Name}'s casting of {name} completes, but {target.Name} is dead: nothing happens.");
            // Where the target is now, as a targeted exchange reads the map again when it resolves
            if (await MapRefusalNowAsync(caster, power, target, cast.X) is { } mapRefusal)
                return Line($"{caster.Name}'s casting of {name} on {target.Name} completes, but {mapRefusal} Nothing happens.");
        }

        var now = caster.CurrentGameTimeSeconds;
        var roll = Roll(power, cast.Boost, cast.MultipleActionPenalty, cast.ExtraTV);
        var (parts, sustainId) = OnCaster(caster, power, roll, target.Id, target.Name, cast.FailRounds);
        PowerPaid pumped = new(0, 0, []);
        if (roll.Succeeded && cast.Pump > 0)
        {
            // The casting is done: the AP it held is the caster's again, for the pump's Drives
            caster.ActionPoints.ReleaseHeld();
            pumped = PayPower(caster, "pumped", cast.Pump, cast.PumpPool, cast.DriveVitality, cast.MaxDrives, cast.DrivesMade);
        }
        parts.AddRange(pumped.Parts);

        // On someone else (stage 5c): what it puts on them waits for their answer, accept or resist (the offer is made
        // once the time system's save commits: a cast that wasn't saved offers nothing)
        if (!ReferenceEquals(target, caster))
        {
            if (roll.Succeeded && PowerOffers.Holds(power.Power) && caster.TableIds.FirstOrDefault() is var tableId && tableId != Guid.Empty)
            {
                string? effectName = power.Power.Outcome.EffectTemplateId is int templateId
                    ? (await _templateDal.GetTemplateAsync(templateId))?.Name
                    : null;
                var offer = PowerOffers.Make(tableId, caster, target, power, roll, sustainId, now, cast.X + pumped.Amount,
                    cast.X, cast.Subtle, effectName, Messaging.ActivityLogVisibility.GmOnly(caster, target));
                _unitOfWork.AfterCommit(() => _offers.Add(offer));
                parts.Add($"waiting for {target.Name} to accept or resist it");
                if (sustainId != null)
                    parts.Add(SustainNote(power));
            }
            else if (sustainId != null)
                parts.Add(DropSustain(caster, sustainId) ?? "nothing to sustain");
            if (roll.Succeeded && PowerScales.ReportedText(power.Power, roll.SuccessValue) is { } told)
                parts.Add(told);
            return Line(Describe(caster.Name, power.Name, target.Name, roll, parts, "completes"));
        }

        // The caster and the characters the time system loaded with it: a dispel of a sustained effect on
        // another character ends the caster's concentration when the caster is among them (review finding 4)
        var loaded = new List<CharacterEdit> { caster };
        if (others != null)
            loaded.AddRange(others.Values);
        var landing = await LandAsync(target, power, caster.Name, roll, sustainId, now, cast.X + pumped.Amount, cast.Subtle, loaded);
        if (cast.Subtle)
            cast.SeenLine = SeenOf(target.Name, landing);
        parts.InsertRange(0, landing.All);
        if (sustainId != null)
            parts.Add(landing.EffectLanded ? SustainNote(power) : DropSustain(caster, sustainId) ?? "nothing to sustain");
        // The GM's notes (a dispel's "still sustains") stay out of the line (the third review's finding 2)
        return new CastCompletion(
            Describe(caster.Name, power.Name, ReferenceEquals(target, caster) ? null : target.Name, roll, parts, "completes"),
            landing.GmNotes);
    }

    // The map's refusal for the cast now (null without a map, or when it can't be read: the cast goes on as without one)
    private async Task<string?> MapRefusalNowAsync(CharacterEdit caster, CastablePower power, CharacterEdit target, int x)
    {
        if (caster.TableIds.Count == 0)
            return null;
        try
        {
            var facts = await _mapQueries.GetFactsAsync(caster.TableIds.First(), caster.Id, target.Id);
            return PowerCasting.MapRefusal(facts, power, target.Name, x);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null;
        }
    }

    /// <summary>A cast's log line.</summary>
    internal static string Describe(string casterName, string powerName, string? targetName, CastRoll roll,
        IReadOnlyList<string> parts, string? completes = null)
    {
        var on = targetName == null ? "" : $" on {targetName}";
        var what = parts.Count > 0 ? $": {string.Join("; ", parts)}" : "";
        if (completes != null)
            return roll.Succeeded
                ? $"{casterName}'s casting of {powerName}{on} {completes} ({roll.Text}){what}."
                : $"{casterName}'s casting of {powerName}{on} {completes} and fails ({roll.Text}){what}.";
        return roll.Succeeded
            ? $"{casterName} casts {powerName}{on} ({roll.Text}){what}."
            : $"{casterName}'s {powerName}{on} fails ({roll.Text}){what}.";
    }
}

/// <summary>
/// Casting a power on the stored characters (design/POWERS.md "Built (stage 3a)"): the Play page's cast screen, through
/// its owner. In one unit of work it loads the caster and its table, checks the cast (<see cref="PowerCasting.Refusal"/>,
/// the target at the caster's table, alive and seen by the caster's player, the battle map's facts, no harmful effect on
/// someone else), pays everything (the action, its boost, the named pools, the outside sources' table state and the
/// generic points: spent whatever the roll, decision 3), and either rolls and lands it now or starts the full-round
/// action it takes. Saving the caster ends the unit.
/// </summary>
/// <remarks>
/// Only the caster is changed here. On someone else, an attack starts a targeted exchange once the caster is saved
/// (stage 5a), and anything else waits for its target's answer (stage 5c, <see cref="PowerOfferService"/>): accepted, it
/// lands as the answer's caller; resisted, it becomes a resisted power attack. Don't call it inside another unit of work.
/// </remarks>
public class PowerCastingService
{
    private readonly IDataPortal<CharacterEdit> _characterPortal;
    private readonly ICharacterDal _characterDal;
    private readonly ITableDal _tableDal;
    private readonly PowerPoolPayment _pools;
    private readonly IEffectTemplateDal _templateDal;
    private readonly IUnitOfWork _unitOfWork;
    private readonly CombatService _combat;
    private readonly PowerCastResolver _resolver;
    private readonly MapQueries _mapQueries;
    private readonly PowerOfferTracker _offers;
    private readonly ApplicationContext _applicationContext;
    private readonly ILogger<PowerCastingService> _logger;
    private readonly ICharacterItemDal _itemDal;
    private readonly IItemTemplateDal _itemTemplateDal;
    private readonly ItemManagementService _items;
    private readonly ExchangePayments _exchange;
    private readonly MapEffectPublisher _mapEffects;
    private readonly PowerPlaces _places;

    public PowerCastingService(IDataPortal<CharacterEdit> characterPortal, ICharacterDal characterDal, ITableDal tableDal,
        PowerPoolPayment pools, IEffectTemplateDal templateDal, IUnitOfWork unitOfWork, CombatService combat,
        PowerCastResolver resolver, MapQueries mapQueries, PowerOfferTracker offers, ApplicationContext applicationContext,
        ILogger<PowerCastingService> logger, ICharacterItemDal itemDal, IItemTemplateDal itemTemplateDal,
        ItemManagementService items, ExchangePayments exchange, MapEffectPublisher mapEffects, PowerPlaces places)
    {
        _places = places;
        _mapEffects = mapEffects;
        _exchange = exchange;
        _itemDal = itemDal;
        _itemTemplateDal = itemTemplateDal;
        _items = items;
        _characterPortal = characterPortal;
        _characterDal = characterDal;
        _tableDal = tableDal;
        _pools = pools;
        _templateDal = templateDal;
        _unitOfWork = unitOfWork;
        _combat = combat;
        _resolver = resolver;
        _mapQueries = mapQueries;
        _offers = offers;
        _applicationContext = applicationContext;
        _logger = logger;
    }

    /// <summary>Casts the power <paramref name="request"/> names for stored character <paramref name="casterId"/>.</summary>
    /// <exception cref="PowerCastRefusedException">It can't be cast (the message says why); nothing is paid.</exception>
    public async Task<PowerCastOutcome> CastAsync(int casterId, CastRequest request)
    {
        var cast = await _unitOfWork.RunAsync(() => CastOnCasterAsync(casterId, request));
        if (cast.Place is { } place)
        {
            await _places.StartAsync(place.TableId, place.SceneId, place.Region, place.Template, place.MetersPerSquare,
                place.ClearOfCaster, place.AimedAtCaster, place.Region.Power?.Visible ?? true);
            return cast.Outcome;
        }
        if (cast.Many is { } many)
            return await StartManyAsync(casterId, cast.Outcome, many);
        if (cast.Attack is { } attack)
            return await StartAttackAsync(casterId, cast.Outcome, attack);
        // Its target answers once the cast is saved (stage 5c)
        if (cast.Offer is { } offer)
            return cast.Outcome with { OfferId = _offers.Add(offer).OfferId };
        return cast.Outcome;
    }

    /// <summary>
    /// The cast's target and map checks - the ones <see cref="CastAsync"/> runs before anything is paid - run
    /// without paying or saving anything: the NPC agent runs them before it queues its proposal (design/
    /// NPC_AGENT_MCP.md "7. Powers": what the cast would refuse comes back at once, as an attack refuses an
    /// out-of-reach or unseen target up front), shared with the cast rather than copied. A cast on someone
    /// else: the target at the caster's table, alive, and (for a player) one the players see - the table's GM
    /// and its NPC agent (stage 12: the agent acts for the GM) may cast on a hidden NPC - and, with a map up,
    /// the range and the line of sight between them (<see cref="PowerCasting.MapRefusal"/>). An area's or a
    /// chain's targets are checked as the cast picks them (<see cref="PickTargetsAsync"/>), and a place is
    /// aimed as it is aimed. A cast on the caster itself needs no target check and no map.
    /// </summary>
    /// <exception cref="PowerCastRefusedException">It can't be cast (the message says why).</exception>
    public async Task CheckTargetAndMapAsync(CharacterEdit caster, CastablePower power, CastRequest request)
    {
        var settings = power.Power;

        // An area or a chain: its targets as the cast picks them (each at the table, alive and seen; the map's)
        if (PowerCasting.IsMultiTarget(settings))
        {
            var table = await _tableDal.GetTableForCharacterAsync(caster.Id);
            if (table == null)
                throw new PowerCastRefusedException($"{power.Name} reaches others: {caster.Name} isn't at a table with anyone.");
            _ = await PickTargetsAsync(caster, power, request, table, request.X);
            return;
        }

        // A place: aimed on the map as it is aimed (no character target of its own)
        if (PowerCasting.IsPlace(settings))
        {
            var table = await _tableDal.GetTableForCharacterAsync(caster.Id);
            if (table == null)
                throw new PowerCastRefusedException($"{power.Name} reaches a place: {caster.Name} isn't at a table.");
            var plan = await _mapQueries.PlanAreaAsync(table.Id, caster.Id,
                PowerCasting.TemplateKind(settings.Delivery.AreaShape), settings.Delivery.AreaMeters ?? 0,
                PowerCasting.RangeWith(settings, request.X),
                request.Area is { AtCharacterId: null } spot ? new MapPoint(spot.X, spot.Y) : null, request.Area?.AtCharacterId);
            if (plan.Refusal != null)
                throw new PowerCastRefusedException(plan.Refusal);
            return;
        }

        // One target: the caster itself needs neither
        if (request.TargetId == null || request.TargetId == caster.Id)
            return;

        var targetId = request.TargetId.Value;
        var table2 = await _tableDal.GetTableForCharacterAsync(caster.Id);
        if (table2 == null)
            throw new PowerCastRefusedException($"{power.Name} can be cast only on {caster.Name} here: no one else is at a table with them.");
        var target = await CheckTargetAtTableAsync(caster, table2, targetId,
            row => $"{row.Name} is dead: {power.Name} can't help.");
        // The map between them, read as the cast reads it: the range and the line of sight
        var facts = await _mapQueries.GetFactsAsync(table2.Id, caster.Id, targetId);
        if (PowerCasting.MapRefusal(facts, power, target.Name, request.X) is { } mapRefusal)
            throw new PowerCastRefusedException(mapRefusal);
    }

    // The target of a cast on someone else (stage 5): at the caster's table, alive, and (for a player) one the
    // players see. The table's GM and its NPC agent (stage 12: the agent acts for the GM) may cast on a hidden
    // NPC. Shared by the cast (CastOnCasterAsync), an area's or a chain's named targets (PickTargetsAsync) and
    // the agent's pre-check (CheckTargetAndMapAsync), so the pre-check refuses what the cast would refuse.
    private async Task<Character> CheckTargetAtTableAsync(CharacterEdit caster, GameTable table, int targetId,
        Func<Character, string> deadRefusal)
    {
        var notHere = new PowerCastRefusedException($"That character isn't at {caster.Name}'s table.");
        if (!(await _tableDal.GetTableCharactersAsync(table.Id)).Exists(tc => tc.CharacterId == targetId))
            throw notHere;
        var row = await _characterDal.GetCharacterAsync(targetId);
        if (row.IsNpc && !row.VisibleToPlayers
            && !ThreaPrincipal.IsStaff(_applicationContext.User)
            && ThreaPrincipal.AgentTableId(_applicationContext.User) != table.Id)
            throw notHere;
        if (row.DiedAtGameTime != null)
            throw new PowerCastRefusedException(deadRefusal(row));
        return row;
    }

    private sealed record CasterCast(PowerCastOutcome Outcome, PendingAttack? Attack = null, PowerOffer? Offer = null,
        PendingMany? Many = null, PendingPlace? Place = null);

    // A place drawn (stage 7), started once the caster and the scene are saved: its explosion, and those in it acted on
    private sealed record PendingPlace(Guid TableId, int SceneId, MapRegionDto Region, MapTemplate Template,
        double MetersPerSquare, bool ClearOfCaster, bool AimedAtCaster);

    // An area's or a chain's success (stage 6), started once the caster is saved: an exchange or an offer per target, and
    // its map effect (the area's blast, the chain's beams)
    private sealed record PendingMany(Guid TableId, IReadOnlyList<PendingAttack> Attacks, IReadOnlyList<PowerOffer> Offers,
        MapTemplate? Area, double MetersPerSquare, IReadOnlyList<int> Chain, IReadOnlySet<int> HiddenTargets,
        bool ShowsCaster, bool AimedAtCaster, bool Visible = true);

    // Starts what a cast area or chain does to each target (stage 6): each attack's exchange (as the caller) and each offer.
    // One that can't be started leaves the cast spent, and the message asks the GM to resolve that one by hand
    private async Task<PowerCastOutcome> StartManyAsync(int casterId, PowerCastOutcome outcome, PendingMany many)
    {
        var interactions = new List<Guid>();
        var notes = new List<string>();
        var gmNotes = new List<string>();
        foreach (var attack in many.Attacks)
        {
            var started = await StartAttackAsync(casterId, outcome with { Message = "" }, attack);
            if (started.InteractionId is { } id)
                interactions.Add(id);
            else
                // A target the players aren't shown is named on the GM's line only
                (many.HiddenTargets.Contains(attack.TargetId) ? gmNotes : notes).Add($"It didn't reach {attack.TargetName} (GM: resolve it by hand, AV {attack.Data.PowerAttack?.AV}).");
        }
        var offers = many.Offers.Select(o => _offers.Add(o).OfferId).ToList();
        // What it does is seen even when its casting isn't (Rocky 2026-12-15): a subtle cast, or a caster the players can't
        // see, still plays, but never at the caster: no beam from their token, no blast centred on it, a cone's or line's
        // blast only over its far half
        if ((many.ShowsCaster || !many.AimedAtCaster) && many.Area is { } area)
            await _mapEffects.PlayAreaAsync(many.TableId, area, many.MetersPerSquare, clearOfCaster: !many.ShowsCaster,
                gmOnly: !many.Visible);
        if (many.Chain.Count > 0)
            await _mapEffects.PlayChainAsync(many.TableId, casterId, many.Chain, fromCaster: many.ShowsCaster,
                gmOnly: !many.Visible);
        return outcome with
        {
            GmMessage = gmNotes.Count == 0 ? outcome.GmMessage
                : string.Join(" ", new[] { outcome.GmMessage }.OfType<string>().Concat(gmNotes)),
            Message = notes.Count == 0 ? outcome.Message : $"{outcome.Message} {string.Join(" ", notes)}",
            InteractionIds = interactions,
            OfferIds = offers
        };
    }

    // A power attack cast and paid, its exchange started once the caster is saved
    private sealed record PendingAttack(Guid TableId, string CasterName, int TargetId, string TargetName, TargetingAttackerData Data);

    // Starts the cast power attack's exchange (stage 5a), its side confirmed as the caller; the target defends there. If
    // it can't be started, the cast stays spent and the message asks the GM to resolve it by hand
    private async Task<PowerCastOutcome> StartAttackAsync(int casterId, PowerCastOutcome outcome, PendingAttack attack)
    {
        try
        {
            var (interaction, _) = await _exchange.StartPowerAttackAsync(_applicationContext.User, attack.TableId, casterId,
                attack.CasterName, attack.TargetId, attack.TargetName, attack.Data);
            return outcome with { InteractionId = interaction.InteractionId };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Power attack {Power} by character {CasterId} on character {TargetId} wasn't started",
                attack.Data.SkillName, casterId, attack.TargetId);
            return outcome with
            {
                Message = $"{outcome.Message} It didn't reach {attack.TargetName} (GM: resolve it by hand, AV {attack.Data.PowerAttack?.AV})."
            };
        }
    }

    private async Task<CasterCast> CastOnCasterAsync(int casterId, CastRequest request)
    {
        var caster = await _characterPortal.FetchAsync(casterId);
        var power = PowerCasting.Find(caster, request.SkillId)
            ?? throw new PowerCastRefusedException($"{caster.Name} has no such power to cast.");
        var table = await _tableDal.GetTableForCharacterAsync(casterId);
        var targetId = request.TargetId ?? casterId;
        var self = targetId == casterId;
        // Stage 5a: an attack is cast here, then defended against in the targeted exchange, which changes the target
        var isAttack = PowerCasting.IsAttack(power.Power);

        // At a table everything is timed from the table's clock (a character's can lag it)
        var tableNow = table != null ? CharacterChronicle.TableTime(table) : caster.CurrentGameTimeSeconds;
        if (caster.CurrentGameTimeSeconds < tableNow)
            caster.CurrentGameTimeSeconds = tableNow;
        var now = caster.CurrentGameTimeSeconds;

        // Stage 6: an area or a chain is one cast on many targets
        if (PowerCasting.IsMultiTarget(power.Power))
            return await CastOnManyAsync(caster, power, request, table, tableNow, now);
        // Stage 7: a place draws a region whose trigger does the power to whoever is in it
        if (PowerCasting.IsPlace(power.Power))
            return await CastOnPlaceAsync(caster, power, request, table, tableNow, now);

        // The target: at the caster's table, alive, and (for a player) one the players see (the shared check)
        Character? targetRow = null;
        if (!self)
        {
            if (table == null)
                throw new PowerCastRefusedException($"{power.Name} can be cast only on {caster.Name} here: no one else is at a table with them.");
            targetRow = await CheckTargetAtTableAsync(caster, table, targetId,
                row => $"{row.Name} is dead: {power.Name} can't help.");
        }
        var targetName = targetRow?.Name ?? caster.Name;

        // What it is resisted with (stage 5b): an attribute or a skill the game defines, never a typo resisted at AS 0
        if (PowerCasting.IsResisted(power.Power) && !string.IsNullOrWhiteSpace(power.Power.Check.ResistWith)
            && !PowerResistance.IsKnown(power.Power.Check.ResistWith, caster.SkillDefinitions))
            throw new PowerCastRefusedException(
                $"{power.Name} is resisted with \"{power.Power.Check.ResistWith?.Trim()}\", which is no attribute or skill: the GM fixes it in the skill editor.");

        // Its effect: still there, and nothing harmful on someone else (an unwilling target: stage 5)
        string? effectName = null;
        if (power.Power.Outcome.EffectTemplateId is int templateId)
        {
            var template = await _templateDal.GetTemplateAsync(templateId) is { IsActive: true } active ? active
                : throw new PowerCastRefusedException($"{power.Name}'s effect has been deleted: the GM sets it again in the skill editor.");
            effectName = template.Name;
            // An attack's target defends (stage 5a): it is no willing target
            if (PowerCasting.HarmfulRefusal(power, template, self || isAttack) is { } harmful)
                throw new PowerCastRefusedException(harmful);
        }

        // The pools and sources it draws on and the components it uses up, checked with the cast
        var castPoints = await PlanPointsAsync(caster, power, request, table, tableNow,
            payment => PowerCasting.Refusal(caster, power, request, self, payment.SourceRefusal, payment.SourceName));

        // Someone else is changed later, as stored: by the exchange its attack starts (stage 5a), or once its target has
        // answered the offer (stage 5c, decision 76)
        MapTargetFacts? facts = null;
        if (!self)
        {
            facts = await _mapQueries.GetFactsAsync(table!.Id, casterId, targetId);
            if (PowerCasting.MapRefusal(facts, power, targetName, request.X) is { } mapRefusal)
                throw new PowerCastRefusedException(mapRefusal);
        }
        var gmOnly = !self && targetRow!.IsNpc && !targetRow.VisibleToPlayers
            || ActivityLogVisibility.HiddenFromPlayers(caster);

        // Paying: the pools and sources, then the action (counted) and the generic points (a cost that isn't an action)
        var spent = castPoints.Spent;
        Task PayPointsAsync() => castPoints.PayAsync();
        void PayAction() => PayActionOf(caster, power, request);

        var penalty = ActionAbilityScore.MultipleActionPenalty(caster);
        var failRounds = PowerCasting.FailPenaltyRounds(power.Power);
        var onTarget = self ? "" : $" on {targetName}";
        var rounds = PowerOptions.RoundsWith(power, request.FasterSteps);
        var extraTV = PowerOptions.ExtraTV(power.Power, request);
        var subtle = PowerOptions.IsSubtle(power.Power, request);
        var optionsNote = PowerOptions.Describe(power.Power, request);

        // X: power paid before the roll (decision 40), after the action, Driving if FAT runs short
        PowerPaid PayX() => _resolver.PayPower(caster, "X", request.X, request.XPool, request.DriveVitality,
            request.MaxDrives, 0);

        if (rounds > 0)
        {
            await PayPointsAsync();
            var payload = new FullRoundActionPayload
            {
                Kind = FullRoundActionKind.Cast,
                // The round timeline shows it to everyone: a subtle cast doesn't say what it is
                Name = subtle ? "Concentrating" : $"Casting {power.Name}",
                Rounds = rounds,
                Cast = new CastPayload
                {
                    SkillId = power.Skill.Id,
                    SkillName = power.Name,
                    TargetId = targetId,
                    TargetName = targetName,
                    Boost = request.Boost,
                    MultipleActionPenalty = penalty,
                    FailRounds = failRounds,
                    Pump = request.Pump,
                    PumpPool = request.PumpPool,
                    DriveVitality = request.DriveVitality,
                    MaxDrives = request.MaxDrives,
                    ExtraTV = extraTV,
                    Subtle = subtle
                }
            };
            // Paid once it has started (as every full-round action): the action, then X with its Drives (before the
            // round's other AP is held), and the X paid recorded on the running action for when it completes
            var x = new PowerPaid(0, 0, []);
            var brokeFull = _combat.StartFullRoundAction(caster, payload, () =>
            {
                PayAction();
                x = PayX();
                if (x.Amount > 0 || x.Drives > 0)
                    RecordX(caster, payload, x);
            });
            caster = await caster.SaveAsync();
            var takes = rounds == 1 ? "a full round" : $"{rounds} rounds";
            var notes = new List<string>();
            if (optionsNote != null)
                notes.Add(optionsNote);
            notes.AddRange(x.Parts);
            var xNote = notes.Count > 0 ? $" ({string.Join("; ", notes)})" : "";
            return new CasterCast(new PowerCastOutcome(
                $"{caster.Name} begins casting {power.Name}{onTarget} ({takes}){xNote}: it lands when the casting completes.",
                Started: true, Succeeded: null, SuccessValue: null, brokeFull, targetId, TargetChanged: false, spent, gmOnly,
                subtle));
        }

        var broke = CombatService.EndConcentrationForAction(caster, $"Cast {power.Name}");
        await PayPointsAsync();
        PayAction();
        var xPaid = PayX();

        // X fell short of the range it was to buy: everything is spent and the cast doesn't reach
        if (xPaid.Amount < request.X && facts != null
            && PowerCasting.MapRefusal(facts, power, targetName, xPaid.Amount) is { } shortRefusal)
        {
            caster = await caster.SaveAsync();
            return new CasterCast(new PowerCastOutcome(
                $"{caster.Name}'s {power.Name}{onTarget} falls short ({string.Join("; ", xPaid.Parts)}): {shortRefusal}",
                Started: false, Succeeded: false, SuccessValue: null, broke, targetId, TargetChanged: false, spent, gmOnly,
                subtle));
        }

        var roll = _resolver.Roll(power, request.Boost, penalty, extraTV);
        var (parts, sustainId) = _resolver.OnCaster(caster, power, roll, targetId, targetName, failRounds);
        parts.InsertRange(0, xPaid.Parts);
        if (optionsNote != null)
            parts.Insert(0, optionsNote);
        var pumped = roll.Succeeded
            ? _resolver.PayPower(caster, "pumped", request.Pump, request.PumpPool, request.DriveVitality, request.MaxDrives,
                xPaid.Drives)
            : new PowerPaid(0, 0, []);
        parts.AddRange(pumped.Parts);
        var points = xPaid.Amount + pumped.Amount;

        // A power attack (stage 5a): a success starts the exchange its target defends in, its total the AV
        if (isAttack)
        {
            caster = await caster.SaveAsync();
            var attackOutcome = new PowerCastOutcome(
                roll.Succeeded
                    ? PowerCastResolver.Describe(caster.Name, power.Name, targetName, roll,
                        [.. parts, PowerCasting.IsResisted(power.Power)
                            ? $"{targetName} resists with {power.Power.Check.ResistWith!.Trim()} against AV {roll.Total}"
                            : $"{targetName} defends against AV {roll.Total}"])
                    : PowerCastResolver.Describe(caster.Name, power.Name, targetName, roll, parts),
                Started: false, roll.Succeeded, roll.SuccessValue, broke, targetId, TargetChanged: false, spent, gmOnly, subtle);
            return new CasterCast(attackOutcome, roll.Succeeded
                ? new PendingAttack(table!.Id, caster.Name, targetId, targetName,
                    AttackData(power, roll, points, xPaid.Amount, casterId, facts, targetName, now, effectName))
                : null);
        }

        // On someone else (stage 5c, decision 76): what it puts on them waits for their answer, accept or resist
        if (!self)
        {
            PowerOffer? offer = null;
            if (roll.Succeeded && PowerOffers.Holds(power.Power))
            {
                offer = PowerOffers.Make(table!.Id, caster, targetRow!, power, roll, sustainId, now, points, xPaid.Amount, subtle,
                    effectName, gmOnly);
                parts.Add($"waiting for {targetName} to accept or resist it");
                if (sustainId != null)
                    parts.Add(PowerCastResolver.SustainNote(power));
            }
            if (roll.Succeeded && PowerScales.ReportedText(power.Power, roll.SuccessValue) is { } told)
                parts.Add(told);
            caster = await caster.SaveAsync();
            return new CasterCast(new PowerCastOutcome(
                PowerCastResolver.Describe(caster.Name, power.Name, targetName, roll, parts),
                Started: false, roll.Succeeded, roll.SuccessValue, broke, targetId, TargetChanged: false, spent, gmOnly, subtle),
                Offer: offer);
        }

        // Nothing lands on a failure; otherwise it lands here, on the caster
        var landing = await _resolver.LandAsync(caster, power, caster.Name, roll, sustainId, now, points, subtle);
        parts.InsertRange(0, landing.All);
        if (sustainId != null)
            parts.Add(landing.EffectLanded
                ? PowerCastResolver.SustainNote(power)
                : PowerCastResolver.DropSustain(caster, sustainId) ?? "nothing to sustain");
        caster = await caster.SaveAsync();
        return new CasterCast(new PowerCastOutcome(
            PowerCastResolver.Describe(caster.Name, power.Name, null, roll, parts),
            Started: false, roll.Succeeded, roll.SuccessValue, broke, targetId, TargetChanged: false, spent, gmOnly, subtle)
        {
            PlayersMessage = subtle ? PowerCastResolver.SeenOf(targetName, landing) : null,
            // The GM's eyes only (the third review's finding 2): the landing's GM notes (a dispel's "still
            // sustains"), which the page logs GM-only, never the cast line the players see
            GmMessage = landing.GmNotes.Count == 0 ? null : string.Join(" ", landing.GmNotes)
        });
    }

    // A place (design/POWERS.md "Built (stage 7)"): aimed as an area is, paid once and rolled once as any cast; a success
    // draws its region on the active scene in this unit of work (its trigger does the power to whoever is in it), and once
    // saved the region's explosion plays and whoever is in it is acted on. Without a map, the GM applies it by hand
    private async Task<CasterCast> CastOnPlaceAsync(CharacterEdit caster, CastablePower power, CastRequest request,
        GameTable? table, long tableNow, long now)
    {
        var settings = power.Power;
        if (table == null)
            throw new PowerCastRefusedException($"{power.Name} reaches a place: {caster.Name} isn't at a table.");

        string? effectName = null;
        if (settings.Outcome.EffectTemplateId is int templateId)
        {
            var template = await _templateDal.GetTemplateAsync(templateId) is { IsActive: true } active ? active
                : throw new PowerCastRefusedException($"{power.Name}'s effect has been deleted: the GM sets it again in the skill editor.");
            effectName = template.Name;
            // What a place's trigger puts on lasts its template's own time: one with none would outlast a sustained place
            if (settings.Lasting.Kind == PowerLastingKind.Sustained
                && EffectTemplate.DurationSecondsOf(template.DurationType, template.DefaultDurationValue) == null)
                throw new PowerCastRefusedException(
                    $"{power.Name} is a sustained place whose effect, {template.Name}, has no duration of its own: it would outlast the place. The GM gives the effect a duration.");
        }

        var castPoints = await PlanPointsAsync(caster, power, request, table, tableNow,
            payment => PowerCasting.Refusal(caster, power, request, targetIsCaster: false, payment.SourceRefusal, payment.SourceName));
        if (PowerOptions.RoundsWith(power, request.FasterSteps) > 0)
            throw new PowerCastRefusedException($"{power.Name} takes a full round or longer: casting such a place comes in a later stage.");

        // Where it goes: on the map, a circle's middle within range with a line of sight, or a cone or line from the caster
        Task<MapAreaPlan> PlanAsync(int x) => _mapQueries.PlanAreaAsync(table.Id, caster.Id,
            PowerCasting.TemplateKind(settings.Delivery.AreaShape), settings.Delivery.AreaMeters ?? 0,
            PowerCasting.RangeWith(settings, x),
            request.Area is { AtCharacterId: null } spot ? new MapPoint(spot.X, spot.Y) : null, request.Area?.AtCharacterId);
        var plan = await PlanAsync(request.X);
        if (plan.Refusal != null)
            throw new PowerCastRefusedException(plan.Refusal);

        var casterHidden = ActivityLogVisibility.HiddenFromPlayers(caster);
        var penalty = ActionAbilityScore.MultipleActionPenalty(caster);
        var failRounds = PowerCasting.FailPenaltyRounds(settings);
        var extraTV = PowerOptions.ExtraTV(settings, request);
        var subtle = PowerOptions.IsSubtle(settings, request);
        var optionsNote = PowerOptions.Describe(settings, request);

        var broke = CombatService.EndConcentrationForAction(caster, $"Cast {power.Name}");
        await castPoints.PayAsync();
        PayActionOf(caster, power, request);
        var xPaid = _resolver.PayPower(caster, "X", request.X, request.XPool, request.DriveVitality, request.MaxDrives, 0);

        // X fell short of the range it was to buy: everything is spent; the place is checked again with the range paid for
        if (xPaid.Amount < request.X && plan.Known && (await PlanAsync(xPaid.Amount)).Refusal is { } shortRefusal)
        {
            caster = await caster.SaveAsync();
            return new CasterCast(new PowerCastOutcome(
                $"{caster.Name}'s {power.Name} falls short ({string.Join("; ", xPaid.Parts)}): {shortRefusal}",
                Started: false, Succeeded: false, SuccessValue: null, broke, caster.Id, TargetChanged: false,
                castPoints.Spent, casterHidden, subtle));
        }

        var roll = _resolver.Roll(power, request.Boost, penalty, extraTV);
        var (parts, sustainId) = _resolver.OnCaster(caster, power, roll, caster.Id, "a place", failRounds);
        parts.InsertRange(0, xPaid.Parts);
        if (optionsNote != null)
            parts.Insert(0, optionsNote);
        var pumped = roll.Succeeded
            ? _resolver.PayPower(caster, "pumped", request.Pump, request.PumpPool, request.DriveVitality, request.MaxDrives,
                xPaid.Drives)
            : new PowerPaid(0, 0, []);
        parts.AddRange(pumped.Parts);
        var points = xPaid.Amount + pumped.Amount;

        PendingPlace? pending = null;
        string? gmLine = null;
        string? seen = null;
        if (roll.Succeeded)
        {
            var damageSV = PowerPlaces.DamageSV(settings, roll.SuccessValue, points);
            var what = PlaceWhat(settings, effectName, damageSV);
            var lasts = settings.Lasting.Kind == PowerLastingKind.Sustained
                ? "while it is sustained"
                : $"for {PlaceTime(settings.Delivery.PlaceSeconds ?? 0)}";
            var name = PowerPlaces.RegionName(caster.Name, power.Name, subtle);
            if (plan.Known)
            {
                var from = new MapRegionPowerDto
                {
                    CasterId = caster.Id,
                    CasterName = caster.Name,
                    PowerName = power.Name,
                    EndsAtSeconds = settings.Lasting.Kind == PowerLastingKind.Sustained
                        // On the table's clock, which ends it (a caster's own clock can be ahead of it)
                        ? null : tableNow + Math.Max(1, settings.Delivery.PlaceSeconds ?? 0),
                    SustainId = sustainId,
                    GmOnly = casterHidden,
                    // Rocky 2026-12-16: only a visible place is drawn on players' maps
                    Visible = PowerCasting.IsVisible(settings),
                    // Stage 11: what the place's trigger puts on someone carries the power's tags and the outside
                    // sources its cost drew on, so it is suppressed and dispelled as the power is
                    PowerTags = settings.Tags.Count > 0 ? [.. settings.Tags] : null,
                    PowerSources = PowerSuppression.SourceIdsOf(settings) is { Count: > 0 } placeSources ? [.. placeSources] : null
                };
                try
                {
                    var (sceneId, region, casterInside) = await _places.DrawAsync(table.Id, caster.Id, doc => PowerPlaces.Draw(doc, plan.Template!,
                        plan.MetersPerSquare, settings, name, from, settings.Outcome.EffectTemplateId, effectName, damageSV));
                    parts.Add($"{what} {lasts}");
                    // Warned, never refused (stage 6): as the region's trigger reads it, the caster's token's middle inside
                    if (casterInside)
                        parts.Add(PowerCasting.CaughtWarning(caster.Name, power.Name));
                    pending = new PendingPlace(table.Id, sceneId, region, plan.Template!, plan.MetersPerSquare,
                        ClearOfCaster: subtle || casterHidden, plan.AimedAtCaster);
                    seen = $"{name}: {what} {lasts}.";
                }
                catch (InvalidOperationException ex)
                {
                    // The scene changed since it was aimed (or is full): the cast stands, the GM applies it by hand
                    parts.Add($"it couldn't be drawn on the map ({ex.Message})");
                    gmLine = $"GM: apply {caster.Name}'s {power.Name} by hand ({what} {lasts}).";
                    // Nothing on the map to sustain: the concentration drains nothing (the GM's by hand)
                    if (PowerCastResolver.DropSustain(caster, sustainId) != null)
                        sustainId = null;
                }
            }
            else
            {
                // No battle map up (decision 11): a note to the GM, who applies it by hand
                var where = request.Area switch
                {
                    { AtCharacterId: int at } => $"around {(at == caster.Id ? caster.Name : await NameOrNullAsync(at) ?? "the character it was aimed at")}",
                    { } spot => $"at {MapQueries.SpotText(new MapPoint(spot.X, spot.Y))}",
                    _ => "where it was aimed"
                };
                parts.Add($"{what} {lasts}");
                gmLine = $"GM: there's no battle map up: apply {caster.Name}'s {power.Name} {where} by hand ({PlaceShape(settings)}; {what} {lasts}).";
                seen = $"{power.Name}: {what} {lasts}.";
            }
            if (sustainId != null)
                parts.Add(PowerCastResolver.SustainNote(power));
            if (PowerScales.ReportedText(settings, roll.SuccessValue) is { } told)
                parts.Add(told);
        }
        caster = await caster.SaveAsync();
        return new CasterCast(new PowerCastOutcome(
            PowerCastResolver.Describe(caster.Name, power.Name, null, roll, parts),
            Started: false, roll.Succeeded, roll.SuccessValue, broke, caster.Id, TargetChanged: false, castPoints.Spent,
            casterHidden, subtle)
        {
            GmMessage = gmLine,
            // A subtle cast (decision 39): players see what the place does, not who cast it
            PlayersMessage = subtle ? seen : null
        }, Place: pending);
    }

    // A character's name for a note, or null when it is gone
    private async Task<string?> NameOrNullAsync(int characterId)
    {
        try
        {
            return (await _characterDal.GetCharacterAsync(characterId)).Name;
        }
        catch (NotFoundException)
        {
            return null;
        }
    }

    // What a place does to whoever is in it: "Scorched and SV 5 Energy damage on whoever comes in, magical darkness"
    private static string PlaceWhat(PowerSettings settings, string? effectName, int? damageSV)
    {
        var on = new List<string>();
        if (effectName != null)
            on.Add(effectName);
        if (damageSV != null)
            on.Add($"SV {damageSV} {settings.Outcome.DamageType!.Trim()} damage");
        var what = new List<string>();
        if (on.Count > 0)
            what.Add($"{PowerCasting.JoinNames(on)} on whoever {settings.Delivery.PlaceWhen switch
            {
                PowerPlaceWhen.Enters => "comes in",
                PowerPlaceWhen.EndsRoundInside => "ends a round in it",
                _ => "comes in or ends a round in it"
            }}");
        if (settings.Delivery.PlaceDarkness)
            what.Add("magical darkness");
        if (settings.Delivery.PlaceTerrain == MapTerrain.Difficult)
            what.Add("difficult terrain");
        return what.Count > 0 ? string.Join(", ", what) : "nothing to see";
    }

    // "a circle of 3 m radius", "a cone 9 m long", "a line 12 m long"
    private static string PlaceShape(PowerSettings settings)
    {
        var size = (settings.Delivery.AreaMeters ?? 0).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);
        return settings.Delivery.AreaShape switch
        {
            PowerAreaShape.Cone => $"a cone {size} m long",
            PowerAreaShape.Line => $"a line {size} m long",
            _ => $"a circle of {size} m radius"
        };
    }

    // "3 rounds", "1 minute", "2 hours", "90 seconds"
    internal static string PlaceTime(int seconds)
    {
        static string Of(int n, string unit) => $"{n} {unit}{(n == 1 ? "" : "s")}";
        if (seconds > 0 && seconds % 3600 == 0)
            return Of(seconds / 3600, "hour");
        if (seconds > 0 && seconds % 60 == 0)
            return Of(seconds / 60, "minute");
        if (seconds > 0 && seconds % GameRules.SecondsPerRound == 0)
            return Of(seconds / GameRules.SecondsPerRound, "round");
        return Of(seconds, "second");
    }

    // An area or a chain (design/POWERS.md "Built (stage 6)"): its targets picked and checked (the area's from the map, a
    // chain's in the caster's order; without a map, the ones the caster names), then paid once and rolled once as any cast;
    // a success starts an exchange (a power rolled against the targets' defense or resistance) or an offer per target once
    // the caster is saved
    private async Task<CasterCast> CastOnManyAsync(CharacterEdit caster, CastablePower power, CastRequest request,
        GameTable? table, long tableNow, long now)
    {
        var settings = power.Power;
        if (table == null)
            throw new PowerCastRefusedException($"{power.Name} reaches others: {caster.Name} isn't at a table with anyone.");
        var isAttack = PowerCasting.IsAttack(settings);
        var chain = settings.Delivery.Kind == PowerDeliveryKind.Chain;

        if (PowerCasting.IsResisted(settings) && !string.IsNullOrWhiteSpace(settings.Check.ResistWith)
            && !PowerResistance.IsKnown(settings.Check.ResistWith, caster.SkillDefinitions))
            throw new PowerCastRefusedException(
                $"{power.Name} is resisted with \"{settings.Check.ResistWith?.Trim()}\", which is no attribute or skill: the GM fixes it in the skill editor.");

        string? effectName = null;
        if (settings.Outcome.EffectTemplateId is int templateId)
        {
            var template = await _templateDal.GetTemplateAsync(templateId) is { IsActive: true } active ? active
                : throw new PowerCastRefusedException($"{power.Name}'s effect has been deleted: the GM sets it again in the skill editor.");
            effectName = template.Name;
            // Each target is someone else: harmful only on targets who defend or resist
            if (PowerCasting.HarmfulRefusal(power, template, isAttack) is { } harmful)
                throw new PowerCastRefusedException(harmful);
        }

        var castPoints = await PlanPointsAsync(caster, power, request, table, tableNow,
            payment => PowerCasting.Refusal(caster, power, request, targetIsCaster: false, payment.SourceRefusal, payment.SourceName));

        // Its targets, checked with the reach the X asked for buys
        var picked = await PickTargetsAsync(caster, power, request, table, request.X);
        var hiddenNpc = picked.Targets.Where(t => t.IsNpc && !t.VisibleToPlayers).ToList();
        var shownTargets = picked.Targets.Except(hiddenNpc).ToList();
        var casterHidden = ActivityLogVisibility.HiddenFromPlayers(caster);

        var penalty = ActionAbilityScore.MultipleActionPenalty(caster);
        var failRounds = PowerCasting.FailPenaltyRounds(settings);
        var extraTV = PowerOptions.ExtraTV(settings, request);
        var subtle = PowerOptions.IsSubtle(settings, request);
        var optionsNote = PowerOptions.Describe(settings, request);

        var broke = CombatService.EndConcentrationForAction(caster, $"Cast {power.Name}");
        await castPoints.PayAsync();
        PayActionOf(caster, power, request);
        var xPaid = _resolver.PayPower(caster, "X", request.X, request.XPool, request.DriveVitality, request.MaxDrives, 0);

        // X fell short of the reach it was to buy: everything is spent; the area or the chain's first target is checked
        // again with the reach paid for
        if (xPaid.Amount < request.X)
        {
            try
            {
                picked = await PickTargetsAsync(caster, power, request, table, xPaid.Amount);
            }
            catch (PowerCastRefusedException ex)
            {
                caster = await caster.SaveAsync();
                return new CasterCast(new PowerCastOutcome(
                    $"{caster.Name}'s {power.Name} falls short ({string.Join("; ", xPaid.Parts)}): {ex.Message}",
                    Started: false, Succeeded: false, SuccessValue: null, broke, caster.Id, TargetChanged: false,
                    castPoints.Spent, casterHidden, subtle));
            }
            hiddenNpc = picked.Targets.Where(t => t.IsNpc && !t.VisibleToPlayers).ToList();
            shownTargets = picked.Targets.Except(hiddenNpc).ToList();
        }

        var roll = _resolver.Roll(power, request.Boost, penalty, extraTV);
        var (parts, _) = _resolver.OnCaster(caster, power, roll, caster.Id, caster.Name, failRounds);
        parts.InsertRange(0, xPaid.Parts);
        if (optionsNote != null)
            parts.Insert(0, optionsNote);
        var pumped = roll.Succeeded
            ? _resolver.PayPower(caster, "pumped", request.Pump, request.PumpPool, request.DriveVitality, request.MaxDrives,
                xPaid.Drives)
            : new PowerPaid(0, 0, []);
        parts.AddRange(pumped.Parts);
        var points = xPaid.Amount + pumped.Amount;

        // What each target faces, named as the players may know them (an NPC the GM hid: the GM's line only)
        string Names(IEnumerable<Character> targets) => PowerCasting.JoinNames(targets.Select(t => t.Name));
        string What(IEnumerable<Character> targets) => isAttack
            ? PowerCasting.IsResisted(settings)
                ? $"{Names(targets)} resist{(targets.Count() == 1 ? "s" : "")} with {settings.Check.ResistWith!.Trim()} against AV {roll.Total}"
                : $"{Names(targets)} defend{(targets.Count() == 1 ? "s" : "")} against AV {roll.Total}"
            : PowerOffers.Holds(settings) ? $"waiting for {Names(targets)} to accept or resist it" : $"on {Names(targets)}";
        var gmLines = new List<string>();
        if (roll.Succeeded)
        {
            if (shownTargets.Count > 0)
                parts.Add(What(shownTargets));
            else if (hiddenNpc.Count == 0)
                parts.Add(chain ? "it reaches no one" : "it catches no one");
            // An area can catch its own caster (design/POWERS.md "Built (stage 6)": a warning, never a refusal)
            if (picked.Targets.Any(t => t.Id == caster.Id))
                parts.Add(PowerCasting.CaughtWarning(caster.Name, power.Name));
            if (hiddenNpc.Count > 0)
                gmLines.Add($"{caster.Name}'s {power.Name} also reaches {Names(hiddenNpc)}, hidden from the players: {What(hiddenNpc)}.");
            if (picked.Hidden.Count > 0)
                gmLines.Add($"{PowerCasting.JoinNames(picked.Hidden)} {(picked.Hidden.Count == 1 ? "is" : "are")} in {caster.Name}'s {power.Name} too, hidden from the players (GM: apply it by hand, the cast's total {roll.Total}, SV {PowerCasting.Signed(roll.SuccessValue)}).");
            if (PowerScales.ReportedText(settings, roll.SuccessValue) is { } told)
                parts.Add(told);
        }
        caster = await caster.SaveAsync();

        var outcome = new PowerCastOutcome(
            PowerCastResolver.Describe(caster.Name, power.Name, null, roll, parts),
            Started: false, roll.Succeeded, roll.SuccessValue, broke, caster.Id, TargetChanged: false, castPoints.Spent,
            casterHidden, subtle)
        {
            GmMessage = gmLines.Count > 0 ? string.Join(" ", gmLines) : null
        };
        if (!roll.Succeeded)
            return new CasterCast(outcome);

        var attacks = new List<PendingAttack>();
        var offers = new List<PowerOffer>();
        foreach (var target in picked.Targets)
        {
            // An NPC players can't see, or a caster they can't: that target's lines are the GM's only
            var targetGmOnly = casterHidden || target.IsNpc && !target.VisibleToPlayers;
            if (isAttack)
                // The area or the chain reached it, not the caster's line: no map facts between them (Built (stage 6))
                attacks.Add(new PendingAttack(table.Id, caster.Name, target.Id, target.Name,
                    AttackData(power, roll, points, xPaid.Amount, caster.Id, null, target.Name, now, effectName)));
            else if (PowerOffers.Holds(settings))
                offers.Add(PowerOffers.Make(table.Id, caster, target, power, roll, null, now, points, xPaid.Amount, subtle,
                    effectName, targetGmOnly));
        }
        return new CasterCast(outcome, Many: new PendingMany(table.Id, attacks, offers, picked.Area, picked.MetersPerSquare,
            chain ? picked.Targets.Select(t => t.Id).ToList() : [], hiddenNpc.Select(t => t.Id).ToHashSet(),
            ShowsCaster: !subtle && !casterHidden, AimedAtCaster: picked.AimedAtCaster, Visible: PowerCasting.IsVisible(settings)));
    }

    // The targets of an area or a chain (stage 6), as stored: who the area catches on the map (or, without one, whom the
    // caster names), or the chain's targets in the caster's order; each at the caster's table and alive. An area can catch
    // the caster (warned, never refused: Rocky 2026-12-15); a chain never reaches them.
    // `x` is the X paid toward range (a circle's middle, a chain's first target)
    private async Task<PickedTargets> PickTargetsAsync(CharacterEdit caster, CastablePower power, CastRequest request,
        GameTable table, int x)
    {
        var settings = power.Power;
        var roster = await _tableDal.GetTableCharactersAsync(table.Id);
        var staff = ThreaPrincipal.IsStaff(_applicationContext.User)
            || ThreaPrincipal.AgentTableId(_applicationContext.User) == table.Id;
        var range = PowerCasting.RangeWith(settings, x);

        // A character the caster names: at the table, alive, and (for a player) one the players see (the shared
        // check); the caster only in a circle (it can catch them: a warning, never a refusal; a chain jumps from
        // them, never back to them)
        async Task<Character> NamedAsync(int id, bool casterToo = false)
        {
            if (id == caster.Id && !casterToo)
                throw new PowerCastRefusedException($"{power.Name} doesn't reach its own caster: pick others.");
            return await CheckTargetAtTableAsync(caster, table, id,
                row => $"{row.Name} is dead: {power.Name} can't reach them.");
        }

        var named = request.TargetIds.Distinct().ToList();
        if (settings.Delivery.Kind == PowerDeliveryKind.Chain)
        {
            if (named.Count == 0)
                throw new PowerCastRefusedException($"Pick {power.Name}'s first target.");
            if (named.Count != request.TargetIds.Count)
                throw new PowerCastRefusedException($"{power.Name} reaches each target once.");
            var most = 1 + Math.Max(0, settings.Delivery.ChainJumps);
            if (named.Count > most)
                throw new PowerCastRefusedException($"{power.Name} reaches at most {most} targets.");
            var targets = new List<Character>();
            foreach (var id in named)
                targets.Add(await NamedAsync(id));

            // On the map: the caster sees each one (it aims them), the first within range, each next within a jump
            var facts = await _mapQueries.GetFactsAsync(table.Id, caster.Id, named);
            // With the caster on the map, a target the caller learns nothing of (a token not shown to players) isn't seen
            var onMap = !staff && await _mapQueries.PostureOfAsync(table.Id, caster.Id) != null;
            // (one with no token on the scene has no map facts, as for one target: nothing to refuse)
            foreach (var target in targets)
                if (facts[target.Id] is { Known: true, CanSee: false }
                    || onMap && !facts[target.Id].Known && await _mapQueries.HasTokenAsync(table.Id, target.Id))
                    throw new PowerCastRefusedException($"You can't see {target.Name}.");
            if (PowerCasting.MapRefusal(facts[targets[0].Id], power, targets[0].Name, x) is { } first)
                throw new PowerCastRefusedException(first);
            var jump = settings.Delivery.ChainMeters ?? 0;
            for (var i = 1; i < targets.Count; i++)
            {
                var link = await _mapQueries.GetFactsAtResolutionAsync(table.Id, targets[i - 1].Id, targets[i].Id);
                if (!link.Known)
                    continue;
                var meters = link.Meters.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);
                if (!link.HasLineOfSight)
                    throw new PowerCastRefusedException(
                        $"{power.Name} can't jump from {targets[i - 1].Name} to {targets[i].Name}: a wall is in the way.");
                if (link.Meters > jump + Map.MapGeometry.Epsilon)
                    throw new PowerCastRefusedException(
                        $"{power.Name} can't jump from {targets[i - 1].Name} to {targets[i].Name}: {meters} m apart; it jumps at most {jump.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)} m.");
            }
            return new PickedTargets(targets, [], null, 0);
        }

        // An area: on the map, whoever it catches; without one, whom the caster names
        var area = request.Area;
        var plan = await _mapQueries.PlanAreaAsync(table.Id, caster.Id, PowerCasting.TemplateKind(settings.Delivery.AreaShape),
            settings.Delivery.AreaMeters ?? 0, range,
            area is { AtCharacterId: null } spot ? new MapPoint(spot.X, spot.Y) : null, area?.AtCharacterId);
        if (!plan.Known)
        {
            if (named.Count == 0)
                throw new PowerCastRefusedException($"There's no battle map up: name whom {power.Name} catches.");
            var targets = new List<Character>();
            foreach (var id in named)
                // A circle can catch its caster; a cone or a line starts at them, so it never does
                targets.Add(await NamedAsync(id, casterToo: settings.Delivery.AreaShape == PowerAreaShape.Circle));
            return new PickedTargets(targets, [], null, 0);
        }
        if (plan.Refusal != null)
            throw new PowerCastRefusedException(plan.Refusal);
        var caught = new List<Character>();
        foreach (var target in plan.Targets)
            if (roster.Exists(tc => tc.CharacterId == target.CharacterId)
                && await _characterDal.GetCharacterAsync(target.CharacterId) is { DiedAtGameTime: null } row)
                caught.Add(row);
        return new PickedTargets(caught, plan.Hidden.Select(h => h.Name).ToList(), plan.Template, plan.MetersPerSquare,
            plan.AimedAtCaster);
    }

    // Whom an area or a chain reaches: its targets (as stored), the names of characters an area covers that the caller
    // isn't shown (for the GM's line), and the area as placed, for its map effect
    private sealed record PickedTargets(IReadOnlyList<Character> Targets, IReadOnlyList<string> Hidden, MapTemplate? Area,
        double MetersPerSquare, bool AimedAtCaster = false);

    /// <summary>
    /// Casts <paramref name="request"/>'s power as a reaction (design/POWERS.md "Built (stage 5e)": a defense, a counter) on
    /// <paramref name="caster"/>, loaded and saved by the caller in its unit of work: checked
    /// (<see cref="PowerCasting.ReactionRefusal"/>), paid as any cast (the action, ending concentration and parry mode;
    /// pools, sources, generic points and components) and rolled, whatever the roll; a failure against its own TV gets
    /// the fail penalty. Nothing of its outcome lands: the reaction is its roll. The caster's clock is brought up to its
    /// table's first.
    /// </summary>
    /// <exception cref="PowerCastRefusedException">It can't be cast (the message says why); nothing is paid.</exception>
    public async Task<ReactionRoll> ReactAsync(CharacterEdit caster, CastRequest request)
    {
        var power = PowerCasting.Find(caster, request.SkillId)
            ?? throw new PowerCastRefusedException($"{caster.Name} has no such power to cast.");
        var table = await _tableDal.GetTableForCharacterAsync(caster.Id);
        var tableNow = table != null ? CharacterChronicle.TableTime(table) : caster.CurrentGameTimeSeconds;
        if (caster.CurrentGameTimeSeconds < tableNow)
            caster.CurrentGameTimeSeconds = tableNow;
        if (power.Power.Outcome.EffectTemplateId is int templateId
            && await _templateDal.GetTemplateAsync(templateId) is not { IsActive: true })
            throw new PowerCastRefusedException($"{power.Name}'s effect has been deleted: the GM sets it again in the skill editor.");

        var points = await PlanPointsAsync(caster, power, request, table, tableNow,
            payment => PowerCasting.ReactionRefusal(caster, power, request, payment.SourceRefusal, payment.SourceName));

        // Read before the action is paid, as for any action
        var penalty = ActionAbilityScore.MultipleActionPenalty(caster);
        var broke = CombatService.EndConcentrationForAction(caster, $"Cast {power.Name}");
        try
        {
            await points.PayAsync();
        }
        catch (PowerCastRefusedException ex)
        {
            // Not a refusal once paying has begun: it fails the caller's unit of work, so nothing paid stays
            throw new InvalidOperationException(ex.Message, ex);
        }
        PayActionOf(caster, power, request);

        var roll = _resolver.Roll(power, request.Boost, penalty, PowerOptions.ExtraTV(power.Power, request));
        // A failure's penalty; a success starts nothing on the caster (no treatment, nothing sustained): nothing lands
        List<string> parts = roll.Succeeded
            ? []
            : _resolver.OnCaster(caster, power, roll, caster.Id, caster.Name, PowerCasting.FailPenaltyRounds(power.Power)).Parts;
        if (PowerOptions.Describe(power.Power, request) is { } optionsNote)
            parts.Insert(0, optionsNote);
        return new ReactionRoll(power.Skill.Id, power.Name, roll.Total, roll.Text, roll.Succeeded, parts, broke);
    }

    // The cast's points, planned and checked: the pools and sources it draws on (paid the one way, PowerPoolPayment) and
    // the components it uses up (unless skipped: the caster's items not in use, by template). `refusal` is the cast's
    // check, given the plan (its sources' refusal and their names, review finding 4); it runs before the components are
    // looked for, as it always has.
    private async Task<CastPoints> PlanPointsAsync(CharacterEdit caster, CastablePower power, CastRequest request,
        GameTable? table, long tableNow, Func<PoolPayment, string?> refusal)
    {
        PoolPayment payment;
        try
        {
            payment = await _pools.PlanAsync(caster, table, tableNow, PowerCasting.PoolSpends(caster, power.Power, request), power.Name);
        }
        catch (InvalidOperationException ex)
        {
            throw new PowerCastRefusedException(ex.Message);
        }

        if (refusal(payment) is { } refused)
            throw new PowerCastRefusedException(refused);

        var components = PowerOptions.HasComponents(power.Power) && !request.SkipComponents
            ? PowerOptions.Components(power.Power) : new Dictionary<int, int>();
        List<CharacterItem> componentItems = [];
        if (components.Count > 0)
        {
            var owned = await _itemDal.GetCharacterItemsAsync(caster.Id);
            // In use: equipped, or socketed in something (a gem in a sword is never a component); stage 4
            var inUse = Items.ItemSockets.InUse(owned).Select(i => i.Id).ToHashSet();
            foreach (var item in owned
                         .Where(i => !inUse.Contains(i.Id) && Items.ItemSockets.HostOf(i, owned) == null
                                     && components.ContainsKey(i.ItemTemplateId) && i.StackSize > 0))
                // A component that holds other items isn't used up (its contents would be left nowhere)
                if ((await _itemDal.GetContainerContentsAsync(item.Id)).Count == 0)
                    componentItems.Add(item);
            var onHand = componentItems.GroupBy(i => i.ItemTemplateId).ToDictionary(g => g.Key, g => g.Sum(i => i.StackSize));
            var names = new Dictionary<int, string>();
            foreach (var id in components.Keys)
                names[id] = (await _itemTemplateDal.GetTemplateAsync(id))?.Name ?? $"item #{id}";
            if (PowerOptions.Refusal(caster, power, request, onHand, id => names[id]) is { } missing)
                throw new PowerCastRefusedException(missing);
        }
        return new CastPoints(this, caster.Id, power.Name, payment, components, componentItems);
    }

    // A cast's planned points: PayAsync pays the pools and sources (what it drew from outside sources goes in Spent) and
    // uses up the components, whatever the roll
    private sealed class CastPoints(PowerCastingService service, int casterId, string powerName, PoolPayment payment,
        IReadOnlyDictionary<int, int> components, List<CharacterItem> componentItems)
    {
        public List<string> Spent { get; } = [];

        public async Task PayAsync()
        {
            Spent.AddRange(await payment.PayAsync());
            foreach (var (templateId, needed) in components)
            {
                var left = needed;
                foreach (var item in componentItems.Where(i => i.ItemTemplateId == templateId))
                {
                    if (left <= 0)
                        break;
                    var take = Math.Min(left, item.StackSize);
                    item.StackSize -= take;
                    left -= take;
                    var used = await service._items.UpdateItemAsync(casterId, item);
                    if (!used.Success)
                        throw new PowerCastRefusedException(used.ErrorMessage ?? $"{powerName}'s components couldn't be used up.");
                }
            }
        }
    }

    // The cast's action (counted; with its boost) and its generic points (a cost that isn't an action)
    private static void PayActionOf(CharacterEdit caster, CastablePower power, CastRequest request)
    {
        CombatService.Charge(caster, request.Cost);
        var generic = PowerCasting.GenericCost(request.GenericPayment, power.Power.GenericCost);
        if (generic.AP > 0 || generic.FAT > 0)
            caster.ActionPoints.Pay(generic);
    }

    /// <summary>
    /// A cast power attack's side of the exchange (stage 5a): its AV the cast's total; a hit's damage of the power's type
    /// with the power's base damage and the power poured in that buys it (<see cref="PowerCasting.DamageBonus"/>, as a
    /// weapon's SV modifier); its effect, lengthened by power that buys duration; its reach with what X bought; and the
    /// map's facts when it was cast, so the map is read again when it resolves; what its target resists with (stage 5b),
    /// and its effect's name, so the target is told what it puts on them (decision 76).
    /// </summary>
    internal static TargetingAttackerData AttackData(CastablePower power, CastRoll roll, int points, int x, int casterId,
        MapTargetFacts? facts, string targetName, long castAt, string? effectName = null)
    {
        var settings = power.Power;
        var range = PowerCasting.RangeWith(settings, x);
        var dealsDamage = !string.IsNullOrWhiteSpace(settings.Outcome.DamageType);
        var bonus = PowerCasting.DamageBonus(settings, points);
        var data = new TargetingAttackerData
        {
            ActionType = TargetingActionType.PowerAttack,
            SkillId = power.Skill.Id,
            SkillName = power.Name,
            SkillAS = power.Skill.AbilityScore,
            WeaponName = power.Name,
            DamageType = DamageTypeNames.Parse(settings.Outcome.DamageType),
            WeaponSVModifier = bonus,
            WeaponDamageClass = 1,
            AttackerCharacterId = casterId,
            Reach = range <= 0 ? GameRules.MeleeReach : range,
            PowerAttack = new PowerAttackData
            {
                SkillId = power.Skill.Id,
                PowerName = power.Name,
                AV = roll.Total,
                RollText = roll.Text,
                DealsDamage = dealsDamage,
                DamageBonus = bonus,
                EffectTemplateId = settings.Outcome.EffectTemplateId,
                DurationPoints = PowerCasting.BuysNow(settings).HasFlag(PowerPumpBuys.Duration) ? points : 0,
                Range = range,
                CastAt = castAt,
                ResistWith = PowerCasting.IsResisted(settings) ? settings.Check.ResistWith?.Trim() : null,
                EffectName = effectName,
                Scale = settings.Outcome.Scale,
                ScaleReported = PowerScales.Reported(settings),
                // Stage 11: what the power removes when its hit lands, and what the effect it puts on carries
                DispelTags = settings.Outcome.DispelTags,
                PowerTags = settings.Tags,
                PowerSources = PowerSuppression.SourceIdsOf(settings)
            }
        };
        return facts is { Known: true }
            ? data.WithMap(facts, null, null, fillRange: false, fillMoving: false, targetName: targetName)
            : data;
    }

    // Records the X paid (and its Drives) on caster's running full-round cast, whose payload was stored as it started
    private static void RecordX(CharacterEdit caster, FullRoundActionPayload payload, PowerPaid x)
    {
        payload.Cast!.X = x.Amount;
        payload.Cast.DrivesMade = x.Drives;
        if (caster.GetConcentrationEffect() is { } effect && ConcentrationState.FromJson(effect.BehaviorState) is { } state)
        {
            state.DeferredActionPayload = payload.Serialize();
            effect.BehaviorState = state.Serialize();
        }
    }
}
