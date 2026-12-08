using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using System;
using System.Threading;

namespace GeekDesk.App;

class Program
{
    private const string MutexName = "GeekDesk.Avalonia.SingleInstance.Mutex";
    private const string WakeEventName = "GeekDesk.Avalonia.SingleInstance.Wake";

    private static Mutex? _singleInstanceMutex;

    // Initialization code. Don't use any Avalonia, third-party APIs or any
    // SynchronizationContext-reliant code before AppMain is called: things aren't initialized
    // yet and stuff might break.
    [STAThread]
    public static void Main(string[] args)
    {
        // 单实例进程锁：同名 Mutex 已存在说明已有实例在运行。
        // 第二个实例发唤醒信号（让已有窗口显示/置前）后立即退出，避免开出两个托盘图标。
        _singleInstanceMutex = new Mutex(true, MutexName, out bool createdNew);
        if (!createdNew)
        {
            TrySignalExistingInstance();
            _singleInstanceMutex.Dispose();
            _singleInstanceMutex = null;
            return;
        }

        StartWakeListener();

        try
        {
            BuildAvaloniaApp()
                .StartWithClassicDesktopLifetime(args);
        }
        finally
        {
            _singleInstanceMutex?.Dispose();
            _singleInstanceMutex = null;
        }
    }

    /// <summary>第二个实例启动时通知已有实例唤醒主面板。</summary>
    private static void TrySignalExistingInstance()
    {
        try
        {
            using var wake = new EventWaitHandle(false, EventResetMode.AutoReset, WakeEventName);
            wake.Set();
        }
        catch { }
    }

    /// <summary>后台监听唤醒事件，收到后切回 UI 线程显示主面板。</summary>
    private static void StartWakeListener()
    {
        EventWaitHandle wake;
        try
        {
            wake = new EventWaitHandle(false, EventResetMode.AutoReset, WakeEventName);
        }
        catch { return; }

        var thread = new Thread(() =>
        {
            while (true)
            {
                try
                {
                    if (!wake.WaitOne()) return;
                }
                catch { return; }

                try
                {
                    Dispatcher.UIThread.Post(() =>
                    {
                        var lifetime = Application.Current?.ApplicationLifetime
                            as IClassicDesktopStyleApplicationLifetime;
                        if (lifetime?.MainWindow is MainWindow win)
                            win.ToggleVisiblePublic();
                    });
                }
                catch { }
            }
        })
        {
            IsBackground = true,
            Name = "GeekDeskWakeListener"
        };
        thread.Start();
    }

    // Avalonia configuration, don't remove; also used by visual designer.
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
#if DEBUG
            .WithDeveloperTools()
#endif
            .WithInterFont()
            .LogToTrace();
}
