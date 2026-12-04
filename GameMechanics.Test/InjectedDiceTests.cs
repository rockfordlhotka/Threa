using System.Linq;
using Csla;
using GameMechanics.Combat.Effects;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Threa.Dal.Dto;

namespace GameMechanics.Test;

/// <summary>
/// Business objects and services roll with the injected <see cref="IDiceRoller"/> (the static, not
/// thread-safe Dice class is gone): a new character's attributes, a reroll, and an on-hit effect's
/// trigger chance.
/// </summary>
[TestClass]
public class InjectedDiceTests : TestBase
{
    private DeterministicDiceRoller _dice = new();

    protected override void ConfigureAdditionalServices(IServiceCollection services)
    {
        services.AddSingleton<IDiceRoller>(_ => _dice);
        services.AddGameMechanics();
    }

    [TestMethod]
    public void NewCharacter_AttributesRolledWithTheInjectedDice()
    {
        // STR is the first attribute: 4dF of +1, +1, 0, -1 = +1
        _dice = new DeterministicDiceRoller().QueueFudgeRolls(1, 1, 0, -1);
        var provider = InitServices();

        var character = provider.GetRequiredService<IDataPortal<CharacterEdit>>().Create(42);

        Assert.AreEqual(11, character.AttributeList.First().BaseValue);
        Assert.IsTrue(character.AttributeList.Skip(1).All(a => a.BaseValue == 10), "The rest roll 0 (the default)");
    }

    [TestMethod]
    public void RerollAttributes_UsesTheDiceGiven()
    {
        var provider = InitServices();
        var character = provider.GetRequiredService<IDataPortal<CharacterEdit>>().Create(42);

        character.AttributeList.RerollAttributes(new DeterministicDiceRoller().SetDefaults(fudgeResult: -1));

        Assert.IsTrue(character.AttributeList.All(a => a.BaseValue == 6), "10 + 4 x -1");
    }

    [TestMethod]
    [DataRow(500, true, DisplayName = "Rolled at the chance: triggers")]
    [DataRow(501, false, DisplayName = "Rolled over it: doesn't")]
    public void ApplyGrant_TriggerChance_RolledWithTheInjectedDice(int roll, bool applied)
    {
        _dice = new DeterministicDiceRoller().QueueDiceRolls(roll);
        var provider = InitServices();
        var target = provider.GetRequiredService<IDataPortal<CharacterEdit>>().Create(42);
        var grant = new AttackEffectGrant
        {
            EffectName = "Poison", EffectType = EffectType.Debuff, DurationRounds = 2, TriggerChance = 0.5
        };

        provider.GetRequiredService<AttackEffectService>().ApplyGrant(grant, target, "Dagger");

        Assert.AreEqual(applied, target.Effects.Any(e => e.Name == "Poison"));
    }
}
