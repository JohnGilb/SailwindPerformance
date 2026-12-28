using HarmonyLib;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;

namespace SailwindPerformance { static class Plugin { public const string PLUGIN_ID = "test"; } }

namespace Tests
{
    struct Pt { public int X; public double Y; public Pt(int x, double y) { X = x; Y = y; } }

    // Every Case_ gives the same text whole and in pieces.
    static class Cases
    {
        public static StringBuilder Log = new StringBuilder();

        static long Inner(int n, string tag) { long s = 0; for (int i = 0; i < n; i++) { s += i * (long)tag.Length; if (i % 7 == 3) continue; s ^= i; } return s; }
        static string Name(int n) { var b = new StringBuilder(); for (int i = 0; i < n; i++) b.Append((char)('a' + i % 26)); return b.ToString(); }
        static void Land(Action build) { Log.Append("["); build(); Log.Append("]"); }

        public static string Case_Nested() { double t = 0; for (int i = 0; i < 12; i++) for (int j = 0; j < 9; j++) { t += Math.Sqrt(i * j); if (j > i) break; } return t.ToString("R"); }
        public static string Case_Calls() { long s = 0; for (int i = 0; i < 9; i++) s += Inner(i * 3, "xy") * 3 + Inner(5, Name(i)); return s.ToString(); }
        public static string Case_Concat() => "Cape " + Name(20) + "." + Inner(6, "q") + (Name(3).Length > 2 ? Name(4) : Name(5));
        public static string Case_Foreach()
        {
            var list = Enumerable.Range(1, 9).ToList(); var map = new Dictionary<int, string>(); long s = 0;
            foreach (int x in list) { foreach (var y in list) s += Inner(x, "abc") - y; map[x] = Name(x); }
            foreach (var kv in map) { if (kv.Key == 4) continue; s += kv.Value.Length * kv.Key; }
            return s + string.Join(",", map.Values.ToArray());
        }
        sealed class Closer : IDisposable { public string N; public void Dispose() => Log.Append("~" + N); }
        public static string Case_Try()
        {
            Log.Length = 0; int caught = 0;
            for (int i = 0; i < 5; i++)
            {
                using (new Closer { N = i.ToString() })
                {
                    try { for (int j = 0; j < 4; j++) { if (i == 3 && j == 2) throw new InvalidOperationException("x" + j); Log.Append(Inner(j, "a")); } }
                    catch (InvalidOperationException e) { caught++; for (int k = 0; k < 3; k++) Log.Append(e.Message); }
                    finally { Log.Append("f"); }
                }
            }
            return Log + " " + caught;
        }
        public static string Case_Return() { foreach (int x in new List<int> { 1, 2, 3, 4 }) { try { if (Inner(x, "zz") > 3) return "found " + x; } finally { Log.Append("!"); } } return "none"; }
        public static string Case_Lambdas()
        {
            Log.Length = 0; string info = null; int depth = 3;
            Land(() => info = Name(depth * 2)); Land(() => { for (int i = 0; i < depth; i++) Log.Append(info + Inner(i, info)); });
            try { Land(() => Log.Append("n " + Name(7) + "; " + Name(2))); } catch (Exception e) { Log.Append(e.Message); }
            Func<int, int> twice = q => q * 2; int sum = 0; for (int i = 0; i < 5; i++) sum += twice(i);
            return Log.ToString() + sum;
        }
        public static string Case_Structs() { var p = new Pt(1, 2); var a = new Pt[5]; for (int i = 0; i < a.Length; i++) { a[i].X += i; p.X += a[i].X; p.Y *= 1.5; a[i] = p; } float[,] g = new float[4, 5]; for (int z = 0; z < 4; z++) for (int x = 0; x < 5; x++) g[z, x] = z * 0.5f + x + (float)a[x].Y; float t = 0; foreach (float v in g) t += v; return t.ToString("R") + p.X; }
        public static string Case_LocalFunctions() { var rng = new Random(5); float scale = 2f; float F(float a, float b) { float r = 0; for (int i = 0; i < 3; i++) r += a + (float)rng.NextDouble() * (b - a); return r * scale; } float s = 0; for (int i = 0; i < 8; i++) { s += F(i, i + 1); scale += 0.1f; } return s.ToString("R"); }
        public static string Case_While() { int n = 97, c = 0; while (n != 1) { n = n % 2 == 0 ? n / 2 : 3 * n + 1; c++; } do { c -= 5; } while (c > 0); return n + " " + c; }
        public static string Case_Switch() { string s = ""; for (int i = 0; i < 10; i++) { switch (i % 4) { case 0: s += "a"; continue; case 1: s += Name(2); break; case 2: if (i > 5) goto end; break; default: s += "d"; break; } s += "."; } end: return s; }
        public static string Case_Arguments() => Count(4, "s") + Count(3, null);
        static string Count(int n, string s) { while (n > 0) { n--; s += n + Name(n); } return s; }
        static float Measure(float[] h, out float top, ref Pt at) { top = 0; float s = 0; for (int i = 0; i < h.Length; i++) { s += h[i]; if (h[i] > top) { top = h[i]; at.X = i; } at.Y += Inner(i, "a"); } return s; }
        class Box { public Pt P; public float Top; public string Go(float[] h) { float s = Measure(h, out Top, ref P) + Measure(h, out float t2, ref P); return s + " " + Top + " " + t2 + " " + P.X + " " + P.Y; } }
        public static string Case_References() { var p = new Pt(1, 2); var h = new[] { 1f, 5f, 3f, 8f, 2f }; string s = ""; for (int i = 0; i < 3; i++) { h[i] += i * 4; s += Measure(h, out float top, ref p) + "/" + top + "/" + p.X + "/" + p.Y + " " + new Box().Go(h) + ";"; } return s; }
        class Isle { public int N; }
        public static string Case_Linq() { var l = Enumerable.Range(0, 7).Select(n => new Isle { N = n }).ToList(); int s = l.Sum(x => (int)Inner(x.N, "ab")); int c = l.Count(x => Inner(x.N, "q") > 2); var w = (from x in l where Name(x.N).Length % 2 == 1 select x.N).ToList(); return s + " " + c + " " + string.Join(",", w) + l.Where(x => x.N > 3).Sum(x => (int)Inner(x.N, "a")); }
        public static string Case_Recursion() => Tree(5).ToString();
        static int Tree(int d) { int s = 1; for (int i = 0; i < 2 && d > 0; i++) s += Tree(d - 1); return s; }
        public static string Case_Throws() { for (int i = 0; i < 5; i++) if (Inner(i, "a") > 5) throw new ApplicationException("at " + i); return "no"; }
        // Stand-ins for a thing the engine makes at the origin, and what moves it to its place.
        public static bool Loose;
        public static int Make(int n) { Loose = true; return n; }
        public static int Place(int n) { Loose = false; return n; }
        public static string Case_Unplaced() { int s = 0; for (int i = 0; i < 6; i++) { int made = Make(i); s += Place(made); int two = Make(i); int at = Place(two); s += at; } return s.ToString(); }
        public static string Case_Instance() { var o = new Thing { Start = 4 }; return o.Sum(6) + " " + o.Sum(3); }
        class Thing { public int Start; int _seen; public string Sum(int n) { int s = Start; for (int i = 0; i < n; i++) { s += i; _seen++; } return s + "/" + _seen + Name(s % 5); } }
    }

