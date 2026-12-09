using System;
using System.Linq;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Agents;
using GameMechanics.Combat;
using GameMechanics.GamePlay;
using GameMechanics.Map;
using GameMechanics.Messaging;
using GameMechanics.Messaging.InMemory;
using GameMechanics.Player;
using GameMechanics.Reference;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Test;

/// <summary>
/// Battle map stage 20 (design/BATTLE_MAP.md "Decisions on #293", "Built (stage 20)"; Rocky 2026-12-08): a species
/// has a size (Medium by default, set in the species editor); a character token's footprint is its species' (Tiny
/// 0.5 m, Small 0.75, Medium 1, Large 2, Huge 3) unless the GM sized that token (<see cref="TokenSizer"/>), wherever a
/// token's size is read (<see cref="MapTokenSize"/>); the defender's size (the target size TV modifier) is filled in
/// from the species, with a map or without; the NPC agent is told sizes.
/// </summary>
[TestClass]
public class MapTokenSizeTests : TestBase
{
    private const double Mps = 1.5;
    private const int Gm = 42;

    protected override void ConfigureAdditionalServices(IServiceCollection services)
    {
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddGameMechanics();
        services.AddInMemoryMessaging();
    }

    private ISceneDal SceneDal => Services!.GetRequiredService<ISceneDal>();
    private ITableDal TableDal => Services!.GetRequiredService<ITableDal>();
    private IDataPortal<T> Portal<T>() where T : Csla.Core.ICslaObject => Services!.GetRequiredService<IDataPortal<T>>();
    private static async Task<string> RefusedAsync(Func<Task> action) =>
        (await Assert.ThrowsAsync<DataPortalException>(action)).BusinessExceptionMessage;

    private sealed record World(Guid TableId, int Archer, int Ogre, int Pixie);

    /// <summary>A table with a human archer, a Large ogre (an NPC) and a Tiny pixie; no map up.</summary>
    private async Task<World> SetupAsync()
    {
        InitServices();
        await SpeciesAsync("Ogre", TargetSize.Large);
        await SpeciesAsync("Pixie", TargetSize.Tiny);
        var archer = await CharacterAsync("Archer", "Human");
        var ogre = await CharacterAsync("Grub", "Ogre", npc: true);
        var pixie = await CharacterAsync("Tink", "Pixie");
        var table = await TableDal.SaveTableAsync(new GameTable
        {
            Id = Guid.NewGuid(), Name = "Field", GameMasterId = Gm, CreatedAt = DateTime.UtcNow,
            Theme = GameSettings.Fantasy, Status = TableStatus.Active
        });
        foreach (var id in new[] { archer, ogre, pixie })
            await TableDal.AddCharacterToTableAsync(new TableCharacter { TableId = table.Id, CharacterId = id, PlayerId = Gm, JoinedAt = DateTime.UtcNow });
        return new World(table.Id, archer, ogre, pixie);
    }

    private async Task SpeciesAsync(string id, TargetSize size)
    {
        var species = await Portal<SpeciesEdit>().CreateAsync();
        species.Id = id;
        species.Name = id;
        species.Description = $"A {id}.";
        species.Size = size;
        species = await species.SaveAsync();
    }

    private async Task<int> CharacterAsync(string name, string species, bool npc = false)
    {
        var c = Portal<CharacterEdit>().Create(Gm);
        c.Name = name;
        c.Species = species;
        c.IsNpc = npc;
        return (await c.SaveAsync()).Id;
    }

    /// <summary>Puts up a 30 × 10 scene (1.5 m squares) with these character tokens (positions in squares; no size of their own).</summary>
    private async Task<int> SceneAsync(Guid tableId, params (int CharacterId, double X, double Y)[] tokens)
    {
        var scene = await SceneDal.AddSceneAsync(new SceneDto
        {
            TableId = tableId,
            Name = "Field",
            Document = new MapDocumentDto { Grid = new MapGridDto { WidthSquares = 30, HeightSquares = 10, MetersPerSquare = Mps } }
        });
        foreach (var (id, x, y) in tokens)
            await SceneDal.AddTokenAsync(new SceneTokenDto { SceneId = scene.Id, CharacterId = id, Name = $"#{id}", X = x, Y = y });
        await TableDal.SetActiveSceneAsync(tableId, scene.Id);
        return scene.Id;
    }

