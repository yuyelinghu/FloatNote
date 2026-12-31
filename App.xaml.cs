using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using FloatNote.Helpers;
using FloatNote.Models;
using FloatNote.Services;
using FloatNote.Views;

namespace FloatNote
{
    public class ThemeOption
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Category { get; set; }
    }

    public class FontOption
    {
        public string DisplayName { get; set; }
        public string FontFamilyValue { get; set; }
    }

    public partial class App : Application
    {
        public static readonly ThemeOption[] AvailableThemes = new[]
        {
            new ThemeOption { Id = "WarmPaper",    Name = "📜 暖阳羊皮纸（温和耐看）", Category = "纸张" },
            new ThemeOption { Id = "MinimalPaper", Name = "📄 素白极简纸（清爽纯净）", Category = "纸张" },
            new ThemeOption { Id = "SagePaper",    Name = "🌿 护眼松针纸（淡雅绿意）", Category = "纸张" },
            new ThemeOption { Id = "CrystalGlass", Name = "🧊 冰晶透玻璃（浅色半透）", Category = "玻璃" },
            new ThemeOption { Id = "DarkGlass",    Name = "🌌 深邃黑玻璃（暗色半透）", Category = "玻璃" },
            new ThemeOption { Id = "NightPaper",   Name = "🌙 静谧夜间纸（柔和深灰）", Category = "纸张" }
        };

        public static readonly FontOption[] CuratedFonts = new[]
        {
            new FontOption { DisplayName = "华文细黑（清秀现代 · 推荐）", FontFamilyValue = "STXihei, DengXian, Microsoft YaHei" },
            new FontOption { DisplayName = "等线（轻盈舒展）",           FontFamilyValue = "DengXian, Microsoft YaHei" },
            new FontOption { DisplayName = "微软雅黑（清晰标准）",       FontFamilyValue = "Microsoft YaHei" },
            new FontOption { DisplayName = "华文楷体（温润书卷感）",     FontFamilyValue = "STKaiti, KaiTi" },
            new FontOption { DisplayName = "楷体（传统手写风）",         FontFamilyValue = "KaiTi" },
            new FontOption { DisplayName = "华文中宋（书刊印刷感）",     FontFamilyValue = "STZhongsong, SimSun" },
            new FontOption { DisplayName = "幼圆（柔和圆润）",           FontFamilyValue = "YouYuan, Microsoft YaHei" },
            new FontOption { DisplayName = "Consolas + 雅黑（代码混排）", FontFamilyValue = "Consolas, Microsoft YaHei" }
        };

        private Mutex _singleInstanceMutex;
        private EventWaitHandle _activateSignal;
        private System.Windows.Forms.NotifyIcon _trayIcon;
        private bool _isCapturingScreen;
        private readonly Dictionary<string, DesktopStickyWindow> _desktopStickies = new Dictionary<string, DesktopStickyWindow>();
        private bool _desktopStickiesTemporarilyHidden;

        public NoteManager Manager { get; private set; }
        public ReminderService Reminders { get; private set; }
        public FloatingBallWindow BallWindow { get; private set; }
        public HoverPreviewWindow PreviewWindow { get; private set; }
        public MainEditorWindow EditorWindow { get; private set; }

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            bool createdNew;
            _singleInstanceMutex = new Mutex(true, "Local\\FloatNote_SingleInstance_Mutex_v1", out createdNew);
            _activateSignal = new EventWaitHandle(false, EventResetMode.AutoReset, "Local\\FloatNote_Activate_Event_v1");

            if (!createdNew)
            {
                _activateSignal.Set();
                Shutdown();
                return;
            }

            StartActivationListener();

            Manager = new NoteManager();
            ApplyTheme(Manager.Settings.ThemeId);
            Reminders = new ReminderService(Manager);
            Reminders.ReminderDue += OnReminderDue;
            SetupTrayIcon();

            PreviewWindow = null;
            EditorWindow = null;
            BallWindow = new FloatingBallWindow(this);
            BallWindow.Show();

            RestorePinnedDesktopStickies();

            Dispatcher.BeginInvoke(new Action(() =>
            {
                GC.Collect(1, GCCollectionMode.Optimized);
            }), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        }

        public HoverPreviewWindow EnsurePreviewWindow()
        {
            if (PreviewWindow == null)
                PreviewWindow = new HoverPreviewWindow(this);
            return PreviewWindow;
        }

        public MainEditorWindow EnsureEditorWindow()
        {
            if (EditorWindow == null)
                EditorWindow = new MainEditorWindow(this);
            return EditorWindow;
        }

        public async Task<Bitmap> CaptureScreenRegionAsync(string hintMessage)
        {
            if (_isCapturingScreen)
                return null;

            _isCapturingScreen = true;
            bool wasEditorVisible = EditorWindow != null && EditorWindow.IsVisible;
            bool wasBallVisible = BallWindow != null && BallWindow.IsVisible;

            try
            {
                if (PreviewWindow != null) PreviewWindow.HideImmediately();
                if (wasEditorVisible) EditorWindow.Hide();
                if (wasBallVisible) BallWindow.Hide();

                await Task.Delay(160);

                ScreenCaptureWindow cap = new ScreenCaptureWindow(hintMessage);
                bool? ok = cap.ShowDialog();
                return ok == true ? cap.CroppedResult : null;
            }
            finally
            {
                if (wasBallVisible && BallWindow != null)
                    BallWindow.Show();
                if (wasEditorVisible && EditorWindow != null)
                {
                    EditorWindow.Show();
                    EditorWindow.Activate();
                }
                _isCapturingScreen = false;
            }
        }

        public async void QuickCaptureOcrFromDesktop(bool alsoSaveImage)
        {
            using (Bitmap bmp = await CaptureScreenRegionAsync(
                alsoSaveImage
                    ? "按住左键框选区域 · 松开自动识别文字并附上截图 · 右键或 Esc 取消"
                    : "按住左键框选需要识别文字的区域 · 松开自动识别录入 · 右键或 Esc 取消"))
            {
                if (bmp == null)
                    return;

                ShowEditor(null);
                if (EditorWindow != null)
                {
                    await EditorWindow.ProcessCapturedBitmapAsync(bmp, true, alsoSaveImage);
                }
            }
        }

        public async void QuickCaptureImageFromDesktop()
        {
            using (Bitmap bmp = await CaptureScreenRegionAsync("按住左键框选截图区域 · 松开直接存入便签缩略图栏 · 右键或 Esc 取消"))
            {
                if (bmp == null)
                    return;

                ShowEditor(null);
                if (EditorWindow != null)
                {
                    await EditorWindow.ProcessCapturedBitmapAsync(bmp, false, true);
                }
            }
        }

        public void SetTheme(string themeId)
        {
            if (string.IsNullOrEmpty(themeId))
                themeId = "WarmPaper";

            Manager.Settings.ThemeId = themeId;
            ApplyTheme(themeId);
            Manager.Save();

            if (EditorWindow != null)
                EditorWindow.OnThemeUpdated();

            RefreshAllDesktopStickies();
        }

        public void CycleNextTheme()
        {
            int idx = 0;
            for (int i = 0; i < AvailableThemes.Length; i++)
            {
                if (string.Equals(AvailableThemes[i].Id, Manager.Settings.ThemeId, StringComparison.OrdinalIgnoreCase))
                {
                    idx = (i + 1) % AvailableThemes.Length;
                    break;
                }
            }
            SetTheme(AvailableThemes[idx].Id);
        }

        public void ApplyTheme(string themeId)
        {
            ResourceDictionary res = Resources;
            switch (themeId)
            {
                case "MinimalPaper":
                    // 素白极简纸（Notion / Bear 清爽纯白）
                    res["GlassWindowBgBrush"] = MakeLinear("#F7F9FC", "#F3F6FA", "#EFF3F8");
                    res["GlassOuterRimBrush"] = MakeLinear("#D5DEE9", "#C5D0DF", "#CBD5E1");
                    res["GlassHeaderBgBrush"] = MakeSolid("#F3F6FA");
                    res["GlassSidebarBgBrush"] = MakeSolid("#EDF1F7");
                    res["GlassEditorSheetBgBrush"] = MakeSolid("#FFFFFF");
                    res["GlassFooterBgBrush"] = MakeSolid("#F8FAFC");
                    res["GlassDividerBrush"] = MakeSolid("#E2E8F0");

                    res["GlassCardBgBrush"] = MakeSolid("#FAFBFD");
                    res["GlassCardHoverBrush"] = MakeSolid("#FFFFFF");
                    res["GlassCardSelectedBrush"] = MakeSolid("#FFFFFF");
                    res["GlassCardBorderBrush"] = MakeSolid("#E2E8F0");
                    res["GlassCardSelectedBorderBrush"] = MakeSolid("#3B82F6");

                    res["GlassInputBgBrush"] = MakeSolid("#FFFFFF");
                    res["GlassBtnBgBrush"] = MakeSolid("#FFFFFF");
                    res["GlassBtnHoverBrush"] = MakeSolid("#EFF6FF");
                    res["GlassBtnBorderBrush"] = MakeSolid("#D8E0EA");

                    res["AccentGlassBrush"] = MakeLinear2("#3B82F6", "#2563EB");
                    res["AccentGlassHoverBrush"] = MakeLinear2("#2563EB", "#1D4ED8");
                    res["SelectionHighlightBrush"] = MakeSolid("#443B82F6");

                    res["DangerGlassBgBrush"] = MakeSolid("#16EF4444");
                    res["DangerGlassHoverBrush"] = MakeSolid("#2CEF4444");
                    res["DangerTextBrush"] = MakeSolid("#DC2626");

                    res["TextPrimaryBrush"] = MakeSolid("#1E293B");
                    res["TextSecondaryBrush"] = MakeSolid("#475569");
                    res["TextMutedBrush"] = MakeSolid("#94A3B8");
                    res["CaretAccentBrush"] = MakeSolid("#2563EB");
                    res["ToggleCheckedBgBrush"] = MakeSolid("#223B82F6");
                    res["ToggleCheckedBorderBrush"] = MakeSolid("#883B82F6");
                    res["ToggleCheckedTextBrush"] = MakeSolid("#1D4ED8");

                    res["FloatIconBgBrush"] = MakeLinear2("#FAFFFFFF", "#F2F1F5F9");
                    res["FloatIconBorderBrush"] = MakeSolid("#CBD5E1");
                    res["FloatIconGlyphBrush"] = MakeSolid("#334155");
                    res["FloatBadgeBgBrush"] = MakeSolid("#2563EB");
                    res["FloatBadgeTextBrush"] = MakeSolid("#FFFFFF");

                    res["MenuBgBrush"] = MakeSolid("#FFFFFF");
                    res["MenuBorderBrush"] = MakeSolid("#D5DEE9");
                    res["MenuHoverBrush"] = MakeSolid("#183B82F6");
                    break;

                case "SagePaper":
                    // 护眼松针纸（淡雅豆沙松针绿纸感）
                    res["GlassWindowBgBrush"] = MakeLinear("#EEF5F0", "#E8F1EB", "#E4EEE7");
                    res["GlassOuterRimBrush"] = MakeLinear("#C7DACB", "#B8CEBD", "#C2D6C6");
                    res["GlassHeaderBgBrush"] = MakeSolid("#E7F0E9");
                    res["GlassSidebarBgBrush"] = MakeSolid("#E1ECE4");
                    res["GlassEditorSheetBgBrush"] = MakeSolid("#F8FCF9");
                    res["GlassFooterBgBrush"] = MakeSolid("#EFF6F1");
                    res["GlassDividerBrush"] = MakeSolid("#CFE0D3");

                    res["GlassCardBgBrush"] = MakeSolid("#F1F7F2");
                    res["GlassCardHoverBrush"] = MakeSolid("#F9FDF9");
                    res["GlassCardSelectedBrush"] = MakeSolid("#FFFFFF");
                    res["GlassCardBorderBrush"] = MakeSolid("#CFE0D3");
                    res["GlassCardSelectedBorderBrush"] = MakeSolid("#059669");

                    res["GlassInputBgBrush"] = MakeSolid("#F9FCF9");
                    res["GlassBtnBgBrush"] = MakeSolid("#F3F9F4");
                    res["GlassBtnHoverBrush"] = MakeSolid("#FFFFFF");
                    res["GlassBtnBorderBrush"] = MakeSolid("#C8DBCC");

                    res["AccentGlassBrush"] = MakeLinear2("#10B981", "#059669");
                    res["AccentGlassHoverBrush"] = MakeLinear2("#059669", "#047857");
                    res["SelectionHighlightBrush"] = MakeSolid("#4010B981");

                    res["DangerGlassBgBrush"] = MakeSolid("#16EF4444");
                    res["DangerGlassHoverBrush"] = MakeSolid("#2CEF4444");
                    res["DangerTextBrush"] = MakeSolid("#DC2626");

                    res["TextPrimaryBrush"] = MakeSolid("#1D3124");
                    res["TextSecondaryBrush"] = MakeSolid("#3E5948");
                    res["TextMutedBrush"] = MakeSolid("#738E7D");
                    res["CaretAccentBrush"] = MakeSolid("#059669");
                    res["ToggleCheckedBgBrush"] = MakeSolid("#24059669");
                    res["ToggleCheckedBorderBrush"] = MakeSolid("#88059669");
                    res["ToggleCheckedTextBrush"] = MakeSolid("#065F46");

                    res["FloatIconBgBrush"] = MakeLinear2("#F8F4FBF6", "#F0E6F2EA");
                    res["FloatIconBorderBrush"] = MakeSolid("#B8CEBD");
                    res["FloatIconGlyphBrush"] = MakeSolid("#1E3A2A");
                    res["FloatBadgeBgBrush"] = MakeSolid("#059669");
                    res["FloatBadgeTextBrush"] = MakeSolid("#FFFFFF");

                    res["MenuBgBrush"] = MakeSolid("#F6FBF7");
                    res["MenuBorderBrush"] = MakeSolid("#C5D9C9");
                    res["MenuHoverBrush"] = MakeSolid("#1E059669");
                    break;

                case "CrystalGlass":
                    // 冰晶透玻璃（约 82% 半透明透景浅色毛玻璃质感 + 镜面亮白圆弧边）
                    res["GlassWindowBgBrush"] = MakeLinear("#D2F0F7FF", "#CAE5EFFC", "#D0E8ECFF");
                    res["GlassOuterRimBrush"] = MakeLinear("#F5FFFFFF", "#B8CBD5E1", "#CC94A3B8");
                    res["GlassHeaderBgBrush"] = MakeSolid("#52FFFFFF");
                    res["GlassSidebarBgBrush"] = MakeSolid("#38FFFFFF");
                    res["GlassEditorSheetBgBrush"] = MakeSolid("#78FFFFFF");
                    res["GlassFooterBgBrush"] = MakeSolid("#4EFFFFFF");
                    res["GlassDividerBrush"] = MakeSolid("#3064748B");

                    res["GlassCardBgBrush"] = MakeSolid("#6EFFFFFF");
                    res["GlassCardHoverBrush"] = MakeSolid("#9EFFFFFF");
                    res["GlassCardSelectedBrush"] = MakeSolid("#DEFFFFFF");
                    res["GlassCardBorderBrush"] = MakeSolid("#96FFFFFF");
                    res["GlassCardSelectedBorderBrush"] = MakeSolid("#993B82F6");

                    res["GlassInputBgBrush"] = MakeSolid("#82FFFFFF");
                    res["GlassBtnBgBrush"] = MakeSolid("#68FFFFFF");
                    res["GlassBtnHoverBrush"] = MakeSolid("#B2FFFFFF");
                    res["GlassBtnBorderBrush"] = MakeSolid("#9EFFFFFF");

                    res["AccentGlassBrush"] = MakeLinear2("#E83B82F6", "#E86366F1");
                    res["AccentGlassHoverBrush"] = MakeLinear2("#F52563EB", "#F54F46E5");
                    res["SelectionHighlightBrush"] = MakeSolid("#443B82F6");

                    res["DangerGlassBgBrush"] = MakeSolid("#20EF4444");
                    res["DangerGlassHoverBrush"] = MakeSolid("#3AEF4444");
                    res["DangerTextBrush"] = MakeSolid("#DC2626");

                    res["TextPrimaryBrush"] = MakeSolid("#0F172A");
                    res["TextSecondaryBrush"] = MakeSolid("#334155");
                    res["TextMutedBrush"] = MakeSolid("#64748B");
                    res["CaretAccentBrush"] = MakeSolid("#2563EB");
                    res["ToggleCheckedBgBrush"] = MakeSolid("#303B82F6");
                    res["ToggleCheckedBorderBrush"] = MakeSolid("#993B82F6");
                    res["ToggleCheckedTextBrush"] = MakeSolid("#1D4ED8");

                    res["FloatIconBgBrush"] = MakeLinear2("#DEFFFFFF", "#CCF0F7FF");
                    res["FloatIconBorderBrush"] = MakeSolid("#EEFFFFFF");
                    res["FloatIconGlyphBrush"] = MakeSolid("#1E293B");
                    res["FloatBadgeBgBrush"] = MakeSolid("#3B82F6");
                    res["FloatBadgeTextBrush"] = MakeSolid("#FFFFFF");

                    res["MenuBgBrush"] = MakeSolid("#F4F8FAFC");
                    res["MenuBorderBrush"] = MakeSolid("#B8CBD5E1");
                    res["MenuHoverBrush"] = MakeSolid("#203B82F6");
                    break;

                case "DarkGlass":
                    // 深邃黑玻璃（约 84% 半透明深海熏黑玻璃 + 柔光高光圆弧边）
                    res["GlassWindowBgBrush"] = MakeLinear("#D8182030", "#D4131926", "#D81B1E32");
                    res["GlassOuterRimBrush"] = MakeLinear("#52FFFFFF", "#2C94A3B8", "#386366F1");
                    res["GlassHeaderBgBrush"] = MakeSolid("#18FFFFFF");
                    res["GlassSidebarBgBrush"] = MakeSolid("#0FFFFFFF");
                    res["GlassEditorSheetBgBrush"] = MakeSolid("#18FFFFFF");
                    res["GlassFooterBgBrush"] = MakeSolid("#14FFFFFF");
                    res["GlassDividerBrush"] = MakeSolid("#22FFFFFF");

                    res["GlassCardBgBrush"] = MakeSolid("#18FFFFFF");
                    res["GlassCardHoverBrush"] = MakeSolid("#2AFFFFFF");
                    res["GlassCardSelectedBrush"] = MakeSolid("#3460A5FA");
                    res["GlassCardBorderBrush"] = MakeSolid("#26FFFFFF");
                    res["GlassCardSelectedBorderBrush"] = MakeSolid("#9960A5FA");

                    res["GlassInputBgBrush"] = MakeSolid("#1EFFFFFF");
                    res["GlassBtnBgBrush"] = MakeSolid("#1EFFFFFF");
                    res["GlassBtnHoverBrush"] = MakeSolid("#34FFFFFF");
                    res["GlassBtnBorderBrush"] = MakeSolid("#30FFFFFF");

                    res["AccentGlassBrush"] = MakeLinear2("#6366F1", "#4F46E5");
                    res["AccentGlassHoverBrush"] = MakeLinear2("#7578F7", "#6366F1");
                    res["SelectionHighlightBrush"] = MakeSolid("#556366F1");

                    res["DangerGlassBgBrush"] = MakeSolid("#2CF43F5E");
                    res["DangerGlassHoverBrush"] = MakeSolid("#4AF43F5E");
                    res["DangerTextBrush"] = MakeSolid("#FDA4AF");

                    res["TextPrimaryBrush"] = MakeSolid("#EDF2F7");
                    res["TextSecondaryBrush"] = MakeSolid("#CBD5E1");
                    res["TextMutedBrush"] = MakeSolid("#8A99AD");
                    res["CaretAccentBrush"] = MakeSolid("#93C5FD");
                    res["ToggleCheckedBgBrush"] = MakeSolid("#423B82F6");
                    res["ToggleCheckedBorderBrush"] = MakeSolid("#AA60A5FA");
                    res["ToggleCheckedTextBrush"] = MakeSolid("#EFF6FF");

                    res["FloatIconBgBrush"] = MakeLinear2("#DF242D42", "#DA181F2E");
                    res["FloatIconBorderBrush"] = MakeSolid("#48FFFFFF");
                    res["FloatIconGlyphBrush"] = MakeSolid("#F1F5F9");
                    res["FloatBadgeBgBrush"] = MakeSolid("#6366F1");
                    res["FloatBadgeTextBrush"] = MakeSolid("#FFFFFF");

                    res["MenuBgBrush"] = MakeSolid("#F21E2638");
                    res["MenuBorderBrush"] = MakeSolid("#4894A3B8");
                    res["MenuHoverBrush"] = MakeSolid("#3660A5FA");
                    break;

                case "NightPaper":
                    // 静谧夜间纸（不透明柔和暖深灰纸张，深夜写字温和不刺眼）
                    res["GlassWindowBgBrush"] = MakeLinear("#202125", "#1D1E22", "#1B1C20");
                    res["GlassOuterRimBrush"] = MakeLinear("#3A3D45", "#2E3138", "#353840");
                    res["GlassHeaderBgBrush"] = MakeSolid("#1C1D21");
                    res["GlassSidebarBgBrush"] = MakeSolid("#18191D");
                    res["GlassEditorSheetBgBrush"] = MakeSolid("#25272C");
                    res["GlassFooterBgBrush"] = MakeSolid("#202227");
                    res["GlassDividerBrush"] = MakeSolid("#32353E");

                    res["GlassCardBgBrush"] = MakeSolid("#222429");
                    res["GlassCardHoverBrush"] = MakeSolid("#2A2D34");
                    res["GlassCardSelectedBrush"] = MakeSolid("#30343D");
                    res["GlassCardBorderBrush"] = MakeSolid("#2F323B");
                    res["GlassCardSelectedBorderBrush"] = MakeSolid("#D97706");

                    res["GlassInputBgBrush"] = MakeSolid("#24262C");
                    res["GlassBtnBgBrush"] = MakeSolid("#272930");
                    res["GlassBtnHoverBrush"] = MakeSolid("#32353E");
                    res["GlassBtnBorderBrush"] = MakeSolid("#383B45");

                    res["AccentGlassBrush"] = MakeLinear2("#D97706", "#B45309");
                    res["AccentGlassHoverBrush"] = MakeLinear2("#F59E0B", "#D97706");
                    res["SelectionHighlightBrush"] = MakeSolid("#50D97706");

                    res["DangerGlassBgBrush"] = MakeSolid("#28F43F5E");
                    res["DangerGlassHoverBrush"] = MakeSolid("#44F43F5E");
                    res["DangerTextBrush"] = MakeSolid("#FDA4AF");

                    res["TextPrimaryBrush"] = MakeSolid("#E5E7EB");
                    res["TextSecondaryBrush"] = MakeSolid("#A1A7B3");
                    res["TextMutedBrush"] = MakeSolid("#6E7482");
                    res["CaretAccentBrush"] = MakeSolid("#F59E0B");
                    res["ToggleCheckedBgBrush"] = MakeSolid("#38D97706");
                    res["ToggleCheckedBorderBrush"] = MakeSolid("#AAFB923C");
                    res["ToggleCheckedTextBrush"] = MakeSolid("#FEF3C7");

                    res["FloatIconBgBrush"] = MakeLinear2("#F5282A30", "#F01F2126");
                    res["FloatIconBorderBrush"] = MakeSolid("#454954");
                    res["FloatIconGlyphBrush"] = MakeSolid("#E5E7EB");
                    res["FloatBadgeBgBrush"] = MakeSolid("#D97706");
                    res["FloatBadgeTextBrush"] = MakeSolid("#FFFFFF");

                    res["MenuBgBrush"] = MakeSolid("#26282E");
                    res["MenuBorderBrush"] = MakeSolid("#3C404A");
                    res["MenuHoverBrush"] = MakeSolid("#30D97706");
                    break;

                case "WarmPaper":
                default:
                    // 暖阳羊皮纸（默认推荐：温润米白信纸质感）
                    res["GlassWindowBgBrush"] = MakeLinear("#FAF6EE", "#F6F0E4", "#F3ECE0");
                    res["GlassOuterRimBrush"] = MakeLinear("#E0D6C2", "#D3C8B2", "#DCD2BE");
                    res["GlassHeaderBgBrush"] = MakeSolid("#F4EFE4");
                    res["GlassSidebarBgBrush"] = MakeSolid("#EFE9DC");
                    res["GlassEditorSheetBgBrush"] = MakeSolid("#FFFDF8");
                    res["GlassFooterBgBrush"] = MakeSolid("#F7F2E8");
                    res["GlassDividerBrush"] = MakeSolid("#E3DAC8");

                    res["GlassCardBgBrush"] = MakeSolid("#FAF6EE");
                    res["GlassCardHoverBrush"] = MakeSolid("#FFFDF9");
                    res["GlassCardSelectedBrush"] = MakeSolid("#FFFFFF");
                    res["GlassCardBorderBrush"] = MakeSolid("#E4DCCB");
                    res["GlassCardSelectedBorderBrush"] = MakeSolid("#D97706");

                    res["GlassInputBgBrush"] = MakeSolid("#FFFDF9");
                    res["GlassBtnBgBrush"] = MakeSolid("#FAF6EE");
                    res["GlassBtnHoverBrush"] = MakeSolid("#FFFFFF");
                    res["GlassBtnBorderBrush"] = MakeSolid("#DFD6C4");

                    res["AccentGlassBrush"] = MakeLinear2("#D97706", "#B45309");
                    res["AccentGlassHoverBrush"] = MakeLinear2("#B45309", "#92400E");
                    res["SelectionHighlightBrush"] = MakeSolid("#3CD97706");

                    res["DangerGlassBgBrush"] = MakeSolid("#16DC2626");
                    res["DangerGlassHoverBrush"] = MakeSolid("#2CDC2626");
                    res["DangerTextBrush"] = MakeSolid("#DC2626");

                    res["TextPrimaryBrush"] = MakeSolid("#292524");
                    res["TextSecondaryBrush"] = MakeSolid("#57534E");
                    res["TextMutedBrush"] = MakeSolid("#8C857B");
                    res["CaretAccentBrush"] = MakeSolid("#B45309");
                    res["ToggleCheckedBgBrush"] = MakeSolid("#24D97706");
                    res["ToggleCheckedBorderBrush"] = MakeSolid("#99D97706");
                    res["ToggleCheckedTextBrush"] = MakeSolid("#92400E");

                    res["FloatIconBgBrush"] = MakeLinear2("#FAFFFDF9", "#F5F5EFE3");
                    res["FloatIconBorderBrush"] = MakeSolid("#DCD2BE");
                    res["FloatIconGlyphBrush"] = MakeSolid("#44403C");
                    res["FloatBadgeBgBrush"] = MakeSolid("#D97706");
                    res["FloatBadgeTextBrush"] = MakeSolid("#FFFFFF");

                    res["MenuBgBrush"] = MakeSolid("#FCF9F2");
                    res["MenuBorderBrush"] = MakeSolid("#DCD3C0");
                    res["MenuHoverBrush"] = MakeSolid("#1ED97706");
                    break;
            }
        }

        private static SolidColorBrush MakeSolid(string hex)
        {
            SolidColorBrush b = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex));
            b.Freeze();
            return b;
        }

        private static LinearGradientBrush MakeLinear(string c1, string c2, string c3)
        {
            LinearGradientBrush lg = new LinearGradientBrush
            {
                StartPoint = new System.Windows.Point(0, 0),
                EndPoint = new System.Windows.Point(1, 1)
            };
            lg.GradientStops.Add(new GradientStop((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(c1), 0.0));
            lg.GradientStops.Add(new GradientStop((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(c2), 0.5));
            lg.GradientStops.Add(new GradientStop((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(c3), 1.0));
            lg.Freeze();
            return lg;
        }

        private static LinearGradientBrush MakeLinear2(string c1, string c2)
        {
            LinearGradientBrush lg = new LinearGradientBrush
            {
                StartPoint = new System.Windows.Point(0, 0),
                EndPoint = new System.Windows.Point(1, 1)
            };
            lg.GradientStops.Add(new GradientStop((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(c1), 0.0));
            lg.GradientStops.Add(new GradientStop((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(c2), 1.0));
            lg.Freeze();
            return lg;
        }

        public MenuItem BuildThemeSubMenu(string headerText)
        {
            MenuItem root = new MenuItem { Header = headerText };
            foreach (ThemeOption opt in AvailableThemes)
            {
                ThemeOption captured = opt;
                bool active = string.Equals(Manager.Settings.ThemeId, captured.Id, StringComparison.OrdinalIgnoreCase);
                MenuItem item = new MenuItem
                {
                    Header = (active ? "✓ " : "    ") + captured.Name
                };
                item.Click += (s, e) => SetTheme(captured.Id);
                root.Items.Add(item);
            }
            return root;
        }

        public ContextMenu BuildNoteItemContextMenu(NoteItem note, Window ownerWindow)
        {
            ContextMenu menu = new ContextMenu();

            MenuItem newItem = new MenuItem { Header = "➕  新建便签 (Ctrl+N)" };
            newItem.Click += (s, e) => CreateAndOpenNote();
            menu.Items.Add(newItem);

            if (note != null)
            {
                MenuItem openItem = new MenuItem { Header = "✏️  打开并编辑此条" };
                openItem.Click += (s, e) => ShowEditor(note);
                menu.Items.Add(openItem);

                MenuItem pinItem = new MenuItem
                {
                    Header = note.IsPinned ? "📌  取消列表置顶" : "📌  在列表中置顶到最前"
                };
                pinItem.Click += (s, e) =>
                {
                    note.IsPinned = !note.IsPinned;
                    note.Touch();
                    Manager.ResortNotes();
                    Manager.Save();
                    if (EditorWindow != null)
                        EditorWindow.SyncIfCurrent(note);
                };
                menu.Items.Add(pinItem);

                MenuItem deskPinItem = new MenuItem
                {
                    Header = note.IsDesktopPinned ? "📍  从桌面取下常驻贴" : "📍  钉到桌面作为常驻待办贴"
                };
                deskPinItem.Click += (s, e) => SetNoteDesktopPinned(note, !note.IsDesktopPinned);
                menu.Items.Add(deskPinItem);

                menu.Items.Add(BuildReminderSubMenuItem("⏰  设置到期提醒", note, ownerWindow));

                MenuItem colorMenu = new MenuItem { Header = "🎨  更换标签颜色" };
                foreach (ColorTagOption opt in NoteManager.ColorTags)
                {
                    ColorTagOption captured = opt;
                    string check = string.Equals(note.AccentHex, captured.Hex, StringComparison.OrdinalIgnoreCase) ? "✓ " : "    ";
                    MenuItem sub = new MenuItem { Header = check + captured.Name };
                    sub.Click += (s, e) =>
                    {
                        note.AccentHex = captured.Hex;
                        note.Touch();
                        Manager.Save();
                        Manager.NotifyContentUpdated();
                        if (EditorWindow != null)
                            EditorWindow.SyncIfCurrent(note);
                        RefreshDesktopStickyForNote(note);
                    };
                    colorMenu.Items.Add(sub);
                }
                menu.Items.Add(colorMenu);

                menu.Items.Add(new Separator());

                MenuItem copyTextItem = new MenuItem { Header = "📋  复制便签文字" };
                copyTextItem.Click += (s, e) =>
                {
                    try
                    {
                        string full = string.IsNullOrWhiteSpace(note.Title)
                            ? note.Content
                            : (note.Title + Environment.NewLine + note.Content);
                        Clipboard.SetText(full ?? string.Empty);
                    }
                    catch { }
                };
                menu.Items.Add(copyTextItem);

                MenuItem dupItem = new MenuItem { Header = "📄  复制一份便签副本" };
                dupItem.Click += (s, e) =>
                {
                    NoteItem copy = Manager.DuplicateNote(note);
                    if (EditorWindow != null && EditorWindow.IsVisible)
                        ShowEditor(copy);
                };
                menu.Items.Add(dupItem);

                MenuItem clearItem = new MenuItem { Header = "🧹  一键清空该条文字" };
                clearItem.Click += (s, e) =>
                {
                    ShowEditor(note);
                    if (EditorWindow != null)
                        EditorWindow.ClearCurrentNoteFromMenu();
                };
                menu.Items.Add(clearItem);

                menu.Items.Add(new Separator());

                MenuItem delItem = new MenuItem
                {
                    Header = "🗑️  删除这条便签",
                    Foreground = (System.Windows.Media.Brush)Resources["DangerTextBrush"]
                };
                delItem.Click += (s, e) => ConfirmAndDeleteNote(ownerWindow, note);
                menu.Items.Add(delItem);
            }

            return menu;
        }

        public bool ConfirmAndDeleteNote(Window ownerWindow, NoteItem note)
        {
            if (note == null)
                return false;

            if (EditorWindow != null)
                EditorWindow.FlushPendingSave();

            bool hasSubstantialContent =
                (note.Content != null && note.Content.Trim().Length > 15) ||
                (!string.IsNullOrWhiteSpace(note.Title)) ||
                (note.ImageCount > 0);

            if (hasSubstantialContent)
            {
                MessageBoxResult res = (ownerWindow != null && ownerWindow.IsVisible)
                    ? MessageBox.Show(
                        ownerWindow,
                        string.Format("确定要删除便签「{0}」吗？", note.DisplayTitle),
                        "删除便签",
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Question)
                    : MessageBox.Show(
                        string.Format("确定要删除便签「{0}」吗？", note.DisplayTitle),
                        "删除便签",
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Question);

                if (res != MessageBoxResult.Yes)
                    return false;
            }

            CloseDesktopStickyWindowOnly(note.Id);

            if (EditorWindow != null)
                EditorWindow.HandleNoteDeleting(note);
            else
                Manager.DeleteNote(note);

            if (Reminders != null)
                Reminders.Reschedule();

            return true;
        }

        #region Desktop Pinned To-Do Stickies & Reminders

        public int GetOpenDesktopStickyCount()
        {
            return _desktopStickies.Count;
        }

        public bool AreDesktopStickiesTemporarilyHidden
        {
            get { return _desktopStickiesTemporarilyHidden; }
        }

        public bool HasAnyLockedOrClickThroughSticky()
        {
            return Manager != null && Manager.Notes.Any(n => n.IsDesktopPinned && (n.DesktopLocked || n.DesktopClickThrough));
        }

        private void RestorePinnedDesktopStickies()
        {
            if (Manager == null) return;
            foreach (NoteItem note in Manager.Notes.ToList())
            {
                if (note.IsDesktopPinned)
                {
                    EnsureDesktopStickyShown(note, false);
                }
            }
        }

        private DesktopStickyWindow EnsureDesktopStickyShown(NoteItem note, bool focusWindow)
        {
            if (note == null) return null;

            _desktopStickiesTemporarilyHidden = false;
            DesktopStickyWindow win;
            if (!_desktopStickies.TryGetValue(note.Id, out win) || win == null || !win.IsLoaded && !win.IsVisible)
            {
                win = new DesktopStickyWindow(this, note);
                _desktopStickies[note.Id] = win;
                win.Show();
            }
            else
            {
                if (!win.IsVisible)
                    win.Show();
                win.RefreshFromNoteModel();
            }

            if (focusWindow)
            {
                Win32WindowHelper.ForceBringToFront(win, note.DesktopTopmost);
                win.FocusEditorEnd();
            }

            return win;
        }

        public void CloseDesktopStickyWindowOnly(string noteId)
        {
            if (string.IsNullOrEmpty(noteId)) return;
            DesktopStickyWindow win;
            if (_desktopStickies.TryGetValue(noteId, out win))
            {
                _desktopStickies.Remove(noteId);
                try
                {
                    win.Note.IsDesktopPinned = false;
                    win.Close();
                }
                catch { }
            }
        }

        public void SetNoteDesktopPinned(NoteItem note, bool pinned)
        {
            if (note == null) return;

            if (EditorWindow != null)
                EditorWindow.FlushPendingSave();

            note.IsDesktopPinned = pinned;
            if (pinned)
            {
                EnsureDesktopStickyShown(note, true);
            }
            else
            {
                DesktopStickyWindow win;
                if (_desktopStickies.TryGetValue(note.Id, out win))
                {
                    _desktopStickies.Remove(note.Id);
                    try { win.Close(); } catch { }
                }
            }

            Manager.Save();
            Manager.NotifyContentUpdated();
            if (EditorWindow != null)
                EditorWindow.SyncIfCurrent(note);
        }

        public void CreateAndPinDesktopTodoNote()
        {
            if (PreviewWindow != null)
                PreviewWindow.HideImmediately();

            NoteItem note = Manager.CreateNote();
            note.Title = "今日待办";
            note.LineBlocks = new List<ParagraphBlockMeta>
            {
                new ParagraphBlockMeta { Line = 0, Kind = BlockKinds.Todo, Indent = 0 }
            };
            note.IsDesktopPinned = true;
            Manager.Save();
            Manager.NotifyContentUpdated();

            EnsureDesktopStickyShown(note, true);
        }

        public void RefreshDesktopStickyForNote(NoteItem note)
        {
            if (note == null) return;
            DesktopStickyWindow win;
            if (_desktopStickies.TryGetValue(note.Id, out win) && win != null)
            {
                win.RefreshFromNoteModel();
            }
        }

        public void RefreshAllDesktopStickies()
        {
            foreach (DesktopStickyWindow win in _desktopStickies.Values.ToList())
            {
                if (win != null)
                    win.RefreshFromNoteModel();
            }
        }

        public void ToggleHideAllDesktopStickies()
        {
            if (_desktopStickies.Count == 0)
                return;

            _desktopStickiesTemporarilyHidden = !_desktopStickiesTemporarilyHidden;
            foreach (DesktopStickyWindow win in _desktopStickies.Values.ToList())
            {
                if (win == null) continue;
                if (_desktopStickiesTemporarilyHidden)
                {
                    win.FlushSaveImmediately();
                    win.Hide();
                }
                else
                {
                    win.Show();
                    win.RefreshFromNoteModel();
                }
            }
        }

        public void UnlockAllDesktopStickies()
        {
            if (Manager == null) return;
            foreach (NoteItem n in Manager.Notes)
            {
                n.DesktopLocked = false;
                n.DesktopClickThrough = false;
            }
            foreach (DesktopStickyWindow win in _desktopStickies.Values.ToList())
            {
                if (win != null)
                {
                    if (!win.IsVisible) win.Show();
                    win.ApplyLockAndClickThroughState();
                }
            }
            _desktopStickiesTemporarilyHidden = false;
            Manager.Save();
        }

        private void OnReminderDue(NoteItem note)
        {
            if (note == null) return;

            note.IsDesktopPinned = true;
            DesktopStickyWindow win = EnsureDesktopStickyShown(note, false);
            Manager.Save();
            Manager.NotifyContentUpdated();
            if (EditorWindow != null)
                EditorWindow.SyncIfCurrent(note);

            if (win != null)
            {
                win.TriggerDueAlert();
            }
        }

        private void ApplyReminderPreset(NoteItem note, DateTime targetLocal)
        {
            if (note == null || Reminders == null) return;
            Reminders.SetReminder(note, targetLocal);
            RefreshDesktopStickyForNote(note);
            if (EditorWindow != null)
                EditorWindow.SyncIfCurrent(note);
        }

        public ContextMenu BuildReminderContextMenu(NoteItem note, Action onCustomInputRequested, Window fallbackOwner = null)
        {
            ContextMenu menu = new ContextMenu();
            PopulateReminderMenuItems(menu.Items, note, onCustomInputRequested, fallbackOwner);
            return menu;
        }

        private MenuItem BuildReminderSubMenuItem(string header, NoteItem note, Window ownerWindow)
        {
            MenuItem root = new MenuItem
            {
                Header = note != null && note.HasActiveReminder
                    ? string.Format("{0}（{1}）", header, note.ReminderBadgeText)
                    : header
            };
            PopulateReminderMenuItems(root.Items, note, null, ownerWindow);
            return root;
        }

        private void PopulateReminderMenuItems(ItemCollection items, NoteItem note, Action onCustomInputRequested, Window fallbackOwner)
        {
            if (note == null) return;

            if (note.HasActiveReminder)
            {
                MenuItem activeHint = new MenuItem
                {
                    Header = "🔔 当前提醒：" + note.ReminderBadgeText,
                    IsEnabled = false
                };
                items.Add(activeHint);
                items.Add(new Separator());
            }

            AddPresetItem(items, "⏱️  15 分钟后", () => ApplyReminderPreset(note, DateTime.Now.AddMinutes(15)));
            AddPresetItem(items, "⏱️  30 分钟后", () => ApplyReminderPreset(note, DateTime.Now.AddMinutes(30)));
            AddPresetItem(items, "⏱️  1 小时后", () => ApplyReminderPreset(note, DateTime.Now.AddHours(1)));
            AddPresetItem(items, "⏱️  2 小时后", () => ApplyReminderPreset(note, DateTime.Now.AddHours(2)));

            DateTime now = DateTime.Now;
            DateTime today18 = new DateTime(now.Year, now.Month, now.Day, 18, 0, 0);
            if (today18 > now.AddMinutes(5))
            {
                AddPresetItem(items, "🌇  今天 18:00", () => ApplyReminderPreset(note, today18));
            }

            DateTime tomorrow930 = now.Date.AddDays(1).AddHours(9).AddMinutes(30);
            AddPresetItem(items, "🌅  明天 09:30", () => ApplyReminderPreset(note, tomorrow930));

            items.Add(new Separator());

            MenuItem customItem = new MenuItem { Header = "⌨️  自定义提醒时间 (如 16:30 / +45m)..." };
            customItem.Click += (s, e) =>
            {
                if (onCustomInputRequested != null)
                {
                    onCustomInputRequested();
                }
                else
                {
                    ShowCustomReminderPromptDialog(note, fallbackOwner);
                }
            };
            items.Add(customItem);

            if (note.HasActiveReminder)
            {
                items.Add(new Separator());
                MenuItem cancelItem = new MenuItem
                {
                    Header = "✕  取消定时提醒",
                    Foreground = (System.Windows.Media.Brush)Resources["DangerTextBrush"]
                };
                cancelItem.Click += (s, e) =>
                {
                    Reminders.ClearReminder(note);
                    RefreshDesktopStickyForNote(note);
                    if (EditorWindow != null)
                        EditorWindow.SyncIfCurrent(note);
                };
                items.Add(cancelItem);
            }
        }

        private static void AddPresetItem(ItemCollection items, string header, Action onClick)
        {
            MenuItem mi = new MenuItem { Header = header };
            mi.Click += (s, e) => onClick();
            items.Add(mi);
        }

        public void ShowCustomReminderPromptDialog(NoteItem note, Window ownerWindow)
        {
            if (note == null) return;

            Window dlg = new Window
            {
                Title = "设置定时提醒",
                Width = 340,
                SizeToContent = SizeToContent.Height,
                WindowStyle = WindowStyle.None,
                AllowsTransparency = true,
                Background = System.Windows.Media.Brushes.Transparent,
                ResizeMode = ResizeMode.NoResize,
                Topmost = true,
                WindowStartupLocation = (ownerWindow != null && ownerWindow.IsVisible)
                    ? WindowStartupLocation.CenterOwner
                    : WindowStartupLocation.CenterScreen
            };
            if (ownerWindow != null && ownerWindow.IsVisible)
                dlg.Owner = ownerWindow;

            Border card = new Border
            {
                Margin = new Thickness(12),
                CornerRadius = new CornerRadius(15),
                Padding = new Thickness(18, 16, 18, 16),
                BorderThickness = new Thickness(1.2)
            };
            card.SetResourceReference(Border.BackgroundProperty, "MenuBgBrush");
            card.SetResourceReference(Border.BorderBrushProperty, "MenuBorderBrush");
            card.MouseLeftButtonDown += (s, e) =>
            {
                if (e.ButtonState == MouseButtonState.Pressed)
                {
                    try { dlg.DragMove(); } catch { }
                }
            };

            StackPanel stack = new StackPanel();
            TextBlock title = new TextBlock
            {
                Text = "⏰ 设置到期提醒时间",
                FontSize = 15,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 0, 0, 6)
            };
            title.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
            stack.Children.Add(title);

            TextBlock hint = new TextBlock
            {
                Text = "支持输入 HH:mm（如 16:30）、+45m、2h 或日期时间",
                FontSize = 12.2,
                Margin = new Thickness(0, 0, 0, 10)
            };
            hint.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
            stack.Children.Add(hint);

            TextBox input = new TextBox
            {
                Text = DateTime.Now.AddMinutes(30).ToString("HH:mm"),
                FontSize = 14,
                Padding = new Thickness(10, 7, 10, 7),
                BorderThickness = new Thickness(1)
            };
            input.SetResourceReference(Control.BackgroundProperty, "GlassInputBgBrush");
            input.SetResourceReference(Control.BorderBrushProperty, "GlassCardBorderBrush");
            input.SetResourceReference(Control.ForegroundProperty, "TextPrimaryBrush");
            stack.Children.Add(input);

            TextBlock errBlock = new TextBlock
            {
                FontSize = 12,
                Visibility = Visibility.Collapsed,
                Margin = new Thickness(0, 6, 0, 0)
            };
            errBlock.SetResourceReference(TextBlock.ForegroundProperty, "DangerTextBrush");
            stack.Children.Add(errBlock);

            StackPanel btnRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 14, 0, 0)
            };

            Button cancelBtn = new Button
            {
                Content = "取消",
                Style = (Style)Resources["GlassButtonStyle"],
                Padding = new Thickness(14, 6, 14, 6),
                Margin = new Thickness(0, 0, 8, 0)
            };
            cancelBtn.Click += (s, e) => dlg.Close();

            Button okBtn = new Button
            {
                Content = "确定提醒",
                Style = (Style)Resources["PrimaryGlassButtonStyle"],
                Padding = new Thickness(14, 6, 14, 6)
            };

            Action submit = () =>
            {
                DateTime target;
                string err;
                if (!ReminderService.TryParseUserReminderInput(input.Text, out target, out err))
                {
                    errBlock.Text = err;
                    errBlock.Visibility = Visibility.Visible;
                    return;
                }
                ApplyReminderPreset(note, target);
                dlg.Close();
            };

            okBtn.Click += (s, e) => submit();
            input.KeyDown += (s, e) =>
            {
                if (e.Key == Key.Return) { submit(); e.Handled = true; }
                else if (e.Key == Key.Escape) { dlg.Close(); e.Handled = true; }
            };

            btnRow.Children.Add(cancelBtn);
            btnRow.Children.Add(okBtn);
            stack.Children.Add(btnRow);
            card.Child = stack;
            dlg.Content = card;

            dlg.Loaded += (s, e) =>
            {
                input.Focus();
                input.SelectAll();
            };
            dlg.ShowDialog();
        }

        #endregion

        private void StartActivationListener()
        {
            Thread listener = new Thread(() =>
            {
                while (true)
                {
                    try
                    {
                        _activateSignal.WaitOne();
                        if (Dispatcher.HasShutdownStarted)
                            break;
                        Dispatcher.BeginInvoke(new Action(() => ShowEditor(null)));
                    }
                    catch
                    {
                        break;
                    }
                }
            });
            listener.IsBackground = true;
            listener.Start();
        }

        private void SetupTrayIcon()
        {
            _trayIcon = new System.Windows.Forms.NotifyIcon
            {
                Icon = IconGenerator.CreateTrayIcon(),
                Text = "FloatNote 悬浮便签（单击打开面板）",
                Visible = true
            };

            var menu = new System.Windows.Forms.ContextMenuStrip();
            menu.Items.Add("打开便签面板", null, (s, e) => Dispatcher.Invoke(() => ShowEditor(null)));
            menu.Items.Add("新建一条便签", null, (s, e) => Dispatcher.Invoke(CreateAndOpenNote));
            menu.Items.Add("新建桌面常驻待办贴", null, (s, e) => Dispatcher.Invoke(CreateAndPinDesktopTodoNote));
            menu.Items.Add("显示 / 隐藏所有桌面贴", null, (s, e) => Dispatcher.Invoke(ToggleHideAllDesktopStickies));
            menu.Items.Add("解除所有桌面贴锁定与穿透", null, (s, e) => Dispatcher.Invoke(UnlockAllDesktopStickies));
            menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
            menu.Items.Add("截图识别文字录入 (OCR)", null, (s, e) => Dispatcher.Invoke(() => QuickCaptureOcrFromDesktop(false)));
            menu.Items.Add("截图存入便签附图", null, (s, e) => Dispatcher.Invoke(QuickCaptureImageFromDesktop));
            menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
            menu.Items.Add("切换下一套主题", null, (s, e) => Dispatcher.Invoke(CycleNextTheme));
            menu.Items.Add("重置悬浮图标位置", null, (s, e) => Dispatcher.Invoke(() =>
            {
                if (BallWindow != null) BallWindow.ResetToDefaultPosition();
            }));
            menu.Items.Add("打开数据保存目录", null, (s, e) => OpenDataFolder());
            menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
            menu.Items.Add("退出 FloatNote", null, (s, e) => Dispatcher.Invoke(ExitApplication));

            _trayIcon.ContextMenuStrip = menu;
            _trayIcon.MouseClick += (s, e) =>
            {
                if (e.Button == System.Windows.Forms.MouseButtons.Left)
                {
                    Dispatcher.Invoke(ToggleEditor);
                }
            };
        }

        /// <summary>
        /// 判断主编辑面板当前是否真实可见（未被其它外部窗口盖住）且仍在当前悬浮图标附近
        /// </summary>
        public bool IsEditorUnobscuredAndNearBall()
        {
            if (EditorWindow == null || !EditorWindow.IsVisible || EditorWindow.WindowState == WindowState.Minimized)
                return false;

            if (EditorWindow.HasBallMovedSinceLastOpen())
                return false;

            if (!Manager.Settings.EditorTopmost && Win32WindowHelper.IsWindowObscuredByExternalApp(EditorWindow))
                return false;

            return true;
        }

        public void ToggleEditor()
        {
            if (IsEditorUnobscuredAndNearBall())
            {
                EditorWindow.CollapseToBall();
            }
            else
            {
                ShowEditor(null);
            }
        }

        public void ShowEditor(NoteItem targetNote)
        {
            if (PreviewWindow != null)
                PreviewWindow.HideImmediately();

            EnsureEditorWindow().OpenAndFocus(targetNote);
        }

        public void CreateAndOpenNote()
        {
            NoteItem note = Manager.CreateNote();
            ShowEditor(note);
            if (EditorWindow != null)
                EditorWindow.FocusTitleOrContent();
        }

        public void OpenDataFolder()
        {
            try
            {
                Process.Start("explorer.exe", "/select,\"" + Manager.DataFilePath + "\"");
            }
            catch
            {
                try { Process.Start("explorer.exe", Manager.DataDirectory); } catch { }
            }
        }

        public void ExitApplication()
        {
            try
            {
                OcrService.Shutdown();
                if (Reminders != null)
                    Reminders.Dispose();
                foreach (DesktopStickyWindow win in _desktopStickies.Values.ToList())
                {
                    if (win != null)
                    {
                        try { win.FlushSaveImmediately(); } catch { }
                    }
                }
                if (EditorWindow != null)
                    EditorWindow.FlushPendingSave();
                if (Manager != null)
                    Manager.Save();

                if (_trayIcon != null)
                {
                    _trayIcon.Visible = false;
                    _trayIcon.Dispose();
                    _trayIcon = null;
                }
            }
            catch { }

            Shutdown();
        }

        protected override void OnExit(ExitEventArgs e)
        {
            OcrService.Shutdown();
            if (_trayIcon != null)
            {
                _trayIcon.Visible = false;
                _trayIcon.Dispose();
            }
            base.OnExit(e);
        }
    }
}
