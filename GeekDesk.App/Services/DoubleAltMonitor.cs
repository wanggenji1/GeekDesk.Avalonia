using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SharpHook;
using SharpHook.Data;

namespace GeekDesk.App.Services
{
    /// <summary>
    /// 双击修饰键唤醒监听（Alt+Alt / Ctrl+Ctrl / Shift+Shift / Win+Win）：
    /// 基于开源库 SharpHook（libuiohook）的全局键盘钩子。
    /// 实测：修饰键的 KeyReleased 事件到不了钩子（零条），GetAsyncKeyState 在远程/卡键场景
    /// 也不可靠（Alt 常驻 DOWN），因此判定完全基于 KeyPressed 事件序列 + 延迟确认：
    /// - 第 1 次按下 → 记起点；第 2 次按下（间隔在窗口内）→ 不立即触发，延迟 ConfirmMs 观察
    /// - ConfirmMs 内若无第 3 次按下 → 是手动双击，触发；有第 3 次 → 是长按 auto-repeat，作废
    /// 手动双击只有 2 次按下且之后停止，长按会连续快速产生 ≥3 次，这是唯一可靠区分点。
    /// 只启用 Keyboard 类型钩子，不挂鼠标消息链，降低对远程控制通道的影响。
    /// </summary>
    public sealed class DoubleAltMonitor : IDisposable
    {
        private const int DoubleClickMs = 500;
        private const int ConfirmMs = 200; // 第二次按下后观察是否有第三次（长按连发）
        private const int MinIntervalMs = 30; // 过滤极低间隔的重复事件

        private readonly Action _onDoubleAlt;
        private readonly DoubleModifierKind _kind;
        private readonly string _kindName;
        private EventLoopGlobalHook _hook;
        private Task _task;
        private bool _disposed;

        private readonly Stopwatch _sw = Stopwatch.StartNew();
        private readonly object _gate = new object();
        private long _firstPressMs;   // 本轮第一次按下的时间；0 = 本轮已作废/未开始
        private int _pressCount;      // 本轮累计的 KeyPressed 次数（≥3 视为长按连发）
        private CancellationTokenSource _confirmCts; // 第二次按下后的延迟确认

        public static bool IsSupported => OperatingSystem.IsWindows();

        /// <summary>
        /// 钩子是否仍在运行。libuiohook 是全局单例：若别处 Stop/Dispose 了另一个 hook 实例，
        /// 本实例的 RunAsync 会被连带结束却收不到异常（表现为"任务已正常结束"），
        /// 调用方可据此判断需要重建。
        /// </summary>
        public bool IsRunning => _hook != null && !_disposed && _task != null && !_task.IsCompleted;

        public DoubleAltMonitor(Action onDoubleAlt, DoubleModifierKind kind = DoubleModifierKind.Alt)
        {
            _onDoubleAlt = onDoubleAlt;
            _kind = kind;
            _kindName = kind switch
            {
                DoubleModifierKind.Ctrl => "Ctrl",
                DoubleModifierKind.Shift => "Shift",
                DoubleModifierKind.Win => "Win",
                _ => "Alt"
            };
        }

        public void Start()
        {
            if (!IsSupported || _disposed || _hook != null) return;
            try
            {
                Log("Start: 正在创建 SharpHook 全局键盘钩子");
                _hook = new EventLoopGlobalHook();
                _hook.KeyPressed += OnKeyPressed;
                // 不订阅 KeyReleased：实测修饰键的释放事件到不了钩子；
                // 也不用 GetAsyncKeyState：远程会话里修饰键可能常驻 DOWN，读到的是假状态。
                _task = _hook.RunAsync(GlobalHookType.Keyboard);
                Log("Start: 键盘钩子已提交运行（Task 状态=" + (_task?.Status.ToString() ?? "null") + "）");
                ObserveTask(_task);
            }
            catch (Exception ex)
            {
                Log("Start 失败: " + ex);
                Dispose();
            }
        }

        private async void ObserveTask(Task task)
        {
            if (task == null) return;
            try
            {
                await task.ConfigureAwait(false);
                Log("键盘钩子任务已正常结束");
            }
            catch (Exception ex)
            {
                Log("键盘钩子任务异常终止: " + ex);
            }
        }

        private static void Log(string message)
        {
            try
            {
                string dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GeekDesk");
                Directory.CreateDirectory(dir);
                File.AppendAllText(
                    Path.Combine(dir, "avalonia.log"),
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " [DoubleAlt] " + message + Environment.NewLine);
            }
            catch { }
        }

