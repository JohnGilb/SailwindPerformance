using cakeslice;
using HarmonyLib;
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using UnityEngine;

namespace SailwindPerformance
{
    /// <summary>
    /// Things that other mods look for over and over, among everything there is in the world or aboard, and that are known
    /// already or hardly ever change. Each mod is found by name; one that has changed is left alone.
    /// </summary>
    internal static class ModSearches
    {
        private static readonly AccessTools.FieldRef<GoPointerButton, GoPointer> Stuck = AccessTools.FieldRefAccess<GoPointerButton, GoPointer>("stickyClickedBy");
        private static readonly AccessTools.FieldRef<GoPointerButton, Outline> Line = AccessTools.FieldRefAccess<GoPointerButton, Outline>("outline");

        /// <summary>Called once every mod is there.</summary>
        internal static void Install(Harmony harmony)
        {
            MethodInfo m = Method("Dizzy.FirewoodBundle.FirewoodOutlinePatch", "Postfix", typeof(GoPointerButton));
            if (m != null) harmony.Patch(m, new HarmonyMethod(typeof(ModSearches), nameof(Bundle)));

            m = Method("CustomItemSpawner.CustomObjectProcessSaveablePatch", "Postfix", typeof(ShipItem));
            if (m != null) harmony.Patch(m, new HarmonyMethod(typeof(ModSearches), nameof(AnyCustom)));

        }

        /// <summary>Jobs done in every frame whose result hardly changes from one to the next.</summary>
        internal static void InstallTurns(Harmony harmony)
        {
            Type t = AccessTools.TypeByName("TobaccoPotAndCigar.Runtime.CigarBoxState");
            MethodInfo m = t != null ? AccessTools.DeclaredMethod(t, "ClearAt", new[] { typeof(float) }) : null;
            if (m != null && !m.IsStatic && m.ReturnType == typeof(bool))
                harmony.Patch(m, new HarmonyMethod(typeof(ModSearches), nameof(StillBlocked)), new HarmonyMethod(typeof(ModSearches), nameof(Blocked)));

            m = Plain("PerformanceTweaks.Runtime.HiddenRopePauser", "Update");
            if (m != null) harmony.Patch(m, new HarmonyMethod(typeof(ModSearches), nameof(EveryOther)));

            t = AccessTools.TypeByName("PerformanceTweaks.Runtime.RopeLod");
            m = t != null ? AccessTools.DeclaredMethod(t, "TryUpdate") : null;
            if (m != null && m.IsStatic && m.ReturnType == typeof(bool) && m.GetParameters().Length == 5 && m.GetParameters()[0].ParameterType == typeof(RopeEffect) && m.GetParameters()[2].ParameterType == typeof(ClothRope)
                && m.GetParameters()[3].ParameterType == typeof(float).MakeByRefType())
                harmony.Patch(m, new HarmonyMethod(typeof(ModSearches), nameof(StillRope)));

            m = Plain("RealisticSkies.PlanetPatch", "UpdatePlanetsPatch");
            if (m != null) harmony.Patch(m, new HarmonyMethod(typeof(ModSearches), nameof(Planets)));

            t = AccessTools.TypeByName("SailwindRadio.Physical.RadioNativeHooks");
            m = t != null ? AccessTools.DeclaredMethod(t, "IsHookEligible", new[] { typeof(Component) }) : null;
            if (m != null && m.IsStatic && m.ReturnType == typeof(bool))
                harmony.Patch(m, new HarmonyMethod(typeof(ModSearches), nameof(NoRadio)), new HarmonyMethod(typeof(ModSearches), nameof(NoRadioFound)));
            t = AccessTools.TypeByName("SailwindRadio.Physical.RadioVolumeKnob");
            m = t != null && typeof(GoPointerButton).IsAssignableFrom(t) ? AccessTools.DeclaredMethod(t, "ExtraLateUpdate", Type.EmptyTypes) : null;
            if (m != null && m.ReturnType == typeof(void)) harmony.Patch(m, new HarmonyMethod(typeof(ModSearches), nameof(Knob)));

            Type radio = AccessTools.TypeByName("SailwindRadio.Physical.RadioItemController"), plugin = AccessTools.TypeByName("SailwindRadio.Plugin");
            MethodInfo state = radio != null ? AccessTools.PropertyGetter(radio, "State") : null;
            FieldInfo powered = state != null ? AccessTools.DeclaredField(state.ReturnType, "Powered") : null;
            m = plugin != null ? AccessTools.DeclaredMethod(plugin, "TickPlayback") : null;
            if (m != null && m.ReturnType == typeof(void) && powered != null && powered.FieldType == typeof(bool) && typeof(Component).IsAssignableFrom(radio)
                && m.GetParameters().Length > 0 && m.GetParameters()[0].ParameterType == radio)
            {
                _radio = (Func<Component, object>)AccessTools.DeclaredMethod(typeof(ModSearches), nameof(Open)).MakeGenericMethod(radio, state.ReturnType).Invoke(null, new object[] { state });
                _powered = AccessTools.FieldRefAccess<bool>(state.ReturnType, "Powered");
                harmony.Patch(m, new HarmonyMethod(typeof(ModSearches), nameof(Playing)));
            }
        }

        private static MethodInfo Plain(string type, string name)
        {
            Type t = AccessTools.TypeByName(type);
            MethodInfo m = t != null ? AccessTools.DeclaredMethod(t, name, Type.EmptyTypes) : null;
            return m != null && m.IsStatic && m.ReturnType == typeof(void) ? m : null;
        }

        private static Func<Component, object> Open<T, TState>(MethodInfo getter) where T : Component where TState : class
        {
            var call = (Func<T, TState>)Delegate.CreateDelegate(typeof(Func<T, TState>), getter);
            return o => call((T)o);
        }

