#if UNITY_EDITOR
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace Unity.Splines.Examples
{
    public partial class LoftRoadBehaviour
    {
        private sealed class RoadLabel
        {
            internal Vector3 position;
            internal Camera camera;
            internal string text;
            internal readonly GUIContent content = new GUIContent();
            internal Vector2 size;
            internal int revision = -1;
        }

        private static class RoadLabelFonts
        {
            internal static int revision;
            static RoadLabelFonts() { Font.textureRebuilt += OnTextureRebuilt; }
            private static void OnTextureRebuilt(Font font) { unchecked { revision++; } }
        }

        private readonly List<RoadLabel> m_RoadLabels = new List<RoadLabel>();
        private int m_RoadLabelCount, m_RoadLabelRevision;
        private GUIStyle m_RoadLabelStyle;
        private GUISkin m_RoadLabelSkin;
        private Font m_RoadLabelFont;
        private float m_RoadLabelPixelScale;
        private int m_RoadLabelFontRevision = -1;

        private void DrawLabel(Vector3 position, string text, Camera camera)
        {
            if (m_RoadLabelCount == m_RoadLabels.Count) m_RoadLabels.Add(new RoadLabel());
            var label = m_RoadLabels[m_RoadLabelCount++];
            label.position = position;
            label.camera = camera;
            label.text = text;
        }

        private void DrawQueuedRoadLabels()
        {
            if (m_RoadLabels.Count > m_RoadLabelCount)
                m_RoadLabels.RemoveRange(m_RoadLabelCount, m_RoadLabels.Count - m_RoadLabelCount);
            if (m_RoadLabelCount == 0) return;
            Handles.BeginGUI();
            try
            {
                var skin = GUI.skin;
                var font = skin != null ? skin.font : null;
                float pixelScale = EditorGUIUtility.pixelsPerPoint;
                int fontRevision = RoadLabelFonts.revision;
                if (m_RoadLabelStyle == null || m_RoadLabelSkin != skin || m_RoadLabelFont != font
                    || m_RoadLabelPixelScale != pixelScale || m_RoadLabelFontRevision != fontRevision)
                {
                    if (m_RoadLabelStyle == null)
                    {
                        m_RoadLabelStyle = new GUIStyle { alignment = TextAnchor.MiddleCenter, fontSize = 12, fontStyle = FontStyle.Bold };
                        m_RoadLabelStyle.normal.textColor = Color.white;
                    }
                    m_RoadLabelSkin = skin;
                    m_RoadLabelFont = font;
                    m_RoadLabelPixelScale = pixelScale;
                    m_RoadLabelFontRevision = fontRevision;
                    unchecked { m_RoadLabelRevision++; }
                }
                for (int i = 0; i < m_RoadLabelCount; i++)
                {
                    var label = m_RoadLabels[i];
                    if (label.camera == null) continue;
                    Vector3 screenPos = label.camera.WorldToScreenPoint(label.position);
                    if (screenPos.z < 0 || screenPos.x < 0 || screenPos.x > Screen.width
                        || screenPos.y < 0 || screenPos.y > Screen.height) continue;
                    if (label.content.text != label.text || label.revision != m_RoadLabelRevision)
                    {
                        label.content.text = label.text;
                        label.size = m_RoadLabelStyle.CalcSize(label.content);
                        label.revision = m_RoadLabelRevision;
                    }
                    Vector2 size = label.size;
                    var rect = new Rect(screenPos.x - size.x / 2, Screen.height - screenPos.y - size.y / 2, size.x + 4, size.y + 2);
                    EditorGUI.DrawRect(rect, new Color(0, 0, 0, 0.7f));
                    GUI.Label(rect, label.content, m_RoadLabelStyle);
                }
            }
            finally { Handles.EndGUI(); }
        }
    }
}
#endif
