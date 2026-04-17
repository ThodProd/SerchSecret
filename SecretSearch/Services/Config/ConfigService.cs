using System.IO;
using System.Text.Json;
using SecretSearch.Models;

namespace SecretSearch.Services.Config;

public sealed class ConfigService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public string GetConfigPath() => SecretSearch.AppPaths.GetConfigFilePath();

    public AppConfig Load()
    {
        var path = GetConfigPath();

        try
        {
            if (!File.Exists(path))
            {
                var created = AppConfig.CreateDefault();
                Save(created);
                return created;
            }

            var json = File.ReadAllText(path);
            var config = JsonSerializer.Deserialize<AppConfig>(json, JsonOptions) ?? AppConfig.CreateDefault();
            Normalize(config);
            Save(config);
            return config;
        }
        catch
        {
            var config = AppConfig.CreateDefault();
            Save(config);
            return config;
        }
    }

    public void Save(AppConfig config)
    {
        try
        {
            Normalize(config);
            var path = GetConfigPath();
            var tempPath = path + ".tmp";
            var json = JsonSerializer.Serialize(config, JsonOptions);
            File.WriteAllText(tempPath, json);
            File.Copy(tempPath, path, true);
            File.Delete(tempPath);
        }
        catch
        {
            // Конфиг не должен ломать работу приложения.
        }
    }

    private static void Normalize(AppConfig config)
    {
        config.SelectedRoots = config.SelectedRoots
            .Where(static x => !string.IsNullOrWhiteSpace(x))
            .Select(static x => x.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (config.ContentSearchRoots.Count == 0)
            config.ContentSearchRoots = config.SelectedRoots.ToList();

        if (config.FileIndexRoots.Count == 0)
        {
            if (config.SelectedRoots.Any(x => string.Equals(x, @"C:\", StringComparison.OrdinalIgnoreCase)))
                config.FileIndexRoots = new List<string> { @"C:\" };
            else
                config.FileIndexRoots = config.SelectedRoots.Take(1).ToList();
        }

        config.ContentSearchRoots = config.ContentSearchRoots
            .Where(static x => !string.IsNullOrWhiteSpace(x))
            .Select(static x => x.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        config.FileIndexRoots = config.FileIndexRoots
            .Where(static x => !string.IsNullOrWhiteSpace(x))
            .Select(static x => x.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        config.CustomKeywords = config.CustomKeywords
            .Where(static x => !string.IsNullOrWhiteSpace(x))
            .Select(static x => x.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        config.CustomExtensions = config.CustomExtensions
            .Select(NormalizeExtension)
            .Where(static x => !string.IsNullOrWhiteSpace(x))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        config.Ui ??= new UiConfig();
        config.Timeouts ??= new TimeoutConfig();
        config.Indexing ??= new IndexingConfig();
    }

    public static string NormalizeExtension(string? extension)
    {
        if (string.IsNullOrWhiteSpace(extension))
            return "";

        var value = extension.Trim();
        if (!value.StartsWith('.'))
            value = "." + value;

        return value.ToLowerInvariant();
    }
}
