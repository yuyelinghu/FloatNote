using System;
using System.Windows;
using System.Windows.Media;

namespace FloatNote.Helpers
{
    public static class ScreenHelper
    {
        public static Rect GetWorkAreaForWindow(Window window)
        {
            try
            {
                PresentationSource source = window != null ? PresentationSource.FromVisual(window) : null;
                if (source != null && source.CompositionTarget != null && window.IsLoaded)
                {
                    Point screenPx = window.PointToScreen(new Point(window.ActualWidth / 2.0, window.ActualHeight / 2.0));
                    var screen = System.Windows.Forms.Screen.FromPoint(
                        new System.Drawing.Point((int)Math.Round(screenPx.X), (int)Math.Round(screenPx.Y)));

                    Matrix toDip = source.CompositionTarget.TransformFromDevice;
                    Point topLeft = toDip.Transform(new Point(screen.WorkingArea.Left, screen.WorkingArea.Top));
                    Point bottomRight = toDip.Transform(new Point(screen.WorkingArea.Right, screen.WorkingArea.Bottom));
                    return new Rect(topLeft, bottomRight);
                }
            }
            catch
            {
                // Fallback below
            }

            return SystemParameters.WorkArea;
        }

        public static Point ClampToVirtualScreen(double left, double top, double width, double height)
        {
            double minX = SystemParameters.VirtualScreenLeft;
            double minY = SystemParameters.VirtualScreenTop;
            double maxX = minX + SystemParameters.VirtualScreenWidth - Math.Max(32, width);
            double maxY = minY + SystemParameters.VirtualScreenHeight - Math.Max(32, height);

            if (double.IsNaN(left) || double.IsInfinity(left)) left = SystemParameters.WorkArea.Right - width - 28;
            if (double.IsNaN(top) || double.IsInfinity(top)) top = SystemParameters.WorkArea.Top + 140;

            double clampedX = Math.Max(minX, Math.Min(maxX, left));
            double clampedY = Math.Max(minY, Math.Min(maxY, top));
            return new Point(clampedX, clampedY);
        }
    }
}
