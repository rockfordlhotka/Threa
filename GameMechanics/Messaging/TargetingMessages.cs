using System;
using System.Collections.Generic;
using System.Linq;
using GameMechanics.Combat;

namespace GameMechanics.Messaging;

/// <summary>
/// State of a targeting interaction between attacker and defender.
/// </summary>
public enum TargetingState
{
    /// <summary>Attacker has initiated targeting, waiting for defender.</summary>
    Initiated,
    /// <summary>Defender is viewing the targeting modal.</summary>
    DefenderViewing,
    /// <summary>Attacker has confirmed their attack settings.</summary>
    AttackerConfirmed,
    /// <summary>Defender has confirmed their defense settings.</summary>
    DefenderConfirmed,
    /// <summary>Attack has been resolved with results.</summary>
    Resolved,
    /// <summary>Attacker cancelled the targeting.</summary>
    Cancelled
}

/// <summary>
/// Type of targeting action being performed.
/// </summary>
public enum TargetingActionType
{
    /// <summary>Melee attack.</summary>
    MeleeAttack,
    /// <summary>Ranged/firearm attack.</summary>
    RangedAttack,
    /// <summary>Medical action (healing, first aid, etc.).</summary>
    Medical,
    /// <summary>
    /// A power cast as an attack (design/POWERS.md "Built (stage 5a)"): already cast, paid and rolled when the exchange
    /// starts (<see cref="TargetingAttackerData.PowerAttack"/>), its total the AV the target defends against.
    /// </summary>
    PowerAttack
}

/// <summary>
/// A power attack's side of the exchange (stage 5a, decision 55), fixed when it was cast: the cast's total is the AV;
/// a hit deals SV + <see cref="DamageBonus"/> of <see cref="TargetingAttackerData.DamageType"/> through armor when the
/// power does SV damage, and puts the power's effect on the target.
/// </summary>
public sealed record PowerAttackData
{
    /// <summary>The power's skill id and name.</summary>
    public string SkillId { get; init; } = "";
    public string PowerName { get; init; } = "";

    /// <summary>The cast's total: AS + boost + multiple-action penalty + 4dF+ (the AV the target defends against).</summary>
    public int AV { get; init; }

    /// <summary>The cast's roll as it read ("Fire bolt 7 + 2 = 9 vs TV 8, SV +1"), for the attack's breakdown.</summary>
    public string RollText { get; init; } = "";

    /// <summary>Whether a hit deals SV damage (the power has a damage type).</summary>
    public bool DealsDamage { get; init; }

    /// <summary>What a hit adds to its SV: the power's base damage and the power poured in that buys damage.</summary>
    public int DamageBonus { get; init; }

    /// <summary>The effect template a hit puts on the target, or null.</summary>
    public int? EffectTemplateId { get; init; }

    /// <summary>The power poured in that lengthens the effect (+1 of its duration unit a point), or 0.</summary>
    public int DurationPoints { get; init; }

    /// <summary>The power's reach as a range value (0: touch), with what X paid bought; the map reads it again at resolution.</summary>
    public int Range { get; init; }

    /// <summary>The game time it was cast (the table's clock): its effect is timed from it, or the target's clock if later.</summary>
    public long CastAt { get; init; }

    /// <summary>
    /// What the target resists with (stage 5b, a check against the target's resistance: an attribute such as <c>WIL</c>,
    /// or a skill), or null: the target defends. A resisted power is rolled against the target's resistance roll
    /// (<see cref="TargetingDefenderData.ResistAS"/> + 4dF+), never dodged or blocked.
    /// </summary>
    public string? ResistWith { get; init; }

    /// <summary>The name of the effect a hit puts on the target (its template's), so the target is told what it is (decision 76).</summary>
    public string? EffectName { get; init; }

    /// <summary>
    /// The caster's sustained concentration a hit's effect is linked to (stage 5c: a sustained power its target chose to
    /// resist), or null; a miss ends it (nothing to sustain).
    /// </summary>
    public Guid? SustainId { get; init; }

    /// <summary>The FAT and VIT healing a hit gives (stage 5c: a healing power its target chose to resist), or 0.</summary>
    public int Healing { get; init; }

    /// <summary>
    /// The RV scale the hit's outcome reads from its SV (stage 5d): RVs damage (<see cref="Powers.PowerScales.DamageSV"/>),
    /// RVe or RVx times the effect's duration, anything else reported.
    /// </summary>
    public Threa.Dal.Dto.PowerScale Scale { get; init; }

    /// <summary>Whether the hit's reading is reported for the GM rather than applied (<see cref="Powers.PowerScales.Reported"/>).</summary>
    public bool ScaleReported { get; init; }

    /// <summary>
    /// The SV its scale reads, when not the hit's (stage 5d): a resisted offer's cast SV (stage 5c), so resisting and
    /// failing lands what accepting would have (its healing is already by the cast's SV). Null: the hit's SV.
    /// </summary>
    public int? ScaleSV { get; init; }

    /// <summary>Whether the target resists this power instead of defending (<see cref="ResistWith"/>).</summary>
    public bool IsResisted => !string.IsNullOrWhiteSpace(ResistWith);

    /// <summary>
    /// Dispel (design/POWERS.md "Built (stage 11)"): the tags of the effects this power removes from its target when
    /// its hit lands (suppressed or not), or null or empty for none; each removal ends what it is linked to as
    /// removing it by hand does (<see cref="Powers.PowerDispel"/>).
    /// </summary>
    public IReadOnlyList<string>? DispelTags { get; init; }

    /// <summary>
    /// The power's tags (<see cref="Powers.PowerTags"/>) and the outside sources its cost drew on (source ids):
    /// what a hit's effect carries in its state (stage 11), so it is suppressed and dispelled as the power is.
    /// Null: none.
    /// </summary>
    public IReadOnlyList<string>? PowerTags { get; init; }
    public IReadOnlyList<string>? PowerSources { get; init; }
}

/// <summary>
/// Attacker-provided data for a targeting interaction.
/// </summary>
public class TargetingAttackerData
{
    /// <summary>
    /// -1 when the attacker had already acted this round when the attack was built, else 0
    /// (ActionAbilityScore.MultipleActionPenalty). Added to the AV.
    /// </summary>
    public int MultipleActionPenalty { get; init; }

    /// <summary>
    /// Type of targeting action.
    /// </summary>
    public TargetingActionType ActionType { get; init; }

    /// <summary>
    /// ID of the skill being used for the attack.
    /// </summary>
    public string SkillId { get; init; } = string.Empty;

    /// <summary>
    /// Name of the skill being used (for display).
    /// </summary>
    public string SkillName { get; init; } = string.Empty;

    /// <summary>
    /// Attacker's base Ability Score for the skill.
    /// </summary>
    public int SkillAS { get; init; }

