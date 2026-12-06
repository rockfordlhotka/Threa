using System;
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
using Threa.Dal;

namespace GameMechanics.Test;

/// <summary>
/// The defender's side of a targeted exchange done on the stored defender (the GM table's NPCs):
/// paying, refunding and applying the hit each load and save in one unit of work, so a save made
/// since the page loaded its copy (round processing, an NPC agent) isn't refused or overwritten.
/// </summary>
[TestClass]
public class TargetedDefenseServiceTests : TestBase
{
    private static readonly Guid TableId = Guid.NewGuid();
    private DeterministicDiceRoller _dice = new();

    protected override void ConfigureAdditionalServices(IServiceCollection services)
    {
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddSingleton<IDiceRoller>(_dice);
        services.AddGameMechanics();
        services.AddInMemoryMessaging();
    }

    private IDataPortal<CharacterEdit> Characters => Services!.GetRequiredService<IDataPortal<CharacterEdit>>();
    private TargetedDefenseService Defense => Services!.GetRequiredService<TargetedDefenseService>();

    /// <summary>A stored NPC with 6 AP and 10 FAT.</summary>
    private async Task<int> NpcAsync()
    {
        var npc = Characters.Create(42);
        npc.Name = "Brigand";
        npc.IsNpc = true;
        npc = await npc.SaveAsync();
        var dal = Services!.GetRequiredService<ICharacterDal>();
        var dto = await dal.GetCharacterAsync(npc.Id);
        dto.ActionPointMax = 10;
        dto.ActionPointAvailable = 6;
        dto.FatValue = 10;
        await dal.SaveCharacterAsync(dto);
        return npc.Id;
    }

    /// <summary>Someone else saves the NPC (round processing, an agent): its AP is now 5.</summary>
    private async Task SavedElsewhereAsync(int npcId)
    {
        var other = await Characters.FetchAsync(npcId);
        other.ActionPoints.Available = 5;
        _ = await other.SaveAsync();
    }

    private static TargetingDefenderData Dodge() => new()
    {
        DefenseType = DefenseType.Dodge,
        DodgeAS = 9,
        DefenseCostType = ActionCostType.OneAPOneFat
    };

    [TestMethod]
    public async Task LockInAsync_NpcSavedSincePageLoadedIt_PaysOnTheStoredNpc()
    {
        _dice = new DeterministicDiceRoller();
        InitServices(seedData: false);
        var npcId = await NpcAsync();
        var pageCopy = await Characters.FetchAsync(npcId);
        await SavedElsewhereAsync(npcId);

        // What the page did before: pay on its copy and save it, which the save in between makes stale
        Services!.GetRequiredService<CombatService>().PayDefenseCost(pageCopy, Dodge());
        var stale = await Assert.ThrowsExactlyAsync<DataPortalException>(() => pageCopy.SaveAsync());
        Assert.IsInstanceOfType<ConcurrencyException>(stale.BusinessException);

        var lockIn = await Defense.LockInAsync(npcId, Dodge());

        Assert.IsNull(lockIn.Refusal);
        Assert.IsTrue(lockIn.Paid);
        var stored = await Characters.FetchAsync(npcId);
        Assert.AreEqual(5 - 1, stored.ActionPoints.Available, "Paid from the stored 5 AP, not the page's 6");
        Assert.AreEqual(10 - 1, stored.Fatigue.Value);
        Assert.AreEqual(stored.Version, lockIn.Defender.Version, "Returns the saved NPC");
    }

    [TestMethod]
    public async Task LockInAsync_StoredNpcCannotPay_RefusesAndChargesNothing()
    {
        _dice = new DeterministicDiceRoller();
        InitServices(seedData: false);
        var npcId = await NpcAsync();
        var drained = await Characters.FetchAsync(npcId);
        drained.ActionPoints.Available = 0;
        drained = await drained.SaveAsync();
        var data = Dodge();
        data.IsDefenseless = true; // (attaching the equipment sets it from the NPC: alive, so false)

        var lockIn = await Defense.LockInAsync(npcId, data);

        Assert.AreEqual("Not enough AP or FAT left for this defense.", lockIn.Refusal);
        Assert.IsFalse(lockIn.Paid);
        Assert.IsTrue(data.IsDefenseless, "A refused defense attaches nothing");
        var stored = await Characters.FetchAsync(npcId);
        Assert.AreEqual(drained.Version, stored.Version, "Not saved");
        Assert.AreEqual(10, stored.Fatigue.Value);
    }

