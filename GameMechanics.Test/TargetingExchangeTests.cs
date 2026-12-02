using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Combat;
using GameMechanics.Messaging;
using GameMechanics.Messaging.InMemory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace GameMechanics.Test;

/// <summary>
/// Whole targeting exchanges run headless through DI: the attacker starts, the defender
/// answers, both confirm, the manager resolves with the injected dice, and
/// <see cref="CombatService"/> applies the result to the characters.
/// </summary>
[TestClass]
public class TargetingExchangeTests : TestBase
{
    private const int AttackerId = 1;
    private const int DefenderId = 2;
    private static readonly Guid TableId = Guid.NewGuid();

    private DeterministicDiceRoller _dice = new();
    private readonly List<object> _published = [];

    protected override void ConfigureAdditionalServices(IServiceCollection services)
    {
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddSingleton<IDiceRoller>(_dice);
        services.AddGameMechanics();
        services.AddInMemoryMessaging();
    }

    private async Task<(ITargetingInteractionManager manager, CombatService combat)> SetupAsync(DeterministicDiceRoller dice)
    {
        _dice = dice;
        var provider = InitServices(seedData: false);

        var subscriber = provider.GetRequiredService<ITimeEventSubscriber>();
        await subscriber.ConnectAsync();
        await subscriber.SubscribeAsync();
        // Messages arrive on the publishing thread, and some tests publish from two at once:
        // a plain List.Add from both can lose one
        subscriber.TargetingRequestReceived += (_, m) => Record(m);
        subscriber.TargetingUpdateReceived += (_, m) => Record(m);
        subscriber.TargetingResultReceived += (_, m) => Record(m);
        subscriber.TargetingCancelledReceived += (_, m) => Record(m);

        return (provider.GetRequiredService<ITargetingInteractionManager>(), provider.GetRequiredService<CombatService>());
    }

    private CharacterEdit NewCharacter()
    {
        var character = Services!.GetRequiredService<IDataPortal<CharacterEdit>>().Create(42);
        character.ActionPoints.Available = 6;
        character.Fatigue.Value = 10;
        return character;
    }

    private static TargetingAttackerData Sword(int skillAS = 12, bool usePhysicality = false, int physicalityAS = 0) => new()
    {
        ActionType = TargetingActionType.MeleeAttack,
        SkillAS = skillAS,
        WeaponName = "Sword",
        WeaponDamageClass = 1,
        ActionCostType = ActionCostType.OneAPOneFat,
        UsePhysicality = usePhysicality,
        PhysicalityAS = physicalityAS
    };

    private static Task<(TargetingInteraction Interaction, int QueuePosition)> StartAsync(
        ITargetingInteractionManager manager, TargetingAttackerData data, int attackerId = AttackerId) =>
        manager.StartInteractionAsync(TableId, attackerId, $"Attacker {attackerId}", DefenderId, "Defender", data);

    private void Record(object message)
    {
        lock (_published)
            _published.Add(message);
    }

    /// <summary>The messages of type <typeparamref name="T"/> published so far (a snapshot).</summary>
    private IEnumerable<T> Published<T>()
    {
        lock (_published)
            return _published.OfType<T>().ToList();
    }

