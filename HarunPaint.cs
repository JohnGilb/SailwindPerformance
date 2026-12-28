using HarmonyLib;
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading.Tasks;
using UnityEngine;

namespace SailwindPerformance
{
    /// <summary>
    /// Harun Ship makes grey copies of its wood pictures at every launch, for the shipyard to paint, one point after another.
    /// This does the same sums on all processor cores. Every figure is worked out as the mod does it, so the pictures are the
    /// same to the last bit; should the mod ever do it differently, its own way is used.
    /// </summary>
    internal static class HarunPaint
    {
        // Of the mod's method as this was written for it.
        private const string Known = "2334fc2e138acccd";

        private static Dictionary<Texture, Texture2D> _gray, _bump;

        internal static void Install(Harmony harmony)
        {
            Type paint = AccessTools.TypeByName("HarunShip.HarunPaint");
            MethodInfo copy = paint != null ? AccessTools.DeclaredMethod(paint, "GetGrayscaleCopy") : null;
            if (copy == null) return;
            _gray = AccessTools.DeclaredField(paint, "GrayCache")?.GetValue(null) as Dictionary<Texture, Texture2D>;
            _bump = AccessTools.DeclaredField(paint, "BumpCache")?.GetValue(null) as Dictionary<Texture, Texture2D>;
            string print = Print(copy);
            if (_gray == null || _bump == null || print != Known)
            {
                Plugin.Log.LogInfo("Harun Ship makes its paint pictures its own way: this version is not known (" + print + ").");
                return;
            }
            harmony.Patch(copy, new HarmonyMethod(typeof(HarunPaint), nameof(Copy)));
        }

        private static string Print(MethodBase method)
        {
            ulong h = 14695981039346656037;
            foreach (CodeInstruction i in PatchProcessor.GetOriginalInstructions(method))
            {
                object o = i.operand;
                string text = i.opcode.Name + " " + (o is MemberInfo m ? m.DeclaringType + "::" + m : o is IFormattable f ? f.ToString(null, System.Globalization.CultureInfo.InvariantCulture) : o as string);
                foreach (char c in text) h = (h ^ c) * 1099511628211;
            }
            return h.ToString("x16");
        }

        // Mathf.RoundToInt, without a call into the engine for each: to the nearest, a half to the even one.
        private static int Round(float value)
        {
            double v = value;
            int whole = (int)v;
            double rest = v - whole;
            if (rest > 0.5 || (rest == 0.5 && (whole & 1) != 0)) return whole + 1;
            if (rest < -0.5 || (rest == -0.5 && (whole & 1) != 0)) return whole - 1;
            return whole;
        }

        private static bool Copy(Texture __0, bool __1, ref Texture2D __2, ref Texture2D __result)
        {
            Texture src = __0;
            bool needBump = __1;
            if (!Plugin.QuickHarunPaint.Value || !src || (_gray.TryGetValue(src, out Texture2D there) && there)) return true;
            int width = Mathf.Min(src.width, 2048), height = Mathf.Min(src.height, 2048);
            if (width <= 0 || height <= 0) return true;

            RenderTexture temporary = RenderTexture.GetTemporary(width, height, 0, (RenderTextureFormat)0, (RenderTextureReadWrite)2);
            RenderTexture active = RenderTexture.active;
            Texture2D gray = null, bump = null;
            try
            {
                Graphics.Blit(src, temporary);
                RenderTexture.active = temporary;
                gray = new Texture2D(width, height, (TextureFormat)4, true, false) { name = src.name + "_paintgray" };
                gray.ReadPixels(new Rect(0f, 0f, width, height), 0, 0);
                Color32[] pixels = gray.GetPixels32();
                int count = pixels.Length;

                double sum = 0.0, squares = 0.0;
                int counted = 0;
                for (int i = 0; i < count; i++)
                {
                    Color32 p = pixels[i];
                    double light = (0.299 * (double)(int)p.r + 0.587 * (double)(int)p.g + 0.114 * (double)(int)p.b) / 255.0;
                    if (!(light < 0.04))
                    {
                        sum += light;
                        squares += light * light;
                        counted++;
                    }
                }
                float mean = (counted > 0) ? ((float)(sum / (double)counted)) : 0.5f;
                float variance = (counted > 0) ? Mathf.Max(0f, (float)(squares / (double)counted) - mean * mean) : 0.01f;
                float spread = Mathf.Max(0.025f, Mathf.Sqrt(variance));
                float middle = 0.82f;
                float gain = Mathf.Clamp(0.18f / spread, 1.8f, 4.5f);

                float[] heights = needBump ? new float[count] : null;
                Parallel.For(0, height, y =>
                {
                    for (int j = y * width, end = j + width; j < end; j++)
                    {
                        Color32 p = pixels[j];
                        float light = (0.299f * (float)(int)p.r + 0.587f * (float)(int)p.g + 0.114f * (float)(int)p.b) / 255f;
                        float value = Mathf.Clamp(middle + (light - mean) * gain, 0.22f, 1f);
                        if (heights != null) heights[j] = value;
                        byte b = (byte)Round(value * 255f);
                        pixels[j] = new Color32(b, b, b, byte.MaxValue);
                    }
                });
                gray.SetPixels32(pixels);

                if (needBump)
                {
                    bump = new Texture2D(width, height, (TextureFormat)4, true, true) { name = src.name + "_paintbump" };
                    var slopes = new Color32[count];
                    Parallel.For(0, height, k =>
                    {
                        int below = ((k > 0) ? (k - 1) : 0) * width, above = ((k < height - 1) ? (k + 1) : (height - 1)) * width, row = k * width;
                        for (int l = 0; l < width; l++)
                        {
                            int left = (l > 0) ? (l - 1) : 0, right = (l < width - 1) ? (l + 1) : (width - 1);
                            float across = (heights[row + right] - heights[row + left]) * 2.6f;
                            float up = (heights[above + l] - heights[below + l]) * 2.6f;
                            float length = 1f / Mathf.Sqrt(across * across + up * up + 1f);
                            byte x = (byte)Round(((0f - across) * length * 0.5f + 0.5f) * 255f);
                            byte y = (byte)Round(((0f - up) * length * 0.5f + 0.5f) * 255f);
                            byte z = (byte)Round((length * 0.5f + 0.5f) * 255f);
                            slopes[row + l] = new Color32(x, y, z, x);
                        }
                    });
                    bump.SetPixels32(slopes);
                    Finish(bump, src);
                }
                Finish(gray, src);
                _gray[src] = gray;
                if (needBump) _bump[src] = bump;
                __2 = bump;
                __result = gray;
                return false;
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("Harun Ship makes a paint picture its own way: " + e.Message);
                if (gray) UnityEngine.Object.Destroy(gray);
                if (bump) UnityEngine.Object.Destroy(bump);
                return true;
            }
            finally
            {
                RenderTexture.active = active;
                RenderTexture.ReleaseTemporary(temporary);
            }
        }

        private static void Finish(Texture2D made, Texture src)
        {
            made.Apply(true, true);
            made.wrapMode = src.wrapMode;
            made.anisoLevel = Mathf.Max(src.anisoLevel, 8);
        }
    }
}
