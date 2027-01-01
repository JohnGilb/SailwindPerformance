using BepInEx.Configuration;
using HarmonyLib;
using System;
using System.Collections.Generic;
using System.Linq;

namespace SailwindPerformance
{
    /// <summary>
    /// The settings, under headings that say what a player would notice if one of them misbehaves. The configuration menu shows
    /// the headings, and the settings under each, in the order they are bound here: the likeliest causes first.
    /// </summary>
    public partial class Plugin
    {
        // The settings file is sorted by heading, hence the numbers. None of = \ " ' [ ] is allowed in one.
        private const string Safe = "1. Safe to leave on";
        private const string Looks = "2. If something looks wrong";
        private const string Acts = "3. If something acts wrong";
        private const string Mods = "4. Other mods";
        private const string Computer = "5. Processor and memory";
        internal const string GameLoad = "6. Game Load";
        internal const string ModLoad = "7. Mod Load";
        private const string Noticed = "8. Behavior changes you will notice";

        /// <summary>One setting for several mods, until each got its own.</summary>
        private const string SmallJobs = "Small jobs of other mods less often";

        /// <summary>The headings up to 1.2.</summary>
        private static readonly string[] OldHeadings = { "Processor", "Rendering", "World", "Memory" };

        public static ConfigEntry<bool> SkipIdleOutline;
        public static ConfigEntry<bool> SkipPaintCamera;
        public static ConfigEntry<bool> LateOcean;
        public static ConfigEntry<bool> SharedOcean;
        public static ConfigEntry<bool> OneCameraLookup;
        public static ConfigEntry<bool> RestDebugKeys;

        public static ConfigEntry<bool> MergePeople;
        public static ConfigEntry<bool> StoreClothes;
        public static ConfigEntry<bool> StillFarCrew;
        public static ConfigEntry<bool> NoHiddenShadows;
        public static ConfigEntry<bool> CombineShadows;
        public static ConfigEntry<bool> NoRopeShadows;
        public static ConfigEntry<bool> CheaperRopes;
        public static ConfigEntry<bool> StillRopePictures;
        public static ConfigEntry<bool> MergeItemParts;
        public static ConfigEntry<bool> SkipSunkenLand;
        public static ConfigEntry<bool> SteadyIslands;
        public static ConfigEntry<float> SkipUnderPixels;
        public static ConfigEntry<bool> SimpleFarLamps;
        public static ConfigEntry<bool> SkipHidden;
        public static ConfigEntry<bool> HoldFarEffects;
        public static ConfigEntry<bool> CheaperSkies;
        public static ConfigEntry<bool> NearSeaFloor;

        public static ConfigEntry<bool> SimplerLights;
        public static ConfigEntry<bool> NoMoonShadows;
        public static ConfigEntry<float> SkipAboardUnderPixels;

        public static ConfigEntry<bool> SeparateShips;
        public static ConfigEntry<bool> SeparateLand;
        public static ConfigEntry<bool> RestItems;
        public static ConfigEntry<bool> RunningWeight;
        public static ConfigEntry<bool> RestShops;
        public static ConfigEntry<bool> RestFarScripts;
        public static ConfigEntry<bool> RestWinches;
        public static ConfigEntry<bool> RestFittings;
        public static ConfigEntry<bool> SlowSailShadows;
        public static ConfigEntry<bool> RestFood;

