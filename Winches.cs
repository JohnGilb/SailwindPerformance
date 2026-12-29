using cakeslice;
using HarmonyLib;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace SailwindPerformance
{
    /// <summary>
    /// Every winch in the world asks three times a frame whether somebody turns it, and several mods ask along with it. One
    /// that is left alone rests; a glance at the few things that can set it going wakes it in the same frame.
    /// </summary>
    internal static class Winches
    {
        private const int CheckEvery = 64;   // frames, a power of two

        private static readonly List<GPButtonRopeWinch> Asleep = new List<GPButtonRopeWinch>();
        private static readonly HashSet<GPButtonRopeWinch> Known = new HashSet<GPButtonRopeWinch>();

        private static readonly AccessTools.FieldRef<GoPointerButton, bool> LookedAt = AccessTools.FieldRefAccess<GoPointerButton, bool>("isLookedAt");
        private static readonly AccessTools.FieldRef<GoPointerButton, bool> Clicked = AccessTools.FieldRefAccess<GoPointerButton, bool>("isClicked");
        private static readonly AccessTools.FieldRef<GoPointerButton, GoPointer> Held = AccessTools.FieldRefAccess<GoPointerButton, GoPointer>("stickyClickedBy");
        private static readonly AccessTools.FieldRef<GoPointerButton, bool> Lit = AccessTools.FieldRefAccess<GoPointerButton, bool>("overrideEnableOutline");
        private static readonly AccessTools.FieldRef<GoPointerButton, float> Flash = AccessTools.FieldRefAccess<GoPointerButton, float>("flashOutlineTimer");
        private static readonly AccessTools.FieldRef<GoPointerButton, Outline> Line = AccessTools.FieldRefAccess<GoPointerButton, Outline>("outline");
        private static readonly AccessTools.FieldRef<GPButtonRopeWinch, float> Input = AccessTools.FieldRefAccess<GPButtonRopeWinch, float>("currentInput");
        private static readonly AccessTools.FieldRef<GPButtonRopeWinch, AudioSource> Sound = AccessTools.FieldRefAccess<GPButtonRopeWinch, AudioSource>("currentAudio");

        // Mods whose part in it only matters while a winch is looked at or turned.
        private static readonly HashSet<string> Friends = new HashSet<string>
        {
            Plugin.PLUGIN_ID, "com.breathinglateens.sailwind", "com.johngilb.kitesailmod", "pr0skynesis.sailinfo",
            "com.zorkinian.virtualcrew", "com.swan.ship", "com.nandbrew.anchorimprovements"
        };

        private static bool _ready;
        // The winches Virtual Crew's hands are working: of the ship, and of the others the player has out.
        private static Func<IDictionary> _crew, _others;
        // A Virtual Crew loaded since (the harness's hot reload), until it is running: its hands are the ones to watch then.
        private static volatile Assembly _newCrew;

        internal static int RestingCount => Asleep.Count;

        /// <summary>Called once every mod is there.</summary>
        internal static void Install(Harmony harmony)
        {
            MethodInfo update = AccessTools.Method(typeof(GPButtonRopeWinch), "Update");
            foreach (string name in new[] { "Update", "LateUpdate", "FixedUpdate", "ExtraLateUpdate", "ExtraFixedUpdate", "UpdateColor" })
            {
                Patches patches = Harmony.GetPatchInfo(name == "Update" ? update : AccessTools.Method(typeof(GoPointerButton), name));
                if (patches == null) continue;
                foreach (string owner in patches.Owners)
                    // These two only change the outline of what is looked at.
                    if (!Friends.Contains(owner) && !(name == "UpdateColor" && (owner == "com.nandbrew.shipyardexpansion" || owner == "com.nandbrew.nandtweaks")))
                    {
                        Plugin.Log.LogInfo("Winches run every frame: " + owner + " adds to them.");
                        return;
                    }
            }
            Assembly crew = null;
            foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies())
                if (a.GetType(Manager) != null) crew = a;   // the last one loaded
            AppDomain.CurrentDomain.AssemblyLoad += Loaded;
            if (!FindCrew(crew)) return;
            harmony.Patch(update, postfix: new HarmonyMethod(typeof(Winches), nameof(Ran)) { priority = Priority.Last });
            harmony.Patch(AccessTools.Method(typeof(GPButtonRopeWinch), "AttachToController"), new HarmonyMethod(typeof(Winches), nameof(WakeOne)));
            // Everything is lit up when the outline camera comes back on, and only a winch's own script puts it out.
            harmony.Patch(AccessTools.Method(typeof(OutlineEffect), "OnEnable"), postfix: new HarmonyMethod(typeof(Winches), nameof(WakeAll)));
            _ready = true;
        }

        private const string Manager = "SailwindVirtualCrew.VirtualCrewManager";

        private static void Loaded(object sender, AssemblyLoadEventArgs e)
        {
            string name = e.LoadedAssembly.GetName().Name;
            if (name == "SailwindVirtualCrew" || name.StartsWith("SailwindVirtualCrew.g", StringComparison.Ordinal)) _newCrew = e.LoadedAssembly;
        }

        // Asking for its manager would make one, so not before its plugin is there.
        private static void FollowCrew()
        {
            Assembly crew = _newCrew;
            Type plugin = crew.GetType("SailwindVirtualCrew.Plugin");
            MethodInfo instance = plugin != null ? AccessTools.PropertyGetter(plugin, "Instance") : null;
            if (instance != null && !(instance.Invoke(null, null) as UnityEngine.Object)) return;
            _newCrew = null;
            if (FindCrew(crew)) return;
            _ready = false;
            WakeAll();
        }

        private static bool FindCrew(Assembly crew)
        {
            _crew = _others = null;
            if (crew == null) return true;
            Type manager = crew.GetType(Manager);
            if (manager == null) return false;
            MethodInfo instance = AccessTools.PropertyGetter(manager, "Instance");
            FieldInfo instructions = AccessTools.Field(manager, "crewWinchInstructions");
            if (instance == null || instructions == null || !typeof(IDictionary).IsAssignableFrom(instructions.FieldType))
            {
                Plugin.Log.LogInfo("Winches run every frame: this Virtual Crew is not one we know.");
                return false;
            }
            _crew = () => instructions.GetValue(instance.Invoke(null, null)) as IDictionary;
            Type remote = crew.GetType("SailwindVirtualCrew.RemoteWinches");
            FieldInfo targets = remote != null ? AccessTools.Field(remote, "Targets") : null;
            if (targets != null)
            {
                var all = targets.GetValue(null) as IDictionary;
                _others = () => all;
            }
            return true;
        }

        internal static void Clear()
        {
            AppDomain.CurrentDomain.AssemblyLoad -= Loaded;
            _newCrew = null;
            WakeAll();
            _ready = false;
        }

        private static void WakeAll()
        {
            foreach (GPButtonRopeWinch winch in Asleep)
                if (winch) winch.enabled = true;
            Asleep.Clear();
            Known.Clear();
        }

        private static void WakeOne(GPButtonRopeWinch __instance)
        {
            if (Known.Remove(__instance)) Asleep.Remove(__instance);
            if (!__instance.enabled) __instance.enabled = true;
        }

        private static bool Busy(GPButtonRopeWinch w) =>
            LookedAt(w) || Clicked(w) || (object)Held(w) != null && Held(w) || Input(w) != 0f || Flash(w) > 0f || w.enableRedOutline || Lit(w);

        private static void Ran(GPButtonRopeWinch __instance)
        {
            GPButtonRopeWinch w = __instance;
            if (((w.GetInstanceID() >> 1) + Time.frameCount & CheckEvery - 1) != 0) return;
            if (!_ready || !Plugin.RestWinches.Value || !GameState.playing || GameState.currentlyLoading || GameState.justStarted || GameState.currentShipyard) return;
            // One with a handle for VR hands watches that itself.
            if (Busy(w) || w.rotHandle || Sound(w)) return;
            Outline line = Line(w);
            if (!line || line.enabled || Worked(_crew, w) || Worked(_others, w)) return;
            w.enabled = false;
            if (Known.Add(w)) Asleep.Add(w);
        }

        private static bool Worked(Func<IDictionary> by, GPButtonRopeWinch w)
        {
            IDictionary all = by?.Invoke();
            return all != null && all.Count > 0 && all.Contains(w);
        }

        internal static void Update()
        {
            if (_ready && _newCrew != null) FollowCrew();
            if (Asleep.Count == 0) return;
            if (!Plugin.RestWinches.Value || GameState.currentShipyard)
            {
                WakeAll();
                return;
            }
            WakeWorked(_crew);
            WakeWorked(_others);
            // A quarter of them each frame.
            for (int i = Asleep.Count - 1 - (Time.frameCount & 3); i >= 0; i -= 4)
            {
                GPButtonRopeWinch w = Asleep[i];
                if (!Busy(w)) continue;
                Asleep.RemoveAt(i);
                Known.Remove(w);
                if (w) w.enabled = true;
            }
            // Those of a ship that is gone, one a frame.
            int turn = Asleep.Count > 0 ? Time.frameCount % Asleep.Count : -1;
            if (turn < 0 || Asleep[turn]) return;
            Known.Remove(Asleep[turn]);
            Asleep.RemoveAt(turn);
        }

        private static void WakeWorked(Func<IDictionary> by)
        {
            IDictionary all = by?.Invoke();
            if (all == null || all.Count == 0) return;
            foreach (object key in all.Keys)
            {
                var w = key as GPButtonRopeWinch;
                if (!w || w.enabled || !Known.Remove(w)) continue;
                Asleep.Remove(w);
                w.enabled = true;
            }
        }
    }
}
