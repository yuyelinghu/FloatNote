global using System;
global using System.Collections.Generic;
global using System.IO;
global using System.Linq;

using System.Text;
using SkiaSharp;

namespace System.Runtime.CompilerServices
{
    internal static class IsExternalInit { }

    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct | AttributeTargets.Field | AttributeTargets.Property, AllowMultiple = false, Inherited = false)]
    internal sealed class RequiredMemberAttribute : Attribute { }

    [AttributeUsage(AttributeTargets.All, AllowMultiple = true, Inherited = false)]
    internal sealed class CompilerFeatureRequiredAttribute : Attribute
    {
        public CompilerFeatureRequiredAttribute(string featureName) { FeatureName = featureName; }
        public string FeatureName { get; }
        public bool IsOptional { get; set; }
    }
}

namespace System.Diagnostics.CodeAnalysis
{
    [AttributeUsage(AttributeTargets.Constructor, AllowMultiple = false, Inherited = false)]
    internal sealed class SetsRequiredMembersAttribute : Attribute { }
}

namespace RapidOcrNet
{
    internal static class Net48LinqExtensions
    {
        public static TSource MaxBy<TSource, TKey>(this IEnumerable<TSource> source, Func<TSource, TKey> keySelector)
        {
            return source.OrderByDescending(keySelector).First();
        }
    }

    internal static class MathF
    {
        public const float PI = (float)Math.PI;
        public static float Abs(float x) => Math.Abs(x);
        public static float Min(float a, float b) => Math.Min(a, b);
        public static float Max(float a, float b) => Math.Max(a, b);
        public static float Sqrt(float x) => (float)Math.Sqrt(x);
        public static float Sin(float x) => (float)Math.Sin(x);
        public static float Cos(float x) => (float)Math.Cos(x);
        public static float Atan2(float y, float x) => (float)Math.Atan2(y, x);
        public static float Pow(float x, float y) => (float)Math.Pow(x, y);
        public static float Round(float x) => (float)Math.Round(x);
        public static float Floor(float x) => (float)Math.Floor(x);
        public static float Ceiling(float x) => (float)Math.Ceiling(x);
    }

    /// <summary>
    /// 供 FloatNote 主程序通过反射或直接调用的纯原生离线 PP-OCRv4 桥接入口（零 Python 依赖）
    /// </summary>
    public sealed class NativeOcrBridge : IDisposable
    {
        private readonly RapidOcr _engine;
        private readonly object _syncLock = new object();

        public NativeOcrBridge(string modelsDir)
        {
            string detPath = Path.Combine(modelsDir, "ch_PP-OCRv4_det_infer.onnx");
            string recPath = Path.Combine(modelsDir, "ch_PP-OCRv4_rec_infer.onnx");
            string keysPath = Path.Combine(modelsDir, "ppocr_keys_v1.txt");

            _engine = new RapidOcr();
            int threads = Math.Max(2, Math.Min(4, Environment.ProcessorCount));
            // 屏幕截图恒为正向，跳过方向分类模型加载以节省内存与初始化耗时
            _engine.InitModels(detPath, null, recPath, keysPath, threads);
        }

        public string RecognizePngBytes(byte[] pngBytes)
        {
            if (pngBytes == null || pngBytes.Length == 0)
                return string.Empty;

            lock (_syncLock)
            {
                using (SKBitmap bmp = SKBitmap.Decode(pngBytes))
                {
                    if (bmp == null)
                        return string.Empty;

                    var opts = new RapidOcrOptions
                    {
                        Padding = 24,
                        ImgResize = 960,
                        BoxScoreThresh = 0.5f,
                        BoxThresh = 0.3f,
                        UnClipRatio = 1.6f,
                        DoAngle = false,
                        MostAngle = false
                    };

                    OcrResult res = _engine.Detect(bmp, opts);
                    if (res == null || res.TextBlocks == null || res.TextBlocks.Length == 0)
                        return string.Empty;

                    return MergeBlocksIntoLines(res.TextBlocks);
                }
            }
        }

        private sealed class SegItem
        {
            public double Cy;
            public double MinX;
            public double MaxX;
            public double Height;
            public string Text;
        }

        private static string MergeBlocksIntoLines(TextBlock[] blocks)
        {
            var items = new List<SegItem>(blocks.Length);
            foreach (TextBlock b in blocks)
            {
                string txt = b.GetText();
                if (string.IsNullOrEmpty(txt) || b.BoxPoints == null || b.BoxPoints.Length == 0)
                    continue;

                double minY = b.BoxPoints.Min(p => p.Y);
                double maxY = b.BoxPoints.Max(p => p.Y);
                double minX = b.BoxPoints.Min(p => p.X);
                double maxX = b.BoxPoints.Max(p => p.X);
                items.Add(new SegItem
                {
                    Cy = (minY + maxY) * 0.5,
                    MinX = minX,
                    MaxX = maxX,
                    Height = Math.Max(8.0, maxY - minY),
                    Text = txt
                });
            }

            items.Sort((a, b) =>
            {
                int cmpY = a.Cy.CompareTo(b.Cy);
                return cmpY != 0 ? cmpY : a.MinX.CompareTo(b.MinX);
            });

            var lines = new List<List<SegItem>>();
            foreach (SegItem it in items)
            {
                bool merged = false;
                for (int k = lines.Count - 1; k >= Math.Max(0, lines.Count - 3); k--)
                {
                    var grp = lines[k];
                    double avgCy = grp.Average(x => x.Cy);
                    double minH = Math.Min(grp.Min(x => x.Height), it.Height);
                    if (Math.Abs(it.Cy - avgCy) <= minH * 0.42)
                    {
                        bool hasXOverlap = grp.Any(x => Math.Min(x.MaxX, it.MaxX) - Math.Max(x.MinX, it.MinX) > 12.0);
                        if (!hasXOverlap)
                        {
                            grp.Add(it);
                            merged = true;
                            break;
                        }
                    }
                }
                if (!merged)
                {
                    lines.Add(new List<SegItem> { it });
                }
            }

            var sb = new StringBuilder();
            foreach (var ln in lines)
            {
                ln.Sort((a, b) => a.MinX.CompareTo(b.MinX));
                if (sb.Length > 0)
                    sb.AppendLine();

                for (int i = 0; i < ln.Count; i++)
                {
                    if (i > 0)
                    {
                        double gap = ln[i].MinX - ln[i - 1].MaxX;
                        if (gap > ln[i].Height * 0.8)
                            sb.Append("  ");
                        else if (gap > ln[i].Height * 0.25)
                            sb.Append(' ');
                    }
                    sb.Append(ln[i].Text);
                }
            }

            return sb.ToString().Trim();
        }

        public void Dispose()
        {
            _engine.Dispose();
        }
    }
}
