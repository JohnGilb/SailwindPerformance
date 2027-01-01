using cakeslice;
using HarmonyLib;
using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace SailwindPerformance
{
    /// <summary>
    /// Doors, bollards, ladders, signs and other things that only wait for a click ask up to twice a frame whether they are looked at,
    /// everywhere in the world. They rest until they are. So do fenders that touch nothing, and the markers of the traders'
    /// routes, whose one job each frame is a line for the game's makers that a player's game does not draw.
    /// </summary>
    internal static class Fittings
    {
        private sealed class Fitting
        {
            internal GoPointerButton Button;
            internal bool Resting;
            internal bool FarOnly;     // does something of its own when near
        }

        private const float Far = 600f;
        private const int LookedAtOnce = 4;

        private static readonly List<Fitting> All = new List<Fitting>();
        private static readonly List<Behaviour> Markers = new List<Behaviour>();
        private static readonly HashSet<int> Known = new HashSet<int>();
        private static readonly Dictionary<Type, int> Kinds = new Dictionary<Type, int>();
        private static readonly string[] Loops = { "Update", "LateUpdate", "FixedUpdate", "ExtraLateUpdate", "ExtraFixedUpdate", "OnEnable", "OnDisable" };

        private static readonly AccessTools.FieldRef<GoPointerButton, bool> LookedAt = AccessTools.FieldRefAccess<GoPointerButton, bool>("isLookedAt");
        private static readonly AccessTools.FieldRef<GoPointerButton, bool> Clicked = AccessTools.FieldRefAccess<GoPointerButton, bool>("isClicked");
        private static readonly AccessTools.FieldRef<GoPointerButton, GoPointer> Held = AccessTools.FieldRefAccess<GoPointerButton, GoPointer>("stickyClickedBy");
        private static readonly AccessTools.FieldRef<GoPointerButton, bool> Lit = AccessTools.FieldRefAccess<GoPointerButton, bool>("overrideEnableOutline");
        private static readonly AccessTools.FieldRef<GoPointerButton, float> Flash = AccessTools.FieldRefAccess<GoPointerButton, float>("flashOutlineTimer");
        private static readonly AccessTools.FieldRef<GoPointerButton, Outline> Line = AccessTools.FieldRefAccess<GoPointerButton, Outline>("outline");
        private static readonly AccessTools.FieldRef<Fender, List<Collider>> Touched = AccessTools.FieldRefAccess<Fender, List<Collider>>("stayedColliders");

        /// <summary>Mods that only change the outline of what is looked at, or of items.</summary>
        internal static readonly HashSet<string> Outliners = new HashSet<string>
        {
            "com.nandbrew.shipyardexpansion", "com.nandbrew.nandtweaks", "com.dizzy.sailwind.fixes", "com.dizzy.sailwind.firewoodbundle"
        };

        private static bool _buttons;
        private static int _next;

        internal static int Count => All.Count;
        internal static int RestingCount { get { int n = 0; foreach (Fitting f in All) if (f.Resting) n++; return n; } }

        internal static void Install(Harmony harmony)
        {
            harmony.Patch(AccessTools.Method(typeof(GoPointerButton), "Start"), postfix: new HarmonyMethod(typeof(Fittings), nameof(Started)));
            harmony.Patch(AccessTools.Method(typeof(OutlineEffect), "OnEnable"), postfix: new HarmonyMethod(typeof(Fittings), nameof(WakeAll)));
            harmony.Patch(AccessTools.Method(typeof(NPCBoatWaypoint), "Update"), new HarmonyMethod(typeof(Fittings), nameof(BeforeMarker)));
            harmony.Patch(AccessTools.Method(typeof(Fender), "FixedUpdate"), new HarmonyMethod(typeof(Fittings), nameof(BeforeFender)), new HarmonyMethod(typeof(Fittings), nameof(AfterFender)));
            harmony.Patch(AccessTools.Method(typeof(Fender), "OnTriggerEnter"), postfix: new HarmonyMethod(typeof(Fittings), nameof(AfterTouch)));
            if (Plugin.Generation < 2) return;
            foreach (GoPointerButton b in Resources.FindObjectsOfTypeAll<GoPointerButton>())
                if (b.gameObject.scene.IsValid() && Line(b)) Started(b);
        }

        /// <summary>Called once every mod is there: one that adds to every button keeps them all awake.</summary>
        internal static void CheckOthers()
        {
            _buttons = true;
            foreach (string name in new[] { "LateUpdate", "FixedUpdate", "ExtraLateUpdate", "ExtraFixedUpdate", "UpdateColor" })
            {
                Patches patches = Harmony.GetPatchInfo(AccessTools.Method(typeof(GoPointerButton), name));
                if (patches == null) continue;
                foreach (string owner in patches.Owners)
                    if (owner != Plugin.PLUGIN_ID && !(name == "UpdateColor" && Outliners.Contains(owner)))
                    {
                        Plugin.Log.LogInfo("Doors, bollards and the like run every frame: " + owner + " adds to them.");
                        _buttons = false;
                    }
            }
        }

        internal static void Clear()
        {
            WakeAll();
            foreach (Behaviour marker in Markers)
                if (marker) marker.enabled = true;
            Markers.Clear();
            foreach (Fender fender in UnityEngine.Object.FindObjectsOfType<Fender>()) fender.enabled = true;
            All.Clear();
            Known.Clear();
        }

        private static void WakeAll()
        {
            foreach (Fitting f in All)
                if (f.Resting) Wake(f);
        }

        // 0: has work of its own, 1: only waits, 2: only waits when far off.
        private static int KindOf(Type type)
        {
            int kind;
            if (Kinds.TryGetValue(type, out kind)) return kind;
            kind = 1;
            if (typeof(ShipItem).IsAssignableFrom(type) || type == typeof(GPButtonRopeWinch)) kind = 0;   // seen to elsewhere
            for (Type t = type; kind == 1 && t != null && t != typeof(GoPointerButton); t = t.BaseType)
                foreach (string loop in Loops)
                    if (t.GetMethod(loop, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly) != null) kind = 0;
            // The doors and shutters of Tamarack's towers, which see to swinging.
            if (type.FullName == "TamarackIsland.TowerLeaf") kind = 2;
            return Kinds[type] = kind;
        }

        private static void Started(GoPointerButton __instance)
        {
            int kind = KindOf(__instance.GetType());
            if (kind == 0 || !Known.Add(__instance.GetInstanceID())) return;
            All.Add(new Fitting { Button = __instance, FarOnly = kind == 2 });
        }

        private static bool Busy(GoPointerButton b) =>
            LookedAt(b) || Clicked(b) || (object)Held(b) != null && Held(b) || Flash(b) > 0f || b.enableRedOutline || Lit(b);

        internal static void Update()
        {
            if (All.Count == 0) return;
            bool on = _buttons && Plugin.RestFittings.Value && GameState.playing && !GameState.currentlyLoading && !GameState.justStarted;
            for (int i = on ? Time.frameCount & 3 : 0; i < All.Count; i += on ? 4 : 1)
            {
                Fitting f = All[i];
                if (f.Resting && (!on || Busy(f.Button))) Wake(f);
            }
            if (!on) return;
            Camera camera = Camera.main;
            if (!camera) return;
            Vector3 eye = camera.transform.position;
            for (int n = Mathf.Min(LookedAtOnce, All.Count); n > 0 && All.Count > 0; n--)
            {
                if (++_next >= All.Count) _next = 0;
                Fitting f = All[_next];
                GoPointerButton b = f.Button;
                if (!b)
                {
                    Known.Remove(b.GetInstanceID());
                    All[_next] = All[All.Count - 1];
                    All.RemoveAt(All.Count - 1);
                    continue;
                }
                bool near = f.FarOnly && (b.transform.position - eye).sqrMagnitude < Far * Far;
                if (f.Resting)
                {
                    if (near) Wake(f);
                    continue;
                }
                Outline line = Line(b);
                if (near || !b.enabled || !b.gameObject.activeInHierarchy || Busy(b) || !line || line.enabled) continue;
                f.Resting = true;
                b.enabled = false;
            }
        }

        private static void Wake(Fitting f)
        {
            f.Resting = false;
            if (f.Button) f.Button.enabled = true;
        }

        private static bool BeforeMarker(NPCBoatWaypoint __instance)
        {
            if (!Plugin.RestFittings.Value) return true;
            __instance.enabled = false;
            Markers.Add(__instance);
            return false;
        }

        // It forgets now and then what touches it, after painting itself.
        private static void BeforeFender(Fender __instance, out bool __state) => __state = Touched(__instance).Count == 0;

        // It has just painted itself as it is while nothing touches it.
        private static void AfterFender(Fender __instance, bool __state)
        {
            if (__state && Plugin.RestFittings.Value && Touched(__instance).Count == 0) __instance.enabled = false;
        }

        private static void AfterTouch(Fender __instance)
        {
            if (!__instance.enabled && Touched(__instance).Count > 0) __instance.enabled = true;
        }
    }
}
