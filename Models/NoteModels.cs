using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.Serialization;
using System.Windows;
using System.Windows.Media;

namespace FloatNote.Models
{
    [DataContract]
    public class NoteItem : INotifyPropertyChanged
    {
        private string _id;
        private string _title;
        private string _content;
        private string _accentHex;
        private bool _isPinned;
        private string _updatedAtIso;
        private List<string> _imageFiles;
        private List<TextMarkSpan> _marks;
        private List<ParagraphBlockMeta> _lineBlocks;

        // 桌面常驻待办贴纸属性
        private bool _isDesktopPinned;
        private double _desktopLeft;
        private double _desktopTop;
        private double _desktopWidth;
        private double _desktopHeight;
        private bool _hasDesktopBounds;
        private double _desktopOpacity = 0.94;
        private bool _desktopTopmost = true;
        private bool _desktopLocked;
        private bool _desktopClickThrough;
        private string _reminderAtIso;
        private bool _reminderNotified;

        [OnDeserializing]
        private void OnDeserializing(StreamingContext context)
        {
            _desktopOpacity = 0.94;
            _desktopTopmost = true;
        }

        [DataMember(Order = 1)]
        public string Id
        {
            get { return _id; }
            set { _id = value; OnPropertyChanged("Id"); }
        }

        [DataMember(Order = 2)]
        public string Title
        {
            get { return _title ?? string.Empty; }
            set
            {
                if (_title != value)
                {
                    _title = value;
                    OnPropertyChanged("Title");
                    OnPropertyChanged("DisplayTitle");
                }
            }
        }

        [DataMember(Order = 3)]
        public string Content
        {
            get { return _content ?? string.Empty; }
            set
            {
                if (_content != value)
                {
                    _content = value;
                    OnPropertyChanged("Content");
                    OnPropertyChanged("DisplayTitle");
                    OnPropertyChanged("PreviewSnippet");
                }
            }
        }

        [DataMember(Order = 4)]
        public string AccentHex
        {
            get { return string.IsNullOrWhiteSpace(_accentHex) ? "#3B82F6" : _accentHex; }
            set
            {
                if (_accentHex != value)
                {
                    _accentHex = value;
                    OnPropertyChanged("AccentHex");
                    OnPropertyChanged("AccentBrush");
                }
            }
        }

        [DataMember(Order = 5)]
        public bool IsPinned
        {
            get { return _isPinned; }
            set
            {
                if (_isPinned != value)
                {
                    _isPinned = value;
                    OnPropertyChanged("IsPinned");
                    OnPropertyChanged("PinBadgeVisibility");
                }
            }
        }

        [DataMember(Order = 6)]
        public string UpdatedAtIso
        {
            get { return _updatedAtIso; }
            set
            {
                if (_updatedAtIso != value)
                {
                    _updatedAtIso = value;
                    OnPropertyChanged("UpdatedAtIso");
                    OnPropertyChanged("DisplayTime");
                }
            }
        }

        [DataMember(Order = 7)]
        public List<string> ImageFiles
        {
            get
            {
                if (_imageFiles == null)
                    _imageFiles = new List<string>();
                return _imageFiles;
            }
            set
            {
                _imageFiles = value ?? new List<string>();
                NotifyImagesChanged();
            }
        }

        [DataMember(Order = 8)]
        public List<TextMarkSpan> Marks
        {
            get
            {
                if (_marks == null)
                    _marks = new List<TextMarkSpan>();
                return _marks;
            }
            set
            {
                _marks = value ?? new List<TextMarkSpan>();
            }
        }

        [DataMember(Order = 9, EmitDefaultValue = false)]
        public List<ParagraphBlockMeta> LineBlocks
        {
            get
            {
                if (_lineBlocks == null)
                    _lineBlocks = new List<ParagraphBlockMeta>();
                return _lineBlocks;
            }
            set
            {
                _lineBlocks = value ?? new List<ParagraphBlockMeta>();
            }
        }

        [DataMember(Order = 10, EmitDefaultValue = false)]
        public bool IsDesktopPinned
        {
            get { return _isDesktopPinned; }
            set
            {
                if (_isDesktopPinned != value)
                {
                    _isDesktopPinned = value;
                    OnPropertyChanged("IsDesktopPinned");
                    OnPropertyChanged("DesktopPinBadgeVisibility");
                }
            }
        }

