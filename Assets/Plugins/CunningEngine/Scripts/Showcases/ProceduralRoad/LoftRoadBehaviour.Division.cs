#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Splines;
using UnityEditor.Splines.Extension;

namespace Unity.Splines.Examples
{
    public partial class LoftRoadBehaviour
    {
        private void DivisionRibbon(Spline spline, LoftRoadExtensionData data, float start, float end,
            Func<float, Vector2> offsets, float height, Material material)
        {
            if (end <= start + .00001f) return;
            int steps = Mathf.Max(2, Mathf.CeilToInt(spline.GetLength() * (end - start) / Mathf.Max(.25f, SegmentUnitLength)));
            int first = m_Positions.Count;
            for (int i = 0; i <= steps; i++)
            {
                float u = Mathf.Lerp(start, end, i / (float)steps);
                SplineUtility.Evaluate(spline, u, out var pos, out var tangent, out var up);
                Vector3 n = ((Vector3)up).normalized;
                Vector3 right = Vector3.Cross(n, ((Vector3)tangent).normalized).normalized;
                Vector2 bounds = offsets(u);
                Vector3 center = (Vector3)pos + Vector3.up * (data.meshOffset + height);
                m_Positions.Add(center + right * bounds.x);
                m_Positions.Add(center + right * bounds.y);
                m_Normals.Add(n); m_Normals.Add(n);
                m_Textures.Add(new Vector2(0, u * spline.GetLength() * .1f));
                m_Textures.Add(new Vector2(1, u * spline.GetLength() * .1f));
            }
            RegisterCunningRoadStrip(first, m_Positions.Count - first, m_CurrentProcessingSplineIndex, material);
        }

        private void BuildDivisionSurface(Spline spline, LoftRoadExtensionData data, LogicalSegmentDef segment)
        {
            var layout = new RoadDivisionLayout(data);
            var settings = data.division;
            float a = segment.startCurveU, b = segment.endCurveU;
            Material paint = settings.markingMaterial != null ? settings.markingMaterial : RoadDivisionMaterials.Paint;
            Material lanePaint = RoadDivisionMaterials.White;
            float span = Mathf.Max(.0001f, settings.sourceEnd - settings.sourceStart);
            if (settings.HasIsland)
            {
                Material curb = settings.curbMaterial != null ? settings.curbMaterial : RoadDivisionMaterials.Curb;
                Material island = settings.islandMaterial != null ? settings.islandMaterial : RoadDivisionMaterials.Island;
                float islandStart = Mathf.Max(a, (settings.islandSetback - settings.sourceStart) / span);
                float islandEnd = Mathf.Min(b, (1 - settings.islandSetback - settings.sourceStart) / span);
                DivisionRibbon(spline, data, islandStart, islandEnd, u => layout.Island(u), .12f, curb);
                DivisionRibbon(spline, data, islandStart, islandEnd, u => { var v = layout.Island(u); float inset = Mathf.Min(.18f, (v.y - v.x) * .45f); return new Vector2(v.x + inset, v.y - inset); }, .125f, island);
            }
            else
                DivisionRibbon(spline, data, a, b, u => {float x = layout.GuideBounds(u).x; return new Vector2(x - .075f, x + .075f);}, .015f, paint);
            for (int side = 0; side < 2; side++)
            {
                bool right = side == 1;
                if (settings.HasIsland) DivisionRibbon(spline, data, a, b, u => {var v = layout.GuideBounds(u); float x = right ? v.y : v.x; return new Vector2(x - .075f, x + .075f);}, .015f, paint);
                int count = right ? data.rightLaneCount : data.leftLaneCount;
                for (int lane = 1; lane < count; lane++)
                {
                    int laneBoundary = lane;
                    float dash = 3f / Mathf.Max(1, spline.GetLength());
                    for (float t = 0; t < 1; t += dash * 2)
                        DivisionRibbon(spline, data, Mathf.Max(a, t), Mathf.Min(b, t + dash), u => { var bounds = layout.ThroughBounds(right, laneBoundary - 1, u); float x = right ? bounds.x : bounds.y; return new Vector2(x - .075f, x + .075f); }, .025f, lanePaint);
                }
                float birth = (layout.Birth(right) - settings.sourceStart) / span;
                DivisionRibbon(spline, data, right ? Mathf.Max(a, birth) : a, right ? b : Mathf.Min(b, birth),
                    u => {float boundary = layout.ThroughInner(right, u); return new Vector2(boundary - .075f, boundary + .075f);}, .025f, lanePaint);
            }
            float arrowLength = 4f / Mathf.Max(1, spline.GetLength());
            for (int side = 0; side < 2; side++)
            {
                bool right = side == 1;
                int count = right ? data.rightLaneCount : data.leftLaneCount;
                for (int end = 0; end < 2; end++)
                {
                    bool outgoing = right ? end == 1 : end == 0;
                    float sourceArrow = end == 0 ? .035f : .965f;
                    float u = (sourceArrow - settings.sourceStart) / span;
                    float sign = right ? 1 : -1;
                    for (int lane = 0; lane < count + (outgoing ? 1 : 0); lane++)
                    {
                        float x = lane == count ? layout.ExtraCenter(right, u) : layout.ThroughCenter(right, lane, u);
                        float tail = u - sign * arrowLength * .5f, tip = u + sign * arrowLength * .5f;
                        float neck = u + sign * arrowLength * .15f;
                        DivisionRibbon(spline, data, Mathf.Max(a, Mathf.Min(tail, neck)), Mathf.Min(b, Mathf.Max(tail, neck)),
                            t => new Vector2(x - .12f, x + .12f), .025f, lanePaint);
                        DivisionRibbon(spline, data, Mathf.Max(a, Mathf.Min(neck, tip)), Mathf.Min(b, Mathf.Max(neck, tip)),
                            t => { float w = .65f * (1 - Mathf.InverseLerp(neck, tip, t)); return new Vector2(x - w, x + w); }, .025f, lanePaint);
                    }
                }
            }
            if (!settings.HasIsland) return;
            float step = 2f / Mathf.Max(1, spline.GetLength());
            for (float u = a; u < b; u += step)
            {
                float sourceU = settings.SourceU(u);
                if (sourceU >= settings.islandSetback && sourceU <= 1 - settings.islandSetback) continue;
                float start = u, end = Mathf.Min(b, u + step * .65f);
                DivisionRibbon(spline, data, start, end, t => {
                    var bounds = layout.GuideBounds(t);
                    float width = Mathf.Max(0, bounds.y - bounds.x);
                    float inset = Mathf.Min(.12f, width * .25f);
                    float x = Mathf.Lerp(bounds.x + inset, bounds.y - inset, Mathf.InverseLerp(start, end, t));
                    float half = Mathf.Min(.06f, width * .25f);
                    return new Vector2(Mathf.Max(bounds.x, x - half), Mathf.Min(bounds.y, x + half));
                }, .017f, paint);
            }
        }

