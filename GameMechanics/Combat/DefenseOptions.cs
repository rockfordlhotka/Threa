using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using GameMechanics.Effects.Behaviors;
using GameMechanics.Items;
using GameMechanics.Messaging;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Combat;

/// <summary>
/// How a character can defend against an attack: passive, dodge, parry (melee only) and
/// shield block, with what each needs and what the character can afford. Builds the
/// <see cref="TargetingDefenderData"/> for a defense, so the targeting panel and NPC
/// agents defend with the same data. See COMBAT_SYSTEM.md "Defense Options".
/// </summary>
public sealed class DefenseOptions
{
    /// <summary>Defense options for nobody: passive defense at Dodge AS 0.</summary>
    public static DefenseOptions None { get; } = new();

    private DefenseOptions() { }

    /// <summary>Dodge AS, for passive defense (TV = AS - 1) and active dodge.</summary>
    public int DodgeAS { get; private init; }

    /// <summary>The defender's multiple-action penalty now (0 or -1), for a defense that is an action.</summary>
    public int MultipleActionPenalty { get; private init; }

    /// <summary>The melee weapon used to parry, or null with none equipped.</summary>
    public string? ParryWeaponName { get; private init; }

    /// <summary>The parry weapon's skill.</summary>
    public string? ParrySkillName { get; private init; }

    /// <summary>AS of the parry weapon's skill (0 without a parry weapon).</summary>
    public int ParryAS { get; private init; }

    /// <summary>In parry mode, parries are free.</summary>
    public bool IsInParryMode { get; private init; }

    /// <summary>The defender's combat stance.</summary>
    public CombatStance Stance { get; private init; }

    /// <summary>The equipped shield, or null.</summary>
    public string? ShieldName { get; private init; }

    /// <summary>Shield skill AS, for the shield block roll (vs TV 8).</summary>
    public int ShieldAS { get; private init; }

    /// <summary>The defender's damage class (1 = human scale).</summary>
    public int DamageClass { get; private init; } = 1;

    /// <summary>
    /// The defender's size (stage 20, design/BATTLE_MAP.md "Built (stage 20)"): its species' size
    /// (<see cref="CharacterEdit.SpeciesSize"/>), the target size TV modifier against a ranged attack (Tiny +2,
    /// Small +1, Large -1, Huge -2). The defense starts at it, with a map or without; <see cref="DefenseChoices.Size"/>
    /// changes it.
    /// </summary>
    public TargetSize Size { get; private init; } = TargetSize.Normal;

    /// <summary>AP the defender has for a defense (with what a full-round action holds this round).</summary>
    public int AvailableAP { get; private init; }

    /// <summary>FAT the defender has.</summary>
    public int AvailableFAT { get; private init; }

    /// <summary>Whether the defender is passed out (passive defense only).</summary>
    public bool IsPassedOut { get; private init; }

    /// <summary>Whether the defender can act at all (<see cref="CharacterEdit.CanAct"/>: not passed out,
    /// FAT above 0, VIT above 1). If not, passive defense only.</summary>
    public bool CanAct { get; private init; } = true;

    /// <summary>
    /// The defender can't see the attacker (stage 16, GAME_RULES_SPECIFICATION.md "Unseen Targets and Attackers":
    /// "you can't defend against what you don't see coming"): passive defense only. Set from the map facts from
    /// the defender's side (<see cref="Map.MapQueries.AttackerUnseenAsync"/>) with <see cref="AgainstUnseenAttacker"/>.
    /// </summary>
    public bool AttackerUnseen { get; private set; }

    /// <summary>These options against an attacker the defender doesn't see (<paramref name="unseen"/>): passive only.</summary>
    public DefenseOptions AgainstUnseenAttacker(bool unseen = true)
    {
        if (unseen == AttackerUnseen)
            return this;
        var copy = (DefenseOptions)MemberwiseClone();
        copy.AttackerUnseen = unseen;
        return copy;
    }

    /// <summary>Why only passive defense is offered because of the attacker (null when it isn't).</summary>
    public const string UnseenAttackerReason = "You can't see the attacker: passive defense only.";

