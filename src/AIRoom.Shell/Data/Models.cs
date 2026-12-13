using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AIRoom.Core;
using AIRoom.Packaging;
using AIRoom.Settings;
using AIRoom.Shell.Localization;

namespace AIRoom.Shell.Data
{
    public sealed class LibraryItem
    {
        private static string T(string key)
        {
            return LocalizationManager.Instance.Get(key);
        }

        public string Id { get; set; }
        public string Version { get; set; }
        public string Title { get; set; }
        public string Author { get; set; }
        public string Description { get; set; }
        public string License { get; set; }
        public string Rating { get; set; }
        public string Kind { get; set; }
        public List<string> Tags { get; set; } = new List<string>();
        public string PackagePath { get; set; }
        public string PreviewPath { get; set; }
        public BitmapImage CoverImage { get; set; }
        public Brush CoverBrush { get; set; }
        public string Glyph { get; set; }
        public int CoverSeed
        {
            get { return CoverFactory.SeedFor(Id ?? Title); }
        }
        public DateTimeOffset? InstalledAt { get; set; }
        public DateTimeOffset? LastPlayed { get; set; }
        public long SizeBytes { get; set; }
        public int ZoneCount { get; set; }
        public int ObjectCount { get; set; }
        public int CameraCount { get; set; }
        public int AnchorCount { get; set; }
        public RoomDefinition Room { get; set; }
        public PackageManifest Manifest { get; set; }
        public AuthorSettingsDocument AuthorSettings { get; set; }
        public LibraryEntry Entry { get; set; }

        public string VersionLabel
        {
            get { return "v" + (Version ?? "0.0.0"); }
        }

        public string AuthorLabel
        {
            get { return string.IsNullOrEmpty(Author) ? T("details.unknownAuthor") : Author; }
        }

        public string KindLabel
        {
            get
            {
                if (Kind == PackageKinds.Body) return T("badge.body");
                if (Kind == PackageKinds.Bundle) return T("badge.bundle");
                return T("badge.room");
            }
        }

        public string TagText
        {
            get { return Tags == null || Tags.Count == 0 ? T("details.uncategorized") : string.Join(" · ", Tags); }
        }

        public string SizeText
        {
            get
            {
                if (SizeBytes >= 1024L * 1024 * 1024) return (SizeBytes / 1024.0 / 1024 / 1024).ToString("0.0") + " GB";
                if (SizeBytes >= 1024L * 1024) return (SizeBytes / 1024.0 / 1024).ToString("0.0") + " MB";
                if (SizeBytes >= 1024) return (SizeBytes / 1024.0).ToString("0") + " KB";
                return SizeBytes + " B";
            }
        }

        public string InstalledText
        {
            get { return InstalledAt.HasValue ? InstalledAt.Value.ToLocalTime().ToString("yyyy/M/d") : T("common.unknown"); }
        }

        public string LastPlayedText
        {
            get { return LastPlayed.HasValue ? AppPaths.RelativeTime(LastPlayed) : T("details.neverPlayed"); }
        }

        public string SceneSummary
        {
            get
            {
                return LocalizationManager.Instance.Format("details.sceneSummary",
                    ("zones", ZoneCount), ("objects", ObjectCount), ("cameras", CameraCount));
            }
        }

        public string SettingsSummary
        {
            get
            {
                int count = AuthorSettings == null ? 0 : AuthorSettings.VisibleCount;
                return count == 0
                    ? T("details.noAuthorSettings")
                    : LocalizationManager.Instance.FormatCount("details.authorSettingsCount", count, ("count", count));
            }
        }

        public string LicenseText
        {
            get { return string.IsNullOrEmpty(License) ? T("details.licenseUnspecified") : License; }
        }

        public bool HasCover
        {
            get { return CoverImage != null; }
        }
    }

    public sealed class ProjectItem
    {
        private static string T(string key)
        {
            return LocalizationManager.Instance.Get(key);
        }

