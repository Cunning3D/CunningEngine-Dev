#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Splines.Extension;
using UnityEngine;
using UnityEngine.Splines;

namespace Unity.Splines.Examples
{
    public partial class LoftRoadBehaviour
    {
        private bool m_ReplacingEditableSegments;

        internal sealed class EditableSegmentPlan
        {
            internal sealed class Piece
            {
                internal int source, target;
                internal float start, end;
                internal Spline spline;
                internal float[] sourceKnots;
            }
            internal readonly LoftRoadBehaviour road;
            internal readonly List<Piece> pieces = new List<Piece>();
            internal readonly List<LoftRoadExtensionData> data = new List<LoftRoadExtensionData>();
            internal readonly List<RoadMarker> markers = new List<RoadMarker>();
            internal readonly Dictionary<long, RoadMarker> markerMap = new Dictionary<long, RoadMarker>();
            internal readonly List<Action> bindings = new List<Action>();
            internal readonly List<SplineKnotIndex[]> links = new List<SplineKnotIndex[]>();
            internal bool changed;
            internal EditableSegmentPlan(LoftRoadBehaviour road) { this.road = road; }
        }

        internal EditableSegmentPlan PrepareEditableSegments(IEnumerable<JunctionData> junctions)
        {
            var plan = new EditableSegmentPlan(this);
            for (int i = 0; i < LoftSplines.Count; i++)
            {
                var source = LoftSplines[i];
                var segments = GetLogicalSegments(i);
                bool split = segments.Count > 1 || segments.Any(IsJunctionInteriorSegment);
                if (!split)
                {
                    plan.pieces.Add(new EditableSegmentPlan.Piece { source = i, target = plan.pieces.Count, start = 0, end = 1, spline = source, sourceKnots = Enumerable.Range(0, source.Count).Select(k => (float)k).ToArray() });
                    plan.data.Add(m_RoadDatas[i]);
                    continue;
                }
                plan.changed = true;
                foreach (var segment in segments)
                {
                    if (!segment.IsValid || IsJunctionInteriorSegment(segment)) continue;
                    var result = RoadSplineSlice.Extract(source, segment.startCurveU, segment.endCurveU);
                    plan.pieces.Add(new EditableSegmentPlan.Piece { source = i, target = plan.pieces.Count,
                        start = segment.startCurveU, end = segment.endCurveU, spline = result.spline,
                        sourceKnots = result.spans.Select(span => span.sourceCurve + span.start).Concat(new[] { result.spans.Last().sourceCurve + result.spans.Last().end }).ToArray() });
                    var original = m_RoadDatas[i];
                    var clone = new LoftRoadExtensionData();
                    EditorJsonUtility.FromJsonOverwrite(EditorJsonUtility.ToJson(original), clone);
                    clone.width = RoadSplineSlice.SliceData(original.width, source, result.spline, segment.startCurveU, segment.endCurveU);
                    clone.laneWidth = RoadSplineSlice.SliceData(original.laneWidth, source, result.spline, segment.startCurveU, segment.endCurveU);
                    clone.leftSidewalkWidth = RoadSplineSlice.SliceData(original.leftSidewalkWidth, source, result.spline, segment.startCurveU, segment.endCurveU);
                    clone.rightSidewalkWidth = RoadSplineSlice.SliceData(original.rightSidewalkWidth, source, result.spline, segment.startCurveU, segment.endCurveU);
                    clone.greenBeltWidth = RoadSplineSlice.SliceData(original.greenBeltWidth, source, result.spline, segment.startCurveU, segment.endCurveU);
                    if (clone.division != null && original.division != null)
                    {
                        clone.division.sourceStart = original.division.SourceU(segment.startCurveU);
                        clone.division.sourceEnd = original.division.SourceU(segment.endCurveU);
                    }
                    clone.points.Clear(); clone.samplePoints.Clear(); clone.orderedJunctionPoints.Clear(); clone.connections.Clear();
                    clone.terrainHeights = original.terrainHeights;
                    clone.bridgePairs.Clear();
                    foreach (var bridge in original.bridgePairs)
                    {
                        float a = ComputeKnotCurveU(source, bridge.StartIndex), b = ComputeKnotCurveU(source, bridge.EndIndex);
                        if (b < segment.startCurveU || a > segment.endCurveU) continue;
                        int first = 0, last = result.spline.Count - 1;
                        while (first < last && result.spans[first].sourceCurve + result.spans[first].start < bridge.StartIndex) first++;
                        while (last > first && result.spans[last - 1].sourceCurve + result.spans[last - 1].end > bridge.EndIndex) last--;
                        clone.bridgePairs.Add(new BridgePair(first, last));
                    }
                    plan.data.Add(clone);
                }
            }
            if (!plan.changed) return plan;
            var mappedKnots = new Dictionary<SplineKnotIndex, List<SplineKnotIndex>>();
            foreach (var piece in plan.pieces)
                for (int k = 0; k < piece.sourceKnots.Length; k++)
                {
                    int original = Mathf.RoundToInt(piece.sourceKnots[k]);
                    if (Mathf.Abs(piece.sourceKnots[k] - original) > .000001f) continue;
                    if (LoftSplines[piece.source].Closed) original %= LoftSplines[piece.source].Count;
                    var key = new SplineKnotIndex(piece.source, original);
                    if (!mappedKnots.TryGetValue(key, out var targets)) mappedKnots.Add(key, targets = new List<SplineKnotIndex>());
                    targets.Add(new SplineKnotIndex(piece.target, k));
                }
            foreach (var entry in mappedKnots)
            {
                var linked = Container.KnotLinkCollection.GetKnotLinks(entry.Key);
                var targets = linked.Where(mappedKnots.ContainsKey).SelectMany(key => mappedKnots[key]).Distinct().ToArray();
                if (targets.Length > 1) plan.links.Add(targets);
            }
            foreach (var original in m_RoadMarkers)
            {
                var piece = FindEditablePiece(plan, original.splineIndex, original.curveU);
                if (piece == null)
                {
                    if (original.junctionRef != null) throw new InvalidOperationException("A junction marker has no retained road segment.");
                    continue;
                }
                var marker = new RoadMarker();
                JsonUtility.FromJsonOverwrite(JsonUtility.ToJson(original), marker);
                marker.splineIndex = piece.target;
                marker.curveU = Mathf.Clamp01((original.curveU - piece.start) / (piece.end - piece.start));
                marker.isEndpointBoundary = marker.curveU == 0 || marker.curveU == 1;
                marker.isPinnedToKnot = marker.isEndpointBoundary;
                if (marker.isEndpointBoundary) marker.boundaryRole = RoadMarkerBoundaryRole.Endpoint;
                marker.preferredKnotIndex = marker.curveU >= .5f ? piece.spline.Count - 1 : 0;
                marker.isGeneratedBoundaryControl = false;
                marker.isEditableSegmentEndpoint = marker.isEndpointBoundary;
                plan.markers.Add(marker); plan.markerMap.Add(marker.markerId, marker);
            }
            foreach (var junction in junctions)
            {
                if (junction == null) continue;
                foreach (var connection in junction.connectedRoads)
                {
                    if (connection == null || connection.roadBehaviour != this) continue;
                    if (!TryResolveConnectedRoadBinding(connection.markerId, connection.splineIndex, connection.knotIndex,
                        connection.cachedCurveU, connection.cachedPreferredKnotIndex, out _, out _, out float u, out _))
                        throw new InvalidOperationException("Cannot split a road with an unresolved junction binding.");
                    var piece = FindEditablePiece(plan, connection.splineIndex, u);
                    if (piece == null) throw new InvalidOperationException("A junction binding falls inside a removed interval.");
                    float targetU = Mathf.Clamp01((u - piece.start) / (piece.end - piece.start));
                    int knot = targetU >= .5f ? piece.spline.Count - 1 : 0;
                    if (connection.markerId == 0 && targetU > .000001f && targetU < .999999f)
                    {
                        knot = Array.FindIndex(piece.sourceKnots, value => Mathf.Abs(value - connection.knotIndex) < .000001f);
                        if (knot < 0) throw new InvalidOperationException("A manual junction knot was not retained by the split.");
                    }
                    plan.bindings.Add(() => { connection.splineIndex = piece.target; connection.cachedCurveU = targetU;
                        connection.knotIndex = knot; connection.cachedPreferredKnotIndex = knot; });
                }
            }
            return plan;
        }

