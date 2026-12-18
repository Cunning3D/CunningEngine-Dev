#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Splines.Extension;
using UnityEngine;
using UnityEngine.Splines;
using Unity.Mathematics;
using Object = UnityEngine.Object;

namespace Unity.Splines.Examples
{
    internal static partial class ContinuousSplineImplicitJunctionManager
    {
        private const string RoadDataRootName = "Road_Data";
        private const string ImplicitJunctionObjectName = "Road_Junction_Implicit";
        private const float SignatureMatchDistance = 12f;
        private const float CurveUEpsilon = 0.0001f;
        private const float BoundaryAlignmentWarningDistance = 0.02f;

        private static readonly Dictionary<LoftRoadBehaviour, HashSet<int>> s_DirtyRoads =
            new Dictionary<LoftRoadBehaviour, HashSet<int>>();

        private static bool s_Registered;
        private static bool s_FlushPending;
        private const double SolveIdleDelaySeconds = 0.15;
        private static double s_LastEnqueueTime;
        private static long s_RequestVersion;
        private static PendingSolve s_PendingSolve;
        private static readonly RoadJunctionSolver.Session s_SolverSession = new RoadJunctionSolver.Session();
        private static readonly Dictionary<JunctionData, ImplicitJunctionCandidate> s_AppliedCandidates = new Dictionary<JunctionData, ImplicitJunctionCandidate>();
        private static int s_UpdatedJunctionCount;
        private static Dictionary<RoadSplineHandle, ulong> s_AppliedRoadInputs = new Dictionary<RoadSplineHandle, ulong>();

        private sealed class PendingSolve
        {
            public readonly System.Threading.CancellationTokenSource cancellation = new System.Threading.CancellationTokenSource();
            public long version;
            public double snapshotMilliseconds, solveMilliseconds;
            public int sampleCount, recomputedPairs, reusedPairs;
            public Dictionary<RoadJunctionSolver.Road, AuthoringSplinePolyline> sources;
            public System.Threading.Tasks.Task<List<RoadJunctionSolver.Junction>> task;
        }

        internal static bool IsApplyingChanges { get; private set; }

        private readonly struct RoadSplineHandle : IEquatable<RoadSplineHandle>
        {
            public readonly long roadId;
            public readonly int splineIndex;

            public RoadSplineHandle(long roadId, int splineIndex)
            {
                this.roadId = roadId;
                this.splineIndex = splineIndex;
            }

            public bool Equals(RoadSplineHandle other)
            {
                return roadId == other.roadId && splineIndex == other.splineIndex;
            }

            public override bool Equals(object obj)
            {
                return obj is RoadSplineHandle other && Equals(other);
            }

            public override int GetHashCode()
            {
                unchecked
                {
                    return (roadId.GetHashCode() * 397) ^ splineIndex;
                }
            }

            public override string ToString()
            {
                return $"{roadId}:{splineIndex}";
            }
        }

        private sealed class AuthoringSplinePolyline
        {
            public LoftRoadBehaviour road;
            public int splineIndex;
            public Spline spline;
            public float width;
            public readonly List<Vector3> positions = new List<Vector3>();
            public readonly List<float> curveUs = new List<float>();
            public Rect boundsXZ;
        }

        private sealed class BoundaryAnchor
        {
            public LoftRoadBehaviour road;
            public int splineIndex;
            public float curveU;
            public Vector3 position;
            public float width;
            public bool includeInConnectedRoads;
            public long markerId;
            public RoadMarkerBoundaryRole boundaryRole;
            public int occurrence;

            public RoadSplineHandle Handle => new RoadSplineHandle(road.StableRoadId, splineIndex);
        }

        private sealed class ImplicitJunctionCandidate
        {
            public Vector3 center;
            public readonly List<BoundaryAnchor> boundaries = new List<BoundaryAnchor>();
            public string Signature => string.Join("|", boundaries.Select(b => b.Handle).Distinct()
                .OrderBy(h => h.roadId).ThenBy(h => h.splineIndex).Select(h => h.ToString()));
        }

        private sealed class ExplicitJunctionCoverage
        {
            public Vector3 center;
            public float radius;
            public readonly HashSet<RoadSplineHandle> connectedSplines = new HashSet<RoadSplineHandle>();
        }

        internal static void EnqueueRoad(LoftRoadBehaviour road, int splineIndex)
        {
            if (IsApplyingChanges)
            {
                return;
            }

            if (road != null)
            {
                if (!s_DirtyRoads.TryGetValue(road, out HashSet<int> dirtySplineIndices))
                {
                    dirtySplineIndices = new HashSet<int>();
                    s_DirtyRoads.Add(road, dirtySplineIndices);
                }

                dirtySplineIndices.Add(splineIndex >= 0 ? splineIndex : -1);
            }

            s_PendingSolve?.cancellation.Cancel();
            s_RequestVersion++;
            s_LastEnqueueTime = EditorApplication.timeSinceStartup;
            s_FlushPending = true;
            Register();
        }

        internal static void NotifyRoadDestroyed(LoftRoadBehaviour road)
        {
            if (road != null)
            {
                s_DirtyRoads.Remove(road);
            }

            s_PendingSolve?.cancellation.Cancel();
            s_RequestVersion++;
            s_LastEnqueueTime = EditorApplication.timeSinceStartup;
            s_FlushPending = true;
            Register();
        }

        private static void Register()
        {
            if (s_Registered)
            {
                return;
            }

            EditorApplication.update += FlushOnEditorUpdate;
            s_Registered = true;
        }

