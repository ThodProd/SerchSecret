using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using SecretSearch.Everything;
using SecretSearch.ViewModels.Base;

namespace SecretSearch.ViewModels;

public sealed class EverythingSearchViewModel : ObservableObject, IDisposable
{
    private const int MaxRowsInGrid = 500;
    private const int SearchTake = 200_000;

    private readonly EverythingSearchEngine _engine = new();
    private readonly EverythingFileIndexer _indexer = new();
    private readonly EverythingIndexWatcher _watcher = new();

    private CancellationTokenSource? _indexCts;
    private CancellationTokenSource? _searchCts;
    private CancellationTokenSource? _watcherRebuildCts;

    private string _statusText = "Выберите корни индекса и нажмите «Пересканировать».";
    private string _resultCountText = "";
    private string _sortHintText = "";
    private string _query = "";
    private string _newRoot = "";
    private string? _selectedRoot;
    private string _selectedExtFilterValue = "";
    private bool _showDirectories = true;
    private bool _isIndexing;
    private EverythingFileEntry? _selectedEntry;
    private string _sortCol = "FileName";
    private ListSortDirection _sortDir = ListSortDirection.Ascending;
    private bool _watcherSubscribed;

    public EverythingSearchViewModel()
    {
        Roots = new ObservableCollection<string>();
        Results = new ObservableCollection<EverythingFileEntry>();
        ExtFilterOptions = new ObservableCollection<ExtFilterOption>
        {
            new("Все типы", ""),
            new("PDF", ".pdf"),
            new("Word", ".docx,.doc"),
            new("Excel", ".xlsx,.xls"),
            new("Изображения", ".jpg,.jpeg,.png,.gif,.bmp,.webp"),
            new("Архивы", ".zip,.rar,.7z"),
            new("Программы", ".exe,.msi"),
            new("Код", ".cs,.py,.js,.ts,.html,.css,.cpp,.h,.xaml"),
        };

        RebuildCommand = new AsyncRelayCommand(RebuildAsync, () => !IsIndexing);
        OpenFileCommand = new RelayCommand(_ => OpenSelected(false), _ => SelectedEntry != null);
        OpenFolderCommand = new RelayCommand(_ => OpenSelected(true), _ => SelectedEntry != null);
        AddRootCommand = new RelayCommand(_ => AddRoot(), _ => !string.IsNullOrWhiteSpace(NewRoot) && Directory.Exists(NewRoot.Trim()));
        RemoveRootCommand = new RelayCommand(_ => RemoveRoot(), _ => !string.IsNullOrEmpty(SelectedRoot));
        SortCommand = new RelayCommand(p => Sort(p as string));
        CopyPathCommand = new RelayCommand(_ => CopyPath(), _ => SelectedEntry != null);
        UpdateSortHint();
    }

    public ObservableCollection<string> Roots { get; }
    public ObservableCollection<EverythingFileEntry> Results { get; }
    public ObservableCollection<ExtFilterOption> ExtFilterOptions { get; }

    public AsyncRelayCommand RebuildCommand { get; }
    public RelayCommand OpenFileCommand { get; }
    public RelayCommand OpenFolderCommand { get; }
    public RelayCommand AddRootCommand { get; }
    public RelayCommand RemoveRootCommand { get; }
    public RelayCommand SortCommand { get; }
    public RelayCommand CopyPathCommand { get; }

    public string StatusText
    {
        get => _statusText;
        set => SetProperty(ref _statusText, value);
    }

    public string ResultCountText
    {
        get => _resultCountText;
        set => SetProperty(ref _resultCountText, value);
    }

    public string SortHintText
    {
        get => _sortHintText;
        set => SetProperty(ref _sortHintText, value);
    }

    public string Query
    {
        get => _query;
        set
        {
            if (!SetProperty(ref _query, value))
                return;
            TriggerSearch();
        }
    }

    public string NewRoot
    {
        get => _newRoot;
        set
        {
            if (SetProperty(ref _newRoot, value))
                AddRootCommand.RaiseCanExecuteChanged();
        }
    }

    public string? SelectedRoot
    {
        get => _selectedRoot;
        set
        {
            if (!SetProperty(ref _selectedRoot, value))
                return;
            RemoveRootCommand.RaiseCanExecuteChanged();
        }
    }

