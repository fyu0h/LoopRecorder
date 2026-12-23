using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;

namespace LoopRecorder.Capture;

internal sealed record RecorderOptions(string Directory, int SegmentSeconds, long MaxBytes, long ReserveBytes,
    int MaxHeight, int Fps, bool IncludeCursor, bool IncludeAudio);

internal sealed record ScreenArea(int X, int Y, int Width, int Height, bool SingleDisplay)
{
    public (int Width, int Height) SizeAt(int maxHeight)
    {
        double ratio = maxHeight > 0 ? Math.Min(1.0, (double)maxHeight / Height) : 1;
        return ((int)(Width * ratio) & ~1, (int)(Height * ratio) & ~1);
    }
}

internal enum CaptureMode { Direct, Nvidia, Software }

internal static class Ffmpeg
{
    private static string Find()
    {
        var local = Path.Combine(AppContext.BaseDirectory, "ffmpeg.exe");
        if (File.Exists(local)) return local;
        foreach (string path in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
        {
            string dir = path.Trim().Trim('"');
            if (!Path.IsPathFullyQualified(dir)) continue;
            string exe = Path.Combine(dir, "ffmpeg.exe");
            if (File.Exists(exe)) return exe;
        }
        throw new FileNotFoundException("找不到 ffmpeg.exe，请将 FFmpeg 8.1 的可执行文件放在程序旁边。");
    }

    public static ProcessStartInfo Command(RecorderOptions options, ScreenArea screen, CaptureMode mode,
        string pattern, string? pipe, Action<ProcessStartInfo>? configureVideoInput)
    {
        var info = new ProcessStartInfo(Find())
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardErrorEncoding = System.Text.Encoding.UTF8
        };
        void Add(params object[] args)
        {
            foreach (var arg in args) info.ArgumentList.Add(Convert.ToString(arg, CultureInfo.InvariantCulture)!);
        }

        Add("-hide_banner", "-loglevel", "warning", "-nostats", "-stats_period", "0.5", "-progress", "pipe:1");
        int cursor = options.IncludeCursor ? 1 : 0, fps = options.Fps;
        var (width, height) = screen.SizeAt(options.MaxHeight);
        var rates = EncodingRates.Calculate(width, height, fps, pipe != null, options.SegmentSeconds, options.MaxBytes);
        bool resize = width != screen.Width || height != screen.Height;
        // ddagrab 编号仅在单屏时无歧义。多屏使用用户选中屏幕的物理坐标。
        if (configureVideoInput != null)
            configureVideoInput(info);
        else if (mode == CaptureMode.Direct)
            Add("-f", "lavfi", "-i", $"ddagrab=output_idx=0:draw_mouse={cursor}:framerate={fps}:dup_frames=1");
        else
            Add("-f", "gdigrab", "-draw_mouse", cursor, "-framerate", fps, "-offset_x", screen.X,
                "-offset_y", screen.Y, "-video_size", $"{screen.Width}x{screen.Height}", "-i", "desktop");

        if (pipe != null)
            Add("-thread_queue_size", 256, "-f", "f32le", "-ar", 48000, "-ac", 2, "-probesize", 32,
                "-analyzeduration", 0, "-i", pipe);

        Add("-map", "0:v:0");
        if (pipe != null)
            Add("-map", "1:a:0", "-c:a", "aac", "-b:a", $"{rates.AudioKbps}k");
        else
            Add("-an");

        // 全分辨率直录时画面留在 GPU。需要缩放时使用兼容性较好的软件缩放。
        if (mode != CaptureMode.Direct || resize)
        {
            string filter = mode == CaptureMode.Direct ? "hwdownload,format=bgra," : "";
            if (resize) filter += $"scale={width}:{height}:flags=fast_bilinear,setsar=1,";
            Add("-vf", filter + "format=yuv420p");
        }
        int peak = rates.PeakKbps;
        if (mode == CaptureMode.Software)
            Add("-c:v", "libx264", "-preset", "veryfast", "-tune", "zerolatency", "-crf", 23, "-sc_threshold", 0);
        else
            Add("-c:v", "h264_nvenc", "-preset", "p3", "-tune", "ll", "-rc", "vbr", "-cq", 23,
                "-b:v", $"{rates.TargetKbps}k", "-forced-idr", 1);
        Add("-maxrate", $"{peak}k", "-bufsize", $"{peak}k", "-g", fps * 2, "-bf", 0,
            "-r", fps, "-fps_mode", "cfr", "-force_key_frames", $"expr:gte(t,n_forced*{options.SegmentSeconds})",
            "-f", "segment", "-segment_time", options.SegmentSeconds, "-segment_time_delta", 0.5 / fps, "-segment_format", "mp4",
            "-reset_timestamps", 1, pattern);
        return info;
    }
}
