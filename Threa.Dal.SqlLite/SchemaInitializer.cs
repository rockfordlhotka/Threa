using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Threa.Dal.Dto;

namespace Threa.Dal.Sqlite;

/// <summary>
/// The database schema in one place: ordered migrations, each applied once and recorded in
/// <c>SchemaVersion</c>. <see cref="SqliteDatabase"/> runs it on first use, so every table exists
/// before any DAL touches it (the DALs no longer run DDL themselves).
/// </summary>
/// <remarks>
/// Add a migration by appending to <see cref="Migrations"/> with the next number. Never change a
/// released migration: databases that already applied it won't run it again.
/// </remarks>
internal static class SchemaInitializer
{
    private sealed record Migration(int Version, string Description, Action<SqliteConnection, SqliteTransaction> Apply,
        Action<SqliteConnection, SqliteTransaction, Action<string>?>? ApplyWithWarnings = null);

    private static readonly Migration[] Migrations =
    [
        new(1, "Game tables; PlayerId on TableCharacters", CreateGameTables),
        new(2, "Every other table (seeding the reference data a new table starts with)", CreateRemainingTables),
        new(3, "Remove rows left behind by deleted characters, items and tables", RemoveOrphans),
        new(4, "Row versions on Characters and GameTables (optimistic concurrency)", AddRowVersions),
        new(5, "Hash stored secret answers", HashSecretAnswers),
        new(6, "Medical skills in the Medical category, with their treatment times", MedicalSkillTreatmentTimes),
        new(7, "Characters at a table take its theme as their setting", AlignSettingsWithTables),
        new(8, "Effect templates can set off a next effect when the effect ends", AddTemplateNextEffect),
        new(9, "Battle maps: the GMs' map library and map images", CreateMapTables),
        new(10, "Battle maps: scenes at tables, their tokens, and which maps and scenes use each image", CreateSceneTables),
        new(11, "Battle maps: the sprint a token's character took this round, and difficult terrain crossed", AddTokenRoundSprint),
        new(12, "Battle maps: what each character has seen of a scene, and the scene's vision mode", CreateSceneExploration),
        new(13, "Battle maps: what NPCs have seen of a scene, kept apart from the party's", AddNpcExploration),
        new(14, "Battle maps: object tokens' layer, item template and light; token images in the image index", AddObjectTokenColumns),
        new(15, "Battle maps: the Glowing effect template (an effect that gives its character a light)", AddGlowingTemplate),
        new(16, "Battle maps: effect templates for darkness, invisibility and senses", AddSightTemplates),
        new(17, "Battle maps: a scene's visibility (fog, rain, a blizzard; null: clear)", AddSceneVisibility),
        new(18, "Battle maps: effect templates for far sight (binoculars, a spyglass, a scope, a far-sight spell)", AddFarSightTemplates),
        new(19, "Light in the rules: each skill's sight setting (not affected, uses sight, fine visual work, reading, stealth)", AddSkillSight),
        new(20, "Token size: species are Medium; character tokens take their species' size (none was sized by hand)", AddSpeciesSize),
        new(21, "Reach: polearm and spear weapon templates reach Range 2", SetPolearmReach),
        new(22, "Battle maps: stored copies of portraits from other sites, and a scene's switch that shows players the whole map", AddPortraitsAndPlayersSeeAll),
        new(23, "Noticing: tokens' notice TV, and what characters found on a scene by searching", AddNoticing),
        new(24, "Battle maps: effect templates can name a map effect and its color", AddTemplateMapEffect),
        new(25, "Battle maps: a character token's posture (standing, crouching, prone)", AddTokenPosture),
        new(26, "Powers: the Dark school, and a mana gathering skill for every school", AddDarkSchoolAndManaSkills),
        new(27, "Powers: a database that ran migration 26 before its school was renamed gets Dark, not Shadow", RenameShadowSchoolToDark),
        new(28, "Powers: a light's burn time becomes its item's fuel pool (templates and items)", MoveBurnTimeToFuelPools),
        new(29, "Powers: the library of outside sources (a plane, a deity, a power grid)", CreatePowerSources),
        new(30, "Powers: a Skillwire's chip slots become its chip sockets", MoveChipSlotsToSockets),
        new(31, "Powers: extended actions (rituals, hacks, crafting) at a table", CreateExtendedActions),
        new(32, "Powers: the starter spells (the reviewed set, seeded per school)", AddStarterSpells),
        new(33, "Retire the old magic tables (powers stage 13)", RetireOldMagicTables, RetireOldMagicTables),
        new(34, "The color's damage type (powers stage 10c, decision 51): the five core schools' defaults", AddSchoolDamageTypes),
        new(35, "Bows, crossbows, slings and other weapons loaded by hand take loose rounds; arrows, bolts and stones for them; the Shotgun skill", WireLooseAmmo),
        new(36, "Skills: the garbled reading skill's name repaired; the duplicate general-comp skill removed, its references repointed to General comp", FixSkillData),
    ];

    /// <summary>The schema version this code expects.</summary>
    public static int CurrentVersion => Migrations[^1].Version;

    /// <param name="logWarning">Receives a migration's warnings (a retired table that still holds rows,
    /// migration 33); null keeps them nowhere.</param>
    public static void Migrate(SqliteConnection connection, Action<string>? logWarning = null)
    {
        // Not allowed inside a transaction; persistent once set
        Execute(connection, null, "PRAGMA journal_mode=WAL;");
        Execute(connection, null, @"
            CREATE TABLE IF NOT EXISTS SchemaVersion (
                Version INTEGER NOT NULL PRIMARY KEY,
                AppliedAt TEXT NOT NULL
            );");

        // One write transaction for the whole upgrade: a second process starting at the same
        // time waits, then finds the work done
        using var transaction = connection.BeginTransaction(deferred: false);
        var version = GetVersion(connection, transaction);
        foreach (var migration in Migrations)
        {
            if (migration.Version <= version)
                continue;
            try
            {
                if (migration.ApplyWithWarnings is { } applyWithWarnings)
                    applyWithWarnings(connection, transaction, logWarning);
                else
                    migration.Apply(connection, transaction);
            }
            catch (Exception ex)
            {
                throw new OperationFailedException($"Error applying schema migration {migration.Version} ({migration.Description})", ex);
            }
            using var record = connection.CreateCommand();
            record.Transaction = transaction;
            record.CommandText = "INSERT OR REPLACE INTO SchemaVersion (Version, AppliedAt) VALUES (@Version, @AppliedAt)";
            record.Parameters.AddWithValue("@Version", migration.Version);
            record.Parameters.AddWithValue("@AppliedAt", DateTime.UtcNow.ToString("o"));
            record.ExecuteNonQuery();
        }
        transaction.Commit();
    }

    /// <summary>The highest applied migration (0 for a new database). Errors propagate.</summary>
    internal static int GetVersion(SqliteConnection connection, SqliteTransaction? transaction)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT COALESCE(MAX(Version), 0) FROM SchemaVersion";
        return Convert.ToInt32(command.ExecuteScalar());
    }

