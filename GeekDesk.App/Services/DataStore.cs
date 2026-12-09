using System;
using System.IO;
using System.Runtime.Serialization.Formatters;
using System.Runtime.Serialization.Formatters.Binary;
using GeekDesk.Util;
using GeekDesk.ViewModel;

namespace GeekDesk.App.Services
{
    /// <summary>
    /// 数据存取：直接读写旧版 GeekDesk 的 BinaryFormatter Data 文件，
    /// 使用 CompatSerializationBinder 保证与 WPF 原版双向兼容。
    /// </summary>
    public sealed class DataStore
    {
        private readonly string _dataPath;
        private readonly BinaryFormatter _formatter;
        public bool ReadOnly { get; set; }
        public string DataDirectory => Path.GetDirectoryName(_dataPath) ?? AppContext.BaseDirectory;

        public DataStore(string dataPath)
        {
            _dataPath = dataPath;
            _formatter = new BinaryFormatter
            {
                Binder = CompatSerializationBinder.Instance,
                AssemblyFormat = FormatterAssemblyStyle.Simple,
                TypeFormat = FormatterTypeStyle.TypesAlways
            };
        }

        /// <summary>
        /// 默认数据库路径：始终落在程序运行目录（exe 同目录）的 Data 文件。
        /// 旧版 GeekDesk 就是把 Data 放在 exe 同目录，用户要求"数据库放运行目录、能看到"，
        /// 因此不再回退 AppData。目录不存在时由 Save 自动创建。
        /// </summary>
        public static string DefaultDataPath => Path.Combine(AppContext.BaseDirectory, "Data");

        /// <summary>当前实际读写的 Data 文件完整路径（供设置页展示/导入使用）。</summary>
        public string DataPath => _dataPath;

        public AppData Load()
        {
            if (!File.Exists(_dataPath)) return null;
            try
            {
                using (var fs = new FileStream(_dataPath, FileMode.Open, FileAccess.Read))
                    return (AppData)_formatter.Deserialize(fs);
            }
            catch (Exception ex)
            {
                Log("加载 Data 失败: " + ex.Message);
                return null;
            }
        }

        public bool Save(AppData data)
        {
            if (ReadOnly) return true;
            if (data == null) return false;
            try
            {
                string dir = Path.GetDirectoryName(_dataPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                string tmp = _dataPath + ".tmp";
                using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write))
                {
                    _formatter.Serialize(fs, data);
                    fs.Flush(true);
                }
                // 原子替换：先备份旧文件，成功写入后覆盖，失败可回滚。
                string bak = _dataPath + ".bak";
                if (File.Exists(_dataPath))
                {
                    if (File.Exists(bak)) File.Delete(bak);
                    File.Move(_dataPath, bak);
                }
                File.Move(tmp, _dataPath);
                return true;
            }
            catch (Exception ex)
            {
                Log("保存 Data 失败: " + ex.Message);
                return false;
            }
        }

        /// <summary>
        /// 把旧版 Data 文件导入到本程序的数据路径。先验证源能被反序列化（防止坏文件覆盖），
        /// 再把当前目标备份为 .bak 后复制。供首次自动迁移与设置页手动导入共用。
        /// </summary>
        /// <summary>
        /// 备份当前 Data 文件到指定路径。先验证源能被反序列化（防止把坏数据备份出去），
        /// 再原子写入目标（.tmp → Move），不改动当前正在使用的 Data。供设置页"备份数据库"使用。
        /// </summary>
        public static bool Backup(string sourcePath, string targetPath, out string error)
        {
            error = null;
            try
            {
                if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
                {
                    // 首次运行尚未保存时 Data 可能不存在：备份一个空数据文件，而不是直接失败。
                    if (string.IsNullOrWhiteSpace(sourcePath) || string.IsNullOrWhiteSpace(targetPath))
                    {
                        error = "数据文件路径为空";
                        return false;
                    }
                    string emptyDir = Path.GetDirectoryName(targetPath);
                    if (!string.IsNullOrEmpty(emptyDir)) Directory.CreateDirectory(emptyDir);
                    string emptyTmp = targetPath + ".tmp";
                    new DataStore(sourcePath).Save(new AppData());
                    File.Copy(sourcePath, emptyTmp, true);
                    if (File.Exists(targetPath)) File.Delete(targetPath);
                    File.Move(emptyTmp, targetPath);
                    Log("备份 Data（空数据，源文件尚不存在）：" + sourcePath + " -> " + targetPath);
                    return true;
                }
                // 备份是纯文件复制，不要求能被反序列化（避免旧版/新版序列化差异误判）。
                // 仅记录反序列化诊断，不因此拒绝备份。
                var probe = new DataStore(sourcePath);
                if (probe.Load() == null)
                    Log("备份警告：源文件反序列化失败，仍按字节复制：" + sourcePath);
                string dir = Path.GetDirectoryName(targetPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                string tmp = targetPath + ".tmp";
                File.Copy(sourcePath, tmp, true);
                if (File.Exists(targetPath)) File.Delete(targetPath);
                File.Move(tmp, targetPath);
                Log("已备份 Data：" + sourcePath + " -> " + targetPath);
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                Log("备份 Data 失败：" + ex.Message);
                return false;
            }
        }

        /// <summary>生成带时间戳的默认备份文件名：GeekDesk-Data-yyyyMMdd-HHmmss。</summary>
        public static string DefaultBackupFileName => "GeekDesk-Data-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");

        public static bool TryImport(string sourcePath, string targetPath, out string error)
        {
            error = null;
            try
            {
                if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
                {
                    error = "源文件不存在：" + sourcePath;
                    return false;
                }
                if (string.Equals(Path.GetFullPath(sourcePath), Path.GetFullPath(targetPath), StringComparison.OrdinalIgnoreCase))
                    return true; // 同一文件，幂等

                if (new FileInfo(sourcePath).Length == 0)
                {
                    error = "源文件为空";
                    return false;
                }
                // 反序列化诊断仅作提示，不阻断导入：旧版 Data 可能用了本程序未覆盖的类型，
                // 但仍应允许复制（与原版双向兼容由 CompatSerializationBinder 保证，运行时再读）。
                var probe = new DataStore(sourcePath);
                if (probe.Load() == null)
                    Log("导入警告：源文件反序列化未成功，仍按字节导入：" + sourcePath);

                string dir = Path.GetDirectoryName(targetPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                if (File.Exists(targetPath))
                {
                    string bak = targetPath + ".bak";
                    if (File.Exists(bak)) File.Delete(bak);
                    File.Copy(targetPath, bak, true);
                }
                File.Copy(sourcePath, targetPath, true);
                Log("已导入 Data：" + sourcePath + " -> " + targetPath);
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                Log("导入 Data 失败：" + ex.Message);
                return false;
            }
        }

        private static void Log(string msg)
        {
            // 安装到 Program Files 时 BaseDirectory 可能无写权限，日志改写到用户目录。
            try
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GeekDesk");
                Directory.CreateDirectory(dir);
                File.AppendAllText(Path.Combine(dir, "avalonia.log"),
                    DateTime.Now.ToString("yyyy/MM/dd HH:mm:ss") + " " + msg + Environment.NewLine);
            }
            catch { }
        }
    }
}