    private async Task<SceneTokenDto> TokenOfAsync(int sceneId, int characterId) =>
        (await SceneDal.GetTokensAsync(sceneId)).Single(t => t.CharacterId == characterId);

    // ----- SpeciesSizes -----

    [TestMethod]
    [DataRow(null, TargetSize.Normal)]
    [DataRow("", TargetSize.Normal)]
    [DataRow("Normal", TargetSize.Normal)]
    [DataRow("Medium", TargetSize.Normal)]
    [DataRow("medium", TargetSize.Normal)]
    [DataRow("Tiny", TargetSize.Tiny)]
    [DataRow("small", TargetSize.Small)]
    [DataRow("Large", TargetSize.Large)]
    [DataRow(" Huge ", TargetSize.Huge)]
    [DataRow("Gigantic", TargetSize.Normal)]
    [DataRow("3", TargetSize.Normal)]
    [DataRow("-1", TargetSize.Normal)]
    [DataRow("+1", TargetSize.Normal)]
    [DataRow(" 0", TargetSize.Normal)]
    [DataRow("4", TargetSize.Normal)]
    [DataRow("Tiny, Huge", TargetSize.Normal)]
    public void Parse_StoredSize_ReadsAsTheSizeElseMedium(string? stored, TargetSize expected)
    {
        Assert.AreEqual(expected, SpeciesSizes.Parse(stored));
    }

    [TestMethod]
    [DataRow("Tiny", true, TargetSize.Tiny)]
    [DataRow("SMALL", true, TargetSize.Small)]
    [DataRow("normal", true, TargetSize.Normal)]
    [DataRow(" Medium ", true, TargetSize.Normal)]
    [DataRow("large", true, TargetSize.Large)]
    [DataRow("Huge", true, TargetSize.Huge)]
    [DataRow(null, false, TargetSize.Normal)]
    [DataRow("", false, TargetSize.Normal)]
    [DataRow("0", false, TargetSize.Normal)]
    [DataRow("2", false, TargetSize.Normal)]
    [DataRow("4", false, TargetSize.Normal)]
    [DataRow("+1", false, TargetSize.Normal)]
    [DataRow("-1", false, TargetSize.Normal)]
    [DataRow("1e0", false, TargetSize.Normal)]
    [DataRow("Tiny, Huge", false, TargetSize.Normal)]
    [DataRow("Gigantic", false, TargetSize.Normal)]
    public void TryParseName_Text_OnlyASizesName(string? text, bool isSize, TargetSize expected)
    {
        Assert.AreEqual(isSize, SpeciesSizes.TryParseName(text, out var size));
        Assert.AreEqual(expected, size);
    }

    [TestMethod]
    public void FootprintAndTvLists_ForDescriptions_MatchTheRules()
    {
        // The MCP tools' descriptions are constants: they must say what the rules give
        Assert.AreEqual(SpeciesSizes.FootprintList, SpeciesSizes.FootprintListText());
        Assert.AreEqual(SpeciesSizes.TvList, SpeciesSizes.TvListText());
    }

    [TestMethod]
    [DataRow(TargetSize.Tiny, 0.5, "Tiny", 2)]
    [DataRow(TargetSize.Small, 0.75, "Small", 1)]
    [DataRow(TargetSize.Normal, 1.0, "Medium", 0)]
    [DataRow(TargetSize.Large, 2.0, "Large", -1)]
    [DataRow(TargetSize.Huge, 3.0, "Huge", -2)]
    public void FootprintMeters_EachSize_RockysFootprintNameAndTvModifier(TargetSize size, double meters, string name, int tv)
    {
        Assert.AreEqual(meters, SpeciesSizes.FootprintMeters(size));
        Assert.AreEqual(name, SpeciesSizes.Name(size));
        Assert.AreEqual(tv, RangeModifiers.GetSizeModifier(size));
        Assert.AreEqual(size, SpeciesSizes.Parse(SpeciesSizes.Store(size)), "What is stored reads back");
    }

    [TestMethod]
    public void Describe_Sizes_NamesMetersAndModifier()
    {
        Assert.AreEqual("Large (2 m, -1 TV)", SpeciesSizes.Describe(TargetSize.Large));
        Assert.AreEqual("Small (0.75 m, +1 TV)", SpeciesSizes.Describe(TargetSize.Small));
        Assert.AreEqual("Medium (1 m)", SpeciesSizes.Describe(TargetSize.Normal));
    }

