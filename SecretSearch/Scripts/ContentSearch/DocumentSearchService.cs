using System.Collections.Concurrent;
using System.IO;
using System.IO.Compression;
using SecretSearch.Models;
using SharpCompress.Archives;

namespace SecretSearch.Services;

public sealed class SearchOptions
{
    public bool SearchPdf { get; set; } = true;
    public bool SearchWord { get; set; } = true;
    public bool SearchExcel { get; set; } = true;
    public bool SearchAsd { get; set; }
    public bool CheckArchives { get; set; } = true;
    public bool SearchDst { get; set; }
    public bool SearchCer { get; set; }

    public bool PresetDsp { get; set; }
    public bool PresetDspUsage { get; set; }
    public bool PresetSecret { get; set; } = true;
    public bool PresetTopSecret { get; set; }
    public bool PresetSovSecret { get; set; }
    public bool PresetSpacedSecret { get; set; }
    public bool PresetDou { get; set; } = true;
    public bool PresetMemorandum { get; set; } = true;
    public bool PresetGrif { get; set; } = true;

    public List<string> CustomKeywords { get; } = new();
    public List<string> CustomExtensions { get; } = new();
    public List<string> RootPaths { get; } = new();

    public const string TextDsp = "ДСП";
    public const string TextDspUsage = "Для служебного пользования";
    public const string TextSecret = "Секретно";
    public const string TextTopSecret = "Совершенно секретно";
    public const string TextSovSecret = "Сов. секренто";
    public const string TextSpaced = "С Е К Р Е Т Н О";
    public const string TextDou = "доу";
    public const string TextMemorandum = "Меморандум";
    public const string TextGrif = "Гриф";

    public List<string> GetActiveKeywords()
    {
        var list = new List<string>();

        if (PresetDsp) list.Add(TextDsp);
        if (PresetDspUsage) list.Add(TextDspUsage);
        if (PresetSecret) list.Add(TextSecret);
        if (PresetTopSecret) list.Add(TextTopSecret);
        if (PresetSovSecret) list.Add(TextSovSecret);
        if (PresetSpacedSecret) list.Add(TextSpaced);
        if (PresetDou) list.Add(TextDou);
        if (PresetMemorandum) list.Add(TextMemorandum);
        if (PresetGrif) list.Add(TextGrif);

        foreach (var item in CustomKeywords)
        {
            var value = item?.Trim();
            if (!string.IsNullOrWhiteSpace(value))
                list.Add(value);
        }

        return list
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}

public sealed class SearchRunContext
{
    private string? _skipRequestedPath;

    public int FileReadTimeoutMs { get; set; } = 5000;

    public void RequestSkip(string? filePath)
    {
        if (!string.IsNullOrWhiteSpace(filePath))
            _skipRequestedPath = filePath;
    }

    public bool ShouldSkip(string filePath)
    {
        var requested = _skipRequestedPath;
        if (string.IsNullOrWhiteSpace(requested))
            return false;

        if (!string.Equals(requested, filePath, StringComparison.OrdinalIgnoreCase))
            return false;

        _skipRequestedPath = null;
        return true;
    }
}

public sealed class DocumentSearchService
{
    private sealed class ScanWorkItem
    {
        public required string RootPath { get; init; }
        public required string FilePath { get; init; }
    }

    private static readonly HashSet<string> PdfExt = new(StringComparer.OrdinalIgnoreCase) { ".pdf" };
    private static readonly HashSet<string> WordExt = new(StringComparer.OrdinalIgnoreCase) { ".doc", ".docx" };
    private static readonly HashSet<string> ExcelExt = new(StringComparer.OrdinalIgnoreCase) { ".xls", ".xlsx" };
    private static readonly HashSet<string> ArchiveExt = new(StringComparer.OrdinalIgnoreCase) { ".zip", ".rar" };
    private static readonly HashSet<string> DstExt = new(StringComparer.OrdinalIgnoreCase) { ".dst" };
    private static readonly HashSet<string> CerExt = new(StringComparer.OrdinalIgnoreCase) { ".cer" };
    private const long ArchiveEntryMaxBytes = 220L * 1024 * 1024;

