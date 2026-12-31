using HarmonyLib;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using UnityEngine;

namespace SailwindPerformance
{
    /// <summary>
    /// Three mods build their islands while the game loads a save, for up to half a minute, wherever the player is. Here
    /// they do the same work in the same order, but a few milliseconds in each frame once the player has control
    /// (see <see cref="Resumable"/>). An island the player is near is still built at once, before the screen clears.
    /// </summary>
    internal static partial class IslandBuilds
    {
        // Closer than this, land is built at once: it could be seen, or stood upon.
        private const float Near = 6000f, NearBoat = 2500f;
        // The world's origin waits for a build up to this far beyond where it would move.
        private const float Leeway = 1500f;
        // So long after a load the mods' work is watched. (Afterwards they build only what the player comes near to.)
        private const float Watch = 240f;
        // An island does not wait longer than this for a quiet moment: then it is built at once, as the mod would.
        private const float Patience = 60f;

        private sealed class Builder
        {
            public string Name;
            public Resumable.Work Work;
            public Resumable.Job Job;
            public Func<object> Call;
            public MethodBase Begins;
            public Func<bool> Built, On;
            public Func<Vector3> Site;       // in the world's own coordinates
            public bool Looked, Hurry, Under;
            public float Began;
            public float SeenUntil;          // what is in Seen is taken for all there is
            public int Steps;
            public double Longest, Holding;
            public readonly List<Transform> Roots = new List<Transform>();
            public readonly HashSet<MonoBehaviour> Seen = new HashSet<MonoBehaviour>();
            public readonly List<MonoBehaviour> Held = new List<MonoBehaviour>();
            public bool Ready => Work.Ready;
        }

        private static Builder _tamarack, _cape, _terra;
        private static readonly List<Builder> All = new List<Builder>();
        private static List<Vector3> _placed;
        private static float _watchUntil;
        private static int _frame = -1;
        private static double _used;
        private static float _rest;
        private static readonly FieldInfo _autosave = AccessTools.Field(typeof(SaveLoadManager), "gctimer");

        /// <summary>Terra Incognita is in the middle of something that counts on its islands staying where they are.</summary>
        private static bool _still;
        internal static bool Holds(IslandHorizon island) => _still && island.islandIndex == 0;