        public static ConfigEntry<bool> FewerRopeSearches;
        public static ConfigEntry<bool> RestCapeMercy;
        public static ConfigEntry<bool> RestCargo;
        public static ConfigEntry<bool> RestHammocks;
        public static ConfigEntry<bool> OneHookCheck;
        public static ConfigEntry<bool> OneGuiPass;
        public static ConfigEntry<bool> FewerBundleChecks;
        public static ConfigEntry<bool> OnlyCustomItems;
        public static ConfigEntry<bool> RestRopePauser;
        public static ConfigEntry<bool> RestPlanets;
        public static ConfigEntry<bool> RestRadios;
        public static ConfigEntry<bool> RestCigarBoxes;
        public static ConfigEntry<bool> ShowLoading;
        public static ConfigEntry<bool> LaterAutosaves;
        public static ConfigEntry<bool> UnpackedCopies;
        internal const string UnpackedName = "Unpacked copies of mod files";
        internal const string ShortPathName = "Fewer file searches while launching";
        internal const string LateSavesName = "Write settings files once while launching";
        public static ConfigEntry<bool> QuickHarunPaint;
        public static ConfigEntry<bool> QuickSwanFiles;
        public static ConfigEntry<bool> SpreadCape;
        public static ConfigEntry<bool> LateCapeSounds;
        public static ConfigEntry<bool> CapePeopleInTurn;
        public static ConfigEntry<bool> SpreadTamarack;
        public static ConfigEntry<bool> SpreadTerra;
        public static ConfigEntry<bool> EarlyTerraModels;
        /// <summary>One for each mod whose files are slow to open, by the mod's name. They are found as the mods load.</summary>
        internal static readonly Dictionary<string, ConfigEntry<bool>> UnpackedFor = new Dictionary<string, ConfigEntry<bool>>();
        public static ConfigEntry<float> SpreadShare;

        public static ConfigEntry<CoreMode> Cores;
        public static ConfigEntry<string> CustomCores;
        public static ConfigEntry<bool> FewerWorkers;
        public static ConfigEntry<bool> HoldCleanup;
        public static ConfigEntry<bool> QuietSaves;

        /// <summary>Read by the configuration menu, which finds it by this name. A higher order comes first.</summary>
        internal sealed class ConfigurationManagerAttributes
        {
            public int? Order;
            public bool? ReadOnly;
            public bool? HideDefaultButton;
            public Action<ConfigEntryBase> CustomDrawer;
        }

        private int _order;
        private string _graphicsJobs;
        private bool _graphicsJobsFine;
        private Dictionary<ConfigDefinition, string> _unclaimed;
        private readonly List<ConfigDefinition> _carried = new List<ConfigDefinition>();

        private void BindSettings()
        {
            _order = 1000;
            bool save = Config.SaveOnConfigSet;
            Config.SaveOnConfigSet = false;   // once at the end, not for each
            try
            {
                // What the file holds and nothing has asked for yet; BepInEx keeps it to itself.
                _unclaimed = AccessTools.Property(typeof(ConfigFile), "OrphanedEntries")?.GetValue(Config, null) as Dictionary<ConfigDefinition, string>;
                if (_unclaimed == null) Log.LogWarning("Settings saved by an older version could not be read; they start at their defaults.");

                BindSafe();
                BindLooks();
                BindActs();
                BindMods();
                BindComputer();
                BindGameLoad();
                BindModLoad();
                BindNoticed();
                // Only now: several settings may take over the same one.
                foreach (ConfigDefinition from in _carried) _unclaimed.Remove(from);
            }
            finally { Config.SaveOnConfigSet = save; }
            Config.Save();
        }

        private void BindSafe()
        {
            SkipIdleOutline = Setting(Safe, "Skip idle outline pass", true,
                "The game draws an extra camera for item outlines even when nothing is outlined. This skips it then.");
            SkipPaintCamera = Setting(Safe, "Skip paint camera", true,
                "The hull painting and cleaning camera runs every frame although painting does not need it. This switches it off.");
            LateOcean = Setting(Safe, "Ocean with the drawing", true,
                "Hands the ocean's work to the graphics card when the camera starts to draw rather than among the scripts, so Unity " +
                "brings what moved up to date once a frame, not twice. The sea looks the same.");
            SharedOcean = Setting(Safe, "Ocean figures once a frame", true,
                "Every patch of the ocean in view works out for itself, each frame, where the maps of its waves, foam and depth lie. This " +
                "works it out once for all of them. The sea looks the same.");
            OneCameraLookup = Setting(Safe, "Look up the camera once", true,
                "The game and its mods ask Unity for the main camera dozens of times a frame, and Unity searches for it each time. This " +
                "searches once a frame and gives everyone the answer.");
            RestDebugKeys = Setting(Safe, "Rest the debugging keys", true,
                "The game looks for its own debugging keys in every frame. This has it look only while a key is pressed.", was: SmallJobs);
        }

