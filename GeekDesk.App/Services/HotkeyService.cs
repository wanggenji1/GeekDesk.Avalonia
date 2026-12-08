using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace GeekDesk.App.Services
{
    /// <summary>双击唤醒支持的修饰键类型（Alt+Alt / Ctrl+Ctrl / Shift+Shift / Win+Win）。</summary>
    public enum DoubleModifierKind
    {
        Alt,
        Ctrl,
        Shift,
        Win
    }

    /// <summary>
    /// 全局热键：RegisterHotKey 注册组合键（Ctrl/Shift/Alt/Win + 字母/数字/功能键/方向键），
    /// 在隐藏线程上接收 WM_HOTKEY，通过回调切回 UI 线程。
    /// 相比低级鼠标钩子，RegisterHotKey 不挂载鼠标消息链，对远程桌面/远程控制软件友好。
    /// </summary>
    public sealed class HotkeyService : IDisposable
    {
        /// <summary>全局热键仅 Windows 可用；其它平台由应用内快捷键或托盘菜单替代。</summary>
        public static bool IsSupported => OperatingSystem.IsWindows();

        private const int WM_HOTKEY = 0x0312;
        private const uint MOD_ALT = 0x1;
        private const uint MOD_CONTROL = 0x2;
        private const uint MOD_SHIFT = 0x4;
        private const uint MOD_WIN = 0x8;
        private const uint MOD_NOREPEAT = 0x4000;

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint modifiers, uint vk);
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
        [DllImport("user32.dll", SetLastError = true)]
        private static extern int GetMessage(out Message lpMsg, IntPtr hWnd, uint min, uint max);
        [DllImport("user32.dll")]
        private static extern bool TranslateMessage(ref Message lpMsg);
        [DllImport("user32.dll")]
        private static extern IntPtr DispatchMessage(ref Message lpMsg);
        [DllImport("user32.dll")]
        private static extern void PostQuitMessage(int exitCode);

        [StructLayout(LayoutKind.Sequential)]
        private struct Message
        {
            public IntPtr hwnd;
            public uint message;
            public IntPtr wParam;
            public IntPtr lParam;
            public uint time;
            public int pt_x;
            public int pt_y;
        }

        private Thread _thread;
        private volatile bool _running;
        private readonly ManualResetEventSlim _registered = new(false);
        private readonly Action _onHotkey;
        private readonly uint _modifiers;
        private readonly uint _vk;
        private readonly int _id;

        /// <summary>生成唯一 hotkey id，避免多次注册（设置改动后重注册）时 ID 冲突。</summary>
        private static int _nextId = 0x5A4B;

        public HotkeyService(uint modifiers, uint vk, Action onHotkey)
        {
            _modifiers = modifiers;
            _vk = vk;
            _onHotkey = onHotkey;
            _id = Interlocked.Increment(ref _nextId);
        }

        /// <summary>
        /// 把组合键字符串解析为 Win32 modifiers + VK。
        /// 支持修饰键 Ctrl/Shift/Alt/Win(Cmd)，单键 A-Z / 0-9 / F1-F12 / Space / 方向键 / Home/End/PgUp/PgDn/Insert/Delete/Tab/Esc。
        /// </summary>
        /// <summary>
        /// 是否“双击修饰键”特殊模式（Alt+Alt / Ctrl+Ctrl / Shift+Shift / Win+Win），
        /// 用全局键盘钩子监听两次按下，非 RegisterHotKey。
        /// </summary>
        public static bool IsDoubleModifier(string str, out DoubleModifierKind kind)
        {
            kind = DoubleModifierKind.Alt;
            if (string.IsNullOrWhiteSpace(str)) return false;
            var parts = str.Split('+');
            if (parts.Length != 2) return false;
            string a = parts[0].Trim();
            string b = parts[1].Trim();
            if (!a.Equals(b, StringComparison.OrdinalIgnoreCase)) return false;

            if (a.Equals("Alt", StringComparison.OrdinalIgnoreCase)) { kind = DoubleModifierKind.Alt; return true; }
            if (a.Equals("Ctrl", StringComparison.OrdinalIgnoreCase) || a.Equals("Control", StringComparison.OrdinalIgnoreCase))
            { kind = DoubleModifierKind.Ctrl; return true; }
            if (a.Equals("Shift", StringComparison.OrdinalIgnoreCase)) { kind = DoubleModifierKind.Shift; return true; }
            if (a.Equals("Win", StringComparison.OrdinalIgnoreCase) || a.Equals("Cmd", StringComparison.OrdinalIgnoreCase))
            { kind = DoubleModifierKind.Win; return true; }
            return false;
        }

        /// <summary>是否“双击 Alt”特殊模式（保留兼容调用）。</summary>
        public static bool IsDoubleAlt(string str)
            => IsDoubleModifier(str, out var kind) && kind == DoubleModifierKind.Alt;

        public static bool TryParse(string str, out uint modifiers, out uint vk)
        {
            modifiers = 0;
            vk = 0;
            if (string.IsNullOrWhiteSpace(str)) return false;

            var parts = str.Split('+');
            foreach (var raw in parts)
            {
                string s = raw.Trim();
                if (s.Length == 0) return false;
                if (s.Equals("Ctrl", StringComparison.OrdinalIgnoreCase) || s.Equals("Control", StringComparison.OrdinalIgnoreCase))
                    modifiers |= MOD_CONTROL;
                else if (s.Equals("Shift", StringComparison.OrdinalIgnoreCase)) modifiers |= MOD_SHIFT;
                else if (s.Equals("Alt", StringComparison.OrdinalIgnoreCase)) modifiers |= MOD_ALT;
                else if (s.Equals("Win", StringComparison.OrdinalIgnoreCase) || s.Equals("Cmd", StringComparison.OrdinalIgnoreCase)) modifiers |= MOD_WIN;
                else
                {
                    uint key = ParseKey(s);
                    if (key == 0) return false;
                    vk = key; // 组合键里最后一个非修饰键为主键
                }
            }
            return modifiers != 0 && vk != 0;
        }

        private static uint ParseKey(string s)
        {
            if (s.Length == 1)
            {
                char ch = char.ToUpperInvariant(s[0]);
                if (ch >= 'A' && ch <= 'Z') return (uint)ch;
                if (ch >= '0' && ch <= '9') return (uint)ch;
            }
            if (s.StartsWith("F", StringComparison.OrdinalIgnoreCase)
                && int.TryParse(s.Substring(1), out int fn) && fn >= 1 && fn <= 12)
                return (uint)(0x70 + fn - 1); // VK_F1=0x70
            if (s.Equals("Space", StringComparison.OrdinalIgnoreCase)) return 0x20;
            if (s.Equals("Left", StringComparison.OrdinalIgnoreCase)) return 0x25;
            if (s.Equals("Up", StringComparison.OrdinalIgnoreCase)) return 0x26;
            if (s.Equals("Right", StringComparison.OrdinalIgnoreCase)) return 0x27;
            if (s.Equals("Down", StringComparison.OrdinalIgnoreCase)) return 0x28;
            if (s.Equals("Home", StringComparison.OrdinalIgnoreCase)) return 0x24;
            if (s.Equals("End", StringComparison.OrdinalIgnoreCase)) return 0x23;
            if (s.Equals("PgUp", StringComparison.OrdinalIgnoreCase) || s.Equals("PageUp", StringComparison.OrdinalIgnoreCase)) return 0x21;
            if (s.Equals("PgDn", StringComparison.OrdinalIgnoreCase) || s.Equals("PageDown", StringComparison.OrdinalIgnoreCase)) return 0x22;
            if (s.Equals("Insert", StringComparison.OrdinalIgnoreCase)) return 0x2D;
            if (s.Equals("Delete", StringComparison.OrdinalIgnoreCase)) return 0x2E;
            if (s.Equals("Tab", StringComparison.OrdinalIgnoreCase)) return 0x09;
            if (s.Equals("Esc", StringComparison.OrdinalIgnoreCase) || s.Equals("Escape", StringComparison.OrdinalIgnoreCase)) return 0x1B;
            if (s.Equals("Enter", StringComparison.OrdinalIgnoreCase)) return 0x0D;
            return 0;
        }

        /// <summary>规范化组合键显示文本（Ctrl+Shift+Q，首字母大写）。</summary>
        public static string Normalize(string str)
        {
            if (IsDoubleModifier(str, out var dk))
                return dk switch
                {
                    DoubleModifierKind.Alt => "Alt+Alt",
                    DoubleModifierKind.Ctrl => "Ctrl+Ctrl",
                    DoubleModifierKind.Shift => "Shift+Shift",
                    DoubleModifierKind.Win => "Win+Win",
                    _ => null
                };
            if (!TryParse(str, out _, out _)) return null;
            var parts = str.Split('+');
            for (int i = 0; i < parts.Length; i++)
            {
                string s = parts[i].Trim();
                if (s.Equals("Ctrl", StringComparison.OrdinalIgnoreCase) || s.Equals("Control", StringComparison.OrdinalIgnoreCase)) parts[i] = "Ctrl";
                else if (s.Equals("Shift", StringComparison.OrdinalIgnoreCase)) parts[i] = "Shift";
                else if (s.Equals("Alt", StringComparison.OrdinalIgnoreCase)) parts[i] = "Alt";
                else if (s.Equals("Win", StringComparison.OrdinalIgnoreCase) || s.Equals("Cmd", StringComparison.OrdinalIgnoreCase)) parts[i] = "Win";
                else if (s.Length == 1) parts[i] = char.ToUpperInvariant(s[0]).ToString();
            }
            return string.Join("+", parts);
        }

        /// <summary>热键是否成功注册并正在监听（已同步等待注册结果，失败为 false）。</summary>
        public bool IsRunning => _registered.IsSet && _running && _thread != null && _thread.IsAlive;

        public void Start()
        {
            if (!IsSupported) return;
            if (_running) return;
            _running = true;
            _thread = new Thread(Loop) { IsBackground = true, Name = "GeekDeskHotkey" + _id };
            _thread.Start();
            // 同步等待后台线程完成 RegisterHotKey，调用方立即检查 IsRunning 即可得到真实结果。
            try { _registered.Wait(TimeSpan.FromSeconds(2)); } catch { }
        }

        private void Loop()
        {
            if (!RegisterHotKey(IntPtr.Zero, _id, _modifiers | MOD_NOREPEAT, _vk))
            {
                _running = false;
                _registered.Set();
                System.Diagnostics.Debug.WriteLine("HotkeyService: 注册热键失败 mods=" + _modifiers + " vk=" + _vk + "（可能被占用或与待办热键冲突）");
                return;
            }
            _registered.Set();
            try
            {
                Message msg;
                while (_running && GetMessage(out msg, IntPtr.Zero, 0, 0) > 0)
                {
                    if (msg.message == WM_HOTKEY && msg.wParam.ToInt32() == _id)
                    {
                        try { _onHotkey?.Invoke(); } catch { }
                    }
                    TranslateMessage(ref msg);
                    DispatchMessage(ref msg);
                }
            }
            finally
            {
                UnregisterHotKey(IntPtr.Zero, _id);
            }
        }

        public void Dispose()
        {
            if (!_running) return;
            _running = false;
            try { PostQuitMessage(0); } catch { }
        }
    }
}
