using LoopRecorder.Storage;
using System.Diagnostics;

static void Check(bool passed, string message)
{
    if (!passed) throw new Exception(message);
}

static string Segment(string pattern, int index) =>
    pattern.Replace("%%", "%").Replace("%06d", index.ToString("D6"));

static string WriteSegment(string pattern, int index, int writeOrder)
{
    var path = Segment(pattern, index);
    File.WriteAllBytes(path, new byte[10]);
    File.SetLastWriteTimeUtc(path, DateTime.UnixEpoch.AddHours(writeOrder));
    return path;
}

var temporary = Directory.CreateTempSubdirectory("录屏 50% ");
try
{
    var dir = temporary.FullName;
    var store = new RecordingStore(dir);
    var other = new RecordingStore(Path.Combine(dir, "other"));
    string otherPattern = other.CreatePattern();
    string foreign = Path.Combine(dir, Path.GetFileName(Segment(otherPattern, 0)));
    File.WriteAllBytes(foreign, [1]);
    string unrelated = Path.Combine(dir, "视频.mp4");
    File.WriteAllBytes(unrelated, [2]);
    Check(store.Inspect() is { Count: 0, FreeBytes: > 0 }, "Unmarked directory should be empty");
    string first = store.CreatePattern();
    string active = store.CreatePattern();
    Check(first.Contains("50%% ") && first != active, "Escaped, distinct output patterns");
    string copied = Segment(first, 3).Replace(".mp4", " - 副本.mp4");
    File.WriteAllBytes(copied, [3]);
    string nested = Path.Combine(dir, "other", Path.GetFileName(Segment(first, 4)));
    File.WriteAllBytes(nested, [4]);
    string link = Segment(first, 5);
    bool hasLink = false;
    try
    {
        File.CreateSymbolicLink(link, unrelated);
        hasLink = true;
    }
    catch (IOException ex) when ((ex.HResult & 0xffff) == 1314)
    {
        Console.WriteLine("Symbolic link test skipped: permission required");
    }

    string oldest = WriteSegment(first, 0, 1);
    string next = WriteSegment(first, 1, 2);
    string prior = WriteSegment(active, 0, 3);
    string current = WriteSegment(active, 1, 0);
    var reopened = new RecordingStore(dir);
    Check(reopened.Inspect() is { Count: 4, TotalBytes: 40, Deleted: 0 }, "Scan only owned files");
    Check(reopened.ListRecordings().Count == 4, "Catalog and retention must use identical filtering");
    var report = reopened.Enforce(30, 0, active);
    Check(report is { Count: 3, Deleted: 1, TotalBytes: 30, LimitReached: false } &&
          !File.Exists(oldest) && report.LatestFile == current, "Protect the latest sequence despite timestamp");
    using (File.Open(next, FileMode.Open, FileAccess.Read, FileShare.None))
    {
        report = reopened.Enforce(10, 0, active);
        Check(report is { Count: 2, Deleted: 1, LimitReached: true } && !File.Exists(prior),
              "Skip locked files and report unmet quota");
    }
    Check(reopened.Enforce(10, 0, active) is { Count: 1, LimitReached: false }, "Retry when unlocked");
    Check(reopened.Enforce(1, 0, null) is { Count: 1, Deleted: 0, LimitReached: true },
          "Preserve sole remaining segment");
    string newer = WriteSegment(active, 2, 5);
    Check(reopened.Enforce(long.MaxValue, long.MaxValue, null) is { Count: 1, Deleted: 1, LimitReached: true } &&
          !File.Exists(current) && File.Exists(newer), "Handle free space threshold");
    Check(new[] { foreign, unrelated, copied, nested }.All(File.Exists), "Never reclaim unrelated files");
    Check(!hasLink || File.Exists(link), "Do not delete links");
    using (var writer = File.Open(Segment(active, 3), FileMode.CreateNew, FileAccess.Write, FileShare.ReadWrite))
    {
        writer.Write(new byte[4096]);
        writer.Flush();
        Check(reopened.Enforce(4095, 0, active) is { Count: 1, TotalBytes: 4096, LimitReached: true },
              "Count an open segment before the writer closes it");
    }
    File.Delete(Path.Combine(dir, ".looprecorder.id"));
    Check(reopened.Enforce(1, 0, null).Count == 0 && File.Exists(Segment(active, 3)), "Ignore orphaned segments");
    try
    {
        reopened.Enforce(1, 0, active);
        throw new Exception("Refuse to continue recording after the directory marker disappears");
    }
    catch (IOException) { }
    if (args.Contains("--media")) TestCatalog(Path.Combine(dir, "catalog"));
    Console.WriteLine("Storage tests passed.");
}
finally
{
    temporary.Delete(recursive: true);
}

static void TestCatalog(string directory)
{
    var store = new RecordingStore(directory);
    string pattern = store.CreatePattern();
    var options = new ProcessStartInfo("ffmpeg.exe")
    {
        UseShellExecute = false, CreateNoWindow = true,
        ArgumentList = { "-nostdin", "-v", "error", "-f", "lavfi", "-i", "testsrc2=size=128x80:rate=15",
            "-t", "3.2", "-c:v", "libx264", "-g", "30", "-bf", "0", "-f", "segment", "-segment_time", "2",
            "-reset_timestamps", "1", pattern }
    };
    using var encoder = Process.Start(options) ?? throw new Exception("FFmpeg failed to start");
    encoder.WaitForExit();
    Check(encoder.ExitCode == 0, "FFmpeg synthetic samples");
    string first = Segment(pattern, 0), second = Segment(pattern, 1);
    DateTime start = DateTime.Today.AddHours(9);
    File.SetCreationTime(first, start);
    File.SetCreationTime(second, start.AddSeconds(2));
    File.Copy(first, Path.Combine(directory, "unrelated.mp4"));
    File.WriteAllBytes(Segment(pattern, 2), new byte[128]);
    var catalog = new ClipCatalog();
    Check(catalog.Scan(directory, second).Single().Path == first, "Exclude active segment");
    using (File.Open(second, FileMode.Open, FileAccess.Write, FileShare.ReadWrite))
        Check(catalog.Scan(directory, null).Single().Path == first, "Exclude writer");
    var clips = catalog.Scan(directory, null);
    Check(clips.Count == 2 && clips[0].Start == start && clips[0].End == clips[1].Start &&
          clips[1].End == start.AddSeconds(3.2), "Use video duration, not synthetic encoding time");
    Check(ReferenceEquals(clips[0], catalog.Scan(directory, null)[0]), "Cache unchanged clips");
    using (File.Open(second, FileMode.Open, FileAccess.Write, FileShare.ReadWrite))
        Check(catalog.Scan(directory, null).Single().Path == first, "Exclude a writer even on cache hits");
    File.SetLastWriteTimeUtc(first, DateTime.UtcNow.AddHours(-1));
    Check(!ReferenceEquals(clips[0], catalog.Scan(directory, null)[0]), "Reprobe after timestamp change");
    File.Delete(first);
    Check(catalog.Scan(directory, null).Single().Path == second, "Drop removed clips from the catalog");
    Console.WriteLine("Catalog tests passed.");
}
