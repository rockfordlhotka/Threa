using System;
using System.Collections.Generic;
using System.Linq;
using GameMechanics.Map;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Threa.Dal.Dto;

namespace GameMechanics.Test;

/// <summary>
/// Impassable and clear ground (design/BATTLE_MAP.md "Impassable and clear ground"): where it stops a move, the way
/// over it, and the way out of it.
/// </summary>
[TestClass]
public class MapGroundTests
{
    private const double Short = MapGeometry.WallStandoff;

    /// <summary>A 20 × 20 map of 1 m squares, so squares are meters.</summary>
    private static MapDocumentDto Doc(params MapRegionDto[] regions) => new()
    {
        Grid = new MapGridDto { WidthSquares = 20, HeightSquares = 20, MetersPerSquare = 1 },
        Regions = [.. regions]
    };

    private static MapRegionDto Area(MapTerrain terrain, double x0, double y0, double x1, double y1) => new()
    {
        Id = Guid.NewGuid(), Shape = MapRegionShape.Rectangle, Terrain = terrain,
        Points = [new() { X = x0, Y = y0 }, new() { X = x1, Y = y1 }]
    };

    private static MapRegionDto Pool(double x, double y, double radius) => new()
    {
        Id = Guid.NewGuid(), Shape = MapRegionShape.Circle, Terrain = MapTerrain.Impassable,
        Points = [new() { X = x, Y = y }], Radius = radius
    };

    /// <summary>A chasm across the whole map, from x 5 to 10.</summary>
    private static MapRegionDto Chasm() => Area(MapTerrain.Impassable, 5, 0, 10, 20);

    private static void Stops(MapDocumentDto doc, double x, double y, params (double X, double Y)[] path)
    {
        var (walked, reason) = MapMoves.Walk(doc, path);
        Assert.AreEqual(WallMessages.GroundInTheWay, reason);
        Assert.AreEqual(x, walked[^1].X, 1e-6);
        Assert.AreEqual(y, walked[^1].Y, 1e-6);
    }

    private static void Goes(MapDocumentDto doc, params (double X, double Y)[] path)
    {
        var (walked, reason) = MapMoves.Walk(doc, path);
        Assert.IsNull(reason);
        CollectionAssert.AreEqual(path, walked);
    }

    [TestMethod]
    public void Walk_IntoImpassable_StopsJustShortOfTheEdge()
    {
        Stops(Doc(Chasm()), 5 - Short, 3, (1, 3), (15, 3));
        Stops(Doc(Chasm()), 5 - Short, 3, (1, 3), (7, 3));
        Stops(Doc(Pool(10, 10, 3)), 7 - Short, 10, (1, 10), (19, 10));
        // Starting on the edge itself
        Stops(Doc(Chasm()), 5, 3, (5, 3), (15, 3));
        Goes(Doc(Chasm()), (5, 3), (1, 3));
    }

    [TestMethod]
    public void Check_AsWalk_SaysTheGroundIsInTheWay()
    {
        var move = MapMoves.Check(Doc(Chasm()), [(1, 3), (15, 3)]);

        Assert.IsTrue(move.Blocked);
        Assert.AreEqual(WallMessages.GroundInTheWay, move.Reason);
        Assert.AreEqual(5 - Short, move.X, 1e-6);
    }

    [TestMethod]
    public void Walk_AlongTheEdgeOrPastACorner_NotStopped()
    {
        var doc = Doc(Area(MapTerrain.Impassable, 5, 5, 10, 10));

        Goes(doc, (5, 1), (5, 15));
        Goes(doc, (1, 5), (15, 5));
        Goes(doc, (4, 6), (6, 4));
    }

    [TestMethod]
    public void Walk_BetweenImpassableRegionsThatTouch_Stopped()
    {
        // Along the seam of two that share an edge, and through the corner two share
        Stops(Doc(Area(MapTerrain.Impassable, 5, 0, 10, 5), Area(MapTerrain.Impassable, 5, 5, 10, 10)), 5 - Short, 5, (1, 5), (15, 5));
        var (_, reason) = MapMoves.Walk(Doc(Area(MapTerrain.Impassable, 5, 0, 10, 5), Area(MapTerrain.Impassable, 0, 5, 5, 10)), [(3, 3), (7, 7)]);
        Assert.AreEqual(WallMessages.GroundInTheWay, reason);
    }

    [TestMethod]
    public void Walk_WaypointWhereImpassableRegionsTouch_Stopped()
    {
        // They share the corner (5, 5): there is no way through it by stopping on it either
        var doc = Doc(Area(MapTerrain.Impassable, 5, 0, 10, 5), Area(MapTerrain.Impassable, 0, 5, 5, 10));

        Stops(doc, 5, 5 + Short, (5, 8), (5, 5), (5, 2));
        Stops(doc, 5, 5 + Short, (5, 8), (5, 5));
        Stops(doc, 5, 5 + Short, (5, 8), (5, 2));
        // The corner of one is just a corner
        Goes(Doc(Area(MapTerrain.Impassable, 5, 0, 10, 5)), (5, 8), (5, 5), (5, 2));
    }

