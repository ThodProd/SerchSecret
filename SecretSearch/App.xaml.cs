using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Threading;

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
    }

    /// <summary>Папка Data рядом с программой (рядом с exe при publish).</summary>
    private static string GetDataDirectory()
    {
        var baseDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var dir = Path.Combine(baseDir, "Data");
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

    public static string GetCrashLogPath() => Path.Combine(GetDataDirectory(), "crash.log");

    private static void AppendCrashLog(string source, object? payload)
    {
        try
        {
            var dir = GetDataDirectory();
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, "crash.log");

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
        AppendCrashLog("DispatcherUnhandledException", e.Exception);
        ShowCrashMessage(e.Exception);
        e.Handled = true;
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
