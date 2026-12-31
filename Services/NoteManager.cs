using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Windows.Media.Imaging;
using FloatNote.Models;

namespace FloatNote.Services
{
    public class ColorTagOption
    {
        public string Name { get; set; }
        public string Hex { get; set; }
    }

    public class NoteManager
    {
        public static readonly ColorTagOption[] ColorTags = new[]
        {
            new ColorTagOption { Name = "冰晶蓝", Hex = "#3B82F6" },
            new ColorTagOption { Name = "琥珀金", Hex = "#F59E0B" },
            new ColorTagOption { Name = "翡翠绿", Hex = "#10B981" },
            new ColorTagOption { Name = "紫罗兰", Hex = "#8B5CF6" },
            new ColorTagOption { Name = "樱花粉", Hex = "#F43F5E" }
        };

        public static readonly string[] AccentPalette = new[]
        {
            "#3B82F6",
            "#F59E0B",
            "#10B981",
            "#8B5CF6",
            "#F43F5E"
        };

        private readonly string _dataFilePath;
        private readonly string _imagesDirPath;
        private readonly object _saveLock = new object();

        public AppSettings Settings { get; private set; }
        public ObservableCollection<NoteItem> Notes { get; private set; }

        public event Action NotesChanged;

        public string DataDirectory
        {
            get { return Path.GetDirectoryName(_dataFilePath); }
        }

        public string DataFilePath
        {
            get { return _dataFilePath; }
        }

        public string ImagesDirectory
        {
            get { return _imagesDirPath; }
        }

        public NoteManager()
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            _dataFilePath = Path.Combine(baseDir, "FloatNote.data.json");
            _imagesDirPath = Path.Combine(baseDir, "FloatNote.images");
            Notes = new ObservableCollection<NoteItem>();
            Load();
        }

        private void EnsureImagesDir()
        {
            if (!Directory.Exists(_imagesDirPath))
                Directory.CreateDirectory(_imagesDirPath);
        }

        public string GetImageFullPath(string fileName)
        {
            if (string.IsNullOrWhiteSpace(fileName))
                return string.Empty;
            return Path.Combine(_imagesDirPath, Path.GetFileName(fileName));
        }

        /// <summary>
        /// 无文件锁加载图片（OnLoad 读入内存后立即释放文件句柄，随时可安全删除）
        /// </summary>
        public static BitmapImage LoadBitmapNoLock(string fullPath, int decodeHeight = 0)
        {
            if (string.IsNullOrEmpty(fullPath) || !File.Exists(fullPath))
                return null;

            try
            {
                byte[] bytes = File.ReadAllBytes(fullPath);
                using (MemoryStream ms = new MemoryStream(bytes))
                {
                    BitmapImage bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    if (decodeHeight > 0)
                        bmp.DecodePixelHeight = decodeHeight;
                    bmp.StreamSource = ms;
                    bmp.EndInit();
                    bmp.Freeze();
                    return bmp;
                }
            }
            catch
            {
                return null;
            }
        }

        public string AttachDrawingBitmap(NoteItem note, Bitmap bitmap)
        {
            if (note == null || bitmap == null)
                return null;

            EnsureImagesDir();
            string fileName = string.Format("img_{0}_{1}.png",
                DateTime.Now.ToString("yyyyMMdd_HHmmss"),
                Guid.NewGuid().ToString("N").Substring(0, 6));
            string fullPath = GetImageFullPath(fileName);

            bitmap.Save(fullPath, ImageFormat.Png);
            note.ImageFiles.Add(fileName);
            note.Touch();
            note.NotifyImagesChanged();
            Save();
            RaiseNotesChanged();
            return fullPath;
        }

        public string AttachWpfBitmapSource(NoteItem note, BitmapSource source)
        {
            if (note == null || source == null)
                return null;

            EnsureImagesDir();
            string fileName = string.Format("img_{0}_{1}.png",
                DateTime.Now.ToString("yyyyMMdd_HHmmss"),
                Guid.NewGuid().ToString("N").Substring(0, 6));
            string fullPath = GetImageFullPath(fileName);

            PngBitmapEncoder encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(source));
            using (FileStream fs = new FileStream(fullPath, FileMode.Create, FileAccess.Write))
            {
                encoder.Save(fs);
            }

