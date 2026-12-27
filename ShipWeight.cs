using HarmonyLib;
using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace SailwindPerformance
{
    /// <summary>
    /// The game weighs the player's ship anew at every physics step, asking each thing aboard for its weight and place.
    /// This asks only those that are not resting (<see cref="RestingItems"/>), plus a few of the others in turn, and adds
    /// up what it knows of the rest in the game's own order, so the result is the same.
    /// </summary>
    internal static class ShipWeight
    {
        private sealed class Part
        {
            internal ItemRigidbody Mover;
            internal RestingItems.Thing Thing;
            internal float Mass;
            internal Vector3 Lean;            // its share in where the weight lies
            internal bool Known;
        }

        private sealed class Ship
        {
            internal readonly List<Part> Parts = new List<Part>();
            internal readonly List<float> Fittings = new List<float>();   // the ship's own parts and their sails
            internal float FittingsUntil;
            internal int Next;
            internal BoatKeel Keel;
            internal Rigidbody Body;
        }

        // How many resting things are weighed again at each step, for any changed behind the game's back.
        private const int Checked = 12;
        private const float FittingsEvery = 0.5f;

        private static readonly Dictionary<BoatMass, Ship> Ships = new Dictionary<BoatMass, Ship>();
        private static readonly AccessTools.FieldRef<BoatMass, List<ItemRigidbody>> Aboard = AccessTools.FieldRefAccess<BoatMass, List<ItemRigidbody>>("itemsOnBoat");
        private static readonly AccessTools.FieldRef<BoatMass, float> SelfMass = AccessTools.FieldRefAccess<BoatMass, float>("selfMass");
        private static readonly AccessTools.FieldRef<BoatMass, float> PartsMass = AccessTools.FieldRefAccess<BoatMass, float>("partsMass");
        private static readonly AccessTools.FieldRef<BoatMass, BoatCustomParts> CustomParts = AccessTools.FieldRefAccess<BoatMass, BoatCustomParts>("parts");
        private static Func<BoatMass, Sail, float> _sailMass;
        private static bool _othersChecked, _others;

        internal static void Install(Harmony harmony)
        {
            // Asked through the game's own method, so a mod that changes it is heard.
            _sailMass = (Func<BoatMass, Sail, float>)Delegate.CreateDelegate(typeof(Func<BoatMass, Sail, float>), AccessTools.Method(typeof(BoatMass), "GetSailMass"));
            harmony.Patch(AccessTools.Method(typeof(BoatMass), "UpdateMass"), new HarmonyMethod(typeof(ShipWeight), nameof(Before)) { priority = Priority.Last });
            harmony.Patch(AccessTools.Method(typeof(ItemRigidbody), "UpdateMass"), postfix: new HarmonyMethod(typeof(ShipWeight), nameof(Weighed)));
        }

        internal static void Clear() => Ships.Clear();

        // A mod that adds to the result still does; one that changes the sum itself would be left out, so then the game's way stays.
        private static bool PatchedByOthers()
        {
            if (_othersChecked) return _others;
            _othersChecked = true;
            Patches patches = Harmony.GetPatchInfo(AccessTools.Method(typeof(BoatMass), "UpdateMass"));
            foreach (Patch patch in patches.Prefixes) _others |= patch.owner != Plugin.PLUGIN_ID;
            _others |= patches.Transpilers.Count > 0 || patches.ILManipulators.Count > 0;
            if (_others) Plugin.Log.LogInfo("Another mod changes how ships are weighed; leaving that to the game.");
            return _others;
        }

        private static void Weighed(ItemRigidbody __instance)
        {
            RestingItems.Thing thing = RestingItems.Find(__instance);
            if (thing != null) thing.Weighed = true;
        }

        private static bool Before(BoatMass __instance)
        {
            if (!Plugin.RunningWeight.Value || PatchedByOthers()) return true;
            Ship ship;
            if (!Ships.TryGetValue(__instance, out ship))
            {
                if (Ships.Count > 20) Ships.Clear();   // from saves loaded before
                Ships[__instance] = ship = new Ship { Keel = __instance.GetComponent<BoatKeel>(), Body = __instance.GetComponent<Rigidbody>() };
            }
            if (!ship.Keel || !ship.Body) return true;

            List<ItemRigidbody> aboard = Aboard(__instance);
            List<Part> parts = ship.Parts;
            while (parts.Count < aboard.Count) parts.Add(new Part());
            if (parts.Count > aboard.Count) parts.RemoveRange(aboard.Count, parts.Count - aboard.Count);

            float self = SelfMass(__instance), leverage = __instance.leverageMult;
            float mass = self + PartsMass(__instance);
            Vector3 lean = Vector3.zero;
            Quaternion turn = Quaternion.Euler(0f, -90f, 0f);
            Transform boat = GameState.currentBoat;
            bool on = boat && boat.parent == __instance.transform;
            Vector3 captain = on ? Refs.observerMirror.transform.localPosition : Vector3.zero;

            int count = parts.Count;
            if (ship.Next >= count) ship.Next = 0;
            int from = ship.Next, to = from + Checked;
            ship.Next = to;
            for (int i = 0; i < count; i++)
            {
                Part part = parts[i];
                ItemRigidbody mover = aboard[i];
                if (!ReferenceEquals(part.Mover, mover))
                {
                    part.Mover = mover;
                    part.Thing = null;
                    part.Known = false;
                }
                RestingItems.Thing thing = part.Thing;
                if (!part.Known || thing == null || !thing.Resting || thing.Weighed || i >= from && i < to)
                {
                    Rigidbody body = mover ? mover.GetBody() : null;
                    if (!body) return true;   // gone, or not started yet: the game sorts that out
                    if (thing == null) part.Thing = thing = RestingItems.Find(mover);
                    if (thing != null) thing.Weighed = false;
                    part.Known = true;
                    bool held = mover.GetShipItem().held;
                    if (mover.GetCurrentInventorySlot() || held && !on)
                    {
                        part.Mass = 0f;
                        part.Lean = Vector3.zero;
                    }
                    else
                    {
                        part.Mass = body.mass;
                        part.Lean = turn * (held ? captain : mover.transform.localPosition) * (part.Mass / self) * leverage;
                    }
                }
                mass += part.Mass;
                lean += part.Lean;
            }

            if (Time.time >= ship.FittingsUntil || GameState.currentShipyard || Time.time < ship.FittingsUntil - FittingsEvery)
            {
                ship.FittingsUntil = Time.time + FittingsEvery;
                WeighFittings(__instance, ship.Fittings);
            }
            foreach (float fitting in ship.Fittings) mass += fitting;
            if (on)
            {
                mass += 160f;
                lean += turn * captain * (160f / self) * leverage;
            }
            ship.Body.mass = mass;
            ship.Body.centerOfMass = ship.Keel.centerOfMass + lean;
            return false;
        }

        private static void WeighFittings(BoatMass boat, List<float> fittings)
        {
            fittings.Clear();
            BoatCustomParts custom = CustomParts(boat);
            if (!custom) return;
            foreach (BoatPart part in custom.availableParts)
            {
                BoatPartOption option = part.GetActiveOption();
                fittings.Add(option.mass);
                Mast mast = option.GetComponent<Mast>();
                if (!mast) continue;
                foreach (GameObject sail in mast.sails) fittings.Add(_sailMass(boat, sail.GetComponent<Sail>()));
            }
        }
    }
}
