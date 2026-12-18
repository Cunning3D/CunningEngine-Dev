#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Splines;

namespace Unity.Splines.Examples
{
    public partial class LoftRoadBehaviour
    {
        private sealed class RoadGizmoSamples
        {
            internal Spline spline;
            internal BezierKnot[] knots;
            internal bool closed;
            internal int segments;
            internal Vector3[] positions, tangents;
        }
        private readonly List<RoadGizmoSamples> m_RoadGizmoSamples = new List<RoadGizmoSamples>();

        private RoadGizmoSamples GetRoadGizmoSamples(int index, Spline spline, int segments)
        {
            while (m_RoadGizmoSamples.Count <= index) m_RoadGizmoSamples.Add(null);
            var cached = m_RoadGizmoSamples[index];
            bool matches = cached != null && ReferenceEquals(cached.spline, spline) && cached.closed == spline.Closed
                && cached.segments == segments && cached.knots.Length == spline.Count;
            for (int i = 0; matches && i < spline.Count; i++) matches = cached.knots[i].Equals(spline[i]);
            if (matches) return cached;
            var sampler = new RoadSplineSampler(spline);
            if (cached == null) cached = new RoadGizmoSamples();
            cached.spline = spline;
            cached.knots = spline.ToArray();
            cached.closed = spline.Closed;
            cached.segments = segments;
            if (cached.positions == null || cached.positions.Length != segments + 1)
            {
                cached.positions = new Vector3[segments + 1];
                cached.tangents = new Vector3[segments + 1];
            }
            float step = 1f / segments;
            for (int i = 0; i <= segments; i++)
            {
                cached.positions[i] = sampler.EvaluatePosition(i * step);
                cached.tangents[i] = sampler.EvaluateTangent(i * step);
            }
            m_RoadGizmoSamples[index] = cached;
            return cached;
        }

        internal void ValidateRoadGizmoSamples()
        {
            var spline = new Spline();
            for (int i = 0; i < 7; i++)
                spline.Add(new BezierKnot(new Unity.Mathematics.float3(i * 8, i % 3, i % 2 * 5)), TangentMode.AutoSmooth);
            void Check(int segments)
            {
                var samples = GetRoadGizmoSamples(0, spline, segments);
                float step = 1f / segments;
                for (int i = 0; i <= segments; i++)
                    if (!samples.positions[i].Equals((Vector3)spline.EvaluatePosition(i * step))
                        || !samples.tangents[i].Equals((Vector3)spline.EvaluateTangent(i * step)))
                        throw new InvalidOperationException("Cached Gizmo samples differ from the original drawing path.");
                if (!ReferenceEquals(samples, GetRoadGizmoSamples(0, spline, segments)))
                    throw new InvalidOperationException("Unchanged Gizmo samples were rebuilt.");
            }
            try
            {
                Check(129);
                var knot = spline[3]; knot.Position.x += 2; spline[3] = knot;
                Check(129);
                spline.Closed = true;
                Check(129);
                Check(37);
            }
            finally { m_RoadGizmoSamples.Clear(); }
        }
    }
}
#endif