    /// <summary>
    /// One instant the defender can cast as the defense: its skill's id and name, the mana it asks of any one
    /// school (decision 51, <c>mana:any</c>; 0 without), and what each school would pay in total if it paid those
    /// points - its own named cost among them (<see cref="Powers.AnySchoolPayment"/>) - for the defense panel's
    /// any-school choice. The reaction is cast without a generic payment, so the points are none here.
    /// </summary>
    public sealed record ReactionOption(string SkillId, string Name, int AnyMana,
        Powers.AnySchoolPayment? Payment = null);

    /// <summary>
    /// The instants the defender can cast as the defense (design/POWERS.md "Built (stage 5e)": an instant with a roll,
    /// <see cref="Powers.PowerReactions.Instants"/>); whether one can be paid for now (its pools and
    /// components besides the action) is checked when it is locked in.
    /// </summary>
    public IReadOnlyList<ReactionOption> Reactions { get; private init; } = [];

    /// <summary>
    /// The defender's school pools (decision 51): the schools whose mana can pay an instant's any-one-school points,
    /// for the defense panel's choice.
    /// </summary>
    public IReadOnlyList<GameMechanics.PoolState> ReactionPools { get; private init; } = [];

    /// <summary>Whether the defender can cast an instant as the defense: one to cast, and the action's cost.</summary>
    public bool CanCastDefense => Reactions.Count > 0 && CanAct && ((FreeAP >= 1 && AvailableFAT >= 1) || FreeAP >= 2);

    /// <summary>AP the defender has for a cast: <see cref="AvailableAP"/> without what a full-round action holds (a cast
    /// is paid as any action, never from the hold).</summary>
    public int FreeAP { get; private init; }

    /// <summary>Whether a parry weapon is equipped.</summary>
    public bool HasParryWeapon => ParryWeaponName != null;

    /// <summary>Whether a shield is equipped.</summary>
    public bool HasShield => ShieldName != null;

    /// <summary>
    /// Whether the defender can pay for an active defense: 1 AP + 1 FAT, or 2 AP.
    /// </summary>
    public bool CanActiveDefense =>
        CanAct && ((AvailableAP >= 1 && AvailableFAT >= 1) || AvailableAP >= 2);

    /// <summary>
    /// Whether the defender can parry: a parry weapon and either parry mode (free)
    /// or the cost of an active defense.
    /// </summary>
    public bool CanParry => HasParryWeapon && CanAct && (IsInParryMode || CanActiveDefense);

    /// <summary>Whether the defender can block with a shield.</summary>
    public bool CanShieldBlock => HasShield && CanActiveDefense;

    /// <summary>Most AP left for boosts and cost after reserving 1 AP for the defense.</summary>
    public int MaxAPBoost => Math.Max(0, AvailableAP - 1);

    /// <summary>Most FAT left for boosts and cost after reserving 1 FAT for the defense.</summary>
    public int MaxFATBoost => Math.Max(0, AvailableFAT - 1);

