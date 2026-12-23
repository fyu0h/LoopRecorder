using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Forms = System.Windows.Forms;

namespace LoopRecorder;

public partial class MainWindow
{
    private const int Hotkey = 0x4C52;
    private Forms.NotifyIcon? _tray;
    private Forms.ToolStripMenuItem? _trayToggle;
    private HwndSource? _source;
    private bool _registered;
    private bool _firstHide = true;

    [DllImport("user32.dll")]
    private static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);
    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(IntPtr window, int id);

    private void InitTray()
    {
        if (_tray != null) return;
        _source = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
        _source.AddHook(WindowMessage);
        // 已被其他应用占用时，依序注册一个备用组合。在录制按钮下显示实际热键。
        foreach (var (modifiers, key, label) in new[]
        {
            (0x4003u, 0x52u, "Ctrl  +  Alt  +  R"),
            (0x4006u, 0x78u, "Ctrl  +  Shift  +  F9"),
            (0x4003u, 0x79u, "Ctrl  +  Alt  +  F10")
        })
        {
            if (!RegisterHotKey(_source.Handle, Hotkey, modifiers, key)) continue;
            _registered = true;
            Shortcut.Text = label;
            break;
        }
        if (!_registered) Shortcut.Text = "快捷键已被占用";
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("显示主窗口", null, (_, _) => ShowRecorder());
        _trayToggle = new Forms.ToolStripMenuItem("开始录制", null, ToggleClick);
        menu.Items.Add(_trayToggle);
        menu.Items.Add("时间轴回放", null, OpenTimeline);
        menu.Items.Add("打开录像目录", null, OpenFolder);
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("退出", null, (_, _) => Close());
        var resource = new Uri($"/{typeof(App).Assembly.GetName().Name};component/Assets/Recorder.ico", UriKind.Relative);
        using var ico = Application.GetResourceStream(resource).Stream;
        _tray = new Forms.NotifyIcon
        {
            Icon = new System.Drawing.Icon(ico, 32, 32),
            Text = "循环录屏", ContextMenuStrip = menu, Visible = true
        };
        _tray.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) ShowRecorder(); };
        StateChanged += (_, _) =>
        {
            if (WindowState != WindowState.Minimized || _closing) return;
            Hide();
            if (_firstHide)
            {
                _firstHide = false;
                _tray.ShowBalloonTip(2200, "循环录屏已最小化", "单击托盘图标恢复窗口，右键控制录制。", Forms.ToolTipIcon.Info);
            }
        };
        AudioToggle.Checked += (_, _) => UpdateSummary();
        AudioToggle.Unchecked += (_, _) => UpdateSummary();
    }

    private IntPtr WindowMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == 0x0312 && wParam == Hotkey && IsEnabled)
        {
            handled = true;
            ToggleClick(this, EventArgs.Empty);
        }
        return IntPtr.Zero;
    }

    public void ShowRecorder()
    {
        if (_closing) return;
        Show();
        WindowState = WindowState.Normal;
        Activate();
    }

    private void DisposeTray()
    {
        if (_source != null)
        {
            if (_registered) UnregisterHotKey(_source.Handle, Hotkey);
            _source.RemoveHook(WindowMessage);
        }
        if (_tray == null) return;
        _tray.Visible = false;
        _tray.ContextMenuStrip?.Dispose();
        _tray.Icon?.Dispose();
        _tray.Dispose();
    }
}
