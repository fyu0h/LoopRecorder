using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using LoopRecorder.Storage;

namespace LoopRecorder.Playback;

public partial class ReplayWindow
{
    // 鼠标位置和时间即时更新，解码只取最近一次请求。松开时直接定位，不等待定时器。
    private readonly DispatcherTimer _frameTimer = new() { Interval = TimeSpan.FromMilliseconds(65) };
    private DateTime _pointerTime;
    private bool? _playAfterDrag;
    private RecordingClip? _previewClip;
    private MediaElement? _preview;

    private void PreviewTime(double x, DateTime time)
    {
        if (_closed) return;
        _pointerTime = time;
        var clip = ClipAt(time);
        if (Timeline.Dragging)
        {
            if (!_playAfterDrag.HasValue)
            {
                _playAfterDrag = _playing;
                SetPlaying(false);
                ClosePreview();
            }
            Display(time);
        }

        if (Timeline.Dragging && clip != null)
        {
            // 拖动时直接用主画面预览，避免同时解码两遍。
            PreviewCard.Visibility = Visibility.Collapsed;
        }
        else
        {
            var point = Timeline.TranslatePoint(new Point(x, 0), PreviewLayer);
            Canvas.SetLeft(PreviewCard, Math.Clamp(point.X - PreviewCard.Width / 2, 0,
                Math.Max(0, PreviewLayer.ActualWidth - PreviewCard.Width)));
            Canvas.SetBottom(PreviewCard, PreviewLayer.ActualHeight - point.Y + 3);
            PreviewCard.Visibility = Visibility.Visible;
            if (_preview != null && clip != _previewClip) ClosePreview();
            PreviewSurface.Visibility = clip == null ? Visibility.Collapsed : Visibility.Visible;
            if (clip == null) PreviewHint.Text = "此时没有录像";
            else if (_preview == null) PreviewHint.Text = "正在预览…";
        }
        if (clip == null) _frameTimer.Stop();
        else if (!_frameTimer.IsEnabled) _frameTimer.Start();
    }

    private void UpdateFrame()
    {
        _frameTimer.Stop();
        if (_closed || ClipAt(_pointerTime) is not { } clip) return;
        if (Timeline.Dragging)
        {
            Open(clip, _pointerTime, false);
            return;
        }
        if (_preview != null)
        {
            if (_preview.HasVideo) _preview.Position = Offset(clip, _pointerTime);
            return;
        }

        var media = new MediaElement
        {
            LoadedBehavior = MediaState.Manual, UnloadedBehavior = MediaState.Close,
            ScrubbingEnabled = true, IsMuted = true, Volume = 0
        };
        _previewClip = clip;
        _preview = media;
        PreviewSurface.Children.Add(media);
        media.MediaOpened += (_, _) =>
        {
            if (_preview != media) return;
            media.Pause();
            media.Position = Offset(clip, _pointerTime);
            PreviewHint.Text = "";
        };
        media.MediaFailed += (_, _) =>
        {
            if (_preview != media) return;
            PreviewHint.Text = "预览暂不可用";
        };
        media.Source = new Uri(clip.Path, UriKind.Absolute);
        media.Play();
    }

    private void ClosePreview()
    {
        var media = _preview;
        _preview = null;
        _previewClip = null;
        media?.Close();
        PreviewSurface.Children.Clear();
    }

    private void LeaveTimeline()
    {
        _frameTimer.Stop();
        ClosePreview();
        PreviewCard.Visibility = Visibility.Collapsed;
        // 窗口失去鼠标捕获时，也要恢复拖动前的播放状态。
        if (_playAfterDrag is not bool play || _closed) return;
        _playAfterDrag = null;
        if (!_ready && _clip != null && _player != null) Display(_clip.Start + _pending);
        else SyncPosition();
        SetPlaying(play);
    }
}
