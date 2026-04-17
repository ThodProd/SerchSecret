using SecretSearch.ViewModels.Base;

namespace SecretSearch.Models;

public sealed class FoundFileEntry : ObservableObject
{
    private int _index;
    private string _filePath = "";
    private string _fileName = "";
    private string _extension = "";
    private long _sizeBytes;
    private string _wordsFound = "";
    private bool _matchInTopRegion;
    private List<string> _keywordsMatched = new();
    private bool _isInArchive;
    private bool _isArchiveSummary;
    private string? _archivePath;
    private string? _innerPath;
    private string? _previewText;
    private DateTime? _lastModifiedUtc;
    private FileProcessingState _processingState = FileProcessingState.Pending;
    private bool _isCurrentFile;
    private string? _lastError;

    public int Index
    {
        get => _index;
        set => SetProperty(ref _index, value);
    }

    public string FilePath
    {
        get => _filePath;
        set => SetProperty(ref _filePath, value);
    }

    public string FileName
    {
        get => _fileName;
        set => SetProperty(ref _fileName, value);
    }

    public string Extension
    {
        get => _extension;
        set
        {
            if (SetProperty(ref _extension, value))
                OnPropertyChanged(nameof(KindLabel));
        }
    }

    public long SizeBytes
    {
        get => _sizeBytes;
        set
        {
            if (SetProperty(ref _sizeBytes, value))
                OnPropertyChanged(nameof(SizeLabel));
        }
    }

    public string WordsFound
    {
        get => _wordsFound;
        set
        {
            if (SetProperty(ref _wordsFound, value))
                OnPropertyChanged(nameof(StatusLabel));
        }
    }

    public bool MatchInTopRegion
    {
        get => _matchInTopRegion;
        set => SetProperty(ref _matchInTopRegion, value);
    }

    public List<string> KeywordsMatched
    {
        get => _keywordsMatched;
        set
        {
            if (SetProperty(ref _keywordsMatched, value))
                OnPropertyChanged(nameof(StatusLabel));
        }
    }

    // true, если документ найден внутри архива (zip/rar).
    public bool IsInArchive
    {
        get => _isInArchive;
        set => SetProperty(ref _isInArchive, value);
    }

    /// <summary>Сводная строка по самому файлу архива (есть совпадения внутри).</summary>
    public bool IsArchiveSummary
    {
        get => _isArchiveSummary;
        set => SetProperty(ref _isArchiveSummary, value);
    }

    public string? ArchivePath
    {
        get => _archivePath;
        set => SetProperty(ref _archivePath, value);
    }

    public string? InnerPath
    {
        get => _innerPath;
        set => SetProperty(ref _innerPath, value);
    }

    // Текст для предпросмотра.
    public string? PreviewText
    {
        get => _previewText;
        set => SetProperty(ref _previewText, value);
    }

    /// <summary>Дата последнего изменения файла (UTC). Null для внутриархивных записей.</summary>
    public DateTime? LastModifiedUtc
    {
        get => _lastModifiedUtc;
        set
        {
            if (SetProperty(ref _lastModifiedUtc, value))
                OnPropertyChanged(nameof(LastModifiedLabel));
        }
    }

    public FileProcessingState ProcessingState
    {
        get => _processingState;
        set
        {
            if (SetProperty(ref _processingState, value))
                OnPropertyChanged(nameof(StatusLabel));
        }
    }

    public bool IsCurrentFile
    {
        get => _isCurrentFile;
        set => SetProperty(ref _isCurrentFile, value);
    }

    public string? LastError
    {
        get => _lastError;
        set => SetProperty(ref _lastError, value);
    }

    public string KindLabel => GetKind();

    public string SizeLabel => FormatSize(SizeBytes);

    public string LastModifiedLabel => LastModifiedUtc.HasValue
        ? LastModifiedUtc.Value.ToLocalTime().ToString("dd.MM.yyyy HH:mm")
        : "—";

    public string StatusLabel => ProcessingState switch
    {
        FileProcessingState.Pending => "В очереди",
        FileProcessingState.Processing => "Обработка",
        FileProcessingState.NoMatch => "Совпадений нет",
        FileProcessingState.Match => string.IsNullOrWhiteSpace(WordsFound) ? "Найдено" : WordsFound,
        FileProcessingState.Skipped => "Пропущен",
        FileProcessingState.Error => string.IsNullOrWhiteSpace(LastError) ? "Ошибка" : LastError,
        FileProcessingState.Timeout => "Таймаут",
        _ => "—"
    };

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
