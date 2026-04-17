using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Data;
using System.Windows.Documents;
using SecretSearch.Models;
using SecretSearch.Services;
using SecretSearch.Services.Backup;
using SecretSearch.Services.Config;
using SecretSearch.Services.Delete;
using SecretSearch.Services.Processing;
using SecretSearch.ViewModels.Base;

namespace SecretSearch.ViewModels;

public sealed class MainViewModel : ObservableObject
{
    private readonly ConfigService _configService;
    private readonly SearchCoordinator _searchCoordinator;
    private readonly DocumentPreviewService _previewService;
    private readonly FileDeletionService _fileDeletionService;
    private readonly SynchronizationContext _uiContext;

    private readonly AsyncRelayCommand _startSearchCommand;
    private readonly RelayCommand _stopSearchCommand;
    private readonly RelayCommand _skipCurrentFileCommand;
    private readonly RelayCommand _addRootCommand;
    private readonly RelayCommand _removeRootCommand;
    private readonly RelayCommand _addKeywordCommand;
    private readonly RelayCommand _removeKeywordCommand;
    private readonly RelayCommand _addExtensionCommand;
    private readonly RelayCommand _removeExtensionCommand;
    private readonly AsyncRelayCommand _cleanWordCacheCommand;
    private readonly AsyncRelayCommand _cleanExcelCacheCommand;
    private readonly RelayCommand _applyContentFilterCommand;

    private CancellationTokenSource? _searchCts;
    private CancellationTokenSource? _previewCts;
    private int _previewRequestId;

    private string _newRootPath = "";
    private string _newKeyword = "";
    private string _newExtension = "";
    private string _contentSearchText = "";
    private string _contentFilterDraft = "";
    private string _selectedContentExtensionFilter = "Все";
    private string _currentStageText = "Готово";
    private string _statusText = "Ожидание запуска.";
    private string _currentFilePath = "";
    private string _selectedFilePathStatus = "Выбранный файл: —";
    private string _currentDeletionStatus = "";
    private string _previewLoadingMessage = "Загрузка предпросмотра...";
    private long _lastSearchProgressUiTick;
    private int _deleteProgressCurrent;
    private int _deleteProgressTotal;
    private int _processedFilesCount;
    private int _totalFilesCount;
    private int _selectedTabIndex;
    private bool _isSearching;
    private bool _isPreviewLoading;
    private bool _isDeleteOverlayVisible;
    private bool _searchPdf;
    private bool _searchWord;
    private bool _searchExcel;
    private bool _searchAsd;
    private bool _searchArchives;
    private bool _searchDst;
    private bool _searchCer;
    private bool _presetDsp;
    private bool _presetDspUsage;
    private bool _presetSecret;
    private bool _presetTopSecret;
    private bool _presetSovSecret;
    private bool _presetSpacedSecret;
    private bool _presetDou;
    private bool _presetMemorandum;
    private bool _presetGrif;
    private FoundFileEntry? _selectedFile;
    private FlowDocument _previewDocument = new(new Paragraph(new Run("Выберите файл для предпросмотра.")));
    private string _webPreviewPlainText = "";
    private IReadOnlyList<string> _webPreviewKeywords = Array.Empty<string>();
    private string? _selectedRoot;
    private string? _selectedKeyword;
    private string? _selectedCustomExtension;

    public MainViewModel(
        ConfigService configService,
        SearchCoordinator searchCoordinator,
        DocumentPreviewService previewService,
        FileDeletionService fileDeletionService)
    {
        _configService = configService;
        _searchCoordinator = searchCoordinator;
        _previewService = previewService;
        _fileDeletionService = fileDeletionService;
        _uiContext = SynchronizationContext.Current ?? new SynchronizationContext();
        FileSearch = new SimpleSearchViewModel();

        SearchRoots = new ObservableCollection<string>();
        CustomKeywords = new ObservableCollection<string>();
        CustomExtensions = new ObservableCollection<string>();
        ContentSearchFiles = new ObservableCollection<FoundFileEntry>();
        AvailableContentExtensionFilters = new ObservableCollection<string> { "Все" };

        ContentFilesView = CollectionViewSource.GetDefaultView(ContentSearchFiles);
        ContentFilesView.Filter = FilterContentFile;

        _startSearchCommand = new AsyncRelayCommand(StartSearchAsync, () => !IsSearching);
        _stopSearchCommand = new RelayCommand(StopSearch, () => IsSearching);
        _skipCurrentFileCommand = new RelayCommand(SkipCurrentFile, () => IsSearching && !string.IsNullOrWhiteSpace(CurrentFilePath));
        _addRootCommand = new RelayCommand(AddRoot, () => !string.IsNullOrWhiteSpace(NewRootPath));
        _removeRootCommand = new RelayCommand(RemoveSelectedRoot, () => SelectedRoot != null);
        _addKeywordCommand = new RelayCommand(AddKeyword, () => !string.IsNullOrWhiteSpace(NewKeyword));
        _removeKeywordCommand = new RelayCommand(RemoveSelectedKeyword, () => SelectedKeyword != null);
        _addExtensionCommand = new RelayCommand(AddExtension, () => !string.IsNullOrWhiteSpace(NewExtension));
        _removeExtensionCommand = new RelayCommand(RemoveSelectedExtension, () => SelectedCustomExtension != null);
        _cleanWordCacheCommand = new AsyncRelayCommand(() => ClearMicrosoftCacheAsync("Word"));
        _cleanExcelCacheCommand = new AsyncRelayCommand(() => ClearMicrosoftCacheAsync("Excel"));
        _applyContentFilterCommand = new RelayCommand(ApplyContentResultFilter);

        LoadConfig(_configService.Load());
    }

