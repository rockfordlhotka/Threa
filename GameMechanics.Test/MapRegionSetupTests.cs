using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Map;
using GameMechanics.Messaging.InMemory;
using GameMechanics.Player;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Test;

/// <summary>
/// Setting up the regions a map file brought (design/BATTLE_MAP.md "Built (region setup)"): what the import keeps of
/// the file, finding an effect by its name, what a row suggests, and saving the choices.
/// </summary>
[TestClass]
public class MapRegionSetupTests : TestBase
{
    private const int Gm = 50, OtherGm = 51, Admin = 52, Alice = 101;

    protected override void ConfigureAdditionalServices(IServiceCollection services)
    {
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddGameMechanics();
        services.AddInMemoryMessaging();
    }

    private IMapDal MapDal => Services!.GetRequiredService<IMapDal>();
    private IEffectTemplateDal TemplateDal => Services!.GetRequiredService<IEffectTemplateDal>();
    private IDataPortal<T> Portal<T>() where T : Csla.Core.ICslaObject => Services!.GetRequiredService<IDataPortal<T>>();

    /// <summary>A scene of 10 × 10 squares with these regions, each a 1 × 1 square further right.</summary>
    private static string Scene(params string[] regions) => """
        {"name":"Caves","width":1000,"height":1000,"padding":0,"grid":{"size":100},"walls":[],"lights":[],"regions":[REGIONS]}
        """.Replace("REGIONS", string.Join(",", regions.Select((r, i) =>
        $$"""{"shapes":[{"type":"rectangle","x":{{i * 100}},"y":0,"width":100,"height":100}],{{r}}}""")));

    private const string Leak = """ "name":"Coolant leak","flags":{"threa":{"effect":"poisoned"}} """;
    private const string Spikes = """ "name":"Spikes","flags":{"threa":{"damage":{"sv":4,"type":"piercing","location":"LeftLeg"}}} """;
    private const string Plain = """ "name":"Ledge" """;

    private static MapDocumentDto Document(string scene, MapDocumentDto? into = null)
    {
        var parsed = FoundryScene.ParseAsync(new MemoryStream(Encoding.UTF8.GetBytes(scene))).GetAwaiter().GetResult();
        var doc = into ?? MapEdit.NewDocument();
        FoundryScene.ApplyTo(doc, parsed, 7, 1000, 1000, true, merged: into != null);
        return doc;
    }

    private static MapRegionFileDto FileOf(string region) => Document(Scene(region)).Regions.Single().File!;

    private static List<RegionSetupEffect> Effects(params (int Id, string Name, string? Description)[] templates) => RegionSetupEffects.Choices(templates);

    private static readonly List<RegionSetupEffect> Usual = Effects((1, "Poisoned", "FAT and VIT each round"), (2, "Stunned", null));

    // ----- What the file says -----

    [TestMethod]
    public void Import_RegionWithSuggestions_KeepsWhatTheFileSaysAndDoesNothing()
    {
        var region = Document(Scene("""
            "name":"Vent","flags":{"threa":{"effect":" Poisoned ","damage":{"sv":4,"type":"cutting","location":"Head"},"notes":"Until the valve is shut"}},
            "behaviors":[{"name":"Way down","type":"teleportToken"},{"name":"","type":"pauseGame","disabled":true},
                         {"name":"Mud","type":"modifyMovementCost","system":{"difficulties":{"walk":2}}},7]
            """)).Regions.Single();

        var file = region.File!;
        Assert.AreEqual("Poisoned", file.Effect);
        Assert.AreEqual((4, "cutting", "Head"), (file.DamageSV, file.DamageType, file.DamageLocation));
        Assert.AreEqual("Until the valve is shut", file.Notes);
        CollectionAssert.AreEqual(new[] { "Way down", "pauseGame (off)" }, file.Behaviors);
        Assert.AreEqual(MapTerrain.Difficult, file.Terrain);
        Assert.IsFalse(file.SetUp);
        Assert.HasCount(0, region.Triggers);
        CollectionAssert.AreEqual(new[]
        {
            "Foundry behaviors not imported: Way down, pauseGame (off)", "effect: Poisoned", "damage: SV 4 cutting, Head", "notes: Until the valve is shut"
        }, RegionSetupRow.FileSays(region));
    }

