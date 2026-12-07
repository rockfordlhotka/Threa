using System;
using System.Collections.Generic;
using System.Linq;
using GameMechanics.Combat;
using GameMechanics.Map;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace GameMechanics.Test;

[TestClass]
public class MapGeometryTests
{
  private static MapPoint P(double x, double y) => new(x, y);
  private static MapWall Wall(double ax, double ay, double bx, double by) => new(P(ax, ay), P(bx, by));
  private static MapFootprint Token(double x, double y, double size = 1, double elevation = 0) => new(P(x, y), size, elevation);

  #region Distance

  [TestMethod]
  public void Distance_HumanTokens_MeasuresEdgeToEdge()
  {
    // Centers 5 m apart, each 1 m across: 4 m between the edges.
    Assert.AreEqual(4.0, MapGeometry.Distance(Token(0, 0), Token(5, 0)), 1e-9);
  }

  [TestMethod]
  public void Distance_Overlapping_IsZero()
  {
    Assert.AreEqual(0.0, MapGeometry.Distance(Token(0, 0), Token(0.5, 0)), 1e-9);
  }

  [TestMethod]
  public void Distance_WithElevation_CountsHeight()
  {
    // 3-4-5 triangle between the centers, less both radii.
    Assert.AreEqual(4.0, MapGeometry.Distance(Token(0, 0), Token(3, 0, elevation: 4)), 1e-9);
  }

  #endregion

  #region Range values

  [TestMethod]
  [DataRow(0.0, 0)]
  [DataRow(1.0, 1)]
  [DataRow(1.5, 2)]
  [DataRow(4.0, 2)]
  [DataRow(9.0, 3)]
  [DataRow(16.0, 4)]
  [DataRow(16.0000000001, 4)]
  [DataRow(17.0, 5)]
  [DataRow(25.0, 5)]
  [DataRow(100.0, 10)]
  public void RangeValue_Meters_RoundsUp(double meters, int expected)
  {
    Assert.AreEqual(expected, MapRange.RangeValue(meters));
  }

  [TestMethod]
  public void RangeValue_SeventeenMeters_IsPastShortRangeFour()
  {
    // COMBAT_SYSTEM.md "Weapon Range Categories": Short Range 4 is Short to 4, then +1, +2, +3.
    static RangeCategory Category(double meters) =>
      RangeModifiers.DetermineRangeCategory(MapRange.RangeValue(meters), 4, 5, 6, 7);
    Assert.AreEqual(RangeCategory.Short, Category(16));
    Assert.AreEqual(RangeCategory.Medium, Category(17));
    Assert.AreEqual(RangeCategory.Extreme, Category(49));
    Assert.AreEqual(RangeCategory.OutOfRange, Category(50));
  }

  [TestMethod]
  public void RangeValue_NotANumber_IsZero()
  {
    Assert.AreEqual(0, MapRange.RangeValue(double.NaN));
  }

  [TestMethod]
  public void RangeValue_Infinite_ClampsToMax()
  {
    Assert.AreEqual(int.MaxValue, MapRange.RangeValue(double.PositiveInfinity));
  }

  #endregion

  #region Walls and sight

  [TestMethod]
  public void IsClear_WallBetween_IsBlocked()
  {
    var walls = new[] { Wall(5, -5, 5, 5) };
    Assert.IsFalse(MapGeometry.IsClear(P(0, 0), P(10, 0), walls));
    Assert.IsTrue(MapGeometry.IsClear(P(0, 0), P(4, 0), walls));
  }

  [TestMethod]
  public void IsClear_OpenDoor_DoesNotBlock()
  {
    var door = Wall(5, -1, 5, 1) with { Door = DoorKind.Door, DoorState = DoorState.Open };
    Assert.IsTrue(MapGeometry.IsClear(P(0, 0), P(10, 0), new[] { door }));
    Assert.IsFalse(MapGeometry.IsClear(P(0, 0), P(10, 0), new[] { door with { DoorState = DoorState.Closed } }));
    Assert.IsFalse(MapGeometry.IsClear(P(0, 0), P(10, 0), new[] { door with { DoorState = DoorState.Locked } }));
  }

