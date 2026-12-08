using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace GeekDesk.App.Controls;

public partial class DialogTitleBar : UserControl
{
    public static readonly StyledProperty<string> HeaderTextProperty =
        AvaloniaProperty.Register<DialogTitleBar, string>(nameof(HeaderText), "GeekDesk");

    public string HeaderText
    {
        get => GetValue(HeaderTextProperty);
        set => SetValue(HeaderTextProperty, value);
    }

    public DialogTitleBar()
    {
        InitializeComponent();
        TitleLabel.Text = HeaderText;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == HeaderTextProperty)
            TitleLabel.Text = HeaderText ?? "GeekDesk";
    }

    private void TitleBar_PointerPressed(object sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            (TopLevel.GetTopLevel(this) as Window)?.BeginMoveDrag(e);
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        (TopLevel.GetTopLevel(this) as Window)?.Close();
    }
}