        internal static void Install(Harmony harmony)
        {
            Type tower = AccessTools.TypeByName("TamarackIsland.MartelloTowerPlugin");
            FieldInfo dk = AccessTools.Field(tower ?? typeof(object), "_dk"), lat = AccessTools.Field(tower ?? typeof(object), "_dkLat"), lon = AccessTools.Field(tower ?? typeof(object), "_dkLong");
            MethodInfo update = tower != null ? AccessTools.DeclaredMethod(tower, "Update") : null;
            if (update != null && dk != null && lat != null && lon != null)
            {
                object self = null;
                _tamarack = Add("Tamarack Island", update, TamarackIsland);
                _tamarack.On = () => Plugin.SpreadTamarack.Value;
                _tamarack.Built = () => (self = self ?? Instance(tower)) != null && dk.GetValue(self) as GameObject;
                _tamarack.Site = () => At(((BepInEx.Configuration.ConfigEntry<float>)lat.GetValue(self)).Value, ((BepInEx.Configuration.ConfigEntry<float>)lon.GetValue(self)).Value);
                harmony.Patch(update, new HarmonyMethod(typeof(IslandBuilds), nameof(BeforeTamarack)));
            }

            Type cape = AccessTools.TypeByName("LampOilIsland.Plugin"), island = cape?.Assembly.GetType("LampOilIsland.Island");
            FieldInfo root = island != null ? AccessTools.Field(island, "_root") : null;
            MethodInfo centre = island != null ? AccessTools.DeclaredMethod(island, "RealCenter") : null;
            update = cape != null ? AccessTools.DeclaredMethod(cape, "Update") : null;
            if (update != null && root != null && root.IsStatic && centre != null && centre.IsStatic && centre.ReturnType == typeof(Vector3))
            {
                _cape = Add("Cape Mercy", update, LampOilIsland);
                _cape.On = () => Plugin.SpreadCape.Value;
                _cape.Built = () => root.GetValue(null) as GameObject;
                _cape.Site = (Func<Vector3>)Delegate.CreateDelegate(typeof(Func<Vector3>), centre);
                harmony.Patch(update, new HarmonyMethod(typeof(IslandBuilds), nameof(BeforeCape)));
            }

            Type terra = AccessTools.TypeByName("TerraIncognita.Plugin");
            FieldInfo scrambled = terra != null ? AccessTools.Field(terra.Assembly.GetType("TerraIncognita.SaveSeed"), "Scrambled") : null;
            MethodInfo spawn = terra != null ? AccessTools.DeclaredMethod(terra, "SpawnWhenWorldReady") : null;
            MethodInfo place = terra != null ? AccessTools.DeclaredMethod(terra.Assembly.GetType("TerraIncognita.IslandPlacer"), "Place") : null;
            // Without Scrambled Seas the save itself waits for these islands.
            MethodBase steps = terra?.GetNestedTypes(BindingFlags.NonPublic).Where(t => t.Name.StartsWith("<SpawnWhenWorldReady>")).Select(t => AccessTools.DeclaredMethod(t, "MoveNext")).FirstOrDefault();
            if (steps != null && spawn != null && place != null && scrambled != null && (bool)scrambled.GetValue(null))
            {
                _terra = Add("Terra Incognita", steps, TerraIncognita);
                _terra.On = () => Plugin.SpreadTerra.Value;
                harmony.Patch(spawn, null, new HarmonyMethod(typeof(IslandBuilds), nameof(AfterSpawn)));
                harmony.Patch(place, null, new HarmonyMethod(typeof(IslandBuilds), nameof(AfterPlace)));
                if (Plugin.EarlyTerraModels.Value) Fetch(harmony, terra);
            }
            if (All.Count == 0) return;
            harmony.Patch(AccessTools.Method(typeof(FloatingOriginManager), "Update"), new HarmonyMethod(typeof(IslandBuilds), nameof(BeforeOrigin)));
            harmony.Patch(AccessTools.Method(typeof(SaveLoadManager), "SaveGame"), new HarmonyMethod(typeof(IslandBuilds), nameof(FinishAll)) { priority = Priority.First });

            harmony.Patch(AccessTools.Method(typeof(UnityEngine.Object), "Destroy", new[] { typeof(UnityEngine.Object) }), new HarmonyMethod(typeof(IslandBuilds), nameof(BeforeDestroy)));

            // To see what still takes long at one go.
            if (Array.IndexOf(Environment.GetCommandLineArgs(), "-traceIslandBuilds") >= 0)
                Resumable.Slow = ms => Plugin.Log.LogInfo(string.Format("{0:0} ms up to{1}", ms, string.Concat(new System.Diagnostics.StackTrace(2, false).GetFrames().Take(4).Select(f => " < " + f.GetMethod().Name + "+" + f.GetILOffset()).ToArray())));

            // Seconds of work, with nothing of Unity's in it.
            Builder[] all = All.ToArray();
            new Thread(() =>
            {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                foreach (Builder b in all)
                {
                    b.Work.Make();
                    if (b.Work.Refused.Count > 0) Plugin.Log.LogInfo(b.Name + " is built in larger steps: " + string.Join("; ", b.Work.Refused.ToArray()));
                }
                Plugin.Log.LogInfo("Islands of " + string.Join(", ", all.Select(b => b.Name).ToArray()) + " can be built bit by bit (" + watch.ElapsedMilliseconds + " ms).");
            }) { IsBackground = true, Priority = System.Threading.ThreadPriority.BelowNormal, Name = "island builds" }.Start();
        }

