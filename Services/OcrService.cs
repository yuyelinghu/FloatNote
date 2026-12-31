using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace FloatNote.Services
{
    public static class OcrService
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetDllDirectory(string lpPathName);

        [DllImport("psapi.dll")]
        private static extern bool EmptyWorkingSet(IntPtr hProcess);

        private const int IdleUnloadMilliseconds = 120 * 1000; // 闲置 2 分钟自动卸载释放 OCR 模型内存
        private static readonly SemaphoreSlim _initLock = new SemaphoreSlim(1, 1);
        private static Timer _idleUnloadTimer;
        private static bool _resolverRegistered;
        private static string _ocrDirPath;

        private static IDisposable _nativeBridgeInstance;
        private static MethodInfo _nativeRecognizeMethod;
        private static bool _nativeUnavailable;

        private static OcrEngine _winFallbackEngine;

        /// <summary>
        /// 启动后后台静默预热原生 ONNX PP-OCRv4 引擎（零 Python 依赖、零外部进程，首次截图即可秒级响应）
        /// </summary>
        public static void WarmUpInBackground()
        {
            Task.Run(async () =>
            {
                await _initLock.WaitAsync();
                try
                {
                    EnsureNativeOcrLoadedLocked();
                }
                catch { }
                finally
                {
                    _initLock.Release();
                }
            });
        }

        public static void Shutdown()
        {
            try
            {
                if (_idleUnloadTimer != null)
                {
                    _idleUnloadTimer.Dispose();
                    _idleUnloadTimer = null;
                }
                IDisposable inst = _nativeBridgeInstance;
                _nativeBridgeInstance = null;
                _nativeRecognizeMethod = null;
                if (inst != null)
                    inst.Dispose();
            }
            catch { }
        }

        private static void ResetIdleUnloadTimerLocked()
        {
            if (_idleUnloadTimer == null)
            {
                _idleUnloadTimer = new Timer(OnIdleUnloadTimerTick, null, IdleUnloadMilliseconds, Timeout.Infinite);
            }
            else
            {
                _idleUnloadTimer.Change(IdleUnloadMilliseconds, Timeout.Infinite);
            }
        }

        private static async void OnIdleUnloadTimerTick(object state)
        {
            await _initLock.WaitAsync();
            try
            {
                IDisposable inst = _nativeBridgeInstance;
                _nativeBridgeInstance = null;
                _nativeRecognizeMethod = null;
                if (inst != null)
                {
                    inst.Dispose();
                    GC.Collect(2, GCCollectionMode.Optimized);
                    GC.WaitForPendingFinalizers();
                    TrimProcessMemory();
                }
            }
            catch { }
            finally
            {
                _initLock.Release();
            }
        }

        public static void TrimProcessMemory()
        {
            try
            {
                EmptyWorkingSet(System.Diagnostics.Process.GetCurrentProcess().Handle);
            }
            catch { }
        }

        private static void EnsureResolverRegistered(string ocrDir)
        {
            if (_resolverRegistered)
                return;

            _ocrDirPath = ocrDir;
            SetDllDirectory(ocrDir);

            AppDomain.CurrentDomain.AssemblyResolve += (sender, args) =>
            {
                try
                {
                    AssemblyName requested = new AssemblyName(args.Name);
                    string candidate = Path.Combine(_ocrDirPath, requested.Name + ".dll");
                    if (File.Exists(candidate))
                        return Assembly.LoadFrom(candidate);
                }
                catch { }
                return null;
            };

            _resolverRegistered = true;
        }

        private static bool EnsureNativeOcrLoadedLocked()
        {
            if (_nativeUnavailable)
                return false;

            if (_nativeBridgeInstance != null && _nativeRecognizeMethod != null)
                return true;

            try
            {
                string asmLoc = typeof(OcrService).Assembly.Location;
                string baseDir = !string.IsNullOrEmpty(asmLoc)
                    ? Path.GetDirectoryName(asmLoc)
                    : AppDomain.CurrentDomain.BaseDirectory;
                string ocrDir = Path.Combine(baseDir, "ocr");
                string bridgeDll = Path.Combine(ocrDir, "FloatNote.NativeOcr.dll");
                string modelsDir = Path.Combine(ocrDir, "models");

                if (!File.Exists(bridgeDll) ||
                    !File.Exists(Path.Combine(modelsDir, "ch_PP-OCRv4_det_infer.onnx")) ||
                    !File.Exists(Path.Combine(modelsDir, "ch_PP-OCRv4_rec_infer.onnx")))
                {
                    _nativeUnavailable = true;
                    return false;
                }

                EnsureResolverRegistered(ocrDir);

                Assembly asm = Assembly.LoadFrom(bridgeDll);
                Type bridgeType = asm.GetType("RapidOcrNet.NativeOcrBridge", true);
                object instance = Activator.CreateInstance(bridgeType, new object[] { modelsDir });
                MethodInfo method = bridgeType.GetMethod("RecognizePngBytes", new[] { typeof(byte[]) });

                if (instance == null || method == null)
                {
                    _nativeUnavailable = true;
                    return false;
                }

                _nativeBridgeInstance = instance as IDisposable;
                _nativeRecognizeMethod = method;
                return true;
            }
            catch
            {
                _nativeUnavailable = true;
                return false;
            }
        }

        public static async Task<string> RecognizeBitmapAsync(Bitmap sourceBitmap)
        {
            if (sourceBitmap == null)
                return string.Empty;

            byte[] rawPngBytes;
            using (MemoryStream ms = new MemoryStream())
            {
                sourceBitmap.Save(ms, ImageFormat.Png);
                rawPngBytes = ms.ToArray();
            }

            // 1. 优先走 ocr\ 子目录下的纯原生 C++/C# ONNXRuntime PP-OCRv4 离线模型（免安装、零 Python 依赖）
            string nativeText = await TryRecognizeWithNativeOnnxAsync(rawPngBytes);
            if (nativeText != null)
                return nativeText;

            // 2. 兜底：若用户只单独拷贝了单个 FloatNote.exe 而未带 ocr\ 文件夹，自动回退增强版系统原生 OCR
            return await Task.Run(() => RecognizeWithEnhancedWinOcrAsync(sourceBitmap));
        }

        private static async Task<string> TryRecognizeWithNativeOnnxAsync(byte[] pngBytes)
        {
            if (_nativeUnavailable)
                return null;

            await _initLock.WaitAsync();
            try
            {
                if (!EnsureNativeOcrLoadedLocked() || _nativeBridgeInstance == null || _nativeRecognizeMethod == null)
                    return null;

                ResetIdleUnloadTimerLocked();
                object bridge = _nativeBridgeInstance;
                MethodInfo method = _nativeRecognizeMethod;
                string result = await Task.Run(() =>
                {
                    try
                    {
                        return method.Invoke(bridge, new object[] { pngBytes }) as string;
                    }
                    catch
                    {
                        return null;
                    }
                });
                ResetIdleUnloadTimerLocked();
                return result;
            }
            finally
            {
                _initLock.Release();
            }
        }

        public static async Task<string> RecognizeImageFileAsync(string filePath)
        {
            if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath))
                return string.Empty;

            using (FileStream fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (Bitmap bmp = new Bitmap(fs))
            {
                return await RecognizeBitmapAsync(bmp);
            }
        }

        #region Enhanced Windows Native OCR Fallback (仅单文件 exe 运行时的兜底引擎)

        private static OcrEngine GetWinFallbackEngine()
        {
            if (_winFallbackEngine != null)
                return _winFallbackEngine;

            Language zhHans = new Language("zh-Hans-CN");
            if (OcrEngine.IsLanguageSupported(zhHans))
                _winFallbackEngine = OcrEngine.TryCreateFromLanguage(zhHans);

            if (_winFallbackEngine == null)
                _winFallbackEngine = OcrEngine.TryCreateFromUserProfileLanguages();

            return _winFallbackEngine;
        }

        private static async Task<string> RecognizeWithEnhancedWinOcrAsync(Bitmap sourceBitmap)
        {
            OcrEngine engine = GetWinFallbackEngine();
            if (engine == null)
                throw new InvalidOperationException("未检测到可用的系统 OCR 引擎。");

            using (Bitmap prepared = PreprocessForWinOcr(sourceBitmap))
            using (MemoryStream pngMem = new MemoryStream())
            {
                prepared.Save(pngMem, ImageFormat.Png);
                byte[] pngBytes = pngMem.ToArray();

                using (InMemoryRandomAccessStream ras = new InMemoryRandomAccessStream())
                {
                    await ras.WriteAsync(pngBytes.AsBuffer());
                    ras.Seek(0);

                    BitmapDecoder decoder = await BitmapDecoder.CreateAsync(ras);
                    using (SoftwareBitmap softBmp = await decoder.GetSoftwareBitmapAsync(
                        BitmapPixelFormat.Bgra8,
                        BitmapAlphaMode.Premultiplied))
                    {
                        OcrResult result = await engine.RecognizeAsync(softBmp);
                        return FormatWinOcrResult(result);
                    }
                }
            }
        }

        private static Bitmap PreprocessForWinOcr(Bitmap src)
        {
            double scale = src.Height < 900 ? 2.4 : (src.Width < 1400 ? 2.0 : 1.5);
            int w = Math.Min(3800, (int)Math.Round(src.Width * scale));
            int h = Math.Min(3800, (int)Math.Round(src.Height * scale));
            int pad = 20;

            Bitmap up = new Bitmap(w + pad * 2, h + pad * 2, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(up))
            {
                g.Clear(src.GetPixel(0, 0));
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.SmoothingMode = SmoothingMode.HighQuality;
                g.DrawImage(src, new Rectangle(pad, pad, w, h));
            }

            Rectangle rect = new Rectangle(0, 0, up.Width, up.Height);
            BitmapData bd = up.LockBits(rect, ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
            int byteCount = bd.Stride * up.Height;
            byte[] buf = new byte[byteCount];
            Marshal.Copy(bd.Scan0, buf, 0, byteCount);

            long lumSum = 0;
            int pxCount = up.Width * up.Height;
            for (int i = 0; i < byteCount; i += 4)
            {
                lumSum += (buf[i + 2] * 299 + buf[i + 1] * 587 + buf[i] * 114) / 1000;
            }
            bool isDarkBg = (lumSum / Math.Max(1, pxCount)) < 128;

            for (int i = 0; i < byteCount; i += 4)
            {
                int lum = (buf[i + 2] * 299 + buf[i + 1] * 587 + buf[i] * 114) / 1000;
                if (isDarkBg)
                    lum = 255 - lum;

                int v = (lum - 28) * 255 / 198;
                if (v < 0) v = 0;
                else if (v > 255) v = 255;

                buf[i] = (byte)v;
                buf[i + 1] = (byte)v;
                buf[i + 2] = (byte)v;
                buf[i + 3] = 255;
            }

            Marshal.Copy(buf, 0, bd.Scan0, byteCount);
            up.UnlockBits(bd);
            return up;
        }

        private static string FormatWinOcrResult(OcrResult result)
        {
            if (result == null || result.Lines == null || result.Lines.Count == 0)
                return string.Empty;

            var lineBlocks = new List<Tuple<double, double, double, string>>();
            foreach (OcrLine line in result.Lines)
            {
                if (line.Words == null || line.Words.Count == 0)
                    continue;

                double minX = line.Words.Min(w => w.BoundingRect.X);
                double avgY = line.Words.Average(w => w.BoundingRect.Y + w.BoundingRect.Height * 0.5);
                double avgH = Math.Max(8.0, line.Words.Average(w => w.BoundingRect.Height));

                StringBuilder sbLine = new StringBuilder();
                for (int i = 0; i < line.Words.Count; i++)
                {
                    string word = line.Words[i].Text;
                    if (string.IsNullOrEmpty(word)) continue;
                    if (i > 0 && NeedSpaceBetween(line.Words[i - 1].Text, word))
                        sbLine.Append(' ');
                    sbLine.Append(word);
                }
                lineBlocks.Add(Tuple.Create(avgY, minX, avgH, sbLine.ToString()));
            }

            lineBlocks.Sort((a, b) =>
            {
                if (Math.Abs(a.Item1 - b.Item1) <= Math.Max(a.Item3, b.Item3) * 0.55)
                    return a.Item2.CompareTo(b.Item2);
                return a.Item1.CompareTo(b.Item1);
            });

            StringBuilder sb = new StringBuilder();
            double lastY = -9999;
            double lastH = 16;
            foreach (var blk in lineBlocks)
            {
                if (sb.Length > 0)
                {
                    if (Math.Abs(blk.Item1 - lastY) <= Math.Max(lastH, blk.Item3) * 0.55)
                        sb.Append("  ");
                    else
                        sb.AppendLine();
                }
                sb.Append(blk.Item4);
                lastY = blk.Item1;
                lastH = blk.Item3;
            }
            return sb.ToString().Trim();
        }

        private static bool NeedSpaceBetween(string left, string right)
        {
            if (string.IsNullOrEmpty(left) || string.IsNullOrEmpty(right))
                return false;

            char cLeft = left[left.Length - 1];
            char cRight = right[0];

            if (IsCjkOrFullWidth(cLeft) || IsCjkOrFullWidth(cRight))
                return false;

            return (char.IsLetterOrDigit(cLeft) || cLeft == ',' || cLeft == ':' || cLeft == ';') &&
                   char.IsLetterOrDigit(cRight);
        }

        private static bool IsCjkOrFullWidth(char c)
        {
            return (c >= 0x2E80 && c <= 0x9FFF) ||
                   (c >= 0xF900 && c <= 0xFAFF) ||
                   (c >= 0x3000 && c <= 0x303F) ||
                   (c >= 0xFF00 && c <= 0xFFEF);
        }

        #endregion
    }
}