    [TestMethod]
    public void Walk_ACrackBetweenImpassableRegions_NoWayThrough()
    {
        var doc = Doc(Area(MapTerrain.Impassable, 5, 0, 10, 4.998), Area(MapTerrain.Impassable, 5, 5.002, 10, 20));
        Assert.AreEqual(WallMessages.GroundInTheWay, MapMoves.Walk(doc, [(1, 5), (15, 5)]).Reason);

        // Only a bridge's hair is stepped over, not a narrow chasm
        Assert.AreEqual(WallMessages.GroundInTheWay,
            MapMoves.Walk(Doc(Area(MapTerrain.Impassable, 5, 0, 5.005, 20)), [(1, 5), (15, 5)]).Reason);
    }

    [TestMethod]
    public void Walk_LargeSquares_AHairShortIsAHairOfASquare()
    {
        // 10 m squares: a thousandth of a square is 1 cm
        var doc = Doc(Area(MapTerrain.Impassable, 5, 0, 10, 20), Area(MapTerrain.Clear, 5.002, 4, 9.998, 6));
        doc.Grid.MetersPerSquare = 10;

        Goes(doc, (1, 5), (15, 5));
    }

    [TestMethod]
    public void Walk_FromInsideAPitAgainstAWall_TheWallIsNoWayOut()
    {
        // The wall runs along the pit's west edge, so the way out is east
        var doc = Doc(Area(MapTerrain.Impassable, 5, 1, 11, 19));
        Goes(doc, (6, 10), (5.5, 10));
        doc.Walls.Add(new MapWallDto { Id = Guid.NewGuid(), A = new() { X = 5, Y = 0 }, B = new() { X = 5, Y = 20 } });

        Stops(doc, 6, 10, (6, 10), (5.5, 10));
        Goes(doc, (6, 10), (15, 10));
    }

    [TestMethod]
    public void Walk_SeveralLegs_StopsOnTheOneThatEntersIt()
    {
        var (walked, reason) = MapMoves.Walk(Doc(Chasm()), [(1, 1), (4, 1), (4, 8), (12, 8), (12, 12)]);

        Assert.AreEqual(WallMessages.GroundInTheWay, reason);
        Assert.HasCount(4, walked);
        Assert.AreEqual(5 - Short, walked[^1].X, 1e-6);
        Assert.AreEqual(8, walked[^1].Y, 1e-6);
    }

    [TestMethod]
    public void Walk_WallAndGround_TheFirstOneSaysWhy()
    {
        var doc = Doc(Chasm());
        doc.Walls.Add(new MapWallDto { Id = Guid.NewGuid(), A = new() { X = 3, Y = 0 }, B = new() { X = 3, Y = 5 } });
        doc.Walls.Add(new MapWallDto { Id = Guid.NewGuid(), A = new() { X = 7, Y = 0 }, B = new() { X = 7, Y = 20 } });

        Assert.AreEqual(WallMessages.WallInTheWay, MapMoves.Walk(doc, [(1, 3), (15, 3)]).Reason);
        Assert.AreEqual(WallMessages.GroundInTheWay, MapMoves.Walk(doc, [(1, 8), (15, 8)]).Reason);
    }

    [TestMethod]
    public void Walk_FromInside_OutButNoFartherIn()
    {
        var doc = Doc(Chasm());

        Goes(doc, (6, 3), (2, 3));
        // Nearer the way out is as good as a round allows on a wide one
        Goes(doc, (7, 3), (6, 3));
        // The middle is farther in than where it is: no way across from this side
        Stops(doc, 6, 3, (6, 3), (15, 3));
        Stops(doc, 6, 3, (6, 3), (7, 3));
        Goes(doc, (9, 3), (15, 3));
        // Out and in again
        Stops(doc, 5 - Short, 8, (6, 3), (4, 3), (4, 8), (12, 8));
    }

    [TestMethod]
    public void Walk_FromInsideAtTheMapsBorder_TheBorderIsNoWayOut()
    {
        var doc = Doc(Area(MapTerrain.Impassable, 0, 0, 6, 20));

        Stops(doc, 3, 5, (3, 5), (1, 5));
        Goes(doc, (1, 5), (8, 5));
        // Nothing to walk to anywhere
        Stops(Doc(Area(MapTerrain.Impassable, 0, 0, 20, 20)), 3, 5, (3, 5), (8, 5));
    }