    /// <summary>
    /// A medical action: the skill's SV bonus (greater expertise), added to the SV as
    /// <see cref="Actions.MedicalResolver"/> adds it.
    /// </summary>
    public int MedicalSvBonus { get; init; }

    /// <summary>
    /// A medical action: the treatment's rounds of concentration (the skill's post-use rounds, at
    /// least 1). A success starts it on the medic; the patient is healed when it completes.
    /// </summary>
    public int TreatmentRounds { get; init; }

    /// <summary>
    /// Weapon AV modifier (quality, enchantment, etc.).
    /// </summary>
    public int WeaponAVModifier { get; init; }

    /// <summary>
    /// Weapon SV modifier added to successful hits.
    /// </summary>
    public int WeaponSVModifier { get; init; }

    /// <summary>
    /// Weapon damage class.
    /// </summary>
    public int WeaponDamageClass { get; init; }

    /// <summary>
    /// Weapon name (for display).
    /// </summary>
    public string? WeaponName { get; init; }

    /// <summary>
    /// Whether the attacker is moving (-2 AV).
    /// </summary>
    public bool IsMoving { get; init; }

    /// <summary>
    /// Action cost type for the attack (1 AP + 1 FAT or 2 AP).
    /// </summary>
    public ActionCostType ActionCostType { get; init; } = ActionCostType.OneAPOneFat;

    /// <summary>
    /// AP boost being applied.
    /// </summary>
    public int APBoost { get; init; }

    /// <summary>
    /// FAT boost being applied.
    /// </summary>
    public int FATBoost { get; init; }

    /// <summary>
    /// Whether this is a called shot (melee or ranged).
    /// </summary>
    public bool IsCalledShot { get; init; }

    /// <summary>
    /// Target location for called shot.
    /// </summary>
    public HitLocation? CalledShotLocation { get; init; }

    /// <summary>
    /// Whether physicality bonus is being used.
    /// </summary>
    public bool UsePhysicality { get; init; }

    /// <summary>
    /// Attacker's Physicality skill Ability Score, used for the automatic
    /// Physicality damage-bonus check (Physicality AS + 4dF+ vs TV 8).
    /// </summary>
    public int PhysicalityAS { get; init; }

    // === Ranged-specific properties ===

    /// <summary>
    /// Range category for ranged attacks.
    /// </summary>
    public RangeCategory? Range { get; init; }

    /// <summary>
    /// Fire mode for ranged attacks.
    /// </summary>
    public FireMode? FireMode { get; init; }

    /// <summary>
    /// Number of rounds in burst (for burst mode).
    /// </summary>
    public int BurstSize { get; init; } = 3;

    /// <summary>
    /// Number of rounds for suppressive fire.
    /// </summary>
    public int SuppressiveRounds { get; init; } = 10;

    /// <summary>
    /// Aim bonus from aiming actions.
    /// </summary>
    public int AimBonus { get; init; }

    /// <summary>
    /// Whether this attack is AOE.
    /// </summary>
    public bool IsAOE { get; init; }

    /// <summary>
    /// Effective blast radius in meters (for AOE).
    /// </summary>
    public int BlastRadius { get; init; }

    /// <summary>
    /// Whether the weapon allows dodge (thrown, arrows vs bullets).
    /// </summary>
    public bool IsDodgeable { get; init; }

    /// <summary>
    /// Current loaded ammo for ammo tracking.
    /// </summary>
    public int CurrentLoadedAmmo { get; init; }

    /// <summary>
    /// The parry mode (its weapon skill, possibly "") that paying for this attack ended, or null
    /// when the attacker wasn't in parry mode. Set by
    /// <see cref="CombatService.PayAttackCost"/>, so a refund (the attack cancelled) puts the
    /// attacker back in parry mode.
    /// </summary>
    public string? ParryModeSkillName { get; set; }

    /// <summary>
    /// Rounds a ranged attack uses with its fire mode (<see cref="RangedFire.AmmoUsed"/>); 0 for
    /// other actions.
    /// </summary>
    public int RoundsNeeded => ActionType == TargetingActionType.RangedAttack
        ? RangedFire.AmmoUsed(FireMode ?? Combat.FireMode.Single, BurstSize, SuppressiveRounds)
        : 0;

    /// <summary>
    /// Whether the weapon has the rounds loaded for this attack (always true for a non-ranged
    /// action). An attack without them isn't fired: refuse it before it's paid for.
    /// </summary>
    public bool HasEnoughAmmo => CurrentLoadedAmmo >= RoundsNeeded;

    /// <summary>
    /// Ammo damage modifier from special ammo types.
    /// </summary>
    public int AmmoDamageModifier { get; init; }

    /// <summary>
    /// Damage type from weapon/ammo.
    /// </summary>
    public DamageType DamageType { get; init; }

    /// <summary>
    /// Per-damage-type SV modifiers from weapon and ammo combined.
    /// When set, takes precedence over WeaponSVModifier and DamageType for damage resolution.
    /// Format: {"Cutting": 4, "Energy": 2}
    /// </summary>
    public Dictionary<string, int>? WeaponDamageModifiers { get; init; }

    /// <summary>
    /// The ItemTemplate ID of the weapon being used (0 = unknown/unarmed).
    /// Used by the defender's damage resolution to apply weapon on-hit effects.
    /// </summary>
    public int WeaponTemplateId { get; init; }

    /// <summary>
    /// The ID of the attacking character.
    /// Used by the defender to attribute on-hit effects correctly.
    /// </summary>
    public int AttackerCharacterId { get; init; }



    /// <summary>
    /// On-hit effects the attacker brings from its buffs and equipped items
    /// (<see cref="Combat.Effects.AttackEffectService.CarriedGrants"/>), taken when the attack was
    /// built: the defender's side applies the ones for the target (not the weapon in hand's, which it
    /// reads from the weapon's template), the attacker's aftermath the ones for the attacker.
    /// </summary>
    public List<Combat.Effects.CarriedOnHitGrant> CarriedOnHitGrants { get; init; } = [];

    /// <summary>A power attack's cast (<see cref="TargetingActionType.PowerAttack"/>), or null for any other action.</summary>
    public PowerAttackData? PowerAttack { get; init; }

    /// <summary>
    /// The equipped melee weapon the attack is made with (null for a ranged or unarmed attack). Kept
    /// apart from <see cref="WeaponItemId"/>, which ammo tracking reads.
    /// </summary>
    public Guid? MeleeWeaponItemId { get; init; }

    /// <summary>The item the attack is made with: the ranged weapon, else the melee weapon (null: unarmed or unknown).</summary>
    public Guid? WeaponInHandItemId => WeaponItemId != Guid.Empty ? WeaponItemId : MeleeWeaponItemId;

