using System;
using System.Collections.Generic;
using System.Linq;

namespace Unity.Splines.Examples
{
    // Computes junction footprints without modifying authoring curves or depending on Unity state.
    internal static partial class RoadJunctionSolver
    {
        internal const double HeightTolerance = 2.0;
        internal const double CutMargin = 0.25;
        private const double Epsilon = 1e-7;

        internal readonly struct Point
        {
            public readonly double x, y, z;
            public Point(double x, double y, double z) { this.x = x; this.y = y; this.z = z; }
            public static Point operator +(Point a, Point b) => new Point(a.x + b.x, a.y + b.y, a.z + b.z);
            public static Point operator -(Point a, Point b) => new Point(a.x - b.x, a.y - b.y, a.z - b.z);
            public static Point operator *(Point a, double b) => new Point(a.x * b, a.y * b, a.z * b);
        }

        internal sealed class Road
        {
            public long id;
            public int splineIndex;
            public bool closed;
            public readonly List<Point> points = new List<Point>();
            public readonly List<double> parameters = new List<double>();
            public double leftWidth, rightWidth;
            internal double[] distances;
            public double Length => distances[distances.Length - 1];
        }

        internal sealed class Span
        {
            public Road road;
            public double start, end;
            public double StartParameter => ParameterAt(road, start);
            public double EndParameter => ParameterAt(road, end);
        }

        internal sealed class Junction
        {
            public Point center;
            public readonly List<Span> spans = new List<Span>();
        }

        private sealed class Segment
        {
            public Road road;
            public int index;
            public Point a, b;
            public Point[] polygon;
            public double minX, maxX, minZ, maxZ, minY, maxY, dx, dz, inverseLengthSquared;
            public double Parameter(Point p) => Parameter(p.x, p.z);
            public double Parameter(double x, double z) => Clamp(((x - a.x) * dx + (z - a.z) * dz) * inverseLengthSquared, 0, 1);
            public double Height(Point p) => a.y + (b.y - a.y) * Parameter(p);
            public double Distance(XzPoint p) => road.distances[index] + Parameter(p.x, p.z) * (road.distances[index + 1] - road.distances[index]);
        }

        private readonly struct XzPoint
        {
            public readonly double x, z;
            public XzPoint(double x, double z) { this.x = x; this.z = z; }
            public static XzPoint operator +(XzPoint a, XzPoint b) => new XzPoint(a.x + b.x, a.z + b.z);
            public static XzPoint operator -(XzPoint a, XzPoint b) => new XzPoint(a.x - b.x, a.z - b.z);
            public static XzPoint operator *(XzPoint a, double b) => new XzPoint(a.x * b, a.z * b);
        }

        private readonly struct Overlap
        {
            public readonly double aStart, aEnd, bStart, bEnd;
            public readonly Point seed;
            public readonly bool seeded;
            public Overlap(double aStart, double aEnd, double bStart, double bEnd, Point seed, bool seeded)
            { this.aStart = aStart; this.aEnd = aEnd; this.bStart = bStart; this.bEnd = bEnd; this.seed = seed; this.seeded = seeded; }
        }

        internal static List<Junction> Solve(IReadOnlyList<Road> input, System.Threading.CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var roads = input.OrderBy(r => r.id).ThenBy(r => r.splineIndex).ToList();
            var segments = new List<Segment>();
            foreach (Road road in roads) BuildSegments(road, segments);
            segments.Sort(CompareSegments);
            return SolveSegments(segments, cancellationToken).Finish();
        }

        private static int CompareSegments(Segment a, Segment b)
        {
            int order = a.minX.CompareTo(b.minX);
            if (order == 0) order = a.road.id.CompareTo(b.road.id);
            if (order == 0) order = a.road.splineIndex.CompareTo(b.road.splineIndex);
            return order != 0 ? order : a.index.CompareTo(b.index);
        }

        private static IntervalGroups SolveSegments(List<Segment> segments, System.Threading.CancellationToken cancellationToken)
            => SolveRanges(segments.Count, (start, end) => SolveSegmentRange(segments, start, end, cancellationToken), cancellationToken);