    [TestMethod]
    [DataRow(MapTerrain.Impassable)]
    [DataRow(MapTerrain.Difficult)]
    public void Walk_OverABridge_AWayAcross(MapTerrain under)
    {
        // Drawn first or last, and to the edges exactly or a hair short of them
        foreach (var regions in new[]
                 {
                     new[] { Area(under, 5, 0, 10, 20), Area(MapTerrain.Clear, 4, 4, 11, 6) },
                     [Area(MapTerrain.Clear, 5, 4, 10, 6), Area(under, 5, 0, 10, 20)],
                     [Area(MapTerrain.Clear, 5.002, 4, 9.998, 6), Area(under, 5, 0, 10, 20)],
                     [Area(MapTerrain.Clear, 5, 4, 7.5, 6), Area(MapTerrain.Clear, 7.5, 4, 10, 6), Area(under, 5, 0, 10, 20)]
                 })
        {
            var doc = Doc(regions);
            Goes(doc, (1, 5), (15, 5));
            // Along its edge too
            Goes(doc, (1, 4), (15, 4));
            Assert.IsFalse(MapMovement.Measure(doc, [(1, 5), (15, 5)]).Difficult);
        }
    }

    [TestMethod]
    public void Measure_AcrossDifficultGround_OnlyWhatIsNotClearCounts()
    {
        var doc = Doc(Area(MapTerrain.Difficult, 5, 0, 10, 20), Area(MapTerrain.Clear, 4, 4, 11, 6));

        Assert.IsFalse(MapMovement.Measure(doc, [(1, 5), (15, 5)]).Difficult);
        Assert.IsTrue(MapMovement.Measure(doc, [(1, 8), (15, 8)]).Difficult);
        Assert.IsTrue(MapMovement.Measure(doc, [(7, 5), (7, 8)]).Difficult, "off its side");
    }

    [TestMethod]
    public void Walk_OffTheSideOfABridge_Stopped()
    {
        var doc = Doc(Chasm(), Area(MapTerrain.Clear, 5, 4, 10, 6));

        Stops(doc, 7, 6 - Short, (1, 5), (7, 5), (7, 9));
        // A bridge that ends over the chasm
        Stops(Doc(Chasm(), Area(MapTerrain.Clear, 5, 4, 8, 6)), 8 - Short, 5, (1, 5), (15, 5));
    }

    [TestMethod]
    public void Walk_FromInsideUnderABridge_OutOntoIt()
    {
        var doc = Doc(Chasm(), Area(MapTerrain.Clear, 5, 4, 10, 6));

        Goes(doc, (7.5, 7), (7.5, 5), (1, 5));
    }

    [TestMethod]
    public void Walk_TrapRegionOverAChasm_OpensNothing()
    {
        var alarm = Area(MapTerrain.Normal, 4, 4, 11, 6);
        alarm.Triggers.Add(new MapRegionTriggerDto { Id = Guid.NewGuid() });

        Stops(Doc(Chasm(), alarm), 5 - Short, 5, (1, 5), (15, 5));
        Stops(Doc(Chasm(), Area(MapTerrain.Difficult, 4, 4, 11, 6)), 5 - Short, 5, (1, 5), (15, 5));
    }

    [TestMethod]
    public void Walk_LayerOutOfPlay_ItsRegionsDoNotCount()
    {
        var layer = new MapLayerDto { Id = Guid.NewGuid(), Kind = MapLayerKind.Overlay, VisibleToPlayers = true };
        var chasm = Chasm();
        var bridge = Area(MapTerrain.Clear, 4, 4, 11, 6);
        bridge.LayerId = layer.Id;
        var doc = Doc(chasm, bridge);
        doc.Layers.Add(layer);
        Goes(doc, (1, 5), (15, 5));

        // The bridge collapses
        layer.VisibleToPlayers = false;
        Stops(doc, 5 - Short, 5, (1, 5), (15, 5));

        // And a chasm that isn't there yet stops nothing
        chasm.LayerId = layer.Id;
        Goes(doc, (1, 5), (15, 5));
    }

    [TestMethod]
    public void Walls_ImpassableGround_AddsNoneSoSightLightAndCoverAreUnchanged()
    {
        var doc = Doc(Chasm());
        var walls = MapWallMapping.ToGeometry(doc);
        Assert.HasCount(0, walls);
        var here = new MapFootprint(new MapPoint(2, 3));
        var there = new MapFootprint(new MapPoint(13, 3));

        Assert.IsTrue(MapGeometry.HasLineOfSight(here, there, walls));
        Assert.IsTrue(MapGeometry.IsClear(here.Center, there.Center, walls, WallSense.Light));
        Assert.AreEqual(1.0, MapGeometry.Exposure(here, there, walls).Fraction);
    }

    // ----- Triggers -----

