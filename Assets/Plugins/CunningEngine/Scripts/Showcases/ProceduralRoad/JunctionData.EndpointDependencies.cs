#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Splines;

namespace Unity.Splines.Examples
{
    public partial class JunctionData
    {
        private struct EndpointInput
        {
            internal ConnectedRoad connection;
            internal LoftRoadBehaviour road;
            internal Spline spline;
            internal long marker;
            internal int splineIndex, leftLanes, rightLanes;
            internal bool valid, requiresSampleDirection;
            internal float meshOffset, laneWidth;
            internal EdgePoints edges;

            internal bool Same(EndpointInput other)
                => ReferenceEquals(connection, other.connection) && road == other.road
                && ReferenceEquals(spline, other.spline) && marker == other.marker && splineIndex == other.splineIndex
                && valid == other.valid && requiresSampleDirection == other.requiresSampleDirection && leftLanes == other.leftLanes && rightLanes == other.rightLanes
                && meshOffset.Equals(other.meshOffset) && laneWidth.Equals(other.laneWidth)
                && edges.point0.Equals(other.edges.point0) && edges.point1.Equals(other.edges.point1)
                && edges.normal.Equals(other.edges.normal) && edges.normal0.Equals(other.edges.normal0) && edges.normal1.Equals(other.edges.normal1)
                && edges.point0CurbExtended.Equals(other.edges.point0CurbExtended) && edges.point1CurbExtended.Equals(other.edges.point1CurbExtended)
                && edges.point0RoadEdgeExtended.Equals(other.edges.point0RoadEdgeExtended) && edges.point1RoadEdgeExtended.Equals(other.edges.point1RoadEdgeExtended)
                && edges.point0SidewalkExtended.Equals(other.edges.point0SidewalkExtended) && edges.point1SidewalkExtended.Equals(other.edges.point1SidewalkExtended);
        }

        private readonly List<EndpointInput> m_AppliedEndpointInputs = new List<EndpointInput>();
        private Vector3 m_AppliedEndpointCenter;
        private bool m_HasAppliedEndpointInputs;

        private EndpointInput ReadEndpointInput(ConnectedRoad connection, Vector3 center)
        {
            var input = new EndpointInput { connection = connection };
            if (connection == null) return input;
            input.road = connection.roadBehaviour;
            input.marker = connection.markerId;
            input.splineIndex = connection.splineIndex;
            if (!connection.HasValidSplineReference() || !connection.TryGetRoadData(out var data)) return input;
            input.valid = true;
            if (connection.roadBehaviour.TryResolveConnectedRoadBinding(connection.markerId, connection.splineIndex, connection.knotIndex,
                connection.cachedCurveU, connection.cachedPreferredKnotIndex, out var source, out _, out float u, out _))
                input.requiresSampleDirection = Unity.Mathematics.math.lengthsq(SplineUtility.EvaluateTangent(source, u)) <= 1e-5f;
            input.spline = connection.roadBehaviour.Container.Splines[connection.splineIndex];
            input.leftLanes = data.leftLaneCount;
            input.rightLanes = data.rightLaneCount;
            input.laneWidth = data.laneWidth != null ? data.laneWidth.DefaultValue : 0;
            input.meshOffset = data.meshOffset;
            input.edges = connection.GetEdgePoints(center);
            return input;
        }

        private void CaptureAppliedEndpointInputs()
        {
            m_HasAppliedEndpointInputs = false;
            m_AppliedEndpointInputs.Clear();
            m_AppliedEndpointCenter = GetJunctionCenter();
            if (connectedRoads != null)
                foreach (var connection in connectedRoads)
                    m_AppliedEndpointInputs.Add(ReadEndpointInput(connection, m_AppliedEndpointCenter));
            m_HasAppliedEndpointInputs = true;
        }

        internal bool RequiresSplineEndpointRefresh()
        {
            if (!m_HasAppliedEndpointInputs || connectedRoads == null || connectedRoads.Count != m_AppliedEndpointInputs.Count) return true;
            Vector3 center = GetJunctionCenter();
            if (!center.Equals(m_AppliedEndpointCenter)) return true;
            for (int i = 0; i < connectedRoads.Count; i++)
                if (m_AppliedEndpointInputs[i].requiresSampleDirection
                    || !m_AppliedEndpointInputs[i].Same(ReadEndpointInput(connectedRoads[i], center))) return true;
            return false;
        }
    }
}
#endif
