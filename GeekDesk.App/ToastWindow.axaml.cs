using Avalonia.Controls;
using Avalonia.Media;

namespace GeekDesk.App;

public partial class ToastWindow : Window
{
    public ToastWindow(string message, bool isError)
    {
        InitializeComponent();
        var text = this.FindControl<TextBlock>("MessageText");
        if (text != null) text.Text = message;
        var border = this.FindControl<Border>("RootBorder");
        if (border != null)
            border.Background = new SolidColorBrush(isError
                ? Color.FromArgb(240, 214, 48, 49)
                : Color.FromArgb(240, 40, 44, 52));
    }
}
