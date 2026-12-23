using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using GameMechanics.Items;
using GameMechanics.Messaging;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Combat;

/// <summary>
/// The attacks a character can make with what they have equipped: melee weapons
/// (including unarmed attacks), ranged weapons with their loaded ammo, and a medical
/// action. Each builds the <see cref="TargetingAttackerData"/> for a targeted exchange,
/// so the combat UI and NPC agents start an attack from the same data.
/// </summary>
public sealed class AttackOptions
{
    private readonly CharacterEdit _character;
    private readonly IReadOnlyList<Skill> _skillDefinitions;
    private readonly List<Effects.CarriedOnHitGrant> _carriedOnHit;

    private AttackOptions(CharacterEdit character, IReadOnlyList<Skill> skillDefinitions,
        List<MeleeWeaponInfo> melee, List<RangedWeaponInfo> ranged, List<Effects.CarriedOnHitGrant> carriedOnHit)
    {
        _character = character;
        _carriedOnHit = carriedOnHit;
        _skillDefinitions = skillDefinitions;
        MeleeWeapons = melee;
        RangedWeapons = ranged;
        Physicality = SkillLookup.Resolve(character, "Physicality", skillDefinitions);
        // The best medical skill, as an NPC agent's treat picks it
        MedicalSkill = character.Skills.Where(s => s.IsMedicalSkill).OrderByDescending(s => s.AbilityScore).FirstOrDefault();
    }

    /// <summary>
    /// Melee attacks: equipped melee weapons first, then unarmed attacks (Punch, Kick).
    /// Never empty: with nothing else there is a plain "Unarmed" attack.
    /// </summary>
    public IReadOnlyList<MeleeWeaponInfo> MeleeWeapons { get; }

    /// <summary>
    /// Equipped ranged weapons, with their loaded ammo.
    /// </summary>
    public IReadOnlyList<RangedWeaponInfo> RangedWeapons { get; }

    /// <summary>
    /// The melee weapon used when none is chosen.
    /// </summary>
    public MeleeWeaponInfo DefaultMeleeWeapon => MeleeWeapons[0];

    /// <summary>
    /// The skill definitions the options were built with, for resolving other skills the
    /// same way (see <see cref="SkillLookup.Resolve"/>).
    /// </summary>
    public IReadOnlyList<Skill> SkillDefinitions => _skillDefinitions;

    /// <summary>
    /// The character's Physicality skill, for the melee damage-bonus check, or null.
    /// </summary>
    public ResolvedSkill? Physicality { get; }

    /// <summary>
    /// The character's medical skill (First-Aid, Nursing, Doctor, Medicine), or null.
    /// </summary>
    public SkillEdit? MedicalSkill { get; }

    /// <summary>
    /// Whether any equipped weapon (melee or ranged, not counting unarmed attacks) is in hand.
    /// </summary>
    public bool HasWeaponEquipped => RangedWeapons.Count > 0 || MeleeWeapons.Any(w => !w.IsVirtual);

    /// <summary>
    /// Loads the character's equipped items and builds their attack options.
    /// </summary>
    /// <param name="character">The attacker.</param>
    /// <param name="itemDal">Character items (equipped weapons, loaded magazines).</param>
    /// <param name="templateDal">Item templates (unarmed attacks, ammunition).</param>
    /// <param name="skillDal">
    /// Skill definitions, for weapon skills the character hasn't learned (used at level 0).
    /// </param>
    /// <param name="equippedItems">
    /// The character's items in use (equipped, and what's socketed in them: <see cref="Items.ItemSockets.InUse"/>) with
    /// templates, when the caller already has them.
    /// </param>
    public static async Task<AttackOptions> ForCharacterAsync(
        CharacterEdit character,
        ICharacterItemDal itemDal,
        IItemTemplateDal templateDal,
        ISkillDal skillDal,
        IEnumerable<CharacterItem>? equippedItems = null)
    {
        // In use: equipped, and what's socketed in them (a gem's on-hit effect goes with its sword)
        var equippedItemList = (equippedItems ?? Items.ItemSockets.InUse(await itemDal.GetCharacterItemsAsync(character.Id))).ToList();
        var templates = await templateDal.GetAllTemplatesAsync();
        var skills = await skillDal.GetAllSkillsAsync();
        return ForCharacter(character, equippedItemList, templates, skills);
    }