    [TestMethod]
    [DataRow("""{"threa":{"effect":5,"damage":{"sv":"x"},"notes":[]}}""")]
    [DataRow("""{"threa":{"effect":"\ud800","damage":{"sv":0}}}""")]
    [DataRow("""{"threa":{"effect":"  ","damage":{"sv":31}}}""")]
    [DataRow("""{"threa":{"damage":{"sv":2.5}}}""")]
    [DataRow("""{"threa":{"damage":"4"}}""")]
    [DataRow("""{"threa":"effect"}""")]
    [DataRow("""{"other":{"effect":"Poisoned"}}""")]
    [DataRow("[]")]
    [DataRow("null")]
    public void Import_FlagsOfTheWrongKind_SayNothing(string flags)
    {
        var file = FileOf($"\"name\":\"Vent\",\"flags\":{flags}");

        Assert.IsNull(file.Effect);
        Assert.IsNull(file.DamageSV);
        Assert.IsNull(file.Notes);
    }

    [TestMethod]
    public void Import_RegionOfTwoShapes_EachIsSetUpOnItsOwn()
    {
        var doc = Document(Scene().Replace("\"regions\":[]", """
            "regions":[{"name":"Leak","shapes":[{"type":"rectangle","x":0,"y":0,"width":100,"height":100},{"type":"rectangle","x":200,"y":0,"width":100,"height":100}]}]
            """));

        doc.Regions[0].File!.SetUp = true;

        Assert.IsFalse(doc.Regions[1].File!.SetUp);
    }

    [TestMethod]
    public void Reimport_KeepsTriggersAndListsOnlyNewAndChangedRegions()
    {
        var doc = Document(Scene(Leak, Plain, Spikes));
        var (leak, ledge, spikes) = (doc.Regions[0], doc.Regions[1], doc.Regions[2]);
        foreach (var region in doc.Regions.ToList())
        {
            var settings = MapRegionJson.Copy(region);
            if (region == leak)
                settings.Triggers.Add(new MapRegionTriggerDto { Id = Guid.NewGuid(), EffectTemplateId = 1, EffectName = "Poisoned" });
            MapRegionChanges.Update(doc, settings, isScene: false);
        }
        Assert.IsFalse(doc.Regions.Any(RegionSetupRow.NeedsSetup));

        // The same file again: nothing to set up
        Document(Scene(Leak, Plain, Spikes), doc);
        Assert.IsFalse(doc.Regions.Any(RegionSetupRow.NeedsSetup));
        Assert.AreEqual(1, doc.Regions.Single(r => r.Id == leak.Id).Triggers.Single().EffectTemplateId);

        // The spikes say something else now, and there is a new region
        Document(Scene(Leak, Plain, Spikes.Replace("4", "6"), Plain), doc);
        CollectionAssert.AreEqual(new[] { false, false, true, true }, doc.Regions.Select(RegionSetupRow.NeedsSetup).ToArray());
        Assert.AreEqual(spikes.Id, doc.Regions[2].Id);
        Assert.AreEqual(ledge.Id, doc.Regions[1].Id);
        Assert.HasCount(1, doc.Regions[0].Triggers);
    }

