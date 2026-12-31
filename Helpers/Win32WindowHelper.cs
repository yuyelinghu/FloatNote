using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace FloatNote.Helpers
{
    public static class Win32WindowHelper
    {
        private const uint GW_HWNDPREV = 3;
        private const int SW_RESTORE = 9;
        private const int DWMWA_CLOAKED = 14;

        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOMOVE = 0x0002;
        private const uint SWP_NOACTIVATE = 0x0010;
        private const uint SWP_SHOWWINDOW = 0x0040;

        private static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        private static readonly IntPtr HWND_NOTOPMOST = new IntPtr(-2);

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;

            public int Width { get { return Math.Max(0, Right - Left); } }
            public int Height { get { return Math.Max(0, Bottom - Top); } }
            public long Area { get { return (long)Width * (long)Height; } }
        }

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll")]
        private static extern bool IntersectRect(out RECT lprcDst, ref RECT lprcSrc1, ref RECT lprcSrc2);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentProcessId();

        [DllImport("dwmapi.dll")]
        private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out int pvAttribute, int cbAttribute);

        private const int GWL_EXSTYLE = -20;
        private const int WS_EX_TRANSPARENT = 0x00000020;
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const int WS_EX_LAYERED = 0x00080000;

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtr")]
        private static extern IntPtr GetWindowLongPtr64(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtr")]
        private static extern IntPtr SetWindowLongPtr64(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

        [DllImport("user32.dll", EntryPoint = "GetWindowLong")]
        private static extern int GetWindowLong32(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", EntryPoint = "SetWindowLong")]
        private static extern int SetWindowLong32(IntPtr hWnd, int nIndex, int dwNewLong);

        private static long GetExStyle(IntPtr hwnd)
        {
            return IntPtr.Size == 8 ? GetWindowLongPtr64(hwnd, GWL_EXSTYLE).ToInt64() : GetWindowLong32(hwnd, GWL_EXSTYLE);
        }

        private static void SetExStyle(IntPtr hwnd, long style)
        {
            if (IntPtr.Size == 8)
                SetWindowLongPtr64(hwnd, GWL_EXSTYLE, new IntPtr(style));
            else
                SetWindowLong32(hwnd, GWL_EXSTYLE, (int)style);
        }

        /// <summary>
        /// 将桌面待办贴标记为 ToolWindow，使其不污染 Alt+Tab 窗口列表，并在 Win+D 显示桌面时保持稳定
        /// </summary>
        public static void ApplyDesktopToolWindowStyle(Window window)
        {
            if (window == null) return;
            Action apply = () =>
            {
                try
                {
                    IntPtr hwnd = new WindowInteropHelper(window).Handle;
                    if (hwnd == IntPtr.Zero) return;
                    long ex = GetExStyle(hwnd);
                    ex |= WS_EX_TOOLWINDOW;
                    SetExStyle(hwnd, ex);
                }
                catch { }
            };

            if (new WindowInteropHelper(window).Handle != IntPtr.Zero)
                apply();
            else
                window.SourceInitialized += (s, e) => apply();
        }

        /// <summary>
        /// 开启或关闭窗口完全鼠标穿透（HUD 水印模式：眼睛看得见待办，鼠标点击完全透传到底层游戏/软件）
        /// </summary>
        public static void SetWindowClickThrough(Window window, bool clickThrough)
        {
            if (window == null) return;
            try
            {
                IntPtr hwnd = new WindowInteropHelper(window).Handle;
                if (hwnd == IntPtr.Zero) return;

                long ex = GetExStyle(hwnd);
                if (clickThrough)
                    ex |= (WS_EX_TRANSPARENT | WS_EX_LAYERED | WS_EX_TOOLWINDOW);
                else
                    ex &= ~WS_EX_TRANSPARENT;

                SetExStyle(hwnd, ex);
            }
            catch { }
        }

        /// <summary>
        /// 无视 Windows 前台焦点锁，确保窗口 100% 浮现到所有其它软件窗口最前面（同时保留用户原本的 Topmost 开关设置）
        /// </summary>
        public static void ForceBringToFront(Window window, bool keepTopmost)
        {
            if (window == null) return;

            try
            {
                if (window.WindowState == WindowState.Minimized)
                    window.WindowState = WindowState.Normal;

                IntPtr hwnd = new WindowInteropHelper(window).Handle;
                if (hwnd != IntPtr.Zero)
                {
                    if (IsIconic(hwnd))
                        ShowWindow(hwnd, SW_RESTORE);

                    // 先脉冲提至 TOPMOST 层级，跨越当前前台程序 Z 序；若用户未开置顶则立即退回普通层最顶端
                    SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW);
                    if (!keepTopmost)
                    {
                        SetWindowPos(hwnd, HWND_NOTOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW);
                    }

                    SetForegroundWindow(hwnd);
                }

                window.Topmost = keepTopmost;
                window.Activate();
            }
            catch { }
        }

        /// <summary>
        /// 不抢夺焦点地刷新悬浮图标或悬停预览卡的置顶层级，防止被任务栏或其它置顶小窗压住
        /// </summary>
        public static void EnsureTopmostNoActivate(Window window)
        {
            if (window == null) return;
            try
            {
                IntPtr hwnd = new WindowInteropHelper(window).Handle;
                if (hwnd != IntPtr.Zero)
                {
                    SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_SHOWWINDOW);
                }
            }
            catch { }
        }

        /// <summary>
        /// 检测主编辑窗口是否已经被其它外部软件窗口遮挡（例如用户取消了「置顶」后切到了浏览器/IDE）
        /// </summary>
        public static bool IsWindowObscuredByExternalApp(Window window)
        {
            if (window == null || !window.IsVisible)
                return true;

            if (window.WindowState == WindowState.Minimized)
                return true;

            try
            {
                IntPtr hwnd = new WindowInteropHelper(window).Handle;
                if (hwnd == IntPtr.Zero || IsIconic(hwnd))
                    return true;

                RECT targetRect;
                if (!GetWindowRect(hwnd, out targetRect))
                    return false;

                long targetArea = targetRect.Area;
                if (targetArea <= 100)
                    return true;

                uint selfPid = GetCurrentProcessId();
                IntPtr cur = GetWindow(hwnd, GW_HWNDPREV);
                int safetyGuard = 0;

                while (cur != IntPtr.Zero && safetyGuard++ < 200)
                {
                    if (IsWindowVisible(cur) && !IsIconic(cur))
                    {
                        uint pid;
                        GetWindowThreadProcessId(cur, out pid);
                        if (pid != selfPid && !IsWindowCloaked(cur))
                        {
                            RECT otherRect;
                            if (GetWindowRect(cur, out otherRect) && otherRect.Area > 2500)
                            {
                                RECT inter;
                                if (IntersectRect(out inter, ref targetRect, ref otherRect))
                                {
                                    // 只要被任意上方外部窗口遮挡超过 20% 面积，即视为用户已切走/被遮挡
                                    if (inter.Area >= targetArea * 0.20)
                                        return true;
                                }
                            }
                        }
                    }
                    cur = GetWindow(cur, GW_HWNDPREV);
                }
            }
            catch { }

            return false;
        }

        private static bool IsWindowCloaked(IntPtr hwnd)
        {
            try
            {
                int cloaked;
                if (DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out cloaked, sizeof(int)) == 0)
                    return cloaked != 0;
            }
            catch { }
            return false;
        }
    }
}
