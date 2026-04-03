namespace SecretSearch.Services;

/// <summary>Единый вид путей записей внутри архивов (zip/rar) для поиска и предпросмотра.</summary>
internal static class ArchivePathUtil
{
    public static string NormalizeInnerPath(string? key)
    {
        if (string.IsNullOrWhiteSpace(key))
            return "";

        var s = key.Trim().Replace('\\', '/');
        while (s.StartsWith("./", StringComparison.Ordinal))
            s = s[2..];

        return s.TrimEnd('/');
    }
}
