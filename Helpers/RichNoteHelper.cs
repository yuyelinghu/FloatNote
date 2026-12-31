using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using FloatNote.Models;

namespace FloatNote.Helpers
{
    public static class BlockKinds
    {
        public const string Body = "body";
        public const string H1 = "h1";
        public const string H2 = "h2";
        public const string H3 = "h3";
        public const string Bullet = "ul";
        public const string Numbered = "ol";
        public const string Todo = "todo";
        public const string TodoDone = "todo_done";
        public const string Code = "code";
        public const string Quote = "quote";

        public static string Normalize(string kind)
        {
            return string.IsNullOrWhiteSpace(kind) ? Body : kind.Trim().ToLowerInvariant();
        }

        public static bool IsListLike(string kind)
        {
            return kind == Bullet || kind == Numbered || kind == Todo || kind == TodoDone;
        }

        public static bool IsHeading(string kind)
        {
            return kind == H1 || kind == H2 || kind == H3;
        }
    }

    public class MarkerPaletteEntry
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string LightHex { get; set; }
        public string DarkHex { get; set; }
        public string SwatchHex { get; set; }
    }

    public static class RichNoteHelper
    {
        public static readonly DependencyProperty BlockKindProperty =
            DependencyProperty.RegisterAttached("BlockKind", typeof(string), typeof(RichNoteHelper), new PropertyMetadata(BlockKinds.Body));

        public static readonly DependencyProperty BlockIndentProperty =
            DependencyProperty.RegisterAttached("BlockIndent", typeof(int), typeof(RichNoteHelper), new PropertyMetadata(0));

        public static string GetBlockKind(Paragraph p)
        {
            if (p == null) return BlockKinds.Body;
            return BlockKinds.Normalize(p.GetValue(BlockKindProperty) as string);
        }

        public static void SetBlockKind(Paragraph p, string kind)
        {
            if (p != null)
                p.SetValue(BlockKindProperty, BlockKinds.Normalize(kind));
        }

        public static int GetBlockIndent(Paragraph p)
        {
            if (p == null) return 0;
            object v = p.GetValue(BlockIndentProperty);
            return v is int ? Math.Max(0, Math.Min(5, (int)v)) : 0;
        }

        public static void SetBlockIndent(Paragraph p, int indent)
        {
            if (p != null)
                p.SetValue(BlockIndentProperty, Math.Max(0, Math.Min(5, indent)));
        }

        public static readonly MarkerPaletteEntry[] BgHighlighters = new[]
        {
            new MarkerPaletteEntry { Id = "yellow", Name = "荧光黄", LightHex = "#94FDE047", DarkHex = "#5EEAB308", SwatchHex = "#FACC15" },
            new MarkerPaletteEntry { Id = "green",  Name = "薄荷绿", LightHex = "#856EE7B7", DarkHex = "#5410B981", SwatchHex = "#34D399" },
            new MarkerPaletteEntry { Id = "blue",   Name = "晴空蓝", LightHex = "#887DD3FC", DarkHex = "#560EA5E9", SwatchHex = "#38BDF8" },
            new MarkerPaletteEntry { Id = "pink",   Name = "樱花粉", LightHex = "#88F9A8D4", DarkHex = "#56EC4899", SwatchHex = "#F472B6" },
            new MarkerPaletteEntry { Id = "purple", Name = "紫罗兰", LightHex = "#88C4B5FD", DarkHex = "#5C8B5CF6", SwatchHex = "#A78BFA" }
        };

        public static readonly MarkerPaletteEntry[] FgTextColors = new[]
        {
            new MarkerPaletteEntry { Id = "red",    Name = "醒目红字", LightHex = "#DC2626", DarkHex = "#FB7185", SwatchHex = "#EF4444" },
            new MarkerPaletteEntry { Id = "orange", Name = "琥珀橙字", LightHex = "#D97706", DarkHex = "#FBBF24", SwatchHex = "#F59E0B" },
            new MarkerPaletteEntry { Id = "blue",   Name = "深海蓝字", LightHex = "#2563EB", DarkHex = "#60A5FA", SwatchHex = "#3B82F6" }
        };

        private static readonly Dictionary<Color, string> _bgColorToId = new Dictionary<Color, string>();
        private static readonly Dictionary<Color, string> _fgColorToId = new Dictionary<Color, string>();
        private static readonly Dictionary<string, SolidColorBrush> _lightBgBrushes = new Dictionary<string, SolidColorBrush>();
        private static readonly Dictionary<string, SolidColorBrush> _darkBgBrushes = new Dictionary<string, SolidColorBrush>();
        private static readonly Dictionary<string, SolidColorBrush> _lightFgBrushes = new Dictionary<string, SolidColorBrush>();
        private static readonly Dictionary<string, SolidColorBrush> _darkFgBrushes = new Dictionary<string, SolidColorBrush>();

        private static readonly FontFamily _codeFontFamily = new FontFamily("Consolas, Microsoft YaHei");
        private static readonly SolidColorBrush _lightCodeBg = MakeFrozen("#140F172A");
        private static readonly SolidColorBrush _darkCodeBg = MakeFrozen("#520B1120");
        private static readonly SolidColorBrush _lightCodeBorder = MakeFrozen("#2864748B");
        private static readonly SolidColorBrush _darkCodeBorder = MakeFrozen("#4094A3B8");

        private static readonly SolidColorBrush _lightQuoteBg = MakeFrozen("#1064748B");
        private static readonly SolidColorBrush _darkQuoteBg = MakeFrozen("#1EFFFFFF");
        private static readonly SolidColorBrush _lightQuoteBar = MakeFrozen("#94A3B8");
        private static readonly SolidColorBrush _darkQuoteBar = MakeFrozen("#64748B");

        private static readonly SolidColorBrush _lightTodoDoneFg = MakeFrozen("#94A3B8");
        private static readonly SolidColorBrush _darkTodoDoneFg = MakeFrozen("#64748B");

        static RichNoteHelper()
        {
            foreach (var entry in BgHighlighters)
            {
                Color lc = (Color)ColorConverter.ConvertFromString(entry.LightHex);
                Color dc = (Color)ColorConverter.ConvertFromString(entry.DarkHex);
                _bgColorToId[lc] = entry.Id;
                _bgColorToId[dc] = entry.Id;
                _lightBgBrushes[entry.Id] = MakeFrozen(entry.LightHex);
                _darkBgBrushes[entry.Id] = MakeFrozen(entry.DarkHex);
            }

            foreach (var entry in FgTextColors)
            {
                Color lc = (Color)ColorConverter.ConvertFromString(entry.LightHex);
                Color dc = (Color)ColorConverter.ConvertFromString(entry.DarkHex);
                _fgColorToId[lc] = entry.Id;
                _fgColorToId[dc] = entry.Id;
                _lightFgBrushes[entry.Id] = MakeFrozen(entry.LightHex);
                _darkFgBrushes[entry.Id] = MakeFrozen(entry.DarkHex);
            }
        }

        private static SolidColorBrush MakeFrozen(string hex)
        {
            SolidColorBrush b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            b.Freeze();
            return b;
        }

        public static bool IsDarkTheme(string themeId)
        {
            return string.Equals(themeId, "DarkGlass", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(themeId, "NightPaper", StringComparison.OrdinalIgnoreCase);
        }

        public static SolidColorBrush GetBgBrush(string id, bool isDark)
        {
            if (string.IsNullOrEmpty(id)) return null;
            SolidColorBrush b;
            var dict = isDark ? _darkBgBrushes : _lightBgBrushes;
            return dict.TryGetValue(id, out b) ? b : null;
        }

        public static SolidColorBrush GetFgBrush(string id, bool isDark)
        {
            if (string.IsNullOrEmpty(id)) return null;
            SolidColorBrush b;
            var dict = isDark ? _darkFgBrushes : _lightFgBrushes;
            return dict.TryGetValue(id, out b) ? b : null;
        }

        public static SolidColorBrush GetSwatchBrush(string hex)
        {
            return MakeFrozen(hex);
        }

        private static string ResolveBgId(Brush brush)
        {
            SolidColorBrush scb = brush as SolidColorBrush;
            if (scb == null) return null;
            string id;
            return _bgColorToId.TryGetValue(scb.Color, out id) ? id : null;
        }

        private static string ResolveFgId(Brush brush)
        {
            SolidColorBrush scb = brush as SolidColorBrush;
            if (scb == null) return null;
            string id;
            return _fgColorToId.TryGetValue(scb.Color, out id) ? id : null;
        }

        /// <summary>
        /// 将纯文本 + 关键字标记 + 段落块类型（H1-H3/有序列表/无序列表/待办/代码块/引用）构建为 FlowDocument
        /// </summary>
        public static void LoadIntoRichTextBox(
            RichTextBox rtb,
            string content,
            List<TextMarkSpan> marks,
            List<ParagraphBlockMeta> lineBlocks,
            double baseFontSize,
            double lineSpacingMult,
            bool isDark)
        {
            string normalized = (content ?? string.Empty).Replace("\r\n", "\n").Replace("\r", "\n");
            int totalLen = normalized.Length;

            string[] charBg = new string[totalLen];
            string[] charFg = new string[totalLen];
            bool[] charBold = new bool[totalLen];
            bool[] charUnder = new bool[totalLen];

            if (marks != null)
            {
                foreach (TextMarkSpan m in marks)
                {
                    if (m == null || m.Length <= 0 || m.Start >= totalLen)
                        continue;
                    int s = Math.Max(0, m.Start);
                    int e = Math.Min(totalLen, m.Start + m.Length);
                    for (int i = s; i < e; i++)
                    {
                        if (!string.IsNullOrEmpty(m.Bg)) charBg[i] = m.Bg;
                        if (!string.IsNullOrEmpty(m.Fg)) charFg[i] = m.Fg;
                        if (m.Bold) charBold[i] = true;
                        if (m.Underline) charUnder[i] = true;
                    }
                }
            }

            Dictionary<int, ParagraphBlockMeta> blockMap = new Dictionary<int, ParagraphBlockMeta>();
            if (lineBlocks != null)
            {
                foreach (var lb in lineBlocks)
                {
                    if (lb != null && lb.Line >= 0)
                        blockMap[lb.Line] = lb;
                }
            }

            FlowDocument doc = new FlowDocument
            {
                PagePadding = new Thickness(0)
            };

            double baseLineHeight = Math.Round(baseFontSize * lineSpacingMult, 1);
            ApplyParagraphStyleToDocument(doc, baseLineHeight);

            int pos = 0;
            int lineIndex = 0;
            while (pos <= totalLen)
            {
                int nl = normalized.IndexOf('\n', pos);
                int lineEnd = nl >= 0 ? nl : totalLen;

                Paragraph para = new Paragraph();
                ParagraphBlockMeta meta;
                if (blockMap.TryGetValue(lineIndex, out meta))
                {
                    SetBlockKind(para, meta.Kind);
                    SetBlockIndent(para, meta.Indent);
                }
                else
                {
                    SetBlockKind(para, BlockKinds.Body);
                    SetBlockIndent(para, 0);
                }

                int idx = pos;
                while (idx < lineEnd)
                {
                    string bg = charBg[idx];
                    string fg = charFg[idx];
                    bool bold = charBold[idx];
                    bool under = charUnder[idx];

                    int runEnd = idx + 1;
                    while (runEnd < lineEnd &&
                           charBg[runEnd] == bg &&
                           charFg[runEnd] == fg &&
                           charBold[runEnd] == bold &&
                           charUnder[runEnd] == under)
                    {
                        runEnd++;
                    }

                    Run run = new Run(normalized.Substring(idx, runEnd - idx));
                    ApplyStyleToRun(run, bg, fg, bold, under, isDark);
                    para.Inlines.Add(run);
                    idx = runEnd;
                }

                doc.Blocks.Add(para);
                lineIndex++;
                if (nl < 0)
                    break;
                pos = nl + 1;
            }

            if (doc.Blocks.Count == 0)
            {
                doc.Blocks.Add(new Paragraph());
            }

            rtb.Document = doc;
            RefreshAllParagraphVisuals(doc, baseFontSize, lineSpacingMult, isDark);
        }

        public static void ApplyParagraphStyleToDocument(FlowDocument doc, double lineHeight)
        {
            if (doc == null) return;
            Style pStyle = new Style(typeof(Paragraph));
            pStyle.Setters.Add(new Setter(Block.MarginProperty, new Thickness(0)));
            pStyle.Setters.Add(new Setter(Block.LineStackingStrategyProperty, LineStackingStrategy.BlockLineHeight));
            pStyle.Setters.Add(new Setter(Block.LineHeightProperty, lineHeight));
            doc.Resources[typeof(Paragraph)] = pStyle;
        }

        /// <summary>
        /// 统一刷新整篇文档所有段落的视觉样式（H1-H3 字号、列表悬挂缩进、连续代码块合并边框、引用竖条、待办完成态）
        /// </summary>
        public static void RefreshAllParagraphVisuals(FlowDocument doc, double baseFontSize, double lineSpacingMult, bool isDark)
        {
            if (doc == null) return;

            double baseLineHeight = Math.Round(baseFontSize * lineSpacingMult, 1);
            ApplyParagraphStyleToDocument(doc, baseLineHeight);

            List<Paragraph> paras = doc.Blocks.OfType<Paragraph>().ToList();
            for (int i = 0; i < paras.Count; i++)
            {
                Paragraph p = paras[i];
                string kind = GetBlockKind(p);
                int indent = GetBlockIndent(p);
                double indentPx = indent * 26.0;

                string prevKind = i > 0 ? GetBlockKind(paras[i - 1]) : BlockKinds.Body;
                string nextKind = i + 1 < paras.Count ? GetBlockKind(paras[i + 1]) : BlockKinds.Body;

                // 先清空块级局部覆盖属性，确保从代码块/标题切回普通正文时完全干净
                p.ClearValue(TextElement.FontSizeProperty);
                p.ClearValue(TextElement.FontWeightProperty);
                p.ClearValue(TextElement.FontFamilyProperty);
                p.ClearValue(TextElement.ForegroundProperty);
                p.ClearValue(Block.BackgroundProperty);
                p.ClearValue(Block.BorderBrushProperty);
                p.ClearValue(Block.BorderThicknessProperty);
                p.ClearValue(Block.LineHeightProperty);

                switch (kind)
                {
                    case BlockKinds.H1:
                        p.FontSize = Math.Round(baseFontSize * 1.62, 1);
                        p.FontWeight = FontWeights.Bold;
                        p.LineHeight = Math.Round(baseFontSize * 2.25, 1);
                        p.Margin = new Thickness(indentPx, i == 0 ? 4 : 14, 0, 6);
                        p.Padding = new Thickness(0);
                        break;

                    case BlockKinds.H2:
                        p.FontSize = Math.Round(baseFontSize * 1.36, 1);
                        p.FontWeight = FontWeights.Bold;
                        p.LineHeight = Math.Round(baseFontSize * 1.98, 1);
                        p.Margin = new Thickness(indentPx, i == 0 ? 3 : 11, 0, 5);
                        p.Padding = new Thickness(0);
                        break;

                    case BlockKinds.H3:
                        p.FontSize = Math.Round(baseFontSize * 1.17, 1);
                        p.FontWeight = FontWeights.SemiBold;
                        p.LineHeight = Math.Round(baseFontSize * 1.82, 1);
                        p.Margin = new Thickness(indentPx, i == 0 ? 2 : 8, 0, 3);
                        p.Padding = new Thickness(0);
                        break;

                    case BlockKinds.Bullet:
                    case BlockKinds.Numbered:
                        p.Margin = new Thickness(indentPx, 1, 0, 1);
                        // 26px 悬挂左内边距，使换行后的第二行与文字左边缘严格对齐
                        p.Padding = new Thickness(26, 0, 0, 0);
                        break;

                    case BlockKinds.Todo:
                        p.Margin = new Thickness(indentPx, 1, 0, 1);
                        p.Padding = new Thickness(26, 0, 0, 0);
                        break;

                    case BlockKinds.TodoDone:
                        p.Margin = new Thickness(indentPx, 1, 0, 1);
                        p.Padding = new Thickness(26, 0, 0, 0);
                        p.Foreground = isDark ? _darkTodoDoneFg : _lightTodoDoneFg;
                        break;

                    case BlockKinds.Quote:
                        p.BorderBrush = isDark ? _darkQuoteBar : _lightQuoteBar;
                        p.BorderThickness = new Thickness(3.5, 0, 0, 0);
                        p.Background = isDark ? _darkQuoteBg : _lightQuoteBg;
                        p.Padding = new Thickness(14, 5, 12, 5);
                        p.Margin = new Thickness(indentPx, prevKind == BlockKinds.Quote ? 0 : 6, 0, nextKind == BlockKinds.Quote ? 0 : 6);
                        break;

                    case BlockKinds.Code:
                        bool isFirstCode = prevKind != BlockKinds.Code;
                        bool isLastCode = nextKind != BlockKinds.Code;
                        p.FontFamily = _codeFontFamily;
                        p.FontSize = Math.Max(12.0, Math.Round(baseFontSize * 0.91, 1));
                        p.LineHeight = Math.Round(baseFontSize * 1.56, 1);
                        p.Background = isDark ? _darkCodeBg : _lightCodeBg;
                        p.BorderBrush = isDark ? _darkCodeBorder : _lightCodeBorder;
                        p.BorderThickness = new Thickness(1, isFirstCode ? 1 : 0, 1, isLastCode ? 1 : 0);
                        p.Padding = new Thickness(14, isFirstCode ? 9 : 1, 14, isLastCode ? 9 : 1);
                        p.Margin = new Thickness(indentPx, isFirstCode ? 7 : 0, 0, isLastCode ? 7 : 0);
                        break;

                    case BlockKinds.Body:
                    default:
                        p.Margin = new Thickness(indentPx, 0, 0, 0);
                        p.Padding = new Thickness(0);
                        break;
                }
            }
        }

        private static void ApplyStyleToRun(Run run, string bg, string fg, bool bold, bool under, bool isDark)
        {
            SolidColorBrush bgBrush = GetBgBrush(bg, isDark);
            if (bgBrush != null)
                run.Background = bgBrush;

            SolidColorBrush fgBrush = GetFgBrush(fg, isDark);
            if (fgBrush != null)
                run.Foreground = fgBrush;

            if (bold)
                run.FontWeight = FontWeights.Bold;

            if (under)
                run.TextDecorations = TextDecorations.Underline;
        }

        public static void ExtractFromRichTextBox(
            RichTextBox rtb,
            out string plainText,
            out List<TextMarkSpan> marks,
            out List<ParagraphBlockMeta> lineBlocks)
        {
            StringBuilder sb = new StringBuilder();
            List<TextMarkSpan> rawSpans = new List<TextMarkSpan>();
            lineBlocks = new List<ParagraphBlockMeta>();

            if (rtb != null && rtb.Document != null)
            {
                int lineIdx = 0;
                foreach (Block block in rtb.Document.Blocks)
                {
                    Paragraph para = block as Paragraph;
                    if (para == null) continue;

                    if (lineIdx > 0)
                    {
                        sb.Append('\n');
                    }

                    string kind = GetBlockKind(para);
                    int indent = GetBlockIndent(para);
                    if (kind != BlockKinds.Body || indent > 0)
                    {
                        lineBlocks.Add(new ParagraphBlockMeta
                        {
                            Line = lineIdx,
                            Kind = kind,
                            Indent = indent
                        });
                    }

                    ExtractInlines(para.Inlines, null, null, false, false, sb, rawSpans);
                    lineIdx++;
                }
            }

            plainText = sb.ToString();
            marks = MergeAdjacentSpans(rawSpans);
        }

        /// <summary>
        /// 导出带列表序号/圆点/标题前缀的可读文本（供「复制全文」粘贴到微信/外部软件使用）
        /// </summary>
        public static string FormatNoteForExternalClipboard(NoteItem note)
        {
            if (note == null) return string.Empty;

            string normalized = (note.Content ?? string.Empty).Replace("\r\n", "\n").Replace("\r", "\n");
            string[] lines = normalized.Split('\n');

            Dictionary<int, ParagraphBlockMeta> blockMap = new Dictionary<int, ParagraphBlockMeta>();
            if (note.LineBlocks != null)
            {
                foreach (var lb in note.LineBlocks)
                {
                    if (lb != null && lb.Line >= 0)
                        blockMap[lb.Line] = lb;
                }
            }

            StringBuilder sb = new StringBuilder();
            if (!string.IsNullOrWhiteSpace(note.Title))
            {
                sb.AppendLine(note.Title.Trim());
            }

            int[] olCounters = new int[6];
            for (int i = 0; i < lines.Length; i++)
            {
                if (i > 0) sb.AppendLine();

                ParagraphBlockMeta meta;
                string kind = blockMap.TryGetValue(i, out meta) ? BlockKinds.Normalize(meta.Kind) : BlockKinds.Body;
                int indent = meta != null ? Math.Max(0, Math.Min(5, meta.Indent)) : 0;

                if (kind != BlockKinds.Numbered)
                {
                    for (int lv = indent; lv < olCounters.Length; lv++)
                        olCounters[lv] = 0;
                }

                string indentPrefix = indent > 0 ? new string(' ', indent * 2) : "";
                switch (kind)
                {
                    case BlockKinds.Bullet:
                        sb.Append(indentPrefix).Append("• ").Append(lines[i]);
                        break;
                    case BlockKinds.Numbered:
                        for (int lv = indent + 1; lv < olCounters.Length; lv++)
                            olCounters[lv] = 0;
                        olCounters[indent]++;
                        sb.Append(indentPrefix).Append(olCounters[indent]).Append(". ").Append(lines[i]);
                        break;
                    case BlockKinds.Todo:
                        sb.Append(indentPrefix).Append("☐ ").Append(lines[i]);
                        break;
                    case BlockKinds.TodoDone:
                        sb.Append(indentPrefix).Append("☑ ").Append(lines[i]);
                        break;
                    case BlockKinds.Quote:
                        sb.Append(indentPrefix).Append("> ").Append(lines[i]);
                        break;
                    default:
                        sb.Append(indentPrefix).Append(lines[i]);
                        break;
                }
            }

            return sb.ToString();
        }

        /// <summary>
        /// 一键将笔记中已有的 Markdown 语法（# / ## / ### / 1. / - / * / > / ``` / **粗体**）解析转换为可视化块级排版
        /// </summary>
        public static int ConvertMarkdownSyntaxInNote(NoteItem note)
        {
            if (note == null || string.IsNullOrEmpty(note.Content))
                return 0;

            string normalized = note.Content.Replace("\r\n", "\n").Replace("\r", "\n");
            string[] rawLines = normalized.Split('\n');

            Dictionary<int, ParagraphBlockMeta> existingBlocks = new Dictionary<int, ParagraphBlockMeta>();
            if (note.LineBlocks != null)
            {
                foreach (var lb in note.LineBlocks)
                    if (lb != null && lb.Line >= 0) existingBlocks[lb.Line] = lb;
            }

            List<string> newLines = new List<string>();
            List<ParagraphBlockMeta> newBlocks = new List<ParagraphBlockMeta>();
            List<TextMarkSpan> newMarks = new List<TextMarkSpan>();

            bool inCodeFence = false;
            int convertedCount = 0;
            int globalCharOffset = 0;

            for (int i = 0; i < rawLines.Length; i++)
            {
                string ln = rawLines[i];
                string trimmedStart = ln.TrimStart(' ', '\t');
                int leadingSpaces = ln.Length - trimmedStart.Length;
                int autoIndent = Math.Min(4, leadingSpaces / 2);

                if (trimmedStart.StartsWith("```"))
                {
                    inCodeFence = !inCodeFence;
                    convertedCount++;
                    continue; // 移除围栏行本身
                }

                ParagraphBlockMeta prevMeta;
                existingBlocks.TryGetValue(i, out prevMeta);
                string kind = prevMeta != null ? BlockKinds.Normalize(prevMeta.Kind) : BlockKinds.Body;
                int indent = prevMeta != null ? prevMeta.Indent : 0;
                string bodyText = ln;

                if (inCodeFence)
                {
                    kind = BlockKinds.Code;
                    convertedCount++;
                }
                else if (kind == BlockKinds.Body)
                {
                    if (trimmedStart.StartsWith("### "))
                    {
                        kind = BlockKinds.H3; bodyText = trimmedStart.Substring(4); convertedCount++;
                    }
                    else if (trimmedStart.StartsWith("###") && trimmedStart.Length > 3 && trimmedStart[3] != '#')
                    {
                        kind = BlockKinds.H3; bodyText = trimmedStart.Substring(3).TrimStart(); convertedCount++;
                    }
                    else if (trimmedStart.StartsWith("## "))
                    {
                        kind = BlockKinds.H2; bodyText = trimmedStart.Substring(3); convertedCount++;
                    }
                    else if (trimmedStart.StartsWith("##") && trimmedStart.Length > 2 && trimmedStart[2] != '#')
                    {
                        kind = BlockKinds.H2; bodyText = trimmedStart.Substring(2).TrimStart(); convertedCount++;
                    }
                    else if (trimmedStart.StartsWith("# "))
                    {
                        kind = BlockKinds.H1; bodyText = trimmedStart.Substring(2); convertedCount++;
                    }
                    else if (trimmedStart.StartsWith("- [x] ") || trimmedStart.StartsWith("- [X] ") || trimmedStart.StartsWith("☑ "))
                    {
                        kind = BlockKinds.TodoDone;
                        bodyText = trimmedStart.StartsWith("☑ ") ? trimmedStart.Substring(2) : trimmedStart.Substring(6);
                        indent = autoIndent; convertedCount++;
                    }
                    else if (trimmedStart.StartsWith("- [ ] ") || trimmedStart.StartsWith("☐ "))
                    {
                        kind = BlockKinds.Todo;
                        bodyText = trimmedStart.StartsWith("☐ ") ? trimmedStart.Substring(2) : trimmedStart.Substring(6);
                        indent = autoIndent; convertedCount++;
                    }
                    else if (trimmedStart.StartsWith("- ") || trimmedStart.StartsWith("* ") || trimmedStart.StartsWith("• "))
                    {
                        kind = BlockKinds.Bullet;
                        bodyText = trimmedStart.Substring(2);
                        indent = autoIndent; convertedCount++;
                    }
                    else if (trimmedStart.StartsWith("> "))
                    {
                        kind = BlockKinds.Quote;
                        bodyText = trimmedStart.Substring(2);
                        indent = autoIndent; convertedCount++;
                    }
                    else
                    {
                        // 检测 1. xxx 或 1.**xxx**
                        int dotIdx = trimmedStart.IndexOf('.');
                        if (dotIdx >= 1 && dotIdx <= 3)
                        {
                            bool allDigits = true;
                            for (int d = 0; d < dotIdx; d++)
                            {
                                if (!char.IsDigit(trimmedStart[d])) { allDigits = false; break; }
                            }
                            if (allDigits && dotIdx + 1 < trimmedStart.Length &&
                                (trimmedStart[dotIdx + 1] == ' ' || trimmedStart[dotIdx + 1] == '*'))
                            {
                                kind = BlockKinds.Numbered;
                                bodyText = trimmedStart.Substring(dotIdx + 1).TrimStart(' ');
                                indent = autoIndent;
                                convertedCount++;
                            }
                        }
                    }
                }

                // 解析行内 **加粗** 语法（非代码块时）
                string cleanedLine;
                if (kind != BlockKinds.Code && bodyText.Contains("**"))
                {
                    cleanedLine = StripInlineMarkdownBold(bodyText, globalCharOffset, newMarks, ref convertedCount);
                }
                else
                {
                    cleanedLine = bodyText;
                }

                int outLineIdx = newLines.Count;
                newLines.Add(cleanedLine);
                if (kind != BlockKinds.Body || indent > 0)
                {
                    newBlocks.Add(new ParagraphBlockMeta
                    {
                        Line = outLineIdx,
                        Kind = kind,
                        Indent = indent
                    });
                }

                globalCharOffset += cleanedLine.Length + 1;
            }

            if (convertedCount > 0)
            {
                note.Content = string.Join("\n", newLines);
                note.LineBlocks = newBlocks;
                if (newMarks.Count > 0)
                    note.Marks.AddRange(newMarks);
            }

            return convertedCount;
        }

        private static string StripInlineMarkdownBold(string line, int lineGlobalStart, List<TextMarkSpan> outMarks, ref int convertedCount)
        {
            StringBuilder sb = new StringBuilder();
            int i = 0;
            while (i < line.Length)
            {
                int open = line.IndexOf("**", i, StringComparison.Ordinal);
                if (open < 0)
                {
                    sb.Append(line.Substring(i));
                    break;
                }

                int close = line.IndexOf("**", open + 2, StringComparison.Ordinal);
                if (close < 0 || close == open + 2)
                {
                    sb.Append(line.Substring(i));
                    break;
                }

                sb.Append(line.Substring(i, open - i));
                int boldStart = lineGlobalStart + sb.Length;
                string inner = line.Substring(open + 2, close - (open + 2));
                sb.Append(inner);
                outMarks.Add(new TextMarkSpan
                {
                    Start = boldStart,
                    Length = inner.Length,
                    Bold = true
                });
                convertedCount++;
                i = close + 2;
            }
            return sb.ToString();
        }

        private static void ExtractInlines(
            InlineCollection inlines,
            string inheritedBg,
            string inheritedFg,
            bool inheritedBold,
            bool inheritedUnder,
            StringBuilder sb,
            List<TextMarkSpan> spans)
        {
            if (inlines == null) return;

            foreach (Inline inline in inlines)
            {
                string bg = ResolveBgId(inline.ReadLocalValue(TextElement.BackgroundProperty) as Brush) ?? inheritedBg;
                string fg = ResolveFgId(inline.ReadLocalValue(TextElement.ForegroundProperty) as Brush) ?? inheritedFg;

                object localWeight = inline.ReadLocalValue(TextElement.FontWeightProperty);
                bool bold = (localWeight is FontWeight && (FontWeight)localWeight == FontWeights.Bold) || inheritedBold;

                object localDeco = inline.ReadLocalValue(Inline.TextDecorationsProperty);
                bool under = inheritedUnder;
                if (localDeco is TextDecorationCollection)
                {
                    TextDecorationCollection tdc = (TextDecorationCollection)localDeco;
                    if (tdc.Count > 0) under = true;
                }

                Run run = inline as Run;
                if (run != null)
                {
                    string txt = (run.Text ?? string.Empty).Replace("\r\n", "\n").Replace("\r", "\n");
                    if (txt.Length > 0)
                    {
                        int start = sb.Length;
                        sb.Append(txt);

                        TextMarkSpan candidate = new TextMarkSpan
                        {
                            Start = start,
                            Length = txt.Length,
                            Bg = bg,
                            Fg = fg,
                            Bold = bold,
                            Underline = under
                        };
                        if (candidate.HasAnyStyle)
                            spans.Add(candidate);
                    }
                    continue;
                }

                if (inline is LineBreak)
                {
                    sb.Append('\n');
                    continue;
                }

                Span spanGroup = inline as Span;
                if (spanGroup != null)
                {
                    ExtractInlines(spanGroup.Inlines, bg, fg, bold, under, sb, spans);
                }
            }
        }

        private static List<TextMarkSpan> MergeAdjacentSpans(List<TextMarkSpan> spans)
        {
            var merged = new List<TextMarkSpan>();
            foreach (TextMarkSpan s in spans)
            {
                if (s == null || s.Length <= 0 || !s.HasAnyStyle)
                    continue;

                if (merged.Count > 0)
                {
                    TextMarkSpan last = merged[merged.Count - 1];
                    if (last.Start + last.Length == s.Start && last.SameStyle(s))
                    {
                        last.Length += s.Length;
                        continue;
                    }
                }
                merged.Add(s);
            }
            return merged;
        }

        #region Caret & Selection Position Capture / Restore + Unified Undo/Redo History

        public static void GetSelectionCoords(
            RichTextBox rtb,
            out int startLine,
            out int startCol,
            out int endLine,
            out int endCol)
        {
            startLine = 0; startCol = 0; endLine = 0; endCol = 0;
            if (rtb == null || rtb.Document == null || rtb.Selection == null)
                return;

            GetPointerLineAndCol(rtb.Document, rtb.Selection.Start, out startLine, out startCol);
            if (rtb.Selection.IsEmpty)
            {
                endLine = startLine;
                endCol = startCol;
            }
            else
            {
                GetPointerLineAndCol(rtb.Document, rtb.Selection.End, out endLine, out endCol);
            }
        }

        private static void GetPointerLineAndCol(FlowDocument doc, TextPointer target, out int lineIdx, out int colOffset)
        {
            lineIdx = 0;
            colOffset = 0;
            if (doc == null || target == null)
                return;

            Paragraph targetPara = target.Paragraph;
            int idx = 0;
            foreach (Block b in doc.Blocks)
            {
                Paragraph p = b as Paragraph;
                if (p == null) continue;
                if (p == targetPara)
                {
                    lineIdx = idx;
                    try
                    {
                        string prefix = new TextRange(p.ContentStart, target).Text ?? string.Empty;
                        colOffset = prefix.Replace("\r\n", "\n").Length;
                    }
                    catch
                    {
                        colOffset = 0;
                    }
                    return;
                }
                idx++;
            }
        }

        public static void RestoreSelectionCoords(
            RichTextBox rtb,
            int startLine,
            int startCol,
            int endLine,
            int endCol)
        {
            if (rtb == null || rtb.Document == null)
                return;

            TextPointer pStart = ResolveLineAndColToPointer(rtb.Document, startLine, startCol);
            TextPointer pEnd = (startLine == endLine && startCol == endCol)
                ? pStart
                : ResolveLineAndColToPointer(rtb.Document, endLine, endCol);

            if (pStart != null && pEnd != null)
            {
                try
                {
                    rtb.Selection.Select(pStart, pEnd);
                }
                catch { }
            }
        }

        private static TextPointer ResolveLineAndColToPointer(FlowDocument doc, int lineIdx, int colOffset)
        {
            List<Paragraph> paras = doc.Blocks.OfType<Paragraph>().ToList();
            if (paras.Count == 0)
                return doc.ContentStart;

            int clampedLine = Math.Max(0, Math.Min(paras.Count - 1, lineIdx));
            Paragraph para = paras[clampedLine];

            int remaining = Math.Max(0, colOffset);
            TextPointer cur = para.ContentStart;
            while (cur != null && cur.CompareTo(para.ContentEnd) < 0)
            {
                TextPointerContext ctx = cur.GetPointerContext(LogicalDirection.Forward);
                if (ctx == TextPointerContext.Text)
                {
                    string runTxt = cur.GetTextInRun(LogicalDirection.Forward);
                    if (remaining <= runTxt.Length)
                    {
                        return cur.GetPositionAtOffset(remaining, LogicalDirection.Forward) ?? para.ContentEnd;
                    }
                    remaining -= runTxt.Length;
                    cur = cur.GetPositionAtOffset(runTxt.Length, LogicalDirection.Forward);
                }
                else if (ctx == TextPointerContext.ElementStart || ctx == TextPointerContext.ElementEnd)
                {
                    Inline el = cur.GetAdjacentElement(LogicalDirection.Forward) as Inline;
                    if (ctx == TextPointerContext.ElementStart && el is LineBreak)
                    {
                        if (remaining == 0)
                            return cur;
                        remaining--;
                    }
                    cur = cur.GetNextContextPosition(LogicalDirection.Forward);
                }
                else
                {
                    cur = cur.GetNextContextPosition(LogicalDirection.Forward);
                }
            }

            return para.ContentEnd;
        }

        #endregion
    }

    /// <summary>
    /// 完整记录正文文本、关键字标记、段落格式（H1~H3/列表/代码块/缩进）及光标坐标的历史快照
    /// </summary>
    public class NoteUndoSnapshot
    {
        public string Content;
        public List<TextMarkSpan> Marks;
        public List<ParagraphBlockMeta> LineBlocks;
        public int StartLine;
        public int StartCol;
        public int EndLine;
        public int EndCol;
        public double ScrollOffset;
        public DateTime TimestampUtc;
        public bool IsTypingCoalesceable;

        public NoteUndoSnapshot Clone()
        {
            return new NoteUndoSnapshot
            {
                Content = Content ?? string.Empty,
                Marks = Marks != null ? Marks.Select(m => m.Clone()).ToList() : new List<TextMarkSpan>(),
                LineBlocks = LineBlocks != null ? LineBlocks.Select(b => b.Clone()).ToList() : new List<ParagraphBlockMeta>(),
                StartLine = StartLine,
                StartCol = StartCol,
                EndLine = EndLine,
                EndCol = EndCol,
                ScrollOffset = ScrollOffset,
                TimestampUtc = TimestampUtc,
                IsTypingCoalesceable = IsTypingCoalesceable
            };
        }

        public bool SameDocumentState(NoteUndoSnapshot other)
        {
            if (other == null) return false;
            if (!string.Equals(Content ?? "", other.Content ?? "", StringComparison.Ordinal))
                return false;

            int mCount1 = Marks != null ? Marks.Count : 0;
            int mCount2 = other.Marks != null ? other.Marks.Count : 0;
            if (mCount1 != mCount2) return false;
            for (int i = 0; i < mCount1; i++)
            {
                var a = Marks[i];
                var b = other.Marks[i];
                if (a.Start != b.Start || a.Length != b.Length || !a.SameStyle(b))
                    return false;
            }

            int bCount1 = LineBlocks != null ? LineBlocks.Count : 0;
            int bCount2 = other.LineBlocks != null ? other.LineBlocks.Count : 0;
            if (bCount1 != bCount2) return false;
            for (int i = 0; i < bCount1; i++)
            {
                var a = LineBlocks[i];
                var b = other.LineBlocks[i];
                if (a.Line != b.Line ||
                    a.Indent != b.Indent ||
                    !string.Equals(BlockKinds.Normalize(a.Kind), BlockKinds.Normalize(b.Kind), StringComparison.Ordinal))
                    return false;
            }

            return true;
        }
    }

    public class NoteUndoHistory
    {
        private const int MaxSteps = 80;
        private readonly List<NoteUndoSnapshot> _undoStack = new List<NoteUndoSnapshot>();
        private readonly List<NoteUndoSnapshot> _redoStack = new List<NoteUndoSnapshot>();

        public bool CanUndo
        {
            get { return _undoStack.Count > 1; }
        }

        public bool CanRedo
        {
            get { return _redoStack.Count > 0; }
        }

        public void EnsureInitialized(NoteUndoSnapshot initial)
        {
            if (_undoStack.Count == 0 && initial != null)
            {
                NoteUndoSnapshot snap = initial.Clone();
                snap.IsTypingCoalesceable = false;
                _undoStack.Add(snap);
            }
        }

        /// <summary>
        /// 更新栈顶快照的最新光标位置（保证撤销回退到前一步时，光标停在操作发生前的准确位置）
        /// </summary>
        public void UpdateTopCaret(int startLine, int startCol, int endLine, int endCol, double scrollOffset)
        {
            if (_undoStack.Count > 0)
            {
                NoteUndoSnapshot top = _undoStack[_undoStack.Count - 1];
                top.StartLine = startLine;
                top.StartCol = startCol;
                top.EndLine = endLine;
                top.EndCol = endCol;
                top.ScrollOffset = scrollOffset;
            }
        }

        public void PushExplicitStep(NoteUndoSnapshot next)
        {
            if (next == null) return;
            NoteUndoSnapshot clone = next.Clone();
            clone.IsTypingCoalesceable = false;
            clone.TimestampUtc = DateTime.UtcNow;

            if (_undoStack.Count > 0 && _undoStack[_undoStack.Count - 1].SameDocumentState(clone))
            {
                _undoStack[_undoStack.Count - 1] = clone;
                return;
            }

            _undoStack.Add(clone);
            if (_undoStack.Count > MaxSteps)
                _undoStack.RemoveAt(0);
            _redoStack.Clear();
        }

        public void PushTypingStep(NoteUndoSnapshot next)
        {
            if (next == null) return;
            DateTime now = DateTime.UtcNow;
            NoteUndoSnapshot clone = next.Clone();
            clone.TimestampUtc = now;

            if (_undoStack.Count > 0)
            {
                NoteUndoSnapshot top = _undoStack[_undoStack.Count - 1];
                if (top.SameDocumentState(clone))
                {
                    top.StartLine = clone.StartLine;
                    top.StartCol = clone.StartCol;
                    top.EndLine = clone.EndLine;
                    top.EndCol = clone.EndCol;
                    return;
                }

                // 连续快速打字（间隔 < 700ms、未跨行换行、字数变化 <= 8）合并为一个自然词句撤销步
                int lenDiff = Math.Abs((clone.Content ?? "").Length - (top.Content ?? "").Length);
                int lineCountTop = CountLines(top.Content);
                int lineCountNext = CountLines(clone.Content);
                if (top.IsTypingCoalesceable &&
                    (now - top.TimestampUtc).TotalMilliseconds < 700 &&
                    lineCountTop == lineCountNext &&
                    lenDiff <= 8)
                {
                    clone.IsTypingCoalesceable = true;
                    _undoStack[_undoStack.Count - 1] = clone;
                    _redoStack.Clear();
                    return;
                }
            }

            clone.IsTypingCoalesceable = true;
            _undoStack.Add(clone);
            if (_undoStack.Count > MaxSteps)
                _undoStack.RemoveAt(0);
            _redoStack.Clear();
        }

        public void SealTopStep()
        {
            if (_undoStack.Count > 0)
                _undoStack[_undoStack.Count - 1].IsTypingCoalesceable = false;
        }

        public NoteUndoSnapshot Undo()
        {
            if (!CanUndo)
                return null;

            NoteUndoSnapshot popped = _undoStack[_undoStack.Count - 1];
            popped.IsTypingCoalesceable = false;
            _undoStack.RemoveAt(_undoStack.Count - 1);
            _redoStack.Add(popped);

            NoteUndoSnapshot target = _undoStack[_undoStack.Count - 1];
            target.IsTypingCoalesceable = false;
            return target.Clone();
        }

        public NoteUndoSnapshot Redo()
        {
            if (!CanRedo)
                return null;

            NoteUndoSnapshot restored = _redoStack[_redoStack.Count - 1];
            _redoStack.RemoveAt(_redoStack.Count - 1);
            restored.IsTypingCoalesceable = false;
            _undoStack.Add(restored);
            return restored.Clone();
        }

        private static int CountLines(string s)
        {
            if (string.IsNullOrEmpty(s)) return 1;
            int c = 1;
            for (int i = 0; i < s.Length; i++)
                if (s[i] == '\n') c++;
            return c;
        }
    }
}
