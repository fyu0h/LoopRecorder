using System;

namespace LoopRecorder.Capture;

// 编码器使用十进制 kbit/s，界面沿用 Windows 容量单位（1 GB = 1024³ 字节）。
internal readonly record struct EncodingRates(int TargetKbps, int PeakKbps, int AudioKbps)
{
    public long HourlyBytes => (TargetKbps + AudioKbps) * 1000L * 3600 / 8;

    public static EncodingRates Calculate(int width, int height, int fps, bool audio, int seconds, long capacity)
    {
        var target = Math.Clamp((int)(width * (double)height * .0025 * Math.Sqrt(fps / 30.0)), 1000, 24000);
        var sound = audio ? 160 : 0;
        // 限制峰值，给单个长分段预留音频和封装开销。
        long budget = (long)(capacity * .85 * 8 / 1000 / seconds) - sound;
        int peak = (int)Math.Clamp(budget, 400, target * 2L);
        return new(Math.Min(target, peak), peak, sound);
    }
}

internal readonly record struct StorageForecast(double RetainedHours, double UntilRotationHours)
{
    public static StorageForecast Calculate(long hourlyBytes, long capacity, long used, long free, long reserve)
    {
        long remaining = Math.Min(capacity - used, free - reserve);
        return new(Math.Max(0, used + remaining) / (double)hourlyBytes, Math.Max(0, remaining) / (double)hourlyBytes);
    }
}
