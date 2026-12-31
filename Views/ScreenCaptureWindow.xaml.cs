using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

namespace FloatNote.Views
{
    public partial class ScreenCaptureWindow : Window
    {
        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr hObject);

        private Bitmap _fullScreenBitmap;
        private System.Drawing.Rectangle _virtualScreenPx;
        private bool _isSelecting;
        private System.Windows.Point _startDip;

        public Bitmap CroppedResult { get; private set; }

        public ScreenCaptureWindow(string hintMessage)
        {
            InitializeComponent();
            if (!string.IsNullOrEmpty(hintMessage))
                HintBannerText.Text = hintMessage;

            CaptureVirtualDesktop();

            Left = SystemParameters.VirtualScreenLeft;
            Top = SystemParameters.VirtualScreenTop;
            Width = SystemParameters.VirtualScreenWidth;
            Height = SystemParameters.VirtualScreenHeight;

            Loaded += (s, e) =>
            {
                FullMaskRect.Rect = new Rect(0, 0, ActualWidth, ActualHeight);
                Activate();
                Focus();
            };
        }

        private void CaptureVirtualDesktop()
        {
            _virtualScreenPx = System.Windows.Forms.SystemInformation.VirtualScreen;
            _fullScreenBitmap = new Bitmap(_virtualScreenPx.Width, _virtualScreenPx.Height, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(_fullScreenBitmap))
            {
                g.CopyFromScreen(
                    _virtualScreenPx.Left,
                    _virtualScreenPx.Top,
                    0,
                    0,
                    _virtualScreenPx.Size,
                    CopyPixelOperation.SourceCopy);
            }

            IntPtr hBitmap = _fullScreenBitmap.GetHbitmap();
            try
            {
                BitmapSource src = Imaging.CreateBitmapSourceFromHBitmap(
                    hBitmap,
                    IntPtr.Zero,
                    Int32Rect.Empty,
                    BitmapSizeOptions.FromEmptyOptions());
                src.Freeze();
                FrozenScreenImage.Source = src;
            }
            finally
            {
                DeleteObject(hBitmap);
            }
        }

        private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            _isSelecting = true;
            _startDip = e.GetPosition(this);
            TopHintBanner.Visibility = Visibility.Collapsed;
            SelectionBorder.Visibility = Visibility.Visible;
            SizeTagBorder.Visibility = Visibility.Visible;
            UpdateSelectionVisual(_startDip, _startDip);
            CaptureMouse();
        }

        private void Window_MouseMove(object sender, MouseEventArgs e)
        {
            if (!_isSelecting)
                return;

            UpdateSelectionVisual(_startDip, e.GetPosition(this));
        }

        private void UpdateSelectionVisual(System.Windows.Point p1, System.Windows.Point p2)
        {
            double x = Math.Min(p1.X, p2.X);
            double y = Math.Min(p1.Y, p2.Y);
            double w = Math.Abs(p2.X - p1.X);
            double h = Math.Abs(p2.Y - p1.Y);

            Rect rect = new Rect(x, y, w, h);
            CutoutRect.Rect = rect;

            Canvas.SetLeft(SelectionBorder, x);
            Canvas.SetTop(SelectionBorder, y);
            SelectionBorder.Width = Math.Max(1, w);
            SelectionBorder.Height = Math.Max(1, h);

            // 显示真实物理像素尺寸
            System.Drawing.Rectangle pxRect = DipRectToBitmapPixels(rect);
            SizeTagText.Text = string.Format("{0} × {1} px", pxRect.Width, pxRect.Height);

            double tagY = y - 30;
            if (tagY < 6)
                tagY = y + h + 6;
            Canvas.SetLeft(SizeTagBorder, x);
            Canvas.SetTop(SizeTagBorder, tagY);
        }

        private System.Drawing.Rectangle DipRectToBitmapPixels(Rect dipRect)
        {
            if (_fullScreenBitmap == null || ActualWidth <= 1 || ActualHeight <= 1)
                return System.Drawing.Rectangle.Empty;

            System.Windows.Point screenTopLeft = PointToScreen(dipRect.TopLeft);
            System.Windows.Point screenBottomRight = PointToScreen(dipRect.BottomRight);

            int x1 = (int)Math.Round(screenTopLeft.X) - _virtualScreenPx.Left;
            int y1 = (int)Math.Round(screenTopLeft.Y) - _virtualScreenPx.Top;
            int x2 = (int)Math.Round(screenBottomRight.X) - _virtualScreenPx.Left;
            int y2 = (int)Math.Round(screenBottomRight.Y) - _virtualScreenPx.Top;

            x1 = Math.Max(0, Math.Min(_fullScreenBitmap.Width - 1, x1));
            y1 = Math.Max(0, Math.Min(_fullScreenBitmap.Height - 1, y1));
            x2 = Math.Max(x1 + 1, Math.Min(_fullScreenBitmap.Width, x2));
            y2 = Math.Max(y1 + 1, Math.Min(_fullScreenBitmap.Height, y2));

            return new System.Drawing.Rectangle(x1, y1, x2 - x1, y2 - y1);
        }

        private void Window_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (!_isSelecting)
                return;

            _isSelecting = false;
            ReleaseMouseCapture();

            System.Windows.Point endDip = e.GetPosition(this);
            Rect dipRect = new Rect(
                Math.Min(_startDip.X, endDip.X),
                Math.Min(_startDip.Y, endDip.Y),
                Math.Abs(endDip.X - _startDip.X),
                Math.Abs(endDip.Y - _startDip.Y));

            if (dipRect.Width < 8 || dipRect.Height < 8)
            {
                CancelAndClose();
                return;
            }

            System.Drawing.Rectangle cropPx = DipRectToBitmapPixels(dipRect);
            if (cropPx.Width >= 6 && cropPx.Height >= 6 && _fullScreenBitmap != null)
            {
                CroppedResult = _fullScreenBitmap.Clone(cropPx, PixelFormat.Format32bppArgb);
                CleanupFullBitmap();
                DialogResult = true;
                Close();
            }
            else
            {
                CancelAndClose();
            }
        }

        private void Window_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
        {
            CancelAndClose();
        }

        private void Window_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                CancelAndClose();
            }
        }

        private void CancelAndClose()
        {
            if (_isSelecting)
            {
                _isSelecting = false;
                ReleaseMouseCapture();
            }
            CleanupFullBitmap();
            DialogResult = false;
            Close();
        }

        private void CleanupFullBitmap()
        {
            if (_fullScreenBitmap != null)
            {
                _fullScreenBitmap.Dispose();
                _fullScreenBitmap = null;
            }
        }

        protected override void OnClosed(EventArgs e)
        {
            CleanupFullBitmap();
            base.OnClosed(e);
        }
    }
}