        private static IntervalGroups SolveSegmentRange(List<Segment> segments, int start, int end, System.Threading.CancellationToken cancellationToken)
        {
            var groups = new IntervalGroups();
            for (int i = start; i < end; i++)
            {
                if ((i & 63) == 0) cancellationToken.ThrowIfCancellationRequested();
                Segment a = segments[i];
                for (int j = i + 1; j < segments.Count && segments[j].minX <= a.maxX + Epsilon; j++)
                {
                    Segment b = segments[j];
                    if (a.minZ > b.maxZ + Epsilon || b.minZ > a.maxZ + Epsilon || AreNeighbours(a, b)) continue;
                    if (Intersect(a, b, out Overlap overlap)) groups.Add(a.road, b.road, overlap);
                }
            }
            return groups;
        }

        private static void BuildSegments(Road road, List<Segment> segments)
        {
            if (road.points.Count < 2 || road.parameters.Count != road.points.Count)
                throw new ArgumentException("A road requires matching point and parameter arrays.");
            road.distances = new double[road.points.Count];
            for (int i = 1; i < road.points.Count; i++)
            {
                Point delta = road.points[i] - road.points[i - 1];
                road.distances[i] = road.distances[i - 1] + Math.Sqrt(delta.x * delta.x + delta.y * delta.y + delta.z * delta.z);
            }
            for (int i = 0; i + 1 < road.points.Count; i++)
            {
                Point a = road.points[i], b = road.points[i + 1], d = b - a;
                double length = Math.Sqrt(d.x * d.x + d.z * d.z);
                if (length <= Epsilon) continue;
                Point normal = new Point(-d.z / length, 0, d.x / length);
                var polygon = new[] { a - normal * road.rightWidth, b - normal * road.rightWidth,
                    b + normal * road.leftWidth, a + normal * road.leftWidth };
                segments.Add(new Segment { road = road, index = i, a = a, b = b, polygon = polygon,
                    dx = d.x, dz = d.z, inverseLengthSquared = 1.0 / (d.x * d.x + d.z * d.z),
                    minY = Math.Min(a.y, b.y), maxY = Math.Max(a.y, b.y),
                    minX = Math.Min(Math.Min(polygon[0].x, polygon[1].x), Math.Min(polygon[2].x, polygon[3].x)),
                    maxX = Math.Max(Math.Max(polygon[0].x, polygon[1].x), Math.Max(polygon[2].x, polygon[3].x)),
                    minZ = Math.Min(Math.Min(polygon[0].z, polygon[1].z), Math.Min(polygon[2].z, polygon[3].z)),
                    maxZ = Math.Max(Math.Max(polygon[0].z, polygon[1].z), Math.Max(polygon[2].z, polygon[3].z)) });
            }
        }

        private static bool AreNeighbours(Segment a, Segment b)
        {
            if (a.road != b.road) return false;
            if (Math.Abs(a.index - b.index) <= 1) return true;
            if (a.road.closed && Math.Abs(a.index - b.index) == a.road.points.Count - 2) return true;
            double gap = Math.Max(a.road.distances[a.index], b.road.distances[b.index])
                - Math.Min(a.road.distances[a.index + 1], b.road.distances[b.index + 1]);
            return gap < 2 * Math.Max(a.road.leftWidth, a.road.rightWidth);
        }