        // ---- The lid of a cigar box that something is in the way of tries again in every frame.
        private const float TryAgain = 0.25f;
        private struct Lid { internal float At, Until; }
        private static readonly Dictionary<int, Lid> Lids = new Dictionary<int, Lid>();

        private static bool StillBlocked(Component __instance, float __0, ref bool __result)
        {
            Lid lid;
            if (Lids.Count == 0 || !Plugin.RestCigarBoxes.Value || !Lids.TryGetValue(__instance.GetInstanceID(), out lid) || lid.At != __0 || Time.time >= lid.Until) return true;
            __result = false;
            return false;
        }

        private static void Blocked(Component __instance, float __0, bool __result, bool __runOriginal)
        {
            if (!__runOriginal) return;
            if (!__result) Lids[__instance.GetInstanceID()] = new Lid { At = __0, Until = Time.time + TryAgain };
            else if (Lids.Count > 0) Lids.Remove(__instance.GetInstanceID());
        }

        // ---- Performance Tweaks goes over all ropes to see which were drawn.
        private static bool EveryOther() => (Time.frameCount & 1) == 0 || !Plugin.RestRopePauser.Value;

        private const float RopeEvery = 0.025f;   // s

        private static bool StillRope(RopeEffect __0, ClothRope __2, ref float __3, ref bool __result)
        {
            if (!Plugin.RestRopePauser.Value || !StillRopes.MayWait(__2, RopeEvery)) return true;
            __3 -= Time.deltaTime;   // until the mod looks again how far off it is
            __result = true;
            return false;
        }

        // ---- Realistic Skies works out where the planets are, which move with the stars anyway.
        private static bool Planets() => (Time.frameCount & 7) == 0 || !Plugin.RestPlanets.Value;

        // ---- Sailwind Radio: whether an item that hangs is a radio on a hook that is taken; the text of each knob; and the sound of
        // radios that are off.
        private const float Fades = 2f;
        private static Func<Component, object> _radio;
        private static AccessTools.FieldRef<object, bool> _powered;
        private static readonly Dictionary<int, float> LastOn = new Dictionary<int, float>();

        private const float NoRadioFor = 0.2f;
        private static readonly Dictionary<int, float> NoRadios = new Dictionary<int, float>();

        private static bool NoRadio(Component __0, ref bool __result)
        {
            float until;
            if (!Plugin.RestRadios.Value || ReferenceEquals(__0, null) || !NoRadios.TryGetValue(__0.GetInstanceID(), out until) || Time.unscaledTime >= until) return true;
            __result = false;
            return false;
        }

        private static void NoRadioFound(Component __0, bool __result, bool __runOriginal)
        {
            if (!__runOriginal || ReferenceEquals(__0, null)) return;
            if (!__result) NoRadios[__0.GetInstanceID()] = Time.unscaledTime + NoRadioFor;
            else NoRadios.Remove(__0.GetInstanceID());
        }

        private static bool Knob(GoPointerButton __instance) =>
            !Plugin.RestRadios.Value || Stuck(__instance) || __instance.IsLookedAt() || ((__instance.GetInstanceID() >> 1) + Time.frameCount & 15) == 0;

        private static bool Playing(Component __0)
        {
            if (!Plugin.RestRadios.Value || !__0) return true;
            int id = __0.GetInstanceID();
            float last;
            object state = _radio(__0);
            if (state == null || _powered(state) || !LastOn.TryGetValue(id, out last))
            {
                LastOn[id] = Time.unscaledTime;
                return true;
            }
            return Time.unscaledTime - last < Fades || ((id >> 1) + Time.frameCount & 7) == 0;
        }

        private static MethodInfo Method(string type, string name, Type argument)
        {
            Type t = AccessTools.TypeByName(type);
            MethodInfo m = t != null ? AccessTools.DeclaredMethod(t, name, new[] { argument }) : null;
            return m != null && m.IsStatic && m.ReturnType == typeof(void) ? m : null;
        }

        internal static void Clear()
        {
            LitUp.Clear();
            Lids.Clear();
            LastOn.Clear();
            NoRadios.Clear();
            _keys = null;
        }

        // ---- Firewood Bundle has the pieces of a bundle light up with the piece in its middle, and asks every button in the
        // world each frame whether it is a bundle. That only matters while one is lit, or has just gone out.
        private const int UnlitEvery = 32;
        private static readonly HashSet<int> LitUp = new HashSet<int>();

        private static bool Bundle(GoPointerButton __0)
        {
            if (!Plugin.FewerBundleChecks.Value) return true;
            if (!(__0 is ShipItem)) return false;
            Outline line = Line(__0);
            int id = __0.GetInstanceID();
            if (line && line.enabled)
            {
                LitUp.Add(id);
                return true;
            }
            return LitUp.Remove(id) || ((id >> 1) + Time.frameCount) % UnlitEvery == 0;
        }

        // ---- Custom Item Spawner asks for every item in every frame whether it made it. Mostly it has made none.
        private const string Marker = ".customObject";
        private static Dictionary<string, string> _keys;
        private static int _keyCount;
        private static bool _custom;

        private static bool AnyCustom()
        {
            if (!Plugin.OnlyCustomItems.Value) return true;
            Dictionary<string, string> keys = GameState.modData;
            if (keys == null) return true;
            if (!ReferenceEquals(keys, _keys) || keys.Count != _keyCount || !_custom && Time.frameCount % 128 == 0)
            {
                _keys = keys;
                _keyCount = keys.Count;
                _custom = false;
                foreach (string key in keys.Keys)
                    if (key.EndsWith(Marker, StringComparison.Ordinal)) { _custom = true; break; }
            }
            return _custom;
        }
    }
}