    /// <summary>
    /// How far the action reaches, as a range value (stage 17, <see cref="Combat.MeleeReach"/>): a melee attack its
    /// weapon's reach (1 or 2; set with the weapon, <see cref="With"/>), a medical action and anything else 1. The
    /// battle map refuses a melee or medical target beyond it (<see cref="global::GameMechanics.Map.MapTargeting.Refusal"/>).
    /// </summary>
    public int Reach { get; init; } = GameRules.MeleeReach;

    /// <summary>
    /// Available melee weapons for the attacker to choose from (melee attacks only).
    /// Populated by CombatContent so the targeting panel can present a weapon selector
    /// identical to the anonymous-attack AttackMode panel.
    /// </summary>
    public List<MeleeWeaponInfo>? AvailableWeapons { get; init; }

    // === Ranged weapon identity/capability (populated by CombatContent for ranged attacks) ===

    /// <summary>
    /// CharacterItem ID of the ranged weapon being used.
    /// </summary>
    public Guid WeaponItemId { get; init; }

    /// <summary>Whether the weapon supports single-shot fire.</summary>
    public bool SupportsSingle { get; init; } = true;

    /// <summary>Whether the weapon supports burst fire.</summary>
    public bool SupportsBurst { get; init; }

    /// <summary>Whether the weapon supports suppressive fire.</summary>
    public bool SupportsSuppression { get; init; }

    /// <summary>
    /// Gets a WeaponDamageProfile from per-type modifiers or legacy single-type data.
    /// </summary>
    public WeaponDamageProfile? GetWeaponDamageProfile()
    {
        if (WeaponDamageModifiers != null && WeaponDamageModifiers.Count > 0)
        {
            var modifiers = new Dictionary<DamageType, int>();
            foreach (var kv in WeaponDamageModifiers)
            {
                if (System.Enum.TryParse<DamageType>(kv.Key, ignoreCase: true, out var dt))
                    modifiers[dt] = kv.Value;
            }
            if (modifiers.Count > 0)
                return new WeaponDamageProfile(modifiers);
        }

        // Fall back to legacy single type
        return WeaponDamageProfile.FromSingle(DamageType, WeaponSVModifier);
    }

    /// <summary>
    /// The SV modifiers per damage type that a hit deals: the weapon's profile and, for a
    /// ranged attack, the loaded ammo's damage modifier (an SV modifier, as in
    /// FirearmAttackResolver) on the weapon's primary damage type.
    /// </summary>
    public WeaponDamageProfile GetDamageProfile()
    {
        var profile = GetWeaponDamageProfile() ?? WeaponDamageProfile.FromSingle(DamageType, WeaponSVModifier);
        if (ActionType == TargetingActionType.RangedAttack && AmmoDamageModifier != 0)
            profile = profile.MergeWith(WeaponDamageProfile.FromSingle(profile.PrimaryDamageType, AmmoDamageModifier));
        return profile;
    }

    /// <summary>
    /// The fire mode used when none is chosen: the first one the weapon supports
    /// (single, burst, suppression), or single.
    /// </summary>
    public FireMode DefaultFireMode =>
        SupportsSingle ? Combat.FireMode.Single
        : SupportsBurst ? Combat.FireMode.Burst
        : SupportsSuppression ? Combat.FireMode.Suppression
        : Combat.FireMode.Single;

    /// <summary>
    /// A copy with the attacker's choices applied. For a melee attack, <paramref name="meleeWeapon"/>
    /// swaps in another weapon (its skill, modifiers and damage). Everything else is kept.
    /// A ranged attack with no range or fire mode chosen gets medium range and
    /// <see cref="DefaultFireMode"/>, as the targeting panel shows them.
    /// </summary>
    public TargetingAttackerData With(AttackChoices choices, MeleeWeaponInfo? meleeWeapon = null)
    {
        var refusal = MapRefusal;
        // Stage 17: a melee attack switched to another weapon is checked against that weapon's reach (the map's other
        // refusals, sight and line of sight, don't depend on the weapon)
        if (ActionType == TargetingActionType.MeleeAttack && meleeWeapon != null
            && Map is { Known: true, CanSee: true, HasLineOfSight: true } facts)
            refusal = global::GameMechanics.Map.MapTargeting.Refusal(TargetingActionType.MeleeAttack, facts,
                MapTargetName ?? "The target", reach: meleeWeapon.Reach, weaponName: meleeWeapon.Name);
        return WithCore(choices, meleeWeapon, Map, MapRangeCategory, refusal, MapOverride, BlindSpot, MapTargetName);
    }

    // === The battle map (design/BATTLE_MAP.md "Range and reach"; Map.MapTargeting) ===

    /// <summary>
    /// What the table's active scene said about the target when the attack was built (distance,
    /// range value, line of sight, suggested cover), or null without a map (then nothing below is set
    /// and the attack is as it was before maps).
    /// </summary>
    public global::GameMechanics.Map.MapTargetFacts? Map { get; init; }

    // Stage 19: the facts the attack's map defaults were filled in from (WithMap), kept when a melee attack's facts are
    // read again at lock-in (WithMeleeFacts) and when it resolves (AtResolution), so a value the map filled in is still
    // told from one set by hand. Null: Map is those facts. Internal: the server's own record
    internal global::GameMechanics.Map.MapTargetFacts? MapAsBuilt { get; init; }

    /// <summary>The facts the attack's map defaults were filled in from (stage 19; <see cref="Map"/> unless read again since).</summary>
    internal global::GameMechanics.Map.MapTargetFacts? MapFilledFrom => MapAsBuilt ?? Map;

    /// <summary>The ranged weapon's range category at the map's distance (OutOfRange beyond its
    /// Extreme range); null for other attacks or without a map. <see cref="Range"/> starts from it
    /// and the attacker can change it.</summary>
    public RangeCategory? MapRangeCategory { get; init; }

    /// <summary>Why the map refuses this attack (no line of sight, out of range, out of reach), or null.</summary>
    public string? MapRefusal { get; init; }

    /// <summary>The GM allowed the attack although the map refuses it (the map can be wrong).</summary>
    public bool MapOverride { get; init; }

    /// <summary>The map refuses the attack and the GM hasn't allowed it: it isn't started.</summary>
    public bool IsRefusedByMap => MapRefusal != null && !MapOverride;

    /// <summary>The target's name as the map's refusals name it (set with the facts, <see cref="WithMap"/>), so a
    /// weapon switched on the panel is checked again with the same words; null without a map.</summary>
    public string? MapTargetName { get; init; }

    /// <summary>
    /// A ranged attack's weapon's four range values (set with the weapon, <see cref="AttackOptions.BuildRanged"/>), so
    /// the range category can be worked out again from the distance when the exchange resolves (stage 19); null for
    /// other attacks.
    /// </summary>
    public WeaponRanges? RangeValues { get; init; }

