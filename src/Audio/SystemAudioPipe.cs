using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Threading;
using System.Threading.Tasks;
using NAudio.Wave;

namespace LoopRecorder.Audio;

internal sealed class SystemAudioPipe : IAsyncDisposable
{
    private readonly IWaveIn _capture;
    private readonly NamedPipeServerStream _pipe;
    private readonly CancellationTokenSource _stop = new();
    private Task? _run;
    private volatile Exception? _captureError;

    public string PipePath { get; }

    public SystemAudioPipe() : this(OpenLoopback()) { }

    internal SystemAudioPipe(IWaveIn capture)
    {
        _capture = capture;
        string name = $"LoopRecorder-{Guid.NewGuid():N}";
        PipePath = @"\\.\pipe\" + name;
        try
        {
            _pipe = new NamedPipeServerStream(name, PipeDirection.Out, 1, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, 0, 65536);
        }
        catch
        {
            capture.Dispose();
            throw;
        }
    }

    private static IWaveIn OpenLoopback()
    {
        try
        {
            return new WasapiLoopbackCapture { WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(48000, 2) };
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException("找不到可用的默认播放设备，请检查声音设置或关闭系统声音录制。", ex);
        }
    }

    public Task RunAsync(CancellationToken token)
    {
        if (_run != null) throw new InvalidOperationException("音频管道已启动。");
        return _run = PumpAsync(token);
    }

    private async Task PumpAsync(CancellationToken token)
    {
        // 发生设备故障时立即向 FFmpeg 发送 EOF，避免其一直等待读取音频。
        await using var output = _pipe.ConfigureAwait(false);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, _stop.Token);
        var ct = linked.Token;
        await _pipe.WaitForConnectionAsync(ct).ConfigureAwait(false);

        // 播放设备静音时 WASAPI 可能没有回调，ReadFully 会将缺少的样本填零。
        var samples = new BufferedWaveProvider(_capture.WaveFormat)
        {
            BufferDuration = TimeSpan.FromMilliseconds(500),
            DiscardOnBufferOverflow = true,
            ReadFully = true
        };
        _capture.DataAvailable += (_, e) => samples.AddSamples(e.Buffer, 0, e.BytesRecorded);
        _capture.RecordingStopped += (_, e) => _captureError = e.Exception ?? new IOException("播放设备已停止。");
        try
        {
            _capture.StartRecording();
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException("系统声音录制启动失败，请检查默认播放设备。", ex);
        }

        try
        {
            // 预留一次 WASAPI 回调的延迟，根据实际经过的时间发送样本，避免长时间录制积累时差。
            const int frameMs = 20, prebufferMs = 60;
            var frame = new byte[samples.WaveFormat.AverageBytesPerSecond * frameMs / 1000];
            var clock = Stopwatch.StartNew();
            long sent = 0;
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(frameMs));
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                if (_captureError is { } error)
                    throw new InvalidOperationException("系统声音录制中断，请检查默认播放设备。", error);

                long due = (clock.ElapsedMilliseconds - prebufferMs) / frameMs;
                while (sent < due)
                {
                    samples.Read(frame, 0, frame.Length);
                    await _pipe.WriteAsync(frame, ct).ConfigureAwait(false);
                    sent++;
                }
            }
        }
        finally
        {
            _capture.StopRecording();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_stop.IsCancellationRequested) return;
        _stop.Cancel();
        if (_run != null)
            await _run.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        else
            await _pipe.DisposeAsync().ConfigureAwait(false);
        _capture.Dispose();
        _stop.Dispose();
    }
}