    public async Task RunSearchAsync(
        SearchOptions options,
        ScanCheckpoint? checkpoint,
        SearchRunContext context,
        IProgress<SearchDiscoveredItem> onDiscovered,
        IProgress<SearchProcessedItem> onProcessed,
        IProgress<SearchProgressUpdate> onProgress,
        CancellationToken cancellationToken)
    {
        var keywords = options.GetActiveKeywords();
        var roots = options.RootPaths
            .Where(static p => !string.IsNullOrWhiteSpace(p) && Directory.Exists(p))
            .Select(static p => Path.GetFullPath(p.Trim()))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (roots.Count == 0)
            return;

        var candidates = await CountCandidatesAsync(roots, options, checkpoint, onProgress, cancellationToken).ConfigureAwait(false);
        var totalCandidates = candidates.Count;

        onProgress.Report(new SearchProgressUpdate
        {
            Stage = SearchStage.Processing,
            TotalCount = totalCandidates,
            ProcessedCount = 0
        });

        var queue = new BlockingCollection<ScanWorkItem>(boundedCapacity: 8192);
        var processedCount = 0;
        // Диск/архивы — I/O; больше потоков, чем ядер, обычно ускоряет обход (в пределах разумного).
        var workerCount = Math.Clamp(Environment.ProcessorCount * 2, 4, 24);

        var producer = Task.Run(() =>
        {
            try
            {
                foreach (var candidate in candidates)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    queue.Add(new ScanWorkItem { RootPath = candidate.root, FilePath = candidate.path }, cancellationToken);
                    onDiscovered.Report(new SearchDiscoveredItem { Entry = CreateDiscoveredEntry(candidate.path) });
                }
            }
            finally
            {
                queue.CompleteAdding();
            }
        }, cancellationToken);

        var workers = Enumerable.Range(0, workerCount)
            .Select(_ => Task.Run(() =>
            {
                foreach (var item in queue.GetConsumingEnumerable(cancellationToken))
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    if (context.ShouldSkip(item.FilePath))
                    {
                        PublishProcessed(item.FilePath, FileProcessingState.Skipped, onProcessed);
                        var skippedCount = Interlocked.Increment(ref processedCount);
                        onProgress.Report(CreateProgress(SearchStage.Processing, skippedCount, totalCandidates, item.RootPath, item.FilePath, item.FilePath));
                        continue;
                    }

                    onProgress.Report(CreateProgress(SearchStage.Processing, Volatile.Read(ref processedCount), totalCandidates, item.RootPath, item.FilePath, item.FilePath));
                    PublishProcessed(item.FilePath, FileProcessingState.Processing, onProcessed);

                    var result = ProcessOneSafe(item.FilePath, options, keywords, context, cancellationToken);
                    onProcessed.Report(result);

                    var currentCount = Interlocked.Increment(ref processedCount);
                    onProgress.Report(CreateProgress(SearchStage.Processing, currentCount, totalCandidates, item.RootPath, item.FilePath, item.FilePath));
                }
            }, cancellationToken))
            .ToArray();

        await producer.ConfigureAwait(false);
        await Task.WhenAll(workers).ConfigureAwait(false);

