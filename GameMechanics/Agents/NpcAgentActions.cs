using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Csla;
using MedicalResolver = GameMechanics.Actions.MedicalResolver;
using GameMechanics.Combat;
using GameMechanics.GamePlay;
using GameMechanics.Items;
using GameMechanics.Messaging;
using GameMechanics.Powers;
using GameMechanics.Time;
using Microsoft.Extensions.Logging;
using Threa.Dal;

namespace GameMechanics.Agents;

/// <summary>How an NPC agent's action ended.</summary>
public enum AgentActionOutcome
{
    /// <summary>The GM approved and the action happened (an exchange resolved, a declaration was made).</summary>
    Done,
    /// <summary>The GM rejected it.</summary>
    Rejected,
    /// <summary>Nobody decided in time, or the agent stopped waiting.</summary>
    Withdrawn,
    /// <summary>The GM approved, but it couldn't happen (the situation changed).</summary>
    Failed,
    /// <summary>The exchange was called off (by the attacker, or the agent stopped waiting for its own attack).</summary>
    Cancelled
}

/// <summary>A resolved attack, as the NPC's agent sees it. <see cref="WoundsDealt"/> is the number of
/// wounds the attack dealt, all its hit locations together (a burst can wound several locations): the
/// defender keeps them per location, so <c>get_table_state</c>'s <c>TotalWounds</c> counts them all too
/// and its <c>WoundedLocations</c> counts the locations carrying wounds (fewer than the wounds, when
/// several land on one).</summary>
public sealed record AgentExchangeResult(
    Guid InteractionId,
    string Attacker,
    string Defender,
    string? Weapon,
    bool IsHit,
    int AttackValue,
    int TargetValue,
    int SuccessValue,
    string? HitLocation,
    int FatigueDamage,
    int VitalityDamage,
    int WoundsDealt,
    string? Summary,
    IReadOnlyList<string>? MapChanges = null)
{
    /// <summary>The result of a resolved exchange, as the manager resolved it.</summary>
    internal static AgentExchangeResult From(GameMechanics.Messaging.TargetingInteraction interaction)
    {
        var r = interaction.Resolution!;
        return new AgentExchangeResult(
            interaction.InteractionId,
            interaction.AttackerName,
            interaction.DefenderName,
            interaction.AttackerData.WeaponName,
            r.IsHit,
            r.AttackerAV,
            r.DefenderTV,
            r.SuccessValue,
            r.IsHit ? r.HitLocation.ToString() : null,
            r.FATDamage,
            r.VITDamage,
            r.WoundCount,
            string.IsNullOrEmpty(r.DamageSummary) ? null : r.DamageSummary,
            // Stage 19: what the battle map changed as it resolved (the facts taken again)
            r.MapChanges.Count > 0 ? r.MapChanges.ToList() : null);
    }
}

/// <summary>What an NPC agent's proposed action came to. <see cref="InteractionId"/>: an exchange the
/// action started and the call did not wait for (an attack locked in, <c>waitForResult</c> false): its
/// result arrives later through <c>wait_for_npc_turn</c> as an <c>AttackResolved</c> (or
/// <c>AttackCancelled</c>) need carrying it.</summary>
public sealed record AgentActionResult(
    string Outcome,
    string Message,
    Guid? ProposalId,
    AgentExchangeResult? Exchange = null,
    AgentCheckResult? Check = null,
    Guid? InteractionId = null)
{
    internal static AgentActionResult From(AgentActionOutcome outcome, string message, Guid? proposalId,
        AgentExchangeResult? exchange = null, AgentCheckResult? check = null, Guid? interactionId = null) =>
        new(outcome.ToString(), message, proposalId, exchange, check, interactionId);
}

/// <summary>
/// A skill or attribute check's result: the AS rolled with (boost and multiple-action penalty
/// included), the 4dF+ roll, total vs TV and the SV. <c>StartedConcentration</c>: the skill needs
/// concentration first, so nothing was rolled yet (<c>ConcentrationRounds</c> rounds); otherwise
/// <c>ConcentrationRounds</c> is any post-use concentration a success started. A medical
/// treatment's <c>Healing</c> is the FAT/VIT it heals, after <c>ConcentrationRounds</c> rounds.
/// <c>TakesRounds</c>: the skill takes a full round (1) or N rounds, so a full-round action started and nothing was
/// rolled yet (get_npc's LastConcentrationCheck has the roll when it completes); 0 otherwise.
/// </summary>
public sealed record AgentCheckResult(
    string Name,
    int? AbilityScore,
    int? Roll,
    int? Total,
    int TargetValue,
    int? SuccessValue,
    bool Succeeded,
    bool StartedConcentration,
    int ConcentrationRounds,
    int? Healing = null,
    int TakesRounds = 0);

/// <summary>A proposal waiting for the GM, as an agent sees it.</summary>
public sealed record AgentProposal(Guid Id, int NpcId, string NpcName, string Kind, string Summary, DateTime CreatedAt);

/// <summary>
/// An NPC's ranged weapon and the ammo it carries that fits it (<c>get_ammo</c>). Each source says
/// how many rounds a reload from it loads and how many game rounds of concentration that takes
/// (0: immediate, a magazine or a single loose round). <paramref name="LoadedRounds"/> says which
/// kind of round is loaded, next one first (null when the kind isn't known).
/// </summary>
public sealed record AgentWeaponAmmo(
    string Weapon,
    string? AmmoType,
    int Loaded,
    int Capacity,
    string ReloadType,
    bool AcceptsLooseAmmo,
    IReadOnlyList<AgentAmmoSource> Fits,
    string? LoadedRounds = null);

/// <summary>
/// Ammo that fits a weapon: a magazine (with its rounds) or a stack of loose rounds. <paramref name="StowedIn"/>
/// is the containers it's in (null when within reach) and <paramref name="RetrievalAP"/> the extra AP a
/// reload from it costs to get it out. <paramref name="Contents"/> says which kinds of round a container
/// holds, next one first (null when the kind isn't known).
/// </summary>
public sealed record AgentAmmoSource(string Name, bool IsMagazine, int Rounds, int ReloadLoads, int ConcentrationRounds,
    string? StowedIn = null, int RetrievalAP = 0, string? Contents = null);

/// <summary>
/// An item an NPC carries (<c>get_inventory</c>). <c>EquippedIn</c>: the slots it's in (empty when
/// it isn't equipped). <c>Fits</c>: the slots it goes in (a one-handed item goes in either hand, a
/// ring on any finger); <c>OccupiesAllSlots</c>: it fills all of them at once. <c>InContainer</c>:
/// the container (or Skillwire, for a slotted chip) it's in. <c>InCombat</c>: what equipping or
/// unequipping it takes in combat, "Action" or "NotInCombat" (null: it isn't equipment).
/// <c>Cursed</c>: a curse keeps it equipped. <c>Usable</c>: <c>use_item</c> works on it (a
/// consumable is used up). <c>Toggles</c>: effects that can be turned on and off (<c>toggle_effect</c>,
/// while it's equipped). <c>Pools</c>: the pools the item holds (a battery, charges, a light's fuel; design/
/// POWERS.md "Built (stage 2c)"), what an item power's costs draw on (<c>item:battery</c>, <c>item:charges</c>).
/// <c>PowerCost</c>: what the item's power effects cost, in words (design/POWERS.md "Built (stage 12)":
/// <c>toggle_effect</c> and <c>use_item</c> pay them, and their refusals reach the agent before the GM sees
/// the proposal). <c>UseNotNow</c>: why <c>use_item</c> would be refused now (null when it isn't usable or it
/// can be used).
/// </summary>
public sealed record AgentInventoryItem(
    Guid Id,
    string Name,
    string ItemType,
    int Quantity,
    IReadOnlyList<string> EquippedIn,
    IReadOnlyList<string> Fits,
    bool OccupiesAllSlots,
    string? InContainer,
    string? InCombat,
    bool Cursed,
    bool Usable,
    IReadOnlyList<AgentToggle> Toggles,
    int UseTakesRounds = 0,
    IReadOnlyList<AgentItemPool>? Pools = null,
    string? PowerCost = null,
    string? UseNotNow = null);

/// <summary>An item effect that can be turned on and off: its AP cost (0 = free; not an action), whether it's on, how
/// long turning it on takes (<see cref="Combat.ActionDuration.Rounds"/>: 0 at once, 1 a full round, N rounds) and
/// <c>NotNow</c>: why switching it on would be refused now (null when it's on or it can be).</summary>
public sealed record AgentToggle(string Effect, string? Description, int ApCost, bool IsOn, int OnTakesRounds = 0,
    string? NotNow = null);

/// <summary>
/// Thrown when an agent's action can't be proposed: the table, the NPC or the situation doesn't
/// allow it. The message says why, for the agent.
/// </summary>
public sealed class AgentActionException(string message) : Exception(message);

/// <summary>
/// What NPC agents can do, each as a proposal the GM approves (design/NPC_AGENT_MCP.md, stage 4):
/// attack, defend, and declare in the round's buy-back and buy-forward calls. Each action is
/// checked before the GM sees it and again when the GM approves (the table may have moved on),
/// then runs the way the GM page would run it: the exchange through
/// <see cref="ITargetingInteractionManager"/> and <see cref="CombatService"/>, a declaration
/// through <see cref="RoundPhaseService"/>. A few are done at once on the battle map, not proposed: a
/// move (<see cref="MoveAsync"/>; Rocky 2026-12-07), a turn (<see cref="TurnAsync"/>), a token's posture
/// (<see cref="SetPostureAsync"/>) and a door (<see cref="SetDoorAsync")).
/// </summary>
/// <remarks>
/// Proposals never go to the shared activity log: players would see what the NPCs are about to do.
/// </remarks>
public class NpcAgentActions
{
    private readonly NpcProposalQueue _queue;
    private readonly ITargetingInteractionManager _targeting;
    private readonly CombatService _combat;
    private readonly WeaponReloadService _reload;
    private readonly EquipmentService _equipment;
    private readonly ItemActivationService _activation;
    private readonly RoundPhaseService _roundPhases;
    private readonly IDataPortal<TableEdit> _tablePortal;
    private readonly IDataPortal<TableCharacterList> _characterListPortal;
    private readonly IDataPortal<CharacterEdit> _characterPortal;
    private readonly ICharacterItemDal _itemDal;
    private readonly IItemTemplateDal _templateDal;
    private readonly ISkillDal _skillDal;
    private readonly IActivityLogService _activityLog;
    private readonly IUnitOfWork _unitOfWork;
    private readonly TargetedExchange _exchange;
    private readonly Map.MapQueries _map;
    private readonly Map.NpcMapQueries _npcMap;
    private readonly IDataPortal<Map.TokenMover> _tokenMover;
    private readonly IDataPortal<Map.TokenTurner> _tokenTurner;
    private readonly IDataPortal<Map.TokenPostureSetter> _postureSetter;
    private readonly IDataPortal<Map.DoorSetter> _doorSetter;
    private readonly Map.TriggerPromptQueue _prompts;
    private readonly ISceneDal _sceneDal;
    private readonly PowerCastingService _casting;
    private readonly PowerCounterService _counters;
    private readonly ManaGatheringService _gathering;
    private readonly ExtendedActionService _extendedActions;
    private readonly IExtendedActionDal _extendedActionDal;
    private readonly GamePlay.NpcDispositionService _dispositions;
    private readonly NpcExchangeTracker _exchangeTracker;
    private readonly IDataPortal<GamePlay.NpcVisibilitySetter> _visibility;
    private readonly NpcPlanBook _plans;
    private readonly ILogger<NpcAgentActions>? _logger;

    public NpcAgentActions(
        NpcProposalQueue queue,
        ITargetingInteractionManager targeting,
        CombatService combat,
        WeaponReloadService reload,
        EquipmentService equipment,
        ItemActivationService activation,
        RoundPhaseService roundPhases,
        IDataPortal<TableEdit> tablePortal,
        IDataPortal<TableCharacterList> characterListPortal,
        IDataPortal<CharacterEdit> characterPortal,
        ICharacterItemDal itemDal,
        IItemTemplateDal templateDal,
        ISkillDal skillDal,
        IActivityLogService activityLog,
        IUnitOfWork unitOfWork,
        TargetedExchange exchange,
        Map.MapQueries map,
        Map.NpcMapQueries npcMap,
        IDataPortal<Map.TokenMover> tokenMover,
        IDataPortal<Map.TokenTurner> tokenTurner,
        IDataPortal<Map.TokenPostureSetter> postureSetter,
        IDataPortal<Map.DoorSetter> doorSetter,
        Map.TriggerPromptQueue prompts,
        ISceneDal sceneDal,
        PowerCastingService casting,
        PowerCounterService counters,
        ManaGatheringService gathering,
        ExtendedActionService extendedActions,
        IExtendedActionDal extendedActionDal,
        GamePlay.NpcDispositionService dispositions,
        NpcExchangeTracker exchangeTracker,
        IDataPortal<GamePlay.NpcVisibilitySetter> visibility,
        NpcPlanBook plans,
        ILogger<NpcAgentActions>? logger = null)
    {
        _exchangeTracker = exchangeTracker;
        _visibility = visibility;
        _plans = plans;
        _prompts = prompts;
        _sceneDal = sceneDal;
        _casting = casting;
        _counters = counters;
        _gathering = gathering;
        _extendedActions = extendedActions;
        _extendedActionDal = extendedActionDal;
        _dispositions = dispositions;
        _logger = logger;
        _map = map;
        _npcMap = npcMap;
        _tokenMover = tokenMover;
        _tokenTurner = tokenTurner;
        _postureSetter = postureSetter;
        _doorSetter = doorSetter;
        _unitOfWork = unitOfWork;
        _exchange = exchange;
        _queue = queue;
        _targeting = targeting;
        _combat = combat;
        _reload = reload;
        _equipment = equipment;
        _activation = activation;
        _roundPhases = roundPhases;
        _tablePortal = tablePortal;
        _characterListPortal = characterListPortal;
        _characterPortal = characterPortal;
        _itemDal = itemDal;
        _templateDal = templateDal;
        _skillDal = skillDal;
        _activityLog = activityLog;
    }

    /// <summary>
    /// Loads the NPC fresh, applies <paramref name="change"/> and saves it if the change says so,
    /// in one transaction: no other save (the GM's modal) can land in between and be overwritten,
    /// or make this save stale. Returns the saved (or unchanged) NPC.
    /// </summary>
    private Task<CharacterEdit> ChangeNpcAsync(int npcId, Func<CharacterEdit, Task<bool>> change) =>
        _unitOfWork.RunAsync(async () =>
        {
            var npc = await _characterPortal.FetchAsync(npcId);
            return await change(npc) ? await npc.SaveAsync() : npc;
        });

    /// <summary>How long a proposal waits for the GM before it's withdrawn.</summary>
    public TimeSpan DecisionTimeout { get; set; } = TimeSpan.FromHours(1);

    /// <summary>How long an approved exchange waits for the other side before the agent stops waiting.</summary>
    public TimeSpan ExchangeTimeout { get; set; } = TimeSpan.FromHours(1);

    /// <summary>How often a waiting exchange is checked.</summary>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromMilliseconds(200);

    /// <summary>The table's proposals waiting for the GM.</summary>
    public IReadOnlyList<AgentProposal> GetPendingProposals(Guid tableId) =>
        _queue.GetPending(tableId)
            .Select(p => new AgentProposal(p.Id, p.NpcId, p.NpcName, p.Kind.ToString(), p.Summary, p.CreatedAt))
            .ToList();

    #region Attack

    /// <summary>The NPC's weapons: melee (equipped, then unarmed) and ranged, by name.</summary>
    public async Task<IReadOnlyList<string>> GetWeaponNamesAsync(Guid tableId, int npcId)
    {
        await RequireActiveTableAsync(tableId);
        var (npc, _) = await FetchNpcAsync(tableId, npcId);
        var options = await AttackOptions.ForCharacterAsync(npc, _itemDal, _templateDal, _skillDal);
        return options.MeleeWeapons.Select(w => w.Name).Concat(options.RangedWeapons.Select(w => w.Name)).Distinct().ToList();
    }

    /// <summary>How far an NPC's melee weapon of that name reaches (a range value); null for a ranged weapon.</summary>
    internal async Task<int?> MeleeReachOfAsync(Guid tableId, int npcId, string weapon)
    {
        var (npc, _) = await FetchNpcAsync(tableId, npcId);
        var options = await AttackOptions.ForCharacterAsync(npc, _itemDal, _templateDal, _skillDal);
        return options.FindRangedWeapon(weapon) != null ? null : options.FindMeleeWeapon(weapon)?.Reach ?? GameRules.MeleeReach;
    }