    [TestMethod]
    public async Task MeleeExchange_PassiveDefenseHit_ResolvesAndAppliesPendingDamage()
    {
        // Attack 4dF+ = 0, hit location d24 = 10 (torso), SV 4 damage 1d10 = 7 -> 7 FAT, 4 VIT, 1 wound
        var (manager, combat) = await SetupAsync(new DeterministicDiceRoller().Queue4dFPlusResults(0).QueueDiceRolls(10, 7));
        var attacker = NewCharacter();
        var defender = NewCharacter();
        var attackData = Sword();

        var (interaction, queuePosition) = await StartAsync(manager, attackData);
        combat.PayAttackCost(attacker, attackData);
        await manager.ConfirmAttackerAsync(interaction.InteractionId);
        Assert.AreEqual(TargetingState.AttackerConfirmed, interaction.State, "Not resolved until the defender confirms");

        // Passive: TV = Dodge AS - 1 = 8, so SV = 12 + 0 - 8 = 4
        await manager.UpdateDefenderDataAsync(interaction.InteractionId,
            new TargetingDefenderData { DefenseType = DefenseType.Passive, DodgeAS = 9 }, isConfirmed: true);

        Assert.AreEqual(0, queuePosition);
        Assert.AreEqual(TargetingState.Resolved, interaction.State);
        var result = Published<TargetingResultMessage>().Single();
        Assert.AreEqual(interaction.InteractionId, result.InteractionId);
        Assert.IsFalse(result.DamageAccepted);
        var resolution = result.Resolution;
        Assert.IsTrue(resolution.IsHit);
        Assert.AreEqual(12, resolution.AttackerAV);
        Assert.AreEqual(8, resolution.DefenderTV);
        Assert.AreEqual(4, resolution.SuccessValue);
        Assert.AreEqual(HitLocation.Torso, resolution.HitLocation);
        Assert.AreEqual(7, resolution.FATDamage);
        Assert.AreEqual(4, resolution.VITDamage);
        Assert.AreEqual(1, resolution.WoundCount);
        Assert.AreSame(resolution, manager.GetInteraction(interaction.InteractionId)!.Resolution);
        Assert.IsNull(manager.GetActiveInteractionForDefender(DefenderId), "Resolved interaction leaves the defender free");
        Assert.IsNull(manager.GetActiveInteractionForAttacker(AttackerId));

        var hit = await combat.ApplyHitAsync(defender, interaction);
        await manager.AcceptDamageAsync(interaction.InteractionId);

        Assert.IsTrue(hit.Applied);
        Assert.AreEqual(7, defender.Fatigue.PendingDamage);
        Assert.AreEqual(4, defender.Vitality.PendingDamage);
        Assert.AreEqual(1, hit.Wounds);
        Assert.AreEqual(1, defender.Effects.Count(e => e.EffectType == Threa.Dal.Dto.EffectType.Wound && e.Location == "Torso"));
        Assert.AreEqual(6 - 1, attacker.ActionPoints.Available);
        Assert.AreEqual(10 - 1, attacker.Fatigue.Value);
        Assert.IsTrue(Published<TargetingResultMessage>().Last().DamageAccepted);
    }

    /// <summary>A melee exchange both sides have confirmed, resolved as a hit (SV 4).</summary>
    private async Task<(ITargetingInteractionManager Manager, TargetingInteraction Interaction)> ResolvedExchangeAsync()
    {
        // Two resolutions' worth of dice: a second roll would show as a second, different result
        var (manager, _) = await SetupAsync(new DeterministicDiceRoller().Queue4dFPlusResults(0, 4).QueueDiceRolls(10, 7, 10, 7));
        var (interaction, _) = await StartAsync(manager, Sword());
        await manager.ConfirmAttackerAsync(interaction.InteractionId);
        await manager.UpdateDefenderDataAsync(interaction.InteractionId,
            new TargetingDefenderData { DefenseType = DefenseType.Passive, DodgeAS = 9 }, isConfirmed: true);
        Assert.AreEqual(TargetingState.Resolved, interaction.State);
        return (manager, interaction);
    }

    [TestMethod]
    public async Task Resolve_CalledAgain_ReturnsTheSameResultWithoutRerolling()
    {
        var (manager, interaction) = await ResolvedExchangeAsync();
        var first = interaction.Resolution;

        var again = await Task.WhenAll(
            manager.ResolveInteractionAsync(interaction.InteractionId),
            manager.ResolveInteractionAsync(interaction.InteractionId));

        Assert.AreSame(first, again[0]);
        Assert.AreSame(first, again[1]);
        Assert.AreEqual(1, Published<TargetingResultMessage>().Count(), "One result, published once");
    }

