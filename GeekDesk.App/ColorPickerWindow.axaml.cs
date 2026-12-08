using System;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;

namespace GeekDesk.App;

public partial class ColorPickerWindow : Window
{
    private string _color;
    private bool _syncing;

    public ColorPickerWindow() : this("#E6F2FF") { }

    public ColorPickerWindow(string initial)
    {
        InitializeComponent();
        _color = Normalize(initial) ?? "#E6F2FF";
        HexBox.Text = _color;

        // 官方 ColorView：颜色变化时同步 HEX 框与预览
        ColorEditor.Color = ParseColor(_color);
        ColorEditor.PropertyChanged += (_, e) =>
        {
            if (e.Property != ColorView.ColorProperty || _syncing) return;
            var c = ColorEditor.Color;
            _syncing = true;
            try
            {
                string hex = "#" + c.R.ToString("X2") + c.G.ToString("X2") + c.B.ToString("X2");
                _color = hex;
                HexBox.Text = hex;
                UpdatePreview();
            }
            finally { _syncing = false; }
        };

        HexBox.TextChanged += (_, _) =>
        {
            if (_syncing) return;
            string v = Normalize(HexBox.Text);
            if (v == null) return;
            _syncing = true;
            try
            {
                _color = v;
                ColorEditor.Color = ParseColor(v);
                UpdatePreview();
            }
            finally { _syncing = false; }
        };

        UpdatePreview();
    }

    public static string Normalize(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        value = value.Trim();
        if (!value.StartsWith("#")) value = "#" + value;
        if (value.Length == 4)
            value = "#" + value[1] + value[1] + value[2] + value[2] + value[3] + value[3];
        if (value.Length != 7) return null;
        for (int i = 1; i < 7; i++)
            if (!Uri.IsHexDigit(value[i])) return null;
        return value.ToUpperInvariant();
    }

    private static Color ParseColor(string hex)
    {
        try { return Color.Parse(hex); }
        catch { return Colors.White; }
    }

    private void UpdatePreview()
    {
        try { PreviewBox.Background = new SolidColorBrush(ParseColor(_color)); }
        catch { }
    }

    private void OK_Click(object sender, RoutedEventArgs e)
    {
        string v = Normalize(HexBox.Text);
        if (v == null)
        {
            HexBox.Text = _color;
            return;
        }
        Result = v;
        Close(v);
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => Close(null);

    public string Result { get; private set; }
}