        private static Vector3 At(float lat, float lon) => new Vector3(lon * 9000f, 0f, (lat - 36f) * 9000f);

        private static object Instance(Type plugin) => BepInEx.Bootstrap.Chainloader.PluginInfos.Values.Select(p => (object)p.Instance).FirstOrDefault(p => p != null && p.GetType() == plugin);

        private static Builder Add(string name, MethodBase begins, string[] methods)
        {
            var b = new Builder { Name = name, Begins = begins, Work = Resumable.Plan(Resumable.Find(begins.Module.Assembly, methods)) };
            All.Add(b);
            return b;
        }

        /// <summary>Islands that did not get built since the notice last had nothing to say.</summary>
        internal static readonly List<string> Failed = new List<string>();

        /// <summary>For the notice: the islands that are being built, or about to be.</summary>
        internal static void Describe(List<string> into)
        {
            string names = null;
            foreach (Builder b in All)
            {
                if (IsBusy(b)) names = names == null ? b.Name : names + ", " + b.Name;
            }
            if (names != null) into.Add("Islands: " + names);
        }

        private static bool IsBusy(Builder b) => b == _terra ? b.Under
            : (b.Job != null && !b.Job.Finished) || (b.Looked && !b.Hurry && b.On() && Time.unscaledTime < Math.Min(_watchUntil, b.Began + Patience + 10f) && !b.Built());

        /// <summary>An island is being built, or about to be.</summary>
        internal static bool Busy
        {
            get
            {
                foreach (Builder b in All)
                    if (IsBusy(b)) return true;
                return false;
            }
        }

        private static void Fail(Builder b)
        {
            if (!Failed.Contains(b.Name)) Failed.Add(b.Name);
        }

        internal static void Update()
        {
            if (All.Count == 0) return;
            if (!GameState.playing || GameState.currentlyLoading || GameState.justStarted) _watchUntil = Time.unscaledTime + Watch;
            // An autosave would have to finish them all at once, for seconds. It can wait for them.
            if (Plugin.LaterAutosaves.Value && GameState.playing && _autosave != null && SaveLoadManager.instance && All.Any(b => b.Job != null && !b.Job.Finished))
                _autosave.SetValue(SaveLoadManager.instance, Mathf.Max((float)_autosave.GetValue(SaveLoadManager.instance), 5f));
            if (GameState.playing) return;
            foreach (Builder b in All) { b.Looked = b.Hurry = false; b.Roots.Clear(); b.Seen.Clear(); b.SeenUntil = 0f; }
        }

        internal static void Clear()
        {
            FinishAll();
            foreach (Builder b in All) b.Work.Forget();
            All.Clear();
            _tamarack = _cape = _terra = null;
            _still = false;
        }

        // ------------------------------------------------------------ when

        /// <summary>The player has control, and the world is not about to be moved.</summary>
        private static bool Quiet()
        {
            FloatingOriginManager origin = FloatingOriginManager.instance;
            return GameState.playing && !GameState.currentlyLoading && !GameState.justStarted && !GameState.recovering && !GameState.waitingForShift && !FloatingOriginManager.ShiftingThisFrame
                && origin && Beyond(origin) <= 0f;
        }

        private static float Beyond(FloatingOriginManager origin)
        {
            Vector3 p = origin.shifterObject.position;
            return Mathf.Max(Mathf.Abs(p.x), Mathf.Abs(p.z)) - origin.shiftDistance;
        }

        private static bool IsNear(Vector3 site, Vector3 who, float distance)
        {
            Vector3 d = site - FloatingOriginManager.instance.ShiftingPosToRealPos(who);
            return d.x * d.x + d.z * d.z < distance * distance;
        }

        private static bool PlayerNear(Vector3 site) => IsNear(site, Refs.observerMirror.transform.position, Near);

