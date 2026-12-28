using System;
using System.Collections.Generic;
using System.Linq;

namespace GameMechanics.Map;

/// <summary>
/// Where a path search (<see cref="MapPathfinding.FindPath"/>) ends, in meters: exactly at
/// <see cref="Point"/>, or, with <see cref="Accept"/>, at the middle of the nearest square it accepts
/// (within reach of a target, say).
/// </summary>
public sealed record MapPathGoal
{
    /// <summary>The destination, or what to head for when <see cref="Accept"/> picks the end.</summary>
    public required MapPoint Point { get; init; }

    /// <summary>Null: end exactly at <see cref="Point"/>. Otherwise: end at the middle of the first
    /// square (nearest along the way) this accepts; where the token stands counts too.</summary>
    public Func<MapPoint, bool>? Accept { get; init; }

    /// <summary>With <see cref="Accept"/>: how far from <see cref="Point"/> an accepted point can be
    /// at most (keeps the search's estimate from overshooting).</summary>
    public double AcceptRadius { get; init; }

    /// <summary>
    /// With <see cref="Accept"/>: exact points (not square middles) the way may end at, as a last straight step from
    /// the start or a square's middle near the goal (stage 17: within reach of a target on large squares, where no
    /// square's middle is). Each is used only when <see cref="Accept"/> takes it and nothing stops the step; it costs
    /// <see cref="ApproachPenalty"/> more than its length, so a square's middle that will do, a little farther, wins.
    /// </summary>
    public Func<MapPoint, IEnumerable<MapPoint>>? Approach { get; init; }

    /// <summary>What ending at an <see cref="Approach"/> point costs over its length, in meters (the search's
    /// default: one square).</summary>
    public double? ApproachPenalty { get; init; }
}

/// <summary>
/// The way a token's middle can go from one place to another past the walls, closed doors and impassable
/// ground (<see cref="MapGround"/>) that stop movement (design/BATTLE_MAP.md "Built (stage 10)": an NPC agent's <c>move</c>): a straight
/// line when nothing is in the way, else the shortest way over the grid's squares (A* through the
/// middles of the squares, eight ways, each step checked as <see cref="MapGeometry.PathBlocked"/>
/// checks a move), straightened where a straight line will do. Pure; meters in and out.
/// </summary>
public static class MapPathfinding
{
    /// <summary>
    /// The most squares a search looks at before it gives up (a 200 × 200 map has 40 000). A smaller
    /// map is searched whole, so "no way" there is certain.
    /// </summary>
    public const int MaxExpanded = 40_000;

    /// <summary>
    /// The path from <paramref name="start"/> to <paramref name="goal"/> (its first point is
    /// <paramref name="start"/>, its last the end), or null when none was found within
    /// <paramref name="maxExpanded"/> squares on a grid of <paramref name="widthSquares"/> ×
    /// <paramref name="heightSquares"/> squares of <paramref name="metersPerSquare"/>. A path
    /// that's only <paramref name="start"/> means it's already there (an accepting goal).
    /// Other tokens are no obstacle (moving through them isn't checked anywhere).
    /// </summary>
    public static IReadOnlyList<MapPoint>? FindPath(MapPoint start, MapPathGoal goal, IReadOnlyList<MapWall> walls,
        double metersPerSquare, int widthSquares, int heightSquares, int maxExpanded = MaxExpanded, MapGround? ground = null) =>
        Search(start, goal, walls, metersPerSquare, widthSquares, heightSquares, maxExpanded, ground).Path;

