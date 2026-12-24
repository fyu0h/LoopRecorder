using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using LoopRecorder.Storage;

namespace LoopRecorder.Playback;

public sealed class TimelineTrack : FrameworkElement
{
    private static readonly Brush Rail = ColorOf("#E6ECF5"), Video = ColorOf("#547FE6"),
        Selected = ColorOf("#2156C4"), CursorColor = ColorOf("#FF485D"),
        Text = ColorOf("#637590"), Tooltip = ColorOf("#152942");
    private static readonly Pen Tick = new(ColorOf("#B1C0D5"), 1);
    private static readonly double[] Steps = { 1, 2, 5, 10, 15, 30, 60, 120, 300, 600, 900, 1800, 3600, 7200, 14400 };
    private static readonly Typeface Typeface = new("Segoe UI");
    private IReadOnlyList<RecordingClip> _clips = Array.Empty<RecordingClip>();
    private DateTime _from, _to, _left, _current;
    private TimeSpan _span;
    private double? _hover;
    internal event Action<double, DateTime>? PointerMoved;
    internal event Action? PointerLeft;
    internal event Action<DateTime>? Seek;
    internal void SeekTo(DateTime time) => Seek?.Invoke(time);
    internal bool Dragging { get; private set; }

    private static Brush ColorOf(string s)
    {
        var b = (Brush)new BrushConverter().ConvertFromString(s)!;
        b.Freeze();
        return b;
    }

    internal void SetRange(DateTime day, IReadOnlyList<RecordingClip> clips, bool reset)
    {
        if (reset || clips.Count == 0) LeavePointer();
        _clips = clips;
        if (clips.Count > 0)
        {
            _from = clips[0].Start < day ? day : clips[0].Start;
            _to = clips[^1].End > day.AddDays(1) ? day.AddDays(1) : clips[^1].End;
            if (_to <= _from) _to = _from.AddSeconds(1);
            if (reset || _span <= TimeSpan.Zero || _span >= _to - _from)
            {
                Fit();
                return;
            }
            ClampViewport();
        }
        RefreshPointer();
    }

    internal void Fit()
    {
        _left = _from;
        _span = _to - _from;
        RefreshPointer();
    }

    internal void SetPosition(DateTime value)
    {
        _current = value;
        if (!Dragging && (value < _left || value > _left + _span))
        {
            _left = value - _span / 4;
            ClampViewport();
            RefreshPointer();
        }
        InvalidateVisual();
    }

    private void ClampViewport()
    {
        if (_left + _span > _to) _left = _to - _span;
        if (_left < _from) _left = _from;
    }
    private double WidthAvailable => Math.Max(1, ActualWidth - 16);
    private double X(DateTime when) => 8 + (when - _left) / _span * WidthAvailable;
    private double Ratio(double x) => Math.Clamp((x - 8) / WidthAvailable, 0, 1);
    private DateTime At(double x)
    {
        var time = _left + _span * Ratio(x);
        // 录像的结束时间是开区间，最右端仍应能预览当天最后一帧。
        return time >= _to ? _to.AddTicks(-1) : time;
    }

    internal void Zoom(double factor, double? x = null)
    {
        if (Dragging || _clips.Count == 0 || _span <= TimeSpan.Zero) return;
        var max = (_to - _from).TotalSeconds;
        var span = TimeSpan.FromSeconds(Math.Clamp(_span.TotalSeconds * factor, Math.Min(10, max), max));
        var focus = x.HasValue ? At(x.Value) : _current;
        _left = focus - span * (x.HasValue ? Ratio(x.Value) : .5);
        _span = span;
        ClampViewport();
        RefreshPointer();
    }

    private void RefreshPointer()
    {
        if (_hover is double x) MovePointer(x);
        else InvalidateVisual();
    }

    internal void MovePointer(double x)
    {
        if (_clips.Count == 0) return;
        _hover = Math.Clamp(x, 8, WidthAvailable + 8);
        PointerMoved?.Invoke(_hover.Value, At(_hover.Value));
        InvalidateVisual();
    }

