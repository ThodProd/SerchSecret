using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Input;

namespace SecretSearch
{
    /// <summary>
    /// Каталог рядом с exe и подпапка <c>Data</c> для конфигурации, бэкапов и логов.
    /// Для single-file publish <see cref="Environment.ProcessPath"/> указывает на реальный exe, а не на временную распаковку.
    /// </summary>
    public static class AppPaths
    {
        public static string GetExeDirectory()
        {
            try
            {
                var p = Environment.ProcessPath;
                if (!string.IsNullOrWhiteSpace(p))
                {
                    var dir = Path.GetDirectoryName(p);
                    if (!string.IsNullOrWhiteSpace(dir))
                        return NormalizeDir(dir);
                }
            }
            catch
            {
                // ignore
            }

            return NormalizeDir(AppContext.BaseDirectory);
        }

        private static string NormalizeDir(string path) =>
            path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        /// <summary>Папка <c>Data</c> рядом с исполняемым файлом.</summary>
        public static string GetDataDirectory()
        {
            var dir = Path.Combine(GetExeDirectory(), "Data");
            try
            {
                Directory.CreateDirectory(dir);
            }
            catch
            {
                // ignore
            }

            return dir;
        }

        /// <summary>Логи приложения: <c>Data/Logs</c>.</summary>
        public static string GetLogsDirectory()
        {
            var dir = Path.Combine(GetDataDirectory(), "Logs");
            try
            {
                Directory.CreateDirectory(dir);
            }
            catch
            {
                // ignore
            }

            return dir;
        }

        /// <summary>Сессии сканирования: <c>Data/Backups</c>.</summary>
        public static string GetBackupsDirectory()
        {
            var dir = Path.Combine(GetDataDirectory(), "Backups");
            try
            {
                Directory.CreateDirectory(dir);
            }
            catch
            {
                // ignore
            }

            return dir;
        }

        public static string GetConfigFilePath() => Path.Combine(GetDataDirectory(), "config.json");

        public static string GetCrashLogPath()
        {
            var logsDir = GetLogsDirectory();
            var newPath = Path.Combine(logsDir, "crash.log");
            try
            {
                var legacy = Path.Combine(GetDataDirectory(), "crash.log");
                if (File.Exists(legacy) && !File.Exists(newPath))
                    File.Move(legacy, newPath);
            }
            catch
            {
                // ignore
            }

            return newPath;
        }
    }
}

namespace SecretSearch.Services
{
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
}

namespace SecretSearch.ViewModels.Base
{
    public abstract class ObservableObject : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;

        protected bool SetProperty<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
        {
            if (EqualityComparer<T>.Default.Equals(field, value))
                return false;

            field = value;
            OnPropertyChanged(propertyName);
            return true;
        }

        protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }

    public sealed class RelayCommand : ICommand
    {
        private readonly Action<object?> _execute;
        private readonly Predicate<object?>? _canExecute;

        public RelayCommand(Action execute, Func<bool>? canExecute = null)
            : this(_ => execute(), canExecute == null ? null : _ => canExecute())
        {
        }

        public RelayCommand(Action<object?> execute, Predicate<object?>? canExecute = null)
        {
            _execute = execute;
            _canExecute = canExecute;
        }

        public event EventHandler? CanExecuteChanged;

        public bool CanExecute(object? parameter) => _canExecute?.Invoke(parameter) ?? true;

        public void Execute(object? parameter) => _execute(parameter);

        public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
    }

    public sealed class AsyncRelayCommand : ICommand
    {
        private readonly Func<object?, Task> _execute;
        private readonly Predicate<object?>? _canExecute;
        private bool _isRunning;

        public AsyncRelayCommand(Func<Task> execute, Func<bool>? canExecute = null)
            : this(_ => execute(), canExecute == null ? null : _ => canExecute())
        {
        }

        public AsyncRelayCommand(Func<object?, Task> execute, Predicate<object?>? canExecute = null)
        {
            _execute = execute;
            _canExecute = canExecute;
        }

        public event EventHandler? CanExecuteChanged;

        public bool CanExecute(object? parameter)
            => !_isRunning && (_canExecute?.Invoke(parameter) ?? true);

        public async void Execute(object? parameter)
        {
            if (!CanExecute(parameter))
                return;

            _isRunning = true;
            RaiseCanExecuteChanged();

            try
            {
                await _execute(parameter);
            }
            finally
            {
                _isRunning = false;
                RaiseCanExecuteChanged();
            }
        }

        public void RaiseCanExecuteChanged()
        {
            var handler = CanExecuteChanged;
            if (handler == null)
                return;

            var d = Application.Current?.Dispatcher;
            if (d != null && !d.CheckAccess())
                d.BeginInvoke(() => handler(this, EventArgs.Empty));
            else
                handler(this, EventArgs.Empty);
        }
    }
}

