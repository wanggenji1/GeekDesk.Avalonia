using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using GeekDesk.App.Services;
using GeekDesk.App.ViewModels;
using GeekDesk.ViewModel;

namespace GeekDesk.App;

public partial class SettingsWindow : Window
{
    private readonly MainViewModel _vm;

    public SettingsWindow(MainViewModel vm)
    {
        InitializeComponent();
        _vm = vm;
        DataContext = vm;
        Closing += OnClosing;

        var aboutPackages = this.FindControl<TextBlock>("AboutPackagesText");
        if (aboutPackages != null) aboutPackages.Text = string.Join("\n", AboutPackages);

        // 关闭方式：AppHideType 三态（LOST_FOCUS / START_EXE / HANDLE）与下拉索引对应
        var combo = this.FindControl<ComboBox>("AppHideTypeCombo");
        if (combo != null)
        {
            _syncingHideType = true;
            combo.SelectedIndex = _vm.RawConfig.AppHideType switch
            {
                GeekDesk.Constant.AppHideType.LOST_FOCUS => 1,
                GeekDesk.Constant.AppHideType.BOTH => 2,
                GeekDesk.Constant.AppHideType.HANDLE => 3,
                _ => 0
            };
            _syncingHideType = false;
        }

        // 背景风格：图片 / 渐变色
        var bgCombo = this.FindControl<ComboBox>("BGStyleCombo");
        if (bgCombo != null)
        {
            _syncingBgStyle = true;
            bgCombo.SelectedIndex = _vm.Config.BGStyle == GeekDesk.Constant.BGStyle.GradientBac ? 1 : 0;
            _syncingBgStyle = false;
        }

        // 数据管理：展示当前数据库路径
        var dataPathText = this.FindControl<TextBlock>("DataPathText");
        if (dataPathText != null) dataPathText.Text = _vm.DataPath;
    }

    /// <summary>
    /// 备份数据库：用保存对话框选目标位置，先校验当前 Data 有效，再原子复制到目标。
    /// </summary>
    private async void BackupData_Click(object sender, RoutedEventArgs e)
    {
        var resultText = this.FindControl<TextBlock>("ImportResultText");
        try
        {
            string source = _vm.DataPath;
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "备份 GeekDesk 数据库",
                SuggestedFileName = DataStore.DefaultBackupFileName,
                DefaultExtension = "dat",
                FileTypeChoices = new[]
                {
                    new FilePickerFileType("GeekDesk 数据文件") { Patterns = new[] { "*.dat", "Data" } },
                    new FilePickerFileType("所有文件") { Patterns = new[] { "*" } }
                }
            });
            if (file == null) return;

