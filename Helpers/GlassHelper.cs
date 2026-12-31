using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace FloatNote.Helpers
{
    public static class GlassHelper
    {
        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        /// <summary>
        /// 启用圆弧角窗口支持（Win10 使用 WPF 原生抗锯齿 18px 圆弧角 + 柔和阴影，避免 Win10 矩形 DWM 模糊破坏圆角）
        /// </summary>
        public static void EnableRoundedWindowSupport(Window window)
        {
            if (window == null)
                return;

            // Win11 额外声明硬件圆角偏好；Win10 直接由外层 CornerRadius="18" + AllowsTransparency 呈现真圆弧角
            if (Environment.OSVersion.Version.Major >= 10 &&
                Environment.OSVersion.Version.Build >= 22000)
            {
                window.SourceInitialized += (s, e) =>
                {
                    try
                    {
                        IntPtr hwnd = new WindowInteropHelper(window).Handle;
                        if (hwnd != IntPtr.Zero)
                        {
                            int cornerPref = 2; // DWMWCP_ROUND
                            DwmSetWindowAttribute(hwnd, 33, ref cornerPref, sizeof(int));
                        }
                    }
                    catch { }
                };
            }
        }
    }
}
