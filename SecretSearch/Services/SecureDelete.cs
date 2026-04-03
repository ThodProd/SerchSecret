using System.IO;
using System.Security.Cryptography;

namespace SecretSearch.Services;

/// <summary>Удаление файла с перезаписью содержимого (снижает шанс восстановления).</summary>
public static class SecureDelete
{
    public static void DeleteFile(string path, int passes = 3)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("Invalid path");

        if (!File.Exists(path))
            return;

        var attr = File.GetAttributes(path);
        if ((attr & FileAttributes.Directory) == FileAttributes.Directory)
            throw new InvalidOperationException("Path is a directory, not a file");

        if ((attr & FileAttributes.ReadOnly) == FileAttributes.ReadOnly)
            File.SetAttributes(path, attr & ~FileAttributes.ReadOnly);

        var fileInfo = new FileInfo(path);
        long length = fileInfo.Length;

        using (var fs = new FileStream(
                   path,
                   FileMode.Open,
                   FileAccess.Write,
                   FileShare.None,
                   4096,
                   FileOptions.WriteThrough))
        {
            byte[] buffer = new byte[8192];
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
        }

        try
        {
            string directory = Path.GetDirectoryName(path)!;
            string tempName = Path.Combine(directory, Path.GetRandomFileName());

            File.Move(path, tempName);
            path = tempName;
        }
        catch
        {
            // если не получилось — просто удалим как есть
        }

        File.Delete(path);
    }
}
