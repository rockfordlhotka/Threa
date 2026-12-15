using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Linq;
using System.Threading.Tasks;
using Threa.Dal;
using Threa.Dal.Dto;
using Threa.Dal.Sqlite;

namespace GameMechanics.Test;

/// <summary>
/// The SQLite DAL's schema initializer, units of work, cascading deletes and in-place updates.
/// </summary>
[TestClass]
public class DalHardeningTests : TestBase
{
    private SqliteDatabase Db => Services!.GetRequiredService<SqliteDatabase>();

    private async Task<long> CountAsync(string sql)
    {
        using var connection = Db.Open();
        using var command = connection.CreateCommand(sql);
        return Convert.ToInt64(await command.ExecuteScalarAsync());
    }

    private async Task ExecuteAsync(string sql)
    {
        using var connection = Db.Open();
        using var command = connection.CreateCommand(sql);
        await command.ExecuteNonQueryAsync();
    }

    private async Task<(Character character, GameTable table)> SeedCharacterAtTableAsync()
    {
        var player = await AddPlayerAsync(new Threa.Dal.Dto.Player { Email = "alice", Name = "Alice" });
        var character = await Services!.GetRequiredService<ICharacterDal>()
            .SaveCharacterAsync(new Character { PlayerId = player.Id, Name = "Thorn", Species = "Human" });
        var tableDal = Services!.GetRequiredService<ITableDal>();
        var table = await tableDal.SaveTableAsync(new GameTable { Id = Guid.NewGuid(), Name = "Friday game", GameMasterId = 99 });
        await tableDal.AddCharacterToTableAsync(new TableCharacter
        {
            TableId = table.Id,
            CharacterId = character.Id,
            PlayerId = player.Id,
            JoinedAt = DateTime.UtcNow,
            ConnectionStatus = ConnectionStatus.Connected
        });
        return (character, table);
    }

    // ---- Schema ----

    [TestMethod]
    public async Task EnsureSchema_NewDatabase_CreatesEveryTableAtCurrentVersion()
    {
        InitServices(seedData: false);

        Db.EnsureSchema();

        foreach (var table in new[] { "Players", "Characters", "Images", "ItemTemplates", "CharacterItems",
                     "EffectDefinitions", "CharacterEffects", "ItemEffects", "Skills", "JoinRequests", "CharacterMana",
                     "SpellDefinitions", "SpellLocations", "LocationEffects", "EffectTemplates", "Species",
                     "MagicSchools", "GameTables", "TableCharacters", "TableNpcs" })
        {
            Assert.AreEqual(1, await CountAsync($"SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = '{table}'"), table);
        }
        Assert.AreEqual(SqliteDatabase.SchemaVersion, await CountAsync("SELECT MAX(Version) FROM SchemaVersion"));
        Assert.IsGreaterThan(0, await CountAsync("SELECT COUNT(*) FROM EffectTemplates"));
    }