  [TestMethod]
  public void IsClear_WindowWall_BlocksMoveNotSight()
  {
    var window = Wall(5, -1, 5, 1) with { Sight = WallRestriction.None, Light = WallRestriction.None };
    Assert.IsTrue(MapGeometry.IsClear(P(0, 0), P(10, 0), new[] { window }));
    Assert.IsTrue(MapGeometry.PathBlocked(new[] { P(0, 0), P(10, 0) }, new[] { window }).Blocked);
  }

  [TestMethod]
  public void IsClear_OneLimitedWall_SeenOver_TwoBlock()
  {
    var first = Wall(3, -5, 3, 5) with { Sight = WallRestriction.Limited };
    var second = Wall(6, -5, 6, 5) with { Sight = WallRestriction.Limited };
    Assert.IsTrue(MapGeometry.IsClear(P(0, 0), P(5, 0), new[] { first, second }));
    Assert.IsFalse(MapGeometry.IsClear(P(0, 0), P(10, 0), new[] { first, second }));
  }

  [TestMethod]
  public void IsClear_LimitedWallJoint_CountsOnce()
  {
    // One limited wall drawn as two pieces that meet where the ray crosses.
    var top = Wall(3, -5, 3, 0) with { Sight = WallRestriction.Limited };
    var bottom = Wall(3, 0, 3, 5) with { Sight = WallRestriction.Limited };
    Assert.IsTrue(MapGeometry.IsClear(P(0, 0), P(10, 0), new[] { top, bottom }));
  }

  [TestMethod]
  public void IsClear_OneWayWall_BlocksFromOneSideOnly()
  {
    // A to B points down (+Y); looking that way, -X is the right-hand side on the map.
    var wall = Wall(5, -5, 5, 5) with { Direction = WallDirection.Right };
    Assert.IsFalse(MapGeometry.IsClear(P(0, 0), P(10, 0), new[] { wall }));
    Assert.IsTrue(MapGeometry.IsClear(P(10, 0), P(0, 0), new[] { wall }));
    var left = wall with { Direction = WallDirection.Left };
    Assert.IsTrue(MapGeometry.IsClear(P(0, 0), P(10, 0), new[] { left }));
    Assert.IsFalse(MapGeometry.IsClear(P(10, 0), P(0, 0), new[] { left }));
  }

  [TestMethod]
  public void IsClear_PointOnWall_IsSeen()
  {
    Assert.IsTrue(MapGeometry.IsClear(P(0, 0), P(5, 0), new[] { Wall(5, -5, 5, 5) }));
  }

  [TestMethod]
  public void Visibility_OpenField_IsTheRadius()
  {
    var polygon = MapGeometry.Visibility(P(0, 0), Array.Empty<MapWall>(), 10);
    Assert.AreEqual(MapGeometry.VisibilityArcSegments, polygon.Count);
    Assert.IsTrue(polygon.All(p => Math.Abs(p.Length - 10) < 1e-9));
    Assert.IsTrue(MapGeometry.InPolygon(polygon, P(9, 0)));
    Assert.IsFalse(MapGeometry.InPolygon(polygon, P(11, 0)));
  }

  [TestMethod]
  public void Visibility_InsideRoom_StopsAtWalls()
  {
    var room = new[]
    {
      Wall(-2, -2, 2, -2), Wall(2, -2, 2, 2), Wall(2, 2, -2, 2), Wall(-2, 2, -2, -2)
    };
    var polygon = MapGeometry.Visibility(P(0, 0), room, 50);
    Assert.IsTrue(polygon.All(p => Math.Abs(p.X) <= 2 + 1e-6 && Math.Abs(p.Y) <= 2 + 1e-6));
    Assert.IsTrue(MapGeometry.InPolygon(polygon, P(1.9, 1.9)));
    Assert.IsFalse(MapGeometry.InPolygon(polygon, P(3, 0)));
  }

