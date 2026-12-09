

/// <summary>
/// 面板隐藏方式
/// </summary>
namespace GeekDesk.Constant
{
    public enum AppHideType
    {
        LOST_FOCUS = 1, // 失去焦点后
        START_EXE = 2,   //启动程序后
        HANDLE = 3,   //手动关闭
        BOTH = 4    // 启动项目后关闭，或失焦后关闭（一个选项两种动作）
    }
}
