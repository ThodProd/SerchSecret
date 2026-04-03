using System.Collections.Concurrent;
using System.IO;
using System.IO.Compression;
using SecretSearch.Models;
using SharpCompress.Archives;
using SharpCompress.Common;

namespace SecretSearch.Services;

public sealed class SearchOptions
{
    public bool SearchPdf { get; set; } = true;
    public bool SearchWord { get; set; } = true;
    public bool SearchExcel { get; set; } = true;

    // Если включено — внутрь zip/rar будут распаковываться (в temp) и сканироваться документы.
    public bool CheckArchives { get; set; }

    // Просто выводить в список без поиска по словам.
    public bool SearchDst { get; set; }
    public bool SearchCer { get; set; }

    public bool PresetDsp { get; set; }
    public bool PresetDspUsage { get; set; }
    public bool PresetSecret { get; set; } = true;
    public bool PresetTopSecret { get; set; }
    public bool PresetSovSecret { get; set; }
    public bool PresetSpacedSecret { get; set; }

    public List<string> CustomKeywords { get; } = new();
    public List<string> RootPaths { get; } = new();

    public const string TextDsp = "ДСП";
    public const string TextDspUsage = "Для служебного пользования";
    public const string TextSecret = "Секретно";
    public const string TextTopSecret = "Совершенно секретно";
    public const string TextSovSecret = "Сов. секренто";
    public const string TextSpaced = "С Е К Р Е Т Н О";

    public List<string> GetActiveKeywords()
    {
        var k = new List<string>();
        if (PresetDsp) k.Add(TextDsp);
        if (PresetDspUsage) k.Add(TextDspUsage);
        if (PresetSecret) k.Add(TextSecret);
        if (PresetTopSecret) k.Add(TextTopSecret);
        if (PresetSovSecret) k.Add(TextSovSecret);
        if (PresetSpacedSecret) k.Add(TextSpaced);
        foreach (var c in CustomKeywords)
        {
            var t = c?.Trim();
            if (!string.IsNullOrEmpty(t))
                k.Add(t);
        }
        return k.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }
}

public static class DocumentSearchService
{
    private sealed class ScanWorkItem
    {
        public required string RootPath { get; init; }
        public required string FilePath { get; init; } // путь к внешнему файлу или архиву
    }

    private static readonly HashSet<string> PdfExt = new(StringComparer.OrdinalIgnoreCase) { ".pdf" };
    private static readonly HashSet<string> WordExt = new(StringComparer.OrdinalIgnoreCase)
    {
        ".doc", ".docx", ".docm", ".dotx", ".dotm", ".rtf"
    };
    private static readonly HashSet<string> ExcelExt = new(StringComparer.OrdinalIgnoreCase)
    {
        ".xls", ".xlsx", ".xlsm", ".xlsb", ".xltx", ".xltm", ".xlt"
    };

    private static readonly HashSet<string> ArchiveExt = new(StringComparer.OrdinalIgnoreCase)
    {
        ".zip", ".rar"
    };

    private static readonly HashSet<string> DstExt = new(StringComparer.OrdinalIgnoreCase) { ".dst" };
    private static readonly HashSet<string> CerExt = new(StringComparer.OrdinalIgnoreCase) { ".cer" };

    private const long ArchiveEntryMaxBytes = 220L * 1024 * 1024;

    private static bool IsHex40(string s)
    {
        if (s.Length != 40) return false;
        for (var i = 0; i < s.Length; i++)
        {
            var ch = s[i];
            var ok = (ch >= '0' && ch <= '9') ||
                     (ch >= 'a' && ch <= 'f') ||
                     (ch >= 'A' && ch <= 'F');
            if (!ok) return false;
        }
        return true;
    }

