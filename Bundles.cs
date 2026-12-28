using BepInEx;
using BepInEx.Configuration;
using HarmonyLib;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using UnityEngine;

namespace SailwindPerformance
{
    /// <summary>
    /// Many mods bring their models and textures packed as tightly as they go, and the engine unpacks all of it at every
    /// launch. A copy packed the engine's own quick way (LZ4) opens at once. The copies are made in the menu, one after
    /// another, and used from the next launch on; the mods' own files are never touched. A changed file gets a new copy.
    /// </summary>
    internal static class Bundles
    {
        // Opening takes longer than this only if the file has to be unpacked.
        private const long SlowMs = 150;
        private const long KeepFree = 3L * 1024 * 1024 * 1024;
        private const float SettleSeconds = 3f;
        private static readonly TimeSpan Unused = TimeSpan.FromDays(30);

        internal static string Folder => Path.Combine(Paths.CachePath, "SailwindPerformance");

        internal static BepInEx.Logging.ManualLogSource Log;
        /// <summary>Whether a mod's files may have copies; without a name, whether any may.</summary>
        internal static Func<string, bool> On = mod => true;
        /// <summary>The mods whose files are slow to open, or were before they had copies.</summary>
        internal static readonly List<string> Mods = new List<string>();
        internal static int Used;
        private static readonly List<KeyValuePair<string, string>> Waiting = new List<KeyValuePair<string, string>>();   // file, mod
        private static readonly HashSet<string> Seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static bool _inside, _cleaned;
        private static float _menuSince = -1f;
        private static int _begun;
        private static AssetBundleRecompressOperation _work;
        private static string _workFrom, _workTo;
        private static int _made;

        internal static void Install(Harmony harmony)
        {
            var before = new HarmonyMethod(typeof(Bundles), nameof(Before));
            var after = new HarmonyMethod(typeof(Bundles), nameof(After));
            foreach (var arguments in new[] { new[] { typeof(string) }, new[] { typeof(string), typeof(uint) }, new[] { typeof(string), typeof(uint), typeof(ulong) } })
            {
                var load = AccessTools.DeclaredMethod(typeof(AssetBundle), nameof(AssetBundle.LoadFromFile), arguments);
                if (load != null) harmony.Patch(load, before, after);
            }
        }

        private static bool Before(string __0, object[] __args, ref AssetBundle __result, ref long __state)
        {
            __state = 0;
            if (_inside) return true;
            // A checksum or a place inside a larger file goes for the original only.
            for (int i = 1; i < __args.Length; i++)
                if (Convert.ToUInt64(__args[i]) != 0) return true;
            try
            {
                string copy = CopyFor(__0);
                bool has = copy != null && File.Exists(copy);
                if (has && !On(Owner(__0))) { File.Delete(copy); has = false; }
                if (has)
                {
                    if (DateTime.UtcNow - File.GetLastWriteTimeUtc(copy) > TimeSpan.FromDays(1)) File.SetLastWriteTimeUtc(copy, DateTime.UtcNow);
                    _inside = true;
                    try { __result = AssetBundle.LoadFromFile(copy); }
                    finally { _inside = false; }
                    if (__result) { Used++; Know(Owner(__0)); return false; }
                }
            }
            catch (Exception e) { Log.LogWarning("The unpacked copy of " + __0 + " was not used: " + e.Message); }
            __state = Stopwatch.GetTimestamp();
            return true;
        }

        private static void After(string __0, AssetBundle __result, long __state)
        {
            if (__state == 0 || !__result) return;
            if ((Stopwatch.GetTimestamp() - __state) * 1000 / Stopwatch.Frequency < SlowMs) return;
            try
            {
                string mod = Owner(__0);
                Know(mod);
                string copy = CopyFor(__0);
                if (copy == null || File.Exists(copy + ".skip") || !Seen.Add(copy)) return;
                // The mod's file opened and its copy did not.
                if (File.Exists(copy)) File.Delete(copy);
                Waiting.Add(new KeyValuePair<string, string>(Path.GetFullPath(__0), mod));
            }
            catch (Exception e) { Log.LogWarning("No unpacked copy of " + __0 + ": " + e.Message); }
        }

