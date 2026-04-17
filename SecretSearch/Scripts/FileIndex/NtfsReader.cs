using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace SecretSearch.ViewModels;

public sealed class NtfsReader
{
    private const uint GenericRead = 0x80000000;
    private const uint FileShareRead = 0x00000001;
    private const uint FileShareWrite = 0x00000002;
    private const uint OpenExisting = 3;
    private const uint FsctlEnumUsnData = 0x000900b3;
    private const int FileAttributeDirectory = 0x00000010;
    private const int DefaultBufferSize = 1024 * 1024;

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFile(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        IntPtr lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(
        SafeFileHandle hDevice,
        uint dwIoControlCode,
        ref MftEnumData lpInBuffer,
        int nInBufferSize,
        IntPtr lpOutBuffer,
        int nOutBufferSize,
        out int lpBytesReturned,
        IntPtr lpOverlapped);

    [StructLayout(LayoutKind.Sequential)]
    private struct MftEnumData
    {
        public ulong StartFileReferenceNumber;
        public long LowUsn;
        public long HighUsn;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct UsnRecord
    {
        public int RecordLength;
        public short MajorVersion;
        public short MinorVersion;
        public ulong FileReferenceNumber;
        public ulong ParentFileReferenceNumber;
        public long Usn;
        public long TimeStamp;
        public uint Reason;
        public uint SourceInfo;
        public uint SecurityId;
        public uint FileAttributes;
        public short FileNameLength;
        public short FileNameOffset;
    }

    public sealed class FileNode
    {
        public ulong Id;
        public ulong ParentId;
        public string Name = "";
        public uint Attributes;
        public DateTime DateModifiedUtc;
    }

    public Dictionary<ulong, FileNode> ReadMft(string driveLetter, CancellationToken token)
    {
        var map = new Dictionary<ulong, FileNode>(1_000_000);
        var normalizedDrive = NormalizeDrive(driveLetter);

        using var handle = CreateFile(
            @"\\.\" + normalizedDrive,
            GenericRead,
            FileShareRead | FileShareWrite,
            IntPtr.Zero,
            OpenExisting,
            0,
            IntPtr.Zero);

        if (handle.IsInvalid)
            throw new InvalidOperationException($"Не удалось открыть диск {normalizedDrive}.");

        var buffer = Marshal.AllocHGlobal(DefaultBufferSize);
        try
        {
            var input = new MftEnumData
            {
                StartFileReferenceNumber = 0,
                LowUsn = 0,
                HighUsn = long.MaxValue
            };

            while (true)
            {
                token.ThrowIfCancellationRequested();
                var ok = DeviceIoControl(
                    handle,
                    FsctlEnumUsnData,
                    ref input,
                    Marshal.SizeOf<MftEnumData>(),
                    buffer,
                    DefaultBufferSize,
                    out var bytesReturned,
                    IntPtr.Zero);

                if (!ok || bytesReturned < 8)
                    break;

                var nextStartFrn = (ulong)Marshal.ReadInt64(buffer);
                var offset = 8;
                while (offset < bytesReturned)
                {
                    token.ThrowIfCancellationRequested();
                    var recordPtr = IntPtr.Add(buffer, offset);
                    var record = Marshal.PtrToStructure<UsnRecord>(recordPtr);
                    if (record.RecordLength <= 0)
                        break;

                    var namePtr = IntPtr.Add(recordPtr, record.FileNameOffset);
                    var name = Marshal.PtrToStringUni(namePtr, record.FileNameLength / 2) ?? string.Empty;

                    map[record.FileReferenceNumber] = new FileNode
                    {
                        Id = record.FileReferenceNumber,
                        ParentId = record.ParentFileReferenceNumber,
                        Name = name,
                        Attributes = record.FileAttributes,
                        DateModifiedUtc = DateTime.FromFileTimeUtc(record.TimeStamp)
                    };

                    offset += record.RecordLength;
                }

                input.StartFileReferenceNumber = nextStartFrn;
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }

        return map;
    }

    public void AppendFilesFromDrive(string driveLetter, List<FileItem> destination, int maxFiles, CancellationToken token)
    {
        var normalizedDrive = NormalizeDrive(driveLetter);
        var map = ReadMft(normalizedDrive, token);
        var pathCache = new Dictionary<ulong, string>(map.Count);
        var driveRoot = normalizedDrive + "\\";

        var added = 0;
        foreach (var node in map.Values)
        {
            token.ThrowIfCancellationRequested();
            if ((node.Attributes & FileAttributeDirectory) == FileAttributeDirectory)
                continue;

            var path = PathBuilder.BuildPath(node.Id, map, pathCache, driveRoot);
            if (string.IsNullOrEmpty(path))
                continue;

            destination.Add(FileItemFactory.Create(node.Name, path, 0L, node.DateModifiedUtc.ToLocalTime(), normalizedDrive));
            added++;

            if (maxFiles > 0 && added >= maxFiles)
                break;
        }
    }

    private static string NormalizeDrive(string driveLetter)
    {
        if (string.IsNullOrWhiteSpace(driveLetter))
            throw new ArgumentException("Буква диска не задана.", nameof(driveLetter));

        var trimmed = driveLetter.Trim();
        if (trimmed.EndsWith('\\') || trimmed.EndsWith('/'))
            trimmed = trimmed[..^1];

        if (trimmed.Length == 1)
            return char.ToUpperInvariant(trimmed[0]) + ":";

        if (trimmed.Length >= 2 && trimmed[1] == ':')
            return char.ToUpperInvariant(trimmed[0]) + ":";

        throw new ArgumentException($"Некорректная буква диска: {driveLetter}", nameof(driveLetter));
    }
}

public static class PathBuilder
{
    public static string BuildPath(ulong id, Dictionary<ulong, NtfsReader.FileNode> map)
    {
        return BuildPath(id, map, new Dictionary<ulong, string>(1024), string.Empty);
    }

    public static string BuildPath(
        ulong id,
        Dictionary<ulong, NtfsReader.FileNode> map,
        Dictionary<ulong, string> cache,
        string driveRoot)
    {
        if (cache.TryGetValue(id, out var cached))
            return cached;

        if (!map.TryGetValue(id, out var node))
            return string.Empty;

        var parts = new Stack<string>();
        var current = id;
        while (map.TryGetValue(current, out node))
        {
            if (!string.IsNullOrWhiteSpace(node.Name))
                parts.Push(node.Name);

            if (node.ParentId == current || node.ParentId == 0)
                break;

            if (cache.TryGetValue(node.ParentId, out var parentCached))
            {
                var full = string.IsNullOrEmpty(parentCached)
                    ? string.Join("\\", parts)
                    : parentCached + "\\" + string.Join("\\", parts);
                cache[id] = full;
                return full;
            }

            current = node.ParentId;
        }

        var relative = string.Join("\\", parts);
        var result = string.IsNullOrEmpty(relative) ? driveRoot : driveRoot + relative;
        cache[id] = result;
        return result;
    }
}