    // ----- Species -----

    [TestMethod]
    public async Task SpeciesEdit_Size_SavedAndReadBackByEditorListAndCharacter()
    {
        var w = await SetupAsync();

        Assert.AreEqual(TargetSize.Large, (await Portal<SpeciesEdit>().FetchAsync("Ogre")).Size);
        Assert.AreEqual("Large", (await Services!.GetRequiredService<ISpeciesDal>().GetSpeciesAsync("Ogre")).Size);
        var list = await Portal<SpeciesList>().FetchAsync();
        Assert.AreEqual(TargetSize.Tiny, list.Single(s => s.Id == "Pixie").Size);
        Assert.AreEqual(TargetSize.Normal, list.Single(s => s.Id == "Human").Size);
        Assert.AreEqual(TargetSize.Large, (await Portal<CharacterEdit>().FetchAsync(w.Ogre)).SpeciesSize);
        Assert.AreEqual(TargetSize.Normal, (await Portal<CharacterEdit>().FetchAsync(w.Archer)).SpeciesSize);
    }

    [TestMethod]
    public async Task SpeciesEdit_NewSpecies_IsMedium()
    {
        InitServices();

        Assert.AreEqual(TargetSize.Normal, (await Portal<SpeciesEdit>().CreateAsync()).Size);
    }

    [TestMethod]
    public async Task SpeciesEdit_StoredWithoutASize_ReadsAsMediumAndKeepsTheSizeOnSave()
    {
        InitServices();
        var dal = Services!.GetRequiredService<ISpeciesDal>();
        await dal.SaveSpeciesAsync(new Species { Id = "Old", Name = "Old", Description = "Stored before sizes." });

        var species = await Portal<SpeciesEdit>().FetchAsync("Old");
        Assert.AreEqual(TargetSize.Normal, species.Size);
        species.Size = TargetSize.Huge;
        species = await species.SaveAsync();

        Assert.AreEqual(TargetSize.Huge, SpeciesSizes.Parse((await dal.GetSpeciesAsync("Old")).Size));
    }

    [TestMethod]
    public async Task Migration_SeededSpecies_AreStoredAsMedium()
    {
        InitServices(seedData: false);

        // The default species were written before sizes existed; the migration gives them Normal
        var human = await Services!.GetRequiredService<ISpeciesDal>().GetSpeciesAsync("Human");
        Assert.AreEqual("Normal", human.Size);
    }

    [TestMethod]
    public async Task UpdateSpeciesModifiers_SpeciesChanged_SpeciesSizeFollows()
    {
        var w = await SetupAsync();
        var character = await Portal<CharacterEdit>().FetchAsync(w.Archer);
        var ogre = (await Portal<SpeciesList>().FetchAsync()).Single(s => s.Id == "Ogre");

        character.Species = ogre.Id;
        character.UpdateSpeciesModifiers(ogre);

        Assert.AreEqual(TargetSize.Large, character.SpeciesSize);
    }

    // ----- The defender's size -----

    [TestMethod]
    public async Task DefenseOptions_LargeSpecies_FillsInTheSizeWithoutAMap()
    {
        var w = await SetupAsync();
        var ogre = await Portal<CharacterEdit>().FetchAsync(w.Ogre);

        var options = DefenseOptions.For(ogre);
        var data = options.Build(new DefenseChoices());

        Assert.AreEqual(TargetSize.Large, options.Size);
        Assert.AreEqual(TargetSize.Large, data.Size);
    }

    [TestMethod]
    public async Task DefenseOptions_SizeChangedOnTheExchange_TheChoiceWins()
    {
        var w = await SetupAsync();
        var options = DefenseOptions.For(await Portal<CharacterEdit>().FetchAsync(w.Pixie));

        Assert.AreEqual(TargetSize.Tiny, options.Build(new DefenseChoices()).Size);
        Assert.AreEqual(TargetSize.Normal, options.Build(new DefenseChoices { Size = TargetSize.Normal }).Size);
        Assert.AreEqual(TargetSize.Tiny, options.Build(new DefenseChoices { Size = (TargetSize)42 }).Size, "Not a size: the species'");
    }

