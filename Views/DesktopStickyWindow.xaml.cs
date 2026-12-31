using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Media;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using FloatNote.Helpers;
using FloatNote.Models;
using FloatNote.Services;

namespace FloatNote.Views
{
    public partial class DesktopStickyWindow : Window
    {
        private readonly App _app;
        private readonly NoteItem _note;
        private readonly DispatcherTimer _saveDebounceTimer;

        private bool _suppressTextEvents;
        private bool _isReadyForBoundsSave;
        private bool _isSubMenuOpen;

        public NoteItem Note
        {
            get { return _note; }
        }

        public DesktopStickyWindow(App app, NoteItem note)
        {
            InitializeComponent();
            _app = app;
            _note = note;
            Icon = IconGenerator.CreateWpfWindowIcon();

            GlassHelper.EnableRoundedWindowSupport(this);
            Win32WindowHelper.ApplyDesktopToolWindowStyle(this);
            StickyMarkerOverlay.Attach(StickyRichBox);

            _saveDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
            _saveDebounceTimer.Tick += SaveDebounceTimer_Tick;

            ApplyInitialBoundsAndFlags();
            ApplyTypographyAndContent();

            Loaded += (s, e) =>
            {
                _isReadyForBoundsSave = true;
                ApplyLockAndClickThroughState();
                StickyMarkerOverlay.InvalidateVisual();
            };
        }

        private bool IsDarkTheme
        {
            get { return RichNoteHelper.IsDarkTheme(_app.Manager.Settings.ThemeId); }
        }

        private double StickyFontSize
        {
            get { return Math.Max(12.5, Math.Min(24.0, _app.Manager.Settings.EditorFontSize - 1.0)); }
        }

        private double StickyLineSpacingMult
        {
            get { return Math.Max(1.4, Math.Min(2.4, _app.Manager.Settings.EditorLineSpacingMultiplier * 0.92)); }
        }

        private void ApplyInitialBoundsAndFlags()
        {
            Width = Math.Max(MinWidth, _note.DesktopWidth);
            Height = Math.Max(MinHeight, _note.DesktopHeight);

            if (_note.HasDesktopBounds)
            {
                Point clamped = ScreenHelper.ClampToVirtualScreen(_note.DesktopLeft, _note.DesktopTop, Width, Height);
                Left = clamped.X;
                Top = clamped.Y;
            }
            else
            {
                // 首次钉到桌面时，阶梯错开摆放在屏幕右上侧舒适区域
                int pinnedIndex = _app.GetOpenDesktopStickyCount();
                Rect work = SystemParameters.WorkArea;
                Left = Math.Max(work.Left + 30, work.Right - Width - 96 - (pinnedIndex % 4) * 32);
                Top = Math.Max(work.Top + 36, work.Top + 70 + (pinnedIndex % 5) * 42);
                _note.DesktopLeft = Left;
                _note.DesktopTop = Top;
                _note.DesktopWidth = Width;
                _note.DesktopHeight = Height;
                _note.HasDesktopBounds = true;
            }

            Topmost = _note.DesktopTopmost;
            StickyCardBorder.Opacity = _note.DesktopOpacity;
        }

        public void ApplyLockAndClickThroughState()
        {
            bool locked = _note.DesktopLocked;
            bool clickThrough = _note.DesktopClickThrough;

            StickyRichBox.IsReadOnly = locked || clickThrough;
            StickyRichBox.IsReadOnlyCaretVisible = false;
            StickyChrome.ResizeBorderThickness = (locked || clickThrough) ? new Thickness(0) : new Thickness(14);

            LockedIndicatorBtn.Visibility = (locked || clickThrough) ? Visibility.Visible : Visibility.Collapsed;
            LockedIndicatorBtn.Content = clickThrough ? "👻" : "🔒";
            QuickAddTodoBtn.Visibility = (locked || clickThrough) ? Visibility.Collapsed : Visibility.Visible;

            if (clickThrough)
                HoverToolbarPanel.Visibility = Visibility.Collapsed;

            Win32WindowHelper.SetWindowClickThrough(this, clickThrough);
        }

        /// <summary>
        /// 从主面板或主题/字体更新时同步刷新桌面待办贴内容与样式
        /// </summary>
        public void RefreshFromNoteModel()
        {
            if (IsKeyboardFocusWithin && _saveDebounceTimer.IsEnabled)
                return; // 自身正在输入中时不反向覆盖光标

            Topmost = _note.DesktopTopmost;
            StickyCardBorder.Opacity = _note.DesktopOpacity;
            ApplyTypographyAndContent();
            ApplyLockAndClickThroughState();
        }

