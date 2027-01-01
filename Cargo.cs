using HarmonyLib;
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using UnityEngine;

namespace SailwindPerformance
{
    /// <summary>
    /// EconomyOverhaul works out how wet each piece of cargo is every two seconds, but keeps the clocks for it in every frame.
    /// Cargo lying still aboard has that done in every fourth frame, or eighth, the one in which the mod also looks whether the piece has
    /// moved, with the time of all four.
    /// </summary>
    internal static class Cargo
    {
        private const int Turns = 4;   // PoseEvery in EconomyOverhaul
        private const int Frames = 8;   // a piece whose own script is off is seen to once in this many

        private static AccessTools.FieldRef<object, bool> _settled;
        private static AccessTools.FieldRef<object, ShipItem> _item;
        private static AccessTools.FieldRef<object, int> _poseFrame;
        private static readonly float[] Scaled = new float[Frames], Real = new float[Frames];
        private static float _scaled, _real, _allScaled, _allReal;
        private static int _replaced;
        private static bool _whole;   // this piece is told the time of all its frames
        private static bool _ours;    // and it is one whose script is off

        // Those lying still, by the frame of four in which they are seen to; their own script is off.
        private sealed class Piece { internal MonoBehaviour Of; internal Action Run; internal int Half; }
        private static int _half;
        private static readonly List<Piece>[] Still = { new List<Piece>(), new List<Piece>(), new List<Piece>(), new List<Piece>() };
        private static MethodInfo _update;

        internal static int StillCount => Still[0].Count + Still[1].Count + Still[2].Count + Still[3].Count;

        /// <summary>Called once every mod is there.</summary>
        internal static void Install(Harmony harmony)
        {
            Type t = AccessTools.TypeByName("EconomyOverhaul.CargoCondition");
            if (t == null) return;
            // Since late 2026 EconomyOverhaul sees to all its cargo from one place, and spares it itself.
            if (AccessTools.DeclaredMethod(t, "LateUpdate") == null) return;
            FieldInfo every = AccessTools.DeclaredField(t, "PoseEvery");
            if (every == null || !every.IsLiteral || (int)every.GetRawConstantValue() != Turns) throw new MissingFieldException(t.Name, "PoseEvery");
            _settled = Field<bool>(t, "settled");
            _item = Field<ShipItem>(t, "item");
            _poseFrame = Field<int>(t, "poseFrame");
            MethodInfo update = AccessTools.DeclaredMethod(t, "LateUpdate") ?? throw new MissingMethodException(t.Name, "LateUpdate");
            _update = update;
            _replaced = 0;
            harmony.Patch(update, transpiler: new HarmonyMethod(typeof(Cargo), nameof(GivenTime)));
            if (_replaced != 4)
            {
                harmony.Unpatch(update, HarmonyPatchType.Transpiler, harmony.Id);
                throw new MissingMethodException("CargoCondition.LateUpdate reads the time " + _replaced + " times, not 4");
            }
            harmony.Patch(update, new HarmonyMethod(typeof(Cargo), nameof(Turn)));
            Plugin.Log.LogInfo("EconomyOverhaul: cargo lying still aboard takes turns.");
        }

        private static AccessTools.FieldRef<object, T> Field<T>(Type type, string name)
        {
            FieldInfo f = AccessTools.DeclaredField(type, name);
            if (f == null || f.IsStatic || f.FieldType != typeof(T)) throw new MissingFieldException(type.Name, name);
            return AccessTools.FieldRefAccess<object, T>(f);
        }

        private static IEnumerable<CodeInstruction> GivenTime(IEnumerable<CodeInstruction> code)
        {
            MethodInfo scaled = AccessTools.PropertyGetter(typeof(Time), nameof(Time.deltaTime));
            MethodInfo real = AccessTools.PropertyGetter(typeof(Time), nameof(Time.unscaledDeltaTime));
            foreach (CodeInstruction c in code)
            {
                bool s = c.opcode == OpCodes.Call && Equals(c.operand, scaled);
                if (s || c.opcode == OpCodes.Call && Equals(c.operand, real))
                {
                    c.operand = AccessTools.Method(typeof(Cargo), s ? nameof(ScaledTime) : nameof(RealTime));
                    _replaced++;
                }
                yield return c;
            }
        }

        private static float ScaledTime() => _whole ? _ours ? _allScaled : _scaled : Time.deltaTime;
        private static float RealTime() => _whole ? _ours ? _allReal : _real : Time.unscaledDeltaTime;

        internal static void Update()
        {
            if (_settled == null) return;
            int i = Time.frameCount % Frames;
            Scaled[i] = Time.deltaTime;
            Real[i] = Time.unscaledDeltaTime;
            _scaled = _real = _allScaled = _allReal = 0f;
            for (int back = 0; back < Frames; back++)
            {
                int at = (i + Frames - back) % Frames;
                _allScaled += Scaled[at];
                _allReal += Real[at];
                if (back >= Turns) continue;
                _scaled += Scaled[at];
                _real += Real[at];
            }
        }

        /// <summary>With the other scripts' LateUpdate, where the mod does it.</summary>
        internal static void LateUpdate()
        {
            if (_settled == null) return;
            int frame = Time.frameCount;
            for (int b = 0; b < Turns; b++)
            {
                List<Piece> pieces = Still[b];
                if (pieces.Count == 0 || Plugin.RestCargo.Value && (frame + b) % Turns != 0) continue;
                for (int i = pieces.Count - 1; i >= 0; i--)
                {
                    Piece p = pieces[i];
                    if (Plugin.RestCargo.Value && ((frame + b) / Turns & 1) != p.Half) continue;
                    if (p.Of && Plugin.RestCargo.Value && Lies(p.Of))
                    {
                        if (p.Of.enabled) p.Of.enabled = false;
                        if (!p.Of.gameObject.activeInHierarchy) continue;
                        try
                        {
                            _ours = true;
                            p.Run();
                            _ours = false;
                            continue;
                        }
                        catch (Exception e)
                        {
                            _ours = false;
                            Debug.LogException(e);   // as Unity would, and from now on it is Unity's again
                        }
                    }
                    if (p.Of) p.Of.enabled = true;
                    pieces[i] = pieces[pieces.Count - 1];
                    pieces.RemoveAt(pieces.Count - 1);
                }
            }
        }

        internal static void Clear()
        {
            foreach (List<Piece> pieces in Still)
            {
                foreach (Piece p in pieces)
                    if (p.Of) p.Of.enabled = true;
                pieces.Clear();
            }
        }

        private static bool Lies(object piece)
        {
            if (!_settled(piece)) return false;
            ShipItem item = _item(piece);
            return (object)item != null && (object)item.held == null && !item.IsLookedAt() && (object)item.currentActualBoat != null;
        }

        // Loose cargo (it samples the sea), what is being moved and what is looked at run as before.
        private static bool Turn(object __instance)
        {
            _whole = false;
            if (!Plugin.RestCargo.Value || !Lies(__instance)) return true;
            int turn = _poseFrame(__instance);
            _whole = (Time.frameCount + turn) % Turns == 0;
            var script = (MonoBehaviour)__instance;
            if (_whole && script.enabled)
            {
                script.enabled = false;
                Still[(turn % Turns + Turns) % Turns].Add(new Piece { Half = _half ^= 1, Of = script, Run = (Action)Delegate.CreateDelegate(typeof(Action), script, _update) });
            }
            return _whole;
        }
    }
}