    [TestMethod]
    [DataRow(TargetSize.Tiny, 10)]
    [DataRow(TargetSize.Normal, 8)]
    [DataRow(TargetSize.Large, 7)]
    [DataRow(TargetSize.Huge, 6)]
    public void ResolveRangedAttack_DefenderSize_ChangesTheTV(TargetSize size, int expectedTV)
    {
        var attacker = new TargetingAttackerData
        {
            ActionType = TargetingActionType.RangedAttack, SkillAS = 10, WeaponName = "Bow", WeaponDamageClass = 1,
            DamageType = DamageType.Projectile, Range = RangeCategory.Medium, CurrentLoadedAmmo = 1
        };
        var defender = new TargetingDefenderData { DefenseType = DefenseType.Passive, DodgeAS = 5, Size = size };

        var result = TargetingResolver.ResolveRangedAttack(attacker, defender,
            new DeterministicDiceRoller().Queue4dFPlusResults(0).SetDefaults(0, 1));

        Assert.AreEqual(expectedTV, result.DefenderTV);
    }

    // ----- The token's footprint -----

    [TestMethod]
    public async Task MapTokenSize_NotSet_TheSpeciesFootprint()
    {
        var w = await SetupAsync();
        var sceneId = await SceneAsync(w.TableId, (w.Archer, 1.5, 1.5), (w.Ogre, 5.5, 1.5), (w.Pixie, 8.5, 1.5));

        Assert.AreEqual(1.0, MapTokenSize.Meters(await TokenOfAsync(sceneId, w.Archer)));
        Assert.AreEqual(2.0, MapTokenSize.Meters(await TokenOfAsync(sceneId, w.Ogre)));
        Assert.AreEqual(0.5, MapTokenSize.Meters(await TokenOfAsync(sceneId, w.Pixie)));
        Assert.AreEqual("Large", (await TokenOfAsync(sceneId, w.Ogre)).Character!.SpeciesSize, "Read with the token");
    }

    [TestMethod]
    public void MapTokenSize_ObjectsAndGmSizes_TheirOwn()
    {
        var large = new SceneTokenCharacterDto { SpeciesSize = "Large" };

        Assert.AreEqual(1.0, MapTokenSize.Meters(new SceneTokenDto { Kind = SceneTokenKind.Object }), "An object without a size: 1 m");
        Assert.AreEqual(1.2, MapTokenSize.Meters(new SceneTokenDto { Kind = SceneTokenKind.Object, SizeMeters = 1.2 }));
        Assert.AreEqual(1.0, MapTokenSize.Meters(new SceneTokenDto { Kind = SceneTokenKind.Character, Character = large, SizeMeters = 1.0 }),
            "A GM-set 1 m is not the species' 2 m");
        Assert.IsTrue(MapTokenSize.SetByGm(new SceneTokenDto { Kind = SceneTokenKind.Character, SizeMeters = 1.0 }));
        Assert.IsFalse(MapTokenSize.SetByGm(new SceneTokenDto { Kind = SceneTokenKind.Character }));
        Assert.AreEqual(1.0, MapTokenSize.Meters(new SceneTokenDto { Kind = SceneTokenKind.Character }), "Its character gone: Medium");
    }

    [TestMethod]
    public async Task GetFactsAsync_LargeTarget_DistanceEdgeToEdgeFromItsFootprint()
    {
        var w = await SetupAsync();
        // 11 squares = 16.5 m between middles; a 1 m archer and a 2 m ogre: 15 m edge to edge
        await SceneAsync(w.TableId, (w.Archer, 1.5, 1.5), (w.Ogre, 12.5, 1.5), (w.Pixie, 12.5, 4.5));

        var facts = await Services!.GetRequiredService<MapQueries>().GetFactsAsync(w.TableId, w.Archer, [w.Ogre, w.Pixie]);

        Assert.AreEqual(15.0, facts[w.Ogre].Meters, 1e-9);
        var pixieMiddles = Math.Sqrt(11 * 11 + 3 * 3) * Mps;
        Assert.AreEqual(pixieMiddles - 0.5 - 0.25, facts[w.Pixie].Meters, 1e-9, "A 0.5 m pixie");
    }

