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
using Threa.Dal.Dto;

namespace GameMechanics.Test;

/// <summary>
/// Whole combat exchanges run headless the way an NPC agent will run them (NPC_AGENT_MCP.md
/// stages 2 and 4): saved characters with equipped items, the attack built by
/// <see cref="AttackOptions"/>, the defense chosen and checked with <see cref="DefenseOptions"/>,
/// the exchange coordinated by <see cref="ITargetingInteractionManager"/> with scripted dice,
/// and the result applied by <see cref="CombatService"/> (damage, wounds, saved shield durability).
/// </summary>
[TestClass]
public class HeadlessCombatSimulationTests : TestBase
{
    private static readonly Guid TableId = Guid.NewGuid();
    private const int ShieldDurability = 50;

    private DeterministicDiceRoller _dice = new();

    public TestContext TestContext { get; set; } = null!;

    protected override void ConfigureAdditionalServices(IServiceCollection services)
    {
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddSingleton<IDiceRoller>(_dice);
        services.AddGameMechanics();
        services.AddInMemoryMessaging();
    }

    private sealed record Scenario(
        ITargetingInteractionManager Manager,
        CombatService Combat,
        ICharacterItemDal ItemDal,
        ISkillDal SkillDal,
        IItemTemplateDal TemplateDal,
        CharacterEdit Brigand,
        CharacterEdit Guard,
        CharacterItem Buckler);

    /// <summary>
    /// A Brigand (Swords skill, arming sword in the main hand) and a Guard (no Shield
    /// skill, a buckler in the off hand), both saved, with 6 AP and 10 FAT.
    /// The Shield skill is defined but the Guard hasn't learned it, so the Guard blocks
    /// at level 0 (AS = STR - 5).
    /// </summary>
    private async Task<Scenario> SetupAsync()
    {
        _dice = new DeterministicDiceRoller();
        var provider = InitServices();
        var templateDal = provider.GetRequiredService<IItemTemplateDal>();
        var itemDal = provider.GetRequiredService<ICharacterItemDal>();
        var skillDal = provider.GetRequiredService<ISkillDal>();
        var characters = provider.GetRequiredService<IDataPortal<CharacterEdit>>();

        await skillDal.SaveSkillAsync(new Skill { Id = "shield", Name = CombatService.ShieldSkillName, PrimaryAttribute = "STR" });

        var sword = await templateDal.SaveTemplateAsync(new ItemTemplate
        {
            Name = "Arming sword",
            ItemType = ItemType.Weapon,
            WeaponType = WeaponType.Sword,
            EquipmentSlot = EquipmentSlot.MainHand,
            RelatedSkill = "Swords",
            DamageClass = 1,
            DamageType = "Cutting",
            SVModifier = 2,
            IsActive = true
        });
        var buckler = await templateDal.SaveTemplateAsync(new ItemTemplate
        {
            Name = "Buckler",
            ItemType = ItemType.Shield,
            EquipmentSlot = EquipmentSlot.OffHand,
            ArmorAbsorption = """{"Cutting": 3}""",
            HasDurability = true,
            MaxDurability = ShieldDurability,
            IsActive = true
        });

        var brigand = characters.Create(42);
        brigand.Name = "Brigand";
        brigand.IsNpc = true;
        await brigand.Skills.AddSkillAsync("Swords",
            provider.GetRequiredService<IDataPortal<Reference.SkillList>>(),
            provider.GetRequiredService<IChildDataPortal<SkillEdit>>());
        brigand = await brigand.SaveAsync();

        var guard = characters.Create(42);
        guard.Name = "Guard";
        guard = await guard.SaveAsync();

        foreach (var c in new[] { brigand, guard })
        {
            c.ActionPoints.Available = 6;
            c.Fatigue.Value = 10;
        }

        var swordItem = await itemDal.AddItemAsync(new CharacterItem
        {
            Id = Guid.NewGuid(), ItemTemplateId = sword.Id, OwnerCharacterId = brigand.Id, StackSize = 1
        });
        await itemDal.EquipItemAsync(swordItem.Id, [EquipmentSlot.MainHand]);
        var bucklerItem = await itemDal.AddItemAsync(new CharacterItem
        {
            Id = Guid.NewGuid(), ItemTemplateId = buckler.Id, OwnerCharacterId = guard.Id, StackSize = 1,
            CurrentDurability = ShieldDurability
        });
        await itemDal.EquipItemAsync(bucklerItem.Id, [EquipmentSlot.OffHand]);

        return new Scenario(
            provider.GetRequiredService<ITargetingInteractionManager>(),
            provider.GetRequiredService<CombatService>(),
            itemDal, skillDal, templateDal, brigand, guard, bucklerItem);
    }