    // Migration 26 (design/POWERS.md stage 1): the Dark school, and a mana gathering skill for every school (a
    // GM-added one too); a skill the GM already made under a mana skill's id is kept
    [TestMethod]
    public async Task EnsureSchema_VersionTwentyFiveDatabase_AddsDarkAndEverySchoolsManaSkill()
    {
        InitServices(seedData: false);
        Db.EnsureSchema();
        await ExecuteAsync(@"
            DELETE FROM SchemaVersion WHERE Version >= 26;
            DELETE FROM MagicSchools WHERE Id = 'dark';
            DELETE FROM Skills WHERE json_extract(Json, '$.Category') = 10;
            INSERT INTO MagicSchools (Id, Name, Json) VALUES ('storm', 'Storm', '{""Id"":""storm"",""Name"":""Storm"",""ManaSkillId"":""""}');
            INSERT INTO Skills (Id, Name, Json) VALUES ('fire-mana', 'Fire Mana', '{""Id"":""fire-mana"",""Name"":""Fire Mana"",""Category"":10,""PrimaryAttribute"":""WIL""}');");

        // A database instance checks its schema once: open the file again, as an app restart would
        SqliteConnection.ClearAllPools();
        var services = new ServiceCollection();
        services.AddTestSqlite(DbPath!);
        await using (var restarted = services.BuildServiceProvider())
            restarted.GetRequiredService<SqliteDatabase>().EnsureSchema();

        Assert.AreEqual(SqliteDatabase.SchemaVersion, await CountAsync("SELECT MAX(Version) FROM SchemaVersion"));
        Assert.AreEqual(1, await CountAsync("SELECT COUNT(*) FROM MagicSchools WHERE Id = 'dark' AND json_extract(Json, '$.IsCore') = 1"));
        Assert.AreEqual(1, await CountAsync("SELECT COUNT(*) FROM MagicSchools WHERE Id = 'storm' AND json_extract(Json, '$.ManaSkillId') = 'storm-mana'"));
        async Task<long> SkillsWith(string where) => await CountAsync($"SELECT COUNT(*) FROM Skills WHERE {where}");
        Assert.AreEqual(6, await SkillsWith("json_extract(Json, '$.Category') = 10"), "five core schools and the GM's");
        Assert.AreEqual(1, await SkillsWith("Id = 'dark-mana' AND json_extract(Json, '$.PrimaryAttribute') = 'INT/PHY'"));
        Assert.AreEqual(1, await SkillsWith("Id = 'storm-mana' AND json_extract(Json, '$.PrimaryAttribute') = 'WIL'"));
        Assert.AreEqual(1, await SkillsWith("Id = 'fire-mana' AND json_extract(Json, '$.PrimaryAttribute') = 'WIL'"), "the GM's own skill is kept");
    }

    // Migration 27: a database that ran migration 26 when it still seeded "shadow" gets "dark" in its place
    [TestMethod]
    public async Task EnsureSchema_ShadowFromFirstMigration26_BecomesDark()
    {
        InitServices(seedData: false);
        Db.EnsureSchema();
        await ExecuteAsync(@"
            DELETE FROM SchemaVersion WHERE Version >= 27;
            DELETE FROM MagicSchools WHERE Id = 'dark';
            DELETE FROM Skills WHERE Id = 'dark-mana';
            INSERT INTO MagicSchools (Id, Name, Json) VALUES ('shadow', 'Shadow', '{""Id"":""shadow"",""Name"":""Shadow"",""IsCore"":true,""ManaSkillId"":""shadow-mana""}');
            INSERT INTO Skills (Id, Name, Json) VALUES ('shadow-mana', 'Shadow Mana', '{""Id"":""shadow-mana"",""Name"":""Shadow Mana"",""Category"":10}');");

        SqliteConnection.ClearAllPools();
        var services = new ServiceCollection();
        services.AddTestSqlite(DbPath!);
        await using (var restarted = services.BuildServiceProvider())
            restarted.GetRequiredService<SqliteDatabase>().EnsureSchema();

        Assert.AreEqual(0, await CountAsync("SELECT COUNT(*) FROM MagicSchools WHERE Id = 'shadow'"));
        Assert.AreEqual(1, await CountAsync("SELECT COUNT(*) FROM MagicSchools WHERE Id = 'dark' AND json_extract(Json, '$.IsCore') = 1 AND json_extract(Json, '$.ManaSkillId') = 'dark-mana'"));
        Assert.AreEqual(0, await CountAsync("SELECT COUNT(*) FROM Skills WHERE Id = 'shadow-mana'"));
        Assert.AreEqual(1, await CountAsync("SELECT COUNT(*) FROM Skills WHERE Id = 'dark-mana' AND json_extract(Json, '$.PrimaryAttribute') = 'INT/PHY'"));
    }

    // Migration 28 (powers stage 2c): a light's burn time moves into its fuel pool, on templates and items
    [TestMethod]
    public async Task EnsureSchema_BurnSecondsFromBeforeMigration28_BecomeFuelPools()
    {
        InitServices(seedData: false);
        Db.EnsureSchema();
        await ExecuteAsync(@"
            DELETE FROM SchemaVersion WHERE Version >= 28;
            INSERT INTO ItemTemplates (Id, Json) VALUES (900, '{""Id"":900,""Name"":""Lantern"",""BurnSeconds"":3600}'), (901, '{""Id"":901,""Name"":""Rock"",""BurnSeconds"":null}');
            INSERT INTO CharacterItems (Id, OwnerCharacterId, Json) VALUES
                ('a', 1, '{""Id"":""a"",""ItemTemplateId"":900,""BurnSeconds"":1200}'),
                ('b', 1, '{""Id"":""b"",""ItemTemplateId"":900,""BurnSeconds"":null}'),
                ('c', 1, '{""Id"":""c"",""ItemTemplateId"":900}');");

        SqliteConnection.ClearAllPools();
        var services = new ServiceCollection();
        services.AddTestSqlite(DbPath!);
        await using (var restarted = services.BuildServiceProvider())
            restarted.GetRequiredService<SqliteDatabase>().EnsureSchema();

        Assert.AreEqual(1, await CountAsync("SELECT COUNT(*) FROM ItemTemplates WHERE Id = 900 AND json_extract(Json, '$.Pools[0].Kind') = 'fuel' AND json_extract(Json, '$.Pools[0].Max') = 3600"));
        Assert.AreEqual(0, await CountAsync("SELECT COUNT(*) FROM ItemTemplates WHERE json_type(Json, '$.BurnSeconds') IS NOT NULL"));
        Assert.AreEqual(0, await CountAsync("SELECT COUNT(*) FROM ItemTemplates WHERE Id = 901 AND json_type(Json, '$.Pools') IS NOT NULL"));
        Assert.AreEqual(1, await CountAsync("SELECT COUNT(*) FROM CharacterItems WHERE Id = 'a' AND json_extract(Json, '$.Pools.fuel.Current') = 1200"));
        Assert.AreEqual(2, await CountAsync("SELECT COUNT(*) FROM CharacterItems WHERE Id IN ('b', 'c') AND json_type(Json, '$.Pools') IS NULL"), "no burn time stored: full");
        Assert.AreEqual(0, await CountAsync("SELECT COUNT(*) FROM CharacterItems WHERE json_type(Json, '$.BurnSeconds') IS NOT NULL"));
    }

    // Migration 30 (powers stage 4): a Skillwire's chip slots become a group of chip sockets
    [TestMethod]
    public async Task EnsureSchema_ChipSlotsFromBeforeMigration30_BecomeChipSockets()
    {
        InitServices(seedData: false);
        Db.EnsureSchema();
        await ExecuteAsync(@"
            DELETE FROM SchemaVersion WHERE Version >= 30;
            INSERT INTO ItemTemplates (Id, Json) VALUES (910, '{""Id"":910,""Name"":""Skillwire"",""MaxChipSlots"":4}'), (911, '{""Id"":911,""Name"":""Rock"",""MaxChipSlots"":null}');");

        SqliteConnection.ClearAllPools();
        var services = new ServiceCollection();
        services.AddTestSqlite(DbPath!);
        await using (var restarted = services.BuildServiceProvider())
            restarted.GetRequiredService<SqliteDatabase>().EnsureSchema();

        Assert.AreEqual(1, await CountAsync("SELECT COUNT(*) FROM ItemTemplates WHERE Id = 910 AND json_extract(Json, '$.Sockets[0].Count') = 4 AND json_extract(Json, '$.Sockets[0].Kinds[0]') = 'chip'"));
        Assert.AreEqual(0, await CountAsync("SELECT COUNT(*) FROM ItemTemplates WHERE json_type(Json, '$.MaxChipSlots') IS NOT NULL"));
        Assert.AreEqual(0, await CountAsync("SELECT COUNT(*) FROM ItemTemplates WHERE Id = 911 AND json_type(Json, '$.Sockets') IS NOT NULL"));
        var template = await Services!.GetRequiredService<IItemTemplateDal>().GetTemplateAsync(910);
        Assert.AreEqual(4, template.MaxChipSlots);
    }

    // Migration 13 (battle map stage 10): exploration rows stage 5 made for NPCs (the GM's fog brush)
    // become NPC rows, so they never feed the party's Shared vision
    [TestMethod]
    public async Task EnsureSchema_VersionTwelveDatabase_MarksNpcsExplorationRowsAsNpcRows()
    {
        InitServices(seedData: false);
        Db.EnsureSchema();
        await ExecuteAsync(@"
            DELETE FROM SchemaVersion WHERE Version >= 13;
            INSERT INTO Characters (Id, PlayerId, Json) VALUES (600, 1, '{""Name"":""Goblin"",""IsNpc"":true}'), (601, 1, '{""Name"":""Alia"",""IsNpc"":false}');
            INSERT INTO SceneExploration (SceneId, CharacterId, Columns, Rows, CellSize, Mask, LastSeen, UpdatedAt, IsNpc) VALUES
                (1, 600, 1, 1, 0.5, x'00', '[]', '2026-12-07T00:00:00Z', 0),
                (1, 601, 1, 1, 0.5, x'00', '[]', '2026-12-07T00:00:00Z', 0);");

        // A database instance checks its schema once: open the file again, as an app restart would
        SqliteConnection.ClearAllPools();
        var services = new ServiceCollection();
        services.AddTestSqlite(DbPath!);
        await using (var restarted = services.BuildServiceProvider())
            restarted.GetRequiredService<SqliteDatabase>().EnsureSchema();

        Assert.AreEqual(1, await CountAsync("SELECT IsNpc FROM SceneExploration WHERE CharacterId = 600"));
        Assert.AreEqual(0, await CountAsync("SELECT IsNpc FROM SceneExploration WHERE CharacterId = 601"), "a player character's row stays the party's");
    }

    // Migration 19 (battle map stage 16): every skill definition gets a sight setting by its id or category; a
    // setting the GM chose is kept
    [TestMethod]
    public async Task EnsureSchema_VersionEighteenDatabase_GivesEachSkillItsSightSetting()
    {
        InitServices(seedData: false);
        Db.EnsureSchema();
        await ExecuteAsync(@"
            DELETE FROM SchemaVersion WHERE Version >= 19;
            INSERT OR REPLACE INTO Skills (Id, Name, Json) VALUES
                ('awareness', 'Awareness', '{""Id"":""awareness"",""Name"":""Awareness"",""Category"":0}'),
                ('hiding', 'Hiding', '{""Id"":""hiding"",""Name"":""Hiding"",""Category"":2}'),
                ('lockpick', 'Lockpick', '{""Id"":""lockpick"",""Name"":""Lockpick"",""Category"":99}'),
                ('reading-already-speak', 'Reading (already speak)', '{""Id"":""reading-already-speak"",""Name"":""Reading (already speak)"",""Category"":5}'),
                ('archery', 'Archery', '{""Id"":""archery"",""Name"":""Archery"",""Category"":1}'),
                ('conning', 'Conning', '{""Id"":""conning"",""Name"":""Conning"",""Category"":3}'),
                ('chef', 'Chef', '{""Id"":""chef"",""Name"":""Chef"",""Category"":4,""Sight"":0}');");

        // A database instance checks its schema once: open the file again, as an app restart would
        SqliteConnection.ClearAllPools();
        var services = new ServiceCollection();
        services.AddTestSqlite(DbPath!);
        await using (var restarted = services.BuildServiceProvider())
            restarted.GetRequiredService<SqliteDatabase>().EnsureSchema();

        Assert.AreEqual(SqliteDatabase.SchemaVersion, await CountAsync("SELECT MAX(Version) FROM SchemaVersion"));
        async Task<SkillSight> SightOf(string id) => (SkillSight)await CountAsync($"SELECT json_extract(Json, '$.Sight') FROM Skills WHERE Id = '{id}'");
        Assert.AreEqual(SkillSight.UsesSight, await SightOf("awareness"));
        Assert.AreEqual(SkillSight.Stealth, await SightOf("hiding"));
        Assert.AreEqual(SkillSight.FineVisualWork, await SightOf("lockpick"));
        Assert.AreEqual(SkillSight.Reading, await SightOf("reading-already-speak"));
        Assert.AreEqual(SkillSight.UsesSight, await SightOf("archery"));
        Assert.AreEqual(SkillSight.NotAffected, await SightOf("conning"));
        Assert.AreEqual(SkillSight.NotAffected, await SightOf("chef"), "a setting already there (the GM's) is kept");
        var awareness = await Services!.GetRequiredService<ISkillDal>().GetSkillAsync("awareness");
        Assert.AreEqual(SkillSight.UsesSight, awareness!.Sight, "the DAL reads it");
    }

    // The reach migration (battle map stage 17, migration 21; Rocky 2026-12-08): polearm and spear
    // weapon templates reach Range 2; a staff, a javelin, other weapons and a reach already set are left alone
    [TestMethod]
    public async Task EnsureSchema_BeforeTheReachMigration_PolearmsAndSpearsReachTwo()
    {
        InitServices(seedData: false);
        Db.EnsureSchema();
        await ExecuteAsync($@"
            DELETE FROM SchemaVersion WHERE Version >= 21;
            INSERT INTO ItemTemplates (Id, Json) VALUES
                (701, '{{""Name"":""Pike"",""ItemType"":1,""WeaponType"":8,""RelatedSkill"":""polearms""}}'),
                (702, '{{""Name"":""Halberd"",""ItemType"":1,""WeaponType"":8,""RelatedSkill"":""polearms""}}'),
                (703, '{{""Name"":""Spear"",""ItemType"":1,""WeaponType"":10,""RelatedSkill"":""staff""}}'),
                (704, '{{""Name"":""Bec de corbin"",""ItemType"":1,""WeaponType"":4}}'),
                (705, '{{""Name"":""Staff"",""ItemType"":1,""WeaponType"":8,""RelatedSkill"":""polearms""}}'),
                (706, '{{""Name"":""Javelin"",""ItemType"":1,""WeaponType"":10,""RelatedSkill"":""staff""}}'),
                (707, '{{""Name"":""Spiked club"",""ItemType"":1,""WeaponType"":3}}'),
                (708, '{{""Name"":""Long sword"",""ItemType"":1,""WeaponType"":1}}'),
                (709, '{{""Name"":""Spear rack"",""ItemType"":0}}'),
                (710, '{{""Name"":""Boar spear"",""ItemType"":1,""WeaponType"":4,""Reach"":1}}');");

        // A database instance checks its schema once: open the file again, as an app restart would
        SqliteConnection.ClearAllPools();
        var services = new ServiceCollection();
        services.AddTestSqlite(DbPath!);
        await using (var restarted = services.BuildServiceProvider())
            restarted.GetRequiredService<SqliteDatabase>().EnsureSchema();

        Assert.AreEqual(SqliteDatabase.SchemaVersion, await CountAsync("SELECT MAX(Version) FROM SchemaVersion"));
        async Task<long> ReachOf(int id) => await CountAsync($"SELECT COALESCE(json_extract(Json, '$.Reach'), 0) FROM ItemTemplates WHERE Id = {id}");
        foreach (var id in new[] { 701, 702, 703, 704 })
            Assert.AreEqual(2, await ReachOf(id), $"template {id}");
        foreach (var id in new[] { 705, 706, 707, 708, 709 })
            Assert.AreEqual(0, await ReachOf(id), $"template {id} isn't changed (a stored template without a reach reads as 1)");
        Assert.AreEqual(1, await ReachOf(710), "a reach already set (the GM's) is kept");
        var pike = await Services!.GetRequiredService<IItemTemplateDal>().GetTemplateAsync(701);
        Assert.AreEqual(2, pike!.Reach, "the DAL reads it");
        var sword = await Services!.GetRequiredService<IItemTemplateDal>().GetTemplateAsync(708);
        Assert.AreEqual(1, sword!.Reach, "no reach stored: Range 1");
    }

    // Migration 6 (Rocky 2026-12-03): the medical skills move into the Medical category with
    // treatment times, on the definitions and on the characters' copies
    [TestMethod]
    public async Task EnsureSchema_VersionFiveDatabase_PutsMedicalSkillsInTheMedicalCategory()
    {
        InitServices(seedData: false);
        Db.EnsureSchema();
        await ExecuteAsync(@"
            DELETE FROM SchemaVersion WHERE Version >= 6;
            INSERT OR REPLACE INTO Skills (Id, Name, Json) VALUES
                ('first-aid', 'First aid', '{""Id"":""first-aid"",""Name"":""First aid"",""Category"":5,""PostUseConcentrationRounds"":0}'),
                ('medical-doctor', 'Medical (doctor)', '{""Id"":""medical-doctor"",""Name"":""Medical (doctor)"",""Category"":99}'),
                ('awareness', 'Awareness', '{""Id"":""awareness"",""Name"":""Awareness"",""Category"":0}');
            INSERT INTO Characters (Id, PlayerId, Json) VALUES (500, 1,
                '{""Name"":""Medic"",""Skills"":[{""Id"":""awareness"",""Level"":3,""Category"":99},{""Id"":""medical-doctor"",""Level"":7,""Category"":99,""PostUseConcentrationRounds"":0}]}');");

        // A database instance checks its schema once: open the file again, as an app restart would
        SqliteConnection.ClearAllPools();
        var services = new ServiceCollection();
        services.AddTestSqlite(DbPath!);
        await using (var restarted = services.BuildServiceProvider())
            restarted.GetRequiredService<SqliteDatabase>().EnsureSchema();

        Assert.AreEqual(SqliteDatabase.SchemaVersion, await CountAsync("SELECT MAX(Version) FROM SchemaVersion"));
        Assert.AreEqual(6, await CountAsync("SELECT json_extract(Json, '$.Category') FROM Skills WHERE Id = 'first-aid'"));
        Assert.AreEqual(10, await CountAsync("SELECT json_extract(Json, '$.PostUseConcentrationRounds') FROM Skills WHERE Id = 'first-aid'"));
        Assert.AreEqual(40, await CountAsync("SELECT json_extract(Json, '$.PostUseConcentrationRounds') FROM Skills WHERE Id = 'medical-doctor'"));
        Assert.AreEqual(0, await CountAsync("SELECT json_extract(Json, '$.Category') FROM Skills WHERE Id = 'awareness'"), "other skills don't change");
        Assert.AreEqual(6, await CountAsync("SELECT json_extract(Json, '$.Skills[1].Category') FROM Characters WHERE Id = 500"));
        Assert.AreEqual(40, await CountAsync("SELECT json_extract(Json, '$.Skills[1].PostUseConcentrationRounds') FROM Characters WHERE Id = 500"));
        Assert.AreEqual(7, await CountAsync("SELECT json_extract(Json, '$.Skills[1].Level') FROM Characters WHERE Id = 500"), "the level stays");
        Assert.AreEqual(99, await CountAsync("SELECT json_extract(Json, '$.Skills[0].Category') FROM Characters WHERE Id = 500"), "other skills stay, in order");
        Assert.AreEqual(2, await CountAsync("SELECT Version FROM Characters WHERE Id = 500"), "a copy loaded before can't save the old skills back");
    }

    [TestMethod]
    public async Task EnsureSchema_VersionOneDatabase_AddsMissingTablesKeepsReferenceEditsAndRemovesOrphans()
    {
        // A database from before the initializer: version 1 (TableDal's migration), no ItemEffects
        // table, a GM who deleted every species but Human, an item whose character is gone and
        // one left inside a deleted container
        var dbPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"test_{nameof(DalHardeningTests)}_legacy_{Guid.NewGuid():N}.db");
        try
        {
            using (var legacy = new SqliteConnection($"Data Source={dbPath}"))
            {
                legacy.Open();
                using var setup = legacy.CreateCommand();
                setup.CommandText = @"
                    CREATE TABLE SchemaVersion (Version INTEGER NOT NULL PRIMARY KEY, AppliedAt TEXT NOT NULL);
                    INSERT INTO SchemaVersion VALUES (1, '2026-02-15T05:03:29Z');
                    CREATE TABLE GameTables (Id TEXT NOT NULL PRIMARY KEY, GameMasterId INTEGER NOT NULL, Json TEXT);
                    CREATE TABLE TableCharacters (TableId TEXT NOT NULL, CharacterId INTEGER NOT NULL, Json TEXT, PlayerId INTEGER NOT NULL DEFAULT 0, PRIMARY KEY (TableId, CharacterId));
                    CREATE TABLE TableNpcs (Id TEXT NOT NULL PRIMARY KEY, TableId TEXT NOT NULL, Json TEXT);
                    CREATE TABLE Characters (Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, PlayerId INTEGER NOT NULL, Json TEXT);
                    INSERT INTO Characters (Id, PlayerId, Json) VALUES (1, 1, '{}');
                    CREATE TABLE CharacterItems (Id TEXT NOT NULL PRIMARY KEY, OwnerCharacterId INTEGER NOT NULL, Json TEXT NOT NULL);
                    INSERT INTO CharacterItems VALUES ('a', 1, '{}'), ('orphan', 2, '{}'),
                        ('stranded', 1, '{""ContainerItemId"":""gone""}');
                    CREATE TABLE Species (Id TEXT NOT NULL PRIMARY KEY, Name TEXT NOT NULL, Json TEXT NOT NULL);
                    INSERT INTO Species VALUES ('Human', 'Human', '{""Id"":""Human"",""Name"":""Human""}');";
                setup.ExecuteNonQuery();
            }
            SqliteConnection.ClearAllPools();
            var services = new ServiceCollection();
            services.AddTestSqlite(dbPath);
            await using var provider = services.BuildServiceProvider();
            var db = provider.GetRequiredService<SqliteDatabase>();

            db.EnsureSchema();

            using var connection = db.Open();
            long Count(string sql)
            {
                using var command = connection.CreateCommand(sql);
                return Convert.ToInt64(command.ExecuteScalar());
            }
            Assert.AreEqual(SqliteDatabase.SchemaVersion, Count("SELECT MAX(Version) FROM SchemaVersion"));
            Assert.AreEqual(1, Count("SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'ItemEffects'"));
            Assert.AreEqual(1, Count("SELECT COUNT(*) FROM Species"), "the GM's deleted species stay deleted");
            Assert.IsGreaterThan(0, Count("SELECT COUNT(*) FROM MagicSchools"), "a new table starts with the defaults");
            Assert.AreEqual(2, Count("SELECT COUNT(*) FROM CharacterItems"));
            Assert.AreEqual(0, Count("SELECT COUNT(*) FROM CharacterItems WHERE Id = 'orphan'"));
            Assert.AreEqual(1, Count("SELECT COUNT(*) FROM CharacterItems WHERE Id = 'stranded' AND json_extract(Json, '$.ContainerItemId') IS NULL"),
                "an item inside a deleted container goes back to the inventory");
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            foreach (var suffix in new[] { "", "-wal", "-shm" })
                try { System.IO.File.Delete(dbPath + suffix); } catch { }
        }
    }

    // ---- Units of work ----

    [TestMethod]
    public async Task RunAsync_WorkThrows_RollsBackEveryWrite()
    {
        InitServices(seedData: false);
        var characterDal = Services!.GetRequiredService<ICharacterDal>();
        var unitOfWork = Services!.GetRequiredService<IUnitOfWork>();

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => unitOfWork.RunAsync(async () =>
        {
            await characterDal.SaveCharacterAsync(new Character { PlayerId = 1, Name = "First" });
            await characterDal.SaveCharacterAsync(new Character { PlayerId = 1, Name = "Second" });
            throw new InvalidOperationException("boom");
        }));

        Assert.IsEmpty(await characterDal.GetAllCharactersAsync());
    }

    [TestMethod]
    public async Task RunAsync_WorkCompletes_CommitsAndSeesItsOwnWrites()
    {
        InitServices(seedData: false);
        var characterDal = Services!.GetRequiredService<ICharacterDal>();
        var unitOfWork = Services!.GetRequiredService<IUnitOfWork>();

        var count = await unitOfWork.RunAsync(async () =>
        {
            await characterDal.SaveCharacterAsync(new Character { PlayerId = 1, Name = "First" });
            // a nested unit joins the outer one
            await unitOfWork.RunAsync(() => characterDal.SaveCharacterAsync(new Character { PlayerId = 1, Name = "Second" }));
            return (await characterDal.GetAllCharactersAsync()).Count;
        });

        Assert.AreEqual(2, count);
        Assert.HasCount(2, await characterDal.GetAllCharactersAsync());
    }

    [TestMethod]
    public async Task Open_InsideUnitWhileAnotherFlowUsesItsConnection_Throws()
    {
        InitServices(seedData: false);
        var unitOfWork = Services!.GetRequiredService<IUnitOfWork>();

        await unitOfWork.RunAsync(async () =>
        {
            var inUse = new TaskCompletionSource();
            var release = new TaskCompletionSource();
            // Background work started inside the unit, holding the unit's connection
            var background = Task.Run(async () =>
            {
                using var session = Db.Open();
                inUse.SetResult();
                await release.Task;
            });
            await inUse.Task;

            Assert.ThrowsExactly<InvalidOperationException>(() => Db.Open());

            release.SetResult();
            await background;
            // Once the other call is done, the unit's connection is free again
            using var after = Db.Open();
        });
    }

    [TestMethod]
    public async Task ApplyEffectAsync_ReplaceFailsPartWay_KeepsTheEffectItWasReplacing()
    {
        InitServices(seedData: false);
        var definition = await Services!.GetRequiredService<IEffectDefinitionDal>().SaveDefinitionAsync(new EffectDefinition
        {
            Name = "Dazed",
            IsStackable = false,
            StackBehavior = StackBehavior.Replace
        });
        var effectDal = Services!.GetRequiredService<ICharacterEffectDal>();
        var existing = await effectDal.ApplyEffectAsync(new CharacterEffect { CharacterId = 1, EffectDefinitionId = definition.Id });
        // Another character's effect, whose id the new one reuses so its insert fails after the
        // replace has removed the existing effect
        await ExecuteAsync("INSERT INTO CharacterEffects VALUES ('11111111-1111-1111-1111-111111111111', 2, 1, '{}');");

        await Assert.ThrowsExactlyAsync<OperationFailedException>(() => effectDal.ApplyEffectAsync(new CharacterEffect
        {
            Id = Guid.Parse("11111111-1111-1111-1111-111111111111"),
            CharacterId = 1,
            EffectDefinitionId = definition.Id
        }));

        Assert.IsNotNull(await effectDal.GetEffectAsync(existing.Id), "the replace rolled back");
    }

    // ---- Cascading deletes ----

    [TestMethod]
    public async Task DeleteCharacterAsync_CharacterOwnsRows_RemovesThemAll()
    {
        InitServices(seedData: false);
        var (character, table) = await SeedCharacterAtTableAsync();
        var id = character.Id;
        await ExecuteAsync($@"
            INSERT INTO CharacterItems VALUES ('item-1', {id}, '{{}}'), ('item-2', {id + 1000}, '{{}}');
            INSERT INTO ItemEffects VALUES ('ie-1', 'item-1', 1, '{{}}'), ('ie-2', 'item-2', 1, '{{}}');
            INSERT INTO CharacterEffects VALUES ('ce-1', {id}, 1, '{{}}');
            INSERT INTO CharacterMana (CharacterId, MagicSchool, Json) VALUES ({id}, 1, '{{}}');
            INSERT INTO JoinRequests VALUES ('jr-1', {id}, '{table.Id}', 1, 0, '{{}}');");

        await Services!.GetRequiredService<ICharacterDal>().DeleteCharacterAsync(id);

        Assert.AreEqual(0, await CountAsync($"SELECT COUNT(*) FROM Characters WHERE Id = {id}"));
        Assert.AreEqual(0, await CountAsync("SELECT COUNT(*) FROM TableCharacters"));
        Assert.AreEqual(0, await CountAsync("SELECT COUNT(*) FROM JoinRequests"));
        Assert.AreEqual(0, await CountAsync("SELECT COUNT(*) FROM CharacterEffects"));
        Assert.AreEqual(0, await CountAsync("SELECT COUNT(*) FROM CharacterMana"));
        Assert.AreEqual(1, await CountAsync("SELECT COUNT(*) FROM CharacterItems"), "another character's item stays");
        Assert.AreEqual(1, await CountAsync("SELECT COUNT(*) FROM ItemEffects WHERE ItemId = 'item-2'"));
        Assert.AreEqual(1, await CountAsync("SELECT COUNT(*) FROM ItemEffects"));
    }

    [TestMethod]
    public async Task DeleteTableAsync_TableHasRosterNpcsAndRequests_RemovesThemAll()
    {
        InitServices(seedData: false);
        var (character, table) = await SeedCharacterAtTableAsync();
        await ExecuteAsync($@"
            INSERT INTO TableNpcs VALUES ('npc-1', '{table.Id}', '{{}}');
            INSERT INTO JoinRequests VALUES ('jr-1', {character.Id}, '{table.Id}', 1, 0, '{{}}');");

        await Services!.GetRequiredService<ITableDal>().DeleteTableAsync(table.Id);

        Assert.AreEqual(0, await CountAsync("SELECT COUNT(*) FROM GameTables"));
        Assert.AreEqual(0, await CountAsync("SELECT COUNT(*) FROM TableCharacters"));
        Assert.AreEqual(0, await CountAsync("SELECT COUNT(*) FROM TableNpcs"));
        Assert.AreEqual(0, await CountAsync("SELECT COUNT(*) FROM JoinRequests"));
        Assert.AreEqual(1, await CountAsync("SELECT COUNT(*) FROM Characters"), "the character itself stays");
    }

    [TestMethod]
    public async Task DeleteItemAsync_ItemHasEffects_RemovesThem()
    {
        InitServices(seedData: false);
        var (character, _) = await SeedCharacterAtTableAsync();
        var itemId = Guid.NewGuid();
        await ExecuteAsync($@"
            INSERT INTO CharacterItems VALUES ('{itemId}', {character.Id}, '{{""Id"":""{itemId}""}}');
            INSERT INTO ItemEffects VALUES ('ie-1', '{itemId}', 1, '{{}}');");

        await Services!.GetRequiredService<ICharacterItemDal>().DeleteItemAsync(itemId);

        Assert.AreEqual(0, await CountAsync("SELECT COUNT(*) FROM CharacterItems"));
        Assert.AreEqual(0, await CountAsync("SELECT COUNT(*) FROM ItemEffects"));
    }

    [TestMethod]
    public async Task DeleteItemAsync_ContainerHoldsItems_MovesThemToInventory()
    {
        InitServices(seedData: false);
        var (character, _) = await SeedCharacterAtTableAsync();
        var bagId = Guid.NewGuid();
        var coinId = Guid.NewGuid();
        await ExecuteAsync($@"
            INSERT INTO CharacterItems VALUES ('{bagId}', {character.Id}, '{{""Id"":""{bagId}""}}');
            INSERT INTO CharacterItems VALUES ('{coinId}', {character.Id}, '{{""Id"":""{coinId}"",""ContainerItemId"":""{bagId}""}}');");
        var itemDal = Services!.GetRequiredService<ICharacterItemDal>();

        await itemDal.DeleteItemAsync(bagId);

        var coin = await itemDal.GetItemAsync(coinId);
        Assert.IsNull(coin.ContainerItemId);
    }

    [TestMethod]
    public async Task DeleteItemAsync_UnknownItem_ThrowsNotFoundAndKeepsOtherEffects()
    {
        InitServices(seedData: false);
        await ExecuteAsync("INSERT INTO ItemEffects VALUES ('ie-1', 'other', 1, '{}');");

        await Assert.ThrowsExactlyAsync<NotFoundException>(() =>
            Services!.GetRequiredService<ICharacterItemDal>().DeleteItemAsync(Guid.NewGuid()));

        Assert.AreEqual(1, await CountAsync("SELECT COUNT(*) FROM ItemEffects"));
    }

    // ---- In-place roster updates ----

    [TestMethod]
    public async Task UpdateGmNotesAsync_AfterConnectionChange_KeepsBothChanges()
    {
        InitServices(seedData: false);
        var (character, table) = await SeedCharacterAtTableAsync();
        var tableDal = Services!.GetRequiredService<ITableDal>();
        var lastActivity = new DateTime(2026, 12, 1, 20, 15, 30, DateTimeKind.Utc);

        await tableDal.UpdateCharacterConnectionStatusAsync(table.Id, character.Id, ConnectionStatus.Away, lastActivity);
        await tableDal.UpdateGmNotesAsync(table.Id, character.Id, "owes the innkeeper");

        var row = (await tableDal.GetTableCharactersAsync(table.Id)).Single();
        Assert.AreEqual("owes the innkeeper", row.GmNotes);
        Assert.AreEqual(ConnectionStatus.Away, row.ConnectionStatus);
        Assert.AreEqual(lastActivity, row.LastActivity);
        Assert.AreEqual("Thorn", row.CharacterName);
    }

    [TestMethod]
    public async Task UpdateGmNotesAsync_ClearNotes_StoresNull()
    {
        InitServices(seedData: false);
        var (character, table) = await SeedCharacterAtTableAsync();
        var tableDal = Services!.GetRequiredService<ITableDal>();
        await tableDal.UpdateGmNotesAsync(table.Id, character.Id, "note");

        await tableDal.UpdateGmNotesAsync(table.Id, character.Id, null);

        Assert.IsNull(await tableDal.GetGmNotesAsync(table.Id, character.Id));
    }

    [TestMethod]
    public async Task UpdateGmNotesAsync_CharacterNotAtTable_ThrowsNotFound()
    {
        InitServices(seedData: false);
        var (_, table) = await SeedCharacterAtTableAsync();

        await Assert.ThrowsExactlyAsync<NotFoundException>(() =>
            Services!.GetRequiredService<ITableDal>().UpdateGmNotesAsync(table.Id, 12345, "x"));
    }

    [TestMethod]
    public async Task ResetAllConnectionStatusesAsync_ConnectedRows_MarksThemDisconnected()
    {
        InitServices(seedData: false);
        var (character, table) = await SeedCharacterAtTableAsync();
        var tableDal = Services!.GetRequiredService<ITableDal>();
        await tableDal.UpdateGmNotesAsync(table.Id, character.Id, "keep me");

        var changed = await tableDal.ResetAllConnectionStatusesAsync();

        Assert.AreEqual(1, changed);
        var row = (await tableDal.GetTableCharactersAsync(table.Id)).Single();
        Assert.AreEqual(ConnectionStatus.Disconnected, row.ConnectionStatus);
        Assert.AreEqual("keep me", row.GmNotes);
    }

    [TestMethod]
    public async Task UpdateTableNpcAsync_UnknownNpc_ThrowsNotFound()
    {
        InitServices(seedData: false);
        var tableDal = Services!.GetRequiredService<ITableDal>();

        await Assert.ThrowsExactlyAsync<NotFoundException>(() =>
            tableDal.UpdateTableNpcAsync(new TableNpc { Id = Guid.NewGuid(), TableId = Guid.NewGuid(), Name = "Nobody" }));
    }

    // ---- Not-found semantics: a nullable result means null when missing, otherwise NotFoundException ----

    [TestMethod]
    public async Task GetImage_UnknownId_ThrowsNotFound()
    {
        InitServices(seedData: false);
        var imageDal = Services!.GetRequiredService<IImageDal>();

        await Assert.ThrowsExactlyAsync<NotFoundException>(() => imageDal.GetImage(12345));
        await Assert.ThrowsExactlyAsync<NotFoundException>(() => imageDal.UpdateImage(12345, "data"));
    }

    [TestMethod]
    public async Task AddImage_ThenGetImage_ReturnsIt()
    {
        InitServices(seedData: false);
        var imageDal = Services!.GetRequiredService<IImageDal>();

        var first = await imageDal.AddImage("one");
        var second = await imageDal.AddImage("two");

        Assert.AreNotEqual(first, second);
        Assert.AreEqual("two", await imageDal.GetImage(second));
    }

    // ---- Players ----

    [TestMethod]
    public async Task SavePlayerAsync_PlayerDeletedSinceLoaded_ThrowsNotFoundAndStaysDeleted()
    {
        InitServices(seedData: false);
        var playerDal = Services!.GetRequiredService<IPlayerDal>();
        var player = await playerDal.SavePlayerAsync(new Threa.Dal.Dto.Player { Email = "gone", Name = "Gone" });
        await playerDal.DeletePlayerAsync(player.Id);

        player.Name = "Back again";
        await Assert.ThrowsExactlyAsync<NotFoundException>(() => playerDal.SavePlayerAsync(player));

        Assert.IsNull(await playerDal.GetPlayerAsync(player.Id));
        Assert.IsNull(await playerDal.GetPlayerByEmailAsync("gone"));
    }

    [TestMethod]
    public async Task SaveCharacterAsync_CharacterDeletedSinceLoaded_ThrowsNotFoundAndStaysDeleted()
    {
        InitServices(seedData: false);
        var characterDal = Services!.GetRequiredService<ICharacterDal>();
        var character = await characterDal.SaveCharacterAsync(new Character { PlayerId = 5, Name = "Thorn", Species = "Human" });
        await characterDal.DeleteCharacterAsync(character.Id);

        character.Notes = "back again";
        await Assert.ThrowsExactlyAsync<NotFoundException>(() => characterDal.SaveCharacterAsync(character));

        Assert.AreEqual(0, await CountAsync("SELECT COUNT(*) FROM Characters"));
    }

    [TestMethod]
    public async Task SavePlayerAsync_EmailChanged_LookupUsesTheNewEmail()
    {
        InitServices(seedData: false);
        var playerDal = Services!.GetRequiredService<IPlayerDal>();
        var player = await playerDal.SavePlayerAsync(new Threa.Dal.Dto.Player { Email = "old-name", Name = "Pat" });

        player.Email = "new-name";
        await playerDal.SavePlayerAsync(player);

        Assert.IsNull(await playerDal.GetPlayerByEmailAsync("old-name"));
        Assert.AreEqual(player.Id, (await playerDal.GetPlayerByEmailAsync("new-name"))?.Id);
    }

    [TestMethod]
    public async Task SeedData_TestPlayers_AreStored()
    {
        InitServices();
        var playerDal = Services!.GetRequiredService<IPlayerDal>();

        Assert.IsNotNull(await playerDal.GetPlayerAsync(42));
        Assert.IsNotNull(await playerDal.GetPlayerAsync(43));
    }

    // ---- New rows' ids ----

    [TestMethod]
    public async Task SaveTemplateAsync_NewTemplate_GetsTheRowIdAndReadsBackUnderIt()
    {
        InitServices(seedData: false);
        var dal = Services!.GetRequiredService<IItemTemplateDal>();

        var first = await dal.SaveTemplateAsync(new ItemTemplate { Name = "Rope", IsActive = true });
        var second = await dal.SaveTemplateAsync(new ItemTemplate { Name = "Lantern", IsActive = true });

        Assert.IsGreaterThan(0, first.Id);
        Assert.AreNotEqual(first.Id, second.Id);
        Assert.AreEqual("Lantern", (await dal.GetTemplateAsync(second.Id)).Name);
    }

    [TestMethod]
    public async Task SaveTemplateAsync_WithAnIdNotStored_InsertsThenUpdatesUnderThatId()
    {
        InitServices(seedData: false);
        var dal = Services!.GetRequiredService<IItemTemplateDal>();

        await dal.SaveTemplateAsync(new ItemTemplate { Id = 500, Name = "Rope", IsActive = true });
        await dal.SaveTemplateAsync(new ItemTemplate { Id = 500, Name = "Silk rope", IsActive = true });

        Assert.AreEqual("Silk rope", (await dal.GetTemplateAsync(500)).Name);
        Assert.AreEqual(1, await CountAsync("SELECT COUNT(*) FROM ItemTemplates WHERE Id = 500"));
    }

    [TestMethod]
    public async Task SaveDefinitionAsync_NewDefinition_ReadsBackWithTheRowId()
    {
        InitServices(seedData: false);
        var dal = Services!.GetRequiredService<IEffectDefinitionDal>();

        var saved = await dal.SaveDefinitionAsync(new EffectDefinition { Name = "Blessed", IsActive = true });

        Assert.IsGreaterThan(0, saved.Id);
        Assert.AreEqual(saved.Id, (await dal.GetDefinitionAsync(saved.Id)).Id);
        Assert.AreEqual(saved.Id, (await dal.GetDefinitionByNameAsync("Blessed"))?.Id);
        Assert.AreEqual(saved.Id, (await dal.GetAllDefinitionsAsync()).Single(d => d.Name == "Blessed").Id);
    }

    [TestMethod]
    public async Task SaveManaPoolAsync_SavedTwice_KeepsOneRowAndReadsBackWithItsId()
    {
        InitServices(seedData: false);
        var dal = Services!.GetRequiredService<IManaDal>();

        var saved = await dal.SaveManaPoolAsync(new CharacterMana { CharacterId = 7, MagicSchool = MagicSchool.Fire, CurrentMana = 3 });
        var again = await dal.SaveManaPoolAsync(new CharacterMana { CharacterId = 7, MagicSchool = MagicSchool.Fire, CurrentMana = 5 });

        Assert.IsGreaterThan(0, saved.Id);
        Assert.AreEqual(saved.Id, again.Id);
        var read = await dal.GetManaPoolAsync(7, MagicSchool.Fire);
        Assert.AreEqual(saved.Id, read?.Id);
        Assert.AreEqual(5, read?.CurrentMana);
        Assert.AreEqual(saved.Id, (await dal.GetAllManaPoolsAsync(7)).Single().Id);
    }

    [TestMethod]
    public async Task UpdateCurrentManaAsync_StoredPool_ChangesOnlyCurrentMana()
    {
        InitServices(seedData: false);
        var dal = Services!.GetRequiredService<IManaDal>();
        var saved = await dal.SaveManaPoolAsync(new CharacterMana
        {
            CharacterId = 7, MagicSchool = MagicSchool.Fire, CurrentMana = 3, ManaSkillId = "fire-mana"
        });

        await dal.UpdateCurrentManaAsync(7, MagicSchool.Fire, 9);
        await dal.UpdateCurrentManaAsync(7, MagicSchool.Water, 4); // no pool: nothing happens

        var read = await dal.GetManaPoolAsync(7, MagicSchool.Fire);
        Assert.AreEqual(9, read?.CurrentMana);
        Assert.AreEqual("fire-mana", read?.ManaSkillId);
        Assert.AreEqual(saved.Id, read?.Id);
        Assert.IsLessThan(TimeSpan.FromMinutes(1), DateTime.UtcNow - read!.LastUpdated.ToUniversalTime());
        Assert.IsNull(await dal.GetManaPoolAsync(7, MagicSchool.Water));
    }
}
