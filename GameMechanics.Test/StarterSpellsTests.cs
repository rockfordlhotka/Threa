using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Combat;
using GameMechanics.Messaging;
using GameMechanics.Messaging.InMemory;
using GameMechanics.Powers;
using GameMechanics.Skills;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Threa.Dal;
using Threa.Dal.Dto;
using Threa.Dal.Sqlite;

namespace GameMechanics.Test;

/// <summary>
/// design/POWERS.md stage 10 (design/STARTER_SPELLS.md): the reviewed starter set, seeded by migration 32 —
/// all 117 spell skills in the document's order with their Power settings, the effect templates the spells
/// need, and insert-if-missing (a spell skill is skipped when its id or, case-insensitively, its name is
/// already stored - the GM's own wins; a stored template is reused only while it is active and of the
/// seed's effect type, otherwise the seed's own template is inserted under "<name> (starter)" beside the
/// one holding the name; a re-run changes nothing). The seed's own templates are the GM's to edit or
/// delete (not system); the system's own Darkvision is kept as it is.
/// </summary>
[TestClass]
public class StarterSpellsTests : TestBase
{
    private readonly DeterministicDiceRoller _dice = new DeterministicDiceRoller().SetDefaults();

    protected override void ConfigureAdditionalServices(IServiceCollection services)
    {
        services.AddSingleton<IDiceRoller>(_dice);
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddGameMechanics();
        services.AddInMemoryMessaging();
    }

    private ISkillDal Skills => Services!.GetRequiredService<ISkillDal>();
    private IEffectTemplateDal Templates => Services!.GetRequiredService<IEffectTemplateDal>();
    private IDataPortal<SkillDefinitionEdit> SkillDefinitions => Services!.GetRequiredService<IDataPortal<SkillDefinitionEdit>>();
    private IDataPortal<CharacterEdit> Characters => Services!.GetRequiredService<IDataPortal<CharacterEdit>>();
    private ITableDal Tables => Services!.GetRequiredService<ITableDal>();
    private PowerCastingService Casting => Services!.GetRequiredService<PowerCastingService>();

    /// <summary>The seed document as embedded in Threa.Dal.Sqlite (data, not code: the migration reads it).</summary>
    private static JsonDocument LoadSeed()
    {
        var assembly = typeof(EffectTemplateDal).Assembly;
        var name = assembly.GetManifestResourceNames()
            .Single(n => n.EndsWith("StarterSpells.json", StringComparison.OrdinalIgnoreCase));
        using var stream = assembly.GetManifestResourceStream(name)!;
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return JsonDocument.Parse(buffer.ToArray());
    }

    private static List<JsonElement> SpellsOf(JsonDocument seed) =>
        seed.RootElement.GetProperty("Spells").EnumerateArray().ToList();

    private static List<JsonElement> TemplatesOf(JsonDocument seed) =>
        seed.RootElement.GetProperty("EffectTemplates").EnumerateArray().ToList();

    private static string NameOf(JsonElement spell) => spell.GetProperty("Name").GetString()!;

    // === The seed data itself ===

