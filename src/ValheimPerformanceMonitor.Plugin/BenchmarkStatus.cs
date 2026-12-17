using TMPro;
using UnityEngine;

namespace ValheimPerformanceMonitor
{
    // Owns one isolated canvas and label; never sends messages to MessageHud.
    internal sealed class BenchmarkStatus
    {
        private GameObject root;
        private TextMeshProUGUI label;
        private MessageHud owner;
        private StatusTextSchedule schedule;
        private bool enabled, recording, prewarmed;
        private double hideAt, nextIdleCheck;

        public void Prepare(bool show, string scenario, double seconds)
        {
            Hide();
            enabled = show;
            prewarmed = false;
            schedule = show ? new StatusTextSchedule(scenario, seconds) : null;
            if (show) TryPrepareUI();
            else DisposeUI();
        }

        // Only called before collection (Prepare/warmup), never from TickRecording.
        public void TryPrepareUI()
        {
            if (!enabled) return;
            MessageHud hud = MessageHud.instance;
            if (label && owner && owner == hud) { if (!prewarmed) Prewarm(); return; }
            DisposeUI();
            if (!hud || !hud.m_messageText || !hud.m_messageText.canvas) return;
            TMP_Text source = hud.m_messageText;
            if (!source.font) return;
            owner = hud;
            root = new GameObject("VPM Benchmark Status", typeof(RectTransform), typeof(Canvas));
            root.SetActive(false);
            root.transform.SetParent(source.canvas.transform, false);
            RectTransform panel = (RectTransform)root.transform;
            panel.anchorMin = Vector2.zero;
            panel.anchorMax = Vector2.one;
            panel.offsetMin = panel.offsetMax = Vector2.zero;
            // Nested canvas isolates text rebuilds. No raycaster, animator, or fade component.
            // Add TMP under the inactive root so its Awake waits until the font
            // is assigned; otherwise TMP looks up its LiberationSans default.
            GameObject textObject = new GameObject("Status", typeof(RectTransform));
            textObject.transform.SetParent(root.transform, false);
            label = textObject.AddComponent<TextMeshProUGUI>();
            label.font = source.font;
            label.fontSharedMaterial = source.fontSharedMaterial;
            Color color = source.color;
            color.a = 1f;
            label.color = color;
            label.fontSize = source.fontSize;
            label.fontStyle = source.fontStyle;
            label.characterSpacing = source.characterSpacing;
            label.alignment = TextAlignmentOptions.TopLeft;
            label.enableAutoSizing = false;
            label.textWrappingMode = TextWrappingModes.NoWrap;
            label.vertexBufferAutoSizeReduction = false;
            label.overflowMode = TextOverflowModes.Truncate;
            label.richText = false;
            label.raycastTarget = false;
            Prewarm();
        }

        private void Prewarm()
        {
            // Position below the native upper-left text's full bounds, in our canvas space.
            // Runs only during preparation, including reused-label/new-resolution preparation.
            TMP_Text source = owner.m_messageText;
            var corners = new Vector3[4];
            source.rectTransform.GetWorldCorners(corners);
            RectTransform panel = (RectTransform)root.transform;
            Vector3 bottomLeft = panel.InverseTransformPoint(corners[0]);
            RectTransform rect = label.rectTransform;
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0, 1);
            rect.anchoredPosition = new Vector2(bottomLeft.x - panel.rect.xMin, bottomLeft.y - panel.rect.yMax - 8);
            float available = Mathf.Max(100, panel.rect.xMax - bottomLeft.x - 16);
            rect.sizeDelta = new Vector2(Mathf.Min(available, Mathf.Max(360, source.rectTransform.rect.width)), label.fontSize * 2);
            label.text = schedule.PrewarmText + " 0123456789 Benchmark Complete Benchmark Stopped";
            // Populate the TMP mesh before recording; it remains hidden during warmup.
            root.SetActive(true);
            label.ForceMeshUpdate();
            root.SetActive(false);
            prewarmed = true;
        }

        public bool Begin()
        {
            recording = enabled && label && owner && owner == MessageHud.instance;
            hideAt = 0;
            if (recording) TickRecording(0);
            return recording;
        }

        public bool TickRecording(double elapsed)
        {
            if (!recording) return false;
            string text;
            if (!schedule.TryGetText(elapsed, out text)) return true;
            // Unity lifetime checks happen only on a changed displayed second.
            if (!label || !owner || owner != MessageHud.instance) { DisposeUI(); return false; }
            label.text = text;
            if (!root.activeSelf) root.SetActive(true);
            return true;
        }

        public void Complete(bool timed, double now)
        {
            recording = false;
            if (!enabled || !label || !owner || owner != MessageHud.instance) { DisposeUI(); return; }
            label.text = timed ? "Benchmark Complete" : "Benchmark Stopped";
            root.SetActive(true);
            hideAt = now + 3;
        }

        public void TickIdle(double now)
        {
            if (hideAt != 0 && now >= hideAt) Hide();
            if (now < nextIdleCheck) return;
            nextIdleCheck = now + 1;
            if (root && (!owner || owner != MessageHud.instance)) DisposeUI();
        }

        public void Hide()
        {
            recording = false;
            hideAt = 0;
            if (root) root.SetActive(false);
        }

        public void DisposeUI()
        {
            Hide();
            if (root) Object.Destroy(root);
            root = null;
            label = null;
            owner = null;
            prewarmed = false;
        }
    }
}
