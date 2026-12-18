#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace Unity.Splines.Examples
{
    public partial class LoftRoadBehaviour
    {
        private int[] m_AssemblyMaterialRemap = Array.Empty<int>();
        private readonly Dictionary<int, SegmentDomainContributionCache> m_ContributionTargets = new Dictionary<int, SegmentDomainContributionCache>();
        private static readonly int[] RoadBandPairs = { 0, 1 };

        private void RouteStripContributions(SplineGeometryCache cache, List<SegmentDomainContributionCache> targets, int count)
        {
            foreach (var strip in cache.roadStripRanges)
            {
                if (!m_ContributionTargets.TryGetValue(strip.localSegmentIndex, out var target)) continue;
                var data = GetRoadDataOrNull(strip.splineIndex);
                bool greenbelt = data != null && data.roadTypeEnum == UnityEditor.Splines.Extension.RoadType.GreenBelt_Define;
                AppendStripRangeAsQuads(greenbelt ? target.greenbeltBundle : target.roadMain,
                    cache.roadPositions, cache.roadNormals, cache.roadTextures, strip.vertexStart, strip.vertexCount,
                    2, greenbelt ? data.greenBeltMaterial : strip.material,
                    greenbelt ? CunningAreaType.Greenbelt : CunningAreaType.RoadSurface,
                    RoadBandPairs, PrimitiveRoadId, strip.segmentId);
            }
            foreach (var strip in cache.sideStripRanges)
            {
                if (!m_ContributionTargets.TryGetValue(strip.localSegmentIndex, out var target)) continue;
                GetSideStripSourceLists(cache, strip.source, out var positions, out var normals, out var textures);
                if (positions == null || positions.Count == 0) continue;
                AppendStripRangeAsQuads(target.sidewalkBundle, positions, normals, textures,
                    strip.vertexStart, strip.vertexCount, strip.ringSize, strip.material, strip.areaType,
                    GetBandPairsForSideStrip(strip), PrimitiveRoadId, strip.segmentId);
            }
            for (int i = 0; i < count; i++)
            {
                var target = targets[i];
                if (cache.roadPositions.Count > 0 && cache.roadStripRanges.Count > 0)
                {
                    FinalizeDomainTopologyFingerprint(target.roadMain);
                    FinalizeDomainTopologyFingerprint(target.greenbeltBundle);
                }
                if (cache.sideStripRanges.Count > 0) FinalizeDomainTopologyFingerprint(target.sidewalkBundle);
            }
        }

        internal void ValidateLinearContributionRouting()
        {
            using var reads = ReadSemanticsForRefresh();
            var expected = new DomainGeometryData();
            for (int splineIndex = 0; splineIndex < m_SplineGeometryCaches.Count; splineIndex++)
            {
                var cache = m_SplineGeometryCaches[splineIndex];
                if (!cache.isBuilt || GetRoadDataOrNull(splineIndex) == null) continue;
                foreach (var target in m_SegmentDomainContributionCaches[splineIndex])
                {
                    BuildRoadDomainContributionForSegment(cache, target.key.localSegmentIndex, false, expected);
                    Compare(target.roadMain);
                    BuildRoadDomainContributionForSegment(cache, target.key.localSegmentIndex, true, expected);
                    Compare(target.greenbeltBundle);
                    BuildSidewalkDomainContributionForSegment(cache, target.key.localSegmentIndex, expected);
                    Compare(target.sidewalkBundle);
                }
            }
            void Compare(DomainGeometryData actual)
            {
                if (!actual.positions.SequenceEqual(expected.positions)
                    || !actual.primitivePointIndices.SequenceEqual(expected.primitivePointIndices)
                    || !actual.vertexNormals.SequenceEqual(expected.vertexNormals)
                    || !actual.vertexUv.SequenceEqual(expected.vertexUv)
                    || !actual.primitiveMaterialIndices.SequenceEqual(expected.primitiveMaterialIndices)
                    || !actual.primitiveAreaIndices.SequenceEqual(expected.primitiveAreaIndices)
                    || !actual.primitiveRoadIds.SequenceEqual(expected.primitiveRoadIds)
                    || !actual.primitiveSegmentIds.SequenceEqual(expected.primitiveSegmentIds)
                    || !actual.primitiveSourceStripIndices.SequenceEqual(expected.primitiveSourceStripIndices)
                    || !actual.primitiveSourceSideKinds.SequenceEqual(expected.primitiveSourceSideKinds)
                    || !actual.primitiveOffsets.SequenceEqual(expected.primitiveOffsets)
                    || actual.topologyFingerprint != expected.topologyFingerprint)
                    throw new InvalidOperationException("Strip routing changed geometry, attributes or topology.");
                if (actual.materialPalette.materials.Count != expected.materialPalette.materials.Count)
                    throw new InvalidOperationException("Strip routing changed material count.");
                for (int i = 0; i < actual.materialPalette.materials.Count; i++)
                    if (!ReferenceEquals(actual.materialPalette.materials[i], expected.materialPalette.materials[i]))
                        throw new InvalidOperationException("Strip routing changed material order.");
            }
        }


        private void BeginAssemblyMaterialRemap(DomainMaterialPalette source)
        {
            int count = source.materials.Count + 1;
            EnsureBufferCapacity(ref m_AssemblyMaterialRemap, count);
            for (int i = 0; i < count; i++) m_AssemblyMaterialRemap[i] = -1;
        }

        private int ResolveAssemblyMaterial(DomainMaterialPalette source, DomainMaterialPalette destination, int sourceSlot)
        {
            int count = source.materials.Count;
            int slot = sourceSlot >= 0 && sourceSlot < count ? sourceSlot : count;
            int mapped = m_AssemblyMaterialRemap[slot];
            if (mapped >= 0) return mapped;
            mapped = destination.GetSlot(slot < count ? source.materials[slot] : null);
            m_AssemblyMaterialRemap[slot] = mapped;
            return mapped;
        }

        private bool ContributionContentMatches(DomainGeometryData assembled, DomainAssemblySlot slot, DomainGeometryData contribution)
        {
            for (int i = 0; i < contribution.positions.Count; i++)
                if (!SameBits(assembled.positions[slot.pointStart + i], contribution.positions[i])) return false;
            for (int i = 0; i < contribution.vertexNormals.Count; i++)
                if (!SameBits(assembled.vertexNormals[slot.vertexStart + i], contribution.vertexNormals[i])) return false;
            for (int i = 0; i < contribution.vertexUv.Count; i++)
            {
                Vector2 a = assembled.vertexUv[slot.vertexStart + i], b = contribution.vertexUv[i];
                if (!SameBits(a.x, b.x) || !SameBits(a.y, b.y)) return false;
            }
            for (int i = 0; i < contribution.PrimitiveCount; i++)
            {
                int target = slot.primitiveStart + i;
                int localMaterial = contribution.primitiveMaterialIndices[i];
                Material material = localMaterial >= 0 && localMaterial < contribution.materialPalette.materials.Count
                    ? contribution.materialPalette.materials[localMaterial] : null;
                int outputMaterial = assembled.primitiveMaterialIndices[target];
                if (outputMaterial < 0 || outputMaterial >= assembled.materialPalette.materials.Count
                    || !EqualityComparer<Material>.Default.Equals(assembled.materialPalette.materials[outputMaterial], material)
                    || assembled.primitiveAreaIndices[target] != contribution.primitiveAreaIndices[i]
                    || assembled.primitiveRoadIds[target] != contribution.primitiveRoadIds[i]
                    || assembled.primitiveSegmentIds[target] != contribution.primitiveSegmentIds[i]) return false;
            }
            return true;
        }

        private static bool SameBits(float a, float b) => BitConverter.SingleToInt32Bits(a) == BitConverter.SingleToInt32Bits(b);
        private static bool SameBits(Vector3 a, Vector3 b) => SameBits(a.x, b.x) && SameBits(a.y, b.y) && SameBits(a.z, b.z);

        internal void ValidateContributionContentMatching()
        {
            var assembled = new DomainGeometryData();
            var contribution = new DomainGeometryData();
            foreach (var data in new[] { assembled, contribution })
            {
                data.positions.Add(Vector3.one);
                data.vertexNormals.Add(Vector3.up);
                data.vertexUv.Add(Vector2.one);
                data.primitivePointIndices.Add(0);
                data.primitiveOffsets.Add(1);
                data.primitiveMaterialIndices.Add(0);
                data.primitiveAreaIndices.Add(2);
                data.primitiveRoadIds.Add(3);
                data.primitiveSegmentIds.Add(4);
                data.materialPalette.GetSlot(null);
            }
            var slot = new DomainAssemblySlot();
            void Check(bool expected)
            {
                if (ContributionContentMatches(assembled, slot, contribution) != expected)
                    throw new InvalidOperationException("Contribution content comparison missed an attribute change.");
            }
            Check(true);
            contribution.positions[0] = Vector3.zero; Check(false); contribution.positions[0] = Vector3.one;
            contribution.vertexNormals[0] = Vector3.forward; Check(false); contribution.vertexNormals[0] = Vector3.up;
            contribution.vertexUv[0] = Vector2.zero; Check(false); contribution.vertexUv[0] = Vector2.one;
            foreach (var values in new[] { contribution.primitiveAreaIndices, contribution.primitiveRoadIds, contribution.primitiveSegmentIds })
            {
                int original = values[0]; values[0]++; Check(false); values[0] = original;
            }
            var material = new Material(Shader.Find("Hidden/InternalErrorShader"));
            try
            {
                contribution.materialPalette.materials[0] = material;
                Check(false);
                if (assembled.materialPalette.materials.Count != 1)
                    throw new InvalidOperationException("Content comparison mutated the output palette.");
                contribution.materialPalette.materials[0] = null;
                Check(true);
                assembled.positions.Insert(0, Vector3.zero);
                assembled.vertexNormals.Insert(0, Vector3.zero);
                assembled.vertexUv.Insert(0, Vector2.zero);
                slot.pointStart = slot.vertexStart = 1;
                Check(true);
            }
            finally { DestroyImmediate(material); }
        }

        internal void ValidateAssemblyMaterialRemap()
        {
            var shader = Shader.Find("Hidden/InternalErrorShader");
            if (shader == null) throw new InvalidOperationException("Material validation shader is missing.");
            var first = new Material(shader);
            var second = new Material(shader);
            try
            {
                var source = new DomainMaterialPalette();
                source.materials.AddRange(new[] { first, null, second, first });
                var actual = new DomainMaterialPalette();
                var expected = new DomainMaterialPalette();
                actual.GetSlot(second);
                expected.GetSlot(second);
                for (int pass = 0; pass < 2; pass++)
                {
                    BeginAssemblyMaterialRemap(source);
                    foreach (int slot in new[] { 2, 2, -1, 99, 3, 0, 1, 2, 3 })
                    {
                        int reference = expected.GetSlot(slot >= 0 && slot < source.materials.Count ? source.materials[slot] : null);
                        if (ResolveAssemblyMaterial(source, actual, slot) != reference)
                            throw new InvalidOperationException("Material remapping changed primitive slots.");
                    }
                    if (actual.materials.Count != expected.materials.Count)
                        throw new InvalidOperationException("Material remapping changed palette size.");
                    for (int i = 0; i < expected.materials.Count; i++)
                        if (!ReferenceEquals(actual.materials[i], expected.materials[i]))
                            throw new InvalidOperationException("Material remapping changed palette order.");
                    source.materials.Reverse();
                }
            }
            finally
            {
                DestroyImmediate(first);
                DestroyImmediate(second);
            }
        }
    }
}
#endif
