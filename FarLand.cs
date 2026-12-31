using HarmonyLib;
using System;
using System.Collections.Generic;
using UnityEngine;

namespace SailwindPerformance
{
    /// <summary>
    /// What <see cref="FreeShips"/> does for ships that move, done for what stays: storms, anchors and other small things in the
    /// world's tree move every frame, so Unity keeps going through all of it, and nearly all of it is islands beyond the
    /// horizon and ships laid up elsewhere. This keeps those beside the tree until the player comes nearer. They are moved
    /// with the world like the free ships. The virtual cloth on wrecks that far off is stopped as well.
    /// </summary>
    internal static class FarLand
    {
        // An island's own scene is loaded at 1.8 km. It is back in its place long before.
        private const float TakeBeyond = 5000f, ReturnWithin = 4000f;
        // Islands of mods, which come to life in their own ways.
        private const float Further = 2f;
        // The game switches ships on within 10 km, and Economy Overhaul keeps some of those off again.
        private const float Ships = 4f;
        private const float LookEvery = 3f, WatchEvery = 0.5f;
        // Mods build, move and look for their islands in the first moments of a game.
        private const float SettleFor = 30f;

        private sealed class Part
        {
            internal Transform It, Centre;
            internal float Factor = 1f;
            internal bool Ship;
            internal List<Cloth> Cloths;
        }

        private static readonly List<Part> Out = new List<Part>();
        private static readonly Queue<Transform> Next = new Queue<Transform>();
        private static readonly List<Cloth> Found = new List<Cloth>();
        private static Transform _world;
        private static float _look, _watch;
        private static bool _installed, _swan;

        internal static int Count => Out.Count;

        /// <summary>Called by <see cref="FreeShips.Install"/>, which moves these too.</summary>
        internal static void Install(Harmony harmony)
        {
            Type roots = AccessTools.TypeByName("SailwindVirtualCrew.WorldRoots");
            if (AccessTools.TypeByName("SailwindVirtualCrew.VirtualCrewManager") != null && (roots == null || AccessTools.Field(roots, "FindsFarLand") == null))
            {
                Plugin.Log.LogInfo("Far islands stay in the world's tree: this version of Virtual Crew would not find them.");
                return;
            }
            // By the time the game switches a ship on she is back in her place, for the mods that look at that moment.
            harmony.Patch(AccessTools.DeclaredMethod(typeof(BoatHorizonPerformanceSwitcher), "SetHidden"),
                new HarmonyMethod(typeof(FarLand), nameof(BeforeSwitch)) { priority = Priority.First },
                new HarmonyMethod(typeof(FarLand), nameof(AfterSwitch)));
            _swan = AccessTools.TypeByName("Swan.SwanPlugin") != null;
            _installed = true;
        }

        /// <summary>In a physics step. Settled: the game has been going for so long (s), and nothing keeps the world from being changed.</summary>
        internal static void FixedUpdate(Transform world, float settled)
        {
            if (!_installed) return;
            if (_world != world)
            {
                Out.Clear();
                Next.Clear();
                _world = world;
            }
            if (!_world) return;
            if (!Plugin.SeparateLand.Value)
            {
                if (Out.Count > 0) Clear();
                return;
            }
            float now = Time.unscaledTime;
            Transform player = Refs.observerMirror ? Refs.observerMirror.transform : null;
            if (!player) return;
            Vector3 at = player.position;
            if (now >= _watch)
            {
                _watch = now + WatchEvery;
                for (int i = Out.Count - 1; i >= 0; i--)
                {
                    Part p = Out[i];
                    if (p.It && !p.It.parent && !Wanted(p, at)) Return(p);
                    if (!p.It || p.It.parent) Out.RemoveAt(i);
                }
            }
            if (settled < SettleFor || IslandBuilds.Busy) return;
            if (now >= _look)
            {
                _look = now + LookEvery;
                Next.Clear();
                foreach (Transform t in _world)
                    if (Belongs(t, at) != null) Next.Enqueue(t);
            }
            // One a step: a large one takes a good part of a millisecond.
            if (Next.Count == 0) return;
            Transform next = Next.Dequeue();
            Part part = next && next.parent == _world ? Belongs(next, at) : null;
            if (part == null) return;
            next.SetParent(null, false);
            Out.Add(part);
            Still(part);
        }