        onProgress.Report(new SearchProgressUpdate
        {
            Stage = SearchStage.Completed,
            TotalCount = totalCandidates,
            ProcessedCount = processedCount
        });
    }

    private static async Task<List<(string root, string path)>> CountCandidatesAsync(
        IReadOnlyList<string> roots,
        SearchOptions options,
        ScanCheckpoint? checkpoint,
        IProgress<SearchProgressUpdate> onProgress,
        CancellationToken cancellationToken)
    {
        return await Task.Run(() =>
        {
            var items = new List<(string root, string path)>();
            var count = 0;

            foreach (var candidate in EnumerateWorkItems(roots, options, checkpoint, cancellationToken))
            {
                items.Add(candidate);
                count++;

                if ((count & 0x3F) == 0)
                {
                    onProgress.Report(new SearchProgressUpdate
                    {
                        Stage = SearchStage.Enumerating,
                        ProcessedCount = count,
                        TotalCount = count,
                        CurrentRootPath = candidate.root,
                        CurrentFilePath = candidate.path,
                        LastEnqueuedFilePath = candidate.path
                    });
                }
            }

            return items;
        }, cancellationToken).ConfigureAwait(false);
    }

    private static SearchProgressUpdate CreateProgress(
        SearchStage stage,
        int processedCount,
        int totalCount,
        string? rootPath,
        string? currentPath,
        string? lastEnqueued)
    {
        return new SearchProgressUpdate
        {
            Stage = stage,
            ProcessedCount = processedCount,
            TotalCount = totalCount,
            CurrentRootPath = rootPath,
            CurrentFilePath = currentPath,
            LastEnqueuedFilePath = lastEnqueued
        };
    }

    private static void PublishProcessed(
        string filePath,
        FileProcessingState state,
        IProgress<SearchProcessedItem> onProcessed,
        string? error = null)
    {
        onProcessed.Report(new SearchProcessedItem
        {
            FilePath = filePath,
            State = state,
            Error = error
        });
    }

    /// <summary>Выполняется уже на воркере пула — без лишнего Task.Run.</summary>
    private static SearchProcessedItem ProcessOneSafe(
        string filePath,
        SearchOptions options,
        List<string> keywords,
        SearchRunContext context,
        CancellationToken cancellationToken)
    {
        try
        {
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            linkedCts.CancelAfter(Math.Max(1000, context.FileReadTimeoutMs));
            return ProcessOne(filePath, options, keywords, linkedCts.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new SearchProcessedItem
            {
                FilePath = filePath,
                State = FileProcessingState.Timeout,
                Error = "Таймаут чтения файла."
            };
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new SearchProcessedItem
            {
                FilePath = filePath,
                State = FileProcessingState.Error,
                Error = ex.Message
            };
        }
    }

    private static SearchProcessedItem ProcessOne(
        string filePath,
        SearchOptions options,
        List<string> keywords,
        CancellationToken cancellationToken)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            var ext = Path.GetExtension(filePath);

            if (options.CheckArchives && ArchiveExt.Contains(ext))
            {
                return ScanArchive(filePath, options, keywords, cancellationToken);
            }

            if (keywords.Count == 0)
            {
                return new SearchProcessedItem
                {
                    FilePath = filePath,
                    State = FileProcessingState.NoMatch
                };
            }

            if (!DocumentTextExtractor.TryMatchKeywordsInFile(filePath, keywords, out var matched, out var topMatch, out var error))
            {
                return new SearchProcessedItem
                {
                    FilePath = filePath,
                    State = string.IsNullOrWhiteSpace(error) ? FileProcessingState.NoMatch : FileProcessingState.Error,
                    Error = error
                };
            }

            return new SearchProcessedItem
            {
                FilePath = filePath,
                State = matched.Count > 0 ? FileProcessingState.Match : FileProcessingState.NoMatch,
                WordsFound = string.Join("; ", matched.OrderBy(static x => x, StringComparer.OrdinalIgnoreCase)),
                KeywordsMatched = matched.OrderBy(static x => x, StringComparer.OrdinalIgnoreCase).ToList(),
                MatchInTopRegion = topMatch
            };
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new SearchProcessedItem
            {
                FilePath = filePath,
                State = FileProcessingState.Error,
                Error = ex.Message
            };
        }
    }

    private static SearchProcessedItem ScanArchive(
        string archivePath,
        SearchOptions options,
        List<string> keywords,
        CancellationToken cancellationToken)
    {
        var summaryKeywords = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var scannedEntries = 0;
        var matchedEntries = 0;

        try
        {
            if (Path.GetExtension(archivePath).Equals(".zip", StringComparison.OrdinalIgnoreCase))
            {
                TryScanZipWithSystemIo(archivePath, options, keywords, summaryKeywords, ref scannedEntries, ref matchedEntries, cancellationToken);
            }
            else
            {
                ScanArchiveWithSharpCompress(archivePath, options, keywords, summaryKeywords, ref scannedEntries, ref matchedEntries, cancellationToken);
            }

            var keywordText = summaryKeywords.Count > 0
                ? string.Join("; ", summaryKeywords.OrderBy(static x => x, StringComparer.OrdinalIgnoreCase))
                : "";
            var archiveInfo = $"[архив: проверено {scannedEntries}, совпадений в файлах {matchedEntries}]";

            return new SearchProcessedItem
            {
                FilePath = archivePath,
                State = summaryKeywords.Count > 0 ? FileProcessingState.Match : FileProcessingState.NoMatch,
                WordsFound = summaryKeywords.Count > 0
                    ? $"{archiveInfo} {keywordText}".Trim()
                    : archiveInfo,
                KeywordsMatched = summaryKeywords.OrderBy(static x => x, StringComparer.OrdinalIgnoreCase).ToList()
            };
        }
        catch (Exception ex)
        {
            if (IsArchiveAccessErrorIgnore(ex))
            {
                return new SearchProcessedItem
                {
                    FilePath = archivePath,
                    State = FileProcessingState.NoMatch
                };
            }

            return new SearchProcessedItem
            {
                FilePath = archivePath,
                State = FileProcessingState.Error,
                Error = ex.Message
            };
        }
        finally
        {
            // no temp files for archive scanning
        }
    }

    private static void TryScanZipWithSystemIo(
        string archivePath,
        SearchOptions options,
        List<string> keywords,
        HashSet<string> summaryKeywords,
        ref int scannedEntries,
        ref int matchedEntries,
        CancellationToken cancellationToken)
    {
        using var fs = new FileStream(archivePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 65536, FileOptions.SequentialScan);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Read, leaveOpen: false);

        foreach (var entry in zip.Entries)
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (string.IsNullOrWhiteSpace(entry.FullName) || string.IsNullOrWhiteSpace(entry.Name))
                    continue;

                var innerExt = Path.GetExtension(entry.FullName);
                long size = 0;
                try { size = entry.Length; } catch { }

                if (ArchiveExt.Contains(innerExt))
                    continue;

                if (keywords.Count == 0 || !LooksLikeDocCandidate(innerExt, options))
                    continue;

                if (size > ArchiveEntryMaxBytes)
                    continue;

                scannedEntries++;

                using var entryStream = entry.Open();
                using var ms = new MemoryStream();
                entryStream.CopyTo(ms);
                if (DocumentTextExtractor.TryMatchKeywordsInBytes(entry.FullName, ms.ToArray(), keywords, out var matched, out _, out _))
                {
                    matchedEntries++;
                    foreach (var keyword in matched)
                        summaryKeywords.Add(keyword);
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                // ignore broken archive entry
            }
        }
    }

    private static void ScanArchiveWithSharpCompress(
        string archivePath,
        SearchOptions options,
        List<string> keywords,
        HashSet<string> summaryKeywords,
        ref int scannedEntries,
        ref int matchedEntries,
        CancellationToken cancellationToken)
    {
        using var fs = new FileStream(archivePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 65536, FileOptions.SequentialScan);
        using var archive = ArchiveFactory.OpenArchive(fs);

        foreach (var entry in archive.Entries)
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (entry.IsDirectory)
                    continue;

                var innerKey = entry.Key ?? "";
                var innerExt = Path.GetExtension(innerKey);
                var size = entry.Size;

                if (ArchiveExt.Contains(innerExt))
                    continue;

                if (keywords.Count == 0 || !LooksLikeDocCandidate(innerExt, options))
                    continue;

                if (size > ArchiveEntryMaxBytes)
                    continue;

                scannedEntries++;

                using var entryStream = entry.OpenEntryStream();
                using var ms = new MemoryStream();
                entryStream.CopyTo(ms);
                if (DocumentTextExtractor.TryMatchKeywordsInBytes(innerKey, ms.ToArray(), keywords, out var matched, out _, out _))
                {
                    matchedEntries++;
                    foreach (var keyword in matched)
                        summaryKeywords.Add(keyword);
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                // ignore broken archive entry
            }
        }
    }

    /// <summary>Метаданные файла для строки результата (без чтения содержимого).</summary>
    public static FoundFileEntry CreateShellEntry(string path) => CreateDiscoveredEntry(path);

    private static FoundFileEntry CreateDiscoveredEntry(string path)
    {
        var fileInfo = new FileInfo(path);

        return new FoundFileEntry
        {
            FilePath = path,
            FileName = fileInfo.Name,
            Extension = fileInfo.Extension,
            SizeBytes = fileInfo.Exists ? fileInfo.Length : 0,
            LastModifiedUtc = TryGetLastModified(path),
            WordsFound = "",
            KeywordsMatched = new List<string>(),
            ProcessingState = FileProcessingState.Pending
        };
    }

    private static IEnumerable<(string root, string path)> EnumerateWorkItems(
        IReadOnlyList<string> roots,
        SearchOptions options,
        ScanCheckpoint? checkpoint,
        CancellationToken cancellationToken)
    {
        var skipRootUntil = checkpoint?.LastRootPath;
        var skipRoot = !string.IsNullOrWhiteSpace(skipRootUntil);
        var skipPathUntil = checkpoint?.LastEnqueuedFilePath;
        var skipPath = !string.IsNullOrWhiteSpace(skipPathUntil);

        foreach (var root in roots)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (skipRoot)
            {
                if (!string.Equals(root, skipRootUntil, StringComparison.OrdinalIgnoreCase))
                    continue;

                skipRoot = false;
            }

            foreach (var path in EnumerateFiles(root, cancellationToken))
            {
                cancellationToken.ThrowIfCancellationRequested();

                var ext = Path.GetExtension(path);
                if (!IsScanCandidate(path, ext, options))
                    continue;

                if (skipPath)
                {
                    if (string.Equals(path, skipPathUntil, StringComparison.OrdinalIgnoreCase))
                    {
                        skipPath = false;
                        continue;
                    }

                    continue;
                }

                yield return (root, path);
            }
        }
    }

    private static IEnumerable<string> EnumerateFiles(string root, CancellationToken cancellationToken)
    {
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            MatchCasing = MatchCasing.CaseInsensitive,
            AttributesToSkip = 0
        };

        IEnumerable<string> files;
        try
        {
            files = Directory.EnumerateFiles(root, "*", options);
        }
        catch
        {
            yield break;
        }

        foreach (var file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (IsExcludedPath(file))
                continue;

            yield return file;
        }
    }

    private static bool IsScanCandidate(string path, string ext, SearchOptions options)
    {
        return LooksLikeArchiveCandidate(ext, options)
               || LooksLikeDocCandidate(ext, options);
    }

    private static bool LooksLikeArchiveCandidate(string ext, SearchOptions options)
        => options.CheckArchives && ArchiveExt.Contains(ext);

    private static bool LooksLikeDocCandidate(string ext, SearchOptions options)
    {
        if (PdfExt.Contains(ext)) return options.SearchPdf;
        if (ExcelExt.Contains(ext)) return options.SearchExcel;
        if (WordExt.Contains(ext)) return options.SearchWord;

        foreach (var raw in options.CustomExtensions)
        {
            var c = raw?.Trim();
            if (string.IsNullOrWhiteSpace(c))
                continue;
            if (!c.StartsWith('.'))
                c = "." + c;
            if (string.Equals(ext, c, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    private static bool IsExcludedPath(string path)
    {
        return path.Contains("$Recycle.Bin", StringComparison.OrdinalIgnoreCase)
               || path.Contains("System Volume Information", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsArchiveAccessErrorIgnore(Exception ex)
    {
        var text = ex.ToString();
        return text.Contains("password", StringComparison.OrdinalIgnoreCase)
               || text.Contains("encrypted", StringComparison.OrdinalIgnoreCase)
               || text.Contains("crypt", StringComparison.OrdinalIgnoreCase);
    }

    private static DateTime? TryGetLastModified(string filePath)
    {
        try
        {
            return File.GetLastWriteTimeUtc(filePath);
        }
        catch
        {
            return null;
        }
    }
}
