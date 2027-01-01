using BepInEx;
using HarmonyLib;
using System;
using System.Collections.Generic;

namespace SailwindPerformance
{
    /// <summary>
    /// Makes the game run faster without changing how it plays or looks. Each change has its own switch, which
    /// applies live from the F1 menu. Findings behind them: docs/Performance.md in the Virtual Crew repository.
    /// </summary>
    [BepInPlugin(PLUGIN_ID, PLUGIN_NAME, PLUGIN_VERSION)]
    public partial class Plugin : BaseUnityPlugin
    {
        public const string PLUGIN_ID = "com.johngilb.sailwindperformance";
        public const string PLUGIN_NAME = "Sailwind Performance";
        public const string PLUGIN_VERSION = "1.4.0";

        public static Plugin Instance { get; private set; }
        public static BepInEx.Logging.ManualLogSource Log;

        /// <summary>1 for the copy BepInEx loaded; the Virtual Crew harness sets 2, 3, ... on each hot-reloaded copy before it starts.</summary>
        internal static int Generation = 1;

        /// <summary>Parts that were left out ("part: message"). The rest of the mod still runs.</summary>
        internal static readonly List<string> PatchFailures = new List<string>();

        private Harmony _harmony;
        private bool _stopped;

        private void Awake()
        {
            Instance = this;
            Log = Logger;

            BindSettings();
            CoreAffinity.Apply();
            Cores.SettingChanged += (s, e) => CoreAffinity.Apply();
            CustomCores.SettingChanged += (s, e) => CoreAffinity.Apply();

            _harmony = new Harmony(PLUGIN_ID);
            // One at a time, so a part the game no longer matches does not take the others with it.
            Install("memory", () => Memory.Install(_harmony));
            Install("camera", () => MainCamera.Install(_harmony));
            Install("outline pass", () => OutlinePass.Install(_harmony));
            Install("ropes", () => Ropes.Install(_harmony));
            Install("still ropes", () => StillRopes.Install(_harmony));
            Install("ship shadows", () => ShipShadows.Install(_harmony));
            Install("lamps", () => Lamps.Install(_harmony));
            Install("resting items", () => RestingItems.Install(_harmony));
            Install("fittings", () => Fittings.Install(_harmony));
            Install("sail shadows", () => SailShadows.Install(_harmony));
            Install("ship weight", () => ShipWeight.Install(_harmony));
            Install("shops", () => Shops.Install(_harmony));
            Install("crates", () => Crates.Install(_harmony));
            Install("sea floor", () => SeaFloor.Install(_harmony));
            Install("ocean timing", () => OceanTiming.Install(_harmony));
            Install("ocean patches", () => OceanPatches.Install(_harmony));
            Install("waves", () => Waves.Install(_harmony));
            Install("sunken land", () => SunkenLand.Install(_harmony));
            Install("far islands", () => FarIslands.Install(_harmony));

            bool jobs = Array.Exists(Environment.GetCommandLineArgs(), a => a.Equals("-force-gfx-jobs", StringComparison.OrdinalIgnoreCase));
            Log.LogInfo(jobs ? "Graphics jobs: requested on the command line."
                : "Graphics jobs: off. For more speed, add  -force-gfx-jobs legacy  to the game's Steam launch options (experimental in this Unity version).");
        }

        private static void Install(string what, Action install)
        {
            try { install(); }
            catch (Exception e)
            {
                PatchFailures.Add(what + ": " + (e.InnerException ?? e).Message);
                Log.LogError("Left out " + what + ": " + (e.InnerException ?? e));
            }
        }

        private float _nextCameraCheck;
        private bool _peopleInstalled;

        private void Update()
        {
            if (_stopped) return;
            if (!_peopleInstalled)
            {
                _peopleInstalled = true;   // by the first frame every other mod is there
                Install("people", () => People.Install(_harmony));
                Install("other mods", () => OtherMods.Install(_harmony));
                Install("Harun Ship's paint", () => HarunPaint.Install(_harmony));
                Install("Swan's files", () => SwanFiles.Install(_harmony));
                Install("other mods' searches", () => ModSearches.Install(_harmony));
                Install("other mods' turns", () => ModSearches.InstallTurns(_harmony));
                Install("skies", () => Skies.Install(_harmony));
                Install("food", () => Food.Install(_harmony));
                Install("hammocks", () => Hammocks.Install(_harmony));
                Install("winches", () => Winches.Install(_harmony));
                Install("fittings' others", Fittings.CheckOthers);
                Install("ropes of others", Ropes.FindOthers);
                Install("still ropes of others", () => StillRopes.FindOthers(_harmony));
                Install("far scripts", () => FarScripts.Install(_harmony));
                Install("cargo", () => Cargo.Install(_harmony));
                Install("free ships", () => FreeShips.Install(_harmony));
                Install("island builds", () => IslandBuilds.Install(_harmony));
                Install("Cape Mercy arrivals", () => CapeArrivals.Install(_harmony));
                Install("Cape Mercy", () => FarIslands.InstallCapeMercy(_harmony));
            }
            foreach (Action part in Parts) Run(part);
            if (UnityEngine.Time.unscaledTime < _nextCameraCheck) return;
            _nextCameraCheck = UnityEngine.Time.unscaledTime + 1f;
            OutlinePass.UpdatePaintCamera();
        }

