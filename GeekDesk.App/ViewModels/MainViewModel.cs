using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using GeekDesk.App.Services;
using GeekDesk.Constant;
using GeekDesk.ViewModel;

namespace GeekDesk.App.ViewModels
{
    /// <summary>
    /// 主窗口 ViewModel：包装旧版 AppData，提供菜单列表与当前图标列表，
    /// 所有修改最终回写到同一 AppData 实例，再经 DataStore 保存为旧格式。
    /// </summary>
    public sealed class MainViewModel : INotifyPropertyChanged
    {
        private readonly DataStore _store;
        private ConfigView _configView;
        private readonly ObservableCollection<IconViewModel> _icons = new ObservableCollection<IconViewModel>();
        private int _selectedMenuIndex = -1;
        private string _status = "";
        private bool _searchMode;
        private string _searchText = "";

        public MainViewModel(DataStore store)
        {
            _store = store;
            LoadFromStore();
        }

        /// <summary>从磁盘重新加载 Data，重建内存模型。导入旧版数据后调用，让新数据立即生效、且与磁盘一致。</summary>
        public void LoadFromStore()
        {
            var loaded = _store.Load() ?? CreateEmpty();
            if (loaded.AppConfig == null) loaded.AppConfig = new AppConfig();
            if (loaded.MenuList == null) loaded.MenuList = new System.Collections.ObjectModel.ObservableCollection<MenuInfo>();
            if (loaded.ToDoList == null) loaded.ToDoList = new System.Collections.ObjectModel.ObservableCollection<ToDoInfo>();
            if (loaded.HiToDoList == null) loaded.HiToDoList = new System.Collections.ObjectModel.ObservableCollection<ToDoInfo>();
            Data = loaded;
            MigrateDefaults(); // 幂等：marker 存在时不重复迁移
            // ConfigView 持有 AppConfig 引用，必须随之重建。
            _configView = new ConfigView(Data.AppConfig);
            OnPropertyChanged(nameof(Data));
            OnPropertyChanged(nameof(RawConfig));
            OnPropertyChanged(nameof(Config));
            OnPropertyChanged(nameof(Menus));
            RebuildIcons();

            int idx = Data.AppConfig.SelectedMenuIndex;
            if (idx < 0 || idx >= Data.MenuList.Count) idx = Data.MenuList.Count > 0 ? 0 : -1;
            SelectedMenuIndex = idx;
            _configView.BackgroundImageName = Data.AppConfig.BacImgName;
            MarkChanged();
        }

        public AppData Data { get; private set; }
        public AppConfig RawConfig => Data.AppConfig;
        public ConfigView Config => _configView;
        /// <summary>当前实际读写的 Data 文件完整路径（设置页展示/导入用）。</summary>
        public string DataPath => _store.DataPath;

        public ObservableCollection<MenuInfo> Menus => Data.MenuList;
        public ObservableCollection<IconViewModel> Icons => _icons;

        /// <summary>当前菜单/搜索结果是否为空（供右侧空白提示用）。</summary>
        public bool HasIcons => _icons.Count > 0;

        /// <summary>空白提示标题：搜索无结果与空菜单分别给出不同文案。</summary>
        public string EmptyHintTitle => SearchMode ? "没有找到匹配的图标" : "此菜单还是空的";

        /// <summary>空白提示副标题。</summary>
        public string EmptyHintDetail => SearchMode
            ? "换个关键词试试，或清空搜索回到菜单"
            : "可以右键添加，或直接在文件夹中拖进来";

        /// <summary>搜索模式下是否有输入（有输入且无结果才提示"没有匹配"）。</summary>
        public bool ShowEmptyHint => !HasIcons && (!SearchMode || !string.IsNullOrWhiteSpace(SearchText));

