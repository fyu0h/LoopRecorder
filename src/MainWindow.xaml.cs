using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using LoopRecorder.Capture;
using LoopRecorder.Playback;
using LoopRecorder.Storage;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace LoopRecorder;

public partial class MainWindow : Window
{
    private const long GB = 1024L * 1024 * 1024;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly Stopwatch _elapsed = new();
    private TimeSpan _written;
    private long _measuredPerHour;
    private readonly DispatcherTimer _idleRefresh = new() { Interval = TimeSpan.FromSeconds(30) };
    private readonly Line[] _ticks = new Line[60];
    private static readonly Brush Teal = Paint("#59DEC3"), Coral = Paint("#FF6071"),
        IdleTick = Paint("#53739F"), MajorTick = Paint("#96B6DF");
    private readonly string _hint;
    private CancellationTokenSource? _session;
    private StoreSnapshot? _snapshot;
    private ReplayWindow? _replay;
    private bool _closing, _started, _busy, _displayChanged;
    private int _deleted, _lastSecond = -1, _inspectVersion;
    private record Option<T>(T Value, string Title)
    {
        public override string ToString() => Title;
    }
    private static Brush Paint(string hex)
    {
        var brush = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
        brush.Freeze();
        return brush;
    }

    public MainWindow()
    {
        InitializeComponent();
        Width = Math.Min(1, Math.Min((SystemParameters.WorkArea.Height - 12) / Height,
            (SystemParameters.WorkArea.Width - 12) / 826)) * 826;
        Height *= Width / 826;
        _hint = Note.Text;
        MakeDial();
        var saved = Preferences.Load();
        FolderPath.Text = saved.Directory;
        Pick(FpsSelect, new[] { 15, 24, 30, 60 }.Select(f => new Option<int>(f, $"{f} FPS")), saved.Fps);
        Pick(DurationSelect, new[] { 1, 3, 5, 10, 15, 20, 30, 60 }
            .Select(m => new Option<int>(m, $"{m} 分钟")), saved.Minutes);
        LoadScreens(saved.Display, saved.Height);
        ReserveBox.Text = saved.Reserve.ToString();
        CapacityBox.Text = saved.Capacity.ToString();
        CursorToggle.IsChecked = saved.Cursor;
        AudioToggle.IsChecked = saved.Audio;
        UpdateSummary();
        _timer.Tick += (_, _) => UpdateTimer();
        _idleRefresh.Tick += (_, _) => { if (_session == null && IsVisible) RefreshSpace(); };
        _idleRefresh.Start();
        Loaded += (_, _) => { RefreshSpace(); InitTray(); };
        Activated += (_, _) => { if (IsLoaded && _session == null && !_closing) RefreshSpace(); };
        SystemEvents.DisplaySettingsChanged += MonitorsChanged;
    }

    private static void Pick<T>(ComboBox box, System.Collections.Generic.IEnumerable<Option<T>> options, T target)
    {
        var items = options.ToArray();
        box.ItemsSource = items;
        box.SelectedItem = items.FirstOrDefault(i => Equals(i.Value, target)) ?? items.FirstOrDefault();
    }

    private static int Value(ComboBox box) => (box.SelectedItem as Option<int>)?.Value ?? 0;
    private Forms.Screen? CurrentScreen => (DisplaySelect.SelectedItem as Option<Forms.Screen>)?.Value;
    private ScreenArea SelectedArea()
    {
        var screen = CurrentScreen ?? throw new InvalidOperationException("请先连接显示器。");
        var rect = screen.Bounds;
        return new(rect.X, rect.Y, rect.Width, rect.Height, DisplaySelect.Items.Count == 1);
    }

    private void LoadScreens(string device, int maxHeight)
    {
        var displays = Forms.Screen.AllScreens;
        var selected = displays.FirstOrDefault(d => d.DeviceName == device) ?? Forms.Screen.PrimaryScreen;
        if (selected == null) { DisplaySelect.ItemsSource = null; return; }
        Pick(DisplaySelect, displays.Select((d, i) =>
            new Option<Forms.Screen>(d, $"显示器 {i + 1}{(d.Primary ? "（主屏）" : "")}")), selected);
        LoadResolutions(maxHeight);
    }

    private void DisplayChanged(object sender, SelectionChangedEventArgs e) => LoadResolutions(Value(SizeSelect));

    private void LoadResolutions(int selected)
    {
        if (CurrentScreen == null) return;
        var region = SelectedArea();
        var heights = new[] { 0, 1440, 1080, 720 }.Where(h => h < region.Height);
        Pick(SizeSelect, heights.Select(h =>
        {
            var (x, y) = region.SizeAt(h);
            return new Option<int>(h, (h == 0 ? "原始  ·  " : "") + $"{x} × {y}");
        }), selected);
        UpdateSummary();
    }

