using System;
using System.ComponentModel;
using System.IO;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using GeekDesk.ViewModel;
using SysVisibility = System.Windows.Visibility;

namespace GeekDesk.App.ViewModels
{
    /// <summary>
    /// AppConfig 的显示包装层：提供 Avalonia 类型（Brush/CornerRadius/bool），
    /// 不改动 GeekDesk.DataCompat 里的 AppConfig 字段，保证 Data 兼容。
    /// 所有 setter 直接写回底层 AppConfig。
    /// </summary>
    public sealed class ConfigView : INotifyPropertyChanged
    {
        /// <summary>面板整体不透明度下限：再低会导致整个窗口几乎不可见。</summary>
        public const int MinCardOpacity = 10;

        private readonly AppConfig _c;

        public ConfigView(AppConfig config)
        {
            _c = config;

            // 旧配置/导入数据里可能存有 0，加载时就夹回下限，避免面板显示为空白。
            if (_c.CardOpacity < MinCardOpacity)
                _c.CardOpacity = MinCardOpacity;
            else if (_c.CardOpacity > 100)
                _c.CardOpacity = 100;
        }

        public AppConfig Model => _c;

        public int PannelCornerRadius
        {
            get => _c.PannelCornerRadius;
            set
            {
                if (_c.PannelCornerRadius == value) return;
                _c.PannelCornerRadius = value;
                OnPropertyChanged();          // 通知 Slider/数值 TextBlock 刷新
                OnPropertyChanged(nameof(CornerRadius)); // 通知卡片圆角刷新
            }
        }

        public CornerRadius CornerRadius => new CornerRadius(Math.Max(0, _c.PannelCornerRadius));

        public double MenuCardWidth
        {
            get => _c.MenuCardWidth;
            set { _c.MenuCardWidth = value; OnPropertyChanged(); }
        }

        public double ImgPanelWidth
        {
            get => _c.ImgPanelWidth;
            set { _c.ImgPanelWidth = value; OnPropertyChanged(); }
        }

        public double ImgPanelHeight
        {
            get => _c.ImgPanelHeight;
            set { _c.ImgPanelHeight = value; OnPropertyChanged(); }
        }

        public int ImageWidth
        {
            get => _c.ImageWidth;
            set { _c.ImageWidth = value; OnPropertyChanged(); }
        }

        public bool ShowIconTitle
        {
            get => _c.ShowIconTitle ?? true;
            set { _c.ShowIconTitle = value; OnPropertyChanged(); }
        }

        public bool TitleLogoVisible
        {
            get => _c.TitleLogoVisible == SysVisibility.Visible;
            set { _c.TitleLogoVisible = value ? SysVisibility.Visible : SysVisibility.Collapsed; OnPropertyChanged(); }
        }

        public string TextColor
        {
            get => string.IsNullOrWhiteSpace(_c.TextColor) ? "#000000" : _c.TextColor;
            set { _c.TextColor = value; OnPropertyChanged(nameof(TextColorBrush)); }
        }

        public IBrush TextColorBrush
        {
            get
            {
                try { return new SolidColorBrush(Color.Parse(TextColor)); }
                catch { return Brushes.Black; }
            }
        }

        /// <summary>主面板不透明度（10-100，对应原版 CardOpacity）：控制整个卡片（含内容）透出桌面。</summary>
        public int CardOpacity
        {
            get => Math.Max(MinCardOpacity, Math.Min(100, _c.CardOpacity));
            set
            {
                _c.CardOpacity = Math.Max(MinCardOpacity, Math.Min(100, value));
                OnPropertyChanged();
                OnPropertyChanged(nameof(CardPanelOpacity));
            }
        }

        /// <summary>整个卡片的不透明度（0.10-1.00），绑定到卡片 Border 的 Opacity。</summary>
        public double CardPanelOpacity => Math.Max(MinCardOpacity / 100.0, Math.Min(1.0, _c.CardOpacity / 100.0));

