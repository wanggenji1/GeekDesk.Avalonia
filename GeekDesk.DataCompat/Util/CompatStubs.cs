using System;

namespace GeekDesk.Util
{
    /// <summary>
    /// 旧 Data 里以 GeekDesk.Util.GlobalHotKey+HotkeyModifiers 序列化。
    /// 这里只保留嵌套枚举定义（值兼容），热键注册逻辑在新 UI 层实现。
    /// </summary>
    public class GlobalHotKey
    {
        public enum HotkeyModifiers
        {
            None = 0,
            MOD_ALT = 0x1,
            MOD_CONTROL = 0x2,
            MOD_SHIFT = 0x4,
            MOD_WIN = 0x8
        }
    }

    /// <summary>
    /// 旧代码里 BitmapImage 字段均为 [NonSerialized]，数据文件里不含图像对象。
    /// 仅提供占位类型让模型编译通过；UI 层用 Avalonia 的 Bitmap 显示 ImageByteArr。
    /// </summary>
    public sealed class CompatBitmapImage
    {
    }

    /// <summary>
    /// 占位实现：数据层不需要真正解码图像，ImageByteArr 才是持久化数据。
    /// UI 层用 Avalonia Bitmap 根据 ImageByteArr 生成可显示图像。
    /// </summary>
    public static class CompatImageUtil
    {
        public static CompatBitmapImage ByteArrToImage(byte[] arr)
        {
            return arr == null ? null : new CompatBitmapImage();
        }

        public static byte[] BitmapImageToByte(CompatBitmapImage image)
        {
            return null;
        }
    }
}

namespace GeekDesk.Util
{
    public static class StringUtil
    {
        public static bool IsEmpty(object value)
        {
            return value == null || string.IsNullOrEmpty(value.ToString());
        }
    }
}

namespace GeekDesk.ViewModel.Temp
{
    // AppConfig 只 using 了这个命名空间，占位空类即可。
    internal static class TempNamespaceMarker { }
}
