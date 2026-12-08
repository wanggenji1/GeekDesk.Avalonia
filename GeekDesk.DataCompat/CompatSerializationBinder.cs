using System;
using System.Reflection;
using System.Runtime.Serialization;

namespace GeekDesk.Util
{
    /// <summary>
    /// 旧 Data 由 .NET Framework WPF 程序集序列化，记录的程序集引用是
    /// GeekDesk 2.5.1.5 / mscorlib 4.0 / WindowsBase / PresentationCore。
    /// 新程序在 .NET 8 + Avalonia 上运行时，把这些程序集引用映射到本程序集
    /// （同名类型已在本程序集定义），从而无需迁移旧数据即可直接读取。
    /// </summary>
    public sealed class CompatSerializationBinder : SerializationBinder
    {
        public static readonly CompatSerializationBinder Instance = new CompatSerializationBinder();

        private static readonly Assembly ThisAssembly = typeof(CompatSerializationBinder).Assembly;

        public override Type BindToType(string assemblyName, string typeName)
        {
            if (string.IsNullOrEmpty(typeName)) return null;

            // 旧程序集里的所有类型（GeekDesk.* / System.Windows.* 替身）都在本程序集。
            if (IsKnownAssembly(assemblyName))
            {
                var t = ThisAssembly.GetType(typeName, throwOnError: false, ignoreCase: false);
                if (t != null) return t;

                // 嵌套类型名形如 GeekDesk.Util.GlobalHotKey+HotkeyModifiers —— GetType 已支持 '+'。
                // 若旧枚举名带尾随字符（个别 older 版本），再尝试 Trim。
                t = ThisAssembly.GetType(typeName.Trim(), throwOnError: false, ignoreCase: false);
                if (t != null) return t;
            }

            // mscorlib/System.Private.CoreLib 的基础类型（含 ObservableCollection<T> 等泛型）走默认解析。
            if (IsCoreLib(assemblyName))
            {
                var t = Type.GetType(typeName + ", System.Private.CoreLib", throwOnError: false)
                        ?? Type.GetType(typeName + ", System.ObjectModel", throwOnError: false)
                        ?? Type.GetType(typeName + ", System.Collections", throwOnError: false)
                        ?? Type.GetType(typeName, throwOnError: false);
                if (t != null) return t;
            }

            // 泛型集合在旧 Data 里程序集名可能是 System，兜底解析。
            var generic = Type.GetType(typeName, throwOnError: false);
            if (generic != null) return generic;

            return null;
        }

        public override void BindToName(Type serializedType, out string assemblyName, out string typeName)
        {
            typeName = serializedType.FullName;
            // 只有 GeekDesk 与 WPF 兼容替身类型写回旧程序集签名；
            // ObservableCollection<T> 等基础类型必须保留真实程序集名，否则读回时解析失败。
            if (serializedType.Assembly == ThisAssembly)
            {
                assemblyName = "GeekDesk, Version=2.5.1.5, Culture=neutral, PublicKeyToken=null";
            }
            else
            {
                assemblyName = serializedType.Assembly.FullName;
            }
        }

        private static bool IsKnownAssembly(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            name = name.ToLowerInvariant();
            return name.StartsWith("geekdesk")
                || name.StartsWith("windowsbase")
                || name.StartsWith("presentationcore")
                || name.StartsWith("presentationframework")
                || name.StartsWith("system.windows");
        }

        private static bool IsCoreLib(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            name = name.ToLowerInvariant();
            return name.StartsWith("mscorlib")
                || name.StartsWith("system.private.corelib")
                || name.StartsWith("netstandard");
        }
    }
}