        private static bool BoatNear(IEnumerable<Vector3> sites)
        {
            Vector3[] boats = UnityEngine.Object.FindObjectsOfType<PurchasableBoat>().Where(b => b.isPurchased()).Select(b => b.transform.position).ToArray();
            return sites.Any(s => boats.Any(b => IsNear(s, b, NearBoat)));
        }

        // What is left of this frame's share.
        private static double Share()
        {
            if (_frame != Time.frameCount) { _frame = Time.frameCount; _used = 0; }
            if (Time.unscaledTime < _rest && !GameState.eyesFullyClosed) return 0;
            return (GameState.eyesFullyClosed ? 40f : Plugin.SpreadShare.Value) - _used;
        }

        private static void Step(Builder b, double ms)
        {
            Transform world = Refs.shiftingWorld;
            int before = world ? world.childCount : 0;
            // What earlier builds made is awake already. Once an island is there the mod's work comes to nothing frame after frame,
            // and going through a whole town for that each time takes a millisecond.
            if (!b.Job.Begun && Time.unscaledTime >= b.SeenUntil)
            {
                b.Seen.Clear();
                Hold(b, false);
                b.SeenUntil = Time.unscaledTime + 5f;
            }
            long from = System.Diagnostics.Stopwatch.GetTimestamp();
            b.Job.Step(ms);
            for (int i = before; world && i < world.childCount; i++) b.Roots.Add(world.GetChild(i));
            if (b.Job.Finished) Release(b); else Hold(b, true);
            double took = (System.Diagnostics.Stopwatch.GetTimestamp() - from) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            if (!b.Job.Finished || b.Job.Error != null || took > 0.5 || world && world.childCount != before) b.SeenUntil = 0f;
            Share();
            _used += took;
            b.Steps++;
            if (double.IsPositiveInfinity(ms)) return;
            b.Longest = Math.Max(b.Longest, took);
            // One long frame now and then is less trouble than many on end.
            if (took > 25) _rest = Time.unscaledTime + (float)Math.Min(1.0, took * 0.005);
        }

        // A script comes to life in the frame after it was made, which used to be after the whole build. So those made so far wait until it is through:
        // they may look round for things that are not there yet, or change what the build has in hand.
        private static readonly List<MonoBehaviour> Scripts = new List<MonoBehaviour>();
        private static void Hold(Builder b, bool still)
        {
            long from = System.Diagnostics.Stopwatch.GetTimestamp();
            foreach (Transform root in b.Roots)
            {
                if (!root) continue;
                root.GetComponentsInChildren(true, Scripts);
                foreach (MonoBehaviour s in Scripts)
                    if (s && b.Seen.Add(s) && still && s.enabled) { s.enabled = false; b.Held.Add(s); }
            }
            Scripts.Clear();
            b.Holding += (System.Diagnostics.Stopwatch.GetTimestamp() - from) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        }

        private static void Release(Builder b)
        {
            var gone = new HashSet<object>(b.Job.Left);
            foreach (MonoBehaviour s in b.Held) if (s && !gone.Contains(s) && !gone.Contains(s.gameObject)) s.enabled = true;
            b.Held.Clear(); b.Roots.RemoveAll(r => !r);
            foreach (object thing in gone) if (thing as UnityEngine.Object) UnityEngine.Object.Destroy((UnityEngine.Object)thing);
        }

        // It goes when the build is through (see Resumable.Keep). Its scripts must not come to life meanwhile: they never did.
        private static bool BeforeDestroy(UnityEngine.Object obj)
        {
            if (!Resumable.Running || !obj || !Resumable.Keep(obj)) return true;
            if (obj is MonoBehaviour script) script.enabled = false;
            else if (obj is GameObject go) foreach (MonoBehaviour s in go.GetComponentsInChildren<MonoBehaviour>(true)) if (s) s.enabled = false;
            return false;
        }