    [TestMethod]
    public async Task GetFactsAsync_HugeTargetTwoSquaresAway_InMeleeReach()
    {
        var w = await SetupAsync();
        var ogreSpecies = await Portal<SpeciesEdit>().FetchAsync("Ogre");
        ogreSpecies.Size = TargetSize.Huge;
        ogreSpecies = await ogreSpecies.SaveAsync();
        // Two squares = 3 m between middles: a 3 m ogre's edge is 1 m from the archer's; a human there is 2 m away
        await SceneAsync(w.TableId, (w.Archer, 1.5, 1.5), (w.Ogre, 3.5, 1.5), (w.Pixie, 1.5, 3.5));

        var facts = await Services!.GetRequiredService<MapQueries>().GetFactsAsync(w.TableId, w.Archer, [w.Ogre, w.Pixie]);

        Assert.AreEqual(1.0, facts[w.Ogre].Meters, 1e-9);
        Assert.IsTrue(facts[w.Ogre].InMeleeReach);
        Assert.IsFalse(facts[w.Pixie].InMeleeReach, "A tiny pixie two squares away isn't");
    }

    [TestMethod]
    public async Task SceneView_Tokens_SpeciesFootprintAndWhetherTheGmSizedIt()
    {
        var w = await SetupAsync();
        await SceneAsync(w.TableId, (w.Archer, 1.5, 1.5), (w.Ogre, 5.5, 1.5));

        var view = await Portal<SceneView>().FetchAsync(w.TableId);

        var ogre = view.Tokens!.Single(t => t.CharacterId == w.Ogre);
        Assert.AreEqual(2.0, ogre.SizeMeters);
        Assert.AreEqual(TargetSize.Large, ogre.SpeciesSize);
        Assert.IsFalse(ogre.SizeSetByGm);
        Assert.AreEqual(1.0, view.Tokens!.Single(t => t.CharacterId == w.Archer).SizeMeters);
    }

    [TestMethod]
    public async Task TokensIn_CircleNearALargeToken_TakesItsFootprint()
    {
        var w = await SetupAsync();
        await SceneAsync(w.TableId, (w.Archer, 1.5, 1.5), (w.Ogre, 10.5, 1.5));
        var view = await Portal<SceneView>().FetchAsync(w.TableId);

        // A 2.2 m circle 2 squares (3 m) from each one's middle: the 2 m ogre's edge is 2 m away (inside), the
        // 1 m archer's 2.5 m (outside)
        var nearOgre = new MapTemplate(MapTemplateKind.Circle, 8.5, 1.5, 0, 0, 2.2);
        var nearArcher = new MapTemplate(MapTemplateKind.Circle, 3.5, 1.5, 0, 0, 2.2);

        Assert.IsTrue(nearOgre.TokensIn(view).Any(t => t.CharacterId == w.Ogre));
        Assert.IsFalse(nearArcher.TokensIn(view).Any(t => t.CharacterId == w.Archer));
    }

    [TestMethod]
    public async Task TokenPlacer_NewToken_NoSizeOfItsOwn()
    {
        var w = await SetupAsync();
        var sceneId = await SceneAsync(w.TableId);

        await Portal<TokenPlacer>().ExecuteAsync(w.TableId, w.Ogre, 4.5, 4.5);

        var token = await TokenOfAsync(sceneId, w.Ogre);
        Assert.AreEqual(0.0, token.SizeMeters);
        Assert.AreEqual(2.0, MapTokenSize.Meters(token));
    }

    [TestMethod]
    public async Task SpeciesSizeChanged_TokensFollowWithoutBeingTouched()
    {
        var w = await SetupAsync();
        var sceneId = await SceneAsync(w.TableId, (w.Ogre, 5.5, 1.5));
        var species = await Portal<SpeciesEdit>().FetchAsync("Ogre");

        species.Size = TargetSize.Small;
        species = await species.SaveAsync();

        Assert.AreEqual(0.75, MapTokenSize.Meters(await TokenOfAsync(sceneId, w.Ogre)));
    }

