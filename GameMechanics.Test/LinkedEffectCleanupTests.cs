using System;
using System.Collections.Generic;
using System.Linq;
using Csla;
using GameMechanics.Effects;
using GameMechanics.Effects.Behaviors;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Threa.Dal.Dto;

namespace GameMechanics.Test;

/// <summary>
/// An ended sustained concentration's linked effects come off its targets (<see cref="LinkedEffectCleanup"/>, #208).
/// </summary>
[TestClass]
public class LinkedEffectCleanupTests : TestBase
{
    private IDataPortal<CharacterEdit> Characters => Services!.GetRequiredService<IDataPortal<CharacterEdit>>();
    private IChildDataPortal<EffectRecord> Effects => Services!.GetRequiredService<IChildDataPortal<EffectRecord>>();

    private CharacterEdit NewCharacter(string name)
    {
        var character = Characters.Create(42);
        character.Name = name;
        return character;
    }

    private EffectRecord AddEffect(CharacterEdit character, string name, Guid? sourceEffectId = null)
    {
        // Debuffs stack (spell buffs with no name would refuse each other)
        var effect = Effects.CreateChild(EffectType.Debuff, name, null, null, "{}");
        effect.SourceEffectId = sourceEffectId;
        character.Effects.AddEffect(effect);
        return effect;
    }

    /// <summary>A caster sustaining a concentration with <paramref name="linkedIds"/>, then breaking it.</summary>
    private (CharacterEdit Caster, Guid ConcentrationId) CasterWhoseConcentrationEnded(List<Guid> linkedIds)
    {
        var caster = NewCharacter("Mage");
        var concentration = Effects.CreateChild(EffectType.Concentration, "Sustaining Shield", null, null,
            ConcentrationBehavior.CreateSustainedConcentrationState("Shield", linkedIds, fatDrainPerRound: 0));
        caster.Effects.AddEffect(concentration);
        ConcentrationBehavior.BreakConcentration(caster);
        return (caster, concentration.Id);
    }

    [TestMethod]
    public void Apply_LinkedById_RemovedFromTargetsOnly()
    {
        InitServices();
        var ally = NewCharacter("Ally");
        var other = NewCharacter("Other");
        var shield = AddEffect(ally, "Shield");
        var unrelated = AddEffect(ally, "Blessed");
        var othersBuff = AddEffect(other, "Haste");
        var (caster, _) = CasterWhoseConcentrationEnded([shield.Id]);

        var removed = LinkedEffectCleanup.Apply(caster, [ally, other]);

        Assert.IsFalse(ally.Effects.Any(e => e.Id == shield.Id), "the linked effect is gone");
        Assert.IsTrue(ally.Effects.Any(e => e.Id == unrelated.Id), "other effects stay");
        Assert.IsTrue(other.Effects.Any(e => e.Id == othersBuff.Id));
        Assert.AreEqual(1, removed.Count);
        StringAssert.Contains(removed[0].Message, "Ally");
        CollectionAssert.AreEquivalent(new[] { caster, ally }, removed[0].Characters.ToList());
        Assert.AreEqual(0, caster.PendingLinkedEffectRemovals.Count, "carried out once");
    }

    [TestMethod]
    public void Apply_LinkedBySourceEffectId_RemovedFromEveryoneIncludingTheCaster()
    {
        InitServices();
        var ally = NewCharacter("Ally");
        var (caster, concentrationId) = CasterWhoseConcentrationEnded([]);
        var onAlly = AddEffect(ally, "Shield", sourceEffectId: concentrationId);
        var onCaster = AddEffect(caster, "Shield (self)", sourceEffectId: concentrationId);

        LinkedEffectCleanup.Apply(caster, [ally]);

        Assert.IsFalse(ally.Effects.Any(e => e.Id == onAlly.Id));
        Assert.IsFalse(caster.Effects.Any(e => e.Id == onCaster.Id));
    }

    [TestMethod]
    public void Apply_ChainedFromALinkedEffect_AlsoRemoved()
    {
        InitServices();
        var ally = NewCharacter("Ally");
        var shield = AddEffect(ally, "Shield");
        var aura = AddEffect(ally, "Shield aura", sourceEffectId: shield.Id);
        var (caster, _) = CasterWhoseConcentrationEnded([shield.Id]);

        LinkedEffectCleanup.Apply(caster, [ally]);

        Assert.AreEqual(0, ally.Effects.Count(e => e.Id == shield.Id || e.Id == aura.Id));
    }

    [TestMethod]
    public void Apply_TargetNotGiven_NothingRemovedAndNotKeptPending()
    {
        InitServices();
        var (caster, _) = CasterWhoseConcentrationEnded([Guid.NewGuid()]);

        var removed = LinkedEffectCleanup.Apply(caster, []);

        Assert.AreEqual(0, removed.Count);
        Assert.AreEqual(0, caster.PendingLinkedEffectRemovals.Count);
    }

    [TestMethod]
    public void Apply_NothingPending_ChangesNothing()
    {
        InitServices();
        var caster = NewCharacter("Mage");
        var ally = NewCharacter("Ally");
        var shield = AddEffect(ally, "Shield");

        Assert.IsFalse(LinkedEffectCleanup.HasPending(caster));
        Assert.AreEqual(0, LinkedEffectCleanup.Apply(caster, [ally]).Count);
        Assert.IsTrue(ally.Effects.Any(e => e.Id == shield.Id));
    }
}
