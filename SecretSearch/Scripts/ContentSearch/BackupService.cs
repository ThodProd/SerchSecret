using System.IO;
using SecretSearch.Models;

namespace SecretSearch.Services.Backup;

public sealed class BackupService
{
    public void SaveSession(
        string sessionId,
        SearchOptionsSnapshot options,
        ScanCheckpoint? checkpoint,
        IEnumerable<FoundFileEntry> files,
        SearchStage stage,
        bool completed,
        string? lastProcessedFile = null,
        string? lastError = null)
    {
        try
        {
            var session = new BackupSession
            {
                SessionId = string.IsNullOrWhiteSpace(sessionId) ? Guid.NewGuid().ToString("N") : sessionId,
                SavedAt = DateTime.UtcNow,
                Completed = completed,
                Stage = stage,
                LastProcessedFile = lastProcessedFile,
                LastError = lastError,
                Options = options,
                Checkpoint = checkpoint,
                Hits = files
                    .Where(CanKeepFileInBackup)
                    .Select(CloneEntry)
                    .ToList()
            };

            BackupStorage.SaveBackup(session, isInterrupted: !completed, filePrefix: "scan");
        }
        catch
        {
            // Бэкап не должен ронять приложение.
        }
    }

    public List<string> ListBackups() => BackupStorage.ListBackups();

    public void DeleteBackup(string backupPath)
    {
        try
        {
            BackupStorage.DeleteBackup(backupPath);
        }
        catch
        {
            // ignore
        }
    }

    public BackupSession LoadBackup(string backupPath)
    {
        var session = BackupStorage.LoadBackup(backupPath);
        session.Hits = session.Hits
            .Where(CanKeepFileInBackup)
            .Select(CloneEntry)
            .ToList();
        return session;
    }

    public static FoundFileEntry CloneEntry(FoundFileEntry source)
    {
        return new FoundFileEntry
        {
            Index = source.Index,
            FilePath = source.FilePath,
            FileName = source.FileName,
            Extension = source.Extension,
            SizeBytes = source.SizeBytes,
            WordsFound = source.WordsFound,
            MatchInTopRegion = source.MatchInTopRegion,
            KeywordsMatched = source.KeywordsMatched.ToList(),
            IsInArchive = source.IsInArchive,
            IsArchiveSummary = source.IsArchiveSummary,
            ArchivePath = source.ArchivePath,
            InnerPath = source.InnerPath,
            PreviewText = source.PreviewText,
            LastModifiedUtc = source.LastModifiedUtc,
            ProcessingState = source.ProcessingState,
            LastError = source.LastError
        };
    }

    private static bool CanKeepFileInBackup(FoundFileEntry entry)
    {
        try
        {
            if (entry.IsInArchive)
                return !string.IsNullOrWhiteSpace(entry.ArchivePath) && File.Exists(entry.ArchivePath);

            if (entry.IsArchiveSummary)
                return File.Exists(entry.FilePath);

            return File.Exists(entry.FilePath);
        }
        catch
        {
            return false;
        }
    }
}
