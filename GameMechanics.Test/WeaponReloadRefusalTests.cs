using System;
using Csla;
using GameMechanics.Combat;
using GameMechanics.Effects.Behaviors;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Threa.Dal.Dto;

namespace GameMechanics.Test;

/// <summary>
/// Who may reload or unload now (<see cref="WeaponReloadService.ReloadRefusal"/> /
/// <see cref="WeaponReloadService.UnloadRefusal"/>), in and out of combat: a character who can't act
/// (dead, passed out) is refused everywhere, and out of combat - where loading costs nothing and
/// breaks nothing - an action that takes concentration is refused while another concentration runs
/// rather than silently ending it (and being refused by the one-concentration rule).
/// </summary>
[TestClass]
public class WeaponReloadRefusalTests : TestBase
{
    [TestInitialize]
    public void Initialize() => InitServices();

    private static RangedWeaponInfo Weapon(int loaded = 0, int capacity = 15, bool loose = false) => new()
    {
        ItemId = Guid.NewGuid(),
        Name = "Pistol",
        AcceptedAmmoType = "9mm",
        LoadedAmmo = loaded,
        Capacity = capacity,
        ReloadType = loose ? "SingleRound" : "Magazine",
        AcceptsLooseAmmo = loose
    };

    private static AmmoSourceInfo Magazine(int rounds) =>
        new() { ItemId = Guid.NewGuid(), Name = "Magazine", AmmoType = "9mm", CurrentAmmo = rounds, Capacity = 15 };

    private static AmmoSourceInfo Loose(int rounds) =>
        new() { ItemId = Guid.NewGuid(), Name = "Rounds", AmmoType = "9mm", CurrentAmmo = rounds, IsLooseAmmo = true };

    /// <summary>A character that can act (FAT and VIT above the refuses), named for the messages.</summary>
    private CharacterEdit ActableCharacter(string name = "Brigand")
    {
        var character = Services!.GetRequiredService<IDataPortal<CharacterEdit>>().Create(42);
        character.Name = name;
        character.Fatigue.Value = 10;
        character.Vitality.Value = 10;
        return character;
    }

    /// <summary>Puts a concentration effect on the character, as a mana gathering or a reload would.</summary>
    private void Concentrate(CharacterEdit character)
    {
        var effect = Services!.GetRequiredService<IChildDataPortal<EffectRecord>>().CreateChild(
            EffectType.Concentration, "Gathering mana", null, null,
            ConcentrationBehavior.CreateWeaponReloadState(Guid.NewGuid(), Guid.NewGuid(), 3, true, "9mm", "Pistol"));
        Assert.IsTrue(character.Effects.AddEffect(effect), "the test character starts with no concentration");
    }

    // ---- Finding 2: a character who can't act is refused, in and out of combat ----

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void ReloadRefusal_CannotAct_RefusedEvenOutOfCombat(bool inCombat)
    {
        var character = ActableCharacter();
        character.DiedAtGameTime = 1;

        var refusal = WeaponReloadService.ReloadRefusal(character, Weapon(), Magazine(15), new ActionCost(1, 1), inCombat);

        Assert.IsNotNull(refusal, "a dead character can't reload, in or out of combat");
        StringAssert.Contains(refusal, "dead");
        StringAssert.Contains(refusal, "can't reload");
    }

    [TestMethod]
    public void UnloadRefusal_PassedOut_RefusedOutOfCombat()
    {
        var character = ActableCharacter();
        character.IsPassedOut = true;
        character.Fatigue.Value = 10;
        character.Vitality.Value = 10;

        var refusal = WeaponReloadService.UnloadRefusal(character, Weapon(loaded: 5), 5, new ActionCost(1, 1), inCombat: false);

        Assert.IsNotNull(refusal, "a passed-out character can't unload, out of combat too");
        StringAssert.Contains(refusal, "passed out");
        StringAssert.Contains(refusal, "can't unload");
    }

    [TestMethod]
    public void ReloadRefusal_CanActOutOfCombat_NotRefusedForActingNorPaying()
    {
        // Out of combat loading is free: a character with no AP at all can still reload (the
        // AP/FAT payment check is the one thing combat adds)
        var character = ActableCharacter();
        character.ActionPoints.Available = 0;

        Assert.IsNull(WeaponReloadService.ReloadRefusal(character, Weapon(), Magazine(15), new ActionCost(1, 1), inCombat: false));
    }

    // ---- Finding 1: out of combat, a concentration action is refused while one runs ----

    [TestMethod]
    public void ReloadRefusal_AlreadyConcentrating_OutOfCombat_LooseReloadRefused()
    {
        var character = ActableCharacter();
        Concentrate(character);

        // More than one loose round takes concentration
        var refusal = WeaponReloadService.ReloadRefusal(character, Weapon(loose: true), Loose(10), new ActionCost(1, 1), inCombat: false);

        Assert.IsNotNull(refusal, "a reload that takes concentration can't start while one already runs");
        StringAssert.Contains(refusal, "already concentrating");
    }

    [TestMethod]
    public void UnloadRefusal_AlreadyConcentrating_OutOfCombat_Refused()
    {
        var character = ActableCharacter();
        Concentrate(character);

        // More than one round out takes concentration
        var refusal = WeaponReloadService.UnloadRefusal(character, Weapon(loaded: 5), 5, new ActionCost(1, 1), inCombat: false);

        Assert.IsNotNull(refusal, "an unload that takes concentration can't start while one already runs");
        StringAssert.Contains(refusal, "already concentrating");
    }

    [TestMethod]
    public void ReloadRefusal_MagazineSwapOutOfCombat_WhileConcentrating_Allowed()
    {
        // A magazine swap is immediate (no concentration), so it doesn't collide with one running
        var character = ActableCharacter();
        Concentrate(character);

        Assert.IsNull(WeaponReloadService.ReloadRefusal(character, Weapon(), Magazine(15), new ActionCost(1, 1), inCombat: false),
            "an immediate reload doesn't take concentration, so it isn't refused");
    }

    [TestMethod]
    public void ReloadRefusal_AlreadyConcentrating_InCombat_NotRefusedForConcentrating()
    {
        // In combat the reload is an action that ends the concentration already running, so it isn't
        // refused for concentrating (the payment check still applies)
        var character = ActableCharacter();
        character.ActionPoints.Available = 5;
        Concentrate(character);

        var refusal = WeaponReloadService.ReloadRefusal(character, Weapon(loose: true), Loose(10), new ActionCost(1, 1), inCombat: true);

        Assert.IsNull(refusal, "in combat the reload ends the concentration rather than colliding with it");
    }
}