        private static void Know(string mod)
        {
            if (!Mods.Contains(mod)) Mods.Add(mod);
        }

        // The mod that asked for the file; the file's own folder tells little when it lies among the plugins themselves.
        private static string Owner(string path)
        {
            foreach (StackFrame frame in new StackTrace(1, false).GetFrames())
            {
                var assembly = frame.GetMethod()?.DeclaringType?.Assembly;
                if (assembly == null || assembly == typeof(Bundles).Assembly || assembly.IsDynamic) continue;
                foreach (var info in BepInEx.Bootstrap.Chainloader.PluginInfos.Values)
                    if (!string.IsNullOrEmpty(info.Location) && info.Location == assembly.Location) return Plain(info.Metadata.Name);
            }
            return Plain(Path.GetFileName(path));
        }

        // As the settings file allows it.
        private static string Plain(string name) => new string(Array.FindAll(name.ToCharArray(), c => "=\n\t\\\"'[]".IndexOf(c) < 0)).Trim();

        // The mod's file is told by its place, its size and its date.
        internal static string CopyFor(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            var file = new FileInfo(Path.GetFullPath(path));
            if (!file.Exists) return null;
            return Path.Combine(Folder, Prefix(file.FullName) + Hash(file.Length + "|" + file.LastWriteTimeUtc.Ticks) + ".bundle");
        }

        private static string Prefix(string full) => Path.GetFileNameWithoutExtension(full) + "-" + Hash(full.ToLowerInvariant()) + "-";

        private static string Hash(string text)
        {
            ulong h = 14695981039346656037;
            foreach (char c in text) h = (h ^ c) * 1099511628211;
            return h.ToString("x16");
        }

        /// <summary>In the menu only: while the engine packs a file, anything else to be loaded has to wait for it.</summary>
        internal static void Update()
        {
            if (_work != null)
            {
                if (_work.isDone) Finish();
                return;
            }
            if (GameState.playing || GameState.currentlyLoading || GameState.justStarted || !On(null)) { _menuSince = -1f; return; }
            if (_menuSince < 0f)
            {
                if (Time.frameCount % 60 == 0 && UnityEngine.Object.FindObjectOfType<StartMenu>()) _menuSince = Time.unscaledTime;
                return;
            }
            if (Time.unscaledTime - _menuSince < SettleSeconds) return;
            if (!_cleaned) { _cleaned = true; Clean(); }
            int next = Waiting.FindIndex(w => On(w.Value));
            if (next < 0) return;
            string from = Waiting[next].Key;
            Waiting.RemoveAt(next);
            Start(from);
        }

        /// <summary>For the notice.</summary>
        internal static void Describe(List<string> into)
        {
            if (_work != null) into.Add("Unpacking mod files for faster launches: " + _begun + " of " + (_begun + Waiting.FindAll(w => On(w.Value)).Count));
        }

        private static void Start(string from)
        {
            try
            {
                string to = CopyFor(from);
                if (to == null) return;
                Directory.CreateDirectory(Folder);
                if (new DriveInfo(Path.GetPathRoot(Path.GetFullPath(Folder))).AvailableFreeSpace < KeepFree + 4 * new FileInfo(from).Length)
                {
                    Log.LogInfo("Too little room on the disk for unpacked copies of the mods' files: launching stays as it is.");
                    Waiting.Clear();
                    return;
                }
                if (_made == 0) Log.LogInfo("Keeping unpacked copies of " + (Waiting.Count + 1) + " of the mods' files in " + Folder + ", for faster launches from the next one on.");
                _begun++;
                _workFrom = from;
                _workTo = to;
                _work = AssetBundle.RecompressAssetBundleAsync(from, to + ".tmp", BuildCompression.LZ4Runtime, 0, ThreadPriority.Normal);
            }
            catch (Exception e) { _work = null; Log.LogWarning("No unpacked copy of " + from + ": " + e.Message); }
        }