        private void BuildDivisionLaneData(int splineIndex, LoftRoadExtensionData data, Spline spline, LogicalSegmentDef segment)
        {
            var layout = new RoadDivisionLayout(data);
            ResolveSegmentBoundaryJunctions(segment, out var startJunction, out var endJunction);
            ResolveSegmentBoundaryKnotIndices(splineIndex, segment, out int startKnot, out int endKnot);
            int laneId = 0;
            for (int side = 0; side < 2; side++)
            {
                bool right = side == 1;
                int count = right ? data.rightLaneCount : data.leftLaneCount;
                for (int lane = 0; lane <= count; lane++, laneId++)
                {
                    bool extra = lane == count;
                    float a = segment.startCurveU, b = segment.endCurveU;
                    if (extra)
                    {
                        float birth = (layout.Birth(right) - data.division.sourceStart) / Mathf.Max(.0001f, data.division.sourceEnd - data.division.sourceStart);
                        if (right) a = Mathf.Max(a, birth); else b = Mathf.Min(b, birth);
                    }
                    if (b <= a + .00001f) continue;
                    int steps = Mathf.Max(2, Mathf.CeilToInt(spline.GetLength() * (b - a) / Mathf.Max(.25f, SegmentUnitLength)));
                    var points = new List<Vector3>(steps + 1);
                    var left = new List<Vector3>(steps + 1);
                    var rightEdge = new List<Vector3>(steps + 1);
                    for (int i = 0; i <= steps; i++)
                    {
                        float u = Mathf.Lerp(a, b, i / (float)steps);
                        SplineUtility.Evaluate(spline, u, out var pos, out var tangent, out var up);
                        Vector3 lateral = Vector3.Cross((Vector3)up, ((Vector3)tangent).normalized).normalized;
                        float x = extra ? layout.ExtraCenter(right, u) : layout.ThroughCenter(right, lane, u);
                        Vector2 bounds = extra ? layout.PocketBounds(right, u) : layout.ThroughBounds(right, lane, u);
                        Vector3 origin = (Vector3)pos + Vector3.up * data.meshOffset;
                        points.Add(origin + lateral * x);
                        left.Add(origin + lateral * bounds.x); rightEdge.Add(origin + lateral * bounds.y);
                    }
                    CollectLaneMeshData(splineIndex, segment.localSegmentIndex, segment.segmentId, laneId, right,
                        points, left, rightEdge, startKnot, endKnot, segment.startMarkerId, segment.endMarkerId,
                        a <= segment.startCurveU + .00001f ? startJunction : null,
                        b >= segment.endCurveU - .00001f ? endJunction : null);
                }
            }
        }
    }

    [UnityEditor.InitializeOnLoad]
    internal static class RoadDivisionMaterials
    {
        static Material paint, curb, island, white;
        static RoadDivisionMaterials() { UnityEditor.AssemblyReloadEvents.beforeAssemblyReload += Clear; }
        internal static Material White => Get(ref white, new Color(.87f, .88f, .84f), "Division lane marking");
        internal static Material Paint => Get(ref paint, new Color(.95f, .75f, .18f), "Division marking");
        internal static Material Curb => Get(ref curb, new Color(.66f, .65f, .59f), "Division curb");
        internal static Material Island => Get(ref island, new Color(.19f, .31f, .12f), "Division island");
        static Material Get(ref Material material, Color color, string name)
        {
            if (material == null) { material = new Material(Shader.Find("Universal Render Pipeline/Unlit")) {name = name, hideFlags = HideFlags.HideAndDontSave}; material.SetColor("_BaseColor", color); }
            return material;
        }
        static void Clear() { if (white) UnityEngine.Object.DestroyImmediate(white); if (paint) UnityEngine.Object.DestroyImmediate(paint); if (curb) UnityEngine.Object.DestroyImmediate(curb); if (island) UnityEngine.Object.DestroyImmediate(island); }
    }
}
#endif
