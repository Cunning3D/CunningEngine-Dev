#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using UnityEditor.Splines.Extension;
using UnityEngine;

namespace Unity.Splines.Examples
{
    public partial class LoftRoadBehaviour
    {
        internal bool TryGetCookedRoadData(int splineIndex, out LoftRoadExtensionData data)
        {
            data = null;
            if (m_RoadDatas == null || splineIndex < 0 || splineIndex >= m_RoadDatas.Count) return false;
            data = m_RoadDatas[splineIndex];
            if (data == null) return false;
            data.Cook();
            return true;
        }

        internal void ValidateCookedRoadDataAccess()
        {
            var original = m_RoadDatas;
            var custom = ScriptableObject.CreateInstance<RoadInfo>();
            try
            {
                custom.leftLaneCount = 3;
                custom.rightLaneCount = 2;
                custom.curbWidth = 0.73f;
                custom.roadEdgeHeight = 0.27f;
                foreach (bool useCustom in new[] { false, true })
                {
                    var data = new LoftRoadExtensionData { customRoadInfo = useCustom ? custom : null };
                    var untouched = new LoftRoadExtensionData { curbWidth = 123f };
                    var expected = JsonUtility.FromJson<LoftRoadExtensionData>(JsonUtility.ToJson(data));
                    expected.Cook();
                    m_RoadDatas = new List<LoftRoadExtensionData> { untouched, null, data };
                    if (!TryGetCookedRoadData(2, out var result) || !ReferenceEquals(result, data)
                        || JsonUtility.ToJson(result) != JsonUtility.ToJson(expected) || untouched.curbWidth != 123f)
                        throw new InvalidOperationException("Selected road configuration differs from Cook or changed another profile.");
                    if (TryGetCookedRoadData(-1, out _) || TryGetCookedRoadData(1, out _) || TryGetCookedRoadData(3, out _))
                        throw new InvalidOperationException("Invalid road configuration index was accepted.");
                }
            }
            finally { m_RoadDatas = original; DestroyImmediate(custom); }
        }
    }
}
#endif