        private static void FlushOnEditorUpdate()
        {
            if (IsApplyingChanges || EditorApplication.isCompiling || EditorApplication.isUpdating || GUIUtility.hotControl != 0) return;
            if (s_PendingSolve != null)
            {
                if (!s_PendingSolve.task.IsCompleted) return;
                PendingSolve completed = s_PendingSolve;
                s_PendingSolve = null;
                completed.cancellation.Dispose();
                if (completed.task.IsFaulted)
                {
                    Debug.LogException(completed.task.Exception);
                    if (completed.version == s_RequestVersion) s_FlushPending = false;
                    return;
                }
                if (!completed.task.IsCanceled && completed.version == s_RequestVersion)
                {
                    try
                    {
                        IsApplyingChanges = true;
                        var preApplyInteraction = RoadRuntimePerformance.Consume();
                        long resultStarted = RoadRuntimePerformance.Start();
                        var candidates = BuildSolvedCandidates(completed.task.Result, completed.sources, BuildExplicitJunctionCoverages());
                        var existing = Object.FindObjectsByType<JunctionData>(FindObjectsInactive.Exclude, FindObjectsSortMode.None)
                            .Where(j => j != null && j.IsImplicitAutoJunction && !j.IsPreview).ToList();
                        double preparationMilliseconds = RoadRuntimePerformance.Elapsed(resultStarted);
                        var applyWatch = System.Diagnostics.Stopwatch.StartNew();
                        ApplyCandidates(candidates, existing);
                        double applyMilliseconds = applyWatch.Elapsed.TotalMilliseconds;
                        double reportEnqueueMilliseconds = 0;
                        long appliedAt = RoadRuntimePerformance.Start();
                        RoadGizmoProfiler.ObserveAutomaticApply();
                        UnityEditor.EditorApplication.CallbackFunction observeNextUpdate = null;
                        observeNextUpdate = () => {
                            EditorApplication.update -= observeNextUpdate;
                            double nextUpdateMilliseconds = RoadRuntimePerformance.Elapsed(appliedAt);
                            RoadPerformanceReportWriter.Enqueue("Logs/road-junction-editor-latency.json", new {
                                completed.version, recordedAtUtc = DateTime.UtcNow.ToString("O"),
                                preparationMilliseconds, applyMilliseconds, reportEnqueueMilliseconds, nextUpdateMilliseconds,
                                editorCompiling = EditorApplication.isCompiling, editorUpdating = EditorApplication.isUpdating
                            });
                        };
                        EditorApplication.update += observeNextUpdate;
                        long reportStarted = RoadRuntimePerformance.Start();
                        RoadPerformanceReportWriter.Enqueue("Logs/road-junction-performance.json", new {
                            completed.version, completed.sampleCount, completed.snapshotMilliseconds, completed.solveMilliseconds,
                            completed.recomputedPairs, completed.reusedPairs, updatedJunctions = s_UpdatedJunctionCount,
                            preparationMilliseconds, applyMilliseconds, junctions = candidates.Count,
                            markersMilliseconds = s_MarkerApplyMilliseconds, roadsMilliseconds = s_RoadRefreshMilliseconds,
                            meshesMilliseconds = s_JunctionMeshMilliseconds, preApplyInteraction,
                            interaction = RoadRuntimePerformance.Consume()
                        });
                        reportEnqueueMilliseconds = RoadRuntimePerformance.Elapsed(reportStarted);
                        s_DirtyRoads.Clear();
                        s_FlushPending = false;
                    }
                    catch (Exception error) { s_FlushPending = false; Debug.LogException(error); }
                    finally { IsApplyingChanges = false; }
                }
            }
            if (!s_FlushPending || EditorApplication.timeSinceStartup - s_LastEnqueueTime < SolveIdleDelaySeconds) return;
            var snapshotWatch = System.Diagnostics.Stopwatch.StartNew();
            var polylines = BuildAuthoringSplinePolylines(CollectEligibleRoads());
            var roads = BuildSolverRoads(polylines, out var sources);
            var pending = new PendingSolve { version = s_RequestVersion, sources = sources,
                sampleCount = roads.Sum(r => r.points.Count), snapshotMilliseconds = snapshotWatch.Elapsed.TotalMilliseconds };
            s_PendingSolve = pending;
            pending.task = System.Threading.Tasks.Task.Run(() => {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                var result = s_SolverSession.Solve(roads, pending.cancellation.Token);
                pending.recomputedPairs = s_SolverSession.RecomputedPairs;
                pending.reusedPairs = s_SolverSession.ReusedPairs;
                pending.solveMilliseconds = watch.Elapsed.TotalMilliseconds;
                return result;
            }, pending.cancellation.Token);
        }

        private static void Flush()
        {
            if (IsApplyingChanges)
            {
                return;
            }

            s_PendingSolve?.cancellation.Cancel();
            s_RequestVersion++;
            s_FlushPending = false;
            try
            {
                IsApplyingChanges = true;
                FlushImpl();
            }
            finally
            {
                IsApplyingChanges = false;
                s_DirtyRoads.Clear();
            }
        }

        private static void FlushImpl()
        {
            List<LoftRoadBehaviour> roads = CollectEligibleRoads();
            List<JunctionData> implicitJunctions = Object.FindObjectsByType<JunctionData>(FindObjectsInactive.Exclude, FindObjectsSortMode.None)
                .Where(junction => junction != null && junction.IsImplicitAutoJunction && !junction.IsPreview)
                .ToList();

            if (roads.Count == 0)
            {
                DestroyImplicitJunctions(implicitJunctions, new Dictionary<LoftRoadBehaviour, HashSet<int>>());
                return;
            }

            List<AuthoringSplinePolyline> polylines = BuildAuthoringSplinePolylines(roads);
            List<ExplicitJunctionCoverage> explicitCoverages = BuildExplicitJunctionCoverages();
            List<ImplicitJunctionCandidate> candidates = BuildImplicitJunctionCandidates(polylines, explicitCoverages);
            ApplyCandidates(candidates, implicitJunctions);
        }

        private static List<LoftRoadBehaviour> CollectEligibleRoads()
        {
            GameObject roadDataRoot = GameObject.Find(RoadDataRootName);
            if (roadDataRoot == null)
            {
                return new List<LoftRoadBehaviour>();
            }

            Transform roadDataTransform = roadDataRoot.transform;
            LoftRoadBehaviour[] allRoads = Object.FindObjectsByType<LoftRoadBehaviour>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
            List<LoftRoadBehaviour> eligibleRoads = new List<LoftRoadBehaviour>(allRoads.Length);
            foreach (LoftRoadBehaviour road in allRoads)
            {
                if (road == null || road.transform == null || !road.transform.IsChildOf(roadDataTransform))
                {
                    continue;
                }

                if (road.Container == null || road.Container.Splines == null || road.Container.Splines.Count == 0)
                {
                    continue;
                }

                _ = road.StableRoadId;
                eligibleRoads.Add(road);
            }

            return eligibleRoads;
        }