    public string SelectedExtFilterValue
    {
        get => _selectedExtFilterValue;
        set
        {
            if (!SetProperty(ref _selectedExtFilterValue, value))
                return;
            TriggerSearch();
        }
    }

    public bool ShowDirectories
    {
        get => _showDirectories;
        set
        {
            if (!SetProperty(ref _showDirectories, value))
                return;
            TriggerSearch();
        }
    }

    public bool IsIndexing
    {
        get => _isIndexing;
        private set
        {
            if (SetProperty(ref _isIndexing, value))
                RebuildCommand.RaiseCanExecuteChanged();
        }
    }

    public EverythingFileEntry? SelectedEntry
    {
        get => _selectedEntry;
        set
        {
            if (SetProperty(ref _selectedEntry, value))
            {
                OpenFileCommand.RaiseCanExecuteChanged();
                OpenFolderCommand.RaiseCanExecuteChanged();
                CopyPathCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public int IndexedCount
    {
        get => _indexedCount;
        private set
        {
            if (SetProperty(ref _indexedCount, value))
                OnPropertyChanged(nameof(IndexedCountText));
        }
    }

    private int _indexedCount;

    public string IndexedCountText => IndexedCount > 0 ? $"В индексе: {IndexedCount:N0}" : "";

    public void LoadRootsFromConfig(IEnumerable<string> paths)
    {
        Roots.Clear();
        foreach (var p in paths.Where(static x => !string.IsNullOrWhiteSpace(x)))
        {
            try
            {
                var full = Path.GetFullPath(p.Trim());
                if (Directory.Exists(full) && !Roots.Contains(full, StringComparer.OrdinalIgnoreCase))
                    Roots.Add(full);
            }
            catch
            {
                // ignore
            }
        }

        if (Roots.Count == 0)
        {
            foreach (var d in DriveInfo.GetDrives().Where(static x => x.IsReady))
            {
                var r = d.RootDirectory.FullName;
                if (!Roots.Contains(r, StringComparer.OrdinalIgnoreCase))
                    Roots.Add(r);
            }
        }

        EnsureWatcherHook();

        // Обновить подпись «индекс пуст» / пустой список без ожидания debounce при смене корней.
        TriggerSearch();

        // До первого «Пересканировать» движок пуст — без автоиндекса пользователь не увидит ни одного файла.
        PostUi(() =>
        {
            if (IsIndexing || Roots.Count == 0 || _engine.TotalCount > 0)
                return;
            _ = SafeRebuildAsync();
        });
    }

    public List<string> GetRootsSnapshot() => Roots.ToList();

    private void EnsureWatcherHook()
    {
        if (_watcherSubscribed)
            return;
        _watcher.Changed += OnWatcherChanged;
        _watcherSubscribed = true;
    }

    private void OnWatcherChanged()
    {
        _watcherRebuildCts?.Cancel();
        _watcherRebuildCts = new CancellationTokenSource();
        var token = _watcherRebuildCts.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(900, token).ConfigureAwait(false);
                if (token.IsCancellationRequested)
                    return;
                PostUi(() =>
                {
                    if (IsIndexing)
                        return;
                    _ = SafeRebuildAsync();
                });
            }
            catch (OperationCanceledException)
            {
                // ignore
            }
        }, token);
    }

    private static void PostUi(Action action)
    {
        var d = Application.Current?.Dispatcher;
        if (d == null)
        {
            action();
            return;
        }

        if (d.CheckAccess())
            action();
        else
            d.BeginInvoke(action, DispatcherPriority.DataBind);
    }

