using System.Threading.Tasks;
using Csla;
using GameMechanics.Powers;
using GameMechanics.Skills;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Test;

/// <summary>
/// design/POWERS.md "Built (stage 6)": the chain delivery's settings on <see cref="PowerSettingsEdit"/> and their
/// rules, the DTO round-trip of an area's shape and a chain's jumps and jump distance, and what the cast screen
/// says they reach.
/// </summary>
[TestClass]
public class PowerChainSettingsTests : TestBase
{
    protected override void ConfigureAdditionalServices(IServiceCollection services)
    {
        services.AddGameMechanics();
    }

    private IDataPortal<SkillDefinitionEdit> Skills => Services!.GetRequiredService<IDataPortal<SkillDefinitionEdit>>();

    private async Task<SkillDefinitionEdit> NewSpellAsync(string id)
    {
        InitServices(seedData: false);
        var skill = await Skills.CreateAsync();
        skill.Id = id;
        skill.Name = "Chain Dart";
        skill.PrimaryAttribute = "INT";
        skill.Category = SkillCategory.Spell;
        return skill;
    }

    private static string Broken(Csla.Core.BusinessBase target) => target.BrokenRulesCollection.ToString();

    // === The chain's rules ===

    [TestMethod]
    public async Task Rules_ChainWithBadJumpsOrNoJumpDistance_Refused()
    {
        var skill = await NewSpellAsync("chain-rules");
        var power = skill.Power;

        power.Delivery = PowerDeliveryKind.Chain;
        StringAssert.Contains(Broken(power), "A chain jumps to 1 to 20 more targets.");
        StringAssert.Contains(Broken(power), "A chain needs how far one jump reaches, in meters.");

        power.ChainJumps = 3;
        StringAssert.Contains(Broken(power), "A chain needs how far one jump reaches, in meters.");
        Assert.IsFalse(power.IsValid, "the jump still has no distance");

        power.ChainMeters = 10;
        Assert.IsTrue(power.IsValid, Broken(power));

        power.ChainJumps = GameRules.MaxChainJumps + 1;
        StringAssert.Contains(Broken(power), "A chain jumps to 1 to 20 more targets.");
        power.ChainJumps = 0;
        StringAssert.Contains(Broken(power), "A chain jumps to 1 to 20 more targets.");

        // Decision 52, as an area's size: past the reach, a jump is a ritual
        power.ChainJumps = 3;
        power.ChainMeters = Map.MapRange.Meters(GameRules.MaxPowerRangeValue) + 1;
        StringAssert.Contains(Broken(power), "ritual");
        power.ChainMeters = Map.MapRange.Meters(GameRules.MaxPowerRangeValue);
        Assert.IsTrue(power.IsValid, Broken(power));

        // The chain's range is its first target's: a range past the reach is the range rule's, not the chain's
        power.Delivery = PowerDeliveryKind.Other;
        Assert.IsTrue(power.IsValid, Broken(power));
    }

    // === The DTO round-trip ===

    [TestMethod]
    public async Task Save_AreaWithAShape_KeepsTheShape()
    {
        var skill = await NewSpellAsync("area-shape");
        var power = skill.Power;
        power.Delivery = PowerDeliveryKind.Area;
        power.Range = 3;
        power.AreaShape = PowerAreaShape.Line;
        power.AreaMeters = 6;
        Assert.IsTrue(skill.IsSavable, Broken(skill) + Broken(power));

        skill = await skill.SaveAsync();

        var stored = await Services!.GetRequiredService<ISkillDal>().GetSkillAsync("area-shape");
        Assert.AreEqual(PowerAreaShape.Line, stored!.Power!.Delivery.AreaShape);
        Assert.AreEqual(PowerAreaShape.Line, (await Skills.FetchAsync("area-shape")).Power.AreaShape);
    }

    [TestMethod]
    public async Task Save_Chain_KeepsJumpsAndJumpDistance()
    {
        var skill = await NewSpellAsync("chain-round-trip");
        var power = skill.Power;
        power.Delivery = PowerDeliveryKind.Chain;
        power.Range = 3;
        power.ChainJumps = 3;
        power.ChainMeters = 10;
        Assert.IsTrue(skill.IsSavable, Broken(skill) + Broken(power));

        skill = await skill.SaveAsync();

        var stored = await Services!.GetRequiredService<ISkillDal>().GetSkillAsync("chain-round-trip");
        Assert.AreEqual(3, stored!.Power!.Delivery.ChainJumps);
        Assert.AreEqual(10, stored.Power.Delivery.ChainMeters);
        var loaded = await Skills.FetchAsync("chain-round-trip");
        Assert.AreEqual(3, loaded.Power.ChainJumps);
        Assert.AreEqual(10, loaded.Power.ChainMeters);
    }

    [TestMethod]
    public async Task Save_ChainSwitchedToSomeoneElse_DropsTheChainFields()
    {
        var skill = await NewSpellAsync("chain-drop");
        skill.Power.Delivery = PowerDeliveryKind.Chain;
        skill.Power.Range = 3;
        skill.Power.ChainJumps = 3;
        skill.Power.ChainMeters = 10;
        Assert.IsTrue(skill.IsSavable, Broken(skill) + Broken(skill.Power));
        skill = await skill.SaveAsync();

        skill.Power.Delivery = PowerDeliveryKind.Other;
        skill = await skill.SaveAsync();

        var stored = await Services!.GetRequiredService<ISkillDal>().GetSkillAsync("chain-drop");
        Assert.AreEqual(PowerDeliveryKind.Other, stored!.Power!.Delivery.Kind);
        Assert.AreEqual(0, stored.Power.Delivery.ChainJumps);
        Assert.IsNull(stored.Power.Delivery.ChainMeters);
    }

    // === What the cast screen says ===

    [TestMethod]
    public void DescribeReach_Area_SaysTheShapesSizeAndWhere()
    {
        var area = new PowerSettings { Delivery = new PowerDelivery { Kind = PowerDeliveryKind.Area, Range = 3, AreaMeters = 4 } };
        Assert.AreEqual("an area 8 m across at Range 3", PowerCasting.DescribeReach(area));

        area.Delivery.Range = 0;
        Assert.AreEqual("an area 8 m across within reach", PowerCasting.DescribeReach(area));

        area.Delivery.Range = 3;
        area.Delivery.AreaShape = PowerAreaShape.Cone;
        area.Delivery.AreaMeters = 12;
        Assert.AreEqual("a cone 12 m long", PowerCasting.DescribeReach(area));

        area.Delivery.AreaShape = PowerAreaShape.Line;
        Assert.AreEqual("a line 12 m long", PowerCasting.DescribeReach(area));
    }

    [TestMethod]
    public void DescribeReach_Chain_SaysTheJumpsAndTheFirstsRange()
    {
        var chain = new PowerSettings
        {
            Delivery = new PowerDelivery { Kind = PowerDeliveryKind.Chain, Range = 3, ChainJumps = 3, ChainMeters = 10 }
        };
        Assert.AreEqual("a chain of up to 4 targets, 10 m a jump, the first at Range 3", PowerCasting.DescribeReach(chain));

        chain.Delivery.Range = 0;
        Assert.AreEqual("a chain of up to 4 targets, 10 m a jump, the first by touch", PowerCasting.DescribeReach(chain));
    }
}
