using System;
using System.IO;
using System.Windows.Media.Imaging;
using AIRoom.Shell.Data;
using Path = System.IO.Path;

namespace AIRoom.Shell.Editor
{
    public partial class EditorWindow
    {
        private BitmapSource AvatarThumbnail(string asset)
        {
            try
            {
                var bytes = _project.Avatars.ReadThumbnail(asset);
                if (bytes == null) return null;
                using var input = new MemoryStream(bytes, false);
                var frame = BitmapFrame.Create(input, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
                int width = frame.PixelWidth, height = frame.PixelHeight;
                if (width <= 0 || height <= 0 || width > 8192 || height > 8192) return null;
                input.Position = 0;
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.StreamSource = input;
                if (width >= height) image.DecodePixelWidth = Math.Min(width, 384);
                else image.DecodePixelHeight = Math.Min(height, 384);
                image.EndInit();
                image.Freeze();
                return image;
            }
            catch (Exception ex)
            {
                ShellLog.Error("Unable to decode the embedded avatar thumbnail", ex);
                return null;
            }
        }

        private object DescribeAvatar(string asset)
        {
            var entry = _project.Avatars.Inspect().Get(asset);
            var image = AvatarThumbnail(asset);
            string path = null;
            if (image != null)
            {
                path = Path.Combine(AuthorFolder("captures"), Guid.NewGuid().ToString("N") + ".png");
                var png = new PngBitmapEncoder();
                png.Frames.Add(BitmapFrame.Create(image));
                using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
                png.Save(output);
            }
            return new { entry.Asset, entry.Name, entry.Available, entry.License, entry.Header, entry.Issues, Thumbnail = path };
        }
    }
}