    [TestMethod]
    public async Task ResolvedExchange_LateConfirmOrCancel_ChangesNothing()
    {
        var (manager, interaction) = await ResolvedExchangeAsync();
        var first = interaction.Resolution;

        // A page that missed the result confirms again, then gives up and cancels
        await manager.UpdateAttackerDataAsync(interaction.InteractionId, Sword(skillAS: 20), isConfirmed: true);
        await manager.UpdateDefenderDataAsync(interaction.InteractionId,
            new TargetingDefenderData { DefenseType = DefenseType.Passive, DodgeAS = 9 }, isConfirmed: true);
        await manager.CancelAsync(interaction.InteractionId, "late");

        Assert.AreEqual(TargetingState.Resolved, interaction.State);
        Assert.AreSame(first, interaction.Resolution);
        Assert.AreEqual(12, interaction.AttackerData.SkillAS, "The resolved attack's data stays as resolved");
        Assert.AreEqual(1, Published<TargetingResultMessage>().Count());
        Assert.AreEqual(0, Published<TargetingCancelledMessage>().Count());
    }

    [TestMethod]
    public async Task ConfirmAndCancelAtOnce_ExactlyOneWins()
    {
        // The defender confirms while the attacker cancels, on different threads, many times over:
        // each exchange ends either resolved (one result) or cancelled (one cancel), never both
        var dice = new DeterministicDiceRoller();
        for (int i = 0; i < 100; i++)
            dice.Queue4dFPlusResults(0).QueueDiceRolls(10, 7);
        var (manager, _) = await SetupAsync(dice);

        for (int i = 0; i < 50; i++)
        {
            var (interaction, _) = await StartAsync(manager, Sword());
            await manager.ConfirmAttackerAsync(interaction.InteractionId);
            var defense = new TargetingDefenderData { DefenseType = DefenseType.Passive, DodgeAS = 9 };

            await Task.WhenAll(
                Task.Run(() => manager.UpdateDefenderDataAsync(interaction.InteractionId, defense, isConfirmed: true)),
                Task.Run(() => manager.CancelAsync(interaction.InteractionId, "changed my mind")));

            int results = Published<TargetingResultMessage>().Count(m => m.InteractionId == interaction.InteractionId);
            int cancels = Published<TargetingCancelledMessage>().Count(m => m.InteractionId == interaction.InteractionId);
            Assert.AreEqual(1, results + cancels, $"Round {i}: {results} result(s), {cancels} cancel(s)");
            Assert.AreEqual(results == 1 ? TargetingState.Resolved : TargetingState.Cancelled, interaction.State);
            Assert.IsNull(manager.GetActiveInteractionForDefender(DefenderId), "The defender is free again");
        }
    }

    [TestMethod]
    public async Task MeleeExchange_ActiveDodgeBeatsAttack_MissesAndAppliesNothing()
    {
        // Attack 4dF+ = 0, dodge 4dF+ = +3
        var (manager, combat) = await SetupAsync(new DeterministicDiceRoller().Queue4dFPlusResults(0, 3));
        var defender = NewCharacter();
        var defenseData = new TargetingDefenderData { DefenseType = DefenseType.Dodge, DodgeAS = 10, DefenseCostType = ActionCostType.OneAPOneFat };

        var (interaction, _) = await StartAsync(manager, Sword());
        Assert.IsTrue(combat.PayDefenseCost(defender, defenseData));
        await manager.UpdateDefenderDataAsync(interaction.InteractionId, defenseData, isConfirmed: true);
        Assert.AreEqual(TargetingState.DefenderConfirmed, interaction.State, "Not resolved until the attacker confirms");
        await manager.ConfirmAttackerAsync(interaction.InteractionId);

        // TV = 10 + 3 = 13, SV = 12 - 13 = -1
        var resolution = Published<TargetingResultMessage>().Single().Resolution;
        Assert.IsFalse(resolution.IsHit);
        Assert.AreEqual(13, resolution.DefenderTV);
        Assert.AreEqual(-1, resolution.SuccessValue);

        var hit = await combat.ApplyHitAsync(defender, interaction);

        Assert.IsFalse(hit.Applied);
        Assert.AreEqual(0, defender.Fatigue.PendingDamage);
        Assert.AreEqual(0, defender.Vitality.PendingDamage);
        Assert.AreEqual(6 - 1, defender.ActionPoints.Available, "Active defense still costs");
    }

