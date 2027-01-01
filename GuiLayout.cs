using BepInEx.Bootstrap;
using HarmonyLib;
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using UnityEngine;

namespace SailwindPerformance
{
    /// <summary>
    /// Unity calls what a mod draws on the screen twice a frame: once to draw, and before that once to work out where the parts
    /// of a window go. Most mods place things themselves and do everything twice for nothing. Unity has a switch for that, which
    /// is set here for those whose code never asks for the layout.
    /// </summary>
    internal static class GuiLayout
    {
        private const float LookEvery = 5f;
        private const int Most = 600;   // methods; one with more is left alone

        private static readonly List<MonoBehaviour> Off = new List<MonoBehaviour>();
        private static readonly Dictionary<Type, bool> Needed = new Dictionary<Type, bool>();
        private static readonly List<MonoBehaviour> Found = new List<MonoBehaviour>();
        private static float _nextLook;
        private static bool _on;

        internal static int Count => Off.Count;

        // One new kind a frame at most: its code has to be read.
        internal static void Update()
        {
            bool on = Plugin.OneGuiPass.Value;
            if (!on)
            {
                if (_on) Clear();
                return;
            }
            _on = true;
            if (Time.unscaledTime < _nextLook) return;
            if (Chainloader.ManagerObject) Chainloader.ManagerObject.GetComponents(Found);
            bool done = true;
            foreach (MonoBehaviour b in Found)
            {
                if (!b || !b.useGUILayout) continue;
                bool needed;
                if (!Needed.TryGetValue(b.GetType(), out needed))
                {
                    if (!done) continue;
                    done = false;
                    Needed[b.GetType()] = needed = NeedsLayout(b.GetType());
                }
                if (needed) continue;
                b.useGUILayout = false;
                Off.Add(b);
            }
            Found.Clear();
            if (done) _nextLook = Time.unscaledTime + LookEvery;
        }

        internal static void Clear()
        {
            foreach (MonoBehaviour b in Off)
                if (b) b.useGUILayout = true;
            Off.Clear();
            _on = false;
            _nextLook = 0f;
        }

        private static bool NeedsLayout(Type type)
        {
            string why = Why(type);
            if (why != "draws nothing") Plugin.Log.LogDebug("Windows of " + type.FullName + (why == null ? " are drawn in one pass." : " keep their layout pass: " + why));
            return why != null;
        }