        private void BindLooks()
        {
            MergePeople = Setting(Looks, "One mesh per person", true,
                "Turn off if people have parts missing, wear the wrong clothes or appear twice.\n" +
                "The game's people are made of 13 to 17 separate meshes each. This draws each person as one.");
            StoreClothes = Setting(Looks, "Keep spare clothes elsewhere", true,
                "Turn off if people wear the wrong clothes or none.\n" +
                "Each of the game's people carries all 700 pieces of clothing there are, and Unity goes through them whenever the ship they are on moves. " +
                "This keeps what nobody wears off the ship. Needs One mesh per person.");
            StillFarCrew = Setting(Looks, "Far crews stand still", true,
                "Turn off if the crew of another ship is missing, appears twice or stands in the wrong place.\n" +
                "The crews of your other ships, in Virtual Crew, are bent into their pose again each frame. This shows them, once they are too small " +
                "to see them breathe, as they stood within the last second. Needs One mesh per person.");
            NoHiddenShadows = Setting(Looks, "No shadows of people below deck", true,
                "Turn off if somebody's shadow is missing, near an open hatch for example.\n" +
                "Someone below deck, out of your sight, still casts a shadow for the sun, which no light there shows. This leaves it out " +
                "until you can see them. Needs One mesh per person.");
            CombineShadows = Setting(Looks, "Combined ship shadows", true,
                "Turn off if shadows aboard are missing, in the wrong place or left behind by something you moved.\n" +
                "Lanterns are costly because everything aboard is drawn again for the shadows of each one, piece by piece. The things lying " +
                "still on your ship cast theirs together instead.");
            NoRopeShadows = Setting(Looks, "No rope shadows at night", false,
                "Turn off to have the shadows of ropes at night.\n" +
                "Each lamp aboard throws the shadow of every rope near it. This leaves those out while the sun is down. It shows a little on deck.");
            CheaperRopes = Setting(Looks, "Cheaper ropes", true,
                "Turn off if ropes hang oddly, lag behind the sails or miss their ends.\n" +
                "Works out the shape of a cloth rope in one go, and only when one of its ends has moved. Those out of sight are looked at a few times a second.");
            SimpleFarLamps = Setting(Looks, "Simple light from far lanterns", false,
                "Turn off if ships across the harbour glow too much at night.\n" +
                "Each lantern has everything in its reach drawn once more, which on a laden ship is hundreds of things. This works out the light of " +
                "lanterns over 80 m away in a simpler way, together with the rest. It shows: their light also reaches sails and quays through the decks, " +
                "and small lamps no longer light the hull. A gain where such ships lie in view at night. Looking through a spyglass brings the full light back.");
            SkipSunkenLand = Setting(Looks, "Skip sunken land", true,
                "Turn off if an island, or part of one, is missing or appears suddenly.\n" +
                "The game lowers far islands deep into the sea, out of sight, but their ground, rocks and houses are still got ready for drawing every frame. " +
                "This switches them off until the island comes up again. You can walk on it all the same.");
            SteadyIslands = Setting(Looks, "Steady far islands", true,
                "Turn off if islands on the horizon jump or sit at the wrong height.\n" +
                "The game moves every island on the horizon a little with each bob of your ship, which is surprisingly costly. This moves " +
                "one only when the difference would show, a tenth of a pixel.");
            SkipUnderPixels = Setting(Looks, "Skip island details under pixels", 2f,
                "Set to 0 if small things on distant islands or ships are missing or flicker.\n" +
                "Distant islands are drawn down to the last crate and finger, most of them smaller than a pixel. Those smaller than this " +
                "many pixels on screen are skipped. Looking through a spyglass brings them back. 0 = draw everything.",
                new AcceptableValueRange<float>(0f, 10f));
            SkipHidden = Setting(Looks, "Skip what is hidden", true,
                "Turn off if things or shadows appear late as you come round a corner, or are missing.\n" +
                "Everything in the direction you look is got ready for drawing, also what is behind a house or below a deck. This finds out several " +
                "times a second what is wholly hidden and skips it, unless its shadow can be seen. It helps most in busy harbours. It rests while you " +
                "look through a spyglass.");
            HoldFarEffects = Setting(Looks, "Hold flames and smoke far off", true,
                "Turn off if flames, smoke, spray or gulls stand still or are missing, or a sound does not come back.\n" +
                "The flame of every lamp on every island flickers all the time, however far away. This holds flames, smoke and spray that " +
                "are over 300 m away and not on screen, or too small to see, and sounds out of earshot. They go on as soon as you can see or hear them.");
            MergeItemParts = Setting(Looks, "Draw still parts of items as one", true,
                "Turn off if a part of an item aboard is missing, doubled, or late to move.\n" +
                "Clocks, compasses and the like are made of a dozen or more parts, each drawn by itself. This draws those of one item that lie still and have the same paint in one go, until one of them moves.");
            StillRopePictures = Setting(Looks, "Still ropes as plain things", true,
                "Turn off if a rope is missing, doubled, or hangs still while it should move.\n" +
                "Unity bends every point of every rope anew in each frame. This draws a rope that keeps its shape as a plain thing of that shape, until it is bent again.");
            CheaperSkies = Setting(Looks, "Mix the sky in place", true,
                "Turn off if the sky, the light or the weather has the wrong colours or does not change.\n" +
                "The game makes and destroys several materials a frame to mix the colours of the sky. This mixes them in the ones it has.");
            NearSeaFloor = Setting(Looks, "Sea floor in reach only", true,
                "Turn off if waves run through land, or shallow water looks deep.\n" +
                "The ocean draws the sea floor of every island in the world into its depth maps each frame, though the maps reach only a " +
                "kilometre around you. This draws those in reach.");
        }

