using HarmonyLib;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using SailwindPerformance;

/// <summary>run.sh mods: writes ../../IslandBuildList.cs from the installed island mods. Run it when one of them changes how it builds.</summary>
static class Mods
{
    // Where the time goes (measured: tools/perf/loadprof in the Virtual Crew repository), and what calls such methods through a delegate.
    sealed class Mod { public string Dll, Root, RootMethod; public string[] Hot, Not = { }; }
    static readonly Mod[] All =
    {
        new Mod
        {
            Dll = "TamarackIsland", Root = "TamarackIsland.MartelloTowerPlugin", RootMethod = "Update",
            Hot = new[] { "DkSeamarks", "DkPaint", "DkFillHeights", "CampPaint", "DkRocks", "StoneMesh", "CampShapeGround", "DkDriftTex", "DkReefHeads", "DkStoneMaterials", "BuildDalkeyTerrain", "BuildDalkeyRest" }.Select(m => "MartelloTowerPlugin." + m).ToArray(),
        },
        new Mod
        {
            Dll = "LampOilIsland", Root = "LampOilIsland.Plugin", RootMethod = "Update",
            Hot = new[] { "IslandRange.Land", "Island.Build", "IslandRocks.Build", "IslandTerrain.Build", "IslandTerrain.LoadColor", "IslandTerrain.LoadNormal", "IslandTerrain.Kuwahara", "TradeHouse.WhaleBoat", "TradeHouse.ClothesCorner",
                "PointRandy.Repainted", "TradeHouse.Build", "TradeHouse.BuildInn", "TradeHouse.BuildDwellings", "TradeHouse.BuildVillage", "TradeHouse.BuildMarketHall", "Lighthouse.Build" },
            // What it does in the menu, and what it already does bit by bit (with its land lifted for the moment).
            Not = new[] { "MenuPrep.", "Island.PrepareInMenu", "Island.TickIce", "Island.QueueIce", "Island.RunIceSteps", "Island.BuildIce", "IceFloes.", "Wreck.", "SnowSurface.", "CapeMercySeason.", "PointRandy.Tick", "TradeHouse.Prepare", "IslandTerrain.Prep", "Lighthouse.Prepare" },
        },
        new Mod
        {
            Dll = "TerraIncognita", Root = "TerraIncognita.Plugin", RootMethod = "<SpawnWhenWorldReady>",
            Hot = new[] { "IslandSpawner.Spawn", "IslandSpawner.SetupGround", "DetailGrass.Apply", "DetailGrass.Lush", "TerrainRotation.Apply", "PropLibrary.ReplaceMarkers", "PropLibrary.Groves", "Ponds.Carve", "Ponds.Finish", "Ponds.GreenRing",
                "Forage.Plan", "Gulls.Place", "Camp.PlaceAll", "Camp.Place", "TornSails.Bake", "Wrecks.Harvest", "Wrecks.Place", "RockSculptor.Dress", "RockSculptor.Place", "RockSculptor.CaveLoot" },
            Not = new[] { "IslandPlacer." },     // looked at when it returns
        },
    };

    const string Game = @"D:\Program Files (x86)\Steam\steamapps\common\Sailwind\";
    static readonly Dictionary<string, string> Files = Directory.GetFiles(Game + @"BepInEx\plugins", "*.dll", SearchOption.AllDirectories).Concat(Directory.GetFiles(Game + @"BepInEx\core", "*.dll")).Concat(Directory.GetFiles(Game + @"Sailwind_Data\Managed", "*.dll"))
        .Where(f => !Path.GetFileName(f).StartsWith("System") && Path.GetFileName(f) != "mscorlib.dll" && Path.GetFileName(f) != "netstandard.dll").GroupBy(Path.GetFileNameWithoutExtension).ToDictionary(g => g.Key, g => g.First());

    public static int Run()
    {
        AppDomain.CurrentDomain.AssemblyResolve += (s, e) => Files.TryGetValue(new AssemblyName(e.Name).Name, out var f) ? Assembly.LoadFrom(f) : null;
        var text = new List<string> { "// Written by tests/resumable (tests/resumable/run.sh mods).", "namespace SailwindPerformance", "{", "    internal static partial class IslandBuilds", "    {" };
        foreach (Mod m in All)
        {
            Assembly a = Assembly.LoadFrom(Files[m.Dll]);
            Type type = a.GetType(m.Root);
            MethodBase root = m.RootMethod[0] == '<' ? AccessTools.DeclaredMethod(type.GetNestedTypes(BindingFlags.NonPublic).First(t => t.Name.StartsWith(m.RootMethod)), "MoveNext") : AccessTools.DeclaredMethod(type, m.RootMethod);
            var way = Search.Way(new[] { root }, m.Hot, x => m.Not.Any(n => (Search.Outer(x.DeclaringType) + "." + x.Name).StartsWith(n)));
            var work = Resumable.Plan(way);
            var watch = System.Diagnostics.Stopwatch.StartNew();
            work.Make();
            string bad = "";
            foreach (MethodBase x in work.Methods) if (Resumable.CopyOf(x) is MethodInfo c) try { c.MethodHandle.GetFunctionPointer(); } catch (Exception e) { bad += "\n  " + x.Name + ": " + e.GetType().Name + " " + e.Message.Split('\n')[0]; }
            Console.WriteLine("copied in " + watch.ElapsedMilliseconds + " ms" + bad);
            Console.WriteLine(m.Dll + " " + a.GetName().Version + ": " + way.Count + "; refused: " + string.Join("; ", work.Refused.Select(x => x.Split('\n')[0]).Distinct()));
            text.Add("        private static readonly string[] " + m.Dll + " =");
            text.Add("        {");
            text.AddRange(way.Select(x => x.DeclaringType.FullName + "::" + x.Name).Distinct().OrderBy(x => x, StringComparer.Ordinal).Select(x => "            \"" + x + "\","));
            text.Add("        };");
        }
        text.Add("    }"); text.Add("}");
        File.WriteAllText(@"..\..\IslandBuildList.cs", string.Join("\r\n", text) + "\r\n");
        return 0;
    }
}
