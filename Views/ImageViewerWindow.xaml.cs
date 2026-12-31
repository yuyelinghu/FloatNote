using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using FloatNote.Helpers;
using FloatNote.Models;
using FloatNote.Services;

namespace FloatNote.Views
{
    public partial class ImageViewerWindow : Window
    {
        private readonly App _app;
        private readonly NoteItem _note;
        private readonly Action<string> _onInsertOcrText;
        private readonly Action _onImagesChanged;

        private int _currentIndex;
        private double _zoomFactor = 1.0;
        private bool _isPanning;
        private Point _panStart;
        private Point _originTranslate;

        public ImageViewerWindow(
            App app,
            NoteItem note,
            string initialFileName,
            Action<string> onInsertOcrText,
            Action onImagesChanged)
        {
            InitializeComponent();
            _app = app;
            _note = note;
            _onInsertOcrText = onInsertOcrText;
            _onImagesChanged = onImagesChanged;

            Icon = IconGenerator.CreateWpfWindowIcon();
            GlassHelper.EnableRoundedWindowSupport(this);
            Topmost = _app.Manager.Settings.EditorTopmost;

            int idx = _note != null ? _note.ImageFiles.IndexOf(initialFileName) : -1;
            _currentIndex = idx >= 0 ? idx : 0;

            LoadCurrentImage();
        }

        private string CurrentFileName
        {
            get
            {
                if (_note == null || _note.ImageFiles.Count == 0)
                    return null;
                if (_currentIndex < 0) _currentIndex = 0;
                if (_currentIndex >= _note.ImageFiles.Count) _currentIndex = _note.ImageFiles.Count - 1;
                return _note.ImageFiles[_currentIndex];
            }
        }

        private void LoadCurrentImage()
        {
            string fileName = CurrentFileName;
            if (string.IsNullOrEmpty(fileName))
            {
                Close();
                return;
            }

            string fullPath = _app.Manager.GetImageFullPath(fileName);
            BitmapImage bmp = NoteManager.LoadBitmapNoLock(fullPath, 0);
            PreviewImage.Source = bmp;

            ResetZoom();

            int total = _note.ImageFiles.Count;
            PrevImgBtn.IsEnabled = total > 1;
            NextImgBtn.IsEnabled = total > 1;

            string dim = bmp != null ? string.Format("  ({0} × {1})", bmp.PixelWidth, bmp.PixelHeight) : "";
            TitleInfoText.Text = string.Format("图片预览 {0} / {1}{2}", _currentIndex + 1, total, dim);
        }

        private void ResetZoom()
        {
            _zoomFactor = 1.0;
            ImgScale.ScaleX = 1.0;
            ImgScale.ScaleY = 1.0;
            ImgTranslate.X = 0;
            ImgTranslate.Y = 0;
            ZoomResetBtn.Content = "100%";
        }

        private void ApplyZoom(double nextZoom)
        {
            _zoomFactor = Math.Max(0.25, Math.Min(6.0, nextZoom));
            ImgScale.ScaleX = _zoomFactor;
            ImgScale.ScaleY = _zoomFactor;
            if (_zoomFactor <= 1.01)
            {
                ImgTranslate.X = 0;
                ImgTranslate.Y = 0;
            }
            ZoomResetBtn.Content = string.Format("{0}%", (int)Math.Round(_zoomFactor * 100));
        }