        public int SelectedMenuIndex
        {
            get => _selectedMenuIndex;
            set
            {
                if (value < 0 || value >= Menus.Count)
                {
                    if (_selectedMenuIndex != -1) { _selectedMenuIndex = -1; OnPropertyChanged(nameof(SelectedMenuIndex)); }
                    return;
                }
                if (_selectedMenuIndex == value) return;
                _selectedMenuIndex = value;
                Data.AppConfig.SelectedMenuIndex = value;
                OnPropertyChanged(nameof(SelectedMenuIndex));
                OnPropertyChanged(nameof(CurrentMenu));
                RebuildIcons();
            }
        }

        public MenuInfo CurrentMenu => _selectedMenuIndex >= 0 && _selectedMenuIndex < Menus.Count
            ? Menus[_selectedMenuIndex] : null;

        public string Status
        {
            get => _status;
            set { if (_status != value) { _status = value; OnPropertyChanged(nameof(Status)); } }
        }

        public bool SearchMode
        {
            get => _searchMode;
            set
            {
                if (_searchMode != value)
                {
                    _searchMode = value;
                    OnPropertyChanged(nameof(SearchMode));
                    OnPropertyChanged(nameof(EmptyHintTitle));
                    OnPropertyChanged(nameof(EmptyHintDetail));
                    OnPropertyChanged(nameof(ShowEmptyHint));
                    RebuildIcons();
                }
            }
        }

        public string SearchText
        {
            get => _searchText;
            set
            {
                if (_searchText == value) return;
                _searchText = value;
                OnPropertyChanged(nameof(SearchText));
                OnPropertyChanged(nameof(ShowEmptyHint));
                if (SearchMode) RebuildIcons();
            }
        }

        public void RebuildIcons()
        {
            _icons.Clear();
            if (SearchMode)
            {
                if (!string.IsNullOrWhiteSpace(SearchText))
                {
                    string key = SearchText.Trim();
                    foreach (var menu in Menus)
                    {
                        if (menu.IconList == null) continue;
                        foreach (var icon in menu.IconList)
                        {
                            if (icon == null) continue;
                            if ((icon.Name ?? "").IndexOf(key, StringComparison.OrdinalIgnoreCase) >= 0
                                || (icon.Path ?? "").IndexOf(key, StringComparison.OrdinalIgnoreCase) >= 0)
                                _icons.Add(new IconViewModel(icon));
                        }
                    }
                }
                OnPropertyChanged(nameof(HasIcons));
                OnPropertyChanged(nameof(ShowEmptyHint));
                return;
            }
            var current = CurrentMenu;
            if (current != null && current.IconList != null)
            {
                foreach (var icon in current.IconList)
                    if (icon != null) _icons.Add(new IconViewModel(icon));
            }
            OnPropertyChanged(nameof(HasIcons));
            OnPropertyChanged(nameof(ShowEmptyHint));
        }

