#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using UnityEngine;

namespace Unity.Splines.Examples
{
    public partial class LoftRoadBehaviour
    {
        internal void ValidateLaneDirectionIndependentOfSampling(JunctionData junction)
        {
            var marker = RoadMarkers[0];
            var lane = new LaneMeshData { splineIndex = 0, startKnotIndex = 0, startMarkerId = marker.markerId };
            lane.points.Add((Vector3)Container.Spline[0].Position);
            lane.points.Add(lane.points[0] + new Vector3(3, 0, 1));
            var first = new List<LaneJunctionEndpointInfo>();
            var second = new List<LaneJunctionEndpointInfo>();
            AppendLaneEndpointInfo(lane, junction, true, first, junction.GetJunctionCenter());
            Vector3 expected = -EvaluateSplineWorldTangent(0, 0); expected.y = 0; expected.Normalize();
            if (Vector3.Dot(first[0].inwardNormal, expected) < .9999f)
                throw new InvalidOperationException("Lane direction does not face out of the segment into the junction.");
            lane.points[1] = lane.points[0] + new Vector3(1, 0, 3);
            AppendLaneEndpointInfo(lane, junction, true, second, junction.GetJunctionCenter());
            if (first.Count != 1 || second.Count != 1 || !first[0].point.Equals(second[0].point)
                || !first[0].inwardNormal.Equals(second[0].inwardNormal))
                throw new InvalidOperationException("Lane endpoint direction depends on tessellation density.");
        }
    }
}
#endif