        private bool IsTargetModifier(KeyCode code)
        {
            return _kind switch
            {
                DoubleModifierKind.Ctrl => code == KeyCode.VcLeftControl || code == KeyCode.VcRightControl,
                DoubleModifierKind.Shift => code == KeyCode.VcLeftShift || code == KeyCode.VcRightShift,
                DoubleModifierKind.Win => code == KeyCode.VcLeftMeta || code == KeyCode.VcRightMeta,
                _ => code == KeyCode.VcLeftAlt || code == KeyCode.VcRightAlt
            };
        }

        private void OnKeyPressed(object sender, KeyboardHookEventArgs e)
        {
            // Ctrl 长按 + 任意键误唤醒修复：
            // 观察到第二次目标修饰键按下后、延迟确认窗口内，只要出现任何"非目标键"按下
            // （如 Ctrl 长按期间按 C、V 等），说明用户在用组合键，不是双击修饰键 → 立即作废本轮。
            if (!IsTargetModifier(e.Data.KeyCode))
            {
                CancellationTokenSource pending;
                lock (_gate)
                {
                    if (_pressCount == 0) return;
                    pending = _confirmCts;
                    _confirmCts = null;
                    _firstPressMs = 0;
                    _pressCount = 0;
                    Log("[OTHER_KEY_CANCEL] 双击确认期内出现其它键 " + e.Data.KeyCode + "，作废本轮");
                }
                try { pending?.Cancel(); } catch { }
                return;
            }
            long now = _sw.ElapsedMilliseconds;
            CancellationTokenSource cancel = null;

            lock (_gate)
            {
                if (_firstPressMs == 0 || now - _firstPressMs > DoubleClickMs)
                {
                    // 新的一轮：窗口未开始或上一轮已超时
                    _firstPressMs = now;
                    _pressCount = 1;
                    cancel = _confirmCts;
                    _confirmCts = null;
                    Log("收到 " + _kindName + " 按下: " + e.Data.KeyCode + " ms=" + now + " #1");
                }
                else
                {
                    long elapsed = now - _firstPressMs;
                    if (elapsed < MinIntervalMs) return; // 极低间隔的重复事件
                    _pressCount++;
                    Log("收到 " + _kindName + " 按下 #" + _pressCount + " ms=" + now + " 间隔=" + elapsed);

                    if (_pressCount >= 3)
                    {
                        // 长按 auto-repeat：连续第 3 次按下，作废本轮并取消待确认的双击
                        cancel = _confirmCts;
                        _confirmCts = null;
                        _firstPressMs = 0;
                        _pressCount = 0;
                        Log("[LONG_CANCEL] 判定为长按连发（窗口内第 3 次按下），本轮作废");
                    }
                    else // _pressCount == 2：先不触发，延迟观察是否有第 3 次
                    {
                        cancel = _confirmCts;
                        _confirmCts = new CancellationTokenSource();
                        Log("第 2 次按下，延迟 " + ConfirmMs + "ms 确认是否双击");
                    }
                }
            }

            try { cancel?.Cancel(); } catch { }
            if (_pressCount == 2 && _confirmCts != null)
                _ = ConfirmDoubleTapAsync(_confirmCts.Token);
        }

        /// <summary>
        /// 第二次按下后延迟 ConfirmMs：期间若没有第 3 次按下（被 OnKeyPressed 取消/作废），
        /// 说明是手动双击，触发唤醒；若有第 3 次（长按连发），token 被取消，不触发。
        /// </summary>
        private async Task ConfirmDoubleTapAsync(CancellationToken token)
        {
            try
            {
                await Task.Delay(ConfirmMs, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { return; }
            catch { return; }

            CancellationTokenSource done;
            lock (_gate)
            {
                if (_pressCount != 2 || _firstPressMs == 0) return; // 已被后续按下作废
                _firstPressMs = 0;
                _pressCount = 0;
                done = _confirmCts;
                _confirmCts = null;
            }
            try { done?.Dispose(); } catch { }
            Log("[DOUBLE_HIT] 双击 " + _kindName + " 命中（已排除长按连发），触发唤醒");
            try { _onDoubleAlt?.Invoke(); } catch (Exception ex) { Log("唤醒回调异常: " + ex); }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try
            {
                CancellationTokenSource cts;
                lock (_gate)
                {
                    cts = _confirmCts;
                    _confirmCts = null;
                }
                try { cts?.Cancel(); cts?.Dispose(); } catch { }
            }
            catch { }
            try
            {
                if (_hook != null)
                {
                    _hook.KeyPressed -= OnKeyPressed;
                    _hook.Stop();
                    _hook.Dispose();
                }
            }
            catch { }
            _hook = null;
            _task = null;
        }
    }
}