        private static bool Intersect(Segment a, Segment b, out Overlap overlap)
        {
            overlap = default;
            if (a.minY > b.maxY + HeightTolerance || b.minY > a.maxY + HeightTolerance) return false;
            int planeCount = a.maxY - b.minY <= HeightTolerance && b.maxY - a.minY <= HeightTolerance ? 4 : 6;
            System.Span<XzPoint> polygon = stackalloc XzPoint[32];
            System.Span<XzPoint> output = stackalloc XzPoint[32];
            for (int i = 0; i < 4; i++) polygon[i] = new XzPoint(a.polygon[i].x, a.polygon[i].z);
            int count = 4;
            for (int plane = 0; plane < planeCount; plane++)
            {
                int outputCount = 0;
                bool planar = plane < 4;
                Point origin = planar ? b.polygon[plane] : default;
                Point edgeEnd = planar ? b.polygon[(plane + 1) % 4] : default;
                double edgeX = edgeEnd.x - origin.x, edgeZ = edgeEnd.z - origin.z;
                XzPoint previous = polygon[count - 1];
                double previousDistance = planar ? edgeX * (previous.z - origin.z) - edgeZ * (previous.x - origin.x)
                    : HeightClipDistance(a, b, plane, previous);
                for (int i = 0; i < count; i++)
                {
                    XzPoint current = polygon[i];
                    double distance = planar ? edgeX * (current.z - origin.z) - edgeZ * (current.x - origin.x)
                        : HeightClipDistance(a, b, plane, current);
                    if ((distance >= -Epsilon) != (previousDistance >= -Epsilon))
                        output[outputCount++] = previous + (current - previous) * Clamp(previousDistance / (previousDistance - distance), 0, 1);
                    if (distance >= -Epsilon) output[outputCount++] = current;
                    previous = current;
                    previousDistance = distance;
                }
                if (outputCount == 0) return false;
                var swap = polygon; polygon = output; output = swap;
                count = outputCount;
            }
            Project(a, polygon, count, out double aStart, out double aEnd);
            Project(b, polygon, count, out double bStart, out double bEnd);
            bool seeded = TrySeed(a, b, out Point seed);
            overlap = new Overlap(aStart, aEnd, bStart, bEnd, seed, seeded);
            return true;
        }

        private static double HeightClipDistance(Segment a, Segment b, int plane, XzPoint p)
        {
            double difference = a.a.y + (a.b.y - a.a.y) * a.Parameter(p.x, p.z)
                - (b.a.y + (b.b.y - b.a.y) * b.Parameter(p.x, p.z));
            return HeightTolerance + (plane == 4 ? -difference : difference);
        }

        private static void Project(Segment segment, System.Span<XzPoint> polygon, int count, out double start, out double end)
        {
            start = double.PositiveInfinity; end = double.NegativeInfinity;
            for (int i = 0; i < count; i++) { double distance = segment.Distance(polygon[i]); start = Math.Min(start, distance); end = Math.Max(end, distance); }
        }

        private static bool TrySeed(Segment a, Segment b, out Point seed)
        {
            Point r = a.b - a.a, s = b.b - b.a;
            double denominator = Cross(r, s);
            double scale = Math.Sqrt((r.x * r.x + r.z * r.z) * (s.x * s.x + s.z * s.z));
            seed = default;
            if (Math.Abs(denominator) <= Epsilon * scale) return false;
            double t = Cross(b.a - a.a, s) / denominator, u = Cross(b.a - a.a, r) / denominator;
            if (t >= -Epsilon && t <= 1 + Epsilon && u >= -Epsilon && u <= 1 + Epsilon)
            {
                Point pa = a.a + r * Clamp(t, 0, 1), pb = b.a + s * Clamp(u, 0, 1);
                if (Math.Abs(pa.y - pb.y) < HeightTolerance) { seed = (pa + pb) * 0.5; return true; }
            }
            return EndpointSeed(a, b, out seed) || EndpointSeed(b, a, out seed);
        }

        private static bool EndpointSeed(Segment source, Segment target, out Point seed)
        {
            seed = default;
            if (source.road.closed) return false;
            for (int side = 0; side < 2; side++)
            {
                if (side == 0 ? source.index != 0 : source.index != source.road.points.Count - 2) continue;
                Point p = side == 0 ? source.a : source.b;
                if (Math.Abs(p.y - target.Height(p)) >= HeightTolerance) continue;
                bool inside = true;
                for (int edge = 0; edge < 4; edge++)
                    inside &= Cross(target.polygon[(edge + 1) % 4] - target.polygon[edge], p - target.polygon[edge]) >= -Epsilon;
                if (inside) { seed = p; return true; }
            }
            return false;
        }

        private sealed class IntervalGroups
        {
            private sealed class Run
            {
                public double start, end;
                public int component;
            }
            private readonly Dictionary<Road, List<Run>> runs = new Dictionary<Road, List<Run>>();
            private readonly List<int> parents = new List<int>();
            private readonly List<(int component, Point point)> seeds = new List<(int, Point)>();

