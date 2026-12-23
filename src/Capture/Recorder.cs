using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using LoopRecorder.Audio;
using LoopRecorder.Storage;

namespace LoopRecorder.Capture;

internal sealed record CaptureProgress(StoreSnapshot Storage, string Encoder, TimeSpan Elapsed, long BytesWritten);

internal sealed class Recorder(Action<ProcessStartInfo>? configureVideoInput = null)
{
    private static IEnumerable<CaptureMode> Modes(bool singleDisplay, bool synthetic)
    {
        if (!synthetic && File.Exists(Path.Combine(Environment.SystemDirectory, "nvEncodeAPI64.dll")))
        {
            if (singleDisplay) yield return CaptureMode.Direct;
            yield return CaptureMode.Nvidia;
        }
        yield return CaptureMode.Software;
    }

    public async Task RecordAsync(RecorderOptions options, ScreenArea screen,
        IProgress<CaptureProgress> progress, CancellationToken token)
    {
        var store = new RecordingStore(options.Directory);
        var snapshot = store.Inspect();
        if (snapshot.FreeBytes < 0)
            throw new IOException("读取磁盘可用空间失败，请更换录像目录。");
        if (snapshot.FreeBytes + snapshot.TotalBytes <= options.ReserveBytes ||
            snapshot.FreeBytes < 16 * 1024 * 1024)
            throw new IOException("磁盘空间不足，请释放空间、调低预留值或更换录像目录。");

        foreach (var mode in Modes(screen.SingleDisplay, configureVideoInput != null))
        {
            if (token.IsCancellationRequested) return;
            try
            {
                await CaptureAsync(options, screen, mode, store, snapshot.TotalBytes, progress, token);
                return;
            }
            catch (EncoderStartException) when (mode != CaptureMode.Software)
            {
                // 仅在第一帧之前尝试下一个采集方式，录制中断时提示用户。
            }
        }
    }

    private sealed class EncoderStartException(string message) : Exception(message);

    private async Task CaptureAsync(RecorderOptions options, ScreenArea screen, CaptureMode mode,
        RecordingStore store, long originalBytes, IProgress<CaptureProgress> progress, CancellationToken token)
    {
        string pattern = store.CreatePattern();
        await using var audio = options.IncludeAudio ? new SystemAudioPipe() : null;
        using var job = new RecordingJob();
        using var process = new Process
        {
            StartInfo = Ffmpeg.Command(options, screen, mode, pattern, audio?.PipePath, configureVideoInput)
        };
        string encoder = mode == CaptureMode.Software ? "CPU" : "NVENC";
        var messages = new Queue<string>();
        long lastFrame = 0;
        long removedBytes = 0;
        void Report(StoreSnapshot state, long frames)
        {
            removedBytes += state.DeletedBytes;
            progress.Report(new(state, encoder, TimeSpan.FromSeconds((double)frames / options.Fps),
                Math.Max(0, state.TotalBytes + removedBytes - originalBytes)));
        }
        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data is { } line && line.StartsWith("frame=", StringComparison.Ordinal)
                && long.TryParse(line.AsSpan(6), out long frame))
                Interlocked.Exchange(ref lastFrame, frame);
        };
        process.ErrorDataReceived += (_, e) =>
        {
            if (string.IsNullOrWhiteSpace(e.Data)) return;
            lock (messages)
            {
                if (messages.Count >= 8) messages.Dequeue();
                messages.Enqueue(e.Data);
            }
        };
        string Detail()
        {
            lock (messages) return string.Join(Environment.NewLine, messages);
        }

        var audioTask = audio?.RunAsync(CancellationToken.None);
        var clock = Stopwatch.StartNew();
        bool started = false;
        long observedFrame = 0, lastUpdateMs = 0, lastSweepMs = -2000;
        process.Start();
        try
        {
            job.Attach(process);
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            var exited = process.WaitForExitAsync();
            while (!token.IsCancellationRequested)
            {
                if (exited.IsCompleted)
                {
                    await exited;
                    if (audioTask?.Exception?.InnerException is InvalidOperationException audioError) throw audioError;
                    if (!started) throw new EncoderStartException("录屏启动失败，请检查显示器和录像目录。\n" + Detail());
                    throw new IOException("录屏进程意外结束，请检查显示器或磁盘状态。\n" + Detail());
                }
                if (audioTask?.IsCompleted == true)
                {
                    if (await Task.WhenAny(exited, Task.Delay(200)) == exited) continue;
                    await audioTask;
                    throw new IOException("系统声音已中断。");
                }

                long ms = clock.ElapsedMilliseconds;
                long frame = Interlocked.Read(ref lastFrame);
                if (frame != observedFrame)
                {
                    observedFrame = frame;
                    lastUpdateMs = ms;
                }
                if (ms - lastUpdateMs > 12000)
                {
                    if (!started) throw new EncoderStartException("等待画面超时，请检查显示器。\n" + Detail());
                    throw new IOException("画面已中断超过 12 秒，录制已停止。请检查显示器连接或锁屏状态。");
                }
                if (frame > 0 && ms - lastSweepMs >= 1500)
                {
                    started = true;
                    var state = store.Enforce(options.MaxBytes, options.ReserveBytes, pattern);
                    Report(state, frame);
                    if (state.FreeBytes < 0)
                        throw new IOException("读不到磁盘剩余空间，已停止录制。");
                    if (state.LimitReached)
                        throw new IOException("已达到存储限制，当前片段或占用中的文件无法清理。请调大上限或缩短分段。");
                    lastSweepMs = ms;
                }
                await Task.WhenAny(exited, Task.Delay(200, token));
            }
        }
        finally
        {
            await StopProcessAsync(process);
        }
        if (started)
        {
            if (process.ExitCode != 0)
                throw new IOException("录屏进程退出异常，请检查最后一个片段。\n" + Detail());
            var state = store.Enforce(options.MaxBytes, options.ReserveBytes, pattern);
            Report(state, Interlocked.Read(ref lastFrame));
            if (state.LimitReached)
                throw new IOException("剩余录像已达存储限制，请调整分段时长或空间上限。");
        }
    }

    private static async Task StopProcessAsync(Process process)
    {
        if (process.HasExited) return;
        try
        {
            await process.StandardInput.WriteLineAsync("q");
            await process.StandardInput.FlushAsync();
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException) { }
        try
        {
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(6));
        }
        catch (TimeoutException)
        {
            if (!process.HasExited) process.Kill();
            await process.WaitForExitAsync();
            throw new IOException("编码器未响应，已结束进程，请检查最后一个录像片段。");
        }
    }
}
