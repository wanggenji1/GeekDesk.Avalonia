using System;
using System.Runtime.InteropServices;

namespace GeekDesk.App.Services
{
    /// <summary>
    /// Windows 原生系统托盘实现（Shell_NotifyIcon），不依赖 Avalonia TrayIcon。
    /// 自建隐藏消息窗口接收托盘回调：左键单击切换显示，右键弹出菜单。
    /// 仅在 Windows 上使用；其它平台由调用方回退到 Avalonia TrayIcon。
    /// </summary>
    public sealed class WindowsTrayIcon : IDisposable
    {
        private const uint WM_TRAYICON = 0x0800;
        private const uint WM_COMMAND = 0x0111;
        private const uint WM_CLOSE = 0x0010;
        private const uint NIM_ADD = 0x0000;
        private const uint NIM_MODIFY = 0x0001;
        private const uint NIM_DELETE = 0x0002;
        private const uint NIF_MESSAGE = 0x0001;
        private const uint NIF_ICON = 0x0002;
        private const uint NIF_TIP = 0x0004;
        private const uint WM_LBUTTONUP = 0x0202;
        private const uint WM_RBUTTONUP = 0x0205;
        private const uint WM_LBUTTONDBLCLK = 0x0203;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct NOTIFYICONDATA
        {
            public uint cbSize;
            public IntPtr hWnd;
            public uint uID;
            public uint uFlags;
            public uint uCallbackMessage;
            public IntPtr hIcon;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string szTip;
            public uint dwState;
            public uint dwStateMask;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
            public string szInfo;
            public uint uVersion;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
            public string szInfoTitle;
            public uint dwInfoFlags;
            public Guid guidItem;
            public IntPtr hBalloonIcon;
        }

        private delegate IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr RegisterClassEx(ref WNDCLASSEX lpwcx);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateWindowEx(uint dwExStyle, string lpClassName, string lpWindowName,
            uint dwStyle, int x, int y, int nWidth, int nHeight, IntPtr hWndParent, IntPtr hMenu,
            IntPtr hInstance, IntPtr lpParam);
        [DllImport("user32.dll")]
        private static extern IntPtr DefWindowProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")]
        private static extern bool DestroyWindow(IntPtr hWnd);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr LoadImage(IntPtr hinst, string lpszName, uint uType,
            int cxDesired, int cyDesired, uint fuLoad);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool Shell_NotifyIcon(uint dwMessage, ref NOTIFYICONDATA pnid);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr ExtractIcon(IntPtr hInst, string lpszExeFileName, int nIconIndex);
        [DllImport("user32.dll")]
        private static extern bool GetCursorPos(out POINT lpPoint);
        [DllImport("user32.dll")]
        private static extern IntPtr CreatePopupMenu();
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool AppendMenu(IntPtr hMenu, uint uFlags, IntPtr uIDNewItem, string lpNewItem);
        [DllImport("user32.dll")]
        private static extern bool InsertMenu(IntPtr hMenu, uint uPosition, uint uFlags, IntPtr uIDNewItem, string lpNewItem);
        [DllImport("user32.dll")]
        private static extern uint TrackPopupMenu(IntPtr hMenu, uint uFlags, int x, int y, int nReserved,
            IntPtr hWnd, IntPtr prcRect);
        [DllImport("user32.dll")]
        private static extern bool DestroyMenu(IntPtr hMenu);
        [DllImport("kernel32.dll")]
        private static extern IntPtr GetModuleHandle(string lpModuleName);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WNDCLASSEX
        {
            public uint cbSize;
            public uint style;
            public WndProc lpfnWndProc;
            public int cbClsExtra;
            public int cbWndExtra;
            public IntPtr hInstance;
            public IntPtr hIcon;
            public IntPtr hCursor;
            public IntPtr hbrBackground;
            public string lpszMenuName;
            public string lpszClassName;
            public IntPtr hIconSm;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int X; public int Y; }

        private const uint IMAGE_ICON = 1;
        private const uint LR_LOADFROMFILE = 0x0008;
        private const uint MF_STRING = 0x0000;
        private const uint MF_SEPARATOR = 0x0800;
        private const uint TPM_LEFTALIGN = 0x0000;
        private const uint TPM_RETURNCMD = 0x0100;
        private const uint TPM_RIGHTBUTTON = 0x0002;

        private const int ID_TOGGLE = 1;
        private const int ID_REMINDERS = 2;
        private const int ID_SETTINGS = 3;
        private const int ID_EXIT = 4;
        private const int ID_WAKE_MODE = 5;
        private const int ID_BACKUP = 6;
        private const int ID_OPEN_DIR = 7;
        private const int ID_RESTART = 8;

