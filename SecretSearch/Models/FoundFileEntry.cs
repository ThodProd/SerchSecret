namespace SecretSearch.Models;

public sealed class FoundFileEntry
{
    public int Index { get; set; }
    public string FilePath { get; set; } = "";
    public string FileName { get; set; } = "";
    public string Extension { get; set; } = "";
    public long SizeBytes { get; set; }
    public string WordsFound { get; set; } = "";
    public bool MatchInTopRegion { get; set; }
    public List<string> KeywordsMatched { get; set; } = new();

    // true, если документ найден внутри архива (zip/rar).
    public bool IsInArchive { get; set; }

    /// <summary>Сводная строка по самому файлу архива (есть совпадения внутри).</summary>
    public bool IsArchiveSummary { get; set; }

    public string? ArchivePath { get; set; }
    public string? InnerPath { get; set; }

    // Текст для предпросмотра (чтобы для архивов не надо было извлекать повторно).
    public string? PreviewText { get; set; }

    public string KindLabel => GetKind();

    public string SizeLabel => FormatSize(SizeBytes);

    private string GetKind()
    {
        var e = Extension.ToLowerInvariant();
        if (e == ".pdf")
            return "PDF";
        if (e is ".doc" or ".docx" or ".docm" or ".dotx" or ".dotm" or ".rtf")
            return "Word";
        if (e is ".xls" or ".xlsx" or ".xlsm" or ".xlsb" or ".xltx" or ".xltm" or ".xlt")
            return "Excel";
        if (e == ".dst")
            return "DST";
        if (e == ".cer")
            return "CER";
        if (e is ".zip" or ".rar")
            return "Архив";
        return "—";
    }

    private static string FormatSize(long bytes)
    {
        string[] u = { "Б", "КБ", "МБ", "ГБ", "ТБ" };
        double v = bytes;
        var i = 0;
        while (v >= 1024 && i < u.Length - 1)
        {
            v /= 1024;
            i++;
        }
        return $"{v:0.##} {u[i]}";
    }
}