        /// <summary>Whatever is half built is finished now.</summary>
        private static void FinishAll()
        {
            if (Resumable.Running) return;
            foreach (Builder b in All)
                if (b.Job != null && !b.Job.Finished) Step(b, double.PositiveInfinity);
        }

        // ------------------------------------------------------------ mods that build in their Update

        private static bool BeforeTamarack(MonoBehaviour __instance) => Turn(_tamarack, __instance);
        private static bool BeforeCape(MonoBehaviour __instance) => Turn(_cape, __instance);

        // The mod's whole Update becomes one long call. Until it is through, the mod does nothing else, so it never sees anything half done.
        private static bool Turn(Builder b, MonoBehaviour plugin)
        {
            if (b == null || Resumable.Running) return true;
            if (b.Job == null)
            {
                if (!b.On() || !GameState.playing || Time.unscaledTime > _watchUntil) return true;
                if (!b.Built())
                {
                    if (!b.Looked)
                    {
                        b.Looked = true;
                        b.Hurry = BoatNear(new[] { b.Site() });
                        b.Began = Time.unscaledTime;
                        b.Steps = 0;
                        b.Longest = 0;
                    }
                    if (b.Hurry || PlayerNear(b.Site())) return true;
                    if (!Quiet() || !b.Ready) return Time.unscaledTime - b.Began > Patience && !GameState.currentlyLoading && !GameState.justStarted;
                }
                else if (PlayerNear(b.Site()) || !Quiet() || !b.Ready) return true;
                b.Call = b.Call ?? Resumable.Call(b.Begins, plugin);
                if (b.Call == null) return true;     // it could not be copied
                b.Job = new Resumable.Job(b.Call);
            }
            bool hurry = GameState.recovering || PlayerNear(b.Site()) || !b.On();
            double share = Share();
            if (!hurry && share <= 0.5 && b.Job.Begun) return false;
            Step(b, hurry ? double.PositiveInfinity : Math.Max(share, 1.0));
            if (!b.Job.Finished) return false;
            if (b.Job.Error != null) { Debug.LogException(b.Job.Error); Fail(b); }
            b.Job = null;
            if (b.Steps > 0 && b.Built()) Report(b);
            return false;
        }

        private static void Report(Builder b)
        {
            if (b.Steps > 1) Plugin.Log.LogInfo(string.Format("{0}: a build in {1} steps, {2:0.0} s after it began; longest step {3:0} ms, scripts looked after in {4:0} ms.", b.Name, b.Steps, Time.unscaledTime - b.Began, b.Longest, b.Holding));
            b.Steps = 0;
            b.Longest = b.Holding = 0;
            b.Began = Time.unscaledTime;
        }

        // ------------------------------------------------------------ Terra Incognita, which builds in a coroutine

        private static void AfterSpawn(ref IEnumerator __result)
        {
            if (_terra != null && _terra.On()) __result = Spread(_terra, __result);
        }

        // Where its islands will be is known before the first is built.
        private static void AfterPlace(object __result)
        {
            if (!Resumable.Running || _terra?.Job == null || _placed != null) return;
            _placed = new List<Vector3>();
            FieldInfo at = null;
            foreach (object p in (IEnumerable)__result)
            {
                at = at ?? AccessTools.Field(p.GetType(), "RealPos");
                var real = (Vector2)at.GetValue(p);
                _placed.Add(new Vector3(real.x, 0f, real.y));
            }
            Resumable.StopSoon();
        }

        // Its bundle takes a second to load. That can be done in the menu, and by the engine's own threads.
        private static AssetBundleCreateRequest _bundle;
        private static FieldInfo _keptBundle;
        private static bool _assets;

