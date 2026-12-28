using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using UnityEngine;

namespace SailwindPerformance
{
    /// <summary>
    /// Harmony makes a small assembly for every method a mod patches, and Mono asks Windows for a compiled twin of each, under
    /// a name no file has. Windows then looks through every folder of PATH, thousands of times over. Until the menu is there
    /// the game sees a PATH of Windows' own folders; the setting of the computer is not touched.
    /// </summary>
    internal static class ShortPath
    {
        private const float AtMost = 120f;

        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetEnvironmentVariableW(string name, string value);

        private static string _full, _short;

        internal static void Begin()
        {
            string full = Environment.GetEnvironmentVariable("PATH");
            if (string.IsNullOrEmpty(full)) return;
            string windows = Path.GetFullPath(Path.Combine(Environment.SystemDirectory, "..")), game = Paths.GameRootPath;
            // What a mod keeps in the game's folder stays in sight too.
            string kept = string.Join(";", Array.FindAll(full.Split(';'), f =>
            {
                string folder = f.Trim('"', ' ').TrimEnd('\\', '/');
                return folder.Equals(windows, StringComparison.OrdinalIgnoreCase) || folder.Equals(Environment.SystemDirectory, StringComparison.OrdinalIgnoreCase)
                    || folder.StartsWith(game, StringComparison.OrdinalIgnoreCase);
            }));
            if (kept.Length == 0) kept = Environment.SystemDirectory;
            if (kept.Length < full.Length && SetEnvironmentVariableW("PATH", kept)) { _full = full; _short = kept; }
        }

        internal static void Update()
        {
            if (_full != null && (Time.realtimeSinceStartup > AtMost || UnityEngine.Object.FindObjectOfType<StartMenu>())) End();
        }

        internal static void End()
        {
            if (_full == null) return;
            // A mod may have added to it meanwhile.
            string now = Environment.GetEnvironmentVariable("PATH") ?? "";
            int at = now.IndexOf(_short, StringComparison.Ordinal);
            SetEnvironmentVariableW("PATH", at < 0 ? now + ";" + _full : now.Substring(0, at) + _full + now.Substring(at + _short.Length));
            _full = null;
        }
    }

    /// <summary>
    /// BepInEx writes a mod's whole settings file again for every setting the mod makes known. While the mods start, each file
    /// is only noted, and written once after the last of them.
    /// </summary>
    internal static class LateSaves
    {
        // The one saved last is written last, should two of them share a file.
        private static readonly List<ConfigFile> Waiting = new List<ConfigFile>();
        private static volatile bool _holding;
        [ThreadStatic] private static bool _writing;
        private static Listener _listener;

        internal static void Begin(Harmony harmony)
        {
            harmony.Patch(AccessTools.DeclaredMethod(typeof(ConfigFile), nameof(ConfigFile.Save)), new HarmonyMethod(typeof(LateSaves), nameof(Hold)));
            harmony.Patch(AccessTools.DeclaredMethod(typeof(ConfigFile), nameof(ConfigFile.Reload)), new HarmonyMethod(typeof(LateSaves), nameof(BeforeRead)));
            _listener = new Listener();
            BepInEx.Logging.Logger.Listeners.Add(_listener);
            _holding = true;
        }

        private static bool Hold(ConfigFile __instance)
        {
            if (!_holding || _writing) return true;
            // A file that is not there yet is written at once: whether it is there is what mods ask.
            if (!File.Exists(__instance.ConfigFilePath)) return true;
            lock (Waiting)
            {
                if (!_holding) return true;
                Waiting.Remove(__instance);
                Waiting.Add(__instance);
            }
            return false;
        }

        // About to be read: what is still to be written to it goes first.
        private static void BeforeRead(ConfigFile __instance)
        {
            if (!_holding || _writing) return;
            List<ConfigFile> same;
            lock (Waiting)
            {
                same = Waiting.FindAll(c => string.Equals(c.ConfigFilePath, __instance.ConfigFilePath, StringComparison.OrdinalIgnoreCase));
                Waiting.RemoveAll(same.Contains);
            }
            Write(same);
        }

        /// <summary>After the last mod has started; again with nothing to do is fine.</summary>
        internal static void End()
        {
            if (!_holding) return;
            List<ConfigFile> all;
            lock (Waiting)
            {
                _holding = false;
                all = new List<ConfigFile>(Waiting);
                Waiting.Clear();
            }
            Write(all);
        }

        internal static void Update()
        {
            if (_listener == null) return;
            End();
            BepInEx.Logging.Logger.Listeners.Remove(_listener);
            _listener = null;
        }

        private static void Write(List<ConfigFile> files)
        {
            _writing = true;
            foreach (ConfigFile file in files)
                try { file.Save(); }
                catch (Exception e) { Bundles.Log.LogWarning("Settings not saved in " + file.ConfigFilePath + ": " + e.Message); }
            _writing = false;
        }

        private sealed class Listener : ILogListener
        {
            public void LogEvent(object sender, LogEventArgs e)
            {
                if (_holding && e.Source.SourceName == "BepInEx" && e.Data is string s && s.StartsWith("Chainloader startup complete")) End();
            }
            public void Dispose() { }
        }
    }
}