        private static float Away(Transform t, Vector3 from) => (t.position - from).magnitude;

        private static bool Wanted(Part p, Vector3 player) => p.Ship == !p.It.gameObject.activeSelf && Away(p.Centre ? p.Centre : p.It, player) > ReturnWithin * p.Factor;

        private static Part Belongs(Transform t, Vector3 player)
        {
            if ((t.position - player).sqrMagnitude < TakeBeyond * TakeBeyond) return null;
            // Ships laid up, the game's own traders among them.
            if (!t.gameObject.activeSelf) return t.GetComponent<BoatRefs>() || t.GetComponent<NPCBoatController>() ? Distant(new Part { It = t, Ship = true, Factor = Ships }, player) : null;
            var island = t.GetComponent<IslandHorizon>();
            if (!island) return t.name == "Cape Mercy" ? Distant(new Part { It = t, Factor = Further }, player) : null;
            // Economy Overhaul looks for the bed of the lagoon by its path, Swan for the monastery.
            if (t.name.StartsWith("island 26 lagoon parent") || island.islandIndex == 34 && _swan || IslandBuilds.Holds(island)) return null;
            return Distant(new Part { It = t, Centre = island.overrideCenter, Factor = island.islandIndex <= 0 ? Further : 1f }, player);
        }

        private static Part Distant(Part p, Vector3 player) => Away(p.Centre ? p.Centre : p.It, player) > TakeBeyond * p.Factor ? p : null;

        private static void BeforeSwitch(BoatHorizon horizon, bool newState)
        {
            if (newState && Out.Count > 0 && horizon && horizon.transform.parent) Back(horizon.transform.parent);
        }

        // Virtual Crew keeps some switched on against the game.
        private static void AfterSwitch(BoatHorizon horizon)
        {
            if (Out.Count == 0 || !horizon) return;
            Transform ship = horizon.transform.parent;
            if (ship && !ship.parent && ship.gameObject.activeSelf) Back(ship);
        }

        /// <summary>Puts one back, if it is among them.</summary>
        internal static void Back(Transform it)
        {
            for (int i = 0; i < Out.Count; i++)
            {
                if (Out[i].It != it) continue;
                Return(Out[i]);
                Out.RemoveAt(i);
                return;
            }
        }

        /// <summary>One whose name begins so, put back in its place.</summary>
        internal static GameObject Named(string start)
        {
            foreach (Part p in Out)
            {
                if (!p.Ship || !p.It || !p.It.name.StartsWith(start) || !p.It.GetComponent<SaveableObject>()) continue;
                Transform it = p.It;
                Back(it);
                return it.gameObject;
            }
            return null;
        }

        private static void Still(Part p)
        {
            if (p.Ship) return;
            p.It.GetComponentsInChildren(false, Found);
            foreach (Cloth cloth in Found)
            {
                if (!cloth.enabled) continue;
                cloth.enabled = false;
                (p.Cloths = p.Cloths ?? new List<Cloth>()).Add(cloth);
            }
            Found.Clear();
        }

        private static void Return(Part p)
        {
            if (!p.It) return;
            if (!p.It.parent && _world) p.It.SetParent(_world, false);
            if (p.Cloths == null) return;
            foreach (Cloth cloth in p.Cloths)
                if (cloth) cloth.enabled = true;
            p.Cloths = null;
        }

        internal static void Clear()
        {
            foreach (Part p in Out) Return(p);
            Out.Clear();
            Next.Clear();
        }

        internal static void Shift(Vector3 by)
        {
            foreach (Part p in Out)
            {
                try { if (p.It && !p.It.parent) p.It.Translate(by, Space.World); }
                catch (Exception e) { Plugin.Log.LogError("Could not move an island with the world: " + e); }
            }
        }
    }
}
