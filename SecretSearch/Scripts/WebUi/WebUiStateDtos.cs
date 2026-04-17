namespace SecretSearch.WebUi;

public sealed class WebUiPayload
{
    public int ActiveTab { get; set; }
    public WebContentPane Content { get; set; } = new();
    public WebIndexPane Index { get; set; } = new();
}

public sealed class WebContentPane
{
    public List<string> SearchRoots { get; set; } = new();
    public string NewRootPath { get; set; } = "";
    public List<string> CustomKeywords { get; set; } = new();
    public List<string> CustomExtensions { get; set; } = new();
    public string NewKeyword { get; set; } = "";
    public string NewExtension { get; set; } = "";
    public string ContentFilterDraft { get; set; } = "";
    public string AppliedContentFilter { get; set; } = "";
    public bool SearchPdf { get; set; }
    public bool SearchWord { get; set; }
    public bool SearchExcel { get; set; }
    public bool SearchArchives { get; set; }
    public Dictionary<string, bool> Presets { get; set; } = new();
    public List<WebContentFileRow> Files { get; set; } = new();
    public bool ContentFilesCapped { get; set; }
    public string? SelectedFilePath { get; set; }
    public bool IsSearching { get; set; }
    public int ProcessedFilesCount { get; set; }
    public int TotalFilesCount { get; set; }
    public string CurrentFilePath { get; set; } = "";
    public string StatusText { get; set; } = "";
    public string CurrentStageText { get; set; } = "";
    public int FoundFilesCount { get; set; }
    public bool IsPreviewLoading { get; set; }
    public string PreviewLoadingMessage { get; set; } = "";
    public string WebPreviewPlainText { get; set; } = "";
    public List<string> WebPreviewKeywords { get; set; } = new();
    public bool IsDeleteOverlayVisible { get; set; }
    public int DeleteProgressCurrent { get; set; }
    public int DeleteProgressTotal { get; set; }
    public string DeleteProgressText { get; set; } = "";
    public string CurrentDeletionStatus { get; set; } = "";
}

public sealed class WebContentFileRow
{
    public string Id { get; set; } = "";
    public int Index { get; set; }
    public string FileName { get; set; } = "";
    public string Extension { get; set; } = "";
    public string KindLabel { get; set; } = "";
    public string FilePath { get; set; } = "";
    public long Size { get; set; }
    public string LastModified { get; set; } = "";
    public string Keyword { get; set; } = "";
    public string StatusLabel { get; set; } = "";
    public string ProcessingState { get; set; } = "pending";
    public bool MatchInTopRegion { get; set; }
    public bool IsInArchive { get; set; }
    public bool IsArchiveSummary { get; set; }
    public bool IsCurrentFile { get; set; }
}

public sealed class WebIndexPane
{
    public List<WebIndexRootRow> Roots { get; set; } = new();
    public string SearchText { get; set; } = "";
    public bool IsBusy { get; set; }
    public int VisibleResultsCount { get; set; }
    public int TotalIndexedCount { get; set; }
    public bool ResultsCapped { get; set; }
    public string? SelectedResultPath { get; set; }
    public List<WebIndexFileRow> Results { get; set; } = new();
}

public sealed class WebIndexRootRow
{
    public string Id { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string Prefix { get; set; } = "";
    public bool IsChecked { get; set; }
    public bool IsCustom { get; set; }
}

public sealed class WebIndexFileRow
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
    public long Size { get; set; }
    public string DateModified { get; set; } = "";
    public string Location { get; set; } = "";
}