    private void SummaryChanged(object sender, SelectionChangedEventArgs e) => UpdateSummary();
    private void UpdateSummary()
    {
        if (CurrentScreen == null || SizeSelect.SelectedIndex < 0 || DurationSelect.SelectedIndex < 0) return;
        var (x, y) = SelectedArea().SizeAt(Value(SizeSelect));
        CaptureSummary.Text = $"{x} × {y}    ·    {Value(FpsSelect)} FPS    ·    {((AudioToggle.IsChecked == true) ? "系统声音" : "无声")}";
        if (!_started) UpdateDial(0);
        UpdateForecast();
    }

    private void MakeDial()
    {
        for (int i = 0; i < 60; i++)
        {
            double a = Math.PI * i / 30;
            double r = i % 5 == 0 ? 52 : 57;
            var tick = new Line
            {
                X1 = 174 + r * Math.Sin(a), Y1 = 82 - r * Math.Cos(a),
                X2 = 174 + 63 * Math.Sin(a), Y2 = 82 - 63 * Math.Cos(a),
                StrokeThickness = i % 5 == 0 ? 2.5 : 1.6,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round
            };
            Dial.Children.Add(tick);
            _ticks[i] = tick;
        }
    }

    private void UpdateDial(int seconds)
    {
        int length = Value(DurationSelect) * 60;
        if (length < 1) return;
        int remaining = length - seconds % length;
        DialTime.Text = $"{remaining / 60:00}:{remaining % 60:00}";
        DialCaption.Text = _started ? "本段剩余" : "分段时长";
        var index = (length - remaining) * 60 / length;
        for (int i = 0; i < 60; i++)
            _ticks[i].Stroke = i == index ? Coral : i < index ? Teal : i % 5 == 0 ? MajorTick : IdleTick;
    }

    private void UpdateTimer()
    {
        var duration = _written + _elapsed.Elapsed;
        int seconds = (int)duration.TotalSeconds;
        if (_lastSecond == seconds) return;
        _lastSecond = seconds;
        TimerLabel.Text = $"{(int)duration.TotalHours:00}:{duration.Minutes:00}:{duration.Seconds:00}";
        UpdateDial(seconds);
        if (_tray != null) _tray.Text = "循环录屏  ·  录制中  " + TimerLabel.Text;
    }

    private static string FormatSize(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:0.#} KB",
        < GB => $"{bytes / (1024.0 * 1024):0.#} MB",
        _ => $"{bytes / (double)GB:0.##} GB"
    };

    private void CapacityChanged(object sender, TextChangedEventArgs e) => DrawSpace();

    private static string DurationText(double hours)
    {
        long minutes = (long)Math.Round(hours * 60);
        if (minutes < 1) return "不足 1 分钟";
        if (minutes < 60) return $"{minutes} 分钟";
        if (minutes >= 24 * 60) return $"{minutes / 1440} 天 {minutes % 1440 / 60} 小时";
        return $"{minutes / 60} 小时 {minutes % 60} 分钟";
    }

    private void UpdateForecast()
    {
        if (CurrentScreen == null || _snapshot == null || _snapshot.FreeBytes < 0 ||
            !int.TryParse(CapacityBox.Text, out int cap) || cap < 1 ||
            !int.TryParse(ReserveBox.Text, out int reserve) || reserve < 1 ||
            Value(DurationSelect) == 0 || Value(FpsSelect) == 0)
        {
            RetentionTime.Text = RotationTime.Text = HourlySize.Text = "—";
            ForecastPanel.ToolTip = null;
            return;
        }
        var (width, height) = SelectedArea().SizeAt(Value(SizeSelect));
        var rates = EncodingRates.Calculate(width, height, Value(FpsSelect), AudioToggle.IsChecked == true,
            Value(DurationSelect) * 60, cap * GB);
        bool measured = _started && _measuredPerHour > 0;
        long hourly = measured ? _measuredPerHour : rates.HourlyBytes;
        var forecast = StorageForecast.Calculate(hourly, cap * GB, _snapshot.TotalBytes, _snapshot.FreeBytes, reserve * GB);
        EstimateSource.Text = measured ? "按本次实测" : "按参数估算";
        HourlySize.Text = "约 " + FormatSize(hourly);
        RetentionTime.Text = forecast.RetainedHours <= 0 ? "空间不足" : DurationText(forecast.RetainedHours);
        var now = DateTime.Now;
        var next = now.AddHours(Math.Min(forecast.UntilRotationHours, 87600));
        RotationTime.Text = forecast.RetainedHours <= 0 ? "请调整存储设置"
            : forecast.UntilRotationHours == 0 ? "需要立即清理"
            : forecast.UntilRotationHours > 87600 ? "超过 10 年"
            : next.Date == now.Date ? $"今天 {next:HH:mm}"
            : next.Date == now.Date.AddDays(1) ? $"明天 {next:HH:mm}" : next.ToString("MM 月 dd 日 HH:mm");
        ForecastPanel.ToolTip = $"按持续录制估算，距清理旧片段还有 {DurationText(forecast.UntilRotationHours)}。\n" +
            "已扣除磁盘预留空间。录制 15 秒后按实际写入量更新，画面变化会影响估算。";
    }
    private void DrawSpace()
    {
        bool valid = int.TryParse(CapacityBox.Text, out int cap) && cap > 0;
        long bytes = _snapshot?.TotalBytes ?? 0;
        double ratio = valid ? (double)bytes / (cap * GB) : 0;
        UsedSpace.Text = FormatSize(bytes);
        TotalSpace.Text = valid ? $"/ {cap} GB" : "/ —";
        Percent.Text = !valid ? "—" : ratio is > 0 and < 0.01 ? "<1%" : $"{ratio:0%}";
        Bar.Width = Math.Min(1, ratio) * 337;
        Bar.Background = Percent.Foreground = ratio >= 0.95 ? Paint("#D56727") : (Brush)FindResource("Accent");
        FreeSpace.Text = _snapshot?.FreeBytes >= 0 ? $"磁盘可用  {FormatSize(_snapshot.FreeBytes)}" : "未读取到可用空间";
        ClipCount.Text = $"{_snapshot?.Count ?? 0} 个片段";
        UpdateForecast();
    }

