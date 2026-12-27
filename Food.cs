using HarmonyLib;
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using UnityEngine;

namespace SailwindPerformance
{
    /// <summary>
    /// The game dries and spoils each piece of food by a frame's worth in every frame, and writes its name anew, crated or not.
    /// Food left to itself has that done once a second here, with all the game time that went by since. What is on a stove,
    /// still warm, in water, in hand or looked at runs as before. The game's own code and HooksHangMore's do the sums: only
    /// the time they are told changes.
    /// </summary>
    internal static class Food
    {
        private sealed class Piece
        {
            public FoodState State;
            public ShipItemFood Item;
            public CookableFood Cook;   // null for a kind of its own: that one is left alone
            public bool Resting;
            public int Next;
            public double Seen;         // the game time it is up to
        }

        private const int Every = 60;   // frames

        private static readonly List<Piece> Pieces = new List<Piece>();
        private static AccessTools.FieldRef<FoodState, ShipItemFood> _item;
        private static AccessTools.FieldRef<FoodState, CookableFood> _cook;
        private static AccessTools.FieldRef<CookableFood, StoveCookTrigger> _stove;
        private static AccessTools.FieldRef<CookableFood, float> _heat;
        private static Action<CookableFood> _update;
        private static bool _ready;
        private static int _replaced;
        private static double _clock;           // game time gone by, as food counts it
        private static float _elapsed = -1f;    // seconds handed to the piece whose turn it is

        internal static int RestingCount
        {
            get { int n = 0; foreach (Piece p in Pieces) if (p.Resting) n++; return n; }
        }

        /// <summary>Called once every mod is there.</summary>
        internal static void Install(Harmony harmony)
        {
            MethodInfo update = AccessTools.DeclaredMethod(typeof(FoodState), "Update");
            MethodInfo cook = AccessTools.DeclaredMethod(typeof(CookableFood), "Update");
            MethodInfo hang = null;
            // A mod we do not know may count on running every frame.
            string stranger = Stranger(update, ref hang) ?? Stranger(cook, ref hang);
            if (stranger != null)
            {
                Plugin.Log.LogInfo("Food runs every frame: " + stranger + " adds to it.");
                return;
            }
            _item = AccessTools.FieldRefAccess<FoodState, ShipItemFood>("food");
            _cook = AccessTools.FieldRefAccess<FoodState, CookableFood>("cookable");
            _stove = AccessTools.FieldRefAccess<CookableFood, StoveCookTrigger>("currentTrigger");
            _heat = AccessTools.FieldRefAccess<CookableFood, float>("currentHeat");
            _update = (Action<CookableFood>)Delegate.CreateDelegate(typeof(Action<CookableFood>), cook);

            var time = new HarmonyMethod(typeof(Food), nameof(GivenTime));
            if (hang != null) Retime(harmony, hang, time);
            Retime(harmony, update, time);
            harmony.Patch(AccessTools.DeclaredMethod(typeof(FoodState), "Awake"), postfix: new HarmonyMethod(typeof(Food), nameof(Made)));
            harmony.Patch(AccessTools.DeclaredMethod(typeof(CookableFood), "InsertIntoCookTrigger"), new HarmonyMethod(typeof(Food), nameof(OnStove)));
            foreach (FoodState state in UnityEngine.Object.FindObjectsOfType<FoodState>()) Made(state);
            _ready = true;
        }

        private static string Stranger(MethodInfo method, ref MethodInfo hang)
        {
            Patches patches = Harmony.GetPatchInfo(method);
            if (patches == null) return null;
            foreach (Patch p in patches.Prefixes) return p.owner;
            foreach (Patch p in patches.Finalizers) return p.owner;
            foreach (Patch p in patches.Postfixes)
            {
                if (p.PatchMethod.Name != "HangDry" || p.owner != "com.raddude.hookshangmore") return p.owner;
                hang = p.PatchMethod;
            }
            return null;
        }