    [TestMethod]
    public async Task SpeciesEdit_SizeChanged_MapsWithItsTokensRedraw()
    {
        var w = await SetupAsync();
        var sceneId = await SceneAsync(w.TableId, (w.Archer, 1.5, 1.5), (w.Ogre, 5.5, 1.5));
        var otherTable = await TableDal.SaveTableAsync(new GameTable
        {
            Id = Guid.NewGuid(), Name = "Elsewhere", GameMasterId = Gm, CreatedAt = DateTime.UtcNow,
            Theme = GameSettings.Fantasy, Status = TableStatus.Active
        });
        await SceneAsync(otherTable.Id, (w.Pixie, 1.5, 1.5));
        var updates = new System.Collections.Generic.List<MapUpdateMessage>();
        var service = Services!.GetRequiredService<IMapUpdateService>();
        using var here = service.Subscribe(w.TableId, updates.Add);
        using var there = service.Subscribe(otherTable.Id, updates.Add);

        // Saved without a size change: nothing redraws
        var species = await Portal<SpeciesEdit>().FetchAsync("Ogre");
        species.Description = "Big.";
        species = await species.SaveAsync();
        Assert.AreEqual(0, updates.Count, "No size change, no update");

        species.Size = TargetSize.Huge;
        species = await species.SaveAsync();

        Assert.AreEqual(1, updates.Count, "Only the map with an ogre's token");
        Assert.AreEqual(w.TableId, updates[0].TableId);
        Assert.AreEqual(sceneId, updates[0].SceneId);
        Assert.AreEqual(MapUpdateKind.TokensChanged, updates[0].Kind);
    }

    [TestMethod]
    public async Task SpeciesEdit_Deleted_ItsTokensMediumAndTheirMapsRedraw()
    {
        var w = await SetupAsync();
        var sceneId = await SceneAsync(w.TableId, (w.Archer, 1.5, 1.5), (w.Ogre, 5.5, 1.5));
        var updates = new System.Collections.Generic.List<MapUpdateMessage>();
        using var _ = Services!.GetRequiredService<IMapUpdateService>().Subscribe(w.TableId, updates.Add);

        await Portal<SpeciesEdit>().DeleteAsync("Ogre");

        Assert.AreEqual(1.0, MapTokenSize.Meters(await TokenOfAsync(sceneId, w.Ogre)), "An unknown species is Medium");
        Assert.AreEqual(1, updates.Count);
        Assert.AreEqual(sceneId, updates[0].SceneId);
        Assert.AreEqual(MapUpdateKind.TokensChanged, updates[0].Kind);
    }

    [TestMethod]
    public async Task SpeciesEdit_NewOverAStoredId_ComparesWithTheStoredSize()
    {
        var w = await SetupAsync();
        var sceneId = await SceneAsync(w.TableId, (w.Ogre, 5.5, 1.5));
        var updates = new System.Collections.Generic.List<MapUpdateMessage>();
        using var _ = Services!.GetRequiredService<IMapUpdateService>().Subscribe(w.TableId, updates.Add);

        // A new species saved under the ogres' id replaces the stored one: still Large, nothing redraws
        await SpeciesAsync("Ogre", TargetSize.Large);
        Assert.AreEqual(0, updates.Count, "The same size as stored");

        await SpeciesAsync("Ogre", TargetSize.Small);
        Assert.AreEqual(1, updates.Count);
        Assert.AreEqual(sceneId, updates[0].SceneId);
        Assert.AreEqual(0.75, MapTokenSize.Meters(await TokenOfAsync(sceneId, w.Ogre)));
    }

    // ----- The character's species size -----

    [TestMethod]
    public async Task CharacterEdit_CreatedWithoutItsSpecies_SavedWithTheStoredSpeciesSize()
    {
        InitServices();
        var human = await Portal<SpeciesEdit>().FetchAsync("Human");
        human.Size = TargetSize.Large;
        human = await human.SaveAsync();

        var c = Portal<CharacterEdit>().Create(Gm);
        c.Name = "Big";
        Assert.AreEqual("Human", c.Species);
        c = await c.SaveAsync();

        Assert.AreEqual(TargetSize.Large, c.SpeciesSize, "Human's stored size, read on the save");
        Assert.AreEqual(TargetSize.Large, (await Portal<CharacterEdit>().FetchAsync(c.Id)).SpeciesSize);
    }