    /// <summary>
    /// The defense options of a character, from their equipped items.
    /// </summary>
    /// <param name="character">The defender.</param>
    /// <param name="equippedItems">
    /// Equipped items with templates; defaults to <see cref="CharacterEdit.GetEquippedItems"/>.
    /// </param>
    /// <param name="skillDefinitions">
    /// Skill definitions, so a skill the character hasn't learned (the parry weapon's,
    /// Shield) is used at level 0 (AS = attribute - 5); defaults to the ones the character was
    /// fetched with (<see cref="CharacterEdit.SkillDefinitions"/>).
    /// </param>
    public static DefenseOptions For(
        CharacterEdit character,
        IEnumerable<EquippedItemInfo>? equippedItems = null,
        IEnumerable<Skill>? skillDefinitions = null)
    {
        var equipped = (equippedItems ?? character.GetEquippedItems() ?? []).ToList();
        var skills = skillDefinitions?.ToList();

        // Parry with a melee weapon in hand: main hand first (two-handed weapons are stored there), then off hand, implants.
        // Shields don't parry; they block.
        var parryWeapon = WeaponSelector.GetMeleeWeapons(equipped)
            .OrderBy(i => ParrySlotOrder(i.Item.EquippedSlot))
            .FirstOrDefault();
        var parrySkill = parryWeapon != null ? SkillLookup.Resolve(character, parryWeapon.Template.RelatedSkill, skills) : null;
        var shield = equipped.FirstOrDefault(i => i.Template.ItemType == ItemType.Shield);

        return new DefenseOptions
        {
            DodgeAS = SkillLookup.Resolve(character, "Dodge", skills)?.AbilityScore ?? 0,
            ParryWeaponName = parryWeapon == null ? null : parryWeapon.Item.CustomName ?? parryWeapon.Template.Name,
            ParrySkillName = parrySkill?.Name ?? parryWeapon?.Template.RelatedSkill,
            ParryAS = parrySkill?.AbilityScore ?? 0,
            IsInParryMode = CombatStanceBehavior.IsInParryMode(character),
            Stance = CombatStanceBehavior.GetStance(character),
            ShieldName = shield == null ? null : shield.Item.CustomName ?? shield.Template.Name,
            ShieldAS = SkillLookup.Resolve(character, CombatService.ShieldSkillName, skills)?.AbilityScore ?? 0,
            DamageClass = Math.Max(1, character.DamageClass),
            Size = character.SpeciesSize,
            // An active defense may be paid from the AP a full-round action holds this round (it spoils
            // the action: CombatService.CanPayActiveDefense); free parries come only from parry mode,
            // which a full-round action ended
            AvailableAP = character.ActionPoints.Available
                + (FullRoundActions.Current(character) is { IsFirstRound: true } ? character.ActionPoints.Locked : 0),
            FreeAP = character.ActionPoints.Available,
            AvailableFAT = character.Fatigue.Value,
            MultipleActionPenalty = ActionAbilityScore.MultipleActionPenalty(character),
            IsPassedOut = character.IsPassedOut,
            CanAct = character.CanAct,
            Reactions = Powers.PowerReactions.Instants(character)
                .Select(p => new ReactionOption(p.Skill.Id, p.Name, Powers.PowerCasting.AnyManaAmount(p.Power),
                    Powers.AnySchoolPayment.For(p.Power, new Powers.CastRequest()))).ToList(),
            ReactionPools = character.Pools.Where(p => p.SchoolId != null).ToList()
        };
    }

    /// <summary>
    /// Loads the character's equipped items and the skill definitions and builds their defense options.
    /// </summary>
    public static async Task<DefenseOptions> ForCharacterAsync(CharacterEdit character, ICharacterItemDal itemDal, ISkillDal skillDal)
    {
        // In use: equipped, and what's socketed in them (a gem's bonus counts on the defense too)
        var equipped = Items.ItemSockets.InUse(await itemDal.GetCharacterItemsAsync(character.Id));
        // As in AttackOptions: a character built in memory needs its items for item bonuses in its AS
        if (character.GetEquippedItems() == null)
            character.SetEquippedItems(equipped);
        var skills = await skillDal.GetAllSkillsAsync();
        return For(character, equipped.Where(i => i.Template != null).Select(i => new EquippedItemInfo(i, i.Template!)), skills);
    }

    /// <summary>
    /// The defense the defender's stance picks against an attack of <paramref name="attackType"/>
    /// (parry mode: Parry; Dodge Focus: Dodge; Block with Shield: ShieldBlock), or null when the
    /// stance picks none or that defense isn't available now.
    /// </summary>
    public DefenseType? PreferredDefense(TargetingActionType attackType)
    {
        DefenseType? preferred = Stance switch
        {
            CombatStance.ParryMode => DefenseType.Parry,
            CombatStance.DodgeFocus => DefenseType.Dodge,
            CombatStance.BlockWithShield => DefenseType.ShieldBlock,
            _ => null
        };
        return preferred is { } d && GetAvailable(attackType).Contains(d) ? d : null;
    }

