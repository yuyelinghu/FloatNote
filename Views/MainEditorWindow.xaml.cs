using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using FloatNote.Helpers;
using FloatNote.Models;
using FloatNote.Services;
using Microsoft.Win32;

namespace FloatNote.Views
{
    public partial class MainEditorWindow : Window
    {
        private readonly App _app;
        private readonly DispatcherTimer _autoSaveTimer;
        private readonly ICollectionView _notesView;
        private readonly ObservableCollection<NoteThumbnailItem> _thumbnails;

        private NoteItem _currentNote;
        private bool _suppressEditorEvents;
        private bool _hasPendingSave;
        private bool _isInitializedBounds;

        private NoteItem _lastClearedNote;
        private string _lastClearedTitle;
        private string _lastClearedContent;
        private List<TextMarkSpan> _lastClearedMarks;
        private List<ParagraphBlockMeta> _lastClearedBlocks;

        private bool _suppressTypographyPopupEvents;
        private bool _typographyFontsLoaded;
        private List<FontOption> _allFontOptions;
        private string _lastUsedBgId = "yellow";

        private readonly DispatcherTimer _stickySyncTimer;
        private readonly DispatcherTimer _collapseTrimTimer;

        private Paragraph _hoveredParagraph;
        private Paragraph _activeHandleParagraph;
        private bool _openedBlockMenuFromHandle;
        private System.Windows.Point _ballPosAtLastOpen = new System.Windows.Point(double.NaN, double.NaN);

        // 每条便签独立的多步撤销 / 重做历史栈（完整覆盖文本、关键字高亮、H1~H3标题、列表、代码块与缩进）
        private readonly Dictionary<string, NoteUndoHistory> _undoHistories = new Dictionary<string, NoteUndoHistory>();
        private bool _isRestoringHistory;
        private bool _isImeComposing;

        public MainEditorWindow(App app)
        {
            InitializeComponent();
            _app = app;
            Icon = IconGenerator.CreateWpfWindowIcon();
            GlassHelper.EnableRoundedWindowSupport(this);

            MarkerOverlay.Attach(ContentRichBox);

            _thumbnails = new ObservableCollection<NoteThumbnailItem>();
            ThumbnailsItemsControl.ItemsSource = _thumbnails;

            _autoSaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(360) };
            _autoSaveTimer.Tick += AutoSaveTimer_Tick;

            _stickySyncTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
            _stickySyncTimer.Tick += (s, e) =>
            {
                _stickySyncTimer.Stop();
                if (_currentNote != null)
                    _app.RefreshDesktopStickyForNote(_currentNote);
            };

            _collapseTrimTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
            _collapseTrimTimer.Tick += (s, e) =>
            {
                _collapseTrimTimer.Stop();
                if (!IsVisible)
                {
                    GC.Collect(2, GCCollectionMode.Optimized);
                    GC.WaitForPendingFinalizers();
                }
            };

            _notesView = new ListCollectionView(_app.Manager.Notes);
            _notesView.Filter = FilterNotePredicate;
            NotesListBox.ItemsSource = _notesView;
            TopTabsListBox.ItemsSource = _app.Manager.Notes;

            CommandManager.AddPreviewCanExecuteHandler(ContentRichBox, OnPreviewPasteCanExecute);
            CommandManager.AddPreviewExecutedHandler(ContentRichBox, OnPreviewPasteExecuted);

            // 监听中文输入法（IME）合成周期，避免把未上屏的拼音字母拆进撤销栈
            TextCompositionManager.AddPreviewTextInputStartHandler(ContentRichBox, OnPreviewImeStart);
            TextCompositionManager.AddPreviewTextInputUpdateHandler(ContentRichBox, OnPreviewImeUpdate);
            TextCompositionManager.AddPreviewTextInputHandler(ContentRichBox, OnPreviewImeCommitted);

            BuildColorSwatches();
            BuildFloatingMarkerDots();
            ApplySettingsToWindow();
            ApplyTypographySettings();
            SelectInitialNote();
        }

        private bool IsCurrentThemeDark
        {
            get { return RichNoteHelper.IsDarkTheme(_app.Manager.Settings.ThemeId); }
        }

        private double CurrentBaseFontSize
        {
            get { return Math.Max(12.0, Math.Min(30.0, _app.Manager.Settings.EditorFontSize)); }
        }

        private double CurrentLineSpacingMult
        {
            get { return Math.Max(1.3, Math.Min(2.6, _app.Manager.Settings.EditorLineSpacingMultiplier)); }
        }

        private double CurrentLineHeight
        {
            get { return Math.Round(CurrentBaseFontSize * CurrentLineSpacingMult, 1); }
        }

        private void OnPreviewImeStart(object sender, TextCompositionEventArgs e)
        {
            _isImeComposing = true;
        }

        private void OnPreviewImeUpdate(object sender, TextCompositionEventArgs e)
        {
            _isImeComposing = true;
        }