        /// <summary>
        /// 启动图标，返回是否成功（供主窗口按 AppHideType 决定隐藏时机）。
        /// failureReason 区分"路径丢失"与"启动失败"：前者面板不关闭并打标识，后者面板正常关闭。
        /// </summary>
        public bool Launch(IconViewModel vm, out string failureReason, bool admin = false)
        {
            failureReason = null;
            if (vm == null) { failureReason = "路径丢失"; return false; }
            vm.RefreshPathStatus();
            try
            {
                // 旧版系统项（计算器/此电脑/命令行/注册表/组策略/服务/回收站/控制面板/远程桌面/网络连接）
                // Path 为空、StartArg 为白名单 key，按 WPF StartSystemApp 语义分发到 Shell 命令。
                // 必须放在 ResolvePath 之前：这些项的 Path 是空的，走物理路径校验会被误判"路径丢失"。
                if (GeekDesk.App.Services.LaunchPathCheck.TryResolveSystemLaunch(vm.Model, out string sysExe, out string sysArgs, admin))
                {
                    var psiSys = new ProcessStartInfo
                    {
                        FileName = sysExe,
                        Arguments = sysArgs,
                        UseShellExecute = true
                    };
                    if (admin && OperatingSystem.IsWindows()) psiSys.Verb = "runas";
                    Process.Start(psiSys);
                    Status = (admin ? "已管理员启动: " : "已启动: ") + vm.Name;
                    return true;
                }

                string path = ResolvePath(vm.Model);
                if (string.IsNullOrWhiteSpace(path))
                {
                    failureReason = "路径丢失";
                    Status = "此软件路径丢失，启动失败：" + vm.Name;
                    return false;
                }
                // 命令/系统/shell 类图标不做物理文件校验，交给 Shell/PATH 解析。
                // 普通文件快捷方式才校验存在性（路径丢失 → 轻提示 + 打标识 + 面板不关闭）。
                bool skipCheck = GeekDesk.App.Services.LaunchPathCheck.SkipExistenceCheck(vm.Model);
                if (!skipCheck)
                {
                    string expanded = Environment.ExpandEnvironmentVariables(path.Trim());
                    string full = System.IO.Path.IsPathRooted(expanded)
                        ? expanded : System.IO.Path.Combine(AppContext.BaseDirectory, expanded);
                    if (!System.IO.File.Exists(full) && !System.IO.Directory.Exists(full))
                    {
                        failureReason = "路径丢失";
                        Status = "此软件路径丢失，启动失败：" + vm.Name;
                        return false;
                    }
                }
                // 裸可执行名（cmd.exe 等）展开成完整路径，确保 Process.Start 稳定命中
                string launchTarget = GeekDesk.App.Services.LaunchPathCheck.ResolveLaunchTarget(vm.Model);
                if (string.IsNullOrWhiteSpace(launchTarget)) launchTarget = path;

                var psi = new ProcessStartInfo
                {
                    FileName = launchTarget,
                    Arguments = vm.Model.StartArg ?? "",
                    UseShellExecute = true
                };
                if (admin && OperatingSystem.IsWindows()) psi.Verb = "runas";
                Process.Start(psi);
                Status = (admin ? "已管理员启动: " : "已启动: ") + vm.Name;
                return true;
            }
            catch (Exception ex)
            {
                failureReason = "启动失败";
                Status = "应用打开失败：" + vm.Name + " " + ex.Message;
                return false;
            }
        }

        /// <summary>兼容旧调用的两参重载。</summary>
        public bool Launch(IconViewModel vm, bool admin = false) => Launch(vm, out _, admin);

        /// <summary>
        /// 启动时全量校验所有菜单的快捷路径，返回失效数量。
        /// 每个 IconViewModel 构造时会自动 RefreshPathStatus，故切到其它菜单时标识也已正确。
        /// </summary>
        public int ValidateAllPaths()
        {
            int missing = 0;
            foreach (var menu in Menus)
            {
                if (menu.IconList == null) continue;
                foreach (var icon in menu.IconList)
                {
                    if (icon == null) continue;
                    // 命令/系统/shell 类图标由 Shell/PATH 解析，不做物理文件校验
                    if (GeekDesk.App.Services.LaunchPathCheck.SkipExistenceCheck(icon)) continue;
                    string raw = GeekDesk.App.Services.LaunchPathCheck.RawPath(icon);
                    if (string.IsNullOrWhiteSpace(raw)) continue; // 无路径项不算丢失
                    string expanded = Environment.ExpandEnvironmentVariables(raw.Trim());
                    if (!System.IO.Path.IsPathRooted(expanded))
                        expanded = System.IO.Path.Combine(AppContext.BaseDirectory, expanded);
                    if (!System.IO.File.Exists(expanded) && !System.IO.Directory.Exists(expanded)) missing++;
                }
            }
            // 同时刷新当前显示的图标（构造时已校验，这里显式再刷一次保证同步）
            foreach (var vm in Icons) vm.RefreshPathStatus();
            return missing;
        }

