using HarmonyLib;
using Mono.Cecil;
using MonoMod.Utils;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using C = Mono.Cecil.Cil;

namespace SailwindPerformance
{
    /// <summary>A place to jump to.</summary>
    internal sealed class Lab { }

    /// <summary>A variable of a method.</summary>
    internal sealed class Var { public Type Type; public int Index; }

    /// <summary>The copy of a method, as what is called.</summary>
    internal sealed class Copied { public MethodBase Of; }

    /// <summary>An instruction. (Harmony's own needs labels from the runtime, and Unity's has none.)</summary>
    internal sealed class Ins
    {
        public OpCode opcode;
        public object operand;
        public readonly List<Lab> labels = new List<Lab>();
        public readonly List<ExceptionBlock> blocks = new List<ExceptionBlock>();
        public Ins(OpCode o, object x = null) { opcode = o; operand = x; }
    }

    /// <summary>A method's instructions, read with nothing but reflection, so on any thread. (Harmony takes a tenth of a second for each method, and may be at work on the main one.)</summary>
    internal sealed class ILBody
    {
        public List<Ins> Code;
        public readonly List<Var> Vars = new List<Var>();
        public Var DeclareLocal(Type type) { var v = new Var { Type = type, Index = Vars.Count }; Vars.Add(v); return v; }
        public Lab DefineLabel() => new Lab();

        private static readonly OpCode[] One = new OpCode[256], Two = new OpCode[256];

