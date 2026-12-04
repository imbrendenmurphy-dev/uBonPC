// DeepState: in-memory save states for the headless runner ("snap NAME" / "restore NAME").
// Snap deep-copies an object graph: our own classes, arrays and value fields; anything from
// outside this assembly (streams, delegates, framework collections) is shared, not copied.
// Restore writes a snapshot back INTO the live objects, field by field, so every object keeps
// its identity (and things that point at the same object still do) - delegates, events and references held elsewhere stay valid.
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Serialization;

public static class DeepState
{
    const BindingFlags F = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
    static readonly Dictionary<Type, FieldInfo[]> fieldCache = new Dictionary<Type, FieldInfo[]>();

    sealed class RefEq : IEqualityComparer<object>
    {
        public static readonly RefEq I = new RefEq();
        public new bool Equals(object a, object b) { return ReferenceEquals(a, b); }
        public int GetHashCode(object o) { return RuntimeHelpers.GetHashCode(o); }
    }

    static bool Ours(Type t)
    {
        if (typeof(Delegate).IsAssignableFrom(t)) return false;
        // ours, and the framework's generic collections (an SD card's SPI queue is state too)
        return t.Assembly == typeof(DeepState).Assembly || t.Namespace == "System.Collections.Generic";
    }

    static FieldInfo[] Fields(Type t)
    {
        FieldInfo[] r;
        if (fieldCache.TryGetValue(t, out r)) return r;
        var l = new List<FieldInfo>();
        for (var b = t; b != null && b != typeof(object); b = b.BaseType) l.AddRange(b.GetFields(F));
        r = l.ToArray(); fieldCache[t] = r; return r;
    }

    static bool Plain(Type t) { return t.IsPrimitive || t.IsEnum || t == typeof(string); }

    // a struct that holds references to our objects (a dictionary's entries, for one)
    static readonly Dictionary<Type, bool> refCache = new Dictionary<Type, bool>();
    static bool HasRefs(Type t)
    {
        if (Plain(t) || !t.IsValueType) return false;
        bool r;
        if (refCache.TryGetValue(t, out r)) return r;
        refCache[t] = false;
        foreach (var f in Fields(t)) if ((!f.FieldType.IsValueType && !Plain(f.FieldType)) || HasRefs(f.FieldType)) { refCache[t] = true; return true; }
        return false;
    }

    public static object Snap(object root)
    {
        return Merge(null, root, new Dictionary<object, object>(RefEq.I), new HashSet<object>(RefEq.I));
    }

    public static void Restore(object live, object snap)
    {
        Merge(live, snap, new Dictionary<object, object>(RefEq.I), new HashSet<object>(RefEq.I));
    }

    // -> the state of sv, written into lv where lv is the same kind of thing (so that it keeps its identity), else a
    // copy. An object met twice in the snapshot becomes one object in the result: map holds what each one became.
    static object Merge(object lv, object sv, Dictionary<object, object> map, HashSet<object> used)
    {
        if (sv == null) return null;
        var t = sv.GetType();
        if (Plain(t)) return sv;
        if (t.IsValueType)
        {
            if (!HasRefs(t)) return sv;
            object c = FormatterServices.GetUninitializedObject(t);
            foreach (var f in Fields(t)) f.SetValue(c, Merge(lv != null && lv.GetType() == t ? f.GetValue(lv) : null, f.GetValue(sv), map, used));
            return c;
        }
        object o;
        if (map.TryGetValue(sv, out o)) return o;
        bool same = lv != null && lv.GetType() == t;
        if (t.IsArray)
        {
            var sa = (Array)sv; var e = t.GetElementType();
            bool flat = sa.Rank != 1 || Plain(e) || (e.IsValueType && !HasRefs(e));
            bool into = same && ((Array)lv).Rank == 1 && sa.Rank == 1 && ((Array)lv).Length == sa.Length && used.Add(lv);
            if (flat)
            {
                if (into) Array.Copy(sa, (Array)lv, sa.Length);
                o = into ? lv : sa.Clone(); map[sv] = o; return o;
            }
            var na = into ? (Array)lv : Array.CreateInstance(e, sa.Length); map[sv] = na;
            for (int i = 0; i < sa.Length; i++) na.SetValue(Merge(na.GetValue(i), sa.GetValue(i), map, used), i);
            return na;
        }
        if (!Ours(t)) return sv;                      // shared
        o = same && used.Add(lv) ? lv : FormatterServices.GetUninitializedObject(t);
        map[sv] = o;
        foreach (var f in Fields(t)) f.SetValue(o, Merge(f.GetValue(o), f.GetValue(sv), map, used));
        return o;
    }
}
