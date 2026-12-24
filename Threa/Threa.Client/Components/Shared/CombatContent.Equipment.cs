using GameMechanics;
using GameMechanics.Combat;
using GameMechanics.Items;
using Threa.Client.Components.Shared.Combat;
using Threa.Dal.Dto;

namespace Threa.Client.Components.Shared;

/// <summary>
/// The combat content's view of the character's equipment: the items as stored now, the attack
/// options built from them (<see cref="AttackOptions"/>), how the character can defend
/// (<see cref="DefenseOptions"/>), the skill AS the screens need, and the ammo counts.
/// </summary>
public partial class CombatContent
{
    // The character and equipment the tiles were last loaded for (EquipmentKey); null until a load
    // succeeds
    private string? loadedEquipmentKey;
    // The character instance whose load failed: not retried until the owner passes another one
    private CharacterEdit? failedLoadFor;
    // Why the last load failed (UserErrors), shown above the tiles
    private string? equipmentError;
    // Each load (and attack options refresh) takes the next number; one that finishes after a
    // newer one started is dropped, so an older snapshot can't overwrite a newer one
    private int loadGeneration;
    // The EquipmentKey a load is reading now: renders while it runs don't start another for it
    private string? loadingEquipmentKey;

    /// <summary>
    /// What the tiles' equipment depends on: the character and its equipped items as it was loaded
    /// with them (which, where, durability, loaded ammo). The owner passes a new instance after every
    /// save, reload and round; only one whose equipment differs (an equip by the player or the GM)
    /// needs the inventory read again.
    /// </summary>
    private static string EquipmentKey(CharacterEdit character)
    {
        var items = character.GetEquippedItems();
        if (items == null) return $"{character.Id}:unknown";
        return $"{character.Id}:" + string.Join("|", items
            .OrderBy(e => e.Item.Id)
            .Select(e => $"{e.Item.Id},{e.Item.EquippedSlot},{e.Item.CurrentDurability},{e.Item.CustomProperties}"));
    }

    /// <summary>
    /// Loads the equipment when the character's equipment changed and the tiles are showing (an open
    /// screen keeps what it opened with; the tiles catch up when it closes).
    /// </summary>
    private async Task EnsureEquipmentCurrentAsync()
    {
        if (Character == null || combatMode != CombatMode.Default || ReferenceEquals(Character, failedLoadFor))
            return;
        var key = EquipmentKey(Character);
        if (key == loadedEquipmentKey || key == loadingEquipmentKey)
            return;
        await LoadEquipmentAndSkills();
    }

    /// <summary>
    /// Reads the equipment as stored now and works out what the tiles and screens need from it.
    /// False when it failed (the error is shown and the previous equipment kept) or a newer load
    /// replaced it.
    /// </summary>
    private async Task<bool> LoadEquipmentAndSkills()
    {
        if (Character == null) return false;
        var character = Character;
        var key = EquipmentKey(character);
        var generation = ++loadGeneration;
        loadingEquipmentKey = key;

        (AttackOptions Options, List<CharacterItem> Equipped) loaded;
        try
        {
            loaded = await FetchAttackOptionsAsync(character);
        }
        catch (Exception ex)
        {
            if (generation != loadGeneration) return false;
            loadingEquipmentKey = null;
            failedLoadFor = character;
            equipmentError = $"Couldn't load the equipment: {Threa.Services.UserErrors.Describe(ex)}";
            await InvokeAsync(StateHasChanged);
            return false;
        }
        if (generation != loadGeneration) return false;
        loadingEquipmentKey = null;

        // Weapons the character can attack with (shared with NPC agents); the melee weapon chosen
        // stays chosen
        var chosenMelee = selectedMeleeWeapon;
        attackOptions = loaded.Options;
        equippedItems = loaded.Equipped;

        meleeWeaponOptions = attackOptions.MeleeWeapons.ToList();
        selectedMeleeWeapon = SameMelee(chosenMelee) ?? attackOptions.DefaultMeleeWeapon;
        rangedWeapons = attackOptions.RangedWeapons.ToList();
        hasRangedWeaponEquipped = rangedWeapons.Any();

        // Detect shields
        var offHand = equippedItems.FirstOrDefault(i => i.EquippedSlot == EquipmentSlot.OffHand);
        hasShieldEquipped = offHand?.Template?.ItemType == ItemType.Shield;

        // Equipped items (implants, rings, visors...) with effects that can be turned on and off
        hasToggleableImplantsEquipped = equippedItems.Any(i =>
            i.Template != null && ItemActivationService.ToggleableEffects(i.Template).Count > 0);

        // Get equipped weapon skill names (exclude shields from weapons, include implant weapons)
        var weaponItems = equippedItems
            .Where(i => i.EquippedSlot == EquipmentSlot.MainHand ||
                       i.EquippedSlot == EquipmentSlot.TwoHand ||
                       (i.EquippedSlot == EquipmentSlot.OffHand && i.Template?.ItemType != ItemType.Shield) ||
                       (i.EquippedSlot.IsImplant() && i.Template?.ItemType == ItemType.Implant && i.Template?.WeaponType != WeaponType.None))
            .ToList();

        // Collect skill names from melee weapons (RelatedSkill), ranged weapons (RangedSkill),
        // and virtual weapons (RelatedSkill) for attack skill filtering
        var equippedWeaponSkillNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var item in weaponItems)
        {
            // Check melee weapon skill (RelatedSkill)
            var meleeSkill = item.Template?.RelatedSkill;

            // Check ranged weapon skill (in RangedWeaponProperties JSON)
            var rangedProps = RangedWeaponProperties.FromJson(item.Template?.CustomProperties);
            var rangedSkill = rangedProps?.RangedSkill;

            // Add both skills if they exist
            if (!string.IsNullOrWhiteSpace(meleeSkill))
                equippedWeaponSkillNames.Add(meleeSkill);
            if (!string.IsNullOrWhiteSpace(rangedSkill))
                equippedWeaponSkillNames.Add(rangedSkill);
        }