        private readonly Action _onToggle;
        private readonly Action _onSettings;
        private readonly Action _onReminders;
        private readonly Action _onExit;
        private readonly Action _onBackup;
        private readonly Action _onOpenDir;
        private readonly Action _onRestart;
        private readonly Func<string> _wakeModeLabel;
        private readonly Action _onToggleWakeMode;
        private readonly string _iconPath;

        /// <summary>诊断用：实际成功加载图标的方式和路径（空=未加载）。</summary>
        public string LastIconSource { get; private set; } = "";

        private WndProc _wndProc;
        private IntPtr _hwnd;
        private IntPtr _hIcon;
        private NOTIFYICONDATA _nid;
        private bool _added;
        private bool _disposed;

        public WindowsTrayIcon(string iconPath, Action onToggle, Action onSettings, Action onReminders, Action onExit,
            Func<string> wakeModeLabel = null, Action onToggleWakeMode = null,
            Action onBackup = null, Action onOpenDir = null, Action onRestart = null)
        {
            _iconPath = iconPath;
            _onToggle = onToggle;
            _onSettings = onSettings;
            _onReminders = onReminders;
            _onExit = onExit;
            _wakeModeLabel = wakeModeLabel;
            _onToggleWakeMode = onToggleWakeMode;
            _onBackup = onBackup;
            _onOpenDir = onOpenDir;
            _onRestart = onRestart;
        }

        public bool Start()
        {
            try
            {
                _wndProc = WndProcHandler;
                string cls = "GeekDeskTray_" + Guid.NewGuid().ToString("N");
                IntPtr hInst = GetModuleHandle(null);
                var wc = new WNDCLASSEX
                {
                    cbSize = (uint)Marshal.SizeOf(typeof(WNDCLASSEX)),
                    lpfnWndProc = _wndProc,
                    hInstance = hInst,
                    lpszClassName = cls
                };
                if (RegisterClassEx(ref wc) == IntPtr.Zero) return false;

                _hwnd = CreateWindowEx(0, cls, "GeekDeskTray", 0, 0, 0, 0, 0,
                    IntPtr.Zero, IntPtr.Zero, hInst, IntPtr.Zero);
                if (_hwnd == IntPtr.Zero) return false;

                // LoadImage(LR_LOADFROMFILE) 在某些远程/虚拟桌面会话里返回 0（ERROR_RESOURCE_TYPE_NOT_FOUND=1813），
                // 导致 Shell_NotifyIcon 虽返回 true 但通知区不显示图标。ExtractIcon 走 shell32 路径可正常拿到 HICON。
                // 依次兜底：LoadImage(16x16) → ExtractIcon → 应用图标 geekdesk.ico → 系统默认图标。
                _hIcon = LoadImage(IntPtr.Zero, _iconPath, IMAGE_ICON, 16, 16, LR_LOADFROMFILE);
                if (_hIcon != IntPtr.Zero) LastIconSource = "LoadImage:" + _iconPath;

                if (_hIcon == IntPtr.Zero)
                {
                    _hIcon = ExtractIcon(IntPtr.Zero, _iconPath, 0);
                    if (_hIcon != IntPtr.Zero) LastIconSource = "ExtractIcon:" + _iconPath;
                }

                if (_hIcon == IntPtr.Zero)
                {
                    string appIcon = System.IO.Path.Combine(AppContext.BaseDirectory, "geekdesk.ico");
                    if (System.IO.File.Exists(appIcon))
                    {
                        _hIcon = ExtractIcon(IntPtr.Zero, appIcon, 0);
                        if (_hIcon != IntPtr.Zero) LastIconSource = "ExtractIcon:" + appIcon;
                    }
                }

                // 单文件发布可能没有独立 ICO 文件，但 PE 资源里仍有 ApplicationIcon。
                if (_hIcon == IntPtr.Zero)
                {
                    string exePath = Environment.ProcessPath;
                    if (!string.IsNullOrWhiteSpace(exePath))
                    {
                        _hIcon = ExtractIcon(IntPtr.Zero, exePath, 0);
                        if (_hIcon != IntPtr.Zero) LastIconSource = "ExtractIcon:" + exePath;
                    }
                }

                // 极端兜底：用系统自带图标保证通知区至少出现一个可交互项，避免"完全消失"。
                if (_hIcon == IntPtr.Zero)
                {
                    _hIcon = ExtractIcon(IntPtr.Zero, "shell32.dll", 0);
                    if (_hIcon != IntPtr.Zero) LastIconSource = "ExtractIcon:shell32.dll";
                }

                _nid = new NOTIFYICONDATA
                {
                    cbSize = (uint)Marshal.SizeOf(typeof(NOTIFYICONDATA)),
                    hWnd = _hwnd,
                    uID = 1,
                    uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP,
                    uCallbackMessage = WM_TRAYICON,
                    hIcon = _hIcon,
                    szTip = "GeekDesk - 单击显示/隐藏"
                };
                _added = Shell_NotifyIcon(NIM_ADD, ref _nid);
                return _added;
            }
            catch { return false; }
        }

