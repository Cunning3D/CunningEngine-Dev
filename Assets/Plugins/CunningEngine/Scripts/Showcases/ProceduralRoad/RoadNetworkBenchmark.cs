#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;
using UnityEngine.Splines;
using Object = UnityEngine.Object;

namespace Unity.Splines.Examples
{
    internal static partial class ContinuousSplineImplicitJunctionManager
    {
        [MenuItem("Tools/Cunning/Roads/Audit Repeated Network Apply")]
        private static void AuditRepeatedApply()
        {
            if (IsApplyingChanges || s_PendingSolve != null || s_FlushPending)
                throw new InvalidOperationException("Wait for the current road solve before auditing application.");
            var root = GetOrCreateRoadDataRoot().gameObject;
            var before = RoadNetworkMeshAudit.Capture(root);
            var candidates = s_AppliedCandidates.Values.ToList();
            var existing = s_AppliedCandidates.Keys.Where(j => j != null).ToList();
            var reports = new List<object>();
            try
            {
                IsApplyingChanges = true;
                for (int i = 0; i < 2; i++)
                {
                    s_AppliedCandidates.Clear();
                    ApplyCandidates(candidates, existing);
                    var after = RoadNetworkMeshAudit.Capture(root);
                    reports.Add(new { iteration = i, meshCount = after.Count, differences = RoadNetworkMeshAudit.Compare(before, after) });
                    before = after;
                }
                System.IO.File.WriteAllText("Logs/road-network-apply-consistency.json", Newtonsoft.Json.JsonConvert.SerializeObject(reports));
            }
            finally { IsApplyingChanges = false; }
        }

        [MenuItem("Tools/Cunning/Roads/Audit Solver Determinism")]
        private static void AuditSolverDeterminism()
        {
            var cached = BuildAuthoringSplinePolylines(CollectEligibleRoads());
            var comparisons = new List<object>();
            foreach (var polyline in cached)
            {
                TryBuildAuthoredSplinePolyline(polyline.road, polyline.splineIndex, polyline.spline, out var fresh);
                comparisons.Add(new { id = polyline.road.StableRoadId, polyline.splineIndex,
                    positionsEqual = polyline.positions.SequenceEqual(fresh.positions),
                    parametersEqual = polyline.curveUs.SequenceEqual(fresh.curveUs) });
            }
            var roads = BuildSolverRoads(cached, out _);
            var session = new RoadJunctionSolver.Session();
            string cold = SolverSignature(session.Solve(roads));
            string warm = SolverSignature(session.Solve(roads));
            var edited = roads.OrderByDescending(r => r.points.Count).First();
            int index = edited.points.Count / 2;
            var original = edited.points[index];
            edited.points[index] = new RoadJunctionSolver.Point(original.x + 0.25, original.y, original.z);
            session.Solve(roads);
            edited.points[index] = original;
            string restored = SolverSignature(session.Solve(roads));
            string full = SolverSignature(RoadJunctionSolver.Solve(roads));
            System.IO.File.WriteAllText("Logs/road-solver-determinism.json", Newtonsoft.Json.JsonConvert.SerializeObject(new {
                comparisons, coldEqualsWarm = cold == warm, coldEqualsRestored = cold == restored,
                coldEqualsFull = cold == full, cold, restored, full
            }));
        }

        private static string SolverSignature(List<RoadJunctionSolver.Junction> junctions)
            => Newtonsoft.Json.JsonConvert.SerializeObject(junctions.Select(j => new {
                j.center.x, j.center.y, j.center.z, spans = j.spans.Select(span => new {
                    span.road.id, span.road.splineIndex, span.start, span.end
                }).ToArray()
            }).ToArray());

        [MenuItem("Tools/Cunning/Roads/Inspect Network Benchmark Restoration")]
        private static void InspectBenchmarkRestoration()
        {
            var road = CollectEligibleRoads().OrderByDescending(r => r.Container.Splines.Sum(s => s.GetLength())).First();
            var spline = road.Container.Splines.OrderByDescending(s => s.GetLength()).First();
            var saved = JsonUtility.FromJson<Spline>(System.IO.File.ReadAllText("Temp/road-network-benchmark-spline-before.json"));
            bool knotsEqual = saved.SequenceEqual(spline);
            bool modesEqual = saved.Count == spline.Count && Enumerable.Range(0, saved.Count)
                .All(i => saved.GetTangentMode(i) == spline.GetTangentMode(i)
                    && saved.GetAutoSmoothTension(i).Equals(spline.GetAutoSmoothTension(i)));
            System.IO.File.WriteAllText("Logs/road-network-restoration-audit.json", Newtonsoft.Json.JsonConvert.SerializeObject(new {
                knotsEqual, modesEqual, closedEqual = saved.Closed == spline.Closed,
                scope = "Authored data compared with the most recent benchmark backup; not the baseline preceding the first benchmark."
            }));
        }