    /// <summary>
    /// Stage 19: what the map changed on the attacker's side when the exchange resolved ("Alia moved: -2 AV"), for the
    /// attack's breakdown; empty when nothing did (set only by <see cref="AtResolution"/>).
    /// </summary>
    public IReadOnlyList<string> MapChangesToAttack { get; init; } = [];

    /// <summary>
    /// Stage 19: what the map changed on the defender's TV when the exchange resolved ("Bram moved: +2 TV", "now at Long
    /// range (TV 10)", "cover now half (Goblin in the way)"), for the defense's breakdown; empty when nothing did.
    /// </summary>
    public IReadOnlyList<string> MapChangesToDefense { get; init; } = [];

    /// <summary>
    /// The attack as it resolves (stage 19, <see cref="global::GameMechanics.Map.MapResolution"/>): with the map's facts
    /// taken again (<paramref name="facts"/>, the range category from them, the refusal, which only a GM's allowance lets
    /// through), the range and moving it resolves with, and what changed.
    /// </summary>
    public TargetingAttackerData AtResolution(global::GameMechanics.Map.MapTargetFacts facts, RangeCategory? mapRange, string? refusal,
        RangeCategory? range, bool isMoving, IReadOnlyList<string> attackChanges, IReadOnlyList<string> defenseChanges) =>
        WithCore(CurrentChoices(range, isMoving), null, facts, mapRange, refusal, MapOverride, BlindSpot, MapTargetName,
            attackChanges, defenseChanges);

    /// <summary>
    /// A copy with the map's facts for the target. With <paramref name="fillRange"/>, a ranged
    /// attack's <see cref="Range"/> becomes the map's category (Extreme when the map says it's beyond:
    /// only the GM can let that attack go ahead). With <paramref name="fillMoving"/>, a ranged
    /// attack by an attacker whose token has moved this round
    /// (<see cref="global::GameMechanics.Map.MapTargetFacts.AttackerMoving"/>, stage 8) is moving (-2 AV), a default the
    /// attacker (or the GM) can untick; a melee attack isn't (closing in and striking is ordinary
    /// melee). A medical action gets only the facts and the refusal (stage 17: a patient out of the healer's reach);
    /// <paramref name="targetName"/> is the target as the refusals name it.
    /// </summary>
    public TargetingAttackerData WithMap(global::GameMechanics.Map.MapTargetFacts facts, RangeCategory? mapRange, string? refusal,
        bool fillRange = true, bool fillMoving = true, string? targetName = null)
    {
        if (ActionType == TargetingActionType.Medical)
            return WithCore(CurrentChoices(), null, facts, null, refusal, false, BlindSpot, targetName, rebuilt: true);
        bool ranged = ActionType == TargetingActionType.RangedAttack;
        var range = fillRange && ranged && mapRange is { } category
            ? category == RangeCategory.OutOfRange ? RangeCategory.Extreme : category
            : (RangeCategory?)null;
        var moving = IsMoving || fillMoving && ranged && facts is { Known: true, AttackerMoving: true };
        var choices = CurrentChoices(range, moving);
        return WithCore(choices, null, facts, mapRange, refusal, false, BlindSpot, targetName, rebuilt: true);
    }

    /// <summary>Whether the battle map ticked "moving" on this attack (<see cref="WithMap"/>): a
    /// ranged attack by an attacker whose token has moved this round.</summary>
    public bool IsMovingFromMap => IsMoving && ActionType == TargetingActionType.RangedAttack
        && Map is { Known: true, AttackerMoving: true };

    /// <summary>
    /// A melee attack with the map's facts read again (stage 17: the tokens as they are now, at lock-in and when the
    /// weapon is switched on the panel): the refusal is worked out again for its weapon's reach; a GM's "allow anyway"
    /// stays. Anything else (a ranged or medical action, a blind attack at a spot) is returned as it is.
    /// </summary>
    public TargetingAttackerData WithMeleeFacts(global::GameMechanics.Map.MapTargetFacts facts)
    {
        if (ActionType != TargetingActionType.MeleeAttack || FiredBlind)
            return this;
        var refusal = global::GameMechanics.Map.MapTargeting.Refusal(TargetingActionType.MeleeAttack, facts,
            MapTargetName ?? "The target", reach: Reach, weaponName: WeaponName);
        return WithCore(CurrentChoices(), null, facts, MapRangeCategory, refusal, MapOverride, BlindSpot, MapTargetName);
    }

    /// <summary>A copy the GM allowed although the map refuses it.</summary>
    public TargetingAttackerData AllowedByGm() =>
        WithCore(CurrentChoices(), null, Map, MapRangeCategory, MapRefusal, true, BlindSpot, MapTargetName);

    /// <summary>
    /// Firing blind (stage 16, design/BATTLE_MAP.md "Light in the rules"): the spot on the active scene (squares) the
    /// attacker aimed at without seeing what is there (a last-seen marker, a point on the map); null for an ordinary
    /// attack. The defender is whoever's token holds it (<see cref="global::GameMechanics.Map.MapQueries.PlanBlindAttackAsync"/>);
    /// a ranged attack is at +4 TV, a melee one +2 (<see cref="global::GameMechanics.Map.MapTargeting.SuggestedLight"/>).
    /// </summary>
    public global::GameMechanics.Map.MapPoint? BlindSpot { get; init; }

    /// <summary>Whether the attack is made blind at a spot (<see cref="BlindSpot"/>).</summary>
    public bool FiredBlind => BlindSpot != null;

    /// <summary>A copy aimed blind at <paramref name="spot"/> (squares); build it with the map's facts to the spot first.</summary>
    public TargetingAttackerData AimedBlindAt(global::GameMechanics.Map.MapPoint spot) =>
        WithCore(CurrentChoices(), null, Map, MapRangeCategory, MapRefusal, MapOverride, spot, MapTargetName);

    private AttackChoices CurrentChoices(RangeCategory? range = null, bool? isMoving = null) => new()
    {
        IsMoving = isMoving ?? IsMoving,
        CostType = ActionCostType,
        APBoost = APBoost,
        FATBoost = FATBoost,
        CalledShotLocation = CalledShotLocation,
        UsePhysicality = UsePhysicality,
        Range = range ?? Range,
        FireMode = FireMode,
        AimBonus = AimBonus
    };