  [TestMethod]
  public void Visibility_BehindPillar_IsHidden()
  {
    // A square pillar 1 m across, 3 m to the right.
    var pillar = new[]
    {
      Wall(3, -0.5, 4, -0.5), Wall(4, -0.5, 4, 0.5), Wall(4, 0.5, 3, 0.5), Wall(3, 0.5, 3, -0.5)
    };
    var polygon = MapGeometry.Visibility(P(0, 0), pillar, 20);
    Assert.IsFalse(MapGeometry.InPolygon(polygon, P(8, 0)));
    Assert.IsTrue(MapGeometry.InPolygon(polygon, P(8, 3)));
    Assert.IsTrue(MapGeometry.InPolygon(polygon, P(2.5, 0)));
  }

  [TestMethod]
  public void Visibility_ZeroRadius_IsEmpty()
  {
    Assert.AreEqual(0, MapGeometry.Visibility(P(0, 0), Array.Empty<MapWall>(), 0).Count);
  }

  #endregion

  #region Exposure and cover

  [TestMethod]
  public void Exposure_Open_FullyExposed()
  {
    var exposure = MapGeometry.Exposure(Token(0, 0), Token(10, 0), Array.Empty<MapWall>());
    Assert.AreEqual(1.0, exposure.Fraction, 1e-9);
    Assert.AreEqual(CoverType.None, MapCover.Suggest(exposure, Token(0, 0), Token(10, 0)));
    Assert.IsTrue(MapGeometry.HasLineOfSight(Token(0, 0), Token(10, 0), Array.Empty<MapWall>()));
  }

  [TestMethod]
  public void Exposure_BehindWall_NoLineOfSight()
  {
    var walls = new[] { Wall(5, -5, 5, 5) };
    var exposure = MapGeometry.Exposure(Token(0, 0), Token(10, 0), walls);
    Assert.AreEqual(0.0, exposure.Fraction);
    Assert.IsFalse(MapGeometry.HasLineOfSight(Token(0, 0), Token(10, 0), walls));
    Assert.AreEqual(CoverType.Full, MapCover.Suggest(exposure, Token(0, 0), Token(10, 0)));
  }

  [TestMethod]
  public void Exposure_HalfBehindCorner_IsHalfCover()
  {
    // A wall ending exactly in line with the target's middle hides one side of it.
    var walls = new[] { Wall(5, 0, 5, 10) };
    var attacker = Token(0, 0);
    var target = Token(10, 0);
    var exposure = MapGeometry.Exposure(attacker, target, walls);
    Assert.IsTrue(exposure.Fraction > 0.25 && exposure.Fraction < 0.75, $"fraction {exposure.Fraction}");
    Assert.AreEqual(CoverType.Half, MapCover.Suggest(exposure, attacker, target));
  }

  [TestMethod]
  public void Exposure_MostlyBehindCorner_IsThreeQuarters()
  {
    // The wall ends just short of the target's far edge: one ray in nine gets past.
    var walls = new[] { Wall(5, -0.2, 5, 10) };
    var attacker = Token(0, 0);
    var target = Token(10, 0);
    var exposure = MapGeometry.Exposure(attacker, target, walls);
    Assert.AreEqual(1, exposure.Arrived);
    Assert.AreEqual(CoverType.ThreeQuarters, MapCover.Suggest(exposure, attacker, target));
  }

  [TestMethod]
  public void Suggest_TargetBehindLowWall_GetsItsCover()
  {
    var lowWall = Wall(9, -2, 9, 2) with { IsObject = true, Sight = WallRestriction.None, Cover = CoverType.Half };
    var attacker = Token(0, 0);
    var target = Token(10, 0);
    var exposure = MapGeometry.Exposure(attacker, target, new[] { lowWall });
    Assert.AreEqual(1.0, exposure.Fraction, 1e-9);
    Assert.AreEqual(1, exposure.ObjectWallsCrossed.Count);
    Assert.AreEqual(CoverType.Half, MapCover.Suggest(exposure, attacker, target));
  }