        public string Path { get; set; }
        public string Title { get; set; }
        /// <summary>The folder name, shown when two projects share a manifest title.</summary>
        public string FolderLabel
        {
            get
            {
                if (string.IsNullOrEmpty(Path)) return null;
                string trimmed = Path.TrimEnd(System.IO.Path.DirectorySeparatorChar,
                    System.IO.Path.AltDirectorySeparatorChar);
                return System.IO.Path.GetFileName(trimmed);
            }
        }
        public string Author { get; set; }
        public string Description { get; set; }
        public List<string> Tags { get; set; } = new List<string>();
        public string PreviewPath { get; set; }
        public BitmapImage CoverImage { get; set; }
        public Brush CoverBrush { get; set; }
        public string Glyph { get; set; }
        public int CoverSeed
        {
            get { return CoverFactory.SeedFor(Path ?? Title); }
        }
        public DateTimeOffset? LastEdited { get; set; }
        public RoomDefinition Room { get; set; }
        public PackageManifest Manifest { get; set; }
        public AuthorSettingsDocument AuthorSettings { get; set; }
        public bool HasManifest { get; set; }
        public int ZoneCount { get; set; }
        public int ObjectCount { get; set; }
        public int CameraCount { get; set; }
        public string Problem { get; set; }

        public string TagText
        {
            get { return Tags == null || Tags.Count == 0 ? T("badge.localProject") : string.Join(" · ", Tags); }
        }

        public string LastEditedText
        {
            get { return LastEdited.HasValue ? AppPaths.RelativeTime(LastEdited) : T("common.unknown"); }
        }

        public string LastEditedDetailText
        {
            get { return LocalizationManager.Instance.Format("details.lastEdited", ("time", LastEditedText)); }
        }

        public string SceneSummary
        {
            get
            {
                return LocalizationManager.Instance.Format("details.sceneSummary",
                    ("zones", ZoneCount), ("objects", ObjectCount), ("cameras", CameraCount));
            }
        }

        public string StateText
        {
            get { return string.IsNullOrEmpty(Problem) ? T("details.projectHealthy") : Problem; }
        }

        public bool IsHealthy
        {
            get { return string.IsNullOrEmpty(Problem); }
        }

        public bool HasCover
        {
            get { return CoverImage != null; }
        }
    }

    public static class CoverFactory
    {
        private static readonly Brush[] Brushes = CreateBrushes();

        public static Brush ForId(string id)
        {
            return Brushes[(int)((uint)SeedFor(id) % (uint)Brushes.Length)];
        }

        /// <summary>Stable non-zero seed for programmatic cover art.</summary>
        public static int SeedFor(string id)
        {
            int hash = 17;
            if (!string.IsNullOrEmpty(id))
                foreach (char c in id) hash = unchecked(hash * 31 + c);
            return hash == 0 ? 1 : hash;
        }

        private static readonly Lazy<BitmapImage> StudioArt = new Lazy<BitmapImage>(() =>
        {
            var image = new BitmapImage(new Uri("pack://application:,,,/airoom;component/Assets/studio-cover.png"));
            image.Freeze();
            return image;
        });

        public static BitmapImage BuiltIn(PackageManifest manifest) =>
            manifest?.Id == "studio-01" && manifest.Author?.Name == "AIRoom" ? StudioArt.Value : null;

        public static BitmapImage LoadImage(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
            try
            {
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
                image.UriSource = new Uri(path, UriKind.Absolute);
                image.EndInit();
                image.Freeze();
                return image;
            }
            catch (Exception ex)
            {
                ShellLog.Error("Could not load cover " + path, ex);
                return null;
            }
        }

        private static Brush[] CreateBrushes()
        {
            return new[]
            {
                Gradient("#4A3A31", "#8A6046", "#C8946A"),
                Gradient("#27313F", "#3E556D", "#67849C"),
                Gradient("#21434A", "#3E7479", "#8AB2A9"),
                Gradient("#332B45", "#69496C", "#C2768D"),
                Gradient("#26392F", "#3E5B45", "#7C9574"),
                Gradient("#2C2E34", "#41444B", "#5E626B")
            };
        }

        private static Brush Gradient(string a, string b, string c)
        {
            var brush = new LinearGradientBrush
            {
                StartPoint = new System.Windows.Point(0, 0),
                EndPoint = new System.Windows.Point(1, 1),
                GradientStops = new GradientStopCollection
                {
                    new GradientStop(Parse(a), 0),
                    new GradientStop(Parse(b), 0.55),
                    new GradientStop(Parse(c), 1)
                }
            };
            brush.Freeze();
            return brush;
        }

        private static Color Parse(string hex)
        {
            return (Color)ColorConverter.ConvertFromString(hex);
        }
    }

    public static class ModelFormatting
    {
        public static string Glyph(string title)
        {
            if (string.IsNullOrWhiteSpace(title)) return "?";
            return title.Trim().Substring(0, 1);
        }

        public static long DirectorySize(string path)
        {
            try
            {
                return Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories)
                    .Sum(file => new FileInfo(file).Length);
            }
            catch
            {
                return 0;
            }
        }
    }
}
