using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;
using SecretSearch.ViewModels.Base;

namespace SecretSearch.ViewModels;

public sealed class SimpleSearchViewModel : ObservableObject, IDisposable
{
    private List<FileItem> _allItems = new(131072);
    private readonly List<FileItem> _filteredItems = new(131072);

    private readonly FileIndexSearchEngine _searchEngine = new();
    private readonly NtfsReader _ntfsReader = new();

    private readonly RelayCommand _pickPathCommand;
    private readonly RelayCommand _removeRootCommand;
    private readonly AsyncRelayCommand _loadNtfsDataCommand;

    private readonly DispatcherTimer _searchDebounceTimer;

    private CancellationTokenSource? _searchCts;
    private CancellationTokenSource? _loadCts;

    private string _searchText = "";
    private int _visibleResultsCount;
    private bool _isBusy;
    private FileItem? _selectedResult;
    private int _filterRevision;

    // Сортировка по умолчанию
    private FileItemSortColumn _sortColumn = FileItemSortColumn.Name;
    private bool _sortDescending = false;

    public SimpleSearchViewModel()
    {
        Roots = new ObservableCollection<FileIndexRootItem>();
        ResultsView = new ListCollectionView(_filteredItems);

        // Настраиваем представление
        ResultsView.CustomSort = new FileItemComparer(_sortColumn, _sortDescending);
        ResultsView.Refresh();

        _pickPathCommand = new RelayCommand(PickPath);
        _removeRootCommand = new RelayCommand(RemoveRoot);
        _loadNtfsDataCommand = new AsyncRelayCommand(LoadNtfsDataAsync, () => !IsBusy);

        _searchDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
        _searchDebounceTimer.Tick += (_, _) =>
        {
            _searchDebounceTimer.Stop();
            _ = ApplyFilterAsync();
        };

        LoadSystemDrives();
    }

