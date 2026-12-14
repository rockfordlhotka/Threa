using System;
using System.Linq;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Powers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Test;

/// <summary>
/// A character's power pools (design/POWERS.md "Pools", stage 2a): one per school whose mana skill it has, its max
/// the skill's level, saved with the character; full until the character first plays, empty after for a skill
/// learned later (only gathering brings mana back, decision 48).
/// </summary>
[TestClass]
public class PowerPoolTests : TestBase
{
    private static readonly string Fire = PowerPools.Mana("fire");

    private IDataPortal<CharacterEdit> Characters => Services!.GetRequiredService<IDataPortal<CharacterEdit>>();

    /// <summary>A saved and fetched character with Fire Mana at <paramref name="level"/>.</summary>
    private async Task<CharacterEdit> MageAsync(int level, bool firstPlayed = false)
    {
        InitServices(seedData: false);
        var character = Characters.Create(42);
        character.Name = "Alia";
        if (firstPlayed)
            character.RecordEvent(CharacterEventKind.FirstPlayed, 0, "Joined the Keep");
        var skill = await character.Skills.AddSkillAsync("Fire Mana", Services!.GetRequiredService<IDataPortal<Reference.SkillList>>(),
            Services!.GetRequiredService<IChildDataPortal<SkillEdit>>());
        skill.Level = level;
        character = await character.SaveAsync();
        return await Characters.FetchAsync(character.Id);
    }

    [TestMethod]
    public async Task Pools_NewCharacterWithAManaSkill_OnePoolFullAtTheSkillsLevel()
    {
        var mage = await MageAsync(3);

        var pool = mage.Pools.Single();
        Assert.AreEqual(Fire, pool.Kind);
        Assert.AreEqual("fire", pool.SchoolId);
        Assert.AreEqual("Fire Mana", pool.Name);
        Assert.AreEqual((3, 3), (pool.Current, pool.Max));
    }

    [TestMethod]
    public async Task Pools_ManaSkillLearnedAfterFirstPlaying_StartsEmpty()
    {
        var mage = await MageAsync(3, firstPlayed: true);

        Assert.AreEqual((0, 3), (mage.Pool(Fire)!.Current, mage.Pool(Fire)!.Max));
    }

    [TestMethod]
    public async Task Pools_NoManaSkill_None()
    {
        InitServices(seedData: false);
        var character = Characters.Create(42);
        character.Name = "Brom";
        character = await Characters.FetchAsync((await character.SaveAsync()).Id);

        Assert.AreEqual(0, character.Pools.Count);
        Assert.IsNull(character.Pool(Fire));
    }

    [TestMethod]
    public async Task SpendFromPool_EnoughThenTooMuch_SpendsThenRefuses()
    {
        var mage = await MageAsync(4);

        mage.SpendFromPool(Fire, 3);

        Assert.AreEqual(1, mage.Pool(Fire)!.Current);
        StringAssert.Contains(mage.PoolSpendRefusal(Fire, 2), "only 1 in Fire Mana");
        Assert.ThrowsExactly<InvalidOperationException>(() => mage.SpendFromPool(Fire, 2));
        Assert.AreEqual(1, mage.Pool(Fire)!.Current, "a refused spend takes nothing");
        StringAssert.Contains(mage.PoolSpendRefusal(PowerPools.Mana("water"), 1), "no water mana pool");
    }

    [TestMethod]
    public async Task RestorePool_PastTheMax_StopsAtItAndSaysHowMuchWentIn()
    {
        var mage = await MageAsync(4);
        mage.SpendFromPool(Fire, 3);

        Assert.AreEqual(3, mage.RestorePool(Fire, 10));
        Assert.AreEqual(4, mage.Pool(Fire)!.Current);
        Assert.AreEqual(0, mage.RestorePool(PowerPools.Mana("water"), 2), "no pool: nothing goes in");
    }

    [TestMethod]
    public async Task Pools_SkillLowered_CurrentNeverAboveTheNewMax()
    {
        var mage = await MageAsync(4);

        mage.Skills.Single(s => s.Name == "Fire Mana").Level = 2;

        Assert.AreEqual((2, 2), (mage.Pool(Fire)!.Current, mage.Pool(Fire)!.Max));
        mage = await mage.SaveAsync();
        Assert.AreEqual(2, (await Characters.FetchAsync(mage.Id)).Pool(Fire)!.Current);
    }

    [TestMethod]
    public async Task Pools_SpentThenSaved_KeptThroughTheSaveAndTheFetch()
    {
        var mage = await MageAsync(5);
        mage.SpendFromPool(Fire, 2);

        mage = await mage.SaveAsync();
        Assert.AreEqual(3, mage.Pool(Fire)!.Current, "the clone the save returns");
        Assert.AreEqual(3, (await Characters.FetchAsync(mage.Id)).Pool(Fire)!.Current);
        var stored = await Services!.GetRequiredService<ICharacterDal>().GetCharacterAsync(mage.Id);
        Assert.AreEqual(3, stored.Pools.Single(p => p.Kind == Fire).Current);
        Assert.AreEqual("fire-mana", stored.Pools.Single().MaxSkillId);
    }

    [TestMethod]
    public async Task SetPool_PastTheMax_SetToTheMax()
    {
        var mage = await MageAsync(3);

        mage.SetPool(Fire, 0);
        Assert.AreEqual(0, mage.Pool(Fire)!.Current);
        mage.SetPool(Fire, 99);
        Assert.AreEqual(3, mage.Pool(Fire)!.Current);
        Assert.ThrowsExactly<InvalidOperationException>(() => mage.SetPool(PowerPools.Mana("water"), 1));
    }
}