        private void BindNoticed()
        {
            SimplerLights = Setting(Noticed, "Simpler Lights", false,
                "Turn on if nights are slow on a ship with many lanterns.\n" +
                "Only the 4 lanterns nearest to you cast shadows, and each thing is lit fully by the 4 strongest lamps on it; the light of the " +
                "others is worked out in a simpler way. What you will notice: the deck looks a little duller and flatter at night, and some " +
                "light shines through walls, decks and the hull.");
            NoMoonShadows = Setting(Noticed, "No shadows by moonlight", false,
                "Turn on if moonlit nights are slow on a ship full of things.\n" +
                "To cast shadows, the moon has the ship and everything aboard drawn once more. What you will notice: sails, masts and people " +
                "cast no shadow on a moonlit deck, and the moon shines below deck too. Lanterns cast theirs as before.");
            SkipAboardUnderPixels = Setting(Noticed, "Skip item details aboard under pixels", 0f,
                "Set to 4 or more if a ship full of things is slow, most of all at night.\n" +
                "Knobs, clock gears, cheeses and the like are drawn from one end of your ship to the other, each by itself, however small they " +
                "look. This skips parts of items aboard smaller than this many pixels on screen. What you will notice: at 4 hardly anything; " +
                "at 10 small marks on things near you go missing, such as the pointer on a knob. 0 = draw everything.",
                new AcceptableValueRange<float>(0f, 10f));
        }

