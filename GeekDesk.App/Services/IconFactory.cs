using System;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using GeekDesk.Constant;
using GeekDesk.ViewModel;

namespace GeekDesk.App.Services
{
    /// <summary>
    /// 从文件路径/URL 生成 IconInfo，对齐原版 CommonCode.GetIconInfoByPath：
    /// 解析 .lnk 目标、提取 Shell 图标、写入 ImageByteArr/Path/LnkPath/StartArg/RelativePath。
    /// 只写 _NoWrite 属性，保证数据可被旧版 GeekDesk 读取。
    /// </summary>
    public static class IconFactory
    {
        public static IconInfo FromPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;
            path = path.Trim().Trim('"');

            bool isUrl = path.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                      || path.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
            string realPath = path;
            string lnkPath = null;
            string arg = null;

            if (path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
            {
                lnkPath = path;
                try
                {
                    var shellType = Type.GetTypeFromProgID("WScript.Shell");
                    if (shellType != null)
                    {
                        dynamic shell = Activator.CreateInstance(shellType);
                        dynamic shortcut = shell.CreateShortcut(path);
                        string target = shortcut.TargetPath as string;
                        if (!string.IsNullOrWhiteSpace(target)) realPath = target;
                        object a = shortcut.Arguments;
                        if (a != null) arg = a.ToString();
                    }
                }
                catch { }
            }
            else if (path.EndsWith(".url", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    foreach (var line in File.ReadAllLines(path))
                        if (line.StartsWith("URL=", StringComparison.OrdinalIgnoreCase))
                        { realPath = line.Substring(4).Trim(); isUrl = true; break; }
                }
                catch { }
            }

            string name = Path.GetFileNameWithoutExtension(path);
            if (string.IsNullOrWhiteSpace(name)) name = path;

            var icon = new IconInfo
            {
                Name_NoWrite = name,
                Path_NoWrite = realPath,
                LnkPath_NoWrite = lnkPath,
                StartArg_NoWrite = arg,
                IconType = isUrl ? IconType.URL : IconType.OTHER,
                RelativePath_NoWrite = MakeRelative(realPath),
                AdminStartUp = false
            };
            try
            {
                byte[] bytes = ExtractIconBytes(isUrl ? path : realPath);
                if (bytes != null)
                {
                    icon.ImageByteArr_NoWrite = bytes;
                    icon.DefaultImage_NoWrite = bytes;
                }
            }
            catch { }
            return icon;
        }

        private static string MakeRelative(string target)
        {
            try
            {
                string app = Environment.ProcessPath
                    ?? Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "GeekDesk.App.exe" : "GeekDesk.App");
                return Path.GetRelativePath(Path.GetDirectoryName(app), target);
            }
            catch { return null; }
        }

