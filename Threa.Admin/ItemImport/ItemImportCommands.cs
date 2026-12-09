using System.Text.Json;
using GameMechanics.Combat;
using Spectre.Console;
using Spectre.Console.Cli;
using System.ComponentModel;
using Threa.Dal;
using Threa.Dal.Dto;

namespace Threa.Admin.ItemImport;

public class ImportItemSettings : CommandSettings
{
    [CommandArgument(0, "<FILE>")]
    [Description("Path to the CSV or TSV file")]
    public string FilePath { get; set; } = string.Empty;

    [CommandOption("--dry-run")]
    [Description("Validate the file without saving to database")]
    public bool DryRun { get; set; }
}

/// <summary>
/// Import basic/miscellaneous items.
/// </summary>
public class ImportItemsCommand : AsyncCommand<ImportItemSettings>
{
    private readonly IItemTemplateDal _dal;

    public ImportItemsCommand(IItemTemplateDal dal) => _dal = dal;

    public override ValidationResult Validate(CommandContext context, ImportItemSettings settings)
        => ImportValidation.ValidateFilePath(settings.FilePath);

    public override async Task<int> ExecuteAsync(CommandContext context, ImportItemSettings settings, CancellationToken cancellationToken)
    {
        var rows = CsvImportHelper.ReadCsv<BaseItemImportRow>(settings.FilePath);
        if (rows == null) return 1;

        var items = rows.Select(r => r.ToItemTemplate()).ToList();

        var errors = ItemValidator.ValidateBaseItems(items);
        if (errors.Count > 0)
        {
            ImportValidation.PrintErrors(errors);
            return 1;
        }

        AnsiConsole.MarkupLine($"[green]Validated {items.Count} item(s)[/]");

        if (settings.DryRun)
        {
            AnsiConsole.MarkupLine("[yellow]Dry run - no changes made[/]");
            return 0;
        }

        return await ImportValidation.SaveItems(_dal, rows, r => r.Name, (r, t) => r.ApplyTo(t));
    }
}

/// <summary>
/// Import melee weapons.
/// </summary>
public class ImportWeaponsCommand : AsyncCommand<ImportItemSettings>
{
    private readonly IItemTemplateDal _dal;

    public ImportWeaponsCommand(IItemTemplateDal dal) => _dal = dal;

    public override ValidationResult Validate(CommandContext context, ImportItemSettings settings)
        => ImportValidation.ValidateFilePath(settings.FilePath);

    public override async Task<int> ExecuteAsync(CommandContext context, ImportItemSettings settings, CancellationToken cancellationToken)
    {
        var rows = CsvImportHelper.ReadCsv<WeaponImportRow>(settings.FilePath);
        if (rows == null) return 1;

        // ToItemTemplate sets ItemType = Weapon and defaults the slot to MainHand
        var items = rows.Select(r => r.ToItemTemplate()).ToList();

        var errors = ItemValidator.ValidateWeapons(items);
        if (errors.Count > 0)
        {
            ImportValidation.PrintErrors(errors);
            return 1;
        }

        AnsiConsole.MarkupLine($"[green]Validated {items.Count} weapon(s)[/]");

        if (settings.DryRun)
        {
            AnsiConsole.MarkupLine("[yellow]Dry run - no changes made[/]");
            return 0;
        }

        return await ImportValidation.SaveItems(_dal, rows, r => r.Name, (r, t) => r.ApplyTo(t));
    }
}

/// <summary>
/// Import armor items (armor and shields).
/// </summary>
public class ImportArmorCommand : AsyncCommand<ImportItemSettings>
{
    private readonly IItemTemplateDal _dal;

    public ImportArmorCommand(IItemTemplateDal dal) => _dal = dal;

    public override ValidationResult Validate(CommandContext context, ImportItemSettings settings)
        => ImportValidation.ValidateFilePath(settings.FilePath);