        [DataMember(Order = 11, EmitDefaultValue = false)]
        public double DesktopLeft
        {
            get { return _desktopLeft; }
            set { _desktopLeft = value; }
        }

        [DataMember(Order = 12, EmitDefaultValue = false)]
        public double DesktopTop
        {
            get { return _desktopTop; }
            set { _desktopTop = value; }
        }

        [DataMember(Order = 13, EmitDefaultValue = false)]
        public double DesktopWidth
        {
            get { return _desktopWidth <= 100 ? 340 : _desktopWidth; }
            set { _desktopWidth = value; }
        }

        [DataMember(Order = 14, EmitDefaultValue = false)]
        public double DesktopHeight
        {
            get { return _desktopHeight <= 100 ? 320 : _desktopHeight; }
            set { _desktopHeight = value; }
        }

        [DataMember(Order = 15, EmitDefaultValue = false)]
        public bool HasDesktopBounds
        {
            get { return _hasDesktopBounds; }
            set { _hasDesktopBounds = value; }
        }

        [DataMember(Order = 16, EmitDefaultValue = false)]
        public double DesktopOpacity
        {
            get { return (_desktopOpacity < 0.35 || _desktopOpacity > 1.0) ? 0.94 : _desktopOpacity; }
            set { _desktopOpacity = Math.Max(0.35, Math.Min(1.0, value)); }
        }

        [DataMember(Order = 17)]
        public bool DesktopTopmost
        {
            get { return _desktopTopmost; }
            set { _desktopTopmost = value; }
        }

        [DataMember(Order = 18, EmitDefaultValue = false)]
        public bool DesktopLocked
        {
            get { return _desktopLocked; }
            set { _desktopLocked = value; }
        }

        [DataMember(Order = 19, EmitDefaultValue = false)]
        public bool DesktopClickThrough
        {
            get { return _desktopClickThrough; }
            set { _desktopClickThrough = value; }
        }

        [DataMember(Order = 20, EmitDefaultValue = false)]
        public string ReminderAtIso
        {
            get { return _reminderAtIso; }
            set
            {
                if (_reminderAtIso != value)
                {
                    _reminderAtIso = value;
                    OnPropertyChanged("ReminderAtIso");
                    OnPropertyChanged("HasActiveReminder");
                    OnPropertyChanged("ReminderBadgeText");
                    OnPropertyChanged("ReminderBadgeVisibility");
                }
            }
        }

        [DataMember(Order = 21, EmitDefaultValue = false)]
        public bool ReminderNotified
        {
            get { return _reminderNotified; }
            set
            {
                if (_reminderNotified != value)
                {
                    _reminderNotified = value;
                    OnPropertyChanged("ReminderNotified");
                    OnPropertyChanged("HasActiveReminder");
                    OnPropertyChanged("ReminderBadgeText");
                    OnPropertyChanged("ReminderBadgeVisibility");
                }
            }
        }

        public DateTime ReminderAtUtc
        {
            get
            {
                DateTime dt;
                if (!string.IsNullOrEmpty(_reminderAtIso) &&
                    DateTime.TryParse(_reminderAtIso, null, System.Globalization.DateTimeStyles.RoundtripKind, out dt))
                {
                    return dt.ToUniversalTime();
                }
                return DateTime.MinValue;
            }
        }

        public bool HasActiveReminder
        {
            get { return !_reminderNotified && ReminderAtUtc != DateTime.MinValue; }
        }

        public string ReminderBadgeText
        {
            get
            {
                DateTime utc = ReminderAtUtc;
                if (utc == DateTime.MinValue || _reminderNotified)
                    return string.Empty;
                DateTime local = utc.ToLocalTime();
                if (local.Date == DateTime.Now.Date)
                    return "⏰ " + local.ToString("HH:mm");
                return "⏰ " + local.ToString("MM-dd HH:mm");
            }
        }

        public Visibility ReminderBadgeVisibility
        {
            get { return HasActiveReminder ? Visibility.Visible : Visibility.Collapsed; }
        }

        public Visibility DesktopPinBadgeVisibility
        {
            get { return _isDesktopPinned ? Visibility.Visible : Visibility.Collapsed; }
        }