    [TestMethod]
    public async Task CharacterEdit_SpeciesSetDirectly_SizeFollowsOnTheSave()
    {
        var w = await SetupAsync();
        var archer = await Portal<CharacterEdit>().FetchAsync(w.Archer);
        Assert.AreEqual(TargetSize.Normal, archer.SpeciesSize);

        archer.Species = "Pixie";
        archer = await archer.SaveAsync();

        Assert.AreEqual(TargetSize.Tiny, archer.SpeciesSize);

        archer.Species = "NoSuchSpecies";
        archer = await archer.SaveAsync();
        Assert.AreEqual(TargetSize.Normal, archer.SpeciesSize, "A species not stored is Medium");
    }

    // ----- TokenSizer (the GM's own size) -----

    [TestMethod]
    public async Task TokenSizer_GmSizesAToken_ItsSizeThenBackToTheSpecies()
    {
        var w = await SetupAsync();
        var sceneId = await SceneAsync(w.TableId, (w.Archer, 1.5, 1.5), (w.Ogre, 12.5, 1.5));
        var tokenId = (await TokenOfAsync(sceneId, w.Ogre)).Id;
        var updates = new System.Collections.Generic.List<MapUpdateMessage>();
        using var _ = Services!.GetRequiredService<IMapUpdateService>().Subscribe(w.TableId, updates.Add);

        var sized = await Portal<TokenSizer>().ExecuteAsync(w.TableId, tokenId, (double?)3.0);

        Assert.AreEqual(3.0, sized.SizeMeters);
        Assert.AreEqual(3.0, MapTokenSize.Meters(await TokenOfAsync(sceneId, w.Ogre)));
        Assert.AreEqual(14.5, (await Services!.GetRequiredService<MapQueries>().GetFactsAsync(w.TableId, w.Archer, w.Ogre)).Meters, 1e-9,
            "Distances use the GM's size");
        Assert.IsTrue((await Portal<SceneView>().FetchAsync(w.TableId)).Tokens!.Single(t => t.CharacterId == w.Ogre).SizeSetByGm);
        Assert.IsTrue(updates.Any(u => u.Kind == MapUpdateKind.TokensChanged && u.SceneId == sceneId));

        // A GM-set 1 m stays 1 m (not the species' 2 m)
        await Portal<TokenSizer>().ExecuteAsync(w.TableId, tokenId, (double?)1.0);
        Assert.AreEqual(1.0, MapTokenSize.Meters(await TokenOfAsync(sceneId, w.Ogre)));

        var back = await Portal<TokenSizer>().ExecuteAsync(w.TableId, tokenId, (double?)null);
        Assert.AreEqual(2.0, back.SizeMeters);
        Assert.AreEqual(0.0, (await TokenOfAsync(sceneId, w.Ogre)).SizeMeters, "Not set again");
    }

    [TestMethod]
    [DataRow(100.0, 20.0)]
    [DataRow(0.01, 0.2)]
    [DataRow(0.0, 0.2)]
    [DataRow(-5.0, 0.2)]
    [DataRow(1.23456, 1.235)]
    public void Stored_GivenSize_KeptWithinBounds(double given, double stored)
    {
        Assert.AreEqual(stored, TokenSizer.Stored(given), 1e-9);
        Assert.AreEqual(0.0, TokenSizer.Stored(null), "Null: back to the species' size");
    }

    [TestMethod]
    [DataRow(double.NaN)]
    [DataRow(double.PositiveInfinity)]
    [DataRow(double.NegativeInfinity)]
    public async Task TokenSizer_NotAFiniteSize_RefusedAndTheSizeKept(double given)
    {
        var w = await SetupAsync();
        var sceneId = await SceneAsync(w.TableId, (w.Ogre, 5.5, 1.5));
        var tokenId = (await TokenOfAsync(sceneId, w.Ogre)).Id;
        await Portal<TokenSizer>().ExecuteAsync(w.TableId, tokenId, (double?)3.0);

        Assert.AreEqual(TokenSizer.NotASize,
            await RefusedAsync(() => Portal<TokenSizer>().ExecuteAsync(w.TableId, tokenId, (double?)given)));
        Assert.AreEqual(3.0, (await TokenOfAsync(sceneId, w.Ogre)).SizeMeters, "Not put back to the species' size");
    }