    public override async Task<int> ExecuteAsync(CommandContext context, ImportItemSettings settings, CancellationToken cancellationToken)
    {
        var rows = CsvImportHelper.ReadCsv<ArmorImportRow>(settings.FilePath);
        if (rows == null) return 1;

        var errors = ItemValidator.ValidateArmor(rows);
        if (errors.Count > 0)
        {
            ImportValidation.PrintErrors(errors);
            return 1;
        }

        AnsiConsole.MarkupLine($"[green]Validated {rows.Count} armor item(s)[/]");

        if (settings.DryRun)
        {
            AnsiConsole.MarkupLine("[yellow]Dry run - no changes made[/]");
            return 0;
        }

        return await ImportValidation.SaveItems(_dal, rows, r => r.Name, ApplyTo);
    }

    private static void ApplyTo(ArmorImportRow row, ItemTemplate template)
    {
        // OffHand makes a shield. A two-handed shield exports its first slot (MainHand),
        // so keep an existing shield a shield while its slots still include OffHand.
        var isShield = row.EquipmentSlot == EquipmentSlot.OffHand
            || (template.ItemType == ItemType.Shield
                && row.EquipmentSlot == template.EquipmentSlot
                && template.EquipmentSlots.Contains(EquipmentSlot.OffHand));

        // Keep absorption for damage types that have no CSV column
        var absorption = ParseAbsorption(template.ArmorAbsorption);
        absorption["Bashing"] = row.AbsorbBashing;
        absorption["Cutting"] = row.AbsorbCutting;
        absorption["Piercing"] = row.AbsorbPiercing;
        absorption["Projectile"] = row.AbsorbProjectile;
        absorption["Energy"] = row.AbsorbEnergy;

        template.Name = row.Name;
        template.Description = row.Description;
        template.ShortDescription = row.ShortDescription;
        template.ItemType = isShield ? ItemType.Shield : ItemType.Armor;
        template.Weight = row.Weight;
        template.Volume = row.Volume;
        template.Value = row.Value;
        template.Rarity = row.Rarity;
        ImportValidation.SetEquipmentSlot(template, row.EquipmentSlot);
        template.RelatedSkill = row.Skill;
        template.DodgeModifier = row.DodgeModifier;
        template.ArmorAbsorption = JsonSerializer.Serialize(absorption);
    }

    private static Dictionary<string, int> ParseAbsorption(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return new Dictionary<string, int>();
        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, int>>(json) ?? new Dictionary<string, int>();
        }
        catch (JsonException)
        {
            return new Dictionary<string, int>();
        }
    }
}

/// <summary>
/// Import ranged weapons (guns, bows, etc.).
/// </summary>
public class ImportRangedWeaponsCommand : AsyncCommand<ImportItemSettings>
{
    private readonly IItemTemplateDal _dal;

    public ImportRangedWeaponsCommand(IItemTemplateDal dal) => _dal = dal;

    public override ValidationResult Validate(CommandContext context, ImportItemSettings settings)
        => ImportValidation.ValidateFilePath(settings.FilePath);

    public override async Task<int> ExecuteAsync(CommandContext context, ImportItemSettings settings, CancellationToken cancellationToken)
    {
        var rows = CsvImportHelper.ReadCsv<RangedWeaponImportRow>(settings.FilePath);
        if (rows == null) return 1;

        var errors = ItemValidator.ValidateRangedWeapons(rows);
        if (errors.Count > 0)
        {
            ImportValidation.PrintErrors(errors);
            return 1;
        }

        AnsiConsole.MarkupLine($"[green]Validated {rows.Count} ranged weapon(s)[/]");

        // Debug output: show skill values read from CSV
        AnsiConsole.WriteLine();
        AnsiConsole.MarkupLine("[grey]Debug: Skill values read from CSV:[/]");
        var table = new Table();
        table.AddColumn("Name");
        table.AddColumn("Skill (Ranged)");
        table.AddColumn("MeleeSkill");
        table.AddColumn("WeaponType");
        table.AddColumn("IsThrown");
        foreach (var row in rows)
        {
            table.AddRow(
                row.Name,
                string.IsNullOrWhiteSpace(row.Skill) ? "[red](empty)[/]" : Markup.Escape(row.Skill),
                string.IsNullOrWhiteSpace(row.MeleeSkill) ? "[grey](empty)[/]" : Markup.Escape(row.MeleeSkill),
                row.WeaponType.ToString(),
                row.IsThrown ? "Yes" : "No"
            );
        }
        AnsiConsole.Write(table);
        AnsiConsole.WriteLine();

        if (settings.DryRun)
        {
            AnsiConsole.MarkupLine("[yellow]Dry run - no changes made[/]");
            return 0;
        }

        return await ImportValidation.SaveItems(_dal, rows, r => r.Name, ApplyTo);
    }

