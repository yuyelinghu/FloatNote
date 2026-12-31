using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace FloatNote.Helpers
{
    public static class IconGenerator
    {
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool DestroyIcon(IntPtr hIcon);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr hObject);

        /// <summary>
        /// 动态绘制极简干净的圆角方块 + 几何线条书写图标
        /// </summary>
        public static Icon CreateTrayIcon()
        {
            using (Bitmap bmp = DrawMinimalIconBitmap(64))
            {
                IntPtr hIcon = bmp.GetHicon();
                try
                {
                    using (Icon temp = Icon.FromHandle(hIcon))
                    {
                        return (Icon)temp.Clone();
                    }
                }
                finally
                {
                    DestroyIcon(hIcon);
                }
            }
        }

        public static ImageSource CreateWpfWindowIcon()
        {
            using (Bitmap bmp = DrawMinimalIconBitmap(64))
            {
                IntPtr hBitmap = bmp.GetHbitmap();
                try
                {
                    BitmapSource source = Imaging.CreateBitmapSourceFromHBitmap(
                        hBitmap,
                        IntPtr.Zero,
                        Int32Rect.Empty,
                        BitmapSizeOptions.FromEmptyOptions());
                    source.Freeze();
                    return source;
                }
                finally
                {
                    DeleteObject(hBitmap);
                }
            }
        }

        private static Bitmap DrawMinimalIconBitmap(int size)
        {
            Bitmap bmp = new Bitmap(size, size);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(System.Drawing.Color.Transparent);

                int m = 4;
                int d = 28;
                int w = size - m * 2;
                using (GraphicsPath sq = new GraphicsPath())
                {
                    sq.AddArc(m, m, d, d, 180, 90);
                    sq.AddArc(m + w - d, m, d, d, 270, 90);
                    sq.AddArc(m + w - d, m + w - d, d, d, 0, 90);
                    sq.AddArc(m, m + w - d, d, d, 90, 90);
                    sq.CloseFigure();

                    using (var bg = new SolidBrush(System.Drawing.Color.FromArgb(255, 248, 250, 252)))
                    {
                        g.FillPath(bg, sq);
                    }
                    using (var rim = new System.Drawing.Pen(System.Drawing.Color.FromArgb(255, 148, 163, 184), 2.2f))
                    {
                        g.DrawPath(rim, sq);
                    }
                }

                using (var pen = new System.Drawing.Pen(System.Drawing.Color.FromArgb(255, 30, 41, 59), 4.2f))
                {
                    pen.StartCap = LineCap.Round;
                    pen.EndCap = LineCap.Round;
                    pen.LineJoin = LineJoin.Round;

                    // Minimal rounded note outline + angled pen stroke
                    g.DrawLines(pen, new[]
                    {
                        new PointF(30, 18),
                        new PointF(19, 18),
                        new PointF(19, 45),
                        new PointF(45, 45),
                        new PointF(45, 34)
                    });
                    g.DrawLine(pen, 46, 17, 29, 34);
                }
            }
            return bmp;
        }
    }
}
