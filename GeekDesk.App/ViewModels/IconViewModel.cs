using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using GeekDesk.ViewModel;

namespace GeekDesk.App.ViewModels
{
    /// <summary>
    /// 图标显示模型：包装数据层 IconInfo，提供 Avalonia Bitmap 与启动命令。
    /// 不修改 IconInfo 本身，保证 Data 结构不变。
    /// </summary>
    public sealed class IconViewModel : INotifyPropertyChanged
    {
        private readonly IconInfo _model;
        private Bitmap _bitmap;
        private bool _bitmapTried;
        private bool _isPathMissing;

        public IconViewModel(IconInfo model)
        {
            _model = model;
            RefreshPathStatus();
        }

        /// <summary>快捷路径是否不存在（程序被卸载/移动）。仅 UI 态，不写回 Data。</summary>
        public bool IsPathMissing
        {
            get => _isPathMissing;
            private set
            {
                if (_isPathMissing == value) return;
                _isPathMissing = value;
                OnPropertyChanged(nameof(IsPathMissing));
            }
        }

        /// <summary>用真实文件存在性重新判定路径状态（每次启动全量校验 / 编辑后调用）。</summary>
        public void RefreshPathStatus()
        {
            // 命令型图标（cmd.exe /c ...、shell:xxx、ncpa.cpl、PATH 中的 exe）由 Shell/PATH 解析，
            // 不能套用物理文件校验，否则系统项目和"添加命令"功能会被误标路径丢失。
            if (GeekDesk.App.Services.LaunchPathCheck.SkipExistenceCheck(_model))
            {
                IsPathMissing = false;
                return;
            }
            string raw = GeekDesk.App.Services.LaunchPathCheck.RawPath(_model);
            if (string.IsNullOrWhiteSpace(raw)) { IsPathMissing = false; return; }
            string expanded = Environment.ExpandEnvironmentVariables(raw.Trim());
            if (!System.IO.Path.IsPathRooted(expanded))
                expanded = System.IO.Path.Combine(AppContext.BaseDirectory, expanded);
            IsPathMissing = !System.IO.File.Exists(expanded) && !System.IO.Directory.Exists(expanded);
        }

        public IconInfo Model => _model;

        public string Name => _model.Name;
        public string Path => _model.Path;
        public string StartArg => _model.StartArg;
        public GeekDesk.Constant.IconType IconType => _model.IconType;
        public bool AdminStartUp => _model.AdminStartUp;

        /// <summary>字体图标 SVG path（空=用位图）。</summary>
        public string Geometry => _model.MenuGeometry;
        public bool UseGeometryIcon => !string.IsNullOrWhiteSpace(_model.MenuGeometry);

