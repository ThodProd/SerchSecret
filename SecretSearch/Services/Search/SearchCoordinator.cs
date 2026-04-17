using SecretSearch.Models;
using SecretSearch.Services.Backup;

namespace SecretSearch.Services.Search;

public sealed class SearchCoordinator
{
    private readonly DocumentSearchService _documentSearchService;
    private readonly BackupService _backupService;
    private readonly int _backupIntervalFiles;
    private readonly int _fileReadTimeoutMs;

    private string _sessionId = Guid.NewGuid().ToString("N");
    private SearchOptionsSnapshot _snapshot = new();
    private ScanCheckpoint? _checkpoint;
    private SearchRunContext? _runContext;
    private int _lastBackedUpProcessedCount;

    public SearchCoordinator(DocumentSearchService documentSearchService, BackupService backupService, int backupIntervalFiles, int fileReadTimeoutMs)
    {
        _documentSearchService = documentSearchService;
        _backupService = backupService;
        _backupIntervalFiles = Math.Max(1, backupIntervalFiles);
        _fileReadTimeoutMs = Math.Max(1000, fileReadTimeoutMs);
    }

    public string CurrentSessionId => _sessionId;

    public void RequestSkip(string? filePath) => _runContext?.RequestSkip(filePath);

    public async Task RunSearchAsync(
        SearchOptions options,
        ScanCheckpoint? checkpoint,
        IEnumerable<FoundFileEntry> existingFiles,
        IProgress<SearchDiscoveredItem> onDiscovered,
        IProgress<SearchProcessedItem> onProcessed,
        IProgress<SearchProgressUpdate> onProgress,
        CancellationToken cancellationToken)
    {
        _sessionId = Guid.NewGuid().ToString("N");
        _snapshot = ToSnapshot(options);
        _checkpoint = checkpoint ?? new ScanCheckpoint();
        _runContext = new SearchRunContext
        {
            FileReadTimeoutMs = _fileReadTimeoutMs
        };
        _lastBackedUpProcessedCount = 0;

        var backupFiles = existingFiles.ToList();
        var wrappedProgress = new Progress<SearchProgressUpdate>(info =>
        {
            UpdateCheckpoint(info);
            onProgress.Report(info);

            if (info.ProcessedCount - _lastBackedUpProcessedCount >= _backupIntervalFiles)
            {
                _lastBackedUpProcessedCount = info.ProcessedCount;
                SaveBackup(backupFiles, info.Stage, completed: false, info.CurrentFilePath, lastError: null);
            }
        });

        var wrappedDiscovered = new Progress<SearchDiscoveredItem>(item =>
        {
            backupFiles.Add(BackupService.CloneEntry(item.Entry));
            onDiscovered.Report(item);
        });

        var wrappedProcessed = new Progress<SearchProcessedItem>(item =>
        {
            ApplyProcessingResult(backupFiles, item);
            onProcessed.Report(item);
        });

        try
        {
            await _documentSearchService.RunSearchAsync(
                options,
                checkpoint,
                _runContext,
                wrappedDiscovered,
                wrappedProcessed,
                wrappedProgress,
                cancellationToken).ConfigureAwait(false);

            SaveBackup(backupFiles, SearchStage.Completed, completed: true, lastProcessedFile: _checkpoint?.LastProcessedFilePath, lastError: null);
        }
        catch (OperationCanceledException)
        {
            SaveBackup(backupFiles, SearchStage.Cancelled, completed: false, lastProcessedFile: _checkpoint?.LastProcessedFilePath, lastError: null);
            throw;
        }
        catch (Exception ex)
        {
            SaveBackup(backupFiles, SearchStage.Error, completed: false, lastProcessedFile: _checkpoint?.LastProcessedFilePath, lastError: ex.Message);
            throw;
        }
    }

    public void SaveClosingBackup(IEnumerable<FoundFileEntry> files, SearchStage stage)
    {
        SaveBackup(files.ToList(), stage, completed: false, lastProcessedFile: _checkpoint?.LastProcessedFilePath, lastError: null);
    }

    private void SaveBackup(List<FoundFileEntry> files, SearchStage stage, bool completed, string? lastProcessedFile, string? lastError)
    {
        _backupService.SaveSession(
            _sessionId,
            _snapshot,
            _checkpoint,
            files,
            stage,
            completed,
            lastProcessedFile,
            lastError);
    }

    private void UpdateCheckpoint(SearchProgressUpdate info)
    {
        _checkpoint ??= new ScanCheckpoint();
        _checkpoint.LastRootPath = info.CurrentRootPath ?? _checkpoint.LastRootPath;
        _checkpoint.LastEnqueuedFilePath = info.LastEnqueuedFilePath ?? _checkpoint.LastEnqueuedFilePath;
        _checkpoint.LastProcessedFilePath = info.CurrentFilePath ?? _checkpoint.LastProcessedFilePath;
        _checkpoint.ProducedCount = info.TotalCount;
        _checkpoint.SavedAt = DateTime.UtcNow;
    }

    private static void ApplyProcessingResult(List<FoundFileEntry> files, SearchProcessedItem processed)
    {
        var file = files.FirstOrDefault(x => string.Equals(x.FilePath, processed.FilePath, StringComparison.OrdinalIgnoreCase));
        if (file == null)
            return;

        file.ProcessingState = processed.State;
        file.WordsFound = processed.WordsFound;
        file.KeywordsMatched = processed.KeywordsMatched;
        file.MatchInTopRegion = processed.MatchInTopRegion;
        file.LastError = processed.Error;
    }

    private static SearchOptionsSnapshot ToSnapshot(SearchOptions options)
    {
        var snapshot = new SearchOptionsSnapshot
        {
            SearchPdf = options.SearchPdf,
            SearchWord = options.SearchWord,
            SearchExcel = options.SearchExcel,
            SearchDst = options.SearchDst,
            SearchCer = options.SearchCer,
            SearchAsd = options.SearchAsd,
            CheckArchives = options.CheckArchives,
            PresetDsp = options.PresetDsp,
            PresetDspUsage = options.PresetDspUsage,
            PresetSecret = options.PresetSecret,
            PresetTopSecret = options.PresetTopSecret,
            PresetSovSecret = options.PresetSovSecret,
            PresetSpacedSecret = options.PresetSpacedSecret,
            PresetDou = options.PresetDou,
            PresetMemorandum = options.PresetMemorandum,
            PresetGrif = options.PresetGrif
        };

        snapshot.CustomKeywords.AddRange(options.CustomKeywords);
        snapshot.CustomExtensions.AddRange(options.CustomExtensions);
        snapshot.RootPaths.AddRange(options.RootPaths);
        return snapshot;
    }
}
