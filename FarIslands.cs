using HarmonyLib;
using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace SailwindPerformance
{
    /// <summary>
    /// The game lowers far islands behind the horizon by the height of the player's eye, so with every bob of the ship it
    /// moves whole islands a little. Anything with a collider that moves costs more than its own share: at the next look
    /// around, the physics goes through the one tree of objects that holds the entire world. Here a far island stays where
    /// it is until the difference could be seen.
    /// </summary>
    internal static class FarIslands
    {
        // In screen pixels, through whatever the player looks.
        private const float Tolerance = 0.1f;
        // Nearer than this the game's own height is always used: it ends here, exactly, at the island's true height.
        private const float Near = 2300f;

        private static AccessTools.FieldRef<IslandHorizon, float> _emerged;
        private static FieldInfo _capeRoot;
        private static float _capeDrop = float.NaN;
        private static Transform _capeSeen;
        private static float _perMetre;
        private static int _frame = -1;
        private static Vector3 _eye;
        private static Camera[] _cameras = new Camera[8];

        internal static void Install(Harmony harmony)
        {
            _emerged = AccessTools.FieldRefAccess<IslandHorizon, float>("fullyEmergedDistance");
            // After the mods that change the height.
            harmony.Patch(AccessTools.Method(typeof(IslandHorizon), "SetHeight"),
                new HarmonyMethod(typeof(FarIslands), nameof(BeforeHeight)) { priority = Priority.Last });
        }

        /// <summary>Called once every mod is there: Cape Mercy lowers its land by itself, in the same way.</summary>
        internal static void InstallCapeMercy(Harmony harmony)
        {
            Type range = AccessTools.TypeByName("LampOilIsland.IslandRange") ?? AccessTools.TypeByName("IslandRange");
            MethodInfo sink = range != null ? AccessTools.Method(range, "Sink", new[] { typeof(float) }) : null;
            _capeRoot = range != null ? AccessTools.Field(range, "_root") : null;
            if (sink == null || _capeRoot == null || _capeRoot.FieldType != typeof(Transform)) return;
            harmony.Patch(sink, new HarmonyMethod(typeof(FarIslands), nameof(BeforeSink)));
        }

        internal static void Clear()
        {
            // The game sets every height anew each frame.
            _capeDrop = float.NaN;
        }

        private static bool BeforeHeight(IslandHorizon __instance, float y)
        {
            if (IslandBuilds.Holds(__instance)) return false;
            if (!Plugin.SteadyIslands.Value) return true;
            float distance = __instance.currentDistance;
            if (distance < Mathf.Max(Near, _emerged(__instance) * 2.3f)) return true;
            return Mathf.Abs(__instance.transform.localPosition.y - y) > distance * PerMetre();
        }

        private static bool BeforeSink(float __0)
        {
            var root = _capeRoot.GetValue(null) as Transform;
            if (Plugin.SteadyIslands.Value && root && root == _capeSeen && __0 != 0f && !float.IsNaN(_capeDrop))
            {
                float allowed = PerMetre();
                float distance = (root.position - _eye).magnitude;
                if (distance > Near * 2f && Mathf.Abs(__0 - _capeDrop) <= distance * allowed) return false;
            }
            _capeSeen = root;
            _capeDrop = __0;
            return true;
        }

        private static float PixelSize(Camera camera) => 2f * Mathf.Tan(camera.fieldOfView * 0.5f * Mathf.Deg2Rad) / Mathf.Max(1, camera.pixelHeight);

        /// <summary>How far a thing may be off (or how large it may be) unseen, for each metre it is away.</summary>
        internal static float PerMetre()
        {
            if (_frame == Time.frameCount) return _perMetre;
            _frame = Time.frameCount;
            Camera camera = Camera.main;
            if (!camera) return _perMetre = 0f;
            _eye = camera.transform.position;
            // The sharpest view there is: a spyglass has a camera of its own.
            if (_cameras.Length < Camera.allCamerasCount) _cameras = new Camera[Camera.allCamerasCount];
            int count = Camera.GetAllCameras(_cameras);
            float finest = PixelSize(camera);
            for (int i = 0; i < count; i++)
                if (!_cameras[i].orthographic && (_cameras[i].cullingMask & 1) != 0) finest = Mathf.Min(finest, PixelSize(_cameras[i]));
            _zoom = finest / PixelSize(camera);
            return _perMetre = Tolerance * finest;
        }

        /// <summary>The size of a pixel (m) for each metre away, in the sharpest view there is.</summary>
        internal static float Pixel() => PerMetre() / Tolerance;

        /// <summary>1, or less while there is a sharper view than the player's own.</summary>
        internal static float Zoom()
        {
            PerMetre();
            return _zoom;
        }
        private static float _zoom = 1f;
    }
}
