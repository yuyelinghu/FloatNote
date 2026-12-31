using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Animation;
using FloatNote.Helpers;
using FloatNote.Models;

namespace FloatNote.Views
{
    public partial class HoverPreviewWindow : Window
    {
        private readonly App _app;
        public bool IsContextMenuOpen { get; private set; }

        public HoverPreviewWindow(App app)
        {
            InitializeComponent();
            _app = app;
            GlassHelper.EnableRoundedWindowSupport(this);

            PreviewList.ItemsSource = _app.Manager.Notes;
            _app.Manager.NotesChanged += RefreshSummaryHeader;
        }

        private void RefreshSummaryHeader()
        {
            int total = _app.Manager.Notes.Count;
            int deskCount = _app.Manager.Notes.Count(n => n.IsDesktopPinned);
            SummaryCountText.Text = deskCount > 0
                ? string.Format(" · {0} 条（{1} 钉桌面）", total, deskCount)
                : string.Format(" · {0} 条", total);
        }

        public void ShowNearBall(FloatingBallWindow ball)
        {
            RefreshSummaryHeader();
            PreviewList.Items.Refresh();

            Opacity = 1.0;
            bool wasHidden = !IsVisible;
            if (wasHidden)
            {
                PreviewRootBorder.Opacity = 0.05;
                PlaceNearBallInternal(ball);
                Show();
            }

            UpdateLayout();
            PlaceNearBallInternal(ball);
            Win32WindowHelper.EnsureTopmostNoActivate(this);

            PreviewRootBorder.BeginAnimation(
                OpacityProperty,
                new DoubleAnimation(1.0, new Duration(TimeSpan.FromMilliseconds(120))));
        }

        private void PlaceNearBallInternal(FloatingBallWindow ball)
        {
            Rect workArea = ScreenHelper.GetWorkAreaForWindow(ball);
            double popupW = ActualWidth > 20 ? ActualWidth : Width;
            double popupH = ActualHeight > 20 ? ActualHeight : 260;

            double outerOffset = 14;
            double targetX;
            if (ball.Left + ball.Width / 2.0 >= workArea.Left + workArea.Width / 2.0)
            {
                targetX = ball.Left + outerOffset - popupW;
                if (targetX < workArea.Left - 6)
                    targetX = ball.Left + ball.Width - outerOffset;
            }
            else
            {
                targetX = ball.Left + ball.Width - outerOffset;
                if (targetX + popupW > workArea.Right + 6)
                    targetX = ball.Left + outerOffset - popupW;
            }

            double targetY = ball.Top - 6;
            if (targetY + popupH > workArea.Bottom + 6)
                targetY = workArea.Bottom - popupH + 6;
            if (targetY < workArea.Top - 6)
                targetY = workArea.Top - 6;

            Left = targetX;
            Top = targetY;
        }

        public void HideImmediately()
        {
            IsContextMenuOpen = false;
            PreviewRootBorder.BeginAnimation(OpacityProperty, null);
            PreviewRootBorder.Opacity = 1.0;
            Hide();
        }

        private void Window_MouseEnter(object sender, MouseEventArgs e)
        {
            // Keep open while pointer is inside
        }

        private void Window_MouseLeave(object sender, MouseEventArgs e)
        {
            if (!IsContextMenuOpen && _app.BallWindow != null)
                _app.BallWindow.ScheduleHidePreviewCheck();
        }

        private void PreviewItem_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            FrameworkElement fe = sender as FrameworkElement;
            NoteItem note = fe != null ? fe.DataContext as NoteItem : null;
            HideImmediately();
            _app.ShowEditor(note);
        }

        private void PreviewItem_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
        {
            FrameworkElement fe = sender as FrameworkElement;
            NoteItem note = fe != null ? fe.DataContext as NoteItem : null;
            if (note == null)
                return;

            ContextMenu menu = _app.BuildNoteItemContextMenu(note, this);
            IsContextMenuOpen = true;
            menu.Closed += (s, args) =>
            {
                IsContextMenuOpen = false;
                if (_app.BallWindow != null)
                    _app.BallWindow.ScheduleHidePreviewCheck();
            };
            menu.PlacementTarget = fe;
            menu.IsOpen = true;
            e.Handled = true;
        }

        private void QuickDeleteItemBtn_Click(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            FrameworkElement fe = sender as FrameworkElement;
            NoteItem note = fe != null ? fe.DataContext as NoteItem : null;
            if (note == null)
                return;

            IsContextMenuOpen = true;
            try
            {
                _app.ConfirmAndDeleteNote(this, note);
            }
            finally
            {
                IsContextMenuOpen = false;
            }
        }

        private void QuickPinDesktopBtn_Click(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            FrameworkElement fe = sender as FrameworkElement;
            NoteItem note = fe != null ? fe.DataContext as NoteItem : null;
            if (note != null)
            {
                _app.SetNoteDesktopPinned(note, !note.IsDesktopPinned);
                PreviewList.Items.Refresh();
                RefreshSummaryHeader();
            }
        }

        private void QuickNewDesktopSticky_Click(object sender, RoutedEventArgs e)
        {
            HideImmediately();
            _app.CreateAndPinDesktopTodoNote();
        }

        private void QuickNewButton_Click(object sender, RoutedEventArgs e)
        {
            HideImmediately();
            _app.CreateAndOpenNote();
        }
    }
}
