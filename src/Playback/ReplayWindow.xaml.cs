using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using LoopRecorder.Storage;

namespace LoopRecorder.Playback;

public partial class ReplayWindow : Window
{
    private readonly string _directory;
    private readonly string _seekHint;
    private readonly Func<string?> _activeFile;
    private readonly ClipCatalog _catalog = new();
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromMilliseconds(120) };
    private IReadOnlyList<RecordingClip> _all = Array.Empty<RecordingClip>();
    private RecordingClip[] _day = Array.Empty<RecordingClip>();
    private RecordingClip? _clip;
    private MediaElement? _player;
    private bool _closed, _scanning, _rescan, _changing, _playing, _ready, _ended;
    // null 表示未编辑，其余值记录点击时间前的播放状态。
    private bool? _playAfterEdit;
    private TimeSpan _pending;
    private double _lastVolume = .65;
    private static readonly double[] Speeds = [.5, 1, 1.5, 2];
    private sealed record Day(DateTime Date)
    {
        public override string ToString() => Date.ToString("yyyy-MM-dd");
    }

    public ReplayWindow(string directory, Func<string?> activeFile)
    {
        _directory = directory;
        _activeFile = activeFile;
        InitializeComponent();
        _seekHint = SeekHint.Text;
        Width = Math.Min(Width, SystemParameters.WorkArea.Width - 32);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height - 36);
        Speed.ItemsSource = Speeds.Select(s => $"{s:0.#}×").ToArray();
        Speed.SelectedIndex = 1;
        Timeline.Seek += SeekTime;
        Timeline.PointerMoved += PreviewTime;
        Timeline.PointerLeft += LeaveTimeline;
        _frameTimer.Tick += (_, _) => UpdateFrame();
        _clock.Tick += (_, _) => SyncPosition();
        Loaded += (_, _) => Reload();
        Closed += (_, _) => { _closed = true; Timeline.LeavePointer(); ReleasePlayer(); };
        Controls.IsEnabled = LocateButton.IsEnabled = false;
    }

    internal async void Reload()
    {
        if (_closed) return;
        if (_scanning) { _rescan = true; return; }
        _scanning = true;
        try
        {
            do
            {
                _rescan = false;
                var active = _activeFile();
                var result = await Task.Run(() => _catalog.Scan(_directory, active));
                if (_closed) return;
                _all = result;
                FillDays(active != null);
            } while (_rescan);
        }
        catch (Exception ex)
        {
            if (!_closed) Info.Text = "读取失败，" + ex.Message;
        }
        finally { _scanning = false; }
    }

    private void FillDays(bool recording)
    {
        var dates = _all.SelectMany(c => new[] { c.Start.Date, c.End.AddTicks(-1).Date })
            .Distinct().OrderDescending().ToArray();
        var current = (Days.SelectedItem as Day)?.Date;
        _changing = true;
        Days.ItemsSource = dates.Select(d => new Day(d)).ToArray();
        Days.SelectedIndex = current.HasValue && dates.Contains(current.Value) ? Array.IndexOf(dates, current.Value)
            : dates.Length == 0 ? -1 : 0;
        _changing = false;
        Days.IsEnabled = Controls.IsEnabled = LocateButton.IsEnabled = dates.Length > 0;
        Info.Text = recording ? "正在录制，片段完成后自动加入回放" : "按时间连续播放已完成的片段";
        FillClips(true);
    }

    private DateTime Date => (Days.SelectedItem as Day)?.Date ?? DateTime.Today;
    private void FillClips(bool preserve)
    {
        var date = Date;
        _day = _all.Where(c => c.Start < date.AddDays(1) && c.End > date).ToArray();
        _changing = true;
        Clips.ItemsSource = _day.Select(c => new
        {
            c.Path, Range = $"{c.Start:HH:mm:ss} – {c.End:HH:mm:ss}",
            Length = $"{(int)c.Duration.TotalMinutes:00}:{c.Duration.Seconds:00}"
        }).ToArray();
        ListCount.Text = $"{_day.Length} 段";
        _changing = false;
        int keep = preserve && _clip != null ? Array.IndexOf(_day, _clip) : -1;
        Timeline.SetRange(date, _day, keep == -1);
        if (_day.Length == 0)
        {
            ReleasePlayer();
            _clip = null;
            TimeLabel.Text = "--:--:--";
            ShowPlaceholder("暂无可回放的片段", "完成一个录屏片段后，时间轴会显示在这里");
        }
        else if (keep >= 0) MarkSelected(keep);
        else Open(_day[^1], Max(_day[^1].Start, date), false);
    }

    private static DateTime Max(DateTime a, DateTime b) => a > b ? a : b;
    private void MarkSelected(int index)
    {
        _changing = true;
        Clips.SelectedIndex = index;
        if (index >= 0) Clips.ScrollIntoView(Clips.SelectedItem);
        _changing = false;
        int absolute = _clip == null ? -1 : Index(_clip);
        Previous.IsEnabled = absolute > 0;
        Next.IsEnabled = absolute >= 0 && absolute + 1 < _all.Count;
    }

    private int Index(RecordingClip clip)
    {
        for (int i = 0; i < _all.Count; i++) if (_all[i] == clip) return i;
        return -1;
    }

    private void ShowPlaceholder(string title, string hint)
    {
        EmptyTitle.Text = title;
        EmptyHint.Text = hint;
        Placeholder.Visibility = Visibility.Visible;
    }

    private void ReleasePlayer()
    {
        CloseTimeEditor();
        _clock.Stop();
        var old = _player;
        _player = null;
        _playing = _ready = _ended = false;
        PlayButton.Content = "\uE768";
        old?.Close();
        VideoSurface.Children.Clear();
    }

    private static TimeSpan Offset(RecordingClip clip, DateTime time)
    {
        var offset = time - clip.Start;
        if (offset < TimeSpan.Zero) return TimeSpan.Zero;
        if (offset >= clip.Duration - TimeSpan.FromTicks(1))
            return TimeSpan.FromSeconds(Math.Max(0, clip.Duration.TotalSeconds - .1));
        return offset;
    }

    private void Open(RecordingClip clip, DateTime time, bool play)
    {
        var offset = Offset(clip, time);
        bool reuse = _clip == clip && _player != null;
        if (!reuse) ReleasePlayer();
        _clip = clip;
        _pending = offset;
        _ended = false;
        _playing = play;
        SetDate(clip.Start + offset);
        if (!reuse || Clips.SelectedIndex < 0) MarkSelected(Array.IndexOf(_day, clip));
        Display(clip.Start + offset);
        if (reuse)
        {
            if (_ready) _player!.Position = offset;
            SetPlaying(play);
            return;
        }

        ShowPlaceholder("正在打开录像…", "");
        var media = new MediaElement
        {
            LoadedBehavior = MediaState.Manual, UnloadedBehavior = MediaState.Close,
            ScrubbingEnabled = true, IsMuted = true, Volume = Volume.Value
        };
        VideoSurface.Children.Add(media);
        _player = media;
        media.MediaOpened += (_, _) =>
        {
            if (_player != media) return;
            _ready = true;
            Placeholder.Visibility = Visibility.Collapsed;
            media.Pause();
            media.Position = _pending;
            media.IsMuted = Volume.Value == 0;
            SetPlaying(_playing);
            media.SpeedRatio = Speeds[Speed.SelectedIndex];
        };
        media.MediaEnded += (_, _) =>
        {
            if (_player != media || !_ready || Timeline.Dragging) return;
            if (_playing && Move(1, true)) return;
            _ended = true;
            SetPlaying(false);
            Display(clip.End.AddTicks(-1));
        };
        media.MediaFailed += (_, _) =>
        {
            if (_player != media) return;
            ReleasePlayer();
            ShowPlaceholder("该片段暂时无法播放", "文件可能已被循环清理，请刷新或选择其他片段。");
        };
        media.Source = new Uri(clip.Path, UriKind.Absolute);
        media.Play();
    }

    private void SetDate(DateTime time)
    {
        if (Date == time.Date) return;
        var day = Days.Items.OfType<Day>().FirstOrDefault(d => d.Date == time.Date);
        if (day == null) return;
        _changing = true;
        Days.SelectedItem = day;
        _changing = false;
        FillClips(true);
        Timeline.Fit();
    }

    private void Display(DateTime value)
    {
        TimeLabel.Text = value.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
        Timeline.SetPosition(value);
    }

    private void SyncPosition()
    {
        if (!_ready || _clip == null || _player == null || Timeline.Dragging) return;
        var pos = _clip.Start + _player.Position;
        if (pos >= _clip.End) pos = _clip.End.AddTicks(-1);
        SetDate(pos);
        Display(pos);
    }

    private void SetPlaying(bool play)
    {
        _playing = play;
        PlayButton.Content = play ? "\uE769" : "\uE768";
        if (!_ready || _player == null) return;
        if (play) { _player.Play(); _clock.Start(); }
        else { _clock.Stop(); _player.Pause(); }
    }

    private void Toggle()
    {
        if (_clip == null) return;
        if (_ended || _player == null) Open(_clip, _clip.Start, true);
        else SetPlaying(!_playing);
    }

    // 空白时段向前吸附到下一段，录制间隔不会被当作可播放的画面。
    private void SeekTime(DateTime target)
    {
        _frameTimer.Stop();
        bool play = _playAfterDrag ?? _playing;
        _playAfterDrag = null;
        if (_day.Length == 0) return;
        var clip = ClipAt(target)
            ?? _day.FirstOrDefault(c => c.Start >= target) ?? _day[^1];
        Open(clip, target, play);
    }

    private RecordingClip? ClipAt(DateTime time) =>
        _day.LastOrDefault(c => c.Start <= time && time < c.End);

    private void BeginTimeEdit(object sender, RoutedEventArgs e)
    {
        if (_clip == null || _playAfterEdit.HasValue) return;
        _playAfterEdit = _playing;
        if (_playing) SetPlaying(false);
        TimeEditor.Text = TimeLabel.Text;
        TimeButton.Visibility = Visibility.Collapsed;
        TimeEditor.Visibility = Visibility.Visible;
        SetTimeHint();
        TimeEditor.Focus();
        TimeEditor.SelectAll();
    }

    private void SetTimeHint(string? error = null)
    {
        Brush color = error == null ? (Brush)FindResource("Accent") : Brushes.Firebrick;
        TimeEditor.BorderBrush = SeekHint.Foreground = color;
        SeekHint.Text = error ?? "输入时间，如 9:46:32，回车定位，Esc 取消";
        if (error != null) TimeEditor.SelectAll();
    }

    private void TimeInputChanged(object sender, TextChangedEventArgs e)
    {
        if (_playAfterEdit.HasValue) SetTimeHint();
    }

    private void SubmitTime()
    {
        if (_playAfterEdit is not bool play) return;
        var text = TimeEditor.Text.Trim().Normalize(NormalizationForm.FormKC);
        if (!TimeOnly.TryParseExact(text, ["H:mm:ss", "HH:mm:ss"], CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var time))
        {
            SetTimeHint("请输入 24 小时制时间，例如 9:46:32");
            return;
        }

        var target = Date + time.ToTimeSpan();
        // 片段的创建时间带毫秒。若这一秒内才开始录制，定位到第一帧。
        var clip = ClipAt(target) ?? _day.FirstOrDefault(c => c.Start > target && c.Start < target.AddSeconds(1));
        if (clip == null)
        {
            SetTimeHint($"{target:HH:mm:ss} 没有录像，请输入其他时间");
            return;
        }
        CloseTimeEditor();
        Open(clip, target, play);
        TimeButton.Focus();
    }

    private void CloseTimeEditor()
    {
        if (!_playAfterEdit.HasValue) return;
        _playAfterEdit = null;
        TimeEditor.Visibility = Visibility.Collapsed;
        TimeButton.Visibility = Visibility.Visible;
        SeekHint.ClearValue(TextBlock.ForegroundProperty);
        SeekHint.Text = _seekHint;
    }

    private void CancelTimeEdit()
    {
        if (_playAfterEdit is not bool play) return;
        CloseTimeEditor();
        if (play) SetPlaying(true);
    }

    private void TimeEditorLostFocus(object sender, KeyboardFocusChangedEventArgs e) => CancelTimeEdit();

    private void CheckTimeEditFocus(object sender, MouseButtonEventArgs e)
    {
        if (_playAfterEdit.HasValue && !TimeEditor.IsMouseOver) CancelTimeEdit();
    }

    private bool Move(int step, bool play)
    {
        if (_clip == null) return false;
        int next = Index(_clip) + step;
        if (next < 0 || next >= _all.Count) return false;
        Open(_all[next], _all[next].Start, play);
        return true;
    }

    private void Skip(int seconds)
    {
        if (_clip == null || _player == null) return;
        int i = Index(_clip);
        double offset = (_ended ? _clip.Duration : _player.Position).TotalSeconds + seconds;
        while (i > 0 && offset < 0) offset += _all[--i].Duration.TotalSeconds;
        while (i < _all.Count - 1 && offset >= _all[i].Duration.TotalSeconds)
            offset -= _all[i++].Duration.TotalSeconds;
        Open(_all[i], _all[i].Start.AddSeconds(offset), _playing);
    }

    private void DayChanged(object sender, SelectionChangedEventArgs e) { if (!_changing) FillClips(false); }
    private void ClipChanged(object sender, SelectionChangedEventArgs e)
    {
        int i = Clips.SelectedIndex;
        if (!_changing && i >= 0) Open(_day[i], Max(_day[i].Start, Date), true);
    }
    private void SpeedChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_ready && _player != null && Speed.SelectedIndex >= 0) _player.SpeedRatio = Speeds[Speed.SelectedIndex];
    }
    private void VolumeChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (Sound == null) return;
        Sound.Content = e.NewValue == 0 ? "\uE74F" : "\uE767";
        if (_player == null) return;
        _player.Volume = e.NewValue;
        _player.IsMuted = e.NewValue == 0;
    }
    private void MuteClick(object sender, RoutedEventArgs e)
    {
        if (Volume.Value > 0) { _lastVolume = Volume.Value; Volume.Value = 0; }
        else Volume.Value = _lastVolume;
    }
    private void Locate(object sender, RoutedEventArgs e)
    {
        if (_clip == null) return;
        if (!File.Exists(_clip.Path)) { Reload(); return; }
        Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { "/select,", _clip.Path } });
    }
    private void Shortcuts(object sender, KeyEventArgs e)
    {
        if (Timeline.Dragging)
        {
            if (e.Key == Key.Escape) Timeline.LeavePointer();
            e.Handled = true;
            return;
        }
        if (_playAfterEdit.HasValue)
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                SubmitTime();
            }
            else if (e.Key == Key.Escape)
            {
                e.Handled = true;
                CancelTimeEdit();
                TimeButton.Focus();
            }
            return;
        }
        if (Days.IsDropDownOpen || Speed.IsDropDownOpen) return;
        switch (e.Key)
        {
            case Key.Space: Toggle(); break;
            case Key.Left: Skip(-10); break;
            case Key.Right: Skip(10); break;
            case Key.Escape: Close(); break;
            default: return;
        }
        e.Handled = true;
    }
    private void RefreshClick(object sender, RoutedEventArgs e) => Reload();
    private void PlayClick(object sender, RoutedEventArgs e) => Toggle();
    private void VideoClicked(object sender, MouseButtonEventArgs e) => Toggle();
    private void BackClick(object sender, RoutedEventArgs e) => Skip(-10);
    private void ForwardClick(object sender, RoutedEventArgs e) => Skip(10);
    private void PreviousClick(object sender, RoutedEventArgs e) => Move(-1, true);
    private void NextClick(object sender, RoutedEventArgs e) => Move(1, true);
    private void ZoomIn(object sender, RoutedEventArgs e) => Timeline.Zoom(.5);
    private void ZoomOut(object sender, RoutedEventArgs e) => Timeline.Zoom(2);
    private void FitClick(object sender, RoutedEventArgs e) => Timeline.Fit();
}
