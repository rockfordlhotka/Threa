# SQLite Database Migrations

## Overview

The SQLite DAL implementations now include a migration system to handle schema changes without losing existing data.

## How It Works

### Schema Versioning

A `SchemaVersion` table tracks which migrations have been applied:

```sql
CREATE TABLE IF NOT EXISTS SchemaVersion (
    Version INTEGER NOT NULL PRIMARY KEY,
    AppliedAt TEXT NOT NULL
);
```

### Migration Execution

When a DAL class initializes:

1. Creates the `SchemaVersion` table if it doesn't exist
2. Creates base tables using `CREATE TABLE IF NOT EXISTS`
3. Runs `RunMigrations()` which checks the current version and applies any pending migrations
4. Each migration is idempotent (safe to run multiple times)

### Current Migrations

#### Migration 1: Add PlayerId to TableCharacters

**Applied to:** `TableDal`

**Purpose:** Adds the `PlayerId` column to the `TableCharacters` table to support player associations.

**Changes:**
```sql
ALTER TABLE TableCharacters ADD COLUMN PlayerId INTEGER NOT NULL DEFAULT 0
```

**Note:** Uses a default value of 0 to handle existing rows. Application code should update these values as needed.

The full, ordered list is `SchemaInitializer.Migrations` (each with its description); the latest:

#### Migration 19: Each skill's sight setting

**Applied to:** the `Skills` table (battle map stage 16, design/BATTLE_MAP.md "Built (stage 16)")

