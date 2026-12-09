using System;
using System.Runtime.InteropServices;

namespace GeekDesk.App.Services
{
    /// <summary>
    /// 全局鼠标中键钩子（WH_MOUSE_LL），中键抬起时回调。
    /// ⚠ 低级鼠标钩子会挂到系统鼠标消息链最前端，远程桌面/远程控制软件（ToDesk/GameViewer/RDP）
    /// 也依赖鼠标钩子注入输入，两者串联会阻塞远程控制通道。因此在远程会话下默认禁用。
    /// </summary>
    public sealed class MouseMiddleHook : IDisposable
    {
        /// <summary>全局鼠标钩子仅 Windows 可用；Linux/macOS 上通过托盘/应用内快捷键替代。</summary>
        public static bool IsSupported => OperatingSystem.IsWindows();

        private const int SM_REMOTESESSION = 0x1000;

        [DllImport("user32.dll")]
        private static extern int GetSystemMetrics(int nIndex);

        /// <summary>当前是否处于远程桌面/远程控制会话。远程下应禁用低级鼠标钩子。</summary>
        public static bool IsRemoteSession
        {
            get
            {
                if (!IsSupported) return false;
                try { return GetSystemMetrics(SM_REMOTESESSION) != 0; }
                catch { return false; }
            }
        }

        // SM_REMOTESESSION 只对系统 RDP 有效；ToDesk/GameViewer/向日葵等第三方远程软件
        // 走虚拟显示，不设该标志，导致中键钩子仍被挂上并阻塞远程输入通道（用户实测）。
        // 这里额外检测这些软件的常驻进程名，命中即视为"远程风险环境"，禁用中键钩子。
        private static readonly string[] RemoteControlProcesses =
        {
            "ToDesk", "ToDeskService", "SunloginClient", "GameViewer", "krbrowser",
            "TeamViewer", "AnyDesk", "rustdesk", "AweSun", "RayLink", "Splashtop"
        };

        /// <summary>
        /// 是否检测到第三方远程控制软件进程。返回命中的进程名（多个用逗号分隔），未命中返回 null。
        /// </summary>
        public static string DetectedRemoteControlProcess()
        {
            if (!IsSupported) return null;
            try
            {
                var hits = new System.Collections.Generic.List<string>();
                foreach (var p in System.Diagnostics.Process.GetProcesses())
                {
                    string name;
                    try { name = p.ProcessName; } catch { continue; }
                    foreach (var rc in RemoteControlProcesses)
                        if (string.Equals(name, rc, StringComparison.OrdinalIgnoreCase))
                        {
                            if (!hits.Contains(name)) hits.Add(name);
                            break;
                        }
                }
                return hits.Count > 0 ? string.Join(",", hits) : null;
            }
            catch { return null; }
        }

        private const int WH_MOUSE_LL = 14;
        private const int WM_MBUTTONUP = 0x0208;
        private IntPtr _hookId = IntPtr.Zero;
        private readonly LowLevelMouseProc _proc;
        private readonly Action<int, int> _onMiddle;

        private delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        private struct MsllHookStruct
        {
            public int X;
            public int Y;
            public uint MouseData;
            public uint Flags;
            public uint Time;
            public IntPtr ExtraInfo;
        }

        [DllImport("user32.dll")]
        private static extern bool GetCursorPos(out int x, out int y);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll")]
        private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll", CharSet = CharSet.Auto)]
        private static extern IntPtr GetModuleHandle(string lpModuleName);

        /// <summary>回调携带中键事件发生时的鼠标物理坐标（来自钩子事件本身，比事后 GetCursorPos 可靠）。</summary>
        public MouseMiddleHook(Action<int, int> onMiddle)
        {
            _onMiddle = onMiddle;
            _proc = HookCallback;
        }

        public MouseMiddleHook(Action onMiddle) : this((_, __) => onMiddle())
        {
        }

        public void Start()
        {
            if (!IsSupported) return;
            try
            {
                using var cur = System.Diagnostics.Process.GetCurrentProcess();
                using var mod = cur.MainModule;
                _hookId = SetWindowsHookEx(WH_MOUSE_LL, _proc, GetModuleHandle(mod.ModuleName), 0);
            }
            catch { }
        }

        private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0 && wParam == (IntPtr)WM_MBUTTONUP)
            {
                try
                {
                    int x = 0, y = 0;
                    if (lParam != IntPtr.Zero)
                    {
                        var s = Marshal.PtrToStructure<MsllHookStruct>(lParam);
                        x = s.X;
                        y = s.Y;
                    }
                    if (x == 0 && y == 0)
                    {
                        try { GetCursorPos(out x, out y); } catch { }
                    }
                    _onMiddle?.Invoke(x, y);
                }
                catch { }
            }
            return CallNextHookEx(_hookId, nCode, wParam, lParam);
        }

        public void Dispose()
        {
            if (_hookId != IntPtr.Zero)
            {
                UnhookWindowsHookEx(_hookId);
                _hookId = IntPtr.Zero;
            }
        }
    }
}