    /// <summary>
    /// The defenses the character can use now against an attack. Parry only works
    /// against melee attacks.
    /// </summary>
    public IReadOnlyList<DefenseType> GetAvailable(TargetingActionType attackType)
    {
        var result = new List<DefenseType> { DefenseType.Passive };
        // Stage 16: against an attacker it can't see, the defender defends passively
        if (attackType == TargetingActionType.Medical || AttackerUnseen)
            return result;
        if (CanActiveDefense)
            result.Add(DefenseType.Dodge);
        if (attackType == TargetingActionType.MeleeAttack && CanParry)
            result.Add(DefenseType.Parry);
        if (CanShieldBlock)
            result.Add(DefenseType.ShieldBlock);
        if (CanCastDefense)
            result.Add(DefenseType.Power);
        return result;
    }

    /// <summary>
    /// Why the choices can't be used against an attack of <paramref name="attackType"/>,
    /// or null when they can: the defense must be available and the defender must be able
    /// to pay its cost and boosts.
    /// </summary>
    public string? Validate(DefenseChoices choices, TargetingActionType attackType)
    {
        if (!GetAvailable(attackType).Contains(choices.DefenseType))
        {
            return choices.DefenseType switch
            {
                _ when AttackerUnseen && attackType != TargetingActionType.Medical => UnseenAttackerReason,
                DefenseType.Parry when attackType != TargetingActionType.MeleeAttack => "Parry only works against melee attacks.",
                DefenseType.Parry when !HasParryWeapon => "Parry needs a melee weapon equipped.",
                DefenseType.ShieldBlock when !HasShield => "Shield block needs a shield equipped.",
                DefenseType.Power when Reactions.Count == 0 => "No instant to cast as the defense.",
                _ when !CanAct => $"{choices.DefenseType} defense is not available: the defender can't act (passed out, FAT 0 or VIT 1); passive defense only.",
                _ => $"{choices.DefenseType} defense is not available: not enough AP/FAT."
            };
        }

        if (choices.APBoost < 0 || choices.FATBoost < 0)
            return "Boosts can't be negative.";
        if (choices.LightTV is < 0 or > MaxLightTV)
            return $"The light's TV modifier must be 0 to {MaxLightTV}.";

        // Stage 5e: an instant cast as the defense is paid as its cast (its boost is the cast's), checked when locked in
        if (choices.DefenseType == DefenseType.Power)
        {
            if (choices.Reaction is not { } reaction || !Reactions.Any(r => r.SkillId == reaction.SkillId))
                return "Pick the instant to cast as the defense.";
            if (choices.APBoost > 0 || choices.FATBoost > 0)
                return "An instant cast as the defense is boosted as a cast, not as a defense.";
            if (!Powers.PowerCasting.BoostMatchesCost(reaction))
                return "The cast's boost doesn't match what its action pays.";
            if (reaction.Cost.AP > FreeAP || reaction.Cost.FAT > AvailableFAT)
                return $"The cast costs {reaction.Cost.AP} AP + {reaction.Cost.FAT} FAT; the defender has {FreeAP} AP and {AvailableFAT} FAT.";
            return null;
        }

        var cost = CombatService.GetDefenseCost(Build(choices));
        if (cost is null)
            return choices.APBoost > 0 || choices.FATBoost > 0 ? "Passive defense can't be boosted." : null;
        if (cost.Value.AP > AvailableAP || cost.Value.FAT > AvailableFAT)
            return $"The defense costs {cost.Value.AP} AP + {cost.Value.FAT} FAT; the defender has {AvailableAP} AP and {AvailableFAT} FAT.";
        return null;
    }

    /// <summary>
    /// The defender data for these choices. Does not check that the defense is
    /// available; see <see cref="Validate"/>. Armor and shield are attached later by
    /// <see cref="CombatService.AttachDefenderEquipmentAsync"/>.
    /// </summary>
    public TargetingDefenderData Build(DefenseChoices choices)
    {
        bool passive = choices.DefenseType == DefenseType.Passive;
        var data = new TargetingDefenderData
        {
            DefenseType = choices.DefenseType,
            IsMoving = choices.IsMoving,
            IsProne = choices.IsProne,
            IsCrouching = choices.IsCrouching,
            MapPostureBuiltFrom = choices.MapPostureBuiltFrom,
            Cover = choices.Cover,
            // Stage 20: the species' size unless the defender (or the GM) changed it
            Size = choices.Size is { } size && Enum.IsDefined(size) ? size : Size,
            LightTV = choices.LightTV,
            DefenseCostType = choices.CostType,
            APBoost = passive ? 0 : choices.APBoost,
            FATBoost = passive ? 0 : choices.FATBoost,
            DodgeAS = DodgeAS,
            ParryAS = ParryAS,
            ShieldAS = ShieldAS,
            IsInParryMode = IsInParryMode,
            DamageClass = DamageClass,
            Reaction = choices.DefenseType == DefenseType.Power ? choices.Reaction : null
        };
        // Only a defense that is an action (costs AP) takes the multiple-action penalty
        data.MultipleActionPenalty = CombatService.IsActiveDefense(data) ? MultipleActionPenalty : 0;
        return data;
    }

