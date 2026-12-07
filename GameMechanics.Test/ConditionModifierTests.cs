using Csla;
using GameMechanics.Effects;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Threa.Dal.Dto;

namespace GameMechanics.Test;

/// <summary>
/// A condition's built-in rule and the GM's effect-form settings stack (Rocky 2026-12-06;
/// design/EFFECTS_SYSTEM.md "Conditions").
/// </summary>
[TestClass]
public class ConditionModifierTests : TestBase
{
  private (CharacterEdit Character, IChildDataPortal<EffectRecord> Effects) NewCharacter()
  {
    var provider = InitServices();
    var character = provider.GetRequiredService<IDataPortal<CharacterEdit>>().Create(42);
    character.CurrentGameTimeSeconds = 1000;
    return (character, provider.GetRequiredService<IChildDataPortal<EffectRecord>>());
  }

  private static void AddCondition(CharacterEdit c, IChildDataPortal<EffectRecord> portal, string name, EffectState state) =>
    Assert.IsTrue(c.Effects.AddEffect(portal.CreateChild(EffectType.Condition, name, (string?)null, (long?)30,
      state.Serialize(), c.CurrentGameTimeSeconds)));

  [TestMethod]
  public void ConditionBehavior_BlindedTemplate_BuiltInAndTemplatePenaltiesStack()
  {
    var (c, portal) = NewCharacter();

    // The "Blinded" template: -6 to every AS
    AddCondition(c, portal, "Blinded", new EffectState { ASModifier = -6 });

    Assert.AreEqual(-10, c.Effects.GetAbilityScoreModifier("Perception", "ITT", 10), "built-in -4 and the template's -6");
    Assert.AreEqual(-6, c.Effects.GetAbilityScoreModifier("Swords", "DEX", 10), "the built-in -4 is perception and ranged only");
  }

  [TestMethod]
  public void ConditionBehavior_GmCondition_AttributeSkillAndPerRoundSettingsApply()
  {
    var (c, portal) = NewCharacter();
    var vitDamage = c.Vitality.PendingDamage;

    AddCondition(c, portal, "Frightened", new EffectState
    {
      AttributeModifiers = new() { ["WIL"] = -1 },
      SkillModifiers = new() { ["Swords"] = -2 },
      VitDamagePerTick = 1
    });
    c.Effects.EndOfRound(1003);

    Assert.AreEqual(-1, c.Effects.GetAttributeModifier("WIL", 10));
    Assert.AreEqual(-2, c.Effects.GetAbilityScoreModifier("Swords", "DEX", 10));
    Assert.AreEqual(vitDamage + 1, c.Vitality.PendingDamage);
  }

  [TestMethod]
  public void ConditionBehavior_StunnedTemplate_HoldsFatAtZeroAndAppliesItsPenalty()
  {
    var (c, portal) = NewCharacter();

    // The "Stunned" template: -4 to every AS
    AddCondition(c, portal, "Stunned", new EffectState { ASModifier = -4 });

    Assert.AreEqual(0, c.Fatigue.Value, "the built-in rule");
    Assert.AreEqual(-4, c.Effects.GetAbilityScoreModifier("Dodge", "DEX", 10), "and the template's penalty");
  }
}
