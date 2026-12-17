// Host-only lifecycle doubles, not a Unity rendering/performance simulation.
using System;
using System.Collections.Generic;
namespace UnityEngine
{
    public class Object
    {
        internal bool destroyed;
        public static implicit operator bool(Object value) { return value != null && !value.destroyed; }
        public static void Destroy(Object value) { if (value != null) value.destroyed = true; }
    }
    public struct Vector2
    {
        public float x, y;
        public Vector2(float x, float y) { this.x = x; this.y = y; }
        public static Vector2 zero { get { return new Vector2(); } }
        public static Vector2 one { get { return new Vector2(1, 1); } }
    }
    public struct Color { public float a; }
    public struct Vector3
    {
        public float x, y, z;
        public Vector3(float x, float y, float z) { this.x = x; this.y = y; this.z = z; }
    }
    public struct Rect
    {
        public float xMin, yMin, width, height;
        public Rect(float x, float y, float width, float height) { xMin=x; yMin=y; this.width=width; this.height=height; }
        public float xMax { get { return xMin + width; } }
        public float yMax { get { return yMin + height; } }
    }
    public static class Mathf
    {
        public static float Min(float a, float b) { return Math.Min(a,b); }
        public static float Max(float a, float b) { return Math.Max(a,b); }
    }
    public class Transform : Object { public void SetParent(Transform parent, bool keep) {} }
    public class RectTransform : Transform
    {
        public Vector2 anchorMin, anchorMax, offsetMin, offsetMax, pivot, sizeDelta, anchoredPosition;
        public Rect rect = new Rect(-960,-540,1920,1080);
        public Vector3 InverseTransformPoint(Vector3 point) { return point; }
        public void GetWorldCorners(Vector3[] corners) { corners[0] = new Vector3(rect.xMin, rect.yMin, 0); }
    }
    public class Canvas : Object { public Transform transform = new RectTransform(); }
    public class GameObject : Object
    {
        public static int Created;
        public static GameObject LastRoot;
        public bool activeSelf = true;
        public Transform transform = new RectTransform();
        private readonly Dictionary<Type, object> components = new Dictionary<Type, object>();
        public GameObject(string name, params Type[] types)
        {
            Created++;
            if (name == "VPM Benchmark Status") LastRoot = this;
            foreach (Type type in types) components[type] = Activator.CreateInstance(type);
        }
        public void SetActive(bool active) { activeSelf = active; }
        public T GetComponent<T>() { return (T)components[typeof(T)]; }
        public T AddComponent<T>() where T : new() { T c = new T(); components[typeof(T)] = c; return c; }
    }
}
namespace TMPro
{
    public enum TextAlignmentOptions { Center, TopLeft }
    public enum TextWrappingModes { NoWrap }
    public enum TextOverflowModes { Ellipsis, Truncate }
    public class TMP_Text : UnityEngine.Object
    {
        public UnityEngine.Object font = new UnityEngine.Object();
        public UnityEngine.Object fontSharedMaterial = new UnityEngine.Object();
        public UnityEngine.Canvas canvas = new UnityEngine.Canvas();
        public UnityEngine.RectTransform rectTransform = new UnityEngine.RectTransform { rect = new UnityEngine.Rect(-900,470,600,30) };
        public UnityEngine.Color color;
        public float fontSize = 24, characterSpacing;
        public int fontStyle;
    }
    public class TextMeshProUGUI : TMP_Text
    {
        public static int Writes;
        public static TextMeshProUGUI Last;
        public TextMeshProUGUI() { Last = this; }
        public TextAlignmentOptions alignment;
        public TextWrappingModes textWrappingMode;
        public TextOverflowModes overflowMode;
        public bool enableAutoSizing, vertexBufferAutoSizeReduction, richText, raycastTarget;
        private string value;
        public string text { get { return value; } set { this.value = value; Writes++; } }
        public void ForceMeshUpdate() {}
    }
}
public class MessageHud : UnityEngine.Object
{
    public static MessageHud instance;
    public TMPro.TMP_Text m_messageCenterText = new TMPro.TMP_Text();
    public TMPro.TMP_Text m_messageText = new TMPro.TMP_Text();
}