    /// <summary>
    /// Builds a character's attack options from what the caller has loaded (a page: the
    /// character's <see cref="CharacterInventory"/> and the <see cref="ItemTemplateCatalog"/>).
    /// </summary>
    /// <param name="character">The attacker.</param>
    /// <param name="equippedItems">
    /// The character's items in use (<see cref="CharacterInventory.InUse"/>: equipped, and what's socketed in them), with
    /// their templates.
    /// </param>
    /// <param name="templates">
    /// The active item templates: unarmed attacks (Punch, Kick) and the loaded rounds' ammunition.
    /// </param>
    /// <param name="skillDefinitions">
    /// Skill definitions, for weapon skills the character hasn't learned (used at level 0);
    /// defaults to the ones the character was fetched with (<see cref="CharacterEdit.SkillDefinitions"/>).
    /// </param>
    public static AttackOptions ForCharacter(
        CharacterEdit character,
        IEnumerable<CharacterItem> equippedItems,
        IReadOnlyList<ItemTemplate> templates,
        IReadOnlyList<Skill>? skillDefinitions = null)
    {
        var equippedItemList = equippedItems.ToList();
        // A fetched character comes with its items; one built in memory has none set: without
        // them its ability scores would miss the items' attribute and skill bonuses
        if (character.GetEquippedItems() == null)
            character.SetEquippedItems(equippedItemList);
        var equipped = equippedItemList
            .Where(i => i.Template != null)
            .Select(i => new EquippedItemInfo(i, i.Template!))
            .ToList();
        var skills = skillDefinitions ?? character.SkillDefinitions;

        var unarmedTemplates = new List<ItemTemplate>();
        var melee = GetMeleeWeapons(character, equipped, templates, skills, unarmedTemplates);
        var loadedAmmoGrants = new List<Effects.CarriedOnHitGrant>();
        var ranged = GetRangedWeapons(character, equipped, templates, skills, loadedAmmoGrants);
        return new AttackOptions(character, skills, melee, ranged,
            [.. Effects.AttackEffectService.CarriedGrants(character, equippedItemList),
             .. Effects.AttackEffectService.UnarmedAttackerGrants(unarmedTemplates),
             .. loadedAmmoGrants]);
    }

    /// <summary>
    /// The attacker's multiple-action penalty now, before the attack is paid for (0 or -1;
    /// ActionAbilityScore). It goes into every attack this builds.
    /// </summary>
    public int MultipleActionPenalty => ActionAbilityScore.MultipleActionPenalty(_character);

