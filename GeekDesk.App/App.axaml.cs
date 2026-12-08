using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;

namespace GeekDesk.App;

public partial class App : Application
{
    public override void Initialize()
    {
        HookGlobalExceptions();
        AvaloniaXamlLoader.Load(this);
    }

    private static void LogCrash(string source, Exception ex)
    {
        try
        {
            string dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GeekDesk");
            Directory.CreateDirectory(dir);
            File.AppendAllText(
                Path.Combine(dir, "avalonia.log"),
                DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " [" + source + "] " + ex + Environment.NewLine);
        }
        catch { }
    }

    private static void HookGlobalExceptions()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            LogCrash("AppDomain", e.ExceptionObject as Exception ?? new Exception(e.ExceptionObject?.ToString()));
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            LogCrash("Task", e.Exception);
            e.SetObserved();
        };
        Dispatcher.UIThread.UnhandledException += (_, e) =>
        {
            LogCrash("Dispatcher", e.Exception);
            e.Handled = true; // 保住 UI 线程，避免小异常发展成 0xc000041d 进程崩溃
        };
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var main = new MainWindow();
            desktop.MainWindow = main;

            // "启动时显示主面板"设置项：关闭则启动后只在托盘驻留，等热键/托盘呼出。
            // 用 Dispatcher.Post 延后到窗口 OnOpened/托盘建好之后再判断，避免过早 Hide 吞掉托盘注册。
            Dispatcher.UIThread.Post(() =>
            {
                if (!main.ShouldStartVisible)
                    main.HideToTrayOnStartup();
            });

            // 系统关机/注销/调用 Shutdown() 时必须真退出，不能被"关闭=隐藏托盘"拦截。
            desktop.ShutdownRequested += (_, _) =>
            {
                (desktop.MainWindow as MainWindow)?.ForceExit();
            };
        }

        base.OnFrameworkInitializationCompleted();
    }
}