    [TestMethod]
    public async Task MeleeExchange_PoorPhysicalityCheck_DebuffsAttacker()
    {
        // Attack 4dF+ = 0 (hit), Physicality 4dF+ = -1: RV = 4 - 1 - 8 = -5 ("Strained")
        var (manager, combat) = await SetupAsync(new DeterministicDiceRoller().Queue4dFPlusResults(0, -1));
        var attacker = NewCharacter();
        int effectsBefore = attacker.Effects.Count;

        var (interaction, _) = await StartAsync(manager, Sword(usePhysicality: true, physicalityAS: 4));
        await manager.UpdateDefenderDataAsync(interaction.InteractionId,
            new TargetingDefenderData { DefenseType = DefenseType.Passive, DodgeAS = 9 }, isConfirmed: true);
        await manager.ConfirmAttackerAsync(interaction.InteractionId);
        var outcome = combat.ApplyAttackerAftermath(attacker, interaction);

        var resolution = interaction.Resolution!;
        Assert.AreEqual(-5, resolution.PhysicalityRV);
        Assert.AreEqual(-2, resolution.PhysicalityAVPenalty);
        Assert.AreEqual(1, resolution.PhysicalityPenaltyRounds);
        Assert.IsNotNull(outcome.PhysicalityPenaltyDescription);
        Assert.AreEqual(effectsBefore + 1, attacker.Effects.Count);
    }

    [TestMethod]
    public async Task SecondAttackerOnBusyDefender_IsQueuedThenActivatedWhenFirstResolves()
    {
        var (manager, _) = await SetupAsync(new DeterministicDiceRoller());

        var (first, firstPosition) = await StartAsync(manager, Sword(), attackerId: 1);
        var (second, secondPosition) = await StartAsync(manager, Sword(), attackerId: 3);

        Assert.AreEqual(0, firstPosition);
        Assert.AreEqual(1, secondPosition);
        CollectionAssert.AreEqual(
            new[] { first.InteractionId, second.InteractionId },
            manager.GetPendingInteractionsForDefender(DefenderId).Select(i => i.InteractionId).ToArray());

        await manager.UpdateDefenderDataAsync(first.InteractionId,
            new TargetingDefenderData { DefenseType = DefenseType.Passive, DodgeAS = 9 }, isConfirmed: true);
        await manager.ConfirmAttackerAsync(first.InteractionId);

        Assert.AreEqual(second.InteractionId, manager.GetActiveInteractionForDefender(DefenderId)?.InteractionId);
        var requests = Published<TargetingRequestMessage>().Select(m => m.InteractionId).ToList();
        CollectionAssert.AreEqual(
            new[] { first.InteractionId, second.InteractionId, second.InteractionId },
            requests,
            "The queued request is re-published once it becomes active");
    }

    [TestMethod]
    public async Task Cancel_ActiveInteraction_PublishesCancelAndActivatesNext()
    {
        var (manager, _) = await SetupAsync(new DeterministicDiceRoller());
        var (first, _) = await StartAsync(manager, Sword(), attackerId: 1);
        var (second, _) = await StartAsync(manager, Sword(), attackerId: 3);

        await manager.CancelAsync(first.InteractionId, "Out of range");

        Assert.AreEqual(TargetingState.Cancelled, first.State);
        var cancelled = Published<TargetingCancelledMessage>().Single();
        Assert.AreEqual(first.InteractionId, cancelled.InteractionId);
        Assert.AreEqual("Out of range", cancelled.Reason);
        Assert.AreEqual(second.InteractionId, manager.GetActiveInteractionForDefender(DefenderId)?.InteractionId);
        Assert.IsFalse(Published<TargetingResultMessage>().Any());
    }

    [TestMethod]
    public async Task AddGameMechanics_DefaultRegistrations_RandomDiceAndOneManagerInstance()
    {
        var services = new ServiceCollection();
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddGameMechanics();
        services.AddInMemoryMessaging();
        await using var provider = services.BuildServiceProvider();

        Assert.IsInstanceOfType<RandomDiceRoller>(provider.GetRequiredService<IDiceRoller>());
        Assert.AreSame(
            provider.GetRequiredService<TargetingInteractionManager>(),
            provider.GetRequiredService<ITargetingInteractionManager>());
    }
}