        public void AddFiles(System.Collections.Generic.IEnumerable<string> files)
        {
            if (CurrentMenu == null) { Status = "请先选择菜单"; return; }
            if (CurrentMenu.IconList == null) CurrentMenu.IconList = new ObservableCollection<IconInfo>();
            int added = 0;
            foreach (string file in files)
            {
                var icon = IconFactory.FromPath(file);
                if (icon == null) continue;
                CurrentMenu.IconList.Add(icon);
                added++;
            }
            if (added == 0) { Status = "没有可添加的文件"; return; }
            RawConfig.IconSortType = SortType.CUSTOM;
            RebuildIcons();
            MarkChanged();
            Status = "已添加 " + added + " 个图标";
        }

        public void AddUrl(string url, string name)
        {
            if (CurrentMenu == null || string.IsNullOrWhiteSpace(url)) return;
            if (string.IsNullOrWhiteSpace(name)) name = url;
            var icon = new IconInfo
            {
                Name_NoWrite = name,
                Path_NoWrite = url,
                IconType = GeekDesk.Constant.IconType.URL
            };
            if (OperatingSystem.IsWindows())
            {
                try
                {
                    // 用浏览器图标兜底（仅 Windows 可提取；其它平台走 UI 默认图标）
                    string browser = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Internet Explorer", "iexplore.exe");
                    if (File.Exists(browser))
                    {
                        using (var ico = System.Drawing.Icon.ExtractAssociatedIcon(browser))
                        using (var bmp = ico.ToBitmap())
                        using (var ms = new MemoryStream())
                        {
                            bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
                            icon.ImageByteArr_NoWrite = ms.ToArray();
                        }
                    }
                }
                catch { }
            }
            CurrentMenu.IconList.Add(icon);
            RebuildIcons();
            MarkChanged();
            Status = "已添加 URL: " + name;
        }

        /// <summary>添加"执行命令"图标：按 Shell 类型生成启动参数（旧 Data 结构不变）。</summary>
        public void AddCommand(string command, string name, CommandShell shell = CommandShell.Cmd)
        {
            if (CurrentMenu == null || string.IsNullOrWhiteSpace(command)) return;
            if (string.IsNullOrWhiteSpace(name)) name = command.Length > 12 ? command.Substring(0, 12) : command;
            bool win = OperatingSystem.IsWindows();
            var launch = CommandShellFactory.Create(shell, win);
            var icon = new IconInfo
            {
                Name_NoWrite = name,
                Path_NoWrite = launch.Exe,
                StartArg_NoWrite = launch.ArgPrefix + command,
                IconType = GeekDesk.Constant.IconType.OTHER
            };
            if (win)
            {
                try
                {
                    string iconSource = GeekDesk.App.Services.LaunchPathCheck.ResolveLaunchTarget(icon);
                    if (string.IsNullOrWhiteSpace(iconSource)) iconSource = launch.Exe;
                    using var ico = System.Drawing.Icon.ExtractAssociatedIcon(iconSource);
                    using var bmp = ico.ToBitmap();
                    using var ms = new MemoryStream();
                    bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
                    icon.ImageByteArr_NoWrite = ms.ToArray();
                }
                catch { }
            }
            CurrentMenu.IconList.Add(icon);
            RebuildIcons();
            MarkChanged();
            Status = "已添加命令: " + name;
        }

        public void MoveIcon(int from, int to)
        {
            if (CurrentMenu == null || CurrentMenu.IconList == null) return;
            if (from < 0 || from >= CurrentMenu.IconList.Count || to < 0 || to >= CurrentMenu.IconList.Count) return;
            if (from == to) return;
            CurrentMenu.IconList.Move(from, to);
            RawConfig.IconSortType = SortType.CUSTOM;
            RebuildIcons();
            MarkChanged();
        }

        public void MoveIconToMenu(IconViewModel vm, int targetMenuIndex)
        {
            if (vm == null || CurrentMenu == null || targetMenuIndex < 0 || targetMenuIndex >= Menus.Count) return;
            var target = Menus[targetMenuIndex];
            if (target == CurrentMenu || target.IconList == null) return;
            CurrentMenu.IconList.Remove(vm.Model);
            target.IconList.Add(vm.Model);
            RebuildIcons();
            MarkChanged();
            Status = "已移动「" + vm.Name + "」到「" + target.MenuName + "」";
        }