        private sealed class SampleCache
        {
            public AuthoringSplinePolyline polyline;
            public Matrix4x4 matrix;
            public BezierKnot[] knots;
            public bool closed;
            public float spacing;
        }
        private static readonly Dictionary<RoadSplineHandle, SampleCache> s_SampleCache = new Dictionary<RoadSplineHandle, SampleCache>();

        private static bool MatchesSampleCache(SampleCache cache, LoftRoadBehaviour road, Spline spline, float width, float spacing)
        {
            if (cache.polyline.road != road || cache.polyline.spline != spline || cache.closed != spline.Closed
                || cache.polyline.width != width || cache.spacing != spacing || !cache.matrix.Equals(road.transform.localToWorldMatrix)
                || cache.knots.Length != spline.Count) return false;
            for (int i = 0; i < cache.knots.Length; i++) if (!cache.knots[i].Equals(spline[i])) return false;
            return true;
        }

        private static List<AuthoringSplinePolyline> BuildAuthoringSplinePolylines(List<LoftRoadBehaviour> roads)
        {
            List<AuthoringSplinePolyline> polylines = new List<AuthoringSplinePolyline>();
            var live = new HashSet<RoadSplineHandle>();
            foreach (LoftRoadBehaviour road in roads)
            {
                IReadOnlyList<Spline> splines = road.Container?.Splines;
                if (splines == null)
                {
                    continue;
                }

                for (int splineIndex = 0; splineIndex < splines.Count; splineIndex++)
                {
                    Spline spline = splines[splineIndex];
                    if (spline == null || spline.Count < 2)
                    {
                        continue;
                    }

                    var key = new RoadSplineHandle(road.StableRoadId, splineIndex);
                    live.Add(key);
                    float width = ResolveRoadWidth(road, splineIndex);
                    TryGetRoadData(road, splineIndex, out LoftRoadExtensionData roadData);
                    float spacing = Mathf.Min(0.25f, ResolveImplicitJunctionSampleInterval(roadData));
                    if (s_SampleCache.TryGetValue(key, out var cached) && MatchesSampleCache(cached, road, spline, width, spacing))
                    {
                        polylines.Add(cached.polyline);
                        continue;
                    }
                    if (TryBuildAuthoredSplinePolyline(road, splineIndex, spline, out AuthoringSplinePolyline polyline))
                    {
                        polylines.Add(polyline);
                        var knots = new BezierKnot[spline.Count];
                        for (int i = 0; i < knots.Length; i++) knots[i] = spline[i];
                        s_SampleCache[key] = new SampleCache { polyline = polyline, knots = knots, closed = spline.Closed,
                            matrix = road.transform.localToWorldMatrix, spacing = spacing };
                    }
                }
            }

            foreach (var key in s_SampleCache.Keys.Where(key => !live.Contains(key)).ToArray()) s_SampleCache.Remove(key);
            return polylines;
        }

        private static bool TryBuildAuthoredSplinePolyline(
            LoftRoadBehaviour road,
            int splineIndex,
            Spline spline,
            out AuthoringSplinePolyline polyline)
        {
            polyline = null;
            float width = ResolveRoadWidth(road, splineIndex);
            TryGetRoadData(road, splineIndex, out LoftRoadExtensionData roadData);
            float desiredSpacing = Mathf.Min(0.25f, ResolveImplicitJunctionSampleInterval(roadData));
            List<float> denseCurveUs = new List<float>(128);
            List<float> denseLengths = new List<float>(128);
            List<float> curveUs = new List<float>(Mathf.Max(32, spline.Count * 2));
            var sampler = new RoadSplineSampler(spline);
            BuildArcLengthResampledCurveUs(road.transform, sampler, spline, desiredSpacing, curveUs, denseCurveUs, denseLengths);

            polyline = new AuthoringSplinePolyline
            {
                road = road,
                splineIndex = splineIndex,
                spline = spline,
                width = width,
            };

            float minX = float.PositiveInfinity;
            float minZ = float.PositiveInfinity;
            float maxX = float.NegativeInfinity;
            float maxZ = float.NegativeInfinity;

            Matrix4x4 localToWorld = road.transform.localToWorldMatrix;
            float previousCurveU = float.NegativeInfinity;
            Vector3 previousPosition = default;
            bool hasPrevious = false;
            for (int index = 0; index < curveUs.Count; index++)
            {
                float curveU = Mathf.Clamp01(curveUs[index]);
                if (hasPrevious && Mathf.Abs(curveU - previousCurveU) <= 1e-7f)
                {
                    continue;
                }

                Vector3 position = localToWorld.MultiplyPoint3x4(sampler.EvaluatePosition(curveU));
                if (hasPrevious && curveU < 1f && Vector3.Distance(previousPosition, position) <= 0.00001f)
                {
                    previousCurveU = curveU;
                    continue;
                }

                polyline.curveUs.Add(curveU);
                polyline.positions.Add(position);
                minX = Mathf.Min(minX, position.x);
                minZ = Mathf.Min(minZ, position.z);
                maxX = Mathf.Max(maxX, position.x);
                maxZ = Mathf.Max(maxZ, position.z);
                previousCurveU = curveU;
                previousPosition = position;
                hasPrevious = true;
            }

            if (polyline.positions.Count < 2)
            {
                polyline = null;
                return false;
            }

            polyline.boundsXZ = Rect.MinMaxRect(minX, minZ, maxX, maxZ);
            return true;
        }

        private static float ResolveImplicitJunctionSampleInterval(LoftRoadExtensionData roadData)
        {
            return Mathf.Max(0.05f, roadData?.algorithmParameters != null ? roadData.algorithmParameters.sampleInterval : 1f);
        }

