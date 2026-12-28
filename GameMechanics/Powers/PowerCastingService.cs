using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Principal;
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
    private readonly ITableDal _tableDal;
    private readonly ICharacterDal _characterDal;
    private readonly IMagicSchoolDal _schools;
    private readonly IServiceScopeFactory _scopes;
    private readonly PowerPlaces _places;
    private readonly PowerCastStarter _starter;
    private readonly ApplicationContext _applicationContext;
    private readonly IActivityLogService? _activityLog;
    private readonly ILogger<PowerCastResolver>? _logger;

    public PowerCastResolver(IDiceRoller dice, IChildDataPortal<EffectRecord> effectPortal, IEffectTemplateDal templateDal,
        CombatService combat, MapQueries mapQueries, PowerOfferTracker offers, IUnitOfWork unitOfWork,
        IPowerSourceDal sourceDal, ITableDal tableDal, ICharacterDal characterDal, IMagicSchoolDal schools,
        IServiceScopeFactory scopes, PowerPlaces places, PowerCastStarter starter,
        ApplicationContext applicationContext,
        IActivityLogService? activityLog = null, ILogger<PowerCastResolver>? logger = null)
    {
        _offers = offers;
        _unitOfWork = unitOfWork;
        _dice = dice;
        _effectPortal = effectPortal;
        _templateDal = templateDal;
        _combat = combat;
        _mapQueries = mapQueries;
        _sourceDal = sourceDal;
        _tableDal = tableDal;
        _characterDal = characterDal;
        _schools = schools;
        _scopes = scopes;
        _places = places;
        _starter = starter;
        _applicationContext = applicationContext;
        _activityLog = activityLog;
        _logger = logger;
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

    /// <summary>The table a completion runs at: the one the cast started at, stored when it started - a caster
    /// can be listed at more than one table, and the completion (its exchange, its re-planned targets, its
    /// region and its clock) belongs to the table the cast began at. A cast stored before that fell back to
    /// the caster's first table, as it did then.</summary>
    internal static Guid CompletionTableOf(CastPayload cast, CharacterEdit caster) =>
        cast.TableId != Guid.Empty ? cast.TableId : caster.TableIds.FirstOrDefault();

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
        // Where the target is now, as a targeted exchange reads the map again when it resolves; the facts ride
        // the attack's exchange too, read with the cast's own rights (in the time system's flow and unit of
        // work, with the rights the cast started with passed explicitly), and the range/sight refusal is read
        // as the ambient caller reads it - never weaker than the cast-now path's refusal
        MapTargetFacts? mapFacts = null;
        if (!ReferenceEquals(target, caster))
        {
            if (target.IsDead)
                return Line($"{caster.Name}'s casting of {name} completes, but {target.Name} is dead: nothing happens.");
            var mapNow = await MapNowAsync(caster, cast, power, target, cast.X);
            if (mapNow.Refusal is { } mapRefusal)
                return Line($"{caster.Name}'s casting of {name} on {target.Name} completes, but {mapRefusal} Nothing happens.");
            mapFacts = mapNow.Facts;
        }

        var now = caster.CurrentGameTimeSeconds;
        var roll = Roll(power, cast.Boost, cast.MultipleActionPenalty, cast.ExtraTV);
        // A full-round place's sustain names "a place", as the cast-now path's does (CastOnPlaceAsync): the
        // caster is not what the place is sustained on
        var sustainedTarget = PowerCasting.IsPlace(power.Power) ? "a place" : target.Name;
        var (parts, sustainId) = OnCaster(caster, power, roll, target.Id, sustainedTarget, cast.FailRounds);
        PowerPaid pumped = new(0, 0, []);
        if (roll.Succeeded && cast.Pump > 0)
        {
            // The casting is done: the AP it held is the caster's again, for the pump's Drives
            caster.ActionPoints.ReleaseHeld();
            pumped = PayPower(caster, "pumped", cast.Pump, cast.PumpPool, cast.DriveVitality, cast.MaxDrives, cast.DrivesMade);
        }
        parts.AddRange(pumped.Parts);

        // Stage 10c: a power attack, an area, a chain or a place completes as the cast-now path does it - the
        // exchange it starts, the targets it re-plans, the region it draws - once the time system's save commits.
        // The time system runs as the server, not as the player: the completion's map reads run in the time
        // system's own flow and unit of work - its batch holds the write lock, and a second connection would wait
        // on it - with the rights the cast started with passed to them explicitly, and the
        // exchanges are started as the caster's server-made principal. The same order the cast now routes in
        // (CastOnCasterAsync): an area or a
        // chain first (it may well be an attack, whose completion re-plans its targets rather than starting one
        // exchange on a single target), then a place, then the single-target attack. A sustained power whose
        // completion is refused drops its concentration, and the parts - the pump paid - stay
        // in the line.
        var settings = power.Power;
        if (PowerCasting.IsMultiTarget(settings))
            return await CompleteManyAsync(caster, power, cast, others, roll, parts, now, pumped.Amount, sustainId);
        if (PowerCasting.IsPlace(settings))
            return await CompletePlaceAsync(caster, power, cast, roll, parts, sustainId, now, pumped.Amount);
        if (PowerCasting.IsAttack(settings))
            return await CompleteAttackAsync(caster, power, cast, target!, roll, parts, now, pumped.Amount, sustainId, mapFacts);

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

    // ----- A full-round cast completing (stage 10c): the cast-now path's own work, at completion -----

    /// <summary>
    /// A full-round power attack's completion: the target was re-checked before the roll (gone, dead, the map's
    /// refusal - above), so a success starts the exchange the cast-now path starts (<see
    /// cref="PowerCastingService.AttackData"/>, the roll's total the AV, the map facts read at completion riding
    /// it - the color paid for `mana:any` the damage type), once the time system's save commits,
    /// as the caster's server-made principal. One it can't be started leaves the cast spent, and a line asks the
    /// GM to resolve it by hand, as the cast-now path does; a completion refused before the exchange starts drops
    /// the sustained concentration and keeps its parts in the line - as its effect deleted
    /// since the cast started does (the cast-now path refuses such a cast when it starts), and
    /// as a target now an NPC the players aren't shown does for a cast that started without the staff rights
    /// (as a chain's links and the start's target check treat one - the line doesn't name it,
    /// the GM-only note does, the parts stay in the line).
    /// </summary>
    private async Task<CastCompletion> CompleteAttackAsync(CharacterEdit caster, CastablePower power, CastPayload cast,
        CharacterEdit target, CastRoll roll, List<string> parts, long now, int pumpedAmount, Guid? sustainId,
        MapTargetFacts? mapFacts)
    {
        if (!roll.Succeeded)
            return new CastCompletion(Describe(caster.Name, power.Name, target.Name, roll, parts, "completes"), []);

        var settings = power.Power;
        // The target now an NPC the players aren't shown, and the cast started without the staff rights
        // as LinkAsync ends a chain at one, and CheckTargetAtTableAsync refuses one when
        // the cast picks it, the cast doesn't reach it - nothing happens: the line doesn't name the NPC (the
        // GM-only note does), a sustained concentration drops (defensive: an attack can't be sustained, so
        // there is none to drop today), and the parts - the pump paid - stay in the line
        if (!cast.StaffRights && target.IsNpc && !target.VisibleToPlayers)
        {
            parts.Add("nothing happens");
            if (DropSustain(caster, sustainId) is { } dropped)
                parts.Add(dropped);
            return new CastCompletion(
                Describe(caster.Name, power.Name, null, roll, parts, "completes"),
                [$"GM: {target.Name} has been hidden from the players since {caster.Name}'s {power.Name} started: the cast doesn't reach them."]);
        }
        // Its effect: still there, as the cast-now path checks when the cast starts - deleted or taken out of
        // use while the casting was going, the completion is refused as the place's
        // completion refuses it, and the GM resolves the cast by hand
        string? effectName = null;
        if (settings.Outcome.EffectTemplateId is int templateId)
        {
            var template = await _templateDal.GetTemplateAsync(templateId);
            if (template is not { IsActive: true })
            {
                parts.Add("its effect has been deleted: nothing happens");
                if (DropSustain(caster, sustainId) is { } dropped)
                    parts.Add(dropped);
                return new CastCompletion(
                    Describe(caster.Name, power.Name, target.Name, roll, parts, "completes"),
                    [$"GM: {caster.Name}'s {power.Name} can't land: its effect has been deleted - resolve it on {target.Name} by hand (AV {roll.Total})."]);
            }
            effectName = template.Name;
        }
        // The schools are read only when the cast paid any-school mana for a power that sets a damage type:
        // without either the power's own damage type stands, whatever school's mana it was paid with. A read
        // failing falls back to the power's own type, as the map reads' failures are handled
        var schools = await SchoolsForColorAsync(settings, cast.AnySchool, caster.Name, power.Name);
        var damageType = PowerCasting.DamageTypeFor(settings, cast.AnySchool, schools);
        var colorNote = PowerCasting.DamageColorNote(settings, cast.AnySchool, schools);
        // The exchange starts at the table the cast started at, wherever the caster is listed by then
        var tableId = CompletionTableOf(cast, caster);
        if (tableId == Guid.Empty || !caster.TableIds.Contains(tableId))
        {
            // The exchange can't be started where the cast started - the caster is off every table, or off
            // the one it cast at: the sustained concentration drops, and the parts (the pump paid) stay
            // in the line. No "defends" part: nobody defends - the GM resolves the cast by hand, and the
            // line doesn't say otherwise
            if (DropSustain(caster, sustainId) is { } dropped)
                parts.Add(dropped);
            return new CastCompletion(
                Describe(caster.Name, power.Name, target.Name, roll, parts, "completes"),
                [$"GM: {caster.Name} isn't at the table the cast started at anymore: resolve {caster.Name}'s {power.Name} on {target.Name} by hand (AV {roll.Total})."]);
        }
        parts.Add(PowerCastStarter.WhatMany(settings, roll, [target.Name]));
        // The color named when it decided the damage type, as the place's line names it
        if (PowerCasting.DamageColorPhrase(damageType, colorNote) is { } colorPhrase)
            parts.Add(colorPhrase);

        // The map facts read at completion ride the exchange, as the cast-now path's do:
        // the range, the cover and the sight between the two are read again when it resolves
        var attack = new PendingAttack(tableId, caster.Name, target.Id, target.Name,
            PowerCastingService.AttackData(power, roll, cast.X + pumpedAmount, cast.X, caster.Id, mapFacts, target.Name,
                now, effectName, damageType));
        // The exchange starts and the post-commit scope runs as the cast completion's principal for the caster,
        // scoped to the table the cast started at: the staff rights it may read the map with, and its table
        // membership, scoped to that table
        var principal = ThreaPrincipal.ForCastCompletion(caster.Id, cast.StaffRights, cast.StaffTableId, tableId);
        // The by-hand note keeps a hidden target, a hidden caster and a subtle cast on the GM's line, as the
        // cast-now path keeps them: it is the GM's only when the caster is hidden from the
        // players, the cast is subtle, or the target is an NPC the players aren't shown
        var noteGmOnly = cast.Subtle || Messaging.ActivityLogVisibility.HiddenFromPlayers(caster)
            || !ReferenceEquals(target, caster) && target.IsNpc && !target.VisibleToPlayers;
        _unitOfWork.AfterCommit(() => RunAfterCommit(tableId, principal,
            () => $"{caster.Name}'s {power.Name} didn't reach {target.Name} (GM: resolve it by hand, AV {roll.Total}).",
            async services =>
            {
                var starter = services.GetRequiredService<PowerCastStarter>();
                var started = await starter.StartAttackCoreAsync(caster.Id, attack, principal);
                if (started.Note != null)
                    PublishLine(attack.TableId, started.Note, gmOnly: noteGmOnly);
            }));
        return new CastCompletion(Describe(caster.Name, power.Name, target.Name, roll, parts, "completes"), []);
    }

    /// <summary>
    /// Runs a cast's post-commit work in a scope of its own once the time system's save commits (the scope that
    /// made the cast may be disposed by then), apart from the caller's async flow (as
    /// <see cref="AsCharacter.RunAsAsync"/> does: <see cref="ExecutionContext.SuppressFlow"/> with
    /// <see cref="Task.Run(Func{Task})"/> - neither the caller's unit of work nor its flow
    /// comes along), fire-and-forget (AfterCommit is synchronous): a failure is logged and told to the GM on
    /// the table's GM-only channel, never thrown into the (already committed)
    /// save or left unobserved - not even by the failure line's own telling, which is logged when it fails.
    /// <paramref name="failureLine"/> is built when a failure happens and covers only
    /// what the work hadn't started by then (an area's or a chain's line names only the targets left: what
    /// started is said per target as it starts, the map effect's playback failure is caught on its own, and
    /// when every target was dealt with the line says only that a follow-up note failed - there is nothing
    /// left to resolve by hand). The scope runs as <paramref name="principal"/>: the cast completion's principal
    /// for the caster for the work that changes the caster alone - an exchange's starts - and
    /// the ambient the time system had for a place's trigger dispatch (it acts on whoever is
    /// inside the place through the data portal, as the scene triggers do for whoever fires them, and only the
    /// completion's principal would reach the caster).
    /// </summary>
    private void RunAfterCommit(Guid tableId, IPrincipal principal, Func<string> failureLine, Func<IServiceProvider, Task> work)
    {
        // Apart from the caller's async flow, as AsCharacter.RunAsAsync does
        Task run;
        if (ExecutionContext.IsFlowSuppressed())
            run = Task.Run(RunInScopeAsync);
        else
            using (ExecutionContext.SuppressFlow())
                run = Task.Run(RunInScopeAsync);
        // Fire-and-forget (AfterCommit is synchronous); RunInScopeAsync never throws
        _ = run;

        async Task RunInScopeAsync()
        {
            try
            {
                await using var scope = _scopes.CreateAsyncScope();
                scope.ServiceProvider.GetRequiredService<ApplicationContext>().User = principal;
                await work(scope.ServiceProvider);
            }
            catch (Exception ex)
            {
                // The failure line's own telling can fail too (the log's publisher throwing): it is logged,
                // never thrown into the fire-and-forget task - RunInScopeAsync never throws
                try
                {
                    var line = failureLine();
                    _logger?.LogWarning(ex, "{FailureLine}", line);
                    PublishLine(tableId, line, gmOnly: true);
                }
                catch (Exception lineEx)
                {
                    _logger?.LogWarning(lineEx,
                        "A full-round cast completion's failure line couldn't be logged or published.");
                }
            }
        }
    }

    /// <summary>
    /// A full-round area's or chain's completion: what it reaches is re-planned now from the map as it stands (the
    /// aim the cast stored: who is in the area now; a chain's stored targets kept in order while each is still a
    /// valid next link, the chain ending at the first that isn't), read in the time system's own flow and unit of
    /// work with the rights the cast started with (with the staff rights the cast started with, when it had
    /// them, passed explicitly - the batch holds its write lock, and a second connection would wait on it), then
    /// per target what the cast-now path does once its caster is saved (the exchanges, the offers, the
    /// map effect), after the save commits, as the caster's server-made principal. No one in the area now, and a
    /// chain that reaches no one: the line says so, the cast stays spent, and a GM-only line tells the GM to
    /// resolve the cast by hand with the real reason: no map was up at the completion and the
    /// cast stored no targets to fall back on, or the cast stored no aim and none of its named
    /// targets can be reached now. An area whose aim isn't there anymore to plan from carries the refusal into
    /// its line ("..., but &lt;refusal&gt; Nothing happens.") and the GM's by-hand note, dropping the sustain, as the
    /// place's refused aim does. A sustained power that reaches no one drops its concentration (defensive: an
    /// area or a chain can't be sustained). Its effect deleted since the cast started refuses the completion
    /// before the map is re-read, as the cast-now path refuses such a cast when it starts.
    /// </summary>
    private async Task<CastCompletion> CompleteManyAsync(CharacterEdit caster, CastablePower power, CastPayload cast,
        IReadOnlyDictionary<int, CharacterEdit>? others, CastRoll roll, List<string> parts, long now, int pumpedAmount,
        Guid? sustainId)
    {
        if (!roll.Succeeded)
            return new CastCompletion(Describe(caster.Name, power.Name, null, roll, parts, "completes"), []);

        var settings = power.Power;
        var chain = settings.Delivery.Kind == PowerDeliveryKind.Chain;
        // The cast is completed at the table it started at, wherever the caster is listed by then
        var tableId = CompletionTableOf(cast, caster);
        if (tableId == Guid.Empty || !caster.TableIds.Contains(tableId))
        {
            // The cast can't be started where it began - the caster is off every table, or off the one it
            // cast at: the sustained concentration drops, and the parts (the pump paid) stay in the line
            if (DropSustain(caster, sustainId) is { } dropped)
                parts.Add(dropped);
            return new CastCompletion(
                Describe(caster.Name, power.Name, null, roll, parts, "completes"),
                [$"GM: {caster.Name} isn't at the table the cast started at anymore: resolve {caster.Name}'s {power.Name} by hand."]);
        }

        // Its effect: still there, as the cast-now path checks when the cast starts - deleted or taken out of
        // use while the casting was going, the completion is refused as the place's
        // completion refuses it, before the map is re-read: no exchange carries an effect that is gone, and
        // the GM resolves the cast by hand
        string? effectName = null;
        if (settings.Outcome.EffectTemplateId is int templateId2)
        {
            var template = await _templateDal.GetTemplateAsync(templateId2);
            if (template is not { IsActive: true })
            {
                parts.Add("its effect has been deleted: nothing happens");
                if (DropSustain(caster, sustainId) is { } dropped)
                    parts.Add(dropped);
                return new CastCompletion(
                    Describe(caster.Name, power.Name, null, roll, parts, "completes"),
                    [$"GM: {caster.Name}'s {power.Name} can't land: its effect has been deleted - resolve it by hand (AV {roll.Total})."]);
            }
            effectName = template.Name;
        }

        // The schools are read only when the cast paid any-school mana for a power that sets a damage type:
        // without either the power's own damage type stands, whatever school's mana it was paid with. A read
        // failing falls back to the power's own type, as the map reads' failures are handled
        var manySchools = await SchoolsForColorAsync(settings, cast.AnySchool, caster.Name, power.Name);
        var damageType = PowerCasting.DamageTypeFor(settings, cast.AnySchool, manySchools);
        var colorNote = PowerCasting.DamageColorNote(settings, cast.AnySchool, manySchools);

        // What it reaches now, read as the cast started reading the map (in this flow and unit
        // of work - the time system's batch holds its write lock, and a second connection - a new scope, a
        // suppressed flow - would wait on it - with the cast's rights passed explicitly, the server-made
        // principal for its caster, carrying the staff rights the cast started with scoped to the table it
        // started at, and its membership scoped to that table too). The map read failing: the cast stays
        // spent, the parts - the pump paid -
        // stay in the line, the sustained concentration drops, and the GM resolves the cast by hand, as
        // MapNowAsync catches its own read's failure
        var principal = ThreaPrincipal.ForCastCompletion(caster.Id, cast.StaffRights, cast.StaffTableId, tableId);
        PickedTargets replan;
        try
        {
            replan = await _starter.ReplanManyAsync(caster, power, cast.Area, cast.TargetIds, cast.X, tableId, others,
                principal);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger?.LogWarning(ex, "{Caster}'s {Power} couldn't be re-planned at table {TableId}",
                caster.Name, power.Name, tableId);
            if (DropSustain(caster, sustainId) is { } dropped)
                parts.Add(dropped);
            return new CastCompletion(
                Describe(caster.Name, power.Name, null, roll, parts, "completes"),
                [$"GM: the map couldn't be read at completion: resolve {caster.Name}'s {power.Name} by hand (AV {roll.Total})."]);
        }
        // The aim isn't there anymore to plan from: the area can't be placed now - the line
        // says why ("..., but <refusal> Nothing happens."), the GM resolves the cast by hand (AV, SV, what it
        // does), and a sustained concentration drops, as CompletePlaceAsync's refused aim does (defensive: an
        // area or a chain can't be sustained - PowerCasting.NotYet - so there is none to drop today)
        if (replan.Refusal is { } refusal)
        {
            parts.Add($"{refusal} Nothing happens");
            if (DropSustain(caster, sustainId) is { } dropped)
                parts.Add(dropped);
            return new CastCompletion(
                Describe(caster.Name, power.Name, null, roll, parts, "completes"),
                [$"GM: {caster.Name}'s {power.Name} can't land: {refusal} - resolve it by hand (AV {roll.Total}, SV {PowerCasting.Signed(roll.SuccessValue)}, {DoesWhat(settings, effectName, damageType)})."]);
        }

        var hiddenNpc = replan.Targets.Where(t => t.IsNpc && !t.VisibleToPlayers).ToList();
        var shownTargets = replan.Targets.Except(hiddenNpc).ToList();
        var casterHidden = Messaging.ActivityLogVisibility.HiddenFromPlayers(caster);

        // What each target faces, named as the players may know them (an NPC the GM hid: the GM's line only)
        string Names(IEnumerable<Character> targets) => PowerCasting.JoinNames(targets.Select(t => t.Name));
        string What(IEnumerable<Character> targets) =>
            PowerCastStarter.WhatMany(settings, roll, [.. targets.Select(t => t.Name)]);
        var gmLines = new List<string>();
        if (shownTargets.Count > 0)
            parts.Add(What(shownTargets));
        else if (hiddenNpc.Count == 0)
            // The cast stored no aim and named targets none of which is reached now: the line says the real
            // reason, as the GM-only note does - not the area's "no one is in the area"
            parts.Add(chain ? "it reaches no one"
                : replan.NoAim ? "none of its targets can be reached"
                : replan.NoMap ? "there's no battle map up"
                : "no one is in the area");
        // The color named when it decided the damage type, as the place's line names it - and only when the
        // cast reaches someone: with no one reached there is nothing the color decided for
        if (replan.Targets.Count > 0 && PowerCasting.DamageColorPhrase(damageType, colorNote) is { } colorPhrase)
            parts.Add(colorPhrase);
        // Nothing reached and a sustained power: the concentration drops, as nothing took the
        // power's effect (a sustained area or a chain can't be cast - PowerCasting.NotYet - so this is the
        // defensive path)
        if (sustainId != null && replan.Targets.Count == 0 && DropSustain(caster, sustainId) is { } droppedNote)
            parts.Add(droppedNote);
        // An area can catch its own caster (design/POWERS.md "Built (stage 6)": a warning, never a refusal)
        if (replan.Targets.Any(t => t.Id == caster.Id))
            parts.Add(PowerCasting.CaughtWarning(caster.Name, power.Name));
        if (hiddenNpc.Count > 0)
            gmLines.Add($"{caster.Name}'s {power.Name} also reaches {Names(hiddenNpc)}, hidden from the players: {What(hiddenNpc)}.");
        if (replan.Hidden.Count > 0)
            gmLines.Add($"{PowerCasting.JoinNames(replan.Hidden)} {(replan.Hidden.Count == 1 ? "is" : "are")} in {caster.Name}'s {power.Name} too, hidden from the players (GM: apply it by hand, the cast's total {roll.Total}, SV {PowerCasting.Signed(roll.SuccessValue)}).");
        if (PowerScales.ReportedText(settings, roll.SuccessValue) is { } told)
            parts.Add(told);

        // Nothing is reached: "no one is in the area" alone would leave the GM to guess - a GM-only line tells
        // them to resolve the cast by hand (AV, SV, what it does), as the place's no-map note does - and says the
        // real reason. The cast stored no aim (it started without a map and named its targets):
        // when none of them is reached now, they are gone or out of reach, not the map's absence (a map may even
        // have gone up since - the completion does not re-plan it on it). The aim was there but no map was up at
        // the completion (the map was taken down, or the caster's token is off the scene, and
        // the cast stored no targets to fall back on): the no-map note
        if (replan.NoAim && replan.Targets.Count == 0)
            gmLines.Add($"GM: none of {caster.Name}'s {power.Name}'s named targets can be reached now: resolve it by hand "
                + $"(AV {roll.Total}, SV {PowerCasting.Signed(roll.SuccessValue)}, {DoesWhat(settings, effectName, damageType)}).");
        else if (replan.NoMap && replan.Targets.Count == 0)
            gmLines.Add($"GM: there's no battle map up: resolve {caster.Name}'s {power.Name} by hand "
                + $"(AV {roll.Total}, SV {PowerCasting.Signed(roll.SuccessValue)}, {DoesWhat(settings, effectName, damageType)}).");
        var many = _starter.BuildMany(tableId, caster, power, replan, roll, cast.X + pumpedAmount, cast.X, cast.Subtle,
            casterHidden, effectName, now, damageType);
        // The targets the post-commit work hasn't dealt with yet, in order: the work says what a target's exchange
        // or offer came to - started, or reported as one that couldn't be - and a failure it reports (one the
        // per-target starts and the map effect's playback don't catch) names only these, never the targets it had
        // dealt with before failing: a start that failed is already reported per target, never named twice. When
        // the list is empty at a failure - every target dealt with - there is nothing left to resolve by hand:
        // the failure is the follow-up's own (a note's publishing), and the line says only that a follow-up note
        // failed
        var unstarted = new List<string>(replan.Targets.Select(t => t.Name));
        // The exchanges start and the post-commit scope runs as the cast completion's principal for the caster
        // - the same one the completion's map reads were made with
        // The by-hand notes of targets the players are shown stay on the players' line only as the cast's own
        // would: a hidden caster's or a subtle cast's notes are the GM's only, and the
        // hidden targets' are split onto the GM's line as StartManyAsync does (many.HiddenTargets)
        var notesGmOnly = casterHidden || cast.Subtle;
        _unitOfWork.AfterCommit(() => RunAfterCommit(many.TableId, principal,
            () => unstarted.Count == 0
                ? $"{caster.Name}'s {power.Name} started, but a follow-up note failed (GM: check the table's log)."
                : $"{caster.Name}'s {power.Name} didn't reach {PowerCasting.JoinNames(unstarted)} (GM: resolve it by hand, AV {roll.Total}).",
            async services =>
            {
                var starter = services.GetRequiredService<PowerCastStarter>();
                var started = await starter.StartManyAsync(caster.Id, many, principal, name => unstarted.Remove(name));
                foreach (var note in started.Notes)
                    PublishLine(many.TableId, note, gmOnly: notesGmOnly);
                foreach (var note in started.GmNotes)
                    PublishLine(many.TableId, note, gmOnly: true);
            }));
        return new CastCompletion(Describe(caster.Name, power.Name, null, roll, parts, "completes"), gmLines);
    }

    // What the power does where it lands, for the GM's by-hand note: its damage and its effect,
    // or what it waits for, on each target the cast would have reached
    private static string DoesWhat(PowerSettings settings, string? effectName, string? damageType)
    {
        if (PowerCasting.IsAttack(settings))
        {
            var what = new List<string>();
            var damage = damageType ?? settings.Outcome.DamageType;
            if (!string.IsNullOrWhiteSpace(damage))
                what.Add($"{damage!.Trim()} damage{(settings.Outcome.BaseDamage > 0 ? $" ({settings.Outcome.BaseDamage} base)" : "")}");
            if (effectName != null)
                what.Add(effectName);
            return what.Count > 0 ? $"{string.Join(" and ", what)} on each it reaches" : "its effect on each it reaches";
        }
        if (PowerOffers.Holds(settings))
            return "each it reaches waits to accept or resist it";
        return effectName != null ? $"{effectName} on each it reaches" : "its effect on each it reaches";
    }

    /// <summary>
    /// A full-round place's completion: the aim re-planned now (in range and sight, as the cast checked it when it
    /// started; read in the time system's own flow and unit of work with the rights the cast started with passed
    /// explicitly), then the region drawn as the cast-now path draws it - in this unit of work,
    /// its trigger doing the power to whoever is in it - and once the save commits the region's explosion plays and
    /// whoever is in it is acted on. Refused now: nothing happens, the cast stays spent; a sustained place whose
    /// completion is refused drops its concentration, and the parts - the pump paid - stay in the line. A
    /// sustained place also re-checks its effect's duration, as the cast-now
    /// path checks it when the cast starts. Without a map: the GM applies it by hand. A subtle cast's players
    /// get the seen line the cast-now place path builds (<see cref="CastPayload.SeenLine"/>) in the drawn
    /// branch and the no-map and no-aim branches alike.
    /// </summary>
    private async Task<CastCompletion> CompletePlaceAsync(CharacterEdit caster, CastablePower power, CastPayload cast,
        CastRoll roll, List<string> parts, Guid? sustainId, long now, int pumpedAmount)
    {
        if (!roll.Succeeded)
            return new CastCompletion(Describe(caster.Name, power.Name, null, roll, parts, "completes"), []);

        var settings = power.Power;
        // The place is drawn at the table the cast started at, wherever the caster is listed by then
        var tableId = CompletionTableOf(cast, caster);
        if (tableId == Guid.Empty || !caster.TableIds.Contains(tableId))
        {
            // The place can't be drawn where the cast started - the caster is off every table, or off the
            // one it cast at: the sustained concentration drops, and the parts (the pump paid) stay in
            // the line
            if (DropSustain(caster, sustainId) is { } dropped)
                parts.Add(dropped);
            return new CastCompletion(
                Describe(caster.Name, power.Name, null, roll, parts, "completes"),
                [$"GM: {caster.Name} isn't at the table the cast started at anymore: resolve {caster.Name}'s {power.Name} by hand."]);
        }

        // The effect re-read now, as the cast-now path reads it: its name is what the place's
        // trigger puts on and names, and what the line and the GM's notes say; deleted since it started, the
        // place has nothing to put on. A sustained place re-checks its effect's duration too,
        // as the cast-now path checks it when the cast starts: the GM may have taken the duration out while the
        // casting was going, and an effect with none would outlast the place
        string? effectName = null;
        if (settings.Outcome.EffectTemplateId is int templateId)
        {
            var template = await _templateDal.GetTemplateAsync(templateId);
            if (template is not { IsActive: true })
            {
                parts.Add("its effect has been deleted: nothing happens");
                if (DropSustain(caster, sustainId) is { } dropped)
                    parts.Add(dropped);
                // The GM is told to resolve the cast by hand, as the attack's and the area's completions do
                return new CastCompletion(
                    Describe(caster.Name, power.Name, null, roll, parts, "completes"),
                    [$"GM: {caster.Name}'s {power.Name} can't land: its effect has been deleted - resolve it by hand (AV {roll.Total})."]);
            }
            if (settings.Lasting.Kind == PowerLastingKind.Sustained
                && EffectTemplate.DurationSecondsOf(template.DurationType, template.DefaultDurationValue) == null)
            {
                // The effect would outlast the sustained place (the cast-now path's own check, CastOnPlaceAsync,
                // repeated now): the completion is refused as the other refusals' are - the concentration drops,
                // the parts stay in the line, and the GM is told
                parts.Add($"its effect, {template.Name}, has no duration of its own: it would outlast the place - nothing happens");
                if (DropSustain(caster, sustainId) is { } dropped)
                    parts.Add(dropped);
                return new CastCompletion(
                    Describe(caster.Name, power.Name, null, roll, parts, "completes"),
                    [$"GM: {caster.Name}'s {power.Name} is a sustained place whose effect, {template.Name}, has no duration of its own: it would outlast the place. The GM gives the effect a duration in the skill editor, or applies the cast by hand."]);
            }
            effectName = template.Name;
        }

        var damageSV = PowerPlaces.DamageSV(settings, roll.SuccessValue, cast.X + pumpedAmount);
        var paidSchool = cast.AnySchool;
        // The schools are read only when the cast paid any-school mana for a power that sets a damage type, and
        // a read failing falls back to the power's own damage type, as the map reads' failures are handled
        var schools = await SchoolsForColorAsync(settings, paidSchool, caster.Name, power.Name);
        var damageType = PowerCasting.DamageTypeFor(settings, paidSchool, schools);
        var colorNote = PowerCasting.DamageColorNote(settings, paidSchool, schools);
        // The line and the GM's notes name the cast's effect, as the cast-now path's do
        var what = PowerCastingService.PlaceWhat(settings, effectName, damageSV, damageType, colorNote);
        var lasts = settings.Lasting.Kind == PowerLastingKind.Sustained
            ? "while it is sustained"
            : $"for {PowerCastingService.PlaceTime(settings.Delivery.PlaceSeconds ?? 0)}";
        var subtle = cast.Subtle;
        var casterHidden = Messaging.ActivityLogVisibility.HiddenFromPlayers(caster);
        var name = PowerPlaces.RegionName(caster.Name, power.Name, subtle);

        // The place started without a battle map, so it stored no aim to re-plan from: a map
        // that went up since gives it nothing to be drawn at - the GM applies the cast by hand, as the no-map
        // branch does, never a silent "Nothing happens"
        if (cast.Area == null)
        {
            parts.Add($"{what} {lasts}");
            if (sustainId != null)
                parts.Add(SustainNote(power));
            if (PowerScales.ReportedText(settings, roll.SuccessValue) is { } toldNoAim)
                parts.Add(toldNoAim);
            // A subtle cast's players' line: what the place does, without its caster -
            // as the cast-now place path builds it (PlayersMessage = seen), the place not being drawn, by
            // the power's name
            if (subtle)
                cast.SeenLine = $"{power.Name}: {what} {lasts}.";
            return new CastCompletion(
                Describe(caster.Name, power.Name, null, roll, parts, "completes"),
                [$"GM: {caster.Name}'s {power.Name} started without a battle map and has no aim to be drawn at: apply it by hand ({PowerCastingService.PlaceShape(settings)}; {what} {lasts})."]);
        }

        // Where it goes now, read as the cast started reading the map (in this flow and unit of
        // work - the time system's batch holds its write lock, and a second connection - a new scope, a suppressed
        // flow - would wait on it - with the cast's rights passed explicitly, the server-made principal for its
        // caster, carrying the staff rights the cast started with scoped to the table it started at, and its
        // membership scoped to that table too). The map read
        // failing: the cast stays spent, the parts - the pump paid - stay in the line, the
        // sustained concentration drops, and the GM resolves the cast by hand, as MapNowAsync catches its own
        // read's failure
        var principal = ThreaPrincipal.ForCastCompletion(caster.Id, cast.StaffRights, cast.StaffTableId, tableId);
        Task<MapAreaPlan> PlanAsync(int x) => _mapQueries.PlanAreaAsync(tableId, caster.Id,
            PowerCasting.TemplateKind(settings.Delivery.AreaShape), settings.Delivery.AreaMeters ?? 0,
            PowerCasting.RangeWith(settings, x),
            cast.Area is { AtCharacterId: null } spot ? new MapPoint(spot.X, spot.Y) : null, cast.Area?.AtCharacterId,
            principal);
        MapAreaPlan plan;
        try
        {
            plan = await PlanAsync(cast.X);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger?.LogWarning(ex, "{Caster}'s {Power} couldn't be re-aimed at table {TableId}",
                caster.Name, power.Name, tableId);
            if (DropSustain(caster, sustainId) is { } dropped)
                parts.Add(dropped);
            return new CastCompletion(
                Describe(caster.Name, power.Name, null, roll, parts, "completes"),
                [$"GM: the map couldn't be read at completion: apply {caster.Name}'s {power.Name} by hand ({what} {lasts}, the cast's total {roll.Total})."]);
        }
        if (plan.Refusal != null)
        {
            // The aim isn't there anymore: the sustained concentration drops, and the parts
            // (the pump paid) stay in the line
            parts.Add($"{plan.Refusal} Nothing happens");
            if (DropSustain(caster, sustainId) is { } dropped)
                parts.Add(dropped);
            // The GM is told to resolve the cast by hand (AV, SV, what the place does), as the area's and the
            // attack's completions do
            return new CastCompletion(
                Describe(caster.Name, power.Name, null, roll, parts, "completes"),
                [$"GM: {caster.Name}'s {power.Name} can't land: {plan.Refusal} - resolve it by hand (AV {roll.Total}, SV {PowerCasting.Signed(roll.SuccessValue)}, {what})."]);
        }

        if (!plan.Known)
        {
            // No battle map up (decision 11): a note to the GM, who applies it by hand
            var where = cast.Area switch
            {
                { AtCharacterId: int at } => $"around {(at == caster.Id ? caster.Name : await NameOfAsync(at) ?? "the character it was aimed at")}",
                { } spot => $"at {MapQueries.SpotText(new MapPoint(spot.X, spot.Y))}",
                _ => "where it was aimed"
            };
            parts.Add($"{what} {lasts}");
            if (sustainId != null)
                parts.Add(SustainNote(power));
            if (PowerScales.ReportedText(settings, roll.SuccessValue) is { } told)
                parts.Add(told);
            // A subtle cast's players' line, as the cast-now place path builds it for the
            // no-map branch: what the place does, without its caster, by the power's name
            if (subtle)
                cast.SeenLine = $"{power.Name}: {what} {lasts}.";
            return new CastCompletion(
                Describe(caster.Name, power.Name, null, roll, parts, "completes"),
                [$"GM: there's no battle map up: apply {caster.Name}'s {power.Name} {where} by hand ({PowerCastingService.PlaceShape(settings)}; {what} {lasts})."]);
        }

        int sceneId;
        MapRegionDto region;
        bool casterInside;
        try
        {
            // The place ends on the moment it completes, timed on the clock that ends it: the table the cast
            // started at's clock, as it stands at completion - but the time system drives a completion inside a
            // time skip round by round, the table's clock already at the skip's end while the character's
            // clock stands at the round the completion happens in (the moment it completes), and an ordinary
            // advance never leaves the character's clock behind the table's (it can run ahead of it): the
            // earlier of the character's clock and the table's, never ahead of the table's own time
            var table = await _tableDal.GetTableAsync(tableId);
            var placeNow = Math.Min(now, CharacterChronicle.TableTime(table));
            var from = new MapRegionPowerDto
            {
                CasterId = caster.Id,
                CasterName = caster.Name,
                PowerName = power.Name,
                EndsAtSeconds = settings.Lasting.Kind == PowerLastingKind.Sustained
                    ? null : placeNow + Math.Max(1, settings.Delivery.PlaceSeconds ?? 0),
                SustainId = sustainId,
                GmOnly = casterHidden,
                // Rocky 2026-12-16: only a visible place is drawn on players' maps
                Visible = PowerCasting.IsVisible(settings),
                // Stage 11: what the place's trigger puts on someone carries the power's tags and the outside
                // sources its cost drew on, so it is suppressed and dispelled as the power is
                PowerTags = settings.Tags.Count > 0 ? [.. settings.Tags] : null,
                PowerSources = PowerSuppression.SourceIdsOf(settings) is { Count: > 0 } placeSources ? [.. placeSources] : null
            };
            (sceneId, region, casterInside) = await _places.DrawAsync(tableId, caster.Id, doc => PowerPlaces.Draw(doc, plan.Template!,
                plan.MetersPerSquare, settings, name, from, settings.Outcome.EffectTemplateId, effectName, damageSV,
                damageType));
        }
        catch (InvalidOperationException ex)
        {
            // The rule's own refusal - no scene up, the shape has no area on the map, the scene is full: the
            // cast stands, the GM applies it by hand, and the exception is logged, never thrown into the save
            _logger?.LogWarning(ex, "{Caster}'s {Power} couldn't be drawn at table {TableId}",
                caster.Name, power.Name, tableId);
            parts.Add($"it couldn't be drawn on the map ({ex.Message})");
            // Nothing on the map to sustain: the concentration drops, and its note stays in the line, as the
            // other refusals' do
            if (DropSustain(caster, sustainId) is { } dropped)
                parts.Add(dropped);
            return new CastCompletion(
                Describe(caster.Name, power.Name, null, roll, parts, "completes"),
                [$"GM: apply {caster.Name}'s {power.Name} by hand ({what} {lasts})."]);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Any other failure of the table read or of the draw: nothing rolls back - the time system catches
            // each character's completion and commits the batch whatever it throws - so nothing is left
            // half-done either (the draw saves the region last, after the reads that can fail): the cast stays
            // spent, the parts - the pump paid - stay in the line, the concentration drops, and the GM applies
            // the cast by hand, the exception logged
            _logger?.LogWarning(ex, "{Caster}'s {Power} couldn't be drawn at table {TableId}",
                caster.Name, power.Name, tableId);
            parts.Add("it couldn't be drawn on the map");
            if (DropSustain(caster, sustainId) is { } dropped)
                parts.Add(dropped);
            return new CastCompletion(
                Describe(caster.Name, power.Name, null, roll, parts, "completes"),
                [$"GM: apply {caster.Name}'s {power.Name} by hand ({what} {lasts})."]);
        }
        parts.Add($"{what} {lasts}");
        // Warned, never refused (stage 6): as the region's trigger reads it, the caster's token's middle inside
        if (casterInside)
            parts.Add(PowerCasting.CaughtWarning(caster.Name, power.Name));
        // The place started once the time system's save commits, as the cast-now path starts it, in a scope of
        // its own apart from the caller's flow. Its trigger dispatch
        // runs as the ambient the time system had: it acts on whoever is inside the place
        // through the data portal, as the scene triggers do for whoever fires them and as the cast-now path
        // runs it as the caller - the cast completion's principal for the caster would reach the caster alone
        // A failure is logged and told to the GM, never thrown into the (already
        // committed) save or left unobserved
        var triggerPrincipal = _applicationContext.User;
        _unitOfWork.AfterCommit(() => RunAfterCommit(tableId, triggerPrincipal,
            () => $"{caster.Name}'s {power.Name} didn't reach the place it was aimed at (GM: resolve it by hand, AV {roll.Total}).",
            async services => await services.GetRequiredService<PowerPlaces>().StartAsync(tableId, sceneId, region,
                plan.Template!, plan.MetersPerSquare, subtle || casterHidden, plan.AimedAtCaster,
                PowerCasting.IsVisible(settings))));
        if (sustainId != null)
            parts.Add(SustainNote(power));
        if (PowerScales.ReportedText(settings, roll.SuccessValue) is { } told2)
            parts.Add(told2);
        // A subtle cast's players' line: the same "seen" text the cast-now place path
        // builds (PlayersMessage = seen) - the region's name (for a subtle cast, the power's own, never its
        // caster's) and what the place does
        if (subtle)
            cast.SeenLine = $"{name}: {what} {lasts}.";
        return new CastCompletion(Describe(caster.Name, power.Name, null, roll, parts, "completes"), []);
    }

    // The schools the cast's any-school color is read from, cast now and at completion alike: read only when
    // the cast paid any-school mana for a power that sets a damage type (without either, the power's own damage
    // type stands, whatever school's mana it was paid with), and a data failure falls back to the power's own
    // damage type - the read failing, logged, never thrown into the committed save, which would roll the round's
    // batch back, as the map reads' failures are handled
    internal async Task<IReadOnlyList<MagicSchoolDefinition>> SchoolsForColorAsync(PowerSettings settings,
        string? paidSchool, string casterName, string powerName)
    {
        if (paidSchool == null || string.IsNullOrWhiteSpace(settings.Outcome.DamageType))
            return [];
        try
        {
            return await _schools.GetAllSchoolsAsync();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger?.LogWarning(ex, "The schools couldn't be read for {Caster}'s {Power}: the power's own damage type stands",
                casterName, powerName);
            return [];
        }
    }

    // A character's name for a note, or null when it is gone
    private async Task<string?> NameOfAsync(int characterId)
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

    // A line for the table once the time system's save commits (a full-round cast's own follow-up)
    private void PublishLine(Guid tableId, string message, bool gmOnly)
    {
        _logger?.LogInformation("{Line}", message);
        _activityLog?.Publish(new ActivityLogMessage
        {
            TableId = tableId,
            Message = message,
            Source = "Map",
            Category = ActivityCategory.Effect,
            GmOnly = gmOnly
        });
    }

    /// <summary>The map's facts for the cast now, and the range/sight refusal: the facts read with the cast's
    /// own rights - the server-made principal for its caster, passed explicitly, never the ambient caller's, so
    /// the exchange the attack starts carries what the caster's side sees - and the refusal read as the time
    /// system's ambient user reads it (often the GM, seeing every token: the refusal a cast's completion gives is
    /// no weaker than the cast-now path's, and a target the players can't see is not let off unchecked because
    /// the completion reads as the caster alone), and when the ambient can't read the map (a caller the table
    /// doesn't know), as the cast's own read gives it, so the completion never loses the caster's own map read.
    /// A cast that started without the staff rights, though, is never told of a token the players aren't shown
    /// the refusal's distance or position: when the cast's own facts say the target isn't known or seen by the
    /// caster's side, the ambient read decides only that it is refused, and the text is the cast's own facts'
    /// where they say anything and the generic "can't be seen" wording where they say nothing.
    /// Both reads run in this flow and unit of work (the time system's batch holds its write lock, and a second
    /// connection would wait on it); the cast's own read carries its rights explicitly - the staff rights the
    /// cast started with scoped to the table it started at, and its membership scoped to that table too -
    /// instead of swapping the shared context's user.</summary>
    private async Task<(MapTargetFacts? Facts, string? Refusal)> MapNowAsync(CharacterEdit caster, CastPayload cast,
        CastablePower power, CharacterEdit target, int x)
    {
        // The table the cast started at, as the rest of the completion uses
        var tableId = CompletionTableOf(cast, caster);
        if (tableId == Guid.Empty)
            return (null, null);
        // The facts that ride the exchange: read with the cast's own rights, as the cast started reading the map
        MapTargetFacts? facts = null;
        try
        {
            facts = await _mapQueries.GetFactsAsync(tableId, caster.Id, target.Id,
                ThreaPrincipal.ForCastCompletion(caster.Id, cast.StaffRights, cast.StaffTableId, tableId));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The cast's own read failing: the cast goes on as without a map, as before, the exception logged
            _logger?.LogWarning(ex, "{Caster}'s {Power} couldn't read the map's facts at completion: the cast goes on as without a map",
                caster.Name, power.Name);
        }
        // The range/sight refusal: read as the ambient caller reads it; when the ambient can't read the map, as
        // the cast's own read gives it. A cast that started without the staff rights, and the cast's own facts
        // say the target isn't known or seen by the caster's side (its token hidden from the players, or out of
        // its side's sight): the refusal never tells of that token - never its distance or position - the
        // ambient read deciding only that it is refused; the cast's own facts give the text where they say
        // anything (a target the caster's side doesn't see: "You can't see ..."), and the generic "can't be
        // seen" wording where they say nothing (an unknown token, or its read failing)
        try
        {
            var refusal = PowerCasting.MapRefusal(await _mapQueries.GetFactsAsync(tableId, caster.Id, target.Id),
                power, target.Name, x);
            if (refusal != null && !cast.StaffRights && facts is not { Known: true, CanSee: true })
            {
                var own = facts != null ? PowerCasting.MapRefusal(facts, power, target.Name, x) : null;
                refusal = own ?? $"You can't see {target.Name}.";
            }
            return (facts, refusal);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return (facts, facts != null ? PowerCasting.MapRefusal(facts, power, target.Name, x) : null);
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
    private readonly PowerCastStarter _starter;

    public PowerCastingService(IDataPortal<CharacterEdit> characterPortal, ICharacterDal characterDal, ITableDal tableDal,
        PowerPoolPayment pools, IEffectTemplateDal templateDal, IUnitOfWork unitOfWork, CombatService combat,
        PowerCastResolver resolver, MapQueries mapQueries, PowerOfferTracker offers, ApplicationContext applicationContext,
        ILogger<PowerCastingService> logger, ICharacterItemDal itemDal, IItemTemplateDal itemTemplateDal,
        ItemManagementService items, ExchangePayments exchange, MapEffectPublisher mapEffects, PowerPlaces places,
        PowerCastStarter starter)
    {
        _starter = starter;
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
        {
            var started = await _starter.StartManyAsync(casterId, many, _applicationContext.User);
            return cast.Outcome with
            {
                InteractionIds = started.InteractionIds,
                OfferIds = started.OfferIds,
                GmMessage = started.GmNotes.Count == 0 ? cast.Outcome.GmMessage
                    : string.Join(" ", new[] { cast.Outcome.GmMessage }.OfType<string>().Concat(started.GmNotes)),
                Message = started.Notes.Count == 0 ? cast.Outcome.Message
                    : $"{cast.Outcome.Message} {string.Join(" ", started.Notes)}"
            };
        }
        if (cast.Attack is { } attack)
            return await _starter.StartAttackAsync(casterId, cast.Outcome, attack, _applicationContext.User);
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
    /// chain's targets are checked as the cast picks them (<see cref="PowerCastStarter.PickTargetsAsync"/>), and a place is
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
            _ = await _starter.PickTargetsAsync(caster, power, request, table, request.X);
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
        var target = await _starter.CheckTargetAtTableAsync(caster, table2, targetId,
            row => $"{row.Name} is dead: {power.Name} can't help.");
        // The map between them, read as the cast reads it: the range and the line of sight
        var facts = await _mapQueries.GetFactsAsync(table2.Id, caster.Id, targetId);
        if (PowerCasting.MapRefusal(facts, power, target.Name, request.X) is { } mapRefusal)
            throw new PowerCastRefusedException(mapRefusal);
    }

    private sealed record CasterCast(PowerCastOutcome Outcome, PendingAttack? Attack = null, PowerOffer? Offer = null,
        PendingMany? Many = null, PendingPlace? Place = null);

    // A place drawn (stage 7), started once the caster and the scene are saved: its explosion, and those in it acted on
    private sealed record PendingPlace(Guid TableId, int SceneId, MapRegionDto Region, MapTemplate Template,
        double MetersPerSquare, bool ClearOfCaster, bool AimedAtCaster);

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
            targetRow = await _starter.CheckTargetAtTableAsync(caster, table, targetId,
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

        // The any-one-school mana (decision 51) actually paid, and the damage type it sets (stage 10c): the color
        // paid for `mana:any` decides the cast's SV damage type when it sets one (PowerCasting.DamageTypeFor),
        // and names itself in the line when it decided (PowerCasting.DamageColorNote). The schools are read only
        // when the power sets a damage type for the color to decide, and a failing read falls back to the
        // power's own type, as the guarded read at completion does (PowerCastResolver.SchoolsForColorAsync)
        var paidSchool = PowerCasting.AnySchoolOf(caster, AnySchoolPayment.For(power.Power, request), request.AnySchool);
        var schools = await _resolver.SchoolsForColorAsync(power.Power, paidSchool, caster.Name, power.Name);
        var damageType = PowerCasting.DamageTypeFor(power.Power, paidSchool, schools);
        var colorNote = PowerCasting.DamageColorNote(power.Power, paidSchool, schools);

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
                    Subtle = subtle,
                    // The any-school choice actually paid (decision 51): the color the completion takes the
                    // damage type from (stage 10c)
                    AnySchool = paidSchool,
                    // Whether the cast started with staff rights: the completion re-plans
                    // with the equivalent rights, scoped to the table the cast started at
                    StaffRights = table != null && await StartedWithStaff(table.Id),
                    StaffTableId = table?.Id ?? Guid.Empty,
                    // The table the completion runs at: the one the cast started at (a caster can be
                    // listed at more than one table)
                    TableId = table?.Id ?? Guid.Empty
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
            var attackParts = parts.ToList();
            if (roll.Succeeded)
            {
                attackParts.Add(PowerCasting.IsResisted(power.Power)
                    ? $"{targetName} resists with {power.Power.Check.ResistWith!.Trim()} against AV {roll.Total}"
                    : $"{targetName} defends against AV {roll.Total}");
                // The color named when it decided the damage type, as the place's line names it
                if (PowerCasting.DamageColorPhrase(damageType, colorNote) is { } colorPhrase)
                    attackParts.Add(colorPhrase);
            }
            var attackOutcome = new PowerCastOutcome(
                PowerCastResolver.Describe(caster.Name, power.Name, targetName, roll, attackParts),
                Started: false, roll.Succeeded, roll.SuccessValue, broke, targetId, TargetChanged: false, spent, gmOnly, subtle);
            return new CasterCast(attackOutcome, roll.Succeeded
                ? new PendingAttack(table!.Id, caster.Name, targetId, targetName,
                    AttackData(power, roll, points, xPaid.Amount, casterId, facts, targetName, now, effectName,
                        damageType))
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

        // The any-one-school mana (decision 51) actually paid, and the damage type it sets (stage 10c): the color
        // paid for `mana:any` decides the place's trigger damage type when it sets one. The schools are read only
        // when the power sets a damage type for the color to decide, and a failing read falls back to the
        // power's own type, as the guarded read at completion does (PowerCastResolver.SchoolsForColorAsync)
        var paidSchool = PowerCasting.AnySchoolOf(caster, AnySchoolPayment.For(settings, request), request.AnySchool);
        var schools = await _resolver.SchoolsForColorAsync(settings, paidSchool, caster.Name, power.Name);
        var damageType = PowerCasting.DamageTypeFor(settings, paidSchool, schools);
        var colorNote = PowerCasting.DamageColorNote(settings, paidSchool, schools);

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

        // A full round or longer (stage 10c): it starts as every full-round cast does - the aim checked now, the
        // pools paid now - and its completion re-plans the aim from the map as it stands then and draws the region
        var rounds = PowerOptions.RoundsWith(power, request.FasterSteps);
        if (rounds > 0)
        {
            await castPoints.PayAsync();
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
                    TargetId = caster.Id,
                    TargetName = caster.Name,
                    Boost = request.Boost,
                    MultipleActionPenalty = penalty,
                    FailRounds = failRounds,
                    Pump = request.Pump,
                    PumpPool = request.PumpPool,
                    DriveVitality = request.DriveVitality,
                    MaxDrives = request.MaxDrives,
                    ExtraTV = extraTV,
                    Subtle = subtle,
                    // The aim the completion re-plans from (stage 10c), stored only when the start planned on
                    // a map: without one there is no aim to draw at - the completion takes
                    // its no-aim branch (the GM applies the cast by hand) even if a map went up since. The
                    // any-school choice actually paid, and whether the cast started with staff rights,
                    // scoped to the table the cast started at
                    Area = plan.Known ? CastAreaPayload.From(request.Area) : null,
                    AnySchool = paidSchool,
                    StaffRights = await StartedWithStaff(table.Id),
                    StaffTableId = table.Id,
                    // The table the completion runs at: the one the cast started at
                    TableId = table.Id
                }
            };
            // Paid once it has started (as every full-round action): the action, then X with its Drives (before the
            // round's other AP is held), and the X paid recorded on the running action for when it completes
            var x = new PowerPaid(0, 0, []);
            var brokeFull = _combat.StartFullRoundAction(caster, payload, () =>
            {
                PayActionOf(caster, power, request);
                x = _resolver.PayPower(caster, "X", request.X, request.XPool, request.DriveVitality, request.MaxDrives, 0);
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
                $"{caster.Name} begins casting {power.Name} ({takes}){xNote}: it lands when the casting completes.",
                Started: true, Succeeded: null, SuccessValue: null, brokeFull, caster.Id, TargetChanged: false,
                castPoints.Spent, casterHidden, subtle));
        }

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
            var what = PlaceWhat(settings, effectName, damageSV, damageType, colorNote);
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
                        plan.MetersPerSquare, settings, name, from, settings.Outcome.EffectTemplateId, effectName, damageSV,
                        damageType));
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

    // What a place does to whoever is in it: "Scorched and SV 5 Energy damage on whoever comes in, magical darkness";
    // the damage type is the resolved one (stage 10c: the color paid for `mana:any` sets it when it sets one), named
    // when it decided it ("SV 5 Piercing damage (life's color)")
    internal static string PlaceWhat(PowerSettings settings, string? effectName, int? damageSV, string? damageType = null,
        string? colorNote = null)
    {
        var on = new List<string>();
        if (effectName != null)
            on.Add(effectName);
        if (damageSV != null)
            on.Add($"SV {damageSV} {(string.IsNullOrWhiteSpace(damageType) ? settings.Outcome.DamageType : damageType)!.Trim()} damage{(colorNote != null ? $" ({colorNote})" : "")}");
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
        if (Map.MapMovement.Describe(settings.Delivery.PlaceTerrain) is { } terrain)
            what.Add(terrain);
        return what.Count > 0 ? string.Join(", ", what) : "nothing to see";
    }

    // "a circle of 3 m radius", "a cone 9 m long", "a line 12 m long"
    internal static string PlaceShape(PowerSettings settings)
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

        // The any-one-school mana (decision 51) actually paid, and the damage type it sets (stage 10c): the color
        // paid for `mana:any` decides each target's exchange damage type when it sets one, and names itself in
        // the line when it decided (PowerCasting.DamageColorNote). The schools are read only when the power sets
        // a damage type for the color to decide, and a failing read falls back to the power's own type, as the
        // guarded read at completion does (PowerCastResolver.SchoolsForColorAsync)
        var paidSchool = PowerCasting.AnySchoolOf(caster, AnySchoolPayment.For(settings, request), request.AnySchool);
        var schools = await _resolver.SchoolsForColorAsync(settings, paidSchool, caster.Name, power.Name);
        var damageType = PowerCasting.DamageTypeFor(settings, paidSchool, schools);
        var colorNote = PowerCasting.DamageColorNote(settings, paidSchool, schools);

        // Its targets, checked with the reach the X asked for buys
        var picked = await _starter.PickTargetsAsync(caster, power, request, table, request.X);
        var hiddenNpc = picked.Targets.Where(t => t.IsNpc && !t.VisibleToPlayers).ToList();
        var shownTargets = picked.Targets.Except(hiddenNpc).ToList();
        var casterHidden = ActivityLogVisibility.HiddenFromPlayers(caster);

        var penalty = ActionAbilityScore.MultipleActionPenalty(caster);
        var failRounds = PowerCasting.FailPenaltyRounds(settings);
        var extraTV = PowerOptions.ExtraTV(settings, request);
        var subtle = PowerOptions.IsSubtle(settings, request);
        var optionsNote = PowerOptions.Describe(settings, request);

        // A full round or longer (stage 10c): it starts as every full-round cast does - everything checked and
        // paid now, the targets picked now - and its completion re-plans them from the map as it stands then
        var rounds = PowerOptions.RoundsWith(power, request.FasterSteps);
        if (rounds > 0)
        {
            await castPoints.PayAsync();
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
                    TargetId = caster.Id,
                    TargetName = caster.Name,
                    Boost = request.Boost,
                    MultipleActionPenalty = penalty,
                    FailRounds = failRounds,
                    Pump = request.Pump,
                    PumpPool = request.PumpPool,
                    DriveVitality = request.DriveVitality,
                    MaxDrives = request.MaxDrives,
                    ExtraTV = extraTV,
                    Subtle = subtle,
                    // The aim and the picked targets the completion re-plans from (stage 10c): the aim is stored
                    // only when the start planned on a map - without one the cast named its
                    // targets and stores them, and the completion reaches them (its no-aim branch) even if a map
                    // went up since. The any-school choice actually paid (decision 51), and whether the cast
                    // started with staff rights, scoped to the table the cast started at
                    Area = picked.Area != null ? CastAreaPayload.From(request.Area) : null,
                    // The named targets are the completion's fallback only without a map: an area the start
                    // planned on a map stores none (its completion re-plans whom it catches from the map), an
                    // area the start had no map for stores the ones it named, and a chain keeps its picked
                    // targets as it does now
                    TargetIds = picked.Area == null ? [.. request.TargetIds] : [],
                    AnySchool = paidSchool,
                    StaffRights = await StartedWithStaff(table.Id),
                    StaffTableId = table.Id,
                    // The table the completion runs at: the one the cast started at
                    TableId = table.Id
                }
            };
            // Paid once it has started (as every full-round action): the action, then X with its Drives (before the
            // round's other AP is held), and the X paid recorded on the running action for when it completes
            var x = new PowerPaid(0, 0, []);
            var brokeFull = _combat.StartFullRoundAction(caster, payload, () =>
            {
                PayActionOf(caster, power, request);
                x = _resolver.PayPower(caster, "X", request.X, request.XPool, request.DriveVitality, request.MaxDrives, 0);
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
                $"{caster.Name} begins casting {power.Name} ({takes}){xNote}: it lands when the casting completes.",
                Started: true, Succeeded: null, SuccessValue: null, brokeFull, caster.Id, TargetChanged: false,
                castPoints.Spent, casterHidden, subtle));
        }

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
                picked = await _starter.PickTargetsAsync(caster, power, request, table, xPaid.Amount);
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
        string What(IEnumerable<Character> targets) =>
            PowerCastStarter.WhatMany(settings, roll, [.. targets.Select(t => t.Name)]);
        var gmLines = new List<string>();
        if (roll.Succeeded)
        {
            if (shownTargets.Count > 0)
                parts.Add(What(shownTargets));
            else if (hiddenNpc.Count == 0)
                parts.Add(chain ? "it reaches no one" : "it catches no one");
            // The color named when it decided the damage type, as the place's line names it - and only when the
            // cast reaches someone: with no one reached there is nothing the color decided for
            if (picked.Targets.Count > 0 && PowerCasting.DamageColorPhrase(damageType, colorNote) is { } colorPhrase)
                parts.Add(colorPhrase);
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

        // What it does per target once the caster is saved: the one build a full-round cast's completion shares
        // (stage 10c)
        return new CasterCast(outcome, Many: _starter.BuildMany(table.Id, caster, power, picked, roll, points,
            xPaid.Amount, subtle, casterHidden, effectName, now, damageType));
    }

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

    // Whether the cast starts with staff rights: this table's GM's (or an administrator's) or its NPC agent's
    // (the agent acts for the GM) - read as MapQueries.SeesAllAsync reads them at the cast: this table's own
    // GM or its agent only, not every GM-role user everywhere. The payload carries it, and the
    // completion re-plans an area's, a chain's or a place's aim with the equivalent rights, so a hidden NPC the
    // cast reaches stays a target it reaches
    private Task<bool> StartedWithStaff(Guid tableId) => _mapQueries.SeesAllAsync(tableId);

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
        MapTargetFacts? facts, string targetName, long castAt, string? effectName = null, string? damageType = null)
    {
        var settings = power.Power;
        var range = PowerCasting.RangeWith(settings, x);
        // The damage type the cast's damage is (decision 51, stage 10c): the color paid for `mana:any` sets it when
        // it sets one (<see cref="PowerCasting.DamageTypeFor"/>); null when the power's own stands
        var dealt = string.IsNullOrWhiteSpace(damageType) ? settings.Outcome.DamageType : damageType;
        var dealsDamage = !string.IsNullOrWhiteSpace(dealt);
        var bonus = PowerCasting.DamageBonus(settings, points);
        var data = new TargetingAttackerData
        {
            ActionType = TargetingActionType.PowerAttack,
            SkillId = power.Skill.Id,
            SkillName = power.Name,
            SkillAS = power.Skill.AbilityScore,
            WeaponName = power.Name,
            DamageType = DamageTypeNames.Parse(dealt),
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
