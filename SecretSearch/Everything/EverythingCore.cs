using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace SecretSearch.Everything;

public sealed class EverythingFileEntry : INotifyPropertyChanged
{
    public string FilePath { get; set; } = "";
    public string FileName { get; set; } = "";
    public string FolderPath { get; set; } = "";
    public string Extension { get; set; } = "";
    public long SizeBytes { get; set; }
    public DateTime? ModifiedUtc { get; set; }
    public bool IsDirectory { get; set; }

    public string SizeLabel => IsDirectory
        ? "—"
        : EverythingFileEntry.FormatSize(SizeBytes);

    public string ModifiedLabel => ModifiedUtc.HasValue
        ? ModifiedUtc.Value.ToLocalTime().ToString("dd.MM.yy HH:mm")
        : "—";

    public string TypeLabel
    {
        get
        {
            if (IsDirectory)
                return "Папка";
            return (Extension ?? "").ToLowerInvariant() switch
            {
                ".pdf" => "PDF",
                ".doc" or ".docx" or ".docm" or ".rtf" => "Word",
                ".xls" or ".xlsx" or ".xlsm" or ".xlsb" => "Excel",
                ".zip" or ".rar" or ".7z" or ".tar" => "Архив",
                ".exe" or ".msi" => "Программа",
                ".jpg" or ".jpeg" or ".png" or ".gif"
                    or ".bmp" or ".webp" or ".tiff" => "Изображение",
                ".mp3" or ".wav" or ".flac" or ".ogg" => "Аудио",
                ".mp4" or ".avi" or ".mkv" or ".mov" => "Видео",
                ".cs" or ".py" or ".js" or ".ts"
                    or ".cpp" or ".h" or ".java" or ".html" or ".css" or ".xaml" => "Код",
                ".txt" or ".md" or ".log" => "Текст",
                _ => string.IsNullOrEmpty(Extension) ? "Файл" : Extension.TrimStart('.').ToUpperInvariant()
            };
        }
    }