        private static void BuildArcLengthResampledCurveUs(
            Transform roadTransform,
            RoadSplineSampler sampler,
            Spline spline,
            float sampleInterval,
            List<float> curveUs,
            List<float> denseCurveUs,
            List<float> denseLengths)
        {
            curveUs.Clear();
            curveUs.Add(0f);
            curveUs.Add(1f);

            for (int knotIndex = 0; knotIndex < spline.Count; knotIndex++)
            {
                curveUs.Add(LoftRoadBehaviour.ComputeKnotCurveU(spline, knotIndex));
            }

            BuildWholeSplineArcLengthTable(roadTransform, sampler, Mathf.Max(0.01f, sampleInterval * 0.25f), denseCurveUs, denseLengths);
            float totalLength = denseLengths.Count > 0 ? denseLengths[denseLengths.Count - 1] : 0f;
            for (float targetDistance = sampleInterval; targetDistance < totalLength - sampleInterval * 0.5f; targetDistance += sampleInterval)
            {
                curveUs.Add(EvaluateCurveUAtArcDistance(denseCurveUs, denseLengths, targetDistance));
            }

            curveUs.Sort();
        }

        private static void BuildWholeSplineArcLengthTable(
            Transform roadTransform,
            RoadSplineSampler sampler,
            float desiredStepLength,
            List<float> curveUs,
            List<float> cumulativeLengths)
        {
            curveUs.Clear();
            cumulativeLengths.Clear();

            if (roadTransform == null)
            {
                return;
            }

            float estimatedLength = EstimateSplineLength(roadTransform, sampler, 96);
            int resolution = Mathf.Clamp(
                Mathf.CeilToInt(Mathf.Max(estimatedLength, desiredStepLength) / Mathf.Max(0.1f, desiredStepLength)),
                24,
                512);

            curveUs.Add(0f);
            cumulativeLengths.Add(0f);

            Vector3 previous = roadTransform.TransformPoint(sampler.EvaluatePosition(0f));
            float accumulated = 0f;
            for (int stepIndex = 1; stepIndex <= resolution; stepIndex++)
            {
                float curveU = stepIndex / (float)resolution;
                Vector3 current = roadTransform.TransformPoint(sampler.EvaluatePosition(curveU));
                accumulated += Vector3.Distance(previous, current);
                curveUs.Add(curveU);
                cumulativeLengths.Add(accumulated);
                previous = current;
            }
        }

        private static List<ExplicitJunctionCoverage> BuildExplicitJunctionCoverages()
        {
            JunctionData[] junctions = Object.FindObjectsByType<JunctionData>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
            List<ExplicitJunctionCoverage> coverages = new List<ExplicitJunctionCoverage>();
            foreach (JunctionData junction in junctions)
            {
                if (junction == null || junction.IsPreview || junction.IsImplicitAutoJunction || junction.connectedRoads == null || junction.connectedRoads.Count == 0)
                {
                    continue;
                }

                ExplicitJunctionCoverage coverage = new ExplicitJunctionCoverage
                {
                    center = junction.GetJunctionCenter(),
                    radius = 0f,
                };

                foreach (JunctionData.ConnectedRoad connectedRoad in junction.connectedRoads)
                {
                    if (connectedRoad?.roadBehaviour == null)
                    {
                        continue;
                    }

                    coverage.connectedSplines.Add(new RoadSplineHandle(connectedRoad.roadBehaviour.StableRoadId, connectedRoad.splineIndex));
                    float radius = Vector3.Distance(coverage.center, connectedRoad.GetConnectionPoint()) + Mathf.Max(connectedRoad.width, 3f);
                    coverage.radius = Mathf.Max(coverage.radius, radius);
                }

                if (coverage.connectedSplines.Count > 0)
                {
                    coverage.radius = Mathf.Max(coverage.radius, 4f);
                    coverages.Add(coverage);
                }
            }

            return coverages;
        }

        private static List<RoadJunctionSolver.Road> BuildSolverRoads(List<AuthoringSplinePolyline> polylines,
            out Dictionary<RoadJunctionSolver.Road, AuthoringSplinePolyline> sources)
        {
            var roads = new List<RoadJunctionSolver.Road>();
            sources = new Dictionary<RoadJunctionSolver.Road, AuthoringSplinePolyline>();
            foreach (AuthoringSplinePolyline polyline in polylines)
            {
                TryGetRoadData(polyline.road, polyline.splineIndex, out LoftRoadExtensionData data);
                float outer = (data != null && data.enableCurb ? data.curbWidth : 0f)
                    + (data != null && data.enableRoadEdge ? data.roadEdgeWidth : 0f);
                var road = new RoadJunctionSolver.Road {
                    id = polyline.road.StableRoadId, splineIndex = polyline.splineIndex, closed = polyline.spline.Closed,
                    leftWidth = polyline.width * 0.5 + outer + Math.Max(0, data?.leftSidewalkWidth.DefaultValue ?? 0),
                    rightWidth = polyline.width * 0.5 + outer + Math.Max(0, data?.rightSidewalkWidth.DefaultValue ?? 0)
                };
                for (int i = 0; i < polyline.positions.Count; i++)
                {
                    Vector3 position = polyline.positions[i];
                    road.points.Add(new RoadJunctionSolver.Point(position.x, position.y, position.z));
                    road.parameters.Add(polyline.curveUs[i]);
                }
                roads.Add(road);
                sources.Add(road, polyline);
            }
            return roads;
        }

        private static List<ImplicitJunctionCandidate> BuildImplicitJunctionCandidates(
            List<AuthoringSplinePolyline> polylines, List<ExplicitJunctionCoverage> explicitCoverages)
        {
            var roads = BuildSolverRoads(polylines, out var sources);
            return BuildSolvedCandidates(RoadJunctionSolver.Solve(roads), sources, explicitCoverages);
        }

        private static List<ImplicitJunctionCandidate> BuildSolvedCandidates(List<RoadJunctionSolver.Junction> solvedJunctions,
            Dictionary<RoadJunctionSolver.Road, AuthoringSplinePolyline> sources, List<ExplicitJunctionCoverage> explicitCoverages)
        {
            var result = new List<ImplicitJunctionCandidate>();
            foreach (RoadJunctionSolver.Junction solved in solvedJunctions)
            {
                var candidate = new ImplicitJunctionCandidate {
                    center = new Vector3((float)solved.center.x, (float)solved.center.y, (float)solved.center.z)
                };
                var occurrences = new Dictionary<RoadJunctionSolver.Road, int>();
                foreach (RoadJunctionSolver.Span span in solved.spans)
                {
                    AuthoringSplinePolyline source = sources[span.road];
                    if (source.road == null) continue;
                    occurrences.TryGetValue(span.road, out int occurrence);
                    occurrences[span.road] = occurrence + 1;
                    float lower = (float)span.StartParameter, upper = (float)span.EndParameter;
                    AddSolvedBoundary(candidate, source, lower, true, occurrence);
                    AddSolvedBoundary(candidate, source, upper, false, occurrence);
                }
                if (candidate.boundaries.Count(b => b.includeInConnectedRoads) >= 2
                    && !IsCoveredByExplicitJunction(candidate, explicitCoverages)) result.Add(candidate);
            }
            return result;
        }

