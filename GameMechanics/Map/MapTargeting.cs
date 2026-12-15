using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using GameMechanics.Combat;
using GameMechanics.Messaging;

namespace GameMechanics.Map;

/// <summary>
/// What the map's facts (<see cref="MapTargetFacts"/>) mean for an attack (design/BATTLE_MAP.md
/// "Range and reach", "Cover"; Rocky 2026-12-06): the range category comes from the distance and the
/// weapon's range values; no line of sight, beyond Extreme and melee out of reach are refusals for
/// players and NPC agents, which the GM can allow anyway; the target's cover is suggested for a
/// ranged attack only. Range and cover are filled in, never forced: the attacker and the defender
/// (or the GM) can change them.
/// </summary>
public static class MapTargeting
{
    /// <summary>The weapon's range category at the map's distance (its range values, COMBAT_SYSTEM.md);
    /// OutOfRange beyond its Extreme range; null when the weapon's range values aren't set.</summary>
    public static RangeCategory? RangeCategory(MapTargetFacts facts, RangedWeaponInfo weapon) =>
        weapon.HasRanges
            ? RangeModifiers.DetermineRangeCategory(facts.RangeValue,
                weapon.ShortRange, weapon.MediumRange, weapon.LongRange, weapon.ExtremeRange)
            : null;

    /// <summary>
    /// Why the map refuses an attack or a medical action, or null when it doesn't (or doesn't know). A melee
    /// attack reaches its weapon's <paramref name="reach"/> (stage 17, <see cref="MeleeReach"/>: distance only, edge to
    /// edge); a medical action on someone else needs the patient within Range 1 (<see cref="MedicalRefusal"/>).
    /// </summary>
    /// <param name="mapRange">The ranged weapon's category at the distance (<see cref="RangeCategory(MapTargetFacts, RangedWeaponInfo)"/>).</param>
    /// <param name="weapon">The ranged weapon, for its Extreme range in the message.</param>
    /// <param name="reach">The melee weapon's reach, a range value (1 unarmed; <see cref="MeleeWeaponInfo.Reach"/>).</param>
    /// <param name="weaponName">The melee weapon's name, for the message.</param>
    public static string? Refusal(TargetingActionType actionType, MapTargetFacts facts, string targetName,
        RangeCategory? mapRange = null, RangedWeaponInfo? weapon = null, int reach = GameRules.MeleeReach,
        string? weaponName = null)
    {
        if (!facts.Known)
            return null;
        if (actionType == TargetingActionType.Medical)
            return MedicalRefusal(facts, targetName);
        // Stage 5: the attacker's side doesn't see it now (the facts say nothing else); stage 16: it can fire
        // blind at a spot instead (where it last saw it, a point on the map), which is a shot at that spot
        if (!facts.CanSee)
            return $"You can't see {targetName}: fire blind at a spot instead (where you last saw it, or a point on the map).";
        var meters = Meters(facts);
        if (!facts.HasLineOfSight)
            return $"{targetName} can't be seen from here: the map shows no line of sight.";
        if (actionType == TargetingActionType.RangedAttack && mapRange == Combat.RangeCategory.OutOfRange)
            return $"{targetName} is out of range: {meters} m away (Range {facts.RangeValue}), beyond " +
                   $"{(weapon != null ? $"the {weapon.Name}'s Extreme range ({weapon.ExtremeRange})" : "the weapon's Extreme range")}.";
        if (actionType == TargetingActionType.MeleeAttack && !facts.InReach(reach))
            return $"{targetName} is out of reach: {meters} m away; " +
                   $"{(string.IsNullOrWhiteSpace(weaponName) ? "a melee attack" : $"the {weaponName}")} reaches {MeleeReach.Describe(reach)}.";
        return null;
    }

    /// <summary>
    /// Why the map refuses a medical action on <paramref name="patientName"/> (stage 17, Rocky 2026-12-08: the patient
    /// within the healer's Range 1 reach, edge to edge with the tolerance; the GM can allow it anyway), or null when it
    /// doesn't or doesn't know (no map, a token missing). Treating yourself is never refused: the facts for the healer
    /// itself are unknown. A patient the healer's side doesn't see, or behind a wall, can't be reached either.
    /// </summary>
    public static string? MedicalRefusal(MapTargetFacts facts, string patientName)
    {
        if (!facts.Known)
            return null;
        var reach = MeleeReach.Describe(GameRules.MeleeReach);
        if (!facts.CanSee)
            return $"You can't see {patientName}: a medical action needs the patient within reach ({reach}).";
        if (!facts.HasLineOfSight)
            return $"{patientName} can't be reached from here: the map shows no line of sight.";
        if (!facts.InReach(GameRules.MeleeReach))
            return $"{patientName} is out of reach: {Meters(facts)} m away; a medical action needs the patient within {reach}.";
        return null;
    }