        // Add virtual weapon skills (e.g., Hand-to-Hand for Punch/Kick)
        foreach (var vw in meleeWeaponOptions.Where(w => w.IsVirtual))
        {
            if (!string.IsNullOrWhiteSpace(vw.SkillId))
                equippedWeaponSkillNames.Add(vw.SkillId);
        }

        attackSkills = new List<SkillEdit>();
        foreach (var skill in character.Skills)
        {
            var category = CombatView.SkillCategory(skill);

            // Attack skills: an equipped weapon's RelatedSkill (compared against Id, not Name), any
            // Weapon-category skill (unarmed/improvised combat) and Physicality (unarmed)
            if (equippedWeaponSkillNames.Contains(skill.Id) || category == "Weapon" || category == "Attribute")
            {
                attackSkills.Add(skill);
            }
            else if (category == "Shield" && hasShieldEquipped)
            {
                shieldSkillAS = skill.AbilityScore;
            }
            else if (skill.Name.Equals("Armor", StringComparison.OrdinalIgnoreCase))
            {
                armorSkillAS = skill.AbilityScore;
            }
        }

        // Skills the character hasn't learned count at level 0 (attribute - 5), as in targeted combat
        var skillDefinitions = attackOptions.SkillDefinitions;
        if (SkillLookup.Find(character, CombatService.ArmorSkillName) == null)
            armorSkillAS = SkillLookup.Resolve(character, CombatService.ArmorSkillName, skillDefinitions)?.AbilityScore ?? 0;
        if (hasShieldEquipped && !character.Skills.Any(s => CombatView.SkillCategory(s) == "Shield"))
            shieldSkillAS = SkillLookup.Resolve(character, CombatService.ShieldSkillName, skillDefinitions)?.AbilityScore ?? 0;
        // Parry with the melee weapon in hand (level 0 when its skill isn't learned), as in
        // targeted combat: a ranged weapon or a shield doesn't parry
        var defense = DefenseOptions.For(character,
            equippedItems.Where(i => i.Template != null).Select(i => new EquippedItemInfo(i, i.Template!)),
            skillDefinitions);
        defenseOptions = defense;
        hasParryWeapon = defense.HasParryWeapon;
        weaponSkillAS = defense.ParryAS;
        weaponSkillName = defense.ParrySkillName ?? "";