    public ObservableCollection<FileIndexRootItem> Roots { get; }
    public ListCollectionView ResultsView { get; }

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value))
                RestartDebouncedFilter();
        }
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
                _loadNtfsDataCommand.RaiseCanExecuteChanged();
        }
    }

    public int VisibleResultsCount
    {
        get => _visibleResultsCount;
        private set => SetProperty(ref _visibleResultsCount, value);
    }

    public FileItem? SelectedResult
    {
        get => _selectedResult;
        set => SetProperty(ref _selectedResult, value);
    }

    public ICommand PickPathCommand => _pickPathCommand;
    public ICommand RemoveRootCommand => _removeRootCommand;
    public ICommand LoadNtfsDataCommand => _loadNtfsDataCommand;

    /// <summary>Текущие отфильтрованные строки индекса (для WebView).</summary>
    public IEnumerable<FileItem> EnumerateResultItems()
    {
        foreach (var item in ResultsView)
        {
            if (item is FileItem f)
                yield return f;
        }
    }

    public void LoadRootsFromConfig(IEnumerable<string> paths)
    {
        LoadSystemDrives();

        var normalized = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in paths)
        {
            if (string.IsNullOrWhiteSpace(path))
                continue;
            normalized.Add(NormalizePath(path));
        }

        foreach (var root in Roots)
            root.IsChecked = normalized.Contains(root.FullPath);

        foreach (var path in normalized)
        {
            if (Roots.Any(r => string.Equals(r.FullPath, path, StringComparison.OrdinalIgnoreCase)))
                continue;

            Roots.Add(FileIndexRootItem.CreateCustom(path));
        }
    }

    public List<string> GetRootsSnapshot()
    {
        var result = new List<string>(Roots.Count);
        foreach (var root in Roots)
        {
            if (!root.IsChecked)
                continue;

            result.Add(root.FullPath);
        }

        return result;
    }

    public void OpenFile(FileItem? file)
    {
        if (file == null || string.IsNullOrWhiteSpace(file.Path))
            return;

        try
        {
            Process.Start(new ProcessStartInfo(file.Path) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Не удалось открыть файл: {ex.Message}", "Индексный поиск", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    public void OpenFolder(FileItem? file)
    {
        if (file == null || string.IsNullOrWhiteSpace(file.Path))
            return;

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"/select,\"{file.Path}\"",
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Не удалось открыть директорию: {ex.Message}", "Индексный поиск", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    public void DeleteResultFile(FileItem? file)
    {
        if (file == null)
            return;

        if (MessageBox.Show($"Удалить файл?\n{file.Path}",
                "Индексный поиск",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question) != MessageBoxResult.Yes)
        {
            return;
        }

        try
        {
            if (File.Exists(file.Path))
                File.Delete(file.Path);

            _allItems.Remove(file);
            _filteredItems.Remove(file);
            RefreshView();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Не удалось удалить файл: {ex.Message}", "Индексный поиск", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    public void RemoveRootItem(FileIndexRootItem? root)
    {
        if (root == null || !root.IsCustom)
            return;

        Roots.Remove(root);
    }

    // ====================== ЗАГРУЗКА ИНДЕКСА ======================

    public void SetResults(List<FileItem> items)
{
    _allItems = items ?? new List<FileItem>(0);

    _filteredItems.Clear();
    if (items != null)
        _filteredItems.AddRange(items);

    Application.Current?.Dispatcher.Invoke(() =>
    {
        ResultsView.Refresh();
        VisibleResultsCount = _filteredItems.Count;
    });
}

    private async Task LoadNtfsDataAsync()
    {
        var selectedRoots = GetCheckedRootsSnapshot();
        if (selectedRoots.Count == 0)
        {
            MessageBox.Show("Выберите хотя бы один диск или папку для индексации.", 
                "Индексный поиск", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var drives = GetCheckedNtfsDrives(selectedRoots);
        if (drives.Count == 0)
        {
            MessageBox.Show("Для индексации поддерживаются только локальные NTFS-диски (например C:\\).", 
                "Индексный поиск", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        IsBusy = true;
        _loadCts?.Cancel();
        _loadCts = new CancellationTokenSource();
        var token = _loadCts.Token;

        try
        {
            var items = await Task.Run(() =>
            {
                var collected = new List<FileItem>(200_000);

                foreach (var drive in drives)
                {
                    token.ThrowIfCancellationRequested();
                    _ntfsReader.AppendFilesFromDrive(drive, collected, maxFiles: 0, token);
                }

                return collected;
            }, token).ConfigureAwait(false);

            var filteredByRoots = FilterBySelectedRoots(items, selectedRoots);
            SetResults(filteredByRoots);
        }
        catch (OperationCanceledException)
        {
            // Нормальное поведение при отмене
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Ошибка при чтении MFT:\n{ex.Message}", 
                "Индексный поиск", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            IsBusy = false;
        }
    }

    // ====================== ФИЛЬТРАЦИЯ ======================

    private void RestartDebouncedFilter()
    {
        _searchDebounceTimer.Stop();
        _searchDebounceTimer.Start();
    }

    private void RunFilterAsync() => _ = ApplyFilterAsync();

    private async Task ApplyFilterAsync()
    {
        var currentRevision = Interlocked.Increment(ref _filterRevision);
        _searchCts?.Cancel();
        _searchCts = new CancellationTokenSource();
        var token = _searchCts.Token;

        List<FileItem> filtered;

        try
        {
            filtered = await Task.Run(() =>
                _searchEngine.Filter(_allItems, _searchText, token), token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (token.IsCancellationRequested || currentRevision != _filterRevision)
            return;

        _filteredItems.Clear();
        _filteredItems.AddRange(filtered);

        await Application.Current.Dispatcher.InvokeAsync(() =>
        {
            ResultsView.Refresh();
            VisibleResultsCount = _filteredItems.Count;
        });
    }

    private void RefreshView()
    {
        ResultsView.Refresh();
        VisibleResultsCount = _filteredItems.Count;
    }

    // ====================== ВСПОМОГАТЕЛЬНЫЕ МЕТОДЫ ======================

    private List<string> GetCheckedRootsSnapshot()
    {
        return Roots.Where(r => r.IsChecked)
                    .Select(r => NormalizePath(r.FullPath))
                    .ToList();
    }

    private List<string> GetCheckedNtfsDrives(IReadOnlyList<string> selectedRoots)
    {
        var drives = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var root in selectedRoots)
        {
            if (root.Length >= 2 && root[1] == ':')
                drives.Add(root.Substring(0, 2).ToUpperInvariant());
        }

        return drives.ToList();
    }

    private static List<FileItem> FilterBySelectedRoots(List<FileItem> items, IReadOnlyList<string> selectedRoots)
    {
        if (selectedRoots.Count == 0 || selectedRoots.Any(r => r.Length == 3 && (r[2] == '\\' || r[2] == '/')))
            return items; // если выбран корень диска — показываем всё

        var result = new List<FileItem>(items.Count);

        foreach (var item in items)
        {
            var normalizedPath = NormalizePath(item.Path);
            if (selectedRoots.Any(root => normalizedPath.StartsWith(root, StringComparison.OrdinalIgnoreCase)))
                result.Add(item);
        }

        return result;
    }

    private void LoadSystemDrives()
    {
        var previouslyChecked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var customItems = new List<FileIndexRootItem>();

        foreach (var item in Roots)
        {
            if (item.IsChecked)
                previouslyChecked.Add(item.FullPath);

            if (item.IsCustom)
                customItems.Add(item);
        }

        Roots.Clear();

        var drives = DriveInfo.GetDrives();
        Array.Sort(drives, static (a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));

        foreach (var drive in drives)
        {
            if (!drive.IsReady)
                continue;

            var path = NormalizePath(drive.RootDirectory.FullName);
            Roots.Add(new FileIndexRootItem(path, path, previouslyChecked.Contains(path), isCustom: false));
        }

        foreach (var custom in customItems)
        {
            if (Roots.Any(x => string.Equals(x.FullPath, custom.FullPath, StringComparison.OrdinalIgnoreCase)))
                continue;

            custom.IsChecked = previouslyChecked.Contains(custom.FullPath);
            Roots.Add(custom);
        }
    }

    private void PickPath()
    {
        var dialog = new OpenFolderDialog { Title = "Добавить директорию в источники" };
        if (dialog.ShowDialog() != true || string.IsNullOrWhiteSpace(dialog.FolderName))
            return;

        var normalized = NormalizePath(dialog.FolderName);

        if (Roots.Any(r => string.Equals(r.FullPath, normalized, StringComparison.OrdinalIgnoreCase)))
        {
            var existing = Roots.First(r => string.Equals(r.FullPath, normalized, StringComparison.OrdinalIgnoreCase));
            existing.IsChecked = true;
        }
        else
        {
            Roots.Add(FileIndexRootItem.CreateCustom(normalized));
        }
    }

    private void RemoveRoot(object? parameter)
    {
        if (parameter is FileIndexRootItem root && root.IsCustom)
            Roots.Remove(root);
    }

    private static string NormalizePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return string.Empty;
        var full = Path.GetFullPath(path.Trim());
        return full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
    }

    public void CancelIndexing()
    {
        _searchCts?.Cancel();
        _loadCts?.Cancel();
    }

    public void Dispose()
    {
        _searchCts?.Cancel();
        _loadCts?.Cancel();
        _searchDebounceTimer.Stop();
    }
}

public sealed class FileIndexRootItem : ObservableObject
{
    private bool _isChecked;

    public FileIndexRootItem(string displayName, string fullPath, bool isChecked, bool isCustom)
    {
        DisplayName = displayName;
        FullPath = fullPath;
        _isChecked = isChecked;
        IsCustom = isCustom;
    }

    public string DisplayName { get; }
    public string FullPath { get; }
    public bool IsCustom { get; }

    public bool IsChecked
    {
        get => _isChecked;
        set => SetProperty(ref _isChecked, value);
    }

    public static FileIndexRootItem CreateCustom(string path)
    {
        var normalized = Path.GetFullPath(path.Trim());
        var display = Path.GetFileName(normalized.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (string.IsNullOrWhiteSpace(display))
            display = normalized;

        var fullPath = normalized.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return new FileIndexRootItem(display, fullPath, isChecked: true, isCustom: true);
    }
}