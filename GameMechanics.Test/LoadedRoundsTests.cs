using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Combat;
using GameMechanics.Effects;
using GameMechanics.Effects.Behaviors;
using GameMechanics.Messaging;
using GameMechanics.Messaging.InMemory;
using GameMechanics.Time;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Test;

/// <summary>
/// Loaded rounds remember which kind they are (design/RANGED_WEAPONS_SCIFI.md "Mixed Rounds"):
/// the runs in <see cref="LoadedRounds"/>, the states that carry them, the lookup a shot and a
/// reload make of them, and the moves that record or return a kind.
/// </summary>
[TestClass]
public class LoadedRoundsTests : TestBase
{
    protected override void ConfigureAdditionalServices(IServiceCollection services)
    {
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddGameMechanics();
        services.AddInMemoryMessaging();
    }

    #region The runs themselves

    [TestMethod]
    public void Normalize_TooManyRounds_DropsFromTheTop()
    {
        // Bird shot under slugs; the count only holds 4: the top round goes
        var runs = new List<LoadedRun> { new(5, 2), new(7, 3) };

        var result = LoadedRounds.Normalize(runs, 4);

        CollectionAssert.AreEqual(new[] { new LoadedRun(5, 2), new LoadedRun(7, 2) }, result);
        CollectionAssert.AreEqual(new[] { new LoadedRun(5, 2), new LoadedRun(7, 3) }, runs,
            "the list passed in is never changed");
    }

    [TestMethod]
    public void Normalize_TooFewRounds_AddsAnUnknownRunAtTheBottom()
    {
        var result = LoadedRounds.Normalize([new LoadedRun(7, 3)], 5);

        CollectionAssert.AreEqual(new[] { new LoadedRun(0, 2), new LoadedRun(7, 3) }, result);
    }

    [TestMethod]
    public void Normalize_NoRuns_EverythingIsTheCountOrNothing()
    {
        CollectionAssert.AreEqual(Array.Empty<LoadedRun>(), LoadedRounds.Normalize(null, 0));
        CollectionAssert.AreEqual(Array.Empty<LoadedRun>(), LoadedRounds.Normalize([new LoadedRun(7, 3)], 0));
        CollectionAssert.AreEqual(new[] { new LoadedRun(0, 5) }, LoadedRounds.Normalize(null, 5));
    }

    [TestMethod]
    public void Normalize_MergesNeighbouringRuns()
    {
        var result = LoadedRounds.Normalize([new LoadedRun(0, 2), new LoadedRun(0, 3)], 5);

        CollectionAssert.AreEqual(new[] { new LoadedRun(0, 5) }, result);
    }

    [TestMethod]
    public void Add_PutsAddedOnTopAndMergesNeighbours()
    {
        var result = LoadedRounds.Add([new LoadedRun(5, 2)], [new LoadedRun(5, 3), new LoadedRun(7, 1)]);

        CollectionAssert.AreEqual(new[] { new LoadedRun(5, 5), new LoadedRun(7, 1) }, result);
    }

    [TestMethod]
    public void Add_KeepsTheAddedOrder()
    {
        var result = LoadedRounds.Add([new LoadedRun(5, 2)], [new LoadedRun(7, 1), new LoadedRun(8, 4)]);

        CollectionAssert.AreEqual(new[] { new LoadedRun(5, 2), new LoadedRun(7, 1), new LoadedRun(8, 4) }, result);
    }

    [TestMethod]
    public void Top_TakesTheTopRoundsBottomToTop()
    {
        var runs = new List<LoadedRun> { new(5, 2), new(7, 3) };

        CollectionAssert.AreEqual(new[] { new LoadedRun(5, 1), new LoadedRun(7, 3) }, LoadedRounds.Top(runs, 4));
        CollectionAssert.AreEqual(new[] { new LoadedRun(7, 1) }, LoadedRounds.Top(runs, 1));
        CollectionAssert.AreEqual(runs, LoadedRounds.Top(runs, 10));
        CollectionAssert.AreEqual(Array.Empty<LoadedRun>(), LoadedRounds.Top(runs, 0));
        CollectionAssert.AreEqual(new[] { new LoadedRun(5, 2), new LoadedRun(7, 3) }, runs,
            "the list passed in is never changed");
    }

    [TestMethod]
    public void Describe_TopFirstWithUnmarkedRuns()
    {
        var runs = new List<LoadedRun> { new(0, 2), new(5, 3) };
        string? NameOf(int id) => id == 5 ? "12 gauge slug" : null;

        Assert.AreEqual("3 12 gauge slug, 2 unmarked", LoadedRounds.Describe(runs, NameOf));
        Assert.IsNull(LoadedRounds.Describe([new LoadedRun(0, 3)], NameOf),
            "no run has a known name: the screens show the type as before");
        Assert.IsNull(LoadedRounds.Describe([], NameOf));
    }

    [TestMethod]
    public void Find_KnownTemplateFirstThenTheType()
    {
        var bird = new ItemTemplate { Id = 5, Name = "Bird shot", CustomProperties = BirdShotJson };
        var slug = new ItemTemplate { Id = 7, Name = "12 gauge slug", CustomProperties = SlugJson };
        var box = new ItemTemplate { Id = 9, Name = "Shotgun boxes", CustomProperties = "{\"isAmmunition\":true,\"ammoType\":\"12 gauge\",\"isContainer\":true}" };
        var templates = new[] { bird, slug, box };

        Assert.AreEqual(slug, LoadedRounds.Find(templates, 7, "12 gauge"));
        Assert.AreEqual(slug, LoadedRounds.Find(templates, 7, null), "a known id counts with no type loaded");
        Assert.AreEqual(bird, LoadedRounds.Find(templates, 0, "12 gauge"), "an unknown run: the first of the type");
        Assert.AreEqual(bird, LoadedRounds.Find(templates, 99, "12 gauge"), "a template that is gone: by type");
        Assert.IsNull(LoadedRounds.Find(templates, 9, null), "a container is not ammunition");
        Assert.IsNull(LoadedRounds.Find([box], 0, "12 gauge"));
        Assert.IsNull(LoadedRounds.Find(templates, 99, ""), "no id and no type");
        Assert.IsNull(LoadedRounds.Find(templates, 0, null));
    }

    private const string BirdShotJson =
        "{\"isAmmunition\":true,\"ammoType\":\"12 gauge\",\"damageModifier\":2,\"onHitEffect\":{\"effectName\":\"Bird shot sting\"}}";
    private const string SlugJson =
        "{\"isAmmunition\":true,\"ammoType\":\"12 gauge\",\"damageModifier\":7,\"onHitEffect\":{\"effectName\":\"Slug slam\"}}";

    #endregion

    #region The states that carry them

    [TestMethod]
    public void WeaponAmmoState_AddAndTakeRounds_KeepTheCountAndTheTopKind()
    {
        var state = new WeaponAmmoState { LoadedAmmo = 2, LoadedAmmoType = "12 gauge", Rounds = [new LoadedRun(5, 2)] };

        state.AddRounds(7, 3);
        Assert.AreEqual(5, state.LoadedAmmo);
        CollectionAssert.AreEqual(new[] { new LoadedRun(5, 2), new LoadedRun(7, 3) }, state.Rounds!);
        Assert.AreEqual(7, state.NextTemplateId);

        var taken = state.TakeRounds(3);
        CollectionAssert.AreEqual(new[] { new LoadedRun(7, 3) }, taken);
        Assert.AreEqual(2, state.LoadedAmmo);
        CollectionAssert.AreEqual(new[] { new LoadedRun(5, 2) }, state.Rounds!);
    }