        private void BindActs()
        {
            SeparateShips = Setting(Acts, "Ships apart from the world", true,
                "Turn off if a ship, or something aboard, jumps or is in the wrong place, or if another mod does not find your ship.\n" +
                "The game keeps everything in one big tree, which Unity goes through again and again as long as something in it moves. This keeps " +
                "the ships that are out sailing apart from it.");
            SeparateLand = Setting(Acts, "Far islands apart from the world", true,
                "Turn off if an island is missing or in the wrong place, or another mod does not find an island or a ship.\n" +
                "Does the same with islands over 5 km away, and with ships laid up that far off. They are back in the tree by 4 km.");
            RestItems = Setting(Acts, "Rest items lying still", true,
                "Turn off if you cannot point at or pick up an item, an item hangs in the air, or cargo goes missing.\n" +
                "Shop goods out of reach and everything lying still aboard your ship stop checking every frame whether they have moved. They " +
                "wake when anything moves them or is done to them. At sea, what is out of reach or in a closed crate cannot be touched either.");
            RunningWeight = Setting(Acts, "Running ship weight", true,
                "Turn off if the ship floats too high or too low, or leans the wrong way for her cargo.\n" +
                "The game weighs everything aboard anew at every physics step. This asks only what may have moved; the weight and balance are the same.");
            RestShops = Setting(Acts, "Rest shops and crates", true,
                "Turn off if a shop's goods are missing or cannot be bought, or a crate does not give out what is in it.\n" +
                "Shop shelves with their goods out, and empty crates, stop working every frame. Things stowed in a crate are moved only " +
                "when the crate has moved.");
            RestFarScripts = Setting(Acts, "Far islands take turns", true,
                "Turn off if a harbour does not come to life as you arrive: shops, port office, people or birds.\n" +
                "Every island asks all the time how far off you are, with its harbour, birds and bushes. This has those kilometres away do it several times a second.");
            RestWinches = Setting(Acts, "Rest winches", true,
                "Turn off if a winch does not turn, or a sail does not follow it.\n" +
                "Every winch asks several times a frame whether somebody turns it. This stops those that nobody looks at or works.");
            RestFittings = Setting(Acts, "Rest doors and bollards", true,
                "Turn off if a door, bollard, sign, ladder or fender does not react.\n" +
                "Doors, bollards, signs, ladders and fenders, everywhere in the world, ask all the time whether they are looked at or touched. " +
                "This stops each until it is.");
            SlowSailShadows = Setting(Acts, "Sail shadows less often", true,
                "Turn off if the sails seem to draw too much or too little right after a turn.\n" +
                "The game works out how much your sails take the wind from each other about ten times a second. This does it two or three times.");
            RestFood = Setting(Acts, "Food once a second", true,
                "Turn off if food cooks, dries or spoils at the wrong speed.\n" +
                "The game dries and spoils every piece of food a tiny bit in every frame. This does it once a second, by as much as the time that went by. " +
                "Food that is cooking, warm, in hand or looked at stays as it was.");
        }

