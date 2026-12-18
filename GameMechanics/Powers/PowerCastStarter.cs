using System;
using System.Collections.Generic;
using System.Security.Principal;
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

/// <summary>Whom an area or a chain reaches: its targets (as stored), the names of characters an area covers that the
/// caller isn't shown (for the GM's line), and the area as placed, for its map effect. <see cref="NoMap"/>: the map
/// wasn't there to plan from - the aim was there, but a re-plan at a full-round cast's completion found no battle map
/// up (the completion tells the GM to resolve the cast by hand). <see cref="NoAim"/>: the cast stored
/// no aim to re-plan from (it started without a map and named its targets), so the targets are only
/// whom the cast stored; when none of them is reached now, the reason is that they are gone or out of reach, not the
/// map's absence. <see cref="Refusal"/>: the aim isn't there anymore to plan from (the completion says why in
/// its line, and the GM resolves the cast by hand).</summary>
public sealed record PickedTargets(IReadOnlyList<Character> Targets, IReadOnlyList<string> Hidden, MapTemplate? Area,
    double MetersPerSquare, bool AimedAtCaster = false, bool NoMap = false, bool NoAim = false, string? Refusal = null);

/// <summary>A power attack cast and paid, its exchange started once the caster is saved (stage 5a).</summary>
public sealed record PendingAttack(Guid TableId, string CasterName, int TargetId, string TargetName, TargetingAttackerData Data);

/// <summary>
/// An area's or a chain's success (stage 6), started once the caster is saved: an exchange or an offer per target, and
/// its map effect (the area's blast, the chain's beams). Built by the cast now and by a full-round cast completing
/// (design/POWERS.md "Built (stage 10c)": one path for both), and started once the save commits, as the caster.
/// </summary>
public sealed record PendingMany(Guid TableId, IReadOnlyList<PendingAttack> Attacks, IReadOnlyList<PowerOffer> Offers,
    MapTemplate? Area, double MetersPerSquare, IReadOnlyList<int> Chain, IReadOnlySet<int> HiddenTargets,
    bool ShowsCaster, bool AimedAtCaster, bool Visible = true);

/// <summary>What starting an area's or a chain's success came to, per target: the exchanges and offers started, and
/// the lines for the targets an exchange couldn't be started for (the cast stays spent either way).</summary>
public sealed record StartManyResult(IReadOnlyList<Guid> InteractionIds, IReadOnlyList<Guid> OfferIds,
    IReadOnlyList<string> Notes, IReadOnlyList<string> GmNotes);

/// <summary>What starting a power attack's exchange came to: its id, or the line asking the GM to resolve it by
/// hand when it couldn't be started (the cast stays spent either way).</summary>
public sealed record StartAttackResult(Guid? InteractionId, string? Note);

/// <summary>
/// Starts what a power's success does to its targets once the cast is saved (design/POWERS.md "Built (stage 5a)"
/// and "Built (stage 6)"): each attack's exchange (as <paramref name="caller"/>) and each offer, the area's blast or
/// the chain's beams. One code path for the cast now (<see cref="PowerCastingService"/>, once its unit of work has
/// committed) and for a full-round cast completing in the time system (<see cref="PowerCastResolver"/>, once the
/// batch commits, as a server-made principal for the caster, design/POWERS.md "Built (stage 10c)"). It also picks
/// and re-picks an area's or a chain's targets: the cast picks them when it starts, the completion from the map as
/// it stands then.
/// </summary>
public class PowerCastStarter
{
    private readonly ITableDal _tableDal;
    private readonly ICharacterDal _characterDal;
    private readonly MapQueries _mapQueries;
    private readonly ExchangePayments _exchange;
    private readonly PowerOfferTracker _offers;
    private readonly MapEffectPublisher _mapEffects;
    private readonly ILogger<PowerCastStarter> _logger;

