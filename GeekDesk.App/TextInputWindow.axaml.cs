using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace GeekDesk.App;

public partial class TextInputWindow : Window
{
    public TextInputWindow(string title, string initial)
    {
        InitializeComponent();
        Title = title;
        Input.Text = initial ?? "";
        Input.Focus();
        OkBtn.IsDefault = true;
    }

    private void Ok_Click(object sender, RoutedEventArgs e) => Close(Input.Text);

    private void Cancel_Click(object sender, RoutedEventArgs e) => Close(null);
}
