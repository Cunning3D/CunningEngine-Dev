#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;

namespace Unity.Splines.Examples
{
    [InitializeOnLoad]
    internal static class RoadJunctionDiagnostics
    {
        private static float[] Coordinates(Vector3 p) => new[] { p.x, p.y, p.z };

        private const string RequestPath = "Temp/road-junction-inspect.request";
        static RoadJunctionDiagnostics() { EditorApplication.update += InspectRequested; }

        private static void InspectRequested()
        {
            if (EditorApplication.isCompiling || EditorApplication.isUpdating || !File.Exists(RequestPath)) return;
            File.Delete(RequestPath);
            try { Inspect(); }
            catch (Exception error) { Debug.LogException(error); }
        }

        [MenuItem("Tools/Cunning/Roads/Benchmark Unchanged Road Refresh")]
        internal static void BenchmarkUnchangedRoadRefresh()
        {
            LoftRoadBehaviour road = UnityEngine.Object.FindObjectsByType<LoftRoadBehaviour>(FindObjectsInactive.Exclude, FindObjectsSortMode.None)
                .Where(r => r.Container != null && r.Container.Splines.Count > 0)
                .OrderByDescending(r => r.Container.Splines.Sum(s => s.GetLength())).FirstOrDefault();
            if (road == null) return;
            RoadRuntimePerformance.Consume();
            var method = typeof(LoftRoadBehaviour).GetMethod("OnAfterSplineWasModified", BindingFlags.Instance | BindingFlags.NonPublic);
            method.Invoke(road, new object[] { road.Container.Splines[0] });
            Debug.Log($"Unchanged road refresh benchmark requested for {road.name}; no control points modified.");
        }

        [MenuItem("Tools/Cunning/Roads/Audit Boundary Alignment")]
        internal static void Inspect()
        {
            ContinuousSplineImplicitJunctionManager.InspectCurrentJunctions();
            var records = new List<object>();
            FieldInfo cachesField = typeof(LoftRoadBehaviour).GetField("m_SplineGeometryCaches", BindingFlags.Instance | BindingFlags.NonPublic);
            foreach (JunctionData junction in UnityEngine.Object.FindObjectsByType<JunctionData>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                foreach (var connection in junction.connectedRoads)
                {
                    if (connection?.roadBehaviour == null) continue;
                    LoftRoadBehaviour road = connection.roadBehaviour;
                    var caches = (IList)cachesField.GetValue(road);
                    if (connection.splineIndex < 0 || connection.splineIndex >= caches.Count) continue;
                    object cache = caches[connection.splineIndex];
                    var positions = (List<Vector3>)cache.GetType().GetField("roadPositions").GetValue(cache);
                    var edge = connection.GetEdgePoints(junction.GetJunctionCenter());
                    connection.TryGetMeshOffset(out float meshOffset);
                    Vector3 p0 = edge.point0 + Vector3.up * meshOffset, p1 = edge.point1 + Vector3.up * meshOffset;
                    float error0 = float.PositiveInfinity, error1 = float.PositiveInfinity;
                    foreach (Vector3 p in positions)
                    {
                        Vector3 world = road.transform.TransformPoint(p);
                        error0 = Mathf.Min(error0, Vector3.Distance(world, p0));
                        error1 = Mathf.Min(error1, Vector3.Distance(world, p1));
                    }
                    road.TryGetRoadMarker(connection.markerId, out RoadMarker marker);
                    records.Add(new { junction = junction.name, junctionId = junction.GetInstanceID(), road = road.name,
                        connection.splineIndex, connection.width, connection.cachedCurveU,
                        markerCurveU = marker?.curveU, role = marker?.boundaryRole.ToString(),
                        p0 = new[] { p0.x, p0.y, p0.z }, p1 = new[] { p1.x, p1.y, p1.z }, error0, error1, vertexCount = positions.Count });
                }
            }
            File.WriteAllText("Logs/road-junction-boundary-audit.json", Newtonsoft.Json.JsonConvert.SerializeObject(records));
            var geometry = new List<object>();
            foreach (var road in UnityEngine.Object.FindObjectsByType<LoftRoadBehaviour>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                var laneList = (IEnumerable)typeof(LoftRoadBehaviour).GetField("m_LaneMeshDataList", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(road);
                var lanes = new List<object>();
                foreach (var lane in laneList)
                {
                    var values = new Dictionary<string, object>();
                    foreach (var field in lane.GetType().GetFields())
                    {
                        if (field.FieldType == typeof(int)) values[field.Name] = field.GetValue(lane);
                        if (field.GetValue(lane) is List<Vector3> points)
                            values[field.Name] = points.Select(p => Coordinates(road.transform.TransformPoint(p))).ToArray();
                    }
                    lanes.Add(values);
                }
                var caches = (IList)cachesField.GetValue(road);
                var cpu = new List<object>();
                foreach (var cache in caches)
                {
                    if (cache == null) continue;
                    var fields = new Dictionary<string, float[][]>();
                    foreach (var field in cache.GetType().GetFields())
                        if (field.Name.EndsWith("Positions") && field.GetValue(cache) is List<Vector3> points)
                            fields[field.Name] = points.Select(p => Coordinates(road.transform.TransformPoint(p))).ToArray();
                    cpu.Add(fields);
                }
                var meshes = road.GetComponentsInChildren<MeshFilter>().Where(f => f.sharedMesh != null).Select(f => new {
                    name = f.name, vertices = f.sharedMesh.vertices.Select(p => Coordinates(f.transform.TransformPoint(p))).ToArray(),
                    triangles = f.sharedMesh.triangles
                }).ToArray();
                geometry.Add(new { road = road.name, cpu, meshes, lanes,
                    matrix = road.transform.localToWorldMatrix.ToString() });
            }
            foreach (var junction in UnityEngine.Object.FindObjectsByType<JunctionData>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                var vertices = (List<Vector3>)typeof(JunctionData).GetField("roadVertices", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(junction);
                geometry.Add(new { junction = junction.name,
                    cpu = vertices.Select(p => Coordinates(junction.transform.TransformPoint(p))).ToArray(),
                    meshes = junction.GetComponentsInChildren<MeshFilter>().Where(f => f.sharedMesh != null).Select(f => new {
                        name = f.name, vertices = f.sharedMesh.vertices.Select(p => Coordinates(f.transform.TransformPoint(p))).ToArray(),
                        triangles = f.sharedMesh.triangles
                    }).ToArray() });
            }
            File.WriteAllText("Logs/road-render-alignment.json", Newtonsoft.Json.JsonConvert.SerializeObject(geometry,
                new Newtonsoft.Json.JsonSerializerSettings { ReferenceLoopHandling = Newtonsoft.Json.ReferenceLoopHandling.Ignore }));
            Debug.Log($"Road boundary audit completed: {records.Count} mouths.");
        }
    }
}
#endif