        internal void ValidateIndependentJunctionEndpoint(JunctionData.ConnectedRoad connection)
        {
            int index = connection.splineIndex;
            var source = Container.Splines[index];
            var backup = new Spline(); backup.Copy(source);
            var others = Container.Splines.Select(JsonUtility.ToJson).ToArray();
            var before = connection.GetConnectionPoint();
            int endpoint = connection.cachedCurveU >= .5f ? source.Count - 1 : 0;
            if (Container.KnotLinkCollection.GetKnotLinks(new SplineKnotIndex(index, endpoint)).Count > 1)
                throw new InvalidOperationException("Junction range endpoint is still linked to another segment.");
            try
            {
                var knot = source[endpoint];
                var delta = new Unity.Mathematics.float3(.35f, 0, -.2f);
                knot.Position += delta; source[endpoint] = knot;
                var expected = before + transform.TransformVector((Vector3)delta);
                if (Vector3.Distance(connection.GetConnectionPoint(), expected) > .002f)
                    throw new InvalidOperationException("Editing a segment endpoint did not move its junction boundary.");
                for (int i = 0; i < others.Length; i++)
                    if (i != index && JsonUtility.ToJson(Container.Splines[i]) != others[i])
                        throw new InvalidOperationException("Editing a junction boundary changed another spline.");
                LoftAllRoads();
                if (m_LastChangedSplineIndices.Count != 1 || m_LastChangedSplineIndices[0] != index)
                    throw new InvalidOperationException("Editing one segment rebuilt unrelated splines.");
            }
            finally { source.Copy(backup); MarkSplineDirty(index); LoftAllRoads(); }
        }