    internal void LeavePointer()
    {
        if (_hover == null) return;
        _hover = null;
        Dragging = false;
        if (IsMouseCaptured) ReleaseMouseCapture();
        PointerLeft?.Invoke();
        InvalidateVisual();
    }

    internal void BeginDrag(double x)
    {
        if (_clips.Count == 0 || Dragging) return;
        Dragging = true;
        MovePointer(x);
    }

    internal void EndDrag(double x)
    {
        if (!Dragging) return;
        Dragging = false;
        SeekTo(At(x));
        if (IsMouseCaptured) ReleaseMouseCapture();
        if (IsMouseOver) MovePointer(x);
        else LeavePointer();
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        if (_hover != null) RefreshPointer();
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        Zoom(e.Delta > 0 ? .5 : 2, e.GetPosition(this).X);
        e.Handled = true;
    }
    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (_clips.Count == 0 || !CaptureMouse()) return;
        BeginDrag(e.GetPosition(this).X);
        e.Handled = true;
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        MovePointer(e.GetPosition(this).X);
    }
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (!Dragging) return;
        EndDrag(e.GetPosition(this).X);
        e.Handled = true;
    }
    protected override void OnMouseLeave(MouseEventArgs e)
    {
        if (!Dragging) LeavePointer();
    }
    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        if (Dragging) LeavePointer();
    }

    private FormattedText Label(string s, Brush brush) => new(s, CultureInfo.InvariantCulture,
        FlowDirection.LeftToRight, Typeface, 12, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        dc.DrawRoundedRectangle(Rail, null, new Rect(8, 30, WidthAvailable, 18), 4, 4);
        if (_clips.Count == 0 || _span <= TimeSpan.Zero) return;
        foreach (var clip in _clips)
        {
            double l = Math.Max(8, X(clip.Start)), r = Math.Min(8 + WidthAvailable, X(clip.End));
            if (r <= l) continue;
            var brush = _current >= clip.Start && _current < clip.End ? Selected : Video;
            dc.DrawRoundedRectangle(brush, null, new Rect(l, 30, Math.Max(2, r - l - 1), 18), 2, 2);
        }

        int i = 0;
        while (i < Steps.Length - 1 && Steps[i] * WidthAvailable / _span.TotalSeconds < 90) i++;
        var step = TimeSpan.FromSeconds(Steps[i]);
        var tick = new DateTime(_left.Ticks / step.Ticks * step.Ticks);
        for (; tick <= _left + _span; tick += step)
        {
            var x = X(tick);
            if (x < 7) continue;
            dc.DrawLine(Tick, new Point(x, 52), new Point(x, 57));
            var label = Label(tick.ToString(Steps[i] < 60 ? "HH:mm:ss" : "HH:mm"), Text);
            dc.DrawText(label, new Point(Math.Clamp(x - label.Width / 2, 0, Math.Max(0, ActualWidth - label.Width)), 60));
        }
        var cursor = Dragging && _hover.HasValue ? At(_hover.Value) : _current;
        double pos = Math.Clamp(X(cursor), 8, 8 + WidthAvailable);
        dc.DrawLine(new Pen(CursorColor, 2), new Point(pos, 24), new Point(pos, 53));
        dc.DrawEllipse(CursorColor, null, new Point(pos, 24), 4, 4);
        if (_hover is double mouse)
        {
            double x = Math.Clamp(mouse, 8, WidthAvailable + 8);
            var label = Label(At(x).ToString("HH:mm:ss"), Brushes.White);
            double width = label.Width + 18;
            double left = Math.Clamp(x - width / 2, 0, Math.Max(0, ActualWidth - width));
            if (!Dragging) dc.DrawLine(new Pen(Tooltip, 1), new Point(x, 21), new Point(x, 50));
            dc.DrawRoundedRectangle(Tooltip, null, new Rect(left, 0, width, 22), 5, 5);
            dc.DrawText(label, new Point(left + 9, 2));
        }
    }
}