    public SimpleSearchViewModel FileSearch { get; }

    public ObservableCollection<string> SearchRoots { get; }
    public ObservableCollection<string> CustomKeywords { get; }
    public ObservableCollection<string> CustomExtensions { get; }
    public ObservableCollection<FoundFileEntry> ContentSearchFiles { get; }
    public ObservableCollection<string> AvailableContentExtensionFilters { get; }

    public ICollectionView ContentFilesView { get; }

    public RelayCommand StopSearchCommand => _stopSearchCommand;
    public RelayCommand SkipCurrentFileCommand => _skipCurrentFileCommand;
    public RelayCommand AddRootCommand => _addRootCommand;
    public RelayCommand RemoveRootCommand => _removeRootCommand;
    public RelayCommand AddKeywordCommand => _addKeywordCommand;
    public RelayCommand RemoveKeywordCommand => _removeKeywordCommand;
    public RelayCommand AddExtensionCommand => _addExtensionCommand;
    public RelayCommand RemoveExtensionCommand => _removeExtensionCommand;
    public AsyncRelayCommand StartSearchCommand => _startSearchCommand;
    public AsyncRelayCommand CleanWordCacheCommand => _cleanWordCacheCommand;
    public AsyncRelayCommand CleanExcelCacheCommand => _cleanExcelCacheCommand;
    public RelayCommand ApplyContentFilterCommand => _applyContentFilterCommand;

    public string NewRootPath
    {
        get => _newRootPath;
        set
        {
            if (SetProperty(ref _newRootPath, value))
                _addRootCommand.RaiseCanExecuteChanged();
        }
    }

    public string NewKeyword
    {
        get => _newKeyword;
        set
        {
            if (SetProperty(ref _newKeyword, value))
                _addKeywordCommand.RaiseCanExecuteChanged();
        }
    }

    public string NewExtension
    {
        get => _newExtension;
        set
        {
            if (SetProperty(ref _newExtension, value))
                _addExtensionCommand.RaiseCanExecuteChanged();
        }
    }

    /// <summary>Применённый фильтр по списку совпадений (имя, путь, слова).</summary>
    public string ContentSearchText
    {
        get => _contentSearchText;
        set
        {
            if (SetProperty(ref _contentSearchText, value))
                ContentFilesView.Refresh();
        }
    }

    /// <summary>Черновик фильтра; в грид попадает только после кнопки «Фильтр».</summary>
    public string ContentFilterDraft
    {
        get => _contentFilterDraft;
        set => SetProperty(ref _contentFilterDraft, value);
    }

    public string SelectedContentExtensionFilter
    {
        get => _selectedContentExtensionFilter;
        set
        {
            if (SetProperty(ref _selectedContentExtensionFilter, value))
                ContentFilesView.Refresh();
        }
    }

    public string CurrentStageText
    {
        get => _currentStageText;
        set => SetProperty(ref _currentStageText, value);
    }

    public string StatusText
    {
        get => _statusText;
        set => SetProperty(ref _statusText, value);
    }

    public string CurrentFilePath
    {
        get => _currentFilePath;
        set
        {
            if (SetProperty(ref _currentFilePath, value))
                _skipCurrentFileCommand.RaiseCanExecuteChanged();
        }
    }

    public string SelectedFilePathStatus
    {
        get => _selectedFilePathStatus;
        set => SetProperty(ref _selectedFilePathStatus, value);
    }

    public string CurrentDeletionStatus
    {
        get => _currentDeletionStatus;
        set => SetProperty(ref _currentDeletionStatus, value);
    }

    public int DeleteProgressCurrent
    {
        get => _deleteProgressCurrent;
        set
        {
            if (SetProperty(ref _deleteProgressCurrent, value))
                OnPropertyChanged(nameof(DeleteProgressText));
        }
    }

    public int DeleteProgressTotal
    {
        get => _deleteProgressTotal;
        set
        {
            if (SetProperty(ref _deleteProgressTotal, value))
            {
                OnPropertyChanged(nameof(DeleteProgressText));
                OnPropertyChanged(nameof(DeleteProgressMaximum));
            }
        }
    }

    public string DeleteProgressText => DeleteProgressTotal > 0
        ? $"{DeleteProgressCurrent} / {DeleteProgressTotal}"
        : "";

    public int DeleteProgressMaximum => Math.Max(1, DeleteProgressTotal);

    public string PreviewLoadingMessage
    {
        get => _previewLoadingMessage;
        set => SetProperty(ref _previewLoadingMessage, value);
    }

    public int ProcessedFilesCount
    {
        get => _processedFilesCount;
        set
        {
            if (SetProperty(ref _processedFilesCount, value))
                OnPropertyChanged(nameof(ProgressText));
        }
    }

    public int TotalFilesCount
    {
        get => _totalFilesCount;
        set
        {
            if (SetProperty(ref _totalFilesCount, value))
                OnPropertyChanged(nameof(ProgressText));
        }
    }

    public string ProgressText => TotalFilesCount > 0
        ? $"Обработано: {ProcessedFilesCount} из {TotalFilesCount}"
        : $"Обработано: {ProcessedFilesCount}";

