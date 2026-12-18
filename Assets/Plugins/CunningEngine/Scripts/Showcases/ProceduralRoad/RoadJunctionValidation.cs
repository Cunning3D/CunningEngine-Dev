#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Splines;

namespace Unity.Splines.Examples
{
    internal static class RoadJunctionValidation
    {
        private const string Report = "Temp/road-junction-validation.txt";

        [MenuItem("Tools/Cunning/Roads/Validate Junction Semantics")]
        public static void Validate()
        {
            var scene = EditorSceneManager.NewPreviewScene();
            try
            {
                var go = new GameObject("Junction validation road");
                go.SetActive(false);
                UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(go, scene);
                var container = go.AddComponent<SplineContainer>();
                var spline = new Spline();
                spline.Add(new BezierKnot(new Unity.Mathematics.float3(0, 0, 0)), TangentMode.Linear);
                spline.Add(new BezierKnot(new Unity.Mathematics.float3(100, 0, 0)), TangentMode.Linear);
                container.Spline = spline;
                var road = go.AddComponent<LoftRoadBehaviour>();
                road.Container = container;
                var junctionObject = new GameObject("Junction validation junction");
                junctionObject.SetActive(false);
                UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(junctionObject, scene);
                var junction = junctionObject.AddComponent<JunctionData>();
                junction.SetImplicitAutoState(true, "validation");
                int knots = spline.Count;
                long lower = road.EnsureJunctionMarkerAtCurveU(0, 0.2f, junction, true, RoadMarkerBoundaryRole.LowerCurveU, 0);
                long upper = road.EnsureJunctionMarkerAtCurveU(0, 0.3f, junction, true, RoadMarkerBoundaryRole.UpperCurveU, 0);
                long lower2 = road.EnsureJunctionMarkerAtCurveU(0, 0.7f, junction, true, RoadMarkerBoundaryRole.LowerCurveU, 1);
                long upper2 = road.EnsureJunctionMarkerAtCurveU(0, 0.8f, junction, true, RoadMarkerBoundaryRole.UpperCurveU, 1);
                Require(spline.Count == knots, "Automatic cuts inserted authoring knots.");
                Require(new[] { lower, upper, lower2, upper2 }.Distinct().Count() == 4, "Self-crossing marker identities collided.");
                var segments = road.GetLogicalSegments(0);
                Require(segments.Count == 5, "Expected five segments around two cut intervals.");
                Require(segments.Count(road.IsJunctionInteriorSegment) == 2, "The road between self-crossing occurrences was hidden.");
                long updated = road.EnsureJunctionMarkerAtCurveU(0, 0.15f, junction, true, RoadMarkerBoundaryRole.LowerCurveU, 0);
                Require(updated == lower, "Recalculation changed a stable marker ID.");
                Require(road.TryGetRoadMarker(lower, out RoadMarker marker) && !marker.isPinnedToKnot
                    && Math.Abs(marker.curveU - 0.15f) < 1e-6f, "Recalculation retained a stale pinned boundary.");
                spline.Closed = true;
                long seam = road.EnsureJunctionMarkerAtCurveU(0, 1f, junction, true, RoadMarkerBoundaryRole.UpperCurveU, 1);
                Require(road.TryGetRoadMarker(seam, out RoadMarker seamMarker) && Math.Abs(seamMarker.curveU - 1f) < 1e-6f,
                    "Closed spline end was snapped to its last authoring knot.");
                Require(road.GetLogicalSegments(0).Count(road.IsJunctionInteriorSegment) == 2,
                    "The closed spline seam lost its trim interval.");
                var vertices = new System.Collections.Generic.List<Vector3>();
                var normals = new System.Collections.Generic.List<Vector3>();
                var uvs = new System.Collections.Generic.List<Vector2>();
                var triangles = new System.Collections.Generic.List<int>();
                var outline = new[] { new Vector3(0, 0, 0), new Vector3(4, 0, 0), new Vector3(4, 0, 1),
                    new Vector3(1, 0, 1), new Vector3(1, 0, 4), new Vector3(0, 0, 4) };
                RoadJunctionSurface.ValidatePoolReuse(outline);
                RoadJunctionSurface.Fill(outline, vertices, normals, uvs, triangles);
                float area = 0;
                for (int i = 0; i < triangles.Count; i += 3)
                {
                    Vector3 cross = Vector3.Cross(vertices[triangles[i + 1]] - vertices[triangles[i]], vertices[triangles[i + 2]] - vertices[triangles[i]]);
                    Require(cross.y > 0, "Paving triangle faces downward.");
                    area += cross.y * 0.5f;
                }
                Require(Math.Abs(area - 7f) < 1e-5f, "Concave paving has holes or overlapping triangles.");
                ulong originalInput = road.ComputeSplineInputFingerprint(0);
                BezierKnot originalKnot = spline[0];
                BezierKnot movedKnot = originalKnot;
                movedKnot.Position += new Unity.Mathematics.float3(0.25f, 0f, 0f);
                spline[0] = movedKnot;
                Require(road.ComputeSplineInputFingerprint(0) != originalInput, "Moving a knot did not invalidate road inputs.");
                spline[0] = originalKnot;
                ulong closedInput = road.ComputeSplineInputFingerprint(0);
                spline.Closed = false;
                Require(road.ComputeSplineInputFingerprint(0) != closedInput, "Opening a spline did not invalidate road inputs.");
                spline.Closed = true;
                LogicalSegmentDef firstRead;
                using (road.ReadSemanticsForRefresh())
                {
                    firstRead = road.GetLogicalSegments(0)[0];
                    Require(ReferenceEquals(firstRead, road.GetLogicalSegments(0)[0]), "Refresh reread rebuilt semantic segments.");
                    using (road.ReadSemanticsForRefresh())
                        Require(ReferenceEquals(firstRead, road.GetLogicalSegments(0)[0]), "Nested refresh lost semantic reuse.");
                    road.EnsureJunctionMarkerAtCurveU(0, 0.14f, junction, true, RoadMarkerBoundaryRole.LowerCurveU, 0);
                    Require(!ReferenceEquals(firstRead, road.GetLogicalSegments(0)[0]), "Explicit marker mutation retained stale semantics.");
                    road.EnsureJunctionMarkerAtCurveU(0, 0.15f, junction, true, RoadMarkerBoundaryRole.LowerCurveU, 0);
                    firstRead = road.GetLogicalSegments(0)[0];
                }
                Require(!ReferenceEquals(firstRead, road.GetLogicalSegments(0)[0]), "Semantic reuse escaped its refresh scope.");
                CunningEngine.CunningNativeMeshBuilder.ValidateIndexUploadSkipping();
                CunningEngine.CunningMesh.ValidateMaterialAssignments();
                road.ValidateProfilePathFrames();
                road.ValidateForeignSplineEvents();
                road.ValidateSamplePointSampling();
                road.ValidateCookedRoadDataAccess();
                road.ValidateRoadGizmoSamples();
                road.ValidateSegmentPathReuse();
                road.ValidateUploadRangePointers();
                road.ValidateAssemblyMaterialRemap();
                road.ValidateContributionContentMatching();
                ValidateUploadSnapshotCopies();
                ValidateCoordinatePacking();
                ValidateNativeUpload(road);
                junction.ValidateDomainUploadCache();
                ValidateZebraReuse(road, junction);
                ValidateJunctionCurveSampling();
                ValidateArcLengthSampling(road);
                ValidateSplineSampling();
                ValidateKnotResolution();
                File.WriteAllText(Report, "PASS: no inserted knots; four distinct self-crossing markers; two hidden intervals; connecting road retained; stable IDs; moving boundaries; closed seam; concave paving area and winding; actual road native upload; knot and closed-state input invalidation; exact cached sampling on open, closed and degenerate curves; junction cached upload versus full upload; zebra reuse, removal and reconnect.\n");
                Debug.Log("Road junction semantic validation passed: " + Report);
            }
            catch (Exception error)
            {
                File.WriteAllText(Report, "FAIL: " + error);
                Debug.LogException(error);
                if (Application.isBatchMode) throw;
            }
            finally { EditorSceneManager.ClosePreviewScene(scene); }
        }

