using HarmonyLib;
using System.Collections.Generic;
using UnityEngine;

namespace SailwindPerformance
{
    /// <summary>
    /// Every lantern lit aboard a ship makes Unity draw everything in its reach once more, which for a laden ship is some
    /// hundreds of things a lantern, however far off she lies. Of a ship at the other end of the harbour the light can be worked
    /// out along with the rest, from corner to corner instead of pixel by pixel.
    /// </summary>
    internal static class Lamps
    {
        // As it looks without a spyglass (m).
        private const float Far = 80f, Back = 70f;
        private const int PerFrame = 8;

        private sealed class Lamp
        {
            internal ShipItemLight Item;
            internal Light Light;
            internal bool Simple;
            internal bool Near, Faded;          // among those that cast shadows; its shadow is, or was last, not at full strength
            internal float Away, Strength, Set; // how far off; its shadow's strength as the game has it, and as last set here
        }

        private static readonly List<Lamp> All = new List<Lamp>();
        private static readonly AccessTools.FieldRef<ShipItemLight, Light> LightOf = AccessTools.FieldRefAccess<ShipItemLight, Light>("light");
        private static int _next;

        // With Simpler Lights: lanterns that cast shadows, and lamps that light a thing fully.
        private const int MostShadows = 4, MostLights = 4;
        // Which lanterns are nearest is looked at a few times a second; one that casts keeps doing so until another is this much nearer (m).
        private const float LookEvery = 0.2f, Keep = 1f, FadeFor = 0.6f;
        private static readonly List<Lamp> Lit = new List<Lamp>();
        private static float _nextLook;
        private static int _shadowFrame = -1;
        private static bool _shadowing;
        private static int _lights = -1, _lightsSet;   // the game's limit, while ours stands in for it

        internal static int SimpleCount
        {
            get { int n = 0; foreach (Lamp l in All) if (l.Simple) n++; return n; }
        }

        internal static void Install(Harmony harmony)
        {
            harmony.Patch(AccessTools.Method(typeof(ShipItemLight), "OnLoad"), postfix: new HarmonyMethod(typeof(Lamps), nameof(Loaded)));
            harmony.Patch(AccessTools.Method(typeof(Moon), "Update"), postfix: new HarmonyMethod(typeof(Lamps), nameof(MoonShadows)));
            if (Plugin.Generation < 2) return;
            foreach (ShipItemLight item in Resources.FindObjectsOfTypeAll<ShipItemLight>())
                if (item.gameObject.scene.IsValid()) Loaded(item);
        }

        private static void Loaded(ShipItemLight __instance)
        {
            Light light = LightOf(__instance);
            if (!light || light.renderMode != LightRenderMode.Auto) return;
            foreach (Lamp l in All)
                if (l.Item == __instance) return;
            All.Add(new Lamp { Item = __instance, Light = light });
        }

        /// <summary>The game sets the moon's shadows every frame, so they are back as soon as this doesn't take them.</summary>
        private static void MoonShadows(Moon __instance)
        {
            if (Plugin.NoMoonShadows.Value)
                __instance.moonlightWorld.shadows = LightShadows.None;
        }

        internal static void Clear()
        {
            foreach (Lamp l in All) Restore(l);
            AllShadows();
            AllLights();
        }

        /// <summary>Lanterns that cast a shadow now; for tests.</summary>
        internal static int CastingCount
        {
            get { int n = 0; foreach (Lamp l in All) if (l.Light && l.Light.isActiveAndEnabled && l.Light.shadows != LightShadows.None) n++; return n; }
        }

        // ---------------------------------------------------------------- shadows from the nearest lanterns only

        private static void UpdateShadows()
        {
            bool wanted = Plugin.SimplerLights.Value && Settings.lanternShadows && GameState.playing;
            if (!wanted)
            {
                AllShadows();
                return;
            }
            if (!_shadowing)
            {
                _shadowing = true;
                _nextLook = 0f;
                Camera.onPreCull += Shade;
            }
            if (Time.unscaledTime < _nextLook) return;
            Camera camera = Camera.main;
            if (!camera) return;
            _nextLook = Time.unscaledTime + LookEvery;
            Vector3 eye = camera.transform.position;
            Lit.Clear();
            foreach (Lamp l in All)
            {
                if (!l.Light || !l.Light.isActiveAndEnabled)
                {
                    l.Near = false;
                    continue;
                }
                l.Away = (l.Light.transform.position - eye).magnitude - (l.Near ? Keep : 0f);
                Lit.Add(l);
            }
            Lit.Sort((a, b) => a.Away.CompareTo(b.Away));
            for (int i = 0; i < Lit.Count; i++) Lit[i].Near = i < MostShadows;
        }

