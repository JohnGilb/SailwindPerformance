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
    /// Cargo lying still aboard has that done in every fourth frame, the one in which the mod also looks whether the piece has
    /// moved, with the time of all four.
    /// </summary>
    internal static class Cargo
    {
        private const int Turns = 4;   // PoseEvery in EconomyOverhaul

        private static AccessTools.FieldRef<object, bool> _settled;
        private static AccessTools.FieldRef<object, ShipItem> _item;
        private static AccessTools.FieldRef<object, int> _poseFrame;
        private static readonly float[] Scaled = new float[Turns], Real = new float[Turns];
        private static float _scaled, _real;
        private static int _replaced;
        private static bool _whole;   // this piece is told the time of all its frames

        /// <summary>Called once every mod is there.</summary>
        internal static void Install(Harmony harmony)
        {
            Type t = AccessTools.TypeByName("EconomyOverhaul.CargoCondition");
            if (t == null) return;
            FieldInfo every = AccessTools.DeclaredField(t, "PoseEvery");
            if (every == null || !every.IsLiteral || (int)every.GetRawConstantValue() != Turns) throw new MissingFieldException(t.Name, "PoseEvery");
            _settled = Field<bool>(t, "settled");
            _item = Field<ShipItem>(t, "item");
            _poseFrame = Field<int>(t, "poseFrame");
            MethodInfo update = AccessTools.DeclaredMethod(t, "LateUpdate") ?? throw new MissingMethodException(t.Name, "LateUpdate");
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

        private static float ScaledTime() => _whole ? _scaled : Time.deltaTime;
        private static float RealTime() => _whole ? _real : Time.unscaledDeltaTime;

        internal static void Update()
        {
            if (_settled == null) return;
            int i = Time.frameCount % Turns;
            Scaled[i] = Time.deltaTime;
            Real[i] = Time.unscaledDeltaTime;
            _scaled = Scaled[0] + Scaled[1] + Scaled[2] + Scaled[3];
            _real = Real[0] + Real[1] + Real[2] + Real[3];
        }

        // Loose cargo (it samples the sea), what is being moved and what is looked at run as before.
        private static bool Turn(object __instance)
        {
            _whole = false;
            if (!_settled(__instance) || !Plugin.RestCargo.Value) return true;
            ShipItem item = _item(__instance);
            if ((object)item == null || (object)item.held != null || item.IsLookedAt() || (object)item.currentActualBoat == null) return true;
            return _whole = (Time.frameCount + _poseFrame(__instance)) % Turns == 0;
        }
    }
}