    private TargetingAttackerData WithCore(AttackChoices choices, MeleeWeaponInfo? meleeWeapon,
        global::GameMechanics.Map.MapTargetFacts? map, RangeCategory? mapRange, string? mapRefusal, bool mapOverride,
        global::GameMechanics.Map.MapPoint? blindSpot, string? mapTargetName,
        IReadOnlyList<string>? attackChanges = null, IReadOnlyList<string>? defenseChanges = null, bool rebuilt = false)
    {
        bool melee = ActionType == TargetingActionType.MeleeAttack;
        bool ranged = ActionType == TargetingActionType.RangedAttack;
        var w = melee ? meleeWeapon : null;

        return new TargetingAttackerData
        {
            ActionType = ActionType,
            SkillId = w != null ? w.SkillId : SkillId,
            SkillName = w != null ? w.SkillName : SkillName,
            SkillAS = w != null ? w.SkillAS : SkillAS,
            MedicalSvBonus = MedicalSvBonus,
            TreatmentRounds = TreatmentRounds,
            WeaponAVModifier = w != null ? w.WeaponAVModifier : WeaponAVModifier,
            WeaponSVModifier = w != null ? w.WeaponSVModifier : WeaponSVModifier,
            WeaponDamageClass = w != null ? w.WeaponDamageClass : WeaponDamageClass,
            WeaponName = w != null ? w.Name : WeaponName,
            DamageType = w != null ? DamageTypeNames.Parse(w.DamageType) : DamageType,
            WeaponDamageModifiers = w != null ? w.WeaponDamageModifiers : WeaponDamageModifiers,
            WeaponTemplateId = w != null ? w.TemplateId : WeaponTemplateId,
            IsMoving = choices.IsMoving,
            ActionCostType = choices.CostType,
            APBoost = choices.APBoost,
            FATBoost = choices.FATBoost,
            IsCalledShot = choices.CalledShotLocation.HasValue,
            CalledShotLocation = choices.CalledShotLocation,
            UsePhysicality = melee && (choices.UsePhysicality ?? UsePhysicality),
            PhysicalityAS = PhysicalityAS,
            MultipleActionPenalty = MultipleActionPenalty,
            Range = ranged ? choices.Range ?? Range ?? RangeCategory.Medium : null,
            FireMode = ranged ? choices.FireMode ?? FireMode ?? DefaultFireMode : null,
            BurstSize = BurstSize,
            SuppressiveRounds = SuppressiveRounds,
            AimBonus = choices.AimBonus,
            IsAOE = IsAOE,
            BlastRadius = BlastRadius,
            IsDodgeable = IsDodgeable,
            CurrentLoadedAmmo = CurrentLoadedAmmo,
            AmmoDamageModifier = AmmoDamageModifier,

            AttackerCharacterId = AttackerCharacterId,
            AvailableWeapons = AvailableWeapons,
            CarriedOnHitGrants = CarriedOnHitGrants,
            PowerAttack = PowerAttack,
            MeleeWeaponItemId = melee ? (w != null ? w.ItemId : MeleeWeaponItemId) : null,
            Reach = melee && w != null ? Combat.MeleeReach.Clamp(w.Reach) : Reach,
            WeaponItemId = WeaponItemId,
            SupportsSingle = SupportsSingle,
            SupportsBurst = SupportsBurst,
            SupportsSuppression = SupportsSuppression,
            Map = map,
            MapAsBuilt = rebuilt ? null : MapFilledFrom,
            MapRangeCategory = mapRange,
            MapRefusal = mapRefusal,
            MapOverride = mapOverride,
            MapTargetName = mapTargetName,
            BlindSpot = blindSpot,
            MapEffects = MapEffects,
            RangeValues = RangeValues,
            MapChangesToAttack = attackChanges ?? [],
            MapChangesToDefense = defenseChanges ?? []
        };
    }

    /// <summary>
    /// A ranged attack's battle map effects (stage 11: the shot and impact names, color, blast
    /// radius) from its weapon and the round loaded when the attack was built; null for other
    /// attacks, or one built without them (they are then looked up when it resolves).
    /// </summary>
    public global::GameMechanics.Map.MapShotEffects? MapEffects { get; init; }
}

/// <summary>
/// What an attacker decides about an attack, apart from the weapon: movement, cost,
/// boosts, called shot, and for ranged attacks the range and fire mode.
/// </summary>
public sealed class AttackChoices
{
    /// <summary>Attacker is moving (-2 AV).</summary>
    public bool IsMoving { get; init; }

    /// <summary>
    /// The attacker didn't say whether it is moving, so the battle map may tick it for a ranged
    /// attack (its token moved this round; <see cref="TargetingAttackerData.WithMap"/>). False when
    /// <see cref="IsMoving"/> was given, either way (an NPC agent's explicit <c>moving: false</c> wins).
    /// </summary>
    public bool MovingFromMap { get; init; } = true;

    /// <summary>How the base cost is paid: 1 AP + 1 FAT, or 2 AP.</summary>
    public ActionCostType CostType { get; init; } = ActionCostType.OneAPOneFat;

    /// <summary>AP spent to boost AV (+1 AV each).</summary>
    public int APBoost { get; init; }

    /// <summary>FAT spent to boost AV (+1 AV each).</summary>
    public int FATBoost { get; init; }

    /// <summary>Location of a called shot (-2 AV), or null for none.</summary>
    public HitLocation? CalledShotLocation { get; init; }

    /// <summary>Melee only: make the Physicality damage-bonus check. Null keeps the default (on when the attacker has the skill).</summary>
    public bool? UsePhysicality { get; init; }

    /// <summary>Ranged only: range category. Null keeps the current one (medium by default).</summary>
    public RangeCategory? Range { get; init; }

    /// <summary>Ranged only: fire mode. Null keeps the current one (the weapon's first supported mode by default).</summary>
    public FireMode? FireMode { get; init; }

    /// <summary>Aim bonus from aiming actions.</summary>
    public int AimBonus { get; init; }
}

/// <summary>
/// Defender-provided data for a targeting interaction.
/// </summary>
public class TargetingDefenderData
{
    /// <summary>
    /// The defender is dead: no defense at all, the attack hits (set from the defender when
    /// they confirm, by <c>CombatService.AttachDefenderEquipmentAsync</c>).
    /// </summary>
    public bool IsDefenseless { get; set; }

    /// <summary>
    /// -1 when the defender had already acted this round and this defense is an action (costs AP),
    /// else 0. Added to an active dodge or parry TV and to a shield block roll.
    /// </summary>
    public int MultipleActionPenalty { get; set; }

    /// <summary>
    /// Type of defense being used.
    /// </summary>
    public DefenseType DefenseType { get; init; }

    /// <summary>
    /// Whether the defender is currently moving (+2 TV for ranged).
    /// </summary>
    public bool IsMoving { get; init; }

    /// <summary>
    /// Cover type (+1 half, +2 three-quarters TV).
    /// </summary>
    public CoverType Cover { get; init; } = CoverType.None;

