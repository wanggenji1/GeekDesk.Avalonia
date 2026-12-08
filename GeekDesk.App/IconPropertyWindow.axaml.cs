using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using GeekDesk.App.Services;
using GeekDesk.ViewModel;

namespace GeekDesk.App;

public partial class IconPropertyWindow : Window
{
    private readonly IconInfo _model;

    // 进入窗口时的图标快照，用于「重置」恢复到原来的图标（而非清空）
    private readonly byte[] _originalIconBytes;
    private readonly string _originalGeometry;

    private byte[] _pendingIconBytes;
    private string _pendingGeometry;
    private string _pendingColor;
    private string _pendingGrad1;
    private string _pendingGrad2;
    private int _pendingGradDir;
    private bool _iconChanged;
    private bool _clearGeometry;

    public IconPropertyWindow(IconInfo model)
    {
        InitializeComponent();
        _model = model;
        _originalIconBytes = model.ImageByteArr;
        _originalGeometry = model.MenuGeometry;
        NameBox.Text = model.Name ?? "";
        PathBox.Text = model.RelativePath ?? model.Path ?? model.LnkPath ?? "";
        ArgBox.Text = model.StartArg ?? "";
        AdminBox.IsChecked = model.AdminStartUp;

        ColorBox.Text = ColorPickerWindow.Normalize(model.GeometryColor) ?? "";
        Grad1Box.Text = ColorPickerWindow.Normalize(model.GradientColor1) ?? "";
        Grad2Box.Text = ColorPickerWindow.Normalize(model.GradientColor2) ?? "";
        bool hasGrad = !string.IsNullOrWhiteSpace(model.GradientColor1)
            && !string.IsNullOrWhiteSpace(model.GradientColor2);
        GradientCheck.IsChecked = hasGrad;
        GradDirBox.SelectedIndex = Math.Clamp(model.GradientDirection, 0, 2);

        BuildPreview();
        NameBox.Focus();
    }

    private void BuildPreview()
    {
        // 本次会话里待生效的几何图标优先，其次是模型已有值
        string geometry = _clearGeometry ? null
            : !string.IsNullOrWhiteSpace(_pendingGeometry) ? _pendingGeometry
            : _model.MenuGeometry;
        byte[] bytes = _iconChanged ? _pendingIconBytes : _model.ImageByteArr;
        // 没有自定义字节/几何图标时，按路径提取（与主界面一致），避免重置后预览空白
        if (bytes == null && string.IsNullOrWhiteSpace(geometry))
        {
            try
            {
                string src = IconFactory.ResolveExistingPath(_model);
                if (string.IsNullOrWhiteSpace(src)) src = IconFactory.ResolveSystemIconSource(_model);
                if (!string.IsNullOrWhiteSpace(src)) bytes = IconFactory.ExtractIconBytes(src);
                bytes ??= IconFactory.GenericIconBytes();
            }
            catch { }
        }

        if (!string.IsNullOrWhiteSpace(geometry))
        {
            IconPreview.IsVisible = false;
            IconPreviewPath.IsVisible = true;
            IconPreviewPath.Data = Avalonia.Media.StreamGeometry.Parse(geometry);
            IconPreviewPath.Fill = BuildBrush();
        }
        else
        {
            IconPreviewPath.IsVisible = false;
            IconPreview.IsVisible = true;
            try
            {
                if (bytes != null && bytes.Length > 0)
                {
                    using var ms = new MemoryStream(bytes);
                    IconPreview.Source = new Bitmap(ms);
                }
                else IconPreview.Source = null;
            }
            catch { IconPreview.Source = null; }
        }
    }

    private IBrush BuildBrush()
    {
        string c1 = ColorPickerWindow.Normalize(_pendingColor ?? _model.GeometryColor);
        string g1 = ColorPickerWindow.Normalize(_pendingGrad1 ?? _model.GradientColor1);
        string g2 = ColorPickerWindow.Normalize(_pendingGrad2 ?? _model.GradientColor2);
        bool useGrad = GradientCheck.IsChecked == true && !string.IsNullOrWhiteSpace(g1) && !string.IsNullOrWhiteSpace(g2);
        if (useGrad)
        {
            try
            {
                var stops = new GradientStops
                {
                    new GradientStop(Color.Parse(g1), 0),
                    new GradientStop(Color.Parse(g2), 1)
                };
                var dir = GradDirBox.SelectedIndex;
                var (p1, p2) = dir switch
                {
                    1 => (new RelativePoint(0.5, 0, RelativeUnit.Relative),
                          new RelativePoint(0.5, 1, RelativeUnit.Relative)),
                    2 => (new RelativePoint(0, 0, RelativeUnit.Relative),
                          new RelativePoint(1, 1, RelativeUnit.Relative)),
                    _ => (new RelativePoint(0, 0.5, RelativeUnit.Relative),
                          new RelativePoint(1, 0.5, RelativeUnit.Relative))
                };
                return new LinearGradientBrush
                {
                    StartPoint = p1,
                    EndPoint = p2,
                    GradientStops = stops
                };
            }
            catch { }
        }
        if (!string.IsNullOrWhiteSpace(c1))
        {
            try { return new SolidColorBrush(Color.Parse(c1)); }
            catch { }
        }
        return new SolidColorBrush(Color.Parse("#2E7D6F"));
    }