    private static string Meters(MapTargetFacts facts) => facts.Meters.ToString("0.#", CultureInfo.InvariantCulture);

    /// <summary>
    /// The cover the map suggests for the defender against <paramref name="attack"/>: the map's
    /// suggestion for a ranged attack (Full, no line of sight, as ThreeQuarters: an attack the GM
    /// allowed anyway gets the most cover the rules count), None for melee, medical or no map.
    /// </summary>
    public static CoverType DefenderCover(TargetingAttackerData attack) =>
        attack.ActionType == TargetingActionType.RangedAttack && attack.Map is { Known: true } facts
            ? facts.SuggestedCover == CoverType.Full ? CoverType.ThreeQuarters : facts.SuggestedCover
            : CoverType.None;

    /// <summary>
    /// Why the map suggests the defender's cover against <paramref name="attack"/>, when it is the ½ cover of people in
    /// the line of fire (stage 18): "(Bram in the way)", naming only whom the attacker's side may know
    /// (<see cref="MapTargetFacts.CoverNote"/>); empty otherwise (walls, melee, no map).
    /// </summary>
    public static string DefenderCoverNote(TargetingAttackerData attack) =>
        attack.ActionType == TargetingActionType.RangedAttack && attack.Map is { Known: true } facts
            ? facts.CoverNote
            : string.Empty;

    /// <summary>
    /// Whether the defender against <paramref name="attack"/> is moving, as the map says (its token
    /// has moved this round, stage 8; +2 TV, against a ranged attack only, as the rules have it): the
    /// defense's starting "moving", which the defender (or the GM) can change. False for melee,
    /// medical or without a map.
    /// </summary>
    public static bool DefenderMoving(TargetingAttackerData attack) =>
        attack.ActionType == TargetingActionType.RangedAttack && attack.Map is { Known: true, TargetMoving: true };

    /// <summary>
    /// Whether the defender against <paramref name="attack"/> is prone, as the map says (its token's posture, stage 21;
    /// +2 TV against a ranged attack only, as the rules have it): the defense's starting "prone", which the defender (or
    /// the GM) can change, as "moving" is. <paramref name="now"/> is the defender's token's posture as it stands when the
    /// defense is built (<see cref="MapQueries.PostureOfAsync"/>: a defender who drops prone after seeing the attack gets
    /// it); without one (no map or token now), the posture in the attack's map facts. False for melee, medical or without
    /// a map.
    /// </summary>
    public static bool DefenderProne(TargetingAttackerData attack, Threa.Dal.Dto.TokenPosture? now = null) =>
        DefenderPosture(attack, now) == Threa.Dal.Dto.TokenPosture.Prone;

    /// <summary>
    /// Whether the defender against <paramref name="attack"/> is crouching, as the map says (stage 21; +2 TV against a
    /// ranged attack only): the defense's starting "crouching", from <paramref name="now"/> as for
    /// <see cref="DefenderProne"/>. False for melee, medical or without a map.
    /// </summary>
    public static bool DefenderCrouching(TargetingAttackerData attack, Threa.Dal.Dto.TokenPosture? now = null) =>
        DefenderPosture(attack, now) == Threa.Dal.Dto.TokenPosture.Crouching;

    /// <summary>
    /// The defender's posture that <see cref="DefenderProne"/>/<see cref="DefenderCrouching"/> fill in from, against a
    /// ranged attack: <paramref name="now"/> (its token as it lies when the defense is built), else as the attack's facts
    /// have it; null for melee, medical or without a map. Stage 19: kept on the defense
    /// (<see cref="Messaging.TargetingDefenderData.MapPostureBuiltFrom"/>) as what its default came from.
    /// </summary>
    public static Threa.Dal.Dto.TokenPosture? DefenderPosture(TargetingAttackerData attack, Threa.Dal.Dto.TokenPosture? now) =>
        attack.ActionType != TargetingActionType.RangedAttack ? null
        : now ?? (attack.Map is { Known: true } facts ? facts.TargetPosture : null);