**Purpose:** Light in the rules: every skill definition without a `$.Sight` gets one (`SkillSightDefaults`: by id,
else by category: Combat uses sight, Crafting and Medical fine visual work, the rest not affected). A setting
already there (the GM's) is kept. Characters' copies of their skills aren't changed: checks read the definition.

#### Migration 32: Starter spells

**Applied to:** the `Skills` and `EffectTemplates` tables (powers stage 10, design/POWERS.md "Built (stage 10)",
design/STARTER_SPELLS.md)

**Purpose:** The reviewed starter set, seeded per school: every spell of design/STARTER_SPELLS.md (all 117, in its
order) as a spell skill (`SkillCategory.Spell`, magic, tagged magical) with its `Power` settings — its cost (colored
mana as named pools, `{M}` the any-one-school pool, `{n}` generic, `{X}` the power), its casting TV and speed, its
delivery and range, its effect (damage, healing, an effect template, or a reading reported for the GM), what a point
of power buys and how long it lasts — plus the effect templates the spells need. The data is
`Seed/StarterSpells.json`, an embedded resource this migration reads (data, not code).

**Changes:**
- Each effect template is reused from a stored one only while it is active and of the seed's effect type (the GM's
  own is kept, and so is the system's own Darkvision); a template a GM deleted (a stored row set inactive) or that
  is of another effect type is not reused, so the seed's template is inserted instead — under the seed's name when
  no stored template has it, else under "<name> (starter)" beside the one holding it. Each spell's outcome resolves
  its template by name to the stored id it points at.
- Each spell skill is inserted only if its id is missing (`INSERT OR IGNORE` by id) and no skill of its name is
  stored, case-insensitive (the GM's own skill of that name wins, whether or not its id is one of the seed's).
  Re-running changes nothing.

#### Migration 33: Retire the old magic tables

**Applied to:** the `SpellDefinitions`, `CharacterMana`, `SpellLocations`, `LocationEffects`, `EffectDefinitions`,
`CharacterEffects` and `ItemEffects` tables (powers stage 13, design/POWERS.md "Built (stage 13)", decision 20)

**Purpose:** The old, unwired magic pipeline the powers stages replaced (its `SpellCastingService`, `ManaManager`,
spell effects and resolvers and `EffectManager`, and the DALs that read and wrote these tables) is retired. The live
database has **0 rows** in every one of these tables (checked on the 2026-12-17 deploy backup), so no data is lost.

**Changes:**
```sql
DROP TABLE IF EXISTS LocationEffects;
DROP TABLE IF EXISTS SpellLocations;
DROP TABLE IF EXISTS SpellDefinitions;
DROP TABLE IF EXISTS CharacterMana;
DROP TABLE IF EXISTS EffectDefinitions;
DROP TABLE IF EXISTS CharacterEffects;
DROP TABLE IF EXISTS ItemEffects;
```

**Note:** This is the first migration that drops tables. The base schema (migration 2) still creates these tables and
is left as it was - a released migration is never changed - so a fresh database gets them created there and dropped
here. **(default)** They are dropped even if a row exists; before each drop the table's rows are counted (if
the table exists), and a table that still holds rows is logged as a warning naming the table and its count (through
the database's logger). Not reversible: rolling back to an earlier image after 33 has run needs the pre-deploy
database backup restored too (the old image deletes from the dropped tables).

#### Migration 34: The color's damage type

**Applied to:** the `MagicSchools` table's stored JSON (powers stage 10c, design/POWERS.md decision 51)

**Purpose:** A school's color can set the damage type of a power paid with its mana (`mana:any`, decision 51): the
school's `DamageType` when it sets one, the power's own otherwise. The five core schools' defaults (Rocky: each the
majority damage type of that school's seeded starter spells) are **(default)** fire Energy, water Energy, light
Energy, dark Energy, life Piercing. `MagicSchoolDefinition.DamageType` is a nullable string; schools are stored as JSON, so no
column. Migration 2's seed (`MagicSchoolDal.GetHardcodedSchools`) stays as it was - a released migration is never
changed - and sets no `DamageType`; this migration runs after it on every database, new ones included, so a fresh
database gets the defaults here. `DamageType` is not stored (the key absent) when null, so this migration's "only
where absent" check reads a school the seed or the editor left without one as unset.

**Changes:**
```sql
UPDATE MagicSchools SET Json = json_set(Json, '$.DamageType', @DamageType)
 WHERE Id = @Id AND json_type(Json, '$.DamageType') IS NULL;  -- per core school id
```

**Note:** Only where the property is absent - `json_type` is SQL NULL only when the key is missing, where
`json_extract` would also match an explicit null: the GM's own value wins. The editor stores "the spell's own"
(null) as the absent key, never an explicit null (`DamageType` is omitted when null), so a school the editor left
without one gets the default again on a re-run - migration 34 runs once per database, so this does not happen in
practice. A school the GM added has no default here and is untouched.

#### Migration 35: Loose ammunition for bows, crossbows and slings

**Applied to:** the `ItemTemplates` and `Skills` tables' stored JSON

**Purpose:** The bows, crossbows, slingshot and shotgun were imported as weapons loaded a round at a time that take no
loose rounds, and there was no ammunition for the bows, crossbows and slingshot, so none of them could be loaded.

**Changes:**
- A ranged weapon with reload type `SingleRound` gets `acceptsLooseAmmo` true, unless a magazine of its ammo type is
  stored (the 9mm pistol is loaded from its magazine; a quiver, clip or speedloader doesn't count).
- Arrow, Light crossbow bolt, Heavy crossbow bolt and Sling stone are added, each only if a stored weapon takes that
  ammo type and no loose ammunition of it is stored. They add no damage: a bow's damage is its own SV modifier.
- A weapon whose melee skill is `staff` (the spear and javelin; there is no such skill) gets `polearms`.
- If a stored weapon is shot with the skill `shotgun` and there is no such skill, a Shotgun skill is added as a copy of
  the stored Rifle's definition (Rocky 2026-12-21).

**Note:** Deleted (inactive) templates are ignored. A new database has no item templates, so nothing is added to it. Re-running changes nothing.

#### Migration 36: The garbled reading skill's name; the duplicate general-comp skill

**Applied to:** the `Skills` table's stored JSON and name, and every table's JSON that can reference a skill id
(`Characters`, `ItemTemplates`, `CharacterItems`, `Skills`, `ExtendedActions`)

**Purpose:** Two catalog problems found on a copy of the live database (finding 7): the `reading-don-t-speak` skill's
name holds a cp1252 apostrophe stored as U+FFFD ("Reading (don\uFFFDt speak)" instead of "Reading (don't speak)"),
and a second "General comp" skill (id `general-comp`, Category Other, from `data/skills.csv`'s row) sits beside the
one characters use (id `General comp`, Category Knowledge, ActionType Knowledge, DefaultTV 8). A 2026-11-30 cleanup
deleted `general-comp` once and an import brought it back; `data/skills.csv` is fixed so an import no longer does.

**Changes:**
- The `reading-don-t-speak` skill's `Name` and `$.Name` are set to "Reading (don't speak)" (an ASCII apostrophe).
- `general-comp` is removed, after every stored reference to it (any casing: skill ids match case-insensitively) is
  repointed to `General comp`: character skills, item templates' related skill and skill bonuses, items'
  enchantments, skill definitions' opposed skills and the tables' extended actions. A row whose JSON doesn't parse
  is left alone; the duplicate's own Skills row is rewritten too - harmless, it is deleted right after.
- Only the duplicate stored (the kept one removed at some point)? It becomes the kept skill: its id (and `$.Id`)
  are set to `General comp`, and nothing is deleted.

**Note:** Idempotent, and a no-op on a new database where neither skill exists. Re-running changes nothing.

## Adding New Migrations

To add a new migration to a DAL class:

1. **Add the migration logic in `RunMigrations()`:**

```csharp
// Migration 2: Your migration description
if (currentVersion < 2)
{
    try
    {
        // Check if change already exists (idempotent)
        // Apply the migration
        var migrationSql = "ALTER TABLE ...";
        using var migrationCommand = Connection.CreateCommand();
        migrationCommand.CommandText = migrationSql;
        migrationCommand.ExecuteNonQuery();

        SetSchemaVersion(2);
    }
    catch (Exception ex)
    {
        throw new OperationFailedException("Error running migration 2", ex);
    }
}
```

2. **Make migrations idempotent** by checking if the change already exists before applying
3. **Increment the version number** sequentially
4. **Document the migration** in this file

## Best Practices

- **Always preserve existing data** - use `ALTER TABLE ADD COLUMN` rather than `DROP`/`CREATE`
- **Use default values** for new NOT NULL columns to handle existing rows
- **Check before modifying** - verify a column/table doesn't exist before adding it
- **Wrap in try-catch** - provide clear error messages
- **Test with existing data** - verify migrations work on databases with actual data
- **Sequential versioning** - use consecutive integers (1, 2, 3, ...)
- **One-way migrations** - we don't support rollback, only forward migration

## SQLite Limitations

SQLite has limited `ALTER TABLE` support:
- ✅ Can add columns
- ❌ Cannot drop columns (requires table recreation)
- ❌ Cannot modify column types (requires table recreation)
- ❌ Cannot rename columns in older SQLite versions

For unsupported operations, you must:
1. Create a new table with the desired schema
2. Copy data from the old table
3. Drop the old table
4. Rename the new table

## Testing Migrations

To test a migration:

1. Create a database with the old schema
2. Add some test data
3. Run the application (which will trigger migrations)
4. Verify the data is preserved and the new schema is correct

## Future Improvements

Consider implementing:
- Migration rollback support
- SQL script-based migrations (separate .sql files)
- Migration testing utilities
- Automatic backup before migration
- Schema validation after migration
