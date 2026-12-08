using Avalonia.Controls;
using Avalonia.Interactivity;

namespace GeekDesk.App;

public partial class UrlInputWindow : Window
{
    public class Result
    {
        public string Url { get; set; }
        public string Name { get; set; }
    }

    public UrlInputWindow()
    {
        InitializeComponent();
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        string url = UrlBox.Text?.Trim();
        if (string.IsNullOrWhiteSpace(url)) return;
        if (!url.StartsWith("http://") && !url.StartsWith("https://")) url = "https://" + url;
        Close(new Result { Url = url, Name = NameBox.Text?.Trim() });
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => Close(null);
}