    private async void ChooseIcon_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "选择图标文件（ico / png / bmp / exe / dll）",
                AllowMultiple = false,
                FileTypeFilter = new[]
                {
                    new FilePickerFileType("图标与程序")
                    {
                        Patterns = new[] { "*.ico", "*.png", "*.bmp", "*.jpg", "*.exe", "*.dll" }
                    },
                    new FilePickerFileType("所有文件") { Patterns = new[] { "*" } }
                }
            });
            var file = files.FirstOrDefault();
            if (file == null) return;
            string path = file.TryGetLocalPath();
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;

            byte[] bytes = null;
            string ext = Path.GetExtension(path).ToLowerInvariant();
            if (ext == ".exe" || ext == ".dll" || ext == ".ico")
                bytes = IconFactory.ExtractIconBytes(path);
            if (bytes == null)
                bytes = File.ReadAllBytes(path);

            try
            {
                using var ms = new MemoryStream(bytes);
                _ = new Bitmap(ms);
            }
            catch
            {
                bytes = IconFactory.GenericIconBytes();
            }

            _pendingIconBytes = bytes;
            _iconChanged = true;
            _pendingGeometry = null;
            _clearGeometry = true;
            BuildPreview();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine("选择图标失败: " + ex.Message);
        }
    }

    private async void ChooseGeometry_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new GeometryIconWindow();
        string path = await DialogHelper.Show<string>(dlg, this);
        if (string.IsNullOrWhiteSpace(path)) return;
        _iconChanged = true;
        _pendingGeometry = path;
        _clearGeometry = false;
        BuildPreview();
    }

    private void RestoreIcon_Click(object sender, RoutedEventArgs e)
    {
        // 恢复到打开窗口时原有的图标（位图/字体图标），而不是清空
        _iconChanged = true;
        _pendingIconBytes = _originalIconBytes;
        _pendingGeometry = _originalGeometry;
        _clearGeometry = string.IsNullOrWhiteSpace(_originalGeometry);
        BuildPreview();
    }

    private async void PickColor_Click(object sender, RoutedEventArgs e)
        => await PickInto(ColorBox);

    private async void PickGrad1_Click(object sender, RoutedEventArgs e)
        => await PickInto(Grad1Box);

    private async void PickGrad2_Click(object sender, RoutedEventArgs e)
        => await PickInto(Grad2Box);

    private async Task PickInto(TextBox target)
    {
        string initial = ColorPickerWindow.Normalize(target.Text) ?? "#2E7D6F";
        string result = await DialogHelper.Show<string>(new ColorPickerWindow(initial), this);
        if (string.IsNullOrWhiteSpace(result)) return;
        target.Text = result;
        _pendingColor = ColorBox.Text;
        _pendingGrad1 = Grad1Box.Text;
        _pendingGrad2 = Grad2Box.Text;
        BuildPreview();
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        _model.Name_NoWrite = NameBox.Text?.Trim();
        _model.Path_NoWrite = PathBox.Text?.Trim();
        _model.StartArg_NoWrite = ArgBox.Text;
        _model.AdminStartUp = AdminBox.IsChecked == true;

        if (_iconChanged)
        {
            _model.ImageByteArr_NoWrite = _pendingIconBytes;
            _model.MenuGeometry_NoWrite = _clearGeometry ? null : _pendingGeometry;
        }
        _model.GeometryColor_NoWrite = ColorPickerWindow.Normalize(ColorBox.Text);
        _model.GradientColor1_NoWrite = GradientCheck.IsChecked == true
            ? ColorPickerWindow.Normalize(Grad1Box.Text) : null;
        _model.GradientColor2_NoWrite = GradientCheck.IsChecked == true
            ? ColorPickerWindow.Normalize(Grad2Box.Text) : null;
        _model.GradientDirection_NoWrite = GradDirBox.SelectedIndex;
        Close(true);
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => Close(false);
}
