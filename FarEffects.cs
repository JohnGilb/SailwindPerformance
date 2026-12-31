using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SailwindPerformance
{
    /// <summary>
    /// The flames of lamps for sale on islands hundreds of kilometres away flicker on all the time, and Unity goes through
    /// every one of them several times a frame. Flames, smoke and spray that are far off and not on screen are held where
    /// they are, and go on when they come back. So are those on screen of which each spark (or gull) is less than half a
    /// pixel, and sounds that go on and on where they can't be heard. Not those that a script feeds spark by spark: it may
    /// put them anywhere and in any size, as Cape Mercy does with the sea smoke round the player.
    /// </summary>
    internal static class FarEffects
    {
        private const float Far = 300f, Back = 250f;
        private const float SearchEvery = 60f;
        // Every one is looked at once in this many frames.
        private const int Round = 40;

        // In tenths of a pixel, for what is on screen.
        private const float Tiny = 5f;

        private sealed class Effect { internal ParticleSystem System; internal Renderer Drawn; internal bool Held, Hidden; internal float Size; }
        private sealed class Sound { internal AudioSource Source; internal bool Held; internal int Undone; }

        private static readonly List<Sound> Sounds = new List<Sound>();
        private static int _nextSound;

        private static readonly List<Effect> Effects = new List<Effect>();
        private static readonly HashSet<int> Known = new HashSet<int>();
        private static float _nextSearch;
        private static int _next, _scenes;

        internal static int HeldCount
        {
            get { int n = 0; foreach (Effect e in Effects) if (e.Held) n++; return n; }
        }

        internal static int SilentCount
        {
            get { int n = 0; foreach (Sound s in Sounds) if (s.Held) n++; return n; }
        }

        internal static void Update()
        {
            if (!Plugin.HoldFarEffects.Value || !GameState.playing || GameState.currentlyLoading || GameState.justStarted)
            {
                if (Effects.Count > 0 || Sounds.Count > 0) Clear();
                return;
            }
            float now = Time.unscaledTime;
            if (now >= _nextSearch || _scenes != SceneManager.sceneCount)
            {
                // What an island brings with it is there a moment after its scene.
                _nextSearch = now + (_scenes != SceneManager.sceneCount ? 5f : SearchEvery);
                _scenes = SceneManager.sceneCount;
                Search();
            }
            Camera camera = Camera.main;
            if (!camera) return;
            Vector3 eye = camera.transform.position;
            Listen(eye);
            for (int i = Effects.Count / Round + 1; i > 0 && Effects.Count > 0; i--)
            {
                if (_next >= Effects.Count) _next = 0;
                Effect e = Effects[_next];
                if (!e.System || !e.Drawn)
                {
                    if (e.System) Known.Remove(e.System.GetInstanceID());
                    Effects[_next] = Effects[Effects.Count - 1];
                    Effects.RemoveAt(Effects.Count - 1);
                    continue;
                }
                _next++;
                Look(e, eye);
            }
        }

        private static void Look(Effect e, Vector3 eye)
        {
            if (e.Held)
            {
                // Started or stopped by somebody else meanwhile.
                float away = Away(e, eye);
                if (!e.System.isPaused)
                {
                    e.Held = false;
                    Show(e);
                }
                else if (e.Drawn.isVisible || away < Back || e.Hidden && e.Size > away * FarIslands.PerMetre() * Tiny * 1.2f
                    || ByHand(e.System)) Release(e);
            }
            else if (e.System.isPlaying)
            {
                float away = Away(e, eye);
                if (away < Far || ByHand(e.System)) return;
                if (e.Drawn.isVisible && e.System.particleCount > 0)
                {
                    if (e.Size <= 0f || e.Size > away * FarIslands.PerMetre() * Tiny) return;
                    e.Hidden = true;
                    e.Drawn.enabled = false;
                }
                e.System.Pause(false);
                e.Held = true;
            }
        }

        // Its sparks may be far from the thing they belong to.
        private static float Away(Effect e, Vector3 eye)
        {
            float away = (e.System.transform.position - eye).magnitude;
            if (away < Back || e.System.particleCount == 0) return away;
            return Mathf.Min(away, Mathf.Sqrt(e.Drawn.bounds.SqrDistance(eye)));
        }

        // It has sparks but makes none of its own, so they come from a script. Without sparks it may be held: it goes on by
        // itself as soon as it is given one.
        private static bool ByHand(ParticleSystem system)
        {
            if (system.particleCount == 0) return false;
            ParticleSystem.EmissionModule emission = system.emission;
            return !emission.enabled || emission.rateOverTimeMultiplier <= 0f && emission.rateOverDistanceMultiplier <= 0f && emission.burstCount == 0;
        }

        private static void Show(Effect e)
        {
            if (e.Hidden && e.Drawn) e.Drawn.enabled = true;
            e.Hidden = false;
        }

        // How large one of its sparks is at most; 0 for those that can't be told by it.
        private static float SizeOf(ParticleSystem system, Renderer drawn)
        {
            var how = drawn as ParticleSystemRenderer;
            if (!how || how.renderMode == ParticleSystemRenderMode.Stretch || system.trails.enabled) return 0f;
            ParticleSystem.MainModule main = system.main;
            float size = main.startSize3D
                ? Mathf.Max(main.startSizeX.constantMax * main.startSizeXMultiplier, main.startSizeY.constantMax * main.startSizeYMultiplier, main.startSizeZ.constantMax * main.startSizeZMultiplier)
                : Mathf.Max(main.startSize.constantMax, main.startSizeMultiplier);
            Vector3 scale = system.transform.lossyScale;
            if (how.renderMode == ParticleSystemRenderMode.Mesh && how.mesh) size *= Mathf.Max(1f, how.mesh.bounds.size.magnitude);
            return size * Mathf.Max(1f, Mathf.Abs(scale.x), Mathf.Abs(scale.y), Mathf.Abs(scale.z));
        }

        // ---------------------------------------------------------------- sounds

        private static void Listen(Vector3 ear)
        {
            for (int i = Sounds.Count / Round + 1; i > 0 && Sounds.Count > 0; i--)
            {
                if (_nextSound >= Sounds.Count) _nextSound = 0;
                Sound s = Sounds[_nextSound];
                if (!s.Source || s.Undone > 2)
                {
                    Sounds[_nextSound] = Sounds[Sounds.Count - 1];
                    Sounds.RemoveAt(Sounds.Count - 1);
                    continue;
                }
                _nextSound++;
                AudioSource source = s.Source;
                float away = (source.transform.position - ear).magnitude;
                if (s.Held)
                {
                    if (source.isPlaying)
                    {
                        // Somebody wants it on.
                        s.Held = false;
                        s.Undone++;
                    }
                    else if (away < source.maxDistance * 1.2f + 5f)
                    {
                        s.Held = false;
                        source.UnPause();
                    }
                }
                else if (away > source.maxDistance * 1.3f + 10f && source.isPlaying && source.loop && source.spatialBlend > 0.99f && Fades(source))
                {
                    source.Pause();
                    s.Held = true;
                }
            }
        }

        // One that fades as in nature is heard, faintly, everywhere.
        private static bool Fades(AudioSource source)
        {
            if (source.rolloffMode == AudioRolloffMode.Linear) return true;
            if (source.rolloffMode != AudioRolloffMode.Custom) return false;
            AnimationCurve curve = source.GetCustomCurve(AudioSourceCurveType.CustomRolloff);
            return curve != null && curve.length > 0 && curve[curve.length - 1].value < 0.001f;
        }

        private static void Release(Effect e)
        {
            e.Held = false;
            Show(e);
            if (e.System && e.System.isPaused) e.System.Play(false);
        }

        private static void Search()
        {
            if (Known.Count > 2 * (Effects.Count + Sounds.Count) + 100)
            {
                Known.Clear();
                foreach (Effect e in Effects) if (e.System) Known.Add(e.System.GetInstanceID());
                foreach (Sound s in Sounds) if (s.Source) Known.Add(s.Source.GetInstanceID());
            }
            foreach (AudioSource source in Object.FindObjectsOfType<AudioSource>())
                if (source.loop && Known.Add(source.GetInstanceID())) Sounds.Add(new Sound { Source = source });
            foreach (ParticleSystem system in Object.FindObjectsOfType<ParticleSystem>())
            {
                // One that ends does something then: it goes on, or away.
                if (!Known.Add(system.GetInstanceID()) || !system.main.loop) continue;
                var drawn = system.GetComponent<Renderer>();
                if (drawn) Effects.Add(new Effect { System = system, Drawn = drawn, Size = SizeOf(system, drawn) });
            }
        }

        internal static void Clear()
        {
            foreach (Effect e in Effects)
                if (e.Held) Release(e);
            foreach (Sound s in Sounds)
                if (s.Held && s.Source && !s.Source.isPlaying) s.Source.UnPause();
            Sounds.Clear();
            Effects.Clear();
            Known.Clear();
            _nextSearch = 0f;
        }
    }
}