    [TestMethod]
    public async Task LockInAsync_PassiveDefense_ChargesNothingAndAttachesEquipment()
    {
        _dice = new DeterministicDiceRoller();
        InitServices(seedData: false);
        var npcId = await NpcAsync();
        var before = await Characters.FetchAsync(npcId);
        var data = new TargetingDefenderData { DefenseType = DefenseType.Passive, DodgeAS = 9, IsDefenseless = true };

        var lockIn = await Defense.LockInAsync(npcId, data);

        Assert.IsNull(lockIn.Refusal);
        Assert.IsFalse(lockIn.Paid);
        Assert.IsFalse(data.IsDefenseless, "The NPC's equipment and state are attached for damage resolution");
        Assert.AreEqual(before.Version, (await Characters.FetchAsync(npcId)).Version, "Nothing to save");
    }

    [TestMethod]
    public async Task RefundAsync_NpcSavedSinceLockIn_GivesTheCostBackOnTheStoredNpc()
    {
        _dice = new DeterministicDiceRoller();
        InitServices(seedData: false);
        var npcId = await NpcAsync();
        var data = Dodge();
        await Defense.LockInAsync(npcId, data);
        var other = await Characters.FetchAsync(npcId);
        other.Notes = "saved by round processing";
        _ = await other.SaveAsync();

        var refunded = await Defense.RefundAsync(npcId, data);

        var stored = await Characters.FetchAsync(npcId);
        Assert.AreEqual(6, stored.ActionPoints.Available);
        Assert.AreEqual(10, stored.Fatigue.Value);
        Assert.AreEqual("saved by round processing", stored.Notes, "The other save is kept");
        Assert.AreEqual(stored.Version, refunded.Version);
    }

    [TestMethod]
    public async Task ApplyHitAsync_NpcSavedSincePageLoadedIt_AppliesTheHitToTheStoredNpc()
    {
        // Attack 4dF+ = 0, hit location d24 = 10 (torso), SV 4 damage 1d10 = 7 -> 7 FAT, 4 VIT, 1 wound
        _dice = new DeterministicDiceRoller().Queue4dFPlusResults(0).QueueDiceRolls(10, 7);
        var provider = InitServices(seedData: false);
        var npcId = await NpcAsync();
        await SavedElsewhereAsync(npcId);

        var subscriber = provider.GetRequiredService<ITimeEventSubscriber>();
        await subscriber.ConnectAsync();
        await subscriber.SubscribeAsync();
        var manager = provider.GetRequiredService<ITargetingInteractionManager>();
        var (interaction, _) = await manager.StartInteractionAsync(TableId, 999, "Ligo", npcId, "Brigand",
            new TargetingAttackerData
            {
                ActionType = TargetingActionType.MeleeAttack, SkillAS = 12, WeaponName = "Sword",
                WeaponDamageClass = 1, ActionCostType = ActionCostType.OneAPOneFat
            });
        await manager.ConfirmAttackerAsync(interaction.InteractionId);
        var defense = new TargetingDefenderData { DefenseType = DefenseType.Passive, DodgeAS = 9 };
        await Defense.LockInAsync(npcId, defense);
        await manager.UpdateDefenderDataAsync(interaction.InteractionId, defense, isConfirmed: true);
        Assert.AreEqual(TargetingState.Resolved, interaction.State);

        var accepted = await Defense.ApplyHitAsync(interaction);

        Assert.IsTrue(accepted.Outcome.Applied);
        var stored = await Characters.FetchAsync(npcId);
        Assert.AreEqual(7, stored.Fatigue.PendingDamage);
        Assert.AreEqual(4, stored.Vitality.PendingDamage);
        Assert.AreEqual(1, stored.Effects.Count(e => e.EffectType == Threa.Dal.Dto.EffectType.Wound));
        Assert.AreEqual(5, stored.ActionPoints.Available, "Built on the other save");
        Assert.AreEqual(stored.Version, accepted.Defender.Version);
    }
}
