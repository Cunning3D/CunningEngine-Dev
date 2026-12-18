#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace Unity.Splines.Examples
{
    internal static partial class ContinuousSplineImplicitJunctionManager
    {
        [MenuItem("Tools/Cunning/Roads/Commit Editable Junction Segments")]
        private static void CommitCurrentEditableSegments()
        {
            if (IsApplyingChanges || s_PendingSolve != null || s_FlushPending)
                throw new InvalidOperationException("Wait for the current junction solve before committing editable segments.");
            var roads = CollectEligibleRoads();
            var junctions = UnityEngine.Object.FindObjectsOfType<JunctionData>().Where(j => !j.IsPreview).ToArray();
            IsApplyingChanges = true;
            try { CommitEditableSegments(roads, junctions, true); }
            finally { IsApplyingChanges = false; }
            foreach (var road in roads) EnqueueRoad(road, -1);
        }

        private static bool CommitEditableSegments(IReadOnlyList<LoftRoadBehaviour> roads, JunctionData[] junctions, bool recordUndo)
        {
            var timing = System.Diagnostics.Stopwatch.StartNew();
            var plans = roads.Select(road => road.PrepareEditableSegments(junctions)).Where(plan => plan.changed).ToArray();
            if (plans.Length == 0) return false;
            var endpoints = junctions.SelectMany(j => j.connectedRoads).Where(c => c != null && c.HasValidSplineReference())
                .ToDictionary(c => c, c => c.GetConnectionPoint());
            var boundaries = junctions.SelectMany(j => j.connectedRoads.Where(c => c != null && c.HasValidSplineReference())
                .Select(c => new { connection = c, junction = j, edges = c.GetEdgePoints(j.GetJunctionCenter()) })).ToArray();
            int before = roads.Sum(road => road.Container.Splines.Count);
            int group = -1;
            if (recordUndo)
            {
                Undo.IncrementCurrentGroup(); group = Undo.GetCurrentGroup(); Undo.SetCurrentGroupName("Split Editable Road Segments");
                var objects = plans.SelectMany(p => new UnityEngine.Object[] { p.road, p.road.Container })
                    .Concat(junctions.Cast<UnityEngine.Object>()).ToArray();
                Undo.RegisterCompleteObjectUndo(objects, "Split Editable Road Segments");
            }
            try
            {
                foreach (var plan in plans) plan.road.ApplyEditableSegments(plan);
                var changedRoads = new HashSet<LoftRoadBehaviour>(plans.Select(p => p.road));
                foreach (var junction in junctions)
                {
                    if (!junction.connectedRoads.Any(c => c != null && changedRoads.Contains(c.roadBehaviour))) continue;
                    junction.SetImplicitAutoState(false, string.Empty);
                    s_AppliedCandidates.Remove(junction);
                    EditorUtility.SetDirty(junction);
                }
                float maximumError = 0;
                foreach (var pair in endpoints)
                {
                    if (!pair.Key.HasValidSplineReference()) throw new InvalidOperationException("Spline commit lost a junction binding.");
                    maximumError = Mathf.Max(maximumError, Vector3.Distance(pair.Value, pair.Key.GetConnectionPoint()));
                }
                if (maximumError > .002f) throw new InvalidOperationException("Spline commit moved a junction endpoint: " + maximumError);
                float maximumBoundaryError = 0;
                var vectorFields = typeof(JunctionData.EdgePoints).GetFields().Where(field => field.FieldType == typeof(Vector3)).ToArray();
                foreach (var boundary in boundaries)
                {
                    var actual = boundary.connection.GetEdgePoints(boundary.junction.GetJunctionCenter());
                    foreach (var field in vectorFields)
                        maximumBoundaryError = Mathf.Max(maximumBoundaryError,
                            Vector3.Distance((Vector3)field.GetValue(boundary.edges), (Vector3)field.GetValue(actual)));
                }
                if (maximumBoundaryError > .005f) throw new InvalidOperationException("Spline commit changed junction boundary geometry: " + maximumBoundaryError);
                s_MarkerApplyMilliseconds += timing.Elapsed.TotalMilliseconds;
                timing.Restart();
                foreach (var plan in plans)
                {
                    for (int i = 0; i < plan.road.Container.Splines.Count; i++)
                        if (plan.road.GetLogicalSegments(i).Any(plan.road.IsJunctionInteriorSegment))
                            throw new InvalidOperationException("A retained editable spline was classified as junction interior.");
                    plan.road.LoftAllRoads();
                }
                s_RoadRefreshMilliseconds = timing.Elapsed.TotalMilliseconds;
                timing.Restart();
                foreach (var junction in junctions) junction.UpdateJunctionMesh();
                s_JunctionMeshMilliseconds = timing.Elapsed.TotalMilliseconds;
                s_UpdatedJunctionCount = junctions.Length;
                int validatedEndpoints = 0;
                if (!recordUndo)
                    foreach (var road in plans.Select(plan => plan.road))
                    {
                        var connection = endpoints.Keys.FirstOrDefault(c => c.roadBehaviour == road && c.markerId != 0);
                        if (connection == null) continue;
                        road.ValidateIndependentJunctionEndpoint(connection);
                        validatedEndpoints++;
                    }
                s_AppliedRoadInputs.Clear();
                File.WriteAllText(recordUndo ? "Logs/road-editable-segments.json" : "Logs/road-editable-segments-validation.json",
                    Newtonsoft.Json.JsonConvert.SerializeObject(new { before, after = roads.Sum(r => r.Container.Splines.Count),
                        changedRoads = plans.Length, junctions = junctions.Length, connections = endpoints.Count, validatedEndpoints, maximumBoundaryError, maximumEndpointError = maximumError,
                        recordedAtUtc = DateTime.UtcNow.ToString("O") }));
                if (recordUndo) Undo.CollapseUndoOperations(group);
                return true;
            }
            catch
            {
                if (recordUndo) Undo.RevertAllDownToGroup(group);
                throw;
            }
        }
    }
}
#endif
