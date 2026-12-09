using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using GameMechanics.Items;
using GameMechanics.Map;
using Threa.Dal.Dto;

namespace GameMechanics.Combat;

/// <summary>
/// How far a melee attack reaches (design/BATTLE_MAP.md "Built (stage 17)"; Rocky 2026-12-08): a melee weapon's
/// <see cref="ItemTemplate.Reach"/>, a range value, 1 (1 m) or 2 (4 m, "extended melee": polearms and spears); an
/// unarmed attack and a medical action reach 1. Reach is distance only, between the tokens' edges, with
/// <see cref="GameRules.MeleeReachToleranceMeters"/> of slack: squares don't count (on a 1.5 m grid a diagonal
/// neighbour, 1.12 m away, is within Range 1; on 3 m squares a neighbour beside you, 2 m away, needs Range 2).
/// </summary>
public static class MeleeReach
{
    /// <summary>The reach of an attack with <paramref name="template"/>: its <see cref="ItemTemplate.Reach"/> (1 to
    /// <see cref="GameRules.MaxMeleeReach"/>); an unarmed attack (Punch, Kick) reaches 1 whatever is stored.</summary>
    public static int Of(ItemTemplate template) =>
        template.IsVirtual || template.WeaponType == WeaponType.Unarmed ? GameRules.MeleeReach : Clamp(template.Reach);

    /// <summary>A reach within what the rules allow (1 to <see cref="GameRules.MaxMeleeReach"/>).</summary>
    public static int Clamp(int reach) => Math.Clamp(reach, GameRules.MeleeReach, GameRules.MaxMeleeReach);

    /// <summary>How many meters, edge to edge, a reach covers: its range value's meters (1 m, 4 m) plus the tolerance.</summary>
    public static double Meters(int reach) => MapRange.Meters(Clamp(reach)) + GameRules.MeleeReachToleranceMeters;

    /// <summary>Whether a target <paramref name="meters"/> away (edge to edge) is within <paramref name="reach"/>.</summary>
    public static bool InReach(double meters, int reach = GameRules.MeleeReach) =>
        meters <= Meters(reach) + MapGeometry.Epsilon;

    /// <summary>"Range 2 (4 m)".</summary>
    public static string Describe(int reach) =>
        string.Create(CultureInfo.InvariantCulture, $"Range {Clamp(reach)} ({MapRange.Meters(Clamp(reach))} m)");

    /// <summary>
    /// The longest reach among <paramref name="equipped"/>'s melee weapons (those a melee attack can be made with,
    /// <see cref="WeaponSelector.GetMeleeWeapons"/>); 1 (unarmed) without one. Who can strike how far: "leaves X's
    /// reach" in movement and an NPC agent's move into reach.
    /// </summary>
    public static int Longest(IEnumerable<CharacterItem> equipped) =>
        WeaponSelector.GetMeleeWeapons(equipped.Where(i => i.Template != null).Select(i => new EquippedItemInfo(i, i.Template!)))
            .Select(w => Of(w.Template))
            .Append(GameRules.MeleeReach)
            .Max();

    /// <summary>The longest reach among <paramref name="weapons"/> (an <see cref="AttackOptions"/>' melee weapons).</summary>
    public static int Longest(IEnumerable<MeleeWeaponInfo> weapons) =>
        weapons.Select(w => Clamp(w.Reach)).Append(GameRules.MeleeReach).Max();
}