        public void NotifyImagesChanged()
        {
            OnPropertyChanged("ImageFiles");
            OnPropertyChanged("ImageCount");
            OnPropertyChanged("ImageBadgeText");
            OnPropertyChanged("ImageBadgeVisibility");
            OnPropertyChanged("DisplayTitle");
            OnPropertyChanged("PreviewSnippet");
        }

        public int ImageCount
        {
            get { return _imageFiles != null ? _imageFiles.Count : 0; }
        }

        public string ImageBadgeText
        {
            get { return ImageCount > 0 ? ("🖼 " + ImageCount) : string.Empty; }
        }

        public Visibility ImageBadgeVisibility
        {
            get { return ImageCount > 0 ? Visibility.Visible : Visibility.Collapsed; }
        }

        public DateTime UpdatedAtUtc
        {
            get
            {
                DateTime dt;
                if (!string.IsNullOrEmpty(_updatedAtIso) &&
                    DateTime.TryParse(_updatedAtIso, null, System.Globalization.DateTimeStyles.RoundtripKind, out dt))
                {
                    return dt.ToUniversalTime();
                }
                return DateTime.MinValue;
            }
        }

        public void Touch()
        {
            UpdatedAtIso = DateTime.UtcNow.ToString("o");
        }

        public string DisplayTitle
        {
            get
            {
                if (!string.IsNullOrWhiteSpace(_title))
                    return _title.Trim();

                if (!string.IsNullOrWhiteSpace(_content))
                {
                    string[] lines = _content.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                    foreach (string line in lines)
                    {
                        string trimmed = line.Trim();
                        if (trimmed.Length > 0)
                        {
                            return trimmed.Length > 26 ? trimmed.Substring(0, 26) + "…" : trimmed;
                        }
                    }
                }

                if (ImageCount > 0)
                    return string.Format("图片便签 ({0} 张)", ImageCount);

                return "未命名便签";
            }
        }

        public string PreviewSnippet
        {
            get
            {
                if (string.IsNullOrWhiteSpace(_content))
                {
                    if (ImageCount > 0)
                        return string.Format("（附带 {0} 张截图/图片，点击查看）", ImageCount);
                    return "（空白便签，点击直接输入内容…）";
                }

                string normalized = _content.Replace("\r\n", "\n").Trim();
                string[] lines = normalized.Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);

                int startIdx = (string.IsNullOrWhiteSpace(_title) && lines.Length > 1) ? 1 : 0;
                List<string> picked = new List<string>();
                for (int i = startIdx; i < lines.Length && picked.Count < 3; i++)
                {
                    string ln = lines[i].Trim();
                    if (ln.Length > 0)
                        picked.Add(ln);
                }

                string joined = picked.Count > 0 ? string.Join("\n", picked) : normalized;
                return joined.Length > 140 ? joined.Substring(0, 140) + "…" : joined;
            }
        }

        public string DisplayTime
        {
            get
            {
                DateTime utc = UpdatedAtUtc;
                if (utc == DateTime.MinValue)
                    return "";
                DateTime local = utc.ToLocalTime();
                DateTime now = DateTime.Now;
                if (local.Date == now.Date)
                    return local.ToString("HH:mm");
                if (local.Year == now.Year)
                    return local.ToString("MM-dd HH:mm");
                return local.ToString("yyyy-MM-dd");
            }
        }

        public SolidColorBrush AccentBrush
        {
            get
            {
                try
                {
                    Color c = (Color)ColorConverter.ConvertFromString(AccentHex);
                    SolidColorBrush brush = new SolidColorBrush(c);
                    brush.Freeze();
                    return brush;
                }
                catch
                {
                    return Brushes.DodgerBlue;
                }
            }
        }

        public Visibility PinBadgeVisibility
        {
            get { return _isPinned ? Visibility.Visible : Visibility.Collapsed; }
        }

