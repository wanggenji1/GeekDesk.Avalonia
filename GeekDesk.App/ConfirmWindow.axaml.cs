using Avalonia.Controls;
using Avalonia.Interactivity;

namespace GeekDesk.App;

public partial class ConfirmWindow : Window
{
    public ConfirmWindow() : this("确定吗？") { }

    public ConfirmWindow(string message)
    {
        InitializeComponent();
        this.FindControl<TextBlock>("MessageText").Text = message;
    }

    private void OkBtn_Click(object sender, RoutedEventArgs e) => Close(true);
    private void CancelBtn_Click(object sender, RoutedEventArgs e) => Close(false);
}
