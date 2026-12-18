#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using UnityEngine;

namespace Unity.Splines.Examples
{
    public partial class LoftRoadBehaviour
    {
        private sealed class ProfilePathFrames
        {
            internal Vector3[] binormals;
            internal float[] distances;
            internal float totalLength;
        }
        private readonly Dictionary<(List<Vector3> points, List<Vector3> normals, List<Vector3> tangents), ProfilePathFrames>
            m_ProfilePathFrames = new Dictionary<(List<Vector3>, List<Vector3>, List<Vector3>), ProfilePathFrames>();

        private ProfilePathFrames GetProfilePathFrames(List<Vector3> points, List<Vector3> normals, List<Vector3> tangents)
        {
            var key = (points, normals, tangents);
            if (m_SemanticReadDepth > 0 && m_ProfilePathFrames.TryGetValue(key, out var cached)) return cached;
            var frames = new ProfilePathFrames { binormals = new Vector3[points.Count], distances = new float[points.Count] };
            float distance = 0;
            for (int i = 0; i < points.Count; i++)
            {
                frames.binormals[i] = Vector3.Cross(normals[i], tangents[i]).normalized;
                if (i > 0) distance += Vector3.Distance(points[i], points[i - 1]);
                frames.distances[i] = distance;
                if (i + 1 < points.Count) frames.totalLength += Vector3.Distance(points[i], points[i + 1]);
            }
            if (m_SemanticReadDepth > 0) m_ProfilePathFrames.Add(key, frames);
            return frames;
        }

        internal void ValidateProfilePathFrames()
        {
            var points = new List<Vector3>();
            var normals = new List<Vector3>();
            var tangents = new List<Vector3>();
            for (int i = 0; i < 1000; i++)
            {
                points.Add(new Vector3(i * 0.31f, Mathf.Sin(i), Mathf.Cos(i * 0.2f)));
                normals.Add(i % 3 == 0 ? Vector3.up : new Vector3(0.1f, 0.9f, 0.3f).normalized);
                tangents.Add(i % 7 == 0 ? Vector3.zero : new Vector3(1f, 0.2f, Mathf.Sin(i)).normalized);
            }
            using (ReadSemanticsForRefresh())
            {
                var frames = GetProfilePathFrames(points, normals, tangents);
                if (!ReferenceEquals(frames, GetProfilePathFrames(points, normals, tangents)))
                    throw new InvalidOperationException("Road profiles did not reuse their path frames.");
                float distance = 0;
                for (int i = 0; i < points.Count; i++)
                {
                    if (i > 0) distance += Vector3.Distance(points[i], points[i - 1]);
                    if (!frames.distances[i].Equals(distance)
                        || !frames.binormals[i].Equals(Vector3.Cross(normals[i], tangents[i]).normalized))
                        throw new InvalidOperationException("Shared profile frames changed geometry or UV distance.");
                }
                if (ReferenceEquals(frames, GetProfilePathFrames(points, normals, new List<Vector3>(tangents))))
                    throw new InvalidOperationException("Different profile inputs reused stale frames.");
            }
            if (m_ProfilePathFrames.Count != 0) throw new InvalidOperationException("Profile frames escaped their build scope.");
        }
    }
}
#endif
