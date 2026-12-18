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
        private sealed class SegmentPath
        {
            internal List<Vector3> positions, normals, tangents;
            internal List<float> curveUs;
            internal float length;
        }
        private readonly Dictionary<(Spline spline, float start, float end, float spacing), SegmentPath> m_RefreshPaths
            = new Dictionary<(Spline, float, float, float), SegmentPath>();
        private readonly Dictionary<Spline, (BezierKnot[] knots, bool closed, RoadSplineSampler sampler)> m_RefreshPathInputs
            = new Dictionary<Spline, (BezierKnot[], bool, RoadSplineSampler)>();

        private void ClearRefreshReadCaches()
        {
            m_ReadSemanticSplines.Clear();
            m_ProfilePathFrames.Clear();
            m_RefreshPaths.Clear();
            m_RefreshPathInputs.Clear();
        }

        private bool TryBuildSegmentPathLocal(Spline spline, float startCurveU, float endCurveU, float desiredSpacing,
            out List<Vector3> pathPoints, out List<Vector3> pathNormals, out List<Vector3> pathTangents,
            out List<float> pathCurveUs, out float totalLength)
        {
            bool scoped = m_SemanticReadDepth > 0 && spline != null;
            var key = (spline, startCurveU, endCurveU, desiredSpacing);
            if (scoped)
            {
                bool matches = m_RefreshPathInputs.TryGetValue(spline, out var input)
                    && input.closed == spline.Closed && input.knots.Length == spline.Count;
                for (int i = 0; matches && i < spline.Count; i++) matches = input.knots[i].Equals(spline[i]);
                if (!matches)
                {
                    foreach (var oldKey in m_RefreshPaths.Keys.Where(k => ReferenceEquals(k.spline, spline)).ToArray())
                        m_RefreshPaths.Remove(oldKey);
                    m_RefreshPathInputs[spline] = (spline.ToArray(), spline.Closed, new RoadSplineSampler(spline));
                }
                if (m_RefreshPaths.TryGetValue(key, out var cached))
                {
                    pathPoints = cached.positions; pathNormals = cached.normals; pathTangents = cached.tangents;
                    pathCurveUs = cached.curveUs; totalLength = cached.length;
                    RoadRuntimePerformance.RecordSegmentPathCacheHit();
                    return true;
                }
            }
            var sampler = scoped ? m_RefreshPathInputs[spline].sampler : spline != null ? new RoadSplineSampler(spline) : null;
            long started = RoadRuntimePerformance.Start();
            bool built = TryBuildSegmentPathLocalUncached(spline, startCurveU, endCurveU, desiredSpacing,
                out pathPoints, out pathNormals, out pathTangents, out pathCurveUs, out totalLength, sampler);
            RoadRuntimePerformance.RecordSegmentPathBuild(started);
            if (scoped && built)
                m_RefreshPaths[key] = new SegmentPath { positions = pathPoints, normals = pathNormals,
                    tangents = pathTangents, curveUs = pathCurveUs, length = totalLength };
            return built;
        }

        internal void ValidateSegmentPathReuse()
        {
            var spline = new Spline();
            for (int i = 0; i < 5; i++)
                spline.Add(new BezierKnot(new Unity.Mathematics.float3(i * 10, i, i % 2 * 4)), TangentMode.AutoSmooth);
            List<Vector3> first = null;
            void Compare(float start, float end, float spacing)
            {
                bool cached = TryBuildSegmentPathLocal(spline, start, end, spacing, out var p, out var n, out var t, out var u, out var length);
                bool direct = TryBuildSegmentPathLocalUncached(spline, start, end, spacing, out var rp, out var rn, out var rt, out var ru, out var referenceLength);
                if (cached != direct || !p.SequenceEqual(rp) || !n.SequenceEqual(rn) || !t.SequenceEqual(rt)
                    || !u.SequenceEqual(ru) || !length.Equals(referenceLength))
                    throw new InvalidOperationException("Scoped segment sampling differs from uncached sampling.");
            }
            using (ReadSemanticsForRefresh())
            {
                Compare(0.1f, 0.8f, 2f);
                TryBuildSegmentPathLocal(spline, 0.1f, 0.8f, 2f, out first, out _, out _, out _, out _);
                using (ReadSemanticsForRefresh())
                {
                    TryBuildSegmentPathLocal(spline, 0.1f, 0.8f, 2f, out var second, out _, out _, out _, out _);
                    if (!ReferenceEquals(first, second)) throw new InvalidOperationException("Nested sampling scope failed to reuse its path.");
                }
                Compare(0.2f, 0.9f, 3f);
                var knot = spline[2]; knot.Position.y += 1; spline[2] = knot;
                Compare(0.1f, 0.8f, 2f);
                spline.Closed = true;
                Compare(0.1f, 0.8f, 2f);
                Compare(0.8f, 0.8f, 2f);
            }
            if (m_RefreshPaths.Count != 0 || m_RefreshPathInputs.Count != 0)
                throw new InvalidOperationException("Sampling cache escaped its refresh scope.");
        }
    }
}
#endif
