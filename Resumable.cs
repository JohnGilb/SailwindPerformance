using HarmonyLib;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;

namespace SailwindPerformance
{
    /// <summary>
    /// Runs a long method a little at a time, on the main thread, without changing what it does. The method, and those it
    /// calls on the way to its long loops, are copied: at the head of every loop, once the time is up, a copy puts its
    /// variables away and returns; called again, it takes them back and goes on where it was. It is what the compiler does
    /// for "yield". Where that is not possible (a method that was not copied, a catch block) a call just runs on, as it
    /// always did. The methods themselves are left as they are. Copies are made without Unity, so on another thread; the game compiles each when it is first called, as it does the mod's own.
    /// </summary>
    internal static class Resumable
    {
        // A method's variables while it waits, innermost first.
        internal sealed class Frame { public int State; public object[] Values; }

        private static Stack<Frame> _frames = new Stack<Frame>();
        // Set by a rewritten caller just before a call: the method called may stop half way.
        private static bool _link;
        public static bool Unwinding;
        public static bool Rewinding;
        /// <summary>Stops the running job at the next loop, whatever time it has left.</summary>
        internal static void StopSoon() { if (_running) { _deadline = 0; _skip = 0; } }
        private static long _deadline;
        private static int _skip, _stride = 1;
        private static long _last;
        private static readonly Dictionary<MethodBase, MethodInfo> Copies = new Dictionary<MethodBase, MethodInfo>();
        // Delegates to copies, made from the mods' own by the job that runs: it meets them again when it goes on.
        private static HashSet<Delegate> _made;

        // ------------------------------------------------------------ running

        /// <summary>One long call, done in as many steps as it takes.</summary>
        internal sealed class Job
        {
            private readonly Func<object> _call;
            private Stack<Frame> _waiting;
            private readonly HashSet<Delegate> _own = new HashSet<Delegate>();
            private readonly List<object> _left = new List<object>();
            public bool Finished { get; private set; }
            public bool Begun { get; private set; }
            public object Result { get; private set; }
            public Exception Error { get; private set; }

            public Job(Func<object> call) => _call = call;

            /// <summary>What <see cref="Keep"/> was given, once it is finished.</summary>
            public IEnumerable<object> Left => _left;

            /// <summary>Goes on for about so many milliseconds; no limit when it is infinite.</summary>
            public void Step(double ms)
            {
                if (Finished) return;
                if (_running) throw new InvalidOperationException("one long call inside another");
                _running = Begun = true;
                _frames = _waiting ?? new Stack<Frame>();
                _made = _own;
                _thrown = _left;
                long now = Stopwatch.GetTimestamp();
                _deadline = double.IsPositiveInfinity(ms) ? long.MaxValue : now + (long)(ms * Stopwatch.Frequency / 1000.0);
                _last = now;
                _skip = 0;
                _stride = 1;
                Rewinding = _frames.Count > 0;
                Unwinding = false;
                _link = true;
                try
                {
                    object result = _call();
                    if (Unwinding) { _waiting = _frames; return; }
                    Finished = true;
                    Result = result;
                }
                catch (Exception e) { Finished = true; Error = e is TargetInvocationException t && t.InnerException != null ? t.InnerException : e; }
                finally { if (Finished) _own.Clear(); _made = null; _thrown = null; _running = _link = Unwinding = Rewinding = false; _frames = null; _deadline = long.MaxValue; }
            }
        }
        private static bool _running;

        // Unity destroys things at the end of the frame, and until then the code that asked for it still meets them alive. So what a job throws away has to last as long as the job.
        private static List<object> _thrown;
        internal static bool Keep(object thing)
        {
            if (_thrown == null) return false;
            _thrown.Add(thing);
            return true;
        }
        internal static bool Running => _running;

        // ------------------------------------------------------------ called by the rewritten methods

        /// <summary>At the head of a loop: is it time to stop?</summary>
        public static bool Check(bool may)
        {
            if (!may || --_skip > 0) return false;
            long now = Now(), took = now - _last;
            _last = now;
            // Look at the clock about every 0.1 ms. (Not seldom, however short the rounds: those of the next loop may be long.)
            long wanted = Stopwatch.Frequency / 10000;
            if (took < wanted / 2) _stride = Math.Min(_stride * 2, 8);
            else if (took > wanted) _stride = (int)Math.Max(1, _stride * wanted / took);
            _skip = _stride;
            if (now < _deadline) return false;
            Unwinding = true;
            return true;
        }

        /// <summary>The same before and after a call that is known to take long. (It says nothing about how long a loop's rounds are.)</summary>
        public static bool CheckNow(bool may)
        {
            if (!may) return false;
            _last = Now();
            if (_last < _deadline) return false;
            Unwinding = true;
            return true;
        }

        private static long Now()
        {
            long now = Stopwatch.GetTimestamp();
            if (Slow != null && now - _last > Stopwatch.Frequency / 50) Slow((now - _last) * 1000.0 / Stopwatch.Frequency);
            return now;
        }