    private static void ApplyTo(RangedWeaponImportRow row, ItemTemplate template)
    {
        // Start from the stored ranged properties so fields with no CSV column
        // (e.g. per-damage-type DamageModifiers) survive a re-import
        var rangedProps = RangedWeaponProperties.FromJson(template.CustomProperties) ?? new RangedWeaponProperties();
        rangedProps.IsRangedWeapon = true;
        rangedProps.IsThrown = row.IsThrown;
        // The primary skill for ranged use (shooting/throwing)
        rangedProps.RangedSkill = row.Skill;
        rangedProps.ShortRange = row.ShortRange;
        rangedProps.MediumRange = row.MediumRange;
        rangedProps.LongRange = row.LongRange;
        rangedProps.ExtremeRange = row.ExtremeRange;
        // For thrown weapons, capacity/ammo don't apply
        rangedProps.Capacity = row.IsThrown ? 0 : row.Capacity;
        rangedProps.ChamberCapacity = row.IsThrown ? 0 : row.ChamberCapacity;
        rangedProps.ReloadType = row.IsThrown ? "None" : row.ReloadType;
        rangedProps.AcceptsLooseAmmo = row.AcceptsLooseAmmo;
        rangedProps.AmmoType = row.IsThrown ? null : row.AmmoType;
        rangedProps.FireModes = string.IsNullOrWhiteSpace(row.FireModes)
            ? new List<string> { "Single" }
            : row.FireModes.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToList();
        rangedProps.BurstSize = row.BurstSize;
        rangedProps.SuppressiveRounds = row.SuppressiveRounds;
        rangedProps.IsDodgeable = row.IsThrown ? true : row.IsDodgeable; // Thrown weapons are typically dodgeable
        rangedProps.BaseSVModifier = row.SVModifier;
        rangedProps.AccuracyModifier = row.AVModifier;
        // Inherent AOE (for grenades, rockets, etc.)
        rangedProps.IsInherentAOE = row.IsInherentAOE;
        rangedProps.DefaultBlastRadius = row.DefaultBlastRadius;
        rangedProps.DefaultBlastFalloff = row.DefaultBlastFalloff;

        template.Name = row.Name;
        template.Description = row.Description;
        template.ShortDescription = row.ShortDescription;
        template.ItemType = ItemType.Weapon;
        template.WeaponType = row.WeaponType;
        template.Weight = row.Weight;
        template.Volume = row.Volume;
        template.Value = row.Value;
        template.Rarity = row.Rarity;
        ImportValidation.SetEquipmentSlot(template, EquipmentSlot.MainHand);
        // Optional melee skill for close combat use
        template.RelatedSkill = row.MeleeSkill;
        if (row.Reach is { } reach)
            template.Reach = reach;
        template.DamageClass = row.DamageClass;
        template.DamageType = row.DamageType;
        // SVModifier/AVModifier columns are the ranged-property modifiers (set above).
        // The template has its own pair, edited separately in the item editor; only a
        // new template takes its starting values from the CSV.
        if (template.Id <= 0)
        {
            template.SVModifier = row.SVModifier;
            template.AVModifier = row.AVModifier;
        }
        // Thrown weapons should be stackable
        template.IsStackable = row.IsThrown;
        template.MaxStackSize = row.IsThrown ? 20 : 1;
        template.CustomProperties = rangedProps.ToJson();
    }
}

/// <summary>
/// Import ammunition.
/// </summary>
public class ImportAmmoCommand : AsyncCommand<ImportItemSettings>
{
    private readonly IItemTemplateDal _dal;

    public ImportAmmoCommand(IItemTemplateDal dal) => _dal = dal;