    /// <summary>
    /// The Brigand attacks with the arming sword (no Physicality check, to keep the dice
    /// short) and pays for it; the attack is confirmed and waits for the defender.
    /// </summary>
    private static async Task<(TargetingInteraction Interaction, TargetingAttackerData Attack)> BrigandAttacksAsync(Scenario s)
    {
        var options = await AttackOptions.ForCharacterAsync(s.Brigand, s.ItemDal, s.TemplateDal, s.SkillDal);
        var attack = options.BuildMelee(options.FindMeleeWeapon("Arming sword"), new AttackChoices { UsePhysicality = false });

        var (interaction, _) = await s.Manager.StartInteractionAsync(
            TableId, s.Brigand.Id, s.Brigand.Name, s.Guard.Id, s.Guard.Name, attack);
        s.Combat.PayAttackCost(s.Brigand, attack);
        await s.Manager.ConfirmAttackerAsync(interaction.InteractionId);
        return (interaction, attack);
    }

    /// <summary>
    /// The Guard blocks with the buckler: the choice is checked, the equipment attached,
    /// the cost paid, and confirming resolves the exchange.
    /// </summary>
    private static async Task<DefenseOptions> GuardBlocksAsync(Scenario s, TargetingInteraction interaction)
    {
        var options = await DefenseOptions.ForCharacterAsync(s.Guard, s.ItemDal, s.SkillDal);
        var choices = new DefenseChoices { DefenseType = DefenseType.ShieldBlock };
        Assert.IsNull(options.Validate(choices, TargetingActionType.MeleeAttack));

        var defense = options.Build(choices);
        await s.Combat.AttachDefenderEquipmentAsync(s.Guard, defense);
        Assert.IsTrue(s.Combat.PayDefenseCost(s.Guard, defense));
        await s.Manager.UpdateDefenderDataAsync(interaction.InteractionId, defense, isConfirmed: true);
        return options;
    }

    private void Log(string title, TargetingResolutionData resolution, HitOutcome hit)
    {
        TestContext.WriteLine($"--- {title} ---");
        TestContext.WriteLine(resolution.DefenderDetails ?? "");
        TestContext.WriteLine($"Applied: {hit.FatigueDamage} FAT, {hit.VitalityDamage} VIT, {hit.Wounds} wound(s)");
        foreach (var change in hit.DurabilityChanges)
            TestContext.WriteLine($"Durability: {change}");
    }

