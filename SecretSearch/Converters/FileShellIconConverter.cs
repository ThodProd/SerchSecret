using System.Globalization;
using System.IO;
using System.Windows.Data;
using SecretSearch.Everything;
using SecretSearch.Models;
using SecretSearch.Services.Processing;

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
                EverythingFileEntry ev => ShellIconProvider.GetSmallIcon(ev.FilePath, ev.IsDirectory, ev.Extension),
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
