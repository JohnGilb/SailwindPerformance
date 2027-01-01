using HarmonyLib;
using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace SailwindPerformance
{
    /// <summary>
    /// The game mixes the colours of the sky in every frame, and makes and destroys a new material for each step of the mix.
    /// This mixes the same colours in the materials that are there already. The sky looks the same.
    /// </summary>
    internal static class Skies
    {
        private static AccessTools.FieldRef<Weather, OceanColorPalette> _one, _two, _final, _night;
        private static AccessTools.FieldRef<Weather, WeatherSet> _previous;
        private static AccessTools.FieldRef<Weather, WeatherParticlesSettings> _particles;
        private static AccessTools.FieldRef<Weather, float> _lerp, _rate;
        private static Action<Weather> _apply;
        private static Material _day, _dawn;
        private static bool _othersChecked, _others;

        internal static void Install(Harmony harmony)
        {
            _one = AccessTools.FieldRefAccess<Weather, OceanColorPalette>("one");
            _two = AccessTools.FieldRefAccess<Weather, OceanColorPalette>("two");
            _final = AccessTools.FieldRefAccess<Weather, OceanColorPalette>("finalPalette");
            _night = AccessTools.FieldRefAccess<Weather, OceanColorPalette>("nightPalette");
            _previous = AccessTools.FieldRefAccess<Weather, WeatherSet>("previousWeatherSet");
            _particles = AccessTools.FieldRefAccess<Weather, WeatherParticlesSettings>("finalParticles");
            _lerp = AccessTools.FieldRefAccess<Weather, float>("lerp");
            _rate = AccessTools.FieldRefAccess<Weather, float>("lerpRate");
            _apply = (Action<Weather>)Delegate.CreateDelegate(typeof(Action<Weather>), Need(AccessTools.DeclaredMethod(typeof(Weather), "ApplyWeather")));
            harmony.Patch(Need(AccessTools.DeclaredMethod(typeof(Weather), "UpdateWeather")), new HarmonyMethod(typeof(Skies), nameof(Mix)));
            harmony.Patch(Need(AccessTools.DeclaredMethod(typeof(WeatherSet), "BlendSets")), new HarmonyMethod(typeof(Skies), nameof(Sets)) { priority = Priority.Last });
        }

        internal static void Clear()
        {
            if (_day) UnityEngine.Object.Destroy(_day);
            if (_dawn) UnityEngine.Object.Destroy(_dawn);
            _day = _dawn = null;
            Same.Clear();
        }

        private static MethodInfo Need(MethodInfo method) => method ?? throw new MissingMethodException("Weather", "a step of the sky");

        // Another mod that changes one of the steps would be left out, so then the game's own way stays.
        private static bool PatchedByOthers()
        {
            if (_othersChecked) return _others;
            _othersChecked = true;
            foreach (MethodInfo step in new[] { AccessTools.Method(typeof(Weather), "UpdateWeather"), AccessTools.Method(typeof(WeatherSet), "GetPalette"),
                AccessTools.Method(typeof(WeatherSet), "BlendSets"), AccessTools.Method(typeof(OceanColorBlender), "BlendPalettes"),
                AccessTools.Method(typeof(OceanColorPalette), "CopyFrom"), AccessTools.Method(typeof(WeatherParticlesSettings), "BlendParticles") })
            {
                Patches known = step != null ? Harmony.GetPatchInfo(step) : null;
                if (known == null) continue;
                // Alternative Ocean Color only notes down there which seas were mixed, before ours.
                foreach (string owner in known.Owners) _others |= owner != Plugin.PLUGIN_ID && !(step.Name == "BlendSets" && owner == "DogEggz.AlternativeEmeraldSea");
            }
            if (_others) Plugin.Log.LogInfo("Another mod changes how the sky is mixed; leaving it to the game.");
            return _others;
        }

        // Weather.UpdateWeather.
        private static bool Mix(Weather __instance)
        {
            Weather w = __instance;
            if (!Plugin.CheaperSkies.Value || PatchedByOthers()) return true;
            ref OceanColorPalette one = ref _one(w), two = ref _two(w), night = ref _night(w), final = ref _final(w);
            WeatherSet from = _previous(w), to = w.targetWeatherSet;
            if (!one.skyMaterial || !two.skyMaterial || !night.skyMaterial || !final.skyMaterial || !from || !to) return true;

            ref float lerp = ref _lerp(w);
            lerp += _rate(w) * Time.deltaTime;
            if (lerp > w.currentTargetLerp) lerp = w.currentTargetLerp;
            float dawn = Sun.sun.GetDawnLerp(), dark = Sun.sun.GetNightLerp();
            Palette(from, ref one, dawn);
            Palette(to, ref two, dawn);
            OceanColorPalette mixed = Blend(ref one, ref two, lerp);
            float fog = mixed.fogDensity;
            Material sky = final.skyMaterial;
            final = Blend(ref mixed, ref night, dark);
            final.fogDensity = fog;
            final.skyMaterial = sky;
            // Afresh each frame: other mods change the finished sky when it is applied.
            Sky(sky, one.skyMaterial, two.skyMaterial, lerp);
            sky.Lerp(sky, night.skyMaterial, dark);
            _particles(w) = WeatherParticlesSettings.BlendParticles(from.particles, to.particles, lerp);
            _apply(w);
            return false;
        }

        // WeatherSet.GetPalette.
        private static void Palette(WeatherSet set, ref OceanColorPalette into, float dawn)
        {
            Material sky = into.skyMaterial;
            into = Blend(ref set.dayPalette, ref set.dawnPalette, dawn);
            into.skyMaterial = sky;
            Sky(sky, set.dayPalette.skyMaterial, set.dawnPalette.skyMaterial, dawn);
        }

        // The region's four kinds of weather are mixed with the nearest region's in every frame, though there is something to mix only on
        // a narrow border: before it nothing changes, and past it all is the nearest region's.
        private const int AgainAfter = 20;   // frames, in case a mod has changed the region since
        private struct Whole { internal WeatherSet Of; internal int Until; }
        private static readonly Dictionary<WeatherSet, Whole> Same = new Dictionary<WeatherSet, Whole>();

        private static bool Settled(WeatherSet blended, WeatherSet one, WeatherSet two, float lerp)
        {
            if (!ReferenceEquals(blended, one) || !IsRegions(blended)) return false;
            if (lerp <= 0f && blended.dayPalette.influence == 1f) return true;
            if (lerp < 1f)
            {
                Same.Remove(blended);
                return false;
            }
            Whole last;
            if (Same.TryGetValue(blended, out last) && ReferenceEquals(last.Of, two) && Time.frameCount < last.Until) return true;
            Same[blended] = new Whole { Of = two, Until = Time.frameCount + AgainAfter + (Same.Count & 3) };
            return false;
        }

        private static bool IsRegions(WeatherSet set)
        {
            RegionBlender blender = RegionBlender.instance;
            Region r = blender ? blender.blendedRegion : null;
            return r && (ReferenceEquals(set, r.clearWeather) || ReferenceEquals(set, r.cloudyWeather) || ReferenceEquals(set, r.rainWeather) || ReferenceEquals(set, r.stormWeather));
        }

        // WeatherSet.BlendSets. The blended set is often one of the two it is made from, so both skies are mixed before either is written.
        private static bool Sets(ref WeatherSet blendedSet, WeatherSet setOne, WeatherSet setTwo, float lerp)
        {
            if (!Plugin.CheaperSkies.Value || PatchedByOthers()) return true;
            if (Settled(blendedSet, setOne, setTwo, lerp)) return false;
            // Near a storm the game mixes into materials that are the region's own, and counts on their being written again each frame.
            if (!ReferenceEquals(blendedSet, setOne)) Same.Clear();
            Material day = blendedSet.dayPalette.skyMaterial, dawn = blendedSet.dawnPalette.skyMaterial;
            Material dayOne = setOne.dayPalette.skyMaterial, dawnOne = setOne.dawnPalette.skyMaterial;
            if (!day || !dawn || !dayOne || !dawnOne) return true;
            if (!_day) _day = new Material(dayOne) { hideFlags = HideFlags.HideAndDontSave };
            if (!_dawn) _dawn = new Material(dawnOne) { hideFlags = HideFlags.HideAndDontSave };
            Sky(_day, dayOne, setTwo.dayPalette.skyMaterial, lerp);
            Sky(_dawn, dawnOne, setTwo.dawnPalette.skyMaterial, lerp);
            OceanColorPalette newDay = Blend(ref setOne.dayPalette, ref setTwo.dayPalette, lerp);
            OceanColorPalette newDawn = Blend(ref setOne.dawnPalette, ref setTwo.dawnPalette, lerp);
            newDay.skyMaterial = day;
            newDawn.skyMaterial = dawn;
            day.CopyPropertiesFromMaterial(_day);
            dawn.CopyPropertiesFromMaterial(_dawn);
            blendedSet.dayPalette = newDay;
            blendedSet.dawnPalette = newDawn;
            blendedSet.particles = WeatherParticlesSettings.BlendParticles(setOne.particles, setTwo.particles, lerp);
            return false;
        }

        // A new one is made in the shader of what it copies; one that is used again has to be put into it.
        private static void Sky(Material into, Material one, Material two, float t)
        {
            if (into.shader != one.shader) into.shader = one.shader;
            into.CopyPropertiesFromMaterial(one);
            into.Lerp(one, two, t);
        }

        // OceanColorBlender.BlendPalettes, but for the sky.
        private static OceanColorPalette Blend(ref OceanColorPalette one, ref OceanColorPalette two, float t) => new OceanColorPalette
        {
            influence = 1f,
            waterColor = Color.Lerp(one.waterColor, two.waterColor, t),
            surfaceColor = Color.Lerp(one.surfaceColor, two.surfaceColor, t),
            oceanSpecular = Mathf.Lerp(one.oceanSpecular, two.oceanSpecular, t),
            scatteringColor = Color.Lerp(one.scatteringColor, two.scatteringColor, t),
            fog = Color.Lerp(one.fog, two.fog, t),
            skyLightIntensity = Mathf.Lerp(one.skyLightIntensity, two.skyLightIntensity, t),
            ambientColor = Color.Lerp(one.ambientColor, two.ambientColor, t),
            fogDensity = Mathf.Lerp(one.fogDensity, two.fogDensity, t),
            sunColor = Color.Lerp(one.sunColor, two.sunColor, t),
            temperature = Mathf.Lerp(one.temperature, two.temperature, t),
            tint = Mathf.Lerp(one.tint, two.tint, t)
        };
    }
}
