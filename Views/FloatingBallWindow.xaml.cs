using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using FloatNote.Helpers;

namespace FloatNote.Views
{
    public partial class FloatingBallWindow : Window
    {
        private const double IdleOpacity = 0.86;
        private const double ActiveOpacity = 1.0;

        private readonly App _app;
        private readonly DispatcherTimer _hoverShowTimer;
        private readonly DispatcherTimer _hoverHideTimer;

        private bool _isPointerDown;
        private bool _isDragging;
        private ContextMenu _activeContextMenu;
        private Point _dragAnchorDip;

        private bool IsMenuOpen
        {
            get { return _activeContextMenu != null && _activeContextMenu.IsOpen; }
        }

        public bool IsOrbHovered
        {
            get { return OrbContainer != null && OrbContainer.IsMouseOver; }
        }

        public FloatingBallWindow(App app)
        {
            InitializeComponent();
            _app = app;
            Icon = IconGenerator.CreateWpfWindowIcon();

            _hoverShowTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(140) };
            _hoverShowTimer.Tick += HoverShowTimer_Tick;

            _hoverHideTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(240) };
            _hoverHideTimer.Tick += HoverHideTimer_Tick;

            Loaded += FloatingBallWindow_Loaded;
            Deactivated += (s, e) =>
            {
                if (IsVisible && !IsMenuOpen)
                    Win32WindowHelper.EnsureTopmostNoActivate(this);
            };
            _app.Manager.NotesChanged += UpdateBadge;
        }

        private void FloatingBallWindow_Loaded(object sender, RoutedEventArgs e)
        {
            RestoreOrInitPosition();
            UpdateBadge();
            SetVisualActiveState(false);
            Win32WindowHelper.EnsureTopmostNoActivate(this);
        }

        private void RestoreOrInitPosition()
        {
            var settings = _app.Manager.Settings;
            if (settings.HasBallPosition)
            {
                Point clamped = ScreenHelper.ClampToVirtualScreen(settings.BallLeft, settings.BallTop, Width, Height);
                Left = clamped.X;
                Top = clamped.Y;
            }
            else
            {
                ResetToDefaultPosition();
            }
        }

        public void ResetToDefaultPosition()
        {
            Rect workArea = SystemParameters.WorkArea;
            Left = workArea.Right - Width - 26;
            Top = workArea.Top + Math.Min(180, workArea.Height * 0.22);
            SaveBallPosition();
            Win32WindowHelper.EnsureTopmostNoActivate(this);
        }

        private void SaveBallPosition()
        {
            _app.Manager.Settings.BallLeft = Left;
            _app.Manager.Settings.BallTop = Top;
            _app.Manager.Settings.HasBallPosition = true;
            _app.Manager.Save();
        }

        public void UpdateBadge()
        {
            int count = _app.Manager.Notes.Count;
            CountText.Text = count > 99 ? "99+" : count.ToString();
            CountBadge.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private bool ShouldAllowHoverPreview()
        {
            if (_isDragging || _isPointerDown || IsMenuOpen)
                return false;

            // 如果主面板未显示，或者虽然显示但已经被其它窗口盖住/悬浮球已被移走，都允许正常弹出悬停预览！
            return !_app.IsEditorUnobscuredAndNearBall();
        }

        private void OrbContainer_MouseEnter(object sender, MouseEventArgs e)
        {
            Win32WindowHelper.EnsureTopmostNoActivate(this);
            SetVisualActiveState(true);
            _hoverHideTimer.Stop();

            if (ShouldAllowHoverPreview())
            {
                _hoverShowTimer.Stop();
                _hoverShowTimer.Start();
            }
        }

        private void OrbContainer_MouseLeave(object sender, MouseEventArgs e)
        {
            _hoverShowTimer.Stop();
            ScheduleHidePreviewCheck();
        }

        public void ScheduleHidePreviewCheck()
        {
            _hoverHideTimer.Stop();
            _hoverHideTimer.Start();
        }

        private void HoverShowTimer_Tick(object sender, EventArgs e)
        {
            _hoverShowTimer.Stop();
            if (!IsOrbHovered || !ShouldAllowHoverPreview())
                return;

            _app.EnsurePreviewWindow().ShowNearBall(this);
        }

        private void HoverHideTimer_Tick(object sender, EventArgs e)
        {
            _hoverHideTimer.Stop();

            bool previewHovered = _app.PreviewWindow != null &&
                                  _app.PreviewWindow.IsVisible &&
                                  (_app.PreviewWindow.IsMouseOver || _app.PreviewWindow.IsContextMenuOpen);
            if (!IsOrbHovered && !previewHovered && !IsMenuOpen)
            {
                if (_app.PreviewWindow != null && _app.PreviewWindow.IsVisible)
                {
                    _app.PreviewWindow.HideImmediately();
                }
                SetVisualActiveState(false);
            }
        }

        private void SetVisualActiveState(bool active)
        {
            double targetScale = active ? 1.07 : 1.0;
            double targetOpacity = active ? ActiveOpacity : IdleOpacity;
            Duration dur = new Duration(TimeSpan.FromMilliseconds(140));

            OrbScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleXProperty, new DoubleAnimation(targetScale, dur));
            OrbScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleYProperty, new DoubleAnimation(targetScale, dur));
            OrbContainer.BeginAnimation(OpacityProperty, new DoubleAnimation(targetOpacity, dur));
        }

        private void OrbContainer_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            _hoverShowTimer.Stop();
            _isPointerDown = true;
            _isDragging = false;
            _dragAnchorDip = e.GetPosition(this);
            OrbContainer.CaptureMouse();
            e.Handled = true;
        }

        private void OrbContainer_MouseMove(object sender, MouseEventArgs e)
        {
            // 若鼠标并未按下左键（例如刚按 Esc 收起主面板，鼠标本来就停在悬浮图标上轻轻晃动），自动唤醒悬停预览
            if (!_isPointerDown)
            {
                SetVisualActiveState(true);
                bool previewAlreadyShown = _app.PreviewWindow != null && _app.PreviewWindow.IsVisible;
                if (!previewAlreadyShown && !_hoverShowTimer.IsEnabled && ShouldAllowHoverPreview())
                {
                    _hoverShowTimer.Start();
                }
                return;
            }

            if (e.LeftButton != MouseButtonState.Pressed)
            {
                _isPointerDown = false;
                _isDragging = false;
                if (OrbContainer.IsMouseCaptured)
                    OrbContainer.ReleaseMouseCapture();
                return;
            }

            Point currentDip = e.GetPosition(this);
            Vector delta = currentDip - _dragAnchorDip;

            if (!_isDragging && (Math.Abs(delta.X) > 4.5 || Math.Abs(delta.Y) > 4.5))
            {
                _isDragging = true;
                _isPointerDown = false;
                if (OrbContainer.IsMouseCaptured)
                    OrbContainer.ReleaseMouseCapture();

                if (_app.PreviewWindow != null && _app.PreviewWindow.IsVisible)
                    _app.PreviewWindow.HideImmediately();

                try { DragMove(); } catch { }

                Point clamped = ScreenHelper.ClampToVirtualScreen(Left, Top, Width, Height);
                Left = clamped.X;
                Top = clamped.Y;
                _isDragging = false;
                SaveBallPosition();
                Win32WindowHelper.EnsureTopmostNoActivate(this);
                ScheduleHidePreviewCheck();
            }
        }

        private void OrbContainer_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (!_isPointerDown)
                return;

            _isPointerDown = false;
            if (OrbContainer.IsMouseCaptured)
                OrbContainer.ReleaseMouseCapture();

            if (_isDragging)
            {
                _isDragging = false;
                SaveBallPosition();
            }
            else
            {
                _app.ToggleEditor();
            }
            e.Handled = true;
        }

        private void OrbContainer_LostMouseCapture(object sender, MouseEventArgs e)
        {
            // 防止系统快捷键或外部弹窗抢走焦点后 _isPointerDown 卡死
            if (!_isDragging)
            {
                _isPointerDown = false;
            }
        }

        private void OrbContainer_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
        {
            _hoverShowTimer.Stop();
            _isPointerDown = false;
            if (_app.PreviewWindow != null)
                _app.PreviewWindow.HideImmediately();

            ContextMenu menu = BuildBallContextMenu();
            _activeContextMenu = menu;
            menu.Closed += (s, args) =>
            {
                if (_activeContextMenu == menu)
                    _activeContextMenu = null;
                ScheduleHidePreviewCheck();
            };
            menu.PlacementTarget = OrbContainer;
            menu.IsOpen = true;
            e.Handled = true;
        }

        private ContextMenu BuildBallContextMenu()
        {
            ContextMenu menu = new ContextMenu();

            MenuItem openItem = new MenuItem { Header = "📖  打开 / 唤出便签面板" };
            openItem.Click += (s, e) => _app.ToggleEditor();
            menu.Items.Add(openItem);

            MenuItem newItem = new MenuItem { Header = "➕  快速新建一条便签" };
            newItem.Click += (s, e) => _app.CreateAndOpenNote();
            menu.Items.Add(newItem);

            MenuItem newTodoStickyItem = new MenuItem { Header = "📍  新建桌面常驻待办贴" };
            newTodoStickyItem.Click += (s, e) => _app.CreateAndPinDesktopTodoNote();
            menu.Items.Add(newTodoStickyItem);

            if (_app.GetOpenDesktopStickyCount() > 0)
            {
                MenuItem toggleDeskVisItem = new MenuItem
                {
                    Header = _app.AreDesktopStickiesTemporarilyHidden
                        ? string.Format("👁️  恢复显示全部桌面贴 ({0})", _app.GetOpenDesktopStickyCount())
                        : string.Format("👁️  暂时隐藏全部桌面贴 ({0})", _app.GetOpenDesktopStickyCount())
                };
                toggleDeskVisItem.Click += (s, e) => _app.ToggleHideAllDesktopStickies();
                menu.Items.Add(toggleDeskVisItem);

                if (_app.HasAnyLockedOrClickThroughSticky())
                {
                    MenuItem unlockAllItem = new MenuItem { Header = "🔓  解除所有桌面贴锁定 / 穿透模式" };
                    unlockAllItem.Click += (s, e) => _app.UnlockAllDesktopStickies();
                    menu.Items.Add(unlockAllItem);
                }
            }

            menu.Items.Add(new Separator());

            MenuItem ocrItem = new MenuItem { Header = "🔍  框选截图识字录入" };
            ocrItem.Click += (s, e) => _app.QuickCaptureOcrFromDesktop(false);
            menu.Items.Add(ocrItem);

            MenuItem imgItem = new MenuItem { Header = "📷  框选截图存入便签附图" };
            imgItem.Click += (s, e) => _app.QuickCaptureImageFromDesktop();
            menu.Items.Add(imgItem);

            MenuItem bothItem = new MenuItem { Header = "🔍+📷  截图识字并同时存图" };
            bothItem.Click += (s, e) => _app.QuickCaptureOcrFromDesktop(true);
            menu.Items.Add(bothItem);

            menu.Items.Add(new Separator());

            menu.Items.Add(_app.BuildThemeSubMenu("🎨  切换外观主题"));

            MenuItem resetItem = new MenuItem { Header = "🎯  重置图标位置" };
            resetItem.Click += (s, e) => ResetToDefaultPosition();
            menu.Items.Add(resetItem);

            MenuItem dirItem = new MenuItem { Header = "📂  打开数据保存目录" };
            dirItem.Click += (s, e) => _app.OpenDataFolder();
            menu.Items.Add(dirItem);

            menu.Items.Add(new Separator());

            MenuItem exitItem = new MenuItem { Header = "✕  退出 FloatNote" };
            exitItem.Click += (s, e) => _app.ExitApplication();
            menu.Items.Add(exitItem);

            return menu;
        }
    }
}
