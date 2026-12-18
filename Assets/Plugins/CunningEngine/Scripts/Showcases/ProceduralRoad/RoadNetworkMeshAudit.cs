#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace Unity.Splines.Examples
{
    internal static class RoadNetworkMeshAudit
    {
        internal sealed class Snapshot
        {
            internal string name;
            internal Vector3[] positions, normals;
            internal Vector2[] uvs;
            internal int[] triangles;
            internal Matrix4x4 matrix;
        }

        internal sealed class PositionChangeProbe
        {
            private readonly List<MeshFilter> filters = new List<MeshFilter>();
            private readonly List<Vector3> positions = new List<Vector3>();

            internal bool HasChanged(GameObject root, Dictionary<int, Snapshot> baseline)
            {
                root.GetComponentsInChildren(true, filters);
                int count = 0;
                foreach (var filter in filters)
                {
                    var mesh = filter.sharedMesh;
                    if (mesh == null) continue;
                    count++;
                    if (!baseline.TryGetValue(filter.GetInstanceID(), out var previous)
                        || !previous.matrix.Equals(filter.transform.localToWorldMatrix)
                        || previous.positions.Length != mesh.vertexCount) return true;
                    mesh.GetVertices(positions);
                    for (int i = 0; i < positions.Count; i++)
                        if (!previous.positions[i].Equals(positions[i])) return true;
                }
                return count != baseline.Count;
            }
        }

        internal static Dictionary<int, Snapshot> Capture(GameObject root)
        {
            var result = new Dictionary<int, Snapshot>();
            foreach (var filter in root.GetComponentsInChildren<MeshFilter>(true))
            {
                var mesh = filter.sharedMesh;
                if (mesh == null) continue;
                result.Add(filter.GetInstanceID(), new Snapshot { name = filter.name, positions = mesh.vertices,
                    normals = mesh.normals, uvs = mesh.uv, triangles = mesh.triangles, matrix = filter.transform.localToWorldMatrix });
            }
            return result;
        }

        internal static object[] Compare(Dictionary<int, Snapshot> before, Dictionary<int, Snapshot> after)
        {
            var differences = new List<object>();
            foreach (int id in before.Keys.Union(after.Keys).OrderBy(id => id))
            {
                if (!before.TryGetValue(id, out var a) || !after.TryGetValue(id, out var b))
                {
                    differences.Add(new { id, presenceChanged = true });
                    continue;
                }
                bool positionsEqual = a.positions.SequenceEqual(b.positions), normalsEqual = a.normals.SequenceEqual(b.normals);
                bool uvsEqual = a.uvs.SequenceEqual(b.uvs), indicesEqual = a.triangles.SequenceEqual(b.triangles);
                bool transformEqual = a.matrix.Equals(b.matrix);
                if (positionsEqual && normalsEqual && uvsEqual && indicesEqual && transformEqual) continue;
                float maxPositionDelta = a.positions.Length == b.positions.Length ? 0 : float.PositiveInfinity;
                if (a.positions.Length == b.positions.Length)
                    for (int i = 0; i < a.positions.Length; i++) maxPositionDelta = Mathf.Max(maxPositionDelta, (a.positions[i] - b.positions[i]).magnitude);
                differences.Add(new { id, a.name, positionsEqual, normalsEqual, uvsEqual, indicesEqual, transformEqual, maxPositionDelta });
            }
            return differences.ToArray();
        }
    }
}
#endif
