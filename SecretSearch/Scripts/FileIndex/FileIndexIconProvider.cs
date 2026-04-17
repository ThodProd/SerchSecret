using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SecretSearch.ViewModels;

public static class FileIndexIconProvider
{
    private static readonly Dictionary<string, ImageSource> _iconCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object _sync = new();
    private static readonly ImageSource _fallbackIcon = CreateFallbackIcon();

    private const uint ShgfiIcon = 0x000000100;
    private const uint ShgfiSmallIcon = 0x000000001;
    private const uint ShgfiUseFileAttributes = 0x000000010;
    private const uint FileAttributeNormal = 0x00000080;

    public static ImageSource GetIconForPath(string? filePath)
    {
        var ext = GetExtension(filePath);
        if (string.IsNullOrWhiteSpace(ext))
            ext = ".txt";

        lock (_sync)
        {
            if (_iconCache.TryGetValue(ext, out var cached))
                return cached;

            var icon = TryGetShellIcon(ext) ?? _fallbackIcon;
            _iconCache[ext] = icon;
            return icon;
        }
    }

    private static string GetExtension(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return "";

        var ext = Path.GetExtension(path.Trim());
        if (string.IsNullOrWhiteSpace(ext))
            return "";

        return ext.StartsWith('.') ? ext : "." + ext;
    }

    private static ImageSource? TryGetShellIcon(string extension)
    {
        SHFILEINFO shinfo;
        var result = SHGetFileInfo(
            "sample" + extension,
            FileAttributeNormal,
            out shinfo,
            (uint)Marshal.SizeOf<SHFILEINFO>(),
            ShgfiIcon | ShgfiSmallIcon | ShgfiUseFileAttributes);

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
