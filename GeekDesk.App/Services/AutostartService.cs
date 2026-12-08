using System;
using System.IO;

namespace GeekDesk.App.Services
{
    /// <summary>
    /// 开机自启动，对齐原版 RegisterUtil.SetSelfStarting。
    /// Windows：HKCU Run；Linux：XDG autostart .desktop；macOS：LaunchAgents plist。
    /// 任一平台失败一律静默降级，不影响主程序。
    /// </summary>
    public static class AutostartService
    {
        private const string AppName = "GeekDesk";

        public static void Apply(bool enabled)
        {
            if (OperatingSystem.IsWindows()) ApplyWindows(enabled);
            else if (OperatingSystem.IsMacOS()) ApplyMacOS(enabled);
            else ApplyLinux(enabled);
        }

        private static void ApplyWindows(bool enabled)
        {
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                    @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", true);
                if (key == null) return;
                if (enabled)
                {
                    string exe = Environment.ProcessPath;
                    if (!string.IsNullOrWhiteSpace(exe)) key.SetValue(AppName, "\"" + exe + "\"");
                }
                else
                {
                    key.DeleteValue(AppName, false);
                }
            }
            catch { }
        }

        private static void ApplyLinux(bool enabled)
        {
            try
            {
                string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                string dir = Path.Combine(home, ".config", "autostart");
                string file = Path.Combine(dir, "geekdesk.desktop");
                if (enabled)
                {
                    Directory.CreateDirectory(dir);
                    string exe = Environment.ProcessPath ?? "";
                    string desktop =
                        "[Desktop Entry]\n" +
                        "Type=Application\n" +
                        "Name=GeekDesk\n" +
                        "Comment=GeekDesk desktop panel\n" +
                        "Exec=\"" + exe + "\"\n" +
                        "Terminal=false\n" +
                        "X-GNOME-Autostart-enabled=true\n";
                    File.WriteAllText(file, desktop);
                }
                else if (File.Exists(file))
                {
                    File.Delete(file);
                }
            }
            catch { }
        }

        private static void ApplyMacOS(bool enabled)
        {
            try
            {
                string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                string dir = Path.Combine(home, "Library", "LaunchAgents");
                string file = Path.Combine(dir, "com.geekdesk.plist");
                if (enabled)
                {
                    Directory.CreateDirectory(dir);
                    string exe = Environment.ProcessPath ?? "";
                    string plist =
                        "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n" +
                        "<!DOCTYPE plist PUBLIC \"-//Apple//DTD PLIST 1.0//EN\" \"http://www.apple.com/DTDs/PropertyList-1.0.dtd\">\n" +
                        "<plist version=\"1.0\">\n" +
                        "<dict>\n" +
                        "  <key>Label</key><string>com.geekdesk</string>\n" +
                        "  <key>ProgramArguments</key><array><string>" + exe + "</string></array>\n" +
                        "  <key>RunAtLoad</key><true/>\n" +
                        "</dict>\n" +
                        "</plist>\n";
                    File.WriteAllText(file, plist);
                }
                else if (File.Exists(file))
                {
                    File.Delete(file);
                }
            }
            catch { }
        }
    }
}