        loadedEquipmentKey = key;
        failedLoadFor = null;
        equipmentError = null;
        await InvokeAsync(StateHasChanged);
        return true;
    }

    /// <summary>
    /// Reads the character's items as stored now and the item templates, and builds the attack
    /// options from them and the character.
    /// </summary>
    private async Task<(AttackOptions Options, List<CharacterItem> Equipped)> FetchAttackOptionsAsync(CharacterEdit character)
    {
        var inventory = await InventoryPortal.FetchAsync(character.Id);
        var catalog = await TemplateCatalogPortal.FetchAsync();
        var equipped = inventory.InUse.ToList();
        return (AttackOptions.ForCharacter(character, equipped, catalog.Templates), equipped);
    }

    /// <summary>
    /// The attack options from the character and equipment as they are now: AS, buffs, the on-hit
    /// effects and extra damage they carry, and the loaded rounds may have changed since the tab
    /// loaded. The melee weapon chosen stays chosen.
    /// </summary>
    private async Task RefreshAttackOptionsAsync()
    {
        if (Character == null) return;
        // Replaces a load in flight (its result is dropped; the tiles reload when they show again)
        var generation = ++loadGeneration;
        loadingEquipmentKey = null;
        var loaded = await FetchAttackOptionsAsync(Character);
        if (generation != loadGeneration) return;
        var chosenMelee = selectedMeleeWeapon;
        attackOptions = loaded.Options;
        equippedItems = loaded.Equipped;

        meleeWeaponOptions = attackOptions.MeleeWeapons.ToList();
        selectedMeleeWeapon = SameMelee(chosenMelee) ?? attackOptions.DefaultMeleeWeapon;
        rangedWeapons = attackOptions.RangedWeapons.ToList();
    }

    // The weapon chosen before the options were read again: the same item (two may share a name), else by name
    private MeleeWeaponInfo? SameMelee(MeleeWeaponInfo? chosen) => chosen == null || attackOptions == null ? null
        : (chosen.ItemId != null ? attackOptions.MeleeWeapons.FirstOrDefault(w => w.ItemId == chosen.ItemId) : null)
          ?? attackOptions.FindMeleeWeapon(chosen.Name);

    private bool HasWeaponWithAmmo()
    {
        return rangedWeapons.Any(w => w.LoadedAmmo > 0);
    }

    // Magazines and loose ammo in inventory (the same list an NPC agent's reload picks from)
    private async Task LoadAvailableAmmoSources()
    {
        availableAmmoSources = Character == null
            ? new List<AmmoSourceInfo>()
            : await ReloadService.GetAmmoSourcesAsync(Character.Id, rangedWeapons.Select(w => w.ItemId));
    }

    /// <summary>
    /// Refreshes the cached weapon and magazine ammo after a ranged attack.
    /// CombatService.ConsumeAmmoAsync has already saved the new counts; this re-reads them
    /// so the next shot starts from the right number. When the loaded kinds are known, the
    /// equipment is loaded again - as after a reload, but the combat mode stays - so the next shot has
    /// the modifier of the round now on top, the reload and unload screens say what is left, and the
    /// screen on top keeps its result.
    /// </summary>
    public async Task HandleTargetedRangedAmmoUpdateAsync(Guid weaponItemId, int ammoRemaining)
    {
        if (weaponItemId == Guid.Empty) return;
        var weapon = rangedWeapons.FirstOrDefault(w => w.ItemId == weaponItemId);
        var item = equippedItems.FirstOrDefault(i => i.Id == weaponItemId);
        // Not a weapon this screen shows: nothing to refresh
        if (weapon == null && item == null) return;

        // The rounds as this screen holds them, before the shot's are written back
        var roundsBefore = WeaponAmmoState.FromJson(item?.CustomProperties).CurrentRounds;

        // The stored count wins: the ammo may not have been recorded
        var inventory = Character != null ? await InventoryPortal.FetchAsync(Character.Id) : null;
        var stored = inventory?.Find(weaponItemId);
        var storedState = stored != null ? WeaponAmmoState.FromJson(stored.CustomProperties) : null;
        if (weapon != null)
            weapon.LoadedAmmo = storedState != null ? storedState.LoadedAmmo : ammoRemaining;

        if (stored != null && item != null && storedState != null)
        {
            item.CustomProperties = stored.CustomProperties;

            if (storedState.LoadedMagazineId.HasValue)
            {
                var magazineItem = inventory?.Find(storedState.LoadedMagazineId.Value);
                var cachedMag = availableAmmoSources.FirstOrDefault(a => a.ItemId == storedState.LoadedMagazineId.Value);
                if (magazineItem != null && cachedMag != null)
                    cachedMag.CurrentAmmo = AmmoContainerState.FromJson(magazineItem.CustomProperties).LoadedAmmo;
            }
        }

        await InvokeAsync(StateHasChanged);

        // Known kinds were fired: the cached weapon's contents, and perhaps its modifier and effects, are
        // the old rounds'. Load the equipment as after a reload, but keep the combat mode - the screen on
        // top (a ranged attack showing its result) must not lose it - so the next shot is built
        // from the stored rounds.
        if (storedState != null && item != null && roundsBefore.Any(r => r.TemplateId != 0)
            && !roundsBefore.SequenceEqual(storedState.CurrentRounds))
        {
            await LoadEquipmentAndSkills();
            await LoadAvailableAmmoSources();
            await InvokeAsync(StateHasChanged);
        }
    }

    // After a reload or unload: the equipment and ammo counts as stored now, back to the tiles
    private async Task RefreshAmmoAsync()
    {
        await LoadEquipmentAndSkills();
        await LoadAvailableAmmoSources();
        combatMode = CombatMode.Default;
        await InvokeAsync(StateHasChanged);
    }
}