        // The game gives every lit lantern its shadow back in each LateUpdate, so this waits until a camera starts.
        private static void Shade(Camera camera)
        {
            if (_shadowFrame == Time.frameCount) return;
            _shadowFrame = Time.frameCount;
            float step = Time.unscaledDeltaTime / FadeFor;
            foreach (Lamp l in All)
            {
                Light light = l.Light;
                if (!light || !light.enabled || light.shadows == LightShadows.None && !l.Faded) continue;
                float now = light.shadowStrength;
                // Not touched yet, or somebody else has set it meanwhile.
                if (!l.Faded || now != l.Set) l.Strength = now;
                if (l.Near && !l.Faded) continue;
                float full = l.Strength;
                now = Mathf.MoveTowards(now, l.Near ? full : 0f, step * Mathf.Max(full, 0.01f));
                light.shadowStrength = now;
                l.Set = light.shadowStrength;
                l.Faded = !(l.Near && now >= full);
                if (now <= 0f) light.shadows = LightShadows.None;
            }
        }

        private static void AllShadows()
        {
            if (!_shadowing) return;
            _shadowing = false;
            Camera.onPreCull -= Shade;
            foreach (Lamp l in All)
            {
                // The shadow itself the game puts back in its next LateUpdate.
                if (l.Light && l.Faded && l.Light.shadowStrength == l.Set) l.Light.shadowStrength = l.Strength;
                l.Faded = l.Near = false;
            }
        }

        // ---------------------------------------------------------------- full light from a few lamps only

        // Unity picks the strongest for each thing it draws, and works the others out from corner to corner.
        private static void UpdateLights()
        {
            if (!Plugin.SimplerLights.Value || !GameState.playing)
            {
                AllLights();
                return;
            }
            int now = QualitySettings.pixelLightCount;
            if (_lights < 0 || now != _lightsSet) _lights = now;
            _lightsSet = Mathf.Min(_lights, MostLights);
            if (now != _lightsSet) QualitySettings.pixelLightCount = _lightsSet;
        }

        private static void AllLights()
        {
            if (_lights < 0) return;
            if (QualitySettings.pixelLightCount == _lightsSet) QualitySettings.pixelLightCount = _lights;
            _lights = -1;
        }

        private static void Restore(Lamp l)
        {
            if (!l.Simple) return;
            l.Simple = false;
            // Unless somebody else has set it meanwhile.
            if (l.Light && l.Light.renderMode == LightRenderMode.ForceVertex) l.Light.renderMode = LightRenderMode.Auto;
        }

        internal static void Update()
        {
            UpdateLights();
            if (All.Count == 0) return;
            UpdateShadows();
            if (!Plugin.SimpleFarLamps.Value)
            {
                foreach (Lamp l in All) Restore(l);
                // Those gone are otherwise dropped below.
                if (Time.frameCount % 600 == 0) All.RemoveAll(l => !l.Item || !l.Light);
                return;
            }
            Camera camera = Camera.main;
            if (!camera) return;
            Vector3 eye = camera.transform.position;
            float zoom = FarIslands.Zoom();
            for (int i = Mathf.Min(PerFrame, All.Count); i > 0 && All.Count > 0; i--)
            {
                if (_next >= All.Count) _next = 0;
                Lamp l = All[_next];
                if (!l.Item || !l.Light)
                {
                    All[_next] = All[All.Count - 1];
                    All.RemoveAt(All.Count - 1);
                    continue;
                }
                _next++;
                float away = (l.Light.transform.position - eye).magnitude * zoom;
                if (l.Simple)
                {
                    if (away < Back) Restore(l);
                }
                else if (away > Far && l.Light.renderMode == LightRenderMode.Auto)
                {
                    l.Light.renderMode = LightRenderMode.ForceVertex;
                    l.Simple = true;
                }
            }
        }
    }
}