        private void BindMods()
        {
            OneGuiPass = Setting(Mods, "All mods: draw windows once a frame", true,
                "Turn off if a window or panel of a mod is empty, misplaced or does not react to clicks.\n" +
                "Unity has every mod that draws on the screen do it twice a frame, the first time to work out where things go. Mods that place things themselves have no use for that and are called once.");
            FewerRopeSearches = Setting(Mods, "Breathing Lateens: fewer rope searches", true,
                "Turn off if a lateen's ropes do not react, or react late, when you look at them.\n" +
                "The mod looks for ropes near where you look in every frame. This has it do so every fifth, and always while you hold Alt or click.", was: SmallJobs);
            RestCapeMercy = Setting(Mods, "Cape Mercy: rest while far away", true,
                "Turn off if the lamps, sounds, people, snow or ice of Cape Mercy are wrong or missing as you arrive.\n" +
                "The island sees to all of them in every frame, however far away you are. This has it do so less often while it is over 30 km away.", was: SmallJobs);
            OnlyCustomItems = Setting(Mods, "Custom Item Spawner: look at its own items only", true,
                "Turn off if an item you made with the mod has the wrong name or weight.\n" +
                "The mod asks for every item in every frame whether it made it. This skips that in a game where it has made none.");
            RestCargo = Setting(Mods, "EconomyOverhaul: cargo wetness in turns", true,
                "Turn off if cargo gets wet or dries at the wrong speed.\n" +
                "The mod checks each piece of cargo every two seconds, but counts down to that in every frame. This has cargo lying still " +
                "aboard count in every eighth frame. It gets wet and dries as fast as before.", was: "Cargo wetness in turns");
            FewerBundleChecks = Setting(Mods, "Firewood Bundle: fewer outline checks", true,
                "Turn off if parts of a bundle light up, or stay lit, when they should not.\n" +
                "The mod goes over the outline of every item in every frame. This has it do so for what is lit up, and now and then for the rest.");
            RestHammocks = Setting(Mods, "Hanging Hammock: still while out of sight", true,
                "Turn off if hammocks hang still or crooked.\n" +
                "The mod swings every hammock in every frame. This stops those you cannot see.", was: "Still hammocks out of sight");
            OneHookCheck = Setting(Mods, "Hooks Hang More: one check for all items", true,
                "Turn off if you cannot turn an item you are holding or hanging up.\n" +
                "The mod has every item look for the turning key in every frame. This looks once for all of them.", was: SmallJobs);
            RestRopePauser = Setting(Mods, "Performance Tweaks: look at still ropes less often", true,
                "Turn off if ropes lag behind as they come into view or begin to move.\n" +
                "The mod measures every rope in every frame to see whether it has moved or is out of view. This has it do so up to forty times a second for ropes that hang still, and look for hidden ones in every other frame.");
            RestPlanets = Setting(Mods, "Realistic Skies: move the planets less often", true,
                "Turn off if the planets jump across the sky.\n" +
                "The mod works out the place of each planet in every frame, though they creep. This has it do so in every eighth.");
            RestRadios = Setting(Mods, "Sailwind Radio: rest radios that are off", true,
                "Turn off if radios do not start, or their knobs show the wrong text.\n" +
                "The mod sees to the sound, knobs and hook of every radio in every frame. This has it do so less often for radios that are off and knobs you do not look at.");
            RestCigarBoxes = Setting(Mods, "Tobacco Pot and Cigars: stuck lids wait", true,
                "Turn off if the lid of a cigar box does not open.\n" +
                "A lid with something in its way tries to move in every frame. This has it try four times a second.");
        }

        private void BindGameLoad()
        {
            UnpackedCopies = Setting(GameLoad, UnpackedName, true,
                "Turn off to save disk space, or if models or pictures of several mods are missing. Takes effect at the next launch.\n" +
                "Mods pack their models and pictures tightly, and the game unpacks them at every launch. This keeps unpacked copies in BepInEx/cache/SailwindPerformance, " +
                "up to a gigabyte with many mods. They are made in the menu and used from the next launch on. Each mod has a switch of its own under Mod Load.");
            Setting(GameLoad, ShortPathName, true,
                "Turn off if a mod says at launch that it cannot find a file or program of its own. Takes effect at the next launch.\n" +
                "For every method a mod changes, Windows looks for a file that is never there, in every folder of your computer's PATH. This has the game see only the folders of Windows until the menu is there. Your computer's settings are not touched.");
            Setting(GameLoad, LateSavesName, true,
                "Turn off if a mod's settings are lost or back to what they were after a launch. Takes effect at the next launch.\n" +
                "While the mods start, a mod's settings file is written again for every setting in it. This writes each file once, after the last mod has started.");
            ShowLoading = Setting(GameLoad, "Say what loads in the background", true,
                "In the top right corner of the screen, while this mod has something finish loading as you play, and for five seconds after it is done.");
            LaterAutosaves = Setting(GameLoad, "Autosave once loading is done", true,
                "Turn off if you want an autosave during the first minute.\n" +
                "Saving has every island that is still being built finished at once, which stops the game for up to 13 seconds. This has autosaves wait until they are done. Your own saves never wait.");
            SpreadShare = Setting(GameLoad, "Background loading: time per frame", 5f,
                "Lower it if the game stutters in the first minute after loading; raise it to have the islands finished sooner.\n" +
                "How many milliseconds of each frame the building of islands may take.", new AcceptableValueRange<float>(1f, 30f));
        }

