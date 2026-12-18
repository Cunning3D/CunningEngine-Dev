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
    internal static class RoadGeometryBenchmark
    {
        [MenuItem("Tools/Cunning/Roads/Benchmark Isolated Road Deformation")]
        internal static void Run()
        {
            var source = Object.FindObjectsByType<LoftRoadBehaviour>(FindObjectsInactive.Exclude, FindObjectsSortMode.None)
                .Where(r => r.Container != null && r.Container.Splines.Count > 0)
                .OrderByDescending(r => r.Container.Splines.Sum(s => s.GetLength())).FirstOrDefault();
            if (source == null) throw new InvalidOperationException("No road available for benchmarking.");
            var scene = EditorSceneManager.NewPreviewScene();
            try
            {
                var go = new GameObject("Isolated road performance validation");
                go.SetActive(false);
                UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(go, scene);
                var container = go.AddComponent<SplineContainer>();
                container.Splines = source.Container.Splines.Select(s => { var copy = new Spline(); copy.Copy(s); return copy; }).ToArray();
                var road = go.AddComponent<LoftRoadBehaviour>();
                road.Container = container;
                const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
                var dataField = typeof(LoftRoadBehaviour).GetField("m_RoadDatas", flags);
                var sourceData = (List<LoftRoadExtensionData>)dataField.GetValue(source);
                dataField.SetValue(road, sourceData.Select(d => JsonUtility.FromJson<LoftRoadExtensionData>(JsonUtility.ToJson(d))).ToList());
                foreach (string name in new[] { "m_SegmentUnitLength", "m_TextureScale", "m_GreenBeltOffset" })
                {
                    var field = typeof(LoftRoadBehaviour).GetField(name, flags);
                    field.SetValue(road, field.GetValue(source));
                }
                go.SetActive(true);
                var refresh = typeof(LoftRoadBehaviour).GetMethod("OnAfterSplineWasModified", flags);
                var downstream = typeof(LoftRoadBehaviour).GetMethod("FlushDeferredDownstreamRefresh", flags);
                Spline spline = container.Splines.OrderByDescending(s => s.GetLength()).First();
                int knotIndex = spline.Count / 2;
                var originalSpline = new Spline();
                originalSpline.Copy(spline);
                BezierKnot original = spline[knotIndex];
                string baseline = MeshSignature(go);
                var iterations = new List<object>();
                bool allDeformationsChangedMesh = true;
                bool unchangedRoadRefreshSkipped = true;
                bool changedRoadRefreshRequested = true;
                int splineIndex = container.Splines.ToList().IndexOf(spline);
                bool incrementalMatchesFullUpload = true;
                for (int i = 0; i < 5; i++)
                {
                    var knot = original;
                    knot.Position += new Unity.Mathematics.float3((i + 1) * 0.25f, 0f, 0f);
                    RoadRuntimePerformance.Consume();
                    int gen0Before = GC.CollectionCount(0);
                    var watch = Stopwatch.StartNew();
                    spline[knotIndex] = knot;
                    double modifyMilliseconds = watch.Elapsed.TotalMilliseconds;
                    changedRoadRefreshRequested &= road.PrepareJunctionRoadRefresh(splineIndex);
                    watch.Restart();
                    refresh.Invoke(road, new object[] { spline });
                    double geometryMilliseconds = watch.Elapsed.TotalMilliseconds;
                    watch.Restart();
                    downstream.Invoke(road, null);
                    iterations.Add(new { gen0Collections = GC.CollectionCount(0) - gen0Before, modifyMilliseconds, geometryMilliseconds, downstreamMilliseconds = watch.Elapsed.TotalMilliseconds, phases = RoadRuntimePerformance.Consume(), renderStates = ReadRenderStates(go) });
                    unchangedRoadRefreshSkipped &= !road.PrepareJunctionRoadRefresh(splineIndex);
                    string incremental = MeshSignature(go);
                    allDeformationsChangedMesh &= incremental != baseline;
                    foreach (var handle in go.GetComponentsInChildren<CunningRoadGeometryHandle>())
                    {
                        handle.UploadSnapshot.Clear();
                        handle.RebuildGeometryFromRoad();
                        var mesh = handle.GetComponent<CunningEngine.CunningMesh>();
                        if (mesh != null) mesh.LoadFromHandle(handle.GeometryHandle);
                    }
                    incrementalMatchesFullUpload &= incremental == MeshSignature(go);
                }
                spline.Copy(originalSpline);
                refresh.Invoke(road, new object[] { spline });
                downstream.Invoke(road, null);
                bool restoredExactly = baseline == MeshSignature(go);
                ValidateDisplayModes(go);
                var markerObject = new GameObject("Junction marker invalidation validation");
                markerObject.SetActive(false);
                UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(markerObject, scene);
                var markerJunction = markerObject.AddComponent<JunctionData>();
                road.EnsureJunctionMarkerAtCurveU(splineIndex, 0.5f, markerJunction, true, RoadMarkerBoundaryRole.LowerCurveU, 0);
                bool markerRefreshRequested = road.PrepareJunctionRoadRefresh(splineIndex);
                Directory.CreateDirectory("Logs");
                File.WriteAllText("Logs/road-isolated-deformation-benchmark.json", Newtonsoft.Json.JsonConvert.SerializeObject(new {
                    source = source.name, knots = spline.Count, restoredExactly, allDeformationsChangedMesh, incrementalMatchesFullUpload, unchangedRoadRefreshSkipped, changedRoadRefreshRequested, markerRefreshRequested, iterations,
                    scope = "Independent road geometry with copied knots, tangent modes, tension and settings; no junction trim markers copied."
                }));
                if (!unchangedRoadRefreshSkipped || !changedRoadRefreshRequested || !markerRefreshRequested) throw new InvalidOperationException("Junction road refresh invalidation is incorrect.");
                if (!incrementalMatchesFullUpload) throw new InvalidOperationException("Incremental road upload differs from a full upload.");
                if (!allDeformationsChangedMesh) throw new InvalidOperationException("A control point deformation did not update the mesh.");
                if (!restoredExactly) throw new InvalidOperationException("Restoring the control point changed the benchmark mesh.");
                UnityEngine.Debug.Log("Isolated road deformation benchmark passed; report in Logs/road-isolated-deformation-benchmark.json");
            }
            finally { EditorSceneManager.ClosePreviewScene(scene); }
        }

        private static object[] ReadRenderStates(GameObject root)
        {
            return root.GetComponentsInChildren<CunningRoadGeometryHandle>().Select(handle => {
                var renderer = handle.GetComponent<CunningEngine.CunningMesh>();
                var state = renderer != null ? renderer.LastRenderState : default;
                return (object)new { domain = handle.Domain.ToString(), state.flags, state.topology_version, state.vertex_count, state.dirty_vertex_count };
            }).ToArray();
        }

        private static void ValidateDisplayModes(GameObject root)
        {
            string baseline = MeshSignature(root);
            var renderers = root.GetComponentsInChildren<CunningEngine.CunningMesh>();
            foreach (var renderer in renderers)
            {
                renderer.displayMode = CunningEngine.CunningMesh.DisplayMode.Wire;
                renderer.ApplyDisplayMode();
                renderer.LoadFromHandle(renderer.currentHandle);
                var mesh = renderer.GetComponent<MeshFilter>().sharedMesh;
                if (mesh != null && mesh.triangles.Length != 0) throw new InvalidOperationException("Wire display retained solid triangles.");
                renderer.displayMode = CunningEngine.CunningMesh.DisplayMode.SolidAndWire;
                renderer.ApplyDisplayMode();
            }
            if (baseline != MeshSignature(root)) throw new InvalidOperationException("Solid-and-wire display changed geometry.");
            foreach (var renderer in renderers)
            {
                renderer.displayMode = CunningEngine.CunningMesh.DisplayMode.Solid;
                renderer.ApplyDisplayMode();
            }
            if (baseline != MeshSignature(root)) throw new InvalidOperationException("Returning to solid display changed geometry.");
        }

        internal static string MeshSignature(GameObject root)
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream);
            foreach (var filter in root.GetComponentsInChildren<MeshFilter>().OrderBy(f => f.name))
            {
                Mesh mesh = filter.sharedMesh;
                if (mesh == null) continue;
                foreach (Vector3 point in mesh.vertices) { writer.Write(point.x); writer.Write(point.y); writer.Write(point.z); }
                foreach (Vector3 normal in mesh.normals) { writer.Write(normal.x); writer.Write(normal.y); writer.Write(normal.z); }
                foreach (Vector2 uv in mesh.uv) { writer.Write(uv.x); writer.Write(uv.y); }
                writer.Write(mesh.subMeshCount);
                for (int submesh = 0; submesh < mesh.subMeshCount; submesh++) writer.Write(mesh.GetIndexCount(submesh));
                foreach (int index in mesh.triangles) writer.Write(index);
            }
            writer.Flush();
            using var hash = System.Security.Cryptography.SHA256.Create();
            return Convert.ToBase64String(hash.ComputeHash(stream.ToArray()));
        }
    }
}
#endif
