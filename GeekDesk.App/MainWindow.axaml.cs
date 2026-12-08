using System;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using Avalonia.Media.Imaging;
using GeekDesk.App.Services;
using GeekDesk.App.ViewModels;
using GeekDesk.ViewModel;

namespace GeekDesk.App;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm;
    private readonly DataStore _store;
    private HotkeyService _hotkey;
    private DoubleAltMonitor _doubleAlt;
    private HotkeyService _todoHotkey;
    private string _keyboardWakeupSignature; // 避免重复 Dispose/重建导致 SharpHook 全局钩子被连带停掉
    private ReminderService _reminder;
    private bool _loaded;

    public MainWindow()
    {
        InitializeComponent();

        string dataPath = ResolveDataPath();
        _store = new DataStore(dataPath);
        if (Environment.GetCommandLineArgs().Any(a => string.Equals(a, "--no-save", StringComparison.OrdinalIgnoreCase)))
            _store.ReadOnly = true;
        _vm = new MainViewModel(_store);
        DataContext = _vm;

        Title = "GeekDesk - " + dataPath;
        if (_vm.RawConfig.WindowWidth > 400) Width = _vm.RawConfig.WindowWidth;
        if (_vm.RawConfig.WindowHeight > 300) Height = _vm.RawConfig.WindowHeight;
        Topmost = _vm.Config.AlwaysTopmost;

        // 透明窗口：卡片圆角外要透出桌面必须保留 Transparent 透明级别。
        // 远程下曾强制 None 导致四角填充系统白底（"白角"），故不再强制降级。
        // 空气墙由 ToggleVisible 显示前 Opacity=1 + CenterOnScreen 居中规避。
        TransparencyLevelHint = new[] { WindowTransparencyLevel.Transparent };

        Closing += OnClosing;
        Opened += OnOpened;
        Activated += OnActivated;
        Deactivated += OnDeactivated;
        // 窗口尺寸变化时重裁圆角区域（SetWindowRgn 用像素尺寸，缩放/拖动后必须同步）
        SizeChanged += OnSizeChanged;
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs e) => RefreshWindowRegion();

    /// <summary>
    /// 窗口圆角由卡片 Border 的 CornerRadius + 窗口 Transparent 透明级别实现（圆角外透出桌面）。
    /// 曾尝试 Win32 SetWindowRgn 裁剪窗口，但无透明合成时四角会被系统填白（"白角"），已弃用。
    /// 保留此空方法供设置窗口关闭时的刷新调用点兼容。
    /// </summary>
    public void RefreshWindowRegion()
    {
        // no-op：圆角由 XAML 卡片 Border 处理
    }

    /// <summary>
    /// 初始化/刷新托盘图标。ShowBarIcon=false 时不创建托盘；运行中改配置由 RefreshTray 调用。
    /// 图标采用三级兜底（嵌入资源 → 程序目录文件 → 应用图标），避免单一路径失败导致托盘完全不出现。
    /// </summary>
    private void SetupTray()
    {
        try
        {
            _tray?.Dispose();
            _tray = null;
            _nativeTray?.Dispose();
            _nativeTray = null;

            if (!_vm.RawConfig.ShowBarIcon)
            {
                _vm.Status = "托盘图标已按配置关闭";
                return;
            }

            // Windows 使用原生 Shell_NotifyIcon：Avalonia 12 的 TrayIcon 在本机不注册，
            // 原生实现自建消息窗口，图标 100% 出现在通知区。
            if (OperatingSystem.IsWindows())
            {
                string iconFile = System.IO.Path.Combine(AppContext.BaseDirectory, "Resources", "tray.ico");
                if (!System.IO.File.Exists(iconFile))
                {
                    iconFile = System.IO.Path.Combine(AppContext.BaseDirectory, "tray.ico");
                }
                // 托盘 WndProc 运行在 UI 线程（创建于 OnOpened），回调里直接调用即可；
                // 之前套一层 Dispatcher.Post，在 TrackPopupMenu 模态循环中不稳定，弹窗出不来。
                _nativeTray = new WindowsTrayIcon(
                    iconFile,
                    () => ToggleVisible(),
                    ShowSettingsFromTray,
                    ShowRemindersFromTray,
                    ExitApp,
                    () => _vm.RawConfig.EnableAppHotKey != false
                        ? "呼出方式：快捷键（点击切换为鼠标中键）"
                        : "呼出方式：鼠标中键（点击切换为快捷键）",
                    ToggleWakeMode);
                bool ok = _nativeTray.Start();
                _vm.Status = ok ? "托盘图标已启用" : "托盘初始化失败: Shell_NotifyIcon 返回 false";
                TryLog("Windows 原生托盘 Start=" + ok + " IconSource=" + _nativeTray.LastIconSource + " IconFile=" + iconFile);
                return;
            }

            var menu = new NativeMenu();
            var toggle = new NativeMenuItem("显示/隐藏面板");
            toggle.Click += (_, _) => ToggleVisible();
            var settings = new NativeMenuItem("设置");
            settings.Click += async (_, _) => await DialogHelper.Show(new SettingsWindow(_vm), this);
            var reminders = new NativeMenuItem("定时提醒");
            reminders.Click += async (_, _) => await DialogHelper.Show(new ReminderManagerWindow(_vm), this);
            var exit = new NativeMenuItem("退出");
            exit.Click += (_, _) => ExitApp();
            menu.Items.Add(toggle);
            menu.Items.Add(new NativeMenuItemSeparator());
            menu.Items.Add(reminders);
            menu.Items.Add(settings);
            menu.Items.Add(new NativeMenuItemSeparator());
            menu.Items.Add(exit);

            // 顺序很重要：必须先设 Icon 再设 IsVisible=true，
            // 否则 Avalonia 在 Icon 还是 null 时处理 IsVisible，跳过原生托盘图标注册。
            var tray = new TrayIcon
            {
                ToolTipText = "GeekDesk - 单击显示/隐藏",
                Menu = menu
            };
            tray.Clicked += (_, _) => ToggleVisible();
            tray.Icon = LoadTrayIcon();
            tray.IsVisible = true;
            _tray = tray;
            _vm.Status = "托盘图标已启用";
            TryLog("托盘图标已启用, Icon=" + (tray.Icon != null ? "OK" : "NULL"));
        }
        catch (Exception ex)
        {
            _vm.Status = "托盘初始化失败: " + ex.Message;
            TryLog("托盘初始化失败: " + ex);
        }
    }

    /// <summary>供设置页改动"显示托盘图标"后实时刷新。</summary>
    public void RefreshTray() => SetupTray();

    /// <summary>供设置页改动窗口视觉设置后立即生效：置顶 / 毛玻璃。</summary>
    public void ApplyVisualSettings()
    {
        Topmost = _vm.Config.AlwaysTopmost;
        TransparencyLevelHint = _vm.Config.BlurEffect && !_vm.Config.PMModel
            ? new[] { WindowTransparencyLevel.Blur, WindowTransparencyLevel.Transparent }
            : new[] { WindowTransparencyLevel.Transparent };
    }

    private WindowIcon LoadTrayIcon()
    {
        // 1) 托盘专用极简 16x16 ICO（Windows 通知区对大尺寸/多帧 ICO 兼容性差）
        try
        {
            var stream = AssetLoader.Open(new Uri("avares://GeekDesk.App/Resources/tray.ico"));
            if (stream != null) return new WindowIcon(stream);
        }
        catch { }
        // 2) 程序目录的托盘 ICO
        try
        {
            string file = System.IO.Path.Combine(AppContext.BaseDirectory, "Resources", "tray.ico");
            if (System.IO.File.Exists(file)) return new WindowIcon(file);
        }
        catch { }
        // 3) 原版 Logo
        try
        {
            var stream = AssetLoader.Open(new Uri("avares://GeekDesk.App/Resources/geekdesk.ico"));
            if (stream != null) return new WindowIcon(stream);
        }
        catch { }
        // 3) 应用图标兜底
        try
        {
            if (Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime d
                && d.MainWindow?.Icon != null) return d.MainWindow.Icon;
        }
        catch { }
        return null;
    }

    private void TryLog(string message)
    {
        try
        {
            string dir = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GeekDesk");
            System.IO.Directory.CreateDirectory(dir);
            System.IO.File.AppendAllText(
                System.IO.Path.Combine(dir, "avalonia.log"),
                DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " " + message + Environment.NewLine);
        }
        catch { }
    }

    private TrayIcon _tray;
    private WindowsTrayIcon _nativeTray;
    private MouseMiddleHook _middleHook;
    private bool _exitRequested;
    private bool _suppressAutoHide; // 托盘对话框显示期间抑制失焦自动隐藏，避免 owner 被藏掉

    private void OnActivated(object sender, EventArgs e)
    {
        // 会话恢复/锁屏回来后窗口重新激活时重建位图，避免图像缓存失效导致空白。
        if (_loaded) _vm.RefreshAllBitmaps();
    }

    private void OnDeactivated(object sender, EventArgs e)
    {
        // 对齐原版：失焦后关闭（LOST_FOCUS）。托盘菜单/设置弹窗等自身导致的失焦不隐藏。
        if (!_loaded || _exitRequested || !IsVisible || _suppressAutoHide) return;
        if (_vm.RawConfig.AppHideType != GeekDesk.Constant.AppHideType.LOST_FOCUS) return;
        Hide();
        try { _vm.Save(); } catch { }
    }

    /// <summary>
    /// 启动图标并按 AppHideType=START_EXE 时自动隐藏面板（对齐原版 ProcessUtil）。
    /// 路径丢失：Toast 提示 + 不关闭面板 + 打标识；启动失败：Toast 提示 + 正常关闭。
    /// </summary>
    private void LaunchAndMaybeHide(IconViewModel vm, bool admin = false)
    {
        bool ok = _vm.Launch(vm, out string failureReason, admin);
        if (!ok)
        {
            if (failureReason == "路径丢失")
            {
                // 路径丢失：仅 Toast + 打标识，面板保持打开让用户处理
                ToastHelper.Show(this, "此软件路径丢失，启动失败：" + vm.Name, isError: true);
                return;
            }
            // 路径存在但启动失败：Toast 后按正常流程关闭面板
            ToastHelper.Show(this, "应用打开失败：" + vm.Name, isError: true);
        }
        if (ok || failureReason == "启动失败")
        {
            if (_vm.RawConfig.AppHideType == GeekDesk.Constant.AppHideType.START_EXE)
            {
                Hide();
                try { _vm.Save(); } catch { }
            }
        }
    }

    private static string ResolveDataPath()
    {
        // 1) 命令行参数：--data <path>（显式指定优先级最高）
        string[] args = Environment.GetCommandLineArgs();
        for (int i = 0; i < args.Length - 1; i++)
            if (string.Equals(args[i], "--data", StringComparison.OrdinalIgnoreCase))
                return args[i + 1];

        // 2) 默认数据库落在程序运行目录（exe 同目录）的 Data 文件，与旧版一致、用户可见。
        //    发布版不携带任何本机专属数据；首次运行由 Save 自动创建空 Data。
        return DataStore.DefaultDataPath;
    }

    private void OnOpened(object sender, EventArgs e)
    {
        _loaded = true;
        _vm.Status = "已加载 " + _vm.Menus.Count + " 个菜单 / 当前 " + _vm.Icons.Count + " 个图标";

        // 把窗口裁成真实圆角（卡片铺满窗口后，只有裁窗口本身才有圆角、且不露白边）。
        RefreshWindowRegion();

        // 启动时把用户保存的渐变色同步到全局弹窗背景资源（App.axaml 里是写死的默认值）。
        _vm.Config.ApplyDialogBackground();

        // 托盘在窗口真正打开后初始化：过早创建在部分桌面环境会被系统吞掉。
        SetupTray();

        // 全局热键 + 鼠标钩子（可在设置改动后重注册）
        ApplyWakeupBindings();

        // 定时提醒：5 秒轮询，到点弹通知
        _reminder = new ReminderService(_vm, OnReminderDue);
        _reminder.Start();

        // 每次启动全量校验所有快捷路径，给丢失项打标识并汇总轻提示
        int missing = _vm.ValidateAllPaths();
        if (missing > 0)
        {
            _vm.Status = "检测到 " + missing + " 个快捷方式路径丢失（图标已标记）";
            ToastHelper.Show(this, "检测到 " + missing + " 个软件路径丢失，图标已标记", isError: true);
        }

        // 自定义图标 URL / 图标描述 URL：启动时异步拉取，失败只记日志不影响主流程
        _ = LoadOnlineIconsAsync();

        // 调试：--test-notification 启动时弹一条示例通知（仅用于验收，不影响正常启动）
        if (Environment.GetCommandLineArgs().Any(a => string.Equals(a, "--test-notification", StringComparison.OrdinalIgnoreCase)))
        {
            var demo = new GeekDesk.ViewModel.ToDoInfo
            {
                Title = "测试提醒",
                Msg = "这是一条测试提醒，检查右下角气泡样式。",
                ExeTime = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")
            };
            OnReminderDue(demo);
        }
    }

    /// <summary>
    /// 从设置里的两个 URL 加载在线图标（对齐原版 CustomIconUrl / CustomIconJsonUrl）：
    /// CustomIconJsonUrl 指向一个 JSON 数组，每项含 name 与 path/url；
    /// 若仅配置 CustomIconUrl，则把它当作单个图标加入当前菜单。失败只记日志。
    /// </summary>
    private async Task LoadOnlineIconsAsync()
    {
        string jsonUrl = _vm.Config.CustomIconJsonUrl;
        string iconUrl = _vm.Config.CustomIconUrl;
        if (string.IsNullOrWhiteSpace(jsonUrl) && string.IsNullOrWhiteSpace(iconUrl)) return;
        try
        {
            using var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(8) };
            if (!string.IsNullOrWhiteSpace(jsonUrl))
            {
                string json = await http.GetStringAsync(jsonUrl);
                using var doc = System.Text.Json.JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Array)
                {
                    int added = 0;
                    foreach (var el in doc.RootElement.EnumerateArray())
                    {
                        string name = el.TryGetProperty("name", out var n) ? n.GetString() : null;
                        string path = el.TryGetProperty("path", out var p) ? p.GetString()
                                    : el.TryGetProperty("url", out var u) ? u.GetString() : null;
                        if (string.IsNullOrWhiteSpace(path)) continue;
                        if (!string.IsNullOrWhiteSpace(iconUrl) && !path.Contains("://", StringComparison.Ordinal))
                            path = iconUrl.TrimEnd('/') + "/" + path.TrimStart('/');
                        _vm.AddUrl(path, name ?? System.IO.Path.GetFileNameWithoutExtension(path));
                        added++;
                    }
                    TryLog("在线图标描述已加载: " + jsonUrl + " 新增=" + added);
                }
            }
            else if (!string.IsNullOrWhiteSpace(iconUrl))
            {
                _vm.AddUrl(iconUrl, System.IO.Path.GetFileNameWithoutExtension(iconUrl));
                TryLog("在线图标已加载: " + iconUrl);
            }
        }
        catch (Exception ex)
        {
            TryLog("在线图标加载失败（不影响本地图标）: " + ex.Message);
        }
    }

    /// <summary>
    /// 托盘菜单切换呼出方式：键盘快捷键 ⇄ 鼠标中键，互斥且立即生效、持久化。
    /// 远程会话下鼠标中键钩子会被保护性禁用，此时保持快捷键并提示。
    /// </summary>
    private void ToggleWakeMode()
    {
        bool useKeyboard = _vm.RawConfig.EnableAppHotKey != false;
        string remoteProc = MouseMiddleHook.DetectedRemoteControlProcess();
        bool remote = MouseMiddleHook.IsRemoteSession;
        bool riskyRemote = remote || remoteProc != null;

        if (useKeyboard)
        {
            if (riskyRemote)
            {
                string msg = "远程环境下鼠标中键呼出不可用，已保持快捷键方式（" + (remote ? "RDP" : remoteProc) + "）";
                _vm.Status = msg;
                ToastHelper.Show(this, msg, isError: true);
                TryLog("切换呼出方式：远程环境（" + (remote ? "RDP" : remoteProc) + "）禁用鼠标中键，保持快捷键");
                return;
            }
            _vm.RawConfig.EnableAppHotKey = false;
            _vm.RawConfig.MouseMiddleShow = true;
            _vm.Status = "呼出方式已切换为：鼠标中键";
            ToastHelper.Show(this, "呼出方式已切换为：鼠标中键");
        }
        else
        {
            _vm.RawConfig.EnableAppHotKey = true;
            _vm.RawConfig.MouseMiddleShow = false;
            _vm.Status = "呼出方式已切换为：快捷键";
            ToastHelper.Show(this, "呼出方式已切换为：快捷键");
        }

        ApplyWakeupBindings();
        try { _vm.Save(); } catch { }
        TryLog("呼出方式切换完成: EnableAppHotKey=" + _vm.RawConfig.EnableAppHotKey + " MouseMiddleShow=" + _vm.RawConfig.MouseMiddleShow);
    }

    /// <summary>
    /// 按当前配置注册唤醒方式。Alt+Alt 用 SharpHook 全局键盘钩子（远程友好），
    /// 其它组合用 RegisterHotKey；鼠标中键用 WH_MOUSE_LL 低级钩子（远程/检测到远程控制软件时强制禁用，
    /// 避免挤掉远程控制通道）。
    /// </summary>
    public void ApplyWakeupBindings()
    {
        // 键盘唤醒：Alt+Alt 用 SharpHook 全局键盘钩子，其它组合用 RegisterHotKey。
        // ⚠ libuiohook 是进程级全局单例：反复 Dispose+新建会让旧实例的 Stop() 连带停掉刚启动的新实例
        //   （日志表现"键盘钩子任务已正常结束"，之后再按 Alt 完全无事件）。因此配置未变且钩子仍活着时
        //   绝不重建；只有配置真变了、或检测到钩子已意外结束才重建。
        string hotkey = _vm.RawConfig.HotkeyStr;
        bool hotkeyEnabled = _vm.RawConfig.EnableAppHotKey != false;
        string signature = hotkeyEnabled ? hotkey : "disabled";
        bool doubleAltAlive = _doubleAlt != null && _doubleAlt.IsRunning;
        // ⚠ 必须把 EnableAppHotKey 并入判定：鼠标中键模式下 EnableAppHotKey=false，
        //   若仍按字符串认出 Ctrl+Ctrl 会把"配置未变"判成需要键盘钩子存活 → 每次都重建。
        bool isDoubleModifier = HotkeyService.IsDoubleModifier(hotkey, out var doubleKind);
        bool doubleAltConfig = hotkeyEnabled && isDoubleModifier;
        // 组合键注册失败时 IsRunning=false；若签名未变但热键已死，必须重建（否则改错键后永久失效）。
        bool comboAlive = _hotkey != null && _hotkey.IsRunning;
        bool comboConfig = hotkeyEnabled && !doubleAltConfig
            && HotkeyService.TryParse(hotkey, out _, out _);
        bool keyboardUnchanged = signature == _keyboardWakeupSignature
            && (doubleAltConfig ? doubleAltAlive : comboConfig ? comboAlive : true);

        if (keyboardUnchanged)
        {
            TryLog("键盘唤醒配置未变且监听存活，跳过重建（保护 SharpHook 全局钩子）");
        }
        else
        {
            // ⚠ 必须先释放待办热键再注册主热键：用户把主热键切到 "Ctrl+Shift+Q"（默认待办键）时，
            //   旧待办热键仍占着同一组合 → RegisterHotKey 失败 → 静默死亡。
            _todoHotkey?.Dispose();
            _todoHotkey = null;
            _hotkey?.Dispose();
            _hotkey = null;
            _doubleAlt?.Dispose();
            _doubleAlt = null;
            TryLog("唤醒绑定开始: HotkeyStr=\"" + hotkey + "\" EnableAppHotKey=" + _vm.RawConfig.EnableAppHotKey);
            if (_vm.RawConfig.EnableAppHotKey != false)
            {
                if (doubleAltConfig)
                {
                    string kindName = doubleKind switch
                    {
                        DoubleModifierKind.Ctrl => "Ctrl+Ctrl",
                        DoubleModifierKind.Shift => "Shift+Shift",
                        DoubleModifierKind.Win => "Win+Win",
                        _ => "Alt+Alt"
                    };
                    TryLog("采用 " + kindName + " 双击监听（SharpHook 全局键盘钩子）");
                    _doubleAlt = new DoubleAltMonitor(() => ToggleVisible(centerOnScreen: true), doubleKind);
                    _doubleAlt.Start();
                }
                else if (HotkeyService.TryParse(hotkey, out uint mods, out uint vk))
                {
                    TryLog("采用组合键 RegisterHotKey: mods=" + mods + " vk=" + vk);
                    _hotkey = new HotkeyService(mods, vk, () => ToggleVisible(centerOnScreen: true));
                    _hotkey.Start();
                    // 注册失败通常是被别的进程占用；记录诊断并保持 signature 未落地，下次调用可重试。
                    if (!_hotkey.IsRunning)
                        TryLog("主热键注册失败（组合键可能被占用）: " + hotkey);
                }
                else
                {
                    TryLog("热键配置无效且非双击修饰键（Alt+Alt/Ctrl+Ctrl/Shift+Shift/Win+Win），未注册任何键盘唤醒: \"" + hotkey + "\"");
                }
            }
            // 只有注册成功（或配置本就禁用/无效）才落地签名，失败留空以便重试。
            bool mainOk = doubleAltConfig ? (_doubleAlt != null && _doubleAlt.IsRunning)
                : comboConfig ? comboAlive : true;
            if (mainOk) _keyboardWakeupSignature = signature;
        }

        // 待办热键：独立注册，打开定时提醒管理窗口（对齐原版 EnableTodoHotKey + ToDoHotkeyStr）。
        // 若与已注册的主热键同为组合键且完全冲突，跳过待办热键（主热键优先，避免静默注册失败）。
        bool skipTodo = _hotkey != null && _hotkey.IsRunning
            && HotkeyService.TryParse(_vm.RawConfig.ToDoHotkeyStr, out uint tMods, out uint tVk)
            && HotkeyService.TryParse(hotkey, out uint mMods, out uint mVk)
            && tMods == mMods && tVk == mVk;
        if (skipTodo)
        {
            TryLog("待办热键与主唤醒热键相同，已跳过待办热键: " + _vm.RawConfig.ToDoHotkeyStr);
        }
        else if (_vm.RawConfig.EnableTodoHotKey != false
            && HotkeyService.TryParse(_vm.RawConfig.ToDoHotkeyStr, out uint todoMods, out uint todoVk))
        {
            _todoHotkey = new HotkeyService(todoMods, todoVk, () =>
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    try { _ = DialogHelper.Show(new ReminderManagerWindow(_vm), this); }
                    catch (Exception ex) { TryLog("待办热键打开失败: " + ex.Message); }
                }));
            _todoHotkey.Start();
            TryLog("待办热键已注册: " + _vm.RawConfig.ToDoHotkeyStr);
        }

        // 鼠标中键钩子：远程会话（RDP 标志）或检测到第三方远程软件进程时强制禁用。
        _middleHook?.Dispose();
        _middleHook = null;
        bool remote = MouseMiddleHook.IsRemoteSession;
        string rcProc = MouseMiddleHook.DetectedRemoteControlProcess();
        bool riskyRemote = remote || rcProc != null;
        if (_vm.RawConfig.MouseMiddleShow != false && !riskyRemote)
        {
            _middleHook = new MouseMiddleHook(() => ToggleVisible());
            _middleHook.Start();
            TryLog("鼠标中键钩子已启用（本地会话，未检测到远程控制软件）");
        }
        else if (_vm.RawConfig.MouseMiddleShow != false && riskyRemote)
        {
            string reason = remote ? "系统远程会话(RDP)" : "检测到远程控制软件进程: " + rcProc;
            TryLog("远程风险环境（" + reason + "）：已禁用鼠标中键低级钩子以避免阻塞远程控制通道，请用热键 " + hotkey + " 或托盘呼出");
            _vm.Status = "远程环境：中键呼出已禁用，请用热键 " + hotkey;
        }
        else
        {
            TryLog("鼠标中键呼出按配置关闭");
        }
    }

    private void OnReminderDue(GeekDesk.ViewModel.ToDoInfo info)
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            try
            {
                var dlg = new ReminderNotification(info, i => _vm.Save());
                dlg.Show();
            }
            catch { }
        });
    }

    /// <summary>是否启用窗口显隐动画：设置项开启且未处于性能模式（性能模式强制关动画以省资源）。</summary>
    private bool WindowAnimationEnabled => _vm.RawConfig.AppAnimation && !_vm.Config.PMModel;

    private void ToggleVisible(bool centerOnScreen = false)
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (IsVisible)
            {
                if (WindowAnimationEnabled)
                    FadeOutThenHide();
                else
                    Hide();
                return;
            }

            // 修复"空气墙"：远程会话下透明合成失效会让窗口不可见但仍拦截点击。
            // 显示前强制不透明度=1，确保窗口真正可见、不吞掉点击；
            // 透明级别保持 Transparent（圆角外透出桌面），远程下也不降级为 None（否则四角填白）。
            // 毛玻璃设置项：开启时用 Blur 透明级别（窗口背景模糊），关闭仍是 Transparent。
            TransparencyLevelHint = _vm.Config.BlurEffect && !_vm.Config.PMModel
                ? new[] { WindowTransparencyLevel.Blur, WindowTransparencyLevel.Transparent }
                : new[] { WindowTransparencyLevel.Transparent };
            Opacity = WindowAnimationEnabled ? 0 : 1;

            _vm.RefreshAllBitmaps();
            Show();

            // 键盘热键唤醒（Alt+Alt / 组合键）固定到屏幕中心，不受"跟随鼠标"影响；
            // 鼠标中键、托盘呼出保持原语义（跟随鼠标或沿用上次位置）。
            if (centerOnScreen)
                CenterOnScreen();
            else if (_vm.RawConfig.FollowMouse)
                CenterAtCursor();

            // ⚠ Avalonia Activate() 对 ShowInTaskbar=False 的无边框透明窗在部分会话只激活内部状态，
            //   窗口仍被其它软件压在下面。用 Win32 SetWindowPos(HWND_TOPMOST/NOTOPMOST) 按"窗口置顶"
            //   配置钉住并抢焦点，保证呼出即可见。
            Activate();
            WindowForegroundHelper.BringToFront(this, _vm.Config.AlwaysTopmost);
            if (WindowAnimationEnabled) FadeIn();
            TryLog("面板已显示: Bounds=" + Bounds + " 居中=" + centerOnScreen + " 动画=" + WindowAnimationEnabled);
        });
    }

    /// <summary>显示淡入：0→1，共 6 帧约 120ms。结束强制 Opacity=1 防止远程合成残留半透明空气墙。</summary>
    private async void FadeIn()
    {
        try
        {
            for (int i = 1; i <= 6; i++)
            {
                Opacity = i / 6.0;
                await Task.Delay(20);
            }
        }
        catch { }
        finally { Opacity = 1; }
    }

    /// <summary>隐藏淡出：1→0，共 6 帧约 120ms，结束后 Hide 并复位 Opacity。</summary>
    private async void FadeOutThenHide()
    {
        try
        {
            for (int i = 5; i >= 0; i--)
            {
                Opacity = i / 6.0;
                await Task.Delay(20);
            }
        }
        catch { }
        finally
        {
            Hide();
            Opacity = 1; // 复位，下次显示从这里起步
        }
    }

    /// <summary>把窗口放到主屏工作区正中心（键盘热键唤醒用，避免"随机位置"）。</summary>
    private void CenterOnScreen()
    {
        try
        {
            var screen = Screens.Primary ?? Screens.ScreenFromWindow(this);
            if (screen == null) return;
            var area = screen.WorkingArea;
            int x = (int)Math.Round(area.X + (area.Width - Width) / 2.0);
            int y = (int)Math.Round(area.Y + (area.Height - Height) / 2.0);
            Position = new PixelPoint(x, y);
            TryLog("键盘唤醒居中到屏幕中心: Position=" + Position);
        }
        catch (Exception ex) { TryLog("键盘唤醒居中失败: " + ex); }
    }

    /// <summary>把窗口中心对齐到当前鼠标位置，并确保在屏幕可视范围内。</summary>
    private void CenterAtCursor()
    {
        try
        {
            double cursorX, cursorY;
            if (OperatingSystem.IsWindows() && TryGetCursorPos(out int wx, out int wy))
            {
                cursorX = wx;
                cursorY = wy;
            }
            else
            {
                var screen = Screens.ScreenFromWindow(this);
                if (screen == null) return;
                var a = screen.WorkingArea;
                cursorX = a.X + a.Width / 2.0;
                cursorY = a.Y + a.Height / 2.0;
            }

            double x = cursorX - Width / 2;
            double y = cursorY - Height / 2;
            var scr = Screens.ScreenFromWindow(this);
            if (scr != null)
            {
                var area = scr.WorkingArea;
                x = Math.Max(area.X, Math.Min(x, area.X + area.Width - Width));
                y = Math.Max(area.Y, Math.Min(y, area.Y + area.Height - Height));
            }
            Position = new PixelPoint((int)x, (int)y);
        }
        catch { }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool GetCursorPos(out int x, out int y);

    private static bool TryGetCursorPos(out int x, out int y)
    {
        try { return GetCursorPos(out x, out y); }
        catch { x = 0; y = 0; return false; }
    }

    /// <summary>供设置窗口测试"中键呼出"用（与全局钩子走同一路径）。</summary>
    public void ToggleVisiblePublic() => ToggleVisible();

    /// <summary>启动时是否显示主面板（对应"启动时显示主面板"设置项）。</summary>
    public bool ShouldStartVisible => _vm.RawConfig.StartedShowPanel;

    /// <summary>启动隐藏到托盘：仅隐藏窗口，托盘/热键钩子照常工作。</summary>
    public void HideToTrayOnStartup()
    {
        try
        {
            Hide();
            TryLog("按配置「启动时显示主面板=false」，已隐藏到托盘");
        }
        catch (Exception ex) { TryLog("启动隐藏失败: " + ex.Message); }
    }

    /// <summary>
    /// 从托盘打开对话框：ShowDialog 要求 owner 可见，否则弹窗不显示（表现为“点了没反应”）。
    /// 这里临时显示主窗口，对话框关闭后再恢复原来的可见状态。
    /// </summary>
    private async void ShowDialogFromTray(Window dialog, string name)
    {
        bool wasVisible = IsVisible;
        _suppressAutoHide = true;
        try
        {
            TryLog("托盘打开" + name + "：开始，owner 可见=" + wasVisible);
            if (!wasVisible)
            {
                Opacity = 1;
                TransparencyLevelHint = new[] { WindowTransparencyLevel.Transparent };
                Show();
                Activate();
            }
            await DialogHelper.Show(dialog, this);
            TryLog("托盘打开" + name + "：已关闭");
        }
        catch (Exception ex) { TryLog("托盘打开" + name + "失败: " + ex); }
        finally
        {
            _suppressAutoHide = false;
            if (!wasVisible && IsVisible)
            {
                Hide();
                try { _vm.Save(); } catch { }
            }
        }
    }

    private void ShowSettingsFromTray() => ShowDialogFromTray(new SettingsWindow(_vm), "设置");

    private void ShowRemindersFromTray() => ShowDialogFromTray(new ReminderManagerWindow(_vm), "定时提醒");

    private void OnClosing(object sender, CancelEventArgs e)
    {
        if (!_exitRequested)
        {
            // 关掉托盘图标后没有恢复入口：此时 ✕ 视为真退出，避免"窗口消失却找不到程序"。
            if (!_vm.RawConfig.ShowBarIcon)
            {
                _exitRequested = true;
                return; // 放行真正的关闭，下面清理逻辑执行
            }
            // 与原版一致：点 ✕ / 系统关闭只隐藏到托盘，真正退出走托盘菜单"退出"。
            e.Cancel = true;
            Hide();
            try { _vm.Save(); } catch { }
            return;
        }
        Cleanup();
    }

    private void Cleanup()
    {
        _hotkey?.Dispose();
        _todoHotkey?.Dispose();
        _doubleAlt?.Dispose();
        _reminder?.Dispose();
        _middleHook?.Dispose();
        _tray?.Dispose();
        _tray = null;
        _nativeTray?.Dispose();
        _nativeTray = null;
        try { _vm.Save(); } catch { }
    }

    private void ExitApp()
    {
        _exitRequested = true;
        Close();
    }

    /// <summary>供 App 层 ShutdownRequested（系统关机/注销）调用，确保能真正退出而不被托盘拦截。</summary>
    public void ForceExit()
    {
        _exitRequested = true;
        try { Close(); } catch { }
    }

    private void TitleBar_PointerPressed(object sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            BeginMoveDrag(e);
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        Hide();
        try { _vm.Save(); } catch { }
    }

    private void TrayIcon_Clicked(object sender, EventArgs e) => ToggleVisible();
    private void TrayToggle_Click(object sender, EventArgs e) => ToggleVisible();
    private async void TraySettings_Click(object sender, EventArgs e)
    {
        var win = new SettingsWindow(_vm);
        await DialogHelper.Show(win, this);
    }
    private void TrayExit_Click(object sender, EventArgs e)
    {
        ExitApp();
    }

    private async void Settings_Click(object sender, RoutedEventArgs e)
    {
        var win = new SettingsWindow(_vm);
        await DialogHelper.Show(win, this);
    }

    /// <summary>
    /// 图标排列动画：图标项加载时逐项淡入（对齐原版 ItemSpradeAnimation）。
    /// 用修饰符计数做 25ms 递增错开，性能模式或设置关闭时直接跳过。
    /// </summary>
    private async void IconButton_Loaded(object sender, RoutedEventArgs e)
    {
        if (!_vm.RawConfig.ItemSpradeAnimation || _vm.Config.PMModel) return;
        if (sender is not Button btn) return;
        int seq = _iconLoadSeq++ % 16;
        try
        {
            btn.Opacity = 0;
            await Task.Delay(seq * 25);
            for (int i = 1; i <= 4; i++)
            {
                btn.Opacity = i / 4.0;
                await Task.Delay(25);
            }
        }
        catch { }
        finally { btn.Opacity = 1; }
    }
    private int _iconLoadSeq;

    private void Icon_Tapped(object sender, RoutedEventArgs e)
    {
        // 双击模式下忽略单击（双击会先触发 Tapped，由 DoubleTapped 处理）
        if (_vm.RawConfig.DoubleOpen) return;
        if (sender is Control c && c.DataContext is IconViewModel vm)
            LaunchAndMaybeHide(vm);
    }

    private void Icon_DoubleTapped(object sender, RoutedEventArgs e)
    {
        // 单击模式下忽略双击（避免重复启动）
        if (!_vm.RawConfig.DoubleOpen) return;
        if (sender is Control c && c.DataContext is IconViewModel vm)
            LaunchAndMaybeHide(vm);
    }

    // ---- 菜单右键 ----
    // ContextMenu 挂在 ListBox 上，MenuItem 的 DataContext 是 MainViewModel 而非 MenuInfo，
    // 因此右键按下时先记住目标项，供菜单项点击时取用。
    private MenuInfo _contextMenuTarget;

    private MenuInfo MenuFromSender(object sender)
    {
        var c = sender as Control;
        while (c != null)
        {
            if (c.DataContext is MenuInfo m) return m;
            c = c.Parent as Control;
        }
        if (_contextMenuTarget != null) return _contextMenuTarget;
        return MenuList.SelectedItem as MenuInfo;
    }

    private async void MenuAdd_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new TextInputWindow("新建菜单", "");
        string name = await DialogHelper.Show<string>(dlg, this);
        var menu = _vm.AddMenu(name);
        // 新建后选中并滚动到最后
        MenuList.SelectedIndex = _vm.Menus.Count - 1;
    }

    private async void MenuRename_Click(object sender, RoutedEventArgs e)
    {
        var menu = MenuFromSender(sender);
        if (menu == null) return;
        var dlg = new TextInputWindow("重命名菜单", menu.MenuName);
        string name = await DialogHelper.Show<string>(dlg, this);
        if (!string.IsNullOrWhiteSpace(name)) _vm.RenameMenu(menu, name);
    }

    private async void MenuEditIcon_Click(object sender, RoutedEventArgs e)
    {
        var menu = MenuFromSender(sender);
        if (menu == null) return;
        var dlg = new MenuIconWindow(menu, _vm.Config);
        bool changed = await DialogHelper.Show<bool>(dlg, this);
        if (changed) _vm.MarkChangedPublic();
    }

    private async void MenuDelete_Click(object sender, RoutedEventArgs e)
    {
        var menu = MenuFromSender(sender);
        if (menu == null) return;

        // 空菜单提示一次；非空菜单提示两次（防误操作删掉整组图标）
        int iconCount = menu.IconList?.Count ?? 0;
        var first = new ConfirmWindow("确定删除菜单「" + menu.MenuName + "」吗？");
        if (!await DialogHelper.Show<bool>(first, this)) return;
        if (iconCount > 0)
        {
            var second = new ConfirmWindow("该菜单下还有 " + iconCount + " 个图标，删除后这些图标也会一起移除！\n请再次确认要删除「" + menu.MenuName + "」吗？");
            if (!await DialogHelper.Show<bool>(second, this)) return;
        }
        _vm.DeleteMenu(menu);
    }

    private void MenuMoveUp_Click(object sender, RoutedEventArgs e) => _vm.MoveMenu(MenuFromSender(sender), true);
    private void MenuMoveDown_Click(object sender, RoutedEventArgs e) => _vm.MoveMenu(MenuFromSender(sender), false);

    // ---- 图标右键 ----
    private IconViewModel IconFromSender(object sender)
    {
        var c = sender as Control;
        while (c != null)
        {
            if (c.DataContext is IconViewModel vm) return vm;
            c = c.Parent as Control;
        }
        return null;
    }

    private void IconLaunch_Click(object sender, RoutedEventArgs e)
    {
        var vm = IconFromSender(sender);
        if (vm != null) LaunchAndMaybeHide(vm);
    }

    private void IconAdmin_Click(object sender, RoutedEventArgs e)
    {
        var vm = IconFromSender(sender);
        if (vm != null) LaunchAndMaybeHide(vm, admin: true);
    }

    private async void IconAddUrl_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new UrlInputWindow();
        var result = await DialogHelper.Show<UrlInputWindow.Result>(dlg, this);
        if (result != null && !string.IsNullOrWhiteSpace(result.Url))
            _vm.AddUrl(result.Url, result.Name);
    }

    private void IconAddSystem_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SystemItemWindow(_vm);
        dlg.Show(this);
    }

    private async void IconAddFromFile_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "选择要添加的文件",
                AllowMultiple = true
            });
            var paths = files.Select(f => f.TryGetLocalPath()).Where(p => !string.IsNullOrWhiteSpace(p)).ToList();
            _vm.AddFiles(paths);
        }
        catch { }
    }

    private async void AddReminder_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new ReminderWindow();
        var info = await DialogHelper.Show<ToDoInfo>(dlg, this);
        if (info != null)
        {
            _vm.Data.ToDoList.Add(info);
            _vm.MarkChangedPublic();
            _vm.Save();
        }
    }

    private async void ManageReminders_Click(object sender, RoutedEventArgs e)
    {
        await DialogHelper.Show(new ReminderManagerWindow(_vm), this);
    }

    private async void IconProperty_Click(object sender, RoutedEventArgs e)
    {
        var vm = IconFromSender(sender);
        if (vm == null) return;
        var dlg = new IconPropertyWindow(vm.Model);
        bool changed = await DialogHelper.Show<bool>(dlg, this);
        if (changed) _vm.RefreshIcon(vm);
    }

    private void IconOpenLocation_Click(object sender, RoutedEventArgs e)
    {
        var vm = IconFromSender(sender);
        if (vm == null) return;
        if (!string.IsNullOrWhiteSpace(vm.Path))
            OpenPathInShell(vm.Path, select: true);
    }

    private void IconExplorerMenu_Click(object sender, RoutedEventArgs e)
    {
        // 简化版"资源管理器菜单"：打开该路径所在的文件夹（Shell 原生菜单需 COM，成本高）
        var vm = IconFromSender(sender);
        if (vm == null || string.IsNullOrWhiteSpace(vm.Path)) return;
        string dir = System.IO.Directory.Exists(vm.Path) ? vm.Path : System.IO.Path.GetDirectoryName(vm.Path);
        if (!string.IsNullOrWhiteSpace(dir) && System.IO.Directory.Exists(dir))
            OpenPathInShell(dir, select: false);
    }

    /// <summary>跨平台"在文件管理器中打开"：Windows 用 explorer，macOS 用 open，Linux 用 xdg-open。</summary>
    private static void OpenPathInShell(string path, bool select)
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                var psi = new System.Diagnostics.ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = select ? "/select,\"" + path + "\"" : "\"" + path + "\"",
                    UseShellExecute = true
                };
                System.Diagnostics.Process.Start(psi);
            }
            else if (OperatingSystem.IsMacOS())
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("open", path) { UseShellExecute = true });
            }
            else
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("xdg-open", path) { UseShellExecute = true });
            }
        }
        catch { }
    }

    private async void IconAddCommand_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new CommandInputWindow();
        var result = await DialogHelper.Show<CommandInputWindow.Result>(dlg, this);
        if (result != null && !string.IsNullOrWhiteSpace(result.Command))
            _vm.AddCommand(result.Command, result.Name, result.Shell);
    }

    private void IconDelete_Click(object sender, RoutedEventArgs e)
    {
        var vm = IconFromSender(sender);
        if (vm != null) _vm.DeleteIcon(vm);
    }

    // ---- 图标拖拽排序 + 从文件夹拖入添加图标 ----
    private const string IconDragPrefix = "icon-index:";

    /// <summary>图标项按下即启动拖拽，携带当前图标在列表中的索引（对齐左侧菜单拖拽范式）。</summary>
    private async void Icon_PointerPressed(object sender, PointerPressedEventArgs e)
    {
        // 搜索模式下 Icons 是跨菜单过滤结果，索引与 CurrentMenu.IconList 不对应，禁止排序。
        if (_vm.SearchMode) return;
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        var vm = IconFromSender(sender);
        if (vm == null) return;
        int from = _vm.Icons.IndexOf(vm);
        if (from < 0) return;

        // 必须在 PointerPressed 内直接 await，绝不保存事件参数到字段复用（native 崩溃）。
        try
        {
            var dt = new DataTransfer();
            dt.Add(DataTransferItem.CreateText(IconDragPrefix + from));
            await DragDrop.DoDragDropAsync(e, dt, DragDropEffects.Move);
        }
        catch { }
    }

    private void IconArea_DragOver(object sender, DragEventArgs e)
    {
        if (e.DataTransfer.Contains(DataFormat.File))
        {
            e.DragEffects = DragDropEffects.Copy;
            return;
        }
        // 仅接受本程序发出的图标索引文本，避免外部文本误触发排序。
        string s = e.DataTransfer.TryGetText();
        e.DragEffects = !string.IsNullOrWhiteSpace(s) && s.StartsWith(IconDragPrefix, StringComparison.Ordinal)
            ? DragDropEffects.Move : DragDropEffects.None;
    }

    private void IconArea_Drop(object sender, DragEventArgs e)
    {
        // 图标排序：解析 "icon-index:N"，按落点计算目标索引并移动。
        string s = e.DataTransfer.TryGetText();
        if (!string.IsNullOrWhiteSpace(s) && s.StartsWith(IconDragPrefix, StringComparison.Ordinal))
        {
            e.Handled = true;
            if (int.TryParse(s.Substring(IconDragPrefix.Length), out int from)
                && from >= 0 && from < _vm.Icons.Count)
            {
                int target = IconIndexAtPosition(e.GetPosition(IconGrid));
                if (target >= 0 && target != from)
                    _vm.MoveIcon(from, target);
            }
            return;
        }

        if (!e.DataTransfer.Contains(DataFormat.File)) return;
        e.Handled = true;
        var files = e.DataTransfer.TryGetFiles();
        if (files == null) return;
        var paths = new System.Collections.Generic.List<string>();
        foreach (var item in files)
        {
            string p = item.TryGetLocalPath();
            if (!string.IsNullOrWhiteSpace(p)) paths.Add(p);
        }
        _vm.AddFiles(paths);
    }

    /// <summary>按落点坐标算出 WrapPanel 中图标的目标索引；落在空白处返回末尾。</summary>
    private int IconIndexAtPosition(Point pos)
    {
        if (IconGrid.Items.Count == 0) return -1;
        int i = 0;
        foreach (var c in IconGrid.GetVisualDescendants().OfType<Button>())
        {
            var b = c.Bounds;
            if (pos.X >= b.X && pos.X <= b.X + b.Width && pos.Y >= b.Y && pos.Y <= b.Y + b.Height)
                return i;
            i++;
        }
        // 落在图标之间的空白：追加到末尾
        return IconGrid.Items.Count - 1;
    }

    // ---- 菜单拖拽排序 ----
    private async void MenuItem_PointerPressed(object sender, PointerPressedEventArgs e)
    {
        var c = sender as Control;
        MenuInfo target = null;
        while (c != null)
        {
            if (c.DataContext is MenuInfo m) { target = m; break; }
            c = c.Parent as Control;
        }
        if (target == null) return;
        _contextMenuTarget = target;

        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        int from = _vm.Menus.IndexOf(target);
        if (from < 0) return;

        // Avalonia 正规拖拽：在 PointerPressed 内直接 await DoDragDropAsync，
        // 框架内部等待阈值并处理移动；绝不保存事件参数到字段后在别处复用（会 native 崩溃）。
        try
        {
            var dt = new DataTransfer();
            dt.Add(DataTransferItem.CreateText(from.ToString()));
            await DragDrop.DoDragDropAsync(e, dt, DragDropEffects.Move);
        }
        catch { }
    }

    private void MenuItem_PointerMoved(object sender, PointerEventArgs e)
    {
        // 菜单拖拽排序交由 Avalonia 内置 DragDropGestureRecognizer 处理（见 XAML 的 DragDrop.AllowDrop），
        // 不再手动保存/复用 PointerPressed 事件参数——那会在 0xc0000005 native 回调崩溃。
    }

    /// <summary>滚轮上下切换菜单（对齐原版 GeekDesk）：delta.Y>0 向上、&lt;0 向下，切换后选中并滚动到可见。</summary>
    private void MenuList_PointerWheelChanged(object sender, PointerWheelEventArgs e)
    {
        if (_vm.Menus.Count == 0) return;
        double dy = e.Delta.Y;
        if (Math.Abs(dy) < 0.001) return;
        e.Handled = true;
        int cur = _vm.SelectedMenuIndex;
        if (cur < 0) cur = 0;
        // 每格滚轮移动一项；触控板高分辨率 Delta 可能很大，按符号取一步避免跳多项。
        int next = cur + (dy > 0 ? -1 : 1);
        next = Math.Max(0, Math.Min(_vm.Menus.Count - 1, next));
        if (next == cur) return;
        _vm.SelectedMenuIndex = next;
        MenuList.ScrollIntoView(next);
    }

    private void MenuList_DragOver(object sender, DragEventArgs e)
    {
        e.DragEffects = e.DataTransfer.Contains(DataFormat.Text)
            ? DragDropEffects.Move : DragDropEffects.None;
    }

    private void MenuList_Drop(object sender, DragEventArgs e)
    {
        // 只处理菜单项索引文本（外部拖入的文件不含 Text，不受影响）
        string s = e.DataTransfer.TryGetText();
        if (string.IsNullOrWhiteSpace(s)) return;
        e.Handled = true;
        int target = IndexAtPosition(e.GetPosition(MenuList));
        if (target < 0) return;
        if (int.TryParse(s, out int from) && from >= 0 && from < _vm.Menus.Count && from != target)
            _vm.MoveMenuToIndex(from, target);
    }

    private int IndexAtPosition(Point pos)
    {
        if (MenuList.Items.Count == 0) return -1;
        int i = 0;
        foreach (var c in MenuList.GetVisualDescendants().OfType<ListBoxItem>())
        {
            var b = c.Bounds;
            if (pos.Y >= b.Y && pos.Y <= b.Y + b.Height) return i;
            i++;
        }
        return -1;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.F)
        {
            _vm.SearchMode = !_vm.SearchMode;
            if (_vm.SearchMode) SearchBox?.Focus();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Escape && _vm.SearchMode)
        {
            _vm.SearchMode = false;
            _vm.SearchText = "";
            e.Handled = true;
            return;
        }
        base.OnKeyDown(e);
    }
}
