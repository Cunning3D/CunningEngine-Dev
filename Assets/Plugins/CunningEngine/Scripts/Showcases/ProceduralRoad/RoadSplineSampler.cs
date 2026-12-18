using UnityEngine;
using UnityEngine.Splines;

namespace Unity.Splines.Examples
{
    // Immutable curve cache for one synchronous sampling pass.
    internal sealed class RoadSplineSampler
    {
        private readonly Spline spline;
        private readonly BezierCurve[] curves;
        private readonly float[] ends;
        private readonly float length;
        private float[] knotCurveUs;
        // Matches the distance table in the pinned com.unity.splines 2.6.1 package.
        private const int UnityCurveDistanceResolution = 30;
        private readonly DistanceToInterpolation[][] distanceTables;

        internal RoadSplineSampler(Spline spline)
        {
            this.spline = spline;
            int count = spline.Count > 1 ? (spline.Closed ? spline.Count : spline.Count - 1) : 0;
            curves = new BezierCurve[count];
            distanceTables = new DistanceToInterpolation[count][];
            ends = new float[count];
            float accumulated = 0f;
            for (int i = 0; i < count; i++)
            {
                curves[i] = spline.GetCurve(i);
                accumulated += spline.GetCurveLength(i);
                ends[i] = accumulated;
            }
            length = spline.GetLength();
        }

        internal Vector3 EvaluatePosition(float u)
        {
            if (curves.Length == 0) return spline.EvaluatePosition(u);
            int index = ResolveCurve(u, out float t);
            return CurveUtility.EvaluatePosition(curves[index], t);
        }

        internal Vector3 EvaluateTangent(float u)
        {
            if (curves.Length == 0) return spline.EvaluateTangent(u);
            int index = ResolveCurve(u, out float t);
            return CurveUtility.EvaluateTangent(curves[index], t);
        }

        internal float GetKnotCurveU(int index)
        {
            if (knotCurveUs == null)
            {
                knotCurveUs = new float[spline.Count];
                for (int i = 0; i < knotCurveUs.Length; i++)
                    knotCurveUs[i] = spline.Count <= 1 ? 0f : Mathf.Clamp01(
                        SplineUtility.GetNormalizedInterpolation(spline, i, PathIndexUnit.Knot));
            }
            return knotCurveUs[index];
        }

        internal int ResolveKnotIndex(float u, float epsilon)
        {
            if (spline.Count == 0) return -1;
            if (float.IsNaN(u)) return 0;
            if (!(length > 0f))
            {
                for (int i = 0; i < spline.Count; i++)
                    if (Mathf.Abs(GetKnotCurveU(i) - u) <= epsilon) return i;
                return 0;
            }
            int low = 0, high = spline.Count;
            while (low < high)
            {
                int middle = low + (high - low) / 2;
                if (u - GetKnotCurveU(middle) > epsilon) low = middle + 1;
                else high = middle;
            }
            return low < spline.Count && Mathf.Abs(GetKnotCurveU(low) - u) <= epsilon ? low : 0;
        }

        private int FindCurve(float distance)
        {
            int low = 0, high = ends.Length;
            while (low < high)
            {
                int mid = low + (high - low) / 2;
                if (distance <= ends[mid]) high = mid;
                else low = mid + 1;
            }
            return low;
        }

        private int ResolveCurve(float u, out float t)
        {
            float distance = Mathf.Clamp01(u) * length;
            int low = FindCurve(distance);
            if (low == curves.Length) { t = 1f; return low - 1; }
            float start = low == 0 ? 0f : ends[low - 1];
            t = GetCurveInterpolation(low, distance - start);
            return low;
        }

        private float GetCurveInterpolation(int curveIndex, float distance)
        {
            if (distance <= 0f) return 0f;
            var table = distanceTables[curveIndex];
            if (table == null)
            {
                table = new DistanceToInterpolation[UnityCurveDistanceResolution];
                CurveUtility.CalculateCurveLengths(curves[curveIndex], table);
                distanceTables[curveIndex] = table;
            }
            if (distance >= table[table.Length - 1].Distance) return 1f;
            int low = 1, high = table.Length;
            while (low < high)
            {
                int middle = low + (high - low) / 2;
                if (distance < table[middle].Distance) high = middle;
                else low = middle + 1;
            }
            if (low == table.Length) return 1f;
            var previous = table[low - 1];
            var next = table[low];
            return Unity.Mathematics.math.lerp(previous.T, next.T,
                (distance - previous.Distance) / (next.Distance - previous.Distance));
        }
    }
}
