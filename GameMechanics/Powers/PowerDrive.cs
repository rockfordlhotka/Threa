using System;
using System.Collections.Generic;
using Csla;
using GameMechanics.Combat;
using GameMechanics.Effects.Behaviors;
using Threa.Dal.Dto;

namespace GameMechanics.Powers;

/// <summary>One use of Drive: the VIT driven, the FAT it gave, its roll and the wounds it cost.</summary>
/// <param name="Vitality">The VIT driven (N), into pending VIT damage whatever the roll.</param>
/// <param name="Fatigue">The FAT it gave at once: N + SV, never below 0.</param>
/// <param name="SuccessValue">The Drive roll's SV.</param>
/// <param name="TV">The TV it was rolled against (8, +1 for each Drive before it in the same cast).</param>
/// <param name="Wounds">The torso wounds N gave (decision 68).</param>
/// <param name="Text">How it reads in the message.</param>
public sealed record DriveResult(int Vitality, int Fatigue, int SuccessValue, int TV, int Wounds, string Text);

/// <summary>
/// Drive (design/POWERS.md decisions 67, 68 and 74): turning VIT into FAT to keep powering a spell. The caster picks N
/// VIT and rolls Drive (a standard skill, WIL/END) once against TV 8, +1 for each Drive before it in the same cast; it
/// costs 1 AP (a cost that isn't an action). The N VIT goes into pending VIT damage whatever the roll, N + SV FAT
/// (never below 0) is added to current FAT at once (up to full FAT; past it, it takes FAT damage pending off), and N gives wounds to the torso as the damage table's VIT does
/// (<see cref="DamageTables.WoundsForVitality"/>). At FAT 0 no one can Drive (decision 69: no action at all).
/// </summary>
public static class PowerDrive
{
    public const string SkillName = "Drive";
    public const string PrimaryAttribute = "WIL/END";

    /// <summary>Where a Drive's wounds go: overexertion (decision 68).</summary>
    public const string WoundLocation = "Torso";

    /// <summary>What one Drive costs (decision 74): 1 AP, not an action.</summary>
    public static readonly ActionCost Cost = new(1, 0);

    /// <summary>The TV of a Drive after <paramref name="drivesBefore"/> others in the same cast.</summary>
    public static int TV(int drivesBefore) => GameRules.StandardTV + Math.Max(0, drivesBefore);

    /// <summary>
    /// The FAT <paramref name="character"/> has left to power with (decision 69): current FAT less the FAT damage
    /// already pending, never below 0.
    /// </summary>
    public static int FatigueLeft(CharacterEdit character) =>
        Math.Max(0, character.Fatigue.Value - character.Fatigue.PendingDamage);

    /// <summary>Why <paramref name="character"/> can't Drive <paramref name="vitality"/> VIT now, or null.</summary>
    public static string? Refusal(CharacterEdit character, int vitality)
    {
        if (vitality < 1)
            return "Drive at least 1 VIT.";
        if (character.CannotActReason is { } cannotAct)
            return $"{cannotAct}: {character.Name} can't Drive.";
        if (!character.ActionPoints.CanPay(Cost))
            return FullRoundActions.HeldRefusal(character) ?? $"{character.Name} has no AP left to Drive.";
        return null;
    }

