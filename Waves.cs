using Crest;
using HarmonyLib;
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace SailwindPerformance
{
    /// <summary>
    /// The sea is three sets of waves, each of 112 waves in 15 bands. Every frame the game rolls all their lengths and directions
    /// again from the same seed, and hands each band everything there is to know about it, twice: once for a copy that is drawn
    /// only in the farthest water. Here what does not change is worked out and handed over once, and only to the copy in use.
    /// The waves are the same ones.
    /// </summary>
    internal static class Waves
    {
        private const int Octaves = 14, Rows = 8, Most = Rows * 4;
        private const float Round = (float)Math.PI * 2f;

        /// <summary>One set of waves: what of it stays the same.</summary>
        private sealed class Swell
        {
            internal ShapeGerstnerBatched Shape;
            internal OceanWaveSpectrum Spectrum;
            internal int Seed, PerOctave;
            internal float Spread;
            internal float[] Lengths, Angles, Phases;                    // the arrays we filled, to see whether they were replaced
            internal float[] Chance, Share, Steps;                       // of each wave's height: its luck, its place between two octaves
            internal int[] Octave;
            internal readonly float[] Power = new float[Octaves];
            internal float[] Heights;                                    // before the weight
            internal float Multiplier;
            internal float Wind, Gravity, Chop;
            internal float[] Cos, Sin, Speed, Number, Choppy;
            internal int Version;
            internal float Time = -1f;
        }

        private sealed class Copy
        {
            internal Material Material;
            internal int Version = -1, First = -1, Count = -1, Slice = -1;
            internal uint Used;
            internal float Shallows = float.NaN, Weight = float.NaN;
            internal Texture Waves, Depth;
            internal int Places = -1, Sizes = -1;
        }

        private sealed class Band
        {
            internal Swell Swell;
            internal int Index;
            internal Renderer Renderer;
            internal readonly Copy[] Copies = { new Copy(), new Copy() };
            internal int First, End, Version = -1;
            internal float Scale;
        }

        private static readonly Dictionary<ShapeGerstnerBatched, Swell> Swells = new Dictionary<ShapeGerstnerBatched, Swell>();
        private static readonly Dictionary<ShapeGerstnerBatched.GerstnerBatch, Band> Bands = new Dictionary<ShapeGerstnerBatched.GerstnerBatch, Band>();
        private static readonly Vector4[] Numbers = new Vector4[Rows], Amps = new Vector4[Rows], DirX = new Vector4[Rows], DirZ = new Vector4[Rows],
            Phases = new Vector4[Rows], Chops = new Vector4[Rows];

        private static AccessTools.FieldRef<ShapeGerstnerBatched, float> _last;
        private static AccessTools.FieldRef<ShapeGerstnerBatched, bool> _toPoint;
        private static AccessTools.FieldRef<OceanWaveSpectrum, float[]> _power;
        private static AccessTools.FieldRef<OceanWaveSpectrum, bool[]> _disabled;
        private static AccessTools.FieldRef<OceanWaveSpectrum, float> _multiplier;
        private static AccessTools.FieldRef<ShapeGerstnerBatched.GerstnerBatch, ShapeGerstnerBatched> _shape;
        private static AccessTools.FieldRef<ShapeGerstnerBatched.GerstnerBatch, int> _index;
        private static AccessTools.FieldRef<ShapeGerstnerBatched.GerstnerBatch, MeshRenderer> _renderer;
        private static Action<ShapeGerstnerBatched> _report, _update;
        private static int _numbers, _amps, _dirX, _dirZ, _phases, _chops, _count, _shallows, _rows, _waves, _depth;

        internal static void Install(Harmony harmony)
        {
            Type shape = typeof(ShapeGerstnerBatched);
            foreach (string name in new[] { "UpdateData", "UpdateWaveData", "UpdateAmplitudes" })
            {
                Patches patches = Harmony.GetPatchInfo(AccessTools.Method(shape, name));
                if (patches != null && patches.Owners.Count > 0) throw new Exception("another mod changes " + name);
            }
            _last = AccessTools.FieldRefAccess<ShapeGerstnerBatched, float>("_lastUpdateTime");
            _toPoint = AccessTools.FieldRefAccess<ShapeGerstnerBatched, bool>("_directTowardsPoint");
            _power = AccessTools.FieldRefAccess<OceanWaveSpectrum, float[]>("_powerLog");
            _disabled = AccessTools.FieldRefAccess<OceanWaveSpectrum, bool[]>("_powerDisabled");
            _multiplier = AccessTools.FieldRefAccess<OceanWaveSpectrum, float>("_multiplier");
            _shape = AccessTools.FieldRefAccess<ShapeGerstnerBatched.GerstnerBatch, ShapeGerstnerBatched>("_gerstner");
            _index = AccessTools.FieldRefAccess<ShapeGerstnerBatched.GerstnerBatch, int>("_batchIndex");
            _renderer = AccessTools.FieldRefAccess<ShapeGerstnerBatched.GerstnerBatch, MeshRenderer>("_rend");
            _report = (Action<ShapeGerstnerBatched>)Delegate.CreateDelegate(typeof(Action<ShapeGerstnerBatched>), AccessTools.Method(shape, "ReportMaxDisplacement"));
            _update = (Action<ShapeGerstnerBatched>)Delegate.CreateDelegate(typeof(Action<ShapeGerstnerBatched>), AccessTools.Method(shape, "UpdateData"));
            _numbers = Shader.PropertyToID("_TwoPiOverWavelengths");
            _amps = Shader.PropertyToID("_Amplitudes");
            _dirX = Shader.PropertyToID("_WaveDirX");
            _dirZ = Shader.PropertyToID("_WaveDirZ");
            _phases = Shader.PropertyToID("_Phases");
            _chops = Shader.PropertyToID("_ChopAmps");
            _count = Shader.PropertyToID("_NumInBatch");
            _shallows = Shader.PropertyToID("_AttenuationInShallows");
            _rows = Shader.PropertyToID("_NumWaveVecs");
            _waves = LodDataMgrAnimWaves.ParamIdSampler();
            _depth = LodDataMgrSeaFloorDepth.ParamIdSampler();
            harmony.Patch(AccessTools.Method(typeof(ShapeGerstnerBatched.GerstnerBatch), "Draw"), new HarmonyMethod(typeof(Waves), nameof(BeforeDraw)));
            harmony.Patch(AccessTools.Method(typeof(LodDataMgr), "SubmitDrawsFiltered"), new HarmonyMethod(typeof(Waves), nameof(BeforeSubmit)));
        }

        // Which bands there are and how long their waves, asked 540 times a frame otherwise.
        private static ShapeGerstnerBatched.GerstnerBatch[] _listed = new ShapeGerstnerBatched.GerstnerBatch[0];
        private static float[] _lengths = new float[0];
        private static bool _onlyBands;
        private static int _listedCount = -1, _listedFrame;
        private static float _listedScale;

        private static bool BeforeSubmit(LodDataMgr __instance, int lodIdx, CommandBuffer buf, LodDataMgr.IDrawFilter filter)
        {
            OceanRenderer ocean = OceanRenderer.Instance;
            if (!Plugin.SharedOcean.Value || !ocean || !(__instance is LodDataMgrAnimWaves)) return true;
            var inputs = RegisterLodDataInputBase.GetRegistrar(typeof(LodDataMgrAnimWaves));
            if (inputs.Count != _listedCount || ocean.Scale != _listedScale || Time.frameCount - _listedFrame > 200)
            {
                _listedCount = inputs.Count;
                _listedScale = ocean.Scale;
                _listedFrame = Time.frameCount;
                _onlyBands = true;
                if (_listed.Length != inputs.Count)
                {
                    _listed = new ShapeGerstnerBatched.GerstnerBatch[inputs.Count];
                    _lengths = new float[inputs.Count];
                }
                int n = 0;
                foreach (KeyValuePair<int, ILodDataInput> item in inputs)
                {
                    var band = item.Value as ShapeGerstnerBatched.GerstnerBatch;
                    if (band == null) { _onlyBands = false; break; }
                    _listed[n] = band;
                    _lengths[n++] = band.Wavelength;
                }
            }
            if (!_onlyBands) return true;
            var chosen = filter as LodDataMgrAnimWaves.FilterWavelength;
            if (chosen == null && !(filter is LodDataMgrAnimWaves.FilterNoLodPreference)) return true;
            ocean._lodTransform.SetViewProjectionMatrices(lodIdx, buf);
            if (chosen == null) return false;   // for what has no length, and every band has one
            float shortest = chosen._lodMinWavelength, longest = chosen._lodMaxWavelength, last = chosen._globalMaxWavelength / 2f;
            bool outer = chosen._lodIdx >= chosen._lodCount - 2;
            for (int i = 0; i < _listed.Length; i++)
            {
                float length = _lengths[i];
                if (length < shortest || (length >= last ? !outer : length >= longest) || !_listed[i].Enabled) continue;
                int transition;
                float weight = filter.Filter(_listed[i], out transition);
                if (weight > 0f) _listed[i].Draw(buf, weight, transition, lodIdx);
            }
            return false;
        }

        internal static void Clear()
        {
            _listedCount = -1;
            Swells.Clear();
            Bands.Clear();
        }

        private static bool BeforeDraw(ShapeGerstnerBatched.GerstnerBatch __instance, CommandBuffer buf, float weight, int isTransition)
        {
            OceanRenderer ocean = OceanRenderer.Instance;
            if (!Plugin.SharedOcean.Value || !ocean || ocean._lodDataSeaDepths == null)
            {
                // The game hands over everything itself, so what we remember of it is no longer true.
                if (Bands.Count > 0) Clear();
                return true;
            }
            Band band;
            if (!Bands.TryGetValue(__instance, out band))
            {
                if (Bands.Count > 100) Clear();   // the ocean was made anew
                ShapeGerstnerBatched shape = _shape(__instance);
                if (!shape || _toPoint(shape) || shape._componentsPerOctave != 8) return true;
                Swell swell;
                if (!Swells.TryGetValue(shape, out swell)) Swells[shape] = swell = new Swell { Shape = shape };
                band = Bands[__instance] = new Band { Swell = swell, Index = _index(__instance), Renderer = _renderer(__instance) };
                for (int l = 0; l < 2; l++) band.Copies[l].Material = __instance.GetMaterial(l).material;
            }
            Swell s = band.Swell;
            if (!s.Shape || !s.Shape._evaluateSpectrumAtRuntime) return true;
            Refresh(s, ocean);
            __instance.HasWaves = false;
            if (band.Version != s.Version || band.Scale != ocean.Scale)
            {
                band.Version = s.Version;
                band.Scale = ocean.Scale;
                float from = ocean._lodTransform.MaxWavelength(band.Index) / 2f;
                int i = 0;
                while (i < s.Lengths.Length && s.Lengths[i] < from) i++;
                band.First = i;
                while (i < s.Lengths.Length && s.Lengths[i] < 2f * from) i++;
                band.End = i;
            }
            // More than this the game drops, and says so.
            if (band.End - band.First > Most) return true;
            if (band.End == band.First || !Hand(band, band.Copies[isTransition], ocean, isTransition)) return false;
            __instance.HasWaves = true;
            if (weight <= 0f) return false;
            Copy copy = band.Copies[isTransition];
            if (copy.Weight != weight) copy.Material.SetFloat(RegisterLodDataInputBase.sp_Weight, copy.Weight = weight);
            buf.DrawRenderer(band.Renderer, copy.Material);
            return false;
        }

        private static bool Hand(Band band, Copy copy, OceanRenderer ocean, int transition)
        {
            Swell s = band.Swell;
            float[] heights = s.Shape._amplitudes, phases = s.Shape._phases;
            float time = s.Time;
            int n = 0;
            uint used = 0;
            for (int i = band.First; i < band.End; i++)
            {
                float height = heights[i];
                if (!(height >= 0.001f)) continue;
                used |= 1u << i - band.First;
                int row = n >> 2, at = n & 3;
                Amps[row][at] = height;
                Chops[row][at] = s.Choppy[i] * height;
                Phases[row][at] = Mathf.Repeat(phases[i] + s.Speed[i] * time, Round);
                n++;
            }
            if (n == 0) return false;
            for (int k = n; k < Most; k++)
            {
                int row = k >> 2, at = k & 3;
                Amps[row][at] = 0f;
                Chops[row][at] = 0f;
                Phases[row][at] = 0f;
            }
            Material m = copy.Material;
            // First too: when the camera climbs or sinks past a step of the ocean's scale, the band takes on other waves, often as many.
            if (copy.Version != s.Version || copy.First != band.First || copy.Used != used || copy.Count != n)
            {
                copy.Version = s.Version;
                copy.First = band.First;
                copy.Used = used;
                copy.Count = n;
                int k = 0;
                for (int i = band.First; i < band.End; i++)
                {
                    if ((used & 1u << i - band.First) == 0) continue;
                    int row = k >> 2, at = k & 3;
                    Numbers[row][at] = s.Number[i];
                    DirX[row][at] = s.Cos[i];
                    DirZ[row][at] = s.Sin[i];
                    k++;
                }
                for (; k < Most; k++)
                {
                    int row = k >> 2, at = k & 3;
                    Numbers[row][at] = 1f;
                    DirX[row][at] = 0f;
                    DirZ[row][at] = 0f;
                }
                m.SetVectorArray(_numbers, Numbers);
                m.SetVectorArray(_dirX, DirX);
                m.SetVectorArray(_dirZ, DirZ);
                m.SetFloat(_count, n);
                m.SetInt(_rows, (n + 3) / 4);
            }
            m.SetVectorArray(_amps, Amps);
            m.SetVectorArray(_phases, Phases);
            m.SetVectorArray(_chops, Chops);
            float shallows = ocean._lodDataAnimWaves.Settings.AttenuationInShallows;
            if (copy.Shallows != shallows) m.SetFloat(_shallows, copy.Shallows = shallows);
            int slice = Mathf.Min(band.Index, ocean.CurrentLodCount - 1) - transition;
            if (copy.Slice != slice) m.SetInt(LodDataMgr.sp_LD_SliceIndex, copy.Slice = slice);
            Texture waves = ocean._lodDataAnimWaves.DataTexture, depth = ocean._lodDataSeaDepths.DataTexture;
            if ((object)copy.Waves != waves) m.SetTexture(_waves, copy.Waves = waves);
            if ((object)copy.Depth != depth) m.SetTexture(_depth, copy.Depth = depth);
            OceanPatches.Place(m, ocean, ref copy.Places, ref copy.Sizes);
            return true;
        }

        /// <summary>As UpdateData, but what comes from the seed is rolled only once.</summary>
        private static void Refresh(Swell s, OceanRenderer ocean)
        {
            ShapeGerstnerBatched shape = s.Shape;
            float now = ocean.CurrentTime;
            if (_last(shape) >= now)
            {
                if (s.Heights != null) return;
                _last(shape) = -1f;
            }
            OceanWaveSpectrum spectrum = shape._spectrum;
            float[] power = _power(spectrum);
            bool[] disabled = _disabled(spectrum);
            if (s.Heights == null || s.Spectrum != spectrum || s.Seed != shape._randomSeed || s.PerOctave != shape._componentsPerOctave
                || s.Spread != spectrum._waveDirectionVariance || (object)s.Lengths != shape._wavelengths || (object)s.Angles != shape._angleDegs
                || (object)s.Phases != shape._phases)
            {
                // The game's own way, once.
                _update(shape);
                Learn(s, shape, spectrum);
            }
            else
            {
                _last(shape) = now;
                bool same = s.Multiplier == _multiplier(spectrum);
                for (int o = 0; o < Octaves; o++)
                {
                    float p = disabled[o] ? OceanWaveSpectrum.MIN_POWER_LOG : power[o];
                    if (s.Power[o] == p) continue;
                    s.Power[o] = p;
                    same = false;
                }
                if (!same) Raise(s, spectrum);
                float weight = shape._weight;
                float[] heights = shape._amplitudes;
                for (int i = 0; i < heights.Length; i++) heights[i] = weight * s.Heights[i];
                _report(shape);
            }
            s.Time = now;
            float gravity = ocean.Gravity * spectrum._gravityScale;
            if (s.Wind == shape._windDirectionAngle && s.Gravity == gravity && s.Chop == spectrum._chop && s.Cos != null) return;
            s.Wind = shape._windDirectionAngle;
            s.Gravity = gravity;
            s.Chop = spectrum._chop;
            int count = s.Lengths.Length;
            if (s.Cos == null || s.Cos.Length != count)
            {
                s.Cos = new float[count];
                s.Sin = new float[count];
                s.Speed = new float[count];
                s.Number = new float[count];
                s.Choppy = new float[count];
            }
            for (int i = 0; i < count; i++)
            {
                float turn = (float)Math.PI / 180f * (s.Wind + s.Angles[i]);
                s.Cos[i] = Mathf.Cos(turn);
                s.Sin[i] = Mathf.Sin(turn);
                s.Number[i] = Round / s.Lengths[i];
                s.Speed[i] = s.Number[i] * Mathf.Sqrt(s.Lengths[i] * gravity * spectrum._gravityScales[i / s.PerOctave] * (1f / Round));
                s.Choppy[i] = (0f - spectrum._chopScales[i / s.PerOctave]) * spectrum._chop;
            }
            s.Version++;
        }

        private static void Learn(Swell s, ShapeGerstnerBatched shape, OceanWaveSpectrum spectrum)
        {
            s.Spectrum = spectrum;
            s.Seed = shape._randomSeed;
            s.PerOctave = shape._componentsPerOctave;
            s.Spread = spectrum._waveDirectionVariance;
            s.Lengths = shape._wavelengths;
            s.Angles = shape._angleDegs;
            s.Phases = shape._phases;
            s.Cos = null;
            int count = s.Lengths.Length;
            s.Chance = new float[count];
            s.Share = new float[count];
            s.Steps = new float[count];
            s.Octave = new int[count];
            s.Heights = new float[count];
            // The same rolls in the same order: two for each wave's length and direction, then one for its height.
            UnityEngine.Random.State state = UnityEngine.Random.state;
            UnityEngine.Random.InitState(s.Seed);
            for (int i = 0; i < 2 * count; i++) { float unused = UnityEngine.Random.value; }
            for (int i = 0; i < count; i++) s.Chance[i] = UnityEngine.Random.value;
            UnityEngine.Random.state = state;
            float lowest = OceanWaveSpectrum.SMALLEST_WL_POW_2;
            for (int i = 0; i < count; i++)
            {
                float power = Mathf.Clamp(Mathf.Log(s.Lengths[i]) / Mathf.Log(2f), lowest, lowest + Octaves - 1f);
                float at = Mathf.Pow(2f, Mathf.Floor(power));
                s.Octave[i] = (int)(power - lowest);
                float upper = 2f * at;
                float here = Round / at * OceanWaveSpectrum.ComputeWaveSpeed(at), above = Round / upper * OceanWaveSpectrum.ComputeWaveSpeed(upper);
                s.Steps[i] = (here - above) / s.PerOctave;
                s.Share[i] = (s.Lengths[i] - at) / at;
            }
            float[] log = _power(spectrum);
            bool[] disabled = _disabled(spectrum);
            for (int o = 0; o < Octaves; o++) s.Power[o] = disabled[o] ? OceanWaveSpectrum.MIN_POWER_LOG : log[o];
            Raise(s, spectrum);
        }

        // As GetAmplitude.
        private static void Raise(Swell s, OceanWaveSpectrum spectrum)
        {
            s.Multiplier = _multiplier(spectrum);
            for (int i = 0; i < s.Heights.Length; i++)
            {
                int o = s.Octave[i];
                float p = o + 1 < Octaves ? Mathf.Lerp(s.Power[o], s.Power[o + 1], s.Share[i]) : s.Power[o];
                s.Heights[i] = Mathf.Sqrt(2f * Mathf.Pow(10f, p) * s.Steps[i]) * s.Chance[i] * s.Multiplier;
            }
        }
    }
}