        private static void Retime(Harmony harmony, MethodInfo method, HarmonyMethod time)
        {
            _replaced = 0;
            harmony.Patch(method, transpiler: time);
            if (_replaced == 0) throw new MissingMethodException(method.DeclaringType.Name + "." + method.Name + " no longer reads the time");
        }

        private static IEnumerable<CodeInstruction> GivenTime(IEnumerable<CodeInstruction> code)
        {
            MethodInfo real = AccessTools.PropertyGetter(typeof(Time), nameof(Time.deltaTime));
            foreach (CodeInstruction c in code)
            {
                if (c.opcode == OpCodes.Call && Equals(c.operand, real))
                {
                    c.operand = AccessTools.Method(typeof(Food), nameof(Elapsed));
                    _replaced++;
                }
                yield return c;
            }
        }

        private static float Elapsed() => _elapsed >= 0f ? _elapsed : Time.deltaTime;

        private static void Made(FoodState __instance)
        {
            ShipItemFood item = _item(__instance);
            CookableFood cook = _cook(__instance);
            if (!item || !cook) return;
            Pieces.Add(new Piece
            {
                State = __instance,
                Item = item,
                Cook = cook.GetType() == typeof(CookableFood) ? cook : null,
                Next = Time.frameCount + 2 + Pieces.Count % Every,
                Seen = _clock
            });
        }

        // The stove holds the food in place from the food's own LateUpdate.
        private static void OnStove(CookableFood __instance)
        {
            if (!__instance.enabled) __instance.enabled = true;
        }

        internal static void Clear()
        {
            foreach (Piece p in Pieces) Wake(p);
            Pieces.Clear();
            _ready = false;
        }

        private static void Wake(Piece p)
        {
            if (!p.Resting) return;
            p.Resting = false;
            if (p.State) p.State.enabled = true;
            if (p.Cook) p.Cook.enabled = true;
        }

        private static bool Busy(Piece p)
        {
            CookableFood cook = p.Cook;
            return p.State.inWater || p.Item.IsLookedAt() || (object)p.Item.held != null ||
                (object)cook != null && (_heat(cook) > 0f || (object)_stove(cook) != null);
        }

        internal static void Update()
        {
            if (!_ready) return;
            Sun sun = Sun.sun;
            float speed = sun ? sun.timescale : 0f;
            if (speed > 0f) _clock += (double)Time.deltaTime * speed;
            bool on = Plugin.RestFood.Value;
            int frame = Time.frameCount;
            // A quarter of it each frame.
            for (int i = Pieces.Count - 1 - (frame & 3); i >= 0; i -= 4)
            {
                Piece p = Pieces[i];
                bool busy = !on || Busy(p);
                if (!busy && frame < p.Next) continue;
                if (busy && !p.Resting)
                {
                    p.Seen = _clock;
                    if (frame < p.Next) continue;
                }
                p.Next = frame + Every;
                if (!p.State)
                {
                    int last = Pieces.Count - 1;
                    Pieces[i] = Pieces[last];
                    Pieces.RemoveAt(last);
                    continue;
                }
                if (p.Resting && speed > 0f && p.State.gameObject.activeInHierarchy) Turn(p, speed);
                p.Seen = _clock;
                if (busy) Wake(p);
                else if (!p.Resting)
                {
                    p.Resting = true;
                    p.State.enabled = false;
                    if (p.Cook) p.Cook.enabled = false;
                }
                else if (p.State.enabled) p.State.enabled = false;
            }
        }

        private static void Turn(Piece p, float speed)
        {
            _elapsed = (float)((_clock - p.Seen) / speed);
            try
            {
                p.State.Update();
                if (p.Cook) _update(p.Cook);
            }
            catch (Exception e)
            {
                Plugin.Log.LogError("Food " + p.State.name + ": " + e);
            }
            finally { _elapsed = -1f; }
        }
    }
}
