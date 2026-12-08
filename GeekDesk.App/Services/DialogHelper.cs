using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;

namespace GeekDesk.App.Services
{
    /// <summary>
    /// 弹窗统一助手：解决 SystemDecorations=None 的窗口在 ShowDialog 时
    /// CenterOwner 失效、被压到任务栏/其它窗口底层的问题。
    /// 显式设置 Owner + 手动居中 + 临时 Topmost 保证置前，关闭后恢复。
    /// </summary>
    public static class DialogHelper
    {
        /// <summary>在 ShowDialog 前统一初始化弹窗：Owner、居中、置前。</summary>
        public static void Prepare(Window dialog, Window owner)
        {
            if (dialog == null) return;
            try
            {
                dialog.ShowInTaskbar = false; // 弹窗不进任务栏，避免被当成独立窗口压到底层
                if (owner != null)
                {
                    // ShowDialog(owner) 会自动设置 Owner（Avalonia 12 的 Owner setter 不可直接访问）。
                    // 这里只做手动居中：CenterOwner 对 SystemDecorations=None 的无边框窗口常失效。
                    double w = double.IsNaN(dialog.Width) ? dialog.Bounds.Width : dialog.Width;
                    double h = double.IsNaN(dialog.Height) ? dialog.Bounds.Height : dialog.Height;
                    double x = owner.Position.X + (owner.Bounds.Width - w) / 2;
                    double y = owner.Position.Y + (owner.Bounds.Height - h) / 2;
                    // Avalonia 12：Screens 无静态 ScreenFromWindow，须经窗口实例访问。
                    var screen = owner.Screens?.ScreenFromWindow(owner);
                    if (screen != null)
                    {
                        var area = screen.WorkingArea;
                        x = Math.Max(area.X, Math.Min(x, area.X + area.Width - w));
                        y = Math.Max(area.Y, Math.Min(y, area.Y + area.Height - h));
                    }
                    dialog.Position = new PixelPoint((int)x, (int)y);
                }
                dialog.Topmost = true; // 置前，避免被主窗口或其它窗口压住
                dialog.Opened += (_, _) =>
                {
                    dialog.Topmost = false; // 打开后置前完成即恢复，不影响其它置顶窗口
                    dialog.Activate();
                    dialog.Focus();
                };
            }
            catch { }
        }

        /// <summary>ShowDialog 无返回值的统一入口。</summary>
        public static async Task Show(Window dialog, Window owner)
        {
            Prepare(dialog, owner);
            await dialog.ShowDialog(owner);
        }

        /// <summary>ShowDialog 带返回值的统一入口。</summary>
        public static async Task<T> Show<T>(Window dialog, Window owner)
        {
            Prepare(dialog, owner);
            return await dialog.ShowDialog<T>(owner);
        }
    }
}
