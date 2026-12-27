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
        public const string PLUGIN_VERSION = "1.3.0";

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
        public static ConfigEntry<bool> StoreClothes;
        public static ConfigEntry<bool> CombineShadows;
        public static ConfigEntry<bool> CheaperRopes;
        public static ConfigEntry<bool> NoRopeShadows;
        public static ConfigEntry<bool> RestItems;
        public static ConfigEntry<bool> RestShops;
        public static ConfigEntry<bool> RunningWeight;
        public static ConfigEntry<bool> SteadyIslands;
        public static ConfigEntry<bool> NearSeaFloor;
        public static ConfigEntry<bool> LateOcean;
        public static ConfigEntry<bool> SharedOcean;
        public static ConfigEntry<bool> CheaperSkies;
        public static ConfigEntry<bool> NoHiddenShadows;
        public static ConfigEntry<bool> SkipSunkenLand;
        public static ConfigEntry<bool> LazyMods;
        public static ConfigEntry<bool> RestFood;
        public static ConfigEntry<bool> RestHammocks;
        public static ConfigEntry<bool> RestCargo;
        public static ConfigEntry<bool> OneCameraLookup;
        public static ConfigEntry<bool> SeparateShips;
        public static ConfigEntry<bool> RestWinches;
        public static ConfigEntry<bool> RestFittings;
        public static ConfigEntry<bool> RestFarScripts;
        public static ConfigEntry<bool> HoldFarEffects;
        public static ConfigEntry<bool> SlowSailShadows;
        public static ConfigEntry<bool> HoldCleanup;
        public static ConfigEntry<bool> QuietSaves;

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
            StoreClothes = Config.Bind("Rendering", "Keep spare clothes elsewhere", true, new ConfigDescription(
                "Each of the game's people carries all 700 pieces of clothing there are, and Unity goes through them whenever the ship they are on moves. " +
                "This keeps what nobody wears off the ship. Needs One mesh per person."));
            CombineShadows = Config.Bind("Rendering", "Combined ship shadows", true, new ConfigDescription(
                "Lanterns are costly because everything aboard is drawn again for the shadows of each one, piece by piece. The things lying " +
                "still on your ship cast theirs together instead. The shadows look the same."));
            CheaperRopes = Config.Bind("World", "Cheaper ropes", true, new ConfigDescription(
                "Works out the shape of a cloth rope in one go, and only when one of its ends has moved. Those out of sight are looked at a few times a second."));
            NoRopeShadows = Config.Bind("Rendering", "No rope shadows at night", false, new ConfigDescription(
                "Each lamp aboard throws the shadow of every rope near it. This leaves those out while the sun is down. It shows a little on deck."));
            RestItems = Config.Bind("World", "Rest items lying still", true, new ConfigDescription(
                "Shop goods out of reach and everything lying still aboard your ship stop checking every frame whether they have moved. They " +
                "wake when anything moves them or is done to them. At sea, what is out of reach or in a closed crate cannot be touched either."));
            RestShops = Config.Bind("World", "Rest shops and crates", true, new ConfigDescription(
                "Shop shelves with their goods out, and empty crates, stop working every frame. Things stowed in a crate are moved only " +
                "when the crate has moved."));
            RunningWeight = Config.Bind("World", "Running ship weight", true, new ConfigDescription(
                "The game weighs everything aboard anew at every physics step. This asks only what may have moved; the weight and balance are the same."));
            SteadyIslands = Config.Bind("World", "Steady far islands", true, new ConfigDescription(
                "The game moves every island on the horizon a little with each bob of your ship, which is surprisingly costly. This moves " +
                "one only when the difference would show, a tenth of a pixel."));
            NearSeaFloor = Config.Bind("Rendering", "Sea floor in reach only", true, new ConfigDescription(
                "The ocean draws the sea floor of every island in the world into its depth maps each frame, though the maps reach only a " +
                "kilometre around you. This draws those in reach. The sea looks the same."));
            LateOcean = Config.Bind("Rendering", "Ocean with the drawing", true, new ConfigDescription(
                "Hands the ocean's work to the graphics card when the camera starts to draw rather than among the scripts, so Unity " +
                "brings what moved up to date once a frame, not twice. The sea looks the same."));
            SharedOcean = Config.Bind("Rendering", "Ocean figures once a frame", true, new ConfigDescription(
                "Every patch of the ocean in view works out for itself, each frame, where the maps of its waves, foam and depth lie. This " +
                "works it out once for all of them. The sea looks the same."));
            CheaperSkies = Config.Bind("Rendering", "Mix the sky in place", true, new ConfigDescription(
                "The game makes and destroys several materials a frame to mix the colours of the sky. This mixes them in the ones it has. The sky looks the same."));
            NoHiddenShadows = Config.Bind("Rendering", "No shadows of people below deck", true, new ConfigDescription(
                "Someone below deck, out of your sight, still casts a shadow for the sun, which no light there shows. This leaves it out " +
                "until you can see them. Needs \"One mesh per person\"."));
            SkipSunkenLand = Config.Bind("Rendering", "Skip sunken land", true, new ConfigDescription(
                "The game lowers far islands deep into the sea, out of sight, but their ground, rocks and houses are still got ready for drawing every frame. " +
                "This switches them off until the island comes up again. You can walk on it all the same."));
            LazyMods = Config.Bind("World", "Small jobs of other mods less often", true, new ConfigDescription(
                "Cape Mercy and Tamarack see to their lamps, sounds and people in every frame, however far away you are, and Breathing Lateens looks for " +
                "ropes near where you look. This lets those jobs wait a few frames: the islands' only while they are over 30 km away."));
            RestFood = Config.Bind("World", "Food once a second", true, new ConfigDescription(
                "The game dries and spoils every piece of food a tiny bit in every frame. This does it once a second, by as much as the time that went by. " +
                "Food that is cooking, warm, in hand or looked at stays as it was."));
            RestHammocks = Config.Bind("World", "Still hammocks out of sight", true, new ConfigDescription(
                "Hanging Hammocks swings every hammock in every frame. This stops those you cannot see."));
            RestCargo = Config.Bind("World", "Cargo wetness in turns", true, new ConfigDescription(
                "EconomyOverhaul checks each piece of cargo every two seconds, but counts down to that in every frame. This has cargo lying still " +
                "aboard count in every eighth frame. It gets wet and dries as fast as before."));
            SeparateShips = Config.Bind("World", "Ships apart from the world", true, new ConfigDescription(
                "The game keeps everything in one big tree, which Unity goes through again and again as long as something in it moves. This keeps " +
                "the ships that are out sailing apart from it."));
            OneCameraLookup = Config.Bind("World", "Look up the camera once", true, new ConfigDescription(
                "The game and its mods ask Unity for the main camera dozens of times a frame, and Unity searches for it each time. This " +
                "searches once a frame and gives everyone the answer."));
            HoldFarEffects = Config.Bind("Rendering", "Hold flames and smoke far off", true, new ConfigDescription(
                "The flame of every lamp on every island flickers all the time, however far away. This holds flames, smoke and spray that " +
                "are over 300 m away and not on screen, or too small to see, and sounds out of earshot. They go on as soon as you can see or hear them."));
            RestWinches = Config.Bind("World", "Rest winches", true, new ConfigDescription(
                "Every winch asks several times a frame whether somebody turns it. This stops those that nobody looks at or works."));
            RestFittings = Config.Bind("World", "Rest doors and bollards", true, new ConfigDescription(
                "Doors, bollards, signs, ladders and fenders, everywhere in the world, ask all the time whether they are looked at or touched. " +
                "This stops each until it is."));
            RestFarScripts = Config.Bind("World", "Far islands take turns", true, new ConfigDescription(
                "Every island asks all the time how far off you are, with its harbour, birds and bushes. This has those kilometres away do it several times a second."));
            SlowSailShadows = Config.Bind("World", "Sail shadows less often", true, new ConfigDescription(
                "The game works out how much your sails take the wind from each other about ten times a second. This does it two or three times."));
            HoldCleanup = Config.Bind("Memory", "Clean up memory less often", true, new ConfigDescription(
                "Unity stops the game for 30-50 ms every several seconds to find memory it can use again. This lets 256 MB to 1 GB pile up first, " +
                "by how much the computer has, and cleans up while you sleep or the game is paused. Does nothing with less than 11 GB."));
            QuietSaves = Config.Bind("Memory", "Shorter autosaves", true, new ConfigDescription(
                "After each autosave the game looks for things it no longer uses, half a second of standing still. This leaves that " +
                "until you next sleep or pause. The save itself is the same."));
            CoreAffinity.Apply();
            Cores.SettingChanged += (s, e) => CoreAffinity.Apply();
            CustomCores.SettingChanged += (s, e) => CoreAffinity.Apply();

            _harmony = new Harmony(PLUGIN_ID);
            // One at a time, so a part the game no longer matches does not take the others with it.
            Install("memory", () => Memory.Install(_harmony));
            Install("camera", () => MainCamera.Install(_harmony));
            Install("outline pass", () => OutlinePass.Install(_harmony));
            Install("ropes", () => Ropes.Install(_harmony));
            Install("ship shadows", () => ShipShadows.Install(_harmony));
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
                Install("skies", () => Skies.Install(_harmony));
                Install("food", () => Food.Install(_harmony));
                Install("hammocks", () => Hammocks.Install(_harmony));
                Install("winches", () => Winches.Install(_harmony));
                Install("fittings' others", Fittings.CheckOthers);
                Install("far scripts", () => FarScripts.Install(_harmony));
                Install("cargo", () => Cargo.Install(_harmony));
                Install("free ships", () => FreeShips.Install(_harmony));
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
            Memory.Update,
            TinyThings.Update,
            SunkenLand.Update,
            Food.Update,
            Cargo.Update,
            RestingItems.Update,
            Winches.Update,
            Fittings.Update,
            OtherMods.Update,
            FarScripts.Update,
            FarEffects.Update,
            Shops.Update,
            Crates.Update,
            Ropes.Update,
            ShipShadows.Update,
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
            Undo(report, "free ships", FreeShips.Clear);
            Undo(report, "patches", () => _harmony?.UnpatchSelf());
            Undo(report, "camera", MainCamera.Clear);
            Undo(report, "memory", Memory.Clear);
            Undo(report, "paint camera", OutlinePass.RestorePaintCamera);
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
            Undo(report, "ropes", Ropes.Clear);
            Undo(report, "far islands", FarIslands.Clear);
            Undo(report, "sea floor", SeaFloor.Clear);
            Undo(report, "sunken land", SunkenLand.Clear);
            Undo(report, "food", Food.Clear);
            Undo(report, "other mods", OtherMods.Clear);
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