        [MenuItem("Tools/Cunning/Roads/Inspect Current Junctions")]
        internal static void InspectCurrentJunctions()
        {
            var polylines = BuildAuthoringSplinePolylines(CollectEligibleRoads());
            var roads = BuildSolverRoads(polylines, out var sources);
            var coverages = BuildExplicitJunctionCoverages();
            var solved = RoadJunctionSolver.Solve(roads);
            var snapshot = new {
                roads = roads.Select(r => new { r.id, r.splineIndex, name = sources[r].road.name, r.closed, r.leftWidth, r.rightWidth,
                    points = r.points.Select((p, i) => new[] { p.x, p.y, p.z, r.parameters[i] }).ToArray() }).ToArray(),
                solved = solved.Select(j => new { center = new[] { j.center.x, j.center.y, j.center.z },
                    spans = j.spans.Select(s => new { s.road.id, s.road.splineIndex, s.start, s.end, s.StartParameter, s.EndParameter }).ToArray() }).ToArray(),
                explicitCoverages = coverages.Select(c => new { center = new[] { c.center.x, c.center.y, c.center.z }, c.radius,
                    roads = c.connectedSplines.Select(h => h.ToString()).ToArray() }).ToArray(),
                acceptedCount = BuildImplicitJunctionCandidates(polylines, coverages).Count,
                existing = Object.FindObjectsByType<JunctionData>(FindObjectsInactive.Exclude, FindObjectsSortMode.None)
                    .Select(j => new { j.name, j.IsImplicitAutoJunction, j.IsPreview, j.ImplicitAutoSignature, mouths = j.connectedRoads.Count }).ToArray()
            };
            System.IO.Directory.CreateDirectory("Logs");
            System.IO.File.WriteAllText("Logs/road-junction-scene-snapshot.json", Newtonsoft.Json.JsonConvert.SerializeObject(snapshot));
            Debug.Log($"Junction inspection: {roads.Count} splines, {solved.Count} solved regions; snapshot in Logs/road-junction-scene-snapshot.json");
        }

        private static void AddSolvedBoundary(ImplicitJunctionCandidate candidate, AuthoringSplinePolyline source,
            float curveU, bool lower, int occurrence)
        {
            candidate.boundaries.Add(new BoundaryAnchor {
                road = source.road, splineIndex = source.splineIndex, curveU = curveU,
                position = source.road.EvaluateSplineWorldPosition(source.splineIndex, curveU), width = source.width,
                includeInConnectedRoads = lower ? curveU > CurveUEpsilon : curveU < 1f - CurveUEpsilon,
                boundaryRole = lower ? RoadMarkerBoundaryRole.LowerCurveU : RoadMarkerBoundaryRole.UpperCurveU,
                occurrence = occurrence
            });
        }

        private static bool IsCoveredByExplicitJunction(ImplicitJunctionCandidate candidate, List<ExplicitJunctionCoverage> explicitCoverages)
        {
            foreach (ExplicitJunctionCoverage coverage in explicitCoverages)
            {
                if (Vector3.Distance(candidate.center, coverage.center) > coverage.radius)
                {
                    continue;
                }

                int overlapCount = 0;
                foreach (RoadSplineHandle handle in candidate.boundaries.Select(b => b.Handle).Distinct())
                {
                    if (coverage.connectedSplines.Contains(handle))
                    {
                        overlapCount++;
                    }
                }

                if (overlapCount >= 2)
                {
                    return true;
                }
            }

            return false;
        }

        private static double s_MarkerApplyMilliseconds, s_RoadRefreshMilliseconds, s_JunctionMeshMilliseconds;

        [MenuItem("Tools/Cunning/Roads/Benchmark Current Junction Apply")]
        private static void BenchmarkCurrentApply()
        {
            if (IsApplyingChanges || s_PendingSolve != null || s_FlushPending)
                throw new InvalidOperationException("Wait for the current road solve before benchmarking application.");
            if (s_AppliedCandidates.Count == 0)
                throw new InvalidOperationException("No solved junction candidates available.");
            var candidates = s_AppliedCandidates.Values.ToList();
            var existing = s_AppliedCandidates.Keys.Where(j => j != null).ToList();
            var samples = new List<object>();
            try
            {
                IsApplyingChanges = true;
                for (int i = 0; i < 3; i++)
                {
                    s_AppliedCandidates.Clear();
                    int collectionsBefore = GC.CollectionCount(0);
                    RoadRuntimePerformance.Consume();
                    ApplyCandidates(candidates, existing);
                    int gen0Collections = GC.CollectionCount(0) - collectionsBefore;
                    samples.Add(new { gen0Collections, junctions = s_UpdatedJunctionCount, markersMilliseconds = s_MarkerApplyMilliseconds,
                        roadsMilliseconds = s_RoadRefreshMilliseconds, meshesMilliseconds = s_JunctionMeshMilliseconds, phases = RoadRuntimePerformance.Consume() });
                }
                System.IO.File.WriteAllText("Logs/road-junction-apply-benchmark.json", Newtonsoft.Json.JsonConvert.SerializeObject(samples));
            }
            finally { IsApplyingChanges = false; }
        }