    public override ValidationResult Validate(CommandContext context, ImportItemSettings settings)
        => ImportValidation.ValidateFilePath(settings.FilePath);

    public override async Task<int> ExecuteAsync(CommandContext context, ImportItemSettings settings, CancellationToken cancellationToken)
    {
        var rows = CsvImportHelper.ReadCsv<AmmoImportRow>(settings.FilePath);
        if (rows == null) return 1;

        var errors = ItemValidator.ValidateAmmo(rows);
        if (errors.Count > 0)
        {
            ImportValidation.PrintErrors(errors);
            return 1;
        }

        AnsiConsole.MarkupLine($"[green]Validated {rows.Count} ammo item(s)[/]");

        if (settings.DryRun)
        {
            AnsiConsole.MarkupLine("[yellow]Dry run - no changes made[/]");
            return 0;
        }

        return await ImportValidation.SaveItems(_dal, rows, r => r.Name, ApplyTo);
    }

    private static void ApplyTo(AmmoImportRow row, ItemTemplate template)
    {
        // Start from the stored ammo properties so fields with no CSV column
        // (DamageModifiers, PenetrationModifier, IsEnergyAmmo, OnHitEffect) survive a re-import
        var ammoProps = AmmunitionProperties.FromJson(template.CustomProperties) ?? new AmmunitionProperties();
        ammoProps.IsAmmunition = true;
        ammoProps.AmmoType = row.AmmoType;
        ammoProps.DamageModifier = row.DamageModifier;
        ammoProps.AccuracyModifier = row.AVModifier;
        ammoProps.SpecialEffect = row.SpecialEffect;
        ammoProps.IsContainer = row.IsContainer;
        ammoProps.ContainerCapacity = row.ContainerCapacity;
        // AOE properties
        ammoProps.IsAOE = row.IsAOE;
        ammoProps.BlastRadius = row.BlastRadius;
        ammoProps.BlastFalloff = row.BlastFalloff;
        ammoProps.DirectHitBonus = row.DirectHitBonus;

        template.Name = row.Name;
        template.Description = row.Description;
        template.ShortDescription = row.ShortDescription;
        template.ItemType = ItemType.Ammunition;
        template.Weight = row.Weight;
        template.Volume = row.Volume;
        template.Value = row.Value;
        template.Rarity = row.Rarity;
        template.IsStackable = !row.IsContainer;
        template.MaxStackSize = row.MaxStackSize;
        template.DamageType = row.DamageType;
        template.CustomProperties = ammoProps.ToJson();
    }
}

/// <summary>
/// Import ammo containers (magazines, quivers, speedloaders).
/// </summary>
public class ImportAmmoContainersCommand : AsyncCommand<ImportItemSettings>
{
    private readonly IItemTemplateDal _dal;

    public ImportAmmoContainersCommand(IItemTemplateDal dal) => _dal = dal;

    public override ValidationResult Validate(CommandContext context, ImportItemSettings settings)
        => ImportValidation.ValidateFilePath(settings.FilePath);

    public override async Task<int> ExecuteAsync(CommandContext context, ImportItemSettings settings, CancellationToken cancellationToken)
    {
        var rows = CsvImportHelper.ReadCsv<AmmoContainerImportRow>(settings.FilePath);
        if (rows == null) return 1;

        var errors = ItemValidator.ValidateAmmoContainers(rows);
        if (errors.Count > 0)
        {
            ImportValidation.PrintErrors(errors);
            return 1;
        }

        AnsiConsole.MarkupLine($"[green]Validated {rows.Count} ammo container(s)[/]");

        if (settings.DryRun)
        {
            AnsiConsole.MarkupLine("[yellow]Dry run - no changes made[/]");
            return 0;
        }

        return await ImportValidation.SaveItems(_dal, rows, r => r.Name, ApplyTo);
    }