    /// <summary>
    /// <see cref="FindPath"/>, saying whether a search that found nothing gave up (it looked at
    /// <paramref name="maxExpanded"/> squares, fewer than the map has) rather than ran out of places to go.
    /// </summary>
    public static MapPathSearch Search(MapPoint start, MapPathGoal goal, IReadOnlyList<MapWall> walls,
        double metersPerSquare, int widthSquares, int heightSquares, int maxExpanded = MaxExpanded, MapGround? ground = null)
    {
        if (metersPerSquare <= 0 || widthSquares <= 0 || heightSquares <= 0)
            return new MapPathSearch(null, false);
        var index = new WallIndex(walls, metersPerSquare, widthSquares, heightSquares, ground);
        if (goal.Accept == null)
        {
            if (index.IsClear(start, goal.Point))
                return new MapPathSearch([start, goal.Point], false);
        }
        else if (goal.Accept(start))
        {
            return new MapPathSearch([start], false);
        }

        int w = widthSquares, h = heightSquares;
        const int StartNode = -1, GoalNode = -2, FirstApproachNode = -3;
        var mps = metersPerSquare;
        // Exact end points offered by the goal's Approach: node FirstApproachNode - i is approaches[i]
        var approaches = new List<MapPoint>();
        var approachPenalty = goal.ApproachPenalty ?? mps;
        MapPoint At(int node) => node switch
        {
            StartNode => start,
            GoalNode => goal.Point,
            <= FirstApproachNode => approaches[FirstApproachNode - node],
            _ => new MapPoint((node % w + 0.5) * mps, (node / w + 0.5) * mps)
        };
        bool OnMap(MapPoint p) => p.X >= 0 && p.Y >= 0 && p.X <= w * mps && p.Y <= h * mps;
        double Estimate(MapPoint p) => goal.Accept == null
            ? p.DistanceTo(goal.Point)
            : Math.Max(0, p.DistanceTo(goal.Point) - goal.AcceptRadius);
        // The exact goal is joined from squares next to it
        var goalReach = mps * 1.5 + MapGeometry.Epsilon;

        IEnumerable<int> Neighbours(int node)
        {
            int c, r;
            if (node == StartNode)
            {
                c = Math.Clamp((int)Math.Floor(start.X / mps), 0, w - 1);
                r = Math.Clamp((int)Math.Floor(start.Y / mps), 0, h - 1);
                yield return r * w + c;
            }
            else
            {
                c = node % w;
                r = node / w;
            }
            for (var dr = -1; dr <= 1; dr++)
                for (var dc = -1; dc <= 1; dc++)
                {
                    if (dr == 0 && dc == 0)
                        continue;
                    int nc = c + dc, nr = r + dr;
                    if (nc >= 0 && nc < w && nr >= 0 && nr < h)
                        yield return nr * w + nc;
                }
            if (goal.Accept == null && At(node).DistanceTo(goal.Point) <= goalReach)
                yield return GoalNode;
            // The last step to an exact point: from the start, or from a square's middle near the goal
            if (goal.Accept is { } accepts && goal.Approach is { } approach && node >= StartNode
                && (node == StartNode || At(node).DistanceTo(goal.Point) <= goal.AcceptRadius + 2 * mps))
            {
                foreach (var p in approach(At(node)))
                {
                    if (!OnMap(p) || !accepts(p))
                        continue;
                    approaches.Add(p);
                    yield return FirstApproachNode - (approaches.Count - 1);
                }
            }
        }

        var cost = new Dictionary<int, double> { [StartNode] = 0 };
        var parent = new Dictionary<int, int>();
        var closed = new HashSet<int>();
        var open = new PriorityQueue<int, double>();
        open.Enqueue(StartNode, Estimate(start));
        var expanded = 0;
        while (open.TryDequeue(out var node, out _))
        {
            if (!closed.Add(node))
                continue;
            if (node == GoalNode || node <= FirstApproachNode || node >= 0 && goal.Accept is { } accept && accept(At(node)))
            {
                var path = new List<MapPoint>();
                for (var n = node; ; n = parent[n])
                {
                    path.Add(At(n));
                    if (n == StartNode)
                        break;
                }
                path.Reverse();
                return new MapPathSearch(Straighten(path, index), false);
            }
            if (++expanded > maxExpanded)
                return new MapPathSearch(null, true);
            var here = At(node);
            foreach (var next in Neighbours(node))
            {
                if (closed.Contains(next))
                    continue;
                var there = At(next);
                var through = cost[node] + here.DistanceTo(there) + (next <= FirstApproachNode ? approachPenalty : 0);
                if (cost.TryGetValue(next, out var known) && known <= through + MapGeometry.Epsilon)
                    continue;
                if (!index.IsClear(here, there))
                    continue;
                cost[next] = through;
                parent[next] = node;
                open.Enqueue(next, through + Estimate(there));
            }
        }
        return new MapPathSearch(null, false);
    }

