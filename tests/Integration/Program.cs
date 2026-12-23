using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using LoopRecorder.Capture;
using LoopRecorder.Storage;

const long gb = 1L << 30;
var rates = EncodingRates.Calculate(2560, 1600, 30, false, 300, 20 * gb);
Check(rates.HourlyBytes == 4608000000, "30 FPS estimate at 2560x1600");
Check(EncodingRates.Calculate(2560, 1600, 30, true, 300, 20 * gb).HourlyBytes - rates.HourlyBytes
    == 72000000, "AAC bitrate must be included");
var full = StorageForecast.Calculate(rates.HourlyBytes, 20 * gb, 0, 80 * gb, 2 * gb);
Check(Math.Round(full.RetainedHours * 60) == 280, "Default retention expected to be 4h40");
var limited = StorageForecast.Calculate(2 * gb, 20 * gb, 6 * gb, 5 * gb, 2 * gb);
Check(limited is { RetainedHours: 4.5, UntilRotationHours: 1.5 }, "Account for used and reserved space");
Console.WriteLine("PASS: hourly size, audio, retention and next rotation estimates.");

var folder = Directory.CreateTempSubdirectory("循环 100% 回归-");
try
{
    const int capacity = 4 * 1024 * 1024;
    var store = new RecordingStore(folder.FullName);
    string pattern = store.CreatePattern().Replace("%%", "%");
    string first = Seed(1), second = Seed(2);
    string other = Path.Combine(folder.FullName, "我的录像.mp4");
    File.WriteAllText(other, "保留");

    // The two old segments exactly fill the quota. A new clip should evict only the older one.
    string Seed(int index)
    {
        string path = pattern.Replace("%06d", index.ToString("D6", CultureInfo.InvariantCulture));
        using (var output = File.Create(path)) output.SetLength(capacity / 2);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(index - 3));
        return path;
    }

    var recorder = new Recorder(info =>
    {
        foreach (var arg in new[] { "-re", "-f", "lavfi", "-i", "testsrc2=size=640x360:rate=15" })
            info.ArgumentList.Add(arg);
    });
    var options = new RecorderOptions(folder.FullName, 2, capacity, 0, 180, 15, false, false);
    var screen = new ScreenArea(0, 0, 640, 360, true);
    bool longRun = args.Contains("--long");
    using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(longRun ? 23 : 8));
    var progress = new ProbeProgress(stop, longRun ? 16 : 4.6);
    await Task.Run(() => recorder.RecordAsync(options, screen, progress, stop.Token))
        .WaitAsync(TimeSpan.FromSeconds(longRun ? 28 : 12));

    Check(stop.IsCancellationRequested && progress.Started, "Expected a running encoder and a clean stop");
    Check(!File.Exists(first) && File.Exists(second), "Expected only the oldest segment to be removed");
    Check(File.ReadAllText(other) == "保留", "Unrelated file changed");
    var clips = Directory.GetFiles(folder.FullName, "*.mp4")
        .Except(new[] { other, second }).Order(StringComparer.Ordinal).ToArray();
    var state = store.Inspect();
    Check(clips.Length >= 3 && state.Count == clips.Length + 1, "Missing recorded segments");
    Check(state.TotalBytes <= capacity, "Quota exceeded");
    Check(progress.BytesWritten == clips.Sum(c => new FileInfo(c).Length),
        "Measured output should exclude old files and account for automatic deletion");
    if (longRun) Check(progress.MeasuredRate > 0, "Expected a measured hourly rate while recording");
    for (int i = 0; i < clips.Length; i++)
    {
        // An exclusive open verifies FFmpeg released even the last, partial MP4.
        using (var file = File.Open(clips[i], FileMode.Open, FileAccess.Read, FileShare.None))
            Check(file.Length > 0, "Empty clip");
        double seconds = await InspectClip(clips[i]);
        Check(seconds is > 0 and <= 2.1 && (i == clips.Length - 1 || seconds >= 1.9),
            $"Unexpected duration {seconds} in {clips[i]}");
    }
    Console.WriteLine($"PASS: {clips.Length} H.264 clips, 320x180, 2 s segmentation, oldest-first rotation and clean stop.");
}
finally
{
    if (folder.Parent?.FullName == Path.TrimEndingDirectorySeparator(Path.GetTempPath()) &&
        !folder.Attributes.HasFlag(FileAttributes.ReparsePoint))
        folder.Delete(recursive: true);
}

static async Task<double> InspectClip(string file)
{
    var info = new ProcessStartInfo("ffprobe.exe")
    {
        UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
        ArgumentList = { "-v", "error", "-show_entries", "stream=codec_name,width,height,duration", "-of", "json", file }
    };
    using var process = Process.Start(info) ?? throw new Exception("ffprobe failed to start");
    var output = process.StandardOutput.ReadToEndAsync();
    try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(3)); }
    catch (TimeoutException) { process.Kill(); throw; }
    Check(process.ExitCode == 0, $"ffprobe rejected {file}");
    using var data = JsonDocument.Parse(await output);
    var video = data.RootElement.GetProperty("streams").EnumerateArray().Single();
    Check(video.GetProperty("codec_name").GetString() == "h264" &&
          video.GetProperty("width").GetInt32() == 320 && video.GetProperty("height").GetInt32() == 180,
          "Unexpected codec or output dimensions");
    return double.Parse(video.GetProperty("duration").GetString()!, CultureInfo.InvariantCulture);
}

static void Check(bool passed, string message)
{
    if (!passed) throw new InvalidOperationException(message);
}

sealed class ProbeProgress(CancellationTokenSource stop, double duration) : IProgress<CaptureProgress>
{
    public bool Started { get; private set; }
    public long BytesWritten { get; private set; }
    public double MeasuredRate { get; private set; }

    public void Report(CaptureProgress value)
    {
        BytesWritten = value.BytesWritten;
        if (value.Elapsed > TimeSpan.Zero) Started = true;
        if (!stop.IsCancellationRequested && value.Elapsed.TotalSeconds >= 15)
            MeasuredRate = BytesWritten / value.Elapsed.TotalHours;
        if (value.Elapsed.TotalSeconds >= duration) stop.Cancel();
    }
}
