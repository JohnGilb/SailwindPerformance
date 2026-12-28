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
            internal List<Renderer> Hidden;   // what it is drawn with, switched off while it is stowed
            internal List<LODGroup> Levels;
            internal List<Collider> Untouched;   // what it is touched and looked at by, switched off while nobody can
            internal bool Weighed;            // its weight has changed (ShipWeight)
            internal float Still;             // since when it has been lying still
            internal Vector3 At, BodyAt;
            internal Quaternion Turn, BodyTurn;
            internal Transform Parent, BodyParent;
        }

        private const float Near = 15f;
        private const float WakeNear = 12f;
        // The game lets the body of a thing further off than 800 m drift away from it.
        private const float Distant = 850f;
        // Longer than the 6 s the game treats a thing just put down as moving.
        private const float StillFor = 8f;
        // Every thing is looked at about this often (s).
        private const float Round = 0.25f;

        private static readonly List<Thing> Things = new List<Thing>();
        private static readonly Dictionary<ItemRigidbody, Thing> ByMover = new Dictionary<ItemRigidbody, Thing>();
        private static readonly Dictionary<Type, bool> Plain = new Dictionary<Type, bool>();
        private static readonly AccessTools.FieldRef<ItemRigidbody, float> DistanceTimer = AccessTools.FieldRefAccess<ItemRigidbody, float>("distanceCheckTimer");
        private static readonly AccessTools.FieldRef<ItemRigidbody, float> MovingTimer = AccessTools.FieldRefAccess<ItemRigidbody, float>("dynamicColTimer");
        private static readonly AccessTools.FieldRef<ItemRigidbody, MeshCollider> MeshOf = AccessTools.FieldRefAccess<ItemRigidbody, MeshCollider>("meshCol");
        private static readonly AccessTools.FieldRef<GoPointerButton, bool> LookedAt = AccessTools.FieldRefAccess<GoPointerButton, bool>("isLookedAt");
        private static readonly AccessTools.FieldRef<GoPointerButton, bool> Lit = AccessTools.FieldRefAccess<GoPointerButton, bool>("overrideEnableOutline");
        private static readonly AccessTools.FieldRef<GoPointerButton, float> Flash = AccessTools.FieldRefAccess<GoPointerButton, float>("flashOutlineTimer");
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
            // An opened crate shows what is in it.
            harmony.Patch(AccessTools.Method(typeof(CrateInventoryButton), "ShowItem"), new HarmonyMethod(typeof(RestingItems), nameof(Withdrawn)) { priority = Priority.First });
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
            LookRound();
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

        private const int Turns = 5;
        private static int _turn;

        // Those within reach, a fifth of them each frame: anything done to one shows within a few.
        private static void Watch()
        {
            if (++_turn >= Turns) _turn = 0;
            for (int i = _turn; i < Things.Count; i += Turns)
            {
                Thing t = Things[i];
                if (!t.Resting || t.Deep) continue;
                ItemRigidbody mover = t.Mover;
                if (!t.Item || !mover) continue;
                if (t.ItemOff && (LookedAt(t.Item) || Flash(t.Item) > 0f || t.Item.enableRedOutline || Lit(t.Item))) Reach(t);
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
            float away = (item.position - eye).sqrMagnitude;
            bool distant = away > Distant * Distant;
            bool still = Lies(t, item, mover, crated, distant);
            if (t.Resting)
            {
                if (!still || crated != t.Crated || away < WakeNear * WakeNear && !Aboard(t)) Wake(t);
                else if (t.Deep && away < WakeNear * WakeNear) Reach(t);
                else if (!t.Deep && !crated && away > Near * Near && !IsLit(t)) Leave(t, distant);
                else if (t.Deep && !t.ItemOff && (distant || IsPlain(t.Item.GetType()))) Leave(t, distant);
                else if (t.Deep && t.ItemOff && !distant && !IsPlain(t.Item.GetType()))
                {
                    t.ItemOff = false;
                    t.Item.enabled = true;
                }
                else if (!t.Deep && !t.ItemOff && !LookedAt(t.Item) && !IsLit(t)) Quieten(t);
                if (t.Resting) Touch(t, item, away);
                return;
            }
            if (!still)
            {
                t.Still = Time.time;
                return;
            }
            if (Time.time - t.Still <= StillFor || !t.Mover.enabled) return;
            bool far = away > Near * Near;
            if (crated || Aboard(t)) Rest(t, far && !crated && !IsLit(t), crated, distant);
            else if (far && !IsLit(t)) Rest(t, true, false, distant);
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
        private static bool Lies(Thing t, Transform item, Transform mover, bool crated, bool distant)
        {
            if (crated)
            {
                t.Attached = t.Mover.attached;
                t.Nailed = t.Item.nailed;
                return t.Item.gameObject.activeInHierarchy && !IsRemoved(t);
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
            if (t.Item.held || t.Mover.inStove || t.Mover.disableCol || t.Mover.GetCurrentBox() || t.Mover.GetCurrentInventorySlot())
                return false;
            // The goods of a shop that is shut for the night are put away, but their bodies stay out and work on.
            if (t.Item.sold && !t.Item.gameObject.activeInHierarchy) return false;
            if (IsRemoved(t)) return false;
            if (!t.Item.sold)
                // On its shelf, and its body with it.
                return t.Body && t.Body.isKinematic && (distant || (item.position - mover.position).sqrMagnitude < 1e-4f);
            // Aboard a boat. Ashore the game may be about to remove it.
            return t.Item.currentActualBoat && t.Item.currentWalkCol && t.Body && (t.Item.nailed || t.Mover.attached || t.Body.IsSleeping() && !IsHeldFrozen(t));
        }

        // A frozen body says it sleeps. What froze it (Tamarack Island does so after a load, until its ground is there) lets go
        // through the mover, so a thing resting by then would hang in the air once what it stands on is taken away. Those with
        // a mesh the game itself freezes for good, once they have settled.
        private static bool IsHeldFrozen(Thing t) => t.Body.isKinematic && !(MeshOf(t.Mover) && MovingTimer(t.Mover) <= 0f);

        // Or about to be: its own script does it.
        private static bool IsRemoved(Thing t)
        {
            SaveablePrefab saved = t.Item.Getsaveable();
            return saved && saved.GetParentObject() < -1;
        }

        // A thing aboard is put in its place again each step, far from the origin, so it jitters a little against its boat.
        private static bool Close(Vector3 a, Vector3 b) => (a - b).sqrMagnitude < 1e-4f;
        private static bool Same(Vector3 a, Vector3 b) => (a - b).sqrMagnitude < 1e-8f;
        private static bool Same(Quaternion a, Quaternion b) => Mathf.Abs(Quaternion.Dot(a, b)) > 0.999999f;

        private static void Rest(Thing t, bool deep, bool crated, bool distant)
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
            else Hide(t);
            if (deep) Leave(t, distant);
            _resting++;
        }

        // Out of reach. An item that does something of its own (a clock, a lamp, food) goes on doing it, but for goods in a
        // shop hundreds of metres off.
        private static void Leave(Thing t, bool distant)
        {
            t.Deep = true;
            Quieten(t, distant && !t.Item.sold);
        }

        // Its own script has nothing to do until it is looked at, which Watch sees the same frame.
        private static void Quieten(Thing t, bool any = false)
        {
            if (t.ItemOff || !t.Item.enabled || !any && !IsPlain(t.Item.GetType())) return;
            // One put away has yet to come to life, maybe for the first time.
            if (!t.Item.gameObject.activeInHierarchy) return;
            t.ItemOff = true;
            t.Item.enabled = false;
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
            Touchable(t);
            if (t.Crated) Show(t);
            Reach(t);
            t.Still = Time.time;
            _resting--;
            if (t.Mover) DistanceTimer(t.Mover) = 0f;   // how far off it is may have changed meanwhile
            for (int i = 0; i < t.Scripts.Length; i++)
                if (t.Off[i] && t.Scripts[i]) t.Scripts[i].enabled = true;
        }

        // What is in a crate is drawn for nobody, but Unity goes through it whenever the ship moves.
        private static void Hide(Thing t)
        {
            if (t.Hidden == null)
            {
                t.Hidden = new List<Renderer>();
                t.Levels = new List<LODGroup>();
            }
            t.Item.GetComponentsInChildren(false, t.Hidden);
            t.Item.GetComponentsInChildren(false, t.Levels);
            t.Hidden.RemoveAll(r => !r.enabled || r.gameObject.layer != 26);
            t.Levels.RemoveAll(l => !l.enabled);
            foreach (Renderer r in t.Hidden) r.enabled = false;
            foreach (LODGroup l in t.Levels) l.enabled = false;
        }

        private static void Show(Thing t)
        {
            if (t.Hidden == null) return;
            foreach (Renderer r in t.Hidden)
                if (r) r.enabled = true;
            foreach (LODGroup l in t.Levels)
                if (l) l.enabled = true;
            t.Hidden.Clear();
            t.Levels.Clear();
        }

        // ---- Every thing aboard has a collider that moves with the ship, for the player to look at and for a few places to
        // notice what is brought to them. At sea nobody does either to what lies out of reach or in a closed crate.

        private const float Untouched = 6f, TouchedAgain = 5f;   // m; the player reaches 1.8
        private const float AtSea = 1000f;
        private const float LookRoundEvery = 0.5f;
        private struct Hull { internal Vector3 At; internal float Reach; }
        // Where other boats would have a thing for theirs, seen from the ship.
        private static readonly List<Hull> Others = new List<Hull>();
        private static readonly List<Collider> Embark = new List<Collider>();
        private static Transform _ship;
        private static float _nextRound, _nextEmbark;
        private static bool _open;

        private static void LookRound()
        {
            Transform ship = GameState.currentBoat;
            float now = Time.unscaledTime;
            if (ship == _ship && now < _nextRound) return;
            _nextRound = now + LookRoundEvery;
            _ship = ship;
            bool open = ship && GameState.distanceToLand > AtSea;
            if (open)
            {
                if (now >= _nextEmbark)
                {
                    _nextEmbark = now + 5f;
                    Embark.Clear();
                    foreach (GameObject o in GameObject.FindGameObjectsWithTag("EmbarkCol"))
                    {
                        Collider c = o.GetComponent<Collider>();
                        if (c && !o.transform.IsChildOf(ship)) Embark.Add(c);
                    }
                }
                Others.Clear();
                foreach (Collider c in Embark)
                {
                    if (!c || !c.enabled) continue;
                    Bounds bounds = c.bounds;
                    Vector3 at = ship.InverseTransformPoint(bounds.center);
                    float reach = bounds.extents.magnitude + 5f;
                    if (at.magnitude < reach + 40f) Others.Add(new Hull { At = at, Reach = reach });
                }
            }
            if (_open && !open)
                foreach (Thing t in Things) Touchable(t);
            _open = open;
        }

        private static void Touch(Thing t, Transform item, float away)
        {
            bool off = t.Untouched != null && t.Untouched.Count > 0;
            bool may = _open && Aboard(t) && (t.Crated || away > (off ? TouchedAgain * TouchedAgain : Untouched * Untouched)) && !ByAnother(item.position);
            if (may == off) return;
            if (off) { Touchable(t); return; }
            if (t.Untouched == null) t.Untouched = new List<Collider>();
            t.Item.GetComponentsInChildren(false, t.Untouched);
            t.Untouched.RemoveAll(c => !c.enabled || !c.isTrigger);
            foreach (Collider c in t.Untouched) c.enabled = false;
        }

        private static bool ByAnother(Vector3 at)
        {
            if (Others.Count == 0) return false;
            at = _ship.InverseTransformPoint(at);
            foreach (Hull h in Others)
                if ((h.At - at).sqrMagnitude < h.Reach * h.Reach) return true;
            return false;
        }

        private static void Touchable(Thing t)
        {
            if (t.Untouched == null || t.Untouched.Count == 0) return;
            foreach (Collider c in t.Untouched)
                if (c) c.enabled = true;
            t.Untouched.Clear();
        }

        private static readonly string[] Loops = { "Update", "LateUpdate", "FixedUpdate", "ExtraLateUpdate", "ExtraFixedUpdate", "OnEnable", "OnDisable" };

        // The player model ends a drinking pose there, which only a held bottle has.
        private static bool NobodyAdds(MethodBase method)
        {
            Patches patches = Harmony.GetPatchInfo(method);
            if (patches != null)
                foreach (string owner in patches.Owners)
                    if (owner != "com.diamondminer99.playermodel") return false;
            return true;
        }

        private static bool IsPlain(Type type)
        {
            bool plain;
            if (Plain.TryGetValue(type, out plain)) return plain;
            plain = true;
            // These two only bring themselves back to the hand's distance after a bite or a sip.
            bool snack = (type == typeof(ShipItemFood) || type == typeof(ShipItemBottle)) && NobodyAdds(AccessTools.DeclaredMethod(type, "ExtraLateUpdate"));
            for (Type t = type; t != null && t != typeof(ShipItem); t = t.BaseType)
                foreach (string loop in Loops)
                    plain &= snack && loop == "ExtraLateUpdate" || t.GetMethod(loop, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly) == null;
            return Plain[type] = plain;
        }
    }
}