        /// <summary>
        /// 背景淡化程度（0-100，对应原版 BgOpacity）：只控制背景画刷的浓淡。
        /// 卡片底层垫有不透明白色，值越小背景越淡（越接近白色），而不是透出桌面。
        /// </summary>
        public int BgOpacity
        {
            get => _c.BgOpacity;
            set
            {
                _c.BgOpacity = Math.Max(0, Math.Min(100, value));
                OnPropertyChanged();
                OnPropertyChanged(nameof(BackgroundImageBrush));
                OnPropertyChanged(nameof(CardBackground));
                ApplyDialogBackground();
            }
        }

        /// <summary>背景图文件名（对应原版 BacImgName）。</summary>
        public string BackgroundImageName
        {
            get => _c.BacImgName;
            set
            {
                _c.BacImgName = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasBackgroundImage));
                OnPropertyChanged(nameof(BackgroundImageBrush));
                OnPropertyChanged(nameof(CardBackground));
            }
        }

        /// <summary>是否设置了背景图。</summary>
        public bool HasBackgroundImage => _c.ImageByteArr != null && _c.ImageByteArr.Length > 0;

        /// <summary>背景图 Brush（从原版 ImageByteArr 解码，保持 Data 兼容）。</summary>
        public IBrush BackgroundImageBrush
        {
            get
            {
                if (_c.ImageByteArr == null || _c.ImageByteArr.Length == 0) return Brushes.Transparent;
                try
                {
                    using var ms = new MemoryStream(_c.ImageByteArr);
                    var bmp = new Bitmap(ms);
                    double op = Math.Max(0.0, Math.Min(1.0, _c.BgOpacity / 100.0));
                    return new ImageBrush { Source = bmp, Stretch = Stretch.UniformToFill, Opacity = op };
                }
                catch { return Brushes.Transparent; }
            }
        }

        /// <summary>背景风格：图片 或 渐变色（对齐原版 BGStyle）。</summary>
        public GeekDesk.Constant.BGStyle BGStyle
        {
            get => _c.BGStyle;
            set
            {
                _c.BGStyle = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(CardBackground));
            }
        }

        /// <summary>渐变背景色1（对齐原版 GradientBGParam.Color1）。</summary>
        public string GradientColor1
        {
            get
            {
                string v = _c.GradientBGParam.Color1;
                return string.IsNullOrWhiteSpace(v) ? "#E6F2FF" : v;
            }
            set
            {
                _c.GradientBGParam.Color1 = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(CardBackground));
                ApplyDialogBackground();
            }
        }

        /// <summary>渐变背景色2（对齐原版 GradientBGParam.Color2）。</summary>
        public string GradientColor2
        {
            get
            {
                string v = _c.GradientBGParam.Color2;
                return string.IsNullOrWhiteSpace(v) ? "#FFFFFF" : v;
            }
            set
            {
                _c.GradientBGParam.Color2 = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(CardBackground));
                ApplyDialogBackground();
            }
        }

        /// <summary>
        /// 卡片背景：按 BGStyle 分流——图片模式用背景图、渐变模式用 Color1→Color2 线性渐变。
        /// 渐变淡化用"颜色向白色插值"实现（画刷完全不透明），不靠画刷 alpha 透出下层，
        /// 因此不需要 White 垫底、不会在边缘露出白边；淡化是"背景变浅"而非透出桌面。
        /// 面板整体透明度由 CardPanelOpacity 单独控制。
        /// </summary>
        public IBrush CardBackground
        {
            get
            {
                double op = Math.Max(0.0, Math.Min(1.0, _c.BgOpacity / 100.0));

                if (_c.BGStyle == GeekDesk.Constant.BGStyle.GradientBac)
                {
                    try { return BuildGradientBrush(op); }
                    catch { return new SolidColorBrush(FadeToWhite(Color.Parse("#E6F2FF"), op)); }
                }

                if (HasBackgroundImage)
                {
                    try
                    {
                        using var ms = new MemoryStream(_c.ImageByteArr);
                        return new ImageBrush
                        {
                            Source = new Bitmap(ms),
                            Stretch = Stretch.UniformToFill,
                            Opacity = op
                        };
                    }
                    catch { }
                }

                return new SolidColorBrush(FadeToWhite(Color.Parse("#E6F2FF"), op));
            }
        }

        /// <summary>按当前渐变色构造水平平滑渐变画刷（主面板与弹窗共用）。</summary>
        private LinearGradientBrush BuildGradientBrush(double opacity)
        {
            var c1 = Color.Parse(GradientColor1);
            var c2 = Color.Parse(GradientColor2);
            return new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
                GradientStops = new GradientStops
                {
                    new GradientStop(FadeToWhite(c1, opacity), 0),
                    new GradientStop(FadeToWhite(LerpColor(c1, c2, 0.25), opacity), 0.25),
                    new GradientStop(FadeToWhite(LerpColor(c1, c2, 0.5), opacity), 0.5),
                    new GradientStop(FadeToWhite(LerpColor(c1, c2, 0.75), opacity), 0.75),
                    new GradientStop(FadeToWhite(c2, opacity), 1)
                }
            };
        }

        /// <summary>
        /// 背景淡化：把颜色向白色插值。opacity=1 保持原色，opacity=0 完全变白；
        /// 返回的 Color 恒为不透明（A=255），避免画刷 alpha 透出下层造成白边/透桌面。
        /// </summary>
        private static Color FadeToWhite(Color c, double opacity)
        {
            double t = 1.0 - Math.Max(0.0, Math.Min(1.0, opacity));
            return new Color(255,
                (byte)Math.Round(c.R + (255 - c.R) * t),
                (byte)Math.Round(c.G + (255 - c.G) * t),
                (byte)Math.Round(c.B + (255 - c.B) * t));
        }

        /// <summary>
        /// 全局弹窗背景：统一纯白、不透明、不跟随主界面渐变/淡化/图片。
        /// 所有弹窗通过 {DynamicResource DialogBackgroundBrush} 引用，改此处一处全生效。
        /// 保留本方法仅供启动时与设置变更后显式刷新资源（当前恒为白色）。
        /// </summary>
        public void ApplyDialogBackground()
        {
            try
            {
                if (Application.Current == null) return;
                Application.Current.Resources["DialogBackgroundBrush"] = new SolidColorBrush(Colors.White);
            }
            catch { }
        }

        /// <summary>两色线性插值（t=0 返回 a，t=1 返回 b），用于生成平滑渐变中间色。</summary>
        private static Color LerpColor(Color a, Color b, double t)
        {
            byte Lerp(byte x, byte y) => (byte)Math.Round(x + (y - x) * t);
            return new Color(
                (byte)Math.Round(a.A + (b.A - a.A) * t),
                Lerp(a.R, b.R),
                Lerp(a.G, b.G),
                Lerp(a.B, b.B));
        }

        public bool AlwaysTopmost
        {
            get => _c.AlwaysTopmost ?? false;
            set { _c.AlwaysTopmost = value; OnPropertyChanged(); }
        }

        public bool MarginHide { get => _c.MarginHide; set { _c.MarginHide = value; OnPropertyChanged(); } }
        public bool BlurEffect { get => _c.BlurEffect; set { _c.BlurEffect = value; OnPropertyChanged(); } }
        public double BlurValue { get => _c.BlurValue; set { _c.BlurValue = value; OnPropertyChanged(); } }
        public bool PMModel { get => _c.PMModel; set { _c.PMModel = value; OnPropertyChanged(); } }
        public bool ItemSpradeAnimation { get => _c.ItemSpradeAnimation; set { _c.ItemSpradeAnimation = value; OnPropertyChanged(); } }
        public GeekDesk.Constant.AppHideType AppHideType
        {
            get => _c.AppHideType;
            set { _c.AppHideType = value; OnPropertyChanged(); }
        }
        public string CustomIconUrl { get => _c.CustomIconUrl; set { _c.CustomIconUrl = value; OnPropertyChanged(); } }
        public string CustomIconJsonUrl { get => _c.CustomIconJsonUrl; set { _c.CustomIconJsonUrl = value; OnPropertyChanged(); } }

        public event PropertyChangedEventHandler PropertyChanged;
        private void OnPropertyChanged(string name = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name ?? ""));
        }
    }
}
