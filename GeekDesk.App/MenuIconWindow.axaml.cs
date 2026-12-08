using System;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using GeekDesk.App.Services;
using GeekDesk.App.ViewModels;
using GeekDesk.ViewModel;

namespace GeekDesk.App;

public partial class MenuIconWindow : Window
{
    private MenuInfo _menu;
    private ConfigView _config;

    /// <summary>Avalonia XAML 加载器按公开无参构造实例化；必须初始化组件，否则窗口白板。</summary>
    public MenuIconWindow()
    {
        InitializeComponent();
    }

    public MenuIconWindow(MenuInfo menu, ConfigView config) : this()
    {
        _menu = menu;
        _config = config;
        IconList.ItemsSource = MenuIconLibrary.Icons;
        ColorBox.Text = string.IsNullOrWhiteSpace(menu.GeometryColor) ? "#333333" : menu.GeometryColor;
        if (IconList.Items.Count > 0) IconList.SelectedIndex = 0;

        if (config != null)
        {
            SvgUrlBox.Text = config.CustomIconUrl ?? "";
            JsonUrlBox.Text = config.CustomIconJsonUrl ?? "";
        }
        IconTabs.SelectionChanged += IconTabs_SelectionChanged;
    }

    private async void IconTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // 进入"自定义图标"页且已配置地址时自动加载一次，对齐原版体验。
        if (IconTabs.SelectedIndex == 1 && CustomIconList.ItemsSource == null
            && !string.IsNullOrWhiteSpace(SvgUrlBox.Text?.Trim()))
            await LoadIconsAsync();
    }

    private async void LoadCustom_Click(object sender, RoutedEventArgs e) => await LoadIconsAsync();

    private async Task LoadIconsAsync()
    {
        string svgUrl = SvgUrlBox.Text?.Trim();
        string jsonUrl = JsonUrlBox.Text?.Trim();
        if (string.IsNullOrWhiteSpace(svgUrl))
        {
            CustomStatus.Text = "请先填写 SVG 图标地址";
            return;
        }
        CustomStatus.Text = "正在加载...";
        try
        {
            var icons = await CustomIconLoader.LoadAsync(svgUrl, jsonUrl);
            CustomIconList.ItemsSource = icons;
            CustomStatus.Text = "已加载 " + icons.Count + " 个图标";
            if (_config != null)
            {
                _config.CustomIconUrl = svgUrl;
                _config.CustomIconJsonUrl = jsonUrl;
            }
        }
        catch (Exception ex)
        {
            CustomIconList.ItemsSource = null;
            CustomStatus.Text = "加载失败：" + ex.Message;
        }
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        string path = CustomBox.Text?.Trim();
        if (string.IsNullOrWhiteSpace(path))
        {
            if (IconTabs.SelectedIndex == 1 && CustomIconList.SelectedItem is CustomIconEntry custom)
                path = custom.Path;
            else if (IconList.SelectedItem is MenuIconLibrary.Item item)
                path = item.Path;
        }
        if (string.IsNullOrWhiteSpace(path)) return;

        _menu.MenuGeometry = path;
        _menu.GeometryColor = ColorBox.Text?.Trim() ?? "#333333";
        Close(true);
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => Close(false);
}