    /// <summary>
    /// Drives <paramref name="vitality"/> VIT on <paramref name="character"/> in memory (check <see cref="Refusal"/>
    /// first): pays the AP, rolls, puts the VIT into the pending pool, adds the FAT and gives the wounds.
    /// </summary>
    public static DriveResult Drive(CharacterEdit character, int vitality, int drivesBefore, IDiceRoller dice,
        IChildDataPortal<EffectRecord> effectPortal)
    {
        var tv = TV(drivesBefore);
        var abilityScore = SkillCheckContext.ForAnyone(character, SkillName, PrimaryAttribute).AbilityScore;
        character.ActionPoints.Pay(Cost);
        var roll = dice.Roll4dFPlus();
        var sv = abilityScore + roll - tv;
        var fatigue = Math.Max(0, vitality + sv);

        character.Vitality.AddSelfDamage(vitality);
        // At once: up to full FAT, and past it off the FAT damage pending (FAT left goes up by all of it, as far as it can)
        var toFull = Math.Max(0, character.Fatigue.BaseValue - character.Fatigue.Value);
        character.Fatigue.Value += Math.Min(fatigue, toFull);
        character.Fatigue.PendingDamage = Math.Max(0, character.Fatigue.PendingDamage - Math.Max(0, fatigue - toFull));
        character.Fatigue.SettleSelfDamage();
        var wounds = DamageTables.WoundsForVitality(vitality);
        for (var i = 0; i < wounds; i++)
            WoundBehavior.TakeWound(character, WoundLocation, effectPortal);

        var woundText = wounds == 0 ? "" : $", {wounds} torso wound{(wounds == 1 ? "" : "s")}";
        var text = $"Drive {vitality} VIT ({abilityScore} {(roll < 0 ? "-" : "+")} {Math.Abs(roll)} = {abilityScore + roll} vs TV {tv}, " +
                   $"SV {PowerCasting.Signed(sv)}): {fatigue} FAT{woundText}";
        return new DriveResult(vitality, fatigue, sv, tv, wounds, text);
    }
}

/// <summary>Power poured into a cast (X or pumped FAT): how much was paid, Drives made, and how it reads.</summary>
public sealed record PowerPaid(int Amount, int Drives, List<string> Parts);

/// <summary>
/// Paying power (design/POWERS.md decisions 40, 53, 67 and 69): one for one in colorless mana (any school's pool) or
/// FAT, never AP. FAT goes into the pending FAT damage pool, capped at the FAT left (<see cref="PowerDrive.FatigueLeft"/>);
/// when that runs short the caster Drives (<see cref="PowerDrive"/>), N VIT at a time, as many times as they allow.
/// What can't be paid isn't: the power is what was paid.
/// </summary>
public static class PowerPaying
{
    /// <summary>
    /// Pays up to <paramref name="amount"/> power on <paramref name="caster"/> in memory: from mana pool
    /// <paramref name="pool"/> (a school's), or from FAT when null, driving <paramref name="driveVitality"/> VIT
    /// whenever FAT left runs short, at most <paramref name="maxDrives"/> times in all for the cast
    /// (<paramref name="drivesBefore"/> already made).
    /// </summary>
    public static PowerPaid Pay(CharacterEdit caster, int amount, string? pool, int driveVitality, int maxDrives,
        int drivesBefore, IDiceRoller dice, IChildDataPortal<EffectRecord> effectPortal)
    {
        var parts = new List<string>();
        if (amount <= 0)
            return new PowerPaid(0, 0, parts);

        if (!string.IsNullOrEmpty(pool))
        {
            var have = caster.Pool(pool)?.Current ?? 0;
            var paid = Math.Min(amount, have);
            if (paid > 0)
                caster.SpendFromPool(pool, paid);
            return new PowerPaid(paid, 0, parts);
        }

        var drives = 0;
        while (PowerDrive.FatigueLeft(caster) < amount && driveVitality > 0 && drivesBefore + drives < maxDrives
               && PowerDrive.Refusal(caster, driveVitality) == null)
        {
            parts.Add(PowerDrive.Drive(caster, driveVitality, drivesBefore + drives, dice, effectPortal).Text);
            drives++;
        }
        var fromFatigue = Math.Min(amount, PowerDrive.FatigueLeft(caster));
        caster.Fatigue.AddSelfDamage(fromFatigue);
        return new PowerPaid(fromFatigue, drives, parts);
    }

    /// <summary>Why power can't be paid from <paramref name="pool"/> (null: FAT), or null.</summary>
    public static string? PoolRefusal(string? pool) =>
        pool == null || PowerPools.SchoolOf(pool) != null ? null : "Power is paid in mana or FAT.";
}