    static class Program
    {
        static int Main(string[] a)
        {
            if (a.Length > 0) return Mods.Run();
            var cases = typeof(Cases).GetMethods().Where(m => m.Name.StartsWith("Case_")).ToList();
            string Try(Func<object> f) { Cases.Log.Length = 0; try { return (string)f(); } catch (Exception e) { e = e.InnerException ?? e; return e.GetType().Name + " " + e.Message; } }
            var whole = cases.Select(m => Try(() => m.Invoke(null, null))).ToList();
            var hot = new[] { "Measure", "Go", "Inner", "Name", "Land", "Count", "Tree", "Sum" }.Select(x => (x == "Sum" ? "Thing." : x == "Go" ? "Box." : "Cases.") + x).Concat(cases.Select(c => "Cases." + c.Name)).ToList();
            // (Stand-ins for the engine's heavy calls, so that there are points outside loops too.)
            foreach (string h in new[] { "StringBuilder.Append", "List`1.Add", "String.Concat", "Cases.Make", "Cases.Place" }) SailwindPerformance.Resumable.Heavy.Add(h);
            SailwindPerformance.Resumable.Unplaced.Add("Cases.Make");
            var plan = SailwindPerformance.Resumable.Plan(Search.Way(cases.Cast<MethodBase>().ToList(), hot, m => false)); plan.Make(); int bad = 0;
            Console.WriteLine("rewritten " + plan.Methods.Count + "; not: " + string.Join("; ", plan.Refused));
            for (int i = 0; i < cases.Count; i++)
            {
                string direct = Try(() => cases[i].Invoke(null, null));
                Cases.Log.Length = 0;
                var job = new SailwindPerformance.Resumable.Job(SailwindPerformance.Resumable.Call(cases[i], null));
                int steps = 0, loose = 0; while (!job.Finished && steps < 200000) { job.Step(0); steps++; if (Cases.Loose) loose++; }
                string sliced = job.Error != null ? job.Error.GetType().Name + " " + job.Error.Message : (string)job.Result;
                bool ok = direct == whole[i] && sliced == whole[i] && loose == 0; if (!ok) bad++;
                Console.WriteLine((ok ? "ok   " : "BAD  ") + cases[i].Name + " in " + steps + " steps" + (ok ? "" : "\n  was    " + whole[i] + "\n  direct " + direct + "\n  sliced " + sliced + "\n  stopped " + loose + " times with a thing not in its place"));
            }
            // All at once, a step each in turn, as several mods build in the same frames; and every turn another short one begins and ends.
            {
                var jobs = cases.Select(c => new SailwindPerformance.Resumable.Job(SailwindPerformance.Resumable.Call(c, null))).ToList();
                var logs = cases.Select(c => "").ToList();
                for (int turn = 0; turn < 200000 && jobs.Any(j => !j.Finished); turn++)
                {
                    for (int i = 0; i < jobs.Count; i++)
                    {
                        if (jobs[i].Finished) continue;
                        Cases.Log.Length = 0; Cases.Log.Append(logs[i]);
                        jobs[i].Step(0);
                        logs[i] = Cases.Log.ToString();
                    }
                    Cases.Log.Length = 0;
                    new SailwindPerformance.Resumable.Job(() => null).Step(0);
                }
                for (int i = 0; i < jobs.Count; i++)
                {
                    string sliced = jobs[i].Error != null ? jobs[i].Error.GetType().Name + " " + jobs[i].Error.Message : (string)jobs[i].Result;
                    if (sliced == whole[i]) continue;
                    bad++; Console.WriteLine("BAD  " + cases[i].Name + " among others\n  was    " + whole[i] + "\n  sliced " + sliced);
                }
                Console.WriteLine("among others: done");
            }
            Console.WriteLine(bad == 0 ? "all good" : bad + " bad"); return bad;
        }
    }
}
