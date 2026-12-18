#if UNITY_EDITOR
using System.Collections.Generic;
using UnityEngine;

namespace Unity.Splines.Examples
{
    internal static class JunctionCurveSampler
    {
        private static int cachedSegments = -1;
        private static Vector4[] weights = System.Array.Empty<Vector4>();

        internal static List<Vector3> Sample(Vector3 start, Vector3 end, Vector3 startNormal, Vector3 endNormal,
            float parameter, int segments, Vector3? origin = null)
        {
            var points = new List<Vector3>(segments >= 0 ? segments + 1 : 0);
            SampleInto(points, start, end, startNormal, endNormal, parameter, segments, origin);
            return points;
        }

        internal static void SampleInto(List<Vector3> points, Vector3 start, Vector3 end, Vector3 startNormal, Vector3 endNormal,
            float parameter, int segments, Vector3? origin = null)
        {
            points.Clear();
            if (segments < 0) return;
            if (points.Capacity < segments + 1) points.Capacity = segments + 1;
            if (cachedSegments != segments)
            {
                weights = new Vector4[segments + 1];
                for (int i = 0; i <= segments; i++)
                {
                    float t = i / (float)segments;
                    float u = 1 - t, tt = t * t, uu = u * u;
                    weights[i] = new Vector4(uu * u, 3 * uu * t, 3 * u * tt, tt * t);
                }
                cachedSegments = segments;
            }
            float strength = parameter * Vector3.Distance(start, end);
            Vector3 control0 = start + startNormal * strength;
            Vector3 control1 = end + endNormal * strength;
            for (int i = 0; i <= segments; i++)
            {
                Vector4 w = weights[i];
                Vector3 point = w.x * start;
                point += w.y * control0;
                point += w.z * control1;
                point += w.w * end;
                points.Add(origin.HasValue ? point - origin.Value : point);
            }
        }
    }
}
#endif