        /// <summary>
        /// 从 IconInfo 解析出当前机器上真实存在的路径：Path 优先（含环境变量/相对路径），
        /// 其次 LnkPath、RelativePath。供旧数据缺 ImageByteArr 时实时提取图标兜底。
        /// </summary>
        public static string ResolveExistingPath(IconInfo icon)
        {
            if (icon == null) return null;
            string[] candidates =
            {
                icon.Path, icon.LnkPath, icon.RelativePath
            };
            foreach (string raw in candidates)
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                try
                {
                    string p = Environment.ExpandEnvironmentVariables(raw.Trim().Trim('"'));
                    if (string.IsNullOrWhiteSpace(p)) continue;
                    if (Uri.TryCreate(p, UriKind.Absolute, out var uri)
                        && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
                        return p; // URL：交给上层用浏览器图标兜底
                    if (Path.IsPathRooted(p))
                    {
                        if (File.Exists(p) || Directory.Exists(p)) return p;
                    }
                    else
                    {
                        string app = Environment.ProcessPath ?? AppContext.BaseDirectory;
                        string rooted = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(app), p));
                        if (File.Exists(rooted) || Directory.Exists(rooted)) return rooted;
                    }
                }
                catch { }
            }
            return null;
        }

        /// <summary>
        /// 旧版系统项 / shell: URI / .cpl 对应的图标来源文件（完整路径）。
        /// 这类项 Path 为空或不是物理文件，ResolveExistingPath 解析不到，需单独映射。
        /// </summary>
        public static string ResolveSystemIconSource(IconInfo icon)
        {
            if (icon == null) return null;
            string sys = Environment.GetFolderPath(Environment.SpecialFolder.System);
            if (string.IsNullOrWhiteSpace(sys)) return null;

            string key = icon.StartArg?.Trim();
            if (!string.IsNullOrWhiteSpace(key))
            {
                string exe = null;
                switch (key.ToLowerInvariant())
                {
                    case "calculator": exe = "calc.exe"; break;
                    case "computer": exe = "explorer.exe"; break;
                    case "grouppolicy": exe = "gpedit.msc"; break;
                    case "notepad": exe = "notepad.exe"; break;
                    case "network": exe = "ncpa.cpl"; break;
                    case "registry": exe = "regedit.exe"; break;
                    case "mstsc": exe = "mstsc.exe"; break;
                    case "control": exe = "control.exe"; break;
                    case "cmd": exe = "cmd.exe"; break;
                    case "services": exe = "services.msc"; break;
                    case "recyclebin": exe = "shell32.dll"; break;
                }
                if (exe != null)
                {
                    string full = Path.Combine(sys, exe);
                    if (File.Exists(full)) return full;
                    // regedit.exe 等少数系统工具在 Windows 根目录而非 System32
                    string winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                    if (!string.IsNullOrWhiteSpace(winDir))
                    {
                        full = Path.Combine(winDir, exe);
                        if (File.Exists(full)) return full;
                    }
                    // 映射的 exe 在本机缺失也用系统图标兜底，绝不给系统项留空白格
                    return Path.Combine(sys, "shell32.dll");
                }
            }

            string path = icon.Path?.Trim();
            if (!string.IsNullOrWhiteSpace(path))
            {
                if (path.StartsWith("shell:", StringComparison.OrdinalIgnoreCase)
                    || path.EndsWith(".cpl", StringComparison.OrdinalIgnoreCase))
                    return File.Exists(Path.Combine(sys, path))
                        ? Path.Combine(sys, path) : Path.Combine(sys, "shell32.dll");
                if (!Path.IsPathRooted(path) && path.IndexOfAny(new[] { '/', '\\' }) < 0)
                {
                    string full = Path.Combine(sys, path);
                    if (File.Exists(full)) return full;
                }
            }
            return null;
        }

        /// <summary>通用程序图标（路径失效时的最终兜底，确保图标格不空白）。</summary>
        public static byte[] GenericIconBytes()
        {
            if (!OperatingSystem.IsWindows()) return null;
            string sys = Environment.GetFolderPath(Environment.SpecialFolder.System);
            // 多级候选：shell32 / imageres / 自身 exe，避免个别系统 ExtractAssociatedIcon 返回 null。
            string[] candidates =
            {
                Path.Combine(sys, "shell32.dll"),
                Path.Combine(sys, "imageres.dll"),
                Environment.ProcessPath
            };
            foreach (string file in candidates)
            {
                if (string.IsNullOrWhiteSpace(file) || !File.Exists(file)) continue;
                try
                {
                    using (Icon ico = Icon.ExtractAssociatedIcon(file))
                    {
                        if (ico == null) continue;
                        using (var bmp = ico.ToBitmap())
                            return ToPngBytes(bmp);
                    }
                }
                catch { }
            }
            return null;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct SHFILEINFO
        {
            public IntPtr hIcon;
            public int iIcon;
            public uint dwAttributes;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string szDisplayName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
            public string szTypeName;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr SHGetFileInfo(string pszPath, uint dwFileAttributes,
            out SHFILEINFO psfi, uint cbFileInfo, uint uFlags);

        private const uint SHGFI_ICON = 0x000000100;
        private const uint SHGFI_LARGEICON = 0x000000000;
        private const uint SHGFI_USEFILEATTRIBUTES = 0x000000010;
        private const uint FILE_ATTRIBUTE_DIRECTORY = 0x00000010;
        private const uint FILE_ATTRIBUTE_NORMAL = 0x00000080;

        /// <summary>
        /// 用 Shell 关联图标提取文件/文件夹图标。Icon.ExtractAssociatedIcon 在 .NET 8 上
        /// 对非 exe/dll 文件（尤其文件夹）常返回 null，这是"拖进来的没有图标"的根因。
        /// </summary>
        private static byte[] ExtractShellIcon(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;
            // URL 走下面的 IE 图标兜底，不让 Shell 按扩展名给一个"未知文件"图标
            if (path.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                || path.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return null;

            bool isDir = Directory.Exists(path);
            bool exists = isDir || File.Exists(path);
            uint attrs = isDir ? FILE_ATTRIBUTE_DIRECTORY : FILE_ATTRIBUTE_NORMAL;
            uint flags = SHGFI_ICON | SHGFI_LARGEICON | (exists ? 0 : SHGFI_USEFILEATTRIBUTES);
            var info = new SHFILEINFO();
            try
            {
                IntPtr r = SHGetFileInfo(path, attrs, out info, (uint)Marshal.SizeOf(typeof(SHFILEINFO)), flags);
                if (r == IntPtr.Zero || info.hIcon == IntPtr.Zero) return null;
                using (var ico = Icon.FromHandle(info.hIcon))
                using (var bmp = ico.ToBitmap())
                    return ToPngBytes(bmp);
            }
            catch { return null; }
        }

        public static byte[] ExtractIconBytes(string path)
        {
            // System.Drawing.Common 在 .NET 8 上仅支持 Windows；其它平台交由 UI 兜底图标显示。
            if (!OperatingSystem.IsWindows()) return null;
            if (string.IsNullOrWhiteSpace(path)) return null;

            // ① Shell 关联图标：普通文件/文件夹/快捷方式都走这里，确保拖入项有图标。
            try
            {
                byte[] shell = ExtractShellIcon(path);
                if (shell != null && shell.Length > 0) return shell;
            }
            catch { }

            // ② 老路径兜底（exe/dll/ico）
            try
            {
                using (Icon associated = Icon.ExtractAssociatedIcon(path))
                {
                    if (associated != null)
                        using (var bmp = associated.ToBitmap())
                            return ToPngBytes(bmp);
                }
            }
            catch { }

            // URL / 无扩展名 / 提取失败：用 IE 图标兜底（浏览器图标，语义贴合 URL）
            if (path.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                || path.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    string browser = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                        "Internet Explorer", "iexplore.exe");
                    if (File.Exists(browser))
                        using (Icon ico = Icon.ExtractAssociatedIcon(browser))
                        using (var bmp = ico.ToBitmap())
                            return ToPngBytes(bmp);
                }
                catch { }
            }

            // 目录：用 shell 文件夹图标兜底
            try
            {
                if (Directory.Exists(path))
                {
                    string sys = Environment.GetFolderPath(Environment.SpecialFolder.System);
                    string dll = Path.Combine(sys, "shell32.dll");
                    using (Icon ico = Icon.ExtractAssociatedIcon(dll))
                    {
                        if (ico != null)
                            using (var bmp = ico.ToBitmap())
                                return ToPngBytes(bmp);
                    }
                }
            }
            catch { }
            return null;
        }

        private static byte[] ToPngBytes(Bitmap bmp)
        {
            using (var ms = new MemoryStream())
            {
                bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
                return ms.ToArray();
            }
        }
    }
}