        private static void ApplyCandidates(List<ImplicitJunctionCandidate> candidates, List<JunctionData> existingImplicitJunctions, Transform outputRoot = null)
        {
            var phaseWatch = System.Diagnostics.Stopwatch.StartNew();
            Dictionary<LoftRoadBehaviour, HashSet<int>> dirtyRoads = new Dictionary<LoftRoadBehaviour, HashSet<int>>();
            List<JunctionData> remaining = new List<JunctionData>(existingImplicitJunctions);
            Transform roadDataRoot = outputRoot != null ? outputRoot : GetOrCreateRoadDataRoot();
            var changed = new List<(JunctionData junction, ImplicitJunctionCandidate candidate)>();
            var currentInputs = CaptureCandidateRoadInputs(candidates);

            foreach (ImplicitJunctionCandidate candidate in candidates)
            {
                JunctionData junction = FindBestExistingMatch(candidate, remaining);
                if (junction == null)
                {
                    GameObject junctionObject = new GameObject(ImplicitJunctionObjectName);
                    junctionObject.transform.SetParent(roadDataRoot, true);
                    junction = junctionObject.AddComponent<JunctionData>();
                }

                remaining.Remove(junction);
                if (CanReuseAppliedCandidate(junction, candidate, currentInputs)) continue;
                ApplyCandidateToJunction(candidate, junction, dirtyRoads);
                changed.Add((junction, candidate));
            }

            DestroyImplicitJunctions(remaining, dirtyRoads);
            s_MarkerApplyMilliseconds = phaseWatch.Elapsed.TotalMilliseconds;
            if (outputRoot == null && changed.Count > 0)
            {
                var junctions = Object.FindObjectsOfType<JunctionData>().Where(junction => !junction.IsPreview).ToArray();
                if (CommitEditableSegments(CollectEligibleRoads(), junctions, true)) return;
            }

            phaseWatch.Restart();
            RefreshDirtyRoads(dirtyRoads);
            s_RoadRefreshMilliseconds = phaseWatch.Elapsed.TotalMilliseconds;
            phaseWatch.Restart();
            s_UpdatedJunctionCount = changed.Count;
            foreach (var item in changed)
            {
                item.junction.UpdateJunctionMesh();
                s_AppliedCandidates[item.junction] = item.candidate;
            }
            s_JunctionMeshMilliseconds = phaseWatch.Elapsed.TotalMilliseconds;
            foreach (var junction in s_AppliedCandidates.Keys.Where(j => j == null).ToArray()) s_AppliedCandidates.Remove(junction);
            s_AppliedRoadInputs = changed.Count > 0 || remaining.Count > 0 ? CaptureCandidateRoadInputs(candidates) : currentInputs;
        }

        private static Dictionary<RoadSplineHandle, ulong> CaptureCandidateRoadInputs(List<ImplicitJunctionCandidate> candidates)
        {
            var inputs = new Dictionary<RoadSplineHandle, ulong>();
            foreach (var candidate in candidates)
                foreach (var boundary in candidate.boundaries)
                    if (!inputs.ContainsKey(boundary.Handle))
                        inputs.Add(boundary.Handle, boundary.road.ComputeSplineInputFingerprint(boundary.splineIndex));
            return inputs;
        }

        private static bool CanReuseAppliedCandidate(JunctionData junction, ImplicitJunctionCandidate candidate,
            Dictionary<RoadSplineHandle, ulong> currentInputs)
        {
            if (!s_AppliedCandidates.TryGetValue(junction, out var previous)
                || !previous.center.Equals(candidate.center) || previous.boundaries.Count != candidate.boundaries.Count) return false;
            for (int i = 0; i < candidate.boundaries.Count; i++)
            {
                BoundaryAnchor current = candidate.boundaries[i], old = previous.boundaries[i];
                if (current.road != old.road || current.splineIndex != old.splineIndex || current.curveU != old.curveU
                    || !current.position.Equals(old.position) || current.width != old.width || current.boundaryRole != old.boundaryRole
                    || current.occurrence != old.occurrence || current.includeInConnectedRoads != old.includeInConnectedRoads) return false;
                if (!s_AppliedRoadInputs.TryGetValue(current.Handle, out ulong previousInput)
                    || previousInput != currentInputs[current.Handle]) return false;
            }
            return true;
        }

        private static JunctionData FindBestExistingMatch(ImplicitJunctionCandidate candidate, List<JunctionData> existingJunctions)
        {
            JunctionData bestMatch = null;
            float bestDistance = float.PositiveInfinity;
            string signature = candidate.Signature;
            foreach (JunctionData junction in existingJunctions)
            {
                if (junction == null || !string.Equals(junction.ImplicitAutoSignature, signature, StringComparison.Ordinal))
                {
                    continue;
                }

                float distance = Vector3.Distance(junction.transform.position, candidate.center);
                if (distance > SignatureMatchDistance || distance >= bestDistance)
                {
                    continue;
                }

                bestDistance = distance;
                bestMatch = junction;
            }

            return bestMatch;
        }

