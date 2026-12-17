using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace ValheimPerformanceMonitor.Core
{
    public sealed class CrawlRoot
    {
        public string Name;
        public int Owner;
        public long Bytes, Objects;
        internal object Value;
    }

    // Estimates managed memory each owner (a mod) keeps alive. Roots are crawled in the order added and an
    // object counts once, for the first root that reaches it. Objects of a type another owner defines go to
    // that owner instead (they are crawled under its roots, or at the end as "held by other mods"). typeOwner
    // returns an owner index, Neutral (crawl and charge the current owner) or Stop (game and engine types:
    // not counted, not entered). Sizes assume a 64-bit Mono layout and are estimates.
    public sealed class MemoryCrawl
    {
        public const int Neutral = -1, Stop = -2;
        private const int Header = 16;

        private sealed class Layout
        {
            public long Size;          // instance size for classes, value size for structs
            public FieldInfo[] Fields; // fields that can hold references (reference fields and structs containing them)
            public bool Opaque;        // counted, never entered
        }

        private sealed class RefEq : IEqualityComparer<object>
        {
            public new bool Equals(object a, object b) { return ReferenceEquals(a, b); }
            public int GetHashCode(object o) { return RuntimeHelpers.GetHashCode(o); }
        }

        private readonly Func<Type, int> typeOwner;
        private readonly Dictionary<Type, Layout> layouts = new Dictionary<Type, Layout>();
        private readonly Dictionary<Type, int> owners = new Dictionary<Type, int>();
        private readonly HashSet<object> seen = new HashSet<object>(new RefEq());
        private readonly List<CrawlRoot> roots = new List<CrawlRoot>();
        private readonly List<KeyValuePair<int, object>> deferred = new List<KeyValuePair<int, object>>();
        private readonly Stack<object> stack = new Stack<object>();
        private readonly long maxObjects;
        private CrawlRoot current;
        private volatile bool cancel;

        public readonly long[] OwnerBytes, OwnerObjects;
        public IList<CrawlRoot> Roots { get { return roots; } }
        public long Visited { get { return seen.Count; } }
        public bool StoppedEarly { get; private set; }
        public int Errors { get; private set; }

        public MemoryCrawl(int ownerCount, Func<Type, int> typeOwner, long maxObjects)
        {
            this.typeOwner = typeOwner;
            this.maxObjects = maxObjects;
            OwnerBytes = new long[ownerCount];
            OwnerObjects = new long[ownerCount];
        }

        public void AddRoot(int owner, string name, object value)
        {
            if (value != null) roots.Add(new CrawlRoot { Owner = owner, Name = name, Value = value });
        }

        public void Cancel() { cancel = true; }

        // An instance that is itself a root (a mod component) is entered even when its type is a Stop type.
        public void Run()
        {
            int count = roots.Count;
            for (int i = 0; i < count && !StoppedEarly; i++)
            {
                current = roots[i];
                Crawl(current.Value, true);
                current.Value = null;
            }
            var held = new Dictionary<int, CrawlRoot>();
            for (int i = 0; i < deferred.Count && !StoppedEarly; i++)
            {
                KeyValuePair<int, object> item = deferred[i];
                if (seen.Contains(item.Value)) continue;
                if (!held.TryGetValue(item.Key, out current))
                {
                    current = new CrawlRoot { Owner = item.Key, Name = "(objects of its types held by other mods)" };
                    held[item.Key] = current;
                    roots.Add(current);
                }
                Crawl(item.Value, false);
            }
            deferred.Clear();
        }

        private void Crawl(object start, bool isRoot)
        {
            if (!Charge(start, isRoot)) return;
            while (stack.Count > 0)
            {
                if (cancel || seen.Count >= maxObjects) { StoppedEarly = true; stack.Clear(); return; }
                object obj = stack.Pop();
                try { Enter(obj); }
                catch (Exception) { Errors++; }
            }
        }

        // Counts an object for the current root and queues it to be entered. False when it is not counted.
        private bool Charge(object obj, bool isRoot)
        {
            if (obj == null || seen.Contains(obj)) return false;
            Type type = obj.GetType();
            int owner = OwnerOf(type);
            if (!isRoot)
            {
                if (owner == Stop) return false;
                if (owner >= 0 && owner != current.Owner) { deferred.Add(new KeyValuePair<int, object>(owner, obj)); return false; }
            }
            seen.Add(obj);
            long bytes = SizeOf(obj, type);
            current.Bytes += bytes; current.Objects++;
            OwnerBytes[current.Owner] += bytes; OwnerObjects[current.Owner]++;
            if (!LayoutOf(type).Opaque) stack.Push(obj);
            return true;
        }

        private void Enter(object obj)
        {
            var array = obj as Array;
            if (array != null)
            {
                Type element = array.GetType().GetElementType();
                if (!element.IsValueType)
                {
                    var refs = array as object[];
                    if (refs != null) { foreach (object item in refs) Charge(item, false); }
                    else foreach (object item in array) Charge(item, false);
                }
                else if (LayoutOf(element).Fields.Length > 0)
                    foreach (object boxed in array) ValueFields(boxed, element);
                return;
            }
            foreach (FieldInfo field in LayoutOf(obj.GetType()).Fields)
            {
                object value = field.GetValue(obj);
                if (value == null) continue;
                if (field.FieldType.IsValueType) ValueFields(value, field.FieldType);
                else Charge(value, false);
            }
        }

        private void ValueFields(object boxed, Type type)
        {
            foreach (FieldInfo field in LayoutOf(type).Fields)
            {
                object value = field.GetValue(boxed);
                if (value == null) continue;
                if (field.FieldType.IsValueType) ValueFields(value, field.FieldType);
                else Charge(value, false);
            }
        }

        private int OwnerOf(Type type)
        {
            int owner;
            if (owners.TryGetValue(type, out owner)) return owner;
            Type named = type;
            while (named.IsArray) named = named.GetElementType();
            owner = named.IsPrimitive || named == typeof(string) ? Neutral : typeOwner(named);
            owners[type] = owner;
            return owner;
        }

        public long SizeOf(object obj, Type type)
        {
            var text = obj as string;
            if (text != null) return Align(Header + 4 + 2L * (text.Length + 1));
            var array = obj as Array;
            if (array != null)
            {
                Type element = type.GetElementType();
                long each = element.IsValueType ? LayoutOf(element).Size : 8;
                return Align(Header + 16 + each * array.LongLength);
            }
            return type.IsValueType ? Align(Header + LayoutOf(type).Size) : LayoutOf(type).Size;
        }

        private static long Align(long bytes) { return (bytes + 7) & ~7L; }

        private Layout LayoutOf(Type type)
        {
            Layout layout;
            if (layouts.TryGetValue(type, out layout)) return layout;
            layout = new Layout { Fields = new FieldInfo[0] };
            layouts[type] = layout;
            if (type.IsPrimitive || type.IsEnum || type.IsPointer)
            {
                layout.Size = PrimitiveSize(type.IsEnum ? Enum.GetUnderlyingType(type) : type);
                return layout;
            }
            if (type.IsArray || type == typeof(string)) return layout;
            layout.Opaque = typeof(Delegate).IsAssignableFrom(type) || typeof(MemberInfo).IsAssignableFrom(type)
                || typeof(Assembly).IsAssignableFrom(type) || typeof(Module).IsAssignableFrom(type) || typeof(System.Threading.Thread).IsAssignableFrom(type);
            var fields = new List<FieldInfo>();
            long size = 0, align = 1;
            for (Type t = type; t != null && t != typeof(object) && t != typeof(ValueType); t = t.BaseType)
                foreach (FieldInfo field in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    Type ft = field.FieldType;
                    long fieldSize = ft.IsValueType && !ft.IsPointer ? (ft == type ? 8 : LayoutOf(ft).Size) : 8;
                    long fieldAlign = Math.Min(8, Math.Max(1, fieldSize));
                    if ((fieldAlign & (fieldAlign - 1)) != 0) fieldAlign = 8;
                    size = (size + fieldAlign - 1) / fieldAlign * fieldAlign + fieldSize;
                    align = Math.Max(align, fieldAlign);
                    if (ft.IsPointer || ft.IsPrimitive || ft.IsEnum) continue;
                    if (!ft.IsValueType || (ft != type && LayoutOf(ft).Fields.Length > 0)) fields.Add(field);
                }
            layout.Fields = fields.ToArray();
            layout.Size = type.IsValueType ? Math.Max(1, (size + align - 1) / align * align) : Align(Header + size);
            return layout;
        }

        private static long PrimitiveSize(Type type)
        {
            if (type == typeof(bool) || type == typeof(byte) || type == typeof(sbyte)) return 1;
            if (type == typeof(char) || type == typeof(short) || type == typeof(ushort)) return 2;
            if (type == typeof(int) || type == typeof(uint) || type == typeof(float)) return 4;
            return 8;
        }
    }
}
