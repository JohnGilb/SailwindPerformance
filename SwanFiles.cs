using HarmonyLib;
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Reflection.Emit;

namespace SailwindPerformance
{
    /// <summary>
    /// Swan reads the shapes of its ships four bytes at a time from the disk, some 850 files of them, right after the menu
    /// comes up. This gives it each file from memory instead. The mod still does the reading, so it gets the same figures.
    /// </summary>
    internal static class SwanFiles
    {
        internal static void Install(Harmony harmony)
        {
            Type meshes = AccessTools.TypeByName("Swan.TrialMesh");
            MethodInfo read = meshes != null ? AccessTools.DeclaredMethod(meshes, "Read", new[] { typeof(string), typeof(bool), typeof(string) }) : null;
            if (read != null) harmony.Patch(read, transpiler: new HarmonyMethod(typeof(SwanFiles), nameof(FromMemory)));
        }

        private static IEnumerable<CodeInstruction> FromMemory(IEnumerable<CodeInstruction> code)
        {
            ConstructorInfo reader = AccessTools.Constructor(typeof(BinaryReader), new[] { typeof(Stream) });
            foreach (CodeInstruction i in code)
            {
                if (i.opcode == OpCodes.Newobj && Equals(i.operand, reader))
                {
                    i.opcode = OpCodes.Call;
                    i.operand = AccessTools.DeclaredMethod(typeof(SwanFiles), nameof(Open));
                }
                yield return i;
            }
        }

        private static BinaryReader Open(Stream file)
        {
            if (!Plugin.QuickSwanFiles.Value) return new BinaryReader(file);
            using (file)
            {
                var all = new byte[file.Length - file.Position];
                int read = 0, more;
                while (read < all.Length && (more = file.Read(all, read, all.Length - read)) > 0) read += more;
                if (read < all.Length) Array.Resize(ref all, read);
                return new Reader(all, new MemoryStream(all));
            }
        }

        private sealed class Reader : BinaryReader
        {
            private readonly byte[] _all;
            private readonly MemoryStream _at;

            internal Reader(byte[] all, MemoryStream at) : base(at)
            {
                _all = all;
                _at = at;
            }

            private int Next()
            {
                int at = (int)_at.Position;
                if (at + 4 > _all.Length) throw new EndOfStreamException();
                _at.Position = at + 4;
                return at;
            }

            public override float ReadSingle() => BitConverter.ToSingle(_all, Next());
            public override int ReadInt32() => BitConverter.ToInt32(_all, Next());
        }
    }
}