        private void BindModLoad()
        {
            SpreadCape = Setting(ModLoad, "Cape Mercy: build the island while you play", true,
                "Turn off if Cape Mercy or something on it is missing or wrong after you load a game.\n" + Spreading);
            LateCapeSounds = Setting(ModLoad, "Cape Mercy: load sounds as you come near", true,
                "Turn off if the wind, ice or whales of Cape Mercy are silent when you arrive.\n" +
                "The mod opens close to a hundred sound files right after its island is there, wherever you are. This has them wait until you are within 20 km, or asleep.");
            CapePeopleInTurn = Setting(ModLoad, "Cape Mercy: dress its people one at a time", true,
                "Turn off if people are missing on Cape Mercy.\n" +
                "The mod puts all of them together in a single frame. This does one every third of a second while you are far away.");
            QuickHarunPaint = Setting(ModLoad, "Harun Ship: make its paint pictures faster", true,
                "Turn off if the painted wood of Harun Ship looks wrong. Takes effect at the next launch.\n" +
                "The mod makes grey copies of its wood pictures at every launch, for the shipyard to paint. This makes the same copies with all processor cores at once.");
            QuickSwanFiles = Setting(ModLoad, "Swan: read its ship files in one go", true,
                "Turn off if parts of Swan or Cygnet are missing or misshapen. Takes effect at the next launch.\n" +
                "The game stands still for some seconds after the menu comes up, while the mod builds its ships. It reads their shapes from the disk a few bytes at a time; this gives it each file whole, which makes the wait about a second shorter.");
            SpreadTamarack = Setting(ModLoad, "Tamarack Island: build the islands while you play", true,
                "Turn off if Tamarack or the Dalkey Islands are missing or wrong after you load a game.\n" + Spreading);
            SpreadTerra = Setting(ModLoad, "Terra Incognita: build the islands while you play", true,
                "Turn off if islands of Terra Incognita are missing or wrong after you load a game. Only used together with Scrambled Seas.\n" + Spreading);
            EarlyTerraModels = Setting(ModLoad, "Terra Incognita: read its models in the menu", true,
                "Turn off if islands of Terra Incognita have no models. Takes effect at the next launch. Only used together with Scrambled Seas.\n" +
                "The mod reads them after you load a game, which takes a second. This reads them in the menu.");
        }

        private const string Spreading = "The mod builds everything before you can play. This does it a little at a time during your first minute. What is near you or your ships is still built first.";

        internal static string UnpackedKey(string mod) => mod + ": unpacked files";

        /// <summary>A mod turned out to have files that are slow to open.</summary>
        internal static void BindUnpacked(string mod)
        {
            if (Instance == null || UnpackedFor.ContainsKey(mod)) return;
            UnpackedFor[mod] = Instance.Setting(ModLoad, UnpackedKey(mod), true,
                "Turn off if models or pictures of this mod are missing. Takes effect at the next launch; its copies are deleted then.\n" +
                "Uses unpacked copies of this mod's files (see Game Load), so the game need not unpack them at every launch.");
        }

