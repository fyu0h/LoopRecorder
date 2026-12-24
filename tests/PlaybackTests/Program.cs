using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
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
            var start = DateTime.Today.AddDays(-1).Add(new TimeSpan(9, 46, 28));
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
            Console.WriteLine("PASS: latest clip paused, list playback, pause, gap handling, timeline seek, " +
                              "hover preview, live dragging, automatic next clip, time entry and cancellation.");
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
        // The final clip starts partway through its first wall-clock second, as real recordings do.
        File.SetCreationTime(paths[0], start);
        File.SetCreationTime(paths[1], start.AddSeconds(3));
        File.SetCreationTime(paths[2], start.AddSeconds(5.3));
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
            var card = (Border)window.FindName("PreviewCard");
            var preview = (Grid)window.FindName("PreviewSurface");
            var previewHint = (TextBlock)window.FindName("PreviewHint");
            var timeButton = (Button)window.FindName("TimeButton");
            var label = (TextBlock)window.FindName("TimeLabel");
            var editor = (TextBox)window.FindName("TimeEditor");
            var hint = (TextBlock)window.FindName("SeekHint");
            MediaElement? Video() => surface.Children.OfType<MediaElement>().SingleOrDefault();
            bool Loaded(int index) => clips.SelectedIndex == index &&
                Video() is { HasVideo: true, NaturalDuration.HasTimeSpan: true } media &&
                media.Source?.LocalPath == paths[index];
            double Seconds() => Video()?.Position.TotalSeconds ?? -1;
            // The three two-second recordings span 7.3 seconds including both gaps.
            double X(double seconds) => 8 + (timeline.ActualWidth - 16) * seconds / 7.3;
            bool PreviewAt(int index, double seconds) => card.IsVisible &&
                preview.Children.OfType<MediaElement>().SingleOrDefault() is { HasVideo: true } frame &&
                (frame.IsMuted || frame.Volume == 0) && frame.Source?.LocalPath == paths[index] &&
                Math.Abs(frame.Position.TotalSeconds - seconds) < 0.12;
            void TogglePlayback() => toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            void EditTime()
            {
                timeButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(editor.IsVisible && !timeButton.IsVisible && editor.Text == label.Text &&
                      editor.SelectedText == editor.Text, "Time entry should select the entire displayed time");
            }
            void Press(Key key)
            {
                // Route the key inside the test window without activating it or sending system input.
                var args = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window),
                    Environment.TickCount, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
                editor.RaiseEvent(args);
                Check(args.Handled, $"Time editor did not handle {key}");
            }
            void Submit(string value)
            {
                editor.Text = value;
                Press(Key.Enter);
            }

            await Until(() => clips.Items.Count == 3 && Loaded(2), "latest clip selected");
            await Task.Delay(350);
            Check(Loaded(2) && Seconds() < 0.2, "Latest clip should start paused");

            timeline.MovePointer(X(0.4));
            await Until(() => PreviewAt(0, 0.4), "muted preview of an earlier clip");
            timeline.MovePointer(X(1.4));
            await Until(() => PreviewAt(0, 1.4), "moving within the preview clip");
            timeline.MovePointer(X(6));
            timeline.MovePointer(X(0.3));
            timeline.MovePointer(X(3.7));
            await Until(() => PreviewAt(1, 0.7), "fast hover should show only the latest target");
            await Task.Delay(250);
            Check(PreviewAt(1, 0.7) && Loaded(2) && Seconds() < 0.2 && label.Text == "09:46:33",
                "Preview should hold one frame without seeking or selecting the main video");
            timeline.MovePointer(X(2.5));
            await Until(() => card.IsVisible && previewHint.IsVisible && previewHint.Text.Contains("录像") &&
                              !preview.Children.OfType<MediaElement>().Any(), "gap should not show a stale frame");
            timeline.MovePointer(X(0.8));
            timeline.LeavePointer();
            await Task.Delay(250);
            Check(!card.IsVisible && !preview.Children.OfType<MediaElement>().Any(),
                "Leaving should release the preview and discard pending requests");
            timeline.MovePointer(timeline.ActualWidth + 20);
            await Until(() => PreviewAt(2, 1.9), "right edge previews the last available frame");
            timeline.LeavePointer();

            // Yesterday's second clip runs from 09:46:31 up to, but not including, 09:46:33.
            EditTime();
            Submit("9:46:32");
            await Until(() => Loaded(1) && Math.Abs(Seconds() - 1) < 0.1, "one-digit hour seeks across clips");
            await Task.Delay(320);
            Check(!editor.IsVisible && timeButton.IsVisible && label.Text == "09:46:32" &&
                  Loaded(1) && Math.Abs(Seconds() - 1) < 0.1, "Typed seek should stay paused at the exact second");

            EditTime();
            Submit("09：46：33");
            await Until(() => Loaded(2) && Seconds() < 0.1, "full-width colons and partial first second");
            Check(label.Text == "09:46:33", "Should show the first available frame of that second");

            EditTime();
            foreach (var (value, expectedHint) in new[] { ("09:46:30", "没有录像"), ("9:46:60", "24 小时制"),
                         ("24:00:00", "24 小时制"), ("09:46:36", "没有录像") })
            {
                Submit(value);
                Check(editor.IsVisible && editor.SelectedText == value && hint.Text.Contains(expectedHint),
                    $"Expected a correctable time entry error for {value}");
                Check(Loaded(2) && Seconds() < 0.1, "Invalid time must not move playback");
            }
            Press(Key.Escape);
            Check(window.IsVisible && !editor.IsVisible && timeButton.IsVisible && label.Text == "09:46:33",
                "Escape should dismiss only the editor and restore the original time");

            timeline.BeginDrag(X(0.4));
            await Until(() => Loaded(0) && Math.Abs(Seconds() - 0.4) < 0.12, "seek on press");
            timeline.MovePointer(X(6.2));
            timeline.MovePointer(X(1.2));
            timeline.MovePointer(X(4.3));
            await Until(() => Loaded(1) && Math.Abs(Seconds() - 1.3) < 0.12, "live cross-clip drag before release");
            Check(timeline.Dragging && label.Text == "09:46:32", "Clock should follow the drag");
            timeline.MovePointer(X(6.6));
            timeline.EndDrag(X(0.6));
            timeline.LeavePointer();
            await Until(() => Loaded(0) && Math.Abs(Seconds() - 0.6) < 0.12, "release overrides pending drag");
            await Task.Delay(300);
            Check(!timeline.Dragging && Loaded(0) && Math.Abs(Seconds() - 0.6) < 0.12,
                "Dragging while paused should stay paused at the released position");
            timeline.BeginDrag(X(1.4));
            timeline.EndDrag(X(2.5));
            timeline.LeavePointer();
            await Until(() => Loaded(1) && Seconds() < 0.1, "release in a gap snaps to the next recording");

            timeline.BeginDrag(X(3.6));
            await Until(() => Math.Abs(Seconds() - 0.6) < 0.1, "drag to an earlier frame");
            timeline.MovePointer(X(6.6));
            Press(Key.Escape);
            await Task.Delay(220);
            Check(!timeline.Dragging && !card.IsVisible && Loaded(1) && Math.Abs(Seconds() - 0.6) < 0.1 &&
                  label.Text == "09:46:31", "Interrupted drag should discard the pending seek and keep time in sync");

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

            EditTime();
            Submit("09:46:29");
            Check(!editor.IsVisible && label.Text == "09:46:29", "Two-digit hour should be accepted");
            await Until(() => Loaded(0) && Seconds() > 1.2, "typed seek during playback should resume in first clip");

            timeline.BeginDrag(X(3.4));
            await Until(() => Loaded(1) && Math.Abs(Seconds() - 0.4) < 0.12, "drag during playback");
            await Task.Delay(300);
            Check(Loaded(1) && Math.Abs(Seconds() - 0.4) < 0.12, "Playback should pause while held");
            timeline.EndDrag(X(5.6));
            timeline.LeavePointer();
            await Until(() => Loaded(2) && Seconds() > 0.6, "release should resume previously playing video");
            timeline.BeginDrag(X(0.2));
            await Until(() => Loaded(0) && Math.Abs(Seconds() - 0.2) < 0.12, "pause on drag");
            timeline.LeavePointer();
            await Until(() => Loaded(0) && Seconds() > 0.45, "resume after losing capture while dragging");
            timeline.MovePointer(X(4.1));
            await Until(() => PreviewAt(1, 1.1), "preview while playing another clip");
            var before = Seconds();
            await Until(() => Loaded(0) && Seconds() > before + 0.2 && PreviewAt(1, 1.1),
                "hover should preserve playback and keep the preview paused");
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
