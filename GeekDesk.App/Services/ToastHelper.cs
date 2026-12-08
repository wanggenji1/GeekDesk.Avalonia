using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;

namespace GeekDesk.App.Services
{
    /// <summary>
    /// 轻提示（Toast）：屏幕右下角浮出一条短消息，约 3 秒自动消失，不抢焦点、不模态。
    /// 用于"路径丢失/启动失败"这类需要让用户看见但不打断操作的反馈。
    /// 线程安全：非 UI 线程调用会自动 Post 到 UI 线程。
    /// </summary>
    public static class ToastHelper
    {
        private const int DurationMs = 3200;

        public static void Show(Window owner, string message, bool isError = false)
        {
            if (string.IsNullOrWhiteSpace(message)) return;
            void Run()
            {
                try
                {
                    Window host = owner;
                    if (host == null && Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime d)
                        host = d.MainWindow;

                    var toast = new ToastWindow(message, isError);
                    var screen = host?.Screens?.Primary;
                    if (screen != null)
                    {
                        var area = screen.WorkingArea;
                        double scale = host?.RenderScaling ?? 1;
                        int x = (int)Math.Round(area.Right - toast.Width * scale - 12 * scale);
                        int y = (int)Math.Round(area.Bottom - toast.Height * scale - 12 * scale);
                        toast.Position = new PixelPoint(x, y);
                    }
                    toast.Show();
                    _ = AutoClose(toast);
                }
                catch { }
            }

            if (Dispatcher.UIThread.CheckAccess()) Run();
            else Dispatcher.UIThread.Post(Run);
        }

        private static async Task AutoClose(Window toast)
        {
            await Task.Delay(DurationMs);
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                try { toast.Close(); } catch { }
            });
        }
    }
}
