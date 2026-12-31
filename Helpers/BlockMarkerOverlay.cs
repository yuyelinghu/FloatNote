using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace FloatNote.Helpers
{
    /// <summary>
    /// 轻量级矢量列表标记绘制层：实时在段落悬挂缩进槽内绘制多级有序编号（1. / a. / i.）、多级圆点与可点击待办复选框
    /// </summary>
    public class BlockMarkerOverlay : FrameworkElement
    {
        private struct CheckboxHitZone
        {
            public Rect Bounds;
            public Paragraph TargetParagraph;
        }

        private static readonly Typeface s_NumberTypeface =
            new Typeface(new FontFamily("Segoe UI, Microsoft YaHei"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        private static readonly Pen s_CheckMarkPen = CreateFrozenCheckMarkPen();

        private static Pen CreateFrozenCheckMarkPen()
        {
            Pen p = new Pen(Brushes.White, 1.9)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round,
                LineJoin = PenLineJoin.Round
            };
            p.Freeze();
            return p;
        }

        private RichTextBox _targetRtb;
        private Brush _cachedAccentBrush;
        private Pen _cachedHollowBulletPen;
        private Brush _cachedMutedBrush;
        private Pen _cachedUncheckedBoxPen;
        private readonly List<CheckboxHitZone> _checkboxZones = new List<CheckboxHitZone>();

        public BlockMarkerOverlay()
        {
            IsHitTestVisible = false;
            ClipToBounds = true;
        }

        public void Attach(RichTextBox rtb)
        {
            _targetRtb = rtb;
            InvalidateVisual();
        }

        public Paragraph HitTestTodoCheckbox(Point pointInOverlay)
        {
            for (int i = 0; i < _checkboxZones.Count; i++)
            {
                if (_checkboxZones[i].Bounds.Contains(pointInOverlay))
                    return _checkboxZones[i].TargetParagraph;
            }
            return null;
        }

        public Paragraph FindParagraphAtY(double yInOverlay, out Rect lineStartRect)
        {
            lineStartRect = Rect.Empty;
            if (_targetRtb == null || _targetRtb.Document == null)
                return null;

            Paragraph best = null;
            double bestDist = double.MaxValue;
            Rect bestRect = Rect.Empty;

            foreach (Block block in _targetRtb.Document.Blocks)
            {
                Paragraph p = block as Paragraph;
                if (p == null) continue;

                Rect startR;
                Rect endR;
                try
                {
                    startR = p.ContentStart.GetCharacterRect(LogicalDirection.Forward);
                    endR = p.ContentEnd.GetCharacterRect(LogicalDirection.Backward);
                }
                catch
                {
                    continue;
                }

                if (double.IsNaN(startR.Top) || double.IsInfinity(startR.Top))
                    continue;

                double top = startR.Top - 4;
                double bottom = Math.Max(startR.Bottom, endR.Bottom) + 4;
                if (bottom < 0 || top > ActualHeight)
                    continue;

                if (yInOverlay >= top && yInOverlay <= bottom)
                {
                    lineStartRect = startR;
                    return p;
                }

                double dist = yInOverlay < top ? (top - yInOverlay) : (yInOverlay - bottom);
                if (dist < bestDist && dist < 24)
                {
                    bestDist = dist;
                    best = p;
                    bestRect = startR;
                }
            }

            lineStartRect = bestRect;
            return best;
        }

        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            _checkboxZones.Clear();

            if (_targetRtb == null || _targetRtb.Document == null || ActualHeight <= 2 || ActualWidth <= 2)
                return;

            Brush accentBrush = (Application.Current.Resources["CaretAccentBrush"] as Brush) ?? Brushes.DodgerBlue;
            Brush mutedBrush = (Application.Current.Resources["TextMutedBrush"] as Brush) ?? Brushes.Gray;
            Brush secondaryBrush = (Application.Current.Resources["TextSecondaryBrush"] as Brush) ?? Brushes.DimGray;

            if (!ReferenceEquals(_cachedAccentBrush, accentBrush) || _cachedHollowBulletPen == null)
            {
                _cachedAccentBrush = accentBrush;
                _cachedHollowBulletPen = new Pen(accentBrush, 1.6);
                if (accentBrush.IsFrozen)
                    _cachedHollowBulletPen.Freeze();
            }
            if (!ReferenceEquals(_cachedMutedBrush, mutedBrush) || _cachedUncheckedBoxPen == null)
            {
                _cachedMutedBrush = mutedBrush;
                _cachedUncheckedBoxPen = new Pen(mutedBrush, 1.5);
                if (mutedBrush.IsFrozen)
                    _cachedUncheckedBoxPen.Freeze();
            }

            Pen hollowBulletPen = _cachedHollowBulletPen;
            Pen uncheckedBoxPen = _cachedUncheckedBoxPen;
            Pen checkMarkPen = s_CheckMarkPen;
            Typeface numberTypeface = s_NumberTypeface;
            double baseFontSize = Math.Max(12.0, _targetRtb.FontSize);
            double pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;

            int[] olCounters = new int[6];

            foreach (Block block in _targetRtb.Document.Blocks)
            {
                Paragraph p = block as Paragraph;
                if (p == null) continue;

                string kind = RichNoteHelper.GetBlockKind(p);
                int indent = RichNoteHelper.GetBlockIndent(p);

                // 维护多级连续编号计数器（即使在视口上方也要累计编号，保证滚动后序号 100% 准确！）
                if (kind == BlockKinds.Numbered)
                {
                    for (int lv = indent + 1; lv < olCounters.Length; lv++)
                        olCounters[lv] = 0;
                    olCounters[indent]++;
                }
                else if (kind != BlockKinds.Code && kind != BlockKinds.Quote)
                {
                    // 普通段落或标题重置同级及更深层级的有序列表计数
                    for (int lv = indent; lv < olCounters.Length; lv++)
                        olCounters[lv] = 0;
                }

                if (!BlockKinds.IsListLike(kind))
                    continue;

                Rect r;
                try
                {
                    r = p.ContentStart.GetCharacterRect(LogicalDirection.Forward);
                }
                catch
                {
                    continue;
                }

                if (double.IsNaN(r.Top) || double.IsInfinity(r.Top))
                    continue;

                // 视口裁剪：不在可见区域内的段落无需绘制几何图元
                if (r.Bottom < -10 || r.Top > ActualHeight + 10)
                    continue;

                double centerY = r.Top + r.Height * 0.52;

                if (kind == BlockKinds.Bullet)
                {
                    double cx = r.Left - 14.0;
                    if (indent == 0)
                    {
                        dc.DrawEllipse(accentBrush, null, new Point(cx, centerY), 3.2, 3.2);
                    }
                    else if (indent == 1)
                    {
                        dc.DrawEllipse(null, hollowBulletPen, new Point(cx, centerY), 3.0, 3.0);
                    }
                    else
                    {
                        dc.DrawRoundedRectangle(secondaryBrush, null, new Rect(cx - 2.6, centerY - 2.6, 5.2, 5.2), 1.2, 1.2);
                    }
                }
                else if (kind == BlockKinds.Numbered)
                {
                    string numLabel = FormatOrderedNumber(olCounters[indent], indent);
                    FormattedText ft = new FormattedText(
                        numLabel,
                        CultureInfo.InvariantCulture,
                        FlowDirection.LeftToRight,
                        numberTypeface,
                        baseFontSize * 0.94,
                        accentBrush,
                        pixelsPerDip);

                    double drawX = Math.Max(4.0, r.Left - 7.0 - ft.Width);
                    double drawY = centerY - ft.Height * 0.52;
                    dc.DrawText(ft, new Point(drawX, drawY));
                }
                else if (kind == BlockKinds.Todo || kind == BlockKinds.TodoDone)
                {
                    double boxSize = Math.Max(15.0, Math.Min(18.0, baseFontSize * 0.98));
                    double bx = r.Left - 8.0 - boxSize;
                    double by = centerY - boxSize * 0.5;
                    Rect boxRect = new Rect(bx, by, boxSize, boxSize);

                    // 稍微外扩 4px 热区，让鼠标点击复选框更轻松
                    Rect hitRect = new Rect(bx - 4, by - 4, boxSize + 8, boxSize + 8);
                    _checkboxZones.Add(new CheckboxHitZone { Bounds = hitRect, TargetParagraph = p });

                    if (kind == BlockKinds.TodoDone)
                    {
                        dc.DrawRoundedRectangle(accentBrush, null, boxRect, 4.2, 4.2);
                        StreamGeometry checkGeo = new StreamGeometry();
                        using (StreamGeometryContext ctx = checkGeo.Open())
                        {
                            ctx.BeginFigure(new Point(bx + boxSize * 0.24, by + boxSize * 0.52), false, false);
                            ctx.LineTo(new Point(bx + boxSize * 0.44, by + boxSize * 0.72), true, false);
                            ctx.LineTo(new Point(bx + boxSize * 0.78, by + boxSize * 0.30), true, false);
                        }
                        checkGeo.Freeze();
                        dc.DrawGeometry(null, checkMarkPen, checkGeo);
                    }
                    else
                    {
                        dc.DrawRoundedRectangle(Brushes.Transparent, uncheckedBoxPen, boxRect, 4.2, 4.2);
                    }
                }
            }
        }

        private static string FormatOrderedNumber(int number, int indent)
        {
            if (number <= 0) number = 1;
            if (indent == 1)
            {
                char letter = (char)('a' + ((number - 1) % 26));
                return letter + ".";
            }
            if (indent >= 2)
            {
                string[] romans = { "i", "ii", "iii", "iv", "v", "vi", "vii", "viii", "ix", "x", "xi", "xii" };
                string r = number <= romans.Length ? romans[number - 1] : number.ToString();
                return r + ".";
            }
            return number + ".";
        }
    }
}