    /// <summary>
    /// The light's TV modifier against the attack (stage 16, GAME_RULES_SPECIFICATION.md "Light and Darkness"):
    /// dim light on the target +1 (ranged), a target the attacker can't see +2 (melee), firing blind +4 (ranged).
    /// It starts at the battle map's suggestion (<see cref="global::GameMechanics.Map.MapTargeting.SuggestedLight"/>)
    /// and the defender (or the GM) can change it. Added to the TV of melee and ranged attacks alike.
    /// </summary>
    public int LightTV { get; init; }

    /// <summary>
    /// Whether the defender is prone (+2 TV for ranged).
    /// </summary>
    public bool IsProne { get; init; }

    /// <summary>
    /// Whether the defender is crouching (+2 TV for ranged).
    /// </summary>
    public bool IsCrouching { get; init; }

    /// <summary>
    /// Target size modifier for ranged attacks.
    /// </summary>
    public TargetSize Size { get; init; } = TargetSize.Normal;

    /// <summary>
    /// Action cost type for active defense (1 AP + 1 FAT or 2 AP). Only applies to active defense.
    /// </summary>
    public ActionCostType DefenseCostType { get; init; } = ActionCostType.OneAPOneFat;

    /// <summary>
    /// AP boost for active defense.
    /// </summary>
    public int APBoost { get; init; }

    /// <summary>
    /// FAT boost for active defense.
    /// </summary>
    public int FATBoost { get; init; }

    /// <summary>
    /// Defender's Dodge AS (for passive/active dodge).
    /// </summary>
    public int DodgeAS { get; init; }

    /// <summary>
    /// Defender's Parry AS (for parry defense).
    /// </summary>
    public int ParryAS { get; init; }

    /// <summary>
    /// Defender's Shield AS (for shield block).
    /// </summary>
    public int ShieldAS { get; set; }

    // === Defender equipment, filled by CombatService.AttachDefenderEquipmentAsync ===

    /// <summary>
    /// Defender's Armor skill AS, for the armor skill check (AS + 4dF+ vs TV 8).
    /// </summary>
    public int ArmorAS { get; set; }

    /// <summary>
    /// Armor the defender wears (all locations; the resolver picks what covers the hit).
    /// Empty means unarmored.
    /// </summary>
    public List<ArmorInfo> Armor { get; set; } = [];

    /// <summary>
    /// The defender's equipped shield, used when <see cref="DefenseType"/> is ShieldBlock.
    /// </summary>
    public ShieldInfo? Shield { get; set; }

    /// <summary>
    /// Whether the defender is currently in parry mode.
    /// </summary>
    public bool IsInParryMode { get; init; }

    /// <summary>
    /// The parry mode (its weapon skill, possibly "") that paying for this defense (a dodge or
    /// shield block) ended, or null when the defender wasn't in parry mode. Set by <see cref="CombatService.PayDefenseCost"/>, so a refund puts the
    /// defender back in parry mode.
    /// </summary>
    public string? ParryModeSkillName { get; set; }

    /// <summary>
    /// The AP of this active defense paid out of the AP a full-round action held (0 when none). Set by
    /// <see cref="CombatService.PayDefenseCost"/>, so a refund puts it back in the hold while the action still runs.
    /// </summary>
    public int PaidFromHeldAP { get; set; }

    /// <summary>
    /// The defender's damage class (1 = human scale). Damage from a weapon of the same
    /// class applies as rolled; each class of difference is a factor of 10.
    /// </summary>
    public int DamageClass { get; init; } = 1;

    /// <summary>
    /// Stage 19: the posture of the defender's token that <see cref="IsProne"/>/<see cref="IsCrouching"/> were filled in
    /// from when this defense was built (stage 21, <see cref="global::GameMechanics.Map.MapTargeting.DefenderPosture"/>:
    /// the token as it lay then, e.g. when the defense panel opened), or null when the map filled nothing in (melee, no
    /// map) or the builder didn't say. At resolution prone/crouching that still match it are the map's and follow the
    /// token as it lies then; any other was set by hand. The builders set it (<see cref="DefenseChoices.MapPostureBuiltFrom"/>).
    /// </summary>
    public Threa.Dal.Dto.TokenPosture? MapPostureBuiltFrom { get; init; }

    // Stage 19: what the defense's map defaults were filled in from, recorded when it is locked in
    // (ExchangePayments.LockInDefenseAsync, against an attack with the map's facts): the attack's facts then and how the
    // defender's token lay (stage 21's posture is read from the token, not the facts). At resolution a value equal to the
    // default from these is the map's and follows it; any other was set by hand. Null: not recorded (the attack's facts
    // now stand in). Internal: the server's own record, set only at lock-in
    internal global::GameMechanics.Map.MapTargetFacts? MapFactsAtLockIn { get; init; }
    internal Threa.Dal.Dto.TokenPosture? MapPosture { get; init; }

    /// <summary>
    /// Against a resisted power (stage 5b, <see cref="PowerAttackData.IsResisted"/>): the defender's AS with what it
    /// resists with, as stored when the defense was locked in (<see cref="Powers.PowerResistance"/>); its resistance roll is
    /// this + 4dF+. Set by the server at lock-in, whatever the caller sent.
    /// </summary>
    public int ResistAS { get; set; }

    /// <summary>What the defender resisted with, as it reads ("WIL", "Mental Fortitude"), set with <see cref="ResistAS"/>.</summary>
    public string? ResistName { get; set; }

    /// <summary>
    /// A <see cref="DefenseType.Power"/> defense (design/POWERS.md "Built (stage 5e)"): the instant to cast, with its
    /// action's cost and boost, how its generic points are paid and its action options (no X, pump or Drive). Null for any
    /// other defense.
    /// </summary>
    public Powers.CastRequest? Reaction { get; init; }

    /// <summary>
    /// The instant cast as this defense, set by the server when the defense is locked in
    /// (<see cref="Combat.ExchangePayments.LockInDefenseAsync"/>, <see cref="Powers.PowerCastingService.ReactAsync"/>),
    /// whatever the caller sent: its total is the defense's TV. Null until then, and for any other defense.
    /// </summary>
    public Powers.ReactionRoll? ReactionCast { get; set; }

    /// <summary>A copy with what its map defaults were filled in from (stage 19), everything else kept.</summary>
    internal TargetingDefenderData AtLockIn(global::GameMechanics.Map.MapTargetFacts? facts, Threa.Dal.Dto.TokenPosture? posture) =>
        Copy(Cover, IsMoving, LightTV, IsProne, IsCrouching, facts, posture);

