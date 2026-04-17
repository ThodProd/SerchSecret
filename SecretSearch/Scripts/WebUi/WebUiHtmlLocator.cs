using System.IO;
using System.Reflection;

namespace SecretSearch.WebUi;

/// <summary>
/// Поиск или извлечение single-file UI: сначала рядом с exe, затем из встроенного ресурса в %LocalAppData%.
/// </summary>
public static class WebUiHtmlLocator
{
    /// <summary>Имя встроенного ресурса (совпадает с LogicalName в csproj).</summary>
    public const string EmbeddedResourceName = "SecretSearch.WebUiAssets.index.html";

    /// <summary>Путь к index.html для Navigate(), либо null.</summary>
    public static string? ResolveIndexHtmlPath()
    {
        var besideExe = Path.Combine(AppContext.BaseDirectory, "wwwroot", "index.html");
        if (File.Exists(besideExe))
            return besideExe;

        var extracted = TryExtractEmbeddedToAppData();
        if (!string.IsNullOrEmpty(extracted))
            return extracted;

        var besideExeRetry = TryExtractEmbeddedBesideExe();
        return string.IsNullOrEmpty(besideExeRetry) ? null : besideExeRetry;
    }

    private static string? TryExtractEmbeddedToAppData()
    {
        var dest = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SecretSearch",
            "wwwroot",
            "index.html");

        return WriteEmbeddedIfNeeded(dest) ? dest : null;
    }

    private static string? TryExtractEmbeddedBesideExe()
    {
        var dest = Path.Combine(AppContext.BaseDirectory, "wwwroot", "index.html");
        return WriteEmbeddedIfNeeded(dest) ? dest : null;
    }

    private static bool WriteEmbeddedIfNeeded(string destPath)
    {
        try
        {
            var asm = Assembly.GetExecutingAssembly();
            using var stream = asm.GetManifestResourceStream(EmbeddedResourceName);
            if (stream == null)
                return false;

            using var ms = new MemoryStream();
            stream.CopyTo(ms);
            var bytes = ms.ToArray();

            var dir = Path.GetDirectoryName(destPath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            if (File.Exists(destPath))
            {
                try
                {
                    var existing = File.ReadAllBytes(destPath);
                    if (existing.Length == bytes.Length)
                    {
                        var same = true;
                        for (var i = 0; i < bytes.Length; i++)
                        {
                            if (existing[i] == bytes[i])
                                continue;
                            same = false;
                            break;
                        }

                        if (same)
                            return true;
                    }
                }
                catch
                {
                    // перезапишем
                }
            }

            File.WriteAllBytes(destPath, bytes);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