    private static bool LooksLikeCustomCer(string fullFileName)
    {
        var nameNoExt = Path.GetFileNameWithoutExtension(fullFileName);
        if (IsHex40(nameNoExt))
            return true;

        // Пример: "Спиркин Валерий Алексеевич.cer"
        if (fullFileName.IndexOf("Спиркин Валерий Алексеевич", StringComparison.OrdinalIgnoreCase) >= 0)
            return true;

        return false;
    }

    public sealed class ScanProgressInfo
    {
        /// <summary>Первый проход: только подсчёт кандидатов.</summary>
        public bool IsCountingPhase { get; set; }

        public long CountingProgress { get; set; }

        /// <summary>Всего файлов к обработке (после подсчёта).</summary>
        public long TotalCandidates { get; set; }

        public long ProducedCount { get; set; }
        public long ProcessedCount { get; set; }
        public string? CurrentRootPath { get; set; }
        public string? CurrentFilePath { get; set; }
        public string? LastEnqueuedFilePath { get; set; }
    }

    public static async Task RunSearchAsync(
        SearchOptions options,
        ScanCheckpoint? checkpoint,
        IProgress<FoundFileEntry> onHit,
        IProgress<ScanProgressInfo> onProgress,
        CancellationToken ct)
    {
        var keywords = options.GetActiveKeywords();

        var roots = options.RootPaths
            .Where(p => !string.IsNullOrWhiteSpace(p) && Directory.Exists(p))
            .Select(p => Path.GetFullPath(p.Trim()))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (roots.Count == 0)
            return;

        // Фаза 1: подсчёт кандидатов (тот же порядок и skip, что и при сканировании).
        long totalCandidates = 0;
        await Task.Run(() =>
        {
            try
            {
                foreach (var _ in EnumerateWorkItems(roots, options, checkpoint, ct))
                {
                    totalCandidates++;
                    if ((totalCandidates & 0x1FF) == 0)
                    {
                        onProgress.Report(new ScanProgressInfo
                        {
                            IsCountingPhase = true,
                            CountingProgress = totalCandidates
                        });
                    }
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                // Подсчёт мог оборваться на проблемном пути — продолжаем с тем, что успели.
            }
        }, ct).ConfigureAwait(false);

        onProgress.Report(new ScanProgressInfo
        {
            IsCountingPhase = false,
            TotalCandidates = totalCandidates,
            ProducedCount = totalCandidates,
            ProcessedCount = 0
        });

        var maxDegree = Math.Max(1, Environment.ProcessorCount);
        var queue = new BlockingCollection<ScanWorkItem>(boundedCapacity: 2000);

        var produced = 0L;
        var processed = 0L;
        string? lastProcessed = checkpoint?.LastEnqueuedFilePath;

        using var registration = ct.Register(() => queue.CompleteAdding());

        var producerTask = Task.Run(() =>
        {
            try
            {
                foreach (var (root, path) in EnumerateWorkItems(roots, options, checkpoint, ct))
                {
                    ct.ThrowIfCancellationRequested();

                    queue.Add(new ScanWorkItem { RootPath = root, FilePath = path }, ct);
                    var p = Interlocked.Increment(ref produced);
                    lastProcessed = path;

                    if ((p & 0x7F) == 0)
                    {
                        onProgress.Report(new ScanProgressInfo
                        {
                            TotalCandidates = totalCandidates,
                            ProducedCount = totalCandidates,
                            ProcessedCount = Volatile.Read(ref processed),
                            CurrentRootPath = root,
                            CurrentFilePath = path,
                            LastEnqueuedFilePath = path
                        });
                    }
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                // Сбой перечисления (доступ к диску и т.п.) — завершаем очередь без падения всего поиска.
            }
        }, ct);

        var workerTasks = new Task[maxDegree];
        for (var i = 0; i < maxDegree; i++)
        {
            workerTasks[i] = Task.Run(() =>
            {
                foreach (var item in queue.GetConsumingEnumerable(ct))
                {
                    ct.ThrowIfCancellationRequested();

                    var n = Interlocked.Increment(ref processed);
                    if ((n & 0x7F) == 0)
                    {
                        onProgress.Report(new ScanProgressInfo
                        {
                            TotalCandidates = totalCandidates,
                            ProducedCount = totalCandidates,
                            ProcessedCount = n,
                            CurrentRootPath = item.RootPath,
                            CurrentFilePath = item.FilePath,
                            LastEnqueuedFilePath = item.FilePath
                        });
                    }

                    ProcessOne(item.RootPath, item.FilePath, options, keywords, onHit, ct);
                }
            }, ct);
        }

        try
        {
            await producerTask.ConfigureAwait(false);
        }
        finally
        {
            queue.CompleteAdding();
        }

        await Task.WhenAll(workerTasks).ConfigureAwait(false);

        onProgress.Report(new ScanProgressInfo
        {
            TotalCandidates = totalCandidates,
            ProducedCount = totalCandidates,
            ProcessedCount = processed,
            CurrentRootPath = null,
            CurrentFilePath = null,
            LastEnqueuedFilePath = lastProcessed
        });
    }

    private static bool IsScanCandidate(string path, string ext, SearchOptions options)
    {
        return LooksLikeArchiveCandidate(ext, options)
               || LooksLikeDstCandidate(ext, options)
               || LooksLikeCerCandidate(path, options)
               || LooksLikeDocCandidate(ext, options);
    }

    private static IEnumerable<(string root, string path)> EnumerateWorkItems(
        IReadOnlyList<string> roots,
        SearchOptions options,
        ScanCheckpoint? checkpoint,
        CancellationToken ct)
    {
        var skipRootUntil = checkpoint?.LastRootPath;
        var skipRoot = !string.IsNullOrWhiteSpace(skipRootUntil);
        var skipPathUntil = checkpoint?.LastEnqueuedFilePath;
        var skipPath = !string.IsNullOrWhiteSpace(skipPathUntil);

        foreach (var root in roots)
        {
            ct.ThrowIfCancellationRequested();

            if (skipRoot)
            {
                if (!string.Equals(root, skipRootUntil, StringComparison.OrdinalIgnoreCase))
                    continue;
                skipRoot = false;
            }

            foreach (var path in EnumerateFiles(root, ct))
            {
                ct.ThrowIfCancellationRequested();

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

    // Совместимость: старый интерфейс прогресса (только счётчик обработанных файлов).
    public static Task RunSearchAsync(
        SearchOptions options,
        IProgress<FoundFileEntry> onHit,
        IProgress<long> onScanned,
        CancellationToken ct)
    {
        var p = new Progress<ScanProgressInfo>(info => onScanned.Report(info.ProcessedCount));
        return RunSearchAsync(options, checkpoint: null, onHit, p, ct);
    }

    private static IEnumerable<string> EnumerateFiles(string root, CancellationToken ct)
    {
        var opts = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            MatchCasing = MatchCasing.CaseInsensitive,
            AttributesToSkip = 0
        };

        IEnumerable<string> files;
        try
        {
            files = Directory.EnumerateFiles(root, "*", opts);
        }
        catch
        {
            yield break;
        }

        foreach (var f in files)
        {
            ct.ThrowIfCancellationRequested();
            if (IsExcludedPath(f))
                continue;
            yield return f;
        }
    }

    private static bool IsExcludedPath(string path)
    {
        return path.Contains("$Recycle.Bin", StringComparison.OrdinalIgnoreCase)
               || path.Contains("System Volume Information", StringComparison.OrdinalIgnoreCase);
    }

    private static bool LooksLikeArchiveCandidate(string ext, SearchOptions options)
    {
        return options.CheckArchives && ArchiveExt.Contains(ext);
    }

    private static bool LooksLikeDstCandidate(string ext, SearchOptions options)
    {
        return options.SearchDst && DstExt.Contains(ext);
    }

    private static bool LooksLikeCerCandidate(string fullPath, SearchOptions options)
    {
        if (!options.SearchCer) return false;
        var ext = Path.GetExtension(fullPath);
        if (!CerExt.Contains(ext)) return false;
        return LooksLikeCustomCer(fullPath);
    }

    private static bool LooksLikeDocCandidate(string ext, SearchOptions options)
    {
        if (PdfExt.Contains(ext))
            return options.SearchPdf;
        if (WordExt.Contains(ext))
            return options.SearchWord;
        if (ExcelExt.Contains(ext))
            return options.SearchExcel;

        return false;
    }

    private static void ProcessOne(
        string rootPath,
        string filePath,
        SearchOptions options,
        List<string> keywords,
        IProgress<FoundFileEntry> onHit,
        CancellationToken ct)
    {
        try
        {
            ct.ThrowIfCancellationRequested();

            var ext = Path.GetExtension(filePath);

            // DST — просто выводим.
            if (LooksLikeDstCandidate(ext, options))
            {
                var fiDst = new FileInfo(filePath);
                onHit.Report(new FoundFileEntry
                {
                    FilePath = filePath,
                    FileName = fiDst.Name,
                    Extension = fiDst.Extension,
                    SizeBytes = fiDst.Length,
                    WordsFound = "—",
                    KeywordsMatched = new List<string>(),
                    MatchInTopRegion = false,
                    IsInArchive = false,
                    PreviewText = null
                });
                return;
            }

            // CER — фильтр по имени, без поиска по словам.
            if (CerExt.Contains(ext) && options.SearchCer && LooksLikeCustomCer(filePath))
            {
                var fiCer = new FileInfo(filePath);
                onHit.Report(new FoundFileEntry
                {
                    FilePath = filePath,
                    FileName = fiCer.Name,
                    Extension = fiCer.Extension,
                    SizeBytes = fiCer.Length,
                    WordsFound = "—",
                    KeywordsMatched = new List<string>(),
                    MatchInTopRegion = false,
                    IsInArchive = false,
                    PreviewText = null
                });
                return;
            }

            // Если файл — архив и галочка включена — сканируем содержимое.
            if (options.CheckArchives && ArchiveExt.Contains(ext))
            {
                ScanArchive(filePath, options, keywords, onHit, ct);
                return;
            }

            // Иначе это документ, который нужно проверять словами.
            if (keywords.Count == 0)
                return;

            if (!DocumentTextExtractor.TryMatchKeywordsInFile(filePath, keywords, out var matched, out var topMatch, out _))
                return;

            var fi = new FileInfo(filePath);

            onHit.Report(new FoundFileEntry
            {
                FilePath = filePath,
                FileName = fi.Name,
                Extension = fi.Extension,
                SizeBytes = fi.Length,
                WordsFound = string.Join("; ", matched.OrderBy(x => x, StringComparer.OrdinalIgnoreCase)),
                KeywordsMatched = matched.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList(),
                MatchInTopRegion = topMatch,
                IsInArchive = false,
                PreviewText = null
            });
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            // Битый/заблокированный файл — пропускаем без сообщений.
        }
    }

    private static void ScanArchive(
        string archivePath,
        SearchOptions options,
        List<string> keywords,
        IProgress<FoundFileEntry> onHit,
        CancellationToken ct)
    {
        var tmpRoot = Path.Combine(Path.GetTempPath(), "SecretSearch_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmpRoot);

        var innerHits = new List<FoundFileEntry>();
        void AddInner(FoundFileEntry e) => innerHits.Add(e);

        try
        {
            var outerExt = Path.GetExtension(archivePath);

            // ZIP: сначала System.IO.Compression (лучше совместимость с «обычными» zip), иначе SharpCompress.
            if (outerExt.Equals(".zip", StringComparison.OrdinalIgnoreCase))
            {
                if (!TryScanZipWithSystemIo(archivePath, tmpRoot, options, keywords, AddInner, ct))
                    ScanArchiveWithSharpCompress(archivePath, tmpRoot, options, keywords, AddInner, ct);
            }
            else
                ScanArchiveWithSharpCompress(archivePath, tmpRoot, options, keywords, AddInner, ct);

            if (innerHits.Count == 0)
                return;

            var summaryKw = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in innerHits)
            {
                foreach (var k in e.KeywordsMatched)
                    summaryKw.Add(k);
            }

            var fiArc = new FileInfo(archivePath);
            var wordsSummary = summaryKw.Count > 0
                ? string.Join("; ", summaryKw.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                : "—";

            onHit.Report(new FoundFileEntry
            {
                FilePath = archivePath,
                FileName = fiArc.Name,
                Extension = fiArc.Extension,
                SizeBytes = fiArc.Exists ? fiArc.Length : 0,
                WordsFound = wordsSummary,
                KeywordsMatched = summaryKw.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList(),
                MatchInTopRegion = false,
                IsInArchive = false,
                IsArchiveSummary = true,
                ArchivePath = null,
                InnerPath = null,
                PreviewText = null
            });

            foreach (var e in innerHits)
                onHit.Report(e);
        }
        catch
        {
            // Неподдерживаемый/битый архив.
        }
        finally
        {
            try { Directory.Delete(tmpRoot, true); } catch { /* ignore */ }
        }
    }

    /// <summary>ZIP через <see cref="ZipArchive"/> (как в типичных примерах с ZipFile.OpenRead).</summary>
    private static bool TryScanZipWithSystemIo(
        string archivePath,
        string tmpRoot,
        SearchOptions options,
        List<string> keywords,
        Action<FoundFileEntry> onHit,
        CancellationToken ct)
    {
        try
        {
            using var fs = new FileStream(
                archivePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete,
                bufferSize: 65536,
                FileOptions.SequentialScan);
            using var zip = new ZipArchive(fs, ZipArchiveMode.Read, leaveOpen: false);

            foreach (var entry in zip.Entries)
            {
                try
                {
                    ct.ThrowIfCancellationRequested();

                    // Не полагаемся на entry.Name: у части ZIP (особенно со вложенными путями) оно бывает пустым.
                    var raw = entry.FullName;
                    if (string.IsNullOrWhiteSpace(raw))
                        continue;
                    if (raw.EndsWith('/') || raw.EndsWith('\\'))
                        continue;

                    var innerKey = ArchivePathUtil.NormalizeInnerPath(raw);
                    if (string.IsNullOrEmpty(innerKey))
                        continue;

                    var innerExt = Path.GetExtension(innerKey);
                    long size = 0;
                    try
                    {
                        size = entry.Length;
                    }
                    catch
                    {
                        /* длина недоступна */
                    }

                    if (TryReportArchiveDstOrCer(archivePath, innerKey, innerExt, size, options, onHit))
                        continue;

                    if (keywords.Count == 0 || !LooksLikeDocCandidate(innerExt, options))
                        continue;

                    if (size > ArchiveEntryMaxBytes)
                        continue;

                    var tempFileName = Path.Combine(tmpRoot, Guid.NewGuid().ToString("N") + innerExt);
                    try
                    {
                        using (var entryStream = entry.Open())
                        using (var outFs = File.Create(tempFileName))
                        {
                            entryStream.CopyTo(outFs);
                        }

                        if (!DocumentTextExtractor.TryMatchKeywordsInFile(tempFileName, keywords, out var matched, out var topMatch, out _))
                            continue;

                        onHit(new FoundFileEntry
                        {
                            FilePath = archivePath + "::" + innerKey,
                            FileName = Path.GetFileName(innerKey),
                            Extension = innerExt,
                            SizeBytes = size,
                            WordsFound = string.Join("; ", matched.OrderBy(x => x, StringComparer.OrdinalIgnoreCase)),
                            KeywordsMatched = matched.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList(),
                            MatchInTopRegion = topMatch,
                            IsInArchive = true,
                            ArchivePath = archivePath,
                            InnerPath = innerKey,
                            PreviewText = null
                        });
                    }
                    finally
                    {
                        try { File.Delete(tempFileName); } catch { /* ignore */ }
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch
                {
                    /* битая запись zip */
                }
            }

            return true;
        }
        catch (InvalidDataException)
        {
            return false;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static void ScanArchiveWithSharpCompress(
        string archivePath,
        string tmpRoot,
        SearchOptions options,
        List<string> keywords,
        Action<FoundFileEntry> onHit,
        CancellationToken ct)
    {
        using var fs = new FileStream(
            archivePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete,
            bufferSize: 65536,
            FileOptions.SequentialScan);
        using var archive = ArchiveFactory.OpenArchive(fs);

        foreach (var entry in archive.Entries)
        {
            try
            {
                ct.ThrowIfCancellationRequested();
                if (entry.IsDirectory)
                    continue;

                var innerKey = ArchivePathUtil.NormalizeInnerPath(entry.Key ?? "");
                if (string.IsNullOrEmpty(innerKey))
                    continue;

                var innerExt = Path.GetExtension(innerKey);
                var size = entry.Size;

                if (TryReportArchiveDstOrCer(archivePath, innerKey, innerExt, size, options, onHit))
                    continue;

                if (keywords.Count == 0 || !LooksLikeDocCandidate(innerExt, options))
                    continue;

                if (size >= 0 && size > ArchiveEntryMaxBytes)
                    continue;

                var tempFileName = Path.Combine(tmpRoot, Guid.NewGuid().ToString("N") + innerExt);
                try
                {
                    using (var entryStream = entry.OpenEntryStream())
                    using (var outFs = File.Create(tempFileName))
                    {
                        entryStream.CopyTo(outFs);
                    }

                    if (!DocumentTextExtractor.TryMatchKeywordsInFile(tempFileName, keywords, out var matched, out var topMatch, out _))
                        continue;

                    onHit(new FoundFileEntry
                    {
                        FilePath = archivePath + "::" + innerKey,
                        FileName = Path.GetFileName(innerKey),
                        Extension = innerExt,
                        SizeBytes = size,
                        WordsFound = string.Join("; ", matched.OrderBy(x => x, StringComparer.OrdinalIgnoreCase)),
                        KeywordsMatched = matched.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList(),
                        MatchInTopRegion = topMatch,
                        IsInArchive = true,
                        ArchivePath = archivePath,
                        InnerPath = innerKey,
                        PreviewText = null
                    });
                }
                finally
                {
                    try { File.Delete(tempFileName); } catch { /* ignore */ }
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                // Повреждённая запись в архиве — следующая.
            }
        }
    }

    private static bool TryReportArchiveDstOrCer(
        string archivePath,
        string innerKey,
        string innerExt,
        long size,
        SearchOptions options,
        Action<FoundFileEntry> onHit)
    {
        if (LooksLikeDstCandidate(innerExt, options))
        {
            onHit(new FoundFileEntry
            {
                FilePath = archivePath + "::" + innerKey,
                FileName = Path.GetFileName(innerKey),
                Extension = innerExt,
                SizeBytes = size,
                WordsFound = "—",
                KeywordsMatched = new List<string>(),
                MatchInTopRegion = false,
                IsInArchive = true,
                ArchivePath = archivePath,
                InnerPath = innerKey,
                PreviewText = null
            });
            return true;
        }

        if (CerExt.Contains(innerExt) && options.SearchCer && LooksLikeCustomCer(innerKey))
        {
            onHit(new FoundFileEntry
            {
                FilePath = archivePath + "::" + innerKey,
                FileName = Path.GetFileName(innerKey),
                Extension = innerExt,
                SizeBytes = size,
                WordsFound = "—",
                KeywordsMatched = new List<string>(),
                MatchInTopRegion = false,
                IsInArchive = true,
                ArchivePath = archivePath,
                InnerPath = innerKey,
                PreviewText = null
            });
            return true;
        }

        return false;
    }

}