    [TestMethod]
    public void Seed_HasEveryStarterSpell_InTheDocumentsOrder()
    {
        var seed = LoadSeed();
        var spells = SpellsOf(seed);
        var templates = TemplatesOf(seed);

        Assert.AreEqual(117, spells.Count, "every spell of the reviewed set, in its order");
        var ids = spells.Select(s => s.GetProperty("Id").GetString()).ToList();
        Assert.AreEqual(ids.Count, ids.Distinct().Count(), "spell ids are unique");

        // The document's sections, in order: Fire, Water, Light, Life, Dark, Multi-school, Any color.
        var expectedGroups = new[] { "Fire", "Water", "Light", "Life", "Dark", "Multi-school", "Any color" };
        var expectedCounts = new[] { 14, 22, 21, 18, 11, 15, 16 };
        var sequence = spells.Select(s => s.GetProperty("Group").GetString()!).ToList();
        var blocks = sequence.GroupBy(g => g).ToList();
        CollectionAssert.AreEqual(expectedGroups, blocks.Select(b => b.Key).ToArray(), "the document's groups, in order");
        for (var i = 0; i < expectedGroups.Length; i++)
            Assert.AreEqual(expectedCounts[i], blocks[i].Count(), $"{expectedGroups[i]} spells");
        // Each group is one consecutive block (the document's order, not interleaved).
        var transitions = sequence.Zip(sequence.Skip(1), (a, b) => a != b ? 1 : 0).Sum();
        Assert.AreEqual(expectedGroups.Length - 1, transitions, "each group is one consecutive block");

        Assert.AreEqual("spell-shield-of-flame", spells[0].GetProperty("Id").GetString());
        Assert.AreEqual("Shield of Flame", NameOf(spells[0]));
        Assert.AreEqual("spell-wall", spells[^1].GetProperty("Id").GetString());
        Assert.AreEqual("Wall", NameOf(spells[^1]));

        // Every spell: its skill definition with its Power settings, and the templates it needs exist.
        var templateNames = templates.Select(t => t.GetProperty("Name").GetString()).ToList();
        Assert.AreEqual(templateNames.Count, templateNames.Distinct().Count(), "template names are unique");
        foreach (var spell in spells)
        {
            var name = NameOf(spell);
            var skill = spell.GetProperty("Skill");
            Assert.AreEqual(JsonValueKind.Object, skill.ValueKind, $"{name}: a skill definition");
            Assert.AreEqual((int)SkillCategory.Spell, skill.GetProperty("Category").GetInt32(), $"{name}: a spell skill");
            Assert.IsTrue(skill.GetProperty("IsMagic").GetBoolean(), $"{name}: a magic skill");
            var power = skill.GetProperty("Power");
            Assert.AreEqual(JsonValueKind.Array, power.GetProperty("PoolCosts").ValueKind, $"{name}: pool costs");
            foreach (var cost in power.GetProperty("PoolCosts").EnumerateArray())
            {
                var pool = cost.GetProperty("Pool").GetString()!;
                Assert.IsTrue(pool.StartsWith("mana:", StringComparison.Ordinal), $"{name}: {pool} is a mana pool");
                Assert.IsTrue(cost.GetProperty("Amount").GetInt32() >= 1, $"{name}: {pool} costs at least 1");
            }
            var tags = power.GetProperty("Tags").EnumerateArray().Select(t => t.GetString()).ToList();
            CollectionAssert.Contains(tags, "magical", $"{name}: tagged magical");
            Assert.IsTrue(power.GetProperty("Requirements").GetProperty("Gestures").GetBoolean(), $"{name}: gestures");
            Assert.IsTrue(power.GetProperty("Requirements").GetProperty("Vocals").GetBoolean(), $"{name}: vocals");
            Assert.AreEqual(0, power.GetProperty("Requirements").GetProperty("Components").GetArrayLength(), $"{name}: no components");

            var template = spell.GetProperty("EffectTemplate");
            if (template.ValueKind != JsonValueKind.Null)
                CollectionAssert.Contains(templateNames, template.GetString(), $"{name}: its template is in the seed");
        }

        // 18 templates, the system's own (Darkvision) among them, mirroring the seeded one.
        Assert.AreEqual(18, templates.Count);
        var darkvision = templates.Single(t => t.GetProperty("Name").GetString() == "Darkvision");
        Assert.AreEqual((int)DurationType.Permanent, darkvision.GetProperty("DurationType").GetInt32());
        StringAssert.Contains(darkvision.GetProperty("StateJson").GetString()!, "DarkvisionMeters");
    }

    [TestMethod]
    public void Seed_AnyColorSpells_CostTheAnySchoolPool_AndOnlyPowerSpells_TakeX()
    {
        var seed = LoadSeed();
        var spells = SpellsOf(seed);
        var anyColor = spells.Where(s => s.GetProperty("Group").GetString() == "Any color"
                && s.GetProperty("School").ValueKind == JsonValueKind.Null).ToList();
        Assert.AreEqual(16, anyColor.Count, "the any-color spells are given {M}");
        foreach (var spell in anyColor)
        {
            var pools = spell.GetProperty("Skill").GetProperty("Power").GetProperty("PoolCosts").EnumerateArray().ToList();
            Assert.IsTrue(pools.Any(p => p.GetProperty("Pool").GetString() == "mana:any"),
                $"{NameOf(spell)}: {{M}} costs the any-one-school pool");
        }
        foreach (var spell in spells)
        {
            var power = spell.GetProperty("Skill").GetProperty("Power");
            var variable = power.GetProperty("VariableCost").GetBoolean();
            var pumps = power.GetProperty("Pump");
            if (variable)
            {
                // Every X spell says what a point of power buys (decision 53) — the editor's rule.
                Assert.AreNotEqual((int)PowerPumpBuys.None, pumps.GetProperty("Buys").GetInt32(),
                    $"{NameOf(spell)}: an X spell says what power buys");
                Assert.IsTrue(pumps.GetProperty("Fatigue").GetBoolean(), $"{NameOf(spell)}: power can be pumped");
            }
            else
            {
                Assert.AreEqual((int)PowerPumpBuys.None, pumps.GetProperty("Buys").GetInt32(),
                    $"{NameOf(spell)}: no X, no pump");
                Assert.IsFalse(pumps.GetProperty("Fatigue").GetBoolean(), $"{NameOf(spell)}: no X, no pump");
            }
        }
    }

