using System;
using System.Collections.Generic;
using System.IO;
using GeekDesk.ViewModel;

namespace GeekDesk.App.Services
{
    /// <summary>
    /// 启动路径统一判定：区分"需要物理文件校验的普通快捷方式"与"由 Shell/PATH 解析的命令型图标"。
    /// 系统项目（shell:MyComputerFolder / ncpa.cpl / taskmgr.exe）、用户添加的命令（cmd.exe /c ...）
    /// 都不是磁盘上的物理文件路径，不能套用 File.Exists 校验，否则会被误标"路径丢失"。
    /// </summary>
    public static class LaunchPathCheck
    {
        /// <summary>
        /// 旧版 GeekDesk（WPF）系统项白名单：Path 为空、StartArg 存 key，由 Shell 分发到真实命令。
        /// 对齐 WPF ProcessUtil.StartSystemApp，保证从旧 Data 迁移来的"系统"菜单仍能启动。
        /// </summary>
        private static readonly Dictionary<string, (string Exe, string Args)> SystemLaunchMap =
            new Dictionary<string, (string, string)>(StringComparer.OrdinalIgnoreCase)
            {
                ["Calculator"] = ("calc.exe", ""),
                ["Computer"] = ("explorer.exe", ""),
                ["GroupPolicy"] = ("gpedit.msc", ""),
                ["Notepad"] = ("notepad.exe", ""),
                ["Network"] = ("ncpa.cpl", ""),
                ["RecycleBin"] = ("shell:RecycleBinFolder", ""),
                ["Registry"] = ("regedit.exe", ""),
                ["Mstsc"] = ("mstsc.exe", ""),
                ["Control"] = ("control.exe", ""),
                ["CMD"] = ("cmd.exe", ""),
                ["Services"] = ("services.msc", "")
            };

        /// <summary>
        /// Shell 可执行文件集合：命令本体在 StartArg 里，Path 只是解释器，不做物理路径校验。
        /// 含未安装的 pwsh.exe——这类项即使当前没装也应显示"启动失败"而非"路径丢失"。
        /// </summary>
        private static readonly HashSet<string> ShellExecutables =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "cmd", "cmd.exe", "powershell", "powershell.exe", "pwsh", "pwsh.exe",
                "sh", "bash", "/bin/sh", "/bin/bash"
            };

        /// <summary>是否为旧版系统项（Path 空 + StartArg 为白名单 key）。</summary>
        public static bool IsSystemItem(IconInfo icon)
        {
            if (icon == null) return false;
            string arg = icon.StartArg;
            return !string.IsNullOrWhiteSpace(arg) && SystemLaunchMap.ContainsKey(arg.Trim());
        }

        /// <summary>
        /// 尝试把旧版系统项解析成可启动的 (exe, args)。
        /// admin=true 时对齐 WPF：远程桌面连接追加 -admin（提权由调用方设置 Verb=runas）。
        /// </summary>
        public static bool TryResolveSystemLaunch(IconInfo icon, out string exe, out string args, bool admin = false)
        {
            exe = null;
            args = "";
            if (icon == null) return false;
            string arg = icon.StartArg;
            if (string.IsNullOrWhiteSpace(arg)) return false;
            if (!SystemLaunchMap.TryGetValue(arg.Trim(), out var mapped)) return false;
            exe = mapped.Exe;
            args = mapped.Args;
            if (admin && exe.Equals("mstsc.exe", StringComparison.OrdinalIgnoreCase))
                args = "-admin";
            return true;
        }

        /// <summary>取图标的原始路径（Path → RelativePath → LnkPath 兜底）。</summary>
        public static string RawPath(IconInfo icon)
        {
            if (icon == null) return null;
            string p = icon.Path;
            if (!string.IsNullOrWhiteSpace(p)) return p.Trim();
            p = icon.RelativePath;
            if (!string.IsNullOrWhiteSpace(p)) return p.Trim();
            p = icon.LnkPath;
            return string.IsNullOrWhiteSpace(p) ? null : p.Trim();
        }

        /// <summary>
        /// 是否跳过物理文件存在性校验（交给 Shell/PATH 解析）。
        /// </summary>
        public static bool SkipExistenceCheck(IconInfo icon)
        {
            // 旧版系统项 Path 为空、StartArg 为白名单 key，走 Shell 分发不校验物理路径
            if (IsSystemItem(icon)) return true;
            string raw = RawPath(icon);
            if (string.IsNullOrWhiteSpace(raw)) return false;

            // 用户添加的命令：Path=解释器（cmd.exe / powershell.exe / pwsh.exe / /bin/sh），
            // 命令本体在 StartArg："/c xxx"、"-c xxx"、"-NoProfile ... -Command xxx"。
            string arg = icon.StartArg ?? "";
            if (arg.StartsWith("/c ", StringComparison.OrdinalIgnoreCase)
                || arg.StartsWith("-c ", StringComparison.OrdinalIgnoreCase)
                || arg.StartsWith("-NoProfile", StringComparison.OrdinalIgnoreCase)
                || arg.StartsWith("-Command", StringComparison.OrdinalIgnoreCase))
                return true;

            string expanded = Environment.ExpandEnvironmentVariables(raw);
            // Shell 解释器本身（含未安装的 pwsh.exe，点击时才报"启动失败"而非"路径丢失"）
            if (ShellExecutables.Contains(expanded)) return true;
            // URL
            if (expanded.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                || expanded.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                return true;
            // Windows Shell 协议：shell:MyComputerFolder / shell:RecycleBinFolder 等
            if (expanded.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
                return true;
            // 控制面板项：ncpa.cpl 等，由 Shell 解析
            if (expanded.EndsWith(".cpl", StringComparison.OrdinalIgnoreCase))
                return true;
            // PATH 中能找到的可执行名（cmd.exe / control.exe / taskmgr.exe / regedit.exe / mstsc 等）
            if (!Path.IsPathRooted(expanded) && expanded.IndexOfAny(new[] { '/', '\\' }) < 0
                && FindInPath(expanded) != null)
                return true;

            return false;
        }

        /// <summary>把 PATH 中的裸可执行名展开成完整路径；找不到则原样返回。</summary>
        public static string ResolveLaunchTarget(IconInfo icon)
        {
            string raw = RawPath(icon);
            if (string.IsNullOrWhiteSpace(raw)) return raw;
            string expanded = Environment.ExpandEnvironmentVariables(raw);
            if (!Path.IsPathRooted(expanded) && expanded.IndexOfAny(new[] { '/', '\\' }) < 0)
            {
                string found = FindInPath(expanded);
                if (found != null) return found;
            }
            return raw;
        }

        private static string FindInPath(string name)
        {
            try
            {
                string pathEnv = Environment.GetEnvironmentVariable("PATH");
                if (string.IsNullOrWhiteSpace(pathEnv)) return null;
                foreach (string dir in pathEnv.Split(Path.PathSeparator))
                {
                    if (string.IsNullOrWhiteSpace(dir)) continue;
                    try
                    {
                        string full = Path.Combine(dir, name);
                        if (File.Exists(full)) return full;
                    }
                    catch { }
                }
            }
            catch { }
            return null;
        }
    }
}