        [MenuItem("Tools/Cunning/Roads/Benchmark Junction Sampling")]
        private static void BenchmarkSampling()
        {
            var reports = new System.Collections.Generic.List<object>();
            foreach (var road in UnityEngine.Object.FindObjectsByType<LoftRoadBehaviour>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                if (road.Container == null) continue;
                foreach (var spline in road.Container.Splines)
                {
                    if (spline.Count < 2) continue;
                    const int count = 25000;
                    var reference = new Vector3[count];
                    var actual = new Vector3[count];
                    var sampler = new RoadSplineSampler(spline);
                    var watch = System.Diagnostics.Stopwatch.StartNew();
                    for (int i = 0; i < count; i++) reference[i] = spline.EvaluatePosition(i / (float)(count - 1));
                    double originalMilliseconds = watch.Elapsed.TotalMilliseconds;
                    watch.Restart();
                    for (int i = 0; i < count; i++) actual[i] = sampler.EvaluatePosition(i / (float)(count - 1));
                    double cachedMilliseconds = watch.Elapsed.TotalMilliseconds;
                    for (int i = 0; i < count; i++) Require(actual[i].Equals(reference[i]), "Scene spline sampling changed a position.");
                    reports.Add(new { road = road.name, knots = spline.Count, count, originalMilliseconds, cachedMilliseconds });
                }
            }
            File.WriteAllText("Logs/road-sampling-benchmark.json", Newtonsoft.Json.JsonConvert.SerializeObject(reports));
        }

