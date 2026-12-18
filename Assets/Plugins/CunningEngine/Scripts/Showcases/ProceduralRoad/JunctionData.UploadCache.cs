#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using CunningEngine;
using UnityEngine;

namespace Unity.Splines.Examples
{
    public partial class JunctionData
    {
        private readonly JunctionUploadCache m_RoadUploadCache = new JunctionUploadCache();
        private readonly JunctionUploadCache m_SidewalkUploadCache = new JunctionUploadCache();

        private readonly JunctionDomainBuffers m_RoadDomainBuffers = new JunctionDomainBuffers();
        private readonly JunctionDomainBuffers m_SidewalkDomainBuffers = new JunctionDomainBuffers();

        private sealed class JunctionDomainBuffers
        {
            internal readonly List<Vector3> positions = new List<Vector3>(), normals = new List<Vector3>();
            internal readonly List<Vector2> uvs = new List<Vector2>();
            internal readonly List<int> indices = new List<int>(), materials = new List<int>(), areas = new List<int>();
            internal readonly List<uint> offsets = new List<uint>();

            internal void Clear()
            {
                positions.Clear(); normals.Clear(); uvs.Clear(); indices.Clear(); materials.Clear(); areas.Clear();
                offsets.Clear(); offsets.Add(0u);
            }
        }

        private sealed class JunctionUploadCache
        {
            internal ulong handle, dirtyId;
            internal Vector3[] positions = Array.Empty<Vector3>(), normals = Array.Empty<Vector3>();
            internal Vector2[] uvs = Array.Empty<Vector2>();
            internal int[] indices = Array.Empty<int>(), materials = Array.Empty<int>(), areas = Array.Empty<int>();
            internal uint[] offsets = Array.Empty<uint>();

            internal void Capture(ulong sourceHandle, List<Vector3> points, List<int> corners, List<Vector3> vertexNormals,
                List<Vector2> vertexUvs, List<int> materialIndices, List<int> areaIndices, List<uint> primitiveOffsets)
            {
                Copy(points, ref positions); Copy(corners, ref indices); Copy(vertexNormals, ref normals);
                Copy(vertexUvs, ref uvs); Copy(materialIndices, ref materials); Copy(areaIndices, ref areas);
                Copy(primitiveOffsets, ref offsets);
                handle = sourceHandle;
                dirtyId = NativeMethods.cunning_geo_get_dirty_id(handle);
            }

            private static void Copy<T>(List<T> source, ref T[] destination)
            {
                if (destination.Length != source.Count) destination = new T[source.Count];
                source.CopyTo(destination);
            }
        }

        private static bool ExactMatch<T>(T[] previous, List<T> current)
        {
            if (previous.Length != current.Count) return false;
            var comparer = EqualityComparer<T>.Default;
            for (int i = 0; i < previous.Length; i++)
                if (!comparer.Equals(previous[i], current[i])) return false;
            return true;
        }

        private bool TryUpdateJunctionDomain(ulong handle, JunctionUploadCache cache, List<Vector3> positions,
            List<int> indices, List<Vector3> normals, List<Vector2> uvs, List<int> materials, List<int> areas, List<uint> offsets)
        {
            if (cache.handle != handle || cache.dirtyId != NativeMethods.cunning_geo_get_dirty_id(handle)
                || cache.positions.Length != positions.Count || cache.normals.Length != normals.Count || cache.uvs.Length != uvs.Count
                || !ExactMatch(cache.indices, indices) || !ExactMatch(cache.offsets, offsets)
                || !ExactMatch(cache.materials, materials) || !ExactMatch(cache.areas, areas)) return false;
            bool pointsChanged = !ExactMatch(cache.positions, positions);
            bool normalsChanged = !ExactMatch(cache.normals, normals);
            bool uvsChanged = !ExactMatch(cache.uvs, uvs);
            if (!pointsChanged && !normalsChanged && !uvsChanged) return true;
            if (pointsChanged && NativeMethods.cunning_geo_update_point_positions_range_nosync(handle, 0,
                CopyVector3ListToBuffer(positions, ref m_CunningFlatPositionsBuffer), (uint)positions.Count) != positions.Count) return false;
            if (normalsChanged && NativeMethods.cunning_geo_update_vertex_attr_vec3_range_nosync(handle, "@N", 0,
                CopyVector3ListToBuffer(normals, ref m_CunningFlatNormalsBuffer), (uint)normals.Count) != normals.Count) return false;
            if (uvsChanged && NativeMethods.cunning_geo_update_vertex_attr_vec2_range_nosync(handle, "@uv", 0,
                CopyVector2ListToBuffer(uvs, ref m_CunningFlatUvBuffer), (uint)uvs.Count) != uvs.Count) return false;
            if (NativeMethods.cunning_geo_sync_cache(handle) == 0) return false;
            cache.Capture(handle, positions, indices, normals, uvs, materials, areas, offsets);
            return true;
        }
    }
}
#endif
