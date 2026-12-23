using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using LoopRecorder.Playback;
using LoopRecorder.Storage;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        var folder = Directory.CreateTempSubdirectory("循环录屏 回放100%-");
        try
        {
            var start = DateTime.Today.AddDays(-1).AddHours(12);
            var clips = GenerateClips(folder.FullName, start);
            // LoopRecorder.App queues its single-instance and main-window logic at construction.
            // Load the same theme in an isolated WPF host instead.
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri("/循环录屏;component/Theme.xaml", UriKind.Relative)
            });
            var frame = new DispatcherFrame();
            var test = app.Dispatcher.InvokeAsync(async () =>
            {
                try { await ExercisePlayer(folder.FullName, clips, start); }
                finally { frame.Continue = false; }
            }).Task.Unwrap();
            Dispatcher.PushFrame(frame);
            test.GetAwaiter().GetResult();
            app.Shutdown();
            Console.WriteLine("PASS: latest clip paused, list playback, pause, gap handling, timeline seek, automatic next clip.");
        }
        finally
        {
            if (folder.Parent?.FullName == Path.TrimEndingDirectorySeparator(Path.GetTempPath()) &&
                !folder.Attributes.HasFlag(FileAttributes.ReparsePoint))
                folder.Delete(recursive: true);
        }
    }

    private static string[] GenerateClips(string directory, DateTime start)
    {
        var info = new ProcessStartInfo("ffmpeg.exe")
        {
            UseShellExecute = false, CreateNoWindow = true,
            ArgumentList =
            {
                "-nostdin", "-loglevel", "error", "-f", "lavfi", "-i", "testsrc2=s=480x270:r=15:d=6",
                "-an", "-c:v", "libx264", "-preset", "veryfast", "-g", "30", "-bf", "0", "-sc_threshold", "0",
                "-pix_fmt", "yuv420p", "-f", "segment", "-segment_format", "mp4", "-segment_time", "2",
                "-reset_timestamps", "1", new RecordingStore(directory).CreatePattern()
            }
        };
        using var process = Process.Start(info) ?? throw new Exception("ffmpeg did not start");
        if (!process.WaitForExit(12000))
        {
            process.Kill();
            process.WaitForExit();
            throw new TimeoutException("ffmpeg did not finish generating clips");
        }
        var paths = Directory.GetFiles(directory, "*.mp4").Order(StringComparer.Ordinal).ToArray();
        Check(process.ExitCode == 0 && paths.Length == 3, "Expected three synthetic clips");
        // Leave a gap from second 2 to 3; the final two clips are contiguous.
        File.SetCreationTime(paths[0], start);
        File.SetCreationTime(paths[1], start.AddSeconds(3));
        File.SetCreationTime(paths[2], start.AddSeconds(5));
        return paths;
    }

    private static async Task ExercisePlayer(string directory, string[] paths, DateTime start)
    {
        var window = new ReplayWindow(directory, () => null)
        {
            ShowActivated = false, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000, Top = -10000
        };
        try
        {
            window.Show();
            var clips = (ListBox)window.FindName("Clips");
            var surface = (Grid)window.FindName("VideoSurface");
            var toggle = (Button)window.FindName("PlayButton");
            var timeline = (TimelineTrack)window.FindName("Timeline");
            MediaElement? Video() => surface.Children.OfType<MediaElement>().SingleOrDefault();
            bool Loaded(int index) => clips.SelectedIndex == index &&
                Video() is { HasVideo: true, NaturalDuration.HasTimeSpan: true } media &&
                media.Source?.LocalPath == paths[index];
            double Seconds() => Video()?.Position.TotalSeconds ?? -1;
            void TogglePlayback() => toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            await Until(() => clips.Items.Count == 3 && Loaded(2), "latest clip selected");
            await Task.Delay(350);
            Check(Loaded(2) && Seconds() < 0.2, "Latest clip should start paused");

            clips.SelectedIndex = 0;
            await Until(() => Loaded(0) && Seconds() > 0.2, "list selection starts playback");
            TogglePlayback();
            await Task.Delay(100);
            var paused = Seconds();
            await Task.Delay(320);
            Check(Loaded(0) && Math.Abs(Seconds() - paused) < 0.08, "Pause did not hold position");

            timeline.SeekTo(start.AddSeconds(2.5));
            await Until(() => Loaded(1) && Seconds() < 0.1, "gap snaps to next clip start");
            timeline.SeekTo(start.AddSeconds(4.1));
            await Until(() => Loaded(1) && Math.Abs(Seconds() - 1.1) < 0.12, "timeline seek to second clip");
            await Task.Delay(300);
            Check(Loaded(1) && Math.Abs(Seconds() - 1.1) < 0.12, "Seek should remain paused");
            TogglePlayback();
            await Until(() => Loaded(1) && Seconds() > 1.3, "resume after seek");
            await Until(() => Loaded(2) && Seconds() > 0.2, "automatically play next clip");
        }
        finally { window.Close(); }
    }

    private static async Task Until(Func<bool> ready, string operation)
    {
        var clock = Stopwatch.StartNew();
        while (!ready())
        {
            if (clock.Elapsed > TimeSpan.FromSeconds(7)) throw new TimeoutException(operation);
            await Task.Delay(30);
        }
    }

    private static void Check(bool passed, string message)
    {
        if (!passed) throw new InvalidOperationException(message);
    }
}