        static ILBody()
        {
            foreach (FieldInfo f in typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
            {
                var o = (OpCode)f.GetValue(null);
                if (o.Size == 1) One[o.Value & 0xff] = o; else Two[o.Value & 0xff] = o;
            }
        }

        internal static ILBody Read(MethodBase m)
        {
            var il = new ILBody();
            MethodBody body = m.GetMethodBody();
            byte[] b = body.GetILAsByteArray();
            foreach (LocalVariableInfo l in body.LocalVariables.OrderBy(l => l.LocalIndex)) il.DeclareLocal(l.LocalType);
            Type[] typeArgs = m.DeclaringType.IsGenericType ? m.DeclaringType.GetGenericArguments() : null;
            var code = new List<Ins>();
            var at = new Dictionary<int, int>();
            var labels = new Dictionary<int, Lab>();
            Lab To(int offset) { if (!labels.TryGetValue(offset, out Lab l)) labels[offset] = l = il.DefineLabel(); return l; }
            int p = 0;
            int Int() { int v = BitConverter.ToInt32(b, p); p += 4; return v; }
            while (p < b.Length)
            {
                at[p] = code.Count;
                OpCode o = b[p] == 0xfe ? Two[b[++p]] : One[b[p]];
                p++;
                object x = null;
                switch (o.OperandType)
                {
                    case OperandType.InlineNone: break;
                    case OperandType.ShortInlineBrTarget: { int d = (sbyte)b[p++]; x = To(p + d); o = Long(o); break; }
                    case OperandType.InlineBrTarget: { int d = Int(); x = To(p + d); break; }
                    case OperandType.InlineSwitch: { int n = Int(); int from = p + 4 * n; x = Enumerable.Range(0, n).Select(_ => To(from + Int())).ToArray(); break; }
                    case OperandType.ShortInlineI: if (o == OpCodes.Ldc_I4_S) x = (sbyte)b[p]; else x = b[p]; p++; break;
                    case OperandType.ShortInlineVar: x = (short)b[p++]; o = Long(o); break;
                    case OperandType.InlineVar: x = BitConverter.ToInt16(b, p); p += 2; break;
                    case OperandType.InlineI: x = Int(); break;
                    case OperandType.InlineI8: x = BitConverter.ToInt64(b, p); p += 8; break;
                    case OperandType.ShortInlineR: x = BitConverter.ToSingle(b, p); p += 4; break;
                    case OperandType.InlineR: x = BitConverter.ToDouble(b, p); p += 8; break;
                    case OperandType.InlineString: x = m.Module.ResolveString(Int()); break;
                    case OperandType.InlineField: x = m.Module.ResolveField(Int(), typeArgs, null); break;
                    case OperandType.InlineMethod: x = m.Module.ResolveMethod(Int(), typeArgs, null); break;
                    case OperandType.InlineType: x = m.Module.ResolveType(Int(), typeArgs, null); break;
                    case OperandType.InlineTok: x = m.Module.ResolveMember(Int(), typeArgs, null); break;
                    default: throw new NotSupportedException(o.Name);
                }
                code.Add(new Ins(o, x));
            }
            foreach (var l in labels) code[at[l.Key]].labels.Add(l.Value);

            // Clauses with the same try block are one block; those further in come first.
            foreach (var g in body.ExceptionHandlingClauses.GroupBy(c => new { c.TryOffset, c.TryLength }).Reverse())
            {
                code[at[g.Key.TryOffset]].blocks.Add(new ExceptionBlock(ExceptionBlockType.BeginExceptionBlock));
                foreach (ExceptionHandlingClause c in g)
                {
                    if (c.Flags == ExceptionHandlingClauseOptions.Filter) throw new NotSupportedException("a filter");
                    code[at[c.HandlerOffset]].blocks.Add(c.Flags == ExceptionHandlingClauseOptions.Clause ? new ExceptionBlock(ExceptionBlockType.BeginCatchBlock, c.CatchType)
                        : new ExceptionBlock(c.Flags == ExceptionHandlingClauseOptions.Finally ? ExceptionBlockType.BeginFinallyBlock : ExceptionBlockType.BeginFaultBlock));
                }
                int end = g.Max(c => c.HandlerOffset + c.HandlerLength);
                int last = at.TryGetValue(end, out int next) ? next - 1 : code.Count - 1;
                code[last].blocks.Add(new ExceptionBlock(ExceptionBlockType.EndExceptionBlock));
            }
            il.Code = code;
            return il;
        }

        // The jumps get longer.
        private static OpCode Long(OpCode o)
        {
            string name = o.Name.Substring(0, o.Name.Length - 2);
            return One.Concat(Two).First(x => x.Name == name);
        }

        private static readonly Dictionary<ushort, C.OpCode> Cecils = typeof(C.OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static).Select(f => (C.OpCode)f.GetValue(null)).ToDictionary(o => (ushort)o.Value);

        /// <summary>Compiles them into one class in memory, as static methods, each with its object as its first argument.</summary>
        internal static Dictionary<MethodBase, MethodInfo> Compile(Dictionary<MethodBase, ILBody> bodies)
        {
            string name = "SailwindPerformance.Copies" + System.Threading.Interlocked.Increment(ref _count);
            // The way Harmony (MonoMod) makes its own.
            ModuleDefinition module = ModuleDefinition.CreateModule(name, new ModuleParameters { Kind = ModuleKind.Dll, ReflectionImporterProvider = MMReflectionImporter.ProviderNoDefault });
            module.Assembly.CustomAttributes.Add(new CustomAttribute(module.ImportReference(typeof(System.Security.UnverifiableCodeAttribute).GetConstructor(Type.EmptyTypes))));
            var type = new TypeDefinition("", "Copies", Mono.Cecil.TypeAttributes.Public | Mono.Cecil.TypeAttributes.Abstract | Mono.Cecil.TypeAttributes.Sealed) { BaseType = module.TypeSystem.Object };
            module.Types.Add(type);
            var defs = new Dictionary<MethodBase, MethodDefinition>();
            foreach (MethodBase m in bodies.Keys)
            {
                var d = new MethodDefinition(m.Name + "_" + defs.Count, Mono.Cecil.MethodAttributes.Public | Mono.Cecil.MethodAttributes.Static | Mono.Cecil.MethodAttributes.HideBySig, module.ImportReference(((MethodInfo)m).ReturnType));
                if (!m.IsStatic) d.Parameters.Add(new ParameterDefinition(module.ImportReference(m.DeclaringType)));
                foreach (ParameterInfo p in m.GetParameters()) d.Parameters.Add(new ParameterDefinition(module.ImportReference(p.ParameterType)));
                type.Methods.Add(d);
                defs[m] = d;
            }
            foreach (var b in bodies) b.Value.Write(module, defs[b.Key], defs);
            Assembly made = ReflectionHelper.Load(module);
            made.SetMonoCorlibInternal(true);     // it may use what is private to the mod
            Type copies = made.GetType("Copies");
            return defs.ToDictionary(d => d.Key, d => copies.GetMethod(d.Value.Name));
        }
        private static int _count;

        private void Write(ModuleDefinition module, MethodDefinition d, Dictionary<MethodBase, MethodDefinition> defs)
        {
            C.MethodBody body = d.Body;
            body.InitLocals = true;
            foreach (Var v in Vars) body.Variables.Add(new C.VariableDefinition(module.ImportReference(v.Type)));
            var made = Code.Select(c => { C.Instruction i = C.Instruction.Create(C.OpCodes.Nop); i.OpCode = Cecils[(ushort)c.opcode.Value]; return i; }).ToList();
            var at = new Dictionary<Lab, C.Instruction>();
            for (int i = 0; i < Code.Count; i++) foreach (Lab l in Code[i].labels) at[l] = made[i];
            for (int i = 0; i < Code.Count; i++)
            {
                object x = Code[i].operand;
                bool arg = made[i].OpCode.OperandType == C.OperandType.InlineArg;
                made[i].Operand = x == null ? null
                    : x is Lab to ? at[to]
                    : x is Lab[] many ? many.Select(l => at[l]).ToArray()
                    : x is Var v ? body.Variables[v.Index]
                    : x is short n ? (arg ? d.Parameters[n] : (object)body.Variables[n])
                    : x is Copied c ? defs[c.Of]
                    : x is MethodBase m ? module.ImportReference(m)
                    : x is FieldInfo f ? module.ImportReference(f)
                    : x is Type t ? module.ImportReference(t)
                    : x;
                body.Instructions.Add(made[i]);
            }
            var open = new Stack<List<C.ExceptionHandler>>();
            var began = new Stack<C.Instruction>();
            for (int i = 0; i < Code.Count; i++)
                foreach (ExceptionBlock b in Code[i].blocks)
                {
                    if (b.blockType == ExceptionBlockType.BeginExceptionBlock) { open.Push(new List<C.ExceptionHandler>()); began.Push(made[i]); continue; }
                    List<C.ExceptionHandler> hs = open.Peek();
                    if (b.blockType == ExceptionBlockType.EndExceptionBlock)
                    {
                        // (Those further in end first, as they have to stand.)
                        hs[hs.Count - 1].HandlerEnd = i + 1 < made.Count ? made[i + 1] : null;
                        foreach (C.ExceptionHandler h in open.Pop()) body.ExceptionHandlers.Add(h);
                        began.Pop();
                        continue;
                    }
                    if (hs.Count > 0) hs[hs.Count - 1].HandlerEnd = made[i];
                    hs.Add(new C.ExceptionHandler(b.blockType == ExceptionBlockType.BeginCatchBlock ? C.ExceptionHandlerType.Catch : b.blockType == ExceptionBlockType.BeginFinallyBlock ? C.ExceptionHandlerType.Finally : C.ExceptionHandlerType.Fault)
                    {
                        TryStart = began.Peek(), TryEnd = hs.Count > 0 ? hs[0].HandlerStart : made[i], HandlerStart = made[i],
                        CatchType = b.catchType != null ? module.ImportReference(b.catchType) : null,
                    });
                }
        }
    }
}
