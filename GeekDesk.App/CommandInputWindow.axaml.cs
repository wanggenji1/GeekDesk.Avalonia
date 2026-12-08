using Avalonia.Controls;
using Avalonia.Interactivity;
using GeekDesk.App.Services;

namespace GeekDesk.App;

public partial class CommandInputWindow : Window
{
    public CommandInputWindow()
    {
        InitializeComponent();
        CommandBox.Focus();
    }

    public class Result
    {
        public string Name { get; set; }
        public string Command { get; set; }
        public CommandShell Shell { get; set; }
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        string cmd = CommandBox.Text?.Trim();
        if (string.IsNullOrWhiteSpace(cmd)) return;
        CommandShell shell = ShellCombo.SelectedIndex >= 0
            ? (CommandShell)ShellCombo.SelectedIndex
            : CommandShell.Cmd;
        Close(new Result { Name = NameBox.Text?.Trim(), Command = cmd, Shell = shell });
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => Close(null);
}
