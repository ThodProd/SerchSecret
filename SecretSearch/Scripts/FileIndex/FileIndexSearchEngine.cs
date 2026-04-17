namespace SecretSearch.ViewModels;

public sealed class FileIndexSearchEngine
{
    public List<FileItem> Filter(List<FileItem> source, string? query, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(query))
            return new List<FileItem>(source);

        var filter = query.Trim();
        var result = new List<FileItem>(Math.Min(source.Count, 131072));

        for (var i = 0; i < source.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var item = source[i];

            if (Contains(item.SearchBlob, filter))
            {
                result.Add(item);
            }
        }

        return result;
    }

    private static bool Contains(string source, string value)
    {
        if (string.IsNullOrEmpty(source))
            return false;

        return source.IndexOf(value, StringComparison.OrdinalIgnoreCase) >= 0;
    }
}