    public PowerCastStarter(ITableDal tableDal, ICharacterDal characterDal, MapQueries mapQueries,
        ExchangePayments exchange, PowerOfferTracker offers,
        MapEffectPublisher mapEffects, ILogger<PowerCastStarter> logger)
    {
        _tableDal = tableDal;
        _characterDal = characterDal;
        _mapQueries = mapQueries;
        _exchange = exchange;
        _offers = offers;
        _mapEffects = mapEffects;
        _logger = logger;
    }

    // ----- picking the targets (the cast, as it starts) -----

    /// <summary>
    /// The targets of an area or a chain (stage 6), as stored: who the area catches on the map (or, without one, whom the
    /// caster names), or the chain's targets in the caster's order; each at the caster's table and alive. An area can catch
    /// the caster (warned, never refused: Rocky 2026-12-15); a chain never reaches them.
    /// <paramref name="x"/> is the X paid toward range (a circle's middle, a chain's first target).
    /// </summary>
    public async Task<PickedTargets> PickTargetsAsync(CharacterEdit caster, CastablePower power, CastRequest request,
        GameTable table, int x)
    {
        var settings = power.Power;
        var roster = await _tableDal.GetTableCharactersAsync(table.Id);
        // The staff rights are this table's rule, read the one way the cast's start and completion read them
        // (MapQueries.SeesAllAsync: the table's own GM by the player's id, its NPC agent) - not a GameMaster
        // role anywhere - one rule at both ends, so what the start accepts the completion
        // keeps); the cast's start reads them the same way PowerCastingService.StartedWithStaff does
        var staff = await _mapQueries.SeesAllAsync(table.Id);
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
                if (link.Meters > jump + MapGeometry.Epsilon)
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

    // The target of a cast on someone else (stage 5): at the caster's table, alive, and (for a player) one the
    // players see. The table's GM and its NPC agent (stage 12: the agent acts for the GM) may cast on a hidden
    // NPC - read as this table's rule, the one way the cast's start and completion read the staff rights
    // (MapQueries.SeesAllAsync, as PowerCastingService.StartedWithStaff and the completion's staff rights do;
    // one rule at both ends - not a GameMaster role anywhere, so a GM-role user playing at
    // another's table can't name a hidden NPC here, cast now or full round). Shared by the cast
    // (CastOnCasterAsync), an area's or a chain's named targets (PickTargetsAsync) and the agent's pre-check
    // (CheckTargetAndMapAsync), so the pre-check refuses what the cast would refuse.
    internal async Task<Character> CheckTargetAtTableAsync(CharacterEdit caster, GameTable table, int targetId,
        Func<Character, string> deadRefusal)
    {
        var notHere = new PowerCastRefusedException($"That character isn't at {caster.Name}'s table.");
        if (!(await _tableDal.GetTableCharactersAsync(table.Id)).Exists(tc => tc.CharacterId == targetId))
            throw notHere;
        var row = await _characterDal.GetCharacterAsync(targetId);
        if (row.IsNpc && !row.VisibleToPlayers && !await _mapQueries.SeesAllAsync(table.Id))
            throw notHere;
        if (row.DiedAtGameTime != null)
            throw new PowerCastRefusedException(deadRefusal(row));
        return row;
    }

    // ----- re-planning at completion (design/POWERS.md "Built (stage 10c)") -----

    /// <summary>
    /// What an area's or a chain's cast that took a full round or longer reaches now, from the map as it stands when
    /// the casting completes (the aim the cast stored): an area's from wherever it was aimed (who is in it now; the
    /// ones the players aren't shown are the GM's line, as the cast's is), a chain's from its stored targets kept in
    /// order while each is still a valid next link (at the table, alive, seen by the caster as the cast picked them,
    /// the first within range, each next within a jump with a line between them): the chain ends at the first that
    /// isn't. An area the cast started without a map stored no aim (it named its targets then): it is not re-planned
    /// on a map that may have gone up since - the stored targets are what it reaches, and when
    /// none of them is reached now, the reason is that they are gone or out of reach, not the map's absence
    /// (<see cref="PickedTargets.NoAim"/>). It never refuses the cast - the cast is spent
    /// whatever it reaches - but an area whose aim isn't there anymore to plan from carries the refusal
    /// (<see cref="PickedTargets.Refusal"/>: the completion says why in its line, and the GM
    /// resolves the cast by hand), as the place's completion does.
    /// <paramref name="others"/> are the characters the time system has loaded with the completion (fresher than the
    /// stored rows where one is there). <paramref name="asUser"/> is the caller the read is made for - the cast's own
    /// rights, the server-made principal for its caster (design/POWERS.md "Built (stage 10c)") - passed explicitly
    /// instead of the ambient context's: the completion runs in the time system's flow and unit of work (a second
    /// connection inside its batch would wait on its write lock), so the reads carry the rights with them rather
    /// than swapping the shared context's user.
    /// </summary>
    public async Task<PickedTargets> ReplanManyAsync(CharacterEdit caster, CastablePower power, CastAreaPayload? aim,
        IReadOnlyList<int> targetIds, int x, Guid tableId, IReadOnlyDictionary<int, CharacterEdit>? others,
        IPrincipal asUser)
    {
        var settings = power.Power;
        var chain = settings.Delivery.Kind == PowerDeliveryKind.Chain;
        var range = PowerCasting.RangeWith(settings, x);

        // Whether the cast started with staff rights, read as the chain's map read reads them (the rights are the
        // cast's, scoped to the table the cast started at; they come with the cast, passed explicitly, not the
        // ambient caller's). The table-scoped rule only, as SeesAllAsync reads them: the cast's completion
        // principal carries the staff rights the cast started with scoped to that table, or the table's NPC agent
        // runs it - never a GameMaster role anywhere
        var staff = ThreaPrincipal.AgentTableId(asUser) == tableId
                    || ThreaPrincipal.IsServerStaff(asUser)
                        && ThreaPrincipal.ServerStaffTableId(asUser) == tableId;

        // A character still a valid link: at the table the caster is at, alive, and - for a cast without the staff
        // rights, a player's - an NPC the players aren't shown (the GM hid it since the cast
        // picked it, as CheckTargetAtTableAsync refuses one when the cast picks it; a staff cast may reach it, as it
        // started seeing all). At the table and alive is read as the cast-now check (CheckTargetAtTableAsync) reads
        // it - the table's roster and the stored row - for every id: where the time system loaded the character
        // with the completion, that one is preferred (one it holds that died since the cast started is out: its
        // save is the batch's, not the stored row's yet), but an id missing from them is no link's end - the batch
        // loads the table's characters as it started, and one that joined since, or whose load failed, is still
        // checked by the roster and the stored row
        async Task<Character?> LinkAsync(int id)
        {
            if (!(await _tableDal.GetTableCharactersAsync(tableId)).Exists(tc => tc.CharacterId == id))
                return null;
            var row = await _characterDal.GetCharacterAsync(id);
            if (row.DiedAtGameTime != null)
                return null;
            if (others != null && others.TryGetValue(id, out var loaded) && loaded.DiedAtGameTime != null)
                return null;
            if (row.IsNpc && !row.VisibleToPlayers && !staff)
                return null;
            return row;
        }

        if (chain)
        {
            // What the caster sees of each one, read once as the cast picked them: the chain
            // ends at the first target the caster can't see, by the same rule PickTargetsAsync uses - staff
            // rights see all (the cast started with them: the completion reads with the equivalent rights, its
            // staff rights scoped to the table the cast started at, as SeesAllAsync reads them; the rights are the
            // cast's, passed explicitly, not the ambient caller's)
            var facts = await _mapQueries.GetFactsAsync(tableId, caster.Id, targetIds, asUser);
            var onMap = !staff && await _mapQueries.PostureOfAsync(tableId, caster.Id, asUser) != null;
            var kept = new List<Character>();
            for (var i = 0; i < targetIds.Count; i++)
            {
                var row = await LinkAsync(targetIds[i]);
                if (row == null)
                    break; // the chain ends at the first that isn't a valid link anymore
                var fact = facts[targetIds[i]];
                // The caster sees each one it aims: a target the map can't say of, with a token on the scene,
                // isn't seen (a token not shown to the players, as PickTargetsAsync reads it)
                if (fact is { Known: true, CanSee: false }
                    || onMap && !fact.Known && await _mapQueries.HasTokenAsync(tableId, targetIds[i], asUser))
                    break;
                if (i == 0)
                {
                    // The first as any power cast on someone else: seen, a line of sight, within range
                    if (PowerCasting.MapRefusal(fact, power, row.Name, x) is not null)
                        break;
                }
                else
                {
                    var link = await _mapQueries.GetFactsAtResolutionAsync(tableId, kept[^1].Id, targetIds[i]);
                    if (link.Known && (!link.HasLineOfSight
                                       || link.Meters > (settings.Delivery.ChainMeters ?? 0) + MapGeometry.Epsilon))
                        break;
                }
                kept.Add(row);
            }
            return new PickedTargets(kept, [], null, 0);
        }

        // An area the cast started without a map stored no aim (it named its targets then): the completion does
        // not re-plan it on a map that may have gone up since - there is no aim to plan from -
        // the stored targets are what it reaches, each still a valid link
        if (aim is null)
        {
            var named = new List<Character>();
            foreach (var id in targetIds.Distinct())
            {
                var row = await LinkAsync(id);
                if (row != null)
                    named.Add(row);
            }
            // No aim and no map read (not NoMap): the cast stored named targets, so when
            // none of them is reached now, the reason is that they are gone or out of reach, not the map's
            // absence (a map may even have gone up since: the completion does not re-plan it)
            return new PickedTargets(named, [], null, 0, NoAim: true);
        }

        // An area: from wherever it was aimed, who is in it now
        var plan = await _mapQueries.PlanAreaAsync(tableId, caster.Id, PowerCasting.TemplateKind(settings.Delivery.AreaShape),
            settings.Delivery.AreaMeters ?? 0, range,
            aim is { AtCharacterId: null } spot ? new MapPoint(spot.X, spot.Y) : null, aim.AtCharacterId, asUser);
        if (!plan.Known)
        {
            // Without a battle map (it was taken down, or the caster's token is off the scene),
            // the ones the cast stored (whom the caster named), still at the table and alive; the completion knows
            // the map wasn't there to plan from, and tells the GM when the cast stored none and reaches no one
            var targets = new List<Character>();
            foreach (var id in targetIds.Distinct())
            {
                var row = await LinkAsync(id);
                if (row != null)
                    targets.Add(row);
            }
            return new PickedTargets(targets, [], null, 0, NoMap: true);
        }
        // The aim isn't there anymore to plan from: the completion says why in its line, and
        // the GM resolves the cast by hand - nothing is in the area
        if (plan.Refusal != null)
            return new PickedTargets([], [], null, 0, Refusal: plan.Refusal);
        var caught = new List<Character>();
        foreach (var target in plan.Targets)
        {
            var row = await LinkAsync(target.CharacterId);
            if (row != null)
                caught.Add(row);
        }
        return new PickedTargets(caught, plan.Hidden.Select(h => h.Name).ToList(), plan.Template, plan.MetersPerSquare,
            plan.AimedAtCaster);
    }

    // ----- what the success does, per target -----

    /// <summary>
    /// What an area's or a chain's success does to each target it reaches (stage 6): an exchange per target the power
    /// attacks (the area or the chain reached them, not the caster's line: no map facts between them) or an offer per
    /// target it waits for, as one target of the same power would. The one build the cast now and the completion share.
    /// </summary>
    public PendingMany BuildMany(Guid tableId, CharacterEdit caster, CastablePower power, PickedTargets picked,
        CastRoll roll, int points, int x, bool subtle, bool casterHidden, string? effectName, long now,
        string? damageType = null)
    {
        var settings = power.Power;
        var isAttack = PowerCasting.IsAttack(settings);
        var chain = settings.Delivery.Kind == PowerDeliveryKind.Chain;
        var hiddenNpc = picked.Targets.Where(t => t.IsNpc && !t.VisibleToPlayers).ToList();
        var attacks = new List<PendingAttack>();
        var offers = new List<PowerOffer>();
        foreach (var target in picked.Targets)
        {
            // An NPC players can't see, or a caster they can't: that target's lines are the GM's only
            var targetGmOnly = casterHidden || target.IsNpc && !target.VisibleToPlayers;
            if (isAttack)
                attacks.Add(new PendingAttack(tableId, caster.Name, target.Id, target.Name,
                    PowerCastingService.AttackData(power, roll, points, x, caster.Id, null, target.Name, now, effectName,
                        damageType)));
            else if (PowerOffers.Holds(settings))
                offers.Add(PowerOffers.Make(tableId, caster, target, power, roll, null, now, points, x, subtle, effectName,
                    targetGmOnly));
        }
        return new PendingMany(tableId, attacks, offers, picked.Area, picked.MetersPerSquare,
            chain ? picked.Targets.Select(t => t.Id).ToList() : [], hiddenNpc.Select(t => t.Id).ToHashSet(),
            ShowsCaster: !subtle && !casterHidden, AimedAtCaster: picked.AimedAtCaster,
            Visible: PowerCasting.IsVisible(settings));
    }

    /// <summary>What the targets of an area's or a chain's success face, in the cast's line (stage 6): what they
    /// defend or resist against (an attack, stage 5a/5b), or wait to accept or resist (stage 5c).</summary>
    public static string WhatMany(PowerSettings settings, CastRoll roll, IReadOnlyList<string> names)
    {
        var joined = PowerCasting.JoinNames(names);
        var one = names.Count == 1;
        return PowerCasting.IsAttack(settings)
            ? PowerCasting.IsResisted(settings)
                ? $"{joined} resist{(one ? "s" : "")} with {settings.Check.ResistWith!.Trim()} against AV {roll.Total}"
                : $"{joined} defend{(one ? "s" : "")} against AV {roll.Total}"
            : PowerOffers.Holds(settings) ? $"waiting for {joined} to accept or resist it" : $"on {joined}";
    }

    // ----- starting it, once the save commits -----

    /// <summary>
    /// Starts what an area's or a chain's success does to each target (stage 6): each attack's exchange and each
    /// offer, then the map effect (the area's blast, the chain's beams). One that can't be started leaves the cast
    /// spent, and its line asks the GM to resolve that one by hand; a map effect that can't play leaves what was
    /// started as it is, the GM told the effect couldn't be shown - the failure is the effect's own, never the
    /// whole cast reported as unreached. <paramref name="caller"/> is the cast's own
    /// principal: the caller for the cast now, a server-made principal for the caster for a completion
    /// (design/POWERS.md "Built (stage 10c)"). <paramref name="targetHandled"/> is said with each target's name
    /// once its exchange or offer has been dealt with - started, or reported as one that couldn't be (what a
    /// caller tracking its own progress needs: a full-round cast's completion names only the targets it hadn't
    /// dealt with when a failure stops it, never a target a failed start already reported).
    /// </summary>
    public async Task<StartManyResult> StartManyAsync(int casterId, PendingMany many, IPrincipal caller,
        Action<string>? targetHandled = null)
    {
        var interactions = new List<Guid>();
        var notes = new List<string>();
        var gmNotes = new List<string>();
        var outcome = new PowerCastOutcome("", false, null, null, null, casterId, false, []);
        foreach (var attack in many.Attacks)
        {
            var started = await StartAttackAsync(casterId, outcome, attack, caller);
            // The target is dealt with whether its exchange started or not: a start that failed is already
            // reported per target (its line), so a caller tracking its own progress never hears of it twice
            targetHandled?.Invoke(attack.TargetName);
            if (started.InteractionId is { } id)
                interactions.Add(id);
            else
                // A target the players aren't shown is named on the GM's line only
                (many.HiddenTargets.Contains(attack.TargetId) ? gmNotes : notes).Add($"It didn't reach {attack.TargetName} (GM: resolve it by hand, AV {attack.Data.PowerAttack?.AV}).");
        }
        var offers = new List<Guid>();
        foreach (var offer in many.Offers)
        {
            offers.Add(_offers.Add(offer).OfferId);
            targetHandled?.Invoke(offer.TargetName);
        }
        // What it does is seen even when its casting isn't (Rocky 2026-12-15): a subtle cast, or a caster the players can't
        // see, still plays, but never at the caster: no beam from their token, no blast centred on it, a cone's or line's
        // blast only over its far half. A playback that fails is caught here on its own - logged and told to the
        // GM - so the exchanges and offers it follows are never taken down with it, nor reported as unreached
        if ((many.ShowsCaster || !many.AimedAtCaster) && many.Area is { } area)
        {
            try
            {
                await _mapEffects.PlayAreaAsync(many.TableId, area, many.MetersPerSquare, clearOfCaster: !many.ShowsCaster,
                    gmOnly: !many.Visible);
            }
            catch (Exception ex)
            {
                // Every failure, a cancellation included: the cast is committed and its exchanges started
                _logger.LogWarning(ex, "The area's map effect couldn't be shown at table {TableId}", many.TableId);
                gmNotes.Add("The area's map effect couldn't be shown.");
            }
        }
        if (many.Chain.Count > 0)
        {
            try
            {
                await _mapEffects.PlayChainAsync(many.TableId, casterId, many.Chain, fromCaster: many.ShowsCaster,
                    gmOnly: !many.Visible);
            }
            catch (Exception ex)
            {
                // Every failure, a cancellation included: the cast is committed and its exchanges started
                _logger.LogWarning(ex, "The chain's map effect couldn't be shown at table {TableId}", many.TableId);
                gmNotes.Add("The chain's map effect couldn't be shown.");
            }
        }
        return new StartManyResult(interactions, offers, notes, gmNotes);
    }

    /// <summary>
    /// Starts the cast power attack's exchange (stage 5a), its side confirmed as <paramref name="caller"/>; the target
    /// defends there. If it can't be started, the cast stays spent and the message asks the GM to resolve it by hand.
    /// </summary>
    public async Task<PowerCastOutcome> StartAttackAsync(int casterId, PowerCastOutcome outcome, PendingAttack attack,
        IPrincipal caller)
    {
        var started = await StartAttackCoreAsync(casterId, attack, caller);
        return started.Note == null
            ? outcome with { InteractionId = started.InteractionId }
            : outcome with { Message = $"{outcome.Message} {started.Note}" };
    }

    /// <summary>Starts the exchange itself (the one path <see cref="StartAttackAsync"/> and a full-round cast's
    /// completion share), as <paramref name="caller"/>.</summary>
    public async Task<StartAttackResult> StartAttackCoreAsync(int casterId, PendingAttack attack, IPrincipal caller)
    {
        try
        {
            var (interaction, _) = await _exchange.StartPowerAttackAsync(caller, attack.TableId, casterId,
                attack.CasterName, attack.TargetId, attack.TargetName, attack.Data);
            return new StartAttackResult(interaction.InteractionId, null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Power attack {Power} by character {CasterId} on character {TargetId} wasn't started",
                attack.Data.SkillName, casterId, attack.TargetId);
            return new StartAttackResult(null,
                $"It didn't reach {attack.TargetName} (GM: resolve it by hand, AV {attack.Data.PowerAttack?.AV}).");
        }
    }
}
