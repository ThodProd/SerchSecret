using System.Globalization;
using System.IO;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SecretSearch.Models;

namespace SecretSearch.Converters;

public sealed class FileShellIconConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        try
        {
            return value switch
            {
                FoundFileEntry found => GetForFound(found),
                string path => ShellIconProvider.GetSmallIcon(path, isDirectory: false, extension: Path.GetExtension(path)),
                _ => ShellIconProvider.GetFallbackIcon()
            };
        }
        catch
        {
            return ShellIconProvider.GetFallbackIcon();
        }
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => Binding.DoNothing;

    private static object GetForFound(FoundFileEntry entry)
    {
        if (entry.IsInArchive)
            return ShellIconProvider.GetSmallIcon(entry.InnerPath ?? entry.FileName, isDirectory: false, extension: entry.Extension);

        var path = ResolvePhysicalPath(entry.FilePath);
        return ShellIconProvider.GetSmallIcon(path, isDirectory: false, extension: entry.Extension);
    }

    private static string ResolvePhysicalPath(string path)
    {
        var separatorIndex = path.IndexOf("::", StringComparison.Ordinal);
        return separatorIndex >= 0 ? path[..separatorIndex] : path;
    }
}

public static class ShellIconProvider
{
    private const uint ShgfiIcon = 0x000000100;
    private const uint ShgfiSmallIcon = 0x000000001;
    private const uint ShgfiUseFileAttributes = 0x000000010;
    private const uint FileAttributeDirectory = 0x00000010;
    private const uint FileAttributeNormal = 0x00000080;

    private static readonly ConcurrentDictionary<string, ImageSource> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ImageSource FallbackIcon = CreateFallbackIcon();

    public static ImageSource GetSmallIcon(string? path, bool isDirectory, string? extension = null)
    {
        if (isDirectory)
            return Cache.GetOrAdd("dir", _ => TryGetShellIcon("C:\\", true, null) ?? FallbackIcon);

        var ext = NormalizeExtension(extension);
        if (!string.IsNullOrWhiteSpace(ext))
        {
            var key = "ext:" + ext;
            if (Cache.TryGetValue(key, out var cached))
                return cached;

            var iconByExt = TryGetShellIcon(ext, false, ext);
            if (iconByExt != null)
            {
                Cache[key] = iconByExt;
                return iconByExt;
            }
        }

        var iconByPath = TryGetShellIcon(path, false, ext);
        return iconByPath ?? FallbackIcon;
    }

    public static ImageSource GetFallbackIcon() => FallbackIcon;

    private static ImageSource? TryGetShellIcon(string? path, bool isDirectory, string? extension)
    {
        try
        {
            var attributes = isDirectory ? FileAttributeDirectory : FileAttributeNormal;
            var flags = ShgfiIcon | ShgfiSmallIcon | ShgfiUseFileAttributes;
            var requestPath = isDirectory ? "C:\\" : BuildRequestPath(path, extension);

            SHFILEINFO shinfo;
            var result = SHGetFileInfo(
                requestPath,
                attributes,
                out shinfo,
                (uint)Marshal.SizeOf<SHFILEINFO>(),
                flags);

            if (result == IntPtr.Zero || shinfo.hIcon == IntPtr.Zero)
                return null;

            try
            {
                var source = Imaging.CreateBitmapSourceFromHIcon(
                    shinfo.hIcon,
                    Int32Rect.Empty,
                    BitmapSizeOptions.FromWidthAndHeight(16, 16));
                source.Freeze();
                return source;
            }
            finally
            {
                DestroyIcon(shinfo.hIcon);
            }
        }
        catch
        {
            return null;
        }
    }

    private static string BuildRequestPath(string? path, string? extension)
    {
        if (!string.IsNullOrWhiteSpace(path))
        {
            var sep = path.IndexOf("::", StringComparison.Ordinal);
            var physical = sep >= 0 ? path[..sep] : path;
            if (!string.IsNullOrWhiteSpace(physical))
                return physical;
        }

        return !string.IsNullOrWhiteSpace(extension) ? "sample" + extension : "sample.txt";
    }

    private static string NormalizeExtension(string? extension)
    {
        if (string.IsNullOrWhiteSpace(extension))
            return "";

        var ext = extension.Trim();
        if (!ext.StartsWith('.'))
            ext = "." + ext;
        return ext.ToLowerInvariant();
    }

    private static ImageSource CreateFallbackIcon()
    {
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            context.DrawRectangle(new SolidColorBrush(Color.FromRgb(226, 232, 240)), null, new Rect(0, 0, 16, 16));
            context.DrawRectangle(new SolidColorBrush(Color.FromRgb(148, 163, 184)), null, new Rect(3, 2, 10, 12));
        }

        var bmp = new RenderTargetBitmap(16, 16, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(visual);
        bmp.Freeze();
        return bmp;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEINFO
    {
        public IntPtr hIcon;
        public int iIcon;
        public uint dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
        public string szTypeName;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SHGetFileInfo(
        string pszPath,
        uint dwFileAttributes,
        out SHFILEINFO psfi,
        uint cbFileInfo,
        uint uFlags);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr hIcon);
}