    public static string FormatSize(long bytes)
    {
        if (bytes <= 0)
            return "0 Б";
        string[] units = { "Б", "КБ", "МБ", "ГБ", "ТБ" };
        double v = bytes;
        var i = 0;
        while (v >= 1024 && i < units.Length - 1)
        {
            v /= 1024;
            i++;
        }

        return i == 0 ? $"{v:0} {units[i]}" : $"{v:0.#} {units[i]}";
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public void Notify(string name) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed class EverythingSearchEngine
{
    private EverythingFileEntry[] _entries = Array.Empty<EverythingFileEntry>();
    private string[] _nameLow = Array.Empty<string>();
    private string[] _pathLow = Array.Empty<string>();
    private string[] _extLow = Array.Empty<string>();
    private readonly object _gate = new();

    public int TotalCount { get; private set; }

    public void Load(IReadOnlyList<EverythingFileEntry> entries)
    {
        var arr = entries.ToArray();
        var n = arr.Length;
        var nameLow = new string[n];
        var pathLow = new string[n];
        var extLow = new string[n];

        if (n < 50_000)
        {
            for (var i = 0; i < n; i++)
            {
                nameLow[i] = (arr[i].FileName ?? "").ToLowerInvariant();
                // Полный путь — иначе запрос по части каталога/диска не находит файл (раньше был только FolderPath).
                pathLow[i] = (arr[i].FilePath ?? "").ToLowerInvariant();
                extLow[i] = (arr[i].Extension ?? "").ToLowerInvariant();
            }
        }
        else
        {
            var deg = Math.Clamp(Environment.ProcessorCount, 2, 16);
            var chunk = (n + deg - 1) / deg;
            Parallel.For(0, deg, d =>
            {
                var start = d * chunk;
                var end = Math.Min(n, start + chunk);
                for (var i = start; i < end; i++)
                {
                    nameLow[i] = (arr[i].FileName ?? "").ToLowerInvariant();
                    pathLow[i] = (arr[i].FilePath ?? "").ToLowerInvariant();
                    extLow[i] = (arr[i].Extension ?? "").ToLowerInvariant();
                }
            });
        }

        lock (_gate)
        {
            _entries = arr;
            _nameLow = nameLow;
            _pathLow = pathLow;
            _extLow = extLow;
            TotalCount = n;
        }
    }

    public List<EverythingFileEntry> Search(
        string query,
        IReadOnlyList<string> normalizedExtensions,
        bool showDirectories,
        int take = 200_000,
        CancellationToken ct = default)
    {
        EverythingFileEntry[] entries;
        string[] nameLow, pathLow, extLow;
        lock (_gate)
        {
            entries = _entries;
            nameLow = _nameLow;
            pathLow = _pathLow;
            extLow = _extLow;
        }

        if (entries.Length == 0)
            return new List<EverythingFileEntry>();

        var q = query.Trim().ToLowerInvariant();
        var hasQ = q.Length > 0;
        var hasE = normalizedExtensions.Count > 0;
        var limit = Math.Max(100, take);

        if (!hasQ && !hasE && showDirectories)
        {
            var cap = Math.Min(limit, entries.Length);
            var fast = new List<EverythingFileEntry>(cap);
            for (var i = 0; i < cap; i++)
            {
                ct.ThrowIfCancellationRequested();
                fast.Add(entries[i]);
            }

            return fast;
        }

        // Пустой запрос, без фильтра по расширению, без папок — первые limit файлов по порядку индекса (быстро).
        if (!hasQ && !hasE && !showDirectories)
        {
            var fast = new List<EverythingFileEntry>(Math.Min(limit, entries.Length));
            for (var i = 0; i < entries.Length && fast.Count < limit; i++)
            {
                ct.ThrowIfCancellationRequested();
                if (!entries[i].IsDirectory)
                    fast.Add(entries[i]);
            }

            return fast;
        }

        var n = entries.Length;
        var deg = Math.Clamp(Environment.ProcessorCount, 2, 16);
        var chk = Math.Max(1, (n + deg - 1) / deg);
        var parts = new List<EverythingFileEntry>[deg];

        Parallel.For(0, deg, new ParallelOptions { CancellationToken = ct }, d =>
        {
            var local = new List<EverythingFileEntry>();
            var start = d * chk;
            if (start >= n)
            {
                parts[d] = local;
                return;
            }

            var end = Math.Min(n, start + chk);

            for (var i = start; i < end; i++)
            {
                ct.ThrowIfCancellationRequested();

                if (!showDirectories && entries[i].IsDirectory)
                    continue;

                if (hasE && !entries[i].IsDirectory)
                {
                    var ok = false;
                    foreach (var ex in normalizedExtensions)
                    {
                        if (string.Equals(extLow[i], ex, StringComparison.Ordinal))
                        {
                            ok = true;
                            break;
                        }
                    }

                    if (!ok)
                        continue;
                }

                if (hasQ && !nameLow[i].Contains(q, StringComparison.Ordinal)
                         && !pathLow[i].Contains(q, StringComparison.Ordinal))
                    continue; // pathLow = полный путь файла в нижнем регистре

                local.Add(entries[i]);
            }

            parts[d] = local;
        });

        var result = new List<EverythingFileEntry>(Math.Min(limit, n));
        foreach (var list in parts)
        {
            if (list == null)
                continue;
            foreach (var e in list)
            {
                if (result.Count >= limit)
                    return result;
                result.Add(e);
            }
        }

        return result;
    }
}

public sealed class EverythingFileIndexer
{
    public event Action<int, string>? Progress;

    public async Task<List<EverythingFileEntry>> BuildAsync(
        IReadOnlyList<string> roots,
        CancellationToken ct)
    {
        return await Task.Run(() =>
        {
            var result = new List<EverythingFileEntry>(64_000);
            var idx = 0;

            foreach (var root in roots.Where(static x => !string.IsNullOrWhiteSpace(x) && Directory.Exists(x)))
            {
                ct.ThrowIfCancellationRequested();

                if (NtfsMftEnumerator.IsAvailable(root))
                {
                    foreach (var e in NtfsMftEnumerator.Enumerate(root, ct))
                    {
                        ct.ThrowIfCancellationRequested();
                        result.Add(e);
                        if ((++idx & 0x3FF) == 0)
                            Progress?.Invoke(idx, e.FilePath);
                    }
                }
                else
                {
                    var opts = new EnumerationOptions
                    {
                        RecurseSubdirectories = true,
                        IgnoreInaccessible = true,
                        AttributesToSkip = FileAttributes.System | FileAttributes.ReparsePoint,
                    };

                    foreach (var path in Directory.EnumerateFileSystemEntries(root, "*", opts))
                    {
                        ct.ThrowIfCancellationRequested();
                        try
                        {
                            var attr = File.GetAttributes(path);
                            var isDir = (attr & FileAttributes.Directory) != 0;
                            var fileName = Path.GetFileName(path);
                            var ext = isDir ? "" : Path.GetExtension(fileName);
                            DateTime? mod = null;
                            long size = 0;

                            try
                            {
                                if (isDir)
                                {
                                    var di = new DirectoryInfo(path);
                                    mod = di.LastWriteTimeUtc;
                                }
                                else
                                {
                                    var fi = new FileInfo(path);
                                    mod = fi.LastWriteTimeUtc;
                                    size = fi.Length;
                                }
                            }
                            catch
                            {
                                // ignore
                            }

                            result.Add(new EverythingFileEntry
                            {
                                FilePath = path,
                                FileName = fileName,
                                FolderPath = Path.GetDirectoryName(path) ?? root,
                                Extension = ext,
                                SizeBytes = size,
                                ModifiedUtc = mod,
                                IsDirectory = isDir
                            });

                            if ((++idx & 0x3FF) == 0)
                                Progress?.Invoke(idx, path);
                        }
                        catch
                        {
                            // ignore
                        }
                    }
                }

                ComputeFolderSizes(result);
            }

            return result.OrderBy(static x => x.FilePath, StringComparer.OrdinalIgnoreCase).ToList();
        }, ct);
    }

    private static void ComputeFolderSizes(List<EverythingFileEntry> entries)
    {
        var folderTotals = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in entries)
        {
            if (e.IsDirectory || e.SizeBytes <= 0)
                continue;
            var parent = e.FolderPath;
            while (!string.IsNullOrEmpty(parent))
            {
                folderTotals[parent] = folderTotals.GetValueOrDefault(parent) + e.SizeBytes;
                var next = Path.GetDirectoryName(parent);
                if (next == null || next == parent)
                    break;
                parent = next;
            }
        }

        foreach (var e in entries)
        {
            if (!e.IsDirectory)
                continue;
            if (folderTotals.TryGetValue(e.FilePath, out var sum))
                e.SizeBytes = sum;
        }
    }
}

public static class NtfsMftEnumerator
{
    private const uint GenericRead = 0x80000000;
    private const uint ShareAll = 0x7;
    private const uint OpenExisting = 3;
    private const uint BackupSemantics = 0x02000000;
    private const uint FsctlEnumUsnData = 0x000900b3;
    private const uint FsctlQueryUsnJournal = 0x000900f4;
    private const uint FileAttributeDirectory = 0x10;