    private static MapRegionDto Falls(MapRegionDto region)
    {
        region.Triggers.Add(new MapRegionTriggerDto { Id = Guid.NewGuid(), When = MapTriggerWhen.TokenEnters });
        region.Triggers.Add(new MapRegionTriggerDto { Id = Guid.NewGuid(), When = MapTriggerWhen.TokenEndsRoundInside });
        return region;
    }

    [TestMethod]
    [DataRow(5, 10)]
    [DataRow(5.002, 9.998)]
    [DataRow(4, 11)]
    public void Triggers_OnABridge_TheChasmBelowDoesNotFire(double from, double to)
    {
        var chasm = Falls(Chasm());
        var doc = Doc(chasm, Area(MapTerrain.Clear, from, 4, to, 6));
        var token = new SceneTokenDto { Id = Guid.NewGuid(), Kind = SceneTokenKind.Character, Character = new(), X = 7, Y = 5 };

        Assert.IsFalse(RegionTriggers.Inside(doc, chasm, 7, 5));
        Assert.IsFalse(RegionTriggers.Crossings(doc, [(1, 5), (15, 5)]).Any(c => c.Region == chasm));
        Assert.HasCount(0, RegionTriggers.RoundEnd(doc, [token]));

        // Over the side
        Assert.IsTrue(RegionTriggers.Inside(doc, chasm, 7, 8));
        var fall = RegionTriggers.Crossings(doc, [(7, 5), (7, 8)]).Single(c => c.Region == chasm);
        Assert.IsTrue(fall.Enters);
        Assert.AreEqual(1, fall.Meters, 1e-6);
        token.Y = 8;
        Assert.HasCount(1, RegionTriggers.RoundEnd(doc, [token]));
    }

    [TestMethod]
    public void Triggers_TrapOnABridge_Fires()
    {
        var trap = Falls(Area(MapTerrain.Normal, 6, 4, 8, 6));
        var doc = Doc(Chasm(), Area(MapTerrain.Clear, 5, 4, 10, 6), trap);

        Assert.IsTrue(RegionTriggers.Inside(doc, trap, 7, 5));
        Assert.AreEqual(2, RegionTriggers.Crossings(doc, [(1, 5), (15, 5)]).Count(c => c.Region == trap));
    }

    // ----- Finding a way -----

    private static IReadOnlyList<MapPoint>? Find(MapDocumentDto doc, double x0, double y0, double x1, double y1) =>
        MapPathfinding.FindPath(new MapPoint(x0, y0), new MapPathGoal { Point = new MapPoint(x1, y1) },
            MapWallMapping.ToGeometry(doc), 1, 20, 20, ground: MapGround.Of(doc));

    private static void FindsAWayThatCanBeWalked(MapDocumentDto doc, double x0, double y0, double x1, double y1)
    {
        var path = Find(doc, x0, y0, x1, y1);
        Assert.IsNotNull(path);
        Goes(doc, path.Select(p => (p.X, p.Y)).ToArray());
    }

    [TestMethod]
    public void FindPath_ImpassableGround_GoesRoundItOrOverTheBridge()
    {
        FindsAWayThatCanBeWalked(Doc(Area(MapTerrain.Impassable, 5, 3, 10, 20)), 2.5, 10.5, 15.5, 10.5);
        FindsAWayThatCanBeWalked(Doc(Pool(10, 10, 6)), 2.5, 10.5, 17.5, 10.5);
        FindsAWayThatCanBeWalked(Doc(Chasm(), Area(MapTerrain.Clear, 5, 4, 10, 5)), 2.5, 15.5, 15.5, 15.5);
        FindsAWayThatCanBeWalked(Doc(Chasm()), 7.5, 10.5, 2.5, 15.5);
    }

    [TestMethod]
    public void FindPath_NoWayOver_Null()
    {
        Assert.IsNull(Find(Doc(Chasm()), 2.5, 10.5, 15.5, 10.5));
        Assert.IsNull(Find(Doc(Area(MapTerrain.Impassable, 5, 3, 10, 20)), 2.5, 10.5, 7.5, 10.5), "into it");
        // Squares that touch at their corners leave no gap
        Assert.IsNull(Find(Doc(Area(MapTerrain.Impassable, 0, 5, 5, 6), Area(MapTerrain.Impassable, 5, 4, 20, 5)), 2.5, 2.5, 7.5, 8.5));
    }

    [TestMethod]
    public void Cut_EndsOnGroundItCanStandOn()
    {
        var doc = Doc(Area(MapTerrain.Impassable, 5, 3, 10, 20));
        var path = Find(doc, 2.5, 10.5, 15.5, 10.5)!;

        for (var meters = 1.0; meters < MapPathfinding.Length(path); meters += 1)
        {
            var cut = MapPathfinding.Cut(path, meters, [], 1, 20, 20, null, MapGround.Of(doc));
            Goes(doc, cut.Select(p => (p.X, p.Y)).ToArray());
        }
    }
}