        private void HeaderBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount == 2)
            {
                WindowState = (WindowState == WindowState.Maximized) ? WindowState.Normal : WindowState.Maximized;
                return;
            }
            if (e.ButtonState == MouseButtonState.Pressed)
                DragMove();
        }

        private void PrevImgBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_note == null || _note.ImageFiles.Count <= 1) return;
            _currentIndex = (_currentIndex - 1 + _note.ImageFiles.Count) % _note.ImageFiles.Count;
            LoadCurrentImage();
        }

        private void NextImgBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_note == null || _note.ImageFiles.Count <= 1) return;
            _currentIndex = (_currentIndex + 1) % _note.ImageFiles.Count;
            LoadCurrentImage();
        }

        private void ZoomInBtn_Click(object sender, RoutedEventArgs e)
        {
            ApplyZoom(_zoomFactor * 1.25);
        }

        private void ZoomOutBtn_Click(object sender, RoutedEventArgs e)
        {
            ApplyZoom(_zoomFactor / 1.25);
        }

        private void ZoomResetBtn_Click(object sender, RoutedEventArgs e)
        {
            ResetZoom();
        }

        private void Viewport_MouseWheel(object sender, MouseWheelEventArgs e)
        {
            double factor = e.Delta > 0 ? 1.18 : (1.0 / 1.18);
            ApplyZoom(_zoomFactor * factor);
        }

        private void Viewport_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount == 2)
            {
                if (Math.Abs(_zoomFactor - 1.0) < 0.05)
                    ApplyZoom(2.0);
                else
                    ResetZoom();
                return;
            }

            _isPanning = true;
            _panStart = e.GetPosition(ViewportBorder);
            _originTranslate = new Point(ImgTranslate.X, ImgTranslate.Y);
            ViewportBorder.CaptureMouse();
            ViewportBorder.Cursor = Cursors.SizeAll;
        }

        private void Viewport_MouseMove(object sender, MouseEventArgs e)
        {
            if (!_isPanning) return;
            Point cur = e.GetPosition(ViewportBorder);
            ImgTranslate.X = _originTranslate.X + (cur.X - _panStart.X);
            ImgTranslate.Y = _originTranslate.Y + (cur.Y - _panStart.Y);
        }

        private void Viewport_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (_isPanning)
            {
                _isPanning = false;
                ViewportBorder.ReleaseMouseCapture();
                ViewportBorder.Cursor = Cursors.Arrow;
            }
        }

        private async void OcrExtractBtn_Click(object sender, RoutedEventArgs e)
        {
            string fileName = CurrentFileName;
            if (string.IsNullOrEmpty(fileName)) return;

            OcrExtractBtn.IsEnabled = false;
            ViewerHintText.Text = "⏳ 正在离线识别图中文字...";
            try
            {
                string fullPath = _app.Manager.GetImageFullPath(fileName);
                string text = await OcrService.RecognizeImageFileAsync(fullPath);
                if (string.IsNullOrWhiteSpace(text))
                {
                    ViewerHintText.Text = "⚠️ 未在当前图片中识别到文字";
                }
                else
                {
                    if (_onInsertOcrText != null)
                        _onInsertOcrText(text);
                    Clipboard.SetText(text);
                    ViewerHintText.Text = string.Format("✅ 已识别 {0} 字，已自动录入便签正文并复制到剪贴板！", text.Length);
                }
            }
            catch (Exception ex)
            {
                ViewerHintText.Text = "识别出错：" + ex.Message;
            }
            finally
            {
                OcrExtractBtn.IsEnabled = true;
            }
        }

        private void CopyImageBtn_Click(object sender, RoutedEventArgs e)
        {
            BitmapSource src = PreviewImage.Source as BitmapSource;
            if (src != null)
            {
                try
                {
                    Clipboard.SetImage(src);
                    ViewerHintText.Text = "✅ 图片已复制到剪贴板";
                }
                catch { }
            }
        }

        private void DeleteImageBtn_Click(object sender, RoutedEventArgs e)
        {
            string fileName = CurrentFileName;
            if (string.IsNullOrEmpty(fileName)) return;

            MessageBoxResult res = MessageBox.Show(
                this,
                "确定要从便签中移除并删除这张图片吗？",
                "删除图片",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (res != MessageBoxResult.Yes)
                return;

            _app.Manager.RemoveImageFromNote(_note, fileName);
            if (_onImagesChanged != null)
                _onImagesChanged();

            if (_note.ImageFiles.Count == 0)
            {
                Close();
            }
            else
            {
                if (_currentIndex >= _note.ImageFiles.Count)
                    _currentIndex = _note.ImageFiles.Count - 1;
                LoadCurrentImage();
            }
        }

        private void CloseBtn_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                Close();
                e.Handled = true;
            }
            else if (e.Key == Key.Left)
            {
                PrevImgBtn_Click(sender, e);
                e.Handled = true;
            }
            else if (e.Key == Key.Right)
            {
                NextImgBtn_Click(sender, e);
                e.Handled = true;
            }
        }
    }
}