    [TestMethod]
    public void WeaponAmmoState_TakeRounds_TakesFromTheTopAcrossRuns()
    {
        var state = new WeaponAmmoState { LoadedAmmo = 5, Rounds = [new LoadedRun(5, 2), new LoadedRun(7, 3)] };

        var taken = state.TakeRounds(4);

        CollectionAssert.AreEqual(new[] { new LoadedRun(5, 1), new LoadedRun(7, 3) }, taken);
        Assert.AreEqual(1, state.LoadedAmmo);
        CollectionAssert.AreEqual(new[] { new LoadedRun(5, 1) }, state.Rounds!);
    }

    [TestMethod]
    public void AmmoContainerState_SetCount_UpAndDownAddsAndTakesTheTopKind()
    {
        var state = new AmmoContainerState
        {
            LoadedAmmo = 3, MaxCapacity = 12, AmmoType = "12 gauge", Rounds = [new LoadedRun(7, 3)]
        };

        state.SetCount(5);
        Assert.AreEqual(5, state.LoadedAmmo);
        CollectionAssert.AreEqual(new[] { new LoadedRun(7, 5) }, state.Rounds!, "added rounds are the kind on top");

        state.SetCount(2);
        Assert.AreEqual(2, state.LoadedAmmo);
        CollectionAssert.AreEqual(new[] { new LoadedRun(7, 2) }, state.Rounds!);
    }

    [TestMethod]
    public void AmmoContainerState_SetCount_EmptyContainerAddsAnUnknownKind()
    {
        var state = new AmmoContainerState { MaxCapacity = 12 };

        state.SetCount(4);
        Assert.AreEqual(4, state.LoadedAmmo);
        CollectionAssert.AreEqual(new[] { new LoadedRun(0, 4) }, state.Rounds!);
        Assert.AreEqual(0, state.NextTemplateId, "a magazine the GM grants full stays unknown");

        state.SetCount(0);
        Assert.AreEqual(0, state.LoadedAmmo);
        Assert.IsNull(state.Rounds);
    }

    [TestMethod]
    public void WeaponAmmoState_MergeIntoCustomProperties_WritesNormalizedRoundsAndKeepsOtherKeys()
    {
        var state = new WeaponAmmoState
        {
            LoadedAmmo = 4, LoadedAmmoType = "12 gauge", Rounds = [new LoadedRun(7, 3), new LoadedRun(5, 2)]
        };

        var json = WeaponAmmoState.MergeIntoCustomProperties("{\"capacity\":8,\"isRangedWeapon\":true}", state);
        var doc = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json)!;

