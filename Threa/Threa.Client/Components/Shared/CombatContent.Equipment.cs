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
    // The character instance the equipment was loaded for. The owner passes a new instance after
    // every save or reload (an equipment change in the inventory, or by the GM, among them).
    private CharacterEdit? equipmentLoadedFor;

    /// <summary>
    /// Loads the equipment when the character is a new instance and the tiles are showing (an open
    /// screen keeps what it opened with; the tiles catch up when it closes).
    /// </summary>
    private async Task EnsureEquipmentCurrentAsync()
    {
        if (Character == null || ReferenceEquals(Character, equipmentLoadedFor) || combatMode != CombatMode.Default)
            return;
        await LoadEquipmentAndSkills();
    }

    private async Task LoadEquipmentAndSkills()
    {
        if (Character == null) return;
        equipmentLoadedFor = Character;

        // Weapons the character can attack with (shared with NPC agents); the melee weapon chosen
        // stays chosen
        var chosenMelee = selectedMeleeWeapon?.Name;
        attackOptions = await LoadAttackOptionsAsync();

        meleeWeaponOptions = attackOptions.MeleeWeapons.ToList();
        selectedMeleeWeapon = (chosenMelee != null ? attackOptions.FindMeleeWeapon(chosenMelee) : null) ?? attackOptions.DefaultMeleeWeapon;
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

        var skills = Character.Skills.ToList();
        var result = new List<SkillEdit>();
        attackSkills = new List<SkillEdit>();

        foreach (var skill in skills)
        {
            var category = CombatView.SkillCategory(skill);

            // Show skill if it matches an equipped weapon's RelatedSkill (compare against Id, not Name)
            if (equippedWeaponSkillNames.Contains(skill.Id))
            {
                result.Add(skill);
                attackSkills.Add(skill);

            }
            else if (category == "Weapon")
            {
                // Also include skills categorized as Weapon (ActionType.Attack) even if no matching equipment
                // This handles unarmed/improvised combat
                result.Add(skill);
                attackSkills.Add(skill);
            }
            else if (category == "Attribute")
            {
                result.Add(skill);

                // Physicality can be used for attacks (unarmed)
                if (skill.Name.Equals("Physicality", StringComparison.OrdinalIgnoreCase))
                {
                    attackSkills.Add(skill);
                }
            }
            else if (category == "Defense")
            {
                result.Add(skill);
            }
            else if (category == "Movement")
            {
                result.Add(skill);
            }
            else if (category == "Shield" && hasShieldEquipped)
            {
                result.Add(skill);
                shieldSkillAS = skill.AbilityScore;
            }
            else if (skill.Name.Equals("Armor", StringComparison.OrdinalIgnoreCase))
            {
                armorSkillAS = skill.AbilityScore;
            }
        }

        // Skills the character hasn't learned count at level 0 (attribute - 5), as in targeted combat
        var skillDefinitions = attackOptions.SkillDefinitions;
        if (SkillLookup.Find(Character, CombatService.ArmorSkillName) == null)
            armorSkillAS = SkillLookup.Resolve(Character, CombatService.ArmorSkillName, skillDefinitions)?.AbilityScore ?? 0;
        if (hasShieldEquipped && !Character.Skills.Any(s => CombatView.SkillCategory(s) == "Shield"))
            shieldSkillAS = SkillLookup.Resolve(Character, CombatService.ShieldSkillName, skillDefinitions)?.AbilityScore ?? 0;
        // Parry with the melee weapon in hand (level 0 when its skill isn't learned), as in
        // targeted combat: a ranged weapon or a shield doesn't parry
        var defense = DefenseOptions.For(Character,
            equippedItems.Where(i => i.Template != null).Select(i => new EquippedItemInfo(i, i.Template!)),
            skillDefinitions);
        defenseOptions = defense;
        hasParryWeapon = defense.HasParryWeapon;
        weaponSkillAS = defense.ParryAS;
        weaponSkillName = defense.ParrySkillName ?? "";

        filteredSkills = result;
        await InvokeAsync(StateHasChanged);
    }

    /// <summary>
    /// Reads the character's items as stored now (into <c>equippedItems</c>) and the item templates,
    /// and builds the attack options from them and the character.
    /// </summary>
    private async Task<AttackOptions> LoadAttackOptionsAsync()
    {
        var inventory = await InventoryPortal.FetchAsync(Character!.Id);
        var catalog = await TemplateCatalogPortal.FetchAsync();
        equippedItems = inventory.Equipped.ToList();
        return AttackOptions.ForCharacter(Character, equippedItems, catalog.Templates);
    }

    /// <summary>
    /// The attack options from the character and equipment as they are now: AS, buffs, the on-hit
    /// effects and extra damage they carry, and the loaded rounds may have changed since the tab
    /// loaded. The melee weapon chosen stays chosen.
    /// </summary>
    private async Task RefreshAttackOptionsAsync()
    {
        if (Character == null) return;
        var chosenMelee = selectedMeleeWeapon?.Name;
        attackOptions = await LoadAttackOptionsAsync();

        meleeWeaponOptions = attackOptions.MeleeWeapons.ToList();
        selectedMeleeWeapon = (chosenMelee != null ? attackOptions.FindMeleeWeapon(chosenMelee) : null) ?? attackOptions.DefaultMeleeWeapon;
        rangedWeapons = attackOptions.RangedWeapons.ToList();
    }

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
    /// so the next shot starts from the right number.
    /// </summary>
    public async Task HandleTargetedRangedAmmoUpdateAsync(Guid weaponItemId, int ammoRemaining)
    {
        if (weaponItemId == Guid.Empty) return;
        var weapon = rangedWeapons.FirstOrDefault(w => w.ItemId == weaponItemId);
        var item = equippedItems.FirstOrDefault(i => i.Id == weaponItemId);
        // Not a weapon this screen shows: nothing to refresh
        if (weapon == null && item == null) return;

        // The stored count wins: the ammo may not have been recorded
        var inventory = Character != null ? await InventoryPortal.FetchAsync(Character.Id) : null;
        var stored = inventory?.Find(weaponItemId);
        if (weapon != null)
            weapon.LoadedAmmo = stored != null ? WeaponAmmoState.FromJson(stored.CustomProperties).LoadedAmmo : ammoRemaining;

        if (stored != null && item != null)
        {
            item.CustomProperties = stored.CustomProperties;

            var ammoState = WeaponAmmoState.FromJson(stored.CustomProperties);
            if (ammoState.LoadedMagazineId.HasValue)
            {
                var magazineItem = inventory?.Find(ammoState.LoadedMagazineId.Value);
                var cachedMag = availableAmmoSources.FirstOrDefault(a => a.ItemId == ammoState.LoadedMagazineId.Value);
                if (magazineItem != null && cachedMag != null)
                    cachedMag.CurrentAmmo = AmmoContainerState.FromJson(magazineItem.CustomProperties).LoadedAmmo;
            }
        }

        await InvokeAsync(StateHasChanged);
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