        private IntPtr WndProcHandler(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
        {
            // native 回调里绝不能让托管异常逃逸：0xc000041d 会让整个进程 FailFast。
            try
            {
                if (msg == WM_TRAYICON)
                {
                    uint ev = (uint)(lParam.ToInt64() & 0xFFFFFFFF);
                    if (ev == WM_LBUTTONUP || ev == WM_LBUTTONDBLCLK)
                    {
                        SafeInvoke(_onToggle);
                    }
                    else if (ev == WM_RBUTTONUP)
                    {
                        ShowMenu();
                    }
                    return IntPtr.Zero;
                }
                if (msg == WM_COMMAND)
                {
                    DispatchCommand((int)(wParam.ToInt64() & 0xFFFF));
                    return IntPtr.Zero;
                }
            }
            catch { }
            return DefWindowProc(hWnd, msg, wParam, lParam);
        }

        private void SafeInvoke(Action action)
        {
            if (action == null) return;
            try { action(); } catch { }
        }

        private void DispatchCommand(int cmd)
        {
            switch (cmd)
            {
                case ID_TOGGLE: SafeInvoke(_onToggle); break;
                case ID_WAKE_MODE: SafeInvoke(_onToggleWakeMode); break;
                case ID_SETTINGS: SafeInvoke(_onSettings); break;
                case ID_REMINDERS: SafeInvoke(_onReminders); break;
                case ID_BACKUP: SafeInvoke(_onBackup); break;
                case ID_OPEN_DIR: SafeInvoke(_onOpenDir); break;
                case ID_RESTART: SafeInvoke(_onRestart); break;
                case ID_EXIT: SafeInvoke(_onExit); break;
            }
        }

        private void ShowMenu()
        {
            try
            {
                IntPtr menu = CreatePopupMenu();
                if (menu == IntPtr.Zero) return;
                AppendMenu(menu, MF_STRING, (IntPtr)ID_TOGGLE, "显示/隐藏面板");
                AppendMenu(menu, MF_SEPARATOR, IntPtr.Zero, null);
                if (_onToggleWakeMode != null)
                    AppendMenu(menu, MF_STRING, (IntPtr)ID_WAKE_MODE,
                        _wakeModeLabel?.Invoke() ?? "切换呼出方式");
                AppendMenu(menu, MF_STRING, (IntPtr)ID_REMINDERS, "定时提醒");
                AppendMenu(menu, MF_STRING, (IntPtr)ID_SETTINGS, "设置");
                AppendMenu(menu, MF_SEPARATOR, IntPtr.Zero, null);
                if (_onBackup != null)
                    AppendMenu(menu, MF_STRING, (IntPtr)ID_BACKUP, "备份数据库");
                if (_onOpenDir != null)
                    AppendMenu(menu, MF_STRING, (IntPtr)ID_OPEN_DIR, "打开软件目录");
                if (_onRestart != null)
                    AppendMenu(menu, MF_STRING, (IntPtr)ID_RESTART, "重启");
                AppendMenu(menu, MF_SEPARATOR, IntPtr.Zero, null);
                AppendMenu(menu, MF_STRING, (IntPtr)ID_EXIT, "退出");
                GetCursorPos(out POINT p);
                uint cmd = TrackPopupMenu(menu, TPM_LEFTALIGN | TPM_RETURNCMD | TPM_RIGHTBUTTON,
                    p.X, p.Y, 0, _hwnd, IntPtr.Zero);
                DestroyMenu(menu);
                DispatchCommand((int)cmd);
            }
            catch { }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try { if (_added) Shell_NotifyIcon(NIM_DELETE, ref _nid); } catch { }
            try { if (_hIcon != IntPtr.Zero) DestroyIcon(_hIcon); } catch { }
            try { if (_hwnd != IntPtr.Zero) DestroyWindow(_hwnd); } catch { }
            _added = false;
            _hwnd = IntPtr.Zero;
            _hIcon = IntPtr.Zero;
        }

        [DllImport("user32.dll")]
        private static extern bool DestroyIcon(IntPtr hIcon);
    }
}