namespace SecretSearch.Models
{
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

    public sealed class AppConfig
    {
        public bool SearchPdf { get; set; } = true;
        public bool SearchWord { get; set; } = true;
        public bool SearchExcel { get; set; } = true;
        public bool SearchArchives { get; set; } = true;
        public bool SearchDst { get; set; }
        public bool SearchCer { get; set; }
        public bool SearchAsd { get; set; }

        public bool PresetDsp { get; set; }
        public bool PresetDspUsage { get; set; }
        public bool PresetSecret { get; set; } = true;
        public bool PresetTopSecret { get; set; }
        public bool PresetSovSecret { get; set; }
        public bool PresetSpacedSecret { get; set; }
        public bool PresetDou { get; set; } = true;
        public bool PresetMemorandum { get; set; } = true;
        public bool PresetGrif { get; set; } = true;

        public List<string> SelectedRoots { get; set; } = new();
        public List<string> ContentSearchRoots { get; set; } = new();
        public List<string> FileIndexRoots { get; set; } = new();
        public List<string> CustomKeywords { get; set; } = new();
        public List<string> CustomExtensions { get; set; } = new();

        public UiConfig Ui { get; set; } = new();
        public TimeoutConfig Timeouts { get; set; } = new();
        public IndexingConfig Indexing { get; set; } = new();

        public static AppConfig CreateDefault()
        {
            var config = new AppConfig();

            foreach (var drive in new[] { @"C:\", @"D:\", @"E:\", @"F:\" })
            {
                if (Directory.Exists(drive))
                {
                    config.SelectedRoots.Add(drive);
                    config.ContentSearchRoots.Add(drive);
                }
            }

            if (Directory.Exists(@"C:\"))
                config.FileIndexRoots.Add(@"C:\");
            else if (config.ContentSearchRoots.Count > 0)
                config.FileIndexRoots.Add(config.ContentSearchRoots[0]);

            return config;
        }
    }

    public sealed class UiConfig
    {
        public bool AutoOpenResultsTab { get; set; } = true;
        public int LastSelectedTab { get; set; } = 0;
    }

    public sealed class TimeoutConfig
    {
        public int FileOpenMs { get; set; } = 3000;
        public int FileReadMs { get; set; } = 5000;
        public int PreviewMs { get; set; } = 12000;
        public int BackupIntervalFiles { get; set; } = 25;
        public int PreviewDebounceMs { get; set; } = 130;
    }

    public sealed class IndexingConfig
    {
        public bool IncludeHidden { get; set; }
        public int MaxHeavyFolders { get; set; } = 150;
        public int MaxHeavyFiles { get; set; } = 300;
        public DateTime? LastIndexedAtUtc { get; set; }
    }

    public sealed class ScanCheckpoint
    {
        public string? LastRootPath { get; set; }
        public string? LastEnqueuedFilePath { get; set; }
        public long ProducedCount { get; set; }
        public string? LastProcessedFilePath { get; set; }
        public DateTime SavedAt { get; set; } = DateTime.UtcNow;
    }

    public sealed class SearchOptionsSnapshot
    {
        public bool SearchPdf { get; set; }
        public bool SearchWord { get; set; }
        public bool SearchExcel { get; set; }

        public bool CheckArchives { get; set; }
        public bool SearchDst { get; set; }
        public bool SearchCer { get; set; }
        public bool SearchAsd { get; set; }

        public bool PresetDsp { get; set; }
        public bool PresetDspUsage { get; set; }
        public bool PresetSecret { get; set; }
        public bool PresetTopSecret { get; set; }
        public bool PresetSovSecret { get; set; }
        public bool PresetSpacedSecret { get; set; }
        public bool PresetDou { get; set; }
        public bool PresetMemorandum { get; set; }
        public bool PresetGrif { get; set; }

        public List<string> CustomKeywords { get; set; } = new();
        public List<string> CustomExtensions { get; set; } = new();
        public List<string> RootPaths { get; set; } = new();
    }

    public sealed class BackupSession
    {
        public string SessionId { get; set; } = Guid.NewGuid().ToString("N");
        public DateTime SavedAt { get; set; } = DateTime.UtcNow;

        // true = сканирование закончилось штатно
        public bool Completed { get; set; }
        public SearchStage Stage { get; set; }
        public string? LastProcessedFile { get; set; }
        public string? LastError { get; set; }

        public SearchOptionsSnapshot Options { get; set; } = new();
        public ScanCheckpoint? Checkpoint { get; set; }

        public List<FoundFileEntry> Hits { get; set; } = new();
    }

    public enum BackupStatusUi
    {
        Completed,
        Interrupted
    }
}
