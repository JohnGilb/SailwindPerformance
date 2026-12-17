using BepInEx;
using BepInEx.Configuration;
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
    public class Plugin : BaseUnityPlugin
    {
        public const string PLUGIN_ID = "com.johngilb.sailwindperformance";
        public const string PLUGIN_NAME = "Sailwind Performance";
        public const string PLUGIN_VERSION = "1.2.0";

        public static Plugin Instance { get; private set; }
        public static BepInEx.Logging.ManualLogSource Log;

        /// <summary>1 for the copy BepInEx loaded; the Virtual Crew harness sets 2, 3, ... on each hot-reloaded copy before it starts.</summary>
        internal static int Generation = 1;

        /// <summary>Parts that were left out ("part: message"). The rest of the mod still runs.</summary>
        internal static readonly List<string> PatchFailures = new List<string>();

        public static ConfigEntry<CoreMode> Cores;
        public static ConfigEntry<string> CustomCores;
        public static ConfigEntry<bool> SkipIdleOutline;
        public static ConfigEntry<bool> SkipPaintCamera;
        public static ConfigEntry<float> SkipUnderPixels;
        public static ConfigEntry<bool> MergePeople;
        public static ConfigEntry<bool> CheaperRopes;
        public static ConfigEntry<bool> RestItems;
        public static ConfigEntry<bool> RestShops;

        private Harmony _harmony;
        private bool _stopped;

        private void Awake()
        {
            Instance = this;
            Log = Logger;

            Cores = Config.Bind("Processor", "Cores", CoreMode.Auto, new ConfigDescription(
                "Which processor cores the game may use.\n" +
                "Auto = on a processor whose cores are split into separate groups (most Ryzen 9 and some others), keep the game on one " +
                "group, where its threads can work together quickly. Other processors are left alone.\n" +
                "Off = leave it to Windows. Custom = use the mask below."));
            CustomCores = Config.Bind("Processor", "Custom core mask", "0x0", new ConfigDescription(
                "Only for Cores = Custom: the logical processors to use, as a hexadecimal mask (0x555 = the first six cores, one thread each)."));
            SkipIdleOutline = Config.Bind("Rendering", "Skip idle outline pass", true, new ConfigDescription(
                "The game draws an extra camera for item outlines even when nothing is outlined. This skips it then."));
            SkipPaintCamera = Config.Bind("Rendering", "Skip paint camera", true, new ConfigDescription(
                "The hull painting and cleaning camera runs every frame although painting does not need it. This switches it off."));
            SkipUnderPixels = Config.Bind("Rendering", "Skip island details under pixels", 2f, new ConfigDescription(
                "Distant islands are drawn down to the last crate and finger, most of them smaller than a pixel. Those smaller than this " +
                "many pixels on screen are skipped. Looking through a spyglass brings them back. 0 = draw everything.",
                new AcceptableValueRange<float>(0f, 10f)));
            MergePeople = Config.Bind("Rendering", "One mesh per person", true, new ConfigDescription(
                "The game's people are made of 13 to 17 separate meshes each. This draws each person as one."));
            CheaperRopes = Config.Bind("World", "Cheaper ropes", true, new ConfigDescription(
                "Works out the shape of a cloth rope in one go, and only when one of its ends has moved."));
            RestItems = Config.Bind("World", "Rest items lying still", true, new ConfigDescription(
                "Shop goods and stowed cargo that lie still out of reach stop checking every frame whether they have moved. They wake when " +
                "you come near or anything moves them."));
            RestShops = Config.Bind("World", "Rest shops and crates", true, new ConfigDescription(
                "Shop shelves with their goods out, and empty crates, stop working every frame. Things stowed in a crate are moved only " +
                "when the crate has moved."));
            CoreAffinity.Apply();
            Cores.SettingChanged += (s, e) => CoreAffinity.Apply();
            CustomCores.SettingChanged += (s, e) => CoreAffinity.Apply();

            _harmony = new Harmony(PLUGIN_ID);
            // One at a time, so a part the game no longer matches does not take the others with it.
            Install("outline pass", () => OutlinePass.Install(_harmony));
            Install("ropes", () => Ropes.Install(_harmony));
            Install("resting items", () => RestingItems.Install(_harmony));
            Install("shops", () => Shops.Install(_harmony));
            Install("crates", () => Crates.Install(_harmony));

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
            }
            TinyThings.Update();
            RestingItems.Update();
            Shops.Update();
            Crates.Update();
            Ropes.Update();
            if (UnityEngine.Time.unscaledTime < _nextCameraCheck) return;
            _nextCameraCheck = UnityEngine.Time.unscaledTime + 1f;
            OutlinePass.UpdatePaintCamera();
        }

        private void OnDestroy() => Stop();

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
            Undo(report, "patches", () => _harmony?.UnpatchSelf());
            Undo(report, "paint camera", OutlinePass.RestorePaintCamera);
            Undo(report, "tiny things", TinyThings.Clear);
            Undo(report, "people", People.Clear);
            Undo(report, "resting items", RestingItems.Clear);
            Undo(report, "shops", Shops.Clear);
            Undo(report, "crates", Crates.Clear);
            Undo(report, "ropes", Ropes.Clear);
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
