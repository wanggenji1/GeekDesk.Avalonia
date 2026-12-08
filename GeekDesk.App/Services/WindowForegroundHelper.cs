using System;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;

namespace GeekDesk.App.Services
{
    /// <summary>
    /// 把窗口强制提到 Z 序顶层并抢到前台焦点。
    /// Avalonia 的 Window.Activate() 在某些会话下只激活内部状态，
    /// 对 ShowInTaskbar=False 的无边框透明窗不够，需 Win32 SetForegroundWindow 兜底。
    /// </summary>
    public static class WindowForegroundHelper
    {
        private static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        private static readonly IntPtr HWND_NOTOPMOST = new IntPtr(-2);
        private const uint SWP_NOMOVE = 0x0002;
        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_SHOWWINDOW = 0x0040;

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter,
            int X, int Y, int cx, int cy, uint uFlags);
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll")]
        private static extern bool BringWindowToTop(IntPtr hWnd);
        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, IntPtr lpdwProcessId);
        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentThreadId();
        [DllImport("user32.dll")]
        private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

        private const int SW_RESTORE = 9;

        /// <summary>
        /// 强制窗口置前。topmost=true 时用 HWND_TOPMOST 真正钉在所有窗口之上，
        /// 否则 HWND_NOTOPMOST 仅提到普通窗口顶层（仍可能被其它置顶窗压住）。
        /// </summary>
        public static void BringToFront(Window window, bool topmost)
        {
            if (!OperatingSystem.IsWindows() || window == null) return;
            try
            {
                var handle = window.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
                if (handle == IntPtr.Zero) return;

                // 先按置顶配置钉住/取消钉住 Z 序，再请求焦点。
                SetWindowPos(handle, topmost ? HWND_TOPMOST : HWND_NOTOPMOST,
                    0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW);
                ShowWindow(handle, SW_RESTORE);
                BringWindowToTop(handle);

                // Windows 前台锁：调用进程非前台时 SetForegroundWindow 会被静默拒绝。
                // AttachThreadInput 到当前前台线程可合法绕过（对齐原版全局热键呼出的行为）。
                try
                {
                    IntPtr fg = GetForegroundWindow();
                    uint fgThread = GetWindowThreadProcessId(fg, IntPtr.Zero);
                    uint curThread = GetCurrentThreadId();
                    bool attached = fgThread != 0 && fgThread != curThread
                        && AttachThreadInput(curThread, fgThread, true);
                    SetForegroundWindow(handle);
                    if (attached) AttachThreadInput(curThread, fgThread, false);
                }
                catch { }
            }
            catch { }
        }
    }
}