        /// <summary>图标着色画刷：渐变起止色都配置时输出渐变，否则用纯色，缺失则 null（保持原色）。</summary>
        public IBrush IconBrush
        {
            get
            {
                string c1 = _model.GradientColor1;
                string c2 = _model.GradientColor2;
                if (!string.IsNullOrWhiteSpace(c1) && !string.IsNullOrWhiteSpace(c2))
                {
                    try
                    {
                        var start = new GradientStop(Color.Parse(c1), 0);
                        var end = new GradientStop(Color.Parse(c2), 1);
                        var stops = new GradientStops { start, end };
                        var (p1, p2) = _model.GradientDirection switch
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
                if (!string.IsNullOrWhiteSpace(_model.GeometryColor))
                {
                    try { return new SolidColorBrush(Color.Parse(_model.GeometryColor)); }
                    catch { }
                }
                // 字体图标默认色，与菜单图标一致
                return new SolidColorBrush(Color.Parse("#2E7D6F"));
            }
        }

        /// <summary>图片图标的着色蒙版：配置了颜色/渐变时用位图当蒙版，否则 null（保持原色）。</summary>
        public IBrush IconMaskBrush
        {
            get
            {
                if (string.IsNullOrWhiteSpace(_model.GeometryColor)
                    && string.IsNullOrWhiteSpace(_model.GradientColor1))
                    return null;
                return IconBrush;
            }
        }

        public Bitmap Bitmap
        {
            get
            {
                if (_bitmap != null) return _bitmap;
                if (_bitmapTried) return null;
                _bitmapTried = true;
                try
                {
                    byte[] arr = _model.ImageByteArr;
                    if (arr != null && arr.Length > 0)
                    {
                        using (var ms = new MemoryStream(arr))
                            _bitmap = new Bitmap(ms);
                    }
                }
                catch { }

                // 兜底：旧版 Data 里很多图标只有路径没有 ImageByteArr（显示为空方块）。
                // 按 Path / RelativePath / LnkPath 用 Shell 实时提取图标并缓存，不写回数据。
                if (_bitmap == null)
                {
                    try
                    {
                        string path = GeekDesk.App.Services.IconFactory.ResolveExistingPath(_model);
                        if (!string.IsNullOrWhiteSpace(path))
                        {
                            byte[] extracted = GeekDesk.App.Services.IconFactory.ExtractIconBytes(path);
                            if (extracted != null && extracted.Length > 0)
                            {
                                using var ms = new MemoryStream(extracted);
                                _bitmap = new Bitmap(ms);
                            }
                        }
                    }
                    catch { }
                }
                // 系统项 / shell: URI / .cpl / 命令项：Path 为空或非物理文件，
                // 按白名单映射到真实系统文件提取图标（旧 Data 里这类项没有 ImageByteArr）。
                if (_bitmap == null)
                {
                    try
                    {
                        string sysIcon = GeekDesk.App.Services.IconFactory.ResolveSystemIconSource(_model);
                        if (!string.IsNullOrWhiteSpace(sysIcon))
                        {
                            byte[] extracted = GeekDesk.App.Services.IconFactory.ExtractIconBytes(sysIcon);
                            if (extracted != null && extracted.Length > 0)
                            {
                                using var ms = new MemoryStream(extracted);
                                _bitmap = new Bitmap(ms);
                            }
                        }
                    }
                    catch { }
                }
                // 最终兜底：路径已失效（程序卸载/移动）也用 Shell 通用图标，绝不留空白格。
                if (_bitmap == null)
                {
                    try
                    {
                        byte[] generic = GeekDesk.App.Services.IconFactory.GenericIconBytes();
                        if (generic != null && generic.Length > 0)
                        {
                            using var ms = new MemoryStream(generic);
                            _bitmap = new Bitmap(ms);
                        }
                    }
                    catch { }
                }
                return _bitmap;
            }
        }

        /// <summary>
        /// 会话恢复/锁屏后重建位图，强制 UI 重新解码显示。
        /// 不 Dispose 旧 Bitmap：渲染线程可能仍在读取它，Dispose 会触发 0xc0000005 native 崩溃。
        /// 让 GC 回收即可（位图来自内存流，无文件句柄）。
        /// </summary>
        public void RefreshBitmap()
        {
            _bitmap = null;
            _bitmapTried = false;
            OnPropertyChanged(nameof(Bitmap));
        }

        /// <summary>属性编辑后刷新所有显示属性。</summary>
        public void Refresh()
        {
            RefreshBitmap();
            RefreshPathStatus();
            OnPropertyChanged(nameof(Name));
            OnPropertyChanged(nameof(Path));
            OnPropertyChanged(nameof(StartArg));
            OnPropertyChanged(nameof(IconType));
            OnPropertyChanged(nameof(AdminStartUp));
            OnPropertyChanged(nameof(Geometry));
            OnPropertyChanged(nameof(UseGeometryIcon));
            OnPropertyChanged(nameof(IconBrush));
        }

        public event PropertyChangedEventHandler PropertyChanged;
        private void OnPropertyChanged(string name)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }
    }
}