    private async Task SafeRebuildAsync()
    {
        try
        {
            await RebuildAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex);
            PostUi(() => StatusText = $"Ошибка пересканирования: {ex.Message}");
        }
    }

    private async Task RebuildAsync()
    {
        _indexCts?.Cancel();
        _indexCts = new CancellationTokenSource();
        var ct = _indexCts.Token;

        IsIndexing = true;
        StatusText = "Индексирование...";
        IndexedCount = 0;

        _indexer.Progress += OnProgress;
        try
        {
            var roots = Roots.ToList();
            if (roots.Count == 0)
            {
                StatusText = "Добавьте хотя бы один диск или папку.";
                return;
            }

            // Не ConfigureAwait(false): иначе продолжение уходит с UI-потока и ломает команды/привязки WPF.
            var entries = await _indexer.BuildAsync(roots, ct).ConfigureAwait(true);
            _engine.Load(entries);
            IndexedCount = entries.Count;
            StatusText = $"Индекс готов: {entries.Count:N0} объектов";
            UpdateSortHint();

            _watcher.Watch(roots);
            EnsureWatcherHook();

            TriggerSearch();
        }
        catch (OperationCanceledException)
        {
            StatusText = "Индексирование отменено.";
        }
        catch (Exception ex)
        {
            StatusText = $"Ошибка: {ex.Message}";
        }
        finally
        {
            _indexer.Progress -= OnProgress;
            IsIndexing = false;
        }
    }

    private void OnProgress(int count, string path)
    {
        PostUi(() =>
        {
            IndexedCount = count;
            StatusText = $"Индексирую: {count:N0} | {Path.GetFileName(path)}";
        });
    }

    private void TriggerSearch()
    {
        _searchCts?.Cancel();
        _searchCts = new CancellationTokenSource();
        var cts = _searchCts;
        var ct = cts.Token;

        void StartWorker(SearchSnapshot snap)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(120, ct).ConfigureAwait(false);
                    if (ct.IsCancellationRequested)
                        return;

                    var extList = ParseExtFilter(snap.ExtRaw);
                    List<EverythingFileEntry> raw;
                    try
                    {
                        raw = _engine.Search(snap.Query, extList, snap.ShowDirectories, SearchTake, ct);
                    }
                    catch (OperationCanceledException)
                    {
                        return;
                    }

                    var sorted = ApplySort(raw);
                    var filteredCount = sorted.Count;
                    var shown = sorted.Take(MaxRowsInGrid).ToList();
                    var total = _engine.TotalCount;

                    PostUi(() =>
                    {
                        if (cts.IsCancellationRequested)
                            return;
                        Results.Clear();
                        foreach (var e in shown)
                            Results.Add(e);

                        if (filteredCount == 0)
                            ResultCountText = total == 0
                                ? "Индекс пуст — идёт или нужно «Пересканировать»"
                                : "Ничего не найдено";
                        else
                        {
                            ResultCountText = filteredCount > MaxRowsInGrid
                                ? $"Найдено: {filteredCount:N0} из {total:N0} (показано {MaxRowsInGrid:N0})"
                                : $"Найдено: {filteredCount:N0} из {total:N0}";
                        }
                    });
                }
                catch (OperationCanceledException)
                {
                    // ignore
                }
                catch (Exception ex)
                {
                    PostUi(() =>
                    {
                        if (!cts.IsCancellationRequested)
                            ResultCountText = $"Ошибка поиска: {ex.Message}";
                    });
                }
            }, ct);
        }

        var d = Application.Current?.Dispatcher;
        var snapUi = new SearchSnapshot(Query ?? "", SelectedExtFilterValue ?? "", ShowDirectories);
        if (d == null || d.CheckAccess())
        {
            StartWorker(snapUi);
            return;
        }

        d.BeginInvoke(
            DispatcherPriority.DataBind,
            () =>
            {
                if (cts.IsCancellationRequested)
                    return;
                StartWorker(new SearchSnapshot(Query ?? "", SelectedExtFilterValue ?? "", ShowDirectories));
            });
    }

    private readonly record struct SearchSnapshot(string Query, string ExtRaw, bool ShowDirectories);

    private List<EverythingFileEntry> ApplySort(List<EverythingFileEntry> list)
    {
        IEnumerable<EverythingFileEntry> seq = _sortCol switch
        {
            "FileName" => _sortDir == ListSortDirection.Ascending
                ? list.OrderBy(static x => x.IsDirectory ? 0 : 1).ThenBy(static x => x.FileName, StringComparer.OrdinalIgnoreCase)
                : list.OrderBy(static x => x.IsDirectory ? 0 : 1).ThenByDescending(static x => x.FileName, StringComparer.OrdinalIgnoreCase),
            "FolderPath" => _sortDir == ListSortDirection.Ascending
                ? list.OrderBy(static x => x.FolderPath, StringComparer.OrdinalIgnoreCase)
                : list.OrderByDescending(static x => x.FolderPath, StringComparer.OrdinalIgnoreCase),
            "SizeBytes" => _sortDir == ListSortDirection.Ascending
                ? list.OrderBy(static x => x.SizeBytes)
                : list.OrderByDescending(static x => x.SizeBytes),
            "ModifiedUtc" => _sortDir == ListSortDirection.Ascending
                ? list.OrderBy(static x => x.ModifiedUtc)
                : list.OrderByDescending(static x => x.ModifiedUtc),
            "TypeLabel" => _sortDir == ListSortDirection.Ascending
                ? list.OrderBy(static x => x.TypeLabel, StringComparer.OrdinalIgnoreCase)
                : list.OrderByDescending(static x => x.TypeLabel, StringComparer.OrdinalIgnoreCase),
            _ => list.OrderBy(static x => x.FilePath, StringComparer.OrdinalIgnoreCase)
        };

        return seq.ToList();
    }

    private static List<string> ParseExtFilter(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return new List<string>();

        return raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(static x =>
            {
                var t = x.Trim();
                if (t.Length == 0)
                    return "";
                return t.StartsWith('.') ? t.ToLowerInvariant() : "." + t.ToLowerInvariant();
            })
            .Where(static x => x.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public void Sort(string? col)
    {
        if (string.IsNullOrEmpty(col))
            return;
        if (_sortCol == col)
            _sortDir = _sortDir == ListSortDirection.Ascending
                ? ListSortDirection.Descending
                : ListSortDirection.Ascending;
        else
        {
            _sortCol = col;
            _sortDir = ListSortDirection.Ascending;
        }

        UpdateSortHint();
        TriggerSearch();
    }

    private void UpdateSortHint()
    {
        var name = _sortCol switch
        {
            "FileName" => "Имя",
            "FolderPath" => "Путь",
            "SizeBytes" => "Размер",
            "ModifiedUtc" => "Изменён",
            "TypeLabel" => "Тип",
            _ => _sortCol
        };
        SortHintText = $"{name}: {(_sortDir == ListSortDirection.Ascending ? "↑" : "↓")}";
    }

    public void OpenSelected(bool openFolder)
    {
        var e = SelectedEntry;
        if (e == null)
            return;
        try
        {
            var path = openFolder ? e.FolderPath : e.FilePath;
            if (string.IsNullOrEmpty(path))
                return;
            if (openFolder || e.IsDirectory)
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = $"\"{path}\"",
                    UseShellExecute = true
                });
            }
            else
            {
                Process.Start(new ProcessStartInfo(e.FilePath) { UseShellExecute = true });
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "Ошибка", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void CopyPath()
    {
        if (SelectedEntry == null)
            return;
        try
        {
            Clipboard.SetText(SelectedEntry.FilePath);
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "Буфер обмена", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void AddRoot()
    {
        var path = NewRoot.Trim();
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
            return;
        try
        {
            path = Path.GetFullPath(path);
        }
        catch
        {
            return;
        }

        if (!Roots.Contains(path, StringComparer.OrdinalIgnoreCase))
            Roots.Add(path);

        NewRoot = "";
        AddRootCommand.RaiseCanExecuteChanged();
    }

    private void RemoveRoot()
    {
        if (string.IsNullOrEmpty(SelectedRoot))
            return;
        Roots.Remove(SelectedRoot);
        SelectedRoot = null;
        RemoveRootCommand.RaiseCanExecuteChanged();
    }

    public void CancelIndexing() => _indexCts?.Cancel();

    public void Dispose()
    {
        _indexCts?.Cancel();
        _searchCts?.Cancel();
        _watcherRebuildCts?.Cancel();
        _indexer.Progress -= OnProgress;
        _watcher.Dispose();
    }

    public sealed class ExtFilterOption
    {
        public ExtFilterOption(string label, string value)
        {
            Label = label;
            Value = value;
        }

        public string Label { get; }
        public string Value { get; }
    }
}
