#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using CunningEngine;
using UnityEngine;

namespace Unity.Splines.Examples
{
    public partial class JunctionData
    {
        internal void ValidateDomainUploadCache()
        {
            ulong handle = 0;
            var cache = new JunctionUploadCache();
            var positions = new List<Vector3> { Vector3.zero, Vector3.right, Vector3.forward };
            var indices = new List<int> { 0, 2, 1 };
            var normals = new List<Vector3> { Vector3.up, Vector3.up, Vector3.up };
            var uvs = new List<Vector2> { Vector2.zero, Vector2.up, Vector2.right };
            var materials = new List<int> { 0 };
            var areas = new List<int> { 0 };
            var offsets = new List<uint> { 0, 3 };
            var actual = new Mesh();
            var expected = new Mesh();
            try
            {
                for (int step = 0; step < 5; step++)
                {
                    if (step == 1) positions[1] += Vector3.right;
                    if (step == 2) normals[0] = new Vector3(0.1f, 0.99f, 0).normalized;
                    if (step == 3) uvs[1] += Vector2.one;
                    if (step == 4) { indices[1] = 1; indices[2] = 2; }
                    if (step >= 1 && step <= 3 && !TryUpdateJunctionDomain(handle, cache, positions, indices, normals, uvs, materials, areas, offsets))
                        throw new InvalidOperationException("Junction attribute change rejected the incremental path.");
                    if (!UploadTriangleDomainToHandle(ref handle, cache, positions, indices, normals, uvs, materials, areas, offsets))
                        throw new InvalidOperationException("Cached junction upload failed.");
                    ulong dirty = NativeMethods.cunning_geo_get_dirty_id(handle);
                    if (!UploadTriangleDomainToHandle(ref handle, cache, positions, indices, normals, uvs, materials, areas, offsets)
                        || dirty != NativeMethods.cunning_geo_get_dirty_id(handle))
                        throw new InvalidOperationException("Unchanged junction geometry was uploaded again.");
                    if (!CunningNativeMeshBuilder.TryFillMeshFromHandle(handle, actual, "cached", false, out _))
                        throw new InvalidOperationException("Cannot read cached junction mesh.");
                    cache.handle = 0;
                    if (!UploadTriangleDomainToHandle(ref handle, cache, positions, indices, normals, uvs, materials, areas, offsets)
                        || !CunningNativeMeshBuilder.TryFillMeshFromHandle(handle, expected, "full", false, out _))
                        throw new InvalidOperationException("Cannot read full junction mesh.");
                    if (!actual.vertices.SequenceEqual(expected.vertices) || !actual.normals.SequenceEqual(expected.normals)
                        || !actual.uv.SequenceEqual(expected.uv) || !actual.triangles.SequenceEqual(expected.triangles))
                        throw new InvalidOperationException("Cached junction upload differs from full upload at step " + step);
                }
            }
            finally
            {
                ReleaseGeometryHandle(ref handle);
                DestroyImmediate(actual);
                DestroyImmediate(expected);
            }
        }
    }
}
#endif
