using System;

namespace GeekDesk.App.Services
{
    /// <summary>添加到面板的命令行 Shell 类型。</summary>
    public enum CommandShell
    {
        Cmd = 0,
        PowerShell = 1,
        PowerShell7 = 2
    }

    /// <summary>
    /// 命令类型与启动参数的统一构造。
    /// 数据仍按旧版 IconInfo 约定存：Path=Shell 可执行文件，StartArg=参数前缀 + 用户命令，
    /// 不新增 Data 字段，保证旧版 GeekDesk 读写兼容。
    /// </summary>
    public static class CommandShellFactory
    {
        /// <summary>按类型生成 (exe, 参数前缀)。非 Windows 统一走 /bin/sh -c。</summary>
        public static (string Exe, string ArgPrefix) Create(CommandShell shell, bool windows)
        {
            if (!windows) return ("/bin/sh", "-c ");
            switch (shell)
            {
                case CommandShell.PowerShell:
                    return ("powershell.exe", "-NoProfile -ExecutionPolicy Bypass -Command ");
                case CommandShell.PowerShell7:
                    return ("pwsh.exe", "-NoProfile -ExecutionPolicy Bypass -Command ");
                default:
                    return ("cmd.exe", "/c ");
            }
        }

        /// <summary>从已保存图标的 Path 反推命令类型（供 UI 显示/再编辑）。</summary>
        public static CommandShell Infer(string exe)
        {
            if (string.IsNullOrWhiteSpace(exe)) return CommandShell.Cmd;
            if (exe.EndsWith("pwsh.exe", StringComparison.OrdinalIgnoreCase)) return CommandShell.PowerShell7;
            if (exe.EndsWith("powershell.exe", StringComparison.OrdinalIgnoreCase)) return CommandShell.PowerShell;
            return CommandShell.Cmd;
        }
    }
}
