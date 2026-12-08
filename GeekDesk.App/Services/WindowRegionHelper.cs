using System;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;

namespace GeekDesk.App.Services
{
    /// <summary>
    /// 真正的窗口圆角：用 Win32 SetWindowRgn 把整个窗口裁成圆角矩形。
    /// 卡片铺满窗口（Margin=0）后，卡片内部圆角对矩形窗口不可见；只有裁掉窗口四角，
    /// 才能既无白边（无 Margin 留白）又有真实圆角（圆角外透出桌面）。
    /// 仅 Windows 生效；其它平台窗口按系统默认矩形显示。
    /// </summary>
    public static class WindowRegionHelper
    {
        private static bool IsSupported => OperatingSystem.IsWindows();

        [DllImport("user32.dll")]
        private static extern IntPtr CreateRoundRectRgn(int nLeftRect, int nTopRect, int nRightRect, int nBottomRect, int nWidthEllipse, int nHeightEllipse);

        [DllImport("user32.dll")]
        private static extern int SetWindowRgn(IntPtr hWnd, IntPtr hRgn, bool bRedraw);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr hObject);

        /// <summary>
        /// 把窗口裁成圆角矩形。radiusDip 为 DIP 圆角半径，内部按窗口缩放换算成像素。
        /// radiusDip &lt;= 0 时恢复矩形区域（传 null）。
        /// </summary>
        public static void ApplyRoundedRegion(Window window, double radiusDip)
        {
            if (!IsSupported || window == null) return;
            try
            {
                var handle = window.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
                if (handle == IntPtr.Zero) return;

                if (radiusDip <= 0)
                {
                    SetWindowRgn(handle, IntPtr.Zero, true);
                    return;
                }

                // 圆角半径 DIP → 像素（考虑窗口 DPI 缩放）
                double scale = window.RenderScaling;
                int radiusPx = Math.Max(1, (int)Math.Round(radiusDip * scale));
                int w = Math.Max(1, (int)Math.Round(window.Bounds.Width * scale));
                int h = Math.Max(1, (int)Math.Round(window.Bounds.Height * scale));
                int d = radiusPx * 2;

                IntPtr rgn = CreateRoundRectRgn(0, 0, w, h, d, d);
                if (rgn == IntPtr.Zero) return;
                // SetWindowRgn 成功后系统接管 rgn 所有权，成功后不要 DeleteObject；
                // 失败才需要释放，避免 GDI 句柄泄漏。
                if (SetWindowRgn(handle, rgn, true) == 0) DeleteObject(rgn);
            }
            catch { }
        }

        /// <summary>恢复窗口为矩形（关闭圆角）。</summary>
        public static void ClearRegion(Window window)
        {
            if (!IsSupported || window == null) return;
            try
            {
                var handle = window.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
                if (handle != IntPtr.Zero) SetWindowRgn(handle, IntPtr.Zero, true);
            }
            catch { }
        }
    }
}