    private async void RefreshSpace()
    {
        int version = ++_inspectVersion;
        var directory = FolderPath.Text;
        try
        {
            var snapshot = await Task.Run(() => new RecordingStore(directory).Inspect());
            if (version != _inspectVersion) return;
            _snapshot = snapshot;
            DrawSpace();
        }
        catch (Exception ex)
        {
            if (version != _inspectVersion) return;
            _snapshot = null;
            DrawSpace();
            FreeSpace.Text = "请检查录像目录或更改保存位置";
            FreeSpace.ToolTip = ex.Message;
        }
    }

    private Preferences ReadSettings()
    {
        if (!int.TryParse(CapacityBox.Text, out int capacity) || capacity is < 1 or > 99999)
            throw new ArgumentException("录像容量上限请填写 1 到 99999 之间的整数，单位为 GB。");
        if (!int.TryParse(ReserveBox.Text, out int reserve) || reserve is < 1 or > 99999)
            throw new ArgumentException("磁盘预留空间请填写 1 到 99999 之间的整数，单位为 GB。");
        return new Preferences
        {
            Directory = FolderPath.Text, Display = CurrentScreen?.DeviceName ?? "",
            Fps = Value(FpsSelect), Height = Value(SizeSelect), Minutes = Value(DurationSelect),
            Capacity = capacity, Reserve = reserve, Cursor = CursorToggle.IsChecked == true,
            Audio = AudioToggle.IsChecked == true
        };
    }

