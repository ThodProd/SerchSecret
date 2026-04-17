using System.IO;

namespace SecretSearch.Models;

public sealed class AppConfig
{
    public bool SearchPdf { get; set; } = true;
    public bool SearchWord { get; set; } = true;
    public bool SearchExcel { get; set; } = true;
    public bool SearchArchives { get; set; } = true;
    public bool SearchDst { get; set; }
    public bool SearchCer { get; set; }
    public bool SearchAsd { get; set; }

    public bool PresetDsp { get; set; }
    public bool PresetDspUsage { get; set; }
    public bool PresetSecret { get; set; } = true;
    public bool PresetTopSecret { get; set; }
    public bool PresetSovSecret { get; set; }
    public bool PresetSpacedSecret { get; set; }
    public bool PresetDou { get; set; } = true;
    public bool PresetMemorandum { get; set; } = true;
    public bool PresetGrif { get; set; } = true;

    public List<string> SelectedRoots { get; set; } = new();
    public List<string> ContentSearchRoots { get; set; } = new();
    public List<string> FileIndexRoots { get; set; } = new();
    public List<string> CustomKeywords { get; set; } = new();
    public List<string> CustomExtensions { get; set; } = new();

    public UiConfig Ui { get; set; } = new();
    public TimeoutConfig Timeouts { get; set; } = new();
    public IndexingConfig Indexing { get; set; } = new();

    public static AppConfig CreateDefault()
    {
        var config = new AppConfig();

        foreach (var drive in new[] { @"C:\", @"D:\", @"E:\", @"F:\" })
        {
            if (Directory.Exists(drive))
            {
                config.SelectedRoots.Add(drive);
                config.ContentSearchRoots.Add(drive);
            }
        }

        if (Directory.Exists(@"C:\"))
            config.FileIndexRoots.Add(@"C:\");
        else if (config.ContentSearchRoots.Count > 0)
            config.FileIndexRoots.Add(config.ContentSearchRoots[0]);

        return config;
    }
}

public sealed class UiConfig
{
    public bool AutoOpenResultsTab { get; set; } = true;
    public int LastSelectedTab { get; set; } = 0;
}

public sealed class TimeoutConfig
{
    public int FileOpenMs { get; set; } = 3000;
    public int FileReadMs { get; set; } = 5000;
    public int PreviewMs { get; set; } = 12000;
    public int BackupIntervalFiles { get; set; } = 25;
    public int PreviewDebounceMs { get; set; } = 130;
}

public sealed class IndexingConfig
{
    public bool IncludeHidden { get; set; }
    public int MaxHeavyFolders { get; set; } = 150;
    public int MaxHeavyFiles { get; set; } = 300;
    public DateTime? LastIndexedAtUtc { get; set; }
}