        private static void ValidateKnotResolution()
        {
            var random = new System.Random(617);
            foreach (bool closed in new[] { false, true })
            foreach (bool degenerate in new[] { false, true })
            {
                var spline = new Spline { Closed = closed };
                for (int i = 0; i < 73; i++)
                    spline.Add(new BezierKnot(new Unity.Mathematics.float3(degenerate ? 0 : i / 3,
                        0, degenerate ? 0 : (i / 3) % 7)), TangentMode.Linear);
                var queries = new System.Collections.Generic.List<float> { float.NaN, -1f, 2f };
                for (int i = 0; i < 2000; i++) queries.Add((float)random.NextDouble());
                for (int i = 0; i < spline.Count; i++)
                    foreach (float delta in new[] { 0f, -0.0001f, 0.0001f, -0.00001f, 0.00001f })
                        queries.Add(LoftRoadBehaviour.ComputeKnotCurveU(spline, i) + delta);
                foreach (float query in queries)
                {
                    int fallback = random.Next(-2, spline.Count + 2);
                    int expected = Mathf.Clamp(fallback, 0, spline.Count - 1);
                    for (int i = 0; i < spline.Count; i++)
                        if (Mathf.Abs(LoftRoadBehaviour.ComputeKnotCurveU(spline, i) - query) <= 0.0001f)
                        { expected = i; break; }
                    Require(LoftRoadBehaviour.ResolveKnotIndexAtCurveU(spline, query, fallback) == expected,
                        "Knot lookup changed first-match tolerance semantics.");
                }
            }
        }