        private static void ApplyCandidateToJunction(
            ImplicitJunctionCandidate candidate,
            JunctionData junction,
            Dictionary<LoftRoadBehaviour, HashSet<int>> dirtyRoads)
        {
            List<JunctionData.ConnectedRoad> previousConnections = junction.connectedRoads != null
                ? junction.connectedRoads.Where(connectedRoad => connectedRoad?.roadBehaviour != null).ToList()
                : new List<JunctionData.ConnectedRoad>();

            HashSet<RoadSplineHandle> previousHandles = new HashSet<RoadSplineHandle>();
            foreach (JunctionData.ConnectedRoad previousConnection in previousConnections)
            {
                if (previousConnection?.roadBehaviour == null)
                {
                    continue;
                }

                RoadSplineHandle handle = new RoadSplineHandle(previousConnection.roadBehaviour.StableRoadId, previousConnection.splineIndex);
                if (!previousHandles.Add(handle))
                {
                    continue;
                }

            }

            List<BoundaryAnchor> boundaryAnchors = candidate.boundaries;
            List<BoundaryAnchor> connectedRoadAnchors = boundaryAnchors
                .Where(anchor => anchor.includeInConnectedRoads)
                .OrderBy(anchor => Mathf.Atan2(anchor.position.z - candidate.center.z, anchor.position.x - candidate.center.x))
                .ToList();

            if (connectedRoadAnchors.Count == 0)
            {
                connectedRoadAnchors = boundaryAnchors
                    .OrderBy(anchor => Mathf.Atan2(anchor.position.z - candidate.center.z, anchor.position.x - candidate.center.x))
                    .ToList();
            }

            junction.connectedRoads = new List<JunctionData.ConnectedRoad>(connectedRoadAnchors.Count);
            HashSet<RoadSplineHandle> newHandles = new HashSet<RoadSplineHandle>();
            Dictionary<RoadSplineHandle, LoftRoadBehaviour> handleRoads = new Dictionary<RoadSplineHandle, LoftRoadBehaviour>();
            Dictionary<RoadSplineHandle, HashSet<long>> usedMarkerIdsByHandle = new Dictionary<RoadSplineHandle, HashSet<long>>();
            var markerBindings = new Dictionary<BoundaryAnchor, (long markerId, float cachedCurveU, int preferredKnotIndex)>();

            for (int anchorIndex = 0; anchorIndex < boundaryAnchors.Count; anchorIndex++)
            {
                BoundaryAnchor anchor = boundaryAnchors[anchorIndex];
                long markerId = anchor.road.EnsureJunctionMarkerAtCurveU(
                    anchor.splineIndex, anchor.curveU, junction, true, anchor.boundaryRole, anchor.occurrence);

                float cachedCurveU = anchor.curveU;
                int cachedPreferredKnotIndex = 0;
                if (anchor.road.TryGetRoadMarker(markerId, out RoadMarker marker))
                {
                    cachedCurveU = marker.curveU;
                    cachedPreferredKnotIndex = marker.preferredKnotIndex;
                    anchor.curveU = marker.curveU;
                    anchor.position = anchor.road.EvaluateSplineWorldPosition(anchor.splineIndex, marker.curveU);
                }

                markerBindings[anchor] = (markerId, cachedCurveU, cachedPreferredKnotIndex);
                if (!usedMarkerIdsByHandle.TryGetValue(anchor.Handle, out HashSet<long> usedMarkerIds))
                {
                    usedMarkerIds = new HashSet<long>();
                    usedMarkerIdsByHandle.Add(anchor.Handle, usedMarkerIds);
                }

                usedMarkerIds.Add(markerId);
                handleRoads[anchor.Handle] = anchor.road;
                AddDirtyRoad(dirtyRoads, anchor.road, anchor.splineIndex);
                newHandles.Add(anchor.Handle);
                if (!anchor.road.connectedJunctions.Contains(junction))
                {
                    anchor.road.connectedJunctions.Add(junction);
                }
            }

            for (int anchorIndex = 0; anchorIndex < connectedRoadAnchors.Count; anchorIndex++)
            {
                BoundaryAnchor anchor = connectedRoadAnchors[anchorIndex];
                (long markerId, float cachedCurveU, int preferredKnotIndex) binding =
                    markerBindings[anchor];

                junction.connectedRoads.Add(new JunctionData.ConnectedRoad
                {
                    roadBehaviour = anchor.road,
                    splineIndex = anchor.splineIndex,
                    knotIndex = binding.preferredKnotIndex,
                    markerId = binding.markerId,
                    cachedCurveU = binding.cachedCurveU,
                    cachedPreferredKnotIndex = binding.preferredKnotIndex,
                    width = ResolveRoadWidth(anchor.road, anchor.splineIndex)
                });
            }

            foreach (RoadSplineHandle previousHandle in previousHandles)
            {
                if (newHandles.Contains(previousHandle))
                {
                    continue;
                }

                for (int connectionIndex = 0; connectionIndex < previousConnections.Count; connectionIndex++)
                {
                    JunctionData.ConnectedRoad previousConnection = previousConnections[connectionIndex];
                    if (previousConnection?.roadBehaviour == null)
                    {
                        continue;
                    }

                    if (previousConnection.roadBehaviour.StableRoadId != previousHandle.roadId
                        || previousConnection.splineIndex != previousHandle.splineIndex)
                    {
                        continue;
                    }

                    previousConnection.roadBehaviour.connectedJunctions.Remove(junction);
                    break;
                }
            }

            HashSet<RoadSplineHandle> cleanupHandles = new HashSet<RoadSplineHandle>(previousHandles);
            cleanupHandles.UnionWith(newHandles);
            foreach (RoadSplineHandle cleanupHandle in cleanupHandles)
            {
                if (!handleRoads.TryGetValue(cleanupHandle, out LoftRoadBehaviour cleanupRoad))
                {
                    cleanupRoad = previousConnections
                        .Where(connection => connection?.roadBehaviour != null)
                        .Select(connection => connection.roadBehaviour)
                        .FirstOrDefault(road => road != null && road.StableRoadId == cleanupHandle.roadId);
                }

                if (cleanupRoad == null)
                {
                    continue;
                }

                usedMarkerIdsByHandle.TryGetValue(cleanupHandle, out HashSet<long> usedMarkerIds);
                cleanupRoad.RemoveUnusedJunctionMarkersForJunction(junction, cleanupHandle.splineIndex, usedMarkerIds);
                AddDirtyRoad(dirtyRoads, cleanupRoad, cleanupHandle.splineIndex);
            }

            junction.transform.position = candidate.center;
            junction.SortConnectedRoads();
            RealignConnectedRoadCaches(junction);
            junction.SetImplicitAutoState(true, candidate.Signature);
            EditorUtility.SetDirty(junction);
        }

        private static void RealignConnectedRoadCaches(JunctionData junction)
        {
            if (junction?.connectedRoads == null)
            {
                return;
            }

            for (int index = 0; index < junction.connectedRoads.Count; index++)
            {
                JunctionData.ConnectedRoad connectedRoad = junction.connectedRoads[index];
                if (connectedRoad?.roadBehaviour == null
                    || !connectedRoad.roadBehaviour.TryResolveConnectedRoadBinding(
                        connectedRoad.markerId,
                        connectedRoad.splineIndex,
                        connectedRoad.knotIndex,
                        connectedRoad.cachedCurveU,
                        connectedRoad.cachedPreferredKnotIndex,
                        out _,
                        out RoadMarker marker,
                        out float curveU,
                        out int preferredKnotIndex))
                {
                    continue;
                }

                Vector3 markerPosition = connectedRoad.roadBehaviour.EvaluateSplineWorldPosition(connectedRoad.splineIndex, curveU);
                Vector3 connectionPoint = connectedRoad.GetConnectionPoint();
                if (Vector3.Distance(markerPosition, connectionPoint) > BoundaryAlignmentWarningDistance)
                {
                    Debug.LogWarning(
                        $"Implicit junction boundary misalignment detected on {connectedRoad.roadBehaviour.name} spline {connectedRoad.splineIndex}; forcing marker cache alignment.");
                }

                if (marker != null)
                {
                    connectedRoad.markerId = marker.markerId;
                }

                connectedRoad.cachedCurveU = curveU;
                connectedRoad.cachedPreferredKnotIndex = preferredKnotIndex;
                connectedRoad.knotIndex = preferredKnotIndex;
            }
        }