    [TestMethod]
    public void Reimport_OneNotSetUpYet_StillWaits()
    {
        var doc = Document(Scene(Leak));

        Document(Scene(Leak), doc);

        Assert.IsTrue(RegionSetupRow.NeedsSetup(doc.Regions.Single()));
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void Reimport_OfAnOlderImport_WaitsUnlessItHasTriggers(bool triggers)
    {
        var doc = Document(Scene(Leak));
        doc.Regions[0].File = null;
        if (triggers)
            doc.Regions[0].Triggers.Add(new MapRegionTriggerDto { Id = Guid.NewGuid() });
        Assert.IsFalse(RegionSetupRow.NeedsSetup(doc.Regions[0]));

        Document(Scene(Leak), doc);

        Assert.AreEqual(!triggers, RegionSetupRow.NeedsSetup(doc.Regions.Single()));
    }

    // ----- Finding an effect by name -----

    [TestMethod]
    public void Find_ByName_AnyCase_NoneAndSeveral()
    {
        var effects = Effects((1, "Poisoned", null), (2, "Burning", "Slow"), (3, "burning", "Fast"));

        Assert.AreEqual(1, RegionSetupEffects.Find("Poisoned", effects).Single().Id);
        Assert.AreEqual(1, RegionSetupEffects.Find(" pOISONED ", effects).Single().Id);
        Assert.HasCount(0, RegionSetupEffects.Find("Poison", effects));
        Assert.HasCount(0, RegionSetupEffects.Find(null, effects));
        Assert.HasCount(2, RegionSetupEffects.Find("BURNING", effects));
        // The labels tell the two apart
        Assert.AreEqual("Poisoned", effects.Single(e => e.Id == 1).Label);
        Assert.AreEqual("Burning (number 2: Slow)", effects.Single(e => e.Id == 2).Label);
        Assert.AreEqual(3, RegionSetupEffects.Find("burning (number 3: Fast)", effects).Single().Id);
    }

    // ----- A row -----

    private static RegionSetupRow Row(string region, List<RegionSetupEffect>? effects = null) => new(Document(Scene(region)).Regions.Single(), effects ?? Usual);

    [TestMethod]
    public void Row_Suggestions_FillItInWithoutChangingTheRegion()
    {
        var leak = Row(Leak);
        Assert.IsTrue(leak.IsSuggested);
        Assert.IsTrue(leak.IsChanged);
        Assert.AreEqual((RegionSetupAction.Effect, 1, "Poisoned"), (leak.Settings.Action, leak.Settings.EffectTemplateId, leak.Settings.EffectName));
        Assert.AreEqual((MapTriggerWhen.TokenEnters, false), (leak.Settings.When, leak.Settings.Automatic), "the GM is asked first");
        Assert.IsNull(leak.Missing(Usual));
        Assert.HasCount(0, leak.Region.Triggers);

        var spikes = Row(Spikes);
        Assert.AreEqual((RegionSetupAction.Damage, 4), (spikes.Settings.Action, spikes.Settings.DamageSV));
        Assert.IsNull(spikes.Missing(Usual));

        var plain = Row(Plain);
        Assert.IsFalse(plain.IsSuggested || plain.IsChanged);
        Assert.IsTrue(plain.IsWaiting);
    }

    [TestMethod]
    public void Row_NameNotFoundOrTwice_TheGmHasToPick()
    {
        Assert.AreEqual("There is no effect called \"poisoned\": pick another or add it.", Row(Leak, []).Missing([]));

        var twice = Effects((1, "Poisoned", null), (2, "Poisoned", null));
        var row = Row(Leak, twice);
        Assert.IsNull(row.Settings.EffectTemplateId);
        Assert.AreEqual("Several effects are called \"poisoned\": pick one from the list.", row.Missing(twice));

        // Nothing is a choice too
        row.Settings.Action = RegionSetupAction.Nothing;
        Assert.IsNull(row.Missing(twice));
    }

    [TestMethod]
    [DataRow("""{"sv":4,"type":"acid"}""", "\"acid\" isn't a damage type: pick one.")]
    [DataRow("""{"sv":4,"location":"tail"}""", "\"tail\" isn't a hit location: pick one.")]
    [DataRow("""{"sv":4,"type":"1"}""", "\"1\" isn't a damage type: pick one.")]
    [DataRow("""{"sv":4}""", null)]
    public void Row_DamageTheFileNamesWrong_TheGmHasToPick(string damage, string? missing)
    {
        Assert.AreEqual(missing, Row($"\"name\":\"Trap\",\"flags\":{{\"threa\":{{\"damage\":{damage}}}}}").Missing(Usual));
    }

    [TestMethod]
    public void Row_RegionWithItsOwnTriggers_IsNotFilledIn()
    {
        var region = Document(Scene(Leak)).Regions.Single();
        region.Triggers.Add(new MapRegionTriggerDto { Id = Guid.NewGuid(), Message = "A hiss" });

        var row = new RegionSetupRow(region, Usual);
        row.Give(MapTerrain.Difficult, new RegionSetupSettings { Action = RegionSetupAction.Nothing });

        Assert.IsTrue(row.HasOwnTriggers);
        Assert.IsFalse(row.IsSuggested || row.TriggersChanged);
        Assert.AreEqual(MapTerrain.Difficult, row.ToChoice().Terrain);
        Assert.IsNull(row.ToChoice().Settings);
    }

    // ----- Saving -----

    private async Task<int> SetupMapAsync(params string[] regions)
    {
        InitServices(seedData: false);
        SignIn(Gm, Roles.GameMaster);
        var result = await Services!.GetRequiredService<MapImportService>()
            .ImportFoundryAsync(new MemoryStream(Encoding.UTF8.GetBytes(Scene(regions))), null, null, null, null);
        Assert.IsTrue(result.Success, result.Error);
        return result.MapId!.Value;
    }

    private async Task<int> TemplateAsync(string name) => (await TemplateDal.SaveTemplateAsync(new EffectTemplateDto
    {
        Name = name, EffectType = EffectType.Condition, DurationType = DurationType.Rounds, DefaultDurationValue = 2
    })).Id;

    private async Task<List<MapRegionDto>> RegionsAsync(int mapId) => (await MapDal.GetMapAsync(mapId)).Document.Regions;

    private Task<MapRegionSetup> SaveAsync(int mapId, params RegionSetupChoice[] choices) =>
        Portal<MapRegionSetup>().ExecuteAsync(mapId, MapRegionSetup.ToJson(choices));

    private static RegionSetupChoice Choice(MapRegionDto region, RegionSetupSettings? settings = null, MapTerrain? terrain = null) =>
        new() { RegionId = region.Id, Settings = settings, Terrain = terrain };

    private static async Task<string> RefusedAsync(Func<Task> action) =>
        (await Assert.ThrowsAsync<DataPortalException>(action)).BusinessExceptionMessage;

    [TestMethod]
    public async Task Save_OneChoiceForSeveralRegions_EachGetsItsOwnTrigger()
    {
        var mapId = await SetupMapAsync(Leak, Plain, Spikes);
        var poisoned = await TemplateAsync("Poisoned");
        var effects = Effects((poisoned, "Poisoned", null));
        var rows = (await RegionsAsync(mapId)).Select(r => new RegionSetupRow(r, effects)).ToList();
        var several = new RegionSetupSettings
        {
            Action = RegionSetupAction.EffectAndDamage, EffectTemplateId = poisoned, EffectName = "typed", DamageSV = 3,
            DamageType = "Energy", DamageLocation = "Head", When = MapTriggerWhen.TokenEndsRoundInside, Automatic = true
        };
        foreach (var row in rows.Take(2))
            row.Give(MapTerrain.Difficult, several);

        var result = await SaveAsync(mapId, rows.Take(2).Select(r => r.ToChoice()).ToArray());

        Assert.AreEqual(2, result.SetUp);
        var regions = await RegionsAsync(mapId);
        foreach (var region in regions.Take(2))
        {
            var trigger = region.Triggers.Single();
            Assert.AreEqual((poisoned, "Poisoned", 3, "Energy", "Head"), (trigger.EffectTemplateId, trigger.EffectName, trigger.DamageSV, trigger.DamageType, trigger.DamageLocation));
            Assert.AreEqual((MapTriggerWhen.TokenEndsRoundInside, true, true), (trigger.When, trigger.Automatic, trigger.Armed));
            Assert.AreEqual(MapTerrain.Difficult, region.Terrain);
            Assert.IsTrue(region.TerrainSetByGm);
            Assert.IsFalse(RegionSetupRow.NeedsSetup(region));
        }
        Assert.AreNotEqual(regions[0].Triggers[0].Id, regions[1].Triggers[0].Id);
        // The third was left alone
        Assert.HasCount(0, regions[2].Triggers);
        Assert.IsTrue(RegionSetupRow.NeedsSetup(regions[2]));
    }

    [TestMethod]
    public async Task Save_ChangingARegionsTrigger_KeepsWhatTheScreenDoesNotShow_AndNothingTakesItOff()
    {
        var mapId = await SetupMapAsync(Spikes);
        var region = (await RegionsAsync(mapId)).Single();
        var trigger = new MapRegionTriggerDto { Id = Guid.NewGuid(), DamageSV = 2, Who = MapTriggerWho.PcsOnly, OnceOnly = true };
        region.Triggers.Add(trigger);
        await Portal<MapRegionEditor>().ExecuteAsync(mapId, MapRegionJson.Serialize(region));

        var row = new RegionSetupRow((await RegionsAsync(mapId)).Single(), Usual);
        Assert.AreEqual((RegionSetupAction.Damage, 2), (row.Settings.Action, row.Settings.DamageSV));
        row.Settings.DamageSV = 5;
        await SaveAsync(mapId, row.ToChoice());
        var stored = (await RegionsAsync(mapId)).Single().Triggers.Single();
        Assert.AreEqual((trigger.Id, 5, MapTriggerWho.PcsOnly, true), (stored.Id, stored.DamageSV, stored.Who, stored.OnceOnly));

        await SaveAsync(mapId, Choice(region, new RegionSetupSettings()));
        Assert.HasCount(0, (await RegionsAsync(mapId)).Single().Triggers);
    }

    [TestMethod]
    public async Task Save_NothingChosen_LeavesTheRegionAndIsNotOfferedAgain()
    {
        var mapId = await SetupMapAsync(Plain);
        var before = (await RegionsAsync(mapId)).Single();
        Assert.IsTrue(RegionSetupRow.NeedsSetup(before));

        await SaveAsync(mapId, new RegionSetupRow(before, Usual).ToChoice());

        var after = (await RegionsAsync(mapId)).Single();
        Assert.IsFalse(RegionSetupRow.NeedsSetup(after));
        after.File!.SetUp = false;
        Assert.AreEqual(MapRegionJson.Serialize(before), MapRegionJson.Serialize(after));
    }

    [TestMethod]
    public async Task Skipped_TheImportStaysAsItWas()
    {
        var mapId = await SetupMapAsync(Leak, Spikes);
        var before = MapRegionJson.SerializeList(await RegionsAsync(mapId));

        // The screen reads the regions and builds its rows; closing it sends nothing
        var regions = (await Portal<LibraryMapRegions>().FetchAsync(mapId)).Regions();
        foreach (var row in regions.Select(r => new RegionSetupRow(r, Usual)))
            row.Give(MapTerrain.Difficult, new RegionSetupSettings { Action = RegionSetupAction.Damage, DamageSV = 1 });
        await SaveAsync(mapId);

        Assert.AreEqual(before, MapRegionJson.SerializeList(await RegionsAsync(mapId)));
    }

    [TestMethod]
    public async Task Save_TemplateDeletedMeanwhile_SaysWhichAndSavesNothing()
    {
        var mapId = await SetupMapAsync(Leak, Plain);
        var poisoned = await TemplateAsync("Poisoned");
        var regions = await RegionsAsync(mapId);
        var before = MapRegionJson.SerializeList(regions);
        await TemplateDal.DeleteTemplateAsync(poisoned);
        var effect = new RegionSetupSettings { Action = RegionSetupAction.Effect, EffectTemplateId = poisoned, EffectName = "Poisoned" };

        var message = await RefusedAsync(() => SaveAsync(mapId, Choice(regions[1], terrain: MapTerrain.Difficult), Choice(regions[0], effect)));

        Assert.AreEqual("The effect \"Poisoned\" was deleted: pick another one. Nothing was saved.", message);
        Assert.AreEqual(before, MapRegionJson.SerializeList(await RegionsAsync(mapId)));
    }

    [TestMethod]
    public async Task Save_StillMissingAChoice_RegionGoneOrGivenOtherTriggers_Refused()
    {
        var mapId = await SetupMapAsync(Leak);
        var region = (await RegionsAsync(mapId)).Single();

        Assert.AreEqual("Pick an effect.", await RefusedAsync(() => SaveAsync(mapId, Choice(region, new() { Action = RegionSetupAction.Effect }))));
        Assert.AreEqual("Give the damage's SV (1 to 30).", await RefusedAsync(() => SaveAsync(mapId, Choice(region, new() { Action = RegionSetupAction.Damage }))));
        Assert.AreEqual(RegionMessages.RegionGone, await RefusedAsync(() => SaveAsync(mapId, new RegionSetupChoice { RegionId = Guid.NewGuid() })));

        region.Triggers.Add(new MapRegionTriggerDto { Id = Guid.NewGuid(), Message = "A hiss" });
        await Portal<MapRegionEditor>().ExecuteAsync(mapId, MapRegionJson.Serialize(region));
        StringAssert.Contains(await RefusedAsync(() => SaveAsync(mapId, Choice(region, new RegionSetupSettings()))), "were changed in the region editor");
        Assert.HasCount(1, (await RegionsAsync(mapId)).Single().Triggers);
    }

    [TestMethod]
    public void Import_AMovementCostItDoesNotRead_IsNamed()
    {
        var file = FileOf("""
            "name":"Bog","behaviors":[{"name":"Mud","type":"modifyMovementCost","disabled":true,"system":{"difficulties":{"walk":2}}},
                {"name":"Ice","type":"modifyMovementCost","system":{"difficulties":{"swim":2}}},
                {"name":"Reeds","type":"modifyMovementCost","system":{"difficulties":{"walk":2}}}]
            """);

        CollectionAssert.AreEqual(new[] { "Mud (off)", "Ice" }, file.Behaviors);
        Assert.AreEqual(MapTerrain.Difficult, file.Terrain);
    }

    [TestMethod]
    public void LookUpEffect_AddedSince_IsTaken_AndAChosenOneStays()
    {
        var waiting = new RegionSetupSettings { Action = RegionSetupAction.Effect, EffectName = "poisoned" };
        var chosen = new RegionSetupSettings { Action = RegionSetupAction.Effect, EffectTemplateId = 9, EffectName = "Poisoned" };

        waiting.LookUpEffect(Effects((1, "Stunned", null)));
        Assert.IsNull(waiting.EffectTemplateId);

        var effects = Effects((1, "Stunned", null), (3, "Poisoned", null));
        waiting.LookUpEffect(effects);
        chosen.LookUpEffect(effects);

        Assert.AreEqual(3, waiting.EffectTemplateId);
        Assert.IsNull(waiting.Missing(effects));
        Assert.AreEqual(9, chosen.EffectTemplateId);
    }

    [TestMethod]
    public void Row_TriggerNote_SaysWhatTheScreenDoesNotChange()
    {
        var trigger = new MapRegionTriggerDto { Id = Guid.NewGuid(), DamageSV = 4 };
        var region = new MapRegionDto { Id = Guid.NewGuid(), Name = "Spikes", Imported = true, Triggers = [trigger] };
        Assert.IsNull(new RegionSetupRow(region, []).TriggerNote);

        trigger.Armed = false;
        trigger.OnceOnly = true;
        trigger.Who = MapTriggerWho.PcsOnly;

        Assert.AreEqual("Set in the region editor, and kept: switched off, once only, player characters only.", new RegionSetupRow(region, []).TriggerNote);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task SuggestedDamage_ChangedByTheGm_StaysAfterAReimport(bool inTheRegionEditor)
    {
        var mapId = await SetupMapAsync(Spikes);
        var row = new RegionSetupRow((await RegionsAsync(mapId)).Single(), []);
        Assert.AreEqual(4, row.Settings.DamageSV);
        if (!inTheRegionEditor)
        {
            row.Settings.DamageSV = 9;
            row.Settings.DamageType = "Energy";
        }
        await SaveAsync(mapId, row.ToChoice());
        if (inTheRegionEditor)
        {
            var region = (await RegionsAsync(mapId)).Single();
            region.Triggers[0].DamageSV = 9;
            region.Triggers[0].DamageType = "Energy";
            await Portal<MapRegionEditor>().ExecuteAsync(mapId, MapRegionJson.Serialize(region));
        }

        var doc = (await MapDal.GetMapAsync(mapId)).Document;
        // The same file, then one that suggests something else
        foreach (var file in new[] { Spikes, Spikes.Replace("4", "6") })
        {
            Document(Scene(file), doc);

            var trigger = doc.Regions.Single().Triggers.Single();
            Assert.AreEqual(9, trigger.DamageSV);
            Assert.AreEqual("Energy", trigger.DamageType);
            var again = new RegionSetupRow(doc.Regions.Single(), []);
            Assert.AreEqual(9, again.Settings.DamageSV);
            Assert.IsFalse(again.IsChanged);
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task SuggestedDamage_TakenOffByTheGm_StaysOffAfterReimports(bool inTheRegionEditor)
    {
        var mapId = await SetupMapAsync(Spikes);
        var row = new RegionSetupRow((await RegionsAsync(mapId)).Single(), []);
        if (!inTheRegionEditor)
            row.Settings.Action = RegionSetupAction.Nothing;
        await SaveAsync(mapId, row.ToChoice());
        if (inTheRegionEditor)
        {
            var region = (await RegionsAsync(mapId)).Single();
            region.Triggers.Clear();
            await Portal<MapRegionEditor>().ExecuteAsync(mapId, MapRegionJson.Serialize(region));
        }

        var doc = (await MapDal.GetMapAsync(mapId)).Document;
        Document(Scene(Spikes), doc);
        Assert.IsFalse(RegionSetupRow.NeedsSetup(doc.Regions.Single()));

        // Files that suggest something else: offered with the file's words, but one Save doesn't put it back
        foreach (var sv in new[] { "6", "7" })
        {
            Document(Scene(Spikes.Replace("4", sv)), doc);
            var again = new RegionSetupRow(doc.Regions.Single(), []);
            Assert.IsTrue(again.IsWaiting);
            Assert.IsFalse(again.IsSuggested);
            Assert.AreEqual(RegionSetupAction.Nothing, again.Settings.Action);
            Assert.IsFalse(again.IsChanged);
            StringAssert.Contains(string.Join("; ", RegionSetupRow.FileSays(again.Region)), $"damage: SV {sv}");
        }
    }

    [TestMethod]
    public void Reimport_FirstSuggestionForARegionLeftAlone_IsFilledIn()
    {
        var doc = Document(Scene(Plain));
        MapRegionChanges.Update(doc, MapRegionJson.Copy(doc.Regions.Single()), isScene: false);

        Document(Scene("""  "name":"Ledge","flags":{"threa":{"damage":{"sv":4}}} """), doc);

        Assert.IsTrue(new RegionSetupRow(doc.Regions.Single(), []).IsSuggested);
    }

    [TestMethod]
    public async Task Save_OnlyTheOwnerOrAnAdministrator()
    {
        var mapId = await SetupMapAsync(Plain);
        var choice = Choice((await RegionsAsync(mapId)).Single(), terrain: MapTerrain.Difficult);

        SignIn(OtherGm, Roles.GameMaster);
        await Assert.ThrowsAsync<Csla.Security.SecurityException>(() => SaveAsync(mapId, choice));
        SignIn(Alice, Roles.Player);
        await Assert.ThrowsAsync<Csla.Security.SecurityException>(() => SaveAsync(mapId, choice));
        Assert.AreEqual(MapTerrain.Normal, (await RegionsAsync(mapId)).Single().Terrain);

        SignIn(Admin, Roles.Administrator);
        await SaveAsync(mapId, choice);
        Assert.AreEqual(MapTerrain.Difficult, (await RegionsAsync(mapId)).Single().Terrain);
    }
}