            private int Find(int index)
            {
                while (parents[index] != index) { parents[index] = parents[parents[index]]; index = parents[index]; }
                return index;
            }

            private int Union(int a, int b)
            {
                if (a < 0) return Find(b);
                a = Find(a); b = Find(b);
                int root = Math.Min(a, b);
                parents[Math.Max(a, b)] = root;
                return root;
            }

            public void Add(Road a, Road b, Overlap overlap)
            {
                int component = AddSpan(a, overlap.aStart, overlap.aEnd, -1);
                component = AddSpan(b, overlap.bStart, overlap.bEnd, component);
                if (overlap.seeded) seeds.Add((component, overlap.seed));
            }

            private int AddSpan(Road road, double start, double end, int component)
            {
                if (!runs.TryGetValue(road, out var entries)) runs.Add(road, entries = new List<Run>());
                int low = 0, high = entries.Count;
                while (low < high)
                {
                    int middle = (low + high) / 2;
                    if (entries[middle].end + 2 * CutMargin + Epsilon < start) low = middle + 1;
                    else high = middle;
                }
                if (low == entries.Count || entries[low].start > end + 2 * CutMargin + Epsilon)
                {
                    if (component < 0) { component = parents.Count; parents.Add(component); }
                    entries.Insert(low, new Run { start = start, end = end, component = component });
                    return component;
                }
                Run merged = entries[low];
                component = Union(component, merged.component);
                merged.start = Math.Min(start, merged.start); merged.end = Math.Max(end, merged.end);
                int next = low + 1;
                while (next < entries.Count && entries[next].start <= merged.end + 2 * CutMargin + Epsilon)
                {
                    component = Union(component, entries[next].component);
                    merged.end = Math.Max(merged.end, entries[next].end);
                    next++;
                }
                if (next > low + 1) entries.RemoveRange(low + 1, next - low - 1);
                merged.component = component;
                return component;
            }

            public void Merge(IntervalGroups source)
            {
                var components = new Dictionary<int, int>();
                foreach (var pair in source.runs)
                    foreach (var run in pair.Value)
                    {
                        int root = source.Find(run.component);
                        if (!components.TryGetValue(root, out int component)) component = -1;
                        components[root] = AddSpan(pair.Key, run.start, run.end, component);
                    }
                foreach (var seed in source.seeds) seeds.Add((components[source.Find(seed.component)], seed.point));
            }

            public List<Junction> Finish()
            {
                var counts = new Dictionary<int, int>();
                foreach (var seed in seeds)
                {
                    int root = Find(seed.component);
                    counts.TryGetValue(root, out int count); counts[root] = count + 1;
                }
                var junctions = new Dictionary<int, Junction>();
                foreach (var seed in seeds)
                {
                    int root = Find(seed.component);
                    if (!junctions.TryGetValue(root, out var junction)) junctions.Add(root, junction = new Junction());
                    junction.center += seed.point * (1.0 / counts[root]);
                }
                foreach (var road in runs.Keys.OrderBy(r => r.id).ThenBy(r => r.splineIndex))
                    foreach (var run in runs[road])
                        if (junctions.TryGetValue(Find(run.component), out var junction))
                            junction.spans.Add(new Span { road = road, start = Math.Max(0, run.start - CutMargin),
                                end = Math.Min(road.Length, run.end + CutMargin) });
                return junctions.Values.OrderBy(j => j.spans[0].road.id).ThenBy(j => j.spans[0].road.splineIndex)
                    .ThenBy(j => j.spans[0].start).ToList();
            }
        }

        private static double Cross(Point a, Point b) => a.x * b.z - a.z * b.x;
        private static double Clamp(double value, double min, double max) => Math.Max(min, Math.Min(max, value));
        private static double ParameterAt(Road road, double distance)
        {
            int index = Array.BinarySearch(road.distances, Clamp(distance, 0, road.Length));
            if (index >= 0) return road.parameters[index];
            index = ~index;
            double t = (distance - road.distances[index - 1]) / (road.distances[index] - road.distances[index - 1]);
            return road.parameters[index - 1] + t * (road.parameters[index] - road.parameters[index - 1]);
        }
    }
}
