using System.Collections;
using System.Globalization;
using System.Windows.Media;

namespace SecretSearch.ViewModels;

public sealed class FileItem
{
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
    public long Size { get; set; }
    public DateTime DateModified { get; set; }
    public string Location { get; set; } = "";
    public ImageSource? Icon { get; set; }
    public string SizeLabel { get; set; } = "";
    public string DateModifiedLabel { get; set; } = "";
    public string SearchBlob { get; set; } = "";

    // Для удобства в DataGrid
    public string FileName => Name;
}

public static class FileItemFactory
{
        public static FileItem Create(string name, string path, long size, DateTime dateModified, string location)
    {
        var item = new FileItem
        {
            Name = string.IsNullOrWhiteSpace(name) ? "(без имени)" : name,
            Path = path ?? "",
            Size = size < 0 ? 0 : size,
            DateModified = dateModified,
            Location = location ?? "",
            Icon = FileIndexIconProvider.GetIconForPath(path)
        };

        item.SizeLabel = FormatSize(item.Size);
        item.DateModifiedLabel = item.DateModified == DateTime.MinValue
            ? "—"
            : item.DateModified.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        item.SearchBlob = BuildSearchBlob(item);

        return item;
    }

    private static string BuildSearchBlob(FileItem item)
    {
        return string.Concat(
            item.Name, "\t",
            item.Path, "\t",
            item.SizeLabel, "\t",
            item.DateModifiedLabel, "\t",
            item.Location);
    }

    private static string FormatSize(long sizeBytes)
    {
        if (sizeBytes >= 1024L * 1024L * 1024L)
            return $"{sizeBytes / (1024d * 1024d * 1024d):0.##} ГБ";
        if (sizeBytes >= 1024L * 1024L)
            return $"{sizeBytes / (1024d * 1024d):0.##} МБ";
        if (sizeBytes >= 1024L)
            return $"{sizeBytes / 1024d:0.##} КБ";
        return $"{sizeBytes} Б";
    }
}

public enum FileItemSortColumn
{
    Name,
    Path,
    Size,
    DateModified,
    Location
}

public sealed class FileItemComparer : IComparer
{
    private readonly int _sign;
    private readonly FileItemSortColumn _column;

    public FileItemComparer(FileItemSortColumn column, bool descending)
    {
        _column = column;
        _sign = descending ? -1 : 1;
    }

    public int Compare(object? x, object? y)
    {
        if (ReferenceEquals(x, y))
            return 0;
        if (x is not FileItem a)
            return -1;
        if (y is not FileItem b)
            return 1;

        var cmp = _column switch
        {
            FileItemSortColumn.Name => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase),
            FileItemSortColumn.Path => string.Compare(a.Path, b.Path, StringComparison.OrdinalIgnoreCase),
            FileItemSortColumn.Size => a.Size.CompareTo(b.Size),
            FileItemSortColumn.Location => string.Compare(a.Location, b.Location, StringComparison.OrdinalIgnoreCase),
            _ => CompareDate(a, b)
        };

        if (cmp != 0)
            return cmp * _sign;

        return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
    }

    private static int CompareDate(FileItem a, FileItem b)
    {
        var cmp = DateTime.Compare(a.DateModified.Date, b.DateModified.Date);
        if (cmp != 0)
            return cmp;

        return DateTime.Compare(a.DateModified, b.DateModified);
    }
}