        private static string ResolvePath(IconInfo icon)
        {
            string result = icon.Path;
            if (string.IsNullOrWhiteSpace(result)) result = icon.RelativePath;
            if (string.IsNullOrWhiteSpace(result)) result = icon.LnkPath;
            if (string.IsNullOrWhiteSpace(result)) return null;
            result = result.Trim();
            if (result.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                || result.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                return result;
            if (!Path.IsPathRooted(result))
            {
                string rooted = Path.Combine(AppContext.BaseDirectory, result);
                if (File.Exists(rooted)) result = rooted;
            }
            return Environment.ExpandEnvironmentVariables(result);
        }

        public void RefreshAllBitmaps()
        {
            foreach (var vm in _icons) vm.RefreshBitmap();
        }

        /// <summary>新建菜单（普通菜单，关联菜单可后续扩展），并选中它。</summary>
        public MenuInfo AddMenu(string name = null)
        {
            var menu = new MenuInfo
            {
                MenuId = Guid.NewGuid().ToString(),
                MenuName = string.IsNullOrWhiteSpace(name) ? "新建菜单" : name.Trim(),
                MenuType = MenuType.NORMAL
            };
            Menus.Add(menu);
            SelectedMenuIndex = Menus.Count - 1;
            MarkChanged();
            Status = "已新建菜单：" + menu.MenuName;
            return menu;
        }

        public void RenameMenu(MenuInfo menu, string newName)
        {
            if (menu == null || string.IsNullOrWhiteSpace(newName)) return;
            menu.MenuName = newName;
            MarkChanged();
        }

        public void DeleteMenu(MenuInfo menu)
        {
            if (menu == null) return;
            int idx = Menus.IndexOf(menu);
            if (idx < 0) return;
            Menus.RemoveAt(idx);
            if (Menus.Count == 0) { SelectedMenuIndex = -1; return; }
            SelectedMenuIndex = idx < Menus.Count ? idx : Menus.Count - 1;
            MarkChanged();
        }

        public void MoveMenu(MenuInfo menu, bool up)
        {
            if (menu == null) return;
            int idx = Menus.IndexOf(menu);
            int target = idx + (up ? -1 : 1);
            if (idx < 0 || target < 0 || target >= Menus.Count) return;
            Menus.Move(idx, target);
            SelectedMenuIndex = target;
            MarkChanged();
        }

        public void MoveMenuToIndex(int from, int to)
        {
            if (from < 0 || to < 0 || from >= Menus.Count || to >= Menus.Count || from == to) return;
            Menus.Move(from, to);
            SelectedMenuIndex = to;
            MarkChanged();
            Status = "已调整菜单顺序";
        }

        public void RefreshIcon(IconViewModel vm)
        {
            vm?.Refresh();
            MarkChanged();
        }

        public void DeleteIcon(IconViewModel vm)
        {
            if (vm == null || CurrentMenu == null || CurrentMenu.IconList == null) return;
            CurrentMenu.IconList.Remove(vm.Model);
            RebuildIcons();
            MarkChanged();
        }

        /// <summary>一次性迁移：旧版默认面板透明度偏低，首次用 Avalonia 版打开时提升为不透明。</summary>
        private void MigrateDefaults()
        {
            try
            {
                string marker = Path.Combine(_store.DataDirectory, ".avalonia-defaults-v1");
                if (!File.Exists(marker))
                {
                    bool changed = false;
                    if (Data.AppConfig.CardOpacity < 100)
                    {
                        Data.AppConfig.CardOpacity = 100;
                        changed = true;
                    }
                    if (!_store.ReadOnly)
                    {
                        File.WriteAllText(marker, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
                        if (changed) _store.Save(Data);
                    }
                }

                // v2：中键低级鼠标钩子在远程会话下会阻塞远程控制通道（用户实测），
                // 一次性把旧配置里默认开启的中键呼出关掉；想用可在设置里显式重新开启。
                string marker2 = Path.Combine(_store.DataDirectory, ".avalonia-defaults-v2");
                if (!File.Exists(marker2))
                {
                    if (Data.AppConfig.MouseMiddleShow)
                        Data.AppConfig.MouseMiddleShow = false;
                    if (!_store.ReadOnly)
                    {
                        File.WriteAllText(marker2, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
                        _store.Save(Data);
                    }
                }

                // v3：用户实测反馈「Alt+Alt 没唤醒 + 中键仍在生效并阻塞远程」。根因两条：
                //   1) 老 Data 文件里 HotkeyStr 是旧组合键（如 Ctrl+Shift+Q），v1/v2 都没迁移，
                //      IsDoubleAlt 返回 false → 走 RegisterHotKey 分支而非 SharpHook 双击监听。
                //   2) v2 marker 已存在但配置被旧版程序写回 MouseMiddleShow=true，或用户数据被恢复，
                //      导致中键 WH_MOUSE_LL 钩子重新启用，远程会话下 SM_REMOTESESSION 又检测不到
                //      ToDesk/GameViewer 等第三方远程 → 钩子挂上就阻塞远程输入通道。
                // 这里做一次「版本化强制迁移」：用 marker3 保证每个安装只自动纠正一次，
                // 之后用户在设置里的显式选择被尊重（marker 已写不再覆盖）。
                string marker3 = Path.Combine(_store.DataDirectory, ".avalonia-defaults-v3");
                if (!File.Exists(marker3))
                {
                    bool changed = false;
                    string hk = Data.AppConfig.HotkeyStr;
                    // 旧组合键（Ctrl+Shift+Q 之类含空格/非 Alt+Alt）统一纠正为双击 Alt。
                    if (!string.Equals(hk, "Alt+Alt", StringComparison.OrdinalIgnoreCase))
                    {
                        Data.AppConfig.HotkeyStr = "Alt+Alt";
                        changed = true;
                    }
                    if (Data.AppConfig.MouseMiddleShow)
                    {
                        Data.AppConfig.MouseMiddleShow = false;
                        changed = true;
                    }
                    if (!_store.ReadOnly)
                    {
                        File.WriteAllText(marker3, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
                        if (changed) _store.Save(Data);
                    }
                }
            }
            catch { }
        }

        private void MarkChanged()
        {
            Status = "已修改，关闭窗口时保存";
        }

        public void MarkChangedPublic() => MarkChanged();

        /// <summary>背景图/透明度变更后通知 UI 刷新卡片背景。</summary>
        public void OnBackgroundChanged()
        {
            _configView.BackgroundImageName = Data.AppConfig.BacImgName;
            MarkChanged();
        }

        /// <summary>
        /// 导入旧版数据后调用：磁盘 Data 已被替换为新内容，但内存仍是旧的。
        /// 必须跳过紧接着的保存（退出/关设置窗时都会 Save），否则旧数据会覆盖刚导入的新数据，
        /// 表现为"提示导入成功，重启后却没生效"。重启后从磁盘 Load 即为新数据。
        /// </summary>
        public bool SkipNextSave { get; set; }

        public bool Save()
        {
            if (SkipNextSave)
            {
                SkipNextSave = false;
                return true;
            }
            return _store.Save(Data);
        }

        private static AppData CreateEmpty()
        {
            return new AppData
            {
                AppConfig = new AppConfig(),
                MenuList = new ObservableCollection<MenuInfo>(),
                ToDoList = new ObservableCollection<ToDoInfo>(),
                HiToDoList = new ObservableCollection<ToDoInfo>()
            };
        }

        public event PropertyChangedEventHandler PropertyChanged;
        private void OnPropertyChanged(string name)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }
    }
}
