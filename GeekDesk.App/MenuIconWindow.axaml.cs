using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using GeekDesk.App.Services;
using GeekDesk.App.ViewModels;
using GeekDesk.ViewModel;

namespace GeekDesk.App;

public partial class MenuIconWindow : Window
{
    private sealed class GlyphItem
    {
        public string? Name { get; set; }
        public string? Path { get; set; }
        public string? Category { get; set; }
    }

    private MenuInfo? _menu;
    private readonly List<GlyphItem> _all = new List<GlyphItem>();

    /// <summary>Avalonia XAML 加载器按公开无参构造实例化；必须初始化组件，否则窗口白板。</summary>
    public MenuIconWindow()
    {
        InitializeComponent();
    }

    public MenuIconWindow(MenuInfo menu, ConfigView config) : this()
    {
        _menu = menu;
        IconList.ItemsSource = MenuIconLibrary.Icons;
        ColorBox.Text = string.IsNullOrWhiteSpace(menu.GeometryColor) ? "#333333" : menu.GeometryColor;
        if (IconList.Items.Count > 0) IconList.SelectedIndex = 0;

        // 图标库统一在「设置 → 图标源」维护，这里只做解析与选择，不再让用户填 URL/引用。
        var cats = new List<string> { "全部" };
        if (config?.Model?.CustomIconSources != null)
        {
            foreach (var src in config.Model.CustomIconSources)
            {
                if (src == null || !src.Enabled || string.IsNullOrWhiteSpace(src.Category)) continue;
                if (!cats.Contains(src.Category)) cats.Add(src.Category);
            }
        }
        CategoryCombo.ItemsSource = cats;
        CategoryCombo.SelectedIndex = 0;
        ApplyFilter("全部");

        CustomStatus.Text = "正在解析已配置的图标源...";
        _ = LoadCustomAsync(config);
    }

    private async Task LoadCustomAsync(ConfigView? config)
    {
        try
        {
            var entries = await CustomIconLoader.LoadAllAsync(
                config?.Model?.CustomIconSources ?? new List<CustomIconSource>());
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                foreach (var e in entries)
                    _all.Add(new GlyphItem { Name = e.Name, Path = e.Path, Category = e.Category ?? "自定义" });

                string current = CategoryCombo.SelectedItem as string ?? "全部";
                var cats = CategoryCombo.ItemsSource?.Cast<string>().ToList() ?? new List<string>();
                foreach (var e in entries)
                {
                    string cat = e.Category ?? "自定义";
                    if (!cats.Contains(cat)) cats.Add(cat);
                }
                CategoryCombo.ItemsSource = cats;
                CategoryCombo.SelectedItem = cats.Contains(current) ? current : "全部";
                ApplyFilter(CategoryCombo.SelectedItem as string ?? "全部");

                CustomStatus.Text = entries.Count > 0
                    ? "已解析 " + entries.Count + " 个图标"
                    : "尚未配置图标源，可在设置 → 图标源 中添加";
            });
        }
        catch (Exception ex)
        {
            await Dispatcher.UIThread.InvokeAsync(() => CustomStatus.Text = "解析失败：" + ex.Message);
        }
    }

    private void CategoryCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        string? cat = (sender as ComboBox)?.SelectedItem as string;
        if (!string.IsNullOrWhiteSpace(cat)) ApplyFilter(cat);
    }

    private void ApplyFilter(string category)
    {
        var filtered = category == "全部"
            ? _all.ToList()
            : _all.Where(x => x.Category == category).ToList();
        CustomIconList.ItemsSource = filtered;
        if (filtered.Count > 0) CustomIconList.SelectedIndex = 0;
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        string? path = null;
        if (_menu == null) return;
        if (IconTabs.SelectedIndex == 1)
        {
            if (CustomIconList.SelectedItem is GlyphItem custom) path = custom.Path;
        }
        else if (IconList.SelectedItem is MenuIconLibrary.Item item)
        {
            path = item.Path;
        }
        if (string.IsNullOrWhiteSpace(path)) return;

        _menu.MenuGeometry = path;
        _menu.GeometryColor = ColorBox.Text?.Trim() ?? "#333333";
        Close(true);
    }

    private async void PickColor_Click(object sender, RoutedEventArgs e)
    {
        string? color = await DialogHelper.Show<string>(new ColorPickerWindow(ColorBox.Text), this);
        if (color != null) ColorBox.Text = color;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => Close(false);
}