        // Calls into the engine that take milliseconds each, by type and name.
        internal static readonly HashSet<string> Heavy = new HashSet<string>
        {
            "TerrainData.GetAlphamaps", "TerrainData.SetAlphamaps", "TerrainData.GetHeights", "TerrainData.SetHeights", "TerrainData.SetDetailResolution", "TerrainData.SetDetailLayer",
            "TerrainData.GetDetailLayer", "TerrainData.set_detailPrototypes", "TerrainData.set_heightmapResolution", "TerrainData.set_alphamapResolution", "TerrainData.set_terrainLayers",
            "TerrainData.set_treeInstances", "TerrainData.SetTreeInstances", "TerrainData.RefreshPrototypes", "Terrain.Flush", "Terrain.CreateTerrainGameObject", "Terrain.set_terrainData",
            "TerrainCollider.set_terrainData", "MeshCollider.set_sharedMesh", "Object.Instantiate", "Object.FindObjectsOfType", "Resources.FindObjectsOfTypeAll", "AssetBundle.LoadFromFile",
            "AssetBundle.LoadAllAssets", "AssetBundle.LoadAsset", "ImageConversion.LoadImage", "Texture2D.Apply", "Texture2D.SetPixels", "Texture2D.SetPixels32", "Texture2D.GetPixels", "Texture2D.GetPixels32",
            "Texture2D.ReadPixels", "Texture2D.Compress", "Mesh.RecalculateNormals", "Mesh.RecalculateTangents", "Mesh.CombineMeshes", "Physics.SyncTransforms",
            "GameObject.SetActive", "File.ReadAllBytes",
        };

        // Of those, the ones that put something solid at the origin of the world, for the next lines to move to its place. No stop in
        // between: a whole island stood in the way of a ship there, for a frame.
        internal static readonly HashSet<string> Unplaced = new HashSet<string> { "Object.Instantiate", "Terrain.CreateTerrainGameObject" };

        /// <summary>For finding what cannot be interrupted: told of every 20 ms and more without a loop's head.</summary>
        internal static Action<double> Slow;

        public static bool TakeLink() { bool may = _link; _link = false; return may; }
        public static void LinkIf(bool may) { if (may) _link = true; }

        /// <summary>The same delegate, or one to the copy of its method.</summary>
        public static Delegate LinkFor(Delegate d, bool may)
        {
            if (!may || d == null) return d;
            if (_made.Contains(d)) { _link = true; return d; }
            MethodInfo copy;
            lock (Copies) if (d.GetInvocationList().Length != 1 || !Copies.TryGetValue(d.Method, out copy)) return d;
            // (A copy takes its object as its first argument.)
            Delegate made = d.Method.IsStatic ? Delegate.CreateDelegate(d.GetType(), copy) : Delegate.CreateDelegate(d.GetType(), d.Target, copy);
            _made.Add(made);
            _link = true;
            return made;
        }
        public static void Push(object[] values, int state) => _frames.Push(new Frame { State = state, Values = values });
        public static object[] Pop(out int state)
        {
            Frame f = _frames.Pop();
            if (_frames.Count == 0) Rewinding = false;
            state = f.State;
            return f.Values;
        }

        // ------------------------------------------------------------ LINQ over a mod's own things

        // A lambda called by LINQ cannot stop half way, so in the rewritten methods these stand in for Sum, Count and Where.
        // (Where does its work at once instead of when it is asked for.)
        public static int SumOver(IEnumerable items, Delegate f) { object[] r = Each(items, f); int s = 0; if (r != null) for (int i = 1; i < r.Length; i += 2) s += (int)r[i]; return s; }
        public static int CountOver(IEnumerable items, Delegate f) { object[] r = Each(items, f); int s = 0; if (r != null) for (int i = 1; i < r.Length; i += 2) if ((bool)r[i]) s++; return s; }
        public static object WhereOver(IEnumerable items, Delegate f)
        {
            object[] r = Each(items, f);
            if (r == null) return null;
            var kept = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(f.GetType().GetGenericArguments()[0]));
            for (int i = 0; i < r.Length; i += 2) if ((bool)r[i + 1]) kept.Add(r[i]);
            return kept;
        }