        /// <summary>What a script needs the layout pass for; null if nothing.</summary>
        private static string Why(Type type)
        {
            MethodInfo draw = null;   // Harmony's own search complains in the log when there is none
            for (Type t = type; t != null && draw == null; t = t.BaseType)
                draw = t.GetMethod("OnGUI", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly, null, Type.EmptyTypes, null);
            if (draw == null) return "draws nothing";
            try
            {
                var todo = new Stack<MethodBase>();
                var seen = new HashSet<MethodBase> { draw };
                var homes = new HashSet<Assembly> { draw.DeclaringType.Assembly };
                todo.Push(draw);
                // What other mods have added to it runs along.
                Patches patches = Harmony.GetPatchInfo(draw);
                if (patches != null)
                {
                    if (patches.Transpilers.Count > 0 || patches.Finalizers.Count > 0) return "is changed by another mod";
                    foreach (Patch p in patches.Prefixes) Add(p.PatchMethod);
                    foreach (Patch p in patches.Postfixes) Add(p.PatchMethod);
                    void Add(MethodInfo m)
                    {
                        homes.Add(m.DeclaringType.Assembly);
                        if (seen.Add(m)) todo.Push(m);
                    }
                }
                while (todo.Count > 0)
                {
                    if (seen.Count > Most) return "is too long";
                    MethodBase m = todo.Pop();
                    if (m.GetMethodBody() == null) return m + " cannot be read";
                    if (m != draw && Harmony.GetPatchInfo(m) != null) return Name(m) + " is changed by another mod";
                    bool askedWhich = false, eight = false;
                    bool wasEight = false;
                    int fresh = 0;                    // the kind of event was asked for so many steps ago, or read again
                    object kept = null;
                    int sinceEight = 9;
                    var made = new HashSet<Type>();   // delegates of its own, whose code is followed from there
                    var given = new HashSet<Type>();  // those from elsewhere
                    foreach (ParameterInfo p in m.GetParameters())
                    {
                        if (p.ParameterType == typeof(EventType)) return Name(m) + " asks";
                        if (typeof(Delegate).IsAssignableFrom(p.ParameterType)) given.Add(p.ParameterType);
                    }
                    foreach (Ins i in ILBody.Read(m).Code)
                    {
                        fresh++;
                        sinceEight++;
                        var field = i.operand as FieldInfo;
                        if (field != null && field.FieldType == typeof(EventType)) return Name(m) + " asks";
                        if (field != null && typeof(Delegate).IsAssignableFrom(field.FieldType) && !field.Name.StartsWith("<>9", StringComparison.Ordinal)) given.Add(field.FieldType);
                        if (fresh == 1 && i.opcode.Name.StartsWith("stloc", StringComparison.Ordinal)) kept = i.opcode.Name.Substring(5) + i.operand;
                        else if (kept != null && i.opcode.Name.StartsWith("ldloc", StringComparison.Ordinal) && kept.Equals(i.opcode.Name.Substring(5) + i.operand)) fresh = 0;
                        eight |= i.opcode == OpCodes.Switch && askedWhich && fresh < 4 || wasEight && (i.opcode == OpCodes.Ceq || i.opcode.FlowControl == FlowControl.Cond_Branch);
                        wasEight = i.opcode == OpCodes.Ldc_I4_8 || i.opcode == OpCodes.Ldc_I4_S && Equals(i.operand, (sbyte)8);
                        if (wasEight) sinceEight = 0;
                        var called = i.operand as MethodBase;
                        if (called == null) continue;
                        Type of = called.DeclaringType;
                        if (of == null) return called.Name;
                        if (of == typeof(GUILayout) || of == typeof(GUILayoutUtility) || of == typeof(GUI) && called.Name.Contains("Window")) return called.Name;
                        if (i.opcode == OpCodes.Newobj && typeof(Delegate).IsAssignableFrom(of)) made.Add(of);
                        if (of == typeof(Event) && (called.Name == "get_type" || called.Name == "get_rawType" || called.Name == "GetTypeForControl"))
                        {
                            askedWhich = true;
                            eight |= sinceEight <= 2;   // EventType.Layout == Event.current.type
                            fresh = 0;
                        }
                        if (homes.Contains(of.Assembly))
                        {
                            if (i.opcode == OpCodes.Newobj && typeof(System.Collections.IEnumerator).IsAssignableFrom(of)) return Name(called);
                            // Which of several it would be is only known when it runs.
                            if (called.IsAbstract || called.IsVirtual && !called.IsFinal && !of.IsSealed && i.opcode == OpCodes.Callvirt) return Name(called);
                            if (typeof(Delegate).IsAssignableFrom(of)) return Name(called);
                            if (!called.ContainsGenericParameters && seen.Add(called)) todo.Push(called);
                            else if (called.ContainsGenericParameters) return Name(called);
                        }
                        else if (typeof(Delegate).IsAssignableFrom(of) ? called.Name == "Invoke" && (!made.Contains(of) || given.Contains(of)) : !IsKnown(of.Assembly)) return Name(called);
                    }
                    if (askedWhich && eight) return Name(m) + " asks";   // compares with EventType.Layout
                }
                return null;
            }
            catch (Exception e)
            {
                return e.Message;
            }
        }

        private static string Name(MethodBase m) => m.DeclaringType.FullName + "." + m.Name;

        private static bool IsKnown(Assembly a)
        {
            string name = a.GetName().Name;
            return name == "mscorlib" || name == "netstandard" || name == "BepInEx" || name == "Assembly-CSharp" || name == "Crest" || name == "System" || name.StartsWith("System.", StringComparison.Ordinal)
                || name == "UnityEngine" || name.StartsWith("UnityEngine.", StringComparison.Ordinal);
        }
    }
}
