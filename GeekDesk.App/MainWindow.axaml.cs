using System;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using Avalonia.Animation;
using Avalonia.Media;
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

        // Avalonia 的 Button.OnPointerPressed 对左键会置 e.Handled=true，
        // 绑在图标 Button 上的普通 PointerPressed 处理器根本收不到事件，拖拽从未启动。
        // 因此在 ItemsControl 上以 handledEventsToo 接管冒泡事件（左侧菜单用 StackPanel 无此问题）。
        IconGrid.AddHandler(InputElement.PointerPressedEvent, OnIconPointerPressed,
            RoutingStrategies.Bubble, handledEventsToo: true);
        IconGrid.AddHandler(InputElement.PointerMovedEvent, OnIconPointerMoved,
            RoutingStrategies.Bubble, handledEventsToo: true);
        IconGrid.AddHandler(InputElement.PointerReleasedEvent, OnIconPointerReleased,
            RoutingStrategies.Bubble, handledEventsToo: true);

        // 记录面板内任意左键按下：点击控件期间即使触发 Deactivated/面板外误判，也不能先隐藏。
        AddHandler(InputElement.PointerPressedEvent, OnPanelPointerPressed,
            RoutingStrategies.Bubble, handledEventsToo: true);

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

        _outsideClickWatcher = new OutsideClickWatcher(
            GetPanelRect,
            () => _contextMenuOpenCount > 0 || HasOwnDialog() || _suppressAutoHide
                || (DateTime.UtcNow - _lastPanelPointerDownUtc).TotalMilliseconds < PanelClickGuardMs,
            () => AutoHideFromLostFocus("面板外点击"));
    }

    /// <summary>面板当前屏幕矩形（物理像素），供面板外点击判定。</summary>
    private OutsideClickWatcher.PanelRect? GetPanelRect()
    {
        try
        {
            double scale = Screens.ScreenFromWindow(this)?.Scaling ?? 1.0;
            var p = Position;
            return new OutsideClickWatcher.PanelRect
            {
                X = p.X,
                Y = p.Y,
                Width = (int)Math.Round(Bounds.Width * scale),
                Height = (int)Math.Round(Bounds.Height * scale)
            };
        }
        catch { return null; }
    }

    /// <summary>失焦/面板外点击后关闭：右键菜单、自身对话框、面板内点击期间跳过。</summary>
    private void AutoHideFromLostFocus(string source)
    {
        if (!_loaded || _exitRequested || !IsVisible || _suppressAutoHide) return;
        if (_vm.RawConfig.AppHideType != GeekDesk.Constant.AppHideType.LOST_FOCUS
            && _vm.RawConfig.AppHideType != GeekDesk.Constant.AppHideType.BOTH) return;
        if (_contextMenuOpenCount > 0 || HasOwnDialog()) return;
        // 点击面板内控件时，Deactivated/面板外误判可能先于 Tapped/Click 到达；
        // 这段时间内绝不能隐藏，否则用户看到的就是"点了没反应还直接关闭"。
        if ((DateTime.UtcNow - _lastPanelPointerDownUtc).TotalMilliseconds < PanelClickGuardMs)
        {
            TryLog("[AutoHide] 面板内点击保护，跳过隐藏");
            return;
        }
        // BeginMoveDrag 期间/刚结束时 Win32 会发 Deactivated，拖动窗口不能被当成"点走了"。
        if (_isWindowDragging || (DateTime.UtcNow - _lastDragEndUtc).TotalMilliseconds < 300)
        {
            TryLog("[AutoHide] 窗口拖动中/刚结束，跳过隐藏");
            return;
        }
        TryLog("[AutoHide] " + source + " → 隐藏");
        _outsideClickWatcher?.Stop();
        Hide();
        try { _vm.Save(); } catch { }
    }

    private void OnPanelPointerPressed(object sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            _lastPanelPointerDownUtc = DateTime.UtcNow;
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
                string iconFile = ResolveNativeTrayIconFile();
                // 托盘 WndProc 运行在 UI 线程（创建于 OnOpened），回调里直接调用即可；
                // 之前套一层 Dispatcher.Post，在 TrackPopupMenu 模态循环中不稳定，弹窗出不来。
                _nativeTray = new WindowsTrayIcon(
                    iconFile,
                    () => ToggleVisible(),
                    ShowSettingsFromTray,
                    ShowRemindersFromTray,
                    ExitApp,
                    onBackup: BackupFromTray,
                    onOpenDir: OpenAppDirFromTray,
                    onRestart: () => ExitApp(restart: true));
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

    /// <summary>
    /// 原生托盘需要磁盘上的 ICO 路径。自包含单文件发布不会输出 Resources 目录，
    /// 因此把嵌入的 tray.ico/geekdesk.ico 释放到临时目录，避免回落到 shell32 空白文档图标。
    /// </summary>
    private string ResolveNativeTrayIconFile()
    {
        string baseDir = AppContext.BaseDirectory;
        string localTray = System.IO.Path.Combine(baseDir, "Resources", "tray.ico");
        if (System.IO.File.Exists(localTray)) return localTray;
        string rootTray = System.IO.Path.Combine(baseDir, "tray.ico");
        if (System.IO.File.Exists(rootTray)) return rootTray;

        try
        {
            string tempDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "GeekDeskTray");
            System.IO.Directory.CreateDirectory(tempDir);
            var pairs = new[]
            {
                ("avares://GeekDesk.App/Resources/tray.ico", "tray.ico"),
                ("avares://GeekDesk.App/Resources/geekdesk.ico", "geekdesk.ico")
            };
            foreach (var (uri, name) in pairs)
            {
                try
                {
                    using var src = AssetLoader.Open(new Uri(uri));
                    if (src == null) continue;
                    string target = System.IO.Path.Combine(tempDir, name);
                    using (var dst = System.IO.File.Create(target))
                    {
                        src.CopyTo(dst);
                        dst.Flush();
                    }
                    _trayIconTempFile = target;
                    return target;
                }
                catch { }
            }
        }
        catch { }

        return rootTray;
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
    private string _trayIconTempFile;
    private MouseMiddleHook _middleHook;
    private bool _exitRequested;
    private bool _suppressAutoHide; // 托盘对话框显示期间抑制失焦自动隐藏，避免 owner 被藏掉
    private int _contextMenuOpenCount; // 右键菜单弹出期间抑制失焦隐藏（LOST_FOCUS/BOTH）
    private OutsideClickWatcher _outsideClickWatcher; // 唤醒未抢到焦点时的"失焦后关闭"兜底
    private bool _isWindowDragging; // BeginMoveDrag 期间 Win32 可能发 Deactivated，不能当作"用户点走了"
    private DateTime _lastDragEndUtc;
    private const int PanelClickGuardMs = 500; // 面板内左键按下后，延迟判定失焦，给 Tapped/Click 先响应
    private DateTime _lastPanelPointerDownUtc;

    /// <summary>本应用自己打开的窗口（右键菜单项对话框/设置/提醒等）导致的失焦不应隐藏面板。</summary>
    private bool HasOwnDialog()
    {
        try
        {
            if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
                return desktop.Windows.Any(w => w != null && w != this && w.IsVisible && w is not ToastWindow);
        }
        catch { }
        return false;
    }

    private void AppContextMenu_Opening(object sender, CancelEventArgs e)
    {
        _contextMenuOpenCount++;
        TryLog("[AutoHide] 右键菜单打开，抑制失焦隐藏 count=" + _contextMenuOpenCount);
    }

    private void AppContextMenu_Closed(object sender, RoutedEventArgs e)
    {
        _contextMenuOpenCount = Math.Max(0, _contextMenuOpenCount - 1);
        TryLog("[AutoHide] 右键菜单关闭 count=" + _contextMenuOpenCount + " 自有对话框=" + HasOwnDialog());
    }

    private void OnActivated(object sender, EventArgs e)
    {
        // 会话恢复/锁屏回来后窗口重新激活时重建位图，避免图像缓存失效导致空白。
        if (_loaded) _vm.RefreshAllBitmaps();
    }

    private void OnDeactivated(object sender, EventArgs e)
    {
        // 对齐原版：失焦后关闭（LOST_FOCUS/BOTH）。唤醒未抢到焦点时该事件不触发，
        // 由 OutsideClickWatcher 在面板外点击时兜底调用同一隐藏逻辑。
        AutoHideFromLostFocus("失焦");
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
            if (_vm.RawConfig.AppHideType == GeekDesk.Constant.AppHideType.START_EXE
                || _vm.RawConfig.AppHideType == GeekDesk.Constant.AppHideType.BOTH)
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

        // 开机自启：启动时按配置同步注册表 Run 项（原来只在设置窗口关闭时才写，
        // 导致安装后从未打开设置的用户永远没有自启项）。
        try { AutostartService.Apply(_vm.RawConfig.SelfStartUp); }
        catch (Exception ex) { TryLog("开机自启同步失败: " + ex.Message); }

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

        // 鼠标中键钩子：与键盘热键并行，由用户设置项独立控制，不再按远程环境强制禁用。
        _middleHook?.Dispose();
        _middleHook = null;
        if (_vm.RawConfig.MouseMiddleShow != false)
        {
            // 用钩子事件自带的鼠标坐标（中键按下的真实位置），不要在 UI 线程事后读 GetCursorPos：
            // 远程虚拟显示下后者可能返回 (0,0)，导致窗口被夹到工作区顶部。
            _middleHook = new MouseMiddleHook((x, y) => ToggleVisible(cursorX: x, cursorY: y));
            _middleHook.Start();
            TryLog("鼠标中键钩子已启用（由用户配置控制，鼠标位置居中呼出）");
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

    private void ToggleVisible(bool centerOnScreen = false, bool centerAtCursor = false, int? cursorX = null, int? cursorY = null)
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (IsVisible)
            {
                _outsideClickWatcher?.Stop();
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
            else if (cursorX.HasValue && cursorY.HasValue)
                CenterAtCursor(cursorX.Value, cursorY.Value);
            else if (centerAtCursor || _vm.RawConfig.FollowMouse)
                CenterAtCursor();

            // ⚠ Avalonia Activate() 对 ShowInTaskbar=False 的无边框透明窗在部分会话只激活内部状态，
            //   窗口仍被其它软件压在下面。用 Win32 SetWindowPos(HWND_TOPMOST/NOTOPMOST) 按"窗口置顶"
            //   配置钉住并抢焦点，保证呼出即可见。
            Activate();
            WindowForegroundHelper.BringToFront(this, _vm.Config.AlwaysTopmost);
            if (WindowAnimationEnabled) FadeIn();
            // 唤醒未必抢到 Win32 焦点：此时 Deactivated 不会触发，失焦关闭靠面板外点击兜底。
            if (_vm.RawConfig.AppHideType == GeekDesk.Constant.AppHideType.LOST_FOCUS
                || _vm.RawConfig.AppHideType == GeekDesk.Constant.AppHideType.BOTH)
                _outsideClickWatcher?.Start();
            else
                _outsideClickWatcher?.Stop();
            TryLog("面板已显示: Bounds=" + Bounds + " 居中=" + centerOnScreen + " 动画=" + WindowAnimationEnabled
                  + " 面板外点击关闭=" + (_outsideClickWatcher != null));
        });
    }

    /// <summary>显示淡入：0→1，共 8 帧约 240ms。结束强制 Opacity=1 防止远程合成残留半透明空气墙。</summary>
    private async void FadeIn()
    {
        try
        {
            for (int i = 1; i <= 8; i++)
            {
                Opacity = i / 8.0;
                await Task.Delay(30);
            }
        }
        catch { }
        finally { Opacity = 1; }
    }

    /// <summary>隐藏淡出：1→0，共 8 帧约 240ms，结束后 Hide 并复位 Opacity。</summary>
    private async void FadeOutThenHide()
    {
        try
        {
            for (int i = 7; i >= 0; i--)
            {
                Opacity = i / 8.0;
                await Task.Delay(30);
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
            // Width/Height 为 DIP，WorkingArea 为物理像素，居中必须按缩放换算。
            double scale = screen.Scaling;
            int x = (int)Math.Round(area.X + (area.Width - Width * scale) / 2.0);
            int y = (int)Math.Round(area.Y + (area.Height - Height * scale) / 2.0);
            Position = new PixelPoint(x, y);
            TryLog("键盘唤醒居中到屏幕中心: Position=" + Position);
        }
        catch (Exception ex) { TryLog("键盘唤醒居中失败: " + ex); }
    }

    /// <summary>把窗口中心对齐到鼠标物理坐标（中键钩子事件坐标），并确保在鼠标所在屏幕的工作区内。</summary>
    private void CenterAtCursor(int? eventX = null, int? eventY = null)
    {
        try
        {
            double cursorX, cursorY;
            if (eventX.HasValue && eventY.HasValue)
            {
                cursorX = eventX.Value;
                cursorY = eventY.Value;
            }
            else if (OperatingSystem.IsWindows() && TryGetCursorPos(out int wx, out int wy))
            {
                cursorX = wx;
                cursorY = wy;
            }
            else
            {
                var fallback = Screens.Primary ?? Screens.ScreenFromWindow(this);
                if (fallback == null) return;
                var fa = fallback.WorkingArea;
                cursorX = fa.X + fa.Width / 2.0;
                cursorY = fa.Y + fa.Height / 2.0;
            }

            // 关键：Position / WorkingArea 是物理像素，Width / Height 是 DIP。
            // 旧版直接相减，在 125%/150% 缩放下偏移半个窗口并被夹到工作区顶部（"顶着屏幕顶部"）。
            var scr = Screens.ScreenFromPoint(new PixelPoint((int)Math.Round(cursorX), (int)Math.Round(cursorY)))
                      ?? Screens.ScreenFromWindow(this) ?? Screens.Primary;
            double scale = scr?.Scaling ?? 1.0;
            double physW = Width * scale;
            double physH = Height * scale;
            double x = cursorX - physW / 2;
            double y = cursorY - physH / 2;
            if (scr != null)
            {
                var area = scr.WorkingArea;
                x = Math.Max(area.X, Math.Min(x, area.X + area.Width - physW));
                y = Math.Max(area.Y, Math.Min(y, area.Y + area.Height - physH));
            }
            Position = new PixelPoint((int)Math.Round(x), (int)Math.Round(y));
            TryLog("[CursorWake] cursor=(" + (int)cursorX + "," + (int)cursorY + ") scale=" + scale
                  + " size=(" + (int)physW + "x" + (int)physH + ") pos=" + Position);
        }
        catch (Exception ex) { TryLog("[CursorWake] 居中失败: " + ex); }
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

    /// <summary>托盘右键「备份数据库」：备份到软件目录，文件名带时间戳。</summary>
    private void BackupFromTray()
    {
        try
        {
            string dir = AppContext.BaseDirectory;
            string target = System.IO.Path.Combine(dir, DataStore.DefaultBackupFileName + ".dat");
            if (DataStore.Backup(DataStore.DefaultDataPath, target, out string error))
            {
                _vm.Status = "数据库已备份：" + target;
                ToastHelper.Show(this, "数据库已备份到软件目录");
            }
            else
            {
                _vm.Status = "备份失败：" + error;
                ToastHelper.Show(this, "备份失败：" + error, isError: true);
            }
        }
        catch (Exception ex)
        {
            _vm.Status = "备份失败：" + ex.Message;
            ToastHelper.Show(this, "备份失败：" + ex.Message, isError: true);
        }
    }

    /// <summary>托盘右键「打开软件目录」：在资源管理器中打开 exe 所在目录。</summary>
    private void OpenAppDirFromTray()
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = AppContext.BaseDirectory,
                UseShellExecute = true
            });
        }
        catch (Exception ex) { _vm.Status = "打开软件目录失败：" + ex.Message; }
    }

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
        _outsideClickWatcher?.Dispose();
        _tray?.Dispose();
        _tray = null;
        _nativeTray?.Dispose();
        _nativeTray = null;
        try
        {
            if (!string.IsNullOrWhiteSpace(_trayIconTempFile) && System.IO.File.Exists(_trayIconTempFile))
                System.IO.File.Delete(_trayIconTempFile);
        }
        catch { }
        try { _vm.Save(); } catch { }
    }

    private void ExitApp() => ExitApp(restart: false);

    /// <summary>退出或重启：托盘回调可能不在 UI 线程，统一切 UI 线程；先摘托盘再 Close，超时强制退出兜底。</summary>
    private void ExitApp(bool restart)
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            _exitRequested = true;
            try { _nativeTray?.Dispose(); _nativeTray = null; } catch { }
            try { _tray?.Dispose(); _tray = null; } catch { }
            try { Close(); } catch { }
        });

        _ = Task.Run(async () =>
        {
            await Task.Delay(1200); // 给主窗口/托盘清理留时间，确保单实例 mutex 释放
            if (restart)
            {
                try
                {
                    string exe = Environment.ProcessPath;
                    if (!string.IsNullOrEmpty(exe) && System.IO.File.Exists(exe))
                    {
                        var psi = new System.Diagnostics.ProcessStartInfo(exe)
                        {
                            UseShellExecute = true,
                            WorkingDirectory = AppContext.BaseDirectory
                        };
                        System.Diagnostics.Process.Start(psi);
                    }
                }
                catch { }
            }
            await Task.Delay(300);
            try { Environment.Exit(0); } catch { }
        });
    }

    /// <summary>导入旧版数据后，刷新主窗口的配置/尺寸等由 Data 驱动的绑定。</summary>
    public void RefreshAllAfterImport()
    {
        try
        {
            if (_vm.RawConfig.WindowWidth > 400) Width = _vm.RawConfig.WindowWidth;
            if (_vm.RawConfig.WindowHeight > 300) Height = _vm.RawConfig.WindowHeight;
            Topmost = _vm.Config.AlwaysTopmost;
            ApplyVisualSettings();
            ApplyWakeupBindings();
            _vm.RefreshAllBitmaps();
        }
        catch { }
    }

    /// <summary>供 App 层 ShutdownRequested（系统关机/注销）调用，确保能真正退出而不被托盘拦截。</summary>
    public void ForceExit()
    {
        _exitRequested = true;
        try { Close(); } catch { }
    }

    private void TitleBar_PointerPressed(object sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        _isWindowDragging = true;
        try { BeginMoveDrag(e); }
        finally
        {
            _isWindowDragging = false;
            _lastDragEndUtc = DateTime.UtcNow;
        }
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
        // 拖拽排序刚结束时可能仍补发一次 Tapped，不要误启动。
        if ((DateTime.UtcNow - _lastIconDragEndUtc).TotalMilliseconds < 400) return;
        // 双击模式下忽略单击（双击会先触发 Tapped，由 DoubleTapped 处理）
        if (_vm.RawConfig.DoubleOpen) return;
        if (sender is Control c && c.DataContext is IconViewModel vm)
            LaunchAndMaybeHide(vm);
    }

    private void Icon_DoubleTapped(object sender, RoutedEventArgs e)
    {
        if ((DateTime.UtcNow - _lastIconDragEndUtc).TotalMilliseconds < 400) return;
        // 单击模式下忽略双击（避免重复启动）
        if (!_vm.RawConfig.DoubleOpen) return;
        if (sender is Control c && c.DataContext is IconViewModel vm)
            LaunchAndMaybeHide(vm);
    }

    // ---- 菜单右键 ----
    // 用户约定：右键菜单的操作对象 = 当前选中的那个菜单。
    // 不再维护独立的右键目标状态（旧 _contextMenuTarget 会被拖拽/左键污染，导致改错/删错菜单）。
    private MenuInfo MenuFromSender(object sender)
    {
        var menu = MenuList.SelectedItem as MenuInfo;
        return menu != null && _vm.Menus.Contains(menu) ? menu : null;
    }

    /// <summary>
    /// 右键在某条菜单上时先让它成为选中项，随后右键菜单的操作对象即这个选中项。
    /// 右键落在空白处时保持原选中项不变，不另造目标。
    /// </summary>
    private void MenuList_PointerPressed(object sender, PointerPressedEventArgs e)
    {
        var point = e.GetCurrentPoint(MenuList);
        if (!point.Properties.IsRightButtonPressed) return;

        var c = e.Source as Control;
        while (c != null)
        {
            if (c is ListBoxItem li && li.DataContext is MenuInfo mi)
            {
                MenuList.SelectedItem = mi;
                return;
            }
            c = c.Parent as Control;
        }
    }

    private async void MenuAdd_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new TextInputWindow("新建菜单", "");
        string? name = await DialogHelper.Show<string>(dlg, this);
        // 取消（返回 null）或空名时不能创建：AddMenu 会把 null 兜底成「新建菜单」，
        // 旧代码不判断就直接添加，所以点取消也会多出一个菜单。
        if (string.IsNullOrWhiteSpace(name)) return;
        _vm.AddMenu(name);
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
    private IconViewModel? IconFromSender(object? sender)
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
    private const double IconDragThreshold = 5;
    private int _dragFromIndex = -1;
    private int _dragHoverIndex = -1;
    private bool _iconDragPending;
    private bool _iconDragging;
    private Point _iconDragStart;
    private DateTime _lastIconDragEndUtc;

    private System.Collections.Generic.List<Button> IconButtons() =>
        IconGrid.GetVisualDescendants().OfType<Button>().ToList();

    private static void EnsureOpacityTransition(Animatable target)
    {
        target.Transitions ??= new Transitions();
        if (!target.Transitions.OfType<DoubleTransition>().Any(t => t.Property == Visual.OpacityProperty))
            target.Transitions.Add(new DoubleTransition
            {
                Property = Visual.OpacityProperty,
                Duration = TimeSpan.FromMilliseconds(130)
            });
    }

    private static void ResetIconButtonVisual(Button btn)
    {
        btn.Opacity = 1;
        btn.RenderTransform = null;
        btn.BorderThickness = new Thickness(0);
        btn.BorderBrush = null;
    }

    private void ClearIconDragFeedback()
    {
        foreach (var btn in IconButtons()) ResetIconButtonVisual(btn);
        _dragHoverIndex = -1;
    }

    /// <summary>拖拽时高亮目标图标、淡化源图标（带淡入淡出过渡，接近手机 App 拖拽反馈）。</summary>
    private void ApplyIconDragFeedback(int target)
    {
        var buttons = IconButtons();
        if (_dragHoverIndex >= 0 && _dragHoverIndex < buttons.Count)
            ResetIconButtonVisual(buttons[_dragHoverIndex]);

        if (_dragFromIndex >= 0 && _dragFromIndex < buttons.Count && _dragFromIndex != target)
        {
            var src = buttons[_dragFromIndex];
            EnsureOpacityTransition(src);
            src.Opacity = 0.4;
        }
        if (target >= 0 && target < buttons.Count)
        {
            var dst = buttons[target];
            EnsureOpacityTransition(dst);
            dst.Opacity = 1;
            dst.RenderTransform = new ScaleTransform(1.08, 1.08);
            dst.BorderThickness = new Thickness(2);
            dst.BorderBrush = new SolidColorBrush(Color.FromRgb(0x12, 0xB7, 0xF5));
        }
        _dragHoverIndex = target;
    }

    /// <summary>图标按下只记录候选；移动超过阈值才进入拖拽，普通单击仍交给 Tapped 启动。</summary>
    private void OnIconPointerPressed(object sender, PointerPressedEventArgs e)
    {
        // 搜索模式下 Icons 是跨菜单过滤结果，索引与 CurrentMenu.IconList 不对应，禁止排序。
        if (_vm.SearchMode) return;
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        var vm = IconFromSender(e.Source);
        if (vm == null) return;
        int from = _vm.Icons.IndexOf(vm);
        if (from < 0) return;

        _dragFromIndex = from;
        _iconDragStart = e.GetPosition(IconGrid);
        _iconDragPending = true;
        _iconDragging = false;
    }

    private void OnIconPointerMoved(object sender, PointerEventArgs e)
    {
        if (!_iconDragPending || _iconDragging) return;
        if (!e.GetCurrentPoint(IconGrid).Properties.IsLeftButtonPressed)
        {
            _iconDragPending = false;
            return;
        }

        Point pos = e.GetPosition(IconGrid);
        double dx = pos.X - _iconDragStart.X;
        double dy = pos.Y - _iconDragStart.Y;
        if (dx * dx + dy * dy < IconDragThreshold * IconDragThreshold) return;

        _iconDragPending = false;
        _iconDragging = true;
        try { e.Pointer.Capture(IconGrid); } catch { }
        ApplyIconDragFeedback(IconIndexAtPosition(pos));
    }

    private void OnIconPointerReleased(object sender, PointerReleasedEventArgs e)
    {
        if (!_iconDragPending && !_iconDragging) return;

        if (_iconDragging)
        {
            e.Handled = true;
            int target = IconIndexAtPosition(e.GetPosition(IconGrid));
            ClearIconDragFeedback();
            if (target >= 0 && target != _dragFromIndex && target < _vm.Icons.Count)
                _vm.MoveIcon(_dragFromIndex, target);
            _lastIconDragEndUtc = DateTime.UtcNow;
        }

        _iconDragPending = false;
        _iconDragging = false;
        _dragFromIndex = -1;
        try { e.Pointer.Capture(null); } catch { }
    }

    private void IconArea_DragOver(object sender, DragEventArgs e)
    {
        if (e.DataTransfer.Contains(DataFormat.File))
        {
            e.DragEffects = DragDropEffects.Copy;
            ClearIconDragFeedback();
            return;
        }
        // 仅接受本程序发出的图标索引文本，避免外部文本误触发排序。
        string? s = e.DataTransfer.TryGetText();
        bool isIconDrag = !string.IsNullOrWhiteSpace(s) && s.StartsWith(IconDragPrefix, StringComparison.Ordinal);
        e.DragEffects = isIconDrag ? DragDropEffects.Move : DragDropEffects.None;
        if (!isIconDrag) { ClearIconDragFeedback(); return; }

        int target = IconIndexAtPosition(e.GetPosition(IconGrid));
        if (target != _dragHoverIndex) ApplyIconDragFeedback(target);
    }

    private void IconArea_DragLeave(object sender, DragEventArgs e) => ClearIconDragFeedback();

    private void IconArea_Drop(object sender, DragEventArgs e)
    {
        // 图标排序：解析 "icon-index:N"，按落点计算目标索引并移动。
        string? s = e.DataTransfer.TryGetText();
        if (!string.IsNullOrWhiteSpace(s) && s.StartsWith(IconDragPrefix, StringComparison.Ordinal))
        {
            e.Handled = true;
            if (int.TryParse(s.Substring(IconDragPrefix.Length), out int from)
                && from >= 0 && from < _vm.Icons.Count)
            {
                int target = IconIndexAtPosition(e.GetPosition(IconGrid));
                ClearIconDragFeedback();
                if (target >= 0 && target != from)
                {
                    _vm.MoveIcon(from, target);
                    // 落位反馈：被移动的图标淡入一下（Opacity 过渡已预置在按钮上）。
                    var buttons = IconButtons();
                    if (target < buttons.Count)
                    {
                        var landed = buttons[target];
                        EnsureOpacityTransition(landed);
                        landed.Opacity = 0.35;
                        Avalonia.Threading.Dispatcher.UIThread.Post(() => landed.Opacity = 1);
                    }
                }
            }
            _dragFromIndex = -1;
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

    /// <summary>
    /// 按落点找最近的图标 cell 作为目标索引。
    /// 旧实现只在指针精确落在 Button 矩形内才命中，落在图标间隙/首行上方会一律判成末尾，
    /// 导致「第二行往上拖」被当成追加到末尾（表现为拖不上去）。
    /// </summary>
    private int IconIndexAtPosition(Point pos)
    {
        int count = IconGrid.Items.Count;
        if (count <= 0) return -1;
        var buttons = IconButtons();
        if (buttons.Count == 0) return count - 1;

        double best = double.MaxValue;
        int bestIndex = -1;
        for (int i = 0; i < buttons.Count && i < count; i++)
        {
            Point origin;
            try { origin = buttons[i].TranslatePoint(new Point(0, 0), IconGrid) ?? buttons[i].Bounds.Position; }
            catch { origin = buttons[i].Bounds.Position; }
            double cx = origin.X + buttons[i].Bounds.Width / 2;
            double cy = origin.Y + buttons[i].Bounds.Height / 2;
            double dx = pos.X - cx;
            double dy = pos.Y - cy;
            double d = dx * dx + dy * dy;
            if (d < best) { best = d; bestIndex = i; }
        }
        return bestIndex >= 0 ? bestIndex : count - 1;
    }

    // ---- 菜单拖拽排序 ----
    private const string MenuDragPrefix = "menu-index:";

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

        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        int from = _vm.Menus.IndexOf(target);
        if (from < 0) return;

        // Avalonia 正规拖拽：在 PointerPressed 内直接 await DoDragDropAsync，
        // 框架内部等待阈值并处理移动；绝不保存事件参数到字段后在别处复用（会 native 崩溃）。
        try
        {
            var dt = new DataTransfer();
            // 带前缀，避免外部文本（如任意数字）被误判成菜单索引导致乱排。
            dt.Add(DataTransferItem.CreateText(MenuDragPrefix + from));
            await DragDrop.DoDragDropAsync(e, dt, DragDropEffects.Move);
        }
        catch { }
    }

    private void MenuItem_PointerMoved(object sender, PointerEventArgs e)
    {
        // 菜单拖拽排序交由 Avalonia 内置 DragDropGestureRecognizer 处理（见 XAML 的 DragDrop.AllowDrop），
        // 不再手动保存/复用 PointerPressed 事件参数——那会在 0xc0000005 native 回调崩溃。
    }

    /// <summary>
    /// 滚轮上下切换菜单（对齐原版 GeekDesk）：delta.Y&gt;0 向上、&lt;0 向下，循环切换——
    /// 最后一个继续往下回到第一个，第一个继续往上回到最后一个；触控板高分辨率 Delta 按符号只走一步。
    /// </summary>
    private void CycleMenuByWheel(double deltaY)
    {
        if (_vm.Menus.Count == 0 || Math.Abs(deltaY) < 0.001) return;
        int count = _vm.Menus.Count;
        int cur = _vm.SelectedMenuIndex < 0 ? 0 : _vm.SelectedMenuIndex;
        int next = (cur + (deltaY > 0 ? -1 : 1) + count) % count;
        if (next == cur) return;
        _vm.SelectedMenuIndex = next;
        MenuList.ScrollIntoView(next);
    }

    private void MenuList_PointerWheelChanged(object sender, PointerWheelEventArgs e)
    {
        e.Handled = true;
        CycleMenuByWheel(e.Delta.Y);
    }

    /// <summary>
    /// 右侧图标区滚轮同样切换菜单，但不标记 Handled——让 ScrollViewer 继续滚动图标内容，
    /// 实现"切菜单 + 滚图标"两者兼容；图标不足以滚动时自然只剩切菜单。
    /// </summary>
    private void IconArea_PointerWheelChanged(object sender, PointerWheelEventArgs e)
    {
        CycleMenuByWheel(e.Delta.Y);
    }

    private void MenuList_DragOver(object sender, DragEventArgs e)
    {
        string? s = e.DataTransfer.TryGetText();
        bool isMenuDrag = !string.IsNullOrWhiteSpace(s) && s.StartsWith(MenuDragPrefix, StringComparison.Ordinal);
        e.DragEffects = isMenuDrag ? DragDropEffects.Move : DragDropEffects.None;
    }

    /// <summary>从 Drop 事件源向上找 ListBoxItem，直接取数据索引（比坐标换算可靠）。</summary>
    private int IndexFromDropSource(object? source)
    {
        var c = source as Control;
        while (c != null)
        {
            if (c is ListBoxItem li)
            {
                int idx = MenuList.IndexFromContainer(li);
                return idx >= 0 ? idx : -1;
            }
            c = c.Parent as Control;
        }
        return -1;
    }

    private void MenuList_Drop(object sender, DragEventArgs e)
    {
        // 只处理本程序发出的菜单索引文本，外部拖入的文本/文件一律不碰。
        string? s = e.DataTransfer.TryGetText();
        if (string.IsNullOrWhiteSpace(s) || !s.StartsWith(MenuDragPrefix, StringComparison.Ordinal)) return;
        e.Handled = true;
        if (int.TryParse(s.Substring(MenuDragPrefix.Length), out int from)
            && from >= 0 && from < _vm.Menus.Count)
        {
            int target = IndexFromDropSource(e.Source);
            int sourceTarget = target;
            if (target < 0) target = IndexAtPosition(e.GetPosition(MenuList));
            TryLog("[MenuDrag] from=" + from + " target=" + target + " bySource=" + sourceTarget
                   + " src=" + (e.Source?.GetType().Name ?? "null") + " count=" + _vm.Menus.Count);
            if (target >= 0 && target != from)
                _vm.MoveMenuToIndex(from, target);
        }
    }

    /// <summary>
    /// 按落点找最近的菜单行作为目标索引。
    /// 用 ContainerFromIndex 逐项取容器（而非 GetVisualDescendants 的顺序），
    /// 避免虚拟化/滚动后可视树顺序与数据索引不一致；坐标统一 TranslatePoint 到 MenuList 坐标系。
    /// </summary>
    private int IndexAtPosition(Point pos)
    {
        int count = MenuList.Items.Count;
        if (count <= 0) return -1;

        double best = double.MaxValue;
        int bestIndex = -1;
        for (int i = 0; i < count; i++)
        {
            if (MenuList.ContainerFromIndex(i) is not Control container) continue;
            Point origin;
            try { origin = container.TranslatePoint(new Point(0, 0), MenuList) ?? container.Bounds.Position; }
            catch { origin = container.Bounds.Position; }
            double cy = origin.Y + container.Bounds.Height / 2;
            double d = Math.Abs(pos.Y - cy);
            if (d < best) { best = d; bestIndex = i; }
        }
        return bestIndex >= 0 ? bestIndex : count - 1;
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
