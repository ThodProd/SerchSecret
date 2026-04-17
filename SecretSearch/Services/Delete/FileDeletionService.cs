using System.IO;
using System.Collections.ObjectModel;
using SecretSearch.Models;
using SecretSearch.Services.Backup;

namespace SecretSearch.Services.Delete;

public enum FileDeleteMode
{
    ListOnly,
    Permanent,
    Secure
}

public sealed class DeleteBatchResult
{
    public List<string> Deleted { get; } = new();
    public List<string> Errors { get; } = new();
}

public sealed class FileDeletionService
{
    private readonly BackupService _backupService;

    public FileDeletionService(BackupService backupService)
    {
        _backupService = backupService;
    }

    public async Task<DeleteBatchResult> DeleteFilesAsync(
        IReadOnlyList<FoundFileEntry> files,
        FileDeleteMode mode,
        ObservableCollection<FoundFileEntry> currentFiles,
        SearchOptionsSnapshot snapshot,
        string sessionId,
        CancellationToken cancellationToken,
        Action<int, int, string>? onProgressChanged = null)
    {
        var result = new DeleteBatchResult();
        var uniqueFiles = files.DistinctBy(static x => x.FilePath, StringComparer.OrdinalIgnoreCase).ToList();
        var total = uniqueFiles.Count;
        var current = 0;

        foreach (var file in uniqueFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                onProgressChanged?.Invoke(current, total, $"Подготовка: {file.FileName}");

                if (!file.IsInArchive)
                {
                    switch (mode)
                    {
                        case FileDeleteMode.ListOnly:
                            break;

                        case FileDeleteMode.Permanent:
                            await DeletePhysicalFileAsync(file.FilePath, secure: false, cancellationToken).ConfigureAwait(false);
                            break;

                        case FileDeleteMode.Secure:
                            await DeletePhysicalFileAsync(file.FilePath, secure: true, cancellationToken).ConfigureAwait(false);
                            break;
                    }
                }

                result.Deleted.Add(file.FilePath);
                currentFiles.Remove(file);
                current++;
                onProgressChanged?.Invoke(current, total, $"Удалено: {file.FileName}");

                _backupService.SaveSession(
                    sessionId,
                    snapshot,
                    checkpoint: null,
                    currentFiles,
                    SearchStage.Deleting,
                    completed: false,
                    lastProcessedFile: file.FilePath);
            }
            catch (Exception ex)
            {
                result.Errors.Add($"{file.FileName}: {ex.Message}");
                current++;
                onProgressChanged?.Invoke(current, total, $"Ошибка: {file.FileName}");
            }
        }

        return result;
    }

    private static async Task DeletePhysicalFileAsync(string path, bool secure, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(path))
            return;

        await Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!File.Exists(path))
                return;

            if (secure)
                SecureDelete.DeleteFile(path, passes: 3);
            else
                File.Delete(path);
        }, cancellationToken).ConfigureAwait(false);
    }
}