        private static void Finish()
        {
            var work = _work;
            _work = null;
            try
            {
                // A mod updated meanwhile gets its copy next time.
                if (work.success && CopyFor(_workFrom) == _workTo)
                {
                    foreach (string old in Directory.GetFiles(Folder, Prefix(_workFrom) + "*")) if (old != _workTo + ".tmp") File.Delete(old);
                    File.Move(_workTo + ".tmp", _workTo);
                    _made++;
                    if (Waiting.Count == 0) Log.LogInfo("Unpacked copies made: " + _made + ".");
                }
                else
                {
                    File.Delete(_workTo + ".tmp");
                    if (!work.success) File.WriteAllText(_workTo + ".skip", work.humanReadableResult ?? "");
                    Log.LogInfo("No unpacked copy of " + _workFrom + ": " + work.humanReadableResult);
                }
            }
            catch (Exception e) { Log.LogWarning("No unpacked copy of " + _workFrom + ": " + e.Message); }
        }

        // What an interrupted launch left, and the copies of mods that are gone.
        private static void Clean()
        {
            try
            {
                if (!Directory.Exists(Folder)) return;
                foreach (string file in Directory.GetFiles(Folder))
                    if (file.EndsWith(".tmp") || DateTime.UtcNow - File.GetLastWriteTimeUtc(file) > Unused) File.Delete(file);
            }
            catch (Exception e) { Log.LogWarning("Old unpacked copies stay: " + e.Message); }
        }
    }

    /// <summary>
    /// Its id puts it before every other mod: BepInEx starts them in the order of their ids, and many open their files as
    /// they start.
    /// </summary>
    [BepInPlugin("aaa.johngilb.sailwindperformance.modfiles", "Sailwind Performance: mod files", Plugin.PLUGIN_VERSION)]
    public class ModFiles : BaseUnityPlugin
    {
        private void Awake()
        {
            Bundles.Log = Logger;
            try
            {
                var harmony = new Harmony("aaa.johngilb.sailwindperformance.modfiles");
                // The setting itself belongs to the mod proper, which has not started yet.
                var settings = new ConfigFile(Path.Combine(Paths.ConfigPath, Plugin.PLUGIN_ID + ".cfg"), false) { SaveOnConfigSet = false };
                bool on = settings.Bind(Plugin.GameLoad, Plugin.UnpackedName, true).Value;
                Bundles.On = mod =>
                {
                    if (!(Plugin.UnpackedCopies != null ? Plugin.UnpackedCopies.Value : on)) return false;
                    if (mod == null) return true;
                    return Plugin.UnpackedFor.TryGetValue(mod, out var own) ? own.Value : settings.Bind(Plugin.ModLoad, Plugin.UnpackedKey(mod), true).Value;
                };
                if (settings.Bind(Plugin.GameLoad, Plugin.ShortPathName, true).Value) Try("shorter file searches", ShortPath.Begin);
                if (settings.Bind(Plugin.GameLoad, Plugin.LateSavesName, true).Value) Try("settings files written once", () => LateSaves.Begin(harmony));
                Try("unpacked copies", () => { Bundles.Install(harmony); _bundles = true; });
            }
            catch (Exception e) { Logger.LogError("Left out what speeds up launching: " + e); }
        }

        private void Try(string what, Action begin)
        {
            try { begin(); }
            catch (Exception e) { Logger.LogError("Left out " + what + ": " + e); }
        }

        private void OnApplicationQuit() => LateSaves.End();

        private void Update()
        {
            LateSaves.Update();
            ShortPath.Update();
            if (!_bundles) return;
            Bundles.Update();
            while (_known < Bundles.Mods.Count) Plugin.BindUnpacked(Bundles.Mods[_known++]);
        }

        private int _known;
        private bool _bundles;
    }
}