        private static void Fetch(Harmony harmony, Type terra)
        {
            Type spawner = terra.Assembly.GetType("TerraIncognita.IslandSpawner");
            MethodInfo load = spawner != null ? AccessTools.DeclaredMethod(spawner, "LoadPrefabs") : null;
            _keptBundle = spawner != null ? AccessTools.Field(spawner, "bundle") : null;
            string file = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(terra.Assembly.Location), "terra_incognita");
            if (load == null || _keptBundle == null || !_keptBundle.IsStatic || _keptBundle.FieldType != typeof(AssetBundle) || _keptBundle.GetValue(null) as AssetBundle || !System.IO.File.Exists(file)) return;
            harmony.Patch(load, new HarmonyMethod(typeof(IslandBuilds), nameof(BeforeLoad)));
            _bundle = AssetBundle.LoadFromFileAsync(file);
            _bundle.completed += _ =>
            {
                BeforeLoad();
                if (!_bundle.assetBundle) { _assets = true; return; }
                _bundle.assetBundle.LoadAllAssetsAsync<GameObject>().completed += __ => _assets = true;
            };
        }

        // The mod must not load it a second time. (Asked for before it is there, the engine finishes it at once.)
        private static void BeforeLoad()
        {
            if (_bundle != null && !(_keptBundle.GetValue(null) as AssetBundle)) _keptBundle.SetValue(null, _bundle.assetBundle);
        }

        private static IEnumerator Spread(Builder b, IEnumerator whole)
        {
            b.Under = true;
            try
            {
                IEnumerator steps = Steps(b, whole);
                while (steps.MoveNext()) yield return steps.Current;
            }
            finally { b.Under = false; }
        }

        private static IEnumerator Steps(Builder b, IEnumerator whole)
        {
            _placed = null;
            while (!b.Ready || (_bundle != null && !_assets)) yield return null;
            Func<object> call = Resumable.Call(b.Begins, whole) ?? (() => whole.MoveNext());
            bool hurry = false, looked = false;
            while (true)
            {
                b.Job = new Resumable.Job(call);
                b.Began = Time.unscaledTime;
                b.Steps = 0;
                b.Longest = 0;
                while (!b.Job.Finished)
                {
                    if (_placed != null && !looked)
                    {
                        looked = true;
                        hurry = _placed.Any(PlayerNear) || BoatNear(_placed);
                    }
                    if (looked && !hurry)
                    {
                        if (!b.Job.Begun || b.Steps == 1)
                            while (!b.Job.Finished && !Quiet() && b.On() && !(hurry = Time.unscaledTime - b.Began > Patience && !GameState.currentlyLoading && !GameState.justStarted)) yield return null;
                        hurry |= GameState.recovering || !b.On() || _placed.Any(PlayerNear);
                    }
                    if (b.Job.Finished) break;      // a save, or a move of the world, had it done at once
                    double share = Share();
                    if (!looked || hurry) Step(b, double.PositiveInfinity);
                    else if (share > 0.5) Step(b, share);
                    _still = !b.Job.Finished;
                    if (_still) yield return null;
                }
                _still = false;
                Resumable.Job job = b.Job;
                b.Job = null;
                if (job.Error != null) Fail(b);
                if (job.Error != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(job.Error).Throw();
                Report(b);
                if (!(bool)job.Result) yield break;
                yield return whole.Current;
            }
        }

        // ------------------------------------------------------------ the world's origin

        // A half-built island may have positions in hand, so the world is not moved under it.
        private static bool BeforeOrigin(FloatingOriginManager __instance)
        {
            if (!All.Any(b => b.Job != null && b.Job.Begun && !b.Job.Finished) || FloatingOriginManager.ShiftingThisFrame) return true;
            float beyond = Beyond(__instance);
            if (beyond <= 0f || GameState.waitingForShift) return true;
            if (beyond < Leeway && !GameState.recovering && !GameState.currentlyLoading && !GameState.justStarted) return false;
            // (Terra Incognita stands before its first island then, with nothing in hand.)
            if (!(_terra?.Job != null && _terra.Steps == 1 && All.Count(b => b.Job != null) == 1)) FinishAll();
            return true;
        }
    }
}