  [TestMethod]
  public void Suggest_LowWallAlongsideTarget_NoCover()
  {
    // A low wall at the target's side, past its near edge (9.5 m): rays to the side samples cross it.
    var lowWall = Wall(9.6, 0.35, 9.6, 2) with { IsObject = true, Sight = WallRestriction.None, Cover = CoverType.Half };
    var attacker = Token(0, 0);
    var target = Token(10, 0);
    var exposure = MapGeometry.Exposure(attacker, target, new[] { lowWall });
    Assert.AreEqual(0, exposure.ObjectWallsCrossed.Count);
    Assert.AreEqual(CoverType.None, MapCover.Suggest(exposure, attacker, target));
  }

  [TestMethod]
  public void Suggest_BothNextToLowWall_NoCover()
  {
    var lowWall = Wall(5, -2, 5, 2) with { IsObject = true, Sight = WallRestriction.None, Cover = CoverType.Half };
    var attacker = Token(4, 0);
    var target = Token(6, 0);
    var exposure = MapGeometry.Exposure(attacker, target, new[] { lowWall });
    Assert.AreEqual(CoverType.None, MapCover.Suggest(exposure, attacker, target));
  }

  [TestMethod]
  public void Suggest_AttackerNextToLowWall_TargetFarAway_NoCover()
  {
    var lowWall = Wall(1, -2, 1, 2) with { IsObject = true, Sight = WallRestriction.None, Cover = CoverType.ThreeQuarters };
    var attacker = Token(0, 0);
    var target = Token(10, 0);
    var exposure = MapGeometry.Exposure(attacker, target, new[] { lowWall });
    Assert.AreEqual(CoverType.None, MapCover.Suggest(exposure, attacker, target));
  }

  #endregion

  #region Movement

  [TestMethod]
  public void PathBlocked_ClearPath_ReachesEnd()
  {
    var check = MapGeometry.PathBlocked(new[] { P(0, 0), P(3, 0), P(3, 4) }, Array.Empty<MapWall>());
    Assert.IsFalse(check.Blocked);
    Assert.AreEqual(P(3, 4), check.Reachable);
    Assert.AreEqual(1, check.SegmentIndex);
    Assert.AreEqual(7.0, check.ReachableMeters, 1e-9);
  }

  [TestMethod]
  public void PathBlocked_WallOnSecondLeg_StopsShortOfIt()
  {
    var wall = Wall(1, 2, 5, 2);
    var check = MapGeometry.PathBlocked(new[] { P(0, 0), P(3, 0), P(3, 4) }, new[] { wall });
    Assert.IsTrue(check.Blocked);
    Assert.AreSame(wall, check.Wall);
    Assert.AreEqual(1, check.SegmentIndex);
    Assert.AreEqual(3.0, check.Reachable.X, 1e-9);
    Assert.AreEqual(2 - MapGeometry.WallStandoff, check.Reachable.Y, 1e-9);
    Assert.AreEqual(5 - MapGeometry.WallStandoff, check.ReachableMeters, 1e-9);
  }

  [TestMethod]
  public void PathBlocked_ClosedDoor_ReportsTheDoor_OpenDoorPasses()
  {
    var door = Wall(2, -1, 2, 1) with { Door = DoorKind.Door };
    var path = new[] { P(0, 0), P(4, 0) };
    var check = MapGeometry.PathBlocked(path, new[] { door });
    Assert.IsTrue(check.Blocked);
    Assert.AreEqual(DoorKind.Door, check.Wall!.Door);
    Assert.IsFalse(MapGeometry.PathBlocked(path, new[] { door with { DoorState = DoorState.Open } }).Blocked);
  }

  [TestMethod]
  public void PathBlocked_LimitedMoveWall_Stops()
  {
    var wall = Wall(2, -1, 2, 1) with { Move = WallRestriction.Limited };
    Assert.IsTrue(MapGeometry.PathBlocked(new[] { P(0, 0), P(4, 0) }, new[] { wall }).Blocked);
  }

  [TestMethod]
  public void PathBlocked_NothingToMove_StaysPut()
  {
    var check = MapGeometry.PathBlocked(new[] { P(1, 1) }, new[] { Wall(0, 0, 5, 5) });
    Assert.IsFalse(check.Blocked);
    Assert.AreEqual(P(1, 1), check.Reachable);
    Assert.AreEqual(0.0, check.ReachableMeters);
  }

