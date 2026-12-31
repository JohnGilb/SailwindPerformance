using HarmonyLib;
using System;
using System.Collections.Generic;
using UnityEngine;

namespace SailwindPerformance
{
    /// <summary>
    /// The game keeps the whole world, over 100,000 objects, in one tree. Whenever anything in a tree moves, each part of
    /// Unity (drawing, particles, physics, menus) goes through that tree again, and a ship under way moves all the time. This
    /// takes the ships that are out sailing off the tree. When the game moves the world back under the player, they are
    /// moved along with it, in the same step.
    /// </summary>
    internal static class FreeShips
    {
        private const float LookEvery = 3f;
        // Mods put their ships and rigging together in the first moments of a game.
        private const float SettleFor = 12f;

        private static readonly List<Transform> Free = new List<Transform>();
        private static Transform _world;
        private static float _next, _playingSince;
        private static bool _installed;

        internal static List<Transform> Ships => Free;

        /// <summary>Called once every mod is there.</summary>
        internal static void Install(Harmony harmony)
        {
            // Older versions look for other ships only in the world's tree.
            if (AccessTools.TypeByName("SailwindVirtualCrew.VirtualCrewManager") != null && AccessTools.TypeByName("SailwindVirtualCrew.WorldRoots") == null)
            {
                Plugin.Log.LogInfo("Ships stay in the world's tree: this version of Virtual Crew would not find them.");
                return;
            }
            harmony.Patch(AccessTools.DeclaredMethod(typeof(FloatingOriginManager), "MoveOriginOcean", new[] { typeof(Vector3) }),
                postfix: new HarmonyMethod(typeof(FreeShips), nameof(Shifted)));
            harmony.Patch(AccessTools.DeclaredMethod(typeof(Anchor), "Awake"), postfix: new HarmonyMethod(typeof(FreeShips), nameof(Anchored)));
            // The Swan is placed by where the boat she is modelled on lies.
            Type swan = AccessTools.TypeByName("Swan.SwanPlugin");
            var model = swan != null ? AccessTools.DeclaredMethod(swan, "Template") : null;
            if (model != null) harmony.Patch(model, postfix: new HarmonyMethod(typeof(FreeShips), nameof(Model)));
            _installed = true;
            FarLand.Install(harmony);
        }

        /// <summary>In a physics step, when a ship is where physics has it and not drawn somewhere between two steps.</summary>
        internal static void FixedUpdate()
        {
            if (!_installed) return;
            Transform world = Refs.shiftingWorld;
            bool still = GameState.playing && !GameState.currentlyLoading && !GameState.justStarted && !GameState.recovering && !GameState.waitingForShift
                && !GameState.currentShipyard && world && AtOrigin(world);
            if (!GameState.playing || GameState.currentlyLoading || GameState.justStarted) _playingSince = Time.unscaledTime;
            FarLand.FixedUpdate(world, still ? Time.unscaledTime - _playingSince : 0f);
            if (Time.unscaledTime < _next) return;
            _next = Time.unscaledTime + LookEvery;
            if (_world != Refs.shiftingWorld)
            {
                Free.Clear();   // another game was loaded, and they went with the old world
                _world = Refs.shiftingWorld;
            }
            if (!_world) return;
            for (int i = Free.Count - 1; i >= 0; i--)
                if (!Free[i] || Free[i].parent) Free.RemoveAt(i);
            if (!Plugin.SeparateShips.Value)
            {
                Rejoin();
                return;
            }
            if (!still || Time.unscaledTime - _playingSince < SettleFor) return;
            for (int i = _world.childCount - 1; i >= 0; i--)
            {
                Transform t = _world.GetChild(i);
                if (!t.gameObject.activeSelf || !IsShip(t)) continue;
                t.SetParent(null, false);
                Free.Add(t);
            }
        }

        // They keep their places only if the world lies exactly at the origin.
        private static bool AtOrigin(Transform world) => world.position == Vector3.zero && world.rotation == Quaternion.identity && world.lossyScale == Vector3.one && !world.parent;

        // The player's ships and those for sale. The game's and Economy Overhaul's traders are looked for in the tree, and the
        // Swan sets her boats down beside herself.
        private static bool IsShip(Transform t)
        {
            if (!t.GetComponent<BoatRefs>() || t.GetComponent<NPCBoatController>()) return false;
            var sale = t.GetComponent<PurchasableBoat>();
            return sale && !sale.isHouse && t.name.IndexOf("swan", StringComparison.OrdinalIgnoreCase) < 0;
        }

        internal static void Clear()
        {
            FarLand.Clear();
            Rejoin();
        }

        private static void Rejoin()
        {
            foreach (Transform t in Free)
                if (t && !t.parent && _world) t.SetParent(_world, false);
            Free.Clear();
        }

        // The game moves the sea's origin just before it moves all that is in the tree by the same amount the other way.
        private static void Shifted(Vector3 __0)
        {
            FarLand.Shift(-__0);
            foreach (Transform t in Free)
            {
                try { if (t && !t.parent) t.Translate(-__0, Space.World); }
                catch (Exception e) { Plugin.Log.LogError("Could not move a ship with the world: " + e); }
            }
        }

        // An anchor is put beside its ship; it is to move with the world.
        private static void Anchored(Anchor __instance)
        {
            if (!__instance.transform.parent && _world) __instance.transform.SetParent(_world, true);
        }

        private static void Model(object __instance, ref GameObject __result)
        {
            if (__result) return;
            var name = Traverse.Create(__instance).Field("TemplateName").Property("Value").GetValue<string>();
            if (string.IsNullOrEmpty(name)) return;
            foreach (Transform t in Free)
                if (t && t.name.StartsWith(name) && t.GetComponent<SaveableObject>()) __result = t.gameObject;
            if (!__result) __result = FarLand.Named(name);
        }
    }
}