        private static float EvaluateCurveUAtArcDistance(List<float> curveUs, List<float> cumulativeLengths, float targetDistance)
        {
            if (curveUs == null || cumulativeLengths == null || curveUs.Count == 0 || curveUs.Count != cumulativeLengths.Count)
            {
                return 0f;
            }

            if (targetDistance <= 0f)
            {
                return curveUs[0];
            }

            float totalLength = cumulativeLengths[cumulativeLengths.Count - 1];
            if (targetDistance >= totalLength)
            {
                return curveUs[curveUs.Count - 1];
            }

            int upperIndex = RoadArcLengthLookup.FindUpperSample(cumulativeLengths, targetDistance);

            if (upperIndex >= cumulativeLengths.Count)
            {
                return curveUs[curveUs.Count - 1];
            }

            int lowerIndex = Mathf.Max(0, upperIndex - 1);
            float lowerDistance = cumulativeLengths[lowerIndex];
            float upperDistance = cumulativeLengths[upperIndex];
            float lerp = upperDistance - lowerDistance > 1e-5f
                ? Mathf.InverseLerp(lowerDistance, upperDistance, targetDistance)
                : 0f;
            return Mathf.Lerp(curveUs[lowerIndex], curveUs[upperIndex], lerp);
        }

        private static void DestroyImplicitJunctions(
            List<JunctionData> junctions,
            Dictionary<LoftRoadBehaviour, HashSet<int>> dirtyRoads)
        {
            if (junctions == null)
            {
                return;
            }

            foreach (JunctionData junction in junctions)
            {
                if (junction == null)
                {
                    continue;
                }

                if (junction.connectedRoads != null)
                {
                    foreach (JunctionData.ConnectedRoad connectedRoad in junction.connectedRoads)
                    {
                        if (connectedRoad?.roadBehaviour == null)
                        {
                            continue;
                        }

                        connectedRoad.roadBehaviour.RemoveJunctionMarkersForJunction(junction, connectedRoad.splineIndex);
                        connectedRoad.roadBehaviour.connectedJunctions.Remove(junction);
                        AddDirtyRoad(dirtyRoads, connectedRoad.roadBehaviour, connectedRoad.splineIndex);
                    }
                }

                Object.DestroyImmediate(junction.gameObject);
            }
        }

        private static bool s_CaptureRoadRefreshDetails;
        private static readonly List<object> s_RoadRefreshDetails = new List<object>();

        private static void RefreshDirtyRoads(Dictionary<LoftRoadBehaviour, HashSet<int>> dirtyRoads)
        {
            s_RoadRefreshDetails.Clear();
            if (dirtyRoads.Count == 0)
            {
                return;
            }

            using (LoftRoadBehaviour.SuppressConnectedJunctionUpdatesScope())
            {
                foreach (KeyValuePair<LoftRoadBehaviour, HashSet<int>> pair in dirtyRoads)
                {
                    LoftRoadBehaviour road = pair.Key;
                    if (road == null)
                    {
                        continue;
                    }

                    bool refreshRequired = false;
                    foreach (int splineIndex in pair.Value)
                        refreshRequired |= road.PrepareJunctionRoadRefresh(splineIndex);
                    if (refreshRequired)
                    {
                        road.LoftAllRoads();
                        if (s_CaptureRoadRefreshDetails)
                            s_RoadRefreshDetails.Add(new { road = road.name, instanceId = road.GetInstanceID(), phases = road.LastRefreshTiming });
                    }
                }
            }
        }

        private static void AddDirtyRoad(
            Dictionary<LoftRoadBehaviour, HashSet<int>> dirtyRoads,
            LoftRoadBehaviour road,
            int splineIndex)
        {
            if (road == null)
            {
                return;
            }

            if (!dirtyRoads.TryGetValue(road, out HashSet<int> dirtySplineIndices))
            {
                dirtySplineIndices = new HashSet<int>();
                dirtyRoads.Add(road, dirtySplineIndices);
            }

            dirtySplineIndices.Add(splineIndex);
        }

        private static Transform GetOrCreateRoadDataRoot()
        {
            GameObject roadDataRoot = GameObject.Find(RoadDataRootName);
            if (roadDataRoot == null)
            {
                roadDataRoot = new GameObject(RoadDataRootName);
            }

            return roadDataRoot.transform;
        }

        private static bool TryGetRoadData(LoftRoadBehaviour road, int splineIndex, out LoftRoadExtensionData data)
        {
            data = null;
            return road != null && road.TryGetCookedRoadData(splineIndex, out data);
        }

        private static float ResolveRoadWidth(LoftRoadBehaviour road, int splineIndex)
        {
            if (!TryGetRoadData(road, splineIndex, out var roadExtensionData)) return 5f;

            return roadExtensionData.CarriagewayWidth;
        }

        private static float EstimateSplineLength(Transform roadTransform, RoadSplineSampler sampler, int steps)
        {
            Vector3 previous = roadTransform.TransformPoint(sampler.EvaluatePosition(0f));
            float total = 0f;
            for (int stepIndex = 1; stepIndex <= steps; stepIndex++)
            {
                float curveU = stepIndex / (float)steps;
                Vector3 current = roadTransform.TransformPoint(sampler.EvaluatePosition(curveU));
                total += Vector3.Distance(previous, current);
                previous = current;
            }

            return total;
        }

        private static bool IsEndpointCurveU(float curveU)
        {
            return curveU <= CurveUEpsilon || curveU >= 1f - CurveUEpsilon;
        }
    }
}
#endif