    public int FoundFilesCount => ContentSearchFiles.Count(static x => x.ProcessingState == FileProcessingState.Match);

    public int SelectedTabIndex
    {
        get => _selectedTabIndex;
        set => SetProperty(ref _selectedTabIndex, value);
    }

    public bool IsSearching
    {
        get => _isSearching;
        set
        {
            if (SetProperty(ref _isSearching, value))
            {
                _startSearchCommand.RaiseCanExecuteChanged();
                _stopSearchCommand.RaiseCanExecuteChanged();
                _skipCurrentFileCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool IsPreviewLoading
    {
        get => _isPreviewLoading;
        set => SetProperty(ref _isPreviewLoading, value);
    }

    public bool IsDeleteOverlayVisible
    {
        get => _isDeleteOverlayVisible;
        set => SetProperty(ref _isDeleteOverlayVisible, value);
    }

    public bool SearchPdf { get => _searchPdf; set => SetAndPersist(ref _searchPdf, value); }
    public bool SearchWord { get => _searchWord; set => SetAndPersist(ref _searchWord, value); }
    public bool SearchExcel { get => _searchExcel; set => SetAndPersist(ref _searchExcel, value); }
    public bool SearchAsd { get => _searchAsd; set => SetAndPersist(ref _searchAsd, value); }
    public bool SearchArchives { get => _searchArchives; set => SetAndPersist(ref _searchArchives, value); }
    public bool SearchDst { get => _searchDst; set => SetAndPersist(ref _searchDst, value); }
    public bool SearchCer { get => _searchCer; set => SetAndPersist(ref _searchCer, value); }
    public bool PresetDsp { get => _presetDsp; set => SetAndPersist(ref _presetDsp, value); }
    public bool PresetDspUsage { get => _presetDspUsage; set => SetAndPersist(ref _presetDspUsage, value); }
    public bool PresetSecret { get => _presetSecret; set => SetAndPersist(ref _presetSecret, value); }
    public bool PresetTopSecret { get => _presetTopSecret; set => SetAndPersist(ref _presetTopSecret, value); }
    public bool PresetSovSecret { get => _presetSovSecret; set => SetAndPersist(ref _presetSovSecret, value); }
    public bool PresetSpacedSecret { get => _presetSpacedSecret; set => SetAndPersist(ref _presetSpacedSecret, value); }
    public bool PresetDou { get => _presetDou; set => SetAndPersist(ref _presetDou, value); }
    public bool PresetMemorandum { get => _presetMemorandum; set => SetAndPersist(ref _presetMemorandum, value); }
    public bool PresetGrif { get => _presetGrif; set => SetAndPersist(ref _presetGrif, value); }

    public string? SelectedRoot
    {
        get => _selectedRoot;
        set
        {
            if (SetProperty(ref _selectedRoot, value))
                _removeRootCommand.RaiseCanExecuteChanged();
        }
    }

    public string? SelectedKeyword
    {
        get => _selectedKeyword;
        set
        {
            if (SetProperty(ref _selectedKeyword, value))
                _removeKeywordCommand.RaiseCanExecuteChanged();
        }
    }

    public string? SelectedCustomExtension
    {
        get => _selectedCustomExtension;
        set
        {
            if (SetProperty(ref _selectedCustomExtension, value))
                _removeExtensionCommand.RaiseCanExecuteChanged();
        }
    }

    public FoundFileEntry? SelectedFile
    {
        get => _selectedFile;
        set
        {
            if (!SetProperty(ref _selectedFile, value))
                return;

            try
            {
                SelectedFilePathStatus = value == null
                    ? "Выбранный файл: —"
                    : $"Выбранный файл: {value.FilePath}";
            }
            catch
            {
                SelectedFilePathStatus = "Выбранный файл: —";
            }

            var previewTask = LoadPreviewAsync(value);
            _ = previewTask.ContinueWith(
                t =>
                {
                    if (!t.IsFaulted)
                        return;
                    var ex = t.Exception?.GetBaseException();
                    _uiContext.Post(_ =>
                    {
                        try
                        {
                            StatusText = $"Сбой предпросмотра: {ex?.Message ?? "неизвестная ошибка"}";
                            PreviewDocument = new FlowDocument(new Paragraph(new Run(
                                $"Не удалось загрузить предпросмотр.\n{ex?.Message}")));
                            IsPreviewLoading = false;
                        }
                        catch
                        {
                            // ignore
                        }
                    }, null);
                },
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted,
                TaskScheduler.Default);
        }
    }

    public FlowDocument PreviewDocument
    {
        get => _previewDocument;
        set => SetProperty(ref _previewDocument, value);
    }

    /// <summary>Плоский текст предпросмотра для WebView (React).</summary>
    public string WebPreviewPlainText
    {
        get => _webPreviewPlainText;
        private set => SetProperty(ref _webPreviewPlainText, value);
    }

    /// <summary>Ключевые слова для подсветки в веб-предпросмотре.</summary>
    public IReadOnlyList<string> WebPreviewKeywords
    {
        get => _webPreviewKeywords;
        private set => SetProperty(ref _webPreviewKeywords, value);
    }

    /// <summary>Строки таблицы «Поиск и анализ» с учётом фильтра представления.</summary>
    public IEnumerable<FoundFileEntry> EnumerateVisibleContentFiles()
    {
        foreach (var item in ContentFilesView)
        {
            if (item is FoundFileEntry e)
                yield return e;
        }
    }

    public void RemoveSearchRootByPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return;

        var trimmed = path.Trim();
        for (var i = SearchRoots.Count - 1; i >= 0; i--)
        {
            if (string.Equals(SearchRoots[i], trimmed, StringComparison.OrdinalIgnoreCase))
                SearchRoots.RemoveAt(i);
        }

        SaveConfig();
    }

    public void RemoveCustomKeywordByText(string keyword)
    {
        if (string.IsNullOrWhiteSpace(keyword))
            return;

        for (var i = CustomKeywords.Count - 1; i >= 0; i--)
        {
            if (string.Equals(CustomKeywords[i], keyword, StringComparison.OrdinalIgnoreCase))
                CustomKeywords.RemoveAt(i);
        }

        SaveConfig();
    }

    public void RemoveCustomExtensionByText(string extension)
    {
        if (string.IsNullOrWhiteSpace(extension))
            return;

        for (var i = CustomExtensions.Count - 1; i >= 0; i--)
        {
            if (string.Equals(CustomExtensions[i], extension, StringComparison.OrdinalIgnoreCase))
                CustomExtensions.RemoveAt(i);
        }

        UpdateContentFilters();
        SaveConfig();
    }

    public async Task LoadBackupAsync(BackupSession session, bool continueSearch)
    {
        ApplyBackup(session);
        if (continueSearch && session.Checkpoint != null)
            await StartSearchAsync(session.Checkpoint);
    }

    public void ApplyBackup(BackupSession session)
    {
        LoadConfig(ToAppConfig(session.Options));

        ContentSearchFiles.Clear();
        foreach (var file in session.Hits)
            ContentSearchFiles.Add(file);

        ContentFilterDraft = "";
        ContentSearchText = "";
        UpdateContentFilters();
        ContentFilesView.Refresh();
        OnPropertyChanged(nameof(FoundFilesCount));
        CurrentStageText = session.Completed ? "Загружен завершенный бэкап" : "Загружен прерванный бэкап";
        StatusText = $"Загружено результатов: {ContentSearchFiles.Count}";
    }

    public async Task DeleteFilesAsync(IReadOnlyList<FoundFileEntry> files, FileDeleteMode mode)
    {
        if (files.Count == 0)
            return;

        _previewCts?.Cancel();
        IsDeleteOverlayVisible = true;
        CurrentDeletionStatus = "Подготовка удаления...";
        DeleteProgressCurrent = 0;
        DeleteProgressTotal = files.Count;

        try
        {
            var result = await _fileDeletionService.DeleteFilesAsync(
                files.Where(static x => !x.IsInArchive).ToList(),
                mode,
                ContentSearchFiles,
                BuildSnapshot(),
                _searchCoordinator.CurrentSessionId,
                CancellationToken.None,
                (current, total, status) =>
                {
                    DeleteProgressCurrent = current;
                    DeleteProgressTotal = total;
                    CurrentDeletionStatus = status;
                });

            RenumberContentFiles();
            UpdateContentFilters();
            ContentFilesView.Refresh();
            OnPropertyChanged(nameof(FoundFilesCount));
            StatusText = result.Errors.Count > 0
                ? $"Удаление завершено с ошибками: {result.Errors.Count}"
                : $"Удалено файлов: {result.Deleted.Count}";
        }
        finally
        {
            IsDeleteOverlayVisible = false;
            CurrentDeletionStatus = "";
            DeleteProgressCurrent = 0;
            DeleteProgressTotal = 0;
            SaveConfig();
        }
    }

    public void OpenFile(FoundFileEntry? file)
    {
        if (file == null)
            return;

        OpenPath(ResolvePhysicalPath(file.FilePath));
    }

    public void OpenFolder(FoundFileEntry? file)
    {
        if (file == null)
            return;

        OpenFileInExplorer(ResolvePhysicalPath(file.FilePath));
    }

    public void PersistStateOnClosing()
    {
        SaveConfig();

        if (IsSearching)
        {
            _searchCoordinator.SaveClosingBackup(ContentSearchFiles, SearchStage.Closing);
            _searchCts?.Cancel();
        }

        FileSearch.CancelIndexing();
        FileSearch.Dispose();
    }

    private async Task StartSearchAsync() => await StartSearchAsync(checkpoint: null);

    private async Task StartSearchAsync(ScanCheckpoint? checkpoint)
    {
        if (SearchRoots.Count == 0)
        {
            StatusText = "Добавьте хотя бы одну папку или диск для поиска по содержимому.";
            return;
        }

        var options = BuildSearchOptions();
        var hasKeywordSearch = (options.SearchPdf || options.SearchWord || options.SearchExcel)
            && options.GetActiveKeywords().Count > 0;
        if (!hasKeywordSearch)
        {
            StatusText = "Нужно выбрать ключевые слова и типы документов для поиска.";
            return;
        }

        _searchCts?.Cancel();
        _previewService.ClearCache();
        IsSearching = true;
        SelectedTabIndex = 0;

        if (checkpoint == null)
        {
            ContentSearchFiles.Clear();
            ContentFilterDraft = "";
            ContentSearchText = "";
            UpdateContentFilters();
            OnPropertyChanged(nameof(FoundFilesCount));
        }

        ProcessedFilesCount = 0;
        TotalFilesCount = 0;
        CurrentStageText = "Подготовка поиска";
        StatusText = "Запуск поиска по содержимому...";
        CurrentFilePath = "";
        _searchCts = new CancellationTokenSource();
        _lastSearchProgressUiTick = 0;

        // Кандидаты не добавляем в ObservableCollection: только совпадения (иначе UI и Refresh на каждом файле).
        var discovered = new Progress<SearchDiscoveredItem>(_ => { });

        var processed = new Progress<SearchProcessedItem>(item =>
        {
            var file = ContentSearchFiles.FirstOrDefault(x => string.Equals(x.FilePath, item.FilePath, StringComparison.OrdinalIgnoreCase));
            if (file == null)
            {
                if (item.State != FileProcessingState.Match)
                    return;

                file = DocumentSearchService.CreateShellEntry(item.FilePath);
                file.Index = ContentSearchFiles.Count + 1;
                file.ProcessingState = item.State;
                file.WordsFound = item.WordsFound;
                file.KeywordsMatched = item.KeywordsMatched;
                file.MatchInTopRegion = item.MatchInTopRegion;
                file.LastError = item.Error;
                ContentSearchFiles.Add(file);
                UpdateContentFilters(file.Extension);
            }
            else
            {
                foreach (var candidate in ContentSearchFiles)
                    candidate.IsCurrentFile = false;

                file.ProcessingState = item.State;
                file.WordsFound = item.WordsFound;
                file.KeywordsMatched = item.KeywordsMatched;
                file.MatchInTopRegion = item.MatchInTopRegion;
                file.LastError = item.Error;
            }

            ContentFilesView.Refresh();
            OnPropertyChanged(nameof(FoundFilesCount));
        });

        var progress = new Progress<SearchProgressUpdate>(info =>
        {
            if (info.Stage is SearchStage.Enumerating or SearchStage.Processing)
            {
                var t = Environment.TickCount64;
                if (t - _lastSearchProgressUiTick < 80)
                    return;
                _lastSearchProgressUiTick = t;
            }

            ProcessedFilesCount = info.ProcessedCount;
            TotalFilesCount = info.TotalCount;
            CurrentFilePath = info.CurrentFilePath ?? "";

            foreach (var candidate in ContentSearchFiles)
                candidate.IsCurrentFile = false;

            if (!string.IsNullOrWhiteSpace(info.CurrentFilePath))
            {
                var current = ContentSearchFiles.FirstOrDefault(x => string.Equals(x.FilePath, info.CurrentFilePath, StringComparison.OrdinalIgnoreCase));
                if (current != null)
                    current.IsCurrentFile = true;
            }

            CurrentStageText = info.Stage switch
            {
                SearchStage.Enumerating => "Ищу файлы",
                SearchStage.Processing => "Проверяю содержимое",
                SearchStage.Completed => "Готово",
                _ => "Работа"
            };

            StatusText = info.Stage switch
            {
                SearchStage.Enumerating => $"Найдено кандидатов: {info.TotalCount}",
                SearchStage.Processing => ProgressText,
                SearchStage.Completed => $"Поиск завершен. Совпадений: {FoundFilesCount}",
                _ => StatusText
            };
        });

        try
        {
            await _searchCoordinator.RunSearchAsync(
                options,
                checkpoint,
                ContentSearchFiles.ToList(),
                discovered,
                processed,
                progress,
                _searchCts.Token);

            CurrentStageText = "Готово";
            StatusText = $"Поиск завершен. Совпадений: {FoundFilesCount}";
        }
        catch (OperationCanceledException)
        {
            CurrentStageText = "Остановлено";
            StatusText = "Поиск остановлен пользователем.";
        }
        catch (Exception ex)
        {
            CurrentStageText = "Ошибка";
            StatusText = $"Ошибка поиска: {ex.Message}";
        }
        finally
        {
            IsSearching = false;
            CurrentFilePath = "";
            foreach (var candidate in ContentSearchFiles)
                candidate.IsCurrentFile = false;

            ContentFilesView.Refresh();
            SaveConfig();
        }
    }

    private void StopSearch() => _searchCts?.Cancel();

    private void SkipCurrentFile()
    {
        if (!string.IsNullOrWhiteSpace(CurrentFilePath))
        {
            _searchCoordinator.RequestSkip(CurrentFilePath);
            StatusText = $"Пропускаю: {Path.GetFileName(CurrentFilePath)}";
        }
    }

    private void AddRoot()
    {
        var path = NewRootPath.Trim();
        if (string.IsNullOrWhiteSpace(path))
            return;

        if (!SearchRoots.Any(x => string.Equals(x, path, StringComparison.OrdinalIgnoreCase)))
            SearchRoots.Add(path);

        NewRootPath = "";
        SaveConfig();
    }

    private void RemoveSelectedRoot()
    {
        if (!string.IsNullOrWhiteSpace(SelectedRoot))
            SearchRoots.Remove(SelectedRoot);

        SaveConfig();
    }

    private void AddKeyword()
    {
        var keyword = NewKeyword.Trim();
        if (string.IsNullOrWhiteSpace(keyword))
            return;

        if (!CustomKeywords.Any(x => string.Equals(x, keyword, StringComparison.OrdinalIgnoreCase)))
            CustomKeywords.Add(keyword);

        NewKeyword = "";
        SaveConfig();
    }

    private void RemoveSelectedKeyword()
    {
        if (!string.IsNullOrWhiteSpace(SelectedKeyword))
            CustomKeywords.Remove(SelectedKeyword);

        SaveConfig();
    }

    private void AddExtension()
    {
        var extension = ConfigService.NormalizeExtension(NewExtension);
        if (string.IsNullOrWhiteSpace(extension))
            return;

        if (!CustomExtensions.Any(x => string.Equals(x, extension, StringComparison.OrdinalIgnoreCase)))
            CustomExtensions.Add(extension);

        NewExtension = "";
        UpdateContentFilters(extension);
        SaveConfig();
    }

    private void RemoveSelectedExtension()
    {
        if (!string.IsNullOrWhiteSpace(SelectedCustomExtension))
            CustomExtensions.Remove(SelectedCustomExtension);

        UpdateContentFilters();
        SaveConfig();
    }

    private async Task ClearMicrosoftCacheAsync(string appName)
    {
        await Task.Run(() =>
        {
            try
            {
                foreach (var userDir in Directory.EnumerateDirectories(@"C:\Users"))
                {
                    try
                    {
                        var target = Path.Combine(userDir, "AppData", "Roaming", "Microsoft", appName);
                        if (!Directory.Exists(target))
                            continue;

                        foreach (var file in Directory.EnumerateFiles(target, "*", SearchOption.AllDirectories))
                        {
                            try { File.Delete(file); } catch { }
                        }
                    }
                    catch
                    {
                        // ignore
                    }
                }

                StatusText = $"Кэш {appName} очищен.";
            }
            catch (Exception ex)
            {
                StatusText = $"Не удалось очистить {appName}: {ex.Message}";
            }
        });
    }

    /// <summary>Все изменения свойств, связанных с предпросмотром, только через UI-контекст (после await из пула).</summary>
    private Task RunOnUiAsync(Action action)
    {
        var tcs = new TaskCompletionSource();
        _uiContext.Post(_ =>
        {
            try
            {
                action();
            }
            catch
            {
                // не даём исключению «вылететь» из Post — иначе снова необработанное
            }
            finally
            {
                tcs.TrySetResult();
            }
        }, null);

        return tcs.Task;
    }

    private async Task LoadPreviewAsync(FoundFileEntry? file)
    {
        _previewCts?.Cancel();
        var requestId = Interlocked.Increment(ref _previewRequestId);

        if (file == null)
        {
            await RunOnUiAsync(() =>
            {
                if (requestId != _previewRequestId)
                    return;
                PreviewDocument = new FlowDocument(new Paragraph(new Run("Выберите файл для предпросмотра.")));
                WebPreviewPlainText = "";
                WebPreviewKeywords = Array.Empty<string>();
                IsPreviewLoading = false;
            }).ConfigureAwait(false);
            return;
        }

        _previewCts = new CancellationTokenSource();
        var token = _previewCts.Token;

        await RunOnUiAsync(() =>
        {
            if (requestId != _previewRequestId)
                return;
            IsPreviewLoading = true;
            PreviewLoadingMessage = $"Загрузка предпросмотра: {file.FileName}";
            PreviewDocument = new FlowDocument(new Paragraph(new Run("Загрузка предпросмотра...")));
        }).ConfigureAwait(false);

        try
        {
            var debounce = GetPreviewDebounce(file.Extension);
            await Task.Delay(debounce, token).ConfigureAwait(false);

            var result = await _previewService.LoadPreviewAsync(file, token).ConfigureAwait(false);

            await RunOnUiAsync(() =>
            {
                if (token.IsCancellationRequested || requestId != _previewRequestId)
                {
                    IsPreviewLoading = false;
                    return;
                }

                try
                {
                    PreviewDocument = BuildPreviewFlowDocument(result, file);
                    if (!string.IsNullOrWhiteSpace(result.Error))
                    {
                        StatusText = result.Error;
                        WebPreviewPlainText = result.Error;
                        WebPreviewKeywords = file.KeywordsMatched;
                    }
                    else if (!string.IsNullOrWhiteSpace(result.RawText))
                    {
                        WebPreviewPlainText = result.RawText;
                        WebPreviewKeywords = file.KeywordsMatched;
                    }
                    else
                    {
                        WebPreviewPlainText = "(пустой документ)";
                        WebPreviewKeywords = file.KeywordsMatched;
                    }
                }
                catch (Exception ex)
                {
                    PreviewDocument = new FlowDocument(new Paragraph(new Run($"Не удалось показать документ: {ex.Message}")));
                    StatusText = ex.Message;
                    WebPreviewPlainText = $"Не удалось показать документ: {ex.Message}";
                    WebPreviewKeywords = file.KeywordsMatched;
                }
                finally
                {
                    IsPreviewLoading = false;
                }
            }).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            await RunOnUiAsync(() =>
            {
                if (requestId == _previewRequestId)
                    IsPreviewLoading = false;
            }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await RunOnUiAsync(() =>
            {
                if (requestId != _previewRequestId)
                    return;
                try
                {
                    PreviewDocument = new FlowDocument(new Paragraph(new Run($"Ошибка предпросмотра: {ex.Message}")));
                    StatusText = $"Ошибка предпросмотра: {ex.Message}";
                    WebPreviewPlainText = $"Ошибка предпросмотра: {ex.Message}";
                    WebPreviewKeywords = Array.Empty<string>();
                }
                catch
                {
                    // ignore
                }

                IsPreviewLoading = false;
            }).ConfigureAwait(false);
        }
    }

    private bool FilterContentFile(object obj)
    {
        if (obj is not FoundFileEntry file)
            return false;

        // В таблице только документы с реальным совпадением по ключевым словам.
        if (file.ProcessingState != FileProcessingState.Match)
            return false;

        if (!string.Equals(SelectedContentExtensionFilter, "Все", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(file.Extension, SelectedContentExtensionFilter, StringComparison.OrdinalIgnoreCase))
            return false;

        if (string.IsNullOrWhiteSpace(ContentSearchText))
            return true;

        var filter = ContentSearchText.Trim();
        return file.FileName.Contains(filter, StringComparison.OrdinalIgnoreCase)
               || file.FilePath.Contains(filter, StringComparison.OrdinalIgnoreCase)
               || file.Extension.Contains(filter, StringComparison.OrdinalIgnoreCase)
               || file.StatusLabel.Contains(filter, StringComparison.OrdinalIgnoreCase)
               || file.WordsFound.Contains(filter, StringComparison.OrdinalIgnoreCase)
               || file.KeywordsMatched.Any(x => x.Contains(filter, StringComparison.OrdinalIgnoreCase));
    }

    private SearchOptions BuildSearchOptions()
    {
        var options = new SearchOptions
        {
            SearchPdf = SearchPdf,
            SearchWord = SearchWord,
            SearchExcel = SearchExcel,
            SearchAsd = false,
            CheckArchives = SearchArchives,
            SearchDst = false,
            SearchCer = false,
            PresetDsp = PresetDsp,
            PresetDspUsage = PresetDspUsage,
            PresetSecret = PresetSecret,
            PresetTopSecret = PresetTopSecret,
            PresetSovSecret = PresetSovSecret,
            PresetSpacedSecret = PresetSpacedSecret,
            PresetDou = PresetDou,
            PresetMemorandum = PresetMemorandum,
            PresetGrif = PresetGrif
        };

        options.RootPaths.AddRange(SearchRoots);
        options.CustomKeywords.AddRange(CustomKeywords);
        options.CustomExtensions.AddRange(CustomExtensions);
        return options;
    }

    private SearchOptionsSnapshot BuildSnapshot()
    {
        var options = BuildSearchOptions();
        return new SearchOptionsSnapshot
        {
            SearchPdf = options.SearchPdf,
            SearchWord = options.SearchWord,
            SearchExcel = options.SearchExcel,
            SearchAsd = options.SearchAsd,
            CheckArchives = options.CheckArchives,
            SearchDst = false,
            SearchCer = false,
            PresetDsp = options.PresetDsp,
            PresetDspUsage = options.PresetDspUsage,
            PresetSecret = options.PresetSecret,
            PresetTopSecret = options.PresetTopSecret,
            PresetSovSecret = options.PresetSovSecret,
            PresetSpacedSecret = options.PresetSpacedSecret,
            PresetDou = options.PresetDou,
            PresetMemorandum = options.PresetMemorandum,
            PresetGrif = options.PresetGrif,
            RootPaths = SearchRoots.ToList(),
            CustomKeywords = CustomKeywords.ToList(),
            CustomExtensions = CustomExtensions.ToList()
        };
    }

    private void LoadConfig(AppConfig config)
    {
        _searchPdf = config.SearchPdf;
        _searchWord = config.SearchWord;
        _searchExcel = config.SearchExcel;
        _searchAsd = false;
        _searchArchives = config.SearchArchives;
        _searchDst = false;
        _searchCer = false;
        _presetDsp = config.PresetDsp;
        _presetDspUsage = config.PresetDspUsage;
        _presetSecret = config.PresetSecret;
        _presetTopSecret = config.PresetTopSecret;
        _presetSovSecret = config.PresetSovSecret;
        _presetSpacedSecret = config.PresetSpacedSecret;
        _presetDou = config.PresetDou;
        _presetMemorandum = config.PresetMemorandum;
        _presetGrif = config.PresetGrif;
        _selectedTabIndex = Math.Clamp(config.Ui.LastSelectedTab, 0, 1);

        SearchRoots.Clear();
        foreach (var path in config.ContentSearchRoots.Count > 0 ? config.ContentSearchRoots : config.SelectedRoots)
            SearchRoots.Add(path);

        CustomKeywords.Clear();
        foreach (var keyword in config.CustomKeywords)
            CustomKeywords.Add(keyword);

        CustomExtensions.Clear();
        foreach (var extension in config.CustomExtensions)
            CustomExtensions.Add(extension);

        var indexRoots = config.FileIndexRoots
            .Where(static x => !string.IsNullOrWhiteSpace(x))
            .Select(static x => Path.GetFullPath(x.Trim()))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        FileSearch.LoadRootsFromConfig(indexRoots);

        UpdateContentFilters();
        OnPropertyChanged(string.Empty);
    }

    /// <summary>Сохранить настройки (для моста WebView и внешних вызовов).</summary>
    public void SaveConfigurationSnapshot() => SaveConfig();

    private void SaveConfig()
    {
        var config = new AppConfig
        {
            SearchPdf = SearchPdf,
            SearchWord = SearchWord,
            SearchExcel = SearchExcel,
            SearchAsd = false,
            SearchArchives = SearchArchives,
            SearchDst = false,
            SearchCer = false,
            PresetDsp = PresetDsp,
            PresetDspUsage = PresetDspUsage,
            PresetSecret = PresetSecret,
            PresetTopSecret = PresetTopSecret,
            PresetSovSecret = PresetSovSecret,
            PresetSpacedSecret = PresetSpacedSecret,
            PresetDou = PresetDou,
            PresetMemorandum = PresetMemorandum,
            PresetGrif = PresetGrif,
            SelectedRoots = SearchRoots.ToList(),
            ContentSearchRoots = SearchRoots.ToList(),
            FileIndexRoots = FileSearch.GetRootsSnapshot(),
            CustomKeywords = CustomKeywords.ToList(),
            CustomExtensions = CustomExtensions.ToList(),
            Ui = new UiConfig
            {
                AutoOpenResultsTab = true,
                LastSelectedTab = Math.Clamp(SelectedTabIndex, 0, 1)
            },
            Indexing = new IndexingConfig { IncludeHidden = false }
        };

        _configService.Save(config);
    }

    private void RenumberContentFiles()
    {
        for (var i = 0; i < ContentSearchFiles.Count; i++)
            ContentSearchFiles[i].Index = i + 1;
    }

    private void UpdateContentFilters(string? extension = null)
    {
        var all = ContentSearchFiles.Select(static x => x.Extension)
            .Concat(CustomExtensions)
            .Where(static x => !string.IsNullOrWhiteSpace(x))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(static x => x, StringComparer.OrdinalIgnoreCase)
            .ToList();

        AvailableContentExtensionFilters.Clear();
        AvailableContentExtensionFilters.Add("Все");
        foreach (var item in all)
            AvailableContentExtensionFilters.Add(item);

        if (!AvailableContentExtensionFilters.Any(x => string.Equals(x, SelectedContentExtensionFilter, StringComparison.OrdinalIgnoreCase)))
            SelectedContentExtensionFilter = "Все";
    }

    private bool SetAndPersist(ref bool field, bool value)
    {
        var changed = SetProperty(ref field, value);
        if (changed)
            SaveConfig();
        return changed;
    }

    private void ApplyContentResultFilter()
    {
        ContentSearchText = (ContentFilterDraft ?? string.Empty).Trim();
    }

    /// <summary>Только из UI-потока: <see cref="FlowDocument"/> нельзя создавать в пуле потоков.</summary>
    private static FlowDocument BuildPreviewFlowDocument(PreviewResult result, FoundFileEntry file)
    {
        if (!string.IsNullOrWhiteSpace(result.Error))
            return new FlowDocument(new Paragraph(new Run(result.Error)));
        if (!string.IsNullOrWhiteSpace(result.RawText))
            return DocumentTextExtractor.BuildHighlightedDocument(result.RawText, file.KeywordsMatched, out _);
        return new FlowDocument(new Paragraph(new Run("(пустой документ)")));
    }

    private static int GetPreviewDebounce(string extension)
    {
        if (string.Equals(extension, ".doc", StringComparison.OrdinalIgnoreCase))
            return 180;
        if (string.Equals(extension, ".pdf", StringComparison.OrdinalIgnoreCase))
            return 120;
        return 80;
    }

    private static string ResolvePhysicalPath(string path)
    {
        var separatorIndex = path.IndexOf("::", StringComparison.Ordinal);
        return separatorIndex >= 0 ? path[..separatorIndex] : path;
    }

    private void OpenPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return;

        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            StatusText = $"Не удалось открыть: {ex.Message}";
        }
    }

    private void OpenFolderPath(string? folderPath)
    {
        if (string.IsNullOrWhiteSpace(folderPath))
            return;

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"\"{folderPath}\"",
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            StatusText = $"Не удалось открыть папку: {ex.Message}";
        }
    }

    private void OpenFileInExplorer(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            return;

        try
        {
            if (Directory.Exists(filePath))
            {
                OpenFolderPath(filePath);
                return;
            }

            var full = Path.GetFullPath(filePath);
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"/select,\"{full}\"",
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            StatusText = $"Не удалось открыть папку с файлом: {ex.Message}";
        }
    }

    private static AppConfig ToAppConfig(SearchOptionsSnapshot snapshot)
    {
        return new AppConfig
        {
            SearchPdf = snapshot.SearchPdf,
            SearchWord = snapshot.SearchWord,
            SearchExcel = snapshot.SearchExcel,
            SearchAsd = snapshot.SearchAsd,
            SearchArchives = snapshot.CheckArchives,
            SearchDst = false,
            SearchCer = false,
            PresetDsp = snapshot.PresetDsp,
            PresetDspUsage = snapshot.PresetDspUsage,
            PresetSecret = snapshot.PresetSecret,
            PresetTopSecret = snapshot.PresetTopSecret,
            PresetSovSecret = snapshot.PresetSovSecret,
            PresetSpacedSecret = snapshot.PresetSpacedSecret,
            PresetDou = snapshot.PresetDou,
            PresetMemorandum = snapshot.PresetMemorandum,
            PresetGrif = snapshot.PresetGrif,
            SelectedRoots = snapshot.RootPaths.ToList(),
            ContentSearchRoots = snapshot.RootPaths.ToList(),
            FileIndexRoots = snapshot.RootPaths.ToList(),
            CustomKeywords = snapshot.CustomKeywords.ToList(),
            CustomExtensions = snapshot.CustomExtensions.ToList(),
            Ui = new UiConfig()
        };
    }
}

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
