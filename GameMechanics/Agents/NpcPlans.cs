using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Combat;
using GameMechanics.GamePlay;
using GameMechanics.Map;
using GameMechanics.Messaging;
using GameMechanics.Time;
using Threa.Dal.Dto;

namespace GameMechanics.Agents;

/// <summary>How following a plan went.</summary>
public enum PlanStepOutcome
{
    /// <summary>The NPC did what its plan says; that may be nothing.</summary>
    Done,
    /// <summary>The plan leaves this to the agent, or none of its rules could be followed. The plan goes on.</summary>
    AskAgent,
    /// <summary>The NPC follows no plan (any more).</summary>
    NoPlan
}

/// <summary>What an NPC did by its plan, or why the agent has to decide.</summary>
public sealed record AgentPlanStep(string Outcome, string Message)
{
    internal static AgentPlanStep From(PlanStepOutcome outcome, string message) => new(outcome.ToString(), message);
}

/// <summary>
/// Plans for NPCs (design/NPC_AGENT_MCP.md "15. NPC plans"): an agent proposes one, the GM approves it
/// once, and <see cref="FollowAsync"/> has an NPC do what it says when its turn or an attack comes.
/// The rules are worked out here, not by the agent, so what happens without asking the GM is exactly
/// what they approved. The actions are <see cref="NpcAgentActions"/>' own, with all their checks.
/// </summary>
public class NpcPlans(
    NpcAgentActions actions,
    NpcPlanBook book,
    NpcProposalQueue queue,
    RoundPhaseTracker roundPhases,
    ITargetingInteractionManager targeting,
    IDataPortal<TableEdit> tablePortal,
    IDataPortal<TableCharacterList> characterListPortal)
{
    /// <summary>
    /// Proposes a plan and waits for the GM. Once approved, it takes the place of the plans its NPCs followed.
    /// </summary>
    /// <exception cref="AgentActionException">The plan can't be proposed.</exception>
    /// <exception cref="AgentAccessException">An NPC isn't the agent's to run.</exception>
    public async Task<AgentActionResult> ProposeAsync(Guid tableId, IReadOnlyList<int> npcIds, string? goal,
        IReadOnlyList<NpcPlanRule>? rules, DefenseType? defense, int rounds, CancellationToken cancellationToken = default)
    {
        var ids = npcIds.Distinct().ToList();
        if (ids.Count is 0 or > NpcPlan.MaxNpcs)
            throw new AgentActionException($"A plan is for 1 to {NpcPlan.MaxNpcs} NPCs.");
        if (rounds is < 1 or > NpcPlan.MaxRounds)
            throw new AgentActionException($"A plan lasts 1 to {NpcPlan.MaxRounds} rounds.");
        goal = OneLine(goal) ?? "";
        if (goal.Length is 0 or > NpcPlan.MaxGoalLength)
            throw new AgentActionException($"Say what the plan is for, in at most {NpcPlan.MaxGoalLength} characters (goal).");
        if (defense == DefenseType.Power)
            throw new AgentActionException("A plan's defense is Passive, Dodge, Parry or ShieldBlock.");

        await actions.RequireActiveTableAsync(tableId);
        var characters = await characterListPortal.FetchAsync(tableId);
        await CheckRulesAsync(tableId, ids, rules, characters);
        var combatsEnded = book.CombatsEnded(tableId);
        var targets = rules!.Select(r => r.TargetId).ToHashSet();
        var plan = new NpcPlan
        {
            TableId = tableId,
            Npcs = Members(ids, characters),
            Goal = goal,
            Rules = [.. rules!.Select(r => r with { Say = OneLine(r.Say), Weapon = OneLine(r.Weapon) })],
            TargetNpcs = characters.Where(c => c.IsNpc && targets.Contains(c.CharacterId)).ToDictionary(c => c.CharacterId, c => c.Disposition),
            Defense = defense,
            Rounds = rounds
        };
        var text = plan.Describe(id => characters.First(c => c.CharacterId == id).CharacterName);

        var (proposal, error) = queue.Submit(new NpcProposal
        {
            TableId = tableId,
            NpcId = ids[0],
            NpcName = plan.Npcs[0].Name,
            Kind = ProposalKind.Plan,
            Summary = text
        });
        if (proposal is null)
            throw new AgentActionException(error!);
        var decision = await queue.WaitForDecisionAsync(proposal, actions.DecisionTimeout, cancellationToken);
        if (decision != ProposalStatus.Approved)
            return NpcAgentActions.NotApproved(decision, proposal, cancellationToken);

        // The table may have moved on while the GM read it
        try
        {
            plan = plan with { Npcs = Members(ids, await characterListPortal.FetchAsync(tableId)) };
        }
        catch (AgentAccessException ex)
        {
            return AgentActionResult.From(AgentActionOutcome.Failed, $"Approved, but the plan can't start now: {ex.Message}", proposal.Id);
        }
        if (!book.Start(plan, text, combatsEnded))
            return AgentActionResult.From(AgentActionOutcome.Failed, "Approved, but the combat it was for is over.", proposal.Id);
        return AgentActionResult.From(AgentActionOutcome.Done, $"The plan is in play for {plan.NpcNames}.", proposal.Id);
    }

    /// <summary>NPCs stop following their plan: the agent decides for them again. Needs no approval.</summary>
    /// <returns>What it came to, in words.</returns>
    public string Cancel(Guid tableId, IReadOnlyList<int> npcIds)
    {
        var left = npcIds.Distinct().Count(id => book.Leave(tableId, id));
        return left == 0 ? "None of them followed a plan." : $"{left} NPC{(left == 1 ? "" : "s")} stopped following a plan.";
    }

    /// <summary>
    /// Has an NPC do what its plan says now: answer the attack <paramref name="interactionId"/>, or
    /// whatever the round asks of it (its phase, a call for buy-backs or buy-forwards). An NPC acts
    /// once a phase however often this is called.
    /// </summary>
    /// <exception cref="AgentAccessException">The NPC isn't the agent's to run.</exception>
    public async Task<AgentPlanStep> FollowAsync(Guid tableId, int npcId, Guid? interactionId = null,
        CancellationToken cancellationToken = default)
    {
        await actions.RequireActiveTableAsync(tableId);
        if (book.For(tableId, npcId) is not { } plan)
            return AgentPlanStep.From(PlanStepOutcome.NoPlan, "It follows no plan.");
        var characters = await characterListPortal.FetchAsync(tableId);
        var npc = characters.FirstOrDefault(c => c.CharacterId == npcId);
        if (npc is null || !npc.AgentControlled)
        {
            book.Leave(tableId, npcId);
            throw new AgentAccessException(npc is null ? $"Character {npcId} isn't at the table." : $"{npc.CharacterName} is run by the GM, not the agent.");
        }
        // The plan was approved for the side it was on
        if (npc.Disposition != plan.Npcs.First(n => n.Id == npcId).Disposition)
        {
            book.Leave(tableId, npcId);
            return AgentPlanStep.From(PlanStepOutcome.NoPlan, $"{npc.CharacterName} is {npc.Disposition} now, so its plan has ended.");
        }
        var table = await tablePortal.FetchAsync(tableId);
        if (!table.IsInCombat)
            return AgentPlanStep.From(PlanStepOutcome.NoPlan, "A plan is followed in combat only.");
        var round = table.CurrentRound;
        var gone = book.RoundsGone(plan, round);
        if (gone >= plan.Rounds)
        {
            book.Stop(plan);
            return AgentPlanStep.From(PlanStepOutcome.NoPlan, $"The plan's {plan.Rounds} rounds are over.");
        }
        // Someone who is down still has an attack to answer, passively
        if (interactionId is null && (npc.IsDead || npc.IsPassedOut))
            return AgentPlanStep.From(PlanStepOutcome.Done, $"{npc.CharacterName} is down.");

        var step = await actions.UnderPlanAsync(plan, async () =>
        {
            if (interactionId is { } attack)
                return await DefendAsync(plan, npc, attack, cancellationToken);
            var timeline = roundPhases.Get(tableId, round);
            if (timeline.Stage == RoundStage.BuyBackCall && !timeline.DeclaredCharacterIds.Contains(npcId))
                return Said(await actions.BuyBackAsync(tableId, npcId, 0, ActionCostType.OneAPOneFat, cancellationToken));
            if (timeline is not { Stage: RoundStage.Timeline, CurrentPhase: { } phase }
                || (phase != 0 && timeline.InPhase(phase).All(s => s.CharacterId != npcId)))
                return AgentPlanStep.From(PlanStepOutcome.Done, $"{npc.CharacterName} has nothing to do now.");
            if (!book.TakeTurn(plan, npcId, round, phase))
                return AgentPlanStep.From(PlanStepOutcome.Done, $"{npc.CharacterName} has acted in this phase.");
            var acted = false;
            try
            {
                var turn = new Turn(plan, npc, characters, gone, await SurroundingsAsync(tableId, npcId), cancellationToken);
                var result = await ActAsync(turn);
                acted = result.Outcome == nameof(PlanStepOutcome.Done);
                return result;
            }
            finally
            {
                if (!acted)
                    book.GiveBackTurn(plan, npcId, round, phase);
            }
        });
        if (step.Outcome == nameof(PlanStepOutcome.Done))
            book.Report(plan, step.Message);
        return step;
    }

    private static AgentPlanStep Said(AgentActionResult result) =>
        AgentPlanStep.From(result.Outcome == nameof(AgentActionOutcome.Done) ? PlanStepOutcome.Done : PlanStepOutcome.AskAgent, result.Message);

    /// <summary>What an NPC goes by in its turn.</summary>
    private sealed record Turn(NpcPlan Plan, TableCharacterInfo Npc, TableCharacterList Characters, int RoundsGone,
        NpcSurroundings Map, CancellationToken CancellationToken)
    {
        /// <summary>The enemies it can go for, nearest first. Without a map nobody is nearer than another, so a group spreads over them.</summary>
        public IReadOnlyList<(TableCharacterInfo Character, NpcSeenToken? Token)> Enemies { get; } = FindEnemies(Plan, Npc, Characters, Map);

        private static IReadOnlyList<(TableCharacterInfo, NpcSeenToken?)> FindEnemies(NpcPlan plan, TableCharacterInfo npc,
            TableCharacterList characters, NpcSurroundings map)
        {
            var enemies = characters.Where(c => c.CharacterId != npc.CharacterId && !c.IsDead && !c.IsPassedOut && npc.Disposition switch
            {
                NpcDisposition.Hostile => !c.IsNpc || c.Disposition == NpcDisposition.Friendly,
                NpcDisposition.Friendly => c.IsNpc && c.Disposition == NpcDisposition.Hostile,
                _ => false
            }).ToList();
            if (map.OnMap)
                return [.. map.Sees.Join(enemies, t => t.CharacterId, c => c.CharacterId, (t, c) => (c, (NpcSeenToken?)t)).OrderBy(e => e.Item2!.Meters)];
            var place = plan.Npcs.ToList().FindIndex(n => n.Id == npc.CharacterId);
            return [.. enemies.Select((_, i) => (enemies[(i + place) % enemies.Count], (NpcSeenToken?)null))];
        }
    }

    private async Task<NpcSurroundings> SurroundingsAsync(Guid tableId, int npcId) =>
        await actions.GetSurroundingsAsync(tableId, npcId);

    private async Task<AgentPlanStep> ActAsync(Turn turn)
    {
        var refusals = new List<string>();
        for (var i = 0; i < turn.Plan.Rules.Count; i++)
        {
            var rule = turn.Plan.Rules[i];
            if (!await HoldsAsync(rule, turn))
                continue;
            if (rule.Do == NpcPlanAction.AskAgent)
                return AgentPlanStep.From(PlanStepOutcome.AskAgent, $"{turn.Npc.CharacterName}'s plan leaves this turn to you (rule {i + 1}).");
            try
            {
                var done = await DoAsync(rule, turn);
                var said = rule.Say is not null && book.TakeLine(turn.Plan, i) ? await SayAsync(turn, rule.Say) : "";
                // Only now: its last words are the plan's too
                if (rule.Do == NpcPlanAction.Surrender)
                    book.Leave(turn.Plan.TableId, turn.Npc.CharacterId);
                return AgentPlanStep.From(PlanStepOutcome.Done, done + said);
            }
            catch (AgentActionException ex)
            {
                refusals.Add($"rule {i + 1}: {ex.Message}");
            }
        }
        // Too tired to do anything: that needs no decision
        if (refusals.Count > 0 && !RoundPhaseCosts.CanAffordAction(turn.Npc.ActionPoints, turn.Npc.FatValue))
            return AgentPlanStep.From(PlanStepOutcome.Done, $"{turn.Npc.CharacterName} can't pay for an action.");
        return AgentPlanStep.From(PlanStepOutcome.AskAgent, $"{turn.Npc.CharacterName}'s plan has no rule it can follow now. " +
            (refusals.Count > 0 ? string.Join(" ", refusals) : "None of the conditions hold."));
    }

    private async Task<bool> HoldsAsync(NpcPlanRule rule, Turn turn)
    {
        static double Percent(int value, int pending, int max) => max <= 0 ? 0 : 100.0 * (value - pending) / max;

        var npc = turn.Npc;
        if (rule.VitBelow is { } vit && Percent(npc.VitValue, npc.VitPendingDamage, npc.VitMax) >= vit)
            return false;
        if (rule.FatBelow is { } fat && Percent(npc.FatValue, npc.FatPendingDamage, npc.FatMax) >= fat)
            return false;
        if (rule.AfterRounds is { } rounds && turn.RoundsGone < rounds)
            return false;
        if (rule.EnemySeen is { } seen && turn.Enemies.Count > 0 != seen)
            return false;
        if (rule.EnemyWithin is { } meters && !turn.Enemies.Any(e => e.Token?.Meters <= meters))
            return false;
        if (rule.AlliesDown is { } down && turn.Plan.Npcs.Count(n => n.Id != npc.CharacterId
                && turn.Characters.FirstOrDefault(c => c.CharacterId == n.Id) is null or { IsDead: true } or { IsPassedOut: true }) < down)
            return false;
        if (rule.OutOfAmmo is { } empty)
        {
            var weapons = (await actions.GetAmmoAsync(turn.Plan.TableId, npc.CharacterId))
                .Where(w => rule.Weapon is null || w.Weapon.Equals(rule.Weapon, StringComparison.OrdinalIgnoreCase)).ToList();
            if (weapons.Count == 0 || weapons.All(w => w.Loaded == 0) != empty)
                return false;
        }
        return true;
    }

    /// <summary>Does what a rule says.</summary>
    /// <returns>What was done, in words.</returns>
    /// <exception cref="AgentActionException">It can't be done now.</exception>
    private async Task<string> DoAsync(NpcPlanRule rule, Turn turn)
    {
        var (table, id, cancel) = (turn.Plan.TableId, turn.Npc.CharacterId, turn.CancellationToken);
        var pay = ActionCost.DefaultType(turn.Npc.ActionPoints, turn.Npc.FatValue);
        switch (rule.Do)
        {
            case NpcPlanAction.Attack:
                return await AttackAsync(rule, turn);
            case NpcPlanAction.Move:
                return Done(await actions.MoveAsync(table, id, new NpcMoveRequest { ToX = rule.ToX, ToY = rule.ToY }, null, cancel));
            case NpcPlanAction.Flee:
                return await FleeAsync(turn);
            case NpcPlanAction.Reload when await actions.IsReloadingAsync(table, id, rule.Weapon):
                return $"{turn.Npc.CharacterName} goes on reloading.";
            case NpcPlanAction.Reload:
                return Done(await actions.ReloadAsync(table, id, rule.Weapon, null, pay, cancel));
            case NpcPlanAction.Rest:
                var ap = Math.Min(turn.Npc.ActionPoints, turn.Npc.FatMax - turn.Npc.FatValue);
                return Done(await actions.RestAsync(table, id, Math.Max(1, ap), cancel));
            case NpcPlanAction.Surrender:
                return Done(await actions.SetDispositionAsync(table, id, NpcDisposition.Neutral, "it surrenders, by its plan", cancel));
            default:
                return $"{turn.Npc.CharacterName} holds.";
        }
    }

    private async Task<string> AttackAsync(NpcPlanRule rule, Turn turn)
    {
        var (table, npc, cancel) = (turn.Plan.TableId, turn.Npc, turn.CancellationToken);
        var target = rule.TargetId is { } named
            ? (Character: turn.Characters.FirstOrDefault(c => c.CharacterId == named), Token: turn.Map.Sees.FirstOrDefault(t => t.CharacterId == named))
            : turn.Enemies.Count > 0 ? turn.Enemies[0] : default;
        if (target.Character is null)
            throw new AgentActionException($"{npc.CharacterName} sees no enemy.");
        if (target.Character.IsDead || target.Character.IsPassedOut)
            throw new AgentActionException($"{target.Character.CharacterName} is down.");
        // The GM approved an attack on someone of the side it was on: it may have given up since
        if (rule.TargetId is not null && turn.Plan.TargetNpcs.TryGetValue(target.Character.CharacterId, out var side) && side != target.Character.Disposition)
            throw new AgentActionException($"{target.Character.CharacterName} is {target.Character.Disposition} now.");

        var moved = "";
        if (turn.Map.OnMap)
        {
            NpcMoveRequest? move = null;
            var ends = false;
            if (rule.HasPost)
            {
                if (Math.Abs(turn.Map.X - rule.ToX!.Value) > 0.5 || Math.Abs(turn.Map.Y - rule.ToY!.Value) > 0.5)
                    move = new NpcMoveRequest { ToX = rule.ToX, ToY = rule.ToY, Sprint = NpcSprintPolicy.None };
            }
            else if (!rule.StayPut)
            {
                // Without a weapon named it strikes with whichever reaches; a named one may be shorter than that
                var reach = rule.Weapon is null ? turn.Map.MeleeReach : await actions.MeleeReachOfAsync(table, npc.CharacterId, rule.Weapon);
                if (target.Token is null || (reach is { } r && !(target.Token.InMeleeReach && MeleeReach.InReach(target.Token.Meters, r))))
                {
                    // Too far to close in and strike: a sprint is its action
                    ends = target.Token is { } seen && turn.Map.Movement is { } movement
                        && seen.Meters - MeleeReach.Meters(reach ?? GameRules.MeleeReach) > movement.LeftMeters;
                    move = new NpcMoveRequest
                    {
                        TowardCharacterId = target.Character.CharacterId,
                        Reach = reach,
                        Sprint = ends ? NpcSprintPolicy.Sprint : NpcSprintPolicy.None
                    };
                }
            }
            if (move is not null)
            {
                try
                {
                    moved = Done(await actions.MoveAsync(table, npc.CharacterId, move, null, cancel));
                }
                catch (AgentActionException) when (!ends)
                {
                    // It may reach the target from where it is
                }
            }
            if (ends)
                return moved;
        }

        try
        {
            // The move may have cost a sprint nobody foresaw, so what it can pay with is read again
            var now = moved.Length == 0 ? npc : (await characterListPortal.FetchAsync(table)).First(c => c.CharacterId == npc.CharacterId);
            var attack = Done(await actions.AttackAsync(table, npc.CharacterId, target.Character.CharacterId, rule.Weapon,
                new AttackChoices { CostType = ActionCost.DefaultType(now.ActionPoints, now.FatValue) }, cancel));
            return moved.Length == 0 ? attack : $"{moved} {attack}";
        }
        catch (AgentActionException ex) when (moved.Length > 0)
        {
            return $"{moved} It didn't attack: {ex.Message}";
        }
    }

    private async Task<string> FleeAsync(Turn turn)
    {
        if (!turn.Map.OnMap || turn.Enemies.Count == 0 || turn.Map.Movement is not { } movement)
            throw new AgentActionException($"{turn.Npc.CharacterName} sees nobody to flee from on a map.");
        var enemy = turn.Enemies[0].Token!;
        var meters = Math.Max(movement.LeftMeters, movement.SprintRefusal is null && movement.SprintLimitMeters is { } sprint ? sprint - movement.MovedMeters : 0);
        if (meters <= 0)
            throw new AgentActionException($"{turn.Npc.CharacterName} has no movement left this round.");
        var from = new MapPoint(turn.Map.X, turn.Map.Y);
        var threat = new MapPoint(enemy.X, enemy.Y);
        string? refusal = null;
        // Straight away from it, or as near to that as the walls allow
        foreach (var turned in new[] { 0, 45, -45, 90, -90 })
        {
            var bearing = (enemy.Bearing + 180 + turned) * Math.PI / 180;
            var squares = meters / turn.Map.MetersPerSquare;
            var to = new MapPoint(
                Math.Clamp(from.X + Math.Sin(bearing) * squares, 0.5, turn.Map.WidthSquares - 0.5),
                Math.Clamp(from.Y - Math.Cos(bearing) * squares, 0.5, turn.Map.HeightSquares - 0.5));
            if (to.DistanceTo(threat) <= from.DistanceTo(threat) + 0.5)
                continue;
            try
            {
                return Done(await actions.MoveAsync(turn.Plan.TableId, turn.Npc.CharacterId,
                    new NpcMoveRequest { ToX = to.X, ToY = to.Y }, null, turn.CancellationToken));
            }
            catch (AgentActionException ex)
            {
                refusal = ex.Message;
            }
        }
        throw new AgentActionException(refusal ?? $"{turn.Npc.CharacterName} has nowhere to flee to.");
    }

    private async Task<AgentPlanStep> DefendAsync(NpcPlan plan, TableCharacterInfo npc, Guid attack, CancellationToken cancellationToken)
    {
        if (!targeting.GetPendingInteractionsForDefender(npc.CharacterId).Any(i => i.InteractionId == attack && !i.DefenderConfirmed))
            return AgentPlanStep.From(PlanStepOutcome.Done, $"{npc.CharacterName} has no such attack to answer.");
        var pay = ActionCost.DefaultType(npc.ActionPoints, npc.FatValue);
        try
        {
            return Said(await actions.DefendAsync(plan.TableId, attack,
                await actions.SuggestDefenseAsync(plan.TableId, attack, plan.Defense, pay), cancellationToken: cancellationToken));
        }
        catch (AgentActionException) when (plan.Defense is not DefenseType.Passive)
        {
            // It can't dodge or parry this one, or can't pay for it
            return Said(await actions.DefendAsync(plan.TableId, attack,
                await actions.SuggestDefenseAsync(plan.TableId, attack, DefenseType.Passive, pay), cancellationToken: cancellationToken));
        }
    }

    /// <summary>Says a rule's line. What the NPC does stands without it.</summary>
    private async Task<string> SayAsync(Turn turn, string line)
    {
        try
        {
            return " " + Done(await actions.SayAsync(turn.Plan.TableId, turn.Npc.CharacterId, line, null, turn.CancellationToken));
        }
        catch (AgentActionException)
        {
            return "";
        }
    }

    // The GM approves the plan as lines of text: nothing the agent writes may look like another of them
    private static string? OneLine(string? text) =>
        string.IsNullOrWhiteSpace(text) ? null : string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static string Done(AgentActionResult result) =>
        result.Outcome == nameof(AgentActionOutcome.Done) ? result.Message : throw new AgentActionException(result.Message);

    private static IReadOnlyList<NpcPlanMember> Members(IEnumerable<int> npcIds, TableCharacterList characters) =>
        [.. npcIds.Select(id => characters.FirstOrDefault(c => c.CharacterId == id) switch
        {
            null or { IsNpc: false } => throw new AgentAccessException($"Character {id} isn't an NPC at your table."),
            { AgentControlled: false } gmRun => throw new AgentAccessException($"{gmRun.CharacterName} is run by the GM, not the agent."),
            var npc => new NpcPlanMember(id, npc.CharacterName, npc.Disposition)
        })];

    private async Task CheckRulesAsync(Guid tableId, IReadOnlyList<int> npcIds, IReadOnlyList<NpcPlanRule>? rules, TableCharacterList characters)
    {
        if (rules is null || rules.Count is 0 or > NpcPlan.MaxRules)
            throw new AgentActionException($"A plan has 1 to {NpcPlan.MaxRules} rules.");
        Members(npcIds, characters);
        for (var i = 0; i < rules.Count; i++)
        {
            var rule = rules[i];
            if (Problem(rule) is { } problem)
                throw new AgentActionException($"Rule {i + 1}: {problem}");
        }
        foreach (var weapon in rules.Select(r => OneLine(r.Weapon)).Where(w => !string.IsNullOrEmpty(w)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            foreach (var id in npcIds)
            {
                var weapons = await actions.GetWeaponNamesAsync(tableId, id);
                if (!weapons.Contains(weapon, StringComparer.OrdinalIgnoreCase))
                    throw new AgentActionException($"{characters.First(c => c.CharacterId == id).CharacterName} has no weapon \"{weapon}\". " +
                        $"Weapons: {string.Join(", ", weapons)}. NPCs with other weapons need a plan of their own.");
            }
        }

        string? Problem(NpcPlanRule rule) => rule switch
        {
            { VitBelow: < 1 or > 100 } or { FatBelow: < 1 or > 100 } => "vitBelow and fatBelow are percentages, 1 to 100.",
            { EnemyWithin: not > 0 and not null } => "enemyWithin must be more than 0 meters.",
            { AlliesDown: < 1 } or { AfterRounds: < 1 } => "alliesDown and afterRounds are at least 1.",
            { ToX: null, ToY: not null } or { ToX: not null, ToY: null } => "toX and toY go together.",
            { Do: NpcPlanAction.Move, ToX: null } => "Move needs toX and toY.",
            { HasPost: true, Do: not (NpcPlanAction.Move or NpcPlanAction.Attack) } => "toX and toY are for Move and Attack.",
            { TargetId: not null, Do: not NpcPlanAction.Attack } => "targetId is for Attack.",
            { Say.Length: > 500 } => "say is at most 500 characters.",
            { Say: not null, Do: NpcPlanAction.AskAgent } => "AskAgent says nothing.",
            { TargetId: { } target } when npcIds.Contains(target) => "the target is one of the plan's own NPCs.",
            { TargetId: { } target } when characters.All(c => c.CharacterId != target) => $"character {target} isn't at this table.",
            _ => null
        };
    }
}