        // Item, result, item, result...; null when it stopped half way.
        private static object[] Each(IEnumerable items, Delegate f)
        {
            bool may = TakeLink();
            object[] list; int i = 0;
            if (may && Rewinding) { object[] v = Pop(out i); list = (object[])v[0]; f = (Delegate)v[1]; }
            else list = items.Cast<object>().SelectMany(x => new[] { x, null }).ToArray();
            for (; i < list.Length; i += 2)
            {
                f = LinkFor(f, may);
                object result;
                try { result = f.DynamicInvoke(list[i]); }
                catch (TargetInvocationException e) when (e.InnerException != null) { System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e.InnerException).Throw(); throw; }
                if (may && Unwinding) { Push(new object[] { list, f }, i); return null; }
                list[i + 1] = result;
                if (Check(may)) { Push(new object[] { list, f }, i + 2); return null; }
            }
            return list;
        }

        private static readonly MethodInfo Sum = AccessTools.Method(typeof(Resumable), nameof(SumOver)), CountIf = AccessTools.Method(typeof(Resumable), nameof(CountOver)),
            Where = AccessTools.Method(typeof(Resumable), nameof(WhereOver));

        private static MethodInfo StandIn(MethodBase called, Assembly mine)
        {
            if (called.DeclaringType != typeof(Enumerable) || !called.IsGenericMethod) return null;
            Type[] of = called.GetGenericArguments();
            ParameterInfo[] p = called.GetParameters();
            if (of.Length != 1 || of[0].Assembly != mine || p.Length != 2) return null;
            if (called.Name == "Sum" && p[1].ParameterType == typeof(Func<,>).MakeGenericType(of[0], typeof(int))) return Sum;
            if (p[1].ParameterType != typeof(Func<,>).MakeGenericType(of[0], typeof(bool))) return null;
            return called.Name == "Count" ? CountIf : called.Name == "Where" ? Where : null;
        }

        // ------------------------------------------------------------ choosing what to rewrite

        /// <summary>The methods of one mod that lie on the way from where a build begins to its long loops.</summary>
        internal sealed class Work
        {
            public readonly List<MethodBase> Methods = new List<MethodBase>();
            public readonly List<string> Refused = new List<string>();
            public volatile bool Ready;

            /// <summary>Copies them all, into an assembly in memory. May be done on another thread.</summary>
            public void Make()
            {
                var mine = new HashSet<MethodBase>(Methods);
                var bodies = new Dictionary<MethodBase, ILBody>();
                // One that cannot be copied is called as it is, so the others have to know.
                for (bool again = true; again;)
                {
                    again = false;
                    bodies.Clear();
                    foreach (MethodBase m in Methods)
                    {
                        if (!mine.Contains(m)) continue;
                        try
                        {
                            ILBody body = ILBody.Read(m);
                            body.Code = Rewrite(body.Code, body, m, mine);
                            bodies[m] = body;
                        }
                        catch (Exception e)
                        {
                            Refused.Add(m.DeclaringType.Name + "." + m.Name + ": " + (e.InnerException ?? e).Message);
                            mine.Remove(m);
                            again = true;
                            break;
                        }
                    }
                }
                Dictionary<MethodBase, MethodInfo> made = ILBody.Compile(bodies);
                lock (Copies) foreach (var c in made) Copies[c.Key] = c.Value;
                Ready = true;
            }

            public void Forget() { lock (Copies) foreach (MethodBase m in Methods) Copies.Remove(m); Ready = false; }
        }

        internal static Work Plan(IEnumerable<MethodBase> methods)
        {
            var work = new Work();
            foreach (MethodBase m in methods.Distinct())
            {
                string why = Unfit(m);
                if (why != null) work.Refused.Add(m.DeclaringType.Name + "." + m.Name + " " + why); else work.Methods.Add(m);
            }
            return work;
        }

        internal static MethodInfo CopyOf(MethodBase m) { lock (Copies) return Copies.TryGetValue(m, out MethodInfo c) ? c : null; }

        /// <summary>A call of the copy of a method; null when there is none.</summary>
        internal static Func<object> Call(MethodBase m, object on)
        {
            MethodInfo copy;
            lock (Copies) if (!Copies.TryGetValue(m, out copy)) return null;
            Type type = copy.ReturnType == typeof(void) ? typeof(Action) : typeof(Func<>).MakeGenericType(copy.ReturnType);
            Delegate f = m.IsStatic ? Delegate.CreateDelegate(type, copy) : Delegate.CreateDelegate(type, on, copy);
            if (f is Action act) return () => { act(); return null; };
            if (f is Func<bool> b) return () => b();
            return (Func<object>)f;
        }

        /// <summary>Those of "Namespace.Type+Nested::Method" that are there, with all overloads.</summary>
        internal static List<MethodBase> Find(Assembly assembly, IEnumerable<string> names)
        {
            var found = new List<MethodBase>();
            const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly;
            foreach (var type in names.GroupBy(n => n.Substring(0, n.IndexOf("::"))))
            {
                Type t = assembly.GetType(type.Key);
                if (t == null) continue;
                var wanted = new HashSet<string>(type.Select(n => n.Substring(n.IndexOf("::") + 2)));
                foreach (MethodInfo m in t.GetMethods(all)) if (wanted.Contains(m.Name) && m.GetMethodBody() != null) found.Add(m);
            }
            return found;
        }

        private static string Unfit(MethodBase m)
        {
            if (m.IsConstructor) return "a constructor";
            if (m.ContainsGenericParameters) return "generic";
            if (!m.IsStatic && m.DeclaringType.IsValueType) return "of a struct";
            if (m.GetParameters().Any(p => p.ParameterType.IsPointer)) return "takes a pointer";
            if (m.IsVirtual && !m.IsFinal) return "virtual";
            if (((MethodInfo)m).ReturnType.IsByRef) return "returns a reference";
            if (m.GetMethodBody().LocalVariables.Any(l => l.LocalType.IsByRef || l.LocalType.IsPointer || l.IsPinned)) return "keeps a reference";
            Patches patches = Harmony.GetPatchInfo(m);
            if (patches != null && patches.Owners.Any(o => o != Plugin.PLUGIN_ID)) return "is changed by another mod";
            return null;
        }

        // ------------------------------------------------------------ rewriting

        private sealed class Point
        {
            public int At;                       // the instruction it stands before
            public MethodBase Call;              // null: the head of a loop, or
            public bool Now;                     // before or after a heavy call
            public bool Copy;
            public bool Invoke;                  // the call of a delegate
            public List<Type> Under, Args;
            public List<Var> Temps;
            public List<int[]> Again;            // for each reference among them, the instructions that make it anew; null for a value
            public int State;
            public Lab Resume;
            public List<int> Tries;              // the try blocks round it, outermost first
        }

        private static List<Ins> Rewrite(List<Ins> source, ILBody il, MethodBase me, HashSet<MethodBase> mine)
        {
            // One try block to an instruction: "try ... catch ... finally" begins two at once.
            var code = new List<Ins>();
            foreach (Ins c in source)
            {
                while (c.blocks.Count(b => b.blockType == ExceptionBlockType.BeginExceptionBlock) > 1)
                {
                    var extra = new Ins(OpCodes.Nop);
                    extra.labels.AddRange(c.labels); c.labels.Clear();
                    ExceptionBlock begin = c.blocks.First(b => b.blockType == ExceptionBlockType.BeginExceptionBlock);
                    extra.blocks.Add(begin); c.blocks.Remove(begin);
                    code.Add(extra);
                }
                if (c.opcode == OpCodes.Call && c.operand is MethodInfo linq) c.operand = StandIn(linq, me.DeclaringType.Assembly) ?? linq;
                code.Add(c);
            }
            var body = me.GetMethodBody();
            int n = code.Count;

            // Where each instruction stands among try blocks, and whether in a catch or finally.
            var trysAt = new List<int>[n];
            var handled = new bool[n];
            var finals = new Dictionary<int, int>();    // from the first instruction of a finally block to its last
            {
                var open = new List<int>(); var inHandler = new Stack<bool>(); var final = new Stack<int>();
                for (int i = 0; i < n; i++)
                {
                    foreach (ExceptionBlock b in code[i].blocks)
                    {
                        if (b.blockType == ExceptionBlockType.BeginExceptionBlock) { open.Add(i); inHandler.Push(false); final.Push(-1); }
                        else if (b.blockType != ExceptionBlockType.EndExceptionBlock)
                        {
                            inHandler.Pop(); inHandler.Push(true);
                            if (b.blockType == ExceptionBlockType.BeginFinallyBlock) { final.Pop(); final.Push(i); }
                        }
                    }
                    trysAt[i] = new List<int>(open);
                    handled[i] = inHandler.Contains(true);
                    foreach (ExceptionBlock b in code[i].blocks)
                        if (b.blockType == ExceptionBlockType.EndExceptionBlock) { open.RemoveAt(open.Count - 1); inHandler.Pop(); int f = final.Pop(); if (f >= 0) finals[f] = i; }
                }
            }

            var at = new Dictionary<Lab, int>();
            for (int i = 0; i < n; i++) foreach (Lab l in code[i].labels) at[l] = i;
            var heads = new HashSet<int>();
            for (int i = 0; i < n; i++)
            {
                if (code[i].operand is Lab l && at[l] <= i) heads.Add(at[l]);
                else if (code[i].operand is Lab[] ls) foreach (Lab x in ls) if (at[x] <= i) heads.Add(at[x]);
            }

            var stacks = Stacks(code, at, me, body, out List<int>[] makers);
            var points = new List<Point>();
            for (int i = 0; i < n; i++)
            {
                if (handled[i] || stacks[i] == null) continue;
                if (heads.Contains(i) && stacks[i].Count == 0)
                    points.Add(new Point { At = i, Tries = trysAt[i] });
                var called = code[i].operand as MethodBase;
                if (called == null || (code[i].opcode != OpCodes.Call && code[i].opcode != OpCodes.Callvirt)) continue;
                bool invoke = called.Name == "Invoke" && typeof(Delegate).IsAssignableFrom(called.DeclaringType) && !called.GetParameters().Any(p => p.ParameterType.IsByRef);
                bool copy = !invoke && mine.Contains(called);
                if (!invoke && !copy && called != Sum && called != CountIf && called != Where) continue;
                if (i > 0 && (code[i - 1].opcode == OpCodes.Constrained || code[i - 1].opcode == OpCodes.Tailcall)) continue;
                var args = called.GetParameters().Select(p => p.ParameterType).ToList();
                if (!called.IsStatic) args.Insert(0, called.DeclaringType);
                var under = stacks[i].Take(stacks[i].Count - args.Count).ToList();
                if (under.Any(t => t == null || t.IsPointer)) continue;
                // A reference cannot be put away; the instructions that made it are run again.
                var all = under.Concat(args).ToList();
                var again = all.Select((t, k) => t.IsByRef ? Remake(code, makers, makers[i][k]) : null).ToList();
                if (all.Where((t, k) => t.IsByRef && again[k] == null).Any()) continue;
                points.Add(new Point { At = i, Call = called, Copy = copy, Invoke = invoke, Args = args, Under = under, Again = again, Tries = trysAt[i] });
            }
            // Before the statement a heavy call is in, and after it (which may also be before the next).
            var looked = new HashSet<int>(points.Where(p => p.Call == null).Select(p => p.At));
            for (int i = 0; i < n; i++)
            {
                if (stacks[i] == null || !(code[i].operand is MethodBase h) || !Unplaced.Contains(h.DeclaringType.Name + "." + h.Name)) continue;
                int to = i + 1;
                while (to < n && stacks[to] != null && stacks[to].Count > 0) to++;
                looked.Add(to);
            }
            for (int i = 0; i < n; i++)
            {
                if (handled[i] || stacks[i] == null || !(code[i].operand is MethodBase h) || !Heavy.Contains(h.DeclaringType.Name + "." + h.Name)) continue;
                int from = i, to = i + 1;
                while (from > 0 && stacks[from] != null && stacks[from].Count > 0) from--;
                while (to < n && stacks[to] != null && stacks[to].Count > 0) to++;
                foreach (int k in new[] { from, to })
                    if (k < n && stacks[k] != null && stacks[k].Count == 0 && !handled[k] && looked.Add(k)) points.Add(new Point { At = k, Now = true, Tries = trysAt[k] });
            }
            if (points.Count == 0) return code;

            // Everything to be put away: arguments, variables, and what lay ready for a call.
            var keep = new List<object>();
            var types = new List<Type>();
            var pars = me.GetParameters();
            for (int a = 0; a < pars.Length; a++) if (!pars[a].ParameterType.IsByRef) { keep.Add(a + (me.IsStatic ? 0 : 1)); types.Add(pars[a].ParameterType); }
            foreach (LocalVariableInfo l in body.LocalVariables) { keep.Add(l); types.Add(l.LocalType); }
            var pool = new Dictionary<Type, List<Var>>();
            foreach (Point p in points.Where(p => p.Call != null))
            {
                p.Temps = new List<Var>();
                foreach (Type t in p.Under.Concat(p.Args))
                {
                    if (!pool.TryGetValue(t, out var list)) pool[t] = list = new List<Var>();
                    Var v = list.FirstOrDefault(x => !p.Temps.Contains(x));
                    if (v == null) { v = il.DeclareLocal(t); list.Add(v); if (!t.IsByRef) { keep.Add(v); types.Add(t); } }
                    p.Temps.Add(v);
                }
            }
            Var may = il.DeclareLocal(typeof(bool)), state = il.DeclareLocal(typeof(int)), values = il.DeclareLocal(typeof(object[]));
            Type returns = ((MethodInfo)me).ReturnType;
            Var nothing = returns == typeof(void) ? null : il.DeclareLocal(returns);
            Lab exit = il.DefineLabel(), start = il.DefineLabel();
            for (int s = 0; s < points.Count; s++) { points[s].State = s; points[s].Resume = il.DefineLabel(); }

            // A label just before each try block with a point in it: a try can only be entered at its top.
            var tops = new Dictionary<int, Lab>();
            foreach (int t in points.SelectMany(p => p.Tries).Distinct()) tops[t] = il.DefineLabel();
            Lab Way(Point p, int depth) => depth < p.Tries.Count ? tops[p.Tries[depth]] : p.Resume;

            Ins Op(OpCode o, object x = null) => new Ins(o, x);
            Ins To(string name) => Op(OpCodes.Call, AccessTools.Method(typeof(Resumable), name));
            Ins Flag(string name) => Op(OpCodes.Ldsfld, AccessTools.Field(typeof(Resumable), name));
            Ins Load(object v) => v is int a ? Op(OpCodes.Ldarg, (short)a) : v is Var b ? Op(OpCodes.Ldloc, b) : Op(OpCodes.Ldloc, (short)((LocalVariableInfo)v).LocalIndex);
            Ins Store(object v) => v is int a ? Op(OpCodes.Starg, (short)a) : v is Var b ? Op(OpCodes.Stloc, b) : Op(OpCodes.Stloc, (short)((LocalVariableInfo)v).LocalIndex);

            // One place puts everything away, shared by all points: they only set the state. It lies outside every try block.
            var outp = new List<Ins>(n + points.Count * 12 + keep.Count * 12);
            outp.Add(To(nameof(TakeLink))); outp.Add(Op(OpCodes.Stloc, may));
            outp.Add(Op(OpCodes.Ldc_I4_M1)); outp.Add(Op(OpCodes.Stloc, state));
            outp.Add(Op(OpCodes.Ldloc, may)); outp.Add(Op(OpCodes.Brfalse, start));
            outp.Add(Flag(nameof(Rewinding))); outp.Add(Op(OpCodes.Brfalse, start));
            outp.Add(Op(OpCodes.Ldloca, state)); outp.Add(To(nameof(Pop))); outp.Add(Op(OpCodes.Stloc, values));
            for (int k = 0; k < keep.Count; k++)
            {
                outp.Add(Op(OpCodes.Ldloc, values)); outp.Add(Op(OpCodes.Ldc_I4, k)); outp.Add(Op(OpCodes.Ldelem_Ref));
                outp.Add(Op(OpCodes.Unbox_Any, types[k])); outp.Add(Store(keep[k]));
            }
            void Turn(Point p, Lab to) { outp.Add(Op(OpCodes.Ldloc, state)); outp.Add(Op(OpCodes.Ldc_I4, p.State)); outp.Add(Op(OpCodes.Beq, to)); }
            foreach (Point p in points) Turn(p, Way(p, 0));
            var first = Op(OpCodes.Nop); first.labels.Add(start); outp.Add(first);

            // Stopping half way is not leaving: a finally block is passed over then.
            var over = new Dictionary<int, Lab>();
            foreach (var f in finals)
            {
                if (code[f.Value].opcode != OpCodes.Endfinally) throw new NotSupportedException("a finally block with an odd end");
                over[f.Key] = il.DefineLabel();
            }
            var overs = finals.ToDictionary(f => f.Value, f => over[f.Key]);
            var starting = points.ToLookup(p => p.At);
            for (int i = 0; i < n; i++)
            {
                Ins c = code[i];
                if (overs.TryGetValue(i, out Lab past))
                {
                    var land = Op(OpCodes.Nop); land.labels.AddRange(c.labels); land.labels.Add(past); c.labels.Clear();
                    outp.Add(land);
                }
                if (tops.TryGetValue(i, out Lab top))
                {
                    // Into the try, and from there on to where it stopped.
                    var outside = Op(OpCodes.Nop); outside.labels.Add(top); outside.labels.AddRange(c.labels); c.labels.Clear();
                    outp.Add(outside);
                    var opening = c.blocks.Where(b => b.blockType == ExceptionBlockType.BeginExceptionBlock).ToList();
                    c.blocks.RemoveAll(b => b.blockType == ExceptionBlockType.BeginExceptionBlock);
                    var inside = Op(OpCodes.Nop); inside.blocks.AddRange(opening); outp.Add(inside);
                    foreach (Point p in points) { int d = p.Tries.IndexOf(i); if (d >= 0) Turn(p, Way(p, d + 1)); }
                }
                if (finals.ContainsKey(i))
                {
                    var ask = Op(OpCodes.Ldloc, may); ask.labels.AddRange(c.labels); c.labels.Clear();
                    var begin = c.blocks.Where(b => b.blockType != ExceptionBlockType.EndExceptionBlock).ToList();
                    ask.blocks.AddRange(begin); c.blocks.RemoveAll(begin.Contains);
                    outp.Add(ask); outp.Add(Flag(nameof(Unwinding))); outp.Add(Op(OpCodes.And)); outp.Add(Op(OpCodes.Brtrue, over[i]));
                }
                Point loop = starting[i].FirstOrDefault(p => p.Call == null), call = starting[i].FirstOrDefault(p => p.Call != null);
                if (loop != null)
                {
                    Lab on = il.DefineLabel();
                    // (its labels have gone to the top of the try block if it begins one; then the loop is looked at from inside)
                    var ask = Op(OpCodes.Ldloc, may); ask.labels.AddRange(c.labels); c.labels.Clear();
                    var begin = c.blocks.Where(b => b.blockType != ExceptionBlockType.EndExceptionBlock).ToList();
                    ask.blocks.AddRange(begin); c.blocks.RemoveAll(begin.Contains);
                    outp.Add(ask); outp.Add(To(loop.Now ? nameof(CheckNow) : nameof(Check))); outp.Add(Op(OpCodes.Brfalse, on));
                    outp.Add(Op(OpCodes.Ldc_I4, loop.State)); outp.Add(Op(OpCodes.Stloc, state));
                    outp.Add(Op(loop.Tries.Count > 0 ? OpCodes.Leave : OpCodes.Br, exit));
                    var back = Op(OpCodes.Ldc_I4_M1); back.labels.Add(loop.Resume); outp.Add(back); outp.Add(Op(OpCodes.Stloc, state));
                    c.labels.Add(on);
                }
                if (call == null) { outp.Add(c); continue; }

                var all = call.Temps;
                int under = call.Under.Count;
                var spill = new List<Ins>();
                for (int t = all.Count - 1; t >= 0; t--) spill.Add(Op(OpCodes.Stloc, all[t]));
                if (spill.Count == 0) spill.Add(Op(OpCodes.Nop));
                spill[0].labels.AddRange(c.labels); c.labels.Clear();
                var opens = c.blocks.Where(b => b.blockType != ExceptionBlockType.EndExceptionBlock).ToList();
                spill[0].blocks.AddRange(opens); c.blocks.RemoveAll(opens.Contains);
                var ends = c.blocks.ToList(); c.blocks.Clear();
                outp.AddRange(spill);
                Lab again = il.DefineLabel(), done = il.DefineLabel();
                outp.Add(Op(OpCodes.Br, again));
                var resume = Op(OpCodes.Ldc_I4_M1); resume.labels.Add(call.Resume); outp.Add(resume); outp.Add(Op(OpCodes.Stloc, state));
                for (int t = 0; t < all.Count; t++)
                {
                    if (call.Again[t] == null) continue;
                    foreach (int k in call.Again[t]) outp.Add(new Ins(code[k].opcode, code[k].operand));
                    outp.Add(Op(OpCodes.Stloc, all[t]));
                }
                for (int t = under; t < all.Count; t++)
                {
                    var l = Op(OpCodes.Ldloc, all[t]); if (t == under) l.labels.Add(again); outp.Add(l);
                    if (!call.Invoke || t != under) continue;
                    outp.Add(Op(OpCodes.Ldloc, may)); outp.Add(To(nameof(LinkFor))); outp.Add(Op(OpCodes.Castclass, call.Args[0]));
                    outp.Add(Op(OpCodes.Dup)); outp.Add(Op(OpCodes.Stloc, all[t]));
                }
                if (!call.Invoke)
                {
                    var link = Op(OpCodes.Ldloc, may); if (under == all.Count) link.labels.Add(again);
                    outp.Add(link); outp.Add(To(nameof(LinkIf)));
                }
                outp.Add(call.Copy ? Op(OpCodes.Call, new Copied { Of = call.Call }) : c);
                Type gives = (call.Call as MethodInfo).ReturnType;
                outp.Add(Op(OpCodes.Ldloc, may)); outp.Add(Op(OpCodes.Brfalse, done));
                outp.Add(Flag(nameof(Unwinding))); outp.Add(Op(OpCodes.Brfalse, done));
                if (gives != typeof(void)) outp.Add(Op(OpCodes.Pop));
                outp.Add(Op(OpCodes.Ldc_I4, call.State)); outp.Add(Op(OpCodes.Stloc, state));
                outp.Add(Op(call.Tries.Count > 0 ? OpCodes.Leave : OpCodes.Br, exit));
                var fine = Op(OpCodes.Nop); fine.labels.Add(done); outp.Add(fine);
                if (under > 0)
                {
                    // Back under the result with what lay below the arguments.
                    Var res = null;
                    if (gives != typeof(void)) { res = il.DeclareLocal(gives); outp.Add(Op(OpCodes.Stloc, res)); }
                    for (int t = 0; t < under; t++) outp.Add(Op(OpCodes.Ldloc, all[t]));
                    if (res != null) outp.Add(Op(OpCodes.Ldloc, res));
                }
                outp[outp.Count - 1].blocks.AddRange(ends);
            }

            var close = Op(OpCodes.Ldc_I4, keep.Count); close.labels.Add(exit); outp.Add(close);
            outp.Add(Op(OpCodes.Newarr, typeof(object)));
            for (int k = 0; k < keep.Count; k++)
            {
                outp.Add(Op(OpCodes.Dup)); outp.Add(Op(OpCodes.Ldc_I4, k)); outp.Add(Load(keep[k]));
                if (types[k].IsValueType) outp.Add(Op(OpCodes.Box, types[k]));
                outp.Add(Op(OpCodes.Stelem_Ref));
            }
            outp.Add(Op(OpCodes.Ldloc, state)); outp.Add(To(nameof(Push)));
            if (nothing != null) outp.Add(Op(OpCodes.Ldloc, nothing));
            outp.Add(Op(OpCodes.Ret));
            return outp;
        }

        // ------------------------------------------------------------ what lies on the stack

        // The instructions that make a reference (the address of a variable, or of a field of what a variable holds); null if it is anything else.
        private static int[] Remake(List<Ins> code, List<int>[] makers, int by)
        {
            if (by < 0) return null;
            string name = code[by].opcode.Name;
            if (name.StartsWith("ldloca") || name.StartsWith("ldarga") || name == "ldsflda") return new[] { by };
            if ((name.StartsWith("ldloc") || name.StartsWith("ldarg")) && !name.EndsWith("a.s")) return new[] { by };
            if (name != "ldflda" || makers[by] == null) return null;
            int[] of = Remake(code, makers, makers[by][makers[by].Count - 1]);
            return of?.Concat(new[] { by }).ToArray();
        }

        // The types on the stack before each instruction, and which instruction put each there (-1: more than one might have); a type that could not be told is null, and so is the list of an
        // instruction that is never reached.
        private static List<Type>[] Stacks(List<Ins> code, Dictionary<Lab, int> at, MethodBase me, MethodBody body, out List<int>[] makers)
        {
            var before = new List<Type>[code.Count];
            var by = makers = new List<int>[code.Count];
            var queue = new Queue<int>();
            void Reach(int i, List<Type> s, List<int> m)
            {
                if (i >= code.Count) return;
                if (before[i] == null) { before[i] = s; by[i] = m; queue.Enqueue(i); return; }
                bool changed = false;
                for (int k = 0; k < m.Count; k++) if (by[i][k] != m[k] && by[i][k] != -1) { by[i][k] = -1; changed = true; }
                if (changed) queue.Enqueue(i);
            }
            Reach(0, new List<Type>(), new List<int>());
            for (int i = 0; i < code.Count; i++)
                foreach (ExceptionBlock b in code[i].blocks)
                    if (b.blockType == ExceptionBlockType.BeginCatchBlock) Reach(i, new List<Type> { b.catchType ?? typeof(object) }, new List<int> { -1 });
                    else if (b.blockType == ExceptionBlockType.BeginFinallyBlock || b.blockType == ExceptionBlockType.BeginFaultBlock) Reach(i, new List<Type>(), new List<int>());
            var pars = me.GetParameters().Select(p => p.ParameterType).ToList();
            if (!me.IsStatic) pars.Insert(0, me.DeclaringType);
            while (queue.Count > 0)
            {
                int i = queue.Dequeue();
                Ins c = code[i];
                var s = new List<Type>(before[i]);
                var made = new List<int>(by[i]);
                Type Pop() { Type t = s[s.Count - 1]; s.RemoveAt(s.Count - 1); if (made.Count > s.Count) made.RemoveAt(s.Count); return t; }
                OpCode o = c.opcode;
                string name = o.Name;
                Type local = Local(c, body);
                if (o == OpCodes.Leave || o == OpCodes.Leave_S) { s.Clear(); made.Clear(); }
                else if (o == OpCodes.Dup) { s.Add(s[s.Count - 1]); made.Add(made[made.Count - 1]); }
                else if (o == OpCodes.Call || o == OpCodes.Callvirt || o == OpCodes.Newobj)
                {
                    var m = (MethodBase)c.operand;
                    for (int k = m.GetParameters().Length; k > 0; k--) Pop();
                    if (o != OpCodes.Newobj && !m.IsStatic) Pop();
                    Type r = o == OpCodes.Newobj ? m.DeclaringType : m is MethodInfo mi ? mi.ReturnType : typeof(void);
                    if (r != typeof(void)) s.Add(r);
                }
                else if (o == OpCodes.Ret || o == OpCodes.Throw || o == OpCodes.Rethrow || o == OpCodes.Endfinally || o == OpCodes.Endfilter) continue;
                else if (o == OpCodes.Calli) throw new NotSupportedException("calli");
                else
                {
                    Type a = null;
                    int pops = Pops(o.StackBehaviourPop), pushes = Pushes(o.StackBehaviourPush);
                    for (int k = 0; k < pops; k++) a = Pop();       // the lowest of them in the end
                    if (pushes > 0)
                    {
                        Type t = null;
                        if (name.StartsWith("ldarga")) t = pars[Convert.ToInt32(c.operand)].MakeByRefType();
                        else if (name.StartsWith("ldloca")) t = (c.operand is LocalVariableInfo lv ? lv.LocalType : body.LocalVariables[Convert.ToInt32(c.operand)].LocalType).MakeByRefType();
                        else if (name.StartsWith("ldarg")) t = pars[Arg(c)];
                        else if (name.StartsWith("ldloc")) t = local;
                        else if (o == OpCodes.Ldfld || o == OpCodes.Ldsfld) t = ((FieldInfo)c.operand).FieldType;
                        else if (o == OpCodes.Ldstr) t = typeof(string);
                        else if (o == OpCodes.Ldnull) t = typeof(object);
                        else if (o == OpCodes.Newarr) t = ((Type)c.operand).MakeArrayType();
                        else if (o == OpCodes.Unbox_Any || o == OpCodes.Castclass || o == OpCodes.Isinst || o == OpCodes.Ldelem || o == OpCodes.Ldobj) t = (Type)c.operand;
                        else if (o == OpCodes.Box) t = typeof(object);
                        else if (o == OpCodes.Ldelem_Ref) t = a != null && a.IsArray ? a.GetElementType() : null;
                        else if (o == OpCodes.Ldflda || o == OpCodes.Ldsflda) t = ((FieldInfo)c.operand).FieldType.MakeByRefType();
                        else if (o == OpCodes.Ldelema || o == OpCodes.Unbox) t = ((Type)c.operand).MakeByRefType();
                        else if (name.StartsWith("ldc.i4") || name.StartsWith("ceq") || name.StartsWith("cgt") || name.StartsWith("clt") || name.StartsWith("conv.i1") || name.StartsWith("conv.i2")
                            || name.StartsWith("conv.i4") || name.StartsWith("conv.u1") || name.StartsWith("conv.u2") || name.StartsWith("conv.u4") || name.StartsWith("ldelem.i1")
                            || name.StartsWith("ldelem.i2") || name.StartsWith("ldelem.i4") || name.StartsWith("ldelem.u") || o == OpCodes.Sizeof) t = typeof(int);
                        else if (name == "ldc.i8" || name == "conv.i8" || name == "conv.u8" || name == "ldelem.i8") t = typeof(long);
                        else if (name == "ldc.r4" || name == "conv.r4" || name == "ldelem.r4") t = typeof(float);
                        else if (name == "ldc.r8" || name == "conv.r8" || name == "ldelem.r8") t = typeof(double);
                        else if (name == "add" || name == "sub" || name == "mul" || name == "div" || name == "rem" || name == "neg" || name == "not" || name == "and" || name == "or" || name == "xor" || name == "shl" || name.StartsWith("shr")) t = a == typeof(int) || a == typeof(long) || a == typeof(float) || a == typeof(double) ? a : null;
                        if (t != null && t.IsEnum) t = Enum.GetUnderlyingType(t);
                        for (int k = 0; k < pushes; k++) s.Add(t);
                    }
                }
                while (made.Count < s.Count) made.Add(i);
                if (c.operand is Lab l) Reach(at[l], new List<Type>(s), new List<int>(made));
                else if (c.operand is Lab[] ls) foreach (Lab x in ls) Reach(at[x], new List<Type>(s), new List<int>(made));
                if (o != OpCodes.Br && o != OpCodes.Br_S && o != OpCodes.Leave && o != OpCodes.Leave_S) Reach(i + 1, s, made);
            }
            return before;
        }

        private static int Arg(Ins c)
        {
            if (c.opcode == OpCodes.Ldarg_0) return 0;
            if (c.opcode == OpCodes.Ldarg_1) return 1;
            if (c.opcode == OpCodes.Ldarg_2) return 2;
            if (c.opcode == OpCodes.Ldarg_3) return 3;
            return Convert.ToInt32(c.operand);
        }

        private static Type Local(Ins c, MethodBody body)
        {
            OpCode o = c.opcode;
            int i = o == OpCodes.Ldloc_0 ? 0 : o == OpCodes.Ldloc_1 ? 1 : o == OpCodes.Ldloc_2 ? 2 : o == OpCodes.Ldloc_3 ? 3 : -1;
            if (o != OpCodes.Ldloc && o != OpCodes.Ldloc_S && i < 0) return null;
            if (c.operand is LocalVariableInfo l) return l.LocalType;
            return body.LocalVariables[i >= 0 ? i : Convert.ToInt32(c.operand)].LocalType;
        }

        private static int Pops(StackBehaviour b)
        {
            switch (b)
            {
                case StackBehaviour.Pop0: return 0;
                case StackBehaviour.Pop1: case StackBehaviour.Popi: case StackBehaviour.Popref: return 1;
                case StackBehaviour.Pop1_pop1: case StackBehaviour.Popi_pop1: case StackBehaviour.Popi_popi: case StackBehaviour.Popi_popi8:
                case StackBehaviour.Popi_popr4: case StackBehaviour.Popi_popr8: case StackBehaviour.Popref_pop1: case StackBehaviour.Popref_popi: return 2;
                case StackBehaviour.Varpop: throw new NotSupportedException("varpop");
                default: return 3;
            }
        }

        private static int Pushes(StackBehaviour b) => b == StackBehaviour.Push0 ? 0 : b == StackBehaviour.Push1_push1 ? 2 : 1;
    }
}
