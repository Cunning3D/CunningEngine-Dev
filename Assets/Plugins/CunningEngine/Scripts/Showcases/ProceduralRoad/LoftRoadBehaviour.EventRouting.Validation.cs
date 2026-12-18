#if UNITY_EDITOR
using System;
using System.Linq;
using UnityEngine.Splines;

namespace Unity.Splines.Examples
{
    public partial class LoftRoadBehaviour
    {
        internal void ValidateSamplePointSampling()
        {
            var data = new UnityEditor.Splines.Extension.LoftRoadExtensionData();
            data.laneWidth = new SplineData<float> { DefaultValue = 3.5f };
            data.leftSidewalkWidth = new SplineData<float> { DefaultValue = 2f };
            data.rightSidewalkWidth = new SplineData<float> { DefaultValue = 2f };
            data.Cook();
            var spline = new Spline();
            for (int i = 0; i < 80; i++)
                spline.Add(new BezierKnot(new Unity.Mathematics.float3(i * 2, i % 3, (float)Math.Sin(i) * 4)), TangentMode.AutoSmooth);
            ValidateSampleMetadataLookup(spline);
            var coincident = new Spline();
            for (int i = 0; i < 8; i++) coincident.Add(new BezierKnot(new Unity.Mathematics.float3(i / 3, 0, 0)));
            ValidateSampleMetadataLookup(coincident);
            var collapsed = new Spline();
            for (int i = 0; i < 4; i++) collapsed.Add(new BezierKnot(Unity.Mathematics.float3.zero));
            ValidateSampleMetadataLookup(collapsed);
            foreach (bool closed in new[] { false, true })
            {
                spline.Closed = closed;
                BuildSegmentSamplePointsForSpline(3, 0, data, spline, false);
                var expected = data.samplePoints.Select(UnityEngine.JsonUtility.ToJson).ToArray();
                BuildSegmentSamplePointsForSpline(3, 0, data, spline);
                if (!expected.SequenceEqual(data.samplePoints.Select(UnityEngine.JsonUtility.ToJson)))
                    throw new InvalidOperationException("Fast road sample generation changed point positions or metadata.");
            }
        }

        private static void ValidateSampleMetadataLookup(Spline spline)
        {
            foreach (bool closed in new[] { false, true })
            {
                spline.Closed = closed;
                var sampler = new RoadSplineSampler(spline);
                for (int i = -1; i <= 10001; i++) Check(i / 10000f);
                for (int i = 0; i < spline.Count; i++)
                {
                    float u = ComputeKnotCurveU(spline, i);
                    if (!sampler.GetKnotCurveU(i).Equals(u)) throw new InvalidOperationException("Cached knot parameter changed.");
                    Check(u);
                    Check(u - SegmentRuntimeCurveUEpsilon);
                    Check(u + SegmentRuntimeCurveUEpsilon);
                }
                Check(float.NaN);
                void Check(float u)
                {
                    if (sampler.ResolveKnotIndex(u, SegmentRuntimeCurveUEpsilon) != ResolveKnotIndexAtCurveU(spline, u, -1))
                        throw new InvalidOperationException($"Cached metadata mismatch: u={u:R}, closed={closed}, length={spline.GetLength():R}, knot={sampler.ResolveKnotIndex(u, SegmentRuntimeCurveUEpsilon)}/{ResolveKnotIndexAtCurveU(spline, u, -1)}.");
                }
            }
        }

        internal void ValidateForeignSplineEvents()
        {
            var dirtyGeometry = m_DirtySplineIndices.ToArray();
            var dirtyDownstream = m_DirtyDownstreamSplineIndices.ToArray();
            bool forceRebuild = m_ForceFullSplineRebuild;
            bool built = m_HasBuiltSplineGeometryCaches;
            int children = transform.childCount;
            var foreign = new Spline();
            foreach (var spline in new[] { foreign, null })
            {
                OnAfterSplineWasModified(spline);
                if (!m_DirtySplineIndices.SetEquals(dirtyGeometry)
                    || !m_DirtyDownstreamSplineIndices.SetEquals(dirtyDownstream)
                    || m_ForceFullSplineRebuild != forceRebuild || m_HasBuiltSplineGeometryCaches != built
                    || transform.childCount != children)
                    throw new InvalidOperationException("An unrelated spline event rebuilt or invalidated this road.");
            }
        }
    }
}
#endif
