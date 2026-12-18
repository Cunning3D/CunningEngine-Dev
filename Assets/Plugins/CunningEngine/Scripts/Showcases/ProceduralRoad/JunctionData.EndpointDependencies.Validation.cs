#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEditor.Splines.Extension;
using UnityEngine;
using UnityEngine.Splines;
using Unity.Mathematics;

namespace Unity.Splines.Examples
{
    public partial class JunctionData
    {
        [MenuItem("Tools/Cunning/Roads/Validate Junction Endpoint Dependencies")]
        private static void ValidateEndpointDependencies()
        {
            var scene = EditorSceneManager.NewPreviewScene();
            int checks = 0;
            try
            {
                var root = new GameObject("Endpoint dependency validation"); root.SetActive(false);
                UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(root, scene);
                var junction = root.AddComponent<JunctionData>();
                LoftRoadBehaviour MakeRoad(string name, int knots, float z)
                {
                    var go = new GameObject(name); go.SetActive(false); go.transform.SetParent(root.transform);
                    var container = go.AddComponent<SplineContainer>(); var spline = new Spline();
                    for (int i = 0; i < knots; i++) spline.Add(new BezierKnot(new float3(i * 10, 0, z + (i % 2) * 4)), TangentMode.AutoSmooth);
                    container.Spline = spline;
                    var road = go.AddComponent<LoftRoadBehaviour>(); road.Container = container;
                    road.RoadExtensionDatas.Add(new LoftRoadExtensionData { leftLaneCount = 1, rightLaneCount = 1,
                        width = new SplineData<float> { DefaultValue = 6 }, laneWidth = new SplineData<float> { DefaultValue = 3 },
                        leftSidewalkWidth = new SplineData<float> { DefaultValue = 2 }, rightSidewalkWidth = new SplineData<float> { DefaultValue = 2 } });
                    long id = road.EnsureJunctionMarker(0, 0, junction);
                    road.TryGetRoadMarker(id, out var marker); marker.isEditableSegmentEndpoint = true;
                    junction.connectedRoads.Add(new ConnectedRoad { roadBehaviour = road, splineIndex = 0, knotIndex = 0,
                        markerId = id, cachedCurveU = 0, cachedPreferredKnotIndex = 0, width = 6 });
                    return road;
                }
                var roadA = MakeRoad("Road A", 7, 0);
                MakeRoad("Road B", 2, -20);
                roadA.ValidateLaneDirectionIndependentOfSampling(junction);
                checks++;
                void Check(bool expected, string name)
                {
                    if (junction.RequiresSplineEndpointRefresh() != expected) throw new InvalidOperationException(name);
                    checks++;
                }
                Check(true, "Missing dependency snapshot must refresh.");
                junction.CaptureAppliedEndpointInputs();
                Check(false, "Unchanged endpoints refreshed.");
                var splineA = roadA.Container.Spline;
                void Move(int knotIndex, bool expected, string name)
                {
                    var original = splineA[knotIndex]; var moved = original; moved.Position += new float3(0, 0, 2);
                    try { splineA[knotIndex] = moved; Check(expected, name); }
                    finally { splineA[knotIndex] = original; }
                    Check(false, "Restored endpoint input did not match its snapshot.");
                }
                Move(3, false, "A distant interior knot refreshed the junction.");
                Move(6, false, "An unconnected end refreshed the junction.");
                Move(1, true, "AutoSmooth adjacent-knot tangent change was missed.");
                Move(0, true, "Junction range endpoint movement was missed.");
                var data = roadA.RoadExtensionDatas[0]; data.meshOffset += .25f;
                Check(true, "Road height change was missed."); data.meshOffset -= .25f;
                data.laneWidth.DefaultValue += .5f; Check(true, "Lane width change was missed."); data.laneWidth.DefaultValue -= .5f;
                junction.connectedRoads[0].point0NormalAngle += 12;
                Check(true, "Port normal adjustment was missed."); junction.connectedRoads[0].point0NormalAngle -= 12;
                var removed = junction.connectedRoads[1]; junction.connectedRoads.RemoveAt(1);
                Check(true, "Connection removal was missed."); junction.connectedRoads.Add(removed);
                Check(false, "Restoring connections changed the snapshot.");
                var backup = new Spline(); backup.Copy(splineA);
                splineA.SetTangentMode(0, TangentMode.Broken);
                var degenerate = splineA[0]; degenerate.TangentOut = float3.zero; splineA[0] = degenerate;
                junction.CaptureAppliedEndpointInputs();
                Check(true, "A degenerate endpoint skipped its sample-dependent direction refresh.");
                splineA.Copy(backup); junction.CaptureAppliedEndpointInputs();
                Check(false, "Restored nondegenerate endpoint did not reuse its snapshot.");
                File.WriteAllText("Logs/road-endpoint-dependency-validation.json", Newtonsoft.Json.JsonConvert.SerializeObject(new {
                    passed = true, checks, recordedAtUtc = DateTime.UtcNow.ToString("O") }));
                Debug.Log("Junction endpoint dependency validation passed: " + checks);
            }
            finally { EditorSceneManager.ClosePreviewScene(scene); }
        }
    }
}
#endif
