using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using GeekDesk.App.Services;
using GeekDesk.App.ViewModels;

namespace GeekDesk.App;

public partial class GeometryIconWindow : Window
{
    private sealed class GlyphItem
    {
        public string Name { get; set; }
        public string Path { get; set; }
        public string Category { get; set; }
    }

    private readonly List<GlyphItem> _all = new List<GlyphItem>();

    public GeometryIconWindow()
    {
        InitializeComponent();

        // 内置图标（分类=内置）
        foreach (var i in MenuIconLibrary.Icons)
            _all.Add(new GlyphItem { Name = i.Name, Path = i.Path, Category = "内置" });

        // 分类下拉：内置 + 用户自定义源分类
        var cats = new List<string> { "内置", "全部" };
        try
        {
            var vm = (Application.Current?.ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)
                ?.MainWindow?.DataContext as MainViewModel;
            if (vm != null)
            {
                foreach (var src in vm.RawConfig.CustomIconSources.Where(s => s.Enabled && !string.IsNullOrWhiteSpace(s.Category)))
                    if (!cats.Contains(src.Category)) cats.Add(src.Category);
            }
        }
        catch { }

        var combo = this.FindControl<ComboBox>("CategoryCombo");
        if (combo != null)
        {
            combo.ItemsSource = cats;
            combo.SelectedIndex = 0;
        }
        ApplyFilter("内置");

        // 异步加载自定义源图标，按用户分类追加
        _ = LoadCustomAsync();
    }

    private async System.Threading.Tasks.Task LoadCustomAsync()
    {
        try
        {
            var vm = (Application.Current?.ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)
                ?.MainWindow?.DataContext as MainViewModel;
            if (vm == null) return;
            var entries = await CustomIconLoader.LoadAllAsync(vm.RawConfig.CustomIconSources);
            if (entries.Count == 0) return;
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                foreach (var e in entries)
                    _all.Add(new GlyphItem { Name = e.Name, Path = e.Path, Category = e.Category ?? "自定义" });
                var combo = this.FindControl<ComboBox>("CategoryCombo");
                string current = combo?.SelectedItem as string ?? "内置";
                if (combo != null && !combo.ItemsSource.Cast<string>().Contains(current))
                {
                    var cats = combo.ItemsSource.Cast<string>().ToList();
                    foreach (var e in entries)
                        if (!cats.Contains(e.Category ?? "自定义")) cats.Add(e.Category ?? "自定义");
                    combo.ItemsSource = cats;
                }
                ApplyFilter(current);
            });
        }
        catch { }
    }

    private void CategoryCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var combo = sender as ComboBox;
        string cat = combo?.SelectedItem as string;
        if (!string.IsNullOrWhiteSpace(cat)) ApplyFilter(cat);
    }

    private void ApplyFilter(string category)
    {
        var filtered = category == "全部"
            ? _all.ToList()
            : _all.Where(x => x.Category == category).ToList();
        IconList.ItemsSource = filtered;
        if (filtered.Count > 0) IconList.SelectedIndex = 0;
    }

    /// <summary>选中的 SVG path；取消为 null。</summary>
    public string SelectedPath { get; private set; }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        if (IconList.SelectedItem is GlyphItem item)
            SelectedPath = item.Path;
        Close(SelectedPath);
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => Close(null);
}
