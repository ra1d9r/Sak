using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Sak.UI.Services;

/// <summary>
/// Значки приложений из файлов <c>.png</c>, <c>.ico</c>, <c>.exe</c>, <c>.dll</c>. Можно вызывать
/// из фонового потока: результат заморожен.
/// </summary>
public static partial class IconLoader
{
    private const int Size = 32;

    public static ImageSource? TryLoad(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return null;
        }

        try
        {
            var extension = Path.GetExtension(path).ToUpperInvariant();
            return extension is ".PNG" or ".JPG" or ".JPEG" or ".BMP" ? LoadBitmap(path) : LoadFromResource(path);
        }
        catch (Exception e) when (e is IOException or NotSupportedException or ArgumentException or COMException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static BitmapImage LoadBitmap(string path)
    {
        var image = new BitmapImage();
        image.BeginInit();
        image.UriSource = new Uri(path);
        image.DecodePixelWidth = Size;
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.EndInit();
        image.Freeze();
        return image;
    }

    private static BitmapSource? LoadFromResource(string path)
    {
        if (ExtractIconEx(path, 0, out var large, out var small, 1) == 0 || large == 0)
        {
            if (small != 0)
            {
                _ = DestroyIcon(small);
            }

            return null;
        }

        try
        {
            var source = Imaging.CreateBitmapSourceFromHIcon(large, Int32Rect.Empty, BitmapSizeOptions.FromWidthAndHeight(Size, Size));
            source.Freeze();
            return source;
        }
        finally
        {
            _ = DestroyIcon(large);
            if (small != 0)
            {
                _ = DestroyIcon(small);
            }
        }
    }

    [LibraryImport("shell32.dll", EntryPoint = "ExtractIconExW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint ExtractIconEx(string file, int index, out nint large, out nint small, uint icons);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyIcon(nint icon);
}