        private static void ValidateJunctionCurveSampling()
        {
            var random = new System.Random(29);
            var reusedPoints = new System.Collections.Generic.List<Vector3>();
            foreach (int segments in new[] { 1, 16, 127, 16 })
            for (int trial = 0; trial < 20; trial++)
            {
                Vector3 RandomPoint() => new Vector3((float)random.NextDouble() * 300,
                    (float)random.NextDouble() * 10, (float)random.NextDouble() * 100);
                Vector3 start = RandomPoint(), end = RandomPoint(), n0 = RandomPoint().normalized, n1 = RandomPoint().normalized;
                float parameter = (float)random.NextDouble();
                foreach (Vector3? origin in new Vector3?[] { null, RandomPoint() })
                {
                    var actual = JunctionCurveSampler.Sample(start, end, n0, n1, parameter, segments, origin);
                    JunctionCurveSampler.SampleInto(reusedPoints, start, end, n0, n1, parameter, segments, origin);
                    Require(actual.SequenceEqual(reusedPoints), "Reused curve buffer retained stale or changed samples.");
                    int capacity = reusedPoints.Capacity;
                    JunctionCurveSampler.SampleInto(reusedPoints, start, end, n0, n1, parameter, -1, origin);
                    Require(reusedPoints.Count == 0 && reusedPoints.Capacity == capacity, "Empty curve changed reusable storage.");
                    for (int i = 0; i <= segments; i++)
                    {
                        float t = i / (float)segments, u = 1 - t, tt = t * t, uu = u * u;
                        float strength = parameter * Vector3.Distance(start, end);
                        Vector3 control0 = start + n0 * strength, control1 = end + n1 * strength;
                        Vector3 expected = (uu * u) * start;
                        expected += 3 * uu * t * control0;
                        expected += 3 * u * tt * control1;
                        expected += (tt * t) * end;
                        if (origin.HasValue) expected -= origin.Value;
                        Require(actual[i].Equals(expected), "Shared junction sampling changed a curve point.");
                    }
                }
            }
        }