    /// <summary>Whether an NPC is in the middle of loading a weapon round by round (null: any weapon).</summary>
    internal async Task<bool> IsReloadingAsync(Guid tableId, int npcId, string? weapon)
    {
        var (npc, _) = await FetchNpcAsync(tableId, npcId);
        return npc.GetConcentrationType() == "MagazineReload"
            && (weapon is null || npc.GetConcentrationEffect()!.Name.Equals($"Reloading {weapon}", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Proposes an attack by an NPC on another character at the table, waits for the GM, and on
    /// approval makes it: the NPC pays and confirms, and the exchange starts.
    /// <para>
    /// By default (<paramref name="waitForResult"/> false) the call returns at once once the attack is
    /// locked in (paid, confirmed), carrying the exchange's id: the exchange resolves when the target
    /// defends or the round ends, and <see cref="NpcTurnWatcher"/> reports the result to the agent
    /// once, through <c>wait_for_npc_turn</c>, as an <c>AttackResolved</c> (or <c>AttackCancelled</c>)
    /// need - the attacker's aftermath is applied by the exchange's own settling when it resolves, as
    /// it is for every attack. With <paramref name="waitForResult"/> true the old behaviour: the call
    /// waits for the exchange and carries the result itself (for clients that run tools as tasks).
    /// </para>
    /// Cancelling while it waits calls the attack off and refunds it.
    /// </summary>
    /// <param name="weapon">A weapon name from <see cref="GetWeaponNamesAsync"/>; null for the
    /// NPC's first melee weapon (equipped, else unarmed).</param>
    /// <param name="waitForResult">True: wait for the exchange and carry its result (the old
    /// behaviour). False (the default): return at lock-in; the watcher reports the result.</param>
    /// <exception cref="AgentActionException">The attack can't be proposed.</exception>
    /// <exception cref="AgentAccessException">The NPC isn't one of the table's NPCs.</exception>
    /// <param name="at">Firing blind (stage 16): a spot on the map (squares) to attack instead of a target it sees
    /// (where it last saw one, a noise); <paramref name="targetId"/> is then ignored. Whoever's token holds the spot
    /// is attacked at +4 TV (ranged) or +2 (melee); with nobody there the attack misses (the GM is told).</param>
    public async Task<AgentActionResult> AttackAsync(Guid tableId, int npcId, int targetId, string? weapon,
        AttackChoices? choices, CancellationToken cancellationToken = default, Map.MapPoint? at = null,
        bool waitForResult = false)
    {
        var plan = await PlanAttackAsync(tableId, npcId, targetId, weapon, choices, at);
        var proposal = Submit(new NpcProposal
        {
            TableId = tableId,
            NpcId = npcId,
            NpcName = plan.Npc.Name,
            Kind = ProposalKind.Attack,
            TargetId = plan.Target?.CharacterId ?? 0,
            Summary = plan.Summary
        });

        var decision = await _queue.WaitForDecisionAsync(proposal, DecisionTimeout, cancellationToken);
        if (decision != ProposalStatus.Approved)
            return NotApproved(decision, proposal, cancellationToken);

        // The table may have moved on since the proposal: plan again with fresh state
        try
        {
            plan = await PlanAttackAsync(tableId, npcId, targetId, weapon, choices, at);
        }
        catch (Exception ex) when (ex is AgentActionException or AgentAccessException)
        {
            return AgentActionResult.From(AgentActionOutcome.Failed, $"Approved, but the attack can't be made now: {ex.Message}", proposal.Id);
        }

        var npc = plan.Npc;
        if (plan.Target == null)
        {
            // Fired blind at a spot where nothing is: the attack is made, and misses (the GM is told)
            var miss = await _exchange.FireBlindMissAsync(tableId, npc.Id, npc.Name, plan.Attack, Map.MapQueries.SpotText(at));
            return miss.Done
                ? AgentActionResult.From(AgentActionOutcome.Done, $"{miss.Message} (Nothing was at {Map.MapQueries.SpotText(at)}.)", proposal.Id)
                : AgentActionResult.From(AgentActionOutcome.Failed, $"Approved, but the attack can't be made now: {miss.Message}", proposal.Id);
        }
        var (interaction, _) = await _targeting.StartInteractionAsync(
            tableId, npc.Id, npc.Name, plan.Target.CharacterId, plan.Target.CharacterName, plan.Attack);
        // The exchange pays on the NPC as stored and confirms (ExchangePayments)
        LockInResult lockIn;
        try
        {
            lockIn = await _exchange.LockInAttackAsync(interaction.InteractionId, plan.Attack);
        }
        catch
        {
            await _exchange.CancelAsync(interaction.InteractionId, $"{npc.Name} couldn't pay for the attack");
            throw;
        }
        if (!lockIn.Confirmed)
        {
            await _exchange.CancelAsync(interaction.InteractionId, $"{npc.Name} couldn't pay for the attack");
            return AgentActionResult.From(AgentActionOutcome.Failed,
                $"Approved, but the attack can't be made now: {lockIn.Message}", proposal.Id);
        }

        if (!waitForResult)
        {
            // Finding 1 (a real agent's five attacks ran one per round): the call must not hold the
            // round for the exchange. The attack is locked in (paid, confirmed); the watcher tracks
            // the exchange and reports its result once through wait_for_npc_turn. The exchange's own
            // settling applies the attacker's aftermath when it resolves, as it does for every attack
            _exchangeTracker.Track(interaction.InteractionId);
            return AgentActionResult.From(AgentActionOutcome.Done,
                $"{npc.Name} attacks {plan.Target.CharacterName}: locked in; it resolves when {plan.Target.CharacterName} defends or the round ends - wait_for_npc_turn reports the result",
                proposal.Id, interactionId: interaction.InteractionId);
        }

        TargetingInteraction? done;
        try
        {
            done = await WaitForExchangeAsync(interaction.InteractionId, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            // The agent called it off: cancel the exchange, which gives the cost back. If it
            // resolved first, the attack happened: its aftermath still applies
            if (!(await _exchange.CancelAsync(interaction.InteractionId, $"{npc.Name} called off the attack")).Done)
                await _exchange.ApplyAttackerAftermathAsync(interaction.InteractionId);
            throw;
        }

        if (done?.State != TargetingState.Resolved || done.Resolution is null)
        {
            // Stage 19: called off as it came to resolve (the map read again: out of reach, range or sight); the exchange's
            // settling gives the cost back, apart from this (it may not have yet)
            if (CalledOffAtResolution(interaction.InteractionId) is { } off)
                return AgentActionResult.From(AgentActionOutcome.Cancelled,
                    $"The attack on {plan.Target.CharacterName} was called off as it resolved: {off.CancelReason} Anything paid for it will be refunded.", proposal.Id);
            // Called off by the target or the GM (the exchange gives the cost back, and the parry
            // mode it ended), or nobody answered in time: call it off. If it resolved meanwhile,
            // go on with the result
            var cancel = await _exchange.CancelAsync(interaction.InteractionId, $"{npc.Name} stopped waiting for the attack");
            if (cancel.Done || _targeting.GetInteraction(interaction.InteractionId) is not { State: TargetingState.Resolved, Resolution: not null } resolved)
                return AgentActionResult.From(AgentActionOutcome.Cancelled,
                    $"The attack on {plan.Target.CharacterName} was cancelled before it resolved; its cost was refunded.", proposal.Id);
            done = resolved;
        }

        // The attacker's side of the result (ammo used, a poor Physicality check's AV penalty): the
        // exchange applied it at resolution, and logged it; this makes sure
        await _exchange.ApplyAttackerAftermathAsync(interaction.InteractionId);

        var exchange = ToExchange(done);
        return AgentActionResult.From(AgentActionOutcome.Done,
            (exchange.IsHit
                ? $"{npc.Name} hit {plan.Target.CharacterName} (SV {exchange.SuccessValue})."
                : $"{npc.Name} missed {plan.Target.CharacterName} (SV {exchange.SuccessValue}).") + MapChangesText(exchange),
            proposal.Id, exchange);
    }

    // Target null: fired blind at a spot where nothing is (the attack misses)
    private sealed record AttackPlan(CharacterEdit Npc, AttackTarget? Target, TargetingAttackerData Attack, string Summary);

    // Whom an attack is on: a character at the table, or whoever's token is at a spot fired at blind (any token on the
    // map, as a player's blind shot: BlindAttacks)
    private sealed record AttackTarget(int CharacterId, string CharacterName);

    private async Task<AttackPlan> PlanAttackAsync(Guid tableId, int npcId, int targetId, string? weapon, AttackChoices? choices,
        Map.MapPoint? at = null)
    {
        await RequireActiveTableAsync(tableId);
        var (npc, characters) = await FetchNpcAsync(tableId, npcId, forAction: true);
        if (at == null && targetId == npcId)
            throw new AgentActionException("An NPC can't attack itself.");
        AttackTarget? target = at != null ? null
            : characters.FirstOrDefault(c => c.CharacterId == targetId) is { } atTable
                ? new AttackTarget(atTable.CharacterId, atTable.CharacterName)
                : throw new AgentActionException($"Character {targetId} isn't at this table.");
        if (_targeting.GetActiveInteractionForAttacker(npcId) is { } busy)
            throw new AgentActionException($"{npc.Name} is already attacking {busy.DefenderName}; wait for that exchange to resolve.");
        var options = await AttackOptions.ForCharacterAsync(npc, _itemDal, _templateDal, _skillDal);
        choices ??= new AttackChoices();
        TargetingAttackerData attack;
        if (string.IsNullOrWhiteSpace(weapon))
            attack = options.BuildMelee(null, choices);
        else if (options.FindRangedWeapon(weapon) is { } ranged)
            attack = options.BuildRanged(ranged, choices);
        else if (options.FindMeleeWeapon(weapon) is { } melee)
            attack = options.BuildMelee(melee, choices);
        else
            throw new AgentActionException($"{npc.Name} has no weapon \"{weapon}\". Weapons: " +
                string.Join(", ", options.MeleeWeapons.Select(w => w.Name).Concat(options.RangedWeapons.Select(w => w.Name))) + ".");

        Map.MapTargetFacts facts;
        if (at is { } spot)
        {
            // Stage 16, firing blind at a spot: whoever's token holds it is attacked (+4 TV ranged, +2 melee);
            // nobody there: the attack misses. A wall in the way, off the map, beyond Extreme, out of reach: refused
            var blind = await _map.PlanBlindAttackAsync(tableId, npcId, spot);
            // Stage 17: no weapon named, so the melee weapon that reaches the spot (the first one in reach)
            if (string.IsNullOrWhiteSpace(weapon))
                attack = options.BuildMelee(options.MeleeWeaponFor(blind.Facts), choices);
            attack = options.AimBlind(attack, blind, spot, fillRange: choices.Range == null,
                fillMoving: choices.MovingFromMap && !choices.IsMoving);
            if (attack.IsRefusedByMap)
                throw new AgentActionException($"{attack.MapRefusal}{ShootInstead(true, blind.Facts)} (The GM can allow it from the GM table.)");
            facts = blind.Facts;
            if (blind.TargetCharacterId is { } there)
                target = new AttackTarget(there, blind.TargetName ?? characters.FirstOrDefault(c => c.CharacterId == there)?.CharacterName ?? "someone");
        }
        else
        {
            // The battle map, when one is up: the range category from the distance (unless the agent
            // named one), and no line of sight, beyond Extreme or out of reach is refused (Rocky
            // 2026-12-06: only the GM can allow those, from the GM table)
            facts = await _map.GetFactsAsync(tableId, npcId, targetId);
            // Stage 17: no weapon named, so the melee weapon that reaches the target (the first one in reach)
            if (string.IsNullOrWhiteSpace(weapon))
                attack = options.BuildMelee(options.MeleeWeaponFor(facts), choices);
            attack = options.WithMap(attack, facts, target!.CharacterName, fillRange: choices.Range == null,
                fillMoving: choices.MovingFromMap && !choices.IsMoving);
            if (attack.IsRefusedByMap)
                throw new AgentActionException($"{attack.MapRefusal}{ShootInstead(facts.CanSee, facts)} (The GM can allow it from the GM table.)");
            // Stage 10: an NPC sees for itself, and can't target what it doesn't see (in the dark, say);
            // stage 16: it fires blind at a spot instead (where it last saw it). One it only senses within
            // 1.5 m in the dark it attacks at +2 TV (melee) or +4 (ranged, firing blind at where it senses it)
            if (facts.Known && await _npcMap.SeesAsync(tableId, npcId, targetId) == false)
            {
                var last = await _map.LastSeenSpotAsync(tableId, npcId, targetId);
                throw new AgentActionException(
                    $"{npc.Name} can't see {target.CharacterName} (get_surroundings lists what it sees): fire blind at a spot instead " +
                    $"(attack with atX/atY{(last is { } l ? $"; it last saw {target.CharacterName} at {Map.MapQueries.SpotText(l)}" : "")}). " +
                    "(The GM can allow it from the GM table.)");
            }
        }

        // An archer whose bow wasn't named swings it: say so, or its reach (1 m) is a riddle. Only when a shot would do better
        string ShootInstead(bool canAim, Map.MapTargetFacts f)
        {
            if (!string.IsNullOrWhiteSpace(weapon) || !canAim || !f.HasLineOfSight)
                return "";
            var inRange = options.RangedWeapons.Where(r => Map.MapTargeting.RangeCategory(f, r) != RangeCategory.OutOfRange)
                .Select(r => r.Name).Distinct().ToList();
            return inRange.Count == 0 ? ""
                : $" With no weapon named, this is a melee attack; to shoot, name the weapon: {string.Join(", ", inRange)}.";
        }

        var cost = CombatService.GetAttackCost(attack);
        if (!attack.HasEnoughAmmo)
            throw new AgentActionException(
                $"{attack.WeaponName} has {attack.CurrentLoadedAmmo} round(s) loaded; this attack needs {attack.RoundsNeeded}. Reload first.");
        if (npc.CannotActReason is { } cannotAct)
            throw new AgentActionException($"{cannotAct}: it can't attack.");
        if (npc.ActionPoints.Available < cost.AP || npc.Fatigue.Value < cost.FAT)
            throw new AgentActionException(
                $"{npc.Name} can't pay for the attack ({Describe(cost)}); it has {npc.ActionPoints.Available} AP and {npc.Fatigue.Value} FAT.");

        var summary = at is { } aimed
            ? $"{npc.Name} {(attack.ActionType == TargetingActionType.RangedAttack ? "fires" : "strikes")} blind at {Map.MapQueries.SpotText(aimed)} " +
              $"with {attack.WeaponName ?? "an unarmed strike"} ({(target != null ? $"{target.CharacterName} is there" : "nothing is there: it will miss")}; " +
              $"AS {attack.SkillAS}, {Describe(cost)}"
            : $"{npc.Name} attacks {target!.CharacterName} with {attack.WeaponName ?? "an unarmed strike"} " +
              $"(AS {attack.SkillAS}, {Describe(cost)}";
        if (choices.CalledShotLocation is { } location)
            summary += $", called shot: {location}";
        if (attack.IsMoving)
            summary += attack.IsMovingFromMap && !choices.IsMoving ? ", moving (moved this round on the map)" : ", moving";
        if (attack.ActionType == TargetingActionType.RangedAttack && attack.Range is { } range
            && (choices.Range != null || attack.Map != null))
            summary += $", {range} range";
        if (attack.Map is { Known: true } map && at == null)
            summary += $"; on the map {map.Describe()}";
        // Stage 16: the light's TV modifier the defender's side starts at
        if (Map.MapTargeting.SuggestedLight(attack) is { Value: not 0 } light)
            summary += $"; {light.Describe("TV")}";
        summary += ")";

        return new AttackPlan(npc, target, attack, summary);
    }

    #endregion

    #region Defend

    /// <summary>
    /// The cover the battle map suggests for the NPC against an attack on it (a ranged attack's, made
    /// while a map was up; None otherwise): the default when the agent doesn't name cover, as on a
    /// player's defense panel (design/BATTLE_MAP.md "Cover").
    /// </summary>
    public async Task<CoverType> GetSuggestedCoverAsync(Guid tableId, Guid interactionId)
    {
        var (_, interaction, _) = await PlanDefenseContextAsync(tableId, interactionId);
        return Map.MapTargeting.DefenderCover(interaction.AttackerData);
    }

    /// <summary>
    /// Whether the battle map says the NPC is moving against an attack on it (its token moved this
    /// round, against a ranged attack: <see cref="Map.MapTargeting.DefenderMoving"/>): the default when
    /// the agent doesn't say, as on a player's defense panel.
    /// </summary>
    public async Task<bool> GetSuggestedMovingAsync(Guid tableId, Guid interactionId)
    {
        var (_, interaction, _) = await PlanDefenseContextAsync(tableId, interactionId);
        return Map.MapTargeting.DefenderMoving(interaction.AttackerData);
    }

    /// <summary>
    /// Whether the battle map says the NPC is prone or crouching against an attack on it (its token's posture, against
    /// a ranged attack: <see cref="Map.MapTargeting.DefenderProne"/>, <see cref="Map.MapTargeting.DefenderCrouching"/>;
    /// stage 21): the defaults when the agent doesn't say, as on a player's defense panel, and the posture they come from
    /// (<see cref="Map.MapTargeting.DefenderPosture"/>; null when the map suggests none), which the defense keeps
    /// (stage 19, <see cref="DefenseChoices.MapPostureBuiltFrom"/>).
    /// </summary>
    public async Task<(bool Prone, bool Crouching, Threa.Dal.Dto.TokenPosture? From)> GetSuggestedPostureAsync(Guid tableId, Guid interactionId)
    {
        var (_, interaction, _) = await PlanDefenseContextAsync(tableId, interactionId);
        // As the NPC's token stands now (it may have dropped prone since the attack was made); a map that can't be read
        // leaves the attack's facts (a default never fails the defense)
        Threa.Dal.Dto.TokenPosture? now;
        try
        {
            now = await _map.PostureOfAsync(tableId, interaction.DefenderId);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Reading the posture of NPC {NpcId} at table {TableId} failed; using the attack's map facts", interaction.DefenderId, tableId);
            now = null;
        }
        return (Map.MapTargeting.DefenderProne(interaction.AttackerData, now), Map.MapTargeting.DefenderCrouching(interaction.AttackerData, now),
            Map.MapTargeting.DefenderPosture(interaction.AttackerData, now));
    }

    /// <summary>
    /// The light's TV modifier the battle map suggests against an attack on the NPC (stage 16: dim light on it +1
    /// ranged, an attacker that can't see it +2 melee, firing blind +4 ranged; <see cref="Map.MapTargeting.SuggestedLight"/>):
    /// the default when the agent doesn't name one, as on a player's defense panel.
    /// </summary>
    public async Task<int> GetSuggestedLightAsync(Guid tableId, Guid interactionId)
    {
        var (_, interaction, _) = await PlanDefenseContextAsync(tableId, interactionId);
        return Map.MapTargeting.DefenderLightTV(interaction.AttackerData);
    }

    /// <summary>The defenses the NPC can use against an attack on it (passive is always one).</summary>
    public async Task<IReadOnlyList<DefenseType>> GetDefensesAsync(Guid tableId, Guid interactionId)
    {
        var (_, interaction, options) = await PlanDefenseContextAsync(tableId, interactionId);
        // Powers stage 5b: a resisted power is resisted, not defended (passive stands for the resistance roll)
        if (interaction.AttackerData.PowerAttack is { IsResisted: true })
            return [DefenseType.Passive];
        return options.GetAvailable(interaction.AttackerData.ActionType);
    }

    /// <summary>
    /// The defense the NPC's stance picks against the attack (parry mode: Parry, Dodge Focus:
    /// Dodge, Block with Shield: ShieldBlock), or null when its stance picks none or that defense
    /// isn't available now: the default when the agent doesn't name a defense, as on a player's
    /// defense panel.
    /// </summary>
    /// <param name="choices">The rest of the agent's choices (cost, boosts, cover): the stance's
    /// defense is used only if it can be made with them.</param>
    public async Task<DefenseType?> GetPreferredDefenseAsync(Guid tableId, Guid interactionId, DefenseChoices choices)
    {
        var (_, interaction, options) = await PlanDefenseContextAsync(tableId, interactionId);
        var attackType = interaction.AttackerData.ActionType;
        // A resisted power (stage 5b) is resisted whatever the stance
        if (interaction.AttackerData.PowerAttack is { IsResisted: true })
            return DefenseType.Passive;
        if (options.PreferredDefense(attackType) is not { } preferred)
            return null;
        var withPreferred = new DefenseChoices
        {
            DefenseType = preferred,
            CostType = choices.CostType,
            APBoost = choices.APBoost,
            FATBoost = choices.FATBoost,
            IsMoving = choices.IsMoving,
            IsProne = choices.IsProne,
            IsCrouching = choices.IsCrouching,
            MapPostureBuiltFrom = choices.MapPostureBuiltFrom,
            Cover = choices.Cover,
            Size = choices.Size,
            LightTV = choices.LightTV
        };
        return options.Validate(withPreferred, attackType) is null ? preferred : null;
    }

    /// <summary>
    /// A defense with everything the battle map suggests filled in, as <c>defend</c> does for what the agent
    /// leaves out.
    /// </summary>
    /// <param name="defense">Null for the one the NPC's stance picks, else Passive.</param>
    internal async Task<DefenseChoices> SuggestDefenseAsync(Guid tableId, Guid interactionId, DefenseType? defense, ActionCostType costType)
    {
        var cover = await GetSuggestedCoverAsync(tableId, interactionId);
        var moving = await GetSuggestedMovingAsync(tableId, interactionId);
        var light = await GetSuggestedLightAsync(tableId, interactionId);
        var (prone, crouching, postureFrom) = await GetSuggestedPostureAsync(tableId, interactionId);
        DefenseChoices With(DefenseType type) => new()
        {
            DefenseType = type, CostType = costType, IsMoving = moving, IsProne = prone, IsCrouching = crouching,
            MapPostureBuiltFrom = postureFrom, Cover = cover, LightTV = light
        };
        return With(defense ?? await GetPreferredDefenseAsync(tableId, interactionId, With(DefenseType.Passive)) ?? DefenseType.Passive);
    }

    /// <summary>
    /// Proposes an NPC's defense against an attack on it, waits for the GM, and on approval
    /// defends: pays for an active defense, locks it in, and once the attacker has confirmed,
    /// the exchange resolves and the hit is applied to the NPC. Once approved, the defense goes
    /// ahead even if the agent stops waiting (a defense can't be taken back).
    /// </summary>
    /// <exception cref="AgentActionException">The defense can't be proposed.</exception>
    public async Task<AgentActionResult> DefendAsync(Guid tableId, Guid interactionId, DefenseChoices choices,
        string? reactionSkill = null, string? anySchool = null, CancellationToken cancellationToken = default)
    {
        // Powers stage 5e (design/POWERS.md "Built (stage 12)"): a power defense casts an instant; the agent names
        // it (get_pending_attacks' Reactions lists the instants the NPC can cast as a reaction now)
        if (choices.DefenseType == DefenseType.Power && choices.Reaction is null
            && !string.IsNullOrWhiteSpace(reactionSkill))
        {
            var (defender, _, _) = await PlanDefenseContextAsync(tableId, interactionId);
            var instant = FindPower(defender, reactionSkill);
            if (instant == null)
                throw new AgentActionException($"{defender.Name} has no power \"{reactionSkill}\" to cast as the " +
                    "defense. get_pending_attacks lists the instants it can cast now (Reactions).");
            choices = new DefenseChoices
            {
                DefenseType = choices.DefenseType,
                CostType = choices.CostType,
                // Review finding 1: as the Play page's defense panel builds it, the boosts are the cast's, not the
                // defense's - an instant cast as the defense is boosted as a cast (DefenseOptions.Validate refuses
                // a Power defense with boosts of its own, so keeping them here would refuse every boosted one).
                // They go on the cast's cost below (+1 AS each, paid as the cost type pays them;
                // PowerCastingService.ReactAsync rolls with the cast's Boost)
                APBoost = 0,
                FATBoost = 0,
                IsMoving = choices.IsMoving,
                IsProne = choices.IsProne,
                IsCrouching = choices.IsCrouching,
                Cover = choices.Cover,
                Size = choices.Size,
                LightTV = choices.LightTV,
                MapPostureBuiltFrom = choices.MapPostureBuiltFrom,
                Reaction = new CastRequest
                {
                    SkillId = instant.Skill.Id,
                    Cost = ActionCost.For(choices.CostType, choices.APBoost, choices.FATBoost),
                    Boost = choices.APBoost + choices.FATBoost,
                    // Review finding 4: the one school the instant's any-one-school mana ({M}) is paid from,
                    // resolved as counter_power resolves it
                    AnySchool = ResolveSchool(defender, anySchool)
                }
            };
            // Task C finding 1: the instant's refusal is checked before the GM sees the proposal, as
            // counter_power does - a power defense that can't be cast now (its pools, the action's cost,
            // suppression) comes back at once, nothing queued
            CheckReactionRefusal(defender, instant, choices.Reaction);
        }
        var plan = await PlanDefenseAsync(tableId, interactionId, choices);
        var proposal = Submit(new NpcProposal
        {
            TableId = tableId,
            NpcId = plan.Npc.Id,
            NpcName = plan.Npc.Name,
            Kind = ProposalKind.Defend,
            InteractionId = interactionId,
            Summary = plan.Summary
        });

        var decision = await _queue.WaitForDecisionAsync(proposal, DecisionTimeout, cancellationToken);
        if (decision != ProposalStatus.Approved)
            return NotApproved(decision, proposal, cancellationToken);

        try
        {
            plan = await PlanDefenseAsync(tableId, interactionId, choices);
        }
        catch (Exception ex) when (ex is AgentActionException or AgentAccessException)
        {
            return AgentActionResult.From(AgentActionOutcome.Failed, $"Approved, but the defense can't be made now: {ex.Message}", proposal.Id);
        }

        var npc = plan.Npc;
        // A resisted power (stage 5b) is a free resistance roll, whatever was named
        var defense = plan.Options.Build(plan.Interaction.AttackerData.PowerAttack is { IsResisted: true }
            ? new DefenseChoices { DefenseType = DefenseType.Passive }
            : choices);
        // The exchange pays on the NPC as stored, attaches its equipment and confirms (ExchangePayments)
        var lockIn = await _exchange.LockInDefenseAsync(interactionId, defense);
        if (lockIn.Status == LockInStatus.Ended)
            return AgentActionResult.From(AgentActionOutcome.Cancelled,
                CalledOffAtResolution(interactionId) is { } off
                    // Stage 19: the map, read again as the exchange resolved, called it off. This lock-in may have charged
                    // the defense first (it confirmed, and so resolved, the exchange): then that charge is owed back, and the
                    // exchange's settling gives it back (not necessarily yet)
                    ? $"{plan.Interaction.AttackerName}'s attack was called off as it resolved: {off.CancelReason} Nothing happened" +
                      (lockIn.RefundOwed && CombatService.GetDefenseCost(defense) != null ? "; the defense's cost will be refunded." : ".")
                    : $"{plan.Interaction.AttackerName} called off the attack; nothing happened.", proposal.Id);
        if (!lockIn.Confirmed)
            return AgentActionResult.From(AgentActionOutcome.Failed,
                $"Approved, but the defense can't be made now: {lockIn.Message}", proposal.Id);

        // Committed: wait for the attacker even if the agent stops waiting, so the hit is applied
        var done = await WaitForExchangeAsync(interactionId, CancellationToken.None);
        if (done?.State is TargetingState.Cancelled || done is null)
        {
            // Called off: the exchange gives the cost back (a passive defense or a free parry cost nothing)
            await _exchange.SettleAsync(interactionId);
            var refund = CombatService.GetDefenseCost(defense) != null ? "; the defense's cost was refunded." : ".";
            return AgentActionResult.From(AgentActionOutcome.Cancelled,
                CalledOffAtResolution(interactionId) is { } off
                    ? $"{plan.Interaction.AttackerName}'s attack was called off as it resolved: {off.CancelReason} Nothing happened" +
                      (refund == "." ? "." : "; the defense's cost will be refunded.")
                    : $"{plan.Interaction.AttackerName} called off the attack; nothing happened{(refund == "." ? "." : ", and the defense's cost was refunded.")}", proposal.Id);
        }
        if (done.State != TargetingState.Resolved || done.Resolution is null)
        {
            // Nobody answered in time: the defense stays locked in (paid), so the attack can still
            // resolve; its hit then lands on the NPC by itself (at the latest when the round ends)
            return AgentActionResult.From(AgentActionOutcome.Withdrawn,
                $"{plan.Interaction.AttackerName} hasn't locked in the attack yet; {npc.Name}'s defense stays locked in. " +
                "If the attack resolves (at the latest when the round ends), its hit lands on " + npc.Name + " automatically.", proposal.Id);
        }

        // The NPC's side of the result: the exchange applied the hit at resolution, and logged it
        // (Rocky 2026-12-06); this makes sure, and tells the attacker it was accepted
        await _exchange.ApplyHitAsync(interactionId);
        await _targeting.AcceptDamageAsync(interactionId);

        var exchange = ToExchange(done);
        return AgentActionResult.From(AgentActionOutcome.Done,
            (done.AttackerData.PowerAttack is { IsResisted: true } resisted
                ? exchange.IsHit
                    ? $"{npc.Name} failed to resist {done.AttackerName}'s {resisted.PowerName}: it took hold" +
                      (resisted.DealsDamage ? $" ({exchange.FatigueDamage} FAT, {exchange.VitalityDamage} VIT, {exchange.WoundsDealt} wound(s))." : ".")
                    : $"{npc.Name} resisted {done.AttackerName}'s {resisted.PowerName}."
                : exchange.IsHit
                    ? $"{done.AttackerName} hit {npc.Name}: {exchange.FatigueDamage} FAT, {exchange.VitalityDamage} VIT, {exchange.WoundsDealt} wound(s)."
                    : $"{npc.Name} avoided {done.AttackerName}'s attack.") + MapChangesText(exchange),
            proposal.Id, exchange);
    }

    private sealed record DefensePlan(CharacterEdit Npc, TargetingInteraction Interaction, DefenseOptions Options, string Summary);

    private async Task<DefensePlan> PlanDefenseAsync(Guid tableId, Guid interactionId, DefenseChoices choices)
    {
        var (npc, interaction, options) = await PlanDefenseContextAsync(tableId, interactionId);
        // Powers stage 5b: a resisted power is rolled against what the NPC resists with, whatever defense was named
        // (ExchangePayments locks it in as a free resistance roll)
        if (interaction.AttackerData.PowerAttack is { IsResisted: true } resisted)
            return new DefensePlan(npc, interaction, options,
                $"{npc.Name} resists {interaction.AttackerName}'s {resisted.PowerName} with {resisted.ResistWith} (free)");
        if (options.Validate(choices, interaction.AttackerData.ActionType) is { } error)
            throw new AgentActionException(error);

        var defense = options.Build(choices);
        var cost = CombatService.GetDefenseCost(defense);
        // Powers stage 5e (design/POWERS.md "Built (stage 12)"): a power defense casts the instant, paid as its
        // cast at lock-in (GetDefenseCost is null: the cast's cost is what's paid, never refunded)
        var head = choices.DefenseType == DefenseType.Power && choices.Reaction is { } reaction
            ? $"{npc.Name} defends against {interaction.AttackerName}'s " +
              $"{interaction.AttackerData.WeaponName ?? Describe(interaction.AttackerData.ActionType)} by casting " +
              $"{options.Reactions.FirstOrDefault(r => r.SkillId == reaction.SkillId)?.Name ?? reaction.SkillId} " +
              $"({Describe(reaction.Cost)}, as its cast)"
            : $"{npc.Name} defends against {interaction.AttackerName}'s " +
              $"{interaction.AttackerData.WeaponName ?? Describe(interaction.AttackerData.ActionType)}: {choices.DefenseType}" +
              (cost is { } c ? $" ({Describe(c)})" : " (free)");
        var summary = head +
                      (choices.LightTV != 0 ? $"; light +{choices.LightTV} TV" : "") +
                      // Stage 20: the size counts against a ranged attack
                      (interaction.AttackerData.ActionType == TargetingActionType.RangedAttack && defense.Size != TargetSize.Normal
                          ? $"; {Reference.SpeciesSizes.Name(defense.Size)} {RangeModifiers.GetSizeModifier(defense.Size):+0;-0} TV" : "") +
                      (options.AttackerUnseen ? $"; it can't see {interaction.AttackerName}: passive only" : "");
        return new DefensePlan(npc, interaction, options, summary);
    }

    private async Task<(CharacterEdit Npc, TargetingInteraction Interaction, DefenseOptions Options)> PlanDefenseContextAsync(
        Guid tableId, Guid interactionId)
    {
        await RequireActiveTableAsync(tableId);
        var interaction = _targeting.GetInteraction(interactionId);
        if (interaction is null || interaction.TableId != tableId)
            throw new AgentActionException("There's no such attack at this table (see get_pending_attacks).");
        if (interaction.State is TargetingState.Resolved or TargetingState.Cancelled)
            throw new AgentActionException("That attack has already resolved or been cancelled.");
        if (interaction.DefenderConfirmed)
            throw new AgentActionException($"{interaction.DefenderName}'s defense is already locked in.");

        var (npc, _) = await FetchNpcAsync(tableId, interaction.DefenderId, forAction: true);
        var options = await DefenseOptions.ForCharacterAsync(npc, _itemDal, _skillDal);
        // Stage 16: against an attacker it doesn't see (the map from its side), passive defense only
        options = options.AgainstUnseenAttacker(await _map.AttackerUnseenAsync(tableId, npc.Id, interaction.AttackerId));
        return (npc, interaction, options);
    }

    #endregion

    #region Skill and attribute checks

    /// <summary>
    /// Proposes a skill check (<paramref name="skill"/>, one of the NPC's skills or one a loaded
    /// chip grants) or an attribute check (<paramref name="attribute"/>: STR, DEX, END, INT, ITT,
    /// WIL, PHY or SOC) against <paramref name="targetValue"/>, as a character's Use Skill or Action
    /// on the Play page. An action (1 AP + 1 FAT, or 2 AP, plus boosts) that ends concentration;
    /// a skill with pre-use concentration starts it instead of rolling. On approval it's checked
    /// again, rolled and logged.
    /// </summary>
    /// <param name="noticeTargetId">Stage 16: the character the NPC notices (a "uses sight" check about it): the light
    /// on it as the NPC sees it, and the noticing range modifier, instead of the light where the NPC stands.</param>
    /// <exception cref="AgentActionException">The check can't be made now.</exception>
    public async Task<AgentActionResult> UseSkillAsync(Guid tableId, int npcId, string? skill, string? attribute,
        int targetValue, ActionCostType costType, int apBoost, int fatBoost, CancellationToken cancellationToken = default,
        int? noticeTargetId = null)
    {
        await RequireActiveTableAsync(tableId);
        var cost = ActionCost.For(costType, apBoost, fatBoost);
        var plan = await PlanCheckAsync(tableId, npcId, skill, attribute, targetValue, cost, noticeTargetId);
        var proposal = Submit(new NpcProposal
        {
            TableId = tableId,
            NpcId = npcId,
            NpcName = plan.Npc.Name,
            Kind = ProposalKind.SkillCheck,
            Summary = $"{plan.Npc.Name} {plan.Description} vs TV {targetValue} ({Describe(cost)}" +
                      (apBoost + fatBoost > 0 ? $", +{apBoost + fatBoost} boost" : "") +
                      (plan.Light is { Value: not 0 } light ? $", {light.Describe("AS")}" : "") + ")"
        });

        var decision = await _queue.WaitForDecisionAsync(proposal, DecisionTimeout, cancellationToken);
        if (decision != ProposalStatus.Approved)
            return NotApproved(decision, proposal, cancellationToken);

        SkillCheckOutcome? outcome = null;
        string? lightNote = null;
        bool hiddenFromPlayers = false;
        try
        {
            // The table may have moved on since the proposal: check again with fresh state. The roll takes the light
            // modifier the GM approved (in the proposal); if the map now suggests another, the result says so
            await RequireActiveTableAsync(tableId);
            var fresh = await PlanCheckAsync(tableId, npcId, skill, attribute, targetValue, cost, noticeTargetId);
            if ((fresh.Light?.Value ?? 0) != (plan.Light?.Value ?? 0))
                lightNote = $"The light changed since the proposal (the map now suggests {(fresh.Light is { } now ? now.Describe("AS") : "no light modifier")}); " +
                            $"rolled with the approved {(plan.Light is { } approved ? approved.Describe("AS") : "no light modifier")}.";
            await ChangeNpcAsync(npcId, n =>
            {
                // The log's visibility as the NPC is at approval (the GM may have hidden it since the proposal)
                hiddenFromPlayers = ActivityLogVisibility.GmOnly(n);
                outcome = skill != null
                    ? _combat.UseSkill(n, SkillCheckContext.Find(n, skill)
                        ?? throw new AgentActionException($"{n.Name} no longer has the skill \"{skill}\"."),
                        targetValue, cost, apBoost + fatBoost, plan.Light)
                    : _combat.CheckAttribute(n, NormalizeAttribute(n, attribute!)
                        ?? throw new AgentActionException($"\"{attribute}\" isn't an attribute."),
                        targetValue, cost, apBoost + fatBoost);
                return Task.FromResult(true);
            });
        }
        catch (Exception ex) when (ex is AgentActionException or AgentAccessException or InvalidOperationException)
        {
            return AgentActionResult.From(AgentActionOutcome.Failed, $"Approved, but the check can't be made now: {ex.Message}", proposal.Id);
        }

        var result = outcome!;
        string done = result.Describe(plan.Npc.Name);
        _activityLog.Publish(new ActivityLogMessage
        {
            TableId = tableId,
            Message = done,
            Source = TableTimeService.GmSource,
            Category = ActivityCategory.Combat,
            // A pre-use or full-round start follows the log's visibility rule (a hidden NPC's is the GM's); the roll line doesn't yet
            GmOnly = (result.StartedPreUseConcentration || result.StartedFullRoundAction) && hiddenFromPlayers
        });
        if (lightNote != null)
            done += " " + lightNote;
        if (result.ConcentrationNote != null)
            _activityLog.Publish(new ActivityLogMessage
            {
                TableId = tableId,
                Message = result.ConcentrationNote,
                Source = TableTimeService.GmSource,
                Category = ActivityCategory.Combat,
                GmOnly = hiddenFromPlayers
            });
        // The roll comes when the concentration completes (the time system rolls it): the agent reads it then
        if (result.StartedPreUseConcentration)
            done += $" When the concentration completes, {plan.Npc.Name}'s {result.Name} is rolled; get_npc's LastConcentrationCheck has the result.";
        else if (result.StartedFullRoundAction)
            done += $" It's {plan.Npc.Name}'s only action this round (an active defense or a failed Focus check spoils it); it's rolled " +
                    $"{ActionDuration.WhenItTakesEffect(result.TakesRounds)}, and get_npc's LastConcentrationCheck has the result.";
        var check = new AgentCheckResult(result.Name, result.Roll?.AbilityScore, result.Roll?.Roll, result.Roll?.Total,
            result.TargetValue, result.Roll != null ? result.SuccessValue : null, result.Succeeded,
            result.StartedPreUseConcentration || result.StartedFullRoundAction, result.ConcentrationRounds,
            TakesRounds: result.StartedFullRoundAction ? result.TakesRounds : 0);
        return AgentActionResult.From(AgentActionOutcome.Done, done, proposal.Id, check: check);
    }

    // Light: the light's AS modifier the map suggests for the skill (stage 16), or null
    private sealed record CheckPlan(CharacterEdit Npc, string Description, Map.LightModifier? Light = null);

    private async Task<CheckPlan> PlanCheckAsync(Guid tableId, int npcId, string? skill, string? attribute, int targetValue, ActionCost cost,
        int? noticeTargetId = null)
    {
        if ((skill == null) == (attribute == null))
            throw new AgentActionException("Name a skill or an attribute (not both).");
        if (targetValue < 1)
            throw new AgentActionException("The TV must be 1 or more.");
        var (npc, _) = await FetchNpcAsync(tableId, npcId, forAction: true);

        if (skill != null)
        {
            var context = SkillCheckContext.Find(npc, skill)
                ?? throw new AgentActionException($"{npc.Name} has no skill \"{skill}\". Its skills are in get_npc.");
            if (CombatService.SkillCheckRefusal(npc, context, cost) is { } refusal)
                throw new AgentActionException(refusal);
            // Stage 16: the light the map suggests for the skill's sight setting (the GM sees it in the proposal)
            var suggestion = await SuggestCheckLightAsync(tableId, npc, context.Sight, noticeTargetId);
            if (suggestion.CantRead is { } dark)
                throw new AgentActionException($"{dark} {npc.Name} can't use {context.Name} in the dark (get_surroundings: SeesInHere).");
            var light = suggestion.Modifier.Value != 0 ? suggestion.Modifier : null;
            return new CheckPlan(npc, context.TakesRounds > 0
                ? $"begins {context.Name}, taking {ActionDuration.Describe(context.TakesRounds)} (AS {context.AbilityScore} now, rolled {ActionDuration.WhenItTakesEffect(context.TakesRounds)})"
                : context.PreUseConcentrationRounds > 0
                ? $"begins concentrating to use {context.Name} (AS {context.AbilityScore} now, {context.PreUseConcentrationRounds} rounds, rolled when it completes)"
                : $"uses {context.Name} (AS {context.AbilityScore})", light);
        }

        var name = NormalizeAttribute(npc, attribute!)
            ?? throw new AgentActionException($"\"{attribute}\" isn't an attribute: STR, DEX, END, INT, ITT, WIL, PHY or SOC.");
        if (npc.CannotActReason is { } cannotAct)
            throw new AgentActionException($"{cannotAct}: {npc.Name} can't act.");
        if (!npc.ActionPoints.CanPay(cost))
            throw new AgentActionException(Combat.FullRoundActions.HeldRefusal(npc) ?? $"{npc.Name} can't pay for the check ({Describe(cost)}); it has {npc.ActionPoints.Available} AP and {npc.Fatigue.Value} FAT.");
        return new CheckPlan(npc, $"makes a {name} check (AS {ActionAbilityScore.ForAttribute(npc, name)})");
    }

    /// <summary>
    /// The light's AS modifier for a check by <paramref name="character"/> with a skill of sight setting
    /// <paramref name="sight"/> (stage 16, <see cref="Map.LightRules.ForCheck"/>): from the map (the light where it
    /// stands, or on <paramref name="noticeTargetId"/>'s token with the noticing range modifier) and its own lit
    /// lights (stealth).
    /// </summary>
    private async Task<Map.SkillLightSuggestion> SuggestCheckLightAsync(Guid tableId, CharacterEdit character, Threa.Dal.Dto.SkillSight sight,
        int? noticeTargetId)
    {
        if (sight == Threa.Dal.Dto.SkillSight.NotAffected)
            return Map.SkillLightSuggestion.None;
        string? targetName = null;
        if (noticeTargetId is { } id)
        {
            var (_, characters) = await FetchNpcAsync(tableId, character.Id);
            targetName = characters.FirstOrDefault(c => c.CharacterId == id)?.CharacterName
                ?? throw new AgentActionException($"Character {id} isn't at this table.");
        }
        var light = await _map.GetCheckLightAsync(tableId, character.Id, noticeTargetId, targetName);
        return Map.LightRules.ForCheck(sight, light, Effects.EffectLights.On(character).Count > 0);
    }

    // The character's attribute name for an agent's spelling, or null
    private static string? NormalizeAttribute(CharacterEdit character, string attribute) =>
        character.AttributeList.FirstOrDefault(a => a.Name.Equals(attribute.Trim(), StringComparison.OrdinalIgnoreCase))?.Name;

    #endregion

    #region Named actions

    /// <summary>The longest a named action's name may be (<c>take_action</c>'s <c>name</c>).</summary>
    public const int MaxActionNameLength = 80;

    /// <summary>
    /// Proposes a named action by an NPC, as a player's Anonymous Action does (design/ACTIONS.md "How Long an
    /// Action Takes"): "Bar the door", "Light the torch". <paramref name="rounds"/> says how long it takes
    /// (0 one action, the default; 1 a full round; N rounds); a long action rolls nothing and takes effect when
    /// its last round ends, or rolls an attribute (<paramref name="attribute"/> against
    /// <paramref name="targetValue"/>) then. One action needs an attribute to roll, as the screen does. It is an
    /// action (1 AP + 1 FAT, or 2 AP, plus boosts with an attribute) and ends any concentration, as the screen
    /// warns. A skill that fits the NPC is <c>use_skill</c>'s; talking is <c>say</c>'s.
    /// </summary>
    /// <exception cref="AgentActionException">The request is wrong, or the NPC can't take it now (the refusal says why).</exception>
    public async Task<AgentActionResult> TakeActionAsync(Guid tableId, int npcId, string name, int rounds, string? attribute,
        int targetValue, ActionCostType costType, int apBoost, int fatBoost, CancellationToken cancellationToken = default)
    {
        await RequireActiveTableAsync(tableId);
        var cost = ActionCost.For(costType, apBoost, fatBoost);
        var plan = await PlanActionAsync(tableId, npcId, name, rounds, attribute, targetValue, cost, apBoost + fatBoost);
        var proposal = Submit(new NpcProposal
        {
            TableId = tableId,
            NpcId = npcId,
            NpcName = plan.Npc.Name,
            Kind = ProposalKind.Action,
            Summary = plan.Summary
        });

        var decision = await _queue.WaitForDecisionAsync(proposal, DecisionTimeout, cancellationToken);
        if (decision != ProposalStatus.Approved)
            return NotApproved(decision, proposal, cancellationToken);

        SkillCheckOutcome? outcome = null;
        string? concentrationNote = null;
        bool hiddenFromPlayers = false;
        try
        {
            // The table may have moved on since the proposal: check again with fresh state, then take it
            await RequireActiveTableAsync(tableId);
            await PlanActionAsync(tableId, npcId, name, rounds, attribute, targetValue, cost, apBoost + fatBoost);
            await ChangeNpcAsync(npcId, n =>
            {
                // The log's visibility as the NPC is at approval (the GM may have hidden it since the proposal)
                hiddenFromPlayers = ActivityLogVisibility.GmOnly(n);
                if (plan.Rounds <= 0)
                    // One action: the check, as the screen's Action does
                    outcome = _combat.CheckAttribute(n, plan.Attribute!, plan.TargetValue, cost, apBoost + fatBoost);
                else if (plan.Attribute != null)
                    // A long action with a check: it starts now and is rolled when it completes
                    outcome = _combat.CheckAttribute(n, plan.Attribute, plan.TargetValue, cost, apBoost + fatBoost,
                        plan.Rounds, name.Trim());
                else
                {
                    // A long action that rolls nothing: what it did to the concentration it ended is the note
                    concentrationNote = _combat.TakeLongAction(n, name.Trim(), plan.Rounds, cost);
                }
                return Task.FromResult(true);
            });
        }
        catch (Exception ex) when (ex is AgentActionException or AgentAccessException or InvalidOperationException)
        {
            return AgentActionResult.From(AgentActionOutcome.Failed,
                $"Approved, but the action can't be taken now: {ex.Message}", proposal.Id);
        }

        // The line as the screen's Action builds it: the action's name in front of the attribute it rolled
        var result = outcome is { } rolled && plan.Rounds <= 0
            ? rolled with { Name = $"{name.Trim()} ({plan.Attribute})" }
            : outcome;
        string done = result is { } some
            ? some.Describe(plan.Npc.Name)
            : $"{plan.Npc.Name}: begins {name.Trim()}, taking {ActionDuration.Describe(plan.Rounds)} " +
              $"(takes effect {ActionDuration.WhenItTakesEffect(plan.Rounds)}).";
        // The table's log carries the screen's line only (review finding 1): the agent's own note below goes
        // to the result message, as UseSkillAsync does, so players never see tool wording
        _activityLog.Publish(new ActivityLogMessage
        {
            TableId = tableId,
            Message = done,
            Source = TableTimeService.GmSource,
            Category = ActivityCategory.Combat,
            // The screen's line is the player's own; an NPC's is the GM's when the GM hid it
            GmOnly = hiddenFromPlayers
        });
        var ended = concentrationNote ?? result?.ConcentrationNote;
        if (ended != null)
        {
            _activityLog.Publish(new ActivityLogMessage
            {
                TableId = tableId,
                Message = ended,
                Source = TableTimeService.GmSource,
                Category = ActivityCategory.Combat,
                GmOnly = hiddenFromPlayers
            });
        }
        if (plan.Rounds > 0)
            done += $" It's {plan.Npc.Name}'s only action this round (an active defense or a failed Focus check spoils it)" +
                    (plan.Attribute != null ? "; get_npc's LastConcentrationCheck has the result" : "") + ".";

        var check = result is { } checked_
            ? new AgentCheckResult(checked_.Name, checked_.Roll?.AbilityScore, checked_.Roll?.Roll, checked_.Roll?.Total,
                checked_.TargetValue, checked_.Roll != null ? checked_.SuccessValue : null, checked_.Succeeded,
                checked_.StartedPreUseConcentration || checked_.StartedFullRoundAction, checked_.ConcentrationRounds,
                TakesRounds: checked_.StartedFullRoundAction ? checked_.TakesRounds : 0)
            : new AgentCheckResult(name.Trim(), null, null, null, 0, null, false, true, 0, TakesRounds: plan.Rounds);
        return AgentActionResult.From(AgentActionOutcome.Done, done, proposal.Id, check: check);
    }

    /// <summary>A named action worked out and checked against the NPC as it stands (<see cref="TakeActionAsync"/>).</summary>
    private sealed record ActionPlan(CharacterEdit Npc, int Rounds, string? Attribute, int TargetValue, string Summary);

    // The request checked and the NPC's state read: the refusals the screen gives, before the GM sees the proposal
    private async Task<ActionPlan> PlanActionAsync(Guid tableId, int npcId, string name, int rounds, string? attribute,
        int targetValue, ActionCost cost, int boost)
    {
        var actionName = name?.Trim() ?? string.Empty;
        if (actionName.Length == 0)
            throw new AgentActionException("Name the action (\"Bar the door\", \"Light the torch\").");
        if (actionName.Length > MaxActionNameLength)
            throw new AgentActionException($"An action's name is at most {MaxActionNameLength} characters.");
        if (rounds < 0)
            throw new AgentActionException("rounds must be 0 (one action), 1 (a full round) or 2 or more.");
        var (takes, takesRounds) = ActionDuration.For(rounds);
        if (ActionDuration.Refusal(takes, takesRounds) is { } setting)
            throw new AgentActionException(setting);
        var longRounds = ActionDuration.Rounds(takes, takesRounds);

        var (npc, _) = await FetchNpcAsync(tableId, npcId, forAction: true);
        string? attributeName = null;
        if (!string.IsNullOrWhiteSpace(attribute))
        {
            attributeName = NormalizeAttribute(npc, attribute!.Trim())
                ?? throw new AgentActionException($"\"{attribute.Trim()}\" isn't an attribute: STR, DEX, END, INT, ITT, WIL, PHY or SOC.");
            if (targetValue < 1)
                throw new AgentActionException("The TV must be 1 or more.");
        }
        else if (longRounds <= 0)
            throw new AgentActionException("An action that takes one action needs an attribute to roll: name one " +
                "(STR, DEX, END, INT, ITT, WIL, PHY or SOC), or take it as a full round or more, which rolls nothing.");
        if (attributeName == null && boost > 0)
            throw new AgentActionException("A boost is paid with the roll: name an attribute for it, or drop the boost.");

        // The screen's own refusals, before the GM sees the proposal
        var refusal = longRounds > 0
            ? CombatService.LongActionRefusal(npc, actionName, longRounds, cost)
            : npc.CannotActReason is { } cannotAct ? $"{cannotAct}: {npc.Name} can't act."
            : npc.ActionPoints.CanPay(cost) ? null : CombatService.CannotPay(npc, cost);
        if (refusal != null)
            throw new AgentActionException(refusal);

        var what = attributeName != null
            ? $"{attributeName} vs TV {targetValue}" + (longRounds > 0 ? $", takes {ActionDuration.Describe(longRounds)}" : "")
            : $"no roll, takes {ActionDuration.Describe(longRounds)}";
        return new ActionPlan(npc, longRounds, attributeName, targetValue,
            $"{npc.Name}: {actionName} ({what}, {Describe(cost)}" + (boost > 0 ? $", +{boost} boost" : "") + ")");
    }

    #endregion

    #region Stance

    /// <summary>
    /// Proposes a stance change for an NPC, as a character changes stance on the Play page:
    /// Normal, Dodge Focus and Block with Shield (needs a shield) are free; parry mode is an action
    /// (1 AP + 1 FAT, or 2 AP) with the melee weapon in hand, and its parries are free until the
    /// NPC takes another action. On approval the stance is set (checked again: the NPC may have
    /// changed meanwhile).
    /// </summary>
    /// <exception cref="AgentActionException">The NPC can't take up that stance now.</exception>
    public async Task<AgentActionResult> SetStanceAsync(Guid tableId, int npcId, CombatStance stance, ActionCostType costType,
        CancellationToken cancellationToken = default)
    {
        await RequireActiveTableAsync(tableId);
        var cost = ActionCost.For(costType);
        var (npc, options) = await PlanStanceAsync(tableId, npcId, stance, cost);
        string summary = stance switch
        {
            CombatStance.ParryMode => $"{npc.Name} enters parry mode with {options.ParryWeaponName} ({Describe(cost)})",
            CombatStance.Normal => $"{npc.Name} returns to Normal stance",
            _ => $"{npc.Name} takes up {CombatService.Describe(stance)}"
        };
        var proposal = Submit(new NpcProposal
        {
            TableId = tableId,
            NpcId = npcId,
            NpcName = npc.Name,
            Kind = ProposalKind.Stance,
            Summary = summary
        });

        var decision = await _queue.WaitForDecisionAsync(proposal, DecisionTimeout, cancellationToken);
        if (decision != ProposalStatus.Approved)
            return NotApproved(decision, proposal, cancellationToken);

        // The table may have moved on since the proposal: check again with fresh state
        string? weaponName = options.ParryWeaponName;
        try
        {
            await RequireActiveTableAsync(tableId);
            await PlanStanceAsync(tableId, npcId, stance, cost);
            await ChangeNpcAsync(npcId, async n =>
            {
                var current = await DefenseOptions.ForCharacterAsync(n, _itemDal, _skillDal);
                _combat.SetStance(n, stance, current, cost);
                weaponName = current.ParryWeaponName;
                return true;
            });
        }
        catch (Exception ex) when (ex is AgentActionException or AgentAccessException or InvalidOperationException)
        {
            return AgentActionResult.From(AgentActionOutcome.Failed, $"Approved, but the stance can't be taken up now: {ex.Message}", proposal.Id);
        }

        string done = stance == CombatStance.ParryMode
            ? $"{npc.Name} enters parry mode with {weaponName}."
            : $"{npc.Name} is in {CombatService.Describe(stance)}.";
        _activityLog.Publish(tableId, done, TableTimeService.GmSource, ActivityCategory.Combat);
        return AgentActionResult.From(AgentActionOutcome.Done, done, proposal.Id);
    }

    private async Task<(CharacterEdit Npc, DefenseOptions Options)> PlanStanceAsync(Guid tableId, int npcId, CombatStance stance, ActionCost cost)
    {
        var (npc, _) = await FetchNpcAsync(tableId, npcId, forAction: true);
        var options = await DefenseOptions.ForCharacterAsync(npc, _itemDal, _skillDal);
        if (CombatService.StanceRefusal(npc, stance, options, cost) is { } refusal)
            throw new AgentActionException(refusal);
        return (npc, options);
    }

    #endregion

    #region Disposition

    /// <summary>
    /// Proposes an NPC's disposition change (design/NPC_DISPOSITION.md): it surrenders, switches
    /// sides, is won over, turns on the party, or is betrayed. Rocky's standing ruling: agents
    /// propose, the GM approves or rejects; no editing. On approval the disposition is set through
    /// <see cref="GamePlay.NpcDispositionService"/> (checked again with fresh state: the NPC may have
    /// died or changed side meanwhile), and the table's log says it (the service writes the line).
    /// </summary>
    /// <param name="reason">Why the NPC turns; shown to the GM with the proposal.</param>
    /// <exception cref="AgentActionException">The NPC is dead, or already has that disposition.</exception>
    public async Task<AgentActionResult> SetDispositionAsync(Guid tableId, int npcId, Threa.Dal.Dto.NpcDisposition disposition, string? reason,
        CancellationToken cancellationToken = default)
    {
        await RequireActiveTableAsync(tableId);
        var (npc, _) = await FetchNpcAsync(tableId, npcId, forAction: true);
        if (npc.IsDead)
            throw new AgentActionException($"{npc.Name} is dead: it can't turn.");
        if (npc.DefaultDisposition == disposition)
            throw new AgentActionException($"{npc.Name} is already {disposition}.");
        var summary = string.IsNullOrWhiteSpace(reason)
            ? $"{npc.Name} turns {disposition}"
            : $"{npc.Name} turns {disposition}: {reason.Trim()}";
        var proposal = Submit(new NpcProposal
        {
            TableId = tableId,
            NpcId = npcId,
            NpcName = npc.Name,
            Kind = ProposalKind.Disposition,
            Summary = summary
        });

        var decision = await _queue.WaitForDecisionAsync(proposal, DecisionTimeout, cancellationToken);
        if (decision != ProposalStatus.Approved)
            return NotApproved(decision, proposal, cancellationToken);

        string done;
        try
        {
            // The table may have moved on since the proposal: check again with fresh state
            await RequireActiveTableAsync(tableId);
            var (fresh, _) = await FetchNpcAsync(tableId, npcId, forAction: true);
            if (fresh.IsDead)
                throw new AgentActionException($"{fresh.Name} is dead.");
            var change = await _dispositions.SetAsync(tableId, npcId, disposition, "agent, GM approved");
            // Turned some other way while the proposal waited: nothing was done
            if (!change.Changed)
                throw new AgentActionException(change.Message);
            done = change.Message;
        }
        catch (Exception ex) when (ex is AgentActionException or AgentAccessException or InvalidOperationException)
        {
            return AgentActionResult.From(AgentActionOutcome.Failed, $"Approved, but the disposition can't be changed now: {ex.Message}", proposal.Id);
        }
        return AgentActionResult.From(AgentActionOutcome.Done, done, proposal.Id);
    }

    #endregion

    #region Speech

    /// <summary>
    /// Proposes a line of speech by an NPC (design/NPC_AGENT_MCP.md stage 9): the GM approves it like
    /// every other proposal, and on approval the table's log carries it (the NPC's name as its source,
    /// <see cref="ActivityCategory.Speech"/>), so the players hear it; a hidden NPC's line is the GM's
    /// to see (<see cref="ActivityLogVisibility"/>): the result of a hidden NPC's line says so, and
    /// points at <see cref="RevealAsync"/> (finding 5). Not an action: no AP or FAT, no -1 AS for having
    /// acted, and it doesn't break the NPC's concentration. Refused at once when the NPC is dead or
    /// passed out (it can't speak) or <paramref name="toId"/> isn't at the table; on approval the dead
    /// and passed-out check runs again with fresh state (the table may have moved on while the GM
    /// decided).
    /// </summary>
    /// <param name="text">What the NPC says; trimmed, 1 to 500 characters.</param>
    /// <param name="toId">The character it speaks to (one at the table), or null for the whole table.</param>
    /// <exception cref="AgentActionException">The line is empty or too long, the NPC can't speak, or the addressee isn't at the table.</exception>
    /// <exception cref="AgentAccessException">The NPC isn't one of the table's NPCs.</exception>
    public async Task<AgentActionResult> SayAsync(Guid tableId, int npcId, string text, int? toId,
        CancellationToken cancellationToken = default)
    {
        await RequireActiveTableAsync(tableId);
        var line = text?.Trim() ?? "";
        if (line.Length == 0)
            throw new AgentActionException("The line to say can't be empty.");
        if (line.Length > 500)
            throw new AgentActionException("The line to say is too long: 500 characters at most.");
        var (npc, characters) = await FetchNpcAsync(tableId, npcId, forAction: true);
        if (npc.IsDead || npc.IsPassedOut)
            throw new AgentActionException($"{npc.Name} is {(npc.IsDead ? "dead" : "passed out")}: it can't speak.");
        string? toName = null;
        if (toId is { } targetId)
        {
            toName = characters.FirstOrDefault(c => c.CharacterId == targetId)?.CharacterName
                ?? throw new AgentActionException($"Character {targetId} isn't at this table.");
        }
        var summary = toName == null
            ? $"{npc.Name} says: \"{line}\""
            : $"{npc.Name} says to {toName}: \"{line}\"";
        var proposal = Submit(new NpcProposal
        {
            TableId = tableId,
            NpcId = npcId,
            NpcName = npc.Name,
            Kind = ProposalKind.Speech,
            TargetId = toId,
            Summary = summary
        });

        var decision = await _queue.WaitForDecisionAsync(proposal, DecisionTimeout, cancellationToken);
        if (decision != ProposalStatus.Approved)
            return NotApproved(decision, proposal, cancellationToken);

        CharacterEdit speaker;
        try
        {
            // The table may have moved on since the proposal: check again with fresh state
            await RequireActiveTableAsync(tableId);
            (speaker, _) = await FetchNpcAsync(tableId, npcId, forAction: true);
            if (speaker.IsDead || speaker.IsPassedOut)
                throw new AgentActionException($"{speaker.Name} is {(speaker.IsDead ? "dead" : "passed out")} now.");
        }
        catch (Exception ex) when (ex is AgentActionException or AgentAccessException or InvalidOperationException)
        {
            return AgentActionResult.From(AgentActionOutcome.Failed, $"Approved, but the line can't be said: {ex.Message}", proposal.Id);
        }

        // The table's log: the NPC's own name as its source; a hidden NPC is heard only by the GM. Read from the
        // fresh NPC: one the GM hid while the proposal waited must not be heard by the players
        _activityLog.Publish(new ActivityLogMessage
        {
            TableId = tableId,
            Message = toName == null ? $"\"{line}\"" : $"To {toName}: \"{line}\"",
            Source = speaker.Name,
            Category = ActivityCategory.Speech,
            GmOnly = ActivityLogVisibility.GmOnly(speaker)
        });
        // Finding 5: a hidden NPC's line reaches the GM only - the result says so, and points at reveal
        var message = ActivityLogVisibility.HiddenFromPlayers(speaker)
            ? summary + $" Heard by the GM only: {speaker.Name} is hidden; propose reveal first if the players should hear it."
            : summary;
        return AgentActionResult.From(AgentActionOutcome.Done, message, proposal.Id);
    }

    #endregion

    #region Reveal

    /// <summary>
    /// Proposes that a hidden NPC steps out of hiding: the GM approves it, and on approval the NPC is
    /// made visible to the players - the same command the GM's reveal uses
    /// (<see cref="GamePlay.NpcVisibilitySetter"/>, which also brings its token back on the players'
    /// maps). Finding 5: a spawned NPC is hidden until the GM reveals it, and an agent could not ask.
    /// Refused at once when the NPC is already visible (or dead or gone from the table); on approval
    /// the fresh state decides again (the GM may have revealed it while the proposal waited: that is
    /// done, the result says so).
    /// </summary>
    /// <exception cref="AgentActionException">The NPC is already visible to the players, or is dead.</exception>
    /// <exception cref="AgentAccessException">The NPC isn't one of the table's NPCs.</exception>
    public async Task<AgentActionResult> RevealAsync(Guid tableId, int npcId, CancellationToken cancellationToken = default)
    {
        await RequireActiveTableAsync(tableId);
        var (npc, _) = await FetchNpcAsync(tableId, npcId, forAction: true);
        if (npc.IsDead)
            throw new AgentActionException($"{npc.Name} is dead: a dead NPC can't step out of hiding.");
        if (npc.VisibleToPlayers)
            throw new AgentActionException($"{npc.Name} is already visible to the players.");
        var summary = $"{npc.Name} steps out of hiding: propose making {npc.Name} visible to the players";
        var proposal = Submit(new NpcProposal
        {
            TableId = tableId,
            NpcId = npcId,
            NpcName = npc.Name,
            Kind = ProposalKind.Reveal,
            Summary = summary
        });

        var decision = await _queue.WaitForDecisionAsync(proposal, DecisionTimeout, cancellationToken);
        if (decision != ProposalStatus.Approved)
            return NotApproved(decision, proposal, cancellationToken);

        try
        {
            // The table may have moved on since the proposal: check again with fresh state
            await RequireActiveTableAsync(tableId);
            var (fresh, _) = await FetchNpcAsync(tableId, npcId, forAction: true);
            if (fresh.IsDead)
                throw new AgentActionException($"{fresh.Name} is dead now.");
            if (fresh.VisibleToPlayers)
                return AgentActionResult.From(AgentActionOutcome.Done,
                    $"{fresh.Name} is already visible to the players.", proposal.Id);
            // The GM's own reveal command: the flag, what players' searches found of it, and its token
            await _visibility.ExecuteAsync(tableId, npcId, true);
            return AgentActionResult.From(AgentActionOutcome.Done,
                $"{fresh.Name} is visible to the players now.", proposal.Id);
        }
        catch (Exception ex) when (ex is AgentActionException or AgentAccessException or InvalidOperationException or Csla.Security.SecurityException)
        {
            return AgentActionResult.From(AgentActionOutcome.Failed, $"Approved, but the NPC can't be revealed now: {ex.Message}", proposal.Id);
        }
    }

    #endregion

    #region Medical treatment

    /// <summary>
    /// Proposes medical treatment by an NPC, as a character's Medical on the Play page: an action
    /// (1 AP + 1 FAT, or 2 AP, plus boosts) that ends concentration, rolling the NPC's medical skill
    /// vs TV 8. A success starts the NPC's treatment concentration, and the patient (itself or
    /// another character at the table) is healed when it completes.
    /// </summary>
    /// <param name="targetId">The patient: the NPC itself, or another character at the table.</param>
    /// <param name="skill">A medical skill's name; null for the NPC's best one.</param>
    /// <exception cref="AgentActionException">The NPC can't give that treatment now.</exception>
    public async Task<AgentActionResult> TreatAsync(Guid tableId, int npcId, int targetId, string? skill,
        ActionCostType costType, int apBoost, int fatBoost, CancellationToken cancellationToken = default)
    {
        await RequireActiveTableAsync(tableId);
        var cost = ActionCost.For(costType, apBoost, fatBoost);
        var plan = await PlanTreatmentAsync(tableId, npcId, targetId, skill, cost);
        var proposal = Submit(new NpcProposal
        {
            TableId = tableId,
            NpcId = npcId,
            NpcName = plan.Npc.Name,
            Kind = ProposalKind.Medical,
            TargetId = targetId,
            Summary = $"{plan.Npc.Name} treats {(targetId == npcId ? "itself" : plan.TargetName)} with {plan.Skill.Name} " +
                      $"(AS {plan.Skill.AbilityScore}, {Describe(cost)}" + (apBoost + fatBoost > 0 ? $", +{apBoost + fatBoost} boost" : "") + ")"
        });

        var decision = await _queue.WaitForDecisionAsync(proposal, DecisionTimeout, cancellationToken);
        if (decision != ProposalStatus.Approved)
            return NotApproved(decision, proposal, cancellationToken);

        TreatmentOutcome? outcome = null;
        try
        {
            // The table may have moved on since the proposal: check again with fresh state
            await RequireActiveTableAsync(tableId);
            await PlanTreatmentAsync(tableId, npcId, targetId, skill, cost);
            await ChangeNpcAsync(npcId, n =>
            {
                var current = ChooseMedicalSkill(n, plan.Skill.Name);
                outcome = _combat.Treat(n, current, targetId, plan.TargetName, cost, apBoost + fatBoost);
                return Task.FromResult(true);
            });
        }
        catch (Exception ex) when (ex is AgentActionException or AgentAccessException or InvalidOperationException)
        {
            return AgentActionResult.From(AgentActionOutcome.Failed, $"Approved, but the treatment can't be given now: {ex.Message}", proposal.Id);
        }

        var result = outcome!;
        _activityLog.Publish(tableId, result.Message, TableTimeService.GmSource, ActivityCategory.Health);
        if (result.ConcentrationNote != null)
            _activityLog.Publish(tableId, result.ConcentrationNote, TableTimeService.GmSource, ActivityCategory.Combat);
        var c = result.Check;
        var check = new AgentCheckResult(plan.Skill.Name, c.AbilityScore, c.DiceRoll, c.TotalRoll, MedicalResolver.MedicalTV,
            c.SuccessValue, c.Success, result.StartedConcentration, c.Success ? c.ConcentrationRounds : 0, c.HealingAmount);
        return AgentActionResult.From(AgentActionOutcome.Done, result.Message, proposal.Id, check: check);
    }

    private sealed record TreatmentPlan(CharacterEdit Npc, SkillEdit Skill, string TargetName);

    private async Task<TreatmentPlan> PlanTreatmentAsync(Guid tableId, int npcId, int targetId, string? skill, ActionCost cost)
    {
        var (npc, characters) = await FetchNpcAsync(tableId, npcId, forAction: true);
        var target = characters.FirstOrDefault(c => c.CharacterId == targetId)
            ?? throw new AgentActionException($"Character {targetId} isn't at your table.");
        var chosen = ChooseMedicalSkill(npc, skill);
        if (CombatService.TreatmentRefusal(npc, chosen, cost) is { } refusal)
            throw new AgentActionException(refusal);
        // Stage 17 (Rocky 2026-12-08): with a battle map up, the patient must be within the healer's Range 1 reach
        // (treating itself never is refused); only the GM can allow it, from the GM table
        if (targetId != npcId
            && Map.MapTargeting.MedicalRefusal(await _map.GetFactsAsync(tableId, npcId, targetId), target.CharacterName) is { } far)
            throw new AgentActionException($"{far} (The GM can allow it from the GM table.)");
        return new TreatmentPlan(npc, chosen, target.CharacterName);
    }

    // The named medical skill, or the NPC's best one
    private static SkillEdit ChooseMedicalSkill(CharacterEdit npc, string? skill)
    {
        var medical = npc.Skills.Where(s => s.IsMedicalSkill).ToList();
        if (skill == null)
            return medical.OrderByDescending(s => s.AbilityScore).FirstOrDefault()
                ?? throw new AgentActionException($"{npc.Name} has no medical skill (First-Aid, Nursing, Doctor...).");
        return medical.FirstOrDefault(s => s.Name.Equals(skill.Trim(), StringComparison.OrdinalIgnoreCase))
            ?? throw new AgentActionException(npc.Skills.Any(s => s.Name.Equals(skill.Trim(), StringComparison.OrdinalIgnoreCase))
                ? $"{skill} isn't a medical skill."
                : $"{npc.Name} has no skill \"{skill}\"." +
                  (medical.Count > 0 ? $" Its medical skills: {string.Join(", ", medical.Select(s => s.Name))}." : ""));
    }

    #endregion

    #region Rest, reload and unload

    /// <summary>
    /// Proposes that an NPC rests instead of acting this round, as a character's Rest on the Play
    /// page: <paramref name="ap"/> AP (1 up to what it has), each recovering 1 FAT at the end of the
    /// round; the round's other AP is held. Only before it has acted or spent AP this round, and
    /// only with FAT to recover. Resting ends parry mode.
    /// </summary>
    /// <exception cref="AgentActionException">The NPC can't rest now.</exception>
    public async Task<AgentActionResult> RestAsync(Guid tableId, int npcId, int ap, CancellationToken cancellationToken = default)
    {
        await RequireActiveTableAsync(tableId);
        var npc = await PlanRestAsync(tableId, npcId, ap);
        var proposal = Submit(new NpcProposal
        {
            TableId = tableId,
            NpcId = npcId,
            NpcName = npc.Name,
            Kind = ProposalKind.Rest,
            Summary = $"{npc.Name} rests with {ap} AP instead of acting (FAT {npc.Fatigue.Value}/{npc.Fatigue.BaseValue})"
        });

        var decision = await _queue.WaitForDecisionAsync(proposal, DecisionTimeout, cancellationToken);
        if (decision != ProposalStatus.Approved)
            return NotApproved(decision, proposal, cancellationToken);

        string? broke = null;
        try
        {
            // The table may have moved on since the proposal: check again with fresh state
            await RequireActiveTableAsync(tableId);
            await PlanRestAsync(tableId, npcId, ap);
            await ChangeNpcAsync(npcId, n =>
            {
                // A rest is a full-round action: it ends the NPC's concentration (said in the log)
                broke = _combat.Rest(n, ap);
                return Task.FromResult(true);
            });
        }
        catch (Exception ex) when (ex is AgentActionException or AgentAccessException or InvalidOperationException)
        {
            return AgentActionResult.From(AgentActionOutcome.Failed, $"Approved, but the NPC can't rest now: {ex.Message}", proposal.Id);
        }

        if (broke != null)
            _activityLog.Publish(tableId, broke, TableTimeService.GmSource, ActivityCategory.Health);
        string done = $"{npc.Name} rests with {ap} AP: {ap} FAT recovered at the end of the round, unless an active defense or a failed Focus check spoils it.";
        _activityLog.Publish(tableId, done, TableTimeService.GmSource, ActivityCategory.Health);
        return AgentActionResult.From(AgentActionOutcome.Done, broke != null ? $"{broke} {done}" : done, proposal.Id);
    }

    private async Task<CharacterEdit> PlanRestAsync(Guid tableId, int npcId, int ap)
    {
        var (npc, _) = await FetchNpcAsync(tableId, npcId, forAction: true);
        if (CombatService.RestRefusal(npc, ap) is { } refusal)
            throw new AgentActionException(refusal);
        return npc;
    }

    /// <summary>The NPC's ranged weapons, their loaded rounds, and the ammo it carries that fits each.</summary>
    public async Task<IReadOnlyList<AgentWeaponAmmo>> GetAmmoAsync(Guid tableId, int npcId)
    {
        await RequireActiveTableAsync(tableId);
        var (npc, _) = await FetchNpcAsync(tableId, npcId);
        var (weapons, sources) = await LoadAmmoAsync(npc);
        return weapons.Select(w => new AgentWeaponAmmo(w.Name, w.AcceptedAmmoType, w.LoadedAmmo, w.Capacity, w.ReloadType,
            w.AcceptsLooseAmmo,
            WeaponReloadService.CompatibleSources(w, sources)
                .Select(s =>
                {
                    var plan = WeaponReloadService.PlanReload(w, s);
                    return new AgentAmmoSource(s.Name, !s.IsLooseAmmo, s.CurrentAmmo, plan.Rounds, plan.ConcentrationRounds,
                        s.StowedIn, s.RetrievalAP, s.Contents);
                })
                .ToList(),
            w.LoadedContents)).ToList();
    }

    /// <summary>
    /// Proposes that an NPC reloads a ranged weapon, as a character's Reload on the Play page: in
    /// combat an action (1 AP + 1 FAT, or 2 AP) that ends concentration; out of combat it costs
    /// nothing (Rocky 2026-12-22, as equipping is free out of combat) and the proposal says so. A
    /// magazine, or a single loose round, loads at once (in the same transaction as the NPC's
    /// payment); more loose rounds take concentration (3 rounds per game round) and load when it
    /// completes, in or out of combat.
    /// </summary>
    /// <param name="weapon">The weapon's name; null when the NPC has one ranged weapon.</param>
    /// <param name="ammo">The magazine or loose ammo's name; null for the fullest magazine that
    /// fits, else the largest stack of loose rounds.</param>
    /// <exception cref="AgentActionException">The NPC can't reload now.</exception>
    public async Task<AgentActionResult> ReloadAsync(Guid tableId, int npcId, string? weapon, string? ammo, ActionCostType costType,
        CancellationToken cancellationToken = default)
    {
        await RequireActiveTableAsync(tableId);
        var cost = ActionCost.For(costType);
        bool inCombat = await InCombatAsync(tableId);
        var (npc, _) = await FetchNpcAsync(tableId, npcId, forAction: true);
        var plan = await PlanReloadAsync(npc, weapon, ammo, cost, inCombat);
        var load = WeaponReloadService.PlanReload(plan.Weapon, plan.Source);
        string takes = load.NeedsConcentration ? $", {load.ConcentrationRounds} round(s) of concentration" : "";
        var proposal = Submit(new NpcProposal
        {
            TableId = tableId,
            NpcId = npcId,
            NpcName = npc.Name,
            Kind = ProposalKind.Reload,
            Summary = $"{npc.Name} reloads {plan.Weapon.Name} with {load.Rounds} round(s) from {plan.Source.Name}" +
                      (inCombat ? $" ({Describe(cost)}{takes})" : $" (free out of combat{takes})")
        });

        var decision = await _queue.WaitForDecisionAsync(proposal, DecisionTimeout, cancellationToken);
        if (decision != ProposalStatus.Approved)
            return NotApproved(decision, proposal, cancellationToken);

        ReloadOutcome? outcome = null;
        try
        {
            // The table may have moved on since the proposal (combat started or ended, so the
            // reload is paid or free now): check again with fresh state. The ammo moves
            // (immediate reloads) in the same transaction as the NPC's save
            await RequireActiveTableAsync(tableId);
            await FetchNpcAsync(tableId, npcId, forAction: true);
            bool stillInCombat = await InCombatAsync(tableId);
            await ChangeNpcAsync(npcId, async n =>
            {
                var current = await PlanReloadAsync(n, plan.Weapon.ItemId.ToString(), plan.Source.ItemId.ToString(), cost, stillInCombat);
                outcome = await _reload.ReloadAsync(n, current.Weapon, current.Source, cost, stillInCombat);
                await _reload.MoveAmmoAsync(n, outcome);
                return true;
            });
        }
        catch (Exception ex) when (ex is AgentActionException or AgentAccessException or InvalidOperationException)
        {
            return AgentActionResult.From(AgentActionOutcome.Failed, $"Approved, but the NPC can't reload now: {ex.Message}", proposal.Id);
        }

        return Logged(tableId, outcome!, proposal.Id);
    }

    private sealed record ReloadChoice(RangedWeaponInfo Weapon, AmmoSourceInfo Source);

    private async Task<ReloadChoice> PlanReloadAsync(CharacterEdit npc, string? weapon, string? ammo, ActionCost cost, bool inCombat)
    {
        var (weapons, sources) = await LoadAmmoAsync(npc);
        var chosen = ChooseRangedWeapon(npc, weapons, weapon);
        var fits = WeaponReloadService.CompatibleSources(chosen, sources).ToList();

        AmmoSourceInfo? source;
        if (ammo != null)
        {
            source = FindSource(fits, ammo);
            if (source == null)
                throw new AgentActionException(FindSource(sources, ammo) is { } other
                    ? $"{other.Name} doesn't fit {chosen.Name} (or is empty). get_ammo lists what fits."
                    : $"{npc.Name} has no ammo \"{ammo}\". get_ammo lists what fits {chosen.Name}.");
        }
        else
        {
            // A magazine is quickest (loose rounds take concentration beyond one): the one that loads
            // the most, and of those the one within easiest reach (stowed ones cost AP to get out)
            source = fits.Where(s => !s.IsLooseAmmo)
                    .OrderByDescending(s => WeaponReloadService.PlanReload(chosen, s).Rounds).ThenBy(s => s.RetrievalAP)
                    .FirstOrDefault()
                ?? fits.OrderByDescending(s => WeaponReloadService.PlanReload(chosen, s).Rounds).ThenBy(s => s.RetrievalAP)
                    .FirstOrDefault()
                ?? throw new AgentActionException($"{npc.Name} carries no ammo that fits {chosen.Name}" +
                    (string.IsNullOrEmpty(chosen.AcceptedAmmoType) ? "." : $" ({chosen.AcceptedAmmoType})."));
        }

        if (WeaponReloadService.ReloadRefusal(npc, chosen, source, cost, inCombat) is { } refusal)
            throw new AgentActionException(refusal);
        return new ReloadChoice(chosen, source);
    }

    /// <summary>
    /// Proposes that an NPC unloads a ranged weapon, as a character's Unload on the Play page: in
    /// combat an action (1 AP + 1 FAT, or 2 AP) that ends concentration; out of combat it costs
    /// nothing (Rocky 2026-12-22) and the proposal says so. One round comes out at once, into the
    /// NPC's loose ammo; more take concentration (3 rounds per game round), in or out of combat.
    /// </summary>
    /// <param name="weapon">The weapon's name; null when the NPC has one ranged weapon.</param>
    /// <param name="rounds">Rounds to take out; null for all of them.</param>
    /// <exception cref="AgentActionException">The NPC can't unload now.</exception>
    public async Task<AgentActionResult> UnloadAsync(Guid tableId, int npcId, string? weapon, int? rounds, ActionCostType costType,
        CancellationToken cancellationToken = default)
    {
        await RequireActiveTableAsync(tableId);
        var cost = ActionCost.For(costType);
        bool inCombat = await InCombatAsync(tableId);
        var (npc, _) = await FetchNpcAsync(tableId, npcId, forAction: true);
        var chosen = await PlanUnloadAsync(npc, weapon, rounds, cost, inCombat);
        var unload = WeaponReloadService.PlanUnload(chosen, rounds);
        string takes = unload.NeedsConcentration ? $", {unload.ConcentrationRounds} round(s) of concentration" : "";
        var proposal = Submit(new NpcProposal
        {
            TableId = tableId,
            NpcId = npcId,
            NpcName = npc.Name,
            Kind = ProposalKind.Unload,
            Summary = $"{npc.Name} unloads {unload.Rounds} round(s) from {chosen.Name}" +
                      (inCombat ? $" ({Describe(cost)}{takes})" : $" (free out of combat{takes})")
        });

        var decision = await _queue.WaitForDecisionAsync(proposal, DecisionTimeout, cancellationToken);
        if (decision != ProposalStatus.Approved)
            return NotApproved(decision, proposal, cancellationToken);

        ReloadOutcome? outcome = null;
        try
        {
            // The table may have moved on since the proposal (combat started or ended, so the
            // unload is paid or free now): check again with fresh state
            await RequireActiveTableAsync(tableId);
            await FetchNpcAsync(tableId, npcId, forAction: true);
            bool stillInCombat = await InCombatAsync(tableId);
            await ChangeNpcAsync(npcId, async n =>
            {
                var current = await PlanUnloadAsync(n, chosen.ItemId.ToString(), rounds, cost, stillInCombat);
                outcome = await _reload.UnloadAsync(n, current, rounds, cost, stillInCombat);
                await _reload.MoveAmmoAsync(n, outcome);
                return true;
            });
        }
        catch (Exception ex) when (ex is AgentActionException or AgentAccessException or InvalidOperationException)
        {
            return AgentActionResult.From(AgentActionOutcome.Failed, $"Approved, but the NPC can't unload now: {ex.Message}", proposal.Id);
        }

        return Logged(tableId, outcome!, proposal.Id);
    }

    private async Task<RangedWeaponInfo> PlanUnloadAsync(CharacterEdit npc, string? weapon, int? rounds, ActionCost cost, bool inCombat)
    {
        var options = await AttackOptions.ForCharacterAsync(npc, _itemDal, _templateDal, _skillDal);
        var chosen = ChooseRangedWeapon(npc, options.RangedWeapons, weapon);
        if (await _reload.UnloadRefusalAsync(npc, chosen, rounds, cost, inCombat) is { } refusal)
            throw new AgentActionException(refusal);
        return chosen;
    }

    private async Task<(IReadOnlyList<RangedWeaponInfo> Weapons, List<AmmoSourceInfo> Sources)> LoadAmmoAsync(CharacterEdit npc)
    {
        var options = await AttackOptions.ForCharacterAsync(npc, _itemDal, _templateDal, _skillDal);
        var sources = await _reload.GetAmmoSourcesAsync(npc.Id, options.RangedWeapons.Select(w => w.ItemId));
        return (options.RangedWeapons, sources);
    }

    // The named ranged weapon (by item id or name), or the only one
    private static RangedWeaponInfo ChooseRangedWeapon(CharacterEdit npc, IReadOnlyList<RangedWeaponInfo> weapons, string? weapon)
    {
        if (weapons.Count == 0)
            throw new AgentActionException($"{npc.Name} has no ranged weapon equipped.");
        if (weapon == null)
            return weapons.Count == 1
                ? weapons[0]
                : throw new AgentActionException($"Name the weapon: {string.Join(", ", weapons.Select(w => w.Name))}.");
        return weapons.FirstOrDefault(w => Guid.TryParse(weapon, out var id) && w.ItemId == id)
            ?? weapons.FirstOrDefault(w => w.Name.Equals(weapon.Trim(), StringComparison.OrdinalIgnoreCase))
            ?? throw new AgentActionException($"{npc.Name} has no ranged weapon \"{weapon}\": {string.Join(", ", weapons.Select(w => w.Name))}.");
    }

    // A source by item id, then by name (case-insensitive)
    private static AmmoSourceInfo? FindSource(IEnumerable<AmmoSourceInfo> sources, string ammo)
    {
        var list = sources.ToList();
        return list.FirstOrDefault(s => Guid.TryParse(ammo, out var id) && s.ItemId == id)
            ?? list.FirstOrDefault(s => s.Name.Equals(ammo.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    private AgentActionResult Logged(Guid tableId, ReloadOutcome outcome, Guid proposalId)
    {
        _activityLog.Publish(tableId, outcome.Message, TableTimeService.GmSource, ActivityCategory.Combat);
        if (outcome.ConcentrationNote != null)
            _activityLog.Publish(tableId, outcome.ConcentrationNote, TableTimeService.GmSource, ActivityCategory.Combat);
        return AgentActionResult.From(AgentActionOutcome.Done, outcome.Message, proposalId);
    }

    #endregion

    #region Equipment

    /// <summary>
    /// Everything the NPC carries: what's equipped and where, the slots each equippable item goes
    /// in, what it's inside (a container, or a Skillwire for a slotted chip), whether a curse holds
    /// it, and what changing it takes in combat.
    /// </summary>
    public async Task<IReadOnlyList<AgentInventoryItem>> GetInventoryAsync(Guid tableId, int npcId)
    {
        await RequireActiveTableAsync(tableId);
        var (npc, _) = await FetchNpcAsync(tableId, npcId);
        var items = await _itemDal.GetCharacterItemsAsync(npc.Id);
        var names = items.ToDictionary(i => i.Id, i => ItemName(i));
        var result = new List<AgentInventoryItem>();
        // Checked per item, in order: the refusal reads the item fresh and changes nothing (ItemActivationService's
        // checks), and what it settles in memory it settles on its own reads, so nothing of one item reaches the next
        foreach (var i in items.OrderByDescending(i => i.IsEquipped).ThenBy(i => ItemName(i)))
        {
            var template = i.Template;
            bool equippable = template != null && EquipmentRules.IsEquippable(template);
            bool chip = ItemSockets.KindOf(template) != null;
            var slots = i.IsEquipped ? EquipmentService.SlotsOf(i) : equippable ? EquipmentRules.TemplateSlots(template!) : [];
            var toggles = new List<AgentToggle>();
            if (template != null)
                foreach (var e in ItemActivationService.ToggleableEffects(template))
                {
                    var isOn = ItemActivationService.IsOn(npc, i.Id, e);
                    // Why switching it on would be refused now (null when it's on or it can): the check toggle_effect
                    // proposes with, the same request
                    string? notNow = !isOn
                        ? await NotNowAsync(npc, new ActivationRequest(ActivationKind.Activate, i.Id, e.Name))
                        : null;
                    toggles.Add(new AgentToggle(e.Name, e.Description, e.ToggleApCost, isOn,
                        ItemActivationService.ToggleOnRounds(e), notNow));
                }
            // Why use_item would be refused now (null when it isn't usable or it can be used): as use_item proposes it
            string? useNotNow = template != null && ItemActivationService.IsUsable(template)
                ? await NotNowAsync(npc, new ActivationRequest(ActivationKind.Use, i.Id))
                : null;
            result.Add(new AgentInventoryItem(
                i.Id,
                ItemName(i),
                template?.ItemType.ToString() ?? "",
                i.StackSize,
                EquipmentService.SlotsOf(i).Select(s => s.ToString()).ToList(),
                equippable ? EquipmentRules.TemplateSlots(template!).Select(s => s.ToString()).ToList() : [],
                template?.OccupiesAllSlots == true,
                i.ContainerItemId is { } c ? names.GetValueOrDefault(c) : null,
                equippable ? EquipmentRules.InCombat(template!, slots).ToString()
                    : chip ? CombatEquipChange.Action.ToString() : null,
                npc.Effects.Any(e => e.SourceItemId == i.Id && e.IsBlockingUnequip),
                template != null && ItemActivationService.IsUsable(template),
                toggles,
                template != null && ItemActivationService.IsUsable(template) ? ItemActivationService.UseRounds(template) : 0,
                ItemPools.Of(i, template, npc)
                    .Select(p => AgentItemPool.From(ItemName(i), p, npc))
                    .ToList(),
                template == null ? null : ItemPowerCost(npc, template),
                useNotNow));
        }
        return result;
    }

    // Why an activation would be refused now, for get_inventory's NotNow/UseNotNow (review findings 1-2): refused
    // only when both action costs are (1 AP + 1 FAT and 2 AP; the proposal tools take either), with the first's
    // reason; a check that fails for any other reason (a read failing) leaves it unknown (null) rather than
    // failing the whole inventory
    private async Task<string?> NotNowAsync(CharacterEdit npc, ActivationRequest request)
    {
        try
        {
            if (await _activation.RefusalAsync(npc, request, ActionCostType.OneAPOneFat) is not { } refusal)
                return null;
            return await _activation.RefusalAsync(npc, request, ActionCostType.TwoAP) == null ? null : refusal;
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Checking whether NPC {NpcId} can activate item {ItemId} failed; listing it without the check",
                npc.Id, request.ItemId);
            return null;
        }
    }

    // What the item's power-setting effects cost, in words (null when none of them has power settings)
    private static string? ItemPowerCost(CharacterEdit npc, Threa.Dal.Dto.ItemTemplate template)
    {
        var costs = template.Effects
            .Where(e => e.IsActive && e.Power != null)
            .Select(e => $"{e.Name}: {PowerCasting.DescribeCost(npc, e.Power!)}")
            .ToList();
        return costs.Count == 0 ? null : string.Join("; ", costs);
    }

    /// <summary>
    /// Proposes that an NPC equips an item it carries, as a character does on the Play page's
    /// inventory: into <paramref name="slot"/> (null: the item's own; needed when it may go in
    /// several), replacing what's there; taken out of a container first. A skill chip is slotted
    /// into the NPC's Skillwire instead. Out of combat it's free; in combat drawing or swapping what's
    /// in hand, jewelry and chips is an action (1 AP + 1 FAT, or 2 AP) that ends concentration, and
    /// other worn gear can't be changed.
    /// </summary>
    /// <param name="item">The item's id or name, from <see cref="GetInventoryAsync"/>.</param>
    /// <exception cref="AgentActionException">The NPC can't equip it now.</exception>
    public async Task<AgentActionResult> EquipAsync(Guid tableId, int npcId, string item, Threa.Dal.Dto.EquipmentSlot? slot,
        ActionCostType costType, CancellationToken cancellationToken = default)
    {
        await RequireActiveTableAsync(tableId);
        var (npc, _) = await FetchNpcAsync(tableId, npcId, forAction: true);
        var chosen = await FindItemAsync(npc, item, preferEquipped: false);
        // Something that goes in a socket and not in a slot (a chip, a gem) is socketed instead
        bool socket = ItemSockets.KindOf(chosen.Template) != null
            && (chosen.Template!.ItemType == Threa.Dal.Dto.ItemType.SkillChip || !EquipmentRules.IsEquippable(chosen.Template));
        var request = socket
            ? new EquipmentRequest(EquipmentChangeKind.Socket, chosen.Id)
            : new EquipmentRequest(EquipmentChangeKind.Equip, chosen.Id, slot);
        string summary = socket
            ? ItemSockets.KindOf(chosen.Template) == Threa.Dal.Dto.SocketKinds.Chip
                ? $"{npc.Name} slots {ItemName(chosen)} into its Skillwire"
                : $"{npc.Name} sets {ItemName(chosen)} in a socket"
            : $"{npc.Name} equips {ItemName(chosen)}" + (slot is { } s ? $" ({s})" : "");
        return await ProposeEquipmentChangeAsync(tableId, npc, request, ProposalKind.Equip, summary, costType, cancellationToken);
    }

    /// <summary>
    /// Proposes that an NPC unequips an item into its inventory (a skill chip comes out of its
    /// Skillwire), as on the Play page: free out of combat; in combat stowing what's in hand,
    /// jewelry and chips is an action, and other worn gear can't be taken off. A cursed item can't be.
    /// </summary>
    /// <param name="item">The item's id or name, from <see cref="GetInventoryAsync"/>.</param>
    /// <exception cref="AgentActionException">The NPC can't unequip it now.</exception>
    public async Task<AgentActionResult> UnequipAsync(Guid tableId, int npcId, string item, ActionCostType costType,
        CancellationToken cancellationToken = default)
    {
        await RequireActiveTableAsync(tableId);
        var (npc, _) = await FetchNpcAsync(tableId, npcId, forAction: true);
        var chosen = await FindItemAsync(npc, item, preferEquipped: true);
        // Something socketed (a chip, a gem) comes out of its socket
        bool socketed = !chosen.IsEquipped && ItemSockets.KindOf(chosen.Template) != null && chosen.ContainerItemId.HasValue;
        var request = socketed
            ? new EquipmentRequest(EquipmentChangeKind.Unsocket, chosen.Id)
            : new EquipmentRequest(EquipmentChangeKind.Unequip, chosen.Id);
        string summary = socketed
            ? ItemSockets.KindOf(chosen.Template) == Threa.Dal.Dto.SocketKinds.Chip
                ? $"{npc.Name} pulls {ItemName(chosen)} from its Skillwire"
                : $"{npc.Name} takes {ItemName(chosen)} out of its socket"
            : $"{npc.Name} unequips {ItemName(chosen)}";
        return await ProposeEquipmentChangeAsync(tableId, npc, request, ProposalKind.Unequip, summary, costType, cancellationToken);
    }

    private async Task<AgentActionResult> ProposeEquipmentChangeAsync(Guid tableId, CharacterEdit npc, EquipmentRequest request,
        ProposalKind kind, string summary, ActionCostType costType, CancellationToken cancellationToken)
    {
        bool inCombat = await InCombatAsync(tableId);
        if (await _equipment.RefusalAsync(npc, request, inCombat, costType) is { } refusal)
            throw new AgentActionException(refusal);
        var proposal = Submit(new NpcProposal
        {
            TableId = tableId,
            NpcId = npc.Id,
            NpcName = npc.Name,
            Kind = kind,
            Summary = summary + (inCombat ? $" ({Describe(ActionCost.For(costType))})" : " (free, out of combat)")
        });

        var decision = await _queue.WaitForDecisionAsync(proposal, DecisionTimeout, cancellationToken);
        if (decision != ProposalStatus.Approved)
            return NotApproved(decision, proposal, cancellationToken);

        EquipmentOutcome outcome;
        try
        {
            // The table may have moved on (combat started or ended): the change is checked and made
            // with fresh state, in one transaction
            await RequireActiveTableAsync(tableId);
            await FetchNpcAsync(tableId, npc.Id, forAction: true);
            outcome = await _equipment.ChangeAsync(npc.Id, request, await InCombatAsync(tableId), costType);
        }
        catch (Exception ex) when (ex is AgentActionException or AgentAccessException or InvalidOperationException)
        {
            return AgentActionResult.From(AgentActionOutcome.Failed, $"Approved, but it can't be done now: {ex.Message}", proposal.Id);
        }

        var category = outcome.WasAction ? ActivityCategory.Combat : ActivityCategory.Action;
        _activityLog.Publish(tableId, outcome.Message, TableTimeService.GmSource, category);
        if (outcome.ConcentrationNote != null)
            _activityLog.Publish(tableId, outcome.ConcentrationNote, TableTimeService.GmSource, ActivityCategory.Combat);
        return AgentActionResult.From(AgentActionOutcome.Done, outcome.Message, proposal.Id);
    }

    // The NPC's item by id, then by name (case-insensitive); of several with that name, one that is
    // (preferEquipped) or isn't equipped
    private async Task<Threa.Dal.Dto.CharacterItem> FindItemAsync(CharacterEdit npc, string item, bool preferEquipped)
    {
        var items = await _itemDal.GetCharacterItemsAsync(npc.Id);
        if (Guid.TryParse(item, out var id))
            return items.FirstOrDefault(i => i.Id == id)
                ?? throw new AgentActionException($"{npc.Name} has no item {id}. get_inventory lists what it carries.");
        var named = items.Where(i => ItemName(i).Equals(item.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
        if (named.Count == 0)
            throw new AgentActionException($"{npc.Name} carries no \"{item}\". get_inventory lists what it carries.");
        var preferred = named.Where(i => i.IsEquipped == preferEquipped).ToList();
        var pick = preferred.Count > 0 ? preferred : named;
        return pick.Count == 1
            ? pick[0]
            : throw new AgentActionException($"{npc.Name} carries {pick.Count} \"{item}\": name one by its id from get_inventory.");
    }

    private static string ItemName(Threa.Dal.Dto.CharacterItem item) =>
        item.CustomName ?? item.Template?.Name ?? "(unknown item)";

    private async Task<bool> InCombatAsync(Guid tableId) => (await _tablePortal.FetchAsync(tableId)).IsInCombat;

    #endregion

    #region Item activation

    /// <summary>
    /// Proposes turning a toggleable effect of an equipped item on or off (an implant, a ring...),
    /// as on the Play page: it costs the effect's AP (0 = free), which isn't an action.
    /// </summary>
    /// <param name="item">The item's id or name, from <see cref="GetInventoryAsync"/>.</param>
    /// <param name="effect">The effect's name; null when the item has only one.</param>
    /// <exception cref="AgentActionException">It can't be toggled now.</exception>
    public async Task<AgentActionResult> ToggleEffectAsync(Guid tableId, int npcId, string item, string? effect, bool on,
        CancellationToken cancellationToken = default)
    {
        await RequireActiveTableAsync(tableId);
        var (npc, _) = await FetchNpcAsync(tableId, npcId, forAction: true);
        var chosen = await FindItemAsync(npc, item, preferEquipped: true);
        var request = new ActivationRequest(on ? ActivationKind.Activate : ActivationKind.Deactivate, chosen.Id, effect);
        // Named for the GM (the check refuses an unnamed effect on an item with several)
        var toggles = chosen.Template == null ? [] : ItemActivationService.ToggleableEffects(chosen.Template);
        var named = toggles.FirstOrDefault(e => effect == null || e.Name.Equals(effect.Trim(), StringComparison.OrdinalIgnoreCase));
        string cost = named is { ToggleApCost: > 0 } ? $" ({named.ToggleApCost} AP)" : " (free)";
        // Turning it on may take a full round or longer (lighting a torch): a full-round action
        string takes = on && named != null && ItemActivationService.ToggleOnRounds(named) is > 0 and var rounds
            ? $", taking {ActionDuration.Describe(rounds)}" : "";
        return await ProposeActivationAsync(tableId, npc, request, ProposalKind.Toggle,
            $"{npc.Name} turns {named?.Name ?? effect ?? "an effect"} of {ItemName(chosen)} {(on ? "on" : "off")}{cost}{takes}",
            ActionCostType.OneAPOneFat, cancellationToken);
    }

    /// <summary>
    /// Proposes that an NPC uses an item (a potion, a stim...), as on the Play page: an action
    /// (1 AP + 1 FAT, or 2 AP) that ends concentration, applying the item's On Use effects; a
    /// consumable is used up.
    /// </summary>
    /// <param name="item">The item's id or name, from <see cref="GetInventoryAsync"/>.</param>
    /// <exception cref="AgentActionException">It can't be used now.</exception>
    public async Task<AgentActionResult> UseItemAsync(Guid tableId, int npcId, string item, ActionCostType costType,
        CancellationToken cancellationToken = default)
    {
        await RequireActiveTableAsync(tableId);
        var (npc, _) = await FetchNpcAsync(tableId, npcId, forAction: true);
        var chosen = await FindItemAsync(npc, item, preferEquipped: false);
        string takes = chosen.Template != null && ItemActivationService.UseRounds(chosen.Template) is > 0 and var rounds
            ? $", taking {ActionDuration.Describe(rounds)}" : "";
        return await ProposeActivationAsync(tableId, npc, new ActivationRequest(ActivationKind.Use, chosen.Id), ProposalKind.UseItem,
            $"{npc.Name} uses {ItemName(chosen)} ({Describe(ActionCost.For(costType))}{takes})", costType, cancellationToken);
    }

    private async Task<AgentActionResult> ProposeActivationAsync(Guid tableId, CharacterEdit npc, ActivationRequest request,
        ProposalKind kind, string summary, ActionCostType costType, CancellationToken cancellationToken)
    {
        if (await _activation.RefusalAsync(npc, request, costType) is { } refusal)
            throw new AgentActionException(refusal);
        var proposal = Submit(new NpcProposal
        {
            TableId = tableId,
            NpcId = npc.Id,
            NpcName = npc.Name,
            Kind = kind,
            Summary = summary
        });

        var decision = await _queue.WaitForDecisionAsync(proposal, DecisionTimeout, cancellationToken);
        if (decision != ProposalStatus.Approved)
            return NotApproved(decision, proposal, cancellationToken);

        ActivationOutcome outcome;
        try
        {
            // Checked and made with fresh state, in one transaction
            await RequireActiveTableAsync(tableId);
            await FetchNpcAsync(tableId, npc.Id, forAction: true);
            outcome = await _activation.ChangeAsync(npc.Id, request, costType,
                (await _tablePortal.FetchAsync(tableId)).CurrentTimeSeconds);
        }
        catch (Exception ex) when (ex is AgentActionException or AgentAccessException or InvalidOperationException)
        {
            return AgentActionResult.From(AgentActionOutcome.Failed, $"Approved, but it can't be done now: {ex.Message}", proposal.Id);
        }

        _activityLog.Publish(tableId, outcome.Message, TableTimeService.GmSource,
            outcome.WasAction ? ActivityCategory.Combat : ActivityCategory.Effect);
        if (outcome.ConcentrationNote != null)
            _activityLog.Publish(tableId, outcome.ConcentrationNote, TableTimeService.GmSource, ActivityCategory.Combat);
        return AgentActionResult.From(AgentActionOutcome.Done, outcome.Message, proposal.Id);
    }

    #endregion

    #region Powers

    /// <summary>
    /// How an NPC's agent asks for a power cast (<c>activate_power</c>, design/NPC_AGENT_MCP.md "7. Powers"): the
    /// power's skill, its target (a character at the table, or for an area or a place the aim: a spot or a
    /// character's token; for a chain and an area without a map, the targets in order), the action's cost and
    /// boost, the generic points' payment, the any-one-school choice, X and its pool, the pump and its pool,
    /// Drive VIT and the most Drives, the action options (skip gestures/vocals/components, faster steps) and the
    /// cost type. The cast runs through <see cref="PowerCastingService.CastAsync"/> as a player's cast is; a
    /// ritual power's is begun as an extended action (<see cref="ExtendedActionService.BeginRitualAsync"/>).
    /// </summary>
    public sealed record AgentPowerCast
    {
        /// <summary>The power's skill, by id or by name (get_npc lists its powers).</summary>
        public required string Skill { get; init; }

        /// <summary>The target's character id, or null: the NPC itself (a Self power's only target).</summary>
        public int? TargetId { get; init; }

        /// <summary>An area's or a place's aim: a spot on the map, in squares (with <see cref="AreaY"/>.</summary>
        public double? AreaX { get; init; }

        /// <summary>An area's or a place's aim: the spot's y (with <see cref="AreaX"/>.</summary>
        public double? AreaY { get; init; }

        /// <summary>An area's or a place's aim: a character whose token it is aimed at, instead of a spot.</summary>
        public int? AreaAtCharacterId { get; init; }

        /// <summary>A chain's targets in order, or an area's targets without a map.</summary>
        public IReadOnlyList<int> TargetIds { get; init; } = [];

        /// <summary>How the cast's action is paid: 1 AP + 1 FAT, or 2 AP.</summary>
        public ActionCostType CostType { get; init; } = ActionCostType.OneAPOneFat;

        /// <summary>Boost points, +1 AS each, paid as the cost pays them.</summary>
        public int Boost { get; init; }

        /// <summary>How the generic points are paid: 2 AP each, 1 AP + 1 FAT each, or a school's mana.</summary>
        public GenericPayment GenericPayment { get; init; } = GenericPayment.TwoAP;

        /// <summary>The mana pool the generic points come from (a pool kind, "mana:fire"), with mana payment.</summary>
        public string? GenericPool { get; init; }

        /// <summary>The one school the any-one-school mana ({M}) is paid from, by school id or name.</summary>
        public string? AnySchool { get; init; }

        /// <summary>The power's X, paid before the roll.</summary>
        public int X { get; init; }

        /// <summary>X's pool: a mana pool kind, or null for FAT.</summary>
        public string? XPool { get; init; }

        /// <summary>Straight FAT pumped after a success, and its pool (null: FAT).</summary>
        public int Pump { get; init; }

        /// <summary>The pump's pool: a mana pool kind, or null for FAT.</summary>
        public string? PumpPool { get; init; }

        /// <summary>VIT driven into FAT when a pool runs short.</summary>
        public int DriveVitality { get; init; }

        /// <summary>The most Drives the cast may make.</summary>
        public int MaxDrives { get; init; } = 1;

        public bool SkipGestures { get; init; }
        public bool SkipVocals { get; init; }
        public bool SkipComponents { get; init; }

        /// <summary>Steps down the casting-time ladder (n rounds to n-1 ... to one action), +1 TV each.</summary>
        public int FasterSteps { get; init; }
    }

    /// <summary>
    /// Proposes that an NPC casts a power (<c>activate_power</c>, design/NPC_AGENT_MCP.md "7. Powers"), as a
    /// player's Magic tab casts it, through <see cref="PowerCastingService.CastAsync"/>: the refusals are checked
    /// before the GM sees anything (the agent gets the refusal at once, nothing queued - a default), the cast is
    /// proposed with its summary, and on approval it is checked again with fresh state and cast (as the NPC's
    /// GM: the agent acts for the GM). A ritual power is begun as an extended action instead (its begin
    /// pre-checks come back at once too). A power attack's exchange is waited for, as an <c>attack</c>'s is;
    /// an offer to a target returns once the offer is made (the target answers it later, stage 5c: a
    /// <c>PowerOffer</c> need, <c>answer_power_offer</c>) and an area's or a chain's exchanges are reported,
    /// not waited on.
    /// </summary>
    /// <exception cref="AgentActionException">The cast can't be proposed (the refusal says why).</exception>
    public async Task<AgentActionResult> ActivatePowerAsync(Guid tableId, int npcId, AgentPowerCast request,
        CancellationToken cancellationToken = default, bool waitForResult = false)
    {
        await RequireActiveTableAsync(tableId);
        var (npc, characters) = await FetchNpcAsync(tableId, npcId, forAction: true);
        var power = FindPower(npc, request.Skill);

        // A ritual is never cast: it is begun as an extended action (stage 8b), the caster joining at once
        if (power != null && PowerCasting.IsRitual(power.Power))
            return await BeginRitualProposalAsync(tableId, npc, power, request.TargetId, cancellationToken);
        if (power == null)
            throw new AgentActionException($"{npc.Name} has no power \"{request.Skill}\". get_npc lists its powers.");

        var cast = BuildCastRequest(npc, power, request);
        CheckCastRefusal(npc, power, cast);
        // Task C finding 3: the target and the map are checked before the GM sees the proposal, as an attack
        // refuses an out-of-reach or unseen target up front - the cast's own checks, shared with it
        // (PowerCastingService.CheckTargetAndMapAsync), not a copy
        try
        {
            await _casting.CheckTargetAndMapAsync(npc, power, cast);
        }
        catch (PowerCastRefusedException ex)
        {
            throw new AgentActionException(ex.Message);
        }

        var proposal = Submit(new NpcProposal
        {
            TableId = tableId,
            NpcId = npc.Id,
            NpcName = npc.Name,
            Kind = ProposalKind.Power,
            TargetId = cast.TargetId ?? npcId,
            Summary = DescribeCast(npc, power, cast, characters)
        });

        var decision = await _queue.WaitForDecisionAsync(proposal, DecisionTimeout, cancellationToken);
        if (decision != ProposalStatus.Approved)
            return NotApproved(decision, proposal, cancellationToken);

        PowerCastOutcome outcome;
        try
        {
            // Checked again with fresh state, then cast (the table may have moved on)
            await RequireActiveTableAsync(tableId);
            var (fresh, _) = await FetchNpcAsync(tableId, npcId, forAction: true);
            var freshPower = FindPower(fresh, request.Skill)
                ?? throw new AgentActionException($"{fresh.Name} no longer has the power {request.Skill}.");
            CheckCastRefusal(fresh, freshPower, cast);
            outcome = await _casting.CastAsync(fresh.Id, cast);
        }
        // Task C finding 2: the shared filter (a cast's own refusal is an InvalidOperationException, in it)
        catch (Exception ex) when (IsApprovalFailure(ex))
        {
            return AgentActionResult.From(AgentActionOutcome.Failed, $"Approved, but the cast can't be made now: {ex.Message}", proposal.Id);
        }

        // A power attack's exchange: the NPC's side is confirmed and paid at the cast, and the target answers it
        // there (as a player's cast is). As `attack` (finding 1), the call does not hold the round for it by
        // default: the exchange is tracked and wait_for_npc_turn reports each result once; with
        // waitForResult the call waits for it, as `attack` did. It is never called off by the agent (the
        // cast stays spent whatever comes of it)
        if (outcome.InteractionId is not { } interactionId)
        {
            var many = "";
            if (outcome.InteractionIds.Count > 0)
            {
                // An area's or a chain's attacks: one exchange per target, each resolving as an attack's does
                if (!waitForResult)
                    foreach (var id in outcome.InteractionIds)
                        _exchangeTracker.Track(id);
                many = $" ({outcome.InteractionIds.Count} exchanges started, one per target; "
                    + (waitForResult ? "each resolves as an attack's does." : "wait_for_npc_turn reports each result as it resolves.")
                    + ")";
            }
            var gm = outcome.GmMessage is { } note ? $" {note}" : "";
            return AgentActionResult.From(AgentActionOutcome.Done,
                $"{outcome.Message}{many}{gm}", proposal.Id);
        }

        if (!waitForResult)
        {
            _exchangeTracker.Track(interactionId);
            var targetName = _targeting.GetInteraction(interactionId)?.DefenderName ?? "its target";
            return AgentActionResult.From(AgentActionOutcome.Done,
                $"{npc.Name}'s {power.Name} on {targetName}: cast; it resolves when {targetName} answers or the round ends - wait_for_npc_turn reports the result",
                proposal.Id, interactionId: interactionId);
        }

        var done = await WaitForExchangeAsync(interactionId, CancellationToken.None);
        if (done?.State == TargetingState.Resolved && done.Resolution is not null)
        {
            var exchange = ToExchange(done);
            return AgentActionResult.From(AgentActionOutcome.Done,
                (exchange.IsHit
                    ? $"{npc.Name}'s {power.Name} hit {exchange.Defender} (SV {exchange.SuccessValue})."
                    : $"{npc.Name}'s {power.Name} missed {exchange.Defender} (SV {exchange.SuccessValue}).")
                + MapChangesText(exchange), proposal.Id, exchange);
        }
        if (done is null || done.State == TargetingState.Cancelled)
            return AgentActionResult.From(AgentActionOutcome.Cancelled,
                $"{npc.Name}'s {power.Name} was called off before it resolved.", proposal.Id);
        // Still open when the wait ends: it resolves at the latest when the round ends (an unanswered defense
        // settles against passive), as any attack's does
        return AgentActionResult.From(AgentActionOutcome.Withdrawn,
            $"{npc.Name}'s {power.Name} is waiting for {done.DefenderName}'s defense; it resolves at the latest " +
            "when the round ends, and its hit lands then if nobody answers.", proposal.Id);
    }

    // A ritual power's begin (stage 8b): proposed like any cast, begun through ExtendedActionService on approval.
    // Review finding 6: the begin's pre-checks run before Submit, as the cast path's refusals-before-the-queue
    // default is (design/NPC_AGENT_MCP.md "7. Powers") - a ritual that can't be begun now comes back at once,
    // nothing queued for the GM. They are what BeginRitualAsync itself refuses, checked up front where it can
    // be: the NPC's ability to act, suppression on the NPC (a ritual's NotCastable is its suppression - a
    // cast's NotYet says "begin it as an extended action", which is this path), another extended action's
    // concentration of its own, and whom it's begun for. A ritual's begin is never refused for its pools:
    // each step's costs are the stepper's own.
    private async Task<AgentActionResult> BeginRitualProposalAsync(Guid tableId, CharacterEdit npc, CastablePower power,
        int? targetId, CancellationToken cancellationToken)
    {
        if (npc.CannotActReason is { } cannotAct)
            throw new AgentActionException($"{cannotAct}: {npc.Name} can't begin {power.Name}.");
        if (PowerSuppression.Refusal(npc, power.Name, power.Power, sourceId => npc.SourceName(sourceId))
                is { } suppressed)
            throw new AgentActionException(suppressed);
        if (npc.GetConcentrationType() == ExtendedActions.ConcentrationType)
            throw new AgentActionException($"{npc.Name} is already taking part in another extended action.");

        // Whom it's begun for, as BeginRitualAsync resolves it (rule 3): an Other ritual reaches someone
        // else - the target must be picked (its own caster is itself), be at the table and be alive; a Self
        // ritual's is the caster; an attack, area, chain or place ritual needs no character target, its
        // outcome reported for the GM to apply
        string? targetName = null;
        if (power.Power.Delivery.Kind == Threa.Dal.Dto.PowerDeliveryKind.Other && targetId is null)
            throw new AgentActionException($"{power.Name} reaches someone else: pick who it is begun for.");
        if (targetId is { } t && t != npc.Id)
        {
            var characters = await _characterListPortal.FetchAsync(tableId);
            var target = characters.FirstOrDefault(c => c.CharacterId == t)
                ?? throw new AgentActionException($"Character {t} isn't at this table.");
            if (target.IsDead && power.Power.Delivery.Kind == Threa.Dal.Dto.PowerDeliveryKind.Other)
                throw new AgentActionException($"{target.CharacterName} is dead: {power.Name} can't be begun for them.");
            targetName = target.CharacterName;
        }

        var proposal = Submit(new NpcProposal
        {
            TableId = tableId,
            NpcId = npc.Id,
            NpcName = npc.Name,
            Kind = ProposalKind.Power,
            TargetId = targetId ?? npc.Id,
            Summary = targetName != null
                ? $"{npc.Name} begins the ritual {power.Name} for {targetName}"
                : $"{npc.Name} begins the ritual {power.Name}"
        });

        var decision = await _queue.WaitForDecisionAsync(proposal, DecisionTimeout, cancellationToken);
        if (decision != ProposalStatus.Approved)
            return NotApproved(decision, proposal, cancellationToken);

        try
        {
            await RequireActiveTableAsync(tableId);
            await FetchNpcAsync(tableId, npc.Id, forAction: true);
            var begun = await _extendedActions.BeginRitualAsync(npc.Id, power.Skill.Id, targetId);
            return AgentActionResult.From(AgentActionOutcome.Done,
                $"{npc.Name} begins the ritual {power.Name} as an extended action (\"{begun.Name}\", id {begun.Id}); " +
                "its steps pour the power in, and take_step or join_extended_action work it.", proposal.Id);
        }
        // Task C finding 2: the shared filter (the gone forms as in the other powers tools)
        catch (Exception ex) when (IsApprovalFailure(ex))
        {
            return AgentActionResult.From(AgentActionOutcome.Failed,
                $"Approved, but the ritual can't be begun now: {ex.Message}", proposal.Id);
        }
    }

    // The power by skill id, then by name (get_npc lists its powers with their ids)
    private static CastablePower? FindPower(CharacterEdit npc, string skill)
    {
        var powers = PowerCasting.Powers(npc);
        return powers.FirstOrDefault(p => p.Skill.Id == skill)
            ?? powers.FirstOrDefault(p => p.Name.Equals(skill.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    // The cast the request asks for, with the cast request's own fields (as the Magic tab builds it)
    private static CastRequest BuildCastRequest(CharacterEdit npc, CastablePower power, AgentPowerCast request)
    {
        var kind = power.Power.Delivery.Kind;
        return new CastRequest
        {
            SkillId = power.Skill.Id,
            // An area, a chain or a place is never cast on one target: its targets go in Area and TargetIds
            TargetId = kind is Threa.Dal.Dto.PowerDeliveryKind.Area or Threa.Dal.Dto.PowerDeliveryKind.Chain or Threa.Dal.Dto.PowerDeliveryKind.Place
                || request.TargetId == null || request.TargetId == npc.Id
                    ? null
                    : request.TargetId,
            Cost = ActionCost.For(request.CostType, Math.Max(0, request.Boost)),
            Boost = Math.Max(0, request.Boost),
            GenericPayment = request.GenericPayment,
            // The pools as the agent named them (review finding 2): a school's name ("fire") becomes its pool
            // kind ("mana:fire"); a pool kind is left as it is, "fat" or null is FAT, null or empty is null
            GenericPool = request.GenericPayment == GenericPayment.Mana
                ? NormalizeManaPool(npc, request.GenericPool)
                : null,
            AnySchool = ResolveSchool(npc, request.AnySchool),
            X = Math.Max(0, request.X),
            XPool = NormalizeManaPool(npc, request.XPool),
            Pump = Math.Max(0, request.Pump),
            PumpPool = NormalizeManaPool(npc, request.PumpPool),
            DriveVitality = request.DriveVitality,
            MaxDrives = request.MaxDrives,
            SkipGestures = request.SkipGestures,
            SkipVocals = request.SkipVocals,
            SkipComponents = request.SkipComponents,
            FasterSteps = request.FasterSteps,
            Area = kind is Threa.Dal.Dto.PowerDeliveryKind.Area or Threa.Dal.Dto.PowerDeliveryKind.Place
                ? request.AreaAtCharacterId is { } at && at > 0 ? new CastArea(AtCharacterId: at)
                : request.AreaX is { } ax && request.AreaY is { } ay ? new CastArea(ax, ay)
                : null
                : null,
            TargetIds = kind == Threa.Dal.Dto.PowerDeliveryKind.Area ? request.TargetIds
                : kind == Threa.Dal.Dto.PowerDeliveryKind.Chain ? request.TargetIds : []
        };
    }

    // The cast's refusal, as the Magic tab's is (NotYet, suppression, the pools and sources, the options, the
    // action's cost), checked before the GM sees the proposal (a default: the agent gets it at once)
    private static void CheckCastRefusal(CharacterEdit npc, CastablePower power, CastRequest request)
    {
        var targetIsCaster = request.TargetId == null || request.TargetId == npc.Id;
        var refusal = PowerCasting.Refusal(npc, power, request, targetIsCaster,
            (sourceId, amount) => npc.SourceSpendRefusal(sourceId, npc.SourceName(sourceId) ?? sourceId, amount),
            sourceId => npc.SourceName(sourceId));
        if (refusal != null)
            throw new AgentActionException(refusal);
    }

    // "Grax casts Fireball at (12, 7): X 2 from fire mana" (design/NPC_AGENT_MCP.md, stage 7)
    private static string DescribeCast(CharacterEdit npc, CastablePower power, CastRequest request, TableCharacterList characters)
    {
        string targetText;
        if (request.Area is { } area)
            targetText = area.AtCharacterId is { } at
                ? $" at {NameOf(characters, at)}"
                : $" at {Map.MapQueries.SpotText(new Map.MapPoint(area.X, area.Y))}";
        else if (request.TargetIds.Count > 0)
            targetText = " at " + PowerCasting.JoinNames(request.TargetIds.Select(id => NameOf(characters, id)));
        else if (request.TargetId is { } target && target != npc.Id)
            targetText = $" at {NameOf(characters, target)}";
        else
            targetText = "";

        var head = $"{npc.Name} casts {power.Name}{targetText}";
        var parts = new List<string>();
        if (request.X > 0)
            parts.Add($"X {request.X} from {PoolText(npc, request.XPool)}");
        if (request.Pump > 0)
            parts.Add($"pumped {request.Pump} from {PoolText(npc, request.PumpPool)}");
        if (power.Power.GenericCost > 0 && request.GenericPayment == GenericPayment.Mana && request.GenericPool != null)
            parts.Add($"{power.Power.GenericCost} generic from {PoolText(npc, request.GenericPool)}");
        if (request.DriveVitality > 0)
            parts.Add($"Driven with {request.DriveVitality} VIT");
        if (PowerOptions.Describe(power.Power, request) is { } options)
            parts.Add(options);
        return parts.Count == 0 ? head : $"{head}: {string.Join("; ", parts)}";
    }

    private static string NameOf(TableCharacterList characters, int characterId) =>
        characters.FirstOrDefault(c => c.CharacterId == characterId)?.CharacterName ?? $"#{characterId}";

    // A pool kind in words for a summary ("fire mana"); null or unknown: FAT (X and the pump are paid in mana or FAT)
    private static string PoolText(CharacterEdit npc, string? pool) =>
        pool == null ? "FAT" : npc.Pool(pool)?.Name ?? PowerPools.Describe(pool);

    /// <summary>
    /// Proposes that an NPC counters someone else's waiting power with an instant (<c>counter_power</c>, design/
    /// POWERS.md "Built (stage 5e)", decision 33): an offer not yet answered or a power attack whose exchange
    /// hasn't resolved (get_npc lists the powers the NPC can counter now, through
    /// <see cref="PowerCounterService.CounterableAsync"/>). On approval <see cref="PowerCounterService.CounterAsync"/>
    /// casts the counter: paid and rolled whatever the roll, its total at least the countered cast's stopping it.
    /// The refusals are checked before the GM sees anything (a default).
    /// </summary>
    /// <exception cref="AgentActionException">The counter can't be proposed (the refusal says why).</exception>
    public async Task<AgentActionResult> CounterPowerAsync(Guid tableId, int npcId, CounterableKind kind, Guid counteredId,
        string skill, ActionCostType costType, int boost, GenericPayment genericPayment, string? genericPool,
        string? anySchool, bool skipGestures, bool skipVocals, bool skipComponents, CancellationToken cancellationToken = default)
    {
        await RequireActiveTableAsync(tableId);
        var (npc, _) = await FetchNpcAsync(tableId, npcId, forAction: true);
        var instant = FindPower(npc, skill);
        if (instant == null)
            throw new AgentActionException($"{npc.Name} has no power \"{skill}\" to counter with. get_npc lists " +
                "its powers (its instants can be cast as a reaction).");

        // A reaction takes no X, pump, Drive or faster steps (nothing for them to buy)
        var request = new CastRequest
        {
            SkillId = instant.Skill.Id,
            Cost = ActionCost.For(costType, Math.Max(0, boost)),
            Boost = Math.Max(0, boost),
            GenericPayment = genericPayment,
            GenericPool = genericPayment == GenericPayment.Mana ? NormalizeManaPool(npc, genericPool) : null,
            AnySchool = ResolveSchool(npc, anySchool),
            SkipGestures = skipGestures,
            SkipVocals = skipVocals,
            SkipComponents = skipComponents
        };

        var counterables = await _counters.CounterableAsync(npc.Id);
        var countered = counterables.FirstOrDefault(c => c.Kind == kind && c.Id == counteredId);
        if (countered == null)
            throw new AgentActionException("That power can't be countered now: it has landed, been answered or " +
                "ended (a subtle cast goes unnoticed). get_npc lists the powers the NPC can counter now.");
        CheckReactionRefusal(npc, instant, request);

        var proposal = Submit(new NpcProposal
        {
            TableId = tableId,
            NpcId = npc.Id,
            NpcName = npc.Name,
            Kind = ProposalKind.Counter,
            InteractionId = counteredId,
            TargetId = countered.CasterId,
            Summary = $"{npc.Name} counters {countered.CasterName}'s {countered.PowerName} on {countered.TargetName} " +
                      $"with {instant.Name}"
        });

        var decision = await _queue.WaitForDecisionAsync(proposal, DecisionTimeout, cancellationToken);
        if (decision != ProposalStatus.Approved)
            return NotApproved(decision, proposal, cancellationToken);

        CounterOutcome outcome;
        try
        {
            await RequireActiveTableAsync(tableId);
            await FetchNpcAsync(tableId, npcId, forAction: true);
            outcome = await _counters.CounterAsync(npc.Id, kind, counteredId, request);
        }
        // Task C finding 2: the shared filter (a counter's refusals are InvalidOperationException too)
        catch (Exception ex) when (IsApprovalFailure(ex))
        {
            return AgentActionResult.From(AgentActionOutcome.Failed,
                $"Approved, but the counter can't be cast now: {ex.Message}", proposal.Id);
        }
        return outcome.Cast
            ? AgentActionResult.From(AgentActionOutcome.Done, outcome.Message, proposal.Id)
            : AgentActionResult.From(AgentActionOutcome.Failed,
                $"Approved, but the counter can't be cast now: {outcome.Message}", proposal.Id);
    }

    private static void CheckReactionRefusal(CharacterEdit npc, CastablePower power, CastRequest request)
    {
        var refusal = PowerCasting.ReactionRefusal(npc, power, request,
            (sourceId, amount) => npc.SourceSpendRefusal(sourceId, npc.SourceName(sourceId) ?? sourceId, amount),
            sourceId => npc.SourceName(sourceId));
        if (refusal != null)
            throw new AgentActionException(refusal);
    }

    /// <summary>
    /// Proposes that an NPC gathers mana for a school (<c>recover_pool</c>, design/POWERS.md "Built (stage 2b)"),
    /// as the Magic tab's Gather: the school's mana skill is rolled once against its TV plus the place's lean, and
    /// the mana comes in over minutes of concentration, 1 FAT each. Refused in combat, as a player's is (the
    /// refusal comes back at once, a default). On approval <see cref="ManaGatheringService.StartAsync"/> starts it.
    /// </summary>
    /// <param name="pool">A pool kind ("mana:fire", from get_npc's PowerPools) or a school's name or id ("fire", "Fire Mana", case-insensitive).</param>
    /// <exception cref="AgentActionException">It can't be proposed (the refusal says why).</exception>
    public async Task<AgentActionResult> RecoverPoolAsync(Guid tableId, int npcId, string pool,
        CancellationToken cancellationToken = default)
    {
        await RequireActiveTableAsync(tableId);
        var (npc, _) = await FetchNpcAsync(tableId, npcId, forAction: true);
        var kind = NormalizePoolKind(npc, pool);
        // Gathering is for one school's mana pool (review finding 2): FAT and anything that isn't a school can't be gathered for
        if (kind is null || PowerPools.SchoolOf(kind) is not { } || PowerPools.IsAnyMana(kind))
            throw new AgentActionException($"Mana is gathered for one school's pool; \"{pool}\" isn't one (get_npc's PowerPools lists the NPC's).");
        var inCombat = (await _tablePortal.FetchAsync(tableId)).IsInCombat;
        if (ManaGathering.Refusal(npc, kind, inCombat) is { } refusal)
            throw new AgentActionException(refusal);

        var poolName = npc.Pool(kind)?.Name ?? PowerPools.Describe(kind);
        var proposal = Submit(new NpcProposal
        {
            TableId = tableId,
            NpcId = npc.Id,
            NpcName = npc.Name,
            Kind = ProposalKind.Gather,
            Summary = $"{npc.Name} gathers {poolName}"
        });

        var decision = await _queue.WaitForDecisionAsync(proposal, DecisionTimeout, cancellationToken);
        if (decision != ProposalStatus.Approved)
            return NotApproved(decision, proposal, cancellationToken);

        ManaGatheringStart start;
        try
        {
            await RequireActiveTableAsync(tableId);
            await FetchNpcAsync(tableId, npcId, forAction: true);
            start = await _gathering.StartAsync(npc.Id, kind);
        }
        // Task C finding 2: the shared filter (the gathering's own refusals are InvalidOperationException)
        catch (Exception ex) when (IsApprovalFailure(ex))
        {
            return AgentActionResult.From(AgentActionOutcome.Failed,
                $"Approved, but it can't be started now: {ex.Message}", proposal.Id);
        }
        return AgentActionResult.From(AgentActionOutcome.Done,
            start.ConcentrationNote != null ? $"{start.Message} {start.ConcentrationNote}" : start.Message, proposal.Id);
    }

    // A pool as the agent named it (review findings 2 and 10). A pool kind is left as it is: a school's mana
    // ("mana:fire", "mana:any"), a source's ("source:<id>") or an item's own ("item:<id>") pool - mangling them
    // into a mana kind would make a step pour from a pool that doesn't exist. FAT is whatever kind the cast
    // request uses for it (null, or "fat" as the Play page's pool selects name it) - the cast's own null pool.
    // Only a bare school name or id becomes a mana pool kind ("mana:<schoolId>"), resolved against the NPC's
    // pools (its school ids or pool names, case-insensitive, as ResolveSchool does) so "Fire" and "Fire Mana"
    // both become their school's kind ("mana:fire"); a name that's not one of the NPC's pools is left as the
    // agent said it: the cast's check says why. Null or empty: null (the cast pays from FAT, or the check says
    // which pool it needs).
    private static string? NormalizePoolKind(CharacterEdit npc, string? pool)
    {
        if (string.IsNullOrWhiteSpace(pool))
            return null;
        var trimmed = pool.Trim();
        if (trimmed.StartsWith(PowerPools.ManaPrefix, StringComparison.Ordinal)
            || trimmed.StartsWith(PowerPools.SourcePrefix, StringComparison.Ordinal)
            || trimmed.StartsWith(PowerPools.ItemPrefix, StringComparison.Ordinal))
            return trimmed;
        if (trimmed.Equals("fat", StringComparison.OrdinalIgnoreCase))
            return null;
        return ResolveSchoolId(npc, trimmed) is { } school ? PowerPools.Mana(school) : trimmed;
    }

    // A cast's or a step's mana pool: null or FAT as it is, a school's name ("fire") its pool kind ("mana:fire")
    private static string? NormalizeManaPool(CharacterEdit npc, string? pool) => NormalizePoolKind(npc, pool);

    // The one school the any-one-school mana is paid from, by school id or the mana skill's name ("fire", "Fire Mana")
    private static string? ResolveSchool(CharacterEdit npc, string? school)
    {
        if (string.IsNullOrWhiteSpace(school))
            return null;
        return ResolveSchoolId(npc, school) ?? school.Trim(); // not one of its schools: the cast's check says why
    }

    // The school the name names among the NPC's pools: its school id or its pool's name (its mana skill's),
    // case-insensitive, or null when it names none of them (review finding 10: "Fire" is the pool's name, not
    // its school's id, and both resolve)
    private static string? ResolveSchoolId(CharacterEdit npc, string name)
    {
        var trimmed = name.Trim();
        var pools = npc.Pools.Where(p => p.SchoolId != null).ToList();
        return pools.FirstOrDefault(p => p.SchoolId!.Equals(trimmed, StringComparison.OrdinalIgnoreCase))?.SchoolId
            ?? pools.FirstOrDefault(p => p.Name.Equals(trimmed, StringComparison.OrdinalIgnoreCase))?.SchoolId;
    }

    /// <summary>
    /// Proposes that an NPC joins a running extended action (<c>join_extended_action</c>, design/POWERS.md "Built
    /// (stage 8a)"): joining ends its other concentration and puts on it the action's sustained concentration.
    /// On approval <see cref="ExtendedActionService.JoinAsync"/> makes it (the service's checks are the NPC's,
    /// the agent acting for the GM). Both extended-action proposals go through the GM's approval (a default).
    /// </summary>
    /// <exception cref="AgentActionException">It can't be proposed (the refusal says why).</exception>
    public async Task<AgentActionResult> JoinExtendedActionAsync(Guid tableId, int npcId, int actionId,
        CancellationToken cancellationToken = default)
    {
        await RequireActiveTableAsync(tableId);
        var (npc, _) = await FetchNpcAsync(tableId, npcId, forAction: true);
        var action = await FindActionAsync(tableId, actionId);
        if (ExtendedActions.NotRunningRefusal(action) is { } notRunning)
            throw new AgentActionException(notRunning);
        if (action.Participants.Any(p => p.CharacterId == npcId))
            throw new AgentActionException($"{npc.Name} is already working on {action.Name}.");

        var proposal = Submit(new NpcProposal
        {
            TableId = tableId,
            NpcId = npc.Id,
            NpcName = npc.Name,
            Kind = ProposalKind.ExtendedStep,
            Summary = $"{npc.Name} joins {action.Name} ({ExtendedActions.KindWord(action.Kind)})"
        });

        var decision = await _queue.WaitForDecisionAsync(proposal, DecisionTimeout, cancellationToken);
        if (decision != ProposalStatus.Approved)
            return NotApproved(decision, proposal, cancellationToken);

        try
        {
            await RequireActiveTableAsync(tableId);
            await _extendedActions.JoinAsync(actionId, npc.Id);
        }
        // Task C finding 2: the shared filter (a gone action or character comes back Failed, not out of the tool)
        catch (Exception ex) when (IsApprovalFailure(ex))
        {
            return AgentActionResult.From(AgentActionOutcome.Failed,
                $"Approved, but it can't be joined now: {ex.Message}", proposal.Id);
        }
        return AgentActionResult.From(AgentActionOutcome.Done, $"{npc.Name} joins {action.Name}.", proposal.Id);
    }

    /// <summary>
    /// Proposes that an NPC takes a step in a running extended action it participates in (<c>take_step</c>,
    /// design/POWERS.md "Built (stage 8a)"): the skill's AS + boost + the multiple-action penalty + 4dF+ against
    /// the step TV now, its SV adding to the running AV; a step is an action (1 AP + 1 FAT, or 2 AP, plus its
    /// boost) that doesn't end the NPC's concentration on the action. A ritual's step can pour in power (mana,
    /// FAT or an outside source). On approval <see cref="ExtendedActionService.TakeStepAsync"/> rolls it.
    /// </summary>
    /// <exception cref="AgentActionException">It can't be proposed (the refusal says why).</exception>
    public async Task<AgentActionResult> TakeExtendedStepAsync(Guid tableId, int npcId, int actionId, string skill,
        ActionCostType costType, int boost, bool skipComponents, int power, string? powerPool, string? anySchool,
        CancellationToken cancellationToken = default)
    {
        await RequireActiveTableAsync(tableId);
        var (npc, _) = await FetchNpcAsync(tableId, npcId, forAction: true);
        var action = await FindActionAsync(tableId, actionId);
        if (ExtendedActions.NotRunningRefusal(action) is { } notRunning)
            throw new AgentActionException(notRunning);
        if (!action.Participants.Any(p => p.CharacterId == npcId))
            throw new AgentActionException($"{npc.Name} isn't working on {action.Name}: join it first " +
                "(join_extended_action).");
        if (boost < 0)
            throw new AgentActionException("A boost can't be negative.");
        if (power < 0)
            throw new AgentActionException("The power poured into a step can't be negative.");
        if (string.IsNullOrWhiteSpace(skill))
            throw new AgentActionException("Pick a skill for the step.");
        // Task C finding 5: the step's skill is resolved first - by id or name, as the tool's description says -
        // and the action's skill list holds names, so an id is compared by the skill's name; the request and the
        // summary carry the resolved name, as the service's own checks read it
        var stepSkill = SkillCheckContext.Find(npc, skill.Trim());
        if (stepSkill == null)
            throw new AgentActionException($"{npc.Name} can't check {skill.Trim()}.");
        if (action.Skills.Count > 0
            && !action.Skills.Any(s => s.Equals(stepSkill.Name, StringComparison.OrdinalIgnoreCase)))
            throw new AgentActionException($"{skill.Trim()} isn't one of {action.Name}'s skills " +
                $"({string.Join(", ", action.Skills)}).");
        // The pool as the agent named it (review finding 2): a school's name or id becomes its pool kind
        // ("mana:fire"); "source:<id>" and "fat" (or null, FAT) are left as they are
        var pouredPool = NormalizePoolKind(npc, powerPool);
        if (power > 0)
        {
            if (action.Kind != Threa.Dal.Dto.ExtendedActionKind.Ritual)
                throw new AgentActionException("Only a ritual can gather power in its steps.");
            if (PowerPools.SourceOf(pouredPool ?? string.Empty) == null && PowerPaying.PoolRefusal(pouredPool) != null)
                throw new AgentActionException("Power is paid in mana, an outside source (\"source:<id>\") or FAT.");
        }

        var request = new ExtendedActionStepRequest
        {
            Skill = stepSkill.Name,
            CostType = costType,
            Boost = boost,
            SkipComponents = skipComponents,
            Power = power,
            PowerPool = pouredPool,
            AnySchool = ResolveSchool(npc, anySchool)
        };
        // (PowerPool only matters with power; keep it empty without, as a step without one pays in mana or FAT)
        if (power <= 0)
            request = request with { PowerPool = null };

        var pour = power > 0 ? $", pouring {power} into it" : "";
        var proposal = Submit(new NpcProposal
        {
            TableId = tableId,
            NpcId = npc.Id,
            NpcName = npc.Name,
            Kind = ProposalKind.ExtendedStep,
            Summary = $"{npc.Name} takes a step in {action.Name} with {stepSkill.Name}{pour}" +
                      (skipComponents && ExtendedActions.HasComponents(action) ? " (skipping the components, +1 TV)" : "")
        });

        var decision = await _queue.WaitForDecisionAsync(proposal, DecisionTimeout, cancellationToken);
        if (decision != ProposalStatus.Approved)
            return NotApproved(decision, proposal, cancellationToken);

        ExtendedActionStepResult step;
        try
        {
            await RequireActiveTableAsync(tableId);
            await FetchNpcAsync(tableId, npcId, forAction: true);
            step = await _extendedActions.TakeStepAsync(actionId, npc.Id, request);
        }
        // Task C finding 2: the shared filter (a gone action or character comes back Failed, not out of the tool)
        catch (Exception ex) when (IsApprovalFailure(ex))
        {
            return AgentActionResult.From(AgentActionOutcome.Failed,
                $"Approved, but the step can't be taken now: {ex.Message}", proposal.Id);
        }
        return AgentActionResult.From(AgentActionOutcome.Done,
            $"{step.Message} (SV {ExtendedActions.Signed(step.SuccessValue)}; running AV {step.RunningAV}).", proposal.Id);
    }

    /// <summary>
    /// Proposes that an NPC leaves a running extended action it takes part in (<c>leave_extended_action</c>,
    /// design/POWERS.md "Built (stage 8a)"): its concentration on the action comes off with no penalty and it
    /// stops contributing. On a ruin-on-break action the leaving ruins it (decision 28), and the proposal's
    /// summary warns of that as the leaving screen does. On approval
    /// <see cref="ExtendedActionService.LeaveAsync"/> makes it.
    /// </summary>
    /// <exception cref="AgentActionException">It can't be proposed (the refusal says why).</exception>
    public async Task<AgentActionResult> LeaveExtendedActionAsync(Guid tableId, int npcId, int actionId,
        CancellationToken cancellationToken = default)
    {
        await RequireActiveTableAsync(tableId);
        var (npc, _) = await FetchNpcAsync(tableId, npcId, forAction: true);
        var action = await FindActionAsync(tableId, actionId);
        // The service's own refusals, where they can be read before the GM sees the proposal
        if (ExtendedActions.NotRunningRefusal(action) is { } notRunning)
            throw new AgentActionException(notRunning);
        if (!action.Participants.Any(p => p.CharacterId == npcId))
            throw new AgentActionException($"{npc.Name} isn't working on {action.Name}.");

        // Leaving before it ends ruins a ruin-on-break action: the GM approves knowing that
        var ruins = ExtendedActions.LeavingRuins(action);
        var proposal = Submit(new NpcProposal
        {
            TableId = tableId,
            NpcId = npc.Id,
            NpcName = npc.Name,
            // Its own kind (review finding 9): the queue holds one pending proposal per NPC per kind, and
            // a step waiting for the GM must not block a leave
            Kind = ProposalKind.LeaveExtended,
            Summary = ruins
                ? $"{npc.Name} leaves {action.Name}, and leaving ruins it ({action.Name} is ruined by a break)"
                : $"{npc.Name} leaves {action.Name} ({ExtendedActions.KindWord(action.Kind)})"
        });

        var decision = await _queue.WaitForDecisionAsync(proposal, DecisionTimeout, cancellationToken);
        if (decision != ProposalStatus.Approved)
            return NotApproved(decision, proposal, cancellationToken);

        try
        {
            await RequireActiveTableAsync(tableId);
            await _extendedActions.LeaveAsync(actionId, npc.Id);
        }
        // Task C finding 2: the shared filter (a gone action or character comes back Failed, not out of the tool)
        catch (Exception ex) when (IsApprovalFailure(ex))
        {
            return AgentActionResult.From(AgentActionOutcome.Failed,
                $"Approved, but it can't leave now: {ex.Message}", proposal.Id);
        }
        return AgentActionResult.From(AgentActionOutcome.Done,
            ruins ? $"{npc.Name} leaves {action.Name}, and leaving ruins it." : $"{npc.Name} leaves {action.Name}.",
            proposal.Id);
    }

    /// <summary>
    /// Proposes that an NPC completes a running extended action it leads (<c>complete_extended_action</c>,
    /// design/POWERS.md "Built (stage 8b, rule 5)"): only the action's leader may (the GM can too, by hand),
    /// and a ritual begun from a power delivers its outcome as the cast's. On approval
    /// <see cref="ExtendedActionService.CompleteAsLeaderAsync"/> makes it.
    /// </summary>
    /// <exception cref="AgentActionException">It can't be proposed (the refusal says why).</exception>
    public async Task<AgentActionResult> CompleteExtendedActionAsync(Guid tableId, int npcId, int actionId,
        CancellationToken cancellationToken = default)
    {
        await RequireActiveTableAsync(tableId);
        var (npc, _) = await FetchNpcAsync(tableId, npcId, forAction: true);
        var action = await FindActionAsync(tableId, actionId);
        if (ExtendedActions.NotRunningRefusal(action) is { } notRunning)
            throw new AgentActionException(notRunning);
        if (action.LeaderId != npcId)
            throw new AgentActionException(action.LeaderId is { } leader
                ? $"Only {await NameOfAsync(leader)} can complete {action.Name}: {npc.Name} isn't its leader."
                : $"{action.Name} has no leader: only the GM can complete it.");
        // A leader who left the action, or whose concentration dropped them from it, can't complete it
        // (CompleteCoreAsync refuses the same): say so before the GM sees the proposal
        if (!action.Participants.Any(p => p.CharacterId == npcId))
            throw new AgentActionException($"{npc.Name} is no longer taking part in {action.Name}.");

        var proposal = Submit(new NpcProposal
        {
            TableId = tableId,
            NpcId = npc.Id,
            NpcName = npc.Name,
            // Its own kind (review finding 9): a step or a leave waiting for the GM must not block it
            Kind = ProposalKind.CompleteExtended,
            Summary = $"{npc.Name} completes {action.Name} as its leader ({ExtendedActions.KindWord(action.Kind)})"
        });

        var decision = await _queue.WaitForDecisionAsync(proposal, DecisionTimeout, cancellationToken);
        if (decision != ProposalStatus.Approved)
            return NotApproved(decision, proposal, cancellationToken);

        try
        {
            await RequireActiveTableAsync(tableId);
            await _extendedActions.CompleteAsLeaderAsync(actionId, npc.Id);
        }
        catch (Exception ex) when (IsApprovalFailure(ex))
        {
            return AgentActionResult.From(AgentActionOutcome.Failed,
                $"Approved, but it can't be completed now: {ex.Message}", proposal.Id);
        }
        return AgentActionResult.From(AgentActionOutcome.Done, $"{npc.Name} completes {action.Name}.", proposal.Id);
    }

    // A character's name for a line that names someone else (an action's leader): its row, else its id
    // (a gone character's name isn't worth failing the refusal over)
    private async Task<string> NameOfAsync(int characterId)
    {
        try
        {
            return (await _characterPortal.FetchAsync(characterId)).Name;
        }
        catch (Exception)
        {
            return $"character {characterId}";
        }
    }

    // The table's action by id (NotFoundException: there's no such one at this table)
    private async Task<Threa.Dal.Dto.ExtendedAction> FindActionAsync(Guid tableId, int actionId)
    {
        try
        {
            var action = await _extendedActionDal.GetAsync(actionId);
            return action.TableId == tableId ? action
                : throw new AgentActionException($"There's no extended action {actionId} at this table.");
        }
        catch (Threa.Dal.NotFoundException)
        {
            throw new AgentActionException($"There's no extended action {actionId} at this table.");
        }
    }

    #endregion

    #region Round timeline declarations

    /// <summary>
    /// Proposes an NPC's phase 0 declaration: buy back <paramref name="phases"/> phases (0 = don't).
    /// On approval it's declared (hidden until the GM closes the call, like everyone's).
    /// </summary>
    public async Task<AgentActionResult> BuyBackAsync(Guid tableId, int npcId, int phases, ActionCostType costType,
        CancellationToken cancellationToken = default)
    {
        var (npc, _) = await FetchNpcAsync(tableId, npcId, forAction: true);
        var check = await _roundPhases.CheckBuyBackAsync(tableId, npcId, phases, costType);
        if (!check.Succeeded)
            throw new AgentActionException(check.Error!);

        var (ap, fat) = RoundPhaseCosts.Cost(phases, costType);
        return await DeclareAsync(tableId, npc, ProposalKind.BuyBack,
            phases == 0
                ? $"{npc.Name} doesn't buy back"
                : $"{npc.Name} buys back {phases} phase{(phases == 1 ? "" : "s")}, acting at {RoundPhaseState.FormatPhase(-phases)} ({Describe(new ActionCost(ap, fat))})",
            () => _roundPhases.DeclareBuyBackAsync(tableId, npcId, phases, costType),
            phases == 0 ? $"{npc.Name} declared no buy-back." : $"{npc.Name} declared a buy-back of {phases}; it's revealed when the GM closes phase 0.",
            cancellationToken);
    }

    /// <summary>
    /// Proposes an NPC's declaration in a buy-forward call: act in the called phase with its held
    /// regular action (free, once a round) or an extra action (1 AP + 1 FAT, or 2 AP).
    /// </summary>
    public async Task<AgentActionResult> BuyForwardAsync(Guid tableId, int npcId, PhaseSlotKind kind, ActionCostType costType,
        CancellationToken cancellationToken = default)
    {
        var (npc, _) = await FetchNpcAsync(tableId, npcId, forAction: true);
        var check = await _roundPhases.CheckBuyForwardAsync(tableId, npcId, kind, costType);
        if (!check.Succeeded)
            throw new AgentActionException(check.Error!);

        var phase = RoundPhaseState.FormatPhase(check.State.CallPhase ?? 1);
        var (ap, fat) = RoundPhaseCosts.Cost(kind == PhaseSlotKind.Extra ? 1 : 0, costType);
        return await DeclareAsync(tableId, npc, ProposalKind.BuyForward,
            kind == PhaseSlotKind.Held
                ? $"{npc.Name} acts in {phase} with its held regular action (free)"
                : $"{npc.Name} takes an extra action in {phase} ({Describe(new ActionCost(ap, fat))})",
            () => _roundPhases.DeclareBuyForwardAsync(tableId, npcId, kind, costType),
            $"{npc.Name} declared for {phase}; it's revealed when the GM closes the call.",
            cancellationToken);
    }

    private async Task<AgentActionResult> DeclareAsync(Guid tableId, CharacterEdit npc, ProposalKind kind, string summary,
        Func<Task<RoundPhaseResult>> declare, string doneMessage, CancellationToken cancellationToken)
    {
        var proposal = Submit(new NpcProposal
        {
            TableId = tableId,
            NpcId = npc.Id,
            NpcName = npc.Name,
            Kind = kind,
            Summary = summary
        });

        var decision = await _queue.WaitForDecisionAsync(proposal, DecisionTimeout, cancellationToken);
        if (decision != ProposalStatus.Approved)
            return NotApproved(decision, proposal, cancellationToken);

        var result = await declare();
        return result.Succeeded
            ? AgentActionResult.From(AgentActionOutcome.Done, doneMessage, proposal.Id)
            : AgentActionResult.From(AgentActionOutcome.Failed, $"Approved, but it can't be declared now: {result.Error}", proposal.Id);
    }

    #endregion

    #region Battle map

    /// <summary>
    /// What the NPC sees around it on the table's battle map (design/BATTLE_MAP.md "Built (stage 10)"):
    /// the tokens it sees now with distance, range value, bearing, cover and reach; where it last saw
    /// the ones it lost sight of (not where they are); the doors it sees; its movement this round, with
    /// whether it can take the next sprint. Without a map, or a token for it, says so.
    /// </summary>
    /// <exception cref="AgentAccessException">The NPC isn't one of the table's NPCs.</exception>
    public async Task<Map.NpcSurroundings> GetSurroundingsAsync(Guid tableId, int npcId)
    {
        await RequireActiveTableAsync(tableId);
        var (npc, _) = await FetchNpcAsync(tableId, npcId);
        var surroundings = await _npcMap.GetSurroundingsAsync(tableId, npcId, npc.Name, await LongestReachAsync(npcId));
        if (surroundings.Movement is { NextSprint: { } next } movement && Enum.TryParse<SprintKind>(next, out var kind))
            surroundings = surroundings with
            {
                Movement = movement with
                {
                    SprintRefusal = CombatService.SprintRefusal(npc, kind,
                        ActionCost.For(ActionCost.DefaultType(npc.ActionPoints.Available, npc.Fatigue.Value)))
                }
            };
        return surroundings;
    }

    /// <summary>
    /// Moves the NPC on the battle map at once (Rocky 2026-12-07: "an agent should be able to move an npc
    /// it controls"; not a proposal), to a point or toward a character it sees (into melee reach) or last
    /// saw (to where it saw it): the way is planned (<see cref="Map.NpcMapQueries.PlanMoveAsync"/>) and the
    /// token moves through <see cref="Map.TokenMover"/> as the table's agent, checked against walls and
    /// closed doors and, in combat, metered like a player's move; a sprint the move needs is paid by the
    /// NPC (<see cref="CombatService.Sprint"/>, in the move's unit of work); region triggers fire along
    /// every leg as for a player's move (a stop trigger ends it at the region's edge). The GM sees it on
    /// the map and gets a GM-only notice (<see cref="Map.TriggerPromptQueue"/>, never the table's log).
    /// </summary>
    /// <param name="costType">How a sprint is paid; null: 1 AP + 1 FAT when the NPC can, else 2 AP.</param>
    /// <exception cref="AgentActionException">The move can't be made (no map, locked, no way, no movement left...).</exception>
    /// <exception cref="AgentAccessException">The NPC isn't one of the table's NPCs.</exception>
    public async Task<AgentActionResult> MoveAsync(Guid tableId, int npcId, Map.NpcMoveRequest request, ActionCostType? costType,
        CancellationToken cancellationToken = default)
    {
        await RequireActiveTableAsync(tableId);
        // One move per NPC at a time (agents call tools in parallel): a second waits for the first and plans
        // from where it left the token, so it never runs stale waypoints from the old position
        var key = (tableId, npcId);
        var gate = EnterMoveGate(key);
        try
        {
            await gate.Semaphore.WaitAsync(cancellationToken);
            try
            {
                return await MoveLockedAsync(tableId, npcId, request, costType, cancellationToken);
            }
            finally
            {
                gate.Semaphore.Release();
            }
        }
        finally
        {
            LeaveMoveGate(key, gate);
        }
    }

    /// <summary>A move gate and how many calls hold or wait for it.</summary>
    private sealed class MoveGate
    {
        public SemaphoreSlim Semaphore { get; } = new(1, 1);
        public int Users;
    }

    /// <summary>Per table and NPC, the gate <see cref="MoveAsync"/> holds while it plans and moves (process-wide: the
    /// service is scoped, the token isn't). A gate is there only while a move holds or waits for it.</summary>
    private static readonly Dictionary<(Guid TableId, int NpcId), MoveGate> MoveGates = [];

    private static MoveGate EnterMoveGate((Guid, int) key)
    {
        lock (MoveGates)
        {
            if (!MoveGates.TryGetValue(key, out var gate))
                MoveGates[key] = gate = new MoveGate();
            gate.Users++;
            return gate;
        }
    }

    private static void LeaveMoveGate((Guid, int) key, MoveGate gate)
    {
        lock (MoveGates)
        {
            if (--gate.Users == 0)
            {
                MoveGates.Remove(key);
                gate.Semaphore.Dispose();
            }
        }
    }

    /// <summary>Whether a move of the NPC holds or waits for its gate now (once none does, the gate is gone).</summary>
    public static bool HasMoveGate(Guid tableId, int npcId)
    {
        lock (MoveGates)
            return MoveGates.ContainsKey((tableId, npcId));
    }

    private async Task<AgentActionResult> MoveLockedAsync(Guid tableId, int npcId, Map.NpcMoveRequest request, ActionCostType? costType,
        CancellationToken cancellationToken)
    {
        var (npc, plan, cost) = await PlanMoveAsync(tableId, npcId, request, costType);
        cancellationToken.ThrowIfCancellationRequested();
        Map.TokenMover moved;
        try
        {
            var waypoints = plan.Path.Skip(1).ToArray();
            moved = plan.Sprint is { } sprint
                ? await _tokenMover.ExecuteAsync(tableId, plan.TokenId, waypoints, sprint, cost)
                : await _tokenMover.ExecuteAsync(tableId, plan.TokenId, waypoints);
        }
        catch (Exception ex) when (ex is DataPortalException or Csla.Security.SecurityException)
        {
            throw new AgentActionException(MoveFailure(npc.Name, ex));
        }
        if (!moved.Moved)
            throw new AgentActionException(moved.Refusal!);

        // Where the move left it, and where it is now: an automatic trigger the move fired may have moved it on
        static string Point(double x, double y) => $"({Map.MapMovement.M(x)}, {Map.MapMovement.M(y)})";
        var stoppedAt = Point(moved.X, moved.Y);
        var now = await _sceneDal.GetTokenAsync(plan.TokenId);
        var at = now != null ? Point(now.X, now.Y) : stoppedAt;
        var movedOn = at != stoppedAt ? $"; now at {at}" : "";
        var done = $"{npc.Name} moved {plan.Destination}";
        // For the GM's notice: how far and which way, what it paid, where it stopped
        var gm = new List<string>();
        var way = Heading(plan.Path[0], new Map.MapPoint(moved.X, moved.Y));
        if (moved.Blocked && moved.WalkedMeters < 0.05)
        {
            // Stopped before it took a step (a stop trigger's edge right where it stood; less than reads as 0.1 m):
            // it didn't move
            done = $"{npc.Name} didn't move {plan.Destination}: {moved.BlockedReason!.TrimEnd('.')}{movedOn}";
            gm.Add($"tried to move {plan.Destination}, but was stopped where it stood at {stoppedAt}{movedOn}");
        }
        else if (moved.Blocked)
        {
            // A stop trigger's edge (or a wall): told as a player's move is told, never the region
            var walked = Map.MapMovement.M(moved.WalkedMeters);
            done += $", but stopped at {stoppedAt} after {walked} m: {moved.BlockedReason!.TrimEnd('.')}{movedOn}";
            gm.Add($"{walked} m {way}{plan.Destination}, stopped at {stoppedAt}{movedOn}");
        }
        else
        {
            done += $" ({Map.MapMovement.M(plan.Meters)} m{(plan.EndsInReach ? ", now within reach" : "")}), now at {at}";
            if (plan.StopsShort && !plan.EndsInReach)
                done += $"; {Map.MapMovement.M(plan.WantedMeters - plan.Meters)} m short of the whole way" +
                        (plan.SprintNote is { } why ? $" ({why})" : "");
            gm.Add($"{Map.MapMovement.M(plan.Meters)} m {way}{plan.Destination}" +
                   (plan.EndsInReach ? ", now within reach" : plan.StopsShort ? ", stopped short" : "") + movedOn);
        }
        // What the move paid (TokenMover charges a sprint only when the move needs it)
        if (moved.SprintTaken != Threa.Dal.Dto.TokenRoundSprint.None)
        {
            var full = moved.SprintTaken == Threa.Dal.Dto.TokenRoundSprint.FullRound;
            done += full ? "; it took a full-round sprint" : "; it sprinted";
            gm.Add($"{(full ? "full-round sprint" : "sprinted")} ({Describe(ActionCost.For(cost))})");
        }
        if (plan.InCombat && moved.LimitMeters > 0)
            done += $". Moved {Map.MapMovement.M(moved.MovedThisRound)} of {moved.LimitMeters} m this round";
        // Stage 13: the facing asked for, once it has moved (free; a move alone doesn't turn it)
        if (request.Facing is { } facing)
        {
            try
            {
                var turned = await _tokenTurner.ExecuteAsync(tableId, plan.TokenId, facing);
                done += $". It faces {FacingText(turned.Rotation)}";
                gm.Add($"faces {FacingText(turned.Rotation)}");
            }
            // The move is made: a turn that fails (refused, not allowed) only says so
            catch (Exception ex) when (ex is DataPortalException or Csla.Security.SecurityException)
            {
                done += $". It couldn't turn: {TurnFailure(ex)}";
            }
        }
        TellGmOfMove(tableId, plan.SceneId, npcId, npc.Name, string.Join(", ", gm));
        return AgentActionResult.From(AgentActionOutcome.Done, done + ".", null);
    }

    /// <summary>
    /// The GM's line for an agent's move (GM only: a notice on the GM table's map panel, as a blind miss's;
    /// never the table's log, so a hidden NPC's move gives nothing away). An NPC's moves on a scene are one
    /// notice, each move added to it ("Goblin (agent) moved (2 times): 3 m east toward Alia; ..."), until the
    /// GM dismisses it. A failure only logs: the move has been made.
    /// </summary>
    private void TellGmOfMove(Guid tableId, int sceneId, int npcId, string npcName, string what)
    {
        try
        {
            _prompts.Submit(new Map.TriggerPrompt
            {
                TableId = tableId,
                SceneId = sceneId,
                RegionId = Guid.Empty,
                // Not a trigger: the key that merges the NPC's move notices on the scene
                TriggerId = MoveNoticeKey(npcId),
                TokenName = npcName,
                RegionName = string.Empty,
                When = Threa.Dal.Dto.MapTriggerWhen.Manual,
                Summary = $"{npcName} (agent) moved",
                Actions = [what],
                IsNotice = true
            });
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Telling the GM of NPC {NpcId}'s move at table {TableId} failed", npcId, tableId);
        }
    }

    /// <summary>The key an NPC's move notices merge under ("agentmov" and the NPC's id): never a trigger's id.</summary>
    internal static Guid MoveNoticeKey(int npcId) => new(npcId, 0, 0, "agentmov"u8.ToArray());

    /// <summary>"east " for the way from <paramref name="from"/> to <paramref name="to"/> (squares), for the GM's
    /// notice; empty when it ended where it started (no way to name).</summary>
    public static string Heading(Map.MapPoint from, Map.MapPoint to) =>
        from.DistanceTo(to) < 0.01 ? "" : CompassWord(Map.NpcMapQueries.Bearing(from, to)) + " ";

    /// <summary>"east" for a bearing.</summary>
    private static string CompassWord(int bearing) => Map.NpcMapQueries.Compass(bearing) switch
    {
        "N" => "north",
        "NE" => "northeast",
        "E" => "east",
        "SE" => "southeast",
        "S" => "south",
        "SW" => "southwest",
        "W" => "west",
        _ => "northwest"
    };

    /// <summary>Why <see cref="Map.TokenMover"/> didn't move the token, for the agent.</summary>
    private static string MoveFailure(string npcName, Exception ex) => ex switch
    {
        DataPortalException { BusinessException: Csla.Security.SecurityException } or Csla.Security.SecurityException =>
            $"{npcName} isn't allowed to move that token.",
        DataPortalException dp => dp.BusinessExceptionMessage ?? dp.Message,
        _ => ex.Message
    };

    /// <summary>
    /// Turns the NPC's token on the battle map (design/BATTLE_MAP.md "Facing (stage 13)"): to
    /// <paramref name="facing"/> degrees clockwise from north, or toward character
    /// <paramref name="towardId"/> (one it sees, or where it last saw one it lost sight of). Turning is
    /// free (no action, never metered) and does nothing in the rules (it aims the lights the NPC
    /// carries and its far sight), so it isn't a proposal: it's done at once through <see cref="Map.TokenTurner"/> as the
    /// table's agent (refused while the GM has locked tokens). The GM sees it on the map.
    /// </summary>
    /// <exception cref="AgentActionException">The NPC can't turn (no map or token, locked, can't act, an unseen target).</exception>
    /// <exception cref="AgentAccessException">The NPC isn't one of the table's NPCs.</exception>
    public async Task<AgentActionResult> TurnAsync(Guid tableId, int npcId, double? facing, int? towardId)
    {
        await RequireActiveTableAsync(tableId);
        var (npc, characters) = await FetchNpcAsync(tableId, npcId, forAction: true);
        if (towardId is { } targetId && characters.All(c => c.CharacterId != targetId))
            throw new AgentActionException($"Character {targetId} isn't at this table.");
        var plan = await _npcMap.PlanTurnAsync(tableId, npcId, npc.Name, facing, towardId);
        if (plan.Refusal is { } refusal)
            throw new AgentActionException(refusal);
        Map.TokenTurner turned;
        try
        {
            turned = await _tokenTurner.ExecuteAsync(tableId, plan.TokenId, plan.Facing);
        }
        catch (Exception ex) when (ex is DataPortalException or Csla.Security.SecurityException)
        {
            throw new AgentActionException($"{npc.Name} can't turn: {TurnFailure(ex)}.");
        }
        var toward = plan.Toward is { } t ? $" {t}" : "";
        var message = turned.Turned
            ? $"{npc.Name} turned{toward}: it faces {FacingText(turned.Rotation)}."
            : $"{npc.Name} already faces {FacingText(turned.Rotation)}{toward}.";
        return AgentActionResult.From(AgentActionOutcome.Done, message, null);
    }

    /// <summary>
    /// Sets how the NPC's token stands on the battle map (design/BATTLE_MAP.md "Prone and crouching (stage 21)"): Standing,
    /// Crouching or Prone, at once (not a proposal, as a move isn't), through <see cref="Map.TokenPostureSetter"/> as the
    /// table's agent. Dropping to a crouch or prone, and rising from a crouch, are free; standing up from prone in
    /// combat is an action the NPC pays with <paramref name="costType"/> (null: 1 AP + 1 FAT when it can, else 2 AP),
    /// ending its concentration and parry mode. Crouching or prone is +2 TV against ranged attacks on it; prone, it crawls
    /// (1 m a round, no sprint). The change is logged for the table in combat (an NPC players see).
    /// </summary>
    /// <exception cref="AgentActionException">It can't (no map or token, locked, can't act, can't pay to stand up).</exception>
    /// <exception cref="AgentAccessException">The NPC isn't one of the table's NPCs.</exception>
    public async Task<AgentActionResult> SetPostureAsync(Guid tableId, int npcId, Threa.Dal.Dto.TokenPosture posture, ActionCostType? costType)
    {
        await RequireActiveTableAsync(tableId);
        var (npc, _) = await FetchNpcAsync(tableId, npcId, forAction: true);
        var plan = await _npcMap.PlanPostureAsync(tableId, npcId, npc.Name);
        if (plan.Refusal is { } refusal)
            throw new AgentActionException(refusal);
        var describe = Map.MapMovement.Describe(posture).ToLowerInvariant();
        if (plan.Posture == posture)
            return AgentActionResult.From(AgentActionOutcome.Done, $"{npc.Name} is already {describe}.", null);
        var cost = costType ?? ActionCost.DefaultType(npc.ActionPoints.Available, npc.Fatigue.Value);
        Map.TokenPostureSetter set;
        try
        {
            set = await _postureSetter.ExecuteAsync(tableId, plan.TokenId, posture, cost);
        }
        catch (Exception ex) when (ex is DataPortalException or Csla.Security.SecurityException)
        {
            throw new AgentActionException($"{npc.Name} can't change posture: {PostureFailure(ex)}.");
        }
        var message = set.Paid
            ? $"{npc.Name} stood up{(posture == Threa.Dal.Dto.TokenPosture.Crouching ? " into a crouch" : "")}: an action ({Describe(ActionCost.For(cost))})."
            : set.Changed
                ? $"{npc.Name} is {describe} now (free)."
                : $"{npc.Name} is already {Map.MapMovement.Describe(set.Posture).ToLowerInvariant()}.";
        if (posture == Threa.Dal.Dto.TokenPosture.Prone && set.Changed)
            message += $" Prone, it crawls: {GameRules.CrawlMetersPerRound} m a round and no sprint until it stands up (an action in combat).";
        return AgentActionResult.From(AgentActionOutcome.Done, message, null);
    }

    /// <summary>Why <see cref="Map.TokenPostureSetter"/> didn't change the posture, for the agent.</summary>
    private static string PostureFailure(Exception ex) => (ex switch
    {
        DataPortalException { BusinessException: Csla.Security.SecurityException } => "it isn't allowed to change that token",
        DataPortalException dp => dp.BusinessExceptionMessage ?? dp.Message,
        Csla.Security.SecurityException => "it isn't allowed to change that token",
        _ => ex.Message
    }).TrimEnd('.');

    /// <summary>
    /// Opens or closes a door on the battle map (design/NPC_AGENT_MCP.md stage 6), at once (not a proposal,
    /// as a move, a turn or a posture is), through <see cref="Map.DoorSetter"/>'s agent path: the NPC's token
    /// is checked again inside the command's unit of work (an NPC token of the table, the door's reach, its
    /// lock and tokens locked re-checked there). The door must be one the NPC sees (get_surroundings' Doors;
    /// a secret one counts: NPCs are the GM's and know what is hidden), within its token's reach
    /// (<see cref="Map.DoorSetter.ReachMeters"/>, nothing that stops movement in between), not locked (only
    /// the GM unlocks doors) and not while the GM has locked token movement; in combat an NPC that can't act
    /// is refused. Opening or closing is free, as it is for players: no AP, not an action. The table's log
    /// says it; a hidden NPC's door use is the GM's to see (<see cref="ActivityLogVisibility"/>).
    /// </summary>
    /// <exception cref="AgentActionException">It can't (no map or token, locked, can't act, the door isn't one it sees, out of reach or locked).</exception>
    /// <exception cref="AgentAccessException">The NPC isn't one of the table's NPCs.</exception>
    public async Task<AgentActionResult> SetDoorAsync(Guid tableId, int npcId, Threa.Dal.Dto.MapDoorState state, Guid? doorId)
    {
        await RequireActiveTableAsync(tableId);
        var (npc, _) = await FetchNpcAsync(tableId, npcId, forAction: true);
        if (state == Threa.Dal.Dto.MapDoorState.Locked)
            throw new AgentActionException(Map.WallMessages.OnlyGmLocks);
        // In combat or out: a dead or passed-out NPC opens no doors (PlanDoorAsync's can't-act check is combat's)
        if (npc.IsDead || npc.IsPassedOut)
            throw new AgentActionException($"{npc.Name} is {(npc.IsDead ? "dead" : "passed out")}: it can't open or close a door.");
        var plan = await _npcMap.PlanDoorAsync(tableId, npcId, npc.Name, state, doorId);
        if (plan.Refusal is { } refusal)
            throw new AgentActionException(refusal);
        var word = state == Threa.Dal.Dto.MapDoorState.Open ? "open" : "closed";
        var verb = word == "open" ? "opens" : "closes";
        if (plan.AlreadyInState)
            return AgentActionResult.From(AgentActionOutcome.Done, $"{npc.Name} finds the door already {word}.", null);
        try
        {
            await _doorSetter.ExecuteAsync(tableId, plan.DoorId, state, plan.TokenId);
        }
        catch (Exception ex) when (ex is DataPortalException or Csla.Security.SecurityException)
        {
            throw new AgentActionException($"{npc.Name} can't {verb} the door: {DoorFailure(ex)}.");
        }
        // The table's log: one line, GM-only when the NPC is hidden from players (as its pre-use rolls are)
        _activityLog.Publish(new ActivityLogMessage
        {
            TableId = tableId,
            Message = $"{npc.Name} {verb} the door.",
            Source = npc.Name,
            GmOnly = ActivityLogVisibility.GmOnly(npc)
        });
        return AgentActionResult.From(AgentActionOutcome.Done, $"{npc.Name} {verb} the door.", null);
    }

    /// <summary>Why <see cref="Map.DoorSetter"/> didn't open or close the door, for the agent.</summary>
    private static string DoorFailure(Exception ex) => (ex switch
    {
        DataPortalException { BusinessException: Csla.Security.SecurityException } => "it isn't allowed to use that door",
        DataPortalException dp => dp.BusinessExceptionMessage ?? dp.Message,
        Csla.Security.SecurityException => "it isn't allowed to use that door",
        _ => ex.Message
    }).TrimEnd('.');

    /// <summary>Why <see cref="Map.TokenTurner"/> didn't turn the token, for the agent.</summary>
    private static string TurnFailure(Exception ex) => (ex switch
    {
        DataPortalException { BusinessException: Csla.Security.SecurityException } => "it isn't allowed to turn that token",
        DataPortalException dp => dp.BusinessExceptionMessage ?? dp.Message,
        Csla.Security.SecurityException => "it isn't allowed to turn that token",
        _ => ex.Message
    }).TrimEnd('.');

    /// <summary>"E (90°)".</summary>
    private static string FacingText(double rotation)
    {
        var whole = Map.MapFacing.Whole(rotation);
        return $"{Map.NpcMapQueries.Compass(whole)} ({whole}°)";
    }

    private async Task<(CharacterEdit Npc, Map.NpcMovePlan Plan, ActionCostType Cost)> PlanMoveAsync(Guid tableId, int npcId,
        Map.NpcMoveRequest request, ActionCostType? costType)
    {
        var (npc, characters) = await FetchNpcAsync(tableId, npcId, forAction: true);
        if (request.TowardCharacterId is { } targetId && characters.All(c => c.CharacterId != targetId))
            throw new AgentActionException($"Character {targetId} isn't at this table.");
        var cost = costType ?? ActionCost.DefaultType(npc.ActionPoints.Available, npc.Fatigue.Value);
        var plan = await _npcMap.PlanMoveAsync(tableId, npcId, npc.Name, request,
            kind => CombatService.SprintRefusal(npc, kind, ActionCost.For(cost)), request.Reach ?? await LongestReachAsync(npcId));
        if (plan.Refusal is { } refusal)
            throw new AgentActionException(refusal);
        return (npc, plan, cost);
    }

    // Stage 17: how far the NPC's melee reaches, the longest of its equipped melee weapons (1 unarmed): get_surroundings'
    // "in melee reach" and move's "into reach"
    private async Task<int> LongestReachAsync(int npcId) =>
        MeleeReach.Longest(await _itemDal.GetEquippedItemsWithTemplatesAsync(npcId));

    #endregion

    #region Helpers

    // Task C finding 2: one filter for the powers tools' post-approval catches (activate_power,
    // counter_power, recover_pool, join_extended_action, take_step and a ritual's begin): the table may have
    // moved on since the GM approved - the NPC, the action or the table gone (the data portal wraps a fetch's
    // failures, so the NotFoundException comes under them - the shared Gone helper), a refusal the fresh state
    // says (including a cast's own, PowerCastRefusedException), or the agent's own checks - and each comes
    // back the same Failed "Approved, but ..." result, never out of the tool
    private static bool IsApprovalFailure(Exception ex) =>
        ex is AgentActionException or AgentAccessException or UnauthorizedAccessException or InvalidOperationException
        || Gone.IsGone(ex);

    // The plan the current call carries out; it flows down the call and ends with it
    private readonly AsyncLocal<NpcPlan?> _plan = new();

    /// <summary>
    /// Runs actions that a plan the GM approved asks for (design/NPC_AGENT_MCP.md "15. NPC plans"): their
    /// proposals count as approved. Only <see cref="NpcPlans"/>, which works out what the plan asks for,
    /// may use it.
    /// </summary>
    internal async Task<T> UnderPlanAsync<T>(NpcPlan plan, Func<Task<T>> act)
    {
        _plan.Value = plan;
        return await act();
    }

    private NpcProposal Submit(NpcProposal proposal)
    {
        var plan = _plan.Value;
        // The GM may have stopped the plan a moment ago
        if (plan != null && !_plans.Follows(plan, proposal.NpcId))
            throw new AgentActionException($"{proposal.NpcName}'s plan has ended.");
        var (submitted, error) = _queue.Submit(proposal, isApproved: plan != null);
        return submitted ?? throw new AgentActionException(error!);
    }

    internal static AgentActionResult NotApproved(ProposalStatus decision, NpcProposal proposal, CancellationToken cancellationToken)
    {
        // The agent's own cancellation ends the call as cancelled, not with a result
        cancellationToken.ThrowIfCancellationRequested();
        return decision == ProposalStatus.Rejected
            ? AgentActionResult.From(AgentActionOutcome.Rejected, $"The GM rejected: {proposal.Summary}.", proposal.Id)
            : AgentActionResult.From(AgentActionOutcome.Withdrawn, $"The GM didn't decide in time; withdrawn: {proposal.Summary}.", proposal.Id);
    }

    /// <summary>Waits until the exchange resolves or is cancelled (null when it's gone).</summary>
    private async Task<TargetingInteraction?> WaitForExchangeAsync(Guid interactionId, CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + ExchangeTimeout;
        while (true)
        {
            var interaction = _targeting.GetInteraction(interactionId);
            if (interaction is null or { State: TargetingState.Resolved or TargetingState.Cancelled })
                return interaction;
            if (DateTime.UtcNow > deadline)
                return interaction;
            await Task.Delay(PollInterval, cancellationToken);
        }
    }

    internal async Task RequireActiveTableAsync(Guid tableId)
    {
        var table = await _tablePortal.FetchAsync(tableId);
        if (table.Status != Threa.Dal.Dto.TableStatus.Active)
            throw new AgentActionException($"The table is {table.StatusDisplay.ToLowerInvariant()}, not active.");
    }

    // forAction: the NPC is resolved for an action (an attack, a move, a word...): a GM-run NPC (its
    // AgentControlled false, design/NPC_AGENT_MCP.md "NPC generation") is not the agent's, and the
    // action is refused. Reads (get_npc, get_surroundings, get_inventory, get_ammo, the weapon names)
    // resolve it without the flag: the agent may still look at a GM-run NPC.
    private async Task<(CharacterEdit Npc, TableCharacterList Characters)> FetchNpcAsync(Guid tableId, int npcId, bool forAction = false)
    {
        var characters = await _characterListPortal.FetchAsync(tableId);
        var info = characters.FirstOrDefault(c => c.CharacterId == npcId);
        if (info is null || !info.IsNpc)
            throw new AgentAccessException($"Character {npcId} isn't an NPC at your table.");
        if (forAction && !info.AgentControlled)
            throw new AgentAccessException($"{info.CharacterName} is run by the GM, not the agent.");
        return (await _characterPortal.FetchAsync(npcId), characters);
    }

    private static AgentExchangeResult ToExchange(TargetingInteraction interaction) =>
        AgentExchangeResult.From(interaction);

    // Stage 19: " On the map as it resolved: Bram moved: +2 TV, now at Long range (TV 10)." ("" when nothing changed)
    internal static string MapChangesText(AgentExchangeResult exchange) =>
        exchange.MapChanges is { Count: > 0 } changes ? $" On the map as it resolved: {string.Join(", ", changes)}." : "";

    // Stage 19: why an exchange was called off as it came to resolve (the map read again), for the agent; null otherwise
    private TargetingInteraction? CalledOffAtResolution(Guid interactionId) =>
        _targeting.GetInteraction(interactionId) is { CalledOffAtResolution: true } off ? off : null;

    private static string Describe(ActionCost cost) =>
        (cost.AP, cost.FAT) switch
        {
            (0, 0) => "free",
            (_, 0) => $"{cost.AP} AP",
            (0, _) => $"{cost.FAT} FAT",
            _ => $"{cost.AP} AP + {cost.FAT} FAT"
        };

    private static string Describe(TargetingActionType type) => type switch
    {
        TargetingActionType.RangedAttack => "ranged attack",
        TargetingActionType.MeleeAttack => "melee attack",
        _ => type.ToString()
    };

    #endregion
}
