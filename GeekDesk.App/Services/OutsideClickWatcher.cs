using System;
using System.Runtime.InteropServices;
using Avalonia.Threading;

namespace GeekDesk.App.Services
{
    /// <summary>
    /// 面板外点击检测：唤醒后窗口可能没抢到 Win32 前台焦点，此时 Window.Deactivated 永远不会触发，
    /// "失焦后关闭"就失效。这里不挂全局鼠标钩子（避免与远程控制通道冲突），
    /// 只在 UI 线程每 80ms 轮询鼠标左键下降沿，配合 GetCursorPos 判断点击是否落在面板矩形外。
    /// </summary>
    public sealed class OutsideClickWatcher : IDisposable
    {
        private const int VK_LBUTTON = 0x01;

        [StructLayout(LayoutKind.Sequential)]
        public struct PanelRect
        {
            public int X;
            public int Y;
            public int Width;
            public int Height;

            public bool Contains(int px, int py) =>
                px >= X && px < X + Width && py >= Y && py < Y + Height;
        }

        private readonly Func<PanelRect?> _rectProvider;
        private readonly Func<bool> _shouldIgnore;
        private readonly Action _onOutsideClick;
        private DispatcherTimer? _timer;
        private DispatcherTimer? _pendingTimer;
        private int _pendingX;
        private int _pendingY;
        private bool _wasDown;

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

        [DllImport("user32.dll")]
        private static extern bool GetCursorPos(out int x, out int y);

        public OutsideClickWatcher(Func<PanelRect?> rectProvider, Func<bool> shouldIgnore, Action onOutsideClick)
        {
            _rectProvider = rectProvider;
            _shouldIgnore = shouldIgnore;
            _onOutsideClick = onOutsideClick;
        }

        public void Start()
        {
            if (!OperatingSystem.IsWindows() || _timer != null) return;
            // 从当前实际状态起步：唤醒时左键若仍按着，必须先释放再按下才会触发下降沿。
            _wasDown = IsMouseDown();
            _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(80) };
            _timer.Tick += Tick;
            _timer.Start();
        }

        public void Stop()
        {
            _timer?.Stop();
            _timer = null;
            _pendingTimer?.Stop();
            _pendingTimer = null;
        }

        private static bool IsMouseDown() => (GetAsyncKeyState(VK_LBUTTON) & 0x8000) != 0;

        private void Tick(object? sender, EventArgs e)
        {
            bool down = IsMouseDown();
            if (down && !_wasDown && !_shouldIgnore())
            {
                try
                {
                    GetCursorPos(out int x, out int y);
                    var rect = _rectProvider();
                    if (rect.HasValue && !rect.Value.Contains(x, y))
                        ScheduleOutsideClick(x, y);
                }
                catch { }
            }
            _wasDown = down;
        }

        // 面板外点击延迟一拍再确认：让 Tapped/Click 等控件事件先分发。
        // 如果这一拍内发生了面板内点击（由 shouldIgnore 判断），就放弃隐藏。
        private void ScheduleOutsideClick(int x, int y)
        {
            _pendingX = x;
            _pendingY = y;
            _pendingTimer?.Stop();
            _pendingTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
            _pendingTimer.Tick += PendingTick;
            _pendingTimer.Start();
        }

        private void PendingTick(object? sender, EventArgs e)
        {
            _pendingTimer?.Stop();
            _pendingTimer = null;
            if (_shouldIgnore()) return;
            try
            {
                var rect = _rectProvider();
                if (rect.HasValue && !rect.Value.Contains(_pendingX, _pendingY))
                    _onOutsideClick();
            }
            catch { }
        }

        public void Dispose() => Stop();
    }
}