    private static void CreateGameTables(SqliteConnection connection, SqliteTransaction transaction)
    {
        Execute(connection, transaction, @"
            CREATE TABLE IF NOT EXISTS GameTables (
                Id TEXT NOT NULL PRIMARY KEY,
                GameMasterId INTEGER NOT NULL,
                Json TEXT
            );

            CREATE TABLE IF NOT EXISTS TableCharacters (
                TableId TEXT NOT NULL,
                CharacterId INTEGER NOT NULL,
                Json TEXT,
                PRIMARY KEY (TableId, CharacterId)
            );

            CREATE TABLE IF NOT EXISTS TableNpcs (
                Id TEXT NOT NULL PRIMARY KEY,
                TableId TEXT NOT NULL,
                Json TEXT
            );");

        if (!ColumnExists(connection, transaction, "TableCharacters", "PlayerId"))
            Execute(connection, transaction, "ALTER TABLE TableCharacters ADD COLUMN PlayerId INTEGER NOT NULL DEFAULT 0");
    }

    private static void CreateRemainingTables(SqliteConnection connection, SqliteTransaction transaction)
    {
        Execute(connection, transaction, @"
            CREATE TABLE IF NOT EXISTS Players (
                Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                Email TEXT NOT NULL,
                Json TEXT
            );
            CREATE UNIQUE INDEX IF NOT EXISTS IX_Players_Email ON Players (Email);
            CREATE UNIQUE INDEX IF NOT EXISTS IX_Players_Id ON Players (Id);

            CREATE TABLE IF NOT EXISTS Characters (
                Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                PlayerId INTEGER NOT NULL,
                Json TEXT
            );

            CREATE TABLE IF NOT EXISTS Images (
                Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                Image TEXT
            );

            CREATE TABLE IF NOT EXISTS ItemTemplates (
                Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                Json TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS CharacterItems (
                Id TEXT NOT NULL PRIMARY KEY,
                OwnerCharacterId INTEGER NOT NULL,
                Json TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS IX_CharacterItems_Owner ON CharacterItems(OwnerCharacterId);

            CREATE TABLE IF NOT EXISTS EffectDefinitions (
                Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                Name TEXT NOT NULL,
                Json TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS IX_EffectDefinitions_Name ON EffectDefinitions(Name);

            CREATE TABLE IF NOT EXISTS CharacterEffects (
                Id TEXT NOT NULL PRIMARY KEY,
                CharacterId INTEGER NOT NULL,
                EffectDefinitionId INTEGER NOT NULL,
                Json TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS IX_CharacterEffects_CharacterId ON CharacterEffects(CharacterId);

            CREATE TABLE IF NOT EXISTS ItemEffects (
                Id TEXT NOT NULL PRIMARY KEY,
                ItemId TEXT NOT NULL,
                EffectDefinitionId INTEGER NOT NULL,
                Json TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS IX_ItemEffects_ItemId ON ItemEffects(ItemId);

            CREATE TABLE IF NOT EXISTS Skills (
                Id TEXT NOT NULL PRIMARY KEY,
                Name TEXT NOT NULL,
                Json TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS IX_Skills_Name ON Skills(Name);

            CREATE TABLE IF NOT EXISTS JoinRequests (
                Id TEXT NOT NULL PRIMARY KEY,
                CharacterId INTEGER NOT NULL,
                TableId TEXT NOT NULL,
                PlayerId INTEGER NOT NULL,
                Status INTEGER NOT NULL,
                Json TEXT
            );
            CREATE INDEX IF NOT EXISTS IX_JoinRequests_PlayerId ON JoinRequests(PlayerId);
            CREATE INDEX IF NOT EXISTS IX_JoinRequests_TableId ON JoinRequests(TableId);
            CREATE INDEX IF NOT EXISTS IX_JoinRequests_CharacterId ON JoinRequests(CharacterId);

            CREATE TABLE IF NOT EXISTS CharacterMana (
                Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                CharacterId INTEGER NOT NULL,
                MagicSchool INTEGER NOT NULL,
                Json TEXT NOT NULL,
                UNIQUE(CharacterId, MagicSchool)
            );
            CREATE INDEX IF NOT EXISTS IX_CharacterMana_CharacterId ON CharacterMana(CharacterId);

            CREATE TABLE IF NOT EXISTS SpellDefinitions (
                SkillId TEXT NOT NULL PRIMARY KEY,
                MagicSchool INTEGER NOT NULL,
                Json TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS IX_SpellDefinitions_MagicSchool ON SpellDefinitions(MagicSchool);

            CREATE TABLE IF NOT EXISTS SpellLocations (
                Id TEXT NOT NULL PRIMARY KEY,
                CampaignId INTEGER,
                Name TEXT NOT NULL,
                Json TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS IX_SpellLocations_CampaignId ON SpellLocations(CampaignId);

            CREATE TABLE IF NOT EXISTS LocationEffects (
                Id TEXT NOT NULL PRIMARY KEY,
                LocationId TEXT NOT NULL,
                IsActive INTEGER NOT NULL DEFAULT 1,
                Json TEXT NOT NULL,
                FOREIGN KEY (LocationId) REFERENCES SpellLocations(Id)
            );
            CREATE INDEX IF NOT EXISTS IX_LocationEffects_LocationId ON LocationEffects(LocationId);
            CREATE INDEX IF NOT EXISTS IX_LocationEffects_IsActive ON LocationEffects(IsActive);

            CREATE TABLE IF NOT EXISTS EffectTemplates (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                Name TEXT NOT NULL,
                EffectType INTEGER NOT NULL,
                Description TEXT,
                IconName TEXT,
                Color TEXT,
                DefaultDurationValue INTEGER,
                DurationType INTEGER NOT NULL DEFAULT 0,
                StateJson TEXT,
                Tags TEXT,
                IsSystem INTEGER NOT NULL DEFAULT 0,
                IsActive INTEGER NOT NULL DEFAULT 1,
                CreatedAt TEXT NOT NULL,
                UpdatedAt TEXT
            );");

        // Species and magic schools start with the defaults only when their table is new, so
        // ones a GM deleted stay deleted
        if (!TableExists(connection, transaction, "Species"))
        {
            Execute(connection, transaction, @"
                CREATE TABLE Species (
                    Id TEXT NOT NULL PRIMARY KEY,
                    Name TEXT NOT NULL,
                    Json TEXT NOT NULL
                );");
            foreach (var species in SpeciesDal.GetHardcodedSpecies())
                InsertNamedJson(connection, transaction, "Species", species.Id, species.Name, JsonSerializer.Serialize(species));
        }

        if (!TableExists(connection, transaction, "MagicSchools"))
        {
            Execute(connection, transaction, @"
                CREATE TABLE MagicSchools (
                    Id TEXT NOT NULL PRIMARY KEY,
                    Name TEXT NOT NULL,
                    Json TEXT NOT NULL
                );");
            foreach (var school in MagicSchoolDal.GetHardcodedSchools())
                InsertNamedJson(connection, transaction, "MagicSchools", school.Id, school.Name, JsonSerializer.Serialize(school));
        }

        // The effect templates were seeded whenever the table was empty
        using var count = connection.CreateCommand();
        count.Transaction = transaction;
        count.CommandText = "SELECT COUNT(*) FROM EffectTemplates";
        if (Convert.ToInt64(count.ExecuteScalar()) == 0)
        {
            foreach (var template in EffectTemplateDal.GetSeedTemplates())
            {
                using var insert = connection.CreateCommand();
                insert.Transaction = transaction;
                EffectTemplateDal.PrepareInsert(insert, template, withId: false);
                insert.ExecuteNonQuery();
            }
        }
    }

    private static void RemoveOrphans(SqliteConnection connection, SqliteTransaction transaction)
    {
        // There are no foreign keys, and deleting a character or table used to leave these behind
        Execute(connection, transaction, @"
            DELETE FROM CharacterItems WHERE OwnerCharacterId NOT IN (SELECT Id FROM Characters);
            DELETE FROM ItemEffects WHERE ItemId NOT IN (SELECT Id FROM CharacterItems);
            -- Items left inside a deleted container go back to the owner's inventory
            UPDATE CharacterItems SET Json = json_set(Json, '$.ContainerItemId', NULL)
                WHERE json_extract(Json, '$.ContainerItemId') IS NOT NULL
                  AND json_extract(Json, '$.ContainerItemId') NOT IN (SELECT Id FROM CharacterItems);
            DELETE FROM CharacterEffects WHERE CharacterId NOT IN (SELECT Id FROM Characters);
            DELETE FROM CharacterMana WHERE CharacterId NOT IN (SELECT Id FROM Characters);
            DELETE FROM TableCharacters
                WHERE CharacterId NOT IN (SELECT Id FROM Characters)
                   OR TableId NOT IN (SELECT Id FROM GameTables);
            DELETE FROM TableNpcs WHERE TableId NOT IN (SELECT Id FROM GameTables);
            DELETE FROM JoinRequests
                WHERE CharacterId NOT IN (SELECT Id FROM Characters)
                   OR TableId NOT IN (SELECT Id FROM GameTables);");
    }

    // Migration 33, powers stage 13 (design/POWERS.md decision 20): the old magic pipeline the powers stages
    // replaced is retired, and with it the tables only its DALs read and wrote. The live database has no rows in
    // any of them (checked on the 2026-12-17 deploy backup). Before each drop the table's rows are counted (if
    // the table exists): a table that still holds rows is reported - the table and the count - through the
    // migration's warning (SqliteDatabase passes its logger), and it is dropped even so. The base schema
    // (migration 2) still creates them and is left as it was - a released migration is never changed - so a fresh
    // database gets them dropped here, and a database that already ran migration 32 gets them dropped now.
    private static readonly string[] RetiredMagicTables =
    [
        "LocationEffects",
        "SpellLocations",
        "SpellDefinitions",
        "CharacterMana",
        "EffectDefinitions",
        "CharacterEffects",
        "ItemEffects",
    ];

    private static void RetireOldMagicTables(SqliteConnection connection, SqliteTransaction transaction)
        => RetireOldMagicTables(connection, transaction, null);

    private static void RetireOldMagicTables(SqliteConnection connection, SqliteTransaction transaction, Action<string>? logWarning)
    {
        foreach (var table in RetiredMagicTables)
        {
            if (!TableExists(connection, transaction, table))
                continue;
            using var count = connection.CreateCommand();
            count.Transaction = transaction;
            count.CommandText = $"SELECT COUNT(*) FROM {table}";
            long rows = Convert.ToInt64(count.ExecuteScalar());
            if (rows > 0)
                logWarning?.Invoke($"Old magic table {table} still holds {rows} row(s); migration 33 drops it.");
        }
        Execute(connection, transaction, @"
            DROP TABLE IF EXISTS LocationEffects;
            DROP TABLE IF EXISTS SpellLocations;
            DROP TABLE IF EXISTS SpellDefinitions;
            DROP TABLE IF EXISTS CharacterMana;
            DROP TABLE IF EXISTS EffectDefinitions;
            DROP TABLE IF EXISTS CharacterEffects;
            DROP TABLE IF EXISTS ItemEffects;");
    }

    // An effect can set off another when it ends (design/EFFECTS_SYSTEM.md "When an Effect Ends"); a
    // template keeps its next effect as JSON (NextEffect). Null for every existing template.
    private static void AddTemplateNextEffect(SqliteConnection connection, SqliteTransaction transaction)
    {
        if (!ColumnExists(connection, transaction, "EffectTemplates", "NextEffectJson"))
            Execute(connection, transaction, "ALTER TABLE EffectTemplates ADD COLUMN NextEffectJson TEXT");
    }

    // design/BATTLE_MAP.md "Map" and "Images": a map is one JSON document per row, with a row version
    // as characters and tables have; image bytes are BLOBs here too (Rocky 2026-12-06), one row per
    // distinct content (Hash) and uploader, so the one database file still backs up the whole game
    // and a GM re-importing a map doesn't store it twice (per uploader: an upload is what lets a GM
    // use an image, so another GM's copy of the same bytes is their own row)
    private static void CreateMapTables(SqliteConnection connection, SqliteTransaction transaction)
    {
        Execute(connection, transaction, @"
            CREATE TABLE IF NOT EXISTS Maps (
                Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                OwnerPlayerId INTEGER NOT NULL,
                Name TEXT NOT NULL,
                Json TEXT NOT NULL,
                Version INTEGER NOT NULL DEFAULT 1,
                CreatedAt TEXT NOT NULL,
                UpdatedAt TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS IX_Maps_OwnerPlayerId ON Maps(OwnerPlayerId);

            CREATE TABLE IF NOT EXISTS MapImages (
                Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                Hash TEXT NOT NULL,
                ContentType TEXT NOT NULL,
                Width INTEGER NOT NULL,
                Height INTEGER NOT NULL,
                Length INTEGER NOT NULL,
                Data BLOB NOT NULL,
                UploadedByPlayerId INTEGER NOT NULL,
                CreatedAt TEXT NOT NULL
            );
            CREATE UNIQUE INDEX IF NOT EXISTS IX_MapImages_Hash ON MapImages(Hash, UploadedByPlayerId);");
    }

    // design/BATTLE_MAP.md "Scene", "Tokens": a scene is a snapshot of a map's document at a table
    // (one JSON document per row, a row version) and each token is its own row, so a move is a
    // single-row write; one token per character per scene. A table's active scene is a column of
    // its own (table saves write the JSON and never touch it). MapImageUses indexes which maps and
    // scenes place each image, so the image endpoint's access check doesn't scan every document;
    // existing maps are indexed here once
    private static void CreateSceneTables(SqliteConnection connection, SqliteTransaction transaction)
    {
        Execute(connection, transaction, @"
            CREATE TABLE IF NOT EXISTS Scenes (
                Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                TableId TEXT NOT NULL,
                SourceMapId INTEGER,
                Name TEXT NOT NULL,
                Json TEXT NOT NULL,
                TokensLocked INTEGER NOT NULL DEFAULT 0,
                Version INTEGER NOT NULL DEFAULT 1,
                CreatedAt TEXT NOT NULL,
                UpdatedAt TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS IX_Scenes_TableId ON Scenes(TableId);

            CREATE TABLE IF NOT EXISTS SceneTokens (
                Id TEXT NOT NULL PRIMARY KEY,
                SceneId INTEGER NOT NULL,
                Kind INTEGER NOT NULL,
                CharacterId INTEGER,
                Name TEXT NOT NULL,
                ImageId INTEGER,
                X REAL NOT NULL,
                Y REAL NOT NULL,
                Elevation REAL NOT NULL DEFAULT 0,
                Rotation REAL NOT NULL DEFAULT 0,
                SizeMeters REAL NOT NULL DEFAULT 1,
                Hidden INTEGER NOT NULL DEFAULT 0,
                MovedThisRound REAL NOT NULL DEFAULT 0
            );
            CREATE INDEX IF NOT EXISTS IX_SceneTokens_SceneId ON SceneTokens(SceneId);
            CREATE INDEX IF NOT EXISTS IX_SceneTokens_CharacterId ON SceneTokens(CharacterId);
            CREATE UNIQUE INDEX IF NOT EXISTS IX_SceneTokens_SceneCharacter ON SceneTokens(SceneId, CharacterId)
                WHERE CharacterId IS NOT NULL;

            CREATE TABLE IF NOT EXISTS MapImageUses (
                ImageId INTEGER NOT NULL,
                MapId INTEGER,
                SceneId INTEGER
            );
            CREATE INDEX IF NOT EXISTS IX_MapImageUses_ImageId ON MapImageUses(ImageId);
            CREATE INDEX IF NOT EXISTS IX_MapImageUses_MapId ON MapImageUses(MapId);
            CREATE INDEX IF NOT EXISTS IX_MapImageUses_SceneId ON MapImageUses(SceneId);

            INSERT INTO MapImageUses (ImageId, MapId)
                SELECT DISTINCT json_extract(i.value, '$.ImageId'), m.Id
                FROM Maps m, json_each(m.Json, '$.Images') i
                WHERE json_extract(i.value, '$.ImageId') IS NOT NULL;");

        if (!ColumnExists(connection, transaction, "GameTables", "ActiveSceneId"))
            Execute(connection, transaction, "ALTER TABLE GameTables ADD COLUMN ActiveSceneId INTEGER");
    }

    // design/BATTLE_MAP.md "Built (stage 5)": one row per scene and character (a bitmask of the cells
    // it has seen, and where it last saw each token), and whose sight a player's view follows
    private static void CreateSceneExploration(SqliteConnection connection, SqliteTransaction transaction)
    {
        Execute(connection, transaction, @"
            CREATE TABLE IF NOT EXISTS SceneExploration (
                SceneId INTEGER NOT NULL,
                CharacterId INTEGER NOT NULL,
                Columns INTEGER NOT NULL,
                Rows INTEGER NOT NULL,
                CellSize REAL NOT NULL,
                Mask BLOB NOT NULL,
                LastSeen TEXT NOT NULL,
                UpdatedAt TEXT NOT NULL,
                PRIMARY KEY (SceneId, CharacterId)
            );
            CREATE INDEX IF NOT EXISTS IX_SceneExploration_CharacterId ON SceneExploration(CharacterId);");
        if (!ColumnExists(connection, transaction, "Scenes", "VisionMode"))
            Execute(connection, transaction, "ALTER TABLE Scenes ADD COLUMN VisionMode INTEGER NOT NULL DEFAULT 0");
    }

    // design/BATTLE_MAP.md "Built (stage 10)": NPC agents' NPCs see too, and what they have seen is
    // recorded per NPC like a player character's, flagged so the party's views never use it
    private static void AddNpcExploration(SqliteConnection connection, SqliteTransaction transaction)
    {
        if (!ColumnExists(connection, transaction, "SceneExploration", "IsNpc"))
            Execute(connection, transaction, "ALTER TABLE SceneExploration ADD COLUMN IsNpc INTEGER NOT NULL DEFAULT 0");
        // Rows stage 5 made for NPCs (the GM's fog brush on an NPC) are NPC rows: a row's IsNpc never
        // changes once written, so they would feed the party's Shared vision for good
        Execute(connection, transaction, @"
            UPDATE SceneExploration SET IsNpc = 1
            WHERE IsNpc = 0 AND CharacterId IN (SELECT Id FROM Characters WHERE json_extract(Json, '$.IsNpc') = 1)");
    }

    // design/BATTLE_MAP.md "Built (stage 8)": the sprint a token's character took this round
    // (0 none, 1 a sprint action, 2 a full-round sprint) and whether it crossed difficult terrain
    // this round, next to MovedThisRound; round end clears them
    private static void AddTokenRoundSprint(SqliteConnection connection, SqliteTransaction transaction)
    {
        if (!ColumnExists(connection, transaction, "SceneTokens", "RoundSprint"))
            Execute(connection, transaction, "ALTER TABLE SceneTokens ADD COLUMN RoundSprint INTEGER NOT NULL DEFAULT 0");
        if (!ColumnExists(connection, transaction, "SceneTokens", "RoundDifficultTerrain"))
            Execute(connection, transaction, "ALTER TABLE SceneTokens ADD COLUMN RoundDifficultTerrain INTEGER NOT NULL DEFAULT 0");
    }

    // design/BATTLE_MAP.md "Prone and crouching": how a character token's character stands (0 standing, 1 crouching,
    // 2 prone); every token stands until someone changes it
    private static void AddTokenPosture(SqliteConnection connection, SqliteTransaction transaction)
    {
        if (!ColumnExists(connection, transaction, "SceneTokens", "Posture"))
            Execute(connection, transaction, "ALTER TABLE SceneTokens ADD COLUMN Posture INTEGER NOT NULL DEFAULT 0");
    }

    // design/BATTLE_MAP.md "Built (stage 6)": an object token is on a layer (it comes into and goes
    // out of play with it), may stand for an item template and may carry a light (JSON: radii in
    // squares, color). A token's own image is indexed with its scene's images, so the image endpoint
    // lets the table see it
    private static void AddObjectTokenColumns(SqliteConnection connection, SqliteTransaction transaction)
    {
        if (!ColumnExists(connection, transaction, "SceneTokens", "LayerId"))
            Execute(connection, transaction, "ALTER TABLE SceneTokens ADD COLUMN LayerId TEXT");
        if (!ColumnExists(connection, transaction, "SceneTokens", "ItemTemplateId"))
            Execute(connection, transaction, "ALTER TABLE SceneTokens ADD COLUMN ItemTemplateId INTEGER");
        if (!ColumnExists(connection, transaction, "SceneTokens", "Light"))
            Execute(connection, transaction, "ALTER TABLE SceneTokens ADD COLUMN Light TEXT");
        Execute(connection, transaction, @"
            INSERT INTO MapImageUses (ImageId, SceneId)
                SELECT DISTINCT t.ImageId, t.SceneId FROM SceneTokens t
                WHERE t.ImageId IS NOT NULL AND NOT EXISTS (
                    SELECT 1 FROM MapImageUses u WHERE u.ImageId = t.ImageId AND u.SceneId = t.SceneId);");
    }

    // Stage 14 (design/BATTLE_MAP.md "Carried lights"): a system template for a glowing character, its
    // light in meters as the effect form sets it (EffectState.Light); added unless a template of that
    // name exists (the GM may have made one)
    private static void AddGlowingTemplate(SqliteConnection connection, SqliteTransaction transaction)
    {
        using var exists = connection.CreateCommand();
        exists.Transaction = transaction;
        exists.CommandText = "SELECT COUNT(*) FROM EffectTemplates WHERE Name = 'Glowing'";
        if (Convert.ToInt64(exists.ExecuteScalar()) > 0)
            return;
        using var insert = connection.CreateCommand();
        insert.Transaction = transaction;
        EffectTemplateDal.PrepareInsert(insert, new EffectTemplateDto
        {
            Name = "Glowing",
            EffectType = EffectType.SpellEffect,
            Description = "Gives off light all round (a light spell, a glowing aura): bright 3 m, dim 6 m.",
            IconName = "bi-lightbulb-fill",
            Color = "#ffe066",
            DefaultDurationValue = 1,
            DurationType = DurationType.Hours,
            StateJson = "{\"Light\":{\"BrightMeters\":3,\"DimMeters\":6,\"Color\":\"#CFE8FF\",\"Angle\":360,\"Direction\":0,\"Flicker\":false}}",
            Tags = "magic,light",
            IsSystem = true,
            IsActive = true,
            CreatedAt = DateTime.UtcNow
        }, withId: false);
        insert.ExecuteNonQuery();
    }

    // Stage 15 (design/BATTLE_MAP.md "Darkness, invisibility and senses"): system templates for magical
    // darkness, invisibility and the senses, each its sight setting (the Vision key, meters, as the effect
    // form sets it: EffectState.Vision); each added unless a template of that name exists
    private static void AddSightTemplates(SqliteConnection connection, SqliteTransaction transaction)
    {
        var templates = new (string Name, EffectType Type, string Description, string Icon, string Color, int? Duration, DurationType DurationType, string Vision, string Tags)[]
        {
            ("Darkness", EffectType.SpellEffect,
                "Magical darkness 4.5 m round the character: no light gets in, lights inside go dark, and nobody sees into or through it.",
                "bi-circle-fill", "#343a40", 10, DurationType.Minutes, "{\"DarknessMeters\":4.5}", "magic,darkness"),
            ("Invisibility", EffectType.SpellEffect,
                "Can't be seen (unless the viewer sees invisible); others see through and past the character.",
                "bi-eye-slash", "#adb5bd", 10, DurationType.Minutes, "{\"Invisible\":true}", "magic,invisibility"),
            ("Low-light vision", EffectType.Buff,
                "Dim light counts as bright.",
                "bi-moon-stars", "#6f42c1", null, DurationType.Permanent, "{\"LowLight\":true}", "senses"),
            ("Darkvision", EffectType.Buff,
                "Sees in the dark out to 18 m (dark counts as dim), but not into magical darkness.",
                "bi-eye", "#6610f2", null, DurationType.Permanent, "{\"DarkvisionMeters\":18}", "senses"),
            ("Thermal sight", EffectType.Buff,
                "Sees warm creatures in the dark (as dim), not the detail of things; not into magical darkness.",
                "bi-thermometer-half", "#fd7e14", null, DurationType.Permanent, "{\"Thermal\":true}", "senses"),
            ("See invisible", EffectType.SpellEffect,
                "Sees invisible creatures.",
                "bi-eye-fill", "#20c997", 10, DurationType.Minutes, "{\"SeeInvisible\":true}", "magic,senses"),
        };
        foreach (var t in templates)
        {
            using var exists = connection.CreateCommand();
            exists.Transaction = transaction;
            exists.CommandText = "SELECT COUNT(*) FROM EffectTemplates WHERE Name = @Name";
            exists.Parameters.AddWithValue("@Name", t.Name);
            if (Convert.ToInt64(exists.ExecuteScalar()) > 0)
                continue;
            using var insert = connection.CreateCommand();
            insert.Transaction = transaction;
            EffectTemplateDal.PrepareInsert(insert, new EffectTemplateDto
            {
                Name = t.Name,
                EffectType = t.Type,
                Description = t.Description,
                IconName = t.Icon,
                Color = t.Color,
                DefaultDurationValue = t.Duration,
                DurationType = t.DurationType,
                StateJson = "{\"Vision\":" + t.Vision + "}",
                Tags = t.Tags,
                IsSystem = true,
                IsActive = true,
                CreatedAt = DateTime.UtcNow
            }, withId: false);
            insert.ExecuteNonQuery();
        }
    }

    // Rocky 2026-12-07 (design/BATTLE_MAP.md "Visibility"): no fixed sight cap; a scene may have a
    // visibility in meters (null: clear), a column of its own like the vision mode
    private static void AddSceneVisibility(SqliteConnection connection, SqliteTransaction transaction)
    {
        if (!ColumnExists(connection, transaction, "Scenes", "VisibilityMeters"))
            Execute(connection, transaction, "ALTER TABLE Scenes ADD COLUMN VisibilityMeters REAL");
    }

    // Far sight (design/BATTLE_MAP.md "Far sight", between stages 15 and 16): system templates for looking
    // through binoculars, a spyglass or a scope (Buffs until removed: the GM's, when an item doesn't give it)
    // and the far-sight spell, each its sight setting (the Vision key, as the effect form sets it); each added
    // unless a template of that name exists
    private static void AddFarSightTemplates(SqliteConnection connection, SqliteTransaction transaction)
    {
        var templates = new (string Name, EffectType Type, string Description, string Icon, string Color, int? Duration, DurationType DurationType, string Vision, string Tags)[]
        {
            ("Binoculars", EffectType.Buff,
                "Looking through binoculars: things look 7 times nearer in a 30° cone ahead, and fog, rain or haze is seen through half as far again.",
                "bi-binoculars", "#0d6efd", null, DurationType.Permanent,
                "{\"FarSightMagnification\":7,\"FarSightAngle\":30,\"FarSightFogReach\":1.5}", "senses,far sight"),
            ("Spyglass", EffectType.Buff,
                "Looking through a spyglass: things look 10 times nearer in a 15° cone ahead, and fog, rain or haze is seen through half as far again.",
                "bi-binoculars", "#0dcaf0", null, DurationType.Permanent,
                "{\"FarSightMagnification\":10,\"FarSightAngle\":15,\"FarSightFogReach\":1.5}", "senses,far sight"),
            ("Scope", EffectType.Buff,
                "Looking through a scope: things look 4 times nearer in a 10° cone ahead, and fog, rain or haze is seen through a fifth farther.",
                "bi-crosshair", "#198754", null, DurationType.Permanent,
                "{\"FarSightMagnification\":4,\"FarSightAngle\":10,\"FarSightFogReach\":1.2}", "senses,far sight"),
            ("Far sight", EffectType.SpellEffect,
                "Sees far all round: things look 10 times nearer, and fog, rain or haze doesn't limit sight (walls and magical darkness still do).",
                "bi-eye", "#6f42c1", 10, DurationType.Minutes,
                "{\"FarSightMagnification\":10,\"FarSightAngle\":360,\"FarSightFogReach\":1,\"FarSightIgnoresFog\":true}", "magic,senses,far sight"),
        };
        foreach (var t in templates)
        {
            using var exists = connection.CreateCommand();
            exists.Transaction = transaction;
            exists.CommandText = "SELECT COUNT(*) FROM EffectTemplates WHERE Name = @Name";
            exists.Parameters.AddWithValue("@Name", t.Name);
            if (Convert.ToInt64(exists.ExecuteScalar()) > 0)
                continue;
            using var insert = connection.CreateCommand();
            insert.Transaction = transaction;
            EffectTemplateDal.PrepareInsert(insert, new EffectTemplateDto
            {
                Name = t.Name,
                EffectType = t.Type,
                Description = t.Description,
                IconName = t.Icon,
                Color = t.Color,
                DefaultDurationValue = t.Duration,
                DurationType = t.DurationType,
                StateJson = "{\"Vision\":" + t.Vision + "}",
                Tags = t.Tags,
                IsSystem = true,
                IsActive = true,
                CreatedAt = DateTime.UtcNow
            }, withId: false);
            insert.ExecuteNonQuery();
        }
    }

    // Light in the rules (design/BATTLE_MAP.md "Light in the rules (stage 16)"): every skill definition gets a
    // sight setting, by its id or category (Migration19Sight: Awareness and Tracking use sight, Hiding and
    // Silent movement are stealth, Lockpick, Traps, Cartography, Crafting and Medical skills fine visual work,
    // Reading and Writing reading, Combat skills use sight, the rest not affected). Only skills without one:
    // the GM's choice is kept. Characters' copies of their skills aren't changed: checks read the definition
    private static void AddSkillSight(SqliteConnection connection, SqliteTransaction transaction)
    {
        var skills = new List<(string Id, long Category)>();
        using (var read = connection.CreateCommand())
        {
            read.Transaction = transaction;
            read.CommandText = "SELECT Id, COALESCE(json_extract(Json, '$.Category'), 0) FROM Skills WHERE json_extract(Json, '$.Sight') IS NULL";
            using var reader = read.ExecuteReader();
            while (reader.Read())
                skills.Add((reader.GetString(0), reader.GetInt64(1)));
        }
        foreach (var (id, category) in skills)
        {
            using var update = connection.CreateCommand();
            update.Transaction = transaction;
            update.CommandText = "UPDATE Skills SET Json = json_set(Json, '$.Sight', @Sight) WHERE Id = @Id";
            update.Parameters.AddWithValue("@Sight", (int)Migration19Sight(id, (SkillCategory)category));
            update.Parameters.AddWithValue("@Id", id);
            update.ExecuteNonQuery();
        }
    }

    // Migration 19's mapping, frozen: GameMechanics.SkillSightDefaults gives new skills theirs and may change; what
    // this migration wrote mustn't (0 Not affected, 1 Uses sight, 2 Fine visual work, 3 Reading, 4 Stealth)
    private static SkillSight Migration19Sight(string id, SkillCategory category)
    {
        var key = id.Trim().ToLowerInvariant();
        switch (key)
        {
            case "awareness":
            case "tracking":
                return SkillSight.UsesSight;
            case "hiding":
            case "silent-movement":
                return SkillSight.Stealth;
            case "lockpick":
            case "traps":
            case "cartography":
            case "first-aid":
            case "nursing":
            case "doctor":
                return SkillSight.FineVisualWork;
        }
        if (key.StartsWith("reading", StringComparison.Ordinal) || key.StartsWith("writing", StringComparison.Ordinal))
            return SkillSight.Reading;
        if (key.StartsWith("medical-", StringComparison.Ordinal))
            return SkillSight.FineVisualWork;
        return category switch
        {
            SkillCategory.Combat => SkillSight.UsesSight,
            SkillCategory.Crafting => SkillSight.FineVisualWork,
            SkillCategory.Medical => SkillSight.FineVisualWork,
            _ => SkillSight.NotAffected
        };
    }

    // Token size (design/BATTLE_MAP.md "Built (stage 20)"): every species without a size is Normal (Medium), and
    // character tokens' size goes back to "not set" (0), so they take their species' size. Until now a character
    // token was always placed at 1 m and nothing could size it by hand, so no GM's size is lost; object tokens
    // keep theirs
    private static void AddSpeciesSize(SqliteConnection connection, SqliteTransaction transaction)
    {
        Execute(connection, transaction, "UPDATE Species SET Json = json_set(Json, '$.Size', 'Normal') WHERE json_extract(Json, '$.Size') IS NULL");
        Execute(connection, transaction, "UPDATE SceneTokens SET SizeMeters = 0 WHERE Kind = 0");
    }

    // Reach (design/BATTLE_MAP.md "Built (stage 17)"; Rocky 2026-12-08: "polearms/spears 2"): a weapon template of the
    // Polearm weapon type, or whose name has a polearm or spear word (Spear, Pike, Halberd...), reaches Range 2 (4 m).
    // Not a staff (it uses the polearms skill, but a quarterstaff isn't a reach weapon) or a javelin (a throwing
    // weapon); the GM sets any other in the item editor. Only templates without a reach: one already set is kept.
    // Characters' items read their template, so nothing else changes
    private static readonly string[] ReachWeaponWords =
    [
        "spear", "pike", "halberd", "glaive", "poleaxe", "polearm", "partisan", "bardiche", "naginata", "voulge",
        "guisarme", "ranseur", "lance"
    ];

    private static void SetPolearmReach(SqliteConnection connection, SqliteTransaction transaction)
    {
        var reachWeapons = new List<long>();
        using (var read = connection.CreateCommand())
        {
            read.Transaction = transaction;
            read.CommandText = @"SELECT Id, COALESCE(json_extract(Json, '$.Name'), ''), COALESCE(json_extract(Json, '$.WeaponType'), 0)
                FROM ItemTemplates
                WHERE json_extract(Json, '$.ItemType') = @Weapon AND json_extract(Json, '$.Reach') IS NULL";
            read.Parameters.AddWithValue("@Weapon", (int)ItemType.Weapon);
            using var reader = read.ExecuteReader();
            while (reader.Read())
            {
                var words = Regex.Split(reader.GetString(1).ToLowerInvariant(), "[^a-z]+");
                if (reader.GetInt64(2) == (long)WeaponType.Polearm || words.Any(w => Array.IndexOf(ReachWeaponWords, w) >= 0))
                    reachWeapons.Add(reader.GetInt64(0));
            }
        }
        foreach (var id in reachWeapons)
        {
            using var update = connection.CreateCommand();
            update.Transaction = transaction;
            update.CommandText = "UPDATE ItemTemplates SET Json = json_set(Json, '$.Reach', 2) WHERE Id = @Id";
            update.Parameters.AddWithValue("@Id", id);
            update.ExecuteNonQuery();
        }
    }

    // Migration 22, map and table (design/BATTLE_MAP.md "Built (stage 23)"): the stored copy of each character's portrait
    // from another site (the image the map draws; ImageId null: the last download failed), one row per
    // character, for the URL it was taken from; MapImages.PortraitCopy marks an image stored only as a
    // portrait copy (deleted once no portrait row or map uses it; an upload of the same bytes clears it); and a
    // scene's switch that shows players the whole map
    private static void AddPortraitsAndPlayersSeeAll(SqliteConnection connection, SqliteTransaction transaction)
    {
        Execute(connection, transaction, @"
            CREATE TABLE IF NOT EXISTS CharacterPortraits (
                CharacterId INTEGER NOT NULL PRIMARY KEY,
                SourceUrl TEXT NOT NULL,
                ImageId INTEGER,
                AttemptedAt TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS IX_CharacterPortraits_ImageId ON CharacterPortraits(ImageId);");
        if (!ColumnExists(connection, transaction, "MapImages", "PortraitCopy"))
            Execute(connection, transaction, "ALTER TABLE MapImages ADD COLUMN PortraitCopy INTEGER NOT NULL DEFAULT 0");
        if (!ColumnExists(connection, transaction, "Scenes", "PlayersSeeAll"))
            Execute(connection, transaction, "ALTER TABLE Scenes ADD COLUMN PlayersSeeAll INTEGER NOT NULL DEFAULT 0");
    }

    // Noticing (design/BATTLE_MAP.md "Built (stage 22)"): the TV a search must reach to find a token while it's
    // hidden (null: only the GM reveals it; a secret door's and a trap region's are in the scene's document), and
    // what each character found by searching, one row per scene, character and thing, kept with the exploration
    private static void AddNoticing(SqliteConnection connection, SqliteTransaction transaction)
    {
        if (!ColumnExists(connection, transaction, "SceneTokens", "NoticeTV"))
            Execute(connection, transaction, "ALTER TABLE SceneTokens ADD COLUMN NoticeTV INTEGER NULL");
        Execute(connection, transaction, @"
            CREATE TABLE IF NOT EXISTS SceneFinds (
                SceneId INTEGER NOT NULL,
                CharacterId INTEGER NOT NULL,
                Kind INTEGER NOT NULL,
                ThingId TEXT NOT NULL,
                GameTime INTEGER NOT NULL,
                PRIMARY KEY (SceneId, CharacterId, Kind, ThingId)
            );
            CREATE INDEX IF NOT EXISTS IX_SceneFinds_CharacterId ON SceneFinds(CharacterId);");
    }

    // design/BATTLE_MAP.md "Built (stage 25)": an effect template names the map effect played at the
    // character's token when it's put on them (EffectTemplateDto.MapEffect, MapEffectColor). Null for
    // every existing template: none plays until the GM picks one
    private static void AddTemplateMapEffect(SqliteConnection connection, SqliteTransaction transaction)
    {
        if (!ColumnExists(connection, transaction, "EffectTemplates", "MapEffect"))
            Execute(connection, transaction, "ALTER TABLE EffectTemplates ADD COLUMN MapEffect TEXT");
        if (!ColumnExists(connection, transaction, "EffectTemplates", "MapEffectColor"))
            Execute(connection, transaction, "ALTER TABLE EffectTemplates ADD COLUMN MapEffectColor TEXT");
    }

    private static void AddRowVersions(SqliteConnection connection, SqliteTransaction transaction)
    {
        foreach (var table in new[] { "Characters", "GameTables" })
        {
            if (!ColumnExists(connection, transaction, table, "Version"))
                Execute(connection, transaction, $"ALTER TABLE {table} ADD COLUMN Version INTEGER NOT NULL DEFAULT 1");
        }
    }

    // Rocky 2026-12-03: the medical skills were defined before the Medical category existed (First
    // aid as Knowledge, the rest as Other) with no treatment time. Treatment times in rounds (3 s
    // each): mostly an after-the-fight thing. Characters keep a copy of each skill, so theirs change
    // too, and their row version moves on so a copy loaded before this can't save the old one back.
    private const string MedicalSkillIds = "'first-aid', 'medical-tech', 'medical-nurse', 'medical-doctor', 'medical-surgeon'";

    private const string MedicalTreatmentRounds = @"CASE {0}
                WHEN 'first-aid' THEN 10 WHEN 'medical-tech' THEN 10 WHEN 'medical-nurse' THEN 20
                WHEN 'medical-doctor' THEN 40 WHEN 'medical-surgeon' THEN 100 END";

    // The pages used to set a character's setting to its table's theme as it loaded; the join paths
    // and the GM's theme change do it now, so characters already at a table are aligned once here.
    // Only the setting changes: the wallet keeps its currencies, and a fetched character adds the
    // new setting's at zero
    private static void AlignSettingsWithTables(SqliteConnection connection, SqliteTransaction transaction)
    {
        Execute(connection, transaction, @"
            UPDATE Characters SET Version = Version + 1, Json = json_set(Json, '$.Setting', (
                    SELECT json_extract(t.Json, '$.Theme') FROM TableCharacters tc
                    JOIN GameTables t ON t.Id = tc.TableId
                    WHERE tc.CharacterId = Characters.Id LIMIT 1))
                WHERE EXISTS (SELECT 1 FROM TableCharacters tc
                    JOIN GameTables t ON t.Id = tc.TableId
                    WHERE tc.CharacterId = Characters.Id
                      AND json_extract(t.Json, '$.Theme') IN ('fantasy', 'scifi')
                      AND json_extract(t.Json, '$.Theme') IS NOT json_extract(Characters.Json, '$.Setting'))");

        // Each wallet (an empty one means legacy coin fields: the fetch migrates those) gets its
        // setting's currencies at zero next to the ones it has, as a setting change does
        var currencies = new[]
        {
            ("fantasy", new[] { "PP", "GP", "SP", "CP" }),
            ("scifi", new[] { "IC", "CS", "HS" }),
        };
        foreach (var (setting, codes) in currencies)
            foreach (var code in codes)
                Execute(connection, transaction, $@"
                    UPDATE Characters SET Version = Version + 1,
                        Json = json_insert(Json, '$.Wallet[#]', json_object('CurrencyCode', '{code}', 'Amount', 0))
                    WHERE json_extract(Json, '$.Setting') = '{setting}'
                      AND json_array_length(Json, '$.Wallet') > 0
                      AND NOT EXISTS (SELECT 1 FROM json_each(Characters.Json, '$.Wallet') w
                                      WHERE json_extract(w.value, '$.CurrencyCode') = '{code}')");
    }

    private static void MedicalSkillTreatmentTimes(SqliteConnection connection, SqliteTransaction transaction)
    {
        const int medical = 6; // SkillCategory.Medical
        Execute(connection, transaction, $@"
            UPDATE Skills SET Json = json_set(Json,
                    '$.Category', {medical},
                    '$.RequiresPostUseConcentration', json('true'),
                    '$.PostUseConcentrationRounds', {string.Format(MedicalTreatmentRounds, "Id")})
                WHERE Id IN ({MedicalSkillIds});
            UPDATE Characters SET Version = Version + 1, Json = json_set(Json, '$.Skills', (
                    SELECT json_group_array(CASE WHEN json_extract(s.value, '$.Id') IN ({MedicalSkillIds})
                        THEN json_set(s.value,
                            '$.Category', {medical},
                            '$.RequiresPostUseConcentration', json('true'),
                            '$.PostUseConcentrationRounds', {string.Format(MedicalTreatmentRounds, "json_extract(s.value, '$.Id')")})
                        ELSE json(s.value) END)
                    FROM json_each(Characters.Json, '$.Skills') s))
                WHERE EXISTS (SELECT 1 FROM json_each(Characters.Json, '$.Skills') s
                              WHERE json_extract(s.value, '$.Id') IN ({MedicalSkillIds}));");
    }

    private static void HashSecretAnswers(SqliteConnection connection, SqliteTransaction transaction)
    {
        var plain = new List<(long Id, string Answer)>();
        using (var read = connection.CreateCommand())
        {
            read.Transaction = transaction;
            read.CommandText = "SELECT Id, json_extract(Json, '$.SecretAnswer') FROM Players WHERE json_extract(Json, '$.SecretAnswer') <> ''";
            using var reader = read.ExecuteReader();
            while (reader.Read())
            {
                var answer = reader.GetString(1);
                if (!SecretAnswerHash.IsHash(answer))
                    plain.Add((reader.GetInt64(0), answer));
            }
        }
        foreach (var (id, answer) in plain)
        {
            using var update = connection.CreateCommand();
            update.Transaction = transaction;
            update.CommandText = "UPDATE Players SET Json = json_set(Json, '$.SecretAnswer', @Hash) WHERE Id = @Id";
            update.Parameters.AddWithValue("@Hash", SecretAnswerHash.ForStorage(answer));
            update.Parameters.AddWithValue("@Id", id);
            update.ExecuteNonQuery();
        }
    }

    // design/POWERS.md decisions 13 and 34: the fifth core school, and each school's mana gathering skill (its
    // level is the school's max mana). A school the GM added gets one too (its ManaSkillId, else "<id>-mana").
    // INSERT OR IGNORE: a GM's own skill or school with the same id is kept.
    private static void AddDarkSchoolAndManaSkills(SqliteConnection connection, SqliteTransaction transaction)
    {
        var dark = MagicSchoolDal.DarkSchool();
        InsertNamedJson(connection, transaction, "MagicSchools", dark.Id, dark.Name, JsonSerializer.Serialize(dark));

        var schools = new List<MagicSchoolDefinition>();
        using (var read = connection.CreateCommand())
        {
            read.Transaction = transaction;
            read.CommandText = "SELECT Json FROM MagicSchools";
            using var reader = read.ExecuteReader();
            while (reader.Read())
                if (JsonSerializer.Deserialize<MagicSchoolDefinition>(reader.GetString(0)) is { } school)
                    schools.Add(school);
        }
        foreach (var school in schools)
        {
            var skillId = string.IsNullOrWhiteSpace(school.ManaSkillId) ? ManaSkills.IdFor(school.Id) : school.ManaSkillId;
            var skill = ManaSkills.Create(skillId, school.Name,
                MagicSchoolDal.ManaAttributes.TryGetValue(school.Id, out var attributes) ? attributes : ManaSkills.DefaultAttribute);
            skill.Sight = Migration19Sight(skill.Id, skill.Category);
            InsertNamedJson(connection, transaction, "Skills", skill.Id, skill.Name, JsonSerializer.Serialize(skill));
            if (string.IsNullOrWhiteSpace(school.ManaSkillId))
            {
                using var update = connection.CreateCommand();
                update.Transaction = transaction;
                update.CommandText = "UPDATE MagicSchools SET Json = json_set(Json, '$.ManaSkillId', @Skill) WHERE Id = @Id";
                update.Parameters.AddWithValue("@Skill", skillId);
                update.Parameters.AddWithValue("@Id", school.Id);
                update.ExecuteNonQuery();
            }
        }
    }
    // Migration 26 first seeded the fifth school as "shadow" (main only, never deployed); Rocky 2026-12-13 named it
    // Dark and kept Shadow for later, and 26 now seeds "dark". A database that ran the first 26 has the core
    // "shadow" school and its "shadow-mana" skill: they become "dark" and "dark-mana". A database without them (any
    // that ran 26 as it is now) is unchanged, and a "dark" the database already has is kept.
    private static void RenameShadowSchoolToDark(SqliteConnection connection, SqliteTransaction transaction)
    {
        long Count(string sql)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = sql;
            return Convert.ToInt64(command.ExecuteScalar());
        }
        if (Count("SELECT COUNT(*) FROM MagicSchools WHERE Id = 'shadow' AND json_extract(Json, '$.IsCore') = 1") == 0
            || Count("SELECT COUNT(*) FROM MagicSchools WHERE Id = 'dark'") > 0)
            return;

        var dark = MagicSchoolDal.DarkSchool();
        Execute(connection, transaction, "DELETE FROM MagicSchools WHERE Id = 'shadow'");
        InsertNamedJson(connection, transaction, "MagicSchools", dark.Id, dark.Name, JsonSerializer.Serialize(dark));

        if (Count("SELECT COUNT(*) FROM Skills WHERE Id = 'shadow-mana' AND json_extract(Json, '$.Category') = 10") > 0)
            Execute(connection, transaction, "DELETE FROM Skills WHERE Id = 'shadow-mana'");
        var skill = ManaSkills.Create(dark.ManaSkillId, dark.Name, MagicSchoolDal.ManaAttributes[dark.Id]);
        skill.Sight = Migration19Sight(skill.Id, skill.Category);
        InsertNamedJson(connection, transaction, "Skills", skill.Id, skill.Name, JsonSerializer.Serialize(skill));
    }

    // Migration 28, powers stage 2c (design/POWERS.md "Built (stage 2c)"): a light's fuel is the first item pool. A
    // template's BurnSeconds becomes its "fuel" pool's Max (in Pools, a list), an item's its "fuel" level's Current
    // (in Pools, an object keyed by kind; no level means full, as no BurnSeconds did); the old keys go
    private static void MoveBurnTimeToFuelPools(SqliteConnection connection, SqliteTransaction transaction)
    {
        Execute(connection, transaction, @"
            UPDATE ItemTemplates SET Json = json_set(Json, '$.Pools', json_array(json_object(
                    'Kind', 'fuel', 'Max', json_extract(Json, '$.BurnSeconds'), 'Recharge', 0, 'RechargeAmount', 0, 'RechargeSeconds', 0)))
                WHERE json_type(Json, '$.BurnSeconds') = 'integer' AND json_extract(Json, '$.BurnSeconds') > 0;
            UPDATE ItemTemplates SET Json = json_remove(Json, '$.BurnSeconds') WHERE json_type(Json, '$.BurnSeconds') IS NOT NULL;
            UPDATE CharacterItems SET Json = json_set(Json, '$.Pools', json_object(
                    'fuel', json_object('Current', json_extract(Json, '$.BurnSeconds'), 'AsOfSeconds', 0)))
                WHERE json_type(Json, '$.BurnSeconds') = 'integer';
            UPDATE CharacterItems SET Json = json_remove(Json, '$.BurnSeconds') WHERE json_type(Json, '$.BurnSeconds') IS NOT NULL;");
    }

    // design/POWERS.md "Built (stage 4)": the Skillwire is the first item with sockets; its chip slots become one group of
    // chip sockets (skill chips say nothing: a chip is a chip-socket item by its type)
    private static void MoveChipSlotsToSockets(SqliteConnection connection, SqliteTransaction transaction)
    {
        Execute(connection, transaction, @"
            UPDATE ItemTemplates SET Json = json_set(Json, '$.Sockets', json_array(json_object(
                    'Count', json_extract(Json, '$.MaxChipSlots'), 'Kinds', json_array('chip'))))
                WHERE json_type(Json, '$.MaxChipSlots') = 'integer' AND json_extract(Json, '$.MaxChipSlots') > 0;
            UPDATE ItemTemplates SET Json = json_remove(Json, '$.MaxChipSlots') WHERE json_type(Json, '$.MaxChipSlots') IS NOT NULL;");
    }

    // design/POWERS.md "Built (stage 2d)": the staff's library of outside sources. How each stands at a table is in the
    // table's JSON ($.Sources), a character's cut-offs in the character's ($.SourceOutages)
    private static void CreatePowerSources(SqliteConnection connection, SqliteTransaction transaction)
    {
        Execute(connection, transaction, @"
            CREATE TABLE IF NOT EXISTS PowerSources (
                Id TEXT NOT NULL PRIMARY KEY,
                Name TEXT NOT NULL,
                Json TEXT NOT NULL
            );");
    }

    // design/POWERS.md "Extended actions: rituals, hacking and other long undertakings" (decision 25, stage 8a):
    // the table's extended actions, one JSON row each, its status a column so a table's running actions are one query
    private static void CreateExtendedActions(SqliteConnection connection, SqliteTransaction transaction)
    {
        Execute(connection, transaction, @"
            CREATE TABLE IF NOT EXISTS ExtendedActions (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                TableId TEXT NOT NULL,
                Status INTEGER NOT NULL,
                Json TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS IX_ExtendedActions_TableId ON ExtendedActions(TableId);");
    }

    // The bows, crossbows and slingshot were imported (data/ranged-weapons.csv) as taking no loose rounds, and no ammunition
    // was ever imported for them, so they couldn't be loaded. This only mends weapons already stored: a new database has
    // none and gets nothing.
    // - A weapon loaded a round at a time takes loose rounds, unless a magazine of its ammo type exists (the 9mm pistol,
    //   which is loaded from its magazine). A quiver, clip or speedloader isn't one: rounds are taken out of it.
    // - The ammunition a stored weapon takes is added when no template of that type is stored (the GM's own is kept).
    // - The shotgun is shot with "shotgun", which wasn't a skill: it becomes one, as Rifle is (Rocky 2026-12-21).
    // - Deleted (inactive) templates don't count: the game doesn't show them.
    //   It adds no damage of its own: a bow's damage is the bow's, a gun's is its round's.
    // - The spear's and javelin's melee skill was "staff", which isn't a skill: it is polearms, as the Staff's.
    private static void WireLooseAmmo(SqliteConnection connection, SqliteTransaction transaction)
    {
        var templates = new List<(long Id, JsonObject Json, JsonObject? Settings)>();
        using (var read = connection.CreateCommand())
        {
            read.Transaction = transaction;
            read.CommandText = "SELECT Id, Json FROM ItemTemplates ORDER BY Id";
            using var reader = read.ExecuteReader();
            while (reader.Read())
                if (ParseObject(reader.GetString(1)) is { } json
                    && !(json["IsActive"] is JsonValue active && active.TryGetValue<bool>(out var isActive) && !isActive))
                    templates.Add((reader.GetInt64(0), json, ParseObject(Text(json, "CustomProperties"))));
        }

        // The ammo types there are magazines for, and loose rounds for
        var magazineTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var roundTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (_, json, settings) in templates)
        {
            if (settings == null || Text(settings, "ammoType") is not { Length: > 0 } type)
                continue;
            if (IsType(json, ItemType.AmmoContainer) || (IsType(json, ItemType.Ammunition) && Flag(settings, "isContainer")))
            {
                if (Text(settings, "containerType")?.ToLowerInvariant() is not ("quiver" or "clip" or "speedloader"))
                    magazineTypes.Add(type);
            }
            else if (IsType(json, ItemType.Ammunition))
                roundTypes.Add(type);
        }

        var takenTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var usesShotgun = false;
        foreach (var (id, json, settings) in templates)
        {
            if (settings == null || !Flag(settings, "isRangedWeapon") || Flag(settings, "isThrown")
                || Text(settings, "ammoType") is not { Length: > 0 } type)
                continue;
            takenTypes.Add(type);
            usesShotgun |= string.Equals(Text(settings, "rangedSkill"), "shotgun", StringComparison.OrdinalIgnoreCase);
            if (Flag(settings, "acceptsLooseAmmo") || magazineTypes.Contains(type)
                || !string.Equals(Text(settings, "reloadType"), "SingleRound", StringComparison.OrdinalIgnoreCase))
                continue;
            settings["acceptsLooseAmmo"] = true;
            json["CustomProperties"] = settings.ToJsonString();
            SaveTemplate(connection, transaction, id, json);
        }

        // As data/ammo.csv has them
        AddRound("Arrow", "Standard arrow", "Arrow", "Piercing", 0.1m, 0.05m, 2);
        AddRound("Light crossbow bolt", "Bolt for a light crossbow", "Light bolt", "Piercing", 0.08m, 0.03m, 3);
        AddRound("Heavy crossbow bolt", "Bolt for a heavy crossbow", "Heavy bolt", "Piercing", 0.08m, 0.03m, 3);
        AddRound("Sling stone", "Smooth stone for a slingshot", "Stone", "Bashing", 0.1m, 0.01m, 0);

        if (usesShotgun)
            Execute(connection, transaction, @"
                INSERT INTO Skills (Id, Name, Json)
                SELECT 'shotgun', 'Shotgun', json_set(Json, '$.Id', 'shotgun', '$.Name', 'Shotgun') FROM Skills
                 WHERE Id = 'rifle' AND NOT EXISTS (SELECT 1 FROM Skills WHERE Id = 'shotgun' OR Name = 'shotgun' COLLATE NOCASE)");

        if (Count("SELECT COUNT(*) FROM Skills WHERE Id = 'staff' OR Name = 'staff' COLLATE NOCASE") == 0
            && Count("SELECT COUNT(*) FROM Skills WHERE Id = 'polearms'") > 0)
            Execute(connection, transaction, @"
                UPDATE ItemTemplates SET Json = json_set(Json, '$.RelatedSkill', 'polearms')
                 WHERE json_extract(Json, '$.ItemType') = 1 AND json_extract(Json, '$.RelatedSkill') = 'staff'");

        void AddRound(string name, string description, string ammoType, string damageType, decimal weight, decimal volume, int value)
        {
            if (!takenTypes.Contains(ammoType) || roundTypes.Contains(ammoType))
                return;
            using var insert = connection.CreateCommand();
            insert.Transaction = transaction;
            insert.CommandText = "INSERT INTO ItemTemplates (Json) VALUES (@Json)";
            insert.Parameters.AddWithValue("@Json", JsonSerializer.Serialize(new ItemTemplate
            {
                Name = name, Description = description, ItemType = ItemType.Ammunition,
                Weight = weight, Volume = volume, Value = value, IsStackable = true, MaxStackSize = 20, DamageType = damageType,
                CustomProperties = new JsonObject
                {
                    ["isAmmunition"] = true, ["ammoType"] = ammoType, ["damageModifier"] = 0
                }.ToJsonString()
            }));
            insert.ExecuteNonQuery();
        }

        long Count(string sql)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = sql;
            return Convert.ToInt64(command.ExecuteScalar());
        }

        static JsonObject? ParseObject(string? json)
        {
            if (string.IsNullOrWhiteSpace(json))
                return null;
            try
            {
                return JsonNode.Parse(json) as JsonObject;
            }
            catch (JsonException)
            {
                return null;
            }
        }

        static string? Text(JsonObject json, string key) =>
            json[key] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
        static bool Flag(JsonObject json, string key) =>
            json[key] is JsonValue value && value.TryGetValue<bool>(out var flag) && flag;
        static bool IsType(JsonObject json, ItemType type) =>
            json["ItemType"] is JsonValue value && value.TryGetValue<int>(out var number) && number == (int)type;

        static void SaveTemplate(SqliteConnection connection, SqliteTransaction transaction, long id, JsonObject json)
        {
            using var update = connection.CreateCommand();
            update.Transaction = transaction;
            update.CommandText = "UPDATE ItemTemplates SET Json = @Json WHERE Id = @Id";
            update.Parameters.AddWithValue("@Json", json.ToJsonString());
            update.Parameters.AddWithValue("@Id", id);
            update.ExecuteNonQuery();
        }
    }

    // The kept "General comp" skill's id and the duplicate's (finding 7, data/skills.csv): skill ids
    // match case-insensitively on import, and the kept one is the characters'
    private const string KeptGeneralCompId = "General comp";
    private const string DuplicateGeneralCompId = "general-comp";

    // Finding 7 (data/skills.csv, checked on a copy of the live database): the reading-don-t-speak
    // skill's name holds a cp1252 apostrophe stored as U+FFFD ("Reading (don�t speak)"), and a
    // second "General comp" skill (id general-comp, Category Other, ActionType None, DefaultTV 6, from
    // the CSV's row) sits beside the one characters use (id General comp, Category Knowledge,
    // ActionType Knowledge, DefaultTV 8). The CSV is fixed to match - one row, the kept skill's id and
    // category, an ASCII apostrophe - and this makes stored databases match it: the name repaired, and
    // general-comp removed - everything referencing it (character skills, item templates' related skill
    // and skill bonuses, items' enchantments, skill definitions' opposed skills, the tables' extended
    // actions) repointed to General comp first, so nothing is orphaned. A 2026-11-30 cleanup deleted
    // general-comp once and an import brought it back; the fixed CSV no longer does. Idempotent, and a
    // no-op on a new database where neither skill exists.
    private static void FixSkillData(SqliteConnection connection, SqliteTransaction transaction)
    {
        // The garbled name: an ASCII apostrophe, as the fixed data/skills.csv has it. Setting it again
        // changes nothing, and a database without the row is untouched
        Execute(connection, transaction, @"
            UPDATE Skills
               SET Name = 'Reading (don''t speak)',
                   Json = json_set(Json, '$.Name', 'Reading (don''t speak)')
             WHERE Id = 'reading-don-t-speak'");

        // Skill ids match case-insensitively (as the import and the repoint pass below do), so the
        // existence checks and the delete match each id case-insensitively too. `General comp` and
        // `general-comp` differ by space vs hyphen, not only case, so neither ever matches the other
        var kept = Count(connection, transaction, $"SELECT COUNT(*) FROM Skills WHERE Id COLLATE NOCASE = '{KeptGeneralCompId}'") > 0;
        var duplicate = Count(connection, transaction, $"SELECT COUNT(*) FROM Skills WHERE Id COLLATE NOCASE = '{DuplicateGeneralCompId}'") > 0;
        if (!duplicate)
            return;
        if (!kept)
        {
            // Only the duplicate is stored (the kept one was removed at some point): it becomes the
            // kept skill, id and canonical definition - Category Knowledge, ActionType Knowledge,
            // DefaultTV 8, as the kept General comp and the fixed data/skills.csv row have - so
            // nothing referencing it is orphaned and its settings are the kept skill's
            Execute(connection, transaction, $@"
                UPDATE Skills
                   SET Id = '{KeptGeneralCompId}',
                       Json = json_set(Json,
                           '$.Id', '{KeptGeneralCompId}',
                           '$.Category', {(int)SkillCategory.Knowledge},
                           '$.ActionType', {(int)ActionType.Knowledge},
                           '$.DefaultTV', 8)
                 WHERE Id COLLATE NOCASE = '{DuplicateGeneralCompId}'");
            RepointGeneralCompReferences(connection, transaction);
            MergeGeneralCompCharacterSkills(connection, transaction);
            return;
        }

        // Repoint every stored reference to general-comp (any casing: skill ids match
        // case-insensitively) to the kept id first, so nothing is orphaned when the duplicate goes
        RepointGeneralCompReferences(connection, transaction);

        // A character that held both skills now has two General comp entries: merge them into one
        MergeGeneralCompCharacterSkills(connection, transaction);

        Execute(connection, transaction, $"DELETE FROM Skills WHERE Id COLLATE NOCASE = '{DuplicateGeneralCompId}'");
    }

    // Every stored reference to general-comp (any casing) repoints to the kept id, so nothing is
    // orphaned when the duplicate is deleted or renamed: character skills, item templates' related
    // skill and skill bonuses, items' enchantments, skill definitions' opposed skills, extended actions
    private static void RepointGeneralCompReferences(SqliteConnection connection, SqliteTransaction transaction)
    {
        foreach (var table in new[] { "Characters", "ItemTemplates", "CharacterItems", "Skills", "ExtendedActions" })
            RepointSkillReferences(connection, transaction, table);
    }

    // A character that held both the kept General comp and the duplicate general-comp ends up with
    // two General comp entries once the references are repointed: merge them into one - the higher
    // level, the larger XP - so the character has a single General comp
    private static void MergeGeneralCompCharacterSkills(SqliteConnection connection, SqliteTransaction transaction)
    {
        var rows = new List<(object Key, string Json)>();
        using (var read = connection.CreateCommand())
        {
            read.Transaction = transaction;
            read.CommandText = "SELECT Id, Json FROM Characters WHERE Json LIKE '%General comp%' OR Json LIKE '%general-comp%'";
            using var reader = read.ExecuteReader();
            while (reader.Read())
                rows.Add((reader.GetValue(0), reader.GetString(1)));
        }
        foreach (var (key, json) in rows)
        {
            if (JsonNode.Parse(json) is not { } node || node is not JsonObject root || root["Skills"] is not JsonArray skills)
                continue;
            if (!MergeGeneralCompEntries(skills))
                continue;
            using var update = connection.CreateCommand();
            update.Transaction = transaction;
            update.CommandText = "UPDATE Characters SET Json = @Json WHERE Id = @Id";
            update.Parameters.AddWithValue("@Json", node.ToJsonString());
            update.Parameters.AddWithValue("@Id", key);
            update.ExecuteNonQuery();
        }
    }

    // Merges a character's General comp / general-comp skill entries into one: the higher level, the
    // larger XP. True when anything was merged
    private static bool MergeGeneralCompEntries(JsonArray skills)
    {
        var generalComp = new List<int>();
        for (var i = 0; i < skills.Count; i++)
        {
            if (skills[i] is JsonObject obj
                && obj["Id"] is JsonValue idValue
                && idValue.TryGetValue<string>(out var id)
                && (string.Equals(id, KeptGeneralCompId, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(id, DuplicateGeneralCompId, StringComparison.OrdinalIgnoreCase)))
                generalComp.Add(i);
        }
        if (generalComp.Count < 2)
            return false;

        // The entry to keep: the higher level (a tie broken by the larger XPBanked)
        var keptIndex = generalComp[0];
        foreach (var index in generalComp.Skip(1))
        {
            var kept = (JsonObject)skills[keptIndex]!;
            var candidate = (JsonObject)skills[index]!;
            if (SkillInt(candidate, "Level") > SkillInt(kept, "Level")
                || (SkillInt(candidate, "Level") == SkillInt(kept, "Level")
                    && SkillInt(candidate, "XPBanked") > SkillInt(kept, "XPBanked")))
                keptIndex = index;
        }

        var keeper = (JsonObject)skills[keptIndex]!;
        foreach (var index in generalComp.Where(i => i != keptIndex))
        {
            var other = (JsonObject)skills[index]!;
            // Keep the larger of each - the higher level and the larger XP - so no progress is lost
            keeper["Level"] = JsonValue.Create(Math.Max(SkillInt(keeper, "Level"), SkillInt(other, "Level")));
            keeper["XPBanked"] = JsonValue.Create(Math.Max(SkillInt(keeper, "XPBanked"), SkillInt(other, "XPBanked")));
            keeper["XPSpent"] = JsonValue.Create(Math.Max(SkillInt(keeper, "XPSpent"), SkillInt(other, "XPSpent")));
        }
        // Drop the merged-away entries, highest index first so the indices stay valid
        foreach (var index in generalComp.Where(i => i != keptIndex).OrderByDescending(i => i))
            skills.RemoveAt(index);
        return true;
    }

    private static int SkillInt(JsonObject skill, string property) =>
        skill[property] is JsonValue value && value.TryGetValue<int>(out var n) ? n : 0;

    // Replaces every string equal to general-comp (any casing) with the kept skill's id, in a table's
    // JSON column: character skills, item templates' related skill and skill bonuses, items'
    // enchantments, skill definitions' opposed skills, extended actions. LIKE is case-insensitive for
    // ASCII, so the WHERE finds every casing; a row whose JSON doesn't parse is left alone (it cannot
    // be rewritten safely), and the duplicate's own Skills row is rewritten too - harmless, it is
    // deleted right after.
    private static void RepointSkillReferences(SqliteConnection connection, SqliteTransaction transaction, string table)
    {
        var rows = new List<(object Key, string Json)>();
        using (var read = connection.CreateCommand())
        {
            read.Transaction = transaction;
            read.CommandText = $"SELECT Id, Json FROM {table} WHERE Json LIKE '%{DuplicateGeneralCompId}%'";
            using var reader = read.ExecuteReader();
            while (reader.Read())
                rows.Add((reader.GetValue(0), reader.GetString(1)));
        }
        foreach (var (key, json) in rows)
        {
            if (JsonNode.Parse(json) is not { } node || !RepointSkillIdsIn(node))
                continue;
            using var update = connection.CreateCommand();
            update.Transaction = transaction;
            update.CommandText = $"UPDATE {table} SET Json = @Json WHERE Id = @Id";
            update.Parameters.AddWithValue("@Json", node.ToJsonString());
            update.Parameters.AddWithValue("@Id", key);
            update.ExecuteNonQuery();
        }
    }

    // Replaces every string equal to general-comp (any casing) with the kept skill's id, in place;
    // true when anything changed
    private static bool RepointSkillIdsIn(JsonNode? node)
    {
        var changed = false;
        switch (node)
        {
            case JsonObject obj:
                foreach (var property in obj.ToList())
                {
                    if (IsDuplicateGeneralComp(property.Value))
                    {
                        obj[property.Key] = KeptGeneralCompId;
                        changed = true;
                    }
                    else if (RepointSkillIdsIn(property.Value))
                        changed = true;
                }
                break;
            case JsonArray array:
                for (var i = 0; i < array.Count; i++)
                {
                    if (IsDuplicateGeneralComp(array[i]))
                    {
                        array[i] = KeptGeneralCompId;
                        changed = true;
                    }
                    else if (RepointSkillIdsIn(array[i]))
                        changed = true;
                }
                break;
        }
        return changed;
    }

    private static bool IsDuplicateGeneralComp(JsonNode? node) =>
        node is JsonValue value
        && value.TryGetValue<string>(out var text)
        && string.Equals(text, DuplicateGeneralCompId, StringComparison.OrdinalIgnoreCase);

    private static long Count(SqliteConnection connection, SqliteTransaction transaction, string sql)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        return Convert.ToInt64(command.ExecuteScalar());
    }

    // Stage 10 (design/POWERS.md "Starter spells"; design/STARTER_SPELLS.md): the reviewed starter set, seeded
    // per school. The data lives in Seed/StarterSpells.json (an embedded resource: one entry per spell of the
    // reviewed set in its order, holding the skill definition with its Power settings, plus the effect
    // templates the spells need); this migration only reads it. Each spell skill is inserted only if its id
    // is missing and no skill of its name is stored (case-insensitive: the GM's own skill of that name wins,
    // two skills of one name leaving the skill list ambiguous). A stored effect template is reused only while
    // it is active and of the seed's effect type (the GM's own is kept, and so is the system's own Darkvision);
    // one a GM deleted (a stored row set inactive) or of another effect type is not - a spell must not point at
    // a template that is out of play or unrelated - so the seed's own template is inserted instead: under the
    // seed's name when no stored template has it, else under "<name> (starter)" beside the one holding it. The
    // seed's own templates are not system templates (the GM's to edit or delete). Each spell's outcome
    // resolves its template by name to the id it points at; a seed spell stored from an earlier run is
    // brought to the id the seed resolves now, so a re-run never leaves it on a deleted or unrelated one.
    // design/POWERS.md decision 51 (stage 10c): the damage type a school's color gives a power paid with its mana
    // (mana:any). The five core schools' defaults (each the majority damage type of that school's seeded
    // starter spells) - fire, water, light and dark Energy, life Piercing - set only where the school's stored JSON has
    // no DamageType at all: the GM's own value wins. The editor stores "the spell's own" (null) as the absent
    // key, never an explicit null, so a school without a value gets the default again on a re-run - migration 34
    // runs once per database. Schools are stored as JSON, so no column; a school the GM
    // added is untouched (it has no default here).
    private static void AddSchoolDamageTypes(SqliteConnection connection, SqliteTransaction transaction)
    {
        var defaults = new Dictionary<string, string>
        {
            ["fire"] = "Energy",
            ["water"] = "Energy",
            ["light"] = "Energy",
            ["life"] = "Piercing",
            ["dark"] = "Energy"
        };
        foreach (var (id, damageType) in defaults)
        {
            using var update = connection.CreateCommand();
            update.Transaction = transaction;
            // json_set only where the property is absent: json_type is SQL NULL only when the
            // key is missing - json_extract IS NULL would also match an explicit null. The editor never stores
            // one (a null DamageType is written as the absent key), so a school without a value gets the default
            // again on a re-run; migration 34 runs once per database
            update.CommandText = "UPDATE MagicSchools SET Json = json_set(Json, '$.DamageType', @DamageType) WHERE Id = @Id AND json_type(Json, '$.DamageType') IS NULL";
            update.Parameters.AddWithValue("@DamageType", damageType);
            update.Parameters.AddWithValue("@Id", id);
            update.ExecuteNonQuery();
        }
    }

    private static void AddStarterSpells(SqliteConnection connection, SqliteTransaction transaction)
    {
        var seed = LoadStarterSpells()
            ?? throw new InvalidOperationException("The starter spells seed (Seed/StarterSpells.json) is not embedded in this build.");

        // The templates the spells name: a stored one is reused only while it is active and of the seed's
        // effect type; the name the seed's own template was inserted under on an earlier run ("(starter)"
        // beside one holding the seed's name) is reused too, so a re-run changes nothing.
        var storedTemplates = new Dictionary<string, List<(int Id, int EffectType, bool IsActive)>>(StringComparer.OrdinalIgnoreCase);
        using (var existing = connection.CreateCommand())
        {
            existing.Transaction = transaction;
            existing.CommandText = "SELECT Name, Id, EffectType, IsActive FROM EffectTemplates";
            using var reader = existing.ExecuteReader();
            while (reader.Read())
            {
                var storedName = reader.GetString(0);
                if (!storedTemplates.TryGetValue(storedName, out var holders))
                    storedTemplates[storedName] = holders = [];
                holders.Add((reader.GetInt32(1), reader.GetInt32(2), reader.GetInt32(3) == 1));
            }
        }
        var templateIds = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var template in seed.EffectTemplates)
        {
            // An active template of the seed's effect type under the seed's name is reused as it stands
            var reuse = ReusableTemplate(storedTemplates, template.Name, template.EffectType);
            var name = template.Name;
            if (reuse == null && storedTemplates.ContainsKey(template.Name))
            {
                // The name is held by one deleted (inactive) or of another effect type: the seed's template
                // is inserted beside it under the starter name - unless an earlier run already put one there
                name = template.Name + " (starter)";
                reuse = ReusableTemplate(storedTemplates, name, template.EffectType);
            }
            if (reuse is { } reused)
            {
                templateIds[template.Name] = reused;
                continue;
            }
            using var insert = connection.CreateCommand();
            insert.Transaction = transaction;
            EffectTemplateDal.PrepareInsert(insert, new EffectTemplateDto
            {
                Name = name,
                EffectType = template.EffectType,
                Description = template.Description,
                IconName = template.IconName,
                Color = template.Color,
                DefaultDurationValue = template.DefaultDurationValue,
                DurationType = template.DurationType,
                StateJson = template.StateJson,
                Tags = template.Tags,
                // Not system: the GM's own to edit or delete (EffectTemplateDeleter keeps the system's)
                IsSystem = false,
                IsActive = true,
                CreatedAt = DateTime.UtcNow,
            }, withId: false);
            templateIds[template.Name] = Convert.ToInt32(insert.ExecuteScalar());
        }

        // The id of a template stored under <paramref name="name"/> that is active and of <paramref name="type"/>,
        // or null when none is
        static int? ReusableTemplate(Dictionary<string, List<(int Id, int EffectType, bool IsActive)>> stored,
            string name, EffectType type)
        {
            if (!stored.TryGetValue(name, out var holders))
                return null;
            foreach (var holder in holders)
                if (holder.IsActive && holder.EffectType == (int)type)
                    return holder.Id;
            return null;
        }

        // Every spell skill, only if its id is missing and no skill of its name is stored (the GM's own wins:
        // the names are kept so two seeds of one name never land either), its outcome's template resolved by
        // name to the id stored. One stored under the seed's id already is brought to the id the seed resolves
        // now (the template it pointed at may have been deleted since, or be unrelated); the rest of its
        // definition stays as stored, so a re-run otherwise changes nothing.
        var storedSkillNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var storedSkillIds = new HashSet<string>(StringComparer.Ordinal);
        using (var existing = connection.CreateCommand())
        {
            existing.Transaction = transaction;
            existing.CommandText = "SELECT Id, Name FROM Skills";
            using var reader = existing.ExecuteReader();
            while (reader.Read())
            {
                storedSkillNames.Add(reader.GetString(1));
                storedSkillIds.Add(reader.GetString(0));
            }
        }
        foreach (var spell in seed.Spells)
        {
            var skill = spell.Skill;
            if (storedSkillIds.Contains(skill.Id))
            {
                if (spell.EffectTemplate is { } templateName
                        && skill.Power?.Outcome is { }
                        && templateIds.TryGetValue(templateName, out var templateId))
                    RetargetOutcomeTemplate(connection, transaction, skill.Id, templateId);
                continue;
            }
            if (storedSkillNames.Contains(skill.Name))
                continue;
            if (spell.EffectTemplate is { } storedTemplateName
                    && skill.Power?.Outcome is { } outcome
                    && templateIds.TryGetValue(storedTemplateName, out var storedTemplateId))
                outcome.EffectTemplateId = storedTemplateId;
            skill.Sight = Migration19Sight(skill.Id, skill.Category);
            InsertNamedJson(connection, transaction, "Skills", skill.Id, skill.Name, JsonSerializer.Serialize(skill));
            storedSkillNames.Add(skill.Name);
        }
    }

    // The stored skill's outcome points at the id the seed resolves: read its JSON, set the reference when it
    // differs and write it back (the rest of the definition stays as stored). Nothing when the skill is not a
    // spell with power settings, or the reference already agrees - a re-run changes nothing.
    private static void RetargetOutcomeTemplate(SqliteConnection connection, SqliteTransaction transaction,
        string skillId, int templateId)
    {
        string? json;
        using (var select = connection.CreateCommand())
        {
            select.Transaction = transaction;
            select.CommandText = "SELECT Json FROM Skills WHERE Id = @Id";
            select.Parameters.AddWithValue("@Id", skillId);
            json = select.ExecuteScalar() as string;
        }
        if (json == null)
            return;
        Skill stored;
        try
        {
            stored = JsonSerializer.Deserialize<Skill>(json) ?? new Skill();
        }
        catch (JsonException)
        {
            return;
        }
        if (stored.Power?.Outcome is not { } outcome || outcome.EffectTemplateId == templateId)
            return;
        outcome.EffectTemplateId = templateId;
        using var update = connection.CreateCommand();
        update.Transaction = transaction;
        update.CommandText = "UPDATE Skills SET Json = @Json WHERE Id = @Id";
        update.Parameters.AddWithValue("@Json", JsonSerializer.Serialize(stored));
        update.Parameters.AddWithValue("@Id", skillId);
        update.ExecuteNonQuery();
    }

    private static StarterSpellsSeed? LoadStarterSpells()
    {
        var assembly = typeof(SchemaInitializer).Assembly;
        var resource = assembly.GetManifestResourceNames()
            .FirstOrDefault(name => name.EndsWith("StarterSpells.json", StringComparison.OrdinalIgnoreCase));
        if (resource is null)
            return null;
        using var stream = assembly.GetManifestResourceStream(resource);
        return stream is null ? null : JsonSerializer.Deserialize<StarterSpellsSeed>(stream);
    }

    // The seed document (Seed/StarterSpells.json): the spells of the reviewed set in its order, and the effect
    // templates they need. Each spell's skill is the skill definition as stored (its Power settings included),
    // and the template its outcome names is resolved by name to the id stored.
    private sealed record StarterSpellsSeed(List<StarterSpellSeed> Spells, List<StarterEffectTemplateSeed> EffectTemplates);

    private sealed record StarterSpellSeed(string Id, string Name, string Group, string? School, string Band,
        int CastingTv, string? EffectTemplate, Skill Skill);

    private sealed record StarterEffectTemplateSeed(string Name, EffectType EffectType, string? Description,
        string? IconName, string? Color, int? DefaultDurationValue, DurationType DurationType, string? StateJson,
        string? Tags);

    private static void InsertNamedJson(SqliteConnection connection, SqliteTransaction transaction, string table, string id, string name, string json)
    {
        using var insert = connection.CreateCommand();
        insert.Transaction = transaction;
        insert.CommandText = $"INSERT OR IGNORE INTO {table} (Id, Name, Json) VALUES (@Id, @Name, @Json)";
        insert.Parameters.AddWithValue("@Id", id);
        insert.Parameters.AddWithValue("@Name", name);
        insert.Parameters.AddWithValue("@Json", json);
        insert.ExecuteNonQuery();
    }

    private static bool TableExists(SqliteConnection connection, SqliteTransaction transaction, string table)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = @Name";
        command.Parameters.AddWithValue("@Name", table);
        return Convert.ToInt64(command.ExecuteScalar()) > 0;
    }

    private static bool ColumnExists(SqliteConnection connection, SqliteTransaction transaction, string table, string column)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT COUNT(*) FROM pragma_table_info(@Table) WHERE name = @Column";
        command.Parameters.AddWithValue("@Table", table);
        command.Parameters.AddWithValue("@Column", column);
        return Convert.ToInt64(command.ExecuteScalar()) > 0;
    }

    private static void Execute(SqliteConnection connection, SqliteTransaction? transaction, string sql)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }
}