        private static void ValidateArcLengthSampling(LoftRoadBehaviour road)
        {
            var method = typeof(ContinuousSplineImplicitJunctionManager).GetMethod("BuildWholeSplineArcLengthTable",
                System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
            Vector3 position = road.transform.position, scale = road.transform.localScale;
            Quaternion rotation = road.transform.rotation;
            try
            {
                road.transform.SetPositionAndRotation(new Vector3(123, -5, 87), Quaternion.Euler(12, 37, -8));
                road.transform.localScale = new Vector3(2, 0.7f, 3.5f);
                var curveUs = new System.Collections.Generic.List<float>();
                var lengths = new System.Collections.Generic.List<float>();
                method.Invoke(null, new object[] { road.transform, new RoadSplineSampler(road.Container.Spline), 0.5f, curveUs, lengths });
                Vector3 previous = road.EvaluateSplineWorldPosition(0, 0);
                float estimated = 0;
                for (int i = 1; i <= 96; i++)
                {
                    var point = road.EvaluateSplineWorldPosition(0, i / 96f);
                    estimated += Vector3.Distance(previous, point); previous = point;
                }
                int resolution = Mathf.Clamp(Mathf.CeilToInt(Mathf.Max(estimated, 0.5f) / 0.5f), 24, 512);
                Require(curveUs.Count == resolution + 1, "Cached arc sampling changed its resolution.");
                previous = road.EvaluateSplineWorldPosition(0, 0);
                float accumulated = 0;
                for (int i = 1; i <= resolution; i++)
                {
                    float u = i / (float)resolution;
                    var point = road.EvaluateSplineWorldPosition(0, u);
                    accumulated += Vector3.Distance(previous, point); previous = point;
                    Require(curveUs[i].Equals(u) && lengths[i].Equals(accumulated), "Cached arc sampling changed a world-space length.");
                }
            }
            finally { road.transform.SetPositionAndRotation(position, rotation); road.transform.localScale = scale; }
        }

        private static void ValidateSplineSampling()
        {
            var random = new System.Random(1729);
            foreach (bool closed in new[] { false, true })
            {
                var spline = new Spline();
                for (int i = 0; i < 32; i++)
                {
                    var position = new Unity.Mathematics.float3(i * 3, (float)random.NextDouble() * 8, (float)random.NextDouble() * 30);
                    spline.Add(new BezierKnot(position), TangentMode.AutoSmooth);
                }
                spline.Closed = closed;
                for (int pass = 0; pass < 2; pass++)
                {
                    var sampler = new RoadSplineSampler(spline);
                    for (int i = 0; i <= 10000; i++)
                    {
                        float u = i / 10000f;
                        Vector3 expected = spline.EvaluatePosition(u);
                        Require(sampler.EvaluatePosition(u).Equals(expected), "Cached spline sampling changed a position.");
                        Require(sampler.EvaluateTangent(u).Equals((Vector3)spline.EvaluateTangent(u)), "Cached spline sampling changed a tangent.");
                    }
                    for (int i = 0; i < spline.Count; i++)
                    {
                        float u = LoftRoadBehaviour.ComputeKnotCurveU(spline, i);
                        Require(sampler.EvaluatePosition(u).Equals((Vector3)spline.EvaluatePosition(u)), "Cached sampling changed a knot boundary.");
                    }
                    for (int i = 0; i < spline.Count; i++) spline.SetKnotNoNotify(i, new BezierKnot(Unity.Mathematics.float3.zero));
                }
            }
        }

        private static void ValidateZebraReuse(LoftRoadBehaviour road, JunctionData junction)
        {
            var dataField = typeof(LoftRoadBehaviour).GetField("m_RoadDatas", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            dataField.SetValue(road, new System.Collections.Generic.List<UnityEditor.Splines.Extension.LoftRoadExtensionData> {
                new UnityEditor.Splines.Extension.LoftRoadExtensionData {
                    leftSidewalkWidth = new SplineData<float> { DefaultValue = 2 },
                    rightSidewalkWidth = new SplineData<float> { DefaultValue = 2 }
                }
            });
            var first = new JunctionData.ConnectedRoad { roadBehaviour = road, splineIndex = 0, knotIndex = 0, width = 10 };
            var second = new JunctionData.ConnectedRoad { roadBehaviour = road, splineIndex = 0, knotIndex = 1, cachedPreferredKnotIndex = 1, width = 10 };
            junction.connectedRoads = new System.Collections.Generic.List<JunctionData.ConnectedRoad> { first, second };
            JunctionGenerator.UpdateZebraCrossings(junction);
            var parent = junction.transform.Find("ZebraCrossings");
            var originalFirst = parent.Find("ZebraCrossing_0");
            var originalSecond = parent.Find("ZebraCrossing_1");
            Require(originalFirst != null && originalSecond != null, "Zebra validation did not create its two crossings.");
            var expectedMatrices = new[] { originalFirst.localToWorldMatrix, originalSecond.localToWorldMatrix };
            var validate = typeof(JunctionData).GetMethod("OnValidate", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            for (int i = 0; i < 8; i++) validate.Invoke(junction, null);
            Func<int> queuedRefreshes = () => EditorApplication.delayCall == null ? 0
                : EditorApplication.delayCall.GetInvocationList().Count(callback => ReferenceEquals(callback.Target, junction)
                    && callback.Method.Name == "FlushDeferredZebraRefresh");
            Require(queuedRefreshes() == 1, "Repeated validation queued duplicate junction refreshes.");
            JunctionGenerator.UpdateZebraCrossings(junction);
            Require(queuedRefreshes() == 0, "Explicit junction update left a redundant deferred refresh.");
            Require(originalFirst.localToWorldMatrix.Equals(expectedMatrices[0]) && originalSecond.localToWorldMatrix.Equals(expectedMatrices[1]),
                "Coalescing junction refreshes changed crossing geometry.");
            var center = junction.GetJunctionCenter();
            var preparedRoads = new[] { first, second };
            foreach (var connection in preparedRoads)
            {
                connection.ValidateResolvedEdgePoints(center);
                connection.point0NormalAngle = 27;
                connection.point1NormalAngle = -13;
                connection.ValidateResolvedEdgePoints(center + new Vector3(7, 1, -11));
                connection.point0NormalAngle = connection.point1NormalAngle = 0;
            }

            var preparedEdges = preparedRoads.Select(r => r.GetEdgePoints(center)).ToArray();
            var preparedOffsets = preparedRoads.Select(r => { r.TryGetMeshOffset(out float offset); return offset; }).ToArray();
            JunctionGenerator.UpdateZebraCrossings(junction, preparedRoads, preparedEdges, preparedOffsets, center);
            Require(originalFirst.localToWorldMatrix.Equals(expectedMatrices[0]) && originalSecond.localToWorldMatrix.Equals(expectedMatrices[1]),
                "Reusing junction boundaries changed a zebra crossing transform.");
            junction.connectedRoads.Insert(0, null);
            JunctionGenerator.UpdateZebraCrossings(junction, preparedRoads, preparedEdges, preparedOffsets, center);
            Require(!parent.Find("ZebraCrossing_0").gameObject.activeSelf
                && parent.Find("ZebraCrossing_1").localToWorldMatrix.Equals(expectedMatrices[0])
                && parent.Find("ZebraCrossing_2").localToWorldMatrix.Equals(expectedMatrices[1]),
                "Prepared junction data was assigned to the wrong connection slot.");
            junction.connectedRoads.RemoveAt(0);
            JunctionGenerator.UpdateZebraCrossings(junction);

            JunctionGenerator.UpdateZebraCrossings(junction);
            Require(parent.Find("ZebraCrossing_0") == originalFirst && parent.Find("ZebraCrossing_1") == originalSecond,
                "Unchanged junction recreated zebra crossings.");
            junction.connectedRoads.RemoveAt(1);
            JunctionGenerator.UpdateZebraCrossings(junction);
            Require(!originalSecond.gameObject.activeSelf && parent.Find("ZebraCrossing_1") == null,
                "Removed crossing remained active or reusable before deferred destruction.");
            junction.connectedRoads.Add(second);
            JunctionGenerator.UpdateZebraCrossings(junction);
            Require(parent.Find("ZebraCrossing_0") == originalFirst && parent.Find("ZebraCrossing_1") != originalSecond,
                "Reconnecting reused a crossing pending destruction.");
        }

        private static void ValidateUploadSnapshotCopies()
        {
            var snapshot = new CunningRoadGeometryHandle.DomainUploadSnapshot();
            var values = Enumerable.Range(0, 131072).Select(i => (float)i).ToArray();
            var indices = new[] { 0, 1, 2, 3 };
            var offsets = new uint[] { 0, 4 };
            foreach (var source in new System.Collections.Generic.IReadOnlyList<float>[] {
                values, values.ToList(), Array.AsReadOnly(values) })
            {
                snapshot.Capture(source, indices, offsets, source, source, indices, indices, null);
                Require(snapshot.positions.SequenceEqual(values) && snapshot.vertexNormals.SequenceEqual(values)
                    && snapshot.vertexUv.SequenceEqual(values) && snapshot.primitivePointIndices.SequenceEqual(indices)
                    && snapshot.primitiveOffsets.SequenceEqual(offsets), "Bulk snapshot copy changed its data.");
                Require(!ReferenceEquals(snapshot.positions, source) && !ReferenceEquals(snapshot.vertexNormals, snapshot.positions)
                    && !ReferenceEquals(snapshot.primitivePointIndices, indices), "Upload snapshot aliases mutable input.");
            }
            float saved = snapshot.positions[1];
            values[1] = -1;
            Require(snapshot.positions[1] == saved, "Editing source data changed an existing snapshot.");
            snapshot.Capture(Array.Empty<float>(), indices, offsets, Array.Empty<float>(), Array.Empty<float>(), indices, indices, null);
            Require(snapshot.positions.Length == 0, "Empty snapshot capture retained old data.");

            var reference = new[] { new float[values.Length], new float[values.Length], new float[values.Length] };
            var oldTimes = new double[7];
            var newTimes = new double[7];
            System.Collections.Generic.IReadOnlyList<float> input = values;
            for (int run = -1; run < oldTimes.Length; run++)
            {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                foreach (var destination in reference)
                    for (int i = 0; i < input.Count; i++) destination[i] = input[i];
                if (run >= 0) oldTimes[run] = watch.Elapsed.TotalMilliseconds;
                watch.Restart();
                snapshot.Capture(values, indices, offsets, values, values, indices, indices, null);
                if (run >= 0) newTimes[run] = watch.Elapsed.TotalMilliseconds;
            }
            Array.Sort(oldTimes); Array.Sort(newTimes);
            File.WriteAllText("Logs/road-snapshot-copy-benchmark.json", Newtonsoft.Json.JsonConvert.SerializeObject(new {
                floatCount = values.Length * 3, referenceMilliseconds = oldTimes[3], bulkMilliseconds = newTimes[3],
                scope = "Three float channels; median of seven warmed captures; excludes native upload and mesh generation."
            }));
        }

        private static void ValidateCoordinatePacking()
        {
            var source = new System.Collections.Generic.List<Vector3> {
                Vector3.one, new Vector3(1, -2, 3), new Vector3(-0f, float.NaN, float.PositiveInfinity), Vector3.zero };
            var actual = Enumerable.Repeat(123f, 18).ToArray();
            var expected = (float[])actual.Clone();
            CunningEngine.CunningUnityCoordinates.PackCunningVector3Range(source, 1, 2, actual, 2);
            for (int i = 0; i < 2; i++)
            {
                var value = CunningEngine.CunningUnityCoordinates.ToCunningPosition(source[i + 1]);
                expected[(i + 2) * 3] = value.x;
                expected[(i + 2) * 3 + 1] = value.y;
                expected[(i + 2) * 3 + 2] = value.z;
            }
            Require(actual.Select(BitConverter.SingleToInt32Bits).SequenceEqual(expected.Select(BitConverter.SingleToInt32Bits)),
                "Packed coordinate conversion changed bits or wrote outside its range.");
            var vertices = new[] { new CunningEngine.NativeMethods.GeoRenderVertex {
                px = 1, py = 2, pz = -0f, nx = -1, ny = 0, nz = float.NaN, u = 0.4f, v = 0.7f } };
            var original = vertices[0];
            var position = CunningEngine.CunningUnityCoordinates.ToUnityPosition(new Vector3(original.px, original.py, original.pz));
            var normal = CunningEngine.CunningUnityCoordinates.ToUnityDirection(new Vector3(original.nx, original.ny, original.nz));
            CunningEngine.CunningUnityCoordinates.ConvertRenderVertices(vertices, 1);
            var converted = vertices[0];
            var fields = new[] { converted.px, converted.py, converted.pz, converted.nx, converted.ny, converted.nz, converted.u, converted.v };
            var reference = new[] { position.x, position.y, position.z, normal.x, normal.y, normal.z, original.u, original.v };
            Require(fields.Select(BitConverter.SingleToInt32Bits).SequenceEqual(reference.Select(BitConverter.SingleToInt32Bits)),
                "In-place render conversion changed a vertex field.");
        }

        private static void ValidateNativeUpload(LoftRoadBehaviour road)
        {
            const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
            Type domainType = typeof(LoftRoadBehaviour).GetNestedType("DomainGeometryData", System.Reflection.BindingFlags.NonPublic);
            object domain = Activator.CreateInstance(domainType);
            var positions = (System.Collections.Generic.List<Vector3>)domainType.GetField("positions").GetValue(domain);
            positions.AddRange(new[] { Vector3.zero, Vector3.right * 10, new Vector3(10, 0, 10), Vector3.forward * 10 });
            ((System.Collections.Generic.List<int>)domainType.GetField("primitivePointIndices").GetValue(domain)).AddRange(new[] { 0, 1, 2, 3 });
            var offsets = (System.Collections.Generic.List<uint>)domainType.GetField("primitiveOffsets").GetValue(domain);
            offsets.Clear(); offsets.AddRange(new uint[] { 0, 4 });
            ((System.Collections.Generic.List<int>)domainType.GetField("primitiveMaterialIndices").GetValue(domain)).Add(0);
            ((System.Collections.Generic.List<int>)domainType.GetField("primitiveAreaIndices").GetValue(domain)).Add(0);
            ulong handle = (ulong)typeof(LoftRoadBehaviour).GetMethod("CreateTemporaryGeometryHandle", flags).Invoke(road, new[] { domain });
            Require(handle != 0, "Actual road native upload returned an empty handle.");
            CunningEngine.NativeMethods.cunning_release_handle(handle);
        }

        private static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }

        [MenuItem("Tools/Cunning/Roads/Create Crossing Validation Scene")]
        public static void CreateCrossingScene()
        {
            Require(GameObject.Find("Road_Data") == null, "Close the existing road scene before running the isolated crossing validation.");
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
            scene.name = "Road Junction Validation";
            UnityEngine.SceneManagement.SceneManager.SetActiveScene(scene);
            var root = new GameObject("Road_Data");
            var a = CreateRoad(root.transform, "East West", new Vector3(-40, 0, 0), new Vector3(40, 0, 0));
            var b = CreateRoad(root.transform, "North South", new Vector3(0, 0, -40), new Vector3(0, 0, 40));
            typeof(ContinuousSplineImplicitJunctionManager).GetMethod("Flush", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic).Invoke(null, null);
            var junctions = root.GetComponentsInChildren<JunctionData>();
            Require(junctions.Length == 1 && junctions[0].connectedRoads.Count == 4, "Generated crossing does not have exactly four mouths.");
            Require(a.Container.Spline.Count == 2 && b.Container.Spline.Count == 2, "Generated crossing changed the authored spline knots.");
            Require(a.GetLogicalSegments(0).Count(a.IsJunctionInteriorSegment) == 1
                && b.GetLogicalSegments(0).Count(b.IsJunctionInteriorSegment) == 1, "Generated road trimming is incorrect.");
            var triangles = (System.Collections.Generic.List<int>)typeof(JunctionData)
                .GetField("roadTriangles", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(junctions[0]);
            Require(triangles.Count > 0, "Generated crossing has no paving triangles.");
            Selection.activeGameObject = root;
            if (SceneView.lastActiveSceneView != null)
                SceneView.lastActiveSceneView.LookAt(new Vector3(0, 1, 0), Quaternion.Euler(90, 0, 0), 55, true);
            Directory.CreateDirectory("Logs");
            File.WriteAllText("Logs/road-junction-generated-scene.txt",
                $"PASS: one generated X junction; four mouths; two original knots per road; one trimmed interval per road; {triangles.Count / 3} paving triangles.\n");
            Debug.Log("Generated road junction validation passed. The isolated scene is open for inspection.");
        }

        private static LoftRoadBehaviour CreateRoad(Transform parent, string name, Vector3 start, Vector3 end)
        {
            var go = new GameObject(name);
            go.SetActive(false);
            go.transform.SetParent(parent);
            var container = go.AddComponent<SplineContainer>();
            var spline = new Spline();
            spline.Add(new BezierKnot(start), TangentMode.Linear);
            spline.Add(new BezierKnot(end), TangentMode.Linear);
            container.Spline = spline;
            var road = go.AddComponent<LoftRoadBehaviour>();
            road.Container = container;
            go.SetActive(true);
            return road;
        }
    }
}
#endif
