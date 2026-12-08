using System;
using System.Linq;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Batch;
using GameMechanics.Effects.Behaviors;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Test;

/// <summary>
/// A post-use concentration ended early gives its interruption penalty, however it ends (Rocky
/// 2026-12-08); the screens warn with <see cref="ConcentrationBehavior.InterruptionPenalty(ConcentrationState?)"/>
/// and the GM can waive it when removing the effect (single or batch).
/// </summary>
[TestClass]
public class InterruptionPenaltyTests : TestBase
{
    private const long TableStart = 100_000;
    private const int TableRound = 10;
    private const long TableNow = TableStart + TableRound * GameRules.SecondsPerRound;

    // The batch service publishes what it changed
    protected override void ConfigureAdditionalServices(IServiceCollection services)
    {
        services.AddSingleton(typeof(Microsoft.Extensions.Logging.ILogger<>), typeof(Microsoft.Extensions.Logging.Abstractions.NullLogger<>));
        GameMechanics.Messaging.InMemory.ServiceCollectionExtensions.AddInMemoryMessaging(services);
    }

    private static InterruptionDebuffConfig Penalty(int rounds) =>
        new() { Name = "Lockpicking Concentration Broken", DurationRounds = rounds, GlobalAsPenalty = -1 };

    private static string PostUseState(int penaltyRounds) =>
        ConcentrationBehavior.CreatePostUseSkillState("lockpicking", "Lockpicking", 3, interruptionDebuff: Penalty(penaltyRounds));

    [TestMethod]
    public void InterruptionPenalty_PostUseWithRounds_DescribedForTheWarning()
    {
        var penalty = ConcentrationBehavior.InterruptionPenalty(ConcentrationState.FromJson(PostUseState(2)));

        Assert.IsNotNull(penalty);
        Assert.AreEqual("Lockpicking Concentration Broken: -1 to all ability scores for 2 rounds",
            ConcentrationBehavior.DescribePenalty(penalty));
    }

    [TestMethod]
    public void InterruptionPenalty_ZeroRoundsOrNotPostUse_None()
    {
        Assert.IsNull(ConcentrationBehavior.InterruptionPenalty(ConcentrationState.FromJson(PostUseState(0))));
        Assert.IsNull(ConcentrationBehavior.InterruptionPenalty(ConcentrationState.FromJson(
            ConcentrationBehavior.CreateSustainedConcentrationState("Shield"))));
        Assert.IsNull(ConcentrationBehavior.InterruptionPenalty((ConcentrationState?)null));
    }

    [TestMethod]
    public void RemoveEffect_PenaltyWaived_NoDebuffButTheConcentrationEnds()
    {
        var provider = InitServices();
        var c = provider.GetRequiredService<IDataPortal<CharacterEdit>>().Create(42);
        var concentration = provider.GetRequiredService<IChildDataPortal<EffectRecord>>().CreateChild(
            EffectType.Concentration, "Concentrating: Lockpicking", null, null, PostUseState(2));
        c.Effects.AddEffect(concentration);

        Assert.IsTrue(c.Effects.RemoveEffect(concentration.Id, interruptionPenalty: false));

        Assert.IsFalse(ConcentrationBehavior.IsConcentrating(c));
        Assert.IsFalse(c.Effects.Any(e => e.EffectType == EffectType.Debuff), "waived");
    }

    private async Task<(Guid TableId, int CharacterId)> CharacterConcentratingAtTableAsync()
    {
        InitServices();
        var tableDal = Services!.GetRequiredService<ITableDal>();
        var table = await tableDal.SaveTableAsync(new GameTable
        {
            Id = Guid.NewGuid(), Name = "Keep", GameMasterId = 42, CreatedAt = DateTime.UtcNow,
            Theme = GameSettings.Fantasy, Status = TableStatus.Active, StartTimeSeconds = TableStart, CurrentRound = TableRound
        });
        var c = Services!.GetRequiredService<IDataPortal<CharacterEdit>>().Create(42);
        c.Name = "Picker"; // its clock is behind the table's
        c.Effects.AddEffect(Services!.GetRequiredService<IChildDataPortal<EffectRecord>>().CreateChild(
            EffectType.Concentration, "Concentrating: Lockpicking", null, null, PostUseState(2)));
        c = await c.SaveAsync();
        await tableDal.AddCharacterToTableAsync(new TableCharacter
        {
            TableId = table.Id, CharacterId = c.Id, PlayerId = 42, JoinedAt = DateTime.UtcNow
        });
        await Services!.GetRequiredService<GameMechanics.Messaging.ITimeEventPublisher>().ConnectAsync();
        return (table.Id, c.Id);
    }

    [TestMethod]
    [DataRow(true, DisplayName = "Penalty given, timed from the table's time")]
    [DataRow(false, DisplayName = "Penalty waived by the GM")]
    public async Task BatchRemoveEffects_PostUseConcentration_PenaltyAsTheGmChose(bool interruptionPenalty)
    {
        var (tableId, characterId) = await CharacterConcentratingAtTableAsync();
        var batch = ActivatorUtilities.CreateInstance<BatchActionService>(Services!);

        var result = await batch.RemoveEffectsAsync(new BatchActionRequest
        {
            TableId = tableId,
            CharacterIds = [characterId],
            ActionType = BatchActionType.EffectRemove,
            EffectNamesToRemove = ["Concentrating: Lockpicking"],
            InterruptionPenalty = interruptionPenalty
        });

        Assert.AreEqual(1, result.SuccessIds.Count, string.Join("; ", result.Errors));
        var stored = await Services!.GetRequiredService<IDataPortal<CharacterEdit>>().FetchAsync(characterId);
        Assert.IsFalse(ConcentrationBehavior.IsConcentrating(stored));
        var debuff = stored.Effects.SingleOrDefault(e => e.Name == "Lockpicking Concentration Broken");
        if (interruptionPenalty)
            Assert.AreEqual(TableNow + 2 * GameRules.SecondsPerRound, debuff?.ExpiresAtEpochSeconds);
        else
            Assert.IsNull(debuff);
    }
}
