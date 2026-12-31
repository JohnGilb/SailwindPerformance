using HarmonyLib;
using UnityEngine;

namespace SailwindPerformance
{
    /// <summary>
    /// In this version of Unity, Camera.main goes through the scene's tagged objects at every call, some 20 us here, and the
    /// scripts of the game and its mods ask for it over fifty times a frame. This hands the same camera to all who ask, as
    /// long as it is on. It looks again when a camera was switched on or off, and now and then in any case.
    /// </summary>
    internal static class MainCamera
    {
        private static Camera _camera;
        private const float LookEvery = 0.25f;
        private static bool _fresh;
        private static int _cameras;
        private static float _look;

        internal static void Install(Harmony harmony) => harmony.Patch(AccessTools.PropertyGetter(typeof(Camera), nameof(Camera.main)),
            new HarmonyMethod(typeof(MainCamera), nameof(Before)) { priority = Priority.Last }, new HarmonyMethod(typeof(MainCamera), nameof(After)) { priority = Priority.First });

        /// <summary>Once a frame: is a new look due?</summary>
        internal static void Update()
        {
            int cameras = Camera.allCamerasCount;
            if (cameras == _cameras && Time.unscaledTime < _look) return;
            _cameras = cameras;
            _look = Time.unscaledTime + LookEvery;
            _fresh = false;
        }

        internal static void Clear()
        {
            _fresh = false;
            _camera = null;
        }

        private static bool Before(ref Camera __result)
        {
            if (!_fresh || !_camera || !_camera.isActiveAndEnabled) return true;
            __result = _camera;
            return false;
        }

        private static void After(Camera __result)
        {
            if (_fresh && ReferenceEquals(_camera, __result)) return;
            _camera = __result;
            _fresh = Plugin.OneCameraLookup.Value;
        }
    }
}
