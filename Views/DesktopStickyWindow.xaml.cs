using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Media;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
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
        private readonly NoteUndoHistory _undoHistory = new NoteUndoHistory();

        private bool _suppressTextEvents;
        private bool _isRestoringHistory;
        private bool _isImeComposing;
        private bool _isReadyForBoundsSave;
        private bool _isSubMenuOpen;
        private bool _pendingMainEditorSync;

        private string _lastUsedBgId = "yellow";
        private Paragraph _hoveredParagraph;
        private Paragraph _activeHandleParagraph;
        private bool _openedBlockMenuFromHandle;

        private bool _titlePointerDown;
        private Point _titlePointerAnchor;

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

            CommandManager.AddPreviewCanExecuteHandler(StickyRichBox, OnPreviewPasteCanExecute);
            CommandManager.AddPreviewExecutedHandler(StickyRichBox, OnPreviewPasteExecuted);

            TextCompositionManager.AddPreviewTextInputStartHandler(StickyRichBox, (s, e) => _isImeComposing = true);
            TextCompositionManager.AddPreviewTextInputUpdateHandler(StickyRichBox, (s, e) => _isImeComposing = true);
            TextCompositionManager.AddPreviewTextInputHandler(StickyRichBox, (s, e) =>
            {
                _isImeComposing = false;
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (!_suppressTextEvents && !_isRestoringHistory)
                        RecordUndoSnapshot(false);
                }), DispatcherPriority.Input);
            });

            _saveDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
            _saveDebounceTimer.Tick += SaveDebounceTimer_Tick;

            BuildFloatingMarkerDots();
            ApplyInitialBoundsAndFlags();
            ApplyTypographyAndContent();
            _undoHistory.EnsureInitialized(CaptureRichSnapshot());

            StickyBlockFormatPopup.Closed += (s, e) => CheckHideHoverToolbarOnLeave();
            StickySelectionMarkerPopup.Closed += (s, e) => CheckHideHoverToolbarOnLeave();
            CustomReminderPopup.Closed += (s, e) => CheckHideHoverToolbarOnLeave();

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

        private bool IsAnyOverlayOpen
        {
            get
            {
                return _isSubMenuOpen ||
                       CustomReminderPopup.IsOpen ||
                       StickyBlockFormatPopup.IsOpen ||
                       StickySelectionMarkerPopup.IsOpen ||
                       StickyTitleEditBorder.Visibility == Visibility.Visible;
            }
        }

        private void CheckHideHoverToolbarOnLeave()
        {
            if (!IsMouseOver && !IsAnyOverlayOpen)
            {
                HoverToolbarPanel.Visibility = Visibility.Collapsed;
            }
        }

        private void BuildFloatingMarkerDots()
        {
            StickyFloatingBgDotsPanel.Children.Clear();
            foreach (MarkerPaletteEntry entry in RichNoteHelper.BgHighlighters)
            {
                MarkerPaletteEntry captured = entry;
                Border dotBtn = new Border
                {
                    Width = 18,
                    Height = 18,
                    CornerRadius = new CornerRadius(9),
                    Margin = new Thickness(2, 0, 2, 0),
                    Background = RichNoteHelper.GetSwatchBrush(captured.SwatchHex),
                    BorderBrush = new SolidColorBrush(Color.FromArgb(90, 255, 255, 255)),
                    BorderThickness = new Thickness(1.1),
                    Cursor = Cursors.Hand,
                    Focusable = false,
                    ToolTip = captured.Name + "高亮"
                };
                dotBtn.MouseLeftButtonDown += (s, e) =>
                {
                    e.Handled = true;
                    ApplyHighlightBgToSelection(captured.Id);
                };
                StickyFloatingBgDotsPanel.Children.Add(dotBtn);
            }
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

            if (locked || clickThrough)
            {
                CancelTitleInlineEdit();
                StickyBlockFormatPopup.IsOpen = false;
                StickySelectionMarkerPopup.IsOpen = false;
                StickyGutterHandleBtn.Visibility = Visibility.Collapsed;
            }

            StickyRichBox.IsReadOnly = locked || clickThrough;
            StickyRichBox.IsReadOnlyCaretVisible = false;
            StickyChrome.ResizeBorderThickness = (locked || clickThrough) ? new Thickness(0) : new Thickness(14);

            LockedIndicatorBtn.Visibility = (locked || clickThrough) ? Visibility.Visible : Visibility.Collapsed;
            LockedIndicatorBtn.Content = clickThrough ? "👻" : "🔒";
            EditToolsGroup.Visibility = (locked || clickThrough) ? Visibility.Collapsed : Visibility.Visible;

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
                return;

            Topmost = _note.DesktopTopmost;
            StickyCardBorder.Opacity = _note.DesktopOpacity;
            ApplyTypographyAndContent();
            ApplyLockAndClickThroughState();
            _undoHistory.PushTypingStep(CaptureRichSnapshot());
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
                StickyTitleEditBox.FontFamily = ff;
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

        private void RefreshBlockVisualsAndOverlay()
        {
            if (StickyRichBox == null || StickyRichBox.Document == null)
                return;

            _suppressTextEvents = true;
            try
            {
                RichNoteHelper.RefreshAllParagraphVisuals(
                    StickyRichBox.Document,
                    StickyFontSize,
                    StickyLineSpacingMult,
                    IsDarkTheme);
            }
            finally
            {
                _suppressTextEvents = false;
            }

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

        #region Undo / Redo History

        private NoteUndoSnapshot CaptureRichSnapshot()
        {
            string plain;
            List<TextMarkSpan> marks;
            List<ParagraphBlockMeta> lineBlocks;
            RichNoteHelper.ExtractFromRichTextBox(StickyRichBox, out plain, out marks, out lineBlocks);

            int sLine, sCol, eLine, eCol;
            RichNoteHelper.GetSelectionCoords(StickyRichBox, out sLine, out sCol, out eLine, out eCol);

            return new NoteUndoSnapshot
            {
                Content = plain,
                Marks = marks,
                LineBlocks = lineBlocks,
                StartLine = sLine,
                StartCol = sCol,
                EndLine = eLine,
                EndCol = eCol,
                ScrollOffset = StickyRichBox.VerticalOffset,
                TimestampUtc = DateTime.UtcNow
            };
        }

        private void PrepareUndoBeforeCommand()
        {
            int sLine, sCol, eLine, eCol;
            RichNoteHelper.GetSelectionCoords(StickyRichBox, out sLine, out sCol, out eLine, out eCol);
            _undoHistory.SealTopStep();
            _undoHistory.UpdateTopCaret(sLine, sCol, eLine, eCol, StickyRichBox.VerticalOffset);
        }

        private void RecordUndoSnapshot(bool explicitCommand)
        {
            if (_isRestoringHistory)
                return;

            NoteUndoSnapshot snap = CaptureRichSnapshot();
            if (explicitCommand)
                _undoHistory.PushExplicitStep(snap);
            else
                _undoHistory.PushTypingStep(snap);
        }

        private void PerformUndo()
        {
            if (!_undoHistory.CanUndo)
                return;

            NoteUndoSnapshot target = _undoHistory.Undo();
            if (target != null)
                ApplyUndoRedoSnapshot(target);
        }

        private void PerformRedo()
        {
            if (!_undoHistory.CanRedo)
                return;

            NoteUndoSnapshot target = _undoHistory.Redo();
            if (target != null)
                ApplyUndoRedoSnapshot(target);
        }

        private void ApplyUndoRedoSnapshot(NoteUndoSnapshot snap)
        {
            if (snap == null) return;

            StickySelectionMarkerPopup.IsOpen = false;
            StickyBlockFormatPopup.IsOpen = false;
            _isImeComposing = false;
            _isRestoringHistory = true;
            _suppressTextEvents = true;
            try
            {
                _note.Content = snap.Content ?? string.Empty;
                _note.Marks = snap.Marks != null
                    ? snap.Marks.Select(m => m.Clone()).ToList()
                    : new List<TextMarkSpan>();
                _note.LineBlocks = snap.LineBlocks != null
                    ? snap.LineBlocks.Select(b => b.Clone()).ToList()
                    : new List<ParagraphBlockMeta>();
                _note.Touch();

                RichNoteHelper.LoadIntoRichTextBox(
                    StickyRichBox,
                    _note.Content,
                    _note.Marks,
                    _note.LineBlocks,
                    StickyFontSize,
                    StickyLineSpacingMult,
                    IsDarkTheme);

                RichNoteHelper.RestoreSelectionCoords(
                    StickyRichBox,
                    snap.StartLine,
                    snap.StartCol,
                    snap.EndLine,
                    snap.EndCol);
                StickyRichBox.ScrollToVerticalOffset(snap.ScrollOffset);
            }
            finally
            {
                _suppressTextEvents = false;
                _isRestoringHistory = false;
            }

            UpdateBadgesAndPlaceholder();
            NotifyMainEditorAndScheduleSave();
            StickyRichBox.Focus();
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (StickyMarkerOverlay != null)
                    StickyMarkerOverlay.InvalidateVisual();
            }), DispatcherPriority.Render);
        }

        private void CtxUndo_Click(object sender, RoutedEventArgs e)
        {
            PerformUndo();
        }

        private void CtxRedo_Click(object sender, RoutedEventArgs e)
        {
            PerformRedo();
        }

        #endregion

        #region Inline Title Editing & Card Accent Color

        private void StickyTitleText_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount == 2)
            {
                _titlePointerDown = false;
                _app.ShowEditor(_note);
                e.Handled = true;
                return;
            }

            if (_note.DesktopLocked || _note.DesktopClickThrough)
                return;

            _titlePointerDown = true;
            _titlePointerAnchor = e.GetPosition(this);
            StickyTitleText.CaptureMouse();
            e.Handled = true;
        }

        private void StickyTitleText_MouseMove(object sender, MouseEventArgs e)
        {
            if (!_titlePointerDown)
                return;

            if (e.LeftButton != MouseButtonState.Pressed)
            {
                _titlePointerDown = false;
                if (StickyTitleText.IsMouseCaptured)
                    StickyTitleText.ReleaseMouseCapture();
                return;
            }

            Vector delta = e.GetPosition(this) - _titlePointerAnchor;
            if (Math.Abs(delta.X) > 4.0 || Math.Abs(delta.Y) > 4.0)
            {
                _titlePointerDown = false;
                if (StickyTitleText.IsMouseCaptured)
                    StickyTitleText.ReleaseMouseCapture();
                try { DragMove(); } catch { }
            }
        }

        private void StickyTitleText_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (!_titlePointerDown)
                return;

            _titlePointerDown = false;
            if (StickyTitleText.IsMouseCaptured)
                StickyTitleText.ReleaseMouseCapture();

            BeginTitleInlineEdit();
            e.Handled = true;
        }

        private void EditTitleMenuItem_Click(object sender, RoutedEventArgs e)
        {
            BeginTitleInlineEdit();
        }

        private void BeginTitleInlineEdit()
        {
            if (_note.DesktopLocked || _note.DesktopClickThrough)
                return;

            StickyTitleEditBox.Text = _note.Title ?? string.Empty;
            StickyTitleText.Visibility = Visibility.Collapsed;
            StickyTitleEditBorder.Visibility = Visibility.Visible;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                StickyTitleEditBox.Focus();
                StickyTitleEditBox.SelectAll();
            }), DispatcherPriority.Input);
        }

        private void CommitTitleInlineEdit()
        {
            if (StickyTitleEditBorder.Visibility != Visibility.Visible)
                return;

            string nextTitle = (StickyTitleEditBox.Text ?? string.Empty).Trim();
            StickyTitleEditBorder.Visibility = Visibility.Collapsed;
            StickyTitleText.Visibility = Visibility.Visible;

            if (!string.Equals(_note.Title ?? string.Empty, nextTitle, StringComparison.Ordinal))
            {
                _note.Title = nextTitle;
                _note.Touch();
                UpdateBadgesAndPlaceholder();
                NotifyMainEditorAndScheduleSave();
            }
        }

        private void CancelTitleInlineEdit()
        {
            StickyTitleEditBorder.Visibility = Visibility.Collapsed;
            StickyTitleText.Visibility = Visibility.Visible;
        }

        private void StickyTitleEditBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Return)
            {
                CommitTitleInlineEdit();
                StickyRichBox.Focus();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                CancelTitleInlineEdit();
                StickyRichBox.Focus();
                e.Handled = true;
            }
        }

        private void StickyTitleEditBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            CommitTitleInlineEdit();
            CheckHideHoverToolbarOnLeave();
        }

        private void ColorTagMenuBtn_Click(object sender, RoutedEventArgs e)
        {
            ContextMenu menu = new ContextMenu();
            PopulateColorTagItems(menu.Items);
            _isSubMenuOpen = true;
            menu.Closed += (s, args) =>
            {
                _isSubMenuOpen = false;
                CheckHideHoverToolbarOnLeave();
            };
            menu.PlacementTarget = ColorTagMenuBtn;
            menu.IsOpen = true;
        }

        private void PopulateColorTagItems(ItemCollection items)
        {
            items.Clear();
            foreach (ColorTagOption opt in NoteManager.ColorTags)
            {
                ColorTagOption captured = opt;
                bool active = string.Equals(_note.AccentHex, captured.Hex, StringComparison.OrdinalIgnoreCase);

                StackPanel row = new StackPanel { Orientation = Orientation.Horizontal };
                Ellipse dot = new Ellipse
                {
                    Width = 11,
                    Height = 11,
                    Fill = RichNoteHelper.GetSwatchBrush(captured.Hex),
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 8, 0)
                };
                TextBlock label = new TextBlock
                {
                    Text = captured.Name + (active ? "  ✓" : ""),
                    VerticalAlignment = VerticalAlignment.Center
                };
                row.Children.Add(dot);
                row.Children.Add(label);

                MenuItem mi = new MenuItem { Header = row };
                mi.Click += (s, e) =>
                {
                    _note.AccentHex = captured.Hex;
                    _note.Touch();
                    TopAccentBar.Background = _note.AccentBrush;
                    NotifyMainEditorAndScheduleSave();
                };
                items.Add(mi);
            }
        }

        #endregion

        #region Feishu-Style Block Formatting (H1~H3 / Lists / Todo / Code / Quote)

        private void StickyBodyContainer_MouseMove(object sender, MouseEventArgs e)
        {
            if (_note.DesktopLocked || _note.DesktopClickThrough || StickyBlockFormatPopup.IsOpen)
                return;

            Point pt = e.GetPosition(StickyMarkerOverlay);
            if (pt.X < 0 || pt.Y < 0 || pt.Y > StickyMarkerOverlay.ActualHeight)
                return;

            Rect startRect;
            Paragraph p = StickyMarkerOverlay.FindParagraphAtY(pt.Y, out startRect);
            if (p != null && !startRect.IsEmpty)
            {
                _hoveredParagraph = p;
                double btnTop = Math.Max(4.0, startRect.Top + (startRect.Height - 20.0) * 0.5);
                Canvas.SetTop(StickyGutterHandleBtn, btnTop);
                if (StickyGutterHandleBtn.Visibility != Visibility.Visible)
                    StickyGutterHandleBtn.Visibility = Visibility.Visible;
            }
            else if (!StickyGutterHandleBtn.IsMouseOver)
            {
                StickyGutterHandleBtn.Visibility = Visibility.Collapsed;
            }
        }

        private void StickyBodyContainer_MouseLeave(object sender, MouseEventArgs e)
        {
            if (!StickyBlockFormatPopup.IsOpen)
            {
                StickyGutterHandleBtn.Visibility = Visibility.Collapsed;
            }
        }

        private void StickyGutterHandleBtn_Click(object sender, RoutedEventArgs e)
        {
            _activeHandleParagraph = _hoveredParagraph ?? (StickyRichBox.CaretPosition != null ? StickyRichBox.CaretPosition.Paragraph : null);
            _openedBlockMenuFromHandle = true;
            StickyBlockFormatPopup.PlacementTarget = StickyGutterHandleBtn;
            StickyBlockFormatPopup.Placement = PlacementMode.Bottom;
            StickyBlockFormatPopup.HorizontalOffset = -2;
            StickyBlockFormatPopup.VerticalOffset = 4;
            StickyBlockFormatPopup.IsOpen = !StickyBlockFormatPopup.IsOpen;
        }

        private void ToolbarBlockFormatBtn_Click(object sender, RoutedEventArgs e)
        {
            _activeHandleParagraph = StickyRichBox.CaretPosition != null ? StickyRichBox.CaretPosition.Paragraph : null;
            _openedBlockMenuFromHandle = false;
            StickyBlockFormatPopup.PlacementTarget = ToolbarBlockFormatBtn;
            StickyBlockFormatPopup.Placement = PlacementMode.Bottom;
            StickyBlockFormatPopup.HorizontalOffset = -4;
            StickyBlockFormatPopup.VerticalOffset = 4;
            StickyBlockFormatPopup.IsOpen = !StickyBlockFormatPopup.IsOpen;
        }

        private List<Paragraph> GetTargetParagraphsForBlockCommand()
        {
            var list = new List<Paragraph>();
            if (StickyRichBox.Document == null)
                return list;

            if (!StickyRichBox.Selection.IsEmpty)
            {
                TextPointer selStart = StickyRichBox.Selection.Start;
                TextPointer selEnd = StickyRichBox.Selection.End;
                foreach (Block b in StickyRichBox.Document.Blocks)
                {
                    Paragraph p = b as Paragraph;
                    if (p == null) continue;
                    if (p.ContentEnd.CompareTo(selStart) >= 0 && p.ContentStart.CompareTo(selEnd) <= 0)
                        list.Add(p);
                }
                if (list.Count > 0)
                    return list;
            }

            if (_openedBlockMenuFromHandle && _activeHandleParagraph != null &&
                StickyRichBox.Document.Blocks.Contains(_activeHandleParagraph))
            {
                list.Add(_activeHandleParagraph);
                return list;
            }

            Paragraph caretPara = StickyRichBox.CaretPosition != null ? StickyRichBox.CaretPosition.Paragraph : null;
            if (caretPara != null)
            {
                list.Add(caretPara);
                return list;
            }

            Paragraph first = StickyRichBox.Document.Blocks.FirstBlock as Paragraph;
            if (first != null)
                list.Add(first);
            return list;
        }

        private void BlockKindTile_Click(object sender, RoutedEventArgs e)
        {
            if (_note.DesktopLocked || _note.DesktopClickThrough)
                return;

            FrameworkElement fe = sender as FrameworkElement;
            string targetKind = BlockKinds.Normalize(fe != null && fe.Tag != null ? fe.Tag.ToString() : BlockKinds.Body);
            List<Paragraph> targets = GetTargetParagraphsForBlockCommand();
            if (targets.Count == 0)
                return;

            bool allAlreadySame = targetKind != BlockKinds.Body &&
                                  targets.All(p => RichNoteHelper.GetBlockKind(p) == targetKind ||
                                                   (targetKind == BlockKinds.Todo && RichNoteHelper.GetBlockKind(p) == BlockKinds.TodoDone));

            PrepareUndoBeforeCommand();
            string nextKind = allAlreadySame ? BlockKinds.Body : targetKind;
            foreach (Paragraph p in targets)
            {
                RichNoteHelper.SetBlockKind(p, nextKind);
                if (nextKind == BlockKinds.Body || BlockKinds.IsHeading(nextKind))
                    RichNoteHelper.SetBlockIndent(p, 0);
            }

            StickyBlockFormatPopup.IsOpen = false;
            _openedBlockMenuFromHandle = false;
            RefreshBlockVisualsAndOverlay();
            SyncBackToModelAndNotify(true);
            StickyRichBox.Focus();
        }

        private void BlockIndentIncrease_Click(object sender, RoutedEventArgs e)
        {
            AdjustTargetParagraphsIndent(1);
        }

        private void BlockIndentDecrease_Click(object sender, RoutedEventArgs e)
        {
            AdjustTargetParagraphsIndent(-1);
        }

        private void AdjustTargetParagraphsIndent(int delta)
        {
            if (_note.DesktopLocked || _note.DesktopClickThrough)
                return;

            List<Paragraph> targets = GetTargetParagraphsForBlockCommand();
            if (targets.Count == 0) return;

            PrepareUndoBeforeCommand();
            foreach (Paragraph p in targets)
            {
                int cur = RichNoteHelper.GetBlockIndent(p);
                RichNoteHelper.SetBlockIndent(p, Math.Max(0, Math.Min(4, cur + delta)));
            }

            RefreshBlockVisualsAndOverlay();
            SyncBackToModelAndNotify(true);
            StickyRichBox.Focus();
        }

        private void ConvertMarkdownBtn_Click(object sender, RoutedEventArgs e)
        {
            StickyBlockFormatPopup.IsOpen = false;
            if (_note.DesktopLocked || _note.DesktopClickThrough)
                return;

            PrepareUndoBeforeCommand();
            SyncBackToModelAndNotify(false);
            int count = RichNoteHelper.ConvertMarkdownSyntaxInNote(_note);
            if (count > 0)
            {
                _note.Touch();
                ApplyTypographyAndContent();
                RecordUndoSnapshot(true);
                NotifyMainEditorAndScheduleSave();
            }
            StickyRichBox.Focus();
        }

        #endregion

        #region Keyword Color Highlighting & Selection Floating Bar

        private void StickyRichBox_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            Dispatcher.BeginInvoke(new Action(UpdateSelectionMarkerPopup), DispatcherPriority.Input);
        }

        private void StickyRichBox_PreviewKeyUp(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.LeftShift || e.Key == Key.RightShift ||
                e.Key == Key.Left || e.Key == Key.Right || e.Key == Key.Up || e.Key == Key.Down)
            {
                UpdateSelectionMarkerPopup();
            }
            else if (StickyRichBox.Selection.IsEmpty && StickySelectionMarkerPopup.IsOpen)
            {
                StickySelectionMarkerPopup.IsOpen = false;
            }
        }

        private void StickyRichBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            if (StickySelectionMarkerPopup.IsOpen && !StickySelectionMarkerPopup.IsMouseOver)
            {
                StickySelectionMarkerPopup.IsOpen = false;
            }
        }

        private void UpdateSelectionMarkerPopup()
        {
            if (_note.DesktopLocked || _note.DesktopClickThrough ||
                StickyRichBox == null || StickyRichBox.Selection == null || StickyRichBox.Selection.IsEmpty)
            {
                StickySelectionMarkerPopup.IsOpen = false;
                return;
            }

            if (string.IsNullOrWhiteSpace(StickyRichBox.Selection.Text))
            {
                StickySelectionMarkerPopup.IsOpen = false;
                return;
            }

            try
            {
                Rect startRect = StickyRichBox.Selection.Start.GetCharacterRect(LogicalDirection.Forward);
                Rect endRect = StickyRichBox.Selection.End.GetCharacterRect(LogicalDirection.Backward);
                if (double.IsInfinity(startRect.Top) || double.IsNaN(startRect.Top))
                {
                    StickySelectionMarkerPopup.IsOpen = false;
                    return;
                }

                double anchorX = Math.Max(4.0, Math.Min(StickyRichBox.ActualWidth - 260.0, (startRect.Left + endRect.Left) * 0.5 - 100.0));
                double anchorY = startRect.Top - 44.0;
                if (anchorY < -8.0)
                    anchorY = Math.Min(StickyRichBox.ActualHeight - 8.0, endRect.Bottom + 4.0);

                StickySelectionMarkerPopup.HorizontalOffset = anchorX;
                StickySelectionMarkerPopup.VerticalOffset = anchorY;
                StickySelectionMarkerPopup.IsOpen = true;
            }
            catch
            {
                StickySelectionMarkerPopup.IsOpen = false;
            }
        }

        private void ToolbarHighlightBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_note.DesktopLocked || _note.DesktopClickThrough)
                return;

            if (!StickyRichBox.Selection.IsEmpty && !string.IsNullOrWhiteSpace(StickyRichBox.Selection.Text))
            {
                ApplyHighlightBgToSelection(_lastUsedBgId ?? "yellow");
            }
            else
            {
                // 未选中文字时，直接弹出荧光笔与文字色快捷菜单
                ContextMenu menu = new ContextMenu();
                MenuItem hint = new MenuItem { Header = "💡 选中文字后点击色块即可标记", IsEnabled = false };
                menu.Items.Add(hint);
                menu.Items.Add(new Separator());
                foreach (MarkerPaletteEntry bg in RichNoteHelper.BgHighlighters)
                {
                    MarkerPaletteEntry captured = bg;
                    MenuItem mi = new MenuItem
                    {
                        Header = (string.Equals(_lastUsedBgId, captured.Id, StringComparison.Ordinal) ? "✓ " : "    ") + "🖍 " + captured.Name + "默认笔"
                    };
                    mi.Click += (s, args) =>
                    {
                        _lastUsedBgId = captured.Id;
                        if (!StickyRichBox.Selection.IsEmpty)
                            ApplyHighlightBgToSelection(captured.Id);
                    };
                    menu.Items.Add(mi);
                }
                _isSubMenuOpen = true;
                menu.Closed += (s, args) =>
                {
                    _isSubMenuOpen = false;
                    CheckHideHoverToolbarOnLeave();
                };
                menu.PlacementTarget = ToolbarHighlightBtn;
                menu.IsOpen = true;
            }
        }

        private void ApplyHighlightBgToSelection(string bgId)
        {
            if (_note.DesktopLocked || _note.DesktopClickThrough || StickyRichBox.Selection.IsEmpty)
                return;

            PrepareUndoBeforeCommand();
            _lastUsedBgId = bgId;
            SolidColorBrush targetBrush = RichNoteHelper.GetBgBrush(bgId, IsDarkTheme);
            SolidColorBrush existingScb = StickyRichBox.Selection.GetPropertyValue(TextElement.BackgroundProperty) as SolidColorBrush;

            if (existingScb != null && targetBrush != null && existingScb.Color == targetBrush.Color)
                StickyRichBox.Selection.ApplyPropertyValue(TextElement.BackgroundProperty, null);
            else
                StickyRichBox.Selection.ApplyPropertyValue(TextElement.BackgroundProperty, targetBrush);

            StickySelectionMarkerPopup.IsOpen = false;
            SyncBackToModelAndNotify(true);
            StickyRichBox.Focus();
        }

        private void ApplyHighlightFgToSelection(string fgId)
        {
            if (_note.DesktopLocked || _note.DesktopClickThrough || StickyRichBox.Selection.IsEmpty)
                return;

            PrepareUndoBeforeCommand();
            SolidColorBrush targetBrush = RichNoteHelper.GetFgBrush(fgId, IsDarkTheme);
            SolidColorBrush existingScb = StickyRichBox.Selection.GetPropertyValue(TextElement.ForegroundProperty) as SolidColorBrush;

            if (existingScb != null && targetBrush != null && existingScb.Color == targetBrush.Color)
                StickyRichBox.Selection.ApplyPropertyValue(TextElement.ForegroundProperty, DependencyProperty.UnsetValue);
            else
                StickyRichBox.Selection.ApplyPropertyValue(TextElement.ForegroundProperty, targetBrush);

            StickySelectionMarkerPopup.IsOpen = false;
            SyncBackToModelAndNotify(true);
            StickyRichBox.Focus();
        }

        private void ToggleBoldOnSelection()
        {
            if (_note.DesktopLocked || _note.DesktopClickThrough || StickyRichBox.Selection.IsEmpty)
                return;

            PrepareUndoBeforeCommand();
            object cur = StickyRichBox.Selection.GetPropertyValue(TextElement.FontWeightProperty);
            bool isBold = (cur is FontWeight) && ((FontWeight)cur == FontWeights.Bold);
            StickyRichBox.Selection.ApplyPropertyValue(
                TextElement.FontWeightProperty,
                isBold ? DependencyProperty.UnsetValue : (object)FontWeights.Bold);

            SyncBackToModelAndNotify(true);
            StickyRichBox.Focus();
        }

        private void ToggleUnderlineOnSelection()
        {
            if (_note.DesktopLocked || _note.DesktopClickThrough || StickyRichBox.Selection.IsEmpty)
                return;

            PrepareUndoBeforeCommand();
            object cur = StickyRichBox.Selection.GetPropertyValue(Inline.TextDecorationsProperty);
            bool hasUnder = (cur is TextDecorationCollection) && ((TextDecorationCollection)cur).Count > 0;
            StickyRichBox.Selection.ApplyPropertyValue(
                Inline.TextDecorationsProperty,
                hasUnder ? DependencyProperty.UnsetValue : (object)TextDecorations.Underline);

            SyncBackToModelAndNotify(true);
            StickyRichBox.Focus();
        }

        private void ClearMarksOnSelection()
        {
            if (_note.DesktopLocked || _note.DesktopClickThrough || StickyRichBox.Selection.IsEmpty)
                return;

            PrepareUndoBeforeCommand();
            StickyRichBox.Selection.ApplyPropertyValue(TextElement.BackgroundProperty, null);
            StickyRichBox.Selection.ApplyPropertyValue(TextElement.ForegroundProperty, DependencyProperty.UnsetValue);
            StickyRichBox.Selection.ApplyPropertyValue(TextElement.FontWeightProperty, DependencyProperty.UnsetValue);
            StickyRichBox.Selection.ApplyPropertyValue(Inline.TextDecorationsProperty, DependencyProperty.UnsetValue);

            StickySelectionMarkerPopup.IsOpen = false;
            SyncBackToModelAndNotify(true);
            ApplyTypographyAndContent();
            StickyRichBox.Focus();
        }

        private void CtxHighlightBg_Click(object sender, RoutedEventArgs e)
        {
            FrameworkElement fe = sender as FrameworkElement;
            ApplyHighlightBgToSelection(fe != null && fe.Tag != null ? fe.Tag.ToString() : "yellow");
        }

        private void CtxHighlightFg_Click(object sender, RoutedEventArgs e)
        {
            FrameworkElement fe = sender as FrameworkElement;
            ApplyHighlightFgToSelection(fe != null && fe.Tag != null ? fe.Tag.ToString() : "red");
        }

        private void MarkerBoldBtn_Click(object sender, RoutedEventArgs e)
        {
            ToggleBoldOnSelection();
        }

        private void MarkerUnderlineBtn_Click(object sender, RoutedEventArgs e)
        {
            ToggleUnderlineOnSelection();
        }

        private void MarkerClearBtn_Click(object sender, RoutedEventArgs e)
        {
            ClearMarksOnSelection();
        }

        private void MarkerAllSameWordBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_note.DesktopLocked || _note.DesktopClickThrough || StickyRichBox.Selection.IsEmpty)
                return;

            string keyword = (StickyRichBox.Selection.Text ?? string.Empty).Trim();
            if (keyword.Length == 0 || keyword.IndexOf('\n') >= 0 || keyword.IndexOf('\r') >= 0)
                return;

            string plainText;
            List<TextMarkSpan> marks;
            List<ParagraphBlockMeta> lineBlocks;
            RichNoteHelper.ExtractFromRichTextBox(StickyRichBox, out plainText, out marks, out lineBlocks);

            string bgToUse = _lastUsedBgId ?? "yellow";
            int hitCount = 0;
            int searchFrom = 0;
            while (searchFrom < plainText.Length)
            {
                int foundIdx = plainText.IndexOf(keyword, searchFrom, StringComparison.Ordinal);
                if (foundIdx < 0)
                    break;
                marks.Add(new TextMarkSpan
                {
                    Start = foundIdx,
                    Length = keyword.Length,
                    Bg = bgToUse,
                    Bold = true
                });
                hitCount++;
                searchFrom = foundIdx + keyword.Length;
            }

            StickySelectionMarkerPopup.IsOpen = false;
            if (hitCount > 0)
            {
                PrepareUndoBeforeCommand();
                _note.Content = plainText;
                _note.Marks = marks;
                _note.LineBlocks = lineBlocks;
                _note.Touch();
                ApplyTypographyAndContent();
                RecordUndoSnapshot(true);
                NotifyMainEditorAndScheduleSave();
            }
            StickyRichBox.Focus();
        }

        #endregion

        #region ContextMenu & Clean Plain-Text Paste

        private void StickyContextMenu_Opened(object sender, RoutedEventArgs e)
        {
            StickySelectionMarkerPopup.IsOpen = false;
            StickyBlockFormatPopup.IsOpen = false;
            _openedBlockMenuFromHandle = false;

            bool hasSel = !StickyRichBox.Selection.IsEmpty && !string.IsNullOrWhiteSpace(StickyRichBox.Selection.Text);
            CtxUndoItem.IsEnabled = _undoHistory.CanUndo;
            CtxRedoItem.IsEnabled = _undoHistory.CanRedo;
            CtxMarkSubMenu.Visibility = hasSel ? Visibility.Visible : Visibility.Collapsed;
            CtxCutItem.IsEnabled = hasSel;
            CtxCopyItem.IsEnabled = hasSel;
            CtxPasteItem.IsEnabled = Clipboard.ContainsText();

            PopulateColorTagItems(CtxColorTagMenu.Items);
        }

        private void OnPreviewPasteCanExecute(object sender, CanExecuteRoutedEventArgs e)
        {
            if (e.Command == ApplicationCommands.Paste && Clipboard.ContainsText())
            {
                e.CanExecute = !_note.DesktopLocked && !_note.DesktopClickThrough;
                e.Handled = true;
            }
        }

        private void OnPreviewPasteExecuted(object sender, ExecutedRoutedEventArgs e)
        {
            if (e.Command == ApplicationCommands.Paste && Clipboard.ContainsText())
            {
                InsertPlainTextAtSelection(Clipboard.GetText());
                e.Handled = true;
            }
        }

        private void InsertPlainTextAtSelection(string text)
        {
            if (string.IsNullOrEmpty(text) || _note.DesktopLocked || _note.DesktopClickThrough)
                return;

            PrepareUndoBeforeCommand();
            string normalized = text.Replace("\r\n", "\n").Replace("\r", "\n");
            string[] lines = normalized.Split('\n');

            _suppressTextEvents = true;
            try
            {
                if (!StickyRichBox.Selection.IsEmpty)
                    StickyRichBox.Selection.Text = string.Empty;

                Paragraph startPara = StickyRichBox.CaretPosition != null ? StickyRichBox.CaretPosition.Paragraph : null;
                string inheritKind = (startPara != null && RichNoteHelper.GetBlockKind(startPara) == BlockKinds.Code)
                    ? BlockKinds.Code
                    : BlockKinds.Body;

                TextPointer ptr = StickyRichBox.CaretPosition;
                for (int i = 0; i < lines.Length; i++)
                {
                    if (i > 0)
                    {
                        ptr = ptr.InsertParagraphBreak();
                        if (ptr != null && ptr.Paragraph != null)
                            RichNoteHelper.SetBlockKind(ptr.Paragraph, inheritKind);
                    }
                    if (lines[i].Length > 0)
                    {
                        ptr.InsertTextInRun(lines[i]);
                        ptr = ptr.GetPositionAtOffset(lines[i].Length, LogicalDirection.Forward) ?? ptr;
                    }
                }
                StickyRichBox.CaretPosition = ptr;
            }
            finally
            {
                _suppressTextEvents = false;
            }

            RefreshBlockVisualsAndOverlay();
            SyncBackToModelAndNotify(true);
            StickyRichBox.Focus();
        }

        private void InsertTimeMenuItem_Click(object sender, RoutedEventArgs e)
        {
            InsertPlainTextAtSelection(DateTime.Now.ToString("[MM-dd HH:mm] "));
        }

        private void CtxCut_Click(object sender, RoutedEventArgs e)
        {
            if (_note.DesktopLocked || _note.DesktopClickThrough || StickyRichBox.Selection.IsEmpty)
                return;
            PrepareUndoBeforeCommand();
            try { Clipboard.SetText(StickyRichBox.Selection.Text); } catch { }
            StickyRichBox.Selection.Text = string.Empty;
            SyncBackToModelAndNotify(true);
        }

        private void CtxCopy_Click(object sender, RoutedEventArgs e)
        {
            if (!StickyRichBox.Selection.IsEmpty)
            {
                try { Clipboard.SetText(StickyRichBox.Selection.Text); } catch { }
            }
        }

        private void CtxPaste_Click(object sender, RoutedEventArgs e)
        {
            if (Clipboard.ContainsText())
                InsertPlainTextAtSelection(Clipboard.GetText());
        }

        private void CtxSelectAll_Click(object sender, RoutedEventArgs e)
        {
            StickyRichBox.SelectAll();
            StickyRichBox.Focus();
        }

        #endregion

        #region Reminder Alert & Toolbar Actions

        public void TriggerDueAlert()
        {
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
            CheckHideHoverToolbarOnLeave();
        }

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (StickyTitleEditBox.IsKeyboardFocusWithin)
                return;

            if (e.Key == Key.Escape)
            {
                if (StickyBlockFormatPopup.IsOpen) { StickyBlockFormatPopup.IsOpen = false; e.Handled = true; return; }
                if (StickySelectionMarkerPopup.IsOpen) { StickySelectionMarkerPopup.IsOpen = false; e.Handled = true; return; }
                if (CustomReminderPopup.IsOpen) { CustomReminderPopup.IsOpen = false; e.Handled = true; return; }
            }

            if (_note.DesktopLocked || _note.DesktopClickThrough)
                return;

            ModifierKeys mods = Keyboard.Modifiers;
            if (mods == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.Z)
            {
                PerformRedo();
                e.Handled = true;
                return;
            }

            if (mods == ModifierKeys.Control)
            {
                if (e.Key == Key.Z)
                {
                    PerformUndo();
                    e.Handled = true;
                }
                else if (e.Key == Key.Y)
                {
                    PerformRedo();
                    e.Handled = true;
                }
                else if (e.Key == Key.H)
                {
                    if (!StickyRichBox.Selection.IsEmpty)
                        ApplyHighlightBgToSelection(_lastUsedBgId ?? "yellow");
                    e.Handled = true;
                }
                else if (e.Key == Key.B && StickyRichBox.IsKeyboardFocusWithin)
                {
                    ToggleBoldOnSelection();
                    e.Handled = true;
                }
                else if (e.Key == Key.U && StickyRichBox.IsKeyboardFocusWithin)
                {
                    ToggleUnderlineOnSelection();
                    e.Handled = true;
                }
                else if (e.Key == Key.D1 && StickyRichBox.IsKeyboardFocusWithin)
                {
                    ToggleBlockShortcut(BlockKinds.H1);
                    e.Handled = true;
                }
                else if (e.Key == Key.D2 && StickyRichBox.IsKeyboardFocusWithin)
                {
                    ToggleBlockShortcut(BlockKinds.H2);
                    e.Handled = true;
                }
                else if (e.Key == Key.D3 && StickyRichBox.IsKeyboardFocusWithin)
                {
                    ToggleBlockShortcut(BlockKinds.H3);
                    e.Handled = true;
                }
            }
        }

        private void ToggleBlockShortcut(string kind)
        {
            _openedBlockMenuFromHandle = false;
            List<Paragraph> targets = GetTargetParagraphsForBlockCommand();
            if (targets.Count == 0) return;

            PrepareUndoBeforeCommand();
            bool allSame = targets.All(p => RichNoteHelper.GetBlockKind(p) == kind);
            foreach (Paragraph p in targets)
            {
                RichNoteHelper.SetBlockKind(p, allSame ? BlockKinds.Body : kind);
            }
            RefreshBlockVisualsAndOverlay();
            SyncBackToModelAndNotify(true);
        }

        private void Window_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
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
            if (StickyTitleEditBox.IsKeyboardFocusWithin)
                return;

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

            PrepareUndoBeforeCommand();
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
            SyncBackToModelAndNotify(true);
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
            }, this);

            _isSubMenuOpen = true;
            menu.Closed += (s, args) =>
            {
                _isSubMenuOpen = false;
                UpdateBadgesAndPlaceholder();
                CheckHideHoverToolbarOnLeave();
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
            if (_app.EditorWindow != null)
                _app.EditorWindow.SyncIfCurrent(_note);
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
                CheckHideHoverToolbarOnLeave();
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

        #endregion

        #region RichTextBox Typing, Live Markdown Triggers & Sync

        private void StickyRichBox_ScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            if (StickyMarkerOverlay != null)
                StickyMarkerOverlay.InvalidateVisual();
            if (StickyGutterHandleBtn.Visibility == Visibility.Visible && !StickyBlockFormatPopup.IsOpen)
                StickyGutterHandleBtn.Visibility = Visibility.Collapsed;
        }

        private void StickyRichBox_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            Point pt = e.GetPosition(StickyMarkerOverlay);
            Paragraph hitTodo = StickyMarkerOverlay.HitTestTodoCheckbox(pt);
            if (hitTodo != null)
            {
                PrepareUndoBeforeCommand();
                string cur = RichNoteHelper.GetBlockKind(hitTodo);
                RichNoteHelper.SetBlockKind(hitTodo, cur == BlockKinds.TodoDone ? BlockKinds.Todo : BlockKinds.TodoDone);
                RefreshBlockVisualsAndOverlay();
                SyncBackToModelAndNotify(true);
                e.Handled = true;
                return;
            }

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
                    PrepareUndoBeforeCommand();
                    string cur = RichNoteHelper.GetBlockKind(p);
                    RichNoteHelper.SetBlockKind(p, cur == BlockKinds.Todo ? BlockKinds.TodoDone : (cur == BlockKinds.TodoDone ? BlockKinds.Body : BlockKinds.Todo));
                    RefreshBlockVisualsAndOverlay();
                    SyncBackToModelAndNotify(true);
                }
                e.Handled = true;
                return;
            }

            // 1. 行首 Markdown 前缀 + 空格自动转为 H1~H3 / 列表 / 待办 / 引用 / 代码块（支持 Ctrl+Z 退回原文本）
            if (e.Key == Key.Space && mods == ModifierKeys.None && StickyRichBox.Selection.IsEmpty && p != null &&
                RichNoteHelper.GetBlockKind(p) == BlockKinds.Body)
            {
                string prefix = new TextRange(p.ContentStart, StickyRichBox.CaretPosition).Text ?? "";
                string matched = null;
                if (prefix == "#") matched = BlockKinds.H1;
                else if (prefix == "##") matched = BlockKinds.H2;
                else if (prefix == "###") matched = BlockKinds.H3;
                else if (prefix == "-" || prefix == "*") matched = BlockKinds.Bullet;
                else if (prefix == "1.") matched = BlockKinds.Numbered;
                else if (prefix == "[]" || prefix == "[ ]") matched = BlockKinds.Todo;
                else if (prefix == "[x]" || prefix == "[X]") matched = BlockKinds.TodoDone;
                else if (prefix == ">") matched = BlockKinds.Quote;
                else if (prefix == "```") matched = BlockKinds.Code;

                if (matched != null)
                {
                    _suppressTextEvents = true;
                    try
                    {
                        StickyRichBox.CaretPosition.InsertTextInRun(" ");
                    }
                    finally
                    {
                        _suppressTextEvents = false;
                    }
                    RecordUndoSnapshot(true);

                    _suppressTextEvents = true;
                    try
                    {
                        new TextRange(p.ContentStart, p.ContentEnd).Text =
                            (new TextRange(p.ContentStart, p.ContentEnd).Text ?? "").Substring(prefix.Length + 1);
                        StickyRichBox.CaretPosition = p.ContentStart;
                    }
                    finally
                    {
                        _suppressTextEvents = false;
                    }

                    RichNoteHelper.SetBlockKind(p, matched);
                    RefreshBlockVisualsAndOverlay();
                    SyncBackToModelAndNotify(true);
                    e.Handled = true;
                    return;
                }
            }

            // 2. 回车续接或退出列表 / 标题 / 代码块
            if (e.Key == Key.Return && mods == ModifierKeys.None && StickyRichBox.Selection.IsEmpty && p != null)
            {
                string kind = RichNoteHelper.GetBlockKind(p);
                int indent = RichNoteHelper.GetBlockIndent(p);
                string lineText = new TextRange(p.ContentStart, p.ContentEnd).Text ?? "";

                if (kind == BlockKinds.Body && lineText.Trim() == "```")
                {
                    PrepareUndoBeforeCommand();
                    new TextRange(p.ContentStart, p.ContentEnd).Text = "";
                    RichNoteHelper.SetBlockKind(p, BlockKinds.Code);
                    RefreshBlockVisualsAndOverlay();
                    SyncBackToModelAndNotify(true);
                    e.Handled = true;
                    return;
                }

                if ((BlockKinds.IsListLike(kind) || kind == BlockKinds.Quote) && string.IsNullOrEmpty(lineText))
                {
                    PrepareUndoBeforeCommand();
                    RichNoteHelper.SetBlockKind(p, BlockKinds.Body);
                    RichNoteHelper.SetBlockIndent(p, 0);
                    RefreshBlockVisualsAndOverlay();
                    SyncBackToModelAndNotify(true);
                    e.Handled = true;
                    return;
                }

                if (kind != BlockKinds.Body || indent > 0)
                {
                    PrepareUndoBeforeCommand();
                    bool atEnd = string.IsNullOrEmpty(new TextRange(StickyRichBox.CaretPosition, p.ContentEnd).Text);
                    string nextKind = BlockKinds.IsHeading(kind)
                        ? (atEnd ? BlockKinds.Body : kind)
                        : (kind == BlockKinds.TodoDone ? BlockKinds.Todo : kind);
                    int nextIndent = BlockKinds.IsHeading(kind) ? 0 : indent;

                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        Paragraph newP = StickyRichBox.CaretPosition != null ? StickyRichBox.CaretPosition.Paragraph : null;
                        if (newP != null && newP != p)
                        {
                            RichNoteHelper.SetBlockKind(newP, nextKind);
                            RichNoteHelper.SetBlockIndent(newP, nextIndent);
                        }
                        RefreshBlockVisualsAndOverlay();
                        SyncBackToModelAndNotify(true);
                    }), DispatcherPriority.Input);
                }
                return;
            }

            // 3. 段首按 Backspace 逐级退缩进或退回普通正文 T
            if (e.Key == Key.Back && mods == ModifierKeys.None && StickyRichBox.Selection.IsEmpty && p != null)
            {
                string before = new TextRange(p.ContentStart, StickyRichBox.CaretPosition).Text ?? "";
                if (before.Length == 0)
                {
                    int indent = RichNoteHelper.GetBlockIndent(p);
                    string kind = RichNoteHelper.GetBlockKind(p);
                    if (indent > 0)
                    {
                        PrepareUndoBeforeCommand();
                        RichNoteHelper.SetBlockIndent(p, indent - 1);
                        RefreshBlockVisualsAndOverlay();
                        SyncBackToModelAndNotify(true);
                        e.Handled = true;
                        return;
                    }
                    if (kind != BlockKinds.Body)
                    {
                        PrepareUndoBeforeCommand();
                        RichNoteHelper.SetBlockKind(p, BlockKinds.Body);
                        RefreshBlockVisualsAndOverlay();
                        SyncBackToModelAndNotify(true);
                        e.Handled = true;
                        return;
                    }
                }
            }

            // 4. Tab / Shift+Tab 多级缩进
            if (e.Key == Key.Tab && (mods == ModifierKeys.None || mods == ModifierKeys.Shift) && p != null)
            {
                bool shift = (mods == ModifierKeys.Shift);
                string kind = RichNoteHelper.GetBlockKind(p);
                if (!StickyRichBox.Selection.IsEmpty || BlockKinds.IsListLike(kind) || shift)
                {
                    _openedBlockMenuFromHandle = false;
                    AdjustTargetParagraphsIndent(shift ? -1 : 1);
                    e.Handled = true;
                    return;
                }
                if (kind == BlockKinds.Code)
                {
                    InsertPlainTextAtSelection("    ");
                    e.Handled = true;
                    return;
                }
            }
        }

        private void StickyRichBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_suppressTextEvents || _isRestoringHistory)
                return;

            SyncBackToModelAndNotify(false);
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (StickyMarkerOverlay != null)
                    StickyMarkerOverlay.InvalidateVisual();
            }), DispatcherPriority.Render);
        }

        private void SyncBackToModelAndNotify(bool explicitCommand)
        {
            string plain;
            List<TextMarkSpan> marks;
            List<ParagraphBlockMeta> blocks;
            RichNoteHelper.ExtractFromRichTextBox(StickyRichBox, out plain, out marks, out blocks);

            _note.Content = plain;
            _note.Marks = marks;
            _note.LineBlocks = blocks;
            _note.Touch();

            if (!_isRestoringHistory && (explicitCommand || !_isImeComposing))
            {
                RecordUndoSnapshot(explicitCommand);
            }

            UpdateBadgesAndPlaceholder();
            NotifyMainEditorAndScheduleSave(explicitCommand);
        }

        private void NotifyMainEditorAndScheduleSave(bool immediateMainSync = true)
        {
            if (immediateMainSync)
            {
                _pendingMainEditorSync = false;
                if (_app.EditorWindow != null && _app.EditorWindow.IsVisible)
                {
                    _app.EditorWindow.RefreshIfDisplayingNote(_note);
                }
            }
            else
            {
                _pendingMainEditorSync = true;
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
            if (_pendingMainEditorSync)
            {
                _pendingMainEditorSync = false;
                if (_app.EditorWindow != null && _app.EditorWindow.IsVisible)
                {
                    _app.EditorWindow.RefreshIfDisplayingNote(_note);
                }
            }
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
            if (WindowState == WindowState.Minimized)
            {
                WindowState = WindowState.Normal;
            }
        }

        private void Window_Closing(object sender, CancelEventArgs e)
        {
            if (!Application.Current.Dispatcher.HasShutdownStarted && _note.IsDesktopPinned)
            {
                e.Cancel = true;
                UnpinFromDesktopBtn_Click(sender, new RoutedEventArgs());
            }
        }

        #endregion
    }
}
