using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Threading;
using SecretSearch.Services;
using SecretSearch.Services.Backup;
using SecretSearch.Services.Config;
using SecretSearch.Services.Delete;
using SecretSearch.Services.Processing;
using SecretSearch.Services.Search;
using SecretSearch.ViewModels;

namespace SecretSearch;

public partial class App : Application
{
    static App()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

        // До OnStartup: ловим фоновые/ранние необработанные исключения.
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledExceptionStatic;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskExceptionStatic;
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnDispatcherUnhandledException;

        var configService = new ConfigService();
        var config = configService.Load();
        var backupService = new BackupService();
        var documentSearchService = new DocumentSearchService();
        var previewService = new DocumentPreviewService(config.Timeouts.PreviewMs);
        var searchCoordinator = new SearchCoordinator(
            documentSearchService,
            backupService,
            config.Timeouts.BackupIntervalFiles,
            config.Timeouts.FileReadMs);
        var fileDeletionService = new FileDeletionService(backupService);
        var mainViewModel = new MainViewModel(
            configService,
            searchCoordinator,
            previewService,
            fileDeletionService);

        var window = new MainWindow
        {
            DataContext = mainViewModel
        };

        MainWindow = window;
        window.Show();
    }

    public static string GetDataDirectory() => AppPaths.GetDataDirectory();

    public static string GetCrashLogPath() => AppPaths.GetCrashLogPath();

    private static void AppendCrashLog(string source, object? payload)
    {
        try
        {
            var path = AppPaths.GetCrashLogPath();

            var sb = new StringBuilder();
            sb.AppendLine("====================================================");
            sb.AppendLine(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff"));
            sb.AppendLine(source);
            sb.AppendLine(payload?.ToString() ?? "(null)");
            sb.AppendLine();

            var bytes = Encoding.UTF8.GetBytes(sb.ToString());
            using var fs = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read);
            fs.Write(bytes);
            fs.Flush(true);
        }
        catch
        {
            // ignore
        }
    }

    private static void ShowCrashMessage(Exception ex)
    {
        try
        {
            MessageBox.Show(
                "Произошла ошибка, из-за которой приложение могло закрыться.\n\n" +
                $"Сообщение: {ex.Message}\n\n" +
                $"Лог: {GetCrashLogPath()}",
                "Ошибка",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        catch
        {
            // ignore
        }
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        // Сначала помечаем обработанным — иначе WPF по умолчанию завершит приложение.
        e.Handled = true;
        try
        {
            AppendCrashLog("DispatcherUnhandledException", e.Exception);
            ShowCrashMessage(e.Exception);
        }
        catch
        {
            // ignore
        }
    }

    private static void OnDomainUnhandledExceptionStatic(object? sender, UnhandledExceptionEventArgs e)
    {
        var payload = e.ExceptionObject?.ToString() ?? "(unknown)";
        AppendCrashLog($"UnhandledException (IsTerminating={e.IsTerminating})", payload);

        if (e.ExceptionObject is Exception ex && e.IsTerminating)
        {
            try
            {
                MessageBox.Show(
                    "Критическая ошибка, приложение будет закрыто.\n\n" +
                    $"{ex.Message}\n\n" +
                    $"Лог: {GetCrashLogPath()}",
                    "Критическая ошибка",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
            catch
            {
                // ignore
            }
        }
    }

    private static void OnUnobservedTaskExceptionStatic(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        AppendCrashLog("UnobservedTaskException", e.Exception);
        e.SetObserved();
    }
}