    private void BrowseClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "选择循环录像保存目录", Multiselect = false };
        if (Directory.Exists(FolderPath.Text)) dialog.InitialDirectory = FolderPath.Text;
        if (dialog.ShowDialog(this) != true) return;
        if (dialog.FolderName != FolderPath.Text) _replay?.Close();
        FolderPath.Text = dialog.FolderName;
        Note.Text = _hint;
        RefreshSpace();
    }

    private void OpenTimeline(object? sender, EventArgs e)
    {
        if (_replay == null)
        {
            _replay = new ReplayWindow(FolderPath.Text, () => _started ? _snapshot?.LatestFile : null);
            _replay.Closed += (_, _) => _replay = null;
            _replay.Show();
            return;
        }
        if (_replay.WindowState == WindowState.Minimized) _replay.WindowState = WindowState.Normal;
        _replay.Activate();
        _replay.Reload();
    }

    private void OpenFolder(object? sender, EventArgs e)
    {
        try
        {
            Directory.CreateDirectory(FolderPath.Text);
            Process.Start(new ProcessStartInfo(FolderPath.Text) { UseShellExecute = true, Verb = "open" });
        }
        catch (Exception ex) { Warn(ex.Message); }
    }

    private void Warn(string message)
    {
        ShowRecorder();
        MessageBox.Show(this, message, "循环录屏", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private void ToggleClick(object? sender, EventArgs e)
    {
        if (_busy || _closing || !IsEnabled) return;
        if (_session != null) Stop();
        else Start();
    }

    private void Stop()
    {
        SetButton("保存中…", true);
        Status.Text = "正在保存";
        _session?.Cancel();
    }

    private void SetButton(string text, bool busy)
    {
        _busy = busy;
        RecordButton.IsEnabled = !busy;
        RecordText.Text = text;
        RecordGlyph.CornerRadius = new CornerRadius(_session == null ? 8 : 2);
        if (_trayToggle != null)
        {
            _trayToggle.Enabled = !busy;
            _trayToggle.Text = text;
        }
    }

    private async void Start()
    {
        bool done = false;
        string? problem = null;
        _displayChanged = false;
        try
        {
            var p = ReadSettings();
            var screen = SelectedArea();
            var options = new RecorderOptions(p.Directory, p.Minutes * 60, p.Capacity * GB,
                p.Reserve * GB, p.Height, p.Fps, p.Cursor, p.Audio);
            p.Save();
            ++_inspectVersion;
            var session = new CancellationTokenSource();
            _session = session;
            _deleted = 0;
            _measuredPerHour = 0;
            _lastSecond = -1;
            SettingsPanel.IsEnabled = BrowseButton.IsEnabled = false;
            SetButton("正在启动…", true);
            Status.Text = "连接显示器";
            TimerLabel.Text = "00:00:00";
            Indicator.Fill = Paint("#F5C879");
            Note.Text = "录制期间设置已锁定。最小化可在系统托盘中继续录制。";
            var progress = new Progress<CaptureProgress>(item =>
            {
                if (_session != session) return;
                bool segmentsChanged = _snapshot?.LatestFile != item.Storage.LatestFile || item.Storage.Deleted > 0;
                _snapshot = item.Storage;
                _deleted += item.Storage.Deleted;
                if (item.Elapsed.TotalSeconds >= 15 && item.BytesWritten > 0)
                    _measuredPerHour = (long)(item.BytesWritten / item.Elapsed.TotalHours);
                DrawSpace();
                _written = item.Elapsed;
                _elapsed.Restart();
                UpdateTimer();
                if (session.IsCancellationRequested) return;
                if (!_started)
                {
                    _started = true;
                    SetButton("停止录制", false);
                    Indicator.Fill = Coral;
                    Status.Text = "录制中   ·   " + item.Encoder;
                    _timer.Start();
                    UpdateDial((int)item.Elapsed.TotalSeconds);
                    if (!IsVisible) _tray?.ShowBalloonTip(2000, "录制中", "循环录屏已开始。", Forms.ToolTipIcon.Info);
                }
                if (_deleted > 0) Note.Text = $"已自动清理 {_deleted} 个旧片段。录制期间设置已锁定。";
                if (segmentsChanged) _replay?.Reload();
            });
            await Task.Run(() => new Recorder().RecordAsync(options, screen, progress, session.Token));
            done = _started;
        }
        catch (Exception ex)
        {
            problem = ex.Message;
        }
        finally
        {
            bool attempted = _session != null;
            _timer.Stop();
            _elapsed.Stop();
            _session?.Dispose();
            _session = null;
            _started = false;
            SettingsPanel.IsEnabled = BrowseButton.IsEnabled = true;
            SetButton("开始录制", false);
            Indicator.Fill = Teal;
            Status.Text = done ? "录制已保存" : "准备就绪";
            if (!done) TimerLabel.Text = "00:00:00";
            Note.Text = _displayChanged ? "显示器配置已更改，录制已停止。请确认录制屏幕后重新开始。" : _hint;
            if (_tray != null) _tray.Text = "循环录屏";
            if (done && !IsVisible && !_closing)
                _tray?.ShowBalloonTip(2200, "录制已保存", FolderPath.Text, Forms.ToolTipIcon.Info);
            UpdateSummary();
            if (attempted)
            {
                RefreshSpace();
                if (!_closing) _replay?.Reload();
            }
            if (_closing) Close();
            else if (problem != null) Warn(problem);
        }
    }

    private void MonitorsChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(() =>
    {
        if (_closing) return;
        if (_session != null)
        {
            _displayChanged = true;
            Stop();
            Note.Text = "显示器配置已更改，正在保存录像。";
            ShowRecorder();
        }
        LoadScreens(CurrentScreen?.DeviceName ?? "", Value(SizeSelect));
    });

    private void DragTitle(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }
    private void Minimize(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void ExitClick(object sender, RoutedEventArgs e) => Close();

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_session != null)
        {
            e.Cancel = true;
            if (_closing) return;
            ShowRecorder();
            if (MessageBox.Show(this, "要停止录制、保存当前片段并退出吗？", "循环录屏",
                MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
            {
                _closing = true;
                Stop();
            }
            return;
        }
        _closing = true;
        _idleRefresh.Stop();
        SystemEvents.DisplaySettingsChanged -= MonitorsChanged;
        DisposeTray();
        try { ReadSettings().Save(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
    }
}