    private static void ApplyTo(AmmoContainerImportRow row, ItemTemplate template)
    {
        // Every AmmoContainerProperties field has a CSV column, so build it fresh
        var containerProps = new AmmoContainerProperties
        {
            IsAmmoContainer = true,
            AmmoType = row.AmmoType,
            Capacity = row.Capacity,
            ContainerType = string.IsNullOrWhiteSpace(row.ContainerType) ? "Magazine" : row.ContainerType,
            AllowedAmmoTypes = row.AllowedAmmoTypes
        };

        template.Name = row.Name;
        template.Description = row.Description;
        template.ShortDescription = row.ShortDescription;
        template.ItemType = ItemType.AmmoContainer;
        template.Weight = row.Weight;
        template.Volume = row.Volume;
        template.Value = row.Value;
        template.Rarity = row.Rarity;
        template.IsStackable = false;
        template.MaxStackSize = 1;
        template.CustomProperties = containerProps.ToJson();
    }
}

/// <summary>
/// Shared validation and save logic for import commands.
/// </summary>
internal static class ImportValidation
{
    public static ValidationResult ValidateFilePath(string filePath)
    {
        if (!File.Exists(filePath))
            return ValidationResult.Error($"File not found: {filePath}");

        var ext = Path.GetExtension(filePath).ToLowerInvariant();
        if (ext != ".csv" && ext != ".tsv")
            return ValidationResult.Error("File must have .csv or .tsv extension");

        return ValidationResult.Success();
    }

    /// <summary>
    /// Sets the legacy single slot and keeps <see cref="ItemTemplate.EquipmentSlots"/> in step.
    /// SaveTemplateAsync copies EquipmentSlots[0] over EquipmentSlot, so changing only
    /// EquipmentSlot on an existing template would be undone on save. A slot list that
    /// already starts with <paramref name="slot"/> (e.g. a two-handed MainHand+OffHand) is kept.
    /// </summary>
    public static void SetEquipmentSlot(ItemTemplate template, EquipmentSlot slot)
    {
        template.EquipmentSlot = slot;
        if (slot == EquipmentSlot.None)
            template.EquipmentSlots = [];
        else if (template.EquipmentSlots.Count == 0 || template.EquipmentSlots[0] != slot)
            template.EquipmentSlots = [slot];
    }

    public static void PrintErrors(List<ItemValidationError> errors)
    {
        AnsiConsole.MarkupLine($"[red]Validation failed with {errors.Count} error(s):[/]");
        AnsiConsole.WriteLine();
        foreach (var error in errors)
        {
            AnsiConsole.MarkupLine($"  Row {error.RowNumber}, [yellow]{error.ColumnName}[/]: {Markup.Escape(error.Message)}");
        }
        AnsiConsole.WriteLine();
        AnsiConsole.MarkupLine("[red]No items were imported.[/]");
    }

    /// <summary>
    /// Saves imported rows, matching existing templates by name (case-insensitive).
    /// <paramref name="apply"/> copies a row's CSV columns onto the template: an existing
    /// template is updated in place, so fields with no CSV column (Effects, SkillBonuses,
    /// AttributeModifiers, Tags, IsActive, container and durability settings...) are kept.
    /// </summary>
    public static async Task<int> SaveItems<TRow>(
        IItemTemplateDal dal,
        IEnumerable<TRow> rows,
        Func<TRow, string> getName,
        Action<TRow, ItemTemplate> apply)
    {
        var existing = await dal.GetAllTemplatesAsync();
        // Nothing outside this import keeps template names unique; if the database
        // already holds duplicates, update the first (lowest Id) instead of throwing.
        var existingByName = new Dictionary<string, ItemTemplate>(StringComparer.OrdinalIgnoreCase);
        foreach (var template in existing.OrderBy(e => e.Id))
            existingByName.TryAdd(template.Name, template);

        int inserted = 0, updated = 0;
        foreach (var row in rows)
        {
            if (existingByName.TryGetValue(getName(row), out var template))
            {
                updated++;
            }
            else
            {
                template = new ItemTemplate();
                inserted++;
            }
            apply(row, template);
            await dal.SaveTemplateAsync(template);
        }

        AnsiConsole.MarkupLine($"  [grey]Inserted:[/] {inserted}");
        AnsiConsole.MarkupLine($"  [grey]Updated:[/] {updated}");
        AnsiConsole.MarkupLine("[green]Import complete![/]");
        return 0;
    }
}