  [TestMethod]
  public void PathLength_ThroughDifficultTerrain_CountsMetersInside()
  {
    var mud = new MapRegion(MapShapes.Rectangle(2, -1, 3, 2)) { Id = "mud", Terrain = TerrainKind.Difficult };
    var pond = new MapRegion(new MapCircle(P(20, 20), 2)) { Id = "pond", Terrain = TerrainKind.Difficult };
    var measure = MapGeometry.PathLength(new[] { P(0, 0), P(10, 0) }, new[] { mud, pond });
    Assert.AreEqual(10.0, measure.Meters, 1e-9);
    Assert.AreEqual(1, measure.Regions.Count);
    Assert.AreEqual("mud", measure.Regions[0].Region.Id);
    Assert.AreEqual(3.0, measure.Regions[0].Meters, 1e-9);
    Assert.AreEqual(3.0, measure.DifficultMeters, 1e-9);
  }

  [TestMethod]
  public void PathLength_OverlappingDifficultRegions_CountedOnce()
  {
    var a = new MapRegion(MapShapes.Rectangle(2, -1, 4, 2)) { Terrain = TerrainKind.Difficult };
    var b = new MapRegion(MapShapes.Rectangle(4, -1, 4, 2)) { Terrain = TerrainKind.Difficult };
    var measure = MapGeometry.PathLength(new[] { P(0, 0), P(10, 0) }, new[] { a, b });
    Assert.AreEqual(6.0, measure.DifficultMeters, 1e-9);
  }

  [TestMethod]
  public void PathLength_AlongRegionEdge_IsNotInside()
  {
    var mud = new MapRegion(MapShapes.Rectangle(2, 0, 3, 2)) { Terrain = TerrainKind.Difficult };
    var measure = MapGeometry.PathLength(new[] { P(0, 0), P(10, 0) }, new[] { mud });
    Assert.AreEqual(0, measure.Regions.Count);
    Assert.AreEqual(0.0, measure.DifficultMeters);
  }

  [TestMethod]
  public void Visibility_WallBeyondRadius_Ignored()
  {
    var polygon = MapGeometry.Visibility(P(0, 0), new[] { Wall(20, -5, 20, 5) }, 10);
    Assert.AreEqual(MapGeometry.VisibilityArcSegments, polygon.Count);
  }

  [TestMethod]
  public void PathLength_ThroughCircle_CountsChord()
  {
    var region = new MapRegion(new MapCircle(P(5, 0), 2));
    var measure = MapGeometry.PathLength(new[] { P(0, 0), P(10, 0) }, new[] { region });
    Assert.AreEqual(4.0, measure.Regions[0].Meters, 1e-9);
    Assert.AreEqual(0.0, measure.DifficultMeters);
  }

  #endregion

  #region Areas

  [TestMethod]
  public void TokensIn_GrenadeCircle_CatchesOverlappingFootprints()
  {
    var tokens = new Dictionary<string, MapFootprint>
    {
      ["center"] = Token(0, 0),
      ["edge"] = Token(3.4, 0),   // edge 2.9 m from the blast: inside a 3 m radius
      ["outside"] = Token(4, 0)   // edge 3.5 m away
    };
    var caught = MapGeometry.TokensIn(new MapCircle(P(0, 0), 3), tokens, t => t.Value).Select(t => t.Key).ToList();
    CollectionAssert.AreEquivalent(new[] { "center", "edge" }, caught);
  }

  [TestMethod]
  public void TokensIn_Cone_CatchesOnlyThoseInFront()
  {
    var cone = MapShapes.Cone(P(0, 0), 0, 90, 10);
    var tokens = new[] { Token(5, 0), Token(5, 4), Token(-5, 0), Token(5, 8) };
    var caught = MapGeometry.TokensIn(cone, tokens, t => t).ToList();
    Assert.AreEqual(2, caught.Count);
    Assert.IsTrue(caught.Contains(tokens[0]) && caught.Contains(tokens[1]));
  }