    /// <summary>The length of a path in meters.</summary>
    public static double Length(IReadOnlyList<MapPoint> path)
    {
        double length = 0;
        for (var i = 1; i < path.Count; i++)
            length += path[i - 1].DistanceTo(path[i]);
        return length;
    }

    /// <summary>
    /// <paramref name="path"/> cut to its first <paramref name="meters"/>; where the cut falls between
    /// two points it ends at the middle of a square near the cut instead (one it can reach straight from
    /// the last point kept, within the meters, as near the path's end as can be), else at the cut. With
    /// <paramref name="free"/>, only where it says a token may stand (not on another token); when neither
    /// will do, it ends at the last point kept.
    /// </summary>
    public static IReadOnlyList<MapPoint> Cut(IReadOnlyList<MapPoint> path, double meters, IReadOnlyList<MapWall> walls,
        double metersPerSquare, int widthSquares, int heightSquares, Func<MapPoint, bool>? free = null, MapGround? ground = null)
    {
        free ??= _ => true;
        if (path.Count < 2 || meters >= Length(path) - MapGeometry.Epsilon)
            return path;
        var kept = new List<MapPoint> { path[0] };
        double travelled = 0;
        for (var i = 1; i < path.Count; i++)
        {
            var step = path[i - 1].DistanceTo(path[i]);
            if (travelled + step <= meters + MapGeometry.Epsilon)
            {
                kept.Add(path[i]);
                travelled += step;
                continue;
            }
            var cut = path[i - 1] + (path[i] - path[i - 1]) * ((meters - travelled) / step);
            var last = kept[^1];
            var left = meters - travelled;
            var index = new WallIndex(walls, metersPerSquare, widthSquares, heightSquares, ground);
            var mps = metersPerSquare;
            int c0 = (int)Math.Floor(cut.X / mps), r0 = (int)Math.Floor(cut.Y / mps);
            MapPoint? best = null;
            for (var r = r0 - 1; r <= r0 + 1; r++)
                for (var c = c0 - 1; c <= c0 + 1; c++)
                {
                    if (c < 0 || r < 0 || c >= widthSquares || r >= heightSquares)
                        continue;
                    var middle = new MapPoint((c + 0.5) * mps, (r + 0.5) * mps);
                    if (last.DistanceTo(middle) > left + MapMovement.ToleranceMeters / 2 || !free(middle) || !index.IsClear(last, middle))
                        continue;
                    if (best == null || middle.DistanceTo(path[^1]) < best.Value.DistanceTo(path[^1]))
                        best = middle;
                }
            // A square's middle no nearer the end than the last point kept is no progress
            if (best is { } b && b.DistanceTo(path[^1]) < last.DistanceTo(path[^1]) - MapGeometry.Epsilon)
                kept.Add(b);
            else if (free(cut))
                kept.Add(cut);
            break;
        }
        return kept;
    }

    // Drops the points a straight line can skip (the farthest point in view of each one kept)
    private static List<MapPoint> Straighten(List<MapPoint> path, WallIndex index)
    {
        if (path.Count <= 2)
            return path;
        var result = new List<MapPoint> { path[0] };
        var i = 0;
        while (i < path.Count - 1)
        {
            var j = path.Count - 1;
            while (j > i + 1 && !index.IsClear(path[i], path[j]))
                j--;
            result.Add(path[j]);
            i = j;
        }
        return result;
    }

    /// <summary>A path search's result: the path (null: none found), and whether the search gave up.</summary>
    public sealed record MapPathSearch(IReadOnlyList<MapPoint>? Path, bool GaveUp);