    /// <summary>
    /// The defense as it resolves (stage 19, <see cref="global::GameMechanics.Map.MapResolution"/>): a copy with the
    /// cover, moving, prone/crouching and light the map gives now (each changed only where the map had filled it in);
    /// everything else, what was paid and the equipment attached at lock-in included, is kept.
    /// </summary>
    public TargetingDefenderData AtResolution(CoverType cover, bool isMoving, int lightTV, bool isProne, bool isCrouching) =>
        Copy(cover, isMoving, lightTV, isProne, isCrouching, MapFactsAtLockIn, MapPosture);

    private TargetingDefenderData Copy(CoverType cover, bool isMoving, int lightTV, bool isProne, bool isCrouching,
        global::GameMechanics.Map.MapTargetFacts? mapFacts, Threa.Dal.Dto.TokenPosture? mapPosture) => new()
    {
        IsDefenseless = IsDefenseless,
        MultipleActionPenalty = MultipleActionPenalty,
        DefenseType = DefenseType,
        IsMoving = isMoving,
        Cover = cover,
        LightTV = lightTV,
        IsProne = isProne,
        IsCrouching = isCrouching,
        MapFactsAtLockIn = mapFacts,
        MapPosture = mapPosture,
        MapPostureBuiltFrom = MapPostureBuiltFrom,
        Size = Size,
        DefenseCostType = DefenseCostType,
        APBoost = APBoost,
        FATBoost = FATBoost,
        DodgeAS = DodgeAS,
        ParryAS = ParryAS,
        ShieldAS = ShieldAS,
        ArmorAS = ArmorAS,
        Armor = Armor,
        Shield = Shield,
        IsInParryMode = IsInParryMode,
        ParryModeSkillName = ParryModeSkillName,
        PaidFromHeldAP = PaidFromHeldAP,
        DamageClass = DamageClass,
        ResistAS = ResistAS,
        ResistName = ResistName,
        Reaction = Reaction,
        ReactionCast = ReactionCast
    };
}

/// <summary>
/// One round of a ranged attack in a targeted exchange.
/// </summary>
public sealed class RangedShotResult
{
    /// <summary>The round within the attack, from 1.</summary>
    public int ShotNumber { get; init; }

    /// <summary>The TV for this round (burst: +1 more for each round after the first).</summary>
    public int TV { get; init; }

    /// <summary>AV - TV for this round (raised to 0 against a defenseless target).</summary>
    public int RV { get; init; }

    public bool IsHit => RV >= 0;

    /// <summary>Half the RV (<see cref="RangedFire.SuccessValue"/>); 0 for a miss.</summary>
    public int SuccessValue { get; init; }

    public HitLocation HitLocation { get; init; }
    public int FATDamage { get; init; }
    public int VITDamage { get; init; }
    public int WoundCount { get; init; }
    public bool FullyAbsorbed { get; init; }
}

/// <summary>
/// Result data from attack resolution.
/// </summary>
public class TargetingResolutionData
{
    /// <summary>
    /// The attacker's final AV (roll + modifiers).
    /// </summary>
    public int AttackerAV { get; init; }

    /// <summary>
    /// The defender's TV.
    /// </summary>
    public int DefenderTV { get; init; }

    /// <summary>
    /// The raw dice roll result.
    /// </summary>
    public int DiceRoll { get; init; }

    /// <summary>
    /// The success value: AV - TV for melee and medical; for a ranged hit, half the RV
    /// (<see cref="RangedFire.SuccessValue"/>) of the first round. The weapon's and ammo's SV
    /// modifiers are added in damage resolution.
    /// </summary>
    public int SuccessValue { get; init; }

    /// <summary>
    /// Whether the attack hit.
    /// </summary>
    public bool IsHit { get; init; }

    /// <summary>
    /// Hit location determined.
    /// </summary>
    public HitLocation HitLocation { get; init; }

    /// <summary>
    /// Final damage class applied.
    /// </summary>
    public int DamageClass { get; init; }

    /// <summary>
    /// FAT damage dealt, after shield and armor, in the defender's damage class.
    /// </summary>
    public int FATDamage { get; init; }

    /// <summary>
    /// VIT damage dealt, after shield and armor, in the defender's damage class.
    /// </summary>
    public int VITDamage { get; init; }

    /// <summary>
    /// Wounds dealt: at <see cref="HitLocation"/>, or, for a ranged attack, the total over
    /// <see cref="Shots"/> (each round's at its own location).
    /// </summary>
    public int WoundCount { get; init; }

    /// <summary>
    /// A ranged attack's rounds, one per round fired at the defender (several for a burst), each
    /// with its own TV, RV, SV, location and damage. Empty for melee and medical.
    /// <see cref="FATDamage"/>, <see cref="VITDamage"/>, <see cref="WoundCount"/> and
    /// <see cref="DamageByType"/> are the totals over the rounds that hit;
    /// <see cref="HitLocation"/> is the first hitting round's.
    /// </summary>
    public List<RangedShotResult> Shots { get; init; } = [];

    /// <summary>
    /// Shield block roll (Shield AS + 4dF+ + boosts - 8), or null when no block was attempted.
    /// </summary>
    public int? ShieldBlockRV { get; init; }

    /// <summary>
    /// Whether the shield block succeeded (RV ≥ 0), so the shield absorbed first.
    /// </summary>
    public bool ShieldBlockSucceeded { get; init; }

    /// <summary>
    /// Damage resolution for each damage type the hit dealt (incoming SV, absorption,
    /// dice), in the attack's damage class. Empty for a miss.
    /// </summary>
    public List<DamageResolutionResult> DamageByType { get; init; } = [];

    /// <summary>
    /// Shield and armor absorption, in order, across all damage types. Each record's
    /// DurabilityLost is what applying the hit takes off that item.
    /// </summary>
    public IReadOnlyList<AbsorptionRecord> AbsorptionSteps =>
        DamageByType.SelectMany(r => r.AbsorptionSteps).ToList();

    /// <summary>
    /// The locations hit: <see cref="HitLocation"/>, or each location a burst's rounds hit
    /// (e.g. "LeftArm, RightLeg").
    /// </summary>
    public string HitLocationsText => Shots.Count(s => s.IsHit) > 1
        ? string.Join(", ", Shots.Where(s => s.IsHit).Select(s => s.HitLocation).Distinct())
        : HitLocation.ToString();

    /// <summary>
    /// The wounds dealt and where, e.g. "2 wound(s) to LeftArm" or, for a burst,
    /// "1 wound(s) to LeftArm, 1 wound(s) to RightLeg". Empty when there are none.
    /// </summary>
    public string DescribeWounds()
    {
        if (WoundCount <= 0)
            return string.Empty;
        var byLocation = Shots.Count > 0
            ? Shots.Where(s => s.IsHit && s.WoundCount > 0)
                .GroupBy(s => s.HitLocation)
                .Select(g => (Location: g.Key, Count: g.Sum(s => s.WoundCount)))
                .ToList()
            : [(HitLocation, WoundCount)];
        return string.Join(", ", byLocation.Select(w => $"{w.Count} wound(s) to {w.Location}"));
    }