        Assert.IsTrue(doc.ContainsKey("capacity"), "unrelated keys stay");
        Assert.IsTrue(doc.ContainsKey("isRangedWeapon"));
        Assert.AreEqual(4, doc["loadedAmmo"].GetInt32());
        CollectionAssert.AreEqual(new[] { new LoadedRun(7, 3), new LoadedRun(5, 1) },
            JsonSerializer.Deserialize<List<LoadedRun>>(doc["rounds"].GetRawText())!,
            "the rounds are normalized against the count");
        var read = WeaponAmmoState.FromJson(json);
        Assert.AreEqual(4, read.LoadedAmmo, "the stored count stays the truth");
        Assert.AreEqual(5, read.NextTemplateId, "the bird shot is what is left on top");
    }

    [TestMethod]
    public void WeaponAmmoState_MergeIntoCustomProperties_LeavesTheKeyOutWhenEveryRunIsUnknown()
    {
        var state = new WeaponAmmoState { LoadedAmmo = 3, Rounds = [new LoadedRun(0, 3)] };

        var json = WeaponAmmoState.MergeIntoCustomProperties("{\"rounds\":[{\"templateId\":7,\"count\":3}],\"capacity\":8}", state);
        var doc = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json)!;

        Assert.IsFalse(doc.ContainsKey("rounds"), "an old key is taken out too");
        Assert.IsTrue(doc.ContainsKey("capacity"));

        var empty = WeaponAmmoState.MergeIntoCustomProperties("{\"capacity\":8}",
            new WeaponAmmoState { LoadedAmmo = 3 });
        Assert.IsFalse(JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(empty)!.ContainsKey("rounds"));
    }

    [TestMethod]
    public void AmmoContainerState_MergeIntoCustomProperties_RoundTripKeepsTheRounds()
    {
        var state = new AmmoContainerState
        {
            LoadedAmmo = 3, MaxCapacity = 12, AmmoType = "12 gauge", Rounds = [new LoadedRun(7, 3)]
        };

        var json = AmmoContainerState.MergeIntoCustomProperties("{\"burnSeconds\":30}", state);
        var doc = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json)!;

        Assert.IsTrue(doc.ContainsKey("burnSeconds"), "unrelated keys stay");
        var read = AmmoContainerState.FromJson(json);
        Assert.AreEqual(3, read.LoadedAmmo);
        Assert.AreEqual(12, read.MaxCapacity);
        CollectionAssert.AreEqual(new[] { new LoadedRun(7, 3) }, read.Rounds!);
        Assert.AreEqual(7, read.NextTemplateId);
    }

    [TestMethod]
    public void WeaponAmmoState_FromJson_OldJsonWithoutRounds_StillReads()
    {
        var state = WeaponAmmoState.FromJson("{\"loadedAmmo\":5,\"loadedAmmoType\":\"9mm\"}");

        Assert.AreEqual(5, state.LoadedAmmo);
        Assert.AreEqual("9mm", state.LoadedAmmoType);
        Assert.IsNull(state.Rounds);
        Assert.AreEqual(0, state.NextTemplateId);
        Assert.AreEqual(0, state.CurrentRounds.Single().TemplateId, "the old rounds are an unknown kind");

        var container = AmmoContainerState.FromJson("{\"loadedAmmo\":5,\"maxCapacity\":12,\"ammoType\":\"9mm\"}");
        Assert.AreEqual(5, container.LoadedAmmo);
        Assert.IsNull(container.Rounds);
        Assert.AreEqual(0, container.NextTemplateId);
    }

    [TestMethod]
    public void WeaponAmmoState_ToJson_WritesTheNormalizedRoundsAndNoComputedProperties()
    {
        var state = new WeaponAmmoState
        {
            LoadedAmmo = 4, LoadedAmmoType = "12 gauge", Rounds = [new LoadedRun(7, 3), new LoadedRun(5, 2)]
        };

        var doc = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(state.ToJson())!;

        Assert.AreEqual(4, doc["loadedAmmo"].GetInt32());
        CollectionAssert.AreEqual(new[] { new LoadedRun(7, 3), new LoadedRun(5, 1) },
            JsonSerializer.Deserialize<List<LoadedRun>>(doc["rounds"].GetRawText())!);
        Assert.IsFalse(doc.ContainsKey("currentRounds"), "computed properties are not written");
        Assert.IsFalse(doc.ContainsKey("nextTemplateId"));

        var unknown = new WeaponAmmoState { LoadedAmmo = 3, Rounds = [new LoadedRun(0, 3)] };
        Assert.IsFalse(JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(unknown.ToJson())!
            .ContainsKey("rounds"));
    }

    #endregion

    #region A shot reads the kind on top

    [TestMethod]
    public async Task AttackOptions_TwoTemplatesOfOneType_TheLoadedKindDecides()
    {
        var c = await CreateFighterAsync();
        var (shotgun, bird, slug) = await SaveShotgunAndAmmoAsync();
        var weapon = await EquippedAsync(shotgun, EquipmentSlot.MainHand,
            WeaponAmmoState.MergeIntoCustomProperties(null, new WeaponAmmoState
            {
                LoadedAmmo = 3, LoadedAmmoType = "12 gauge", Rounds = [new LoadedRun(slug.Id, 3)]
            }));

        var options = await AttackOptions.ForCharacterAsync(c, ItemDal, TemplateDal, SkillDal, [weapon]);
        var data = options.Build(TargetingActionType.RangedAttack);

        Assert.AreEqual(7, data.AmmoDamageModifier, "the slug on top, not the bird shot of the same type");
        CollectionAssert.AreEqual(new[] { "Slug slam" },
            data.CarriedOnHitGrants.Where(g => g.FromLoadedAmmo).Select(g => g.Grant.EffectName).ToArray(),
            "the slug's on-hit effect, not the bird shot's");
        Assert.AreEqual("12 gauge slug", options.RangedWeapons.Single().LoadedRoundName);
        Assert.AreEqual("3 12 gauge slug", options.RangedWeapons.Single().LoadedContents);
    }

    [TestMethod]
    public async Task AttackOptions_KnownIdWithoutAType_StillCounts()
    {
        var c = await CreateFighterAsync();
        var (shotgun, _, slug) = await SaveShotgunAndAmmoAsync();
        var weapon = await EquippedAsync(shotgun, EquipmentSlot.MainHand,
            $"{{\"loadedAmmo\":3,\"rounds\":[{{\"templateId\":{slug.Id},\"count\":3}}]}}");

        var options = await AttackOptions.ForCharacterAsync(c, ItemDal, TemplateDal, SkillDal, [weapon]);

        Assert.AreEqual(7, options.RangedWeapons.Single().AmmoDamageModifier,
            "a known template id counts even when LoadedAmmoType is empty");
    }

    [TestMethod]
    public async Task AttackOptions_SlugsOnTopOfBirdShot_FiresTheSlugsThenTheBirdShot()
    {
        var c = await CreateFighterAsync();
        var (shotgun, bird, slug) = await SaveShotgunAndAmmoAsync();
        var loaded = await EquippedAsync(shotgun, EquipmentSlot.MainHand,
            WeaponAmmoState.MergeIntoCustomProperties(null, new WeaponAmmoState
            {
                LoadedAmmo = 5, LoadedAmmoType = "12 gauge",
                Rounds = [new LoadedRun(bird.Id, 3), new LoadedRun(slug.Id, 2)]
            }));
        // Firing only lowers the count (CombatService.RecordAmmoAsync): the normalization takes the
        // slugs off the top and the bird shot is what is left
        var afterSlugs = await EquippedAsync(shotgun, EquipmentSlot.MainHand,
            WeaponAmmoState.MergeIntoCustomProperties(null, new WeaponAmmoState
            {
                LoadedAmmo = 3, LoadedAmmoType = "12 gauge",
                Rounds = [new LoadedRun(bird.Id, 3), new LoadedRun(slug.Id, 2)]
            }));

        var before = await AttackOptions.ForCharacterAsync(c, ItemDal, TemplateDal, SkillDal, [loaded]);
        var after = await AttackOptions.ForCharacterAsync(c, ItemDal, TemplateDal, SkillDal, [afterSlugs]);

        Assert.AreEqual(7, before.RangedWeapons.Single().AmmoDamageModifier, "the slugs on top");
        Assert.AreEqual(2, after.RangedWeapons.Single().AmmoDamageModifier, "after the slugs, the bird shot");
        Assert.AreEqual(3, after.RangedWeapons.Single().LoadedAmmo, "two of the five rounds are fired");
    }

    [TestMethod]
    public async Task AttackOptions_OldDataWithoutAKind_ReadsTheFirstOfTheType()
    {
        var c = await CreateFighterAsync();
        var (shotgun, _, _) = await SaveShotgunAndAmmoAsync();
        var weapon = await EquippedAsync(shotgun, EquipmentSlot.MainHand,
            "{\"loadedAmmo\":3,\"loadedAmmoType\":\"12 gauge\"}");

        var options = await AttackOptions.ForCharacterAsync(c, ItemDal, TemplateDal, SkillDal, [weapon]);
        var data = options.Build(TargetingActionType.RangedAttack);

        Assert.AreEqual(2, data.AmmoDamageModifier, "bird shot was created first");
        CollectionAssert.AreEqual(new[] { "Bird shot sting" },
            data.CarriedOnHitGrants.Where(g => g.FromLoadedAmmo).Select(g => g.Grant.EffectName).ToArray());
    }

    #endregion

    #region Loading records the kind

    [TestMethod]
    public async Task Reload_OneLooseSlug_RecordsTheSlug()
    {
        InitServices();
        var setup = await ArmShotgunAsync(slugStackRounds: 1);
        var service = Services!.GetRequiredService<WeaponReloadService>();
        var weapon = new RangedWeaponInfo
        {
            ItemId = setup.Shotgun.Id, Name = "Shotgun", Capacity = 8, AcceptedAmmoType = "12 gauge",
            AcceptsLooseAmmo = true, ReloadType = "SingleRound"
        };
        var source = new AmmoSourceInfo
        {
            ItemId = setup.SlugStack.Id, Name = "12 gauge slug", AmmoType = "12 gauge",
            CurrentAmmo = 1, IsLooseAmmo = true
        };

        var outcome = await service.ReloadAsync(setup.Character, weapon, source, default, inCombat: false);

        Assert.IsFalse(outcome.Concentrating, "one loose round loads at once");
        await service.MoveAmmoAsync(setup.Character, outcome);

        var state = WeaponAmmoState.FromJson((await ItemDal.GetItemAsync(setup.Shotgun.Id))!.CustomProperties);
        Assert.AreEqual(1, state.LoadedAmmo);
        Assert.AreEqual(setup.SlugTemplate.Id, state.NextTemplateId, "the round loaded is the slug's kind");
        Assert.IsFalse((await ItemDal.GetCharacterItemsAsync(setup.Character.Id)).Any(i => i.Id == setup.SlugStack!.Id),
            "the loose stack is used up");
    }

    [TestMethod]
    public async Task AdvanceRounds_LooseSlugsLoadedByConcentration_RecordsTheSlug()
    {
        InitServices();
        var tableId = await AddTableAsync();
        var hunter = await AddCharacterAsync(tableId, "Hunter");
        var setup = await ArmShotgunAsync(hunter, slugStackRounds: 12);

        hunter = await FetchAsync(hunter.Id);
        hunter.Effects.AddEffect(Services!.GetRequiredService<IChildDataPortal<EffectRecord>>().CreateChild(
            EffectType.Concentration, "Reloading Shotgun", null, null,
            ConcentrationBehavior.CreateWeaponReloadState(setup.Shotgun.Id, setup.SlugStack.Id, 3,
                isLooseAmmo: true, ammoType: "12 gauge", weaponName: "Shotgun")));
        _ = await hunter.SaveAsync();

        var result = await Services!.GetRequiredService<TimeAdvancementService>().AdvanceRoundsAsync(tableId, 1);

        Assert.AreEqual(0, result.Errors.Count, string.Join("; ", result.Errors));
        var state = WeaponAmmoState.FromJson((await ItemDal.GetItemAsync(setup.Shotgun.Id))!.CustomProperties);
        Assert.AreEqual(3, state.LoadedAmmo);
        Assert.AreEqual(setup.SlugTemplate.Id, state.NextTemplateId, "the rounds loaded are the slug's kind");
        Assert.AreEqual(9, (await ItemDal.GetItemAsync(setup.SlugStack.Id))!.StackSize);
    }

    [TestMethod]
    public async Task AdvanceRounds_SlugsFromLooseStackToMagazineToWeapon_KeepsTheKind()
    {
        InitServices();
        var tableId = await AddTableAsync();
        var hunter = await AddCharacterAsync(tableId, "Hunter");
        var setup = await ArmShotgunAsync(hunter, slugStackRounds: 12);
        var templates = Services!.GetRequiredService<IItemTemplateDal>();
        var magazineTemplate = await templates.SaveTemplateAsync(new ItemTemplate
        {
            Name = "12 gauge magazine", ItemType = ItemType.AmmoContainer, IsActive = true,
            CustomProperties = "{\"ammoType\":\"12 gauge\",\"capacity\":8}"
        });
        var magazine = await ItemDal.AddItemAsync(new CharacterItem
        {
            Id = Guid.NewGuid(), ItemTemplateId = magazineTemplate.Id, OwnerCharacterId = hunter.Id, StackSize = 1
        });

        // Loose slugs into the magazine
        hunter = await FetchAsync(hunter.Id);
        hunter.Effects.AddEffect(Services!.GetRequiredService<IChildDataPortal<EffectRecord>>().CreateChild(
            EffectType.Concentration, "Reloading magazine", null, null,
            ConcentrationBehavior.CreateAmmoContainerReloadState(magazine.Id, setup.SlugStack.Id, 3, "Magazine", "12 gauge")));
        _ = await hunter.SaveAsync();
        var first = await Services!.GetRequiredService<TimeAdvancementService>().AdvanceRoundsAsync(tableId, 1);
        Assert.AreEqual(0, first.Errors.Count, string.Join("; ", first.Errors));

        var magazineState = AmmoContainerState.FromJson((await ItemDal.GetItemAsync(magazine.Id))!.CustomProperties);
        Assert.AreEqual(3, magazineState.LoadedAmmo);
        Assert.AreEqual(setup.SlugTemplate.Id, magazineState.NextTemplateId, "the magazine knows the slugs");

        // The magazine into the weapon
        hunter = await FetchAsync(hunter.Id);
        hunter.Effects.AddEffect(Services!.GetRequiredService<IChildDataPortal<EffectRecord>>().CreateChild(
            EffectType.Concentration, "Reloading Shotgun", null, null,
            ConcentrationBehavior.CreateWeaponReloadState(setup.Shotgun.Id, magazine.Id, 3,
                isLooseAmmo: false, ammoType: "12 gauge", weaponName: "Shotgun")));
        _ = await hunter.SaveAsync();
        var second = await Services!.GetRequiredService<TimeAdvancementService>().AdvanceRoundsAsync(tableId, 1);
        Assert.AreEqual(0, second.Errors.Count, string.Join("; ", second.Errors));

        var weaponState = WeaponAmmoState.FromJson((await ItemDal.GetItemAsync(setup.Shotgun.Id))!.CustomProperties);
        Assert.AreEqual(3, weaponState.LoadedAmmo);
        Assert.AreEqual(magazine.Id, weaponState.LoadedMagazineId);
        CollectionAssert.AreEqual(magazineState.CurrentRounds.ToList(), weaponState.Rounds ?? [],
            "the weapon takes the magazine's runs as they are");
        Assert.AreEqual(setup.SlugTemplate.Id, weaponState.NextTemplateId, "the slugs are still on top");
    }

    #endregion

    #region Unloading gives the same kind back

    [TestMethod]
    public async Task AdvanceRounds_MixedRoundsUnloaded_EachKindGoesToItsOwnStack()
    {
        InitServices();
        var tableId = await AddTableAsync();
        var hunter = await AddCharacterAsync(tableId, "Hunter");
        var setup0 = await ArmShotgunAsync(hunter);
        // Bird shot under slugs; unloading takes the slugs first (last in, first out)
        await ReWeaponAsync(setup0.Shotgun.Id, hunter.Id, 5,
            [new LoadedRun(setup0.BirdTemplate.Id, 2), new LoadedRun(setup0.SlugTemplate.Id, 3)]);
        var birdStack = await ItemDal.AddItemAsync(new CharacterItem
        {
            Id = Guid.NewGuid(), ItemTemplateId = setup0.BirdTemplate.Id, OwnerCharacterId = hunter.Id, StackSize = 4
        });

        hunter = await FetchAsync(hunter.Id);
        hunter.Effects.AddEffect(Services!.GetRequiredService<IChildDataPortal<EffectRecord>>().CreateChild(
            EffectType.Concentration, "Unloading Shotgun", null, null,
            ConcentrationBehavior.CreateWeaponUnloadState(setup0.Shotgun.Id, hunter.Id, 5, "Shotgun", "12 gauge")));
        _ = await hunter.SaveAsync();

        var result = await Services!.GetRequiredService<TimeAdvancementService>().AdvanceRoundsAsync(tableId, 1);

        Assert.AreEqual(0, result.Errors.Count, string.Join("; ", result.Errors));
        var state = WeaponAmmoState.FromJson((await ItemDal.GetItemAsync(setup0.Shotgun.Id))!.CustomProperties);
        Assert.AreEqual(0, state.LoadedAmmo);
        Assert.IsNull(state.Rounds);
        Assert.AreEqual(6, (await ItemDal.GetItemAsync(birdStack.Id))!.StackSize, "the bird shot joins its stack");
        var slugs = (await ItemDal.GetCharacterItemsAsync(hunter.Id)).Single(i => i.ItemTemplateId == setup0.SlugTemplate.Id);
        Assert.AreEqual(3, slugs.StackSize, "the slugs get a new stack of their template");
    }

    [TestMethod]
    public async Task AdvanceRounds_OneRoundUnloaded_ReturnsTheTopKind()
    {
        InitServices();
        var tableId = await AddTableAsync();
        var hunter = await AddCharacterAsync(tableId, "Hunter");
        var setup = await ArmShotgunAsync(hunter);
        // Bird shot under slugs: one round comes off the top, the slugs
        await ReWeaponAsync(setup.Shotgun.Id, hunter.Id, 5,
            [new LoadedRun(setup.BirdTemplate.Id, 2), new LoadedRun(setup.SlugTemplate.Id, 3)]);
        var birdStack = await ItemDal.AddItemAsync(new CharacterItem
        {
            Id = Guid.NewGuid(), ItemTemplateId = setup.BirdTemplate.Id, OwnerCharacterId = hunter.Id, StackSize = 4
        });
        var slugStack = await ItemDal.AddItemAsync(new CharacterItem
        {
            Id = Guid.NewGuid(), ItemTemplateId = setup.SlugTemplate.Id, OwnerCharacterId = hunter.Id, StackSize = 2
        });

        hunter = await FetchAsync(hunter.Id);
        hunter.Effects.AddEffect(Services!.GetRequiredService<IChildDataPortal<EffectRecord>>().CreateChild(
            EffectType.Concentration, "Unloading Shotgun", null, null,
            ConcentrationBehavior.CreateWeaponUnloadState(setup.Shotgun.Id, hunter.Id, 1, "Shotgun", "12 gauge")));
        _ = await hunter.SaveAsync();

        var result = await Services!.GetRequiredService<TimeAdvancementService>().AdvanceRoundsAsync(tableId, 1);

        Assert.AreEqual(0, result.Errors.Count, string.Join("; ", result.Errors));
        var state = WeaponAmmoState.FromJson((await ItemDal.GetItemAsync(setup.Shotgun.Id))!.CustomProperties);
        Assert.AreEqual(4, state.LoadedAmmo);
        CollectionAssert.AreEqual(
            new[] { new LoadedRun(setup.BirdTemplate.Id, 2), new LoadedRun(setup.SlugTemplate.Id, 2) },
            state.Rounds ?? new List<LoadedRun>());
        Assert.AreEqual(3, (await ItemDal.GetItemAsync(slugStack.Id))!.StackSize,
            "the round unloaded is the kind on top: it joins the slug stack");
        Assert.AreEqual(4, (await ItemDal.GetItemAsync(birdStack.Id))!.StackSize, "the bird shot stays");
    }

    [TestMethod]
    public async Task AdvanceRounds_MixedMagazineUnloaded_EachKindGoesToItsOwnStack()
    {
        InitServices();
        var tableId = await AddTableAsync();
        var hunter = await AddCharacterAsync(tableId, "Hunter");
        var setup = await ArmShotgunAsync(hunter);
        var templates = Services!.GetRequiredService<IItemTemplateDal>();
        var magazineTemplate = await templates.SaveTemplateAsync(new ItemTemplate
        {
            Name = "12 gauge magazine", ItemType = ItemType.AmmoContainer, IsActive = true,
            CustomProperties = "{\"ammoType\":\"12 gauge\",\"capacity\":8}"
        });
        var magazine = await ItemDal.AddItemAsync(new CharacterItem
        {
            Id = Guid.NewGuid(), ItemTemplateId = magazineTemplate.Id, OwnerCharacterId = hunter.Id, StackSize = 1,
            CustomProperties = AmmoContainerState.MergeIntoCustomProperties(null, new AmmoContainerState
            {
                LoadedAmmo = 5, AmmoType = "12 gauge",
                Rounds = [new LoadedRun(setup.BirdTemplate.Id, 2), new LoadedRun(setup.SlugTemplate.Id, 3)]
            })
        });
        var birdStack = await ItemDal.AddItemAsync(new CharacterItem
        {
            Id = Guid.NewGuid(), ItemTemplateId = setup.BirdTemplate.Id, OwnerCharacterId = hunter.Id, StackSize = 4
        });

        hunter = await FetchAsync(hunter.Id);
        hunter.Effects.AddEffect(Services!.GetRequiredService<IChildDataPortal<EffectRecord>>().CreateChild(
            EffectType.Concentration, "Unloading magazine", null, null,
            ConcentrationBehavior.CreateAmmoContainerUnloadState(magazine.Id, hunter.Id, 5, "Magazine", "12 gauge")));
        _ = await hunter.SaveAsync();

        var result = await Services!.GetRequiredService<TimeAdvancementService>().AdvanceRoundsAsync(tableId, 1);

        Assert.AreEqual(0, result.Errors.Count, string.Join("; ", result.Errors));
        var state = AmmoContainerState.FromJson((await ItemDal.GetItemAsync(magazine.Id))!.CustomProperties);
        Assert.AreEqual(0, state.LoadedAmmo);
        Assert.IsNull(state.Rounds);
        Assert.AreEqual(6, (await ItemDal.GetItemAsync(birdStack.Id))!.StackSize, "the bird shot joins its stack");
        var slugs = (await ItemDal.GetCharacterItemsAsync(hunter.Id)).Single(i => i.ItemTemplateId == setup.SlugTemplate.Id);
        Assert.AreEqual(3, slugs.StackSize, "the slugs get a new stack of their template");
    }

    #endregion

    #region A magazine keeps its rounds

    // A pistol with a magazine of 10 slugs loaded at once (MoveAmmoAsync), then 3 shots fired
    private async Task<(Guid TableId, CharacterEdit Hunter, Guid Weapon, Guid Magazine, int SlugId)> FireFromSwappedMagazineAsync(int capacity)
    {
        InitServices();
        var tableId = await AddTableAsync();
        var hunter = await AddCharacterAsync(tableId, "Hunter");
        var (_, _, slug) = await SaveShotgunAndAmmoAsync();
        var gun = await TemplateDal.SaveTemplateAsync(new ItemTemplate
        {
            Name = "Auto shotgun", ItemType = ItemType.Weapon, IsActive = true,
            CustomProperties = $"{{\"isRangedWeapon\":true,\"ammoType\":\"12 gauge\",\"capacity\":{capacity},\"reloadType\":\"Magazine\"}}"
        });
        var magazineTemplate = await TemplateDal.SaveTemplateAsync(new ItemTemplate
        {
            Name = "12 gauge magazine", ItemType = ItemType.AmmoContainer, IsActive = true,
            CustomProperties = "{\"ammoType\":\"12 gauge\",\"capacity\":10}"
        });
        var weapon = await ItemDal.AddItemAsync(new CharacterItem
        {
            Id = Guid.NewGuid(), ItemTemplateId = gun.Id, OwnerCharacterId = hunter.Id, StackSize = 1
        });
        var magazine = await ItemDal.AddItemAsync(new CharacterItem
        {
            Id = Guid.NewGuid(), ItemTemplateId = magazineTemplate.Id, OwnerCharacterId = hunter.Id, StackSize = 1,
            CustomProperties = AmmoContainerState.MergeIntoCustomProperties(null, new AmmoContainerState
            {
                LoadedAmmo = 10, AmmoType = "12 gauge", Rounds = [new LoadedRun(slug.Id, 10)]
            })
        });
        var service = Services!.GetRequiredService<WeaponReloadService>();
        var info = new RangedWeaponInfo { ItemId = weapon.Id, Name = gun.Name, AcceptedAmmoType = "12 gauge", Capacity = capacity };
        var source = (await service.GetAmmoSourcesAsync(hunter.Id, [])).Single(a => a.ItemId == magazine.Id);
        await service.MoveAmmoAsync(hunter, await service.ReloadAsync(hunter, info, source, default, inCombat: false));
        await Services!.GetRequiredService<CombatService>().ConsumeAmmoAsync(hunter.Id, weapon.Id, capacity - 3);
        return (tableId, hunter, weapon.Id, magazine.Id, slug.Id);
    }

    [TestMethod]
    [DataRow(10, 0, DisplayName = "All its rounds went into the weapon")]
    [DataRow(8, 2, DisplayName = "Two stayed in the magazine")]
    public async Task AdvanceRounds_SwappedMagazineUnloaded_TakesItsUnfiredRoundsWithIt(int capacity, int stayed)
    {
        var s = await FireFromSwappedMagazineAsync(capacity);
        Assert.AreEqual(stayed, AmmoContainerState.FromJson((await ItemDal.GetItemAsync(s.Magazine)).CustomProperties).LoadedAmmo,
            "a shot takes nothing from what stayed in the magazine");

        var hunter = await FetchAsync(s.Hunter.Id);
        hunter.Effects.AddEffect(Services!.GetRequiredService<IChildDataPortal<EffectRecord>>().CreateChild(
            EffectType.Concentration, "Unloading", null, null,
            ConcentrationBehavior.CreateWeaponUnloadState(s.Weapon, hunter.Id, 1, "Auto shotgun", "12 gauge")));
        _ = await hunter.SaveAsync();
        var result = await Services!.GetRequiredService<TimeAdvancementService>().AdvanceRoundsAsync(s.TableId, 1);

        Assert.AreEqual(0, result.Errors.Count, string.Join("; ", result.Errors));
        var weapon = WeaponAmmoState.FromJson((await ItemDal.GetItemAsync(s.Weapon)).CustomProperties);
        Assert.AreEqual(0, weapon.LoadedAmmo);
        Assert.IsNull(weapon.LoadedMagazineId);
        var magazine = AmmoContainerState.FromJson((await ItemDal.GetItemAsync(s.Magazine)).CustomProperties);
        Assert.AreEqual(7, magazine.LoadedAmmo, "10 less the 3 fired");
        CollectionAssert.AreEqual(new[] { new LoadedRun(s.SlugId, 7) }, magazine.CurrentRounds.ToList());
    }

    [TestMethod]
    public async Task AdvanceRounds_SameMagazineLoadedAgain_KeepsItsUnfiredRounds()
    {
        var s = await FireFromSwappedMagazineAsync(10);
        var hunter = await FetchAsync(s.Hunter.Id);
        hunter.Effects.AddEffect(Services!.GetRequiredService<IChildDataPortal<EffectRecord>>().CreateChild(
            EffectType.Concentration, "Reloading", null, null,
            ConcentrationBehavior.CreateWeaponReloadState(s.Weapon, s.Magazine, 1, isLooseAmmo: false, "12 gauge", "Auto shotgun")));
        _ = await hunter.SaveAsync();
        var result = await Services!.GetRequiredService<TimeAdvancementService>().AdvanceRoundsAsync(s.TableId, 1);

        Assert.AreEqual(0, result.Errors.Count, string.Join("; ", result.Errors));
        var weapon = WeaponAmmoState.FromJson((await ItemDal.GetItemAsync(s.Weapon)).CustomProperties);
        Assert.AreEqual(7, weapon.LoadedAmmo);
        Assert.AreEqual(s.SlugId, weapon.NextTemplateId);
        Assert.IsTrue(weapon.MagazineRoundsMoved);
        Assert.AreEqual(0, AmmoContainerState.FromJson((await ItemDal.GetItemAsync(s.Magazine)).CustomProperties).LoadedAmmo,
            "each round is counted once: in the weapon");
    }

    // The hunter's shotgun as older data has it: 5 slugs loaded from a magazine whose count still includes them
    private async Task<(Guid TableId, CharacterEdit Hunter, ShotgunSetup Setup, Guid Magazine)> OldLoadedMagazineAsync(int? magazineOwner = null, int looseSlugs = 0)
    {
        InitServices();
        var tableId = await AddTableAsync();
        var hunter = await AddCharacterAsync(tableId, "Hunter");
        var setup = await ArmShotgunAsync(hunter, looseSlugs);
        var magazineTemplate = await TemplateDal.SaveTemplateAsync(new ItemTemplate
        {
            Name = "12 gauge magazine", ItemType = ItemType.AmmoContainer, IsActive = true,
            CustomProperties = "{\"ammoType\":\"12 gauge\",\"capacity\":5}"
        });
        var magazine = await ItemDal.AddItemAsync(new CharacterItem
        {
            Id = Guid.NewGuid(), ItemTemplateId = magazineTemplate.Id, OwnerCharacterId = magazineOwner ?? hunter.Id, StackSize = 1,
            CustomProperties = AmmoContainerState.MergeIntoCustomProperties(null, new AmmoContainerState
            {
                LoadedAmmo = 5, AmmoType = "12 gauge", Rounds = [new LoadedRun(setup.SlugTemplate.Id, 5)]
            })
        });
        var weapon = await ItemDal.GetItemAsync(setup.Shotgun.Id);
        weapon.CustomProperties = WeaponAmmoState.MergeIntoCustomProperties(null, new WeaponAmmoState
        {
            LoadedAmmo = 5, LoadedAmmoType = "12 gauge", LoadedMagazineId = magazine.Id, Rounds = [new LoadedRun(setup.SlugTemplate.Id, 5)]
        });
        await ItemDal.UpdateItemAsync(weapon);
        return (tableId, hunter, setup, magazine.Id);
    }

    private async Task CompleteAsync(Guid tableId, int characterId, string concentrationState)
    {
        var character = await FetchAsync(characterId);
        character.Effects.AddEffect(Services!.GetRequiredService<IChildDataPortal<EffectRecord>>().CreateChild(
            EffectType.Concentration, "Loading", null, null, concentrationState));
        _ = await character.SaveAsync();
        var result = await Services!.GetRequiredService<TimeAdvancementService>().AdvanceRoundsAsync(tableId, 1);
        Assert.AreEqual(0, result.Errors.Count, string.Join("; ", result.Errors));
    }

    private async Task<int> SlugsAsync(int characterId, int slugId)
    {
        var items = await ItemDal.GetCharacterItemsAsync(characterId);
        return items.Where(i => i.ItemTemplateId == slugId).Sum(i => i.StackSize)
            + items.Where(i => i.ItemTemplateId != slugId).Sum(i => WeaponAmmoState.FromJson(i.CustomProperties).LoadedAmmo);
    }

    [TestMethod]
    public async Task AdvanceRounds_OldMagazineToppedUpThenUnloaded_NoRoundsAppearOrVanish()
    {
        var (tableId, hunter, setup, magazine) = await OldLoadedMagazineAsync(looseSlugs: 4);
        var slugId = setup.SlugTemplate.Id;

        await CompleteAsync(tableId, hunter.Id, ConcentrationBehavior.CreateWeaponReloadState(
            setup.Shotgun.Id, setup.SlugStack!.Id, 3, isLooseAmmo: true, ammoType: "12 gauge", weaponName: "Shotgun"));
        Assert.AreEqual(8, WeaponAmmoState.FromJson((await ItemDal.GetItemAsync(setup.Shotgun.Id)).CustomProperties).LoadedAmmo);
        Assert.AreEqual(9, await SlugsAsync(hunter.Id, slugId), "5 loaded and 4 loose");

        await CompleteAsync(tableId, hunter.Id, ConcentrationBehavior.CreateWeaponUnloadState(setup.Shotgun.Id, hunter.Id, 3, "Shotgun", "12 gauge"));

        Assert.AreEqual(5, AmmoContainerState.FromJson((await ItemDal.GetItemAsync(magazine)).CustomProperties).LoadedAmmo);
        Assert.AreEqual(9, await SlugsAsync(hunter.Id, slugId), "the 3 that don't fit the magazine are loose again");
    }

    [TestMethod]
    public async Task MoveAmmoAsync_OneRoundOntoAnOldMagazine_CountsEachRoundOnce()
    {
        var (_, hunter, setup, magazine) = await OldLoadedMagazineAsync(looseSlugs: 1);
        var service = Services!.GetRequiredService<WeaponReloadService>();
        var info = new RangedWeaponInfo { ItemId = setup.Shotgun.Id, Name = "Shotgun", AcceptedAmmoType = "12 gauge", Capacity = 8, AcceptsLooseAmmo = true };
        var source = (await service.GetAmmoSourcesAsync(hunter.Id, [setup.Shotgun.Id])).Single(a => a.ItemId == setup.SlugStack!.Id);

        await service.MoveAmmoAsync(hunter, await service.ReloadAsync(hunter, info, source, default, inCombat: false));

        Assert.AreEqual(6, info.LoadedAmmo);
        Assert.AreEqual(0, AmmoContainerState.FromJson((await ItemDal.GetItemAsync(magazine)).CustomProperties).LoadedAmmo);
        Assert.AreEqual(6, await SlugsAsync(hunter.Id, setup.SlugTemplate.Id));
    }

    [TestMethod]
    public async Task AdvanceRounds_AnothersMagazineInTheWeapon_UnloadsAsLooseAmmoAndLeavesItAlone()
    {
        var (tableId, hunter, setup, magazine) = await OldLoadedMagazineAsync(magazineOwner: 9999);

        await CompleteAsync(tableId, hunter.Id, ConcentrationBehavior.CreateWeaponUnloadState(setup.Shotgun.Id, hunter.Id, 5, "Shotgun", "12 gauge"));

        Assert.AreEqual(5, AmmoContainerState.FromJson((await ItemDal.GetItemAsync(magazine)).CustomProperties).LoadedAmmo);
        Assert.AreEqual(5, (await ItemDal.GetCharacterItemsAsync(hunter.Id)).Single(i => i.ItemTemplateId == setup.SlugTemplate.Id).StackSize);
        Assert.IsNull(WeaponAmmoState.FromJson((await ItemDal.GetItemAsync(setup.Shotgun.Id)).CustomProperties).LoadedMagazineId);
    }

    [TestMethod]
    public async Task NpcTemplateCreatorExecute_WeaponWithItsMagazine_TheCopyHasTheCopiedMagazine()
    {
        var (_, hunter, setup, magazine) = await OldLoadedMagazineAsync();
        hunter = await FetchAsync(hunter.Id);
        hunter.IsNpc = true;
        _ = await hunter.SaveAsync();
        var portal = Services!.GetRequiredService<IDataPortal<NpcTemplateCreator>>();
        var creator = portal.Create();
        creator.SourceCharacterId = hunter.Id;
        creator.TemplateName = "Hunter template";

        creator = await portal.ExecuteAsync(creator);

        Assert.IsTrue(creator.Success, creator.ErrorMessage);
        var copies = await ItemDal.GetCharacterItemsAsync(creator.CreatedTemplateId);
        var weapon = WeaponAmmoState.FromJson(copies.Single(i => i.ItemTemplateId == setup.Shotgun.ItemTemplateId).CustomProperties);
        var copiedMagazine = copies.Single(i => i.ItemTemplateId != setup.Shotgun.ItemTemplateId);
        Assert.AreNotEqual(magazine, copiedMagazine.Id);
        Assert.AreEqual(copiedMagazine.Id, weapon.LoadedMagazineId);
    }

    [TestMethod]
    public async Task AdvanceRounds_MagazineOntoLooseRounds_TheLooseRoundsComeBack()
    {
        var (tableId, hunter, setup, magazine) = await OldLoadedMagazineAsync();
        await ReWeaponAsync(setup.Shotgun.Id, hunter.Id, 2, [new LoadedRun(setup.BirdTemplate.Id, 2)]);

        await CompleteAsync(tableId, hunter.Id, ConcentrationBehavior.CreateWeaponReloadState(
            setup.Shotgun.Id, magazine, 1, isLooseAmmo: false, "12 gauge", "Shotgun"));

        var weapon = WeaponAmmoState.FromJson((await ItemDal.GetItemAsync(setup.Shotgun.Id)).CustomProperties);
        CollectionAssert.AreEqual(new[] { new LoadedRun(setup.SlugTemplate.Id, 5) }, weapon.CurrentRounds.ToList());
        Assert.AreEqual(2, (await ItemDal.GetCharacterItemsAsync(hunter.Id)).Single(i => i.ItemTemplateId == setup.BirdTemplate.Id).StackSize);
    }

    #endregion

    #region Firing takes the top rounds off

    [TestMethod]
    [DataRow(FireMode.Burst, 3, DisplayName = "A burst of 3")]
    [DataRow(FireMode.Suppression, 5, DisplayName = "Suppression with 5")]
    public async Task ConsumeAmmoAsync_MoreRoundsThanTheTopKindHas_TheRestComeFromTheKindBelow(FireMode mode, int fired)
    {
        InitServices();
        var hunter = await AddCharacterAsync(await AddTableAsync(), "Hunter");
        var setup = await ArmShotgunAsync(hunter);
        // 2 slugs over 6 bird shot
        await ReWeaponAsync(setup.Shotgun.Id, hunter.Id, 8,
            [new LoadedRun(setup.BirdTemplate.Id, 6), new LoadedRun(setup.SlugTemplate.Id, 2)]);
        var result = new FirearmAttackResolver(DeterministicDiceRoller.WithFixed4dFPlus(0)).Resolve(new FirearmAttackRequest
        {
            FireMode = mode, BurstSize = 3, SuppressiveRounds = 5, CurrentLoadedAmmo = 8
        });
        Assert.AreEqual(fired, result.AmmoConsumed);

        int consumed = await Services!.GetRequiredService<CombatService>().ConsumeAmmoAsync(hunter.Id, setup.Shotgun.Id, result.AmmoRemaining);

        Assert.AreEqual(fired, consumed);
        var weapon = WeaponAmmoState.FromJson((await ItemDal.GetItemAsync(setup.Shotgun.Id)).CustomProperties);
        CollectionAssert.AreEqual(new[] { new LoadedRun(setup.BirdTemplate.Id, 8 - fired) }, weapon.CurrentRounds.ToList(),
            "both slugs and the rest from the bird shot under them");
    }

    [TestMethod]
    public async Task ConsumeAmmoAsync_RangedAttack_TakesTheTopRoundsOffWeaponAndMagazine()
    {
        var provider = InitServices();
        var service = provider.GetRequiredService<CombatService>();
        var templates = provider.GetRequiredService<IItemTemplateDal>();
        var bird = await templates.SaveTemplateAsync(new ItemTemplate
        {
            Name = "Bird shot", ItemType = ItemType.Ammunition, IsStackable = true, MaxStackSize = 12, IsActive = true,
            CustomProperties = "{\"isAmmunition\":true,\"ammoType\":\"12 gauge\"}"
        });
        var slug = await templates.SaveTemplateAsync(new ItemTemplate
        {
            Name = "12 gauge slug", ItemType = ItemType.Ammunition, IsStackable = true, MaxStackSize = 12, IsActive = true,
            CustomProperties = "{\"isAmmunition\":true,\"ammoType\":\"12 gauge\"}"
        });
        var magazine = await ItemDal.AddItemAsync(new CharacterItem
        {
            Id = Guid.NewGuid(), ItemTemplateId = bird.Id, OwnerCharacterId = 1, StackSize = 1,
            CustomProperties = AmmoContainerState.MergeIntoCustomProperties(null, new AmmoContainerState
            {
                LoadedAmmo = 10, AmmoType = "12 gauge", Rounds = [new LoadedRun(bird.Id, 10)]
            })
        });
        var weapon = await ItemDal.AddItemAsync(new CharacterItem
        {
            Id = Guid.NewGuid(), ItemTemplateId = bird.Id, OwnerCharacterId = 1, StackSize = 1,
            CustomProperties = WeaponAmmoState.MergeIntoCustomProperties(null, new WeaponAmmoState
            {
                LoadedAmmo = 5, LoadedAmmoType = "12 gauge", LoadedMagazineId = magazine.Id,
                Rounds = [new LoadedRun(bird.Id, 2), new LoadedRun(slug.Id, 3)]
            })
        });

        int consumed = await service.ConsumeAmmoAsync(1, weapon.Id, 2);

        Assert.AreEqual(3, consumed);
        var weaponState = WeaponAmmoState.FromJson((await ItemDal.GetItemAsync(weapon.Id))!.CustomProperties);
        Assert.AreEqual(2, weaponState.LoadedAmmo);
        CollectionAssert.AreEqual(new[] { new LoadedRun(bird.Id, 2) }, weaponState.Rounds ?? [],
            "the slugs on top are fired first");
        Assert.AreEqual(bird.Id, weaponState.NextTemplateId);
        var magazineState = AmmoContainerState.FromJson((await ItemDal.GetItemAsync(magazine.Id))!.CustomProperties);
        Assert.AreEqual(7, magazineState.LoadedAmmo);
        CollectionAssert.AreEqual(new[] { new LoadedRun(bird.Id, 7) }, magazineState.Rounds ?? []);
    }

    #endregion

    #region Helpers

    private ICharacterItemDal ItemDal => Services!.GetRequiredService<ICharacterItemDal>();
    private IItemTemplateDal TemplateDal => Services!.GetRequiredService<IItemTemplateDal>();
    private ISkillDal SkillDal => Services!.GetRequiredService<ISkillDal>();

    private async Task<CharacterEdit> CreateFighterAsync()
    {
        var provider = InitServices();
        var character = provider.GetRequiredService<IDataPortal<CharacterEdit>>().Create(42);
        var skillList = provider.GetRequiredService<IDataPortal<Reference.SkillList>>();
        var skillPortal = provider.GetRequiredService<IChildDataPortal<SkillEdit>>();
        await character.Skills.AddSkillAsync("Swords", skillList, skillPortal);
        await character.Skills.AddSkillAsync("Hand-to-Hand", skillList, skillPortal);
        character.ActionPoints.Available = 6;
        character.Fatigue.Value = 10;
        return character;
    }

    private async Task<CharacterItem> EquippedAsync(ItemTemplate template, EquipmentSlot slot, string? customProperties = null) => new()
    {
        Id = Guid.NewGuid(),
        ItemTemplateId = template.Id,
        Template = template,
        IsEquipped = true,
        EquippedSlot = slot,
        CustomProperties = customProperties
    };

    /// <summary>The shotgun and the two kinds of 12 gauge round (bird shot saved first).</summary>
    private async Task<(ItemTemplate Shotgun, ItemTemplate Bird, ItemTemplate Slug)> SaveShotgunAndAmmoAsync()
    {
        var templates = Services!.GetRequiredService<IItemTemplateDal>();
        var shotgun = await templates.SaveTemplateAsync(new ItemTemplate
        {
            Name = "Shotgun", ItemType = ItemType.Weapon, IsActive = true,
            CustomProperties = "{\"isRangedWeapon\":true,\"ammoType\":\"12 gauge\",\"capacity\":8,\"reloadType\":\"SingleRound\",\"acceptsLooseAmmo\":true}"
        });
        var bird = await templates.SaveTemplateAsync(new ItemTemplate
        {
            Name = "Bird shot", ItemType = ItemType.Ammunition, IsStackable = true, MaxStackSize = 12, IsActive = true,
            CustomProperties = BirdShotJson
        });
        var slug = await templates.SaveTemplateAsync(new ItemTemplate
        {
            Name = "12 gauge slug", ItemType = ItemType.Ammunition, IsStackable = true, MaxStackSize = 12, IsActive = true,
            CustomProperties = SlugJson
        });
        return (shotgun, bird, slug);
    }

    private sealed record ShotgunSetup(CharacterEdit Character, CharacterItem Shotgun, CharacterItem? SlugStack,
        ItemTemplate SlugTemplate, ItemTemplate BirdTemplate);

    /// <summary>
    /// A saved character with a shotgun and - when <paramref name="slugStackRounds"/> is more than
    /// 0 - a loose stack of that many slugs; the bird shot template comes along for the unload
    /// tests.
    /// </summary>
    private async Task<ShotgunSetup> ArmShotgunAsync(CharacterEdit? hunter = null, int slugStackRounds = 0)
    {
        var character = hunter ?? (await AddCharacterAsync(await AddTableAsync(), "Hunter"));
        var (shotgunTemplate, bird, slug) = await SaveShotgunAndAmmoAsync();
        var shotgun = await ItemDal.AddItemAsync(new CharacterItem
        {
            Id = Guid.NewGuid(), ItemTemplateId = shotgunTemplate.Id, OwnerCharacterId = character.Id, StackSize = 1,
            CustomProperties = WeaponAmmoState.MergeIntoCustomProperties(null, new WeaponAmmoState())
        });
        CharacterItem? slugStack = null;
        if (slugStackRounds > 0)
            slugStack = await ItemDal.AddItemAsync(new CharacterItem
            {
                Id = Guid.NewGuid(), ItemTemplateId = slug.Id, OwnerCharacterId = character.Id, StackSize = slugStackRounds
            });
        return new ShotgunSetup(character, shotgun, slugStack, slug, bird);
    }

    /// <summary>Writes the weapon's stored ammo state (the loaded runs and the count).</summary>
    private async Task ReWeaponAsync(Guid weaponItemId, int ownerCharacterId, int loaded, LoadedRun[]? rounds)
    {
        var weapon = await ItemDal.GetItemAsync(weaponItemId);
        weapon!.CustomProperties = WeaponAmmoState.MergeIntoCustomProperties(null, new WeaponAmmoState
        {
            LoadedAmmo = loaded, LoadedAmmoType = loaded > 0 ? "12 gauge" : null, Rounds = rounds?.ToList()
        });
        await ItemDal.UpdateItemAsync(weapon);
    }

    private async Task<Guid> AddTableAsync()
    {
        var table = await Services!.GetRequiredService<ITableDal>().SaveTableAsync(new GameTable
        {
            Id = Guid.NewGuid(), Name = "Camp", GameMasterId = 42, CreatedAt = DateTime.UtcNow,
            Theme = GameSettings.Fantasy, Status = TableStatus.Active, CurrentRound = 1, IsInCombat = true
        });
        return table.Id;
    }

    private async Task<CharacterEdit> AddCharacterAsync(Guid tableId, string name)
    {
        var portal = Services!.GetRequiredService<IDataPortal<CharacterEdit>>();
        var character = portal.Create(42);
        character.Name = name;
        character = await character.SaveAsync();
        await Services!.GetRequiredService<ITableDal>().AddCharacterToTableAsync(new TableCharacter
        {
            TableId = tableId, CharacterId = character.Id, PlayerId = 42, JoinedAt = DateTime.UtcNow
        });
        return character;
    }

    private async Task<CharacterEdit> FetchAsync(int id) =>
        await Services!.GetRequiredService<IDataPortal<CharacterEdit>>().FetchAsync(id);

    #endregion
}