            note.ImageFiles.Add(fileName);
            note.Touch();
            note.NotifyImagesChanged();
            Save();
            RaiseNotesChanged();
            return fullPath;
        }

        public string AttachExternalImageFile(NoteItem note, string externalPath)
        {
            if (note == null || string.IsNullOrEmpty(externalPath) || !File.Exists(externalPath))
                return null;

            string ext = (Path.GetExtension(externalPath) ?? "").ToLowerInvariant();
            if (ext != ".png" && ext != ".jpg" && ext != ".jpeg" && ext != ".bmp" && ext != ".gif")
                return null;

            EnsureImagesDir();
            string fileName = string.Format("img_{0}_{1}{2}",
                DateTime.Now.ToString("yyyyMMdd_HHmmss"),
                Guid.NewGuid().ToString("N").Substring(0, 6),
                ext);
            string fullPath = GetImageFullPath(fileName);

            File.Copy(externalPath, fullPath, true);
            note.ImageFiles.Add(fileName);
            note.Touch();
            note.NotifyImagesChanged();
            Save();
            RaiseNotesChanged();
            return fullPath;
        }

        public void RemoveImageFromNote(NoteItem note, string fileName)
        {
            if (note == null || string.IsNullOrEmpty(fileName))
                return;

            if (note.ImageFiles.Remove(fileName))
            {
                note.Touch();
                note.NotifyImagesChanged();
                TryDeleteOrphanImageFile(fileName);
                Save();
                RaiseNotesChanged();
            }
        }

        private void TryDeleteOrphanImageFile(string fileName)
        {
            try
            {
                bool stillReferenced = Notes.Any(n => n.ImageFiles != null && n.ImageFiles.Contains(fileName));
                if (!stillReferenced)
                {
                    string full = GetImageFullPath(fileName);
                    if (File.Exists(full))
                        File.Delete(full);
                }
            }
            catch { }
        }

        public void Load()
        {
            NoteStoreData loaded = TryReadFile(_dataFilePath) ?? TryReadFile(_dataFilePath + ".bak");

            if (loaded == null)
            {
                Settings = AppSettings.CreateDefault();
                Notes.Clear();
                NoteItem welcome = new NoteItem
                {
                    Id = Guid.NewGuid().ToString("N"),
                    Title = "欢迎使用 FloatNote 毛玻璃便签",
                    AccentHex = "#3B82F6",
                    IsPinned = true,
                    Content =
                        "快捷操作指南：\r\n" +
                        "☑ 截图识字：点击下方【🔍 截图识字】（或悬浮球右键），框选屏幕自动离线识别中英文录入\r\n" +
                        "☑ 添加图片：点击【📷 截图附图】，或在编辑区直接按【Ctrl+V】粘贴截图，底部缩略图点击可放大查看\r\n" +
                        "☑ 右键菜单：列表词条、悬停预览卡、正文和图片缩略图均支持右键快捷操作\r\n" +
                        "☐ 常用快捷键：Ctrl+N 新建 | Ctrl+D 当前行切换待办勾选 | Esc 一键收起为悬浮球"
                };
                welcome.Touch();
                Notes.Add(welcome);
                Settings.LastSelectedNoteId = welcome.Id;
                Save();
                return;
            }

            Settings = loaded.Settings ?? AppSettings.CreateDefault();

            if (Settings.UiVersion < 3)
            {
                Settings.EditorWidth = Math.Max(Settings.EditorWidth, 1020);
                Settings.EditorHeight = Math.Max(Settings.EditorHeight, 700);
                Settings.HasEditorBounds = false;
                if (string.IsNullOrEmpty(Settings.ThemeId))
                    Settings.ThemeId = Settings.DarkGlassMode ? "DarkGlass" : "WarmPaper";
                if (string.IsNullOrEmpty(Settings.EditorFontFamily))
                    Settings.EditorFontFamily = "STXihei, DengXian, Microsoft YaHei";
                if (Settings.EditorFontSize < 12)
                    Settings.EditorFontSize = 16.0;
                if (Settings.EditorLineSpacingMultiplier < 1.2)
                    Settings.EditorLineSpacingMultiplier = 1.85;
                Settings.UiVersion = 3;
            }

            if (string.IsNullOrEmpty(Settings.ThemeId))
                Settings.ThemeId = "WarmPaper";
            if (string.IsNullOrEmpty(Settings.EditorFontFamily))
                Settings.EditorFontFamily = "STXihei, DengXian, Microsoft YaHei";
            if (Settings.EditorFontSize < 12 || Settings.EditorFontSize > 32)
                Settings.EditorFontSize = 16.0;
            if (Settings.EditorLineSpacingMultiplier < 1.2 || Settings.EditorLineSpacingMultiplier > 3.0)
                Settings.EditorLineSpacingMultiplier = 1.85;

            if (Settings.EditorWidth < 620) Settings.EditorWidth = 1020;
            if (Settings.EditorHeight < 460) Settings.EditorHeight = 700;

            Notes.Clear();
            if (loaded.Notes != null)
            {
                foreach (NoteItem item in SortNotesInternal(loaded.Notes))
                {
                    if (string.IsNullOrEmpty(item.Id))
                        item.Id = Guid.NewGuid().ToString("N");
                    if (item.ImageFiles == null)
                        item.ImageFiles = new List<string>();
                    if (item.Marks == null)
                        item.Marks = new List<TextMarkSpan>();
                    if (item.LineBlocks == null)
                        item.LineBlocks = new List<ParagraphBlockMeta>();
                    Notes.Add(item);
                }
            }

            if (Notes.Count == 0)
            {
                CreateNote();
            }
        }

        private NoteStoreData TryReadFile(string path)
        {
            try
            {
                if (!File.Exists(path))
                    return null;

                byte[] bytes = File.ReadAllBytes(path);
                if (bytes.Length == 0)
                    return null;

                DataContractJsonSerializer serializer = new DataContractJsonSerializer(typeof(NoteStoreData));
                using (MemoryStream ms = new MemoryStream(bytes))
                {
                    return serializer.ReadObject(ms) as NoteStoreData;
                }
            }
            catch
            {
                return null;
            }
        }

        public void Save()
        {
            lock (_saveLock)
            {
                try
                {
                    NoteStoreData store = new NoteStoreData
                    {
                        Settings = Settings,
                        Notes = Notes.ToList()
                    };

                    string tmpPath = _dataFilePath + ".tmp";
                    string bakPath = _dataFilePath + ".bak";

                    using (MemoryStream ms = new MemoryStream())
                    {
                        using (var writer = JsonReaderWriterFactory.CreateJsonWriter(ms, Encoding.UTF8, true, true, "  "))
                        {
                            DataContractJsonSerializer serializer = new DataContractJsonSerializer(typeof(NoteStoreData));
                            serializer.WriteObject(writer, store);
                            writer.Flush();
                        }
                        File.WriteAllBytes(tmpPath, ms.ToArray());
                    }

                    if (File.Exists(_dataFilePath))
                    {
                        File.Copy(_dataFilePath, bakPath, true);
                        File.Delete(_dataFilePath);
                    }
                    File.Move(tmpPath, _dataFilePath);
                }
                catch { }
            }
        }

        public NoteItem CreateNote(string accentHex = null)
        {
            NoteItem note = new NoteItem
            {
                Id = Guid.NewGuid().ToString("N"),
                Title = "",
                Content = "",
                AccentHex = accentHex ?? AccentPalette[Notes.Count % AccentPalette.Length],
                IsPinned = false,
                ImageFiles = new List<string>()
            };
            note.Touch();

            int insertIdx = 0;
            while (insertIdx < Notes.Count && Notes[insertIdx].IsPinned)
                insertIdx++;

            Notes.Insert(insertIdx, note);
            Settings.LastSelectedNoteId = note.Id;
            Save();
            RaiseNotesChanged();
            return note;
        }

        public NoteItem DuplicateNote(NoteItem source)
        {
            if (source == null)
                return CreateNote();

            NoteItem copy = new NoteItem
            {
                Id = Guid.NewGuid().ToString("N"),
                Title = string.IsNullOrWhiteSpace(source.Title) ? "" : (source.Title + " - 副本"),
                Content = source.Content,
                AccentHex = source.AccentHex,
                IsPinned = source.IsPinned,
                ImageFiles = new List<string>(source.ImageFiles),
                Marks = source.Marks != null ? source.Marks.Select(m => m.Clone()).ToList() : new List<TextMarkSpan>(),
                LineBlocks = source.LineBlocks != null ? source.LineBlocks.Select(b => b.Clone()).ToList() : new List<ParagraphBlockMeta>()
            };
            copy.Touch();

            int idx = Notes.IndexOf(source);
            Notes.Insert(idx >= 0 ? idx + 1 : 0, copy);
            Settings.LastSelectedNoteId = copy.Id;
            Save();
            RaiseNotesChanged();
            return copy;
        }

        public void DeleteNote(NoteItem note)
        {
            if (note == null)
                return;

            List<string> oldImages = new List<string>(note.ImageFiles);
            Notes.Remove(note);

            foreach (string img in oldImages)
            {
                TryDeleteOrphanImageFile(img);
            }

            if (Notes.Count == 0)
            {
                CreateNote();
                return;
            }

            Save();
            RaiseNotesChanged();
        }

        public int DeleteEmptyNotes()
        {
            var empties = Notes
                .Where(n => !n.IsDesktopPinned &&
                            !n.HasActiveReminder &&
                            string.IsNullOrWhiteSpace(n.Title) &&
                            string.IsNullOrWhiteSpace(n.Content) &&
                            n.ImageCount == 0)
                .ToList();

            if (empties.Count == 0)
                return 0;

            foreach (var item in empties)
            {
                Notes.Remove(item);
            }

            if (Notes.Count == 0)
            {
                CreateNote();
            }
            else
            {
                Save();
                RaiseNotesChanged();
            }
            return empties.Count;
        }

        public void ResortNotes()
        {
            List<NoteItem> sorted = SortNotesInternal(Notes).ToList();
            for (int i = 0; i < sorted.Count; i++)
            {
                int currentIndex = Notes.IndexOf(sorted[i]);
                if (currentIndex != i && currentIndex >= 0)
                {
                    Notes.Move(currentIndex, i);
                }
            }
            RaiseNotesChanged();
        }

        public void NotifyContentUpdated()
        {
            RaiseNotesChanged();
        }

        private static IEnumerable<NoteItem> SortNotesInternal(IEnumerable<NoteItem> source)
        {
            return source
                .OrderByDescending(n => n.IsPinned)
                .ThenByDescending(n => n.UpdatedAtUtc);
        }

        private void RaiseNotesChanged()
        {
            Action handler = NotesChanged;
            if (handler != null)
                handler();
        }
    }
}
