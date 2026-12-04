using GameMechanics.Combat;
using GameMechanics.Effects.Behaviors;
using GameMechanics.Items;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Threa.Dal.Dto;

namespace GameMechanics.Test;

/// <summary>
/// The item editor's plain words for an item effect: when it happens, worded for the item, and
/// what it does.
/// </summary>
[TestClass]
public class ItemEffectSummaryTests
{
    [TestMethod]
    [DataRow(ItemEffectTrigger.OnAttackWith, ItemType.Weapon, "When attacking with it")]
    [DataRow(ItemEffectTrigger.OnAttackWith, ItemType.Ammunition, "When fired")]
    [DataRow(ItemEffectTrigger.OnAttackWith, ItemType.Jewelry, "When the wearer attacks")]
    [DataRow(ItemEffectTrigger.OnCritical, ItemType.Weapon, "On a critical hit with it")]
    [DataRow(ItemEffectTrigger.WhilePossessed, ItemType.Weapon, "While carried")]
    public void When_ItemKind_WordedForIt(ItemEffectTrigger trigger, ItemType itemType, string expected) =>
        Assert.AreEqual(expected, ItemEffectSummary.When(trigger, itemType));

    [TestMethod]
    public void Triggers_ForAmmunition_StartWithWhenFired()
    {
        var triggers = ItemEffectSummary.Triggers(ItemType.Ammunition);

        Assert.AreEqual(ItemEffectTrigger.OnAttackWith, triggers[0]);
        CollectionAssert.DoesNotContain(triggers.ToList(), ItemEffectTrigger.WhileEquipped);
        CollectionAssert.DoesNotContain(ItemEffectSummary.Triggers(ItemType.Weapon).ToList(), ItemEffectTrigger.OnHitWhileWearing);
    }

    private static string State(int bonus = 0, BonusDamageCondition? condition = null, params BuffModifier[] modifiers)
    {
        var state = new ItemEffectState { BonusDamage = bonus, BonusDamageType = bonus > 0 ? DamageType.Energy : null, BonusDamageCondition = condition };
        state.Modifiers.AddRange(modifiers);
        return state.Serialize();
    }

    private static readonly BuffModifier StrMinusOne = new() { Type = BuffModifierType.Attribute, Target = "STR", Value = -1 };

    [TestMethod]
    public void WhatItDoes_AttackWithExtraDamageAndATargetEffect()
    {
        var text = ItemEffectSummary.WhatItDoes(ItemEffectTrigger.OnAttackWith, "Venom", EffectType.ItemEffect, 3,
            State(2, BonusDamageCondition.Penetrates, StrMinusOne), false, false, 0);

        Assert.AreEqual("+2 Energy damage (if the weapon gets through); target: Venom (STR -1) for 3 rounds", text);
    }

    [TestMethod]
    public void WhatItDoes_AttackersEffect_SaysAttacker()
    {
        var state = new ItemEffectState { AppliesToAttacker = true, BonusDamage = 2, BonusDamageType = DamageType.Energy, BonusDamageCondition = BonusDamageCondition.Always };
        state.Modifiers.Add(new BuffModifier { Type = BuffModifierType.Attribute, Target = "STR", Value = 1 });

        var text = ItemEffectSummary.WhatItDoes(ItemEffectTrigger.OnAttackWith, "Blood Rush", EffectType.ItemEffect, 2,
            state.Serialize(), false, false, 0);

        Assert.AreEqual("+2 Energy damage (always); attacker: Blood Rush (STR +1) for 2 rounds", text);
    }

    [TestMethod]
    public void WhatItDoes_AttackWithExtraDamageOnly()
    {
        var text = ItemEffectSummary.WhatItDoes(ItemEffectTrigger.OnAttackWith, "Flame", EffectType.ItemEffect, null,
            State(2, BonusDamageCondition.Always), false, false, 0);

        Assert.AreEqual("+2 Energy damage (always)", text);
    }

    [TestMethod]
    public void WhatItDoes_WornCursedAndSwitchable()
    {
        var text = ItemEffectSummary.WhatItDoes(ItemEffectTrigger.WhileEquipped, "Grip", EffectType.ItemEffect, null,
            State(0, null, new BuffModifier { Type = BuffModifierType.Attribute, Target = "STR", Value = 1 }), true, true, 1);

        Assert.AreEqual("Wearer: STR +1 · cursed · switchable (1 AP)", text);
    }

    [TestMethod]
    public void WhatItDoes_Nothing_SaysSo()
    {
        Assert.AreEqual("Does nothing yet",
            ItemEffectSummary.WhatItDoes(ItemEffectTrigger.OnAttackWith, "Blank", EffectType.ItemEffect, null, null, false, false, 0));
    }
}
