using System.Text.Json;
using System.IO;
using SecretSearch.Models;

namespace SecretSearch.Services;

public static class BackupStorage
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public static string GetBackupsDir()
    {
        var baseDir = AppContext.BaseDirectory;
        var dir = Path.Combine(baseDir, "Data", "Backups");
        Directory.CreateDirectory(dir);
        return dir;
    }

    public static string SaveBackup(BackupSession session, bool isInterrupted, string? filePrefix = null)
    {
        var dir = GetBackupsDir();
        var prefix = filePrefix ?? "session";
        var status = isInterrupted ? "interrupted" : "completed";
        var file = Path.Combine(dir, $"{prefix}_{session.SessionId}_{status}_{session.SavedAt:yyyyMMdd_HHmmss}.json");

        var tmp = file + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(session, JsonOptions));
        File.Copy(tmp, file, overwrite: true);
        File.Delete(tmp);
        return file;
    }

    public static List<string> ListBackups()
    {
        var dir = GetBackupsDir();
        if (!Directory.Exists(dir))
            return new List<string>();

        return Directory.GetFiles(dir, "*.json", SearchOption.TopDirectoryOnly)
            .OrderByDescending(p => p, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static void DeleteBackup(string backupPath)
    {
        if (File.Exists(backupPath))
            File.Delete(backupPath);
    }

    public static BackupSession LoadBackup(string backupPath)
    {
        var text = File.ReadAllText(backupPath);
        var session = JsonSerializer.Deserialize<BackupSession>(text, JsonOptions);
        if (session == null)
            throw new InvalidOperationException("Бэкап поврежден или пуст.");
        return session;
    }
}