    /// <summary>
    /// Whether shield/armor stopped all damage.
    /// </summary>
    public bool FullyAbsorbed { get; init; }

    /// <summary>
    /// Human-readable damage resolution (absorption, dice, FAT/VIT/wounds).
    /// </summary>
    public string? DamageSummary { get; init; }

    /// <summary>
    /// Narrative description for attacker.
    /// </summary>
    public string AttackerNarrative { get; init; } = string.Empty;

    /// <summary>
    /// Detailed breakdown for defender.
    /// </summary>
    public string DefenderDetails { get; init; } = string.Empty;

    /// <summary>
    /// Breakdown of attack calculation.
    /// </summary>
    public string AttackBreakdown { get; init; } = string.Empty;

    /// <summary>
    /// Breakdown of defense calculation.
    /// </summary>
    public string DefenseBreakdown { get; init; } = string.Empty;

    /// <summary>
    /// Stage 19 (design/BATTLE_MAP.md "Map facts at resolution"): what the battle map changed when the exchange resolved,
    /// one line each ("Bram moved: +2 TV", "now at Long range (TV 10)", "cover now half (Goblin in the way)"); empty when
    /// nothing did. Also in <see cref="AttackBreakdown"/> and <see cref="DefenseBreakdown"/>.
    /// </summary>
    public List<string> MapChanges { get; init; } = [];

    // === Physicality damage-bonus check (melee hits only) ===

    /// <summary>
    /// Result Value of the Physicality check (Physicality AS + 4dF+ - 8),
    /// or null when no check was made (miss, or physicality not used).
    /// </summary>
    public int? PhysicalityRV { get; init; }

    /// <summary>
    /// SV bonus from the Physicality check (already included in SuccessValue and damage).
    /// </summary>
    public int PhysicalitySVBonus { get; init; }

    /// <summary>
    /// AV penalty the attacker suffers from a poor Physicality check (negative value, 0 if none).
    /// </summary>
    public int PhysicalityAVPenalty { get; init; }

    /// <summary>
    /// Number of rounds the attacker's Physicality AV penalty lasts.
    /// </summary>
    public int PhysicalityPenaltyRounds { get; init; }

    /// <summary>
    /// Description of the Physicality check outcome (from the RVS chart).
    /// </summary>
    public string? PhysicalityDescription { get; init; }

    // === Ranged ammo tracking ===

    /// <summary>
    /// CharacterItem ID of the weapon used (ranged attacks only).
    /// </summary>
    public Guid WeaponItemId { get; init; }

    /// <summary>
    /// Number of rounds consumed by this attack.
    /// </summary>
    public int AmmoConsumed { get; init; }

    /// <summary>
    /// Rounds remaining in the weapon after this attack.
    /// </summary>
    public int AmmoRemaining { get; init; }
}

/// <summary>
/// Base class for targeting messages.
/// </summary>
public abstract class TargetingMessageBase
{
    /// <summary>
    /// Unique identifier for this message.
    /// </summary>
    public Guid MessageId { get; init; } = Guid.NewGuid();

    /// <summary>
    /// Unique identifier for this targeting interaction.
    /// </summary>
    public Guid InteractionId { get; init; }

    /// <summary>
    /// The table where this interaction is happening.
    /// </summary>
    public Guid TableId { get; init; }

    /// <summary>
    /// When the message was created.
    /// </summary>
    public DateTime Timestamp { get; init; } = DateTime.UtcNow;
}

/// <summary>
/// Message sent when attacker initiates targeting.
/// </summary>
public class TargetingRequestMessage : TargetingMessageBase
{
    /// <summary>
    /// ID of the attacking character.
    /// </summary>
    public int AttackerId { get; init; }

    /// <summary>
    /// Name of the attacking character (for display).
    /// </summary>
    public string AttackerName { get; init; } = string.Empty;

    /// <summary>
    /// ID of the defending character.
    /// </summary>
    public int DefenderId { get; init; }

    /// <summary>
    /// Name of the defending character (for display).
    /// </summary>
    public string DefenderName { get; init; } = string.Empty;

    /// <summary>
    /// Initial attacker data.
    /// </summary>
    public TargetingAttackerData AttackerData { get; init; } = new();
}

/// <summary>
/// Message sent when defender responds to targeting request.
/// </summary>
public class TargetingResponseMessage : TargetingMessageBase
{
    /// <summary>
    /// Whether the defender acknowledged the request.
    /// </summary>
    public bool Acknowledged { get; init; }

    /// <summary>
    /// Whether the defender is busy (already in another interaction).
    /// </summary>
    public bool IsBusy { get; init; }

    /// <summary>
    /// Position in queue if busy (0 = next up).
    /// </summary>
    public int QueuePosition { get; init; }
}

/// <summary>
/// Message sent when either party updates their data.
/// </summary>
public class TargetingUpdateMessage : TargetingMessageBase
{
    /// <summary>
    /// Whether this update is from the attacker (true) or defender (false).
    /// </summary>
    public bool IsFromAttacker { get; init; }

    /// <summary>
    /// Updated attacker data (if from attacker).
    /// </summary>
    public TargetingAttackerData? AttackerData { get; init; }

    /// <summary>
    /// Updated defender data (if from defender).
    /// </summary>
    public TargetingDefenderData? DefenderData { get; init; }

    /// <summary>
    /// Whether the party has confirmed their settings.
    /// </summary>
    public bool IsConfirmed { get; init; }
}

/// <summary>
/// Message sent when targeting is resolved with results.
/// </summary>
public class TargetingResultMessage : TargetingMessageBase
{
    /// <summary>
    /// ID of the attacking character.
    /// </summary>
    public int AttackerId { get; init; }

    /// <summary>
    /// ID of the defending character.
    /// </summary>
    public int DefenderId { get; init; }

    /// <summary>
    /// The resolution data.
    /// </summary>
    public TargetingResolutionData Resolution { get; init; } = new();

    /// <summary>
    /// Whether defender has accepted the damage.
    /// </summary>
    public bool DamageAccepted { get; init; }
}

/// <summary>
/// Message sent when attacker cancels targeting.
/// </summary>
public class TargetingCancelledMessage : TargetingMessageBase
{
    /// <summary>
    /// ID of the attacking character who cancelled.
    /// </summary>
    public int AttackerId { get; init; }

    /// <summary>
    /// ID of the defending character.
    /// </summary>
    public int DefenderId { get; init; }

    /// <summary>
    /// Reason for cancellation (optional).
    /// </summary>
    public string? Reason { get; init; }
}
