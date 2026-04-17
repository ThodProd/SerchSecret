using System.Text.Json.Serialization;

namespace SecretSearch.Models;

public sealed class ScanCheckpoint
{
    public string? LastRootPath { get; set; }
    public string? LastEnqueuedFilePath { get; set; }
    public long ProducedCount { get; set; }
    public string? LastProcessedFilePath { get; set; }
    public DateTime SavedAt { get; set; } = DateTime.UtcNow;
}

public sealed class SearchOptionsSnapshot
{
    public bool SearchPdf { get; set; }
    public bool SearchWord { get; set; }
    public bool SearchExcel { get; set; }

    public bool CheckArchives { get; set; }
    public bool SearchDst { get; set; }
    public bool SearchCer { get; set; }
    public bool SearchAsd { get; set; }

    public bool PresetDsp { get; set; }
    public bool PresetDspUsage { get; set; }
    public bool PresetSecret { get; set; }
    public bool PresetTopSecret { get; set; }
    public bool PresetSovSecret { get; set; }
    public bool PresetSpacedSecret { get; set; }
    public bool PresetDou { get; set; }
    public bool PresetMemorandum { get; set; }
    public bool PresetGrif { get; set; }

    public List<string> CustomKeywords { get; set; } = new();
    public List<string> CustomExtensions { get; set; } = new();
    public List<string> RootPaths { get; set; } = new();
}

public sealed class BackupSession
{
    public string SessionId { get; set; } = Guid.NewGuid().ToString("N");
    public DateTime SavedAt { get; set; } = DateTime.UtcNow;

    // true = сканирование закончилось штатно
    public bool Completed { get; set; }
    public SearchStage Stage { get; set; }
    public string? LastProcessedFile { get; set; }
    public string? LastError { get; set; }

    public SearchOptionsSnapshot Options { get; set; } = new();
    public ScanCheckpoint? Checkpoint { get; set; }

    public List<FoundFileEntry> Hits { get; set; } = new();
}

public enum BackupStatusUi
{
    Completed,
    Interrupted
}