    public static bool IsAvailable(string root)
    {
        try
        {
            if (!IsAdmin())
                return false;
            var full = Path.GetFullPath(root);
            var driveRoot = Path.GetPathRoot(full);
            if (string.IsNullOrEmpty(driveRoot))
                return false;
            if (!string.Equals(full.TrimEnd('\\') + "\\", driveRoot, StringComparison.OrdinalIgnoreCase))
                return false;
            return string.Equals(new DriveInfo(driveRoot).DriveFormat, "NTFS", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    public static IEnumerable<EverythingFileEntry> Enumerate(string rootPath, CancellationToken ct)
    {
        var driveRoot = Path.GetPathRoot(Path.GetFullPath(rootPath))!;
        var volumePath = @"\\.\" + driveRoot.TrimEnd('\\');
        var rootFrn = GetRootFrn(driveRoot);
        var nodes = new Dictionary<ulong, (ulong parent, string name, bool isDir)>(1_000_000);

        using var volume = CreateFile(volumePath, GenericRead, ShareAll, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
        if (volume.IsInvalid)
            throw new InvalidOperationException("Не удалось открыть том.");

        var jSize = Marshal.SizeOf<UsnJournal>();
        var jPtr = Marshal.AllocHGlobal(jSize);
        long nextUsn;
        try
        {
            DeviceIoControl(volume, FsctlQueryUsnJournal, IntPtr.Zero, 0, jPtr, (uint)jSize, out _, IntPtr.Zero);
            var j = Marshal.PtrToStructure<UsnJournal>(jPtr);
            nextUsn = j.NextUsn;
        }
        finally
        {
            Marshal.FreeHGlobal(jPtr);
        }

        var enumData = new MftEnumData { StartFileReferenceNumber = 0, LowUsn = 0, HighUsn = nextUsn };
        var edSize = Marshal.SizeOf<MftEnumData>();
        var edPtr = Marshal.AllocHGlobal(edSize);
        var bufSize = 1024 * 1024;
        var buf = Marshal.AllocHGlobal(bufSize);

        try
        {
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                Marshal.StructureToPtr(enumData, edPtr, false);
                if (!DeviceIoControl(volume, FsctlEnumUsnData, edPtr, (uint)edSize, buf, (uint)bufSize, out var returned, IntPtr.Zero))
                {
                    if (Marshal.GetLastWin32Error() == 38)
                        break;
                    throw new InvalidOperationException("Ошибка чтения MFT.");
                }

                if (returned <= sizeof(long))
                    break;

                var nextStart = (ulong)Marshal.ReadInt64(buf);
                var offset = sizeof(long);
                var recSize = Marshal.SizeOf<UsnRecord>();

                while (offset + recSize < returned)
                {
                    ct.ThrowIfCancellationRequested();
                    var ptr = IntPtr.Add(buf, offset);
                    var rec = Marshal.PtrToStructure<UsnRecord>(ptr);
                    if (rec.RecordLength <= 0)
                        break;

                    var namePtr = IntPtr.Add(ptr, rec.FileNameOffset);
                    var name = Marshal.PtrToStringUni(namePtr, rec.FileNameLength / 2) ?? "";
                    nodes[rec.FileReferenceNumber] = (rec.ParentFileReferenceNumber, name,
                        (rec.FileAttributes & FileAttributeDirectory) != 0);

                    offset += rec.RecordLength;
                }

                enumData.StartFileReferenceNumber = nextStart;
            }
        }
        finally
        {
            Marshal.FreeHGlobal(edPtr);
            Marshal.FreeHGlobal(buf);
        }

        var root = driveRoot.TrimEnd('\\');
        var cache = new Dictionary<ulong, string>(nodes.Count);

        foreach (var (frn, node) in nodes)
        {
            ct.ThrowIfCancellationRequested();
            if (frn == rootFrn)
                continue;
            var fullPath = Resolve(frn, rootFrn, root, nodes, cache);
            if (string.IsNullOrEmpty(fullPath))
                continue;
            if (fullPath.Contains("$Recycle.Bin", StringComparison.OrdinalIgnoreCase))
                continue;

            var fileName = node.name;
            var ext = node.isDir ? "" : Path.GetExtension(fileName);
            var folder = Path.GetDirectoryName(fullPath) ?? root;

            yield return new EverythingFileEntry
            {
                FilePath = fullPath,
                FileName = fileName,
                FolderPath = folder,
                Extension = ext,
                IsDirectory = node.isDir,
            };
        }
    }

    private static string Resolve(ulong frn, ulong rootFrn, string drive,
        Dictionary<ulong, (ulong parent, string name, bool isDir)> nodes,
        Dictionary<ulong, string> cache)
    {
        if (cache.TryGetValue(frn, out var r))
            return r;
        if (!nodes.TryGetValue(frn, out var node))
            return "";
        if (frn == rootFrn || node.parent == 0 || node.parent == frn)
            return drive;

        var parentPath = node.parent == rootFrn
            ? drive
            : Resolve(node.parent, rootFrn, drive, nodes, cache);
        if (string.IsNullOrEmpty(parentPath))
            return "";

        var path = parentPath + "\\" + node.name;
        cache[frn] = path;
        return path;
    }

    private static ulong GetRootFrn(string driveRoot)
    {
        using var h = CreateFile(driveRoot, GenericRead, ShareAll, IntPtr.Zero, OpenExisting, BackupSemantics, IntPtr.Zero);
        if (h.IsInvalid)
            throw new InvalidOperationException("Не удалось открыть корень диска.");
        if (!GetFileInformationByHandle(h, out var info))
            throw new InvalidOperationException("FRN корня недоступен.");
        return ((ulong)info.FileIndexHigh << 32) | info.FileIndexLow;
    }

    private static bool IsAdmin()
    {
        using var id = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MftEnumData
    {
        public ulong StartFileReferenceNumber;
        public long LowUsn;
        public long HighUsn;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct UsnJournal
    {
        public ulong ID;
        public long FirstUsn;
        public long NextUsn;
        public long LowestValid;
        public long MaxUsn;
        public ulong MaxSize;
        public ulong AllocDelta;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct UsnRecord
    {
        public int RecordLength;
        public ushort MajorVersion;
        public ushort MinorVersion;
        public ulong FileReferenceNumber;
        public ulong ParentFileReferenceNumber;
        public long Usn;
        public long TimeStamp;
        public uint Reason;
        public uint SourceInfo;
        public uint SecurityId;
        public uint FileAttributes;
        public ushort FileNameLength;
        public ushort FileNameOffset;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ByHandleInfo
    {
        public uint FileAttributes;
        public long CreationTime;
        public long LastAccessTime;
        public long LastWriteTime;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh;
        public uint FileIndexLow;
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr sa, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(SafeFileHandle h, uint code, IntPtr inBuf, uint inSize, IntPtr outBuf, uint outSize, out uint returned, IntPtr overlap);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle h, out ByHandleInfo info);
}

public sealed class EverythingIndexWatcher : IDisposable
{
    private readonly List<FileSystemWatcher> _watchers = new();
    private System.Timers.Timer? _debounce;
    private volatile bool _dirty;

    public event Action? Changed;

    public void Watch(IEnumerable<string> roots)
    {
        Stop();
        foreach (var root in roots.Where(Directory.Exists))
        {
            try
            {
                var w = new FileSystemWatcher(root)
                {
                    IncludeSubdirectories = true,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName,
                    Filter = "*",
                    InternalBufferSize = 64 * 1024,
                    EnableRaisingEvents = true
                };
                w.Created += Mark;
                w.Deleted += Mark;
                w.Renamed += Mark;
                _watchers.Add(w);
            }
            catch
            {
                // ignore
            }
        }

        _debounce = new System.Timers.Timer(800) { AutoReset = false };
        _debounce.Elapsed += (_, _) =>
        {
            if (_dirty)
            {
                _dirty = false;
                Changed?.Invoke();
            }
        };
    }

    private void Mark(object s, FileSystemEventArgs e)
    {
        _dirty = true;
        _debounce?.Stop();
        _debounce?.Start();
    }

    private void Mark(object s, RenamedEventArgs e)
    {
        _dirty = true;
        _debounce?.Stop();
        _debounce?.Start();
    }

    public void Stop()
    {
        _debounce?.Stop();
        _debounce?.Dispose();
        _debounce = null;
        foreach (var w in _watchers)
        {
            try
            {
                w.Dispose();
            }
            catch
            {
                // ignore
            }
        }

        _watchers.Clear();
    }

    public void Dispose() => Stop();
}
