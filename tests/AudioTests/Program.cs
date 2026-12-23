using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using System.Text.Json;
using LoopRecorder.Audio;
using LoopRecorder.Capture;
using NAudio.Wave;

using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
var token = timeout.Token;
await CheckCancellation(false, token);
await CheckCancellation(true, token);

var folder = Directory.CreateTempSubdirectory("LoopRecorder-Audio-");
try
{
    await using var audio = new SystemAudioPipe(new SyntheticCapture(silent: false));
    var pump = audio.RunAsync(token);
    var options = new RecorderOptions(folder.FullName, 1, 1L << 30, 0, 240, 20, false, true);
    string pattern = Path.Combine(folder.FullName.Replace("%", "%%"), "clip-%04d.mp4");
    var command = Ffmpeg.Command(options, new ScreenArea(0, 0, 320, 240, true),
        CaptureMode.Software, pattern, audio.PipePath, info =>
        {
            foreach (var arg in new[] { "-stats_period", "0.1", "-re", "-readrate_initial_burst", "0.01", "-f", "lavfi",
                                       "-i", "testsrc2=size=320x240:rate=20" })
                info.ArgumentList.Add(arg);
        });
    await Run(command, token, stopMidSegment: true);
    // FFmpeg closes its pipe reader on exit.
    try { await pump.WaitAsync(token); }
    catch (IOException) { }

    var files = folder.GetFiles("clip-*.mp4").OrderBy(f => f.Name).ToArray();
    Check(files.Length >= 3, "Expected two complete clips and a final clip");
    foreach (var file in files)
    {
        var probe = new ProcessStartInfo("ffprobe.exe")
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            ArgumentList = { "-v", "error", "-count_frames", "-show_entries",
                "stream=codec_name,duration,nb_read_frames", "-of", "json", file.FullName }
        };
        using var json = JsonDocument.Parse(await Run(probe, token));
        var tracks = json.RootElement.GetProperty("streams").EnumerateArray().ToDictionary(
            s => s.GetProperty("codec_name").GetString()!);
        var video = tracks["h264"];
        Console.WriteLine($"{file.Name} video {Duration(video):F3} s, audio {(tracks.TryGetValue("aac", out var a) ? Duration(a) : 0):F3} s");
        Check(Frames(video) > 0 && Duration(video) is > 0 and <= 1.06, $"Invalid video in {file.Name}");
        if (file == files[^1]) continue; // A very short final clip can end before the next AAC packet.
        var audioTrack = tracks["aac"];
        Check(Frames(video) == options.Fps && Math.Abs(Duration(video) - 1) < 0.05 &&
              Frames(audioTrack) > 0 && Math.Abs(Duration(audioTrack) - 1) < 0.05,
              $"Expected one second of H.264 and AAC in {file.Name}");
    }
    Console.WriteLine($"PASS: silence, cancellation and {files.Length} synthetic A/V segments, including a clean stop.");
}
finally
{
    if (folder.Parent?.FullName == Path.TrimEndingDirectorySeparator(Path.GetTempPath()) &&
        !folder.Attributes.HasFlag(FileAttributes.ReparsePoint))
        folder.Delete(recursive: true);
}

static int Frames(JsonElement stream) =>
    int.Parse(stream.GetProperty("nb_read_frames").GetString()!, CultureInfo.InvariantCulture);
static double Duration(JsonElement stream) =>
    double.Parse(stream.GetProperty("duration").GetString()!, CultureInfo.InvariantCulture);

static async Task CheckCancellation(bool connect, CancellationToken token)
{
    using var stop = new CancellationTokenSource();
    await using var audio = new SystemAudioPipe(new SyntheticCapture(silent: true));
    var pump = audio.RunAsync(stop.Token);
    using var client = new NamedPipeClientStream(".", Path.GetFileName(audio.PipePath),
        PipeDirection.In, PipeOptions.Asynchronous);
    if (connect)
    {
        await client.ConnectAsync(token);
        var pcm = new byte[48000 * 2 * sizeof(float) / 4];
        await client.ReadExactlyAsync(pcm, token);
        Check(pcm.All(b => b == 0), "Expected zero samples when the source is silent");
        await Task.Delay(350, token); // Fill the pipe so the writer is blocked.
    }
    stop.Cancel();
    try { await pump.WaitAsync(token); }
    catch (OperationCanceledException) when (pump.IsCanceled) { return; }
    throw new InvalidOperationException("The audio pump ignored cancellation");
}

static async Task<string> Run(ProcessStartInfo info, CancellationToken token, bool stopMidSegment = false)
{
    using var process = Process.Start(info) ?? throw new IOException($"Could not start {info.FileName}");
    try
    {
        var errors = process.StandardError.ReadToEndAsync(token);
        if (stopMidSegment)
        {
            while (await process.StandardOutput.ReadLineAsync(token) is { } line)
                if (line.StartsWith("out_time_us=") && long.TryParse(line.AsSpan(12), out long us) && us >= 2_300_000)
                {
                    await process.StandardInput.WriteLineAsync("q");
                    break;
                }
        }
        var output = await process.StandardOutput.ReadToEndAsync(token);
        await process.WaitForExitAsync(token);
        Check(process.ExitCode == 0, $"{info.FileName} exited with {process.ExitCode}: {await errors}");
        return output;
    }
    finally
    {
        if (!process.HasExited)
        {
            process.Kill();
            await process.WaitForExitAsync();
        }
    }
}

static void Check(bool passed, string message)
{
    if (!passed) throw new InvalidOperationException(message);
}

sealed class SyntheticCapture(bool silent) : IWaveIn
{
    public WaveFormat WaveFormat { get; set; } = WaveFormat.CreateIeeeFloatWaveFormat(48000, 2);
    public event EventHandler<WaveInEventArgs>? DataAvailable;
    public event EventHandler<StoppedEventArgs>? RecordingStopped;
    private Timer? _timer;

    public void StartRecording()
    {
        if (silent) return;
        var samples = new float[2400 * 2];
        for (int i = 0; i < samples.Length; i += 2)
            samples[i] = samples[i + 1] = 0.5f * MathF.Sin(MathF.PI * i / 48); // 1 kHz, 50 ms.
        var pcm = new byte[samples.Length * sizeof(float)];
        Buffer.BlockCopy(samples, 0, pcm, 0, pcm.Length);
        var data = new WaveInEventArgs(pcm, pcm.Length);
        _timer = new Timer(_ => DataAvailable?.Invoke(this, data), null, 50, 50);
    }

    public void StopRecording()
    {
        _timer?.Dispose();
        RecordingStopped?.Invoke(this, new StoppedEventArgs());
    }

    public void Dispose() => _timer?.Dispose();
}