        private static EditableSegmentPlan.Piece FindEditablePiece(EditableSegmentPlan plan, int source, float u)
            => plan.pieces.FirstOrDefault(piece => piece.source == source && u >= piece.start - 0.000001f && u <= piece.end + 0.000001f);

        internal void ApplyEditableSegments(EditableSegmentPlan plan)
        {
            if (!plan.changed) return;
            m_ReplacingEditableSegments = true;
            try
            {
                m_RoadDatas = plan.data;
                m_RoadMarkers = plan.markers;
                Container.KnotLinkCollection.Clear();
                Container.Splines = plan.pieces.Select(piece => piece.spline).ToArray();
                var detached = new HashSet<SplineKnotIndex>(plan.markers.Where(marker => marker.junctionRef != null && marker.isEndpointBoundary)
                    .Select(marker => new SplineKnotIndex(marker.splineIndex, marker.preferredKnotIndex)));
                foreach (var links in plan.links)
                {
                    var retained = links.Where(knot => !detached.Contains(knot)).ToArray();
                    for (int i = 1; i < retained.Length; i++) Container.KnotLinkCollection.Link(retained[0], retained[i]);
                }
                foreach (var bind in plan.bindings) bind();
                m_SplineSemanticCaches.Clear();
                MarkAllSplinesDirty();
            }
            finally { m_ReplacingEditableSegments = false; }
            EditorUtility.SetDirty(this);
            EditorUtility.SetDirty(Container);
        }
    }
}
#endif
