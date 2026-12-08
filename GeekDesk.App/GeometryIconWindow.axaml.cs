using Avalonia.Controls;
using Avalonia.Interactivity;
using GeekDesk.App.Services;

namespace GeekDesk.App;

public partial class GeometryIconWindow : Window
{
    public GeometryIconWindow()
    {
        InitializeComponent();
        IconList.ItemsSource = MenuIconLibrary.Icons;
        if (IconList.Items.Count > 0) IconList.SelectedIndex = 0;
    }

    /// <summary>选中的 SVG path；取消为 null。</summary>
    public string SelectedPath { get; private set; }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        if (IconList.SelectedItem is MenuIconLibrary.Item item)
            SelectedPath = item.Path;
        Close(SelectedPath);
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => Close(null);
}
