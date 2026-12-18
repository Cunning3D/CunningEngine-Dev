#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Splines;

namespace Unity.Splines.Examples
{
    internal static class RoadSplineSlice
    {
        internal readonly struct Span
        {
            internal readonly int sourceCurve;
            internal readonly float start, end;
            internal Span(int curve, float start, float end) { sourceCurve = curve; this.start = start; this.end = end; }
        }

        internal sealed class Result
        {
            internal readonly Spline spline = new Spline();
            internal readonly List<Span> spans = new List<Span>();
        }

        internal static Result Extract(Spline source, float start, float end)
        {
            if (source == null || source.Count < 2 || start < 0 || end > 1 || !(end > start))
                throw new ArgumentException("A spline slice requires a nonempty normalized interval.");
            int first = source.SplineToCurveT(start, out float firstT);
            int last = source.SplineToCurveT(end, out float lastT);
            var result = new Result();
            for (int index = first; index <= last; index++)
            {
                float a = index == first ? firstT : 0;
                float b = index == last ? lastT : 1;
                if (!(b > a)) continue;
                var curve = source.GetCurve(index);
                if (b < 1) CurveUtility.Split(curve, b, out curve, out _);
                if (a > 0) CurveUtility.Split(curve, a / b, out _, out curve);
                quaternion startRotation = Rotation(source, index, a);
                quaternion endRotation = Rotation(source, index, b);
                if (result.spline.Count == 0)
                    result.spline.Add(new BezierKnot(curve.P0, float3.zero,
                        math.mul(math.inverse(startRotation), curve.P1 - curve.P0), startRotation), TangentMode.Broken);
                else
                {
                    int previous = result.spline.Count - 1;
                    var knot = result.spline[previous];
                    knot.TangentOut = math.mul(math.inverse(knot.Rotation), curve.P1 - curve.P0);
                    result.spline.SetKnotNoNotify(previous, knot);
                }
                result.spline.Add(new BezierKnot(curve.P3,
                    math.mul(math.inverse(endRotation), curve.P2 - curve.P3), float3.zero, endRotation), TangentMode.Broken);
                result.spans.Add(new Span(index, a, b));
            }
            if (result.spans.Count == 0) throw new InvalidOperationException("The spline slice contains no curves.");
            CopyEmbeddedData(source, result.spline, start, end);
            return result;
        }

        private static quaternion Rotation(Spline source, int curve, float t)
        {
            if (t == 0) return source[curve].Rotation;
            if (t == 1) return source[(curve + 1) % source.Count].Rotation;
            return quaternion.LookRotationSafe(CurveUtility.EvaluateTangent(source.GetCurve(curve), t), source.GetCurveUpVector(curve, t));
        }

        internal static SplineData<T> SliceData<T>(SplineData<T> data, Spline source, Spline target, float start, float end)
        {
            if (data == null) return null;
            var result = new SplineData<T> { DefaultValue = data.DefaultValue, PathIndexUnit = PathIndexUnit.Normalized };
            foreach (var point in data)
            {
                float u = SplineUtility.GetNormalizedInterpolation(source, point.Index, data.PathIndexUnit);
                result.Add((u - start) / (end - start), point.Value);
            }
            return result;
        }

        private static void CopyEmbeddedData(Spline source, Spline target, float start, float end)
        {
            foreach (string key in source.GetFloatDataKeys()) { source.TryGetFloatData(key, out var data); target.SetFloatData(key, SliceData(data, source, target, start, end)); }
            foreach (string key in source.GetIntDataKeys()) { source.TryGetIntData(key, out var data); target.SetIntData(key, SliceData(data, source, target, start, end)); }
            foreach (string key in source.GetFloat4DataKeys()) { source.TryGetFloat4Data(key, out var data); target.SetFloat4Data(key, SliceData(data, source, target, start, end)); }
            foreach (string key in source.GetObjectDataKeys()) { source.TryGetObjectData(key, out var data); target.SetObjectData(key, SliceData(data, source, target, start, end)); }
        }

        internal static void Validate()
        {
            foreach (bool closed in new[] { false, true })
            {
                var source = new Spline();
                for (int i = 0; i < 6; i++)
                    source.Add(new BezierKnot(new float3(i * 9, i % 3, (i % 2) * 12)), TangentMode.AutoSmooth);
                source.Closed = closed;
                var original = new BezierKnot[source.Count];
                for (int i = 0; i < source.Count; i++) original[i] = source[i];
                foreach (var range in new[] { new Vector2(0, 1), new Vector2(.13f, .77f), new Vector2(.21f, .23f), new Vector2(.83f, 1) })
                {
                    var slice = Extract(source, range.x, range.y);
                    for (int i = 0; i < slice.spans.Count; i++)
                    {
                        var span = slice.spans[i];
                        for (int n = 0; n <= 32; n++)
                        {
                            float t = n / 32f;
                            float3 expected = CurveUtility.EvaluatePosition(source.GetCurve(span.sourceCurve), math.lerp(span.start, span.end, t));
                            float3 actual = CurveUtility.EvaluatePosition(slice.spline.GetCurve(i), t);
                            if (math.distance(expected, actual) > .0001f)
                                throw new InvalidOperationException("Spline slicing changed the Bezier path.");
                        }
                    }
                    for (int i = 0; i < source.Count; i++)
                        if (!source[i].Equals(original[i])) throw new InvalidOperationException("Spline slicing changed the source knots.");
                }
            }
        }
    }
}
#endif