        public void FocusEditorEnd()
        {
            Activate();
            StickyRichBox.Focus();
            if (StickyRichBox.Document != null)
                StickyRichBox.CaretPosition = StickyRichBox.Document.ContentEnd;
        }

        private void ApplyTypographyAndContent()
        {
            TopAccentBar.Background = _note.AccentBrush;
            StickyTitleText.Text = _note.DisplayTitle;

            string fam = string.IsNullOrWhiteSpace(_app.Manager.Settings.EditorFontFamily)
                ? "STXihei, DengXian, Microsoft YaHei"
                : _app.Manager.Settings.EditorFontFamily;
            try
            {
                FontFamily ff = new FontFamily(fam);
                StickyTitleText.FontFamily = ff;
                StickyRichBox.FontFamily = ff;
            }
            catch { }

            double fs = StickyFontSize;
            StickyRichBox.FontSize = fs;

            double vScroll = StickyRichBox.VerticalOffset;
            _suppressTextEvents = true;
            try
            {
                RichNoteHelper.LoadIntoRichTextBox(
                    StickyRichBox,
                    _note.Content,
                    _note.Marks,
                    _note.LineBlocks,
                    fs,
                    StickyLineSpacingMult,
                    IsDarkTheme);
            }
            finally
            {
                _suppressTextEvents = false;
            }
            StickyRichBox.ScrollToVerticalOffset(vScroll);

            UpdateBadgesAndPlaceholder();
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (StickyMarkerOverlay != null)
                    StickyMarkerOverlay.InvalidateVisual();
            }), DispatcherPriority.Render);
        }

        private void UpdateBadgesAndPlaceholder()
        {
            StickyTitleText.Text = _note.DisplayTitle;

            bool hasBlocks = _note.LineBlocks != null && _note.LineBlocks.Count > 0;
            StickyEmptyPlaceholder.Visibility = (string.IsNullOrEmpty(_note.Content) && !hasBlocks)
                ? Visibility.Visible
                : Visibility.Collapsed;

            // 统计待办完成进度 (✓ done/total)
            int totalTodos = 0;
            int doneTodos = 0;
            if (_note.LineBlocks != null)
            {
                foreach (var b in _note.LineBlocks)
                {
                    if (b == null) continue;
                    string k = BlockKinds.Normalize(b.Kind);
                    if (k == BlockKinds.Todo) totalTodos++;
                    else if (k == BlockKinds.TodoDone) { totalTodos++; doneTodos++; }
                }
            }

            if (totalTodos > 0)
            {
                TodoProgressText.Text = string.Format("✓ {0}/{1}", doneTodos, totalTodos);
                TodoProgressPill.Visibility = Visibility.Visible;
            }
            else
            {
                TodoProgressPill.Visibility = Visibility.Collapsed;
            }

            if (_note.HasActiveReminder)
            {
                ReminderPillText.Text = _note.ReminderBadgeText;
                ReminderBadgePill.Visibility = Visibility.Visible;
            }
            else
            {
                ReminderBadgePill.Visibility = Visibility.Collapsed;
            }
        }

        /// <summary>
        /// 到点触发醒目提醒动画与顶部横幅
        /// </summary>
        public void TriggerDueAlert()
        {
            // 如果之前开启了鼠标穿透，提醒触发时临时解除穿透方便用户点击「知道了 / +10分」
            if (_note.DesktopClickThrough)
            {
                _note.DesktopClickThrough = false;
                ApplyLockAndClickThroughState();
            }

            StickyCardBorder.Opacity = 1.0;
            DueAlertBanner.Visibility = Visibility.Visible;
            StickyCardBorder.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#F59E0B"));
            StickyCardBorder.BorderThickness = new Thickness(2.2);

            Win32WindowHelper.ForceBringToFront(this, _note.DesktopTopmost);

            try { SystemSounds.Asterisk.Play(); } catch { }

            // 柔和左右轻晃提示动画
            DoubleAnimationUsingKeyFrames shake = new DoubleAnimationUsingKeyFrames
            {
                Duration = new Duration(TimeSpan.FromMilliseconds(520))
            };
            shake.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromPercent(0.0)));
            shake.KeyFrames.Add(new LinearDoubleKeyFrame(-8, KeyTime.FromPercent(0.15)));
            shake.KeyFrames.Add(new LinearDoubleKeyFrame(8, KeyTime.FromPercent(0.32)));
            shake.KeyFrames.Add(new LinearDoubleKeyFrame(-6, KeyTime.FromPercent(0.50)));
            shake.KeyFrames.Add(new LinearDoubleKeyFrame(6, KeyTime.FromPercent(0.68)));
            shake.KeyFrames.Add(new LinearDoubleKeyFrame(-3, KeyTime.FromPercent(0.84)));
            shake.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromPercent(1.0)));
            AlertShakeTransform.BeginAnimation(TranslateTransform.XProperty, shake);

            UpdateBadgesAndPlaceholder();
        }

        private void DismissAlertBannerVisual()
        {
            DueAlertBanner.Visibility = Visibility.Collapsed;
            StickyCardBorder.SetResourceReference(Border.BorderBrushProperty, "GlassOuterRimBrush");
            StickyCardBorder.BorderThickness = new Thickness(1.3);
            StickyCardBorder.Opacity = _note.DesktopOpacity;
        }

        private void SnoozeAlertBtn_Click(object sender, RoutedEventArgs e)
        {
            DismissAlertBannerVisual();
            _app.Reminders.SetReminder(_note, DateTime.Now.AddMinutes(10));
            UpdateBadgesAndPlaceholder();
        }

        private void DismissAlertBtn_Click(object sender, RoutedEventArgs e)
        {
            DismissAlertBannerVisual();
            _app.Reminders.AcknowledgeReminder(_note);
            UpdateBadgesAndPlaceholder();
        }

        private void Window_MouseEnter(object sender, MouseEventArgs e)
        {
            if (!_note.DesktopClickThrough)
            {
                HoverToolbarPanel.Visibility = Visibility.Visible;
            }
        }

        private void Window_MouseLeave(object sender, MouseEventArgs e)
        {
            if (!_isSubMenuOpen && !CustomReminderPopup.IsOpen)
            {
                HoverToolbarPanel.Visibility = Visibility.Collapsed;
            }
        }

        private void Window_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            // 按住 Alt + 鼠标滚轮：实时无级调节这张桌面待办贴的透明度
            if ((Keyboard.Modifiers & ModifierKeys.Alt) == ModifierKeys.Alt)
            {
                double step = e.Delta > 0 ? 0.06 : -0.06;
                _note.DesktopOpacity = Math.Max(0.38, Math.Min(1.0, _note.DesktopOpacity + step));
                StickyCardBorder.Opacity = _note.DesktopOpacity;
                _app.Manager.Save();
                e.Handled = true;
            }
        }

        private void StickyHeader_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount == 2)
            {
                _app.ShowEditor(_note);
                e.Handled = true;
                return;
            }

            if (!_note.DesktopLocked && !_note.DesktopClickThrough && e.ButtonState == MouseButtonState.Pressed)
            {
                try { DragMove(); } catch { }
            }
        }

        private void QuickAddTodoBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_note.DesktopLocked || _note.DesktopClickThrough)
                return;

            FlowDocument doc = StickyRichBox.Document;
            if (doc == null) return;

            Paragraph lastPara = doc.Blocks.LastBlock as Paragraph;
            bool lastIsEmpty = lastPara != null && string.IsNullOrEmpty(new TextRange(lastPara.ContentStart, lastPara.ContentEnd).Text);

            _suppressTextEvents = true;
            Paragraph targetPara;
            try
            {
                if (lastPara != null && lastIsEmpty)
                {
                    targetPara = lastPara;
                }
                else
                {
                    targetPara = new Paragraph();
                    doc.Blocks.Add(targetPara);
                }
                RichNoteHelper.SetBlockKind(targetPara, BlockKinds.Todo);
                RichNoteHelper.RefreshAllParagraphVisuals(doc, StickyFontSize, StickyLineSpacingMult, IsDarkTheme);
            }
            finally
            {
                _suppressTextEvents = false;
            }

            StickyRichBox.CaretPosition = targetPara.ContentEnd;
            StickyRichBox.Focus();
            SyncBackToModelAndNotify();
            StickyMarkerOverlay.InvalidateVisual();
        }

        private void ReminderBadgePill_Click(object sender, MouseButtonEventArgs e)
        {
            OpenReminderMenu(ReminderBadgePill);
            e.Handled = true;
        }

        private void ReminderBtn_Click(object sender, RoutedEventArgs e)
        {
            OpenReminderMenu(ReminderBtn);
        }

        private void OpenReminderMenu(UIElement placementTarget)
        {
            ContextMenu menu = _app.BuildReminderContextMenu(_note, () =>
            {
                CustomReminderErrorText.Visibility = Visibility.Collapsed;
                CustomReminderInputBox.Text = DateTime.Now.AddMinutes(30).ToString("HH:mm");
                CustomReminderPopup.IsOpen = true;
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    CustomReminderInputBox.Focus();
                    CustomReminderInputBox.SelectAll();
                }), DispatcherPriority.Input);
            });

            _isSubMenuOpen = true;
            menu.Closed += (s, args) =>
            {
                _isSubMenuOpen = false;
                UpdateBadgesAndPlaceholder();
                if (!IsMouseOver)
                    HoverToolbarPanel.Visibility = Visibility.Collapsed;
            };
            menu.PlacementTarget = placementTarget;
            menu.IsOpen = true;
        }

        private void CustomReminderInputBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Return)
            {
                ConfirmCustomReminderBtn_Click(sender, e);
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                CustomReminderPopup.IsOpen = false;
                e.Handled = true;
            }
        }

        private void ConfirmCustomReminderBtn_Click(object sender, RoutedEventArgs e)
        {
            DateTime targetLocal;
            string err;
            if (!ReminderService.TryParseUserReminderInput(CustomReminderInputBox.Text, out targetLocal, out err))
            {
                CustomReminderErrorText.Text = err;
                CustomReminderErrorText.Visibility = Visibility.Visible;
                return;
            }

            DismissAlertBannerVisual();
            _app.Reminders.SetReminder(_note, targetLocal);
            CustomReminderPopup.IsOpen = false;
            UpdateBadgesAndPlaceholder();
        }

        private void OpacityBtn_Click(object sender, RoutedEventArgs e)
        {
            double cur = _note.DesktopOpacity;
            double next;
            if (cur > 0.90) next = 0.80;
            else if (cur > 0.74) next = 0.65;
            else if (cur > 0.58) next = 0.50;
            else next = 0.96;

            _note.DesktopOpacity = next;
            StickyCardBorder.Opacity = next;
            _app.Manager.Save();
        }

        private void UnlockPositionBtn_Click(object sender, RoutedEventArgs e)
        {
            _note.DesktopLocked = false;
            _note.DesktopClickThrough = false;
            ApplyLockAndClickThroughState();
            _app.Manager.Save();
        }

        private void LockMenuBtn_Click(object sender, RoutedEventArgs e)
        {
            ContextMenu menu = new ContextMenu();

            MenuItem lockPosItem = new MenuItem
            {
                Header = (_note.DesktopLocked ? "✓ " : "    ") + "🔒 锁定位置与文字（防误拖，仍可点击打勾待办）"
            };
            lockPosItem.Click += (s, args) =>
            {
                _note.DesktopLocked = !_note.DesktopLocked;
                if (_note.DesktopLocked) _note.DesktopClickThrough = false;
                ApplyLockAndClickThroughState();
                _app.Manager.Save();
            };
            menu.Items.Add(lockPosItem);

            MenuItem topItem = new MenuItem
            {
                Header = (_note.DesktopTopmost ? "✓ " : "    ") + "📌 保持悬浮在所有窗口最上层"
            };
            topItem.Click += (s, args) =>
            {
                _note.DesktopTopmost = !_note.DesktopTopmost;
                Topmost = _note.DesktopTopmost;
                _app.Manager.Save();
            };
            menu.Items.Add(topItem);

            menu.Items.Add(new Separator());

            MenuItem ghostItem = new MenuItem
            {
                Header = "    👻 开启完全鼠标穿透（水印模式，在悬浮图标右键解除）"
            };
            ghostItem.Click += (s, args) =>
            {
                _note.DesktopClickThrough = true;
                _note.DesktopLocked = true;
                if (_note.DesktopOpacity > 0.85)
                {
                    _note.DesktopOpacity = 0.76;
                    StickyCardBorder.Opacity = 0.76;
                }
                ApplyLockAndClickThroughState();
                _app.Manager.Save();
            };
            menu.Items.Add(ghostItem);

            _isSubMenuOpen = true;
            menu.Closed += (s, args) =>
            {
                _isSubMenuOpen = false;
                if (!IsMouseOver)
                    HoverToolbarPanel.Visibility = Visibility.Collapsed;
            };
            menu.PlacementTarget = LockMenuBtn;
            menu.IsOpen = true;
        }

        private void OpenInMainBtn_Click(object sender, RoutedEventArgs e)
        {
            FlushSaveImmediately();
            _app.ShowEditor(_note);
        }

        private void UnpinFromDesktopBtn_Click(object sender, RoutedEventArgs e)
        {
            FlushSaveImmediately();
            _app.SetNoteDesktopPinned(_note, false);
        }

        private void StickyRichBox_ScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            if (StickyMarkerOverlay != null)
                StickyMarkerOverlay.InvalidateVisual();
        }

        private void StickyRichBox_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            // 即使在「🔒 锁定位置与文字」模式下，也允许直接点击复选框打勾完成待办！
            Point pt = e.GetPosition(StickyMarkerOverlay);
            Paragraph hitTodo = StickyMarkerOverlay.HitTestTodoCheckbox(pt);
            if (hitTodo != null)
            {
                string cur = RichNoteHelper.GetBlockKind(hitTodo);
                RichNoteHelper.SetBlockKind(hitTodo, cur == BlockKinds.TodoDone ? BlockKinds.Todo : BlockKinds.TodoDone);
                _suppressTextEvents = true;
                try
                {
                    RichNoteHelper.RefreshAllParagraphVisuals(StickyRichBox.Document, StickyFontSize, StickyLineSpacingMult, IsDarkTheme);
                }
                finally
                {
                    _suppressTextEvents = false;
                }
                StickyMarkerOverlay.InvalidateVisual();
                SyncBackToModelAndNotify();
                e.Handled = true;
                return;
            }

            // 锁定时点击正文空白处不弹输入光标，直接允许无感观察
            if (_note.DesktopLocked)
            {
                e.Handled = true;
            }
        }

        private void StickyRichBox_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (_note.DesktopLocked || _note.DesktopClickThrough || StickyRichBox.Document == null || StickyRichBox.CaretPosition == null)
                return;

            Paragraph p = StickyRichBox.CaretPosition.Paragraph;
            ModifierKeys mods = Keyboard.Modifiers;

            if (mods == ModifierKeys.Control && e.Key == Key.D)
            {
                if (p != null)
                {
                    string cur = RichNoteHelper.GetBlockKind(p);
                    RichNoteHelper.SetBlockKind(p, cur == BlockKinds.Todo ? BlockKinds.TodoDone : (cur == BlockKinds.TodoDone ? BlockKinds.Body : BlockKinds.Todo));
                    RichNoteHelper.RefreshAllParagraphVisuals(StickyRichBox.Document, StickyFontSize, StickyLineSpacingMult, IsDarkTheme);
                    StickyMarkerOverlay.InvalidateVisual();
                    SyncBackToModelAndNotify();
                }
                e.Handled = true;
                return;
            }

            // 行首 [] / - / 1. / # + 空格自动转换
            if (e.Key == Key.Space && mods == ModifierKeys.None && StickyRichBox.Selection.IsEmpty && p != null &&
                RichNoteHelper.GetBlockKind(p) == BlockKinds.Body)
            {
                string prefix = new TextRange(p.ContentStart, StickyRichBox.CaretPosition).Text ?? "";
                string matched = null;
                if (prefix == "[]" || prefix == "[ ]") matched = BlockKinds.Todo;
                else if (prefix == "-" || prefix == "*") matched = BlockKinds.Bullet;
                else if (prefix == "1.") matched = BlockKinds.Numbered;
                else if (prefix == "#") matched = BlockKinds.H1;
                else if (prefix == "##") matched = BlockKinds.H2;
                else if (prefix == "###") matched = BlockKinds.H3;

                if (matched != null)
                {
                    _suppressTextEvents = true;
                    try
                    {
                        new TextRange(p.ContentStart, StickyRichBox.CaretPosition).Text = "";
                        RichNoteHelper.SetBlockKind(p, matched);
                        RichNoteHelper.RefreshAllParagraphVisuals(StickyRichBox.Document, StickyFontSize, StickyLineSpacingMult, IsDarkTheme);
                    }
                    finally
                    {
                        _suppressTextEvents = false;
                    }
                    StickyMarkerOverlay.InvalidateVisual();
                    SyncBackToModelAndNotify();
                    e.Handled = true;
                    return;
                }
            }

            // 待办/列表回车自动续接下一条
            if (e.Key == Key.Return && mods == ModifierKeys.None && StickyRichBox.Selection.IsEmpty && p != null)
            {
                string kind = RichNoteHelper.GetBlockKind(p);
                int indent = RichNoteHelper.GetBlockIndent(p);
                string txt = new TextRange(p.ContentStart, p.ContentEnd).Text ?? "";

                if (BlockKinds.IsListLike(kind) && string.IsNullOrEmpty(txt))
                {
                    RichNoteHelper.SetBlockKind(p, BlockKinds.Body);
                    RichNoteHelper.SetBlockIndent(p, 0);
                    RichNoteHelper.RefreshAllParagraphVisuals(StickyRichBox.Document, StickyFontSize, StickyLineSpacingMult, IsDarkTheme);
                    StickyMarkerOverlay.InvalidateVisual();
                    SyncBackToModelAndNotify();
                    e.Handled = true;
                    return;
                }

                if (BlockKinds.IsListLike(kind))
                {
                    string nextKind = kind == BlockKinds.TodoDone ? BlockKinds.Todo : kind;
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        Paragraph newP = StickyRichBox.CaretPosition != null ? StickyRichBox.CaretPosition.Paragraph : null;
                        if (newP != null && newP != p)
                        {
                            RichNoteHelper.SetBlockKind(newP, nextKind);
                            RichNoteHelper.SetBlockIndent(newP, indent);
                            RichNoteHelper.RefreshAllParagraphVisuals(StickyRichBox.Document, StickyFontSize, StickyLineSpacingMult, IsDarkTheme);
                        }
                        StickyMarkerOverlay.InvalidateVisual();
                        SyncBackToModelAndNotify();
                    }), DispatcherPriority.Input);
                }
            }
        }

        private void StickyRichBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_suppressTextEvents)
                return;

            SyncBackToModelAndNotify();
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (StickyMarkerOverlay != null)
                    StickyMarkerOverlay.InvalidateVisual();
            }), DispatcherPriority.Render);
        }

        private void SyncBackToModelAndNotify()
        {
            string plain;
            List<TextMarkSpan> marks;
            List<ParagraphBlockMeta> blocks;
            RichNoteHelper.ExtractFromRichTextBox(StickyRichBox, out plain, out marks, out blocks);

            _note.Content = plain;
            _note.Marks = marks;
            _note.LineBlocks = blocks;
            _note.Touch();

            UpdateBadgesAndPlaceholder();

            // 如果主面板当前也正打开着同一条便签，实时同步刷新主面板显示
            if (_app.EditorWindow != null && _app.EditorWindow.IsVisible)
            {
                _app.EditorWindow.RefreshIfDisplayingNote(_note);
            }

            _saveDebounceTimer.Stop();
            _saveDebounceTimer.Start();
        }

        private void SaveDebounceTimer_Tick(object sender, EventArgs e)
        {
            FlushSaveImmediately();
        }

        public void FlushSaveImmediately()
        {
            _saveDebounceTimer.Stop();
            _app.Manager.Save();
            _app.Manager.NotifyContentUpdated();
        }

        private void Window_BoundsChanged(object sender, EventArgs e)
        {
            if (!_isReadyForBoundsSave || !IsVisible || WindowState != WindowState.Normal)
                return;

            _note.DesktopLeft = Left;
            _note.DesktopTop = Top;
            _note.DesktopWidth = Width;
            _note.DesktopHeight = Height;
            _note.HasDesktopBounds = true;
            _saveDebounceTimer.Stop();
            _saveDebounceTimer.Start();
        }

        private void Window_StateChanged(object sender, EventArgs e)
        {
            // 防止 Win+D 显示桌面或系统快捷键将桌面常驻待办贴最小化消失
            if (WindowState == WindowState.Minimized)
            {
                WindowState = WindowState.Normal;
            }
        }

        private void Window_Closing(object sender, CancelEventArgs e)
        {
            if (!Application.Current.Dispatcher.HasShutdownStarted && _note.IsDesktopPinned)
            {
                // 用户对桌面贴按 Alt+F4 时仅将其从桌面取下，不销毁主程序也不丢失便签数据
                e.Cancel = true;
                UnpinFromDesktopBtn_Click(sender, new RoutedEventArgs());
            }
        }
    }
}
