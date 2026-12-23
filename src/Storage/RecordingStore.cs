using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace LoopRecorder.Storage;

internal sealed record StoreSnapshot(
    long TotalBytes, long FreeBytes, int Count, string? LatestFile, int Deleted, bool LimitReached)
{
    internal long DeletedBytes { get; init; }
}

internal sealed class RecordingStore
{
    private const string Timestamp = "yyyy-MM-dd_HH-mm-ss";
    private const string Suffix = "%06d.mp4";
    private static readonly Regex FileName = new(
        @"\A录屏_(?<time>[0-9]{4}-[0-9]{2}-[0-9]{2}_[0-9]{2}-[0-9]{2}-[0-9]{2})_(?<id>[0-9a-f]{8})-[0-9a-f]{8}_(?<number>[0-9]{6,10})\.mp4\z",
        RegexOptions.CultureInvariant);

    private readonly DirectoryInfo _folder;
    private readonly string _marker;

    public RecordingStore(string directory)
    {
        _folder = Directory.CreateDirectory(directory);
        _marker = Path.Combine(_folder.FullName, ".looprecorder.id");
    }

    public string CreatePattern()
    {
        var id = ReadId();
        if (id is null)
        {
            id = NewId();
            using (var stream = new FileStream(_marker, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                stream.Write(Encoding.ASCII.GetBytes(id));
            File.SetAttributes(_marker, FileAttributes.Hidden);
        }

        // FFmpeg expands percent sequences throughout the full output path.
        var time = DateTime.Now.ToString(Timestamp, CultureInfo.InvariantCulture);
        return Path.Combine(_folder.FullName.Replace("%", "%%"), $"录屏_{time}_{id}-{NewId()}_{Suffix}");
    }

    private static string NewId() => Guid.NewGuid().ToString("N")[..8];

    private string? ReadId()
    {
        var file = new FileInfo(_marker);
        if (!file.Exists) return null;
        if ((file.Attributes & FileAttributes.ReparsePoint) == 0 && file.Length == 8)
        {
            var id = File.ReadAllText(_marker, Encoding.ASCII);
            if (id.Length == 8 && id.All(char.IsAsciiHexDigitLower)) return id;
        }
        throw new IOException("录像目录标识无效，请选择其他文件夹。");
    }

    public StoreSnapshot Inspect() => Enforce(long.MaxValue, 0, null);

    public IReadOnlyList<FileInfo> ListRecordings() => ScanFiles(null, out _);

    private List<FileInfo> ScanFiles(string? activePattern, out FileInfo? active)
    {
        var id = ReadId();
        var files = new List<FileInfo>();
        var activePrefix = activePattern?.EndsWith(Suffix, StringComparison.Ordinal) == true
            ? activePattern[..^Suffix.Length].Replace("%%", "%") : null;
        if (activePattern is not null && (activePrefix is null || id is null ||
            !Path.GetFileName(activePrefix).Contains($"_{id}-", StringComparison.Ordinal)))
            throw new IOException("录制期间录像目录标识已更改，请检查保存位置。");
        active = null;
        int lastNumber = -1;
        if (id is not null)
        {
            foreach (var file in _folder.EnumerateFiles("录屏_*.mp4", SearchOption.TopDirectoryOnly))
            {
                if ((file.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                var match = FileName.Match(file.Name);
                if (!match.Success || match.Groups["id"].Value != id ||
                    !DateTime.TryParseExact(match.Groups["time"].Value, Timestamp, CultureInfo.InvariantCulture,
                        DateTimeStyles.None, out _) ||
                    !int.TryParse(match.Groups["number"].Value, out int number)) continue;

                files.Add(file);
                // Write times on an open file may lag, so use the sequence number for protection.
                if (activePrefix is not null && number > lastNumber &&
                    file.FullName.StartsWith(activePrefix, StringComparison.OrdinalIgnoreCase))
                {
                    lastNumber = number;
                    active = file;
                }
            }
        }

        return files;
    }

    public StoreSnapshot Enforce(long maxBytes, long reserveBytes, string? activePattern)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxBytes);
        ArgumentOutOfRangeException.ThrowIfNegative(reserveBytes);
        var files = ScanFiles(activePattern, out var active);
        var ordered = files.OrderBy(f => f.LastWriteTimeUtc).ThenBy(f => f.Name, StringComparer.Ordinal).ToArray();
        var latest = active ?? ordered.LastOrDefault();
        // NTFS directory enumeration can report a zero size until the recording handle is closed.
        latest?.Refresh();
        long bytes = files.Sum(f => f.Length);
        long beforeCleanup = bytes;
        long free = GetFreeBytes();
        int deleted = 0;
        bool OverLimit() => bytes > maxBytes || (free >= 0 && free < reserveBytes);
        foreach (var file in ordered)
        {
            if (!OverLimit()) break;
            if (file == latest) continue;
            try
            {
                if ((File.GetAttributes(file.FullName) & FileAttributes.ReparsePoint) != 0) continue;
                long length = file.Length;
                file.Delete();
                bytes -= length;
                deleted++;
                if (free < reserveBytes) free = GetFreeBytes();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A player may be holding the segment open. Try another, then retry on the next sweep.
            }
        }
        if (deleted > 0) free = GetFreeBytes();
        return new(bytes, free, files.Count - deleted, latest?.FullName, deleted, OverLimit())
            { DeletedBytes = beforeCleanup - bytes };
    }

    // Use the actual folder so UNC shares, quotas and mounted volumes report the right available space.
    private long GetFreeBytes()
    {
        string path = _folder.FullName;
        if (!Path.EndsInDirectorySeparator(path)) path += Path.DirectorySeparatorChar;
        return GetDiskFreeSpaceEx(path, out long free, IntPtr.Zero, IntPtr.Zero) ? free : -1;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetDiskFreeSpaceEx(string directory, out long available, IntPtr total, IntPtr free);
}