        private static readonly Action[] Parts =
        {
            MainCamera.Update,
            JobWorkers.Update,
            Memory.Update,
            TinyThings.Update,
            Hidden.Update,
            SunkenLand.Update,
            Food.Update,
            Cargo.Update,
            RestingItems.Update,
            Winches.Update,
            Fittings.Update,
            OtherMods.Update,
            GuiLayout.Update,
            StillRopes.Update,
            ItemParts.Update,
            FarScripts.Update,
            FarEffects.Update,
            Shops.Update,
            Crates.Update,
            Ropes.Update,
            Lamps.Update,
            ShipShadows.Update,
            IslandBuilds.Update,
            Notice.Update,
        };
        private static int _failures;

        // One that fails does not keep the others from their work.
        private static void Run(Action part)
        {
            try { part(); }
            catch (Exception e)
            {
                if (_failures++ < 20) Log.LogError("Update of " + part.Method.DeclaringType?.Name + " failed: " + e);
            }
        }

        private void FixedUpdate()
        {
            if (!_stopped) FreeShips.FixedUpdate();
        }

        private void LateUpdate()
        {
            if (!_stopped) Cargo.LateUpdate();
        }

        // The game closes: nothing needs putting back, and what islands are still being built stand on is going away.
        private bool _quitting;
        private void OnApplicationQuit()
        {
            _quitting = true;
            // Except this: with collecting switched off, Unity's Mono never wakes the thread it then waits 40 s for.
            try { Memory.Clear(); }
            catch (Exception e) { Log.LogError("Collecting memory was not switched on again: " + e); }
        }

        private void OnDestroy()
        {
            if (_quitting) _stopped = true;
            else Stop();
        }

        /// <summary>
        /// Stops this copy of the mod and puts everything back as the game has it. Used by the Virtual Crew harness's hot
        /// reload; returns what was done.
        /// </summary>
        internal List<string> Teardown()
        {
            List<string> report = Stop();
            if (Instance == this) Instance = null;
            Destroy(this);
            return report;
        }

        private List<string> Stop()
        {
            var report = new List<string>();
            if (_stopped) return report;
            _stopped = true;
            Undo(report, "free ships", FreeShips.Clear);
            Undo(report, "island builds", IslandBuilds.Clear);
            Undo(report, "notice", Notice.Clear);
            Undo(report, "patches", () => _harmony?.UnpatchSelf());
            Undo(report, "camera", MainCamera.Clear);
            Undo(report, "worker threads", JobWorkers.Clear);
            Undo(report, "memory", Memory.Clear);
            Undo(report, "paint camera", OutlinePass.RestorePaintCamera);
            Undo(report, "item parts", ItemParts.Clear);
            Undo(report, "hidden things", Hidden.Clear);
            Undo(report, "tiny things", TinyThings.Clear);
            Undo(report, "people", People.Clear);
            Undo(report, "ship shadows", ShipShadows.Clear);
            Undo(report, "resting items", RestingItems.Clear);
            Undo(report, "far effects", FarEffects.Clear);
            Undo(report, "winches", Winches.Clear);
            Undo(report, "fittings", Fittings.Clear);
            Undo(report, "far scripts", FarScripts.Clear);
            Undo(report, "cargo", Cargo.Clear);
            Undo(report, "sail shadows", SailShadows.Clear);
            Undo(report, "ship weight", ShipWeight.Clear);
            Undo(report, "shops", Shops.Clear);
            Undo(report, "crates", Crates.Clear);
            Undo(report, "still ropes", StillRopes.Clear);
            Undo(report, "ropes", Ropes.Clear);
            Undo(report, "lamps", Lamps.Clear);
            Undo(report, "far islands", FarIslands.Clear);
            Undo(report, "sea floor", SeaFloor.Clear);
            Undo(report, "sunken land", SunkenLand.Clear);
            Undo(report, "food", Food.Clear);
            Undo(report, "other mods", OtherMods.Clear);
            Undo(report, "other mods' searches", ModSearches.Clear);
            Undo(report, "windows", GuiLayout.Clear);
            Undo(report, "skies", Skies.Clear);
            Undo(report, "ocean timing", OceanTiming.Clear);
            Undo(report, "ocean patches", OceanPatches.Clear);
            Undo(report, "waves", Waves.Clear);
            Undo(report, "cores", CoreAffinity.Restore);
            return report;
        }

        // One at a time, so a failure does not leave the rest in place.
        private static void Undo(List<string> report, string what, Action undo)
        {
            try { undo(); report.Add("undid " + what); }
            catch (Exception e)
            {
                report.Add(what + " failed: " + e.Message);
                Log.LogError("Could not undo " + what + ": " + e);
            }
        }
    }
}