    [TestMethod]
    public async Task SwordVsShieldBlock_BlockSucceeds_ShieldAbsorbsAndLosesDurability()
    {
        var s = await SetupAsync();
        var defense = DefenseOptions.For(s.Guard, [], await s.SkillDal.GetAllSkillsAsync());
        int shieldAS = SkillEdit.GetAttributeBase(s.Guard, "STR") - 5;
        Assert.AreEqual(shieldAS, defense.ShieldAS, "The Guard hasn't learned Shield: level 0");

        var (interaction, attack) = await BrigandAttacksAsync(s);
        Assert.AreEqual(TargetingState.AttackerConfirmed, interaction.State);
        int passiveTV = defense.DodgeAS - 1;

        // Script the dice: attack roll for SV 2 against the passive TV; shield roll for RV 2
        // (+1 absorption); hit location d24 = 10 (torso); damage roll 6.
        _dice.Queue4dFPlusResults(2 + passiveTV - attack.SkillAS, 10 - shieldAS).QueueDiceRolls(10, 6);
        var options = await GuardBlocksAsync(s, interaction);
        CollectionAssert.Contains(options.GetAvailable(TargetingActionType.MeleeAttack).ToList(), DefenseType.ShieldBlock);

        Assert.AreEqual(TargetingState.Resolved, interaction.State);
        var resolution = interaction.Resolution!;
        Assert.IsTrue(resolution.IsHit);
        Assert.AreEqual(passiveTV, resolution.DefenderTV, "A shield block leaves the attack against the passive TV");
        Assert.AreEqual(2, resolution.SuccessValue);
        Assert.IsTrue(resolution.ShieldBlockSucceeded);
        Assert.AreEqual(2, resolution.ShieldBlockRV);
        var step = resolution.AbsorptionSteps.Single();
        Assert.IsTrue(step.IsShield);
        Assert.AreEqual(s.Buckler.Id.ToString(), step.ItemId);
        Assert.AreEqual(4, step.TotalAbsorbed, "Buckler 3 + 1 for the block's RV 2");
        Assert.AreEqual(0, resolution.DamageByType.Single().PenetratingSV, "SV 2 + sword 2 = 4 Cutting, all absorbed");
        Assert.AreEqual(2, resolution.FATDamage, "Absorbed to exactly 0 still deals the SV 0 minimum (6 / 3)");

        var hit = await s.Combat.ApplyHitAsync(s.Guard, interaction);
        Log("Shield block succeeds", resolution, hit);

        Assert.IsTrue(hit.Applied);
        Assert.AreEqual(2, s.Guard.Fatigue.PendingDamage);
        Assert.AreEqual(0, s.Guard.Vitality.PendingDamage);
        Assert.AreEqual(0, hit.Wounds);
        Assert.AreEqual(ShieldDurability - 4, (await s.ItemDal.GetItemAsync(s.Buckler.Id))!.CurrentDurability,
            "The buckler loses the 4 it absorbed, saved to the item");
        Assert.AreEqual(6 - 1, s.Brigand.ActionPoints.Available, "Attack: 1 AP + 1 FAT");
        Assert.AreEqual(10 - 1, s.Brigand.Fatigue.Value);
        Assert.AreEqual(6 - 1, s.Guard.ActionPoints.Available, "Shield block: 1 AP + 1 FAT");
        Assert.AreEqual(10 - 1, s.Guard.Fatigue.Value);
    }

    [TestMethod]
    public async Task SwordVsShieldBlock_BlockFails_FullDamageAndShieldUntouched()
    {
        var s = await SetupAsync();
        var defense = DefenseOptions.For(s.Guard, [], await s.SkillDal.GetAllSkillsAsync());
        var (interaction, attack) = await BrigandAttacksAsync(s);

        // Same hit (SV 2), but the shield roll gives RV -3
        _dice.Queue4dFPlusResults(2 + defense.DodgeAS - 1 - attack.SkillAS, 5 - defense.ShieldAS).QueueDiceRolls(10, 4);
        await GuardBlocksAsync(s, interaction);

        var resolution = interaction.Resolution!;
        Assert.IsTrue(resolution.IsHit);
        Assert.IsFalse(resolution.ShieldBlockSucceeded);
        Assert.AreEqual(-3, resolution.ShieldBlockRV);
        Assert.AreEqual(0, resolution.AbsorptionSteps.Count);
        Assert.AreEqual(4, resolution.DamageByType.Single().PenetratingSV);

        var hit = await s.Combat.ApplyHitAsync(s.Guard, interaction);
        Log("Shield block fails", resolution, hit);

        Assert.IsTrue(resolution.FATDamage > 2, "More than the blocked hit's minimum");
        Assert.AreEqual(resolution.FATDamage, s.Guard.Fatigue.PendingDamage);
        Assert.AreEqual(resolution.VITDamage, s.Guard.Vitality.PendingDamage);
        Assert.AreEqual(0, hit.DurabilityChanges.Count);
        Assert.AreEqual(ShieldDurability, (await s.ItemDal.GetItemAsync(s.Buckler.Id))!.CurrentDurability);
        Assert.AreEqual(6 - 1, s.Guard.ActionPoints.Available, "A failed block still costs");
    }
}