            string target = file.TryGetLocalPath();
            if (string.IsNullOrWhiteSpace(target))
            {
                if (resultText != null) resultText.Text = "备份失败：目标路径不可访问";
                return;
            }
            bool ok = DataStore.Backup(source, target, out string error);
            if (resultText != null)
                resultText.Text = ok
                    ? "备份成功：" + target + "（当前数据库未改动，可直接使用）"
                    : "备份失败：" + error;
            _vm.Status = ok ? "数据库备份完成" : "数据库备份失败：" + error;
        }
        catch (Exception ex)
        {
            if (resultText != null) resultText.Text = "备份失败：" + ex.Message;
        }
    }

    private void OpenDataDir_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            string dir = Path.GetDirectoryName(_vm.DataPath);
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return;
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = dir,
                UseShellExecute = true
            });
        }
        catch { }
    }

    /// <summary>
    /// 导入 GeekDesk 2.5.15 的 Data 文件：先校验有效性，再备份当前数据后覆盖，提示重启生效。
    /// </summary>
    private async void ImportLegacyData_Click(object sender, RoutedEventArgs e)
    {
        var resultText = this.FindControl<TextBlock>("ImportResultText");
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "选择 GeekDesk 2.5.15 的 Data 文件",
                AllowMultiple = false
            });
            var file = files.FirstOrDefault();
            if (file == null) return;

            string source = file.TryGetLocalPath();
            if (string.IsNullOrWhiteSpace(source) || !File.Exists(source))
            {
                if (resultText != null) resultText.Text = "导入失败：文件不可访问";
                return;
            }

            string target = _vm.DataPath;
            bool ok = DataStore.TryImport(source, target, out string error);
            if (ok)
            {
                // 关键：导入只替换了磁盘 Data，内存仍是旧的；若不重载，退出时 Save 会把旧数据写回覆盖。
                // 立即从磁盘重载内存模型，让导入即时生效（无需重启，重启也不会丢）。
                _vm.LoadFromStore();
                try
                {
                    if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
                        (desktop.MainWindow as MainWindow)?.RefreshAllAfterImport();
                }
                catch { }
                if (resultText != null)
                    resultText.Text = "导入成功：" + source + " → " + target + "。已立即生效（当前数据已备份为 .bak）。";
                _vm.Status = "已导入旧版数据，已立即生效";
            }
            else
            {
                if (resultText != null) resultText.Text = "导入失败：" + error;
                _vm.Status = "导入失败：" + error;
            }
        }
        catch (Exception ex)
        {
            if (resultText != null) resultText.Text = "导入失败：" + ex.Message;
        }
    }

    private bool _syncingBgStyle;

    private void BGStyleCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingBgStyle) return;
        var combo = sender as ComboBox;
        if (combo == null) return;
        _vm.Config.BGStyle = combo.SelectedIndex == 1
            ? GeekDesk.Constant.BGStyle.GradientBac
            : GeekDesk.Constant.BGStyle.ImgBac;
    }

    private bool _syncingHideType;

    private void AppHideTypeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingHideType) return;
        var combo = sender as ComboBox;
        if (combo == null) return;
        _vm.RawConfig.AppHideType = combo.SelectedIndex switch
        {
            1 => GeekDesk.Constant.AppHideType.LOST_FOCUS,
            2 => GeekDesk.Constant.AppHideType.BOTH,
            3 => GeekDesk.Constant.AppHideType.HANDLE,
            _ => GeekDesk.Constant.AppHideType.START_EXE
        };
    }

    /// <summary>测试中键呼出：模拟一次 ToggleVisible（隐藏则显示、显示则隐藏）。</summary>
    private void TestMiddleClick_Click(object sender, RoutedEventArgs e)
    {
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            (desktop.MainWindow as MainWindow)?.ToggleVisiblePublic();
    }

    private async void PickTextColor_Click(object sender, RoutedEventArgs e)
    {
        var box = this.FindControl<TextBox>("TextColorBox");
        string color = await DialogHelper.Show<string>(new ColorPickerWindow(box?.Text), this);
        if (color != null && box != null) box.Text = color;
    }

    private async void PickGradientColor1_Click(object sender, RoutedEventArgs e)
    {
        var box = this.FindControl<TextBox>("GradientColor1Box");
        string color = await DialogHelper.Show<string>(new ColorPickerWindow(box?.Text), this);
        if (color != null && box != null) box.Text = color;
    }

    private async void PickGradientColor2_Click(object sender, RoutedEventArgs e)
    {
        var box = this.FindControl<TextBox>("GradientColor2Box");
        string color = await DialogHelper.Show<string>(new ColorPickerWindow(box?.Text), this);
        if (color != null && box != null) box.Text = color;
    }

    /// <summary>"关于"Tab 的依赖包清单（与实际 PackageReference 一致）。</summary>
    private static readonly string[] AboutPackages =
    {
        "Avalonia 12.1.4（UI 框架）",
        "Avalonia.Desktop 12.1.4（桌面平台）",
        "Avalonia.Themes.Fluent 12.1.4（Fluent 主题）",
        "Avalonia.Fonts.Inter 12.1.4（Inter 字体）",
        "AvaloniaUI.DiagnosticsSupport 2.2.3（开发期诊断）",
        "Irihi.Ursa 2.3.1 / Irihi.Ursa.Themes.Semi 2.3.1（Ursa 控件与 Semi 主题）",
        "Semi.Avalonia 12.1.0.2 / Semi.Avalonia.ColorPicker 12.1.0.2（Semi 主题与颜色选择器）",
        "Quartz 3.8.0（定时提醒调度）",
        "SharpHook 8.0.3（双击 Alt 全局键盘钩子）",
        "System.Drawing.Common 8.0.0（Shell 图标提取，兼容 .NET 8）",
        "GeekDesk.DataCompat 2.5.1.5（旧版数据结构兼容层）"
    };

    private void GithubLink_Tapped(object sender, TappedEventArgs e)
    {
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo
            {
                FileName = "https://github.com/BookerLiu/GeekDesk",
                UseShellExecute = true
            };
            System.Diagnostics.Process.Start(psi);
        }
        catch { }
    }
    private void GithubLink_Tapped2(object sender, TappedEventArgs e)
    {
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo
            {
                FileName = "https://github.com/wanggenji1/GeekDesk.Avalonia",
                UseShellExecute = true
            };
            System.Diagnostics.Process.Start(psi);
        }
        catch { }
    }
    
    private void OnClosing(object sender, CancelEventArgs e)
    {
        try
        {
            AutostartService.Apply(_vm.RawConfig.SelfStartUp);
            _vm.Save();
            // 托盘/唤醒方式可能在本次设置中改变，立即刷新主窗口。
            if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            {
                var main = desktop.MainWindow as MainWindow;
                main?.RefreshTray();
                main?.ApplyWakeupBindings();
                main?.ApplyVisualSettings();
                main?.RefreshWindowRegion();
            }
        }
        catch { }
    }

    /// <summary>热键输入框离开焦点即应用，不必再点"应用热键"。</summary>
    private void HotkeyBox_LostFocus(object sender, RoutedEventArgs e)
    {
        ApplyHotkey_Click(sender, e);
    }

    /// <summary>开关类设置（窗口置顶 / 热键启用）勾选后立即作用到主窗口。</summary>
    private void SettingImmediate_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            {
                var main = desktop.MainWindow as MainWindow;
                main?.ApplyWakeupBindings();
                main?.ApplyVisualSettings();
            }
            _vm.Save();
        }
        catch { }
    }

    /// <summary>校验并应用用户输入的唤醒热键，立即重注册（多键组合）。</summary>
    private void ApplyHotkey_Click(object sender, RoutedEventArgs e)
    {
        var box = this.FindControl<TextBox>("HotkeyBox");
        string raw = box?.Text?.Trim();
        string normalized = HotkeyService.Normalize(raw);
        if (normalized == null)
        {
            _vm.Status = "热键格式无效，示例：Ctrl+Shift+Q 或 Alt+F2";
            if (box != null) box.Text = _vm.RawConfig.HotkeyStr;
            return;
        }
        _vm.RawConfig.HotkeyStr = normalized;
        if (box != null) box.Text = normalized;
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            (desktop.MainWindow as MainWindow)?.ApplyWakeupBindings();
        _vm.Status = "热键已应用：" + normalized;
        _vm.Save();
    }

    private async void PickBackgroundImage_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "选择背景图片",
                AllowMultiple = false,
                FileTypeFilter = new[]
                {
                    new FilePickerFileType("图片") { Patterns = new[] { "*.png", "*.jpg", "*.jpeg", "*.bmp", "*.gif" } }
                }
            });
            var file = files.FirstOrDefault();
            if (file == null) return;
            string path = file.TryGetLocalPath();
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;

            byte[] bytes = File.ReadAllBytes(path);
            _vm.RawConfig.ImageByteArr = bytes;
            _vm.RawConfig.BacImgName = Path.GetFileName(path);
            _vm.Config.BackgroundImageName = _vm.RawConfig.BacImgName;
            _vm.OnBackgroundChanged();
        }
        catch (Exception ex)
        {
            _vm.Status = "背景图设置失败: " + ex.Message;
        }
    }

    private void ClearBackgroundImage_Click(object sender, RoutedEventArgs e)
    {
        _vm.RawConfig.ImageByteArr = null;
        _vm.RawConfig.BacImgName = "系统默认";
        _vm.Config.BackgroundImageName = "系统默认";
        _vm.OnBackgroundChanged();
    }

    // ---- 自定义图标源（独立页）----
    private TextBlock IconSourceStatusText => this.FindControl<TextBlock>("IconSourceStatus");

    private void SetIconSourceStatus(string msg)
    {
        if (IconSourceStatusText != null) IconSourceStatusText.Text = msg;
        _vm.Status = msg;
    }

    private async Task<string> PickIconSourceFile(string title)
    {
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = title,
                AllowMultiple = false,
                FileTypeFilter = new[]
                {
                    new FilePickerFileType("全部支持的图标源") { Patterns = new[] { "*.svg", "*.js", "*.json", "*.css", "*.ttf", "*.otf" } },
                    new FilePickerFileType("字体文件 (ttf/otf)") { Patterns = new[] { "*.ttf", "*.otf" } },
                    new FilePickerFileType("SVG / CSS / JS / JSON") { Patterns = new[] { "*.svg", "*.css", "*.js", "*.json" } },
                    new FilePickerFileType("所有文件") { Patterns = new[] { "*.*" } }
                }
            });
            return files.FirstOrDefault()?.TryGetLocalPath();
        }
        catch (Exception ex) { SetIconSourceStatus("选择文件失败：" + ex.Message); return null; }
    }

    private async void BrowseIconSource_Click(object sender, RoutedEventArgs e)
    {
        string path = await PickIconSourceFile("选择图标源（svg/js/json/css/ttf/otf）");
        if (string.IsNullOrWhiteSpace(path)) return;
        var loc = this.FindControl<TextBox>("NewIconLocation");
        if (loc != null) loc.Text = path;
    }

    private async void BrowseNameMap_Click(object sender, RoutedEventArgs e)
    {
        string path = await PickIconSourceFile("选择名字映射文件（css/json，可选）");
        if (string.IsNullOrWhiteSpace(path)) return;
        var map = this.FindControl<TextBox>("NewIconNameMap");
        if (map != null) map.Text = path;
    }

    private void AddIconSource_Click(object sender, RoutedEventArgs e)
    {
        string category = this.FindControl<TextBox>("NewIconCategory")?.Text?.Trim();
        string location = this.FindControl<TextBox>("NewIconLocation")?.Text?.Trim();
        string nameMap = this.FindControl<TextBox>("NewIconNameMap")?.Text?.Trim();
        if (string.IsNullOrWhiteSpace(location))
        {
            SetIconSourceStatus("请先填写图标地址或选择本地文件");
            return;
        }
        if (string.IsNullOrWhiteSpace(category)) category = "自定义图标";
        var sources = _vm.RawConfig.CustomIconSources;
        sources.Add(new CustomIconSource
        {
            Category = category,
            Location = location,
            NameMap = string.IsNullOrWhiteSpace(nameMap) ? null : nameMap,
            Enabled = true
        });
        _vm.RawConfig.CustomIconSources = new List<CustomIconSource>(sources);
        _vm.Save();
        this.FindControl<TextBox>("NewIconCategory").Text = "";
        this.FindControl<TextBox>("NewIconLocation").Text = "";
        this.FindControl<TextBox>("NewIconNameMap").Text = "";
        SetIconSourceStatus("已添加图标源：" + category);
    }

    private void DeleteIconSource_Click(object sender, RoutedEventArgs e)
    {
        var list = this.FindControl<ListBox>("IconSourcesList");
        if (list?.SelectedItem is not CustomIconSource src) return;
        var sources = _vm.RawConfig.CustomIconSources;
        sources.Remove(src);
        _vm.RawConfig.CustomIconSources = new List<CustomIconSource>(sources);
        _vm.Save();
        SetIconSourceStatus("已删除图标源：" + src.Category);
    }

    private async void ReloadIconSources_Click(object sender, RoutedEventArgs e)
    {
        SetIconSourceStatus("正在加载自定义图标源…");
        try
        {
            var entries = await CustomIconLoader.LoadAllAsync(_vm.RawConfig.CustomIconSources);
            int groups = entries.Select(x => x.Category).Distinct().Count();
            SetIconSourceStatus("加载完成：" + entries.Count + " 个图标 / " + groups + " 个分类");
        }
        catch (Exception ex) { SetIconSourceStatus("加载失败：" + ex.Message); }
    }
}
