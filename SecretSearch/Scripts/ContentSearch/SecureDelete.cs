using System.IO;
using System.Security.Cryptography;

namespace SecretSearch.Services;

/// <summary>Удаление файла с перезаписью содержимого (снижает шанс восстановления).</summary>
public static class SecureDelete
{
    /// <summary>
    /// Безопасно удаляет файл: перезаписывает случайными байтами <paramref name="passes"/> раз,
    /// переименовывает во временное имя и удаляет.
    /// </summary>
    public static void DeleteFile(string path, int passes = 3)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("Invalid path", nameof(path));

        if (!File.Exists(path))
            return;

        var attr = File.GetAttributes(path);

        if ((attr & FileAttributes.Directory) == FileAttributes.Directory)
            throw new InvalidOperationException("Path is a directory, not a file");

        // Снимаем readonly
        if ((attr & FileAttributes.ReadOnly) == FileAttributes.ReadOnly)
        {
            try
            {
                File.SetAttributes(path, attr & ~FileAttributes.ReadOnly);
            }
            catch (Exception ex)
            {
                throw new IOException($"Не удалось снять атрибут ReadOnly с файла: {ex.Message}", ex);
            }
        }

        var fileInfo = new FileInfo(path);
        long length = 0;
        try
        {
            length = fileInfo.Length;
        }
        catch
        {
            // Если не можем получить длину — попробуем всё равно удалить
        }

        // Перезаписываем содержимое
        if (length > 0)
        {
            try
            {
                using var fs = OpenWithRetry(path);
                byte[] buffer = new byte[81920]; // 80 KB буфер
                using var rng = RandomNumberGenerator.Create();

                for (int pass = 0; pass < passes; pass++)
                {
                    fs.Position = 0;
                    long remaining = length;

                    while (remaining > 0)
                    {
                        int writeSize = (int)Math.Min(buffer.Length, remaining);
                        rng.GetBytes(buffer, 0, writeSize);
                        fs.Write(buffer, 0, writeSize);
                        remaining -= writeSize;
                    }

                    fs.Flush(true);
                }

                // Финально затираем нулями для надёжности
                fs.Position = 0;
                Array.Clear(buffer, 0, buffer.Length);
                {
                    long remaining = length;
                    while (remaining > 0)
                    {
                        int writeSize = (int)Math.Min(buffer.Length, remaining);
                        fs.Write(buffer, 0, writeSize);
                        remaining -= writeSize;
                    }
                    fs.Flush(true);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Если не смогли перезаписать — просто удалим файл как есть
                // (лучше удалить без перезаписи, чем оставить)
                TryDeleteRaw(path);
                return;
            }
        }

        // Переименовываем перед удалением (снижает шанс восстановления по имени)
        string? renamedPath = null;
        try
        {
            var directory = Path.GetDirectoryName(path);
            if (directory != null)
            {
                var tempName = Path.Combine(directory, Path.GetRandomFileName());
                File.Move(path, tempName);
                renamedPath = tempName;
            }
        }
        catch
        {
            // Переименование не обязательно — удалим оригинал
        }

        TryDeleteRaw(renamedPath ?? path);
    }

    private static void TryDeleteRaw(string path)
    {
        for (var attempt = 1; attempt <= 5; attempt++)
        {
            try
            {
                if (File.Exists(path))
                    File.Delete(path);
                return;
            }
            catch (IOException) when (attempt < 5)
            {
                Thread.Sleep(150 * attempt);
            }
            catch (UnauthorizedAccessException) when (attempt < 5)
            {
                try { File.SetAttributes(path, FileAttributes.Normal); } catch { /* ignore */ }
                Thread.Sleep(150 * attempt);
            }
        }

        // Последняя попытка — пусть бросит исключение наружу
        File.Delete(path);
    }

    private static FileStream OpenWithRetry(string path, int maxAttempts = 5)
    {
        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            try
            {
                return new FileStream(
                    path,
                    FileMode.Open,
                    FileAccess.Write,
                    FileShare.None,
                    4096,
                    FileOptions.WriteThrough);
            }
            catch (IOException) when (attempt < maxAttempts)
            {
                Thread.Sleep(200 * attempt);
            }
        }

        return new FileStream(
            path,
            FileMode.Open,
            FileAccess.Write,
            FileShare.None,
            4096,
            FileOptions.WriteThrough);
    }
}
