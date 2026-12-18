#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using ProceduralToolkit.LibTessDotNet;
using UnityEngine;

namespace Unity.Splines.Examples
{
    internal static class RoadJunctionSurface
    {
        [ThreadStatic] private static SurfacePool threadPool;

        private sealed class SurfacePool : DefaultPool
        {
            public override void Register<T>(ITypePool typePool)
                => base.Register<T>(new CheckedTypePool<T>());
        }

        private sealed class CheckedTypePool<T> : ITypePool where T : class, Pooled<T>, new()
        {
            private readonly Queue<T> available = new Queue<T>();
            private readonly HashSet<T> membership = new HashSet<T>(ReferenceComparer<T>.Instance);
            public object Get()
            {
                if (available.Count == 0) return new T();
                T value = available.Dequeue();
                membership.Remove(value);
                return value;
            }
            public void Return(object value)
            {
                T item = (T)value;
                if (!membership.Add(item)) throw new InvalidOperationException("Tessellation object already pooled.");
                available.Enqueue(item);
            }
        }

        private sealed class ReferenceComparer<T> : IEqualityComparer<T> where T : class
        {
            internal static readonly ReferenceComparer<T> Instance = new ReferenceComparer<T>();
            public bool Equals(T a, T b) => ReferenceEquals(a, b);
            public int GetHashCode(T value) => RuntimeHelpers.GetHashCode(value);
        }

        private sealed class PoolValidationItem : Pooled<PoolValidationItem>
        {
            public PoolValidationItem() { }
            public void Init(IPool pool) { }
            public void Reset(IPool pool) { }
        }

        internal static void ValidatePoolReuse(IReadOnlyList<Vector3> boundary)
        {
            var vertices = new List<Vector3>(); var normals = new List<Vector3>();
            var uvs = new List<Vector2>(); var triangles = new List<int>();
            var expectedVertices = new List<Vector3>(); var expectedNormals = new List<Vector3>();
            var expectedUvs = new List<Vector2>(); var expectedTriangles = new List<int>();
            for (int pass = 0; pass < 5; pass++)
            {
                var outline = boundary.Select((p, i) => p + new Vector3(i % 3 * pass * 0.01f, 0, i % 2 * pass * 0.02f)).ToList();
                Fill(outline, expectedVertices, expectedNormals, expectedUvs, expectedTriangles, true);
                Fill(outline, vertices, normals, uvs, triangles);
                if (!vertices.SequenceEqual(expectedVertices) || !normals.SequenceEqual(expectedNormals)
                    || !uvs.SequenceEqual(expectedUvs) || !triangles.SequenceEqual(expectedTriangles))
                    throw new InvalidOperationException("Reused tessellation pool changed paving output.");
            }
            var pool = new CheckedTypePool<PoolValidationItem>();
            var value = pool.Get(); pool.Return(value);
            bool rejected = false;
            try { pool.Return(value); } catch (InvalidOperationException) { rejected = true; }
            if (!rejected || !ReferenceEquals(pool.Get(), value))
                throw new InvalidOperationException("Tessellation pool lost duplicate-return protection or reuse.");
        }

        internal static void Fill(IReadOnlyList<Vector3> boundary, List<Vector3> vertices,
            List<Vector3> normals, List<Vector2> uvs, List<int> triangles, bool referencePool = false)
        {
            vertices.Clear(); normals.Clear(); uvs.Clear(); triangles.Clear();
            if (boundary.Count < 3) return;
            var contour = new List<ContourVertex>(boundary.Count);
            for (int i = 0; i < boundary.Count; i++)
            {
                Vector3 p = boundary[i];
                if (i > 0 && (p - boundary[i - 1]).sqrMagnitude < 1e-10f) continue;
                contour.Add(new ContourVertex(new Vec3(p.x, p.y, p.z)));
            }
            var tess = referencePool ? new Tess() : new Tess(threadPool ?? (threadPool = new SurfacePool()));
            tess.AddContour(contour);
            tess.Tessellate(WindingRule.NonZero, ElementType.Polygons, 3, normal: new Vec3(0, 1, 0));
            for (int i = 0; i < tess.VertexCount; i++)
            {
                Vec3 p = tess.Vertices[i].Position;
                vertices.Add(new Vector3(p.X, p.Y, p.Z));
                normals.Add(Vector3.zero);
                uvs.Add(new Vector2(p.X * 0.1f, p.Z * 0.1f));
            }
            for (int i = 0; i < tess.ElementCount; i++)
            {
                int a = tess.Elements[i * 3], b = tess.Elements[i * 3 + 1], c = tess.Elements[i * 3 + 2];
                if (a < 0 || b < 0 || c < 0) continue;
                Vector3 normal = Vector3.Cross(vertices[b] - vertices[a], vertices[c] - vertices[a]);
                if (normal.sqrMagnitude <= 1e-12f) continue;
                if (normal.y < 0) { (b, c) = (c, b); normal = -normal; }
                triangles.Add(a); triangles.Add(b); triangles.Add(c);
                normals[a] += normal; normals[b] += normal; normals[c] += normal;
            }
            for (int i = 0; i < normals.Count; i++) normals[i] = normals[i].sqrMagnitude > 1e-12f ? normals[i].normalized : Vector3.up;
        }
    }
}
#endif
