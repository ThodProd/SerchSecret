namespace SecretSearch.Models;

public enum SearchStage
{
    Idle,
    Enumerating,
    Processing,
    Completed,
    Cancelled,
    Error,
    Deleting,
    Closing
}

public enum FileProcessingState
{
    Pending,
    Processing,
    NoMatch,
    Match,
    Skipped,
    Error,
    Timeout
}

public sealed class SearchProgressUpdate
{
    public SearchStage Stage { get; init; }
    public int ProcessedCount { get; init; }
    public int TotalCount { get; init; }
    public string? CurrentRootPath { get; init; }
    public string? CurrentFilePath { get; init; }
    public string? LastEnqueuedFilePath { get; init; }
}

public sealed class SearchDiscoveredItem
{
    public required FoundFileEntry Entry { get; init; }
}

public sealed class SearchProcessedItem
{
    public required string FilePath { get; init; }
    public required FileProcessingState State { get; init; }
    public string WordsFound { get; init; } = "";
    public List<string> KeywordsMatched { get; init; } = new();
    public bool MatchInTopRegion { get; init; }
    public string? Error { get; init; }
}
