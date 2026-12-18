#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEditor.Splines.Extension;
using UnityEngine;
using UnityEngine.Splines;
using Object = UnityEngine.Object;

namespace Unity.Splines.Examples
{
    internal static partial class ContinuousSplineImplicitJunctionManager
    {
        [MenuItem("Tools/Cunning/Roads/Benchmark Isolated Network Deformation")]
        private static void BenchmarkIsolatedNetwork()
        {
            if (IsApplyingChanges || s_PendingSolve != null || s_FlushPending)
                throw new InvalidOperationException("Wait for the current road solve before benchmarking the isolated network.");
            var originals = CollectEligibleRoads();
            if (originals.Count == 0) throw new InvalidOperationException("No authored network available.");
            if (BuildExplicitJunctionCoverages().Count != 0)
                throw new InvalidOperationException("This benchmark requires an automatic-junction network without explicit junctions.");
            var liveRoot = GetOrCreateRoadDataRoot().gameObject;
            var liveMeshes = RoadNetworkMeshAudit.Capture(liveRoot);
            var liveSplines = originals.ToDictionary(r => r, r => r.Container.Splines.Select(JsonUtility.ToJson).ToArray());
            var savedCandidates = s_AppliedCandidates.ToArray();
            var savedInputs = s_AppliedRoadInputs;
            var savedSamples = s_SampleCache.ToArray();
            var sourceJunctions = liveRoot.GetComponentsInChildren<JunctionData>().Where(j => j.IsImplicitAutoJunction).ToArray();
            var scene = EditorSceneManager.NewPreviewScene();
            var samples = new List<object>();
            object[] restoredDifferences = Array.Empty<object>(), liveDifferences = Array.Empty<object>();
            bool authoredUnchanged = false;
            object[] generatedDifferences = Array.Empty<object>(), fullUploadDifferences = Array.Empty<object>();
            int roadCount = 0, junctionCount = 0;
            try
            {
                s_CaptureRoadRefreshDetails = true;
                IsApplyingChanges = true;
                s_AppliedCandidates.Clear();
                s_AppliedRoadInputs = new Dictionary<RoadSplineHandle, ulong>();
                s_SampleCache.Clear();
                var root = new GameObject("Isolated road network benchmark");
                UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(root, scene);
                var transforms = new Dictionary<Transform, Transform>();
                Transform CopyTransform(Transform source)
                {
                    if (transforms.TryGetValue(source, out var cached)) return cached;
                    Transform parent = source.parent != null ? CopyTransform(source.parent) : root.transform;
                    var copy = new GameObject(source.name);
                    copy.SetActive(false);
                    UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(copy, scene);
                    copy.transform.SetParent(parent, false);
                    copy.transform.localPosition = source.localPosition;
                    copy.transform.localRotation = source.localRotation;
                    copy.transform.localScale = source.localScale;
                    transforms.Add(source, copy.transform);
                    return copy.transform;
                }
                var roads = new List<LoftRoadBehaviour>();
                const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
                var dataField = typeof(LoftRoadBehaviour).GetField("m_RoadDatas", flags);
                foreach (var source in originals)
                {
                    var go = CopyTransform(source.transform).gameObject;
                    var container = go.AddComponent<SplineContainer>();
                    container.Splines = source.Container.Splines.Select(s => { var copy = new Spline(); copy.Copy(s); return copy; }).ToArray();
                    var road = go.AddComponent<LoftRoadBehaviour>();
                    road.Container = container;
                    CopyBenchmarkValueFields(source, road);
                    var data = (List<LoftRoadExtensionData>)dataField.GetValue(source);
                    dataField.SetValue(road, data.Select(d => JsonUtility.FromJson<LoftRoadExtensionData>(JsonUtility.ToJson(d))).ToList());
                    roads.Add(road);
                    if (!source.transform.localToWorldMatrix.Equals(road.transform.localToWorldMatrix))
                        throw new InvalidOperationException("The isolated road transform differs from its source.");
                }
                var existing = new List<JunctionData>();
                foreach (var source in sourceJunctions)
                {
                    var go = CopyTransform(source.transform).gameObject;
                    var junction = go.AddComponent<JunctionData>();
                    CopyBenchmarkValueFields(source, junction);
                    junction.SetImplicitAutoState(true, source.ImplicitAutoSignature);
                    existing.Add(junction);
                }
                foreach (var transform in transforms.Values) transform.gameObject.SetActive(true);
                roadCount = roads.Count;
                var session = new RoadJunctionSolver.Session();
                object SolveAndApply()
                {
                    var watch = Stopwatch.StartNew();
                    var input = BuildSolverRoads(BuildAuthoringSplinePolylines(roads), out var sources);
                    double snapshotMilliseconds = watch.Elapsed.TotalMilliseconds;
                    watch.Restart();
                    var solved = session.Solve(input);
                    double solveMilliseconds = watch.Elapsed.TotalMilliseconds;
                    watch.Restart();
                    var candidates = BuildSolvedCandidates(solved, sources, new List<ExplicitJunctionCoverage>());
                    ApplyCandidates(candidates, existing, root.transform);
                    existing = root.GetComponentsInChildren<JunctionData>().Where(j => j.IsImplicitAutoJunction).ToList();
                    junctionCount = existing.Count;
                    return new { snapshotMilliseconds, solveMilliseconds, applyMilliseconds = watch.Elapsed.TotalMilliseconds,
                        recomputedPairs = session.RecomputedPairs, reusedPairs = session.ReusedPairs,
                        updatedJunctions = s_UpdatedJunctionCount, markersMilliseconds = s_MarkerApplyMilliseconds,
                        roadsMilliseconds = s_RoadRefreshMilliseconds, meshesMilliseconds = s_JunctionMeshMilliseconds, roads = s_RoadRefreshDetails.ToArray() };
                }
                SolveAndApply();
                foreach (var road in roads) road.ValidateLinearContributionRouting();
                foreach (var junction in root.GetComponentsInChildren<JunctionData>()) junction.ValidateLaneRoadDataLookup();
                var automaticJunctions = root.GetComponentsInChildren<JunctionData>();
                if (automaticJunctions.Length == 0 || automaticJunctions.Any(j => !j.IsImplicitAutoJunction))
                    throw new InvalidOperationException("Automatic refresh validation requires generated junctions.");
                if (JunctionGenerator.UpdateJunctions(automaticJunctions, false) != 0)
                    throw new InvalidOperationException("Legacy mouse-release refresh rebuilt automatic junctions.");
                var baseline = RoadNetworkMeshAudit.Capture(root);
                var deformationProbe = new RoadNetworkMeshAudit.PositionChangeProbe();
                if (deformationProbe.HasChanged(root, baseline))
                    throw new InvalidOperationException("Mesh deformation probe rejected its unchanged baseline.");
                var baselineBuffers = CaptureNetworkUploadBuffers(root);
                var roadToMove = roads.OrderByDescending(r => r.Container.Splines.Sum(s => s.GetLength())).First();
                var spline = roadToMove.Container.Splines.OrderByDescending(s => s.GetLength()).First();
                var original = new Spline(); original.Copy(spline);
                int knotIndex = spline.Count / 2;
                int splineIndex = roadToMove.Container.Splines.ToList().IndexOf(spline);
                var geometry = typeof(LoftRoadBehaviour).GetMethod("TryRefreshImmediateGeometry", flags);
                var downstream = typeof(LoftRoadBehaviour).GetMethod("FlushDeferredDownstreamRefresh", flags);
                for (int i = 0; i < 3; i++)
                {
                    RoadRuntimePerformance.Consume();
                    int gen0Before = GC.CollectionCount(0);
                    var watch = Stopwatch.StartNew();
                    var knot = original[knotIndex];
                    knot.Position += new Unity.Mathematics.float3((i + 1) * 0.25f, 0, 0);
                    spline[knotIndex] = knot;
                    roadToMove.MarkSplineGeometryAndDownstreamDirty(splineIndex);
                    geometry.Invoke(roadToMove, null);
                    downstream.Invoke(roadToMove, null);
                    double immediateMilliseconds = watch.Elapsed.TotalMilliseconds;
                    var pipeline = SolveAndApply();
                    var phases = RoadRuntimePerformance.Consume();
                    int gen0Collections = GC.CollectionCount(0) - gen0Before;
                    bool changed = deformationProbe.HasChanged(root, baseline);
                    samples.Add(new { immediateMilliseconds, pipeline, phases, gen0Collections, meshChanged = changed });
                    if (!changed) throw new InvalidOperationException("Isolated network deformation did not change its mesh.");
                }
                spline.Copy(original);
                roadToMove.MarkSplineGeometryAndDownstreamDirty(splineIndex);
                geometry.Invoke(roadToMove, null);
                downstream.Invoke(roadToMove, null);
                SolveAndApply();
                restoredDifferences = RoadNetworkMeshAudit.Compare(baseline, RoadNetworkMeshAudit.Capture(root));
                if (deformationProbe.HasChanged(root, baseline) != (restoredDifferences.Length != 0))
                    throw new InvalidOperationException("Mesh deformation probe disagrees with the restored full audit.");
                var restoredBuffers = CaptureNetworkUploadBuffers(root);
                generatedDifferences = baselineBuffers.Where(pair => !restoredBuffers.TryGetValue(pair.Key, out var value) || value != pair.Value)
                    .Select(pair => (object)new { id = pair.Key }).ToArray();
                foreach (var handle in root.GetComponentsInChildren<CunningRoadGeometryHandle>())
                {
                    handle.UploadSnapshot.Clear();
                    handle.RebuildGeometryFromRoad();
                    handle.GetComponent<CunningEngine.CunningMesh>().LoadFromHandle(handle.GeometryHandle);
                }
                fullUploadDifferences = RoadNetworkMeshAudit.Compare(baseline, RoadNetworkMeshAudit.Capture(root));
                RoadSplineSlice.Validate();
                CommitEditableSegments(roads, root.GetComponentsInChildren<JunctionData>(), false);
            }
            finally
            {
                try { EditorSceneManager.ClosePreviewScene(scene); }
                finally
                {
                    s_AppliedCandidates.Clear();
                    foreach (var pair in savedCandidates) s_AppliedCandidates.Add(pair.Key, pair.Value);
                    s_AppliedRoadInputs = savedInputs;
                    s_SampleCache.Clear();
                    foreach (var pair in savedSamples) s_SampleCache.Add(pair.Key, pair.Value);
                    s_CaptureRoadRefreshDetails = false;
                    IsApplyingChanges = false;
                    authoredUnchanged = liveSplines.All(pair => pair.Value.SequenceEqual(pair.Key.Container.Splines.Select(JsonUtility.ToJson)));
                    liveDifferences = RoadNetworkMeshAudit.Compare(liveMeshes, RoadNetworkMeshAudit.Capture(liveRoot));
                    File.WriteAllText("Logs/road-isolated-network-benchmark.json", Newtonsoft.Json.JsonConvert.SerializeObject(new {
                        roadCount, junctionCount, authoredUnchanged, liveDifferences, restoredDifferences, generatedDifferences, fullUploadDifferences, samples,
                        scope = "Independent automatic-junction network with copied authoring transforms, spline metadata and settings; synchronous solver timing excludes editor scheduling and Gizmo rendering."
                    }));
                }
            }
            if (!authoredUnchanged || liveDifferences.Length != 0)
                throw new InvalidOperationException("The isolated benchmark altered the source scene.");
            if (restoredDifferences.Length != 0)
                throw new InvalidOperationException("The isolated network did not restore identical meshes.");
            UnityEngine.Debug.Log("Isolated network benchmark passed; source scene unchanged.");
        }

        private static Dictionary<int, string> CaptureNetworkUploadBuffers(GameObject root)
        {
            return root.GetComponentsInChildren<CunningRoadGeometryHandle>().ToDictionary(handle => handle.GetInstanceID(), handle => {
                var snapshot = handle.UploadSnapshot;
                return Newtonsoft.Json.JsonConvert.SerializeObject(new { snapshot.positions, snapshot.vertexNormals, snapshot.vertexUv,
                    snapshot.primitivePointIndices, snapshot.primitiveOffsets, snapshot.primitiveMaterialIndices, snapshot.primitiveAreaIndices });
            });
        }

        private static void CopyBenchmarkValueFields(Component source, Component target)
        {
            foreach (var field in source.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
            {
                if (field.IsInitOnly || (!field.IsPublic && !Attribute.IsDefined(field, typeof(SerializeField)))) continue;
                Type type = field.FieldType;
                if (type.IsPrimitive || type.IsEnum || type == typeof(Material) || type == typeof(Vector2)
                    || type == typeof(Vector3) || type == typeof(Color)) field.SetValue(target, field.GetValue(source));
            }
        }
    }
}
#endif
