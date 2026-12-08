# GeekDesk.Avalonia

基于 Avalonia 12 重写的可跨平台 GeekDesk 桌面启动器，直接读写原版 GeekDesk（WPF）的 `Data` 数据结构，支持从旧版无缝迁移。

## 简介

GeekDesk 是一款托盘常驻、热键呼出的桌面快捷启动器：把常用软件、网址、命令、系统项分门别类放进菜单，通过快捷键或鼠标中键呼出面板，搜索后一键打开。

本项目使用 Avalonia 12 + .NET 8 重新实现界面与交互，数据层与原版 GeekDesk 2.5.15 二进制兼容（`Data` 文件由 `BinaryFormatter` 序列化，字段结构保持一致），因此：

- 原有菜单 / 图标 / 待办 / 设置可以直接被本程序读取；
- 设置页提供「导入 GeekDesk 2.5.15 数据…」，可把旧版 `Data` 文件导入当前程序；
- 新增字段（字体图标、纯色/渐变着色等）对旧数据缺省，不影响原版数据。

原版项目：<https://github.com/BookerLiu/GeekDesk>

## 重制初衷

这次重制并非要否定原版——原版是我日常使用了两年的工具，成熟可靠。真正促使我动手的是使用习惯的变化：近期远程连接与锁屏场景变得频繁，而原版在这两类场景下会出现一些问题。我花了大约两天尝试修复，未能彻底解决，于是决定保留原版的数据库结构，用 Avalonia 重新实现一版：沿用原有的数据和操作习惯，同时针对这些场景重新设计实现方式。

## 功能特性

- **分组菜单**：多菜单管理，图标拖拽排序、跨菜单归类；空菜单 / 搜索无结果有居中提示。
- **多类型图标**：可执行程序 / 文件 / 文件夹（拖入即添加，自动提取 Shell 关联图标）、网址、命令（CMD / PowerShell / PowerShell 7）、系统项、远程 URL 图标、字体图标（SVG Path）。
- **图标外观**：可更换 ico/png/bmp/jpg/exe/dll 图标；纯色 / 线性渐变着色；内置图标库。
- **快速呼出**：
  - 双击修饰键（默认 `Alt+Alt`，可设 `Ctrl+Ctrl` / `Shift+Shift` / `Win+Win`）；
  - 自定义组合键（Ctrl/Shift/Alt/Win + 字母/数字/F 键等）；
  - 鼠标中键呼出（远程控制会话下自动禁用，避免与 ToDesk / GameViewer / RDP 的输入通道冲突）；
  - 系统托盘单击显示/隐藏，右键提供退出、呼出方式切换等菜单。
- **窗口行为**：键盘呼出自动居中、置前；可配置启动时显示或仅托盘驻留、失焦隐藏、关闭行为（隐藏托盘 / 真退出）、窗口动画、毛玻璃、置顶、性能模式。
- **外观设置**：渐变背景或图片背景、背景淡化、面板不透明度、圆角、文字颜色、菜单宽度、图标大小、悬停展开菜单等。
- **图标管理**：失效路径标红提示「路径丢失」；启动失败分流提示；待办提醒（含提醒管理窗与通知）；右下角 Toast 轻提示。
- **数据与维护**：运行目录 `Data` 文件读写，设置页可导入旧版数据、备份数据、打开数据目录；路径校验；单实例运行（重复启动唤醒已有窗口）。
- **跨平台支持**：Windows 完整功能；Linux/macOS 提供托盘、自启动、命令执行等基础适配（依赖对应平台能力）。

## 技术栈

- .NET 8 / C#，`net8.0`
- Avalonia 12.1.4（Fluent 主题、Inter 字体）
- Irihi.Ursa 2.3.1 + Themes.Semi、Semi.Avalonia 12.1.0.2（含 ColorPicker）
- SharpHook 8.0.3（全局键盘钩子）
- Quartz 3.8.0（定时提醒）
- System.Drawing.Common 8.0.0（Shell 图标提取，需与 net8 匹配）
- GeekDesk.DataCompat：保持原版 `Data` 字段与 `BinaryFormatter` 兼容的数据模型层

## 目录结构

```text
GeekDesk.Avalonia/
├── GeekDesk.Avalonia.slnx        # 解决方案
├── GeekDesk.App/                 # Avalonia 应用（界面、视图模型、服务、设置）
│   ├── Controls/                 # 自定义控件（对话框标题栏等）
│   ├── Resources/                # 程序图标 / 托盘图标
│   ├── Services/                 # 数据存储、图标提取、热键、托盘、自启动、提醒等
│   ├── ViewModels/               # 主窗口 / 图标 / 配置视图模型
│   └── *.axaml, *.axaml.cs       # 主窗口、设置、输入、提醒等窗口
└── GeekDesk.DataCompat/          # 与原版 GeekDesk 兼容的 Data 模型与序列化
```

## 构建与运行

需要 .NET 8 SDK。

```bash
cd GeekDesk.Avalonia
dotnet build GeekDesk.Avalonia.slnx -c Release
dotnet run --project GeekDesk.App/GeekDesk.App.csproj
```

发布（Windows x64，framework-dependent，需目标机安装 .NET 8 Desktop Runtime）：

```bash
dotnet publish GeekDesk.App/GeekDesk.App.csproj -c Release -r win-x64 --self-contained false -o <输出目录>
```

## 数据与命令行参数

默认数据在程序目录下的 `Data` 文件（与原版一致，首次运行保存时自动创建）。可用参数：

| 参数 | 说明 |
| --- | --- |
| `--data <path>` | 指定 `Data` 文件路径（最高优先级） |
| `--no-save` | 只读模式，不写回数据 |

从旧版迁移：设置 →「其它」→ 数据管理 →「导入 GeekDesk 2.5.15 数据…」，选择旧版 `Data` 文件。导入前会校验文件有效性并将当前数据备份为 `.bak`，导入后重启生效。

## 已知限制与注意事项

- `Data` 使用 `BinaryFormatter`，仅在 .NET 8 上启用兼容开关；不保证跨运行时的长期可移植性，请定期备份。
- Windows 专属能力（全局热键、鼠标中键钩子、Shell 图标、系统托盘原生菜单）在非 Windows 平台为降级实现。
- 远程控制（ToDesk / GameViewer / RDP）下建议用「双击修饰键」或托盘呼出，禁用中键钩子以免阻塞远程输入通道。
- 安装包由 SetupCraft 工程单独构建，不属于本源码目录。

## 相关链接

- 原版 GeekDesk：<https://github.com/BookerLiu/GeekDesk>
- 本项目仓库：<https://github.com/wanggenji1/GeekDesk.Avalonia>
- 打包工具 SetupCraft：<https://github.com/OODD-DevNet/OODD.SetupCraft>

## 开源协议

本项目采用 [Apache License 2.0](LICENSE) 协议，详见仓库根目录的 `LICENSE` 文件。
