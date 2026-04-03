using System.IO;

namespace SecretSearch.Services;

public static class SecureDeleteHelper
{
    public static void OverwriteAndDelete(string path, int passes = 2)
    {
        var fi = new FileInfo(path);
        if (!fi.Exists)
            return;

        var len = fi.Length;
        if (len == 0)
        {
            File.Delete(path);
            return;
        }

        using var fs = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.None);
        var buffer = new byte[Math.Min(len, 1024 * 1024)];
        var rng = Random.Shared;
        for (var p = 0; p < passes; p++)
        {
            fs.Position = 0;
            var remaining = len;
            while (remaining > 0)
            {
                var n = (int)Math.Min(buffer.Length, remaining);
                rng.NextBytes(buffer.AsSpan(0, n));
                fs.Write(buffer, 0, n);
                remaining -= n;
            }
            fs.Flush(true);
        }

        fs.Close();
        File.Delete(path);
    }

    public static void SimpleDelete(string path)
    {
        if (File.Exists(path))
            File.Delete(path);
    }
}