        private void OnPreviewImeCommitted(object sender, TextCompositionEventArgs e)
        {
            _isImeComposing = false;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (!_suppressEditorEvents && !_isRestoringHistory && _currentNote != null)
                {
                    RecordUndoSnapshot(false);
                }
            }), DispatcherPriority.Input);
        }

        private NoteUndoHistory GetCurrentHistory()
        {
            if (_currentNote == null || string.IsNullOrEmpty(_currentNote.Id))
                return null;

            NoteUndoHistory hist;
            if (!_undoHistories.TryGetValue(_currentNote.Id, out hist))
            {
                hist = new NoteUndoHistory();
                _undoHistories[_currentNote.Id] = hist;
            }
            return hist;
        }

        private NoteUndoSnapshot CaptureRichSnapshot()
        {
            string plain;
            List<TextMarkSpan> marks;
            List<ParagraphBlockMeta> lineBlocks;
            RichNoteHelper.ExtractFromRichTextBox(ContentRichBox, out plain, out marks, out lineBlocks);

            int sLine, sCol, eLine, eCol;
            RichNoteHelper.GetSelectionCoords(ContentRichBox, out sLine, out sCol, out eLine, out eCol);

            return new NoteUndoSnapshot
            {
                Content = plain,
                Marks = marks,
                LineBlocks = lineBlocks,
                StartLine = sLine,
                StartCol = sCol,
                EndLine = eLine,
                EndCol = eCol,
                ScrollOffset = ContentRichBox.VerticalOffset,
                TimestampUtc = DateTime.UtcNow
            };
        }

        private void PrepareUndoBeforeCommand()
        {
            NoteUndoHistory hist = GetCurrentHistory();
            if (hist == null) return;

            int sLine, sCol, eLine, eCol;
            RichNoteHelper.GetSelectionCoords(ContentRichBox, out sLine, out sCol, out eLine, out eCol);
            hist.SealTopStep();
            hist.UpdateTopCaret(sLine, sCol, eLine, eCol, ContentRichBox.VerticalOffset);
        }

        private void RecordUndoSnapshot(bool explicitCommand)
        {
            if (_isRestoringHistory || _currentNote == null)
                return;

            NoteUndoHistory hist = GetCurrentHistory();
            if (hist == null) return;

            NoteUndoSnapshot snap = CaptureRichSnapshot();
            if (explicitCommand)
                hist.PushExplicitStep(snap);
            else
                hist.PushTypingStep(snap);
        }

        public void PerformUndo()
        {
            NoteUndoHistory hist = GetCurrentHistory();
            if (hist == null || !hist.CanUndo)
            {
                UpdatePlaceholdersAndStatus("没有更多可撤销的操作");
                return;
            }

            NoteUndoSnapshot target = hist.Undo();
            if (target != null)
            {
                ApplyUndoRedoSnapshot(target, "↶ 已撤销上一步");
            }
        }

        public void PerformRedo()
        {
            NoteUndoHistory hist = GetCurrentHistory();
            if (hist == null || !hist.CanRedo)
            {
                UpdatePlaceholdersAndStatus("没有可重做的操作");
                return;
            }

            NoteUndoSnapshot target = hist.Redo();
            if (target != null)
            {
                ApplyUndoRedoSnapshot(target, "↷ 已重做");
            }
        }

        private void ApplyUndoRedoSnapshot(NoteUndoSnapshot snap, string statusMsg)
        {
            if (_currentNote == null || snap == null)
                return;

            SelectionMarkerPopup.IsOpen = false;
            BlockFormatPopup.IsOpen = false;
            _isImeComposing = false;
            _isRestoringHistory = true;
            _suppressEditorEvents = true;
            try
            {
                _currentNote.Content = snap.Content ?? string.Empty;
                _currentNote.Marks = snap.Marks != null
                    ? snap.Marks.Select(m => m.Clone()).ToList()
                    : new List<TextMarkSpan>();
                _currentNote.LineBlocks = snap.LineBlocks != null
                    ? snap.LineBlocks.Select(b => b.Clone()).ToList()
                    : new List<ParagraphBlockMeta>();
                _currentNote.Touch();

                RichNoteHelper.LoadIntoRichTextBox(
                    ContentRichBox,
                    _currentNote.Content,
                    _currentNote.Marks,
                    _currentNote.LineBlocks,
                    CurrentBaseFontSize,
                    CurrentLineSpacingMult,
                    IsCurrentThemeDark);

                RichNoteHelper.RestoreSelectionCoords(
                    ContentRichBox,
                    snap.StartLine,
                    snap.StartCol,
                    snap.EndLine,
                    snap.EndCol);
                ContentRichBox.ScrollToVerticalOffset(snap.ScrollOffset);
            }
            finally
            {
                _suppressEditorEvents = false;
                _isRestoringHistory = false;
            }

            ScheduleAutoSave();
            _app.RefreshDesktopStickyForNote(_currentNote);
            UpdatePlaceholdersAndStatus(statusMsg);
            ContentRichBox.Focus();
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (MarkerOverlay != null)
                    MarkerOverlay.InvalidateVisual();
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

        private void BuildFloatingMarkerDots()
        {
            FloatingBgDotsPanel.Children.Clear();
            foreach (MarkerPaletteEntry entry in RichNoteHelper.BgHighlighters)
            {
                MarkerPaletteEntry captured = entry;
                Border dotBtn = new Border
                {
                    Width = 20,
                    Height = 20,
                    CornerRadius = new CornerRadius(10),
                    Margin = new Thickness(2.5, 0, 2.5, 0),
                    Background = RichNoteHelper.GetSwatchBrush(captured.SwatchHex),
                    BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromArgb(90, 255, 255, 255)),
                    BorderThickness = new Thickness(1.2),
                    Cursor = Cursors.Hand,
                    Focusable = false,
                    ToolTip = captured.Name + "高亮"
                };
                dotBtn.MouseLeftButtonDown += (s, e) =>
                {
                    e.Handled = true;
                    ApplyHighlightBgToSelection(captured.Id);
                };
                FloatingBgDotsPanel.Children.Add(dotBtn);
            }
        }

        #region Feishu-Style Block Formatting (H1-H3 / Ordered & Unordered Lists / Todo / Code / Quote)

        private void RefreshBlockVisualsAndOverlay()
        {
            if (ContentRichBox == null || ContentRichBox.Document == null)
                return;

            _suppressEditorEvents = true;
            try
            {
                RichNoteHelper.RefreshAllParagraphVisuals(
                    ContentRichBox.Document,
                    CurrentBaseFontSize,
                    CurrentLineSpacingMult,
                    IsCurrentThemeDark);
            }
            finally
            {
                _suppressEditorEvents = false;
            }

            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (MarkerOverlay != null)
                    MarkerOverlay.InvalidateVisual();
            }), DispatcherPriority.Render);
        }

        private void ContentRichBox_ScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            if (MarkerOverlay != null)
                MarkerOverlay.InvalidateVisual();
            if (BlockGutterHandleBtn.Visibility == Visibility.Visible && !BlockFormatPopup.IsOpen)
                BlockGutterHandleBtn.Visibility = Visibility.Collapsed;
        }

        private void EditorBodyContainer_MouseMove(object sender, MouseEventArgs e)
        {
            if (BlockFormatPopup.IsOpen)
                return;

            System.Windows.Point pt = e.GetPosition(MarkerOverlay);
            if (pt.X < 0 || pt.Y < 0 || pt.Y > MarkerOverlay.ActualHeight)
                return;

            Rect startRect;
            Paragraph p = MarkerOverlay.FindParagraphAtY(pt.Y, out startRect);
            if (p != null && !startRect.IsEmpty)
            {
                _hoveredParagraph = p;
                double btnTop = Math.Max(6.0, startRect.Top + (startRect.Height - 22.0) * 0.5);
                Canvas.SetTop(BlockGutterHandleBtn, btnTop);
                if (BlockGutterHandleBtn.Visibility != Visibility.Visible)
                    BlockGutterHandleBtn.Visibility = Visibility.Visible;
            }
            else if (!BlockGutterHandleBtn.IsMouseOver)
            {
                BlockGutterHandleBtn.Visibility = Visibility.Collapsed;
            }
        }

        private void EditorBodyContainer_MouseLeave(object sender, MouseEventArgs e)
        {
            if (!BlockFormatPopup.IsOpen)
            {
                BlockGutterHandleBtn.Visibility = Visibility.Collapsed;
            }
        }

        private void BlockGutterHandleBtn_Click(object sender, RoutedEventArgs e)
        {
            _activeHandleParagraph = _hoveredParagraph ?? (ContentRichBox.CaretPosition != null ? ContentRichBox.CaretPosition.Paragraph : null);
            _openedBlockMenuFromHandle = true;
            BlockFormatPopup.PlacementTarget = BlockGutterHandleBtn;
            BlockFormatPopup.Placement = PlacementMode.Bottom;
            BlockFormatPopup.HorizontalOffset = -4;
            BlockFormatPopup.VerticalOffset = 4;
            BlockFormatPopup.IsOpen = !BlockFormatPopup.IsOpen;
        }

        private void BottomBlockFormatBtn_Click(object sender, RoutedEventArgs e)
        {
            _activeHandleParagraph = ContentRichBox.CaretPosition != null ? ContentRichBox.CaretPosition.Paragraph : null;
            _openedBlockMenuFromHandle = false;
            BlockFormatPopup.PlacementTarget = BottomBlockFormatBtn;
            BlockFormatPopup.Placement = PlacementMode.Top;
            BlockFormatPopup.HorizontalOffset = 0;
            BlockFormatPopup.VerticalOffset = -6;
            BlockFormatPopup.IsOpen = !BlockFormatPopup.IsOpen;
        }

        private List<Paragraph> GetTargetParagraphsForBlockCommand()
        {
            var list = new List<Paragraph>();
            if (ContentRichBox.Document == null)
                return list;

            if (!ContentRichBox.Selection.IsEmpty)
            {
                TextPointer selStart = ContentRichBox.Selection.Start;
                TextPointer selEnd = ContentRichBox.Selection.End;
                foreach (Block b in ContentRichBox.Document.Blocks)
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
                ContentRichBox.Document.Blocks.Contains(_activeHandleParagraph))
            {
                list.Add(_activeHandleParagraph);
                return list;
            }

            Paragraph caretPara = ContentRichBox.CaretPosition != null ? ContentRichBox.CaretPosition.Paragraph : null;
            if (caretPara != null)
            {
                list.Add(caretPara);
                return list;
            }

            Paragraph first = ContentRichBox.Document.Blocks.FirstBlock as Paragraph;
            if (first != null)
                list.Add(first);
            return list;
        }

        private void BlockKindTile_Click(object sender, RoutedEventArgs e)
        {
            FrameworkElement fe = sender as FrameworkElement;
            string targetKind = BlockKinds.Normalize(fe != null && fe.Tag != null ? fe.Tag.ToString() : BlockKinds.Body);
            List<Paragraph> targets = GetTargetParagraphsForBlockCommand();
            if (targets.Count == 0)
                return;

            // 如果所有目标段落已经是该类型（且非普通正文），再次点击则切回普通正文
            bool allAlreadySame = targetKind != BlockKinds.Body &&
                                  targets.All(p => RichNoteHelper.GetBlockKind(p) == targetKind ||
                                                   (targetKind == BlockKinds.Todo && RichNoteHelper.GetBlockKind(p) == BlockKinds.TodoDone));

            PrepareUndoBeforeCommand();
            string nextKind = allAlreadySame ? BlockKinds.Body : targetKind;
            foreach (Paragraph p in targets)
            {
                // 如果用户之前用旧版文本前缀写过 "☐ " / "• "，切到真块级列表时自动剥除重复字符前缀
                StripLegacyTextPrefixIfSwitchingToBlock(p, nextKind);
                RichNoteHelper.SetBlockKind(p, nextKind);
                if (nextKind == BlockKinds.Body || BlockKinds.IsHeading(nextKind))
                    RichNoteHelper.SetBlockIndent(p, 0);
            }

            BlockFormatPopup.IsOpen = false;
            _openedBlockMenuFromHandle = false;
            RefreshBlockVisualsAndOverlay();
            SyncNoteFromRichBoxAndSave();
            ContentRichBox.Focus();
        }

        private static void StripLegacyTextPrefixIfSwitchingToBlock(Paragraph p, string nextKind)
        {
            if (p == null || nextKind == BlockKinds.Body) return;
            string txt = new TextRange(p.ContentStart, p.ContentEnd).Text ?? "";
            if (txt.StartsWith("☐ ") || txt.StartsWith("☑ ") || txt.StartsWith("• "))
            {
                ReplaceLinePrefix(p, 2, "");
            }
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
            List<Paragraph> targets = GetTargetParagraphsForBlockCommand();
            if (targets.Count == 0) return;

            PrepareUndoBeforeCommand();
            foreach (Paragraph p in targets)
            {
                int cur = RichNoteHelper.GetBlockIndent(p);
                RichNoteHelper.SetBlockIndent(p, Math.Max(0, Math.Min(4, cur + delta)));
            }

            RefreshBlockVisualsAndOverlay();
            SyncNoteFromRichBoxAndSave();
            ContentRichBox.Focus();
        }

        private void ConvertMarkdownBtn_Click(object sender, RoutedEventArgs e)
        {
            BlockFormatPopup.IsOpen = false;
            if (_currentNote == null) return;

            PrepareUndoBeforeCommand();
            SyncNoteFromRichBoxAndSave(false);
            int count = RichNoteHelper.ConvertMarkdownSyntaxInNote(_currentNote);
            if (count > 0)
            {
                _currentNote.Touch();
                ReloadCurrentRichDocumentPreservingScroll();
                RecordUndoSnapshot(true);
                _app.Manager.Save();
                _app.Manager.NotifyContentUpdated();
                UpdatePlaceholdersAndStatus(string.Format("✨ 已将 {0} 处 Markdown 符号转换为标题/列表/粗体排版（可按 Ctrl+Z 撤销）", count));
            }
            else
            {
                UpdatePlaceholdersAndStatus("当前便签未发现待转换的 # / 1. / - / ** 语法");
            }
            ContentRichBox.Focus();
        }

        private void CopyTargetParagraph_Click(object sender, RoutedEventArgs e)
        {
            BlockFormatPopup.IsOpen = false;
            List<Paragraph> targets = GetTargetParagraphsForBlockCommand();
            if (targets.Count == 0) return;
            string joined = string.Join(Environment.NewLine, targets.Select(p => new TextRange(p.ContentStart, p.ContentEnd).Text));
            try
            {
                Clipboard.SetText(joined);
                UpdatePlaceholdersAndStatus("已复制段落内容");
            }
            catch { }
        }

        private void DeleteTargetParagraph_Click(object sender, RoutedEventArgs e)
        {
            BlockFormatPopup.IsOpen = false;
            List<Paragraph> targets = GetTargetParagraphsForBlockCommand();
            if (targets.Count == 0 || ContentRichBox.Document == null) return;

            PrepareUndoBeforeCommand();
            foreach (Paragraph p in targets)
            {
                ContentRichBox.Document.Blocks.Remove(p);
            }
            if (ContentRichBox.Document.Blocks.Count == 0)
            {
                ContentRichBox.Document.Blocks.Add(new Paragraph());
            }

            RefreshBlockVisualsAndOverlay();
            SyncNoteFromRichBoxAndSave();
            ContentRichBox.Focus();
        }

        private void ContentRichBox_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            // 检测是否直接点击了左侧待办复选框 (☐ / ☑)
            System.Windows.Point pt = e.GetPosition(MarkerOverlay);
            Paragraph hitTodo = MarkerOverlay.HitTestTodoCheckbox(pt);
            if (hitTodo != null)
            {
                PrepareUndoBeforeCommand();
                string curKind = RichNoteHelper.GetBlockKind(hitTodo);
                RichNoteHelper.SetBlockKind(hitTodo, curKind == BlockKinds.TodoDone ? BlockKinds.Todo : BlockKinds.TodoDone);
                RefreshBlockVisualsAndOverlay();
                SyncNoteFromRichBoxAndSave();
                e.Handled = true;
            }
        }

        private void ContentRichBox_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (ContentRichBox.Document == null || ContentRichBox.CaretPosition == null)
                return;

            ModifierKeys mods = Keyboard.Modifiers;
            Paragraph p = ContentRichBox.CaretPosition.Paragraph;

            // 1. 行首输入 Markdown 快捷前缀 + 空格 → 自动转为标题 / 列表 / 待办 / 引用 / 代码块
            if (e.Key == Key.Space && mods == ModifierKeys.None && ContentRichBox.Selection.IsEmpty && p != null)
            {
                if (RichNoteHelper.GetBlockKind(p) == BlockKinds.Body)
                {
                    string prefix = new TextRange(p.ContentStart, ContentRichBox.CaretPosition).Text ?? "";
                    string matchedKind = null;
                    if (prefix == "#") matchedKind = BlockKinds.H1;
                    else if (prefix == "##") matchedKind = BlockKinds.H2;
                    else if (prefix == "###") matchedKind = BlockKinds.H3;
                    else if (prefix == "-" || prefix == "*") matchedKind = BlockKinds.Bullet;
                    else if (prefix == "1.") matchedKind = BlockKinds.Numbered;
                    else if (prefix == "[]" || prefix == "[ ]") matchedKind = BlockKinds.Todo;
                    else if (prefix == "[x]" || prefix == "[X]") matchedKind = BlockKinds.TodoDone;
                    else if (prefix == ">") matchedKind = BlockKinds.Quote;
                    else if (prefix == "```") matchedKind = BlockKinds.Code;

                    if (matchedKind != null)
                    {
                        // 先把含空格的原始文本（如 "# "）记入撤销步，这样按 Ctrl+Z 可直接退回纯文本 "# "
                        _suppressEditorEvents = true;
                        try
                        {
                            ContentRichBox.CaretPosition.InsertTextInRun(" ");
                        }
                        finally
                        {
                            _suppressEditorEvents = false;
                        }
                        RecordUndoSnapshot(true);

                        _suppressEditorEvents = true;
                        try
                        {
                            new TextRange(p.ContentStart, p.ContentEnd).Text =
                                (new TextRange(p.ContentStart, p.ContentEnd).Text ?? "").Substring(prefix.Length + 1);
                            ContentRichBox.CaretPosition = p.ContentStart;
                        }
                        finally
                        {
                            _suppressEditorEvents = false;
                        }

                        RichNoteHelper.SetBlockKind(p, matchedKind);
                        RefreshBlockVisualsAndOverlay();
                        SyncNoteFromRichBoxAndSave();
                        e.Handled = true;
                        return;
                    }
                }
            }

            // 2. 回车键智能续接与退出列表/标题/代码块
            if (e.Key == Key.Return && mods == ModifierKeys.None && ContentRichBox.Selection.IsEmpty && p != null)
            {
                string kind = RichNoteHelper.GetBlockKind(p);
                int indent = RichNoteHelper.GetBlockIndent(p);
                string lineText = new TextRange(p.ContentStart, p.ContentEnd).Text ?? "";

                // 行首输入 ``` 直接按回车也进入代码块
                if (kind == BlockKinds.Body && lineText.Trim() == "```")
                {
                    PrepareUndoBeforeCommand();
                    new TextRange(p.ContentStart, p.ContentEnd).Text = "";
                    RichNoteHelper.SetBlockKind(p, BlockKinds.Code);
                    RefreshBlockVisualsAndOverlay();
                    SyncNoteFromRichBoxAndSave();
                    e.Handled = true;
                    return;
                }

                // 在空的列表项或引用项上按回车 → 自动退出回普通正文 T
                if ((BlockKinds.IsListLike(kind) || kind == BlockKinds.Quote) && string.IsNullOrEmpty(lineText))
                {
                    PrepareUndoBeforeCommand();
                    RichNoteHelper.SetBlockKind(p, BlockKinds.Body);
                    RichNoteHelper.SetBlockIndent(p, 0);
                    RefreshBlockVisualsAndOverlay();
                    SyncNoteFromRichBoxAndSave();
                    e.Handled = true;
                    return;
                }

                // 在代码块末尾连续空行按回车 → 退出代码块
                if (kind == BlockKinds.Code && string.IsNullOrEmpty(lineText))
                {
                    Paragraph prevP = p.PreviousBlock as Paragraph;
                    if (prevP != null && RichNoteHelper.GetBlockKind(prevP) == BlockKinds.Code &&
                        string.IsNullOrEmpty(new TextRange(prevP.ContentStart, prevP.ContentEnd).Text))
                    {
                        PrepareUndoBeforeCommand();
                        RichNoteHelper.SetBlockKind(p, BlockKinds.Body);
                        RichNoteHelper.SetBlockIndent(p, 0);
                        RefreshBlockVisualsAndOverlay();
                        SyncNoteFromRichBoxAndSave();
                        e.Handled = true;
                        return;
                    }
                }

                // 非空特殊段落按回车后，为新生成的下一段设置合理类型
                if (kind != BlockKinds.Body || indent > 0)
                {
                    PrepareUndoBeforeCommand();
                    bool atEndOfPara = string.IsNullOrEmpty(new TextRange(ContentRichBox.CaretPosition, p.ContentEnd).Text);
                    string nextParaKind = BlockKinds.IsHeading(kind)
                        ? (atEndOfPara ? BlockKinds.Body : kind)
                        : (kind == BlockKinds.TodoDone ? BlockKinds.Todo : kind);
                    int nextIndent = BlockKinds.IsHeading(kind) ? 0 : indent;

                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        Paragraph newP = ContentRichBox.CaretPosition != null ? ContentRichBox.CaretPosition.Paragraph : null;
                        if (newP != null && newP != p)
                        {
                            RichNoteHelper.SetBlockKind(newP, nextParaKind);
                            RichNoteHelper.SetBlockIndent(newP, nextIndent);
                        }
                        RefreshBlockVisualsAndOverlay();
                        SyncNoteFromRichBoxAndSave();
                    }), DispatcherPriority.Input);
                }
                return;
            }

            // 3. 段首按退格键 Backspace → 先减少缩进或退回普通正文 T，而不是直接合并吞掉上一行
            if (e.Key == Key.Back && mods == ModifierKeys.None && ContentRichBox.Selection.IsEmpty && p != null)
            {
                string beforeCaret = new TextRange(p.ContentStart, ContentRichBox.CaretPosition).Text ?? "";
                if (beforeCaret.Length == 0)
                {
                    int indent = RichNoteHelper.GetBlockIndent(p);
                    string kind = RichNoteHelper.GetBlockKind(p);
                    if (indent > 0)
                    {
                        PrepareUndoBeforeCommand();
                        RichNoteHelper.SetBlockIndent(p, indent - 1);
                        RefreshBlockVisualsAndOverlay();
                        SyncNoteFromRichBoxAndSave();
                        e.Handled = true;
                        return;
                    }
                    if (kind != BlockKinds.Body)
                    {
                        PrepareUndoBeforeCommand();
                        RichNoteHelper.SetBlockKind(p, BlockKinds.Body);
                        RefreshBlockVisualsAndOverlay();
                        SyncNoteFromRichBoxAndSave();
                        e.Handled = true;
                        return;
                    }
                }
            }

            // 4. Tab / Shift+Tab 调整列表与段落多级缩进（代码块内输入 4 空格）
            if (e.Key == Key.Tab && (mods == ModifierKeys.None || mods == ModifierKeys.Shift) && p != null)
            {
                bool shift = (mods == ModifierKeys.Shift);
                string kind = RichNoteHelper.GetBlockKind(p);

                if (!ContentRichBox.Selection.IsEmpty || BlockKinds.IsListLike(kind) || shift)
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

        #endregion

        #region Keyword Highlighting & Floating Selection Bar

        private void ContentRichBox_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            Dispatcher.BeginInvoke(new Action(UpdateSelectionMarkerPopup), DispatcherPriority.Input);
        }

        private void ContentRichBox_PreviewKeyUp(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.LeftShift || e.Key == Key.RightShift ||
                e.Key == Key.Left || e.Key == Key.Right || e.Key == Key.Up || e.Key == Key.Down)
            {
                UpdateSelectionMarkerPopup();
            }
            else if (ContentRichBox.Selection.IsEmpty && SelectionMarkerPopup.IsOpen)
            {
                SelectionMarkerPopup.IsOpen = false;
            }
        }

        private void ContentRichBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            if (SelectionMarkerPopup.IsOpen && !SelectionMarkerPopup.IsMouseOver)
            {
                SelectionMarkerPopup.IsOpen = false;
            }
        }

        private void UpdateSelectionMarkerPopup()
        {
            if (ContentRichBox == null || ContentRichBox.Selection == null || ContentRichBox.Selection.IsEmpty)
            {
                SelectionMarkerPopup.IsOpen = false;
                return;
            }

            string selText = ContentRichBox.Selection.Text;
            if (string.IsNullOrWhiteSpace(selText))
            {
                SelectionMarkerPopup.IsOpen = false;
                return;
            }

            try
            {
                Rect startRect = ContentRichBox.Selection.Start.GetCharacterRect(LogicalDirection.Forward);
                Rect endRect = ContentRichBox.Selection.End.GetCharacterRect(LogicalDirection.Backward);

                if (double.IsInfinity(startRect.Top) || double.IsNaN(startRect.Top))
                {
                    SelectionMarkerPopup.IsOpen = false;
                    return;
                }

                double anchorX = Math.Max(8.0, Math.Min(ContentRichBox.ActualWidth - 290.0, (startRect.Left + endRect.Left) * 0.5 - 110.0));
                double anchorY = startRect.Top - 48.0;
                if (anchorY < -8.0)
                    anchorY = Math.Min(ContentRichBox.ActualHeight - 10.0, endRect.Bottom + 4.0);

                SelectionMarkerPopup.HorizontalOffset = anchorX;
                SelectionMarkerPopup.VerticalOffset = anchorY;
                SelectionMarkerPopup.IsOpen = true;
            }
            catch
            {
                SelectionMarkerPopup.IsOpen = false;
            }
        }

        private void ApplyHighlightBgToSelection(string bgId)
        {
            if (_currentNote == null || ContentRichBox.Selection.IsEmpty)
                return;

            PrepareUndoBeforeCommand();
            _lastUsedBgId = bgId;
            SolidColorBrush targetBrush = RichNoteHelper.GetBgBrush(bgId, IsCurrentThemeDark);
            object existing = ContentRichBox.Selection.GetPropertyValue(TextElement.BackgroundProperty);
            SolidColorBrush existingScb = existing as SolidColorBrush;

            if (existingScb != null && targetBrush != null && existingScb.Color == targetBrush.Color)
            {
                ContentRichBox.Selection.ApplyPropertyValue(TextElement.BackgroundProperty, null);
            }
            else
            {
                ContentRichBox.Selection.ApplyPropertyValue(TextElement.BackgroundProperty, targetBrush);
            }

            SelectionMarkerPopup.IsOpen = false;
            SyncNoteFromRichBoxAndSave();
            ContentRichBox.Focus();
        }

        private void ApplyHighlightFgToSelection(string fgId)
        {
            if (_currentNote == null || ContentRichBox.Selection.IsEmpty)
                return;

            PrepareUndoBeforeCommand();
            SolidColorBrush targetBrush = RichNoteHelper.GetFgBrush(fgId, IsCurrentThemeDark);
            object existing = ContentRichBox.Selection.GetPropertyValue(TextElement.ForegroundProperty);
            SolidColorBrush existingScb = existing as SolidColorBrush;

            if (existingScb != null && targetBrush != null && existingScb.Color == targetBrush.Color)
            {
                ContentRichBox.Selection.ApplyPropertyValue(TextElement.ForegroundProperty, DependencyProperty.UnsetValue);
            }
            else
            {
                ContentRichBox.Selection.ApplyPropertyValue(TextElement.ForegroundProperty, targetBrush);
            }

            SelectionMarkerPopup.IsOpen = false;
            SyncNoteFromRichBoxAndSave();
            ContentRichBox.Focus();
        }

        private void ToggleBoldOnSelection()
        {
            if (_currentNote == null || ContentRichBox.Selection.IsEmpty)
                return;

            PrepareUndoBeforeCommand();
            object cur = ContentRichBox.Selection.GetPropertyValue(TextElement.FontWeightProperty);
            bool isBold = (cur is FontWeight) && ((FontWeight)cur == FontWeights.Bold);
            ContentRichBox.Selection.ApplyPropertyValue(
                TextElement.FontWeightProperty,
                isBold ? DependencyProperty.UnsetValue : (object)FontWeights.Bold);

            SyncNoteFromRichBoxAndSave();
            ContentRichBox.Focus();
        }

        private void ToggleUnderlineOnSelection()
        {
            if (_currentNote == null || ContentRichBox.Selection.IsEmpty)
                return;

            PrepareUndoBeforeCommand();
            object cur = ContentRichBox.Selection.GetPropertyValue(Inline.TextDecorationsProperty);
            bool hasUnder = (cur is TextDecorationCollection) && ((TextDecorationCollection)cur).Count > 0;
            ContentRichBox.Selection.ApplyPropertyValue(
                Inline.TextDecorationsProperty,
                hasUnder ? DependencyProperty.UnsetValue : (object)TextDecorations.Underline);

            SyncNoteFromRichBoxAndSave();
            ContentRichBox.Focus();
        }

        private void ClearMarksOnSelection()
        {
            if (_currentNote == null || ContentRichBox.Selection.IsEmpty)
                return;

            PrepareUndoBeforeCommand();
            ContentRichBox.Selection.ApplyPropertyValue(TextElement.BackgroundProperty, null);
            ContentRichBox.Selection.ApplyPropertyValue(TextElement.ForegroundProperty, DependencyProperty.UnsetValue);
            ContentRichBox.Selection.ApplyPropertyValue(TextElement.FontWeightProperty, DependencyProperty.UnsetValue);
            ContentRichBox.Selection.ApplyPropertyValue(Inline.TextDecorationsProperty, DependencyProperty.UnsetValue);

            SelectionMarkerPopup.IsOpen = false;
            SyncNoteFromRichBoxAndSave();
            ReloadCurrentRichDocumentPreservingScroll();
            ContentRichBox.Focus();
        }

        private void CtxHighlightBg_Click(object sender, RoutedEventArgs e)
        {
            FrameworkElement fe = sender as FrameworkElement;
            string bgId = fe != null && fe.Tag != null ? fe.Tag.ToString() : "yellow";
            ApplyHighlightBgToSelection(bgId);
        }

        private void CtxHighlightFg_Click(object sender, RoutedEventArgs e)
        {
            FrameworkElement fe = sender as FrameworkElement;
            string fgId = fe != null && fe.Tag != null ? fe.Tag.ToString() : "red";
            ApplyHighlightFgToSelection(fgId);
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

        private void BottomMarkerBtn_Click(object sender, RoutedEventArgs e)
        {
            if (!ContentRichBox.Selection.IsEmpty && !string.IsNullOrWhiteSpace(ContentRichBox.Selection.Text))
            {
                ApplyHighlightBgToSelection(_lastUsedBgId ?? "yellow");
            }
            else
            {
                UpdatePlaceholdersAndStatus("💡 请先用鼠标选中要标记的关键字，即可涂荧光笔或按 Ctrl+H 标记");
                ContentRichBox.Focus();
            }
        }

        private void MarkerAllSameWordBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_currentNote == null || ContentRichBox.Selection.IsEmpty)
                return;

            string keyword = (ContentRichBox.Selection.Text ?? string.Empty).Trim();
            if (keyword.Length == 0 || keyword.IndexOf('\n') >= 0 || keyword.IndexOf('\r') >= 0)
            {
                UpdatePlaceholdersAndStatus("请选中单个词或单行短语再使用「全文同词」标记");
                return;
            }

            string plainText;
            List<TextMarkSpan> marks;
            List<ParagraphBlockMeta> lineBlocks;
            RichNoteHelper.ExtractFromRichTextBox(ContentRichBox, out plainText, out marks, out lineBlocks);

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

            SelectionMarkerPopup.IsOpen = false;
            if (hitCount > 0)
            {
                PrepareUndoBeforeCommand();
                _currentNote.Content = plainText;
                _currentNote.Marks = marks;
                _currentNote.LineBlocks = lineBlocks;
                _currentNote.Touch();
                ReloadCurrentRichDocumentPreservingScroll();
                RecordUndoSnapshot(true);
                _app.Manager.Save();
                _app.Manager.NotifyContentUpdated();
                UpdatePlaceholdersAndStatus(string.Format("✨ 已在全文高亮标记 {0} 处「{1}」（可按 Ctrl+Z 撤销）", hitCount, keyword));
            }
            ContentRichBox.Focus();
        }

        private void ReloadCurrentRichDocumentPreservingScroll()
        {
            if (_currentNote == null) return;
            double vOffset = ContentRichBox.VerticalOffset;
            _suppressEditorEvents = true;
            try
            {
                RichNoteHelper.LoadIntoRichTextBox(
                    ContentRichBox,
                    _currentNote.Content,
                    _currentNote.Marks,
                    _currentNote.LineBlocks,
                    CurrentBaseFontSize,
                    CurrentLineSpacingMult,
                    IsCurrentThemeDark);
            }
            finally
            {
                _suppressEditorEvents = false;
            }
            ContentRichBox.ScrollToVerticalOffset(vOffset);
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (MarkerOverlay != null)
                    MarkerOverlay.InvalidateVisual();
            }), DispatcherPriority.Render);
        }

        #endregion

        public void ApplyTypographySettings()
        {
            AppSettings s = _app.Manager.Settings;
            string familyStr = string.IsNullOrWhiteSpace(s.EditorFontFamily)
                ? "STXihei, DengXian, Microsoft YaHei"
                : s.EditorFontFamily;
            double fontSize = CurrentBaseFontSize;
            double lineHeight = CurrentLineHeight;

            try
            {
                System.Windows.Media.FontFamily ff = new System.Windows.Media.FontFamily(familyStr);
                TitleTextBox.FontFamily = ff;
                TitlePlaceholder.FontFamily = ff;
                ContentRichBox.FontFamily = ff;
                ContentPlaceholder.FontFamily = ff;
            }
            catch { }

            TitleTextBox.FontSize = fontSize + 3.0;
            TitlePlaceholder.FontSize = fontSize + 1.5;

            ContentRichBox.FontSize = fontSize;
            RefreshBlockVisualsAndOverlay();

            ContentPlaceholder.FontSize = Math.Max(13.0, fontSize - 0.5);
            ContentPlaceholder.LineHeight = lineHeight;

            int roundedPx = (int)Math.Round(fontSize);
            if (QuickFontSizeResetBtn != null)
                QuickFontSizeResetBtn.Content = roundedPx + "px";
            if (PopupFontSizeValueText != null)
                PopupFontSizeValueText.Text = roundedPx + " px";

            SyncTypographyPopupControls();
            _app.RefreshAllDesktopStickies();
        }

        private void EnsureTypographyPopupListLoaded()
        {
            if (_typographyFontsLoaded)
                return;

            _typographyFontsLoaded = true;
            _allFontOptions = new List<FontOption>(App.CuratedFonts);

            try
            {
                XmlLanguage zhLang = XmlLanguage.GetLanguage("zh-cn");
                var existingSources = new HashSet<string>(
                    _allFontOptions.Select(f => f.FontFamilyValue.Split(',')[0].Trim()),
                    StringComparer.OrdinalIgnoreCase);

                var extras = new List<FontOption>();
                foreach (var fam in Fonts.SystemFontFamilies)
                {
                    string zhName;
                    if (fam.FamilyNames.TryGetValue(zhLang, out zhName) &&
                        !string.IsNullOrWhiteSpace(zhName) &&
                        !existingSources.Contains(fam.Source))
                    {
                        extras.Add(new FontOption
                        {
                            DisplayName = zhName,
                            FontFamilyValue = fam.Source
                        });
                    }
                }
                _allFontOptions.AddRange(extras.OrderBy(f => f.DisplayName));
            }
            catch { }

            PopupFontListBox.ItemsSource = _allFontOptions;
        }

        private void SyncTypographyPopupControls()
        {
            if (_suppressTypographyPopupEvents)
                return;

            _suppressTypographyPopupEvents = true;
            try
            {
                AppSettings s = _app.Manager.Settings;
                if (FontSizeSlider != null)
                    FontSizeSlider.Value = Math.Round(s.EditorFontSize);

                if (LineSpaceCompactBtn != null)
                    LineSpaceCompactBtn.IsChecked = Math.Abs(s.EditorLineSpacingMultiplier - 1.55) < 0.12;
                if (LineSpaceComfyBtn != null)
                    LineSpaceComfyBtn.IsChecked = Math.Abs(s.EditorLineSpacingMultiplier - 1.85) < 0.12;
                if (LineSpaceLooseBtn != null)
                    LineSpaceLooseBtn.IsChecked = Math.Abs(s.EditorLineSpacingMultiplier - 2.15) < 0.12;

                if (PopupFontListBox != null && _allFontOptions != null)
                {
                    FontOption match = _allFontOptions.FirstOrDefault(
                        f => string.Equals(f.FontFamilyValue, s.EditorFontFamily, StringComparison.OrdinalIgnoreCase));
                    if (match != null)
                        PopupFontListBox.SelectedItem = match;
                }
            }
            finally
            {
                _suppressTypographyPopupEvents = false;
            }
        }

        private void ChangeFontSizeBy(double delta)
        {
            double next = Math.Max(12.0, Math.Min(28.0, Math.Round(_app.Manager.Settings.EditorFontSize + delta)));
            SetFontSize(next);
        }

        private void SetFontSize(double nextSize)
        {
            double clamped = Math.Max(12.0, Math.Min(28.0, nextSize));
            _app.Manager.Settings.EditorFontSize = clamped;
            ApplyTypographySettings();
            _app.Manager.Save();
            UpdatePlaceholdersAndStatus(string.Format("字号 {0} px", (int)Math.Round(clamped)));
        }

        private void FontMenuBtn_Click(object sender, RoutedEventArgs e)
        {
            EnsureTypographyPopupListLoaded();
            SyncTypographyPopupControls();
            TypographyPopup.IsOpen = !TypographyPopup.IsOpen;
        }

        private void FontSizeDecreaseBtn_Click(object sender, RoutedEventArgs e)
        {
            ChangeFontSizeBy(-1.0);
        }

        private void FontSizeIncreaseBtn_Click(object sender, RoutedEventArgs e)
        {
            ChangeFontSizeBy(1.0);
        }

        private void FontSizeResetBtn_Click(object sender, RoutedEventArgs e)
        {
            SetFontSize(16.0);
        }

        private void FontSizeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_suppressTypographyPopupEvents || !IsLoaded)
                return;
            SetFontSize(Math.Round(e.NewValue));
        }

        private void LineSpacingOption_Click(object sender, RoutedEventArgs e)
        {
            ToggleButton btn = sender as ToggleButton;
            double mult;
            if (btn != null && btn.Tag != null &&
                double.TryParse(btn.Tag.ToString(), System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out mult))
            {
                _app.Manager.Settings.EditorLineSpacingMultiplier = mult;
                ApplyTypographySettings();
                _app.Manager.Save();
            }
        }

        private void PopupFontListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressTypographyPopupEvents)
                return;

            FontOption opt = PopupFontListBox.SelectedItem as FontOption;
            if (opt != null)
            {
                _app.Manager.Settings.EditorFontFamily = opt.FontFamilyValue;
                ApplyTypographySettings();
                _app.Manager.Save();
            }
        }

        private void ThemeMenuBtn_Click(object sender, RoutedEventArgs e)
        {
            ContextMenu menu = new ContextMenu();
            foreach (ThemeOption opt in App.AvailableThemes)
            {
                ThemeOption captured = opt;
                bool active = string.Equals(_app.Manager.Settings.ThemeId, captured.Id, StringComparison.OrdinalIgnoreCase);
                MenuItem item = new MenuItem
                {
                    Header = (active ? "✓ " : "    ") + captured.Name
                };
                item.Click += (senderObj, args) => _app.SetTheme(captured.Id);
                menu.Items.Add(item);
            }

            menu.PlacementTarget = ThemeMenuBtn;
            menu.Placement = PlacementMode.Bottom;
            menu.IsOpen = true;
        }

        public void OnThemeUpdated()
        {
            UpdateSwatchSelectionVisual();
            FlushPendingSave();
            ReloadCurrentRichDocumentPreservingScroll();
        }

        private void ContentTextBox_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if ((Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
            {
                double step = e.Delta > 0 ? 1.0 : -1.0;
                double next = Math.Max(12.0, Math.Min(28.0, _app.Manager.Settings.EditorFontSize + step));
                _app.Manager.Settings.EditorFontSize = next;
                ApplyTypographySettings();
                _app.Manager.Save();
                UpdatePlaceholdersAndStatus(string.Format("字号 {0} px", (int)Math.Round(next)));
                e.Handled = true;
            }
        }

        private void OnPreviewPasteCanExecute(object sender, CanExecuteRoutedEventArgs e)
        {
            if (e.Command == ApplicationCommands.Paste)
            {
                if (Clipboard.ContainsText() || Clipboard.ContainsImage() || Clipboard.ContainsFileDropList())
                {
                    e.CanExecute = true;
                    e.Handled = true;
                }
            }
        }

        private void OnPreviewPasteExecuted(object sender, ExecutedRoutedEventArgs e)
        {
            if (e.Command == ApplicationCommands.Paste)
            {
                if (TryPasteImageFromClipboard())
                {
                    e.Handled = true;
                    return;
                }

                if (Clipboard.ContainsText())
                {
                    PasteCleanPlainText(Clipboard.GetText());
                    e.Handled = true;
                }
            }
        }

        private void PasteCleanPlainText(string rawText)
        {
            if (string.IsNullOrEmpty(rawText))
                return;

            string clean = rawText.Replace("\r\n", "\n").Replace("\r", "\n");
            InsertPlainTextAtSelection(clean);
        }

        private void InsertPlainTextAtSelection(string text)
        {
            if (string.IsNullOrEmpty(text))
                return;

            PrepareUndoBeforeCommand();
            string normalized = text.Replace("\r\n", "\n").Replace("\r", "\n");
            string[] lines = normalized.Split('\n');

            _suppressEditorEvents = true;
            try
            {
                if (!ContentRichBox.Selection.IsEmpty)
                    ContentRichBox.Selection.Text = string.Empty;

                Paragraph startPara = ContentRichBox.CaretPosition != null ? ContentRichBox.CaretPosition.Paragraph : null;
                string inheritKind = (startPara != null && RichNoteHelper.GetBlockKind(startPara) == BlockKinds.Code)
                    ? BlockKinds.Code
                    : BlockKinds.Body;

                TextPointer ptr = ContentRichBox.CaretPosition;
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

                ContentRichBox.CaretPosition = ptr;
            }
            finally
            {
                _suppressEditorEvents = false;
            }

            RefreshBlockVisualsAndOverlay();
            SyncNoteFromRichBoxAndSave(true);
            ContentRichBox.Focus();
        }

        private bool TryPasteImageFromClipboard()
        {
            if (_currentNote == null)
                return false;

            try
            {
                if (!Clipboard.ContainsText() && Clipboard.ContainsImage())
                {
                    BitmapSource clipImg = Clipboard.GetImage();
                    if (clipImg != null)
                    {
                        _app.Manager.AttachWpfBitmapSource(_currentNote, clipImg);
                        RefreshThumbnailStrip();
                        UpdatePlaceholdersAndStatus("✅ 已将剪贴板截图添加到下方缩略图栏");
                        return true;
                    }
                }

                if (Clipboard.ContainsFileDropList())
                {
                    var files = Clipboard.GetFileDropList();
                    int added = 0;
                    foreach (string f in files)
                    {
                        if (_app.Manager.AttachExternalImageFile(_currentNote, f) != null)
                            added++;
                    }
                    if (added > 0)
                    {
                        RefreshThumbnailStrip();
                        UpdatePlaceholdersAndStatus(string.Format("✅ 已添加 {0} 张图片到缩略图栏", added));
                        return true;
                    }
                }
            }
            catch { }

            return false;
        }

        private void Window_DragOver(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                e.Effects = DragDropEffects.Copy;
                e.Handled = true;
            }
        }

        private void Window_Drop(object sender, DragEventArgs e)
        {
            if (_currentNote == null || !e.Data.GetDataPresent(DataFormats.FileDrop))
                return;

            string[] files = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (files == null) return;

            int added = 0;
            foreach (string f in files)
            {
                if (_app.Manager.AttachExternalImageFile(_currentNote, f) != null)
                    added++;
            }

            if (added > 0)
            {
                RefreshThumbnailStrip();
                UpdatePlaceholdersAndStatus(string.Format("✅ 已拖入 {0} 张图片", added));
            }
        }

        private void ApplySettingsToWindow()
        {
            AppSettings s = _app.Manager.Settings;
            Width = Math.Max(MinWidth, s.EditorWidth);
            Height = Math.Max(MinHeight, s.EditorHeight);

            if (s.HasEditorBounds)
            {
                System.Windows.Point clamped = ScreenHelper.ClampToVirtualScreen(s.EditorLeft, s.EditorTop, Width, Height);
                Left = clamped.X;
                Top = clamped.Y;
            }
            else
            {
                Rect work = SystemParameters.WorkArea;
                Left = Math.Max(work.Left + 30, (work.Width - Width) / 2.0 + work.Left);
                Top = Math.Max(work.Top + 30, (work.Height - Height) / 2.0 + work.Top);
            }

            Topmost = s.EditorTopmost;
            TopmostToggle.IsChecked = s.EditorTopmost;

            ApplySidebarState(s.SidebarCollapsed);
            _isInitializedBounds = true;
        }

        private void SelectInitialNote()
        {
            string lastId = _app.Manager.Settings.LastSelectedNoteId;
            NoteItem found = null;
            if (!string.IsNullOrEmpty(lastId))
                found = _app.Manager.Notes.FirstOrDefault(n => n.Id == lastId);
            if (found == null && _app.Manager.Notes.Count > 0)
                found = _app.Manager.Notes[0];

            if (found != null)
            {
                NotesListBox.SelectedItem = found;
                TopTabsListBox.SelectedItem = found;
                BindNoteToEditor(found);
            }
        }

        private void BuildColorSwatches()
        {
            ColorSwatchesPanel.Children.Clear();
            foreach (ColorTagOption tag in NoteManager.ColorTags)
            {
                System.Windows.Media.Color c = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(tag.Hex);
                SolidColorBrush fill = new SolidColorBrush(c);
                fill.Freeze();

                Border ring = new Border
                {
                    Width = 22,
                    Height = 22,
                    CornerRadius = new CornerRadius(11),
                    Margin = new Thickness(3, 0, 3, 0),
                    Padding = new Thickness(2.2),
                    BorderThickness = new Thickness(1.8),
                    BorderBrush = System.Windows.Media.Brushes.Transparent,
                    Background = System.Windows.Media.Brushes.Transparent,
                    Cursor = Cursors.Hand,
                    Tag = tag.Hex,
                    ToolTip = "标记便签卡片颜色：" + tag.Name
                };

                Ellipse dot = new Ellipse { Fill = fill };
                ring.Child = dot;
                ring.MouseLeftButtonUp += ColorSwatch_Click;
                ColorSwatchesPanel.Children.Add(ring);
            }
        }

        private void UpdateSwatchSelectionVisual()
        {
            string activeHex = _currentNote != null ? _currentNote.AccentHex : "";
            System.Windows.Media.Brush activeBorder = (System.Windows.Media.Brush)Application.Current.Resources["TextPrimaryBrush"];
            foreach (UIElement child in ColorSwatchesPanel.Children)
            {
                Border ring = child as Border;
                if (ring == null) continue;
                bool isMatch = string.Equals(ring.Tag as string, activeHex, StringComparison.OrdinalIgnoreCase);
                ring.BorderBrush = isMatch ? activeBorder : System.Windows.Media.Brushes.Transparent;
            }
        }

        private void ColorSwatch_Click(object sender, MouseButtonEventArgs e)
        {
            if (_currentNote == null) return;
            Border ring = sender as Border;
            string hex = ring != null ? ring.Tag as string : null;
            if (!string.IsNullOrEmpty(hex))
            {
                _currentNote.AccentHex = hex;
                _currentNote.Touch();
                UpdateSwatchSelectionVisual();
                ScheduleAutoSave();
                _app.Manager.NotifyContentUpdated();
                _app.RefreshDesktopStickyForNote(_currentNote);
            }
        }

        public void SyncIfCurrent(NoteItem note)
        {
            if (note != null && note == _currentNote)
            {
                _suppressEditorEvents = true;
                try
                {
                    PinNoteToggle.IsChecked = note.IsPinned;
                    if (PinDesktopToggle != null)
                        PinDesktopToggle.IsChecked = note.IsDesktopPinned;
                    UpdateEditorReminderButtonLabel();
                    UpdateSwatchSelectionVisual();
                }
                finally
                {
                    _suppressEditorEvents = false;
                }
            }
        }

        private void UpdateEditorReminderButtonLabel()
        {
            if (EditorReminderBtn == null) return;
            if (_currentNote != null && _currentNote.HasActiveReminder)
                EditorReminderBtn.Content = _currentNote.ReminderBadgeText;
            else
                EditorReminderBtn.Content = "⏰ 提醒";
        }

        /// <summary>
        /// 当桌面常驻待办贴修改了同一条便签（如点击打勾待办或输入文字）时，实时同步刷新主面板显示
        /// </summary>
        public void RefreshIfDisplayingNote(NoteItem note)
        {
            if (note == null || note != _currentNote)
                return;

            double vScroll = ContentRichBox.VerticalOffset;
            _suppressEditorEvents = true;
            try
            {
                TitleTextBox.Text = note.Title;
                PinNoteToggle.IsChecked = note.IsPinned;
                if (PinDesktopToggle != null)
                    PinDesktopToggle.IsChecked = note.IsDesktopPinned;
                UpdateEditorReminderButtonLabel();
                UpdateSwatchSelectionVisual();

                RichNoteHelper.LoadIntoRichTextBox(
                    ContentRichBox,
                    note.Content,
                    note.Marks,
                    note.LineBlocks,
                    CurrentBaseFontSize,
                    CurrentLineSpacingMult,
                    IsCurrentThemeDark);
            }
            finally
            {
                _suppressEditorEvents = false;
            }
            ContentRichBox.ScrollToVerticalOffset(vScroll);

            NoteUndoHistory hist = GetCurrentHistory();
            if (hist != null)
                hist.PushTypingStep(CaptureRichSnapshot());

            UpdatePlaceholdersAndStatus("已与桌面待办贴同步");
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (MarkerOverlay != null)
                    MarkerOverlay.InvalidateVisual();
            }), DispatcherPriority.Render);
        }

        public void HandleNoteDeleting(NoteItem toDelete)
        {
            if (toDelete != null && !string.IsNullOrEmpty(toDelete.Id))
                _undoHistories.Remove(toDelete.Id);

            bool wasCurrent = (toDelete == _currentNote);
            if (wasCurrent)
            {
                _hasPendingSave = false;
                _currentNote = null;
            }

            _app.Manager.DeleteNote(toDelete);

            if (wasCurrent && _app.Manager.Notes.Count > 0)
            {
                NotesListBox.SelectedItem = _app.Manager.Notes[0];
                TopTabsListBox.SelectedItem = _app.Manager.Notes[0];
                BindNoteToEditor(_app.Manager.Notes[0]);
            }
        }

        public bool HasBallMovedSinceLastOpen()
        {
            FloatingBallWindow ball = _app.BallWindow;
            if (ball == null || double.IsNaN(_ballPosAtLastOpen.X))
                return false;

            return Math.Abs(ball.Left - _ballPosAtLastOpen.X) > 20.0 ||
                   Math.Abs(ball.Top - _ballPosAtLastOpen.Y) > 20.0;
        }

        public void OpenAndFocus(NoteItem targetNote)
        {
            _collapseTrimTimer.Stop();
            if (WindowState == WindowState.Minimized)
                WindowState = WindowState.Normal;

            bool needReposition = !IsVisible ||
                                  HasBallMovedSinceLastOpen() ||
                                  (!_app.Manager.Settings.EditorTopmost && Win32WindowHelper.IsWindowObscuredByExternalApp(this));

            if (needReposition)
            {
                PositionNearFloatingBall();
            }

            if (!IsVisible)
            {
                Opacity = 1.0;
                Show();
                // Show 之后窗口已绑定到目标显示器 DPI，再精确校准一次坐标防止双屏不同缩放比偏移
                PositionNearFloatingBall();
            }

            if (targetNote != null)
            {
                if (!string.IsNullOrEmpty(SearchTextBox.Text))
                    SearchTextBox.Text = string.Empty;

                NotesListBox.SelectedItem = targetNote;
                TopTabsListBox.SelectedItem = targetNote;
                NotesListBox.ScrollIntoView(targetNote);
                TopTabsListBox.ScrollIntoView(targetNote);
                BindNoteToEditor(targetNote);
            }
            else if (_currentNote == null && _app.Manager.Notes.Count > 0)
            {
                NotesListBox.SelectedItem = _app.Manager.Notes[0];
                TopTabsListBox.SelectedItem = _app.Manager.Notes[0];
                BindNoteToEditor(_app.Manager.Notes[0]);
            }
            else if (_currentNote != null && _thumbnails.Count == 0 && _currentNote.ImageCount > 0)
            {
                RefreshThumbnailStrip();
            }

            // 跨越 Windows 前台焦点锁，确保即使未开「置顶」也 100% 浮现到所有软件最上层
            Win32WindowHelper.ForceBringToFront(this, _app.Manager.Settings.EditorTopmost);
            ContentRichBox.Focus();
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (MarkerOverlay != null)
                    MarkerOverlay.InvalidateVisual();
            }), DispatcherPriority.Render);
        }

        private void PositionNearFloatingBall()
        {
            FloatingBallWindow ball = _app.BallWindow;
            if (ball == null || !ball.IsLoaded)
                return;

            Rect work = ScreenHelper.GetWorkAreaForWindow(ball);
            double winW = Width > 100 ? Width : ActualWidth;
            double winH = Height > 100 ? Height : ActualHeight;

            const double outerOffset = 10.0;
            double ballCenterX = ball.Left + ball.Width * 0.5;
            double screenCenterX = work.Left + work.Width * 0.5;

            double targetX;
            if (ballCenterX >= screenCenterX)
            {
                targetX = ball.Left + outerOffset - winW;
                if (targetX < work.Left - 6)
                {
                    double rightTry = ball.Left + ball.Width - outerOffset;
                    targetX = (rightTry + winW <= work.Right + 6)
                        ? rightTry
                        : Math.Max(work.Left - 6, work.Right - winW + 6);
                }
            }
            else
            {
                targetX = ball.Left + ball.Width - outerOffset;
                if (targetX + winW > work.Right + 6)
                {
                    double leftTry = ball.Left + outerOffset - winW;
                    targetX = (leftTry >= work.Left - 6)
                        ? leftTry
                        : Math.Max(work.Left - 6, work.Right - winW + 6);
                }
            }

            double targetY = ball.Top - 16.0;
            if (targetY + winH > work.Bottom + 6)
                targetY = work.Bottom - winH + 6;
            if (targetY < work.Top - 6)
                targetY = work.Top - 6;

            Left = targetX;
            Top = targetY;
            _ballPosAtLastOpen = new System.Windows.Point(ball.Left, ball.Top);
        }

        public void FocusTitleOrContent()
        {
            ContentRichBox.Focus();
            ContentRichBox.CaretPosition = ContentRichBox.Document.ContentEnd;
        }

        public void CollapseToBall()
        {
            SelectionMarkerPopup.IsOpen = false;
            TypographyPopup.IsOpen = false;
            BlockFormatPopup.IsOpen = false;
            if (EditorReminderPopup != null)
                EditorReminderPopup.IsOpen = false;
            FlushPendingSave();
            _thumbnails.Clear();
            ThumbnailStripBorder.Visibility = Visibility.Collapsed;
            Hide();
            if (_app.BallWindow != null)
                Win32WindowHelper.EnsureTopmostNoActivate(_app.BallWindow);
            _collapseTrimTimer.Stop();
            _collapseTrimTimer.Start();
        }

        private void BindNoteToEditor(NoteItem note)
        {
            SelectionMarkerPopup.IsOpen = false;
            BlockFormatPopup.IsOpen = false;
            FlushPendingSave();
            _currentNote = note;
            if (UndoClearBtn != null && note != _lastClearedNote)
                UndoClearBtn.Visibility = Visibility.Collapsed;

            _suppressEditorEvents = true;
            try
            {
                if (note == null)
                {
                    TitleTextBox.Text = string.Empty;
                    RichNoteHelper.LoadIntoRichTextBox(
                        ContentRichBox, string.Empty, null, null, CurrentBaseFontSize, CurrentLineSpacingMult, IsCurrentThemeDark);
                    PinNoteToggle.IsChecked = false;
                    if (PinDesktopToggle != null)
                        PinDesktopToggle.IsChecked = false;
                }
                else
                {
                    TitleTextBox.Text = note.Title;
                    RichNoteHelper.LoadIntoRichTextBox(
                        ContentRichBox, note.Content, note.Marks, note.LineBlocks, CurrentBaseFontSize, CurrentLineSpacingMult, IsCurrentThemeDark);
                    PinNoteToggle.IsChecked = note.IsPinned;
                    if (PinDesktopToggle != null)
                        PinDesktopToggle.IsChecked = note.IsDesktopPinned;
                    _app.Manager.Settings.LastSelectedNoteId = note.Id;
                    if (NotesListBox.SelectedItem != note)
                        NotesListBox.SelectedItem = note;
                    if (TopTabsListBox.SelectedItem != note)
                        TopTabsListBox.SelectedItem = note;
                }
                UpdateEditorReminderButtonLabel();
                RefreshThumbnailStrip();
                UpdatePlaceholdersAndStatus("已自动保存");
                UpdateSwatchSelectionVisual();

                if (note != null)
                {
                    NoteUndoHistory hist = GetCurrentHistory();
                    if (hist != null)
                        hist.EnsureInitialized(CaptureRichSnapshot());
                }
            }
            finally
            {
                _suppressEditorEvents = false;
            }

            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (MarkerOverlay != null)
                    MarkerOverlay.InvalidateVisual();
            }), DispatcherPriority.Render);
        }

        private void SyncNoteFromRichBoxAndSave(bool explicitCommand = true)
        {
            if (_currentNote == null) return;
            string plain;
            List<TextMarkSpan> marks;
            List<ParagraphBlockMeta> lineBlocks;
            RichNoteHelper.ExtractFromRichTextBox(ContentRichBox, out plain, out marks, out lineBlocks);
            _currentNote.Content = plain;
            _currentNote.Marks = marks;
            _currentNote.LineBlocks = lineBlocks;
            _currentNote.Touch();

            if (!_isRestoringHistory && (explicitCommand || !_isImeComposing))
            {
                RecordUndoSnapshot(explicitCommand);
            }

            if (explicitCommand)
            {
                _stickySyncTimer.Stop();
                _app.RefreshDesktopStickyForNote(_currentNote);
            }
            else
            {
                _stickySyncTimer.Stop();
                _stickySyncTimer.Start();
            }
            ScheduleAutoSave();
        }

        private void RefreshThumbnailStrip()
        {
            _thumbnails.Clear();
            if (_currentNote == null || _currentNote.ImageFiles == null || _currentNote.ImageFiles.Count == 0)
            {
                ThumbnailStripBorder.Visibility = Visibility.Collapsed;
                return;
            }

            foreach (string fileName in _currentNote.ImageFiles)
            {
                string fullPath = _app.Manager.GetImageFullPath(fileName);
                BitmapImage thumb = NoteManager.LoadBitmapNoLock(fullPath, 160);
                if (thumb != null)
                {
                    _thumbnails.Add(new NoteThumbnailItem
                    {
                        FileName = fileName,
                        FullPath = fullPath,
                        ThumbnailSource = thumb
                    });
                }
            }

            if (_thumbnails.Count > 0)
            {
                ThumbnailHeaderText.Text = string.Format("🖼 附图 ({0}) · 点击缩略图放大看原图 · 右键可提取文字或删除", _thumbnails.Count);
                ThumbnailStripBorder.Visibility = Visibility.Visible;
            }
            else
            {
                ThumbnailStripBorder.Visibility = Visibility.Collapsed;
            }
        }

        private void InsertRecognizedTextIntoEditor(string recognizedText)
        {
            if (_currentNote == null || string.IsNullOrWhiteSpace(recognizedText))
                return;

            string currentPlain = _currentNote.Content ?? string.Empty;
            if (currentPlain.Length > 0 && !currentPlain.EndsWith("\n"))
            {
                ContentRichBox.CaretPosition = ContentRichBox.Document.ContentEnd;
                InsertPlainTextAtSelection("\n" + recognizedText.Trim());
            }
            else
            {
                InsertPlainTextAtSelection(recognizedText.Trim());
            }
            FlushPendingSave();
        }

        public async Task ProcessCapturedBitmapAsync(Bitmap bmp, bool runOcr, bool attachImage)
        {
            if (bmp == null)
                return;

            if (_currentNote == null)
            {
                NoteItem created = _app.Manager.CreateNote();
                NotesListBox.SelectedItem = created;
                TopTabsListBox.SelectedItem = created;
                BindNoteToEditor(created);
            }

            if (attachImage)
            {
                _app.Manager.AttachDrawingBitmap(_currentNote, bmp);
                RefreshThumbnailStrip();
            }

            if (runOcr)
            {
                UpdatePlaceholdersAndStatus("⏳ 正在高精度离线识别截图文字...");
                try
                {
                    string recognized = await OcrService.RecognizeBitmapAsync(bmp);
                    if (string.IsNullOrWhiteSpace(recognized))
                    {
                        UpdatePlaceholdersAndStatus(attachImage
                            ? "⚠️ 未识别到文字（截图已存入缩略图栏）"
                            : "⚠️ 所选区域未识别到文字");
                    }
                    else
                    {
                        InsertRecognizedTextIntoEditor(recognized);
                        try { Clipboard.SetText(recognized); } catch { }
                        UpdatePlaceholdersAndStatus(string.Format("✅ 已识别录入 {0} 字（同时已复制到剪贴板）", recognized.Length));
                    }
                }
                catch (Exception ex)
                {
                    UpdatePlaceholdersAndStatus("OCR 识别失败：" + ex.Message);
                }
            }
            else if (attachImage)
            {
                UpdatePlaceholdersAndStatus("✅ 截图已添加到下方缩略图栏（点击可放大查看）");
            }
        }

        private async void CaptureOcrBtn_Click(object sender, RoutedEventArgs e)
        {
            FlushPendingSave();
            using (Bitmap bmp = await _app.CaptureScreenRegionAsync(
                "按住左键框选要识别的文字区域 · 松开自动离线识别并录入 · 右键或 Esc 取消"))
            {
                if (bmp != null)
                {
                    await ProcessCapturedBitmapAsync(bmp, true, false);
                }
            }
        }

        private async void CaptureImageBtn_Click(object sender, RoutedEventArgs e)
        {
            FlushPendingSave();
            using (Bitmap bmp = await _app.CaptureScreenRegionAsync(
                "按住左键框选截图区域 · 松开直接存入当前便签缩略图栏 · 右键或 Esc 取消"))
            {
                if (bmp != null)
                {
                    await ProcessCapturedBitmapAsync(bmp, false, true);
                }
            }
        }

        private void AddLocalImageBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_currentNote == null) return;

            OpenFileDialog dlg = new OpenFileDialog
            {
                Title = "选择要添加到便签的图片",
                Filter = "图片文件 (*.png;*.jpg;*.jpeg;*.bmp;*.gif)|*.png;*.jpg;*.jpeg;*.bmp;*.gif",
                Multiselect = true
            };

            if (dlg.ShowDialog(this) == true)
            {
                int added = 0;
                foreach (string file in dlg.FileNames)
                {
                    if (_app.Manager.AttachExternalImageFile(_currentNote, file) != null)
                        added++;
                }
                if (added > 0)
                {
                    RefreshThumbnailStrip();
                    UpdatePlaceholdersAndStatus(string.Format("✅ 已添加 {0} 张图片", added));
                }
            }
        }

        private void OpenImageViewer(NoteThumbnailItem item)
        {
            if (_currentNote == null || item == null)
                return;

            ImageViewerWindow viewer = new ImageViewerWindow(
                _app,
                _currentNote,
                item.FileName,
                recognizedText =>
                {
                    InsertRecognizedTextIntoEditor(recognizedText);
                    UpdatePlaceholdersAndStatus(string.Format("✅ 已从图片提取 {0} 字", recognizedText.Length));
                },
                () =>
                {
                    RefreshThumbnailStrip();
                    UpdatePlaceholdersAndStatus("已删除图片附件");
                });
            viewer.Owner = this;
            viewer.Show();
        }

        private void ThumbnailCard_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            FrameworkElement fe = sender as FrameworkElement;
            NoteThumbnailItem item = fe != null ? fe.DataContext as NoteThumbnailItem : null;
            if (item != null)
            {
                OpenImageViewer(item);
            }
        }

        private void ThumbnailCard_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
        {
            FrameworkElement fe = sender as FrameworkElement;
            NoteThumbnailItem item = fe != null ? fe.DataContext as NoteThumbnailItem : null;
            if (item == null)
                return;

            ContextMenu menu = new ContextMenu();

            MenuItem viewItem = new MenuItem { Header = "🔎  放大查看高清原图" };
            viewItem.Click += (s, args) => OpenImageViewer(item);
            menu.Items.Add(viewItem);

            MenuItem ocrItem = new MenuItem { Header = "🔍  识别图中文字并插入正文" };
            ocrItem.Click += async (s, args) => await RunOcrOnThumbnailAsync(item);
            menu.Items.Add(ocrItem);

            MenuItem copyImgItem = new MenuItem { Header = "📋  复制原图到剪贴板" };
            copyImgItem.Click += (s, args) =>
            {
                BitmapImage full = NoteManager.LoadBitmapNoLock(item.FullPath, 0);
                if (full != null)
                {
                    try
                    {
                        Clipboard.SetImage(full);
                        UpdatePlaceholdersAndStatus("✅ 原图已复制到剪贴板");
                    }
                    catch { }
                }
            };
            menu.Items.Add(copyImgItem);

            MenuItem locateItem = new MenuItem { Header = "📂  在文件夹中定位图片" };
            locateItem.Click += (s, args) =>
            {
                try { Process.Start("explorer.exe", "/select,\"" + item.FullPath + "\""); } catch { }
            };
            menu.Items.Add(locateItem);

            menu.Items.Add(new Separator());

            MenuItem delItem = new MenuItem
            {
                Header = "🗑️  删除这张图片",
                Foreground = (System.Windows.Media.Brush)Application.Current.Resources["DangerTextBrush"]
            };
            delItem.Click += (s, args) => DeleteThumbnailItem(item);
            menu.Items.Add(delItem);

            menu.PlacementTarget = fe;
            menu.IsOpen = true;
            e.Handled = true;
        }

        private async void ThumbQuickOcr_Click(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            FrameworkElement fe = sender as FrameworkElement;
            NoteThumbnailItem item = fe != null ? fe.DataContext as NoteThumbnailItem : null;
            if (item != null)
            {
                await RunOcrOnThumbnailAsync(item);
            }
        }

        private async Task RunOcrOnThumbnailAsync(NoteThumbnailItem item)
        {
            if (item == null || !File.Exists(item.FullPath))
                return;

            UpdatePlaceholdersAndStatus("⏳ 正在高精度离线识别图中文字...");
            try
            {
                string text = await OcrService.RecognizeImageFileAsync(item.FullPath);
                if (string.IsNullOrWhiteSpace(text))
                {
                    UpdatePlaceholdersAndStatus("⚠️ 未在图片中识别到文字");
                }
                else
                {
                    InsertRecognizedTextIntoEditor(text);
                    try { Clipboard.SetText(text); } catch { }
                    UpdatePlaceholdersAndStatus(string.Format("✅ 已识别录入 {0} 字", text.Length));
                }
            }
            catch (Exception ex)
            {
                UpdatePlaceholdersAndStatus("识别出错：" + ex.Message);
            }
        }

        private void ThumbQuickDelete_Click(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            FrameworkElement fe = sender as FrameworkElement;
            NoteThumbnailItem item = fe != null ? fe.DataContext as NoteThumbnailItem : null;
            if (item != null)
            {
                DeleteThumbnailItem(item);
            }
        }

        private void DeleteThumbnailItem(NoteThumbnailItem item)
        {
            if (_currentNote == null || item == null)
                return;

            _app.Manager.RemoveImageFromNote(_currentNote, item.FileName);
            RefreshThumbnailStrip();
            UpdatePlaceholdersAndStatus("已移除图片附件");
        }

        private void UpdatePlaceholdersAndStatus(string prefix)
        {
            TitlePlaceholder.Visibility = string.IsNullOrEmpty(TitleTextBox.Text) ? Visibility.Visible : Visibility.Collapsed;

            string curPlain = _currentNote != null ? (_currentNote.Content ?? string.Empty) : string.Empty;
            bool hasNonBodyBlock = _currentNote != null && _currentNote.LineBlocks != null && _currentNote.LineBlocks.Count > 0;
            ContentPlaceholder.Visibility = (string.IsNullOrEmpty(curPlain) && !hasNonBodyBlock)
                ? Visibility.Visible
                : Visibility.Collapsed;

            int charCount = curPlain.Replace("\r", "").Replace("\n", "").Length;
            StatusTextBlock.Text = string.Format("{0} · {1} 字", prefix, charCount);
        }

        private void ScheduleAutoSave()
        {
            _hasPendingSave = true;
            UpdatePlaceholdersAndStatus("正在保存...");
            _autoSaveTimer.Stop();
            _autoSaveTimer.Start();
        }

        private void AutoSaveTimer_Tick(object sender, EventArgs e)
        {
            _autoSaveTimer.Stop();
            FlushPendingSave();
        }

        public void FlushPendingSave()
        {
            _autoSaveTimer.Stop();
            if (_stickySyncTimer.IsEnabled)
            {
                _stickySyncTimer.Stop();
                if (_currentNote != null)
                    _app.RefreshDesktopStickyForNote(_currentNote);
            }
            if (!_hasPendingSave)
                return;

            _hasPendingSave = false;
            _app.Manager.Save();
            _app.Manager.NotifyContentUpdated();
            UpdatePlaceholdersAndStatus("已自动保存");
        }

        private bool FilterNotePredicate(object obj)
        {
            NoteItem note = obj as NoteItem;
            if (note == null) return false;

            string kw = SearchTextBox != null ? SearchTextBox.Text.Trim() : string.Empty;
            if (string.IsNullOrEmpty(kw))
                return true;

            return (note.Title.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0) ||
                   (note.Content.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0);
        }

        private void HeaderBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount == 2)
            {
                WindowState = (WindowState == WindowState.Maximized) ? WindowState.Normal : WindowState.Maximized;
                return;
            }
            if (e.ButtonState == MouseButtonState.Pressed)
            {
                DragMove();
            }
        }

        private void ToggleSidebarBtn_Click(object sender, RoutedEventArgs e)
        {
            bool nextCollapsed = !_app.Manager.Settings.SidebarCollapsed;
            _app.Manager.Settings.SidebarCollapsed = nextCollapsed;
            ApplySidebarState(nextCollapsed);
            _app.Manager.Save();
        }

        private void ApplySidebarState(bool collapsed)
        {
            if (collapsed)
            {
                SidebarColumn.Width = new GridLength(0);
                SidebarPanel.Visibility = Visibility.Collapsed;
                TopTabBarContainer.Visibility = Visibility.Visible;
                EditorSheetBorder.Margin = new Thickness(20, 10, 20, 18);
                if (_currentNote != null)
                    TopTabsListBox.ScrollIntoView(_currentNote);
            }
            else
            {
                SidebarColumn.Width = new GridLength(282);
                SidebarPanel.Visibility = Visibility.Visible;
                TopTabBarContainer.Visibility = Visibility.Collapsed;
                EditorSheetBorder.Margin = new Thickness(20, 16, 20, 18);
                if (_currentNote != null)
                    NotesListBox.ScrollIntoView(_currentNote);
            }
        }

        private void TopTabsListBox_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            ScrollViewer sv = FindVisualChild<ScrollViewer>(TopTabsListBox);
            if (sv != null)
            {
                sv.ScrollToHorizontalOffset(sv.HorizontalOffset - e.Delta * 0.45);
                e.Handled = true;
            }
        }

        private static T FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
        {
            if (parent == null) return null;
            int count = VisualTreeHelper.GetChildrenCount(parent);
            for (int i = 0; i < count; i++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(parent, i);
                T typed = child as T;
                if (typed != null)
                    return typed;
                T nested = FindVisualChild<T>(child);
                if (nested != null)
                    return nested;
            }
            return null;
        }

        private void TopTabItem_MouseUp(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton == MouseButton.Middle)
            {
                FrameworkElement fe = sender as FrameworkElement;
                NoteItem note = fe != null ? fe.DataContext as NoteItem : null;
                if (note != null)
                {
                    _app.ConfirmAndDeleteNote(this, note);
                    e.Handled = true;
                }
            }
        }

        private void TopTabBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount == 2)
            {
                DependencyObject dep = e.OriginalSource as DependencyObject;
                while (dep != null && dep != TopTabBarContainer)
                {
                    if (dep is ListBoxItem || dep is Button)
                        return;
                    dep = VisualTreeHelper.GetParent(dep);
                }
                NewNoteBtn_Click(sender, e);
                e.Handled = true;
            }
        }

        private void NewNoteBtn_Click(object sender, RoutedEventArgs e)
        {
            if (!string.IsNullOrEmpty(SearchTextBox.Text))
                SearchTextBox.Text = string.Empty;

            NoteItem note = _app.Manager.CreateNote();
            NotesListBox.SelectedItem = note;
            TopTabsListBox.SelectedItem = note;
            NotesListBox.ScrollIntoView(note);
            TopTabsListBox.ScrollIntoView(note);
            BindNoteToEditor(note);
            ContentRichBox.Focus();
        }

        private void CleanEmptyNotesMenu_Click(object sender, RoutedEventArgs e)
        {
            FlushPendingSave();
            int removed = _app.Manager.DeleteEmptyNotes();
            if (_app.Manager.Notes.Count > 0 && !_app.Manager.Notes.Contains(_currentNote))
            {
                NotesListBox.SelectedItem = _app.Manager.Notes[0];
                TopTabsListBox.SelectedItem = _app.Manager.Notes[0];
                BindNoteToEditor(_app.Manager.Notes[0]);
            }
            UpdatePlaceholdersAndStatus(removed > 0 ? string.Format("已清理 {0} 条空白便签", removed) : "没有空白便签");
        }

        private void NotesListBox_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            DependencyObject dep = e.OriginalSource as DependencyObject;
            while (dep != null && dep != NotesListBox)
            {
                if (dep is ListBoxItem)
                    return;
                dep = VisualTreeHelper.GetParent(dep);
            }
            NewNoteBtn_Click(sender, e);
        }

        private void NoteListItem_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
        {
            FrameworkElement fe = sender as FrameworkElement;
            NoteItem note = fe != null ? fe.DataContext as NoteItem : null;
            if (note == null)
                return;

            NotesListBox.SelectedItem = note;
            TopTabsListBox.SelectedItem = note;
            ContextMenu menu = _app.BuildNoteItemContextMenu(note, this);
            menu.PlacementTarget = fe;
            menu.IsOpen = true;
            e.Handled = true;
        }

        private void ListItemQuickPinDesktop_Click(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            FrameworkElement fe = sender as FrameworkElement;
            NoteItem note = fe != null ? fe.DataContext as NoteItem : null;
            if (note == null)
                return;

            _app.SetNoteDesktopPinned(note, !note.IsDesktopPinned);
        }

        private void ListItemQuickPin_Click(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            FrameworkElement fe = sender as FrameworkElement;
            NoteItem note = fe != null ? fe.DataContext as NoteItem : null;
            if (note == null)
                return;

            note.IsPinned = !note.IsPinned;
            note.Touch();
            _app.Manager.ResortNotes();
            _app.Manager.Save();
            SyncIfCurrent(note);
        }

        private void ListItemQuickDelete_Click(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            FrameworkElement fe = sender as FrameworkElement;
            NoteItem note = fe != null ? fe.DataContext as NoteItem : null;
            if (note != null)
            {
                _app.ConfirmAndDeleteNote(this, note);
            }
        }

        private void SearchTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            bool hasText = !string.IsNullOrEmpty(SearchTextBox.Text);
            SearchPlaceholder.Visibility = hasText ? Visibility.Collapsed : Visibility.Visible;
            ClearSearchBtn.Visibility = hasText ? Visibility.Visible : Visibility.Collapsed;
            _notesView.Refresh();
        }

        private void ClearSearchBtn_Click(object sender, RoutedEventArgs e)
        {
            SearchTextBox.Text = string.Empty;
            ContentRichBox.Focus();
        }

        private void TopmostToggle_Click(object sender, RoutedEventArgs e)
        {
            bool isTop = TopmostToggle.IsChecked == true;
            Topmost = isTop;
            _app.Manager.Settings.EditorTopmost = isTop;
            _app.Manager.Save();
        }

        private void CollapseBtn_Click(object sender, RoutedEventArgs e)
        {
            CollapseToBall();
        }

        private void NotesListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            ListBox srcBox = sender as ListBox;
            NoteItem selected = srcBox != null ? srcBox.SelectedItem as NoteItem : NotesListBox.SelectedItem as NoteItem;
            if (selected != null && selected != _currentNote)
            {
                BindNoteToEditor(selected);
            }
        }

        private void TitleTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_suppressEditorEvents || _currentNote == null)
                return;

            _currentNote.Title = TitleTextBox.Text;
            _currentNote.Touch();
            _stickySyncTimer.Stop();
            _stickySyncTimer.Start();
            ScheduleAutoSave();
        }

        private void ContentRichBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_suppressEditorEvents || _isRestoringHistory || _currentNote == null)
                return;

            SyncNoteFromRichBoxAndSave(false);
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (MarkerOverlay != null)
                    MarkerOverlay.InvalidateVisual();
            }), DispatcherPriority.Render);
        }

        private void PinDesktopToggle_Click(object sender, RoutedEventArgs e)
        {
            if (_currentNote == null)
                return;

            bool targetPinned = PinDesktopToggle.IsChecked == true;
            _app.SetNoteDesktopPinned(_currentNote, targetPinned);
            UpdatePlaceholdersAndStatus(targetPinned ? "📍 已钉到桌面常驻显示" : "已从桌面取下常驻贴");
        }

        private void CtxTogglePinDesktop_Click(object sender, RoutedEventArgs e)
        {
            if (_currentNote == null)
                return;

            bool next = !_currentNote.IsDesktopPinned;
            _app.SetNoteDesktopPinned(_currentNote, next);
            UpdatePlaceholdersAndStatus(next ? "📍 已钉到桌面常驻显示" : "已从桌面取下常驻贴");
        }

        private void EditorReminderBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_currentNote == null)
                return;

            ContextMenu menu = _app.BuildReminderContextMenu(_currentNote, () =>
            {
                EditorReminderErrorText.Visibility = Visibility.Collapsed;
                EditorReminderInputBox.Text = DateTime.Now.AddMinutes(30).ToString("HH:mm");
                EditorReminderPopup.IsOpen = true;
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    EditorReminderInputBox.Focus();
                    EditorReminderInputBox.SelectAll();
                }), DispatcherPriority.Input);
            }, this);

            menu.Closed += (s, args) => UpdateEditorReminderButtonLabel();
            menu.PlacementTarget = EditorReminderBtn;
            menu.Placement = PlacementMode.Bottom;
            menu.IsOpen = true;
        }

        private void EditorReminderInputBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Return)
            {
                ConfirmEditorReminderBtn_Click(sender, e);
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                EditorReminderPopup.IsOpen = false;
                e.Handled = true;
            }
        }

        private void ConfirmEditorReminderBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_currentNote == null)
                return;

            DateTime targetLocal;
            string err;
            if (!ReminderService.TryParseUserReminderInput(EditorReminderInputBox.Text, out targetLocal, out err))
            {
                EditorReminderErrorText.Text = err;
                EditorReminderErrorText.Visibility = Visibility.Visible;
                return;
            }

            _app.Reminders.SetReminder(_currentNote, targetLocal);
            _app.RefreshDesktopStickyForNote(_currentNote);
            EditorReminderPopup.IsOpen = false;
            UpdateEditorReminderButtonLabel();
            UpdatePlaceholdersAndStatus("⏰ 已设提醒：" + targetLocal.ToString("MM-dd HH:mm"));
        }

        private void PinNoteToggle_Click(object sender, RoutedEventArgs e)
        {
            if (_currentNote == null)
                return;

            _currentNote.IsPinned = PinNoteToggle.IsChecked == true;
            _currentNote.Touch();
            _app.Manager.ResortNotes();
            NotesListBox.SelectedItem = _currentNote;
            TopTabsListBox.SelectedItem = _currentNote;
            _app.Manager.Save();
        }

        private void EditorContextMenu_Opened(object sender, RoutedEventArgs e)
        {
            SelectionMarkerPopup.IsOpen = false;
            BlockFormatPopup.IsOpen = false;
            _openedBlockMenuFromHandle = false;

            bool hasSelection = !ContentRichBox.Selection.IsEmpty && !string.IsNullOrWhiteSpace(ContentRichBox.Selection.Text);
            bool hasClipImg = Clipboard.ContainsImage();
            NoteUndoHistory hist = GetCurrentHistory();
            CtxUndoItem.IsEnabled = hist != null && hist.CanUndo;
            CtxRedoItem.IsEnabled = hist != null && hist.CanRedo;

            CtxMarkSubMenu.Visibility = hasSelection ? Visibility.Visible : Visibility.Collapsed;
            CtxMarkSeparator.Visibility = hasSelection ? Visibility.Visible : Visibility.Collapsed;

            CtxCutItem.IsEnabled = hasSelection;
            CtxCopyItem.IsEnabled = hasSelection;
            CtxPasteItem.IsEnabled = Clipboard.ContainsText() || hasClipImg || Clipboard.ContainsFileDropList();
            CtxOcrClipboardItem.Visibility = hasClipImg ? Visibility.Visible : Visibility.Collapsed;

            if (_currentNote != null)
            {
                CtxPinItem.Header = _currentNote.IsPinned ? "📌  取消列表置顶" : "📌  置顶当前便签";
                if (CtxPinDesktopItem != null)
                    CtxPinDesktopItem.Header = _currentNote.IsDesktopPinned ? "📍  从桌面取下常驻贴" : "📍  钉到桌面作为常驻待办贴";
            }
        }

        private async void CtxOcrClipboard_Click(object sender, RoutedEventArgs e)
        {
            if (!Clipboard.ContainsImage())
                return;

            BitmapSource src = Clipboard.GetImage();
            if (src == null) return;

            UpdatePlaceholdersAndStatus("⏳ 正在识别剪贴板图片中的文字...");
            try
            {
                PngBitmapEncoder enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(src));
                using (MemoryStream ms = new MemoryStream())
                {
                    enc.Save(ms);
                    ms.Position = 0;
                    using (Bitmap bmp = new Bitmap(ms))
                    {
                        string text = await OcrService.RecognizeBitmapAsync(bmp);
                        if (string.IsNullOrWhiteSpace(text))
                        {
                            UpdatePlaceholdersAndStatus("⚠️ 剪贴板图片中未识别到文字");
                        }
                        else
                        {
                            InsertRecognizedTextIntoEditor(text);
                            UpdatePlaceholdersAndStatus(string.Format("✅ 已从剪贴板图片识别 {0} 字", text.Length));
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                UpdatePlaceholdersAndStatus("识别失败：" + ex.Message);
            }
        }

        private void CtxCut_Click(object sender, RoutedEventArgs e)
        {
            ContentRichBox.Cut();
        }

        private void CtxCopy_Click(object sender, RoutedEventArgs e)
        {
            ContentRichBox.Copy();
        }

        private void CtxPaste_Click(object sender, RoutedEventArgs e)
        {
            if (!TryPasteImageFromClipboard() && Clipboard.ContainsText())
            {
                PasteCleanPlainText(Clipboard.GetText());
            }
        }

        private void CtxSelectAll_Click(object sender, RoutedEventArgs e)
        {
            ContentRichBox.SelectAll();
        }

        private void CtxTogglePin_Click(object sender, RoutedEventArgs e)
        {
            if (_currentNote == null) return;
            PinNoteToggle.IsChecked = !_currentNote.IsPinned;
            PinNoteToggle_Click(sender, e);
        }

        private void CtxDuplicate_Click(object sender, RoutedEventArgs e)
        {
            if (_currentNote == null) return;
            FlushPendingSave();
            NoteItem copy = _app.Manager.DuplicateNote(_currentNote);
            NotesListBox.SelectedItem = copy;
            TopTabsListBox.SelectedItem = copy;
            NotesListBox.ScrollIntoView(copy);
            TopTabsListBox.ScrollIntoView(copy);
            BindNoteToEditor(copy);
        }

        private void ToggleTodoBtn_Click(object sender, RoutedEventArgs e)
        {
            ToggleTodoOnCurrentLine();
        }

        private void ToggleTodoOnCurrentLine()
        {
            if (_currentNote == null || ContentRichBox.Document == null)
                return;

            _openedBlockMenuFromHandle = false;
            List<Paragraph> targets = GetTargetParagraphsForBlockCommand();
            if (targets.Count == 0)
                return;

            PrepareUndoBeforeCommand();
            foreach (Paragraph para in targets)
            {
                StripLegacyTextPrefixIfSwitchingToBlock(para, BlockKinds.Todo);
                string cur = RichNoteHelper.GetBlockKind(para);
                if (cur == BlockKinds.Todo)
                    RichNoteHelper.SetBlockKind(para, BlockKinds.TodoDone);
                else if (cur == BlockKinds.TodoDone)
                    RichNoteHelper.SetBlockKind(para, BlockKinds.Body);
                else
                    RichNoteHelper.SetBlockKind(para, BlockKinds.Todo);
            }

            RefreshBlockVisualsAndOverlay();
            SyncNoteFromRichBoxAndSave();
            ContentRichBox.Focus();
        }

        private static void ReplaceLinePrefix(Paragraph para, int prefixChars, string replacement)
        {
            TextPointer start = para.ContentStart;
            int remaining = prefixChars;
            TextPointer cur = start;
            while (cur != null && remaining > 0 && cur.CompareTo(para.ContentEnd) < 0)
            {
                if (cur.GetPointerContext(LogicalDirection.Forward) == TextPointerContext.Text)
                {
                    string runText = cur.GetTextInRun(LogicalDirection.Forward);
                    int take = Math.Min(remaining, runText.Length);
                    cur = cur.GetPositionAtOffset(take, LogicalDirection.Forward);
                    remaining -= take;
                }
                else
                {
                    cur = cur.GetNextContextPosition(LogicalDirection.Forward);
                }
            }
            if (cur != null)
            {
                TextRange prefixRange = new TextRange(start, cur);
                prefixRange.Text = replacement;
            }
        }

        private void InsertTimeBtn_Click(object sender, RoutedEventArgs e)
        {
            string stamp = DateTime.Now.ToString("[MM-dd HH:mm] ");
            InsertPlainTextAtSelection(stamp);
        }

        private void CopyNoteBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_currentNote == null) return;
            try
            {
                SyncNoteFromRichBoxAndSave();
                string formatted = RichNoteHelper.FormatNoteForExternalClipboard(_currentNote);
                Clipboard.SetText(formatted ?? string.Empty);
                UpdatePlaceholdersAndStatus("已复制全文（含列表序号格式）到剪贴板");
            }
            catch { }
        }

        public void ClearCurrentNoteFromMenu()
        {
            ClearNoteContentBtn_Click(this, new RoutedEventArgs());
        }

        private void ClearNoteContentBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_currentNote == null)
                return;

            bool hasText = !string.IsNullOrEmpty(_currentNote.Content) ||
                           !string.IsNullOrEmpty(TitleTextBox.Text) ||
                           (_currentNote.LineBlocks != null && _currentNote.LineBlocks.Count > 0);
            bool hasImages = _currentNote.ImageCount > 0;

            if (!hasText && !hasImages)
            {
                UpdatePlaceholdersAndStatus("当前便签已经是空的");
                return;
            }

            if (!hasText && hasImages)
            {
                MessageBoxResult res = MessageBox.Show(
                    this,
                    string.Format("正文已为空，是否同时清空当前便签的 {0} 张附图？", _currentNote.ImageCount),
                    "清空附图确认",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question);
                if (res == MessageBoxResult.Yes)
                {
                    foreach (string img in _currentNote.ImageFiles.ToList())
                    {
                        _app.Manager.RemoveImageFromNote(_currentNote, img);
                    }
                    RefreshThumbnailStrip();
                    UpdatePlaceholdersAndStatus("已清空所有附图");
                }
                return;
            }

            PrepareUndoBeforeCommand();
            _lastClearedNote = _currentNote;
            _lastClearedTitle = TitleTextBox.Text;
            _lastClearedContent = _currentNote.Content;
            _lastClearedMarks = _currentNote.Marks != null
                ? _currentNote.Marks.Select(m => m.Clone()).ToList()
                : new List<TextMarkSpan>();
            _lastClearedBlocks = _currentNote.LineBlocks != null
                ? _currentNote.LineBlocks.Select(b => b.Clone()).ToList()
                : new List<ParagraphBlockMeta>();

            _suppressEditorEvents = true;
            try
            {
                TitleTextBox.Text = string.Empty;
                _currentNote.Title = string.Empty;
                _currentNote.Content = string.Empty;
                _currentNote.Marks = new List<TextMarkSpan>();
                _currentNote.LineBlocks = new List<ParagraphBlockMeta>();
                RichNoteHelper.LoadIntoRichTextBox(
                    ContentRichBox, string.Empty, null, null, CurrentBaseFontSize, CurrentLineSpacingMult, IsCurrentThemeDark);
                _currentNote.Touch();
            }
            finally
            {
                _suppressEditorEvents = false;
            }

            if (MarkerOverlay != null)
                MarkerOverlay.InvalidateVisual();

            RecordUndoSnapshot(true);
            _app.Manager.Save();
            _app.Manager.NotifyContentUpdated();
            _app.RefreshDesktopStickyForNote(_currentNote);
            UndoClearBtn.Visibility = Visibility.Visible;
            UpdatePlaceholdersAndStatus("已清空便签文字");
            ContentRichBox.Focus();
        }

        private void UndoClearBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_lastClearedNote == null)
                return;

            if (_currentNote != _lastClearedNote && _app.Manager.Notes.Contains(_lastClearedNote))
            {
                NotesListBox.SelectedItem = _lastClearedNote;
                TopTabsListBox.SelectedItem = _lastClearedNote;
                BindNoteToEditor(_lastClearedNote);
            }

            if (_currentNote == _lastClearedNote)
            {
                _suppressEditorEvents = true;
                try
                {
                    TitleTextBox.Text = _lastClearedTitle ?? string.Empty;
                    _currentNote.Title = TitleTextBox.Text;
                    _currentNote.Content = _lastClearedContent ?? string.Empty;
                    _currentNote.Marks = _lastClearedMarks ?? new List<TextMarkSpan>();
                    _currentNote.LineBlocks = _lastClearedBlocks ?? new List<ParagraphBlockMeta>();
                    RichNoteHelper.LoadIntoRichTextBox(
                        ContentRichBox,
                        _currentNote.Content,
                        _currentNote.Marks,
                        _currentNote.LineBlocks,
                        CurrentBaseFontSize,
                        CurrentLineSpacingMult,
                        IsCurrentThemeDark);
                    _currentNote.Touch();
                }
                finally
                {
                    _suppressEditorEvents = false;
                }

                if (MarkerOverlay != null)
                    MarkerOverlay.InvalidateVisual();

                RecordUndoSnapshot(true);
                _app.Manager.Save();
                _app.Manager.NotifyContentUpdated();
                _app.RefreshDesktopStickyForNote(_currentNote);
                UndoClearBtn.Visibility = Visibility.Collapsed;
                _lastClearedNote = null;
                UpdatePlaceholdersAndStatus("✅ 已恢复清空前的内容与排版");
                ContentRichBox.Focus();
            }
        }

        private void DeleteNoteBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_currentNote != null)
            {
                _app.ConfirmAndDeleteNote(this, _currentNote);
            }
        }

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                if (EditorReminderPopup != null && EditorReminderPopup.IsOpen)
                {
                    EditorReminderPopup.IsOpen = false;
                }
                else if (BlockFormatPopup.IsOpen)
                {
                    BlockFormatPopup.IsOpen = false;
                }
                else if (SelectionMarkerPopup.IsOpen)
                {
                    SelectionMarkerPopup.IsOpen = false;
                }
                else if (SearchTextBox.IsKeyboardFocusWithin && !string.IsNullOrEmpty(SearchTextBox.Text))
                {
                    SearchTextBox.Text = string.Empty;
                    ContentRichBox.Focus();
                }
                else
                {
                    CollapseToBall();
                }
                e.Handled = true;
                return;
            }

            ModifierKeys mods = Keyboard.Modifiers;
            if ((mods & ModifierKeys.Control) == ModifierKeys.Control && e.Key == Key.Tab)
            {
                int count = _app.Manager.Notes.Count;
                if (count > 1)
                {
                    int curIdx = _currentNote != null ? _app.Manager.Notes.IndexOf(_currentNote) : 0;
                    int delta = (mods & ModifierKeys.Shift) == ModifierKeys.Shift ? -1 : 1;
                    int nextIdx = (curIdx + delta + count) % count;
                    NoteItem nextNote = _app.Manager.Notes[nextIdx];
                    NotesListBox.SelectedItem = nextNote;
                    TopTabsListBox.SelectedItem = nextNote;
                    TopTabsListBox.ScrollIntoView(nextNote);
                    NotesListBox.ScrollIntoView(nextNote);
                    BindNoteToEditor(nextNote);
                }
                e.Handled = true;
                return;
            }

            if (mods == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.O)
            {
                CaptureOcrBtn_Click(sender, e);
                e.Handled = true;
                return;
            }

            if (mods == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.Z)
            {
                if (!TitleTextBox.IsKeyboardFocusWithin && !SearchTextBox.IsKeyboardFocusWithin)
                {
                    PerformRedo();
                    e.Handled = true;
                    return;
                }
            }

            if (mods == ModifierKeys.Control)
            {
                if (e.Key == Key.Z && !TitleTextBox.IsKeyboardFocusWithin && !SearchTextBox.IsKeyboardFocusWithin)
                {
                    PerformUndo();
                    e.Handled = true;
                    return;
                }
                else if (e.Key == Key.Y && !TitleTextBox.IsKeyboardFocusWithin && !SearchTextBox.IsKeyboardFocusWithin)
                {
                    PerformRedo();
                    e.Handled = true;
                    return;
                }
                else if (e.Key == Key.N)
                {
                    NewNoteBtn_Click(sender, e);
                    e.Handled = true;
                }
                else if (e.Key == Key.H)
                {
                    if (!ContentRichBox.Selection.IsEmpty)
                        ApplyHighlightBgToSelection(_lastUsedBgId ?? "yellow");
                    e.Handled = true;
                }
                else if (e.Key == Key.B && ContentRichBox.IsKeyboardFocusWithin)
                {
                    ToggleBoldOnSelection();
                    e.Handled = true;
                }
                else if (e.Key == Key.U && ContentRichBox.IsKeyboardFocusWithin)
                {
                    ToggleUnderlineOnSelection();
                    e.Handled = true;
                }
                else if (e.Key == Key.D1 && ContentRichBox.IsKeyboardFocusWithin)
                {
                    ToggleBlockShortcut(BlockKinds.H1);
                    e.Handled = true;
                }
                else if (e.Key == Key.D2 && ContentRichBox.IsKeyboardFocusWithin)
                {
                    ToggleBlockShortcut(BlockKinds.H2);
                    e.Handled = true;
                }
                else if (e.Key == Key.D3 && ContentRichBox.IsKeyboardFocusWithin)
                {
                    ToggleBlockShortcut(BlockKinds.H3);
                    e.Handled = true;
                }
                else if (e.Key == Key.F)
                {
                    if (_app.Manager.Settings.SidebarCollapsed)
                    {
                        _app.Manager.Settings.SidebarCollapsed = false;
                        ApplySidebarState(false);
                    }
                    SearchTextBox.Focus();
                    SearchTextBox.SelectAll();
                    e.Handled = true;
                }
                else if (e.Key == Key.D)
                {
                    ToggleTodoOnCurrentLine();
                    e.Handled = true;
                }
                else if (e.Key == Key.S)
                {
                    FlushPendingSave();
                    UpdatePlaceholdersAndStatus("已手动保存");
                    e.Handled = true;
                }
                else if (e.Key == Key.OemPlus || e.Key == Key.Add)
                {
                    ChangeFontSizeBy(1.0);
                    e.Handled = true;
                }
                else if (e.Key == Key.OemMinus || e.Key == Key.Subtract)
                {
                    ChangeFontSizeBy(-1.0);
                    e.Handled = true;
                }
                else if (e.Key == Key.D0 || e.Key == Key.NumPad0)
                {
                    SetFontSize(16.0);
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
            SyncNoteFromRichBoxAndSave();
        }

        private void Window_BoundsChanged(object sender, EventArgs e)
        {
            if (!_isInitializedBounds || !IsVisible || WindowState != WindowState.Normal)
                return;

            AppSettings s = _app.Manager.Settings;
            s.EditorLeft = Left;
            s.EditorTop = Top;
            s.EditorWidth = Width;
            s.EditorHeight = Height;
            s.HasEditorBounds = true;
        }

        private void Window_Closing(object sender, CancelEventArgs e)
        {
            if (!Application.Current.Dispatcher.HasShutdownStarted)
            {
                e.Cancel = true;
                CollapseToBall();
            }
        }
    }
}