    [TestMethod]
    public async Task TokenSizer_ObjectToken_Refused()
    {
        var w = await SetupAsync();
        var sceneId = await SceneAsync(w.TableId);
        var crate = await SceneDal.AddTokenAsync(new SceneTokenDto { SceneId = sceneId, Kind = SceneTokenKind.Object, Name = "Crate", SizeMeters = 1.2 });

        Assert.AreEqual(TokenSizer.NotACharacter,
            await RefusedAsync(() => Portal<TokenSizer>().ExecuteAsync(w.TableId, crate.Id, (double?)2.0)));
        Assert.AreEqual(1.2, (await SceneDal.GetTokenAsync(crate.Id))!.SizeMeters);
    }

    [TestMethod]
    public async Task TokenSizer_TokenOfAnotherTableOrGone_Refused()
    {
        var w = await SetupAsync();
        var other = await TableDal.SaveTableAsync(new GameTable
        {
            Id = Guid.NewGuid(), Name = "Elsewhere", GameMasterId = Gm, CreatedAt = DateTime.UtcNow, Theme = GameSettings.Fantasy, Status = TableStatus.Active
        });
        var sceneId = await SceneAsync(other.Id, (w.Ogre, 1.5, 1.5));
        var tokenId = (await TokenOfAsync(sceneId, w.Ogre)).Id;

        Assert.AreEqual(SceneMessages.TokenGone, await RefusedAsync(() => Portal<TokenSizer>().ExecuteAsync(w.TableId, tokenId, (double?)2.0)));
        Assert.AreEqual(SceneMessages.TokenGone, await RefusedAsync(() => Portal<TokenSizer>().ExecuteAsync(w.TableId, Guid.NewGuid(), (double?)2.0)));
        Assert.AreEqual(0.0, (await SceneDal.GetTokenAsync(tokenId))!.SizeMeters);
    }

    [TestMethod]
    public async Task TokenSizer_PlayerOrAnotherGm_Denied()
    {
        var w = await SetupAsync();
        var sceneId = await SceneAsync(w.TableId, (w.Ogre, 1.5, 1.5));
        var tokenId = (await TokenOfAsync(sceneId, w.Ogre)).Id;

        SignIn(7, Roles.Player);
        await Assert.ThrowsAsync<Csla.Security.SecurityException>(() => Portal<TokenSizer>().ExecuteAsync(w.TableId, tokenId, (double?)2.0));
        SignIn(8, Roles.GameMaster);
        await Assert.ThrowsAsync<Csla.Security.SecurityException>(() => Portal<TokenSizer>().ExecuteAsync(w.TableId, tokenId, (double?)2.0));
    }

    // ----- The NPC agent -----

    [TestMethod]
    public async Task GetSurroundings_Tokens_ReportTheirSizes()
    {
        var w = await SetupAsync();
        var sceneId = await SceneAsync(w.TableId, (w.Ogre, 1.5, 1.5), (w.Archer, 5.5, 1.5), (w.Pixie, 7.5, 1.5));
        await Portal<TokenSizer>().ExecuteAsync(w.TableId, (await TokenOfAsync(sceneId, w.Archer)).Id, (double?)1.5);
        SignInAsAgent(w.TableId);

        var s = await Services!.GetRequiredService<NpcAgentActions>().GetSurroundingsAsync(w.TableId, w.Ogre);

        Assert.AreEqual((2.0, "Large"), (s.SizeMeters, s.Size));
        var archer = s.Sees.Single(t => t.CharacterId == w.Archer);
        Assert.AreEqual((1.5, "Medium"), (archer.SizeMeters, archer.Size), "The GM's size; the species' size for the rules");
        var pixie = s.Sees.Single(t => t.CharacterId == w.Pixie);
        Assert.AreEqual((0.5, "Tiny"), (pixie.SizeMeters, pixie.Size));
        // 6 squares = 9 m between middles: 9 - 1 - 0.25 to the pixie's edge
        Assert.AreEqual(7.75, pixie.Meters, 0.051, "Rounded to a tenth");
    }

    [TestMethod]
    public async Task GetNpc_Size_TheSpeciesSize()
    {
        var w = await SetupAsync();
        SignInAsAgent(w.TableId);

        var npc = await Services!.GetRequiredService<NpcAgentView>().GetNpcAsync(w.TableId, w.Ogre);

        Assert.AreEqual("Large", npc.Size);
    }
}
