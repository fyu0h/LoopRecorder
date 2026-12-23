using System;
using System.Threading;
using System.Windows;

namespace LoopRecorder;

public partial class App : Application
{
    private const string ShowEvent = @"Local\LoopRecorder-95db7bc7-Show";
    private EventWaitHandle? _signal;
    private RegisteredWaitHandle? _wait;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        _signal = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEvent, out bool first);
        if (!first)
        {
            _signal.Set();
            Shutdown();
            return;
        }
        var window = new MainWindow();
        MainWindow = window;
        _wait = ThreadPool.RegisterWaitForSingleObject(_signal, (_, _) =>
            Dispatcher.InvokeAsync(window.ShowRecorder), null, Timeout.Infinite, false);
        window.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _wait?.Unregister(null);
        _signal?.Dispose();
        base.OnExit(e);
    }
}
