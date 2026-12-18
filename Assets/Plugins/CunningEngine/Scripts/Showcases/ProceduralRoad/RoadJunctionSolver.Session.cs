using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace Unity.Splines.Examples
{
    internal static partial class RoadJunctionSolver
    {
        // Owns immutable road snapshots and pair results for sequential background solves.
        internal sealed class Session
        {
            private sealed class PreparedRoad
            {
                public Road road;
                public readonly List<Segment> segments = new List<Segment>();
            }
            private Dictionary<(long, int), PreparedRoad> prepared = new Dictionary<(long, int), PreparedRoad>();
            private Dictionary<(PreparedRoad, PreparedRoad), IntervalGroups> pairs = new Dictionary<(PreparedRoad, PreparedRoad), IntervalGroups>();
            public int RecomputedPairs { get; private set; }
            public int ReusedPairs { get; private set; }

            public List<Junction> Solve(IReadOnlyList<Road> input, CancellationToken cancellationToken = default)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var nextPrepared = new Dictionary<(long, int), PreparedRoad>();
                var currentRoads = new Dictionary<Road, Road>();
                foreach (Road current in input.OrderBy(r => r.id).ThenBy(r => r.splineIndex))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var key = (current.id, current.splineIndex);
                    if (!prepared.TryGetValue(key, out var cached) || !Matches(cached.road, current))
                    {
                        cached = new PreparedRoad { road = Copy(current) };
                        BuildSegments(cached.road, cached.segments);
                        cached.segments.Sort(CompareSegments);
                    }
                    nextPrepared.Add(key, cached);
                    currentRoads.Add(cached.road, current);
                    current.distances = cached.road.distances;
                }
                var ordered = nextPrepared.Values.OrderBy(r => r.road.id).ThenBy(r => r.road.splineIndex).ToArray();
                var nextPairs = new Dictionary<(PreparedRoad, PreparedRoad), IntervalGroups>();
                var combined = new IntervalGroups();
                int recomputed = 0, reused = 0;
                for (int a = 0; a < ordered.Length; a++)
                    for (int b = a; b < ordered.Length; b++)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var key = (ordered[a], ordered[b]);
                        if (!pairs.TryGetValue(key, out var result))
                        {
                            result = a == b ? SolveSegments(ordered[a].segments, cancellationToken)
                                : SolveCrossRoads(ordered[a].segments, ordered[b].segments, cancellationToken);
                            recomputed++;
                        }
                        else reused++;
                        nextPairs.Add(key, result);
                        combined.Merge(result);
                    }
                var junctions = combined.Finish();
                foreach (var junction in junctions)
                    foreach (var span in junction.spans) span.road = currentRoads[span.road];
                cancellationToken.ThrowIfCancellationRequested();
                prepared = nextPrepared;
                pairs = nextPairs;
                RecomputedPairs = recomputed;
                ReusedPairs = reused;
                return junctions;
            }

            private static bool Matches(Road a, Road b)
            {
                if (a.closed != b.closed || a.leftWidth != b.leftWidth || a.rightWidth != b.rightWidth
                    || a.points.Count != b.points.Count || a.parameters.Count != b.parameters.Count) return false;
                for (int i = 0; i < a.points.Count; i++)
                {
                    Point p = a.points[i], q = b.points[i];
                    if (p.x != q.x || p.y != q.y || p.z != q.z || a.parameters[i] != b.parameters[i]) return false;
                }
                return true;
            }

            private static Road Copy(Road source)
            {
                var road = new Road { id = source.id, splineIndex = source.splineIndex, closed = source.closed,
                    leftWidth = source.leftWidth, rightWidth = source.rightWidth };
                road.points.AddRange(source.points);
                road.parameters.AddRange(source.parameters);
                return road;
            }

            private static IntervalGroups SolveCrossRoads(List<Segment> a, List<Segment> b, CancellationToken cancellationToken)
                => SolveRanges(a.Count, (start, end) => SolveCrossRange(a, b, start, end, cancellationToken), cancellationToken);

            private static IntervalGroups SolveCrossRange(List<Segment> a, List<Segment> b, int start, int end, CancellationToken cancellationToken)
            {
                var groups = new IntervalGroups();
                int first = 0;
                for (int i = start; i < end; i++)
                {
                    if ((i & 63) == 0) cancellationToken.ThrowIfCancellationRequested();
                    Segment left = a[i];
                    while (first < b.Count && b[first].maxX < left.minX - Epsilon) first++;
                    for (int j = first; j < b.Count && b[j].minX <= left.maxX + Epsilon; j++)
                    {
                        Segment right = b[j];
                        if (right.maxX < left.minX - Epsilon || left.minZ > right.maxZ + Epsilon || right.minZ > left.maxZ + Epsilon) continue;
                        bool forward = CompareSegments(left, right) <= 0;
                        Segment from = forward ? left : right, to = forward ? right : left;
                        if (Intersect(from, to, out Overlap overlap)) groups.Add(from.road, to.road, overlap);
                    }
                }
                return groups;
            }
        }
    }
}
