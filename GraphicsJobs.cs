using System;

namespace SailwindPerformance
{
    /// <summary>
    /// Whether the game was started with the switch that spreads drawing over several threads. Only Unity itself can act on
    /// it, before any mod runs, and this version does not tell scripts whether it did: what can be checked is how it was asked.
    /// </summary>
    internal static class GraphicsJobs
    {
        private const string Switch = "-force-gfx-jobs";
        private const string Mode = "legacy";
        private const string Wanted = Switch + " " + Mode;
        private const string Fix = " The game's Steam launch options should contain: " + Wanted;

        /// <summary>Says in one line how the switch was given. True when nothing needs the player's attention.</summary>
        internal static bool Check(string[] args, out string status)
        {
            int at = Array.IndexOf(args, Switch);
            if (at < 0)
            {
                // Two hyphens, a dash from a web page, capitals, quotes around both words.
                string near = Array.Find(args, a => a.IndexOf("gfx-jobs", StringComparison.OrdinalIgnoreCase) >= 0);
                status = near != null
                    ? "Not set correctly: found \"" + near + "\"." + Fix
                    : "Off. For more speed, add this to the game's Steam launch options (experimental in this Unity version): " + Wanted;
                return near == null;
            }
            string mode = at + 1 < args.Length ? args[at + 1] : null;
            if (mode == Mode)
            {
                status = "Set correctly: the game was started with " + Wanted;
                return true;
            }
            status = mode == null || mode.StartsWith("-", StringComparison.Ordinal)
                ? "Not set correctly: \"" + Mode + "\" is missing after " + Switch + "." + Fix
                : "Not set correctly: found \"" + mode + "\" after " + Switch + " instead of \"" + Mode + "\"." + Fix;
            return false;
        }
    }
}
