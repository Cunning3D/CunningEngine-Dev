#if UNITY_EDITOR
using System;
using UnityEngine;
using UnityEditor.Splines.Extension;

namespace Unity.Splines.Examples
{
    public enum RoadDividerKind { [InspectorName("绿化带")] Greenbelt, [InspectorName("分割线")] Line }

    [Serializable]
    public sealed class RoadDivisionSettings
    {
        public bool enabled;
        [Sirenix.OdinInspector.LabelText("分隔形式")] public RoadDividerKind divider = RoadDividerKind.Greenbelt;
        [Sirenix.OdinInspector.ShowIf("HasIsland")]
        [Sirenix.OdinInspector.LabelText("绿化带宽度 / 车道宽")]
        [Min(.1f)] public float islandWidthRatio = 1f;
        [Sirenix.OdinInspector.ShowIf("HasIsland")]
        [Sirenix.OdinInspector.LabelText("单侧留空 / 车道宽")]
        [Min(0)] public float sideClearanceRatio = .05f;
        [Sirenix.OdinInspector.ShowIf("HasIsland")]
        [Range(0.01f, 0.2f)] public float islandSetback = 0.07f;
        [HideInInspector] public float sourceStart = 0f, sourceEnd = 1f;
        [Sirenix.OdinInspector.ShowIf("HasIsland")] public Material islandMaterial, curbMaterial;
        public Material markingMaterial;
        public bool HasIsland => divider == RoadDividerKind.Greenbelt;
        public float SourceU(float u) => Mathf.Lerp(sourceStart, sourceEnd, u);
    }

    internal static class RoadIslandProfile
    {
        internal static Vector2 Evaluate(float u, float width, float entryWidth, float exitWidth,
            float entryLength, float exitLength, AnimationCurve entry, AnimationCurve exit)
        {
            float left = width * .5f, right = left, leftOffset = 0, rightOffset = 0;
            if (u < entryLength && entryLength > .0001f)
            {
                left = Mathf.Lerp(entryWidth * .5f, width * .5f, entry.Evaluate(Mathf.Clamp01(u / entryLength)));
                leftOffset = width * .5f - left;
            }
            else if (u > 1 - exitLength && exitLength > .0001f)
            {
                right = Mathf.Lerp(exitWidth * .5f, width * .5f, 1 - exit.Evaluate(Mathf.Clamp01((u - 1 + exitLength) / exitLength)));
                rightOffset = width * .5f - right;
            }
            return new Vector2(-Mathf.Max(left, .01f) + leftOffset, Mathf.Max(right, .01f) - rightOffset);
        }
    }

    internal readonly struct RoadDivisionLayout
    {
        readonly LoftRoadExtensionData data;
        internal RoadDivisionLayout(LoftRoadExtensionData data) { this.data = data; }
        internal float LaneWidth => Mathf.Max(.1f, data.laneWidth.DefaultValue);
        internal float IslandBodyWidth => LaneWidth * Mathf.Max(.1f, data.division.islandWidthRatio);
        internal float SideClearance => LaneWidth * Mathf.Max(0, data.division.sideClearanceRatio);
        internal float CentralWidth => data.division.HasIsland ? Mathf.Max(LaneWidth, IslandBodyWidth + 2 * SideClearance) : LaneWidth;
        internal float Width => (data.leftLaneCount + data.rightLaneCount) * LaneWidth + CentralWidth;
        internal float Center => (data.leftLaneCount - data.rightLaneCount) * LaneWidth * .5f;
        internal float EntryLength => Mathf.Clamp(data.inOffset > 0 ? data.inOffset : .3f, .02f, .49f);
        internal float ExitLength => Mathf.Clamp(data.outOffset > 0 ? data.outOffset : .3f, .02f, .49f);
        internal float Expansion(bool right, float u)
        {
            float source = data.division.SourceU(u);
            if (!data.division.HasIsland)
            {
                float t = Mathf.InverseLerp(EntryLength, 1 - ExitLength, source);
                float amount = Mathf.Clamp01(data.inCurve.Evaluate(t));
                return right ? amount : 1 - amount;
            }
            return right
                ? Mathf.Clamp01(data.outCurve.Evaluate(Mathf.Clamp01((source - 1 + ExitLength) / ExitLength)))
                : 1 - Mathf.Clamp01(data.inCurve.Evaluate(Mathf.Clamp01(source / EntryLength)));
        }
        internal float ThroughInner(bool right, float u)
        {
            var guide = GuideBounds(u);
            return right ? guide.y + Expansion(true, u) * LaneWidth : guide.x - Expansion(false, u) * LaneWidth;
        }
        internal Vector2 GuideBounds(float u)
        {
            float source = data.division.SourceU(u);
            if (!data.division.HasIsland)
            {
                float t = Mathf.InverseLerp(EntryLength, 1 - ExitLength, source);
                float x = Center + LaneWidth * (.5f - Mathf.Clamp01(data.inCurve.Evaluate(t)));
                return new Vector2(x, x);
            }
            float left = Expansion(false, u), right = Expansion(true, u);
            float fixedLeft = Center - CentralWidth * .5f;
            float fixedRight = Center + CentralWidth * .5f;
            return new Vector2(fixedLeft + CentralWidth * left, fixedRight - CentralWidth * right);
        }
        internal Vector2 Island(float u)
        {
            var bounds = GuideBounds(u);
            if (!data.division.HasIsland) return bounds;
            float center = (bounds.x + bounds.y) * .5f;
            float half = Mathf.Max(0, (bounds.y - bounds.x) * .5f - SideClearance);
            float source = data.division.SourceU(u), setback = data.division.islandSetback;
            float nose = Mathf.Min(.04f, Mathf.Min(EntryLength, ExitLength) * .25f);
            float cap = Mathf.Min(Mathf.SmoothStep(0, 1, Mathf.InverseLerp(setback, setback + nose, source)),
                Mathf.SmoothStep(0, 1, Mathf.InverseLerp(1 - setback, 1 - setback - nose, source)));
            return new Vector2(center - half * cap, center + half * cap);
        }
        internal float Birth(bool right) => data.division.HasIsland
            ? (right ? 1 - ExitLength : EntryLength) : (right ? EntryLength : 1 - ExitLength);
        internal Vector2 PocketBounds(bool right, float u)
        {
            var guide = GuideBounds(u);
            return right ? new Vector2(guide.y, ThroughInner(true, u)) : new Vector2(ThroughInner(false, u), guide.x);
        }
        internal float ExtraCenter(bool right, float u)
        {
            var bounds = PocketBounds(right, u);
            return (bounds.x + bounds.y) * .5f;
        }
        internal Vector2 ThroughBounds(bool right, int outsideIndex, float u)
        {
            int count = Mathf.Max(1, right ? data.rightLaneCount : data.leftLaneCount);
            float outer = (right ? 1 : -1) * Width * .5f;
            float inner = ThroughInner(right, u);
            float first = Mathf.Lerp(outer, inner, outsideIndex / (float)count);
            float second = Mathf.Lerp(outer, inner, (outsideIndex + 1f) / count);
            return new Vector2(Mathf.Min(first, second), Mathf.Max(first, second));
        }
        internal float ThroughCenter(bool right, int outsideIndex, float u)
        {
            var bounds = ThroughBounds(right, outsideIndex, u);
            return (bounds.x + bounds.y) * .5f;
        }
        internal bool ExtraExists(bool right, float u) => right ? data.division.SourceU(u) >= Birth(true) : data.division.SourceU(u) <= Birth(false);
    }
}
#endif
