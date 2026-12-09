using System;

namespace GeekDesk.ViewModel
{
    /// <summary>
    /// 用户自定义的字体图标源：可以是 URL（图标字体 CSS / ttf、otf / iconfont.js / iconfont.json），
    /// 也可以是本地字体文件（*.svg sprite 或 *.ttf / *.otf），按用户给的名称分类。
    /// 加入 AppConfig.CustomIconSources，旧版 Data 无此字段时为 null（运行时兜底为空列表）。
    /// </summary>
    [Serializable]
    public class CustomIconSource
    {
        /// <summary>用户自定义的分类名称（如"我的图标""项目A"），作为字体图标窗口里的分组标题。</summary>
        public string Category { get; set; }

        /// <summary>图标数据地址：http(s):// 或本地文件路径（*.svg / *.js / *.json / *.css / *.ttf / *.otf）。</summary>
        public string Location { get; set; }

        /// <summary>可选：名字→码点映射（iconfont.json 或字体 CSS），与主 Location 配对使用。</summary>
        public string NameMap { get; set; }

        /// <summary>是否启用该源。</summary>
        public bool Enabled { get; set; } = true;
    }
}
