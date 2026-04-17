using System.IO;

namespace SecretSearch;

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
