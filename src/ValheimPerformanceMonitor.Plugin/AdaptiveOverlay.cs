using UnityEngine;
using TMPro;

namespace ValheimPerformanceMonitor
{
    internal sealed class AdaptiveOverlay
    {
        private readonly GUIContent content = new GUIContent();
        private GUIStyle style;
        private GUIStyle lineStyle;
        private GUIContent[] lines;
        private Rect[] lineBounds;
        private bool dirty = true;
        private int screenWidth, screenHeight;
        private Rect panel;
        private InventoryGui fontOwner;
        private float textHeight;

        public void SetText(string text)
        {
            // Same text: keep the measured layout (only a new number re-measures).
            if (text == content.text) return;
            content.text = text;
            dirty = true;
        }

        // Never called during capture. Cache measurements across IMGUI events.
        public void Draw(Color border)
        {
            if (style == null)
            {
                style = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.UpperLeft, wordWrap = true, fontSize = 14, richText = false, clipping = TextClipping.Overflow };
                style.padding = new RectOffset(10, 10, 8, 8);
                if (!style.font) style.font = GUI.skin.font;
                lineStyle = new GUIStyle(style) { padding = new RectOffset(0, 0, 0, 0) };
            }
            if (dirty || screenWidth != Screen.width || screenHeight != Screen.height)
            {
                screenWidth = Screen.width;
                screenHeight = Screen.height;
                // Resolve the actual Craft font once per inventory UI, outside capture.
                InventoryGui inventory = InventoryGui.instance;
                if (inventory && inventory != fontOwner)
                {
                    fontOwner = inventory;
                    TMP_Text craft = inventory.m_craftButton ? inventory.m_craftButton.GetComponentInChildren<TMP_Text>(true) : null;
                    if (craft && craft.font && craft.font.sourceFontFile) style.font = craft.font.sourceFontFile;
                    // Some shipped TMP assets omit the original Unity Font. Keep the
                    // existing font in that case instead of inventing a substitute.
                }
                lineStyle.font = style.font;
                string[] rows = content.text.Split('\n');
                lines = new GUIContent[rows.Length];
                lineBounds = new Rect[rows.Length];
                float naturalWidth = 0;
                for (int i = 0; i < rows.Length; i++)
                {
                    lines[i] = new GUIContent(rows[i]);
                    naturalWidth = Mathf.Max(naturalWidth, lineStyle.CalcSize(lines[i]).x);
                }
                // Long result lines wrap instead of stretching the panel across the game.
                float maxWidth = Mathf.Min(Mathf.Max(520, screenWidth * 0.42f), Mathf.Max(100, screenWidth - 24));
                float width = Mathf.Min(Mathf.Max(240, Mathf.Ceil(naturalWidth) + style.padding.horizontal + 4), maxWidth);
                float wrapWidth = width - 4 - style.padding.horizontal;
                float y = style.padding.top;
                for (int i = 0; i < lines.Length; i++)
                {
                    // Measure and draw each row with the exact same style and width.
                    // Wrapped rows contribute their full height; blank rows retain one line.
                    float height = Mathf.Ceil(Mathf.Max(lineStyle.lineHeight, lineStyle.CalcHeight(lines[i], wrapWidth)));
                    lineBounds[i] = new Rect(14 + style.padding.left, 14 + y, wrapWidth, height);
                    y += height;
                }
                textHeight = y + style.padding.bottom;
                panel = new Rect(12, 12, width, textHeight + 4);
                dirty = false;
            }
            // Exactly two pixels total: bright outer gold, darker inner gold, black fill.
            GUI.DrawTexture(panel, Texture2D.whiteTexture, ScaleMode.StretchToFill, true, 0,
                new Color(0, 0, 0, 0.65f), 0, 8);
            GUI.DrawTexture(panel, Texture2D.whiteTexture, ScaleMode.StretchToFill, true, 0,
                new Color(240f / 255f, 160f / 255f, 0, 1), 1, 8);
            Rect highlight = new Rect(panel.x + 1, panel.y + 1, panel.width - 2, panel.height - 2);
            GUI.DrawTexture(highlight, Texture2D.whiteTexture, ScaleMode.StretchToFill, true, 0,
                new Color(169f / 255f, 104f / 255f, 0, 1), 1, 7);
            for (int i = 0; i < lines.Length; i++) GUI.Label(lineBounds[i], lines[i], lineStyle);
        }
    }
}
