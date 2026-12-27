using HarmonyLib;
using System.Collections.Generic;
using UnityEngine;

namespace SailwindPerformance
{
    /// <summary>
    /// An opened crate puts everything stowed in it where the crate is, every frame. An empty one rests until something is
    /// put in; in the others only what is out of its place is moved, which ashore is nothing.
    /// </summary>
    internal static class Crates
    {
        // How far (m, squared) a stowed thing, which cannot be seen, may be off. The world is so wide that a thing aboard a
        // moving ship is some 0.03 mm off by rounding alone; moving each one back for that keeps the physics busy.
        // Not a constant, so a test can set the old 1e-10.
        private static float _slack = 1e-6f;

        private static readonly List<CrateInventory> Empty = new List<CrateInventory>();
        private static int _next;
        private static bool _othersChecked, _others;

        internal static int RestingCount => Empty.Count;

        internal static void Install(Harmony harmony)
        {
            harmony.Patch(AccessTools.Method(typeof(CrateInventory), "LateUpdate"), new HarmonyMethod(typeof(Crates), nameof(Before)));
            harmony.Patch(AccessTools.Method(typeof(CrateInventory), "InsertItem"), new HarmonyMethod(typeof(Crates), nameof(Filled)) { priority = Priority.First });
        }

        internal static void Clear()
        {
            foreach (CrateInventory crate in Empty)
                if (crate) crate.enabled = true;
            Empty.Clear();
        }

        private static void Filled(CrateInventory __instance)
        {
            if (Empty.Remove(__instance)) __instance.enabled = true;
        }

        internal static void Update()
        {
            if (Empty.Count == 0) return;
            if (!Plugin.RestShops.Value)
            {
                Clear();
                return;
            }
            // One a frame, for anything put in behind the game's back.
            if (++_next >= Empty.Count) _next = 0;
            CrateInventory crate = Empty[_next];
            if (crate && crate.containedItems.Count == 0) return;
            if (crate) crate.enabled = true;
            Empty.RemoveAt(_next);
        }

        private static bool PatchedByOthers()
        {
            if (_othersChecked) return _others;
            _othersChecked = true;
            Patches late = Harmony.GetPatchInfo(AccessTools.Method(typeof(CrateInventory), "LateUpdate"));
            foreach (string owner in late.Owners) _others |= owner != Plugin.PLUGIN_ID;
            Patches force = Harmony.GetPatchInfo(AccessTools.Method(typeof(ItemRigidbody), "ForceRigidbodyToWalkCol"));
            if (force != null)
                foreach (string owner in force.Owners) _others |= owner != Plugin.PLUGIN_ID;
            _others |= Harmony.GetPatchInfo(AccessTools.Method(typeof(ItemRigidbody), "MoveRigidbodyToWalkCol")) != null;
            if (_others) Plugin.Log.LogInfo("Another mod changes how stowed things are moved; leaving crates to the game.");
            return _others;
        }

        private static bool Before(CrateInventory __instance)
        {
            if (!Plugin.RestShops.Value || PatchedByOthers()) return true;
            List<ShipItem> items = __instance.containedItems;
            if (items.Count == 0)
            {
                __instance.enabled = false;
                if (!Empty.Contains(__instance)) Empty.Add(__instance);
                return false;
            }
            CrateInventoryUI ui = CrateInventoryUI.instance;
            if (ui.showingUI && ui.currentCrate == __instance) return false;

            Transform self = __instance.transform;
            Vector3 at = self.position;
            Quaternion turn = self.rotation;
            Transform boat = null, hull = null;
            Vector3 aboardAt = at;
            Quaternion aboardTurn = turn;
            foreach (ShipItem item in items)
            {
                Transform thing = item.transform;
                if (!Same(thing.position, at, _slack) || !Same(thing.rotation, turn)) thing.SetPositionAndRotation(at, turn);
                if (!item.currentActualBoat) continue;
                ItemRigidbody mover = item.itemRigidbodyC;
                Rigidbody body = mover.GetBody();
                if (!body.isKinematic)
                {
                    mover.ForceRigidbodyToWalkCol();   // it has a speed to keep, as the game does
                    continue;
                }
                if (item.currentActualBoat != boat || item.currentWalkCol != hull)
                {
                    boat = item.currentActualBoat;
                    hull = item.currentWalkCol;
                    aboardAt = hull.TransformPoint(boat.InverseTransformPoint(at));
                    aboardTurn = hull.rotation * (Quaternion.Inverse(boat.rotation) * turn);
                }
                // Its stand-in lies in a copy of the hull that keeps still, so it only moves when the crate does aboard.
                Transform stand = mover.transform;
                if (!Same(stand.position, aboardAt, 1e-6f) || !Same(stand.rotation, aboardTurn)) stand.SetPositionAndRotation(aboardAt, aboardTurn);
            }
            return false;
        }

        private static bool Same(Vector3 a, Vector3 b, float square) => (a - b).sqrMagnitude < square;
        private static bool Same(Quaternion a, Quaternion b) => Mathf.Abs(Quaternion.Dot(a, b)) > 0.999999f;
    }
}
