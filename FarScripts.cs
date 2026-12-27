using HarmonyLib;
using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace SailwindPerformance
{
    /// <summary>
    /// Every island in the world looks each frame how far off the player is, and so do its harbour, its birds and its bushes.
    /// Those of islands kilometres away take turns, a sixteenth of them each frame. The shipyards' collision checkers, one
    /// on every sail in the world, rest while no shipyard is in use. The script that keeps a ship's speed when the world is
    /// shifted only has a line for the game's makers in its physics step, and is switched off.
    /// </summary>
    internal static class FarScripts
    {
        private const float Far = 3500f;
        // And this much further off than an island is loaded at.
        private const float Spare = 1500f;
        private const int Turns = 16;

        private sealed class Script
        {
            internal MonoBehaviour Of;
            internal Action[] Calls;
            internal IslandHorizon Horizon;
            internal bool Always, Resting;
            internal int RanAt;
        }

        private static readonly List<Script> Scripts = new List<Script>();
        private static readonly List<ShipyardSailColChecker> Checkers = new List<ShipyardSailColChecker>();
        private static readonly HashSet<int> Known = new HashSet<int>();
        private static readonly Queue<Type> ToFind = new Queue<Type>();
        private static List<Type> _kinds;
        private static AccessTools.FieldRef<IslandHorizon, float> _cooldown;
        private static object _tracker;
        private static int _islands;
        private static int _next;
        private static bool _resting, _tradersIdle;

        internal static int RestingCount
        {
            get
            {
                int n = 0;
                foreach (Script s in Scripts)
                    if (s.Resting) n++;
                foreach (ShipyardSailColChecker c in Checkers)
                    if (c && !c.enabled) n++;
                return n;
            }
        }

        /// <summary>Called once every mod is there.</summary>
        internal static void Install(Harmony harmony)
        {
            _cooldown = AccessTools.FieldRefAccess<IslandHorizon, float>("loadUnloadCoolown");
            harmony.Patch(AccessTools.Method(typeof(ShipyardSailColChecker), "RunColCheck"), new HarmonyMethod(typeof(FarScripts), nameof(Checks)));
            _kinds = new List<Type> { typeof(IslandHorizon), typeof(IslandPerformanceSwitcher), typeof(Port), typeof(PortRumors), typeof(RecoveryPort) };
            foreach (string name in new[] { "TerraIncognita.GullFlock", "TerraIncognita.ForageIsland", "TerraIncognita.DetailStreamer" })
            {
                Type t = AccessTools.TypeByName(name);
                if (t != null && typeof(MonoBehaviour).IsAssignableFrom(t)) _kinds.Add(t);
            }
            // EconomyOverhaul has a fleet of its own and stops the game's.
            _tradersIdle = AccessTools.TypeByName("EconomyOverhaul.NativeFleetPatch") != null;
            if (_tradersIdle) _kinds.Add(typeof(TraderBoat));
            _kinds.Add(typeof(ShipyardSailColChecker));
            if (Harmony.GetPatchInfo(AccessTools.Method(typeof(ShiftingRigidbody), "FixedUpdate")) == null) _kinds.Add(typeof(ShiftingRigidbody));
        }

        private static void Checks(ShipyardSailColChecker __instance) => __instance.enabled = true;

        internal static void Update()
        {
            if (_kinds == null) return;
            bool on = Plugin.RestFarScripts.Value && GameState.playing && !GameState.currentlyLoading && Refs.observerMirror;
            if (!on)
            {
                if (_resting) Wake();
                return;
            }
            IslandDistanceTracker tracker = IslandDistanceTracker.instance;
            if (!tracker || tracker.islands == null) return;
            if (!ReferenceEquals(tracker, _tracker) || tracker.islands.Count != _islands)
            {
                _tracker = tracker;
                _islands = tracker.islands.Count;
                ToFind.Clear();
                foreach (Type t in _kinds) ToFind.Enqueue(t);
            }
            _resting = true;
            if (ToFind.Count > 0 && Time.frameCount % 20 == 0) Find(ToFind.Dequeue());

            RestCheckers();
            Vector3 eye = Refs.observerMirror.transform.position;
            for (int n = (Scripts.Count + Turns - 1) / Turns; n > 0 && Scripts.Count > 0; n--)
            {
                if (++_next >= Scripts.Count) _next = 0;
                Script s = Scripts[_next];
                if (!s.Of)
                {
                    Scripts[_next] = Scripts[Scripts.Count - 1];
                    Scripts.RemoveAt(Scripts.Count - 1);
                    continue;
                }
                bool rest = MayRest(s, eye);
                if (s.Resting && !rest)
                {
                    s.Resting = false;
                    s.Of.enabled = true;
                    continue;
                }
                if (!s.Resting && s.RanAt == 0 && s.Of.isActiveAndEnabled) s.RanAt = Time.frameCount;
                if (!rest) continue;
                if (!s.Resting)
                {
                    // Somebody else's doing. And one that has only just appeared first gets a few frames to set itself up.
                    if (!s.Of.enabled || s.RanAt == 0 || Time.frameCount - s.RanAt < 5) continue;
                    s.Resting = true;
                }
                if (s.Of.enabled) s.Of.enabled = false;
                if (!s.Of.gameObject.activeInHierarchy) continue;
                try
                {
                    foreach (Action call in s.Calls) call();
                }
                catch (Exception e)
                {
                    // It is the game's again, for good.
                    Plugin.Log.LogWarning("Leaving " + s.Of.GetType().Name + " of " + s.Of.name + " to the game: " + e);
                    s.Resting = false;
                    s.Of.enabled = true;
                    Scripts[_next] = Scripts[Scripts.Count - 1];
                    Scripts.RemoveAt(Scripts.Count - 1);
                }
            }
        }

        private static bool MayRest(Script s, Vector3 eye)
        {
            if (s.Always) return true;
            float far = Far;
            IslandHorizon island = s.Horizon;
            if (island)
            {
                far = Mathf.Max(far, island.islandLoadDistance + Spare);
                if (ReferenceEquals(island, s.Of) && (island.SceneLoaded() || _cooldown(island) > 0f)) return false;
                return (island.GetPosition() - eye).sqrMagnitude > far * far;
            }
            return (s.Of.transform.position - eye).sqrMagnitude > far * far;
        }

        private static int _checker;

        private static void RestCheckers()
        {
            if (GameState.currentShipyard)
            {
                foreach (ShipyardSailColChecker c in Checkers)
                    if (c && !c.enabled) c.enabled = true;
                return;
            }
            if (Checkers.Count == 0) return;
            if (++_checker >= Checkers.Count) _checker = 0;
            ShipyardSailColChecker one = Checkers[_checker];
            if (!one) Checkers.RemoveAt(_checker);
            else if (one.enabled && !one.checking && !one.debugRunCheck) one.enabled = false;
        }

        private static void Find(Type kind)
        {
            foreach (UnityEngine.Object found in UnityEngine.Object.FindObjectsOfType(kind))
            {
                var script = found as MonoBehaviour;
                if (!script || !Known.Add(script.GetInstanceID())) continue;
                var checker = script as ShipyardSailColChecker;
                if (checker)
                {
                    Checkers.Add(checker);
                    continue;
                }
                bool idle = kind == typeof(TraderBoat) || kind == typeof(ShiftingRigidbody);
                var calls = new List<Action>();
                if (!idle)
                    foreach (string name in new[] { "Update", "LateUpdate" })
                    {
                        // Birds kilometres off are not turned in flight.
                        if (name == "LateUpdate" && kind.Name == "GullFlock") continue;
                        MethodInfo m = Own(script.GetType(), name);
                        if (m != null) calls.Add((Action)Delegate.CreateDelegate(typeof(Action), script, m));
                    }
                Scripts.Add(new Script { Of = script, Calls = calls.ToArray(), Horizon = script.GetComponentInParent<IslandHorizon>(), Always = idle });
            }
        }

        // AccessTools.Method would warn of each that is not there.
        private static MethodInfo Own(Type type, string name)
        {
            for (; type != null && type != typeof(MonoBehaviour); type = type.BaseType)
            {
                MethodInfo m = type.GetMethod(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly,
                    null, Type.EmptyTypes, null);
                if (m != null) return m;
            }
            return null;
        }

        private static void Wake()
        {
            _resting = false;
            foreach (Script s in Scripts)
            {
                if (s.Resting && s.Of) s.Of.enabled = true;
                s.Resting = false;
            }
            foreach (ShipyardSailColChecker c in Checkers)
                if (c && !c.enabled) c.enabled = true;
        }

        internal static void Clear()
        {
            Wake();
            Scripts.Clear();
            Checkers.Clear();
            Known.Clear();
            ToFind.Clear();
            _tracker = null;
            _islands = 0;
        }
    }
}