    /// <summary>
    /// The light modifier the map suggests against <paramref name="attack"/> (stage 16, <see cref="LightRules.Attack(TargetingAttackerData, MapSeenLight, bool)"/>):
    /// from the light on the target as the attacker saw it when the attack was built (dim ranged +1 TV, unseen melee
    /// +2 TV) and firing blind at a spot (ranged +4 TV, melee +2); none without a map, in bright light or for a
    /// medical action. Shown with its reason, as cover is: the defender (or the GM) can change it.
    /// </summary>
    public static LightModifier SuggestedLight(TargetingAttackerData attack)
    {
        if (attack.FiredBlind)
            return LightRules.Attack(attack, MapSeenLight.Unseen, firedBlind: true);
        return attack.Map is { Known: true } facts
            ? LightRules.Attack(attack, facts.TargetLight)
            : LightModifier.None;
    }

    /// <summary>The TV the light adds against <paramref name="attack"/> by default (<see cref="SuggestedLight"/>).</summary>
    public static int DefenderLightTV(TargetingAttackerData attack) => SuggestedLight(attack).Value;
}

/// <summary>The shapes of an area template (design/BATTLE_MAP.md "Area effects").</summary>
public enum MapTemplateKind
{
    /// <summary>A circle around a point (a grenade's 3 m).</summary>
    Circle,

    /// <summary>A cone from a point towards another.</summary>
    Cone,

    /// <summary>A line from a point towards another.</summary>
    Line
}

/// <summary>
/// An area template placed on a scene: where it starts and which way it points, in grid squares, and
/// its size in meters. Templates aren't stored: the viewer places one, and is shown who is inside
/// (the GM applies the effect, as the rules say).
/// </summary>
/// <param name="X">The circle's middle, or where a cone or line starts (squares).</param>
/// <param name="Y">As <paramref name="X"/>.</param>
/// <param name="TowardX">A point the cone or line points at (squares); ignored for a circle.</param>
/// <param name="TowardY">As <paramref name="TowardX"/>.</param>
/// <param name="SizeMeters">The circle's radius, or the cone's or line's length.</param>
/// <param name="WidthMeters">A line's width.</param>
/// <param name="AngleDegrees">A cone's width as an angle.</param>
public sealed record MapTemplate(MapTemplateKind Kind, double X, double Y, double TowardX, double TowardY,
    double SizeMeters, double WidthMeters = MapTemplate.DefaultLineWidth, double AngleDegrees = MapTemplate.DefaultConeAngle)
{
    /// <summary>A line's width when none is given (one person wide).</summary>
    public const double DefaultLineWidth = 1.0;

    /// <summary>A cone's angle when none is given.</summary>
    public const double DefaultConeAngle = 60;

    /// <summary>The template as a shape in meters, on a grid of <paramref name="metersPerSquare"/>.</summary>
    public IMapShape Shape(double metersPerSquare)
    {
        var mps = metersPerSquare > 0 ? metersPerSquare : GameRules.DefaultMetersPerSquare;
        var origin = new MapPoint(X * mps, Y * mps);
        var size = Math.Max(0, SizeMeters);
        if (Kind == MapTemplateKind.Circle)
            return new MapCircle(origin, size);
        var toward = new MapPoint(TowardX * mps, TowardY * mps);
        // No direction given (a click without a drag): to the right
        var direction = (toward - origin).Length < MapGeometry.Epsilon ? 0 : (toward - origin).Degrees;
        return Kind == MapTemplateKind.Cone
            ? MapShapes.Cone(origin, direction, AngleDegrees, size)
            : MapShapes.Line(origin, origin + MapPoint.FromDegrees(direction, size), WidthMeters);
    }

    /// <summary>The tokens of a viewer's scene whose footprint overlaps the template (the viewer's
    /// own view: a player isn't told about tokens they don't see).</summary>
    public IReadOnlyList<SceneTokenInfo> TokensIn(SceneView view) =>
        !view.HasScene || view.Tokens == null
            ? []
            : TokensIn(view.Tokens, t => (t.X, t.Y, t.SizeMeters), view.MetersPerSquare);

    /// <summary>The tokens whose footprint overlaps the template, each placed by
    /// <paramref name="place"/> (its middle in squares and its size in meters; a token moved since
    /// the view was fetched is where it is now).</summary>
    public IReadOnlyList<T> TokensIn<T>(IEnumerable<T> tokens, Func<T, (double X, double Y, double SizeMeters)> place,
        double metersPerSquare)
    {
        var mps = metersPerSquare > 0 ? metersPerSquare : GameRules.DefaultMetersPerSquare;
        return MapGeometry.TokensIn(Shape(mps), tokens, t =>
        {
            var (x, y, size) = place(t);
            return new MapFootprint(new MapPoint(x * mps, y * mps), size > 0 ? size : MapFootprint.HumanSize);
        }).ToList();
    }
}