    /// <summary>The walls in the squares their boxes touch, so a short step checks only the walls near it, and the
    /// squares near an edge of the impassable ground, so the rest are looked at once.</summary>
    private sealed class WallIndex
    {
        private readonly IReadOnlyList<MapWall> _walls;
        private readonly List<int>?[] _cells;
        private readonly int[] _stamp;
        private int _generation;
        private readonly double _mps;
        private readonly int _w, _h;
        private readonly MapGround? _ground;
        private readonly GroundCell[] _groundCells = [];

        private enum GroundCell : byte { Unknown, Edge, Open, Impassable }

        public WallIndex(IReadOnlyList<MapWall> walls, double mps, int w, int h, MapGround? ground = null)
        {
            _walls = walls;
            _mps = mps;
            _w = w;
            _h = h;
            _cells = new List<int>?[w * h];
            _stamp = new int[walls.Count];
            for (var i = 0; i < walls.Count; i++)
            {
                var (c0, r0, c1, r1) = Box(walls[i].A, walls[i].B);
                for (var r = r0; r <= r1; r++)
                    for (var c = c0; c <= c1; c++)
                        (_cells[r * w + c] ??= []).Add(i);
            }
            if (ground is not { IsOpen: false })
                return;
            _ground = ground;
            _groundCells = new GroundCell[w * h];
            var half = new MapPoint(mps / 2, mps / 2);
            foreach (var (a, b) in ground.Edges())
            {
                var steps = Math.Max(1, (int)Math.Ceiling(a.DistanceTo(b) / half.X));
                for (var s = 0; s <= steps; s++)
                {
                    var p = a + (b - a) * ((double)s / steps);
                    var (c0, r0, c1, r1) = Box(p - half, p + half);
                    for (var r = r0; r <= r1; r++)
                        for (var c = c0; c <= c1; c++)
                            _groundCells[r * w + c] = GroundCell.Edge;
                }
            }
        }

        // The squares (clamped to the grid) a segment's box covers, a little wider for walls on square edges
        private (int C0, int R0, int C1, int R1) Box(MapPoint a, MapPoint b)
        {
            const double Slack = 1e-6;
            int Col(double x) => Math.Clamp((int)Math.Floor(x / _mps), 0, _w - 1);
            int Row(double y) => Math.Clamp((int)Math.Floor(y / _mps), 0, _h - 1);
            return (Col(Math.Min(a.X, b.X) - Slack), Row(Math.Min(a.Y, b.Y) - Slack),
                Col(Math.Max(a.X, b.X) + Slack), Row(Math.Max(a.Y, b.Y) + Slack));
        }

        /// <summary>Whether a token's middle can go straight from <paramref name="a"/> to <paramref name="b"/>.</summary>
        public bool IsClear(MapPoint a, MapPoint b)
        {
            var (c0, r0, c1, r1) = Box(a, b);
            _generation++;
            var near = new List<MapWall>();
            for (var r = r0; r <= r1; r++)
                for (var c = c0; c <= c1; c++)
                {
                    if (_cells[r * _w + c] is not { } list)
                        continue;
                    foreach (var i in list)
                    {
                        if (_stamp[i] == _generation)
                            continue;
                        _stamp[i] = _generation;
                        near.Add(_walls[i]);
                    }
                }
            if (near.Count > 0 && MapGeometry.PathBlocked([a, b], near).Blocked)
                return false;
            return _ground == null || AllOpen(c0, r0, c1, r1) || !_ground.Check([a, b]).Blocked;
        }

        // Whether none of these squares has impassable ground in it or an edge near it
        private bool AllOpen(int c0, int r0, int c1, int r1)
        {
            for (var r = r0; r <= r1; r++)
                for (var c = c0; c <= c1; c++)
                {
                    ref var cell = ref _groundCells[r * _w + c];
                    if (cell == GroundCell.Unknown)
                        cell = _ground!.Contains(new MapPoint((c + 0.5) * _mps, (r + 0.5) * _mps)) ? GroundCell.Impassable : GroundCell.Open;
                    if (cell != GroundCell.Open)
                        return false;
                }
            return true;
        }
    }
}