        public event PropertyChangedEventHandler PropertyChanged;
        protected void OnPropertyChanged(string name)
        {
            PropertyChangedEventHandler handler = PropertyChanged;
            if (handler != null)
                handler(this, new PropertyChangedEventArgs(name));
        }
    }

    [DataContract]
    public class TextMarkSpan
    {
        [DataMember(Order = 1)]
        public int Start { get; set; }

        [DataMember(Order = 2)]
        public int Length { get; set; }

        [DataMember(Order = 3, EmitDefaultValue = false)]
        public string Bg { get; set; }

        [DataMember(Order = 4, EmitDefaultValue = false)]
        public string Fg { get; set; }

        [DataMember(Order = 5, EmitDefaultValue = false)]
        public bool Bold { get; set; }

        [DataMember(Order = 6, EmitDefaultValue = false)]
        public bool Underline { get; set; }

        public TextMarkSpan Clone()
        {
            return new TextMarkSpan
            {
                Start = Start,
                Length = Length,
                Bg = Bg,
                Fg = Fg,
                Bold = Bold,
                Underline = Underline
            };
        }

        public bool SameStyle(TextMarkSpan other)
        {
            if (other == null) return false;
            return string.Equals(Bg ?? "", other.Bg ?? "", StringComparison.Ordinal) &&
                   string.Equals(Fg ?? "", other.Fg ?? "", StringComparison.Ordinal) &&
                   Bold == other.Bold &&
                   Underline == other.Underline;
        }

        public bool HasAnyStyle
        {
            get
            {
                return !string.IsNullOrEmpty(Bg) ||
                       !string.IsNullOrEmpty(Fg) ||
                       Bold ||
                       Underline;
            }
        }
    }

    [DataContract]
    public class ParagraphBlockMeta
    {
        [DataMember(Order = 1)]
        public int Line { get; set; }

        [DataMember(Order = 2, EmitDefaultValue = false)]
        public string Kind { get; set; }

        [DataMember(Order = 3, EmitDefaultValue = false)]
        public int Indent { get; set; }

        public ParagraphBlockMeta Clone()
        {
            return new ParagraphBlockMeta
            {
                Line = Line,
                Kind = Kind,
                Indent = Indent
            };
        }
    }

    public class NoteThumbnailItem
    {
        public string FileName { get; set; }
        public string FullPath { get; set; }
        public ImageSource ThumbnailSource { get; set; }
    }

    [DataContract]
    public class AppSettings
    {
        [DataMember(Order = 1)]
        public double BallLeft { get; set; }

        [DataMember(Order = 2)]
        public double BallTop { get; set; }

        [DataMember(Order = 3)]
        public bool HasBallPosition { get; set; }

        [DataMember(Order = 4)]
        public double EditorLeft { get; set; }

        [DataMember(Order = 5)]
        public double EditorTop { get; set; }

        [DataMember(Order = 6)]
        public double EditorWidth { get; set; }

        [DataMember(Order = 7)]
        public double EditorHeight { get; set; }

        [DataMember(Order = 8)]
        public bool HasEditorBounds { get; set; }

        [DataMember(Order = 9)]
        public bool EditorTopmost { get; set; }

        [DataMember(Order = 10)]
        public bool EditorTranslucent { get; set; }

        [DataMember(Order = 11)]
        public bool SidebarCollapsed { get; set; }

        [DataMember(Order = 12)]
        public string LastSelectedNoteId { get; set; }

        [DataMember(Order = 13)]
        public bool DarkGlassMode { get; set; }

        [DataMember(Order = 14)]
        public int UiVersion { get; set; }

        [DataMember(Order = 15)]
        public string ThemeId { get; set; }

        [DataMember(Order = 16)]
        public string EditorFontFamily { get; set; }

        [DataMember(Order = 17)]
        public double EditorFontSize { get; set; }

        [DataMember(Order = 18)]
        public double EditorLineSpacingMultiplier { get; set; }

        public static AppSettings CreateDefault()
        {
            return new AppSettings
            {
                EditorWidth = 1020,
                EditorHeight = 700,
                EditorTopmost = true,
                EditorTranslucent = false,
                SidebarCollapsed = false,
                ThemeId = "WarmPaper",
                EditorFontFamily = "STXihei, DengXian, Microsoft YaHei",
                EditorFontSize = 16.0,
                EditorLineSpacingMultiplier = 1.85,
                UiVersion = 3
            };
        }
    }

    [DataContract]
    public class NoteStoreData
    {
        [DataMember(Order = 1)]
        public AppSettings Settings { get; set; }

        [DataMember(Order = 2)]
        public List<NoteItem> Notes { get; set; }
    }
}