        private void BindComputer()
        {
            ShowGraphicsJobs();
            Cores = Setting(Computer, "Cores", CoreMode.Auto,
                "Set to Off if the game runs slower with this mod, or other programs do while you play.\n" +
                "Which processor cores the game may use.\n" +
                "Auto = on a processor whose cores are split into separate groups (most Ryzen 9 and some others), keep the game on one " +
                "group, where its threads can work together quickly. Other processors are left alone.\n" +
                "Off = leave it to Windows. Custom = use the mask below.");
            CustomCores = Setting(Computer, "Custom core mask", "0x0",
                "Only for Cores = Custom: the logical processors to use, as a hexadecimal mask (0x555 = the first six cores, one thread each).");
            FewerWorkers = Setting(Computer, "Fewer worker threads", true,
                "Turn off if the game stutters or hangs while you play.\n" +
                "Unity starts a thread for every processor there is, and they crowd each other on the group of cores chosen above. While you " +
                "play, this has only as many of them work as there are cores to spare. Only does something with Cores = Auto on a processor " +
                "with separate groups.");
            HoldCleanup = Setting(Computer, "Clean up memory less often", true,
                "Turn off if the computer runs short of memory in long sessions.\n" +
                "Unity stops the game for 30-50 ms every several seconds to find memory it can use again. This lets 256 MB to 1 GB pile up first, " +
                "by how much the computer has, and cleans up while you sleep or the game is paused. Does nothing with less than 11 GB.");
            QuietSaves = Setting(Computer, "Shorter autosaves", true,
                "Turn off if the computer runs short of memory in long sessions, or the game stops for a moment when you pause or sleep.\n" +
                "After each autosave the game looks for things it no longer uses, half a second of standing still. This leaves that " +
                "until you next sleep or pause. The save itself is the same.");
        }

        /// <summary>Not a setting: says whether the launch option was given right. Written anew at every launch, in the file too.</summary>
        private void ShowGraphicsJobs()
        {
            _graphicsJobsFine = GraphicsJobs.Check(Environment.GetCommandLineArgs(), out _graphicsJobs);
            Config.Bind(Computer, "Graphics jobs", "", new ConfigDescription(
                "Only shows how the game was started; changing it here does nothing.\n" +
                "With the launch option -force-gfx-jobs legacy, Unity spreads drawing over several threads, which helps most where " +
                "much is drawn, as in a harbour or among lanterns at night. Unity calls it experimental in this version: take it out again " +
                "if the game crashes or draws things wrong. In Steam: right-click Sailwind, Properties, General, Launch Options.",
                null, new ConfigurationManagerAttributes
                {
                    Order = _order--,
                    ReadOnly = true,
                    HideDefaultButton = true,
                    CustomDrawer = _ => UnityEngine.GUILayout.Label(_graphicsJobs, UnityEngine.GUILayout.ExpandWidth(true)),
                })).Value = _graphicsJobs;
        }

        private ConfigEntry<T> Setting<T>(string heading, string name, T byDefault, string description, AcceptableValueBase allowed = null, string was = null)
        {
            CarryOver(new ConfigDefinition(heading, name), was);
            return Config.Bind(heading, name, byDefault, new ConfigDescription(description, allowed, new ConfigurationManagerAttributes { Order = _order-- }));
        }

        /// <summary>
        /// Gives a setting what an older version saved for it, under another heading or another name, where Bind then finds it.
        /// </summary>
        private void CarryOver(ConfigDefinition to, string was)
        {
            if (_unclaimed == null) return;
            foreach (ConfigDefinition from in _unclaimed.Keys.Where(d => !d.Equals(to) && (d.Key == to.Key || d.Key == was)
                && (d.Section == to.Section || d.Section == Mods || Array.IndexOf(OldHeadings, d.Section) >= 0)).ToList())
            {
                if (!_unclaimed.ContainsKey(to)) _unclaimed[to] = _unclaimed[from];
                _carried.Add(from);
            }
        }
    }
}
