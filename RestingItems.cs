using cakeslice;
using Crest;
using HarmonyLib;
using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace SailwindPerformance
{
    /// <summary>
    /// Every thing on a shop's shelves and every crate in a hold runs five scripts, over and over, to find out that it has
    /// not moved. Those out of reach that are lying still rest instead, and wake as soon as the player comes near, they
    /// move, or anything is done to them. What is stowed aboard the player's ship rests within reach as well, but can still be
    /// looked at and picked up; whether it has moved is asked every frame then.
    /// </summary>
    internal static class RestingItems
    {
        internal sealed class Thing
        {
            internal ShipItem Item;
            internal ItemRigidbody Mover;
            internal Rigidbody Body;
            internal Outline Outline;
            internal Behaviour[] Scripts;     // switched off while it rests
            internal bool[] Off;
            internal bool ItemOff;
            internal bool Resting, Sold, Nailed, Attached;
            internal bool Deep;               // its own script rests as well, so it cannot be looked at
            internal bool Crated;             // out of the world in a crate, which moves it
            internal bool Weighed;            // its weight has changed (ShipWeight)
            internal float Still;             // since when it has been lying still
            internal Vector3 At, BodyAt;
            internal Quaternion Turn, BodyTurn;
            internal Transform Parent, BodyParent;
        }

        private const float Near = 15f;
        private const float WakeNear = 12f;
        // Longer than the 6 s the game treats a thing just put down as moving.
        private const float StillFor = 8f;
        // Every thing is looked at about this often (s).
        private const float Round = 0.25f;

        private static readonly List<Thing> Things = new List<Thing>();
        private static readonly Dictionary<ItemRigidbody, Thing> ByMover = new Dictionary<ItemRigidbody, Thing>();
        private static readonly Dictionary<Type, bool> Plain = new Dictionary<Type, bool>();
        private static readonly AccessTools.FieldRef<ItemRigidbody, float> DistanceTimer = AccessTools.FieldRefAccess<ItemRigidbody, float>("distanceCheckTimer");
        private static int _next, _resting;
        private static float _due;

        internal static int Count => Things.Count;
        internal static int Resting => _resting;

        internal static Thing Find(ItemRigidbody mover)
        {
            Thing thing;
            return ByMover.TryGetValue(mover, out thing) ? thing : null;
        }

        internal static void Install(Harmony harmony)
        {
            harmony.Patch(AccessTools.Method(typeof(ItemRigidbody), "Start"), postfix: new HarmonyMethod(typeof(RestingItems), nameof(Started)));
            var wake = new HarmonyMethod(typeof(RestingItems), nameof(WakeMover)) { priority = Priority.First };
            foreach (string name in new[] { "EnterInventorySlot", "ExitInventorySlot", "EnterBox", "ExitBox", "EnterBoat", "ExitBoat", "ResetPos" })
                harmony.Patch(AccessTools.Method(typeof(ItemRigidbody), name), wake);
            harmony.Patch(AccessTools.Method(typeof(ItemRigidbody), "ForceRigidbodyToWalkCol"), new HarmonyMethod(typeof(RestingItems), nameof(Forced)) { priority = Priority.First });
            harmony.Patch(AccessTools.Method(typeof(CrateInventory), "WithdrawItem"), new HarmonyMethod(typeof(RestingItems), nameof(Withdrawn)) { priority = Priority.First });
            var wakeItem = new HarmonyMethod(typeof(RestingItems), nameof(WakeItem)) { priority = Priority.First };
            foreach (string name in new[] { "Sell", "OnPickup", "OnDrop", "DestroyItem" })
                harmony.Patch(AccessTools.Method(typeof(ShipItem), name), wakeItem);
            // After sleep the outline camera comes back on, which lights up everything there is. Each thing's own script puts
            // its outline out again, so none may be resting then.
            harmony.Patch(AccessTools.Method(typeof(OutlineEffect), "OnEnable"), postfix: new HarmonyMethod(typeof(RestingItems), nameof(Clear)));
            if (Plugin.Generation < 2) return;
            // Hot reloaded: those already in the world have started. One without a body has not yet.
            foreach (ItemRigidbody mover in Resources.FindObjectsOfTypeAll<ItemRigidbody>())
                if (mover.gameObject.scene.IsValid() && mover.GetBody()) Started(mover);
        }

        internal static void Clear()
        {
            foreach (Thing t in Things) Wake(t);
        }

        private static void Started(ItemRigidbody __instance)
        {
            ShipItem item = __instance.GetShipItem();
            if (!item || ByMover.ContainsKey(__instance)) return;
            var thing = new Thing { Item = item, Mover = __instance, Body = __instance.GetBody(), Still = Time.time };
            ByMover[__instance] = thing;
            Things.Add(thing);
        }

        private static void WakeMover(ItemRigidbody __instance)
        {
            Thing thing;
            if (_resting > 0 && ByMover.TryGetValue(__instance, out thing) && thing.Resting) Wake(thing);
        }

        // A crate puts what is in it in its place each frame, which is no reason to wake it.
        private static void Forced(ItemRigidbody __instance)
        {
            Thing thing;
            if (_resting > 0 && ByMover.TryGetValue(__instance, out thing) && thing.Resting && !thing.Crated) Wake(thing);
        }

        private static void Withdrawn(ShipItem item)
        {
            if (item) WakeItem(item);
        }

        private static void WakeItem(ShipItem __instance)
        {
            if (_resting > 0 && __instance.itemRigidbodyC) WakeMover(__instance.itemRigidbodyC);
        }

        private static bool Quiet() => GameState.playing && !GameState.justStarted && !GameState.currentlyLoading && !GameState.recovering
            && !GameState.sleeping && !GameState.inBed && !GameState.currentShipyard;

        internal static void Update()
        {
            if (Things.Count == 0) return;
            if (!Plugin.RestItems.Value || !Quiet())
            {
                if (_resting > 0) Clear();
                return;
            }
            Camera camera = Camera.main;
            if (!camera) return;
            Vector3 eye = camera.transform.position;
            if (_resting > 0) Watch();
            _due += Things.Count * Mathf.Min(Time.unscaledDeltaTime / Round, 1f);
            for (; _due >= 1f && Things.Count > 0; _due -= 1f)
            {
                if (_next >= Things.Count) _next = 0;
                Thing t = Things[_next];
                if (!t.Item || !t.Mover)
                {
                    if (t.Resting) _resting--;
                    ByMover.Remove(t.Mover);
                    Things[_next] = Things[Things.Count - 1];
                    Things.RemoveAt(Things.Count - 1);
                    continue;
                }
                Look(t, eye);
                _next++;
            }
        }

        // Those within reach: anything done to one shows the same frame.
        private static void Watch()
        {
            foreach (Thing t in Things)
            {
                if (!t.Resting || t.Deep) continue;
                ItemRigidbody mover = t.Mover;
                if (!t.Item || !mover) continue;
                if (t.Item.held || t.Item.nailed != t.Nailed || mover.attached != t.Attached || mover.inStove != t.Crated || mover.disableCol != t.Crated)
                {
                    Wake(t);
                    continue;
                }
                if (t.Crated) continue;
                Transform at = mover.transform;
                if (!at.hasChanged) continue;
                // Also said when the whole world was shifted.
                at.hasChanged = false;
                if (at.parent != t.BodyParent || !Same(at.localPosition, t.BodyAt) || !Same(at.localRotation, t.BodyTurn)) Wake(t);
            }
        }

        private static void Look(Thing t, Vector3 eye)
        {
            Transform item = t.Item.transform, mover = t.Mover.transform;
            bool crated = IsCrated(t);
            bool still = Lies(t, item, mover, crated);
            float away = (item.position - eye).sqrMagnitude;
            if (t.Resting)
            {
                if (!still || crated != t.Crated || away < WakeNear * WakeNear && !Aboard(t)) Wake(t);
                else if (t.Deep && away < WakeNear * WakeNear) Reach(t);
                else if (!t.Deep && !crated && away > Near * Near && !IsLit(t)) Leave(t);
                return;
            }
            if (!still)
            {
                t.Still = Time.time;
                return;
            }
            if (Time.time - t.Still <= StillFor || !t.Mover.enabled) return;
            bool far = away > Near * Near;
            if (crated || Aboard(t)) Rest(t, far && !crated && !IsLit(t), crated);
            else if (far && !IsLit(t)) Rest(t, true, false);
        }

        private static bool Aboard(Thing t) => t.Item.sold && t.Item.currentActualBoat && t.Item.currentActualBoat == GameState.currentBoat;

        // As CrateInventory.InsertItem leaves it. Its mover has nothing to do then, wherever the crate goes.
        private static bool IsCrated(Thing t) =>
            t.Mover.inStove && t.Mover.disableCol && t.Mover.attached && t.Item.gameObject.layer == 26 && !t.Item.held && t.Item.sold
            && t.Item.currentActualBoat && !t.Mover.GetCurrentInventorySlot() && !t.Mover.GetCurrentBox();

        // Its outline would stay on while it rests.
        private static bool IsLit(Thing t)
        {
            if (!t.Outline) t.Outline = t.Item.GetComponent<Outline>();
            return t.Outline && t.Outline.enabled;
        }

        // Lying still: nobody holds it, it is not in a slot, a crate or a stove, its body sleeps, and neither it nor its body
        // has moved against what it lies on.
        private static bool Lies(Thing t, Transform item, Transform mover, bool crated)
        {
            if (crated)
            {
                t.Attached = t.Mover.attached;
                t.Nailed = t.Item.nailed;
                return t.Item.gameObject.activeInHierarchy;
            }
            Vector3 at = item.localPosition, bodyAt = mover.localPosition;
            Quaternion turn = item.localRotation, bodyTurn = mover.localRotation;
            Transform parent = item.parent, bodyParent = mover.parent;
            bool same = parent == t.Parent && bodyParent == t.BodyParent && t.Sold == t.Item.sold && t.Nailed == t.Item.nailed && t.Attached == t.Mover.attached
                && Close(at, t.At) && Same(bodyAt, t.BodyAt) && Same(turn, t.Turn) && Same(bodyTurn, t.BodyTurn);
            if (!same)
            {
                t.Parent = parent;
                t.BodyParent = bodyParent;
                t.At = at;
                t.BodyAt = bodyAt;
                t.Turn = turn;
                t.BodyTurn = bodyTurn;
                t.Sold = t.Item.sold;
                t.Nailed = t.Item.nailed;
                t.Attached = t.Mover.attached;
                return false;
            }
            if (t.Item.held || t.Mover.inStove || t.Mover.disableCol || t.Mover.GetCurrentBox() || t.Mover.GetCurrentInventorySlot() || !t.Item.gameObject.activeInHierarchy)
                return false;
            SaveablePrefab saved = t.Item.Getsaveable();
            if (saved && saved.GetParentObject() < -1) return false;   // about to be removed
            if (!t.Item.sold)
                // On its shelf, and its body with it.
                return t.Body && t.Body.isKinematic && (item.position - mover.position).sqrMagnitude < 1e-4f;
            // Aboard a boat. Ashore the game may be about to remove it.
            return t.Item.currentActualBoat && t.Item.currentWalkCol && t.Body && (t.Item.nailed || t.Mover.attached || t.Body.IsSleeping());
        }

        // A thing aboard is put in its place again each step, far from the origin, so it jitters a little against its boat.
        private static bool Close(Vector3 a, Vector3 b) => (a - b).sqrMagnitude < 1e-4f;
        private static bool Same(Vector3 a, Vector3 b) => (a - b).sqrMagnitude < 1e-8f;
        private static bool Same(Quaternion a, Quaternion b) => Mathf.Abs(Quaternion.Dot(a, b)) > 0.999999f;

        private static void Rest(Thing t, bool deep, bool crated)
        {
            if (t.Scripts == null)
            {
                var scripts = new List<Behaviour> { t.Mover };
                scripts.Add(t.Mover.GetComponent<PickupableItemCollisionChecker>());
                scripts.Add(t.Mover.GetComponent<SimpleFloatingObject>());
                scripts.RemoveAll(s => !s);
                t.Scripts = scripts.ToArray();
                t.Off = new bool[t.Scripts.Length];
            }
            for (int i = 0; i < t.Scripts.Length; i++)
            {
                t.Off[i] = t.Scripts[i] && t.Scripts[i].enabled;
                if (t.Off[i]) t.Scripts[i].enabled = false;
            }
            t.Resting = true;
            t.Crated = crated;
            t.Deep = false;
            if (!crated) t.Mover.transform.hasChanged = false;
            if (deep) Leave(t);
            _resting++;
        }

        // Out of reach. An item that does something of its own (a clock, a lamp, food) goes on doing it.
        private static void Leave(Thing t)
        {
            t.Deep = true;
            t.ItemOff = t.Item.enabled && IsPlain(t.Item.GetType());
            if (t.ItemOff) t.Item.enabled = false;
        }

        private static void Reach(Thing t)
        {
            t.Deep = false;
            if (t.ItemOff && t.Item) t.Item.enabled = true;
            t.ItemOff = false;
        }

        private static void Wake(Thing t)
        {
            if (!t.Resting) return;
            t.Resting = false;
            Reach(t);
            t.Still = Time.time;
            _resting--;
            if (t.Mover) DistanceTimer(t.Mover) = 0f;   // how far off it is may have changed meanwhile
            for (int i = 0; i < t.Scripts.Length; i++)
                if (t.Off[i] && t.Scripts[i]) t.Scripts[i].enabled = true;
        }

        private static readonly string[] Loops = { "Update", "LateUpdate", "FixedUpdate", "ExtraLateUpdate", "ExtraFixedUpdate", "OnEnable", "OnDisable" };

        private static bool IsPlain(Type type)
        {
            bool plain;
            if (Plain.TryGetValue(type, out plain)) return plain;
            plain = true;
            for (Type t = type; t != null && t != typeof(ShipItem); t = t.BaseType)
                foreach (string loop in Loops)
                    plain &= t.GetMethod(loop, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly) == null;
            return Plain[type] = plain;
        }
    }
}