    /// <summary>The most TV the light can add (firing blind, <see cref="GameRules.FiringBlindTV"/>).</summary>
    public const int MaxLightTV = GameRules.FiringBlindTV;

    private static int ParrySlotOrder(EquipmentSlot slot) => slot switch
    {
        EquipmentSlot.MainHand => 0,
        EquipmentSlot.OffHand => 1,
        _ => 2
    };
}

/// <summary>
/// What a defender decides: the defense, how to pay for it, boosts, and for ranged
/// attacks their movement, stance and cover.
/// </summary>
public sealed class DefenseChoices
{
    /// <summary>The defense to use.</summary>
    public DefenseType DefenseType { get; init; } = DefenseType.Passive;

    /// <summary>How an active defense is paid: 1 AP + 1 FAT, or 2 AP.</summary>
    public ActionCostType CostType { get; init; } = ActionCostType.OneAPOneFat;

    /// <summary>AP spent to boost TV (+1 TV each). Active defenses only.</summary>
    public int APBoost { get; init; }

    /// <summary>FAT spent to boost TV (+1 TV each). Active defenses only.</summary>
    public int FATBoost { get; init; }

    /// <summary>Defender is moving (+2 TV against ranged attacks).</summary>
    public bool IsMoving { get; init; }

    /// <summary>Defender is prone (+2 TV against ranged attacks).</summary>
    public bool IsProne { get; init; }

    /// <summary>Defender is crouching (+2 TV against ranged attacks).</summary>
    public bool IsCrouching { get; init; }

    /// <summary>Cover (+1 half, +2 three-quarters TV against ranged attacks).</summary>
    public CoverType Cover { get; init; } = CoverType.None;

    /// <summary>
    /// The defender's size against a ranged attack (stage 20: Tiny +2, Small +1, Large -1, Huge -2 TV); null for the
    /// species' size (<see cref="DefenseOptions.Size"/>), which callers start from.
    /// </summary>
    public TargetSize? Size { get; init; }

    /// <summary>
    /// The light's TV modifier against the attack (stage 16: dim ranged +1, unseen melee +2, firing blind +4; 0 to
    /// <see cref="DefenseOptions.MaxLightTV"/>), melee and ranged. Callers start it at the map's suggestion
    /// (<see cref="Map.MapTargeting.DefenderLightTV"/>); it stacks with cover.
    /// </summary>
    public int LightTV { get; init; }

    /// <summary>
    /// Stage 19: the posture of the defender's token that <see cref="IsProne"/>/<see cref="IsCrouching"/> started from
    /// (<see cref="Map.MapTargeting.DefenderPosture"/> when the defense was built), or null when the map filled nothing
    /// in. Kept on the defense (<see cref="Messaging.TargetingDefenderData.MapPostureBuiltFrom"/>) so that, at
    /// resolution, prone/crouching still matching it follow the token and any other stays as set by hand.
    /// </summary>
    public TokenPosture? MapPostureBuiltFrom { get; init; }

    /// <summary>
    /// With <see cref="DefenseType.Power"/> (design/POWERS.md "Built (stage 5e)"): the instant to cast as the defense, its
    /// action's cost and boost (the cast's, not <see cref="APBoost"/>/<see cref="FATBoost"/>), how its generic points are
    /// paid and its action options. No X, pump or Drive.
    /// </summary>
    public Powers.CastRequest? Reaction { get; init; }
}
