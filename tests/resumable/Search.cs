using HarmonyLib;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;

/// <summary>Finds the methods of one assembly that lie on the way from roots to hot ones. Too slow to do while the game starts.</summary>
static class Search
{
    /// <summary>Hot ones are named "Type.Method" (their lambdas and local functions with them).</summary>
    public static List<MethodBase> Way(ICollection<MethodBase> roots, ICollection<string> hot, Func<MethodBase, bool> not)
    {
        var calls = new Dictionary<MethodBase, List<MethodBase>>();
        var loops = new HashSet<MethodBase>();
        var queue = new Queue<MethodBase>(roots);
        foreach (MethodBase r in roots) calls[r] = null;
        while (queue.Count > 0)
        {
            MethodBase m = queue.Dequeue();
            var to = calls[m] = new List<MethodBase>();
            IEnumerable<KeyValuePair<OpCode, object>> body;
            try { body = PatchProcessor.ReadMethodBody(m).ToList(); } catch (Exception) { continue; }
            if (Loops(m)) loops.Add(m);
            foreach (var i in body)
            {
                var c = i.Value as MethodBase;
                if (c == null || c.DeclaringType == null || c.DeclaringType.Assembly != m.DeclaringType.Assembly || c.GetMethodBody() == null || not(c)) continue;
                to.Add(c);
                if (calls.ContainsKey(c)) continue;
                calls[c] = null;
                queue.Enqueue(c);
            }
        }
        var wanted = new HashSet<MethodBase>();
        foreach (MethodBase m in calls.Keys)
            foreach (string h in hot)
            {
                int dot = h.IndexOf('.');
                string type = h.Substring(0, dot), name = h.Substring(dot + 1);
                if (Outer(m.DeclaringType) != type || (m.Name != name && !(m.Name.StartsWith("<" + name + ">") && loops.Contains(m)))) continue;
                wanted.Add(m);
            }
        for (bool more = true; more;)
        {
            more = false;
            foreach (var c in calls)
                if (!wanted.Contains(c.Key) && c.Value.Any(wanted.Contains)) more |= wanted.Add(c.Key);
        }
        return wanted.ToList();
    }

    private static bool Loops(MethodBase m)
    {
        var seen = new HashSet<Label>();
        foreach (CodeInstruction c in PatchProcessor.GetOriginalInstructions(m))
        {
            foreach (Label l in c.labels) seen.Add(l);
            if (c.operand is Label to && seen.Contains(to)) return true;
        }
        return false;
    }

    public static string Outer(Type t) { while (t.DeclaringType != null && t.Name.StartsWith("<")) t = t.DeclaringType; return t.Name; }

}