    // === What migration 32 seeds ===

    [TestMethod]
    public async Task Migration_SeesEverySpellSkill_WithItsSettings()
    {
        InitServices(seedData: false);
        var seed = LoadSeed();
        var spells = SpellsOf(seed);
        var stored = (await Skills.GetAllSkillsAsync()).Where(s => s.Id.StartsWith("spell-", StringComparison.Ordinal)).ToList();
        Assert.AreEqual(117, stored.Count, "every spell skill is seeded");
        var byId = stored.ToDictionary(s => s.Id);

        var templateIds = (await Templates.GetAllTemplatesAsync()).ToDictionary(t => t.Name, StringComparer.OrdinalIgnoreCase);
        foreach (var spell in spells)
        {
            var id = spell.GetProperty("Id").GetString()!;
            Assert.IsTrue(byId.ContainsKey(id), $"{id}: seeded");
            var db = byId[id];
            var file = JsonSerializer.Deserialize<Skill>(spell.GetProperty("Skill").GetRawText())!;

            Assert.AreEqual(file.Name, db.Name, $"{id}: name");
            Assert.AreEqual(SkillCategory.Spell, db.Category, $"{id}: category");
            Assert.IsTrue(db.IsMagic, $"{id}: magic");
            Assert.AreEqual(file.Trained, db.Trained, $"{id}: trained difficulty");
            Assert.AreEqual(file.Untrained, db.Untrained, $"{id}: untrained difficulty");
            Assert.AreEqual(file.PrimaryAttribute, db.PrimaryAttribute, $"{id}: primary attribute");
            Assert.AreEqual(file.Takes, db.Takes, $"{id}: takes");
            Assert.AreEqual(file.TakesRounds, db.TakesRounds, $"{id}: takes rounds");
            Assert.IsNotNull(db.Power, $"{id}: keeps its power settings (a spell category does)");

            var fp = file.Power!;
            var dp = db.Power;
            CollectionAssert.AreEqual(fp.PoolCosts.Select(c => (c.Pool, c.Amount)).ToList(),
                dp.PoolCosts.Select(c => (c.Pool, c.Amount)).ToList(), $"{id}: pool costs");
            Assert.AreEqual(fp.GenericCost, dp.GenericCost, $"{id}: generic cost");
            Assert.AreEqual(fp.VariableCost, dp.VariableCost, $"{id}: X");
            Assert.AreEqual(fp.Speed, dp.Speed, $"{id}: speed");
            Assert.IsTrue(dp.Requirements.Gestures && dp.Requirements.Vocals, $"{id}: requirements");
            Assert.AreEqual(0, dp.Requirements.Components.Count, $"{id}: no components");
            Assert.AreEqual(fp.Check.Kind, dp.Check.Kind, $"{id}: check kind");
            Assert.AreEqual(fp.Check.TV, dp.Check.TV, $"{id}: casting TV");
            Assert.AreEqual(fp.Check.ResistWith, dp.Check.ResistWith, $"{id}: resists with");
            Assert.AreEqual(fp.Delivery.Kind, dp.Delivery.Kind, $"{id}: delivery");
            Assert.AreEqual(fp.Delivery.Range, dp.Delivery.Range, $"{id}: range");
            Assert.AreEqual(fp.Delivery.AreaMeters, dp.Delivery.AreaMeters, $"{id}: area");
            Assert.AreEqual(fp.Delivery.PlaceSeconds, dp.Delivery.PlaceSeconds, $"{id}: place seconds");
            Assert.AreEqual(fp.Delivery.PlaceDarkness, dp.Delivery.PlaceDarkness, $"{id}: place darkness");
            Assert.AreEqual(fp.Outcome.DamageType, dp.Outcome.DamageType, $"{id}: damage type");
            Assert.AreEqual(fp.Outcome.BaseDamage, dp.Outcome.BaseDamage, $"{id}: base damage");
            Assert.AreEqual(fp.Outcome.Scale, dp.Outcome.Scale, $"{id}: scale");
            Assert.AreEqual(fp.Outcome.Healing, dp.Outcome.Healing, $"{id}: healing");
            Assert.AreEqual(fp.Pump.Fatigue, dp.Pump.Fatigue, $"{id}: pump");
            Assert.AreEqual(fp.Pump.Buys, dp.Pump.Buys, $"{id}: pump buys");
            Assert.AreEqual(fp.Pump.Description, dp.Pump.Description, $"{id}: pump description");
            Assert.AreEqual(fp.Lasting.Kind, dp.Lasting.Kind, $"{id}: lasting");
            CollectionAssert.AreEqual(fp.Tags, dp.Tags, $"{id}: tags");

            // The outcome's template resolves by name to the stored id.
            var templateName = spell.GetProperty("EffectTemplate");
            if (templateName.ValueKind != JsonValueKind.Null)
            {
                Assert.IsNotNull(dp.Outcome.EffectTemplateId, $"{id}: its template resolves");
                Assert.AreEqual(templateIds[templateName.GetString()!].Id, dp.Outcome.EffectTemplateId.Value,
                    $"{id}: to the stored template's id");
            }
            else
            {
                Assert.IsNull(dp.Outcome.EffectTemplateId, $"{id}: no template to resolve");
            }
        }
    }