  [TestMethod]
  public void TokensIn_Line_CatchesTokensAlongIt()
  {
    var beam = MapShapes.Line(P(0, 0), P(10, 0), 1);
    var tokens = new[] { Token(5, 0.8), Token(5, 2), Token(12, 0) };
    var caught = MapGeometry.TokensIn(beam, tokens, t => t).ToList();
    Assert.AreEqual(1, caught.Count);
    Assert.AreEqual(tokens[0], caught[0]);
  }

  [TestMethod]
  public void Cone_FullCircle_ContainsAllAround()
  {
    var cone = MapShapes.Cone(P(0, 0), 0, 360, 5);
    Assert.IsTrue(cone.Contains(P(-4, 0)));
    Assert.IsTrue(cone.Contains(P(0, 4)));
    Assert.IsFalse(cone.Contains(P(6, 0)));
  }

  #endregion

  #region Light

  [TestMethod]
  [DataRow(1.0, LightLevel.Bright)]
  [DataRow(0.75, LightLevel.Bright)]
  [DataRow(0.5, LightLevel.Dim)]
  [DataRow(0.25, LightLevel.Dim)]
  [DataRow(0.1, LightLevel.Dark)]
  public void Ambient_Level_FromThresholds(double ambient, LightLevel expected)
  {
    Assert.AreEqual(expected, MapLighting.Ambient(ambient));
  }

  [TestMethod]
  public void LightAt_Torch_BrightThenDimThenDark()
  {
    var torch = new MapLight(P(0, 0), 3, 6);
    var lights = new[] { torch };
    var walls = Array.Empty<MapWall>();
    Assert.AreEqual(LightLevel.Bright, MapLighting.LightAt(P(2, 0), 0, lights, walls));
    Assert.AreEqual(LightLevel.Dim, MapLighting.LightAt(P(5, 0), 0, lights, walls));
    Assert.AreEqual(LightLevel.Dark, MapLighting.LightAt(P(7, 0), 0, lights, walls));
    Assert.AreEqual(LightLevel.Dim, MapLighting.LightAt(P(7, 0), 0.5, lights, walls));
  }

  [TestMethod]
  public void LightAt_WallBetween_Dark_UnlessLightIgnoresWalls()
  {
    var walls = new[] { Wall(1, -5, 1, 5) };
    var torch = new MapLight(P(0, 0), 3, 6);
    Assert.AreEqual(LightLevel.Dark, MapLighting.LightAt(P(2, 0), 0, new[] { torch }, walls));
    Assert.AreEqual(LightLevel.Bright, MapLighting.LightAt(P(2, 0), 0, new[] { torch with { BlockedByWalls = false } }, walls));
    var glass = walls[0] with { Light = WallRestriction.None };
    Assert.AreEqual(LightLevel.Bright, MapLighting.LightAt(P(2, 0), 0, new[] { torch }, new[] { glass }));
  }

  [TestMethod]
  public void LightAt_ConeLantern_LightsOnlyInFront()
  {
    var lantern = new MapLight(P(0, 0), 5, 10) { AngleDegrees = 60, RotationDegrees = 90 };
    var lights = new[] { lantern };
    Assert.AreEqual(LightLevel.Bright, MapLighting.LightAt(P(0, 4), 0, lights, Array.Empty<MapWall>()));
    Assert.AreEqual(LightLevel.Dark, MapLighting.LightAt(P(4, 0), 0, lights, Array.Empty<MapWall>()));
    Assert.AreEqual(LightLevel.Dark, MapLighting.LightAt(P(0, -4), 0, lights, Array.Empty<MapWall>()));
  }

  [TestMethod]
  public void LightAt_Off_GivesNoLight()
  {
    var torch = new MapLight(P(0, 0), 3, 6) { On = false };
    Assert.AreEqual(LightLevel.Dark, MapLighting.LightAt(P(1, 0), 0, new[] { torch }, Array.Empty<MapWall>()));
  }

  #endregion
}