    /// <summary>
    /// Finds a melee weapon by name (case-insensitive), or null.
    /// </summary>
    public MeleeWeaponInfo? FindMeleeWeapon(string name) =>
        MeleeWeapons.FirstOrDefault(w => w.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Finds a ranged weapon by item id, then by name (case-insensitive), or null.
    /// </summary>
    public RangedWeaponInfo? FindRangedWeapon(string idOrName) =>
        RangedWeapons.FirstOrDefault(w => Guid.TryParse(idOrName, out var id) && w.ItemId == id)
        ?? RangedWeapons.FirstOrDefault(w => w.Name.Equals(idOrName, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The attacker data for an action type with its default weapon: the first melee
    /// weapon, the first ranged weapon, or the medical skill. A ranged attack with no
    /// ranged weapon equipped gives data with no skill or weapon.
    /// </summary>
    public TargetingAttackerData Build(TargetingActionType actionType) => actionType switch
    {
        TargetingActionType.MeleeAttack => BuildMelee(),
        TargetingActionType.RangedAttack when RangedWeapons.Count > 0 => BuildRanged(RangedWeapons[0]),
        TargetingActionType.Medical => BuildMedical(),
        _ => new TargetingAttackerData
        {
            ActionType = actionType,
            AttackerCharacterId = _character.Id,
            PhysicalityAS = Physicality?.AbilityScore ?? 0,
            MultipleActionPenalty = MultipleActionPenalty
        }
    };

    /// <summary>
    /// A melee attack with <paramref name="weapon"/> (default <see cref="DefaultMeleeWeapon"/>),
    /// using that weapon's skill. <see cref="TargetingAttackerData.AvailableWeapons"/> lists
    /// every melee option so the targeting panel can switch weapons.
    /// </summary>
    public TargetingAttackerData BuildMelee(MeleeWeaponInfo? weapon = null, AttackChoices? choices = null)
    {
        var data = new TargetingAttackerData
        {
            ActionType = TargetingActionType.MeleeAttack,
            UsePhysicality = Physicality != null,
            PhysicalityAS = Physicality?.AbilityScore ?? 0,
            AttackerCharacterId = _character.Id,
            MultipleActionPenalty = MultipleActionPenalty,
            AvailableWeapons = MeleeWeapons.ToList(),
            // A loaded round's effects go only with a shot, not a swing with the gun
            CarriedOnHitGrants = _carriedOnHit.Where(c => !c.FromLoadedAmmo).ToList()
        };
        return data.With(choices ?? new AttackChoices(), weapon ?? DefaultMeleeWeapon);
    }

    /// <summary>
    /// The extra damage a melee attack with <paramref name="weapon"/> deals (effects of the
    /// attacker's buffs, equipped items and the weapon; critical-only ones on a
    /// <paramref name="critical"/> hit), for the Play page's local attack to report to the defender.
    /// </summary>
    public IReadOnlyList<BonusDamagePart> BonusDamage(MeleeWeaponInfo? weapon, bool critical) =>
        Effects.AttackEffectService.BonusDamageFor(BuildMelee(weapon), critical);

    /// <summary>
    /// The extra damage a shot from <paramref name="weapon"/> deals (as for a melee attack, plus its
    /// loaded round's), for the Play page's local ranged attack to report to the defender.
    /// </summary>
    public IReadOnlyList<BonusDamagePart> BonusDamage(RangedWeaponInfo weapon, bool critical) =>
        Effects.AttackEffectService.BonusDamageFor(BuildRanged(weapon), critical);

    /// <summary>
    /// A ranged attack with <paramref name="weapon"/>: its skill, modifiers, damage,
    /// loaded ammo and fire modes.
    /// </summary>
    public TargetingAttackerData BuildRanged(RangedWeaponInfo weapon, AttackChoices? choices = null)
    {
        // Resolved now, since AS changes with FAT and effects
        var skill = SkillLookup.Resolve(_character, weapon.SkillName, _skillDefinitions);
        var data = new TargetingAttackerData
        {
            ActionType = TargetingActionType.RangedAttack,
            SkillId = skill?.Id ?? weapon.SkillName,
            SkillName = skill?.Name ?? weapon.SkillName,
            SkillAS = skill?.AbilityScore ?? 0,
            WeaponAVModifier = weapon.WeaponAVModifier,
            WeaponSVModifier = weapon.BaseSV,
            WeaponDamageClass = weapon.DamageClass,
            WeaponName = weapon.Name,
            DamageType = weapon.DamageType,
            IsDodgeable = weapon.IsDodgeable,
            CurrentLoadedAmmo = weapon.LoadedAmmo,
            WeaponTemplateId = weapon.TemplateId,
            WeaponItemId = weapon.ItemId,

            AmmoDamageModifier = weapon.AmmoDamageModifier,
            MapEffects = weapon.MapEffects,
            // Stage 19: the range category is worked out again from the distance when the exchange resolves
            RangeValues = WeaponRanges.Of(weapon),
            SupportsSingle = weapon.SupportsSingle,
            SupportsBurst = weapon.SupportsBurst,
            SupportsSuppression = weapon.SupportsSuppression,
            BurstSize = weapon.BurstSize,
            SuppressiveRounds = weapon.SuppressiveRounds,
            PhysicalityAS = Physicality?.AbilityScore ?? 0,
            AttackerCharacterId = _character.Id,
            MultipleActionPenalty = MultipleActionPenalty,
            CarriedOnHitGrants = _carriedOnHit
        };
        return data.With(choices ?? new AttackChoices());
    }

    /// <summary>
    /// The attack with what the battle map says about its target (design/BATTLE_MAP.md "Range and
    /// reach"; <see cref="Map.MapTargeting"/>): a ranged attack's range category from the distance and
    /// its weapon's range values (with <paramref name="fillRange"/>; an agent that named a range keeps
    /// it), and why the map refuses it, if it does (no line of sight, beyond Extreme, melee out of
    /// reach: the weapon's reach, stage 17; a medical action's patient beyond Range 1); with <paramref name="fillMoving"/>,
    /// a ranged attack is "moving" when the attacker's token has moved this round (stage 8; an agent that said it isn't
    /// moving keeps that). Unchanged when the map doesn't know (no active scene, a token missing).
    /// </summary>
    public TargetingAttackerData WithMap(TargetingAttackerData attack, Map.MapTargetFacts? facts, string targetName,
        bool fillRange = true, bool fillMoving = true)
    {
        if (facts is not { Known: true })
            return attack;
        RangeCategory? category = null;
        RangedWeaponInfo? weapon = null;
        if (attack.ActionType == TargetingActionType.RangedAttack)
        {
            weapon = RangedWeapons.FirstOrDefault(w => w.ItemId == attack.WeaponItemId);
            // A weapon without range values set: no category from the map, and never out of range
            // (line of sight still counts)
            if (weapon != null && facts.CanSee)
                category = Map.MapTargeting.RangeCategory(facts, weapon);
        }
        // Stage 17: a melee attack reaches its weapon's reach; a medical action Range 1
        var refusal = Map.MapTargeting.Refusal(attack.ActionType, facts, targetName, category, weapon,
            attack.ActionType == TargetingActionType.MeleeAttack ? attack.Reach : GameRules.MeleeReach,
            attack.ActionType == TargetingActionType.MeleeAttack ? attack.WeaponName : null);
        return attack.WithMap(facts, category, refusal, fillRange, fillMoving, targetName);
    }

    /// <summary>
    /// The melee weapon to strike a target with when none was chosen (stage 17): <paramref name="preferred"/> (default
    /// <see cref="DefaultMeleeWeapon"/>) when it reaches the target, or the map can't tell; else the first melee weapon
    /// that reaches it (a spear when the sword doesn't); else <paramref name="preferred"/>, which the map then refuses.
    /// </summary>
    public MeleeWeaponInfo MeleeWeaponFor(Map.MapTargetFacts? facts, MeleeWeaponInfo? preferred = null)
    {
        var weapon = preferred ?? DefaultMeleeWeapon;
        if (facts is not { Known: true, CanSee: true } || facts.InReach(weapon.Reach))
            return weapon;
        return MeleeWeapons.FirstOrDefault(w => facts.InReach(w.Reach)) ?? weapon;
    }

    /// <summary>The longest reach of the character's melee weapons (1 unarmed; stage 17).</summary>
    public int LongestMeleeReach => MeleeReach.Longest(MeleeWeapons);

    /// <summary>
    /// The attack made blind at <paramref name="spot"/> (stage 16, firing blind: squares on the active scene), with
    /// what the map found there (<see cref="Map.MapQueries.PlanBlindAttackAsync"/>): the facts to the spot fill in the
    /// range (beyond Extreme or out of reach is refused, as for any attack), and the map's own refusal (no map, off the
    /// map, a wall in the way) refuses it. The defender's side suggests +4 TV (ranged) or +2 (melee)
    /// (<see cref="Map.MapTargeting.SuggestedLight"/>).
    /// </summary>
    public TargetingAttackerData AimBlind(TargetingAttackerData attack, Map.MapBlindSpot blind, Map.MapPoint spot,
        bool fillRange = true, bool fillMoving = true)
    {
        if (attack.ActionType == TargetingActionType.Medical)
            return attack;
        if (blind.Refusal != null)
            return attack.WithMap(blind.Facts, null, blind.Refusal, false, false, "The spot").AimedBlindAt(spot);
        return WithMap(attack, blind.Facts, "The spot", fillRange, fillMoving).AimedBlindAt(spot);
    }

    /// <summary>
    /// A medical action (first aid, nursing) with the character's medical skill.
    /// </summary>
    public TargetingAttackerData BuildMedical() => new()
    {
        ActionType = TargetingActionType.Medical,
        SkillId = MedicalSkill?.Id ?? "",
        SkillName = MedicalSkill?.Name ?? "",
        SkillAS = MedicalSkill?.AbilityScore ?? 0,
        MedicalSvBonus = MedicalSkill?.SvBonus ?? 0,
        TreatmentRounds = Math.Max(1, MedicalSkill?.PostUseConcentrationRounds ?? 0),
        PhysicalityAS = Physicality?.AbilityScore ?? 0,
        AttackerCharacterId = _character.Id,
        MultipleActionPenalty = MultipleActionPenalty
    };

    private static List<MeleeWeaponInfo> GetMeleeWeapons(
        CharacterEdit character, List<EquippedItemInfo> equipped, IReadOnlyList<ItemTemplate> templates,
        IReadOnlyList<Skill> skills, List<ItemTemplate> unarmedTemplates)
    {
        var result = new List<MeleeWeaponInfo>();

        foreach (var w in WeaponSelector.GetMeleeWeapons(equipped))
        {
            Dictionary<string, int>? damageModifiers = null;
            var profile = WeaponDamageProfile.FromJson(w.Template.WeaponDamage);
            if (profile != null && profile.HasDamage)
                damageModifiers = profile.GetNonZeroTypes().ToDictionary(kv => kv.Key.ToString(), kv => kv.Value);

            result.Add(CreateMelee(character, skills, w.Template, isVirtual: false,
                damageType: !string.IsNullOrWhiteSpace(w.Template.DamageType)
                    ? w.Template.DamageType
                    : profile?.PrimaryDamageType.ToString() ?? "Bashing",
                damageModifiers));
            result[^1].ItemId = w.Item.Id;
        }

        // Unarmed attacks (Punch, Kick) are always available
        var unarmed = templates.Where(t => t.IsVirtual || (t.ItemType == ItemType.Weapon && t.WeaponType == WeaponType.Unarmed));
        foreach (var vw in WeaponSelector.GetAvailableUnarmedWeapons(unarmed, equipped))
        {
            result.Add(CreateMelee(character, skills, vw, isVirtual: true, vw.DamageType ?? "Bludgeoning", null));
            unarmedTemplates.Add(vw);
        }

        // Always offer something to attack with
        if (result.Count == 0)
        {
            var skill = SkillLookup.Resolve(character, "Hand-to-Hand", skills);
            result.Add(new MeleeWeaponInfo
            {
                TemplateId = 0,
                Name = "Unarmed",
                SkillName = skill?.Name ?? "Hand-to-Hand",
                SkillId = skill?.Id ?? "Hand-to-Hand",
                SkillAS = skill?.AbilityScore ?? 0,
                WeaponDamageClass = 1,
                DamageType = "Bludgeoning",
                IsVirtual = true,
                Description = "Unarmed attack"
            });
        }

        return result;
    }

    private static MeleeWeaponInfo CreateMelee(
        CharacterEdit character, IReadOnlyList<Skill> skills, ItemTemplate template, bool isVirtual,
        string damageType, Dictionary<string, int>? damageModifiers)
    {
        // The weapon's skill, or the skill at level 0 when the character hasn't learned it
        var relatedSkill = template.RelatedSkill ?? "";
        var skill = SkillLookup.Resolve(character, relatedSkill, skills);
        return new MeleeWeaponInfo
        {
            TemplateId = template.Id,
            Name = template.Name,
            SkillName = skill?.Name ?? relatedSkill,
            SkillId = skill?.Id ?? relatedSkill,
            SkillAS = skill?.AbilityScore ?? 0,
            WeaponAVModifier = template.AVModifier,
            WeaponSVModifier = template.SVModifier,
            WeaponDamageClass = template.DamageClass,
            DamageType = damageType,
            WeaponDamageModifiers = damageModifiers,
            IsVirtual = isVirtual,
            Reach = isVirtual ? GameRules.MeleeReach : MeleeReach.Of(template),
            Description = template.ShortDescription
        };
    }

    private static List<RangedWeaponInfo> GetRangedWeapons(
        CharacterEdit character, List<EquippedItemInfo> equipped,
        IReadOnlyList<ItemTemplate> templates, IReadOnlyList<Skill> skills,
        List<Effects.CarriedOnHitGrant> loadedAmmoGrants)
    {
        var result = new List<RangedWeaponInfo>();
        var ammoTemplates = templates.Where(t => t.ItemType == ItemType.Ammunition).ToList();

        foreach (var weaponInfo in WeaponSelector.GetRangedWeapons(equipped))
        {
            var item = weaponInfo.Item;
            var template = weaponInfo.Template;
            var rangedProps = RangedWeaponProperties.FromJson(template.CustomProperties);
            if (rangedProps == null && !template.Range.HasValue)
                continue;

            var ammoState = WeaponAmmoState.FromJson(item.CustomProperties);
            var skillName = !string.IsNullOrWhiteSpace(rangedProps?.RangedSkill)
                ? rangedProps.RangedSkill
                : template.RelatedSkill ?? "";
            var skill = SkillLookup.Resolve(character, skillName, skills);

            // Damage modifier and on-hit effects of the loaded round (not the magazine): the kind on
            // top decides (design/RANGED_WEAPONS_SCIFI.md "Mixed Rounds"), by type when it is unknown
            int ammoDamageModifier = 0;
            AmmunitionProperties? loadedProps = null;
            var loaded = LoadedRounds.Find(ammoTemplates, ammoState.NextTemplateId, ammoState.LoadedAmmoType);
            if (loaded != null)
            {
                loadedProps = AmmunitionProperties.FromJson(loaded.CustomProperties);
                ammoDamageModifier = loadedProps?.DamageModifier ?? 0;
                // The round's own on-hit effects (its ammunition settings and item effects) go with a
                // shot from this weapon
                loadedAmmoGrants.AddRange(Effects.AttackEffectService.LoadedAmmoGrants(loaded, item.Id, template.Id));
            }

            var ranges = rangedProps?.NormalizedRanges() ?? (0, 0, 0, 0);
            result.Add(new RangedWeaponInfo
            {
                ItemId = item.Id,
                // What a shot plays on the battle map, from the round loaded now (stage 11)
                MapEffects = Map.MapEffectChoice.ForWeapon(template, rangedProps, loadedProps),
                TemplateId = template.Id,
                Name = template.Name,
                SkillName = skillName,
                SkillAS = skill?.AbilityScore ?? 0,
                WeaponAVModifier = rangedProps?.AccuracyModifier ?? template.AVModifier,
                BaseSV = rangedProps?.BaseSVModifier ?? template.SVModifier,
                DamageType = WeaponDamageProfile.FromJson(template.WeaponDamage)?.PrimaryDamageType
                    ?? DamageTypeNames.Parse(template.DamageType, DamageType.Projectile),
                DamageClass = Math.Max(1, template.DamageClass),
                LoadedAmmo = ammoState.LoadedAmmo,
                Capacity = rangedProps?.Capacity ?? 0,
                LoadedAmmoType = ammoState.LoadedAmmoType,
                AcceptedAmmoType = rangedProps?.AmmoType,
                ReloadType = rangedProps?.ReloadType ?? "Magazine",
                AcceptsLooseAmmo = rangedProps?.AcceptsLooseAmmo ?? false,
                LoadedMagazineId = ammoState.LoadedMagazineId,
                AmmoDamageModifier = ammoDamageModifier,
                // What is loaded now, for the screens and the agent (null when nothing is loaded)
                LoadedRoundName = ammoState.LoadedAmmo > 0 ? loaded?.Name : null,
                LoadedContents = ammoState.LoadedAmmo > 0
                    ? LoadedRounds.Describe(ammoState.CurrentRounds, id => ammoTemplates.FirstOrDefault(t => t.Id == id)?.Name)
                    : null,

                IsDodgeable = rangedProps?.IsDodgeable ?? true,
                SupportsSingle = rangedProps?.HasFireMode(FireMode.Single) ?? true,
                SupportsBurst = rangedProps?.HasFireMode(FireMode.Burst) ?? false,
                SupportsSuppression = rangedProps?.HasFireMode(FireMode.Suppression) ?? false,
                BurstSize = rangedProps?.BurstSize ?? 3,
                SuppressiveRounds = rangedProps?.SuppressiveRounds ?? 10,
                IsAOECapable = rangedProps?.IsInherentAOE ?? false,
                BlastRadius = rangedProps?.DefaultBlastRadius ?? 0,
                BlastFalloff = rangedProps?.DefaultBlastFalloff,
                // Range values (meters = value²); unset ones are unknown (0), not a guess
                ShortRange = ranges.Short,
                MediumRange = ranges.Medium,
                LongRange = ranges.Long,
                ExtremeRange = ranges.Extreme
            });
        }

        return result;
    }
}