    [TestMethod]
    public async Task Migration_SeesEveryEffectTemplate_TheSpellsNeed()
    {
        InitServices(seedData: false);
        var seed = LoadSeed();
        var stored = await Templates.GetAllTemplatesAsync();
        var byName = stored.GroupBy(t => t.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

        foreach (var template in TemplatesOf(seed))
        {
            var name = template.GetProperty("Name").GetString()!;
            Assert.IsTrue(byName.ContainsKey(name), $"{name}: seeded");
            Assert.AreEqual(1, byName[name].Count, $"{name}: seeded once (insert only if missing)");
            var row = byName[name][0];
            Assert.AreEqual(template.GetProperty("EffectType").GetInt32(), (int)row.EffectType, $"{name}: type");
            Assert.AreEqual(template.GetProperty("DurationType").GetInt32(), (int)row.DurationType, $"{name}: duration type");
            var duration = template.GetProperty("DefaultDurationValue");
            Assert.AreEqual(duration.ValueKind == JsonValueKind.Null ? null : duration.GetInt32(), row.DefaultDurationValue,
                $"{name}: duration");
            // The seed's own templates are the GM's (not system, to edit or delete); one already stored under
            // the name (the system's own Darkvision) is kept as it is
            Assert.AreEqual(name == "Darkvision", row.IsSystem, $"{name}: system as it stands");
            var state = template.GetProperty("StateJson");
            if (state.ValueKind != JsonValueKind.Null)
                // The kept one (the system's own Darkvision) is stored however the system stored it.
                Assert.IsTrue(state.GetString() is { } fileState && row.StateJson is { } rowState
                        && JsonNode.DeepEquals(JsonNode.Parse(fileState), JsonNode.Parse(rowState)),
                    $"{name}: state");
        }

        // The dazzle, the low-light sight and the light carry the doc's numbers.
        StringAssert.Contains(stored.Single(t => t.Name == "Flare").StateJson!, "ASModifier");
        StringAssert.Contains(stored.Single(t => t.Name == "Night vision").StateJson!, "LowLight");
        StringAssert.Contains(stored.Single(t => t.Name == "Light").StateJson!, "BrightMeters");
    }

    [TestMethod]
    public async Task Migration_Rerun_KeepsTheGmsOwnSkillAndTemplate()
    {
        InitServices(seedData: false);
        Assert.IsTrue((await Skills.GetAllSkillsAsync()).Count > 0, "the schema is up (the first DAL call runs it)");
        // A GM's own skill of a seeded id and template of a seeded name, then migration 32 runs again.
        await using (var connection = new SqliteConnection($"Data Source={DbPath}"))
        {
            await connection.OpenAsync();
            using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE Skills SET Name = 'GM own Flare', Json = '{"Id":"spell-flare","Name":"GM own Flare","Category":11,"IsMagic":true}' WHERE Id = 'spell-flare';
                UPDATE EffectTemplates SET Description = 'GM own dazzle' WHERE Name = 'Flare';
                DELETE FROM SchemaVersion WHERE Version >= 32;
                """;
            await command.ExecuteNonQueryAsync();
        }

        new SqliteDatabase(DbPath!).EnsureSchema();

        var flare = await Skills.GetSkillAsync("spell-flare");
        Assert.IsNotNull(flare);
        Assert.AreEqual("GM own Flare", flare.Name, "the GM's own skill of that id is kept");
        var templates = await Templates.GetAllTemplatesAsync();
        Assert.AreEqual(1, templates.Count(t => t.Name == "Flare"), "the template is not seeded twice");
        Assert.AreEqual("GM own dazzle", templates.Single(t => t.Name == "Flare").Description, "the GM's own template is kept");
        var count = (await Skills.GetAllSkillsAsync()).Count(s => s.Id.StartsWith("spell-", StringComparison.Ordinal));
        Assert.AreEqual(117, count, "no spell skill is seeded twice");
        // The rest of the set is untouched, and a kept spell still resolves its template by name.
        var wall = await Skills.GetSkillAsync("spell-wall-of-flame");
        Assert.IsNotNull(wall);
        Assert.AreEqual("Wall of Flame", wall.Name);
        var terror = await Skills.GetSkillAsync("spell-terror");
        Assert.IsNotNull(terror?.Power?.Outcome.EffectTemplateId);
        Assert.AreEqual(templates.Single(t => t.Name == "Terror").Id, terror.Power.Outcome.EffectTemplateId);
    }

    [TestMethod]
    public async Task Migration_SkipsASeededSpellWhoseNameAGmsOwnSkillAlreadyHas()
    {
        InitServices(seedData: false);
        Assert.IsTrue((await Skills.GetAllSkillsAsync()).Count > 0, "the schema is up (the first DAL call runs it)");
        // The seeded Fireball (id spell-fireball) is removed and the GM's own skill of the name "Fireball" (another
        // id) stands in its place, then migration 32 runs again: the seeded Fireball is skipped, the GM's own wins.
        await using (var connection = new SqliteConnection($"Data Source={DbPath}"))
        {
            await connection.OpenAsync();
            using var command = connection.CreateCommand();
            command.CommandText = """
                DELETE FROM Skills WHERE Id = 'spell-fireball';
                INSERT INTO Skills (Id, Name, Json) VALUES ('gm-fireball', 'Fireball', '{"Id":"gm-fireball","Name":"Fireball","Category":11,"IsMagic":true}');
                DELETE FROM SchemaVersion WHERE Version >= 32;
                """;
            await command.ExecuteNonQueryAsync();
        }

        new SqliteDatabase(DbPath!).EnsureSchema();

        Assert.IsNull(await Skills.GetSkillAsync("spell-fireball"),
            "the seeded Fireball is skipped: a skill of its name is stored (the GM's own wins)");
        var gms = await Skills.GetSkillAsync("gm-fireball");
        Assert.IsNotNull(gms);
        Assert.AreEqual("Fireball", gms.Name, "the GM's own skill stands");
        var stored = await Skills.GetAllSkillsAsync();
        Assert.AreEqual(116, stored.Count(s => s.Id.StartsWith("spell-", StringComparison.Ordinal)),
            "the other 116 spells are still seeded");
        Assert.AreEqual(1, stored.Count(s => string.Equals(s.Name, "Fireball", StringComparison.OrdinalIgnoreCase)),
            "one skill of the name Fireball: the GM's own");
    }

    [TestMethod]
    public async Task Migration_TheSeedsTerrorSpell_PointsAtAnActiveTemplate_WhenTheStoredOneIsInactive()
    {
        InitServices(seedData: false);
        Assert.IsTrue((await Skills.GetAllSkillsAsync()).Count > 0, "the schema is up (the first DAL call runs it)");
        // The GM deletes the seeded Terror template (a delete is a stored row set inactive), then migration 32
        // runs again: the spell must not point at a template that is out of play.
        await using (var connection = new SqliteConnection($"Data Source={DbPath}"))
        {
            await connection.OpenAsync();
            using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE EffectTemplates SET IsActive = 0 WHERE Name = 'Terror';
                DELETE FROM SchemaVersion WHERE Version >= 32;
                """;
            await command.ExecuteNonQueryAsync();
        }

        new SqliteDatabase(DbPath!).EnsureSchema();

        var terror = await Skills.GetSkillAsync("spell-terror");
        Assert.IsNotNull(terror?.Power?.Outcome.EffectTemplateId, "the seeded Terror spell resolves its template");
        var linkedId = terror.Power.Outcome.EffectTemplateId.Value;
        var linked = await Templates.GetTemplateAsync(linkedId);
        Assert.IsNotNull(linked);
        Assert.IsTrue(linked.IsActive, "the spell points at an active template, not the deleted one");
        Assert.AreEqual("Terror (starter)", linked.Name,
            "the seed's template lands under its own name with a starter suffix, beside the deleted one");
        Assert.AreEqual((int)EffectType.Condition, (int)linked.EffectType, "of the seed's own effect type");

        // The deleted one stands as the GM left it, and a re-run changes nothing: the spell still points at
        // the active template, and the starter one is not seeded twice
        int deletedActive;
        await using (var connection = new SqliteConnection($"Data Source={DbPath}"))
        {
            await connection.OpenAsync();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT IsActive FROM EffectTemplates WHERE Name = 'Terror'";
            deletedActive = Convert.ToInt32(await command.ExecuteScalarAsync());
        }
        Assert.AreEqual(0, deletedActive, "the GM's deleted Terror stands as they left it");

        await using (var connection = new SqliteConnection($"Data Source={DbPath}"))
        {
            await connection.OpenAsync();
            using var command = connection.CreateCommand();
            command.CommandText = "DELETE FROM SchemaVersion WHERE Version >= 32";
            await command.ExecuteNonQueryAsync();
        }
        new SqliteDatabase(DbPath!).EnsureSchema();

        var again = await Skills.GetSkillAsync("spell-terror");
        Assert.AreEqual(linkedId, again?.Power?.Outcome.EffectTemplateId,
            "the re-run keeps the spell on the active template");
        int starters;
        await using (var connection = new SqliteConnection($"Data Source={DbPath}"))
        {
            await connection.OpenAsync();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT COUNT(*) FROM EffectTemplates WHERE Name = 'Terror (starter)'";
            starters = Convert.ToInt32(await command.ExecuteScalarAsync());
        }
        Assert.AreEqual(1, starters, "the starter template is not seeded twice");
    }

    [TestMethod]
    public async Task Migration_TheSeedsTerrorSpell_PointsAtTheSeedsOwn_WhenAnUnrelatedTemplateHoldsTheName()
    {
        InitServices(seedData: false);
        Assert.IsTrue((await Skills.GetAllSkillsAsync()).Count > 0, "the schema is up (the first DAL call runs it)");
        // A stored template of the name but of another effect type is not the spell's: the GM's own "Terror"
        // (a wound template) stands in the seeded one's place, then migration 32 runs again.
        await using (var connection = new SqliteConnection($"Data Source={DbPath}"))
        {
            await connection.OpenAsync();
            using var command = connection.CreateCommand();
            command.CommandText = """
                DELETE FROM EffectTemplates WHERE Name = 'Terror';
                INSERT INTO EffectTemplates (Name, EffectType, CreatedAt) VALUES ('Terror', 0, '2026-12-01T00:00:00Z');
                DELETE FROM SchemaVersion WHERE Version >= 32;
                """;
            await command.ExecuteNonQueryAsync();
        }

        new SqliteDatabase(DbPath!).EnsureSchema();

        var terror = await Skills.GetSkillAsync("spell-terror");
        Assert.IsNotNull(terror?.Power?.Outcome.EffectTemplateId);
        var linked = await Templates.GetTemplateAsync(terror.Power.Outcome.EffectTemplateId.Value);
        Assert.IsNotNull(linked);
        Assert.IsTrue(linked.IsActive, "the spell points at an active template");
        Assert.AreEqual("Terror (starter)", linked.Name, "the seed's template is inserted beside the unrelated one");
        Assert.AreEqual((int)EffectType.Condition, (int)linked.EffectType, "of the seed's own effect type");
        var gms = (await Templates.GetAllTemplatesAsync()).Single(t => t.Name == "Terror");
        Assert.AreEqual((int)EffectType.Wound, (int)gms.EffectType, "the GM's own template stands as it is");
    }

    [TestMethod]
    public async Task Migration_SeesTheEffectTemplatesAsTheGmsOwn_NotSystem()
    {
        InitServices(seedData: false);
        var stored = (await Templates.GetAllTemplatesAsync()).ToDictionary(t => t.Name, StringComparer.OrdinalIgnoreCase);

        foreach (var template in TemplatesOf(LoadSeed()))
        {
            var name = template.GetProperty("Name").GetString()!;
            if (name == "Darkvision")
            {
                // The system's own Darkvision already exists: it is kept as it is, a system template (no deletion)
                Assert.IsTrue(stored[name].IsSystem, $"{name}: the system's own is kept as it is");
            }
            else
            {
                // The seed's own templates are the GM's to edit or delete (EffectTemplateDeleter keeps system ones)
                Assert.IsFalse(stored[name].IsSystem, $"{name}: the GM's to edit or delete");
            }
        }
    }

    [TestMethod]
    public async Task SeededSpells_PassThePowerSettingsRules()
    {
        InitServices(seedData: false);
        var seed = LoadSeed();
        foreach (var spell in SpellsOf(seed))
        {
            var id = spell.GetProperty("Id").GetString()!;
            var name = NameOf(spell);
            // The editor loads the seeded definition (a spell category keeps its power settings).
            var edit = await SkillDefinitions.FetchAsync(id);
            Assert.IsNotNull(edit.Power, $"{id}: a spell keeps its power settings");
            Assert.AreEqual(0, edit.BrokenRulesCollection.Count, $"{id}: no broken rules: {edit.BrokenRulesCollection}");

            var skill = await Skills.GetSkillAsync(id);
            Assert.IsNotNull(skill?.Power, $"{id}: the stored definition has its power settings");
            // The editor's rules (PowerSettingsEdit), read off the stored settings:
            var power = skill.Power;
            // CheckRule: a check's TV is 1 to 30; a resistance says what the target resists with.
            if (power.Check.Kind != PowerCheckKind.None)
            {
                Assert.IsTrue(power.Check.TV is >= 1 and <= GameRules.MaxPowerTV, $"{name}: a casting TV of 1 to {GameRules.MaxPowerTV}");
                if (power.Check.Kind == PowerCheckKind.TargetResistance)
                    Assert.IsFalse(string.IsNullOrWhiteSpace(power.Check.ResistWith), $"{name}: says what the target resists with");
            }
            // RangeRule: a range is 0 (touch) or more, within an ordinary activation's reach.
            if (power.Delivery.Kind != PowerDeliveryKind.Self)
                Assert.IsTrue(power.Delivery.Range is >= 0 and <= GameRules.MaxPowerRangeValue, $"{name}: a range within reach");
            // AreaRule: an area or a place has its size in meters.
            if (power.Delivery.Kind is PowerDeliveryKind.Area or PowerDeliveryKind.Place)
                Assert.IsTrue(power.Delivery.AreaMeters is > 0, $"{name}: an area or a place has its size");
            // PlaceRule: a place lasts a while — a duration gives it seconds, at least 1 and at most a year's.
            if (power.Delivery.Kind == PowerDeliveryKind.Place)
            {
                Assert.AreNotEqual(PowerLastingKind.Instant, power.Lasting.Kind, $"{name}: a place lasts a while");
                if (power.Lasting.Kind == PowerLastingKind.Duration)
                    Assert.IsTrue(power.Delivery.PlaceSeconds is >= 1 and <= GameRules.MaxPlaceSeconds,
                        $"{name}: a place lasts at least 1 second and at most a year");
            }
            // PumpRule: power (X or pumped FAT) says what a point of it buys.
            if (power.Pump.Fatigue || power.VariableCost)
                Assert.AreNotEqual(PowerPumpBuys.None, power.Pump.Buys, $"{name}: says what power buys");
            // An instant takes a phase: one action.
            if (power.Speed == PowerSpeed.Instant)
                Assert.AreEqual(ActionTakes.OneAction, skill.Takes, $"{name}: an instant takes a phase");
        }
    }

    // === A seeded {M} spell, cast end to end ===

    [TestMethod]
    public async Task SeededSpells_BasicDamage_CastEndToEndFromTheSeed()
    {
        InitServices(seedData: false);

        // The seed's entry for the spell: 2 mana of any one school ({M}), an attack at TV 7, Energy damage with base 3
        var seed = LoadSeed();
        var entry = SpellsOf(seed).Single(s => s.GetProperty("Id").GetString() == "spell-basic-damage");
        var file = JsonSerializer.Deserialize<Skill>(entry.GetProperty("Skill").GetRawText())!;
        Assert.AreEqual(2, file.Power!.PoolCosts.Single(c => PowerPools.IsAnyMana(c.Pool)).Amount, "the seed's {M}");
        Assert.AreEqual((int)PowerCheckKind.TargetDefense, (int)file.Power.Check.Kind);

        // The migration seeded it: the stored skill carries the seed's cost
        var stored = await Skills.GetSkillAsync("spell-basic-damage");
        Assert.IsNotNull(stored?.Power);
        Assert.AreEqual(2, stored.Power.PoolCosts.Single(c => PowerPools.IsAnyMana(c.Pool)).Amount);

        // A table, the caster with the seeded skill (by its id) at level 3, Fire Mana 5 and Water Mana 2, and Bo as target
        var table = Tables.GetBlank();
        table.Name = "Keep";
        table.GameMasterId = 42;
        table.Status = TableStatus.Active;
        table.StartTimeSeconds = 100_000;
        table = await Tables.SaveTableAsync(table);
        var alia = await CharacterAsync("Alia", 42, table.Id, ("spell-basic-damage", 3), ("Fire Mana", 5), ("Water Mana", 2));
        var bo = await CharacterAsync("Bo", 43, table.Id);

        // The seeded spell is the document's "Sorc, 1 rd": a full-round attack (Takes FullRound). Casting such an
        // attack works as every full-round cast does now (stage 10c) - no faster step needed: it starts paid, and its
        // exchange begins when the casting completes. (Casting one step faster stays an option, +1 TV a step.)
        var outcome = await Casting.CastAsync(alia.Id, new CastRequest
        {
            SkillId = "spell-basic-damage",
            TargetId = bo.Id,
            Cost = ActionCost.For(ActionCostType.TwoAP),
            AnySchool = "fire"
        });

        Assert.IsTrue(outcome.Started, outcome.Message);
        Assert.IsNull(outcome.InteractionId, "no exchange yet: the casting has not completed");
        StringAssert.Contains(outcome.Message, "Alia begins casting Basic damage on Bo (a full round)");

        // It completes into the exchange: the roll's total (the AV) beats the seed's TV 7
        alia = await Characters.FetchAsync(alia.Id);
        Assert.AreEqual(3, alia.Pool(PowerPools.Mana("fire"))!.Current, "the 2 any-one-school mana paid when it started");
        _dice.Queue4dFPlusResults(file.Power.Check.TV + 2 - PowerCasting.Find(alia, "spell-basic-damage")!.Skill.AbilityScore);
        var done = await Services!.GetRequiredService<FullRoundActionCompleter>()
            .CompleteAsync(alia, FullRoundActions.Current(alia)!.Payload,
                new Dictionary<int, CharacterEdit> { [bo.Id] = await Characters.FetchAsync(bo.Id) });

        // The post-commit work runs on its own task apart from the caller's flow (task D finding 5): wait for
        // the exchange it starts
        var targeting = Services!.GetRequiredService<ITargetingInteractionManager>();
        var interaction = targeting.GetActiveInteractionForDefender(bo.Id);
        for (var waited = 0; interaction == null && waited < 100; waited++)
        {
            await Task.Delay(20);
            interaction = targeting.GetActiveInteractionForDefender(bo.Id);
        }
        Assert.IsNotNull(interaction, "the completion started the exchange");
        StringAssert.Contains(done!.Line, "Bo defends against AV");
        StringAssert.Contains(outcome.Message + done.Line, "Basic damage");

        var after = await Characters.FetchAsync(alia.Id);
        Assert.AreEqual(3, after.Pool(PowerPools.Mana("fire"))!.Current, "the 2 any-one-school mana came from Fire Mana, as chosen");
        Assert.AreEqual(2, after.Pool(PowerPools.Mana("water"))!.Current, "Water Mana untouched");
    }

    private async Task<CharacterEdit> CharacterAsync(string name, int playerId, Guid tableId,
        params (string Skill, int Level)[] skills)
    {
        var character = Characters.Create(playerId);
        character.Name = name;
        foreach (var (skillIdentifier, level) in skills)
        {
            var skill = await character.Skills.AddSkillAsync(skillIdentifier,
                Services!.GetRequiredService<IDataPortal<Reference.SkillList>>(),
                Services!.GetRequiredService<IChildDataPortal<SkillEdit>>());
            skill.Level = level;
        }
        character = await character.SaveAsync();
        await Tables.AddCharacterToTableAsync(new TableCharacter
            { TableId = tableId, CharacterId = character.Id, PlayerId = playerId, CharacterName = name });
        character = await Characters.FetchAsync(character.Id);
        character.ActionPoints.Available = 6;
        return await character.SaveAsync();
    }
}