        [MenuItem("Tools/Cunning/Roads/Benchmark Current Network Deformation")]
        private static void BenchmarkNetworkDeformation()
        {
            if (IsApplyingChanges || s_PendingSolve != null || s_FlushPending)
                throw new InvalidOperationException("Wait for the current road solve before benchmarking deformation.");
            var road = CollectEligibleRoads().OrderByDescending(r => r.Container.Splines.Sum(s => s.GetLength())).FirstOrDefault();
            if (road == null) throw new InvalidOperationException("No road network available.");
            var spline = road.Container.Splines.OrderByDescending(s => s.GetLength()).First();
            if (spline.Count < 3) throw new InvalidOperationException("The selected road needs an interior control point.");
            var originalSpline = new Spline();
            originalSpline.Copy(spline);
            var original = originalSpline.ToArray();
            System.IO.File.WriteAllText("Temp/road-network-benchmark-spline-before.json", JsonUtility.ToJson(spline));
            var root = GetOrCreateRoadDataRoot().gameObject;
            string baseline = RoadGeometryBenchmark.MeshSignature(root);
            var baselineMeshes = RoadNetworkMeshAudit.Capture(root);
            object[] meshDifferences = Array.Empty<object>();
            int knotIndex = spline.Count / 2;
            var samples = new List<object>();
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var refresh = typeof(LoftRoadBehaviour).GetMethod("OnAfterSplineWasModified", flags);
            var geometry = typeof(LoftRoadBehaviour).GetMethod("TryRefreshImmediateGeometry", flags);
            var downstream = typeof(LoftRoadBehaviour).GetMethod("FlushDeferredDownstreamRefresh", flags);
            bool restoredExactly = false;
            try
            {
                IsApplyingChanges = true;
                for (int i = 0; i < 3; i++)
                {
                    var watch = System.Diagnostics.Stopwatch.StartNew();
                    var knot = original[knotIndex];
                    knot.Position += new Unity.Mathematics.float3(0.25f * (i + 1), 0, 0);
                    spline[knotIndex] = knot;
                    refresh.Invoke(road, new object[] { spline });
                    geometry.Invoke(road, null);
                    downstream.Invoke(road, null);
                    double immediateMilliseconds = watch.Elapsed.TotalMilliseconds;
                    var pipeline = BenchmarkSolveAndApply();
                    bool meshChanged = baseline != RoadGeometryBenchmark.MeshSignature(root);
                    samples.Add(new { immediateMilliseconds, meshChanged, pipeline });
                    if (!meshChanged) throw new InvalidOperationException("Network deformation did not change the mesh.");
                }
            }
            finally
            {
                try
                {
                    spline.Copy(originalSpline);
                    road.MarkSplineGeometryAndDownstreamDirty(road.Container.Splines.ToList().IndexOf(spline));
                    refresh.Invoke(road, new object[] { spline });
                    geometry.Invoke(road, null);
                    downstream.Invoke(road, null);
                    BenchmarkSolveAndApply();
                    restoredExactly = baseline == RoadGeometryBenchmark.MeshSignature(root);
                    meshDifferences = RoadNetworkMeshAudit.Compare(baselineMeshes, RoadNetworkMeshAudit.Capture(root));
                }
                finally
                {
                    IsApplyingChanges = false;
                    s_DirtyRoads.Clear();
                    System.IO.File.WriteAllText("Logs/road-network-deformation-benchmark.json", Newtonsoft.Json.JsonConvert.SerializeObject(new {
                        road = road.name, knotIndex, restoredExactly, meshDifferences, samples,
                        scope = "Actual network deformation; stage timings exclude editor idle delay; solver run synchronously for measurement."
                    }));
                }
            }
            if (!restoredExactly) throw new InvalidOperationException("Restored control points did not restore the original network meshes.");
        }

        private static object BenchmarkSolveAndApply()
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var roads = BuildSolverRoads(BuildAuthoringSplinePolylines(CollectEligibleRoads()), out var sources);
            double snapshotMilliseconds = watch.Elapsed.TotalMilliseconds;
            watch.Restart();
            var solved = s_SolverSession.Solve(roads);
            double solveMilliseconds = watch.Elapsed.TotalMilliseconds;
            watch.Restart();
            var candidates = BuildSolvedCandidates(solved, sources, BuildExplicitJunctionCoverages());
            var existing = Object.FindObjectsByType<JunctionData>(FindObjectsInactive.Exclude, FindObjectsSortMode.None)
                .Where(j => j != null && j.IsImplicitAutoJunction && !j.IsPreview).ToList();
            ApplyCandidates(candidates, existing);
            return new { snapshotMilliseconds, solveMilliseconds, applyMilliseconds = watch.Elapsed.TotalMilliseconds,
                recomputedPairs = s_SolverSession.RecomputedPairs, reusedPairs = s_SolverSession.ReusedPairs,
                junctions = candidates.Count, updatedJunctions = s_UpdatedJunctionCount,
                markersMilliseconds = s_MarkerApplyMilliseconds, roadsMilliseconds = s_RoadRefreshMilliseconds,
                meshesMilliseconds = s_JunctionMeshMilliseconds };
        }
    }
}
#endif
