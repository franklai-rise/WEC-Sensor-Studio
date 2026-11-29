# UI 现状与开源界面方案（交接笔记）

日期：2026-11-29
目的：记录当前界面的问题诊断和可选的开源 UI 方案，供后续开发工具（Codex / Claude Code 等）直接读取并执行改造。

## 项目现状

- 技术栈：.NET Framework 4.8 WinForms，`build.ps1` 用 `csc.exe` 直接编译成单文件 `WEC_Sensor_Studio.exe`，零 NuGet 依赖。
- 界面：`Workbench.cs` / `Studio.cs` 用 `TableLayoutPanel` 手工布局，配色集中在 `BenchUi`（Paper / Wash / Ink / Muted / Accent），控件通过 `BenchUi.Btn`、`BenchUi.List`、`BenchUi.Row`、`BenchUi.Text` 等工厂方法创建。
- 曲线：`ScopeCanvas.cs` 自绘（GDI+），已经是项目里视觉质量最好的部分，**改造时保留不动**。
- 截图：`workbench-preview.png`。

## 问题诊断

界面的"工具感"来自：按钮、ComboBox、CheckBox、TrackBar、滚动条全部是 WinForms 默认控件，与蓝白配色不搭。最违和的是回看用的灰色 `TrackBar`（`scrub`）。

## 2026-11-29 实施结论：未采用任何第三方库，改为自绘

方案一里的 Krypton 经过实测后放弃，最终做法是在现有代码里自绘控件。原因和做法记录如下，避免以后重复走这条路。

**Krypton 实测（Lite 版 `Krypton.Toolkit` 105.26.7.201，.NET Framework 4.8）：**

| 方面 | 实测结果 |
|---|---|
| 包名 | 笔记原文的 `KryptonStandardToolkit` 在 NuGet 上不存在，实际包名是 `Krypton.Toolkit`（完整版）和 `Krypton.Toolkit.Lite`（精简版） |
| 体积 | Lite 版单个 DLL 11.5 MB；完整版还需 12 MB 的 `Krypton.Resources.dll`。原程序只有 190 KB |
| 依赖 | 需要 `System.Resources.Extensions` 4.0.0.0、`System.Memory` 4.0.1.1、`System.Buffers` 4.0.3.0、`System.Numerics.Vectors` 4.1.4.0、`System.Runtime.CompilerServices.Unsafe` 4.0.4.1 五个程序集，版本必须精确匹配，错一个就启动崩溃 |
| 内置主题 | 50 个里没有合适的；名字带 `DarkMode` 的实际是亮蓝底 |
| 渲染 | `MaterialDark` 下按钮没有可见边框，数字框的上下箭头碎成小点 |

**最终做法（分支 `ui-restyle`）：**

- 配色改为中性灰阶，分深色（默认）和浅色两套，顶栏可切换并记住选择。
- 控件保留原生类，只接管绘制：`ComboBox` 用 `DrawMode.OwnerDrawFixed`，键盘、无障碍和界面自动化行为不变。
- 回看滑块改为自绘的 `BenchUi.Seek`，对外接口与 `TrackBar` 一致（`Minimum` / `Maximum` / `Value` / `ValueChanged`），支持鼠标、键盘和滚轮。
- 主题切换按"角色"重刷颜色（`BenchUi.Roles`），不按颜色值猜测，避免继承来的背景色被漏掉。
- 程序仍是单个约 200 KB 的 exe，无任何新增依赖。

**未覆盖：** `SerialCapture.cs` 里的设备配置页按约束未改，仍是系统默认控件。要一并换风格，需要允许改动该文件中纯界面的部分。

## 2026-11-29 第二轮：排版选择器、实验记录与导出中心

- 「单列 / 双列」从下拉框改为自绘互斥选择器（`BenchUi.Segmented`），两个选项始终完整可见，自带键盘与无障碍支持；窗口时长下拉按最长项自动定宽。
- 新增实验记录：F8 先锁定发生时刻与最近真实样本参照（`BenchHistory.Mark` 单锁读取行号、秒数、间隔），再输入文字；写入 `<原始CSV>.notes.xml`，失败保留草稿、重试不改时刻；回看自动载入。
- 新增导出中心：五类导出项各自写明内容、范围、格式和可用原因；批量写入新文件夹（临时目录完成后一次发布），不覆盖、不留半包；曲线 PNG、时程 CSV、指标 TXT 引用同一画面快照。
- 品牌标识改为单色「阶跃信号 + 采样光标」，顶栏、空状态与 `workbench.ico` 共用同一几何定义。

## 可选方案（按改动量从小到大）

### 方案一：换 WinForms 控件库（已实测放弃，见上文）

- **Krypton Suite / Standard-Toolkit**：NuGet `KryptonStandardToolkit`，GitHub `Krypton-Suite/Standard-Toolkit`，BSD。覆盖按钮、下拉框、输入框、标签页、滚动条、菜单；自带 Office 2007～2019 / VS / M365 等多套主题。
- **DarkModeCs**：GitHub `CodingWithCalvin/CodingWithCalvin.DarkModeCs`，轻量，暗色模式 + 圆角扁平按钮，源文件可直接拷进项目编译。

### 方案二：皮肤引擎 / 控件合集（改动中等）

- **ReaLTaiizor**：GitHub `ThePirat000/ReaLTaiizor`，MIT。集成 20 多套风格（Material、Cyberpunk、Hope 等），每种都有配套按钮、表单、输入框。
- Bunifu UI 不是开源（收费），跳过。

### 方案三：迁移到现代 UI 框架（改动大，效果最好）

- **WPF + WPF-UI**：GitHub `lepoco/wpfui`，MIT，Fluent / Win11 风格，支持 .NET Framework 4.8。
- **WPF + MahApps.Metro**：GitHub `MahApps/MahApps.Metro`，老牌 Metro 风格。
- **Avalonia UI**：GitHub `AvaloniaUI/Avalonia`，MIT，跨平台，Fluent / Material 主题。
- **WinUI 3**：微软官方，部署重（需 Windows App SDK），与"解压即用"定位冲突，不推荐。

## 建议的执行路线（针对本项目）

1. 在 `BenchUi` 中加一层控件工厂，把默认 `Button` / `ComboBox` / `CheckBox` / `TrackBar` 替换为所选库的对应控件。入口集中在 `BenchUi.Btn`、`BenchUi.List`，改动范围可控。
2. 保留 `ScopeCanvas` 自绘曲线不动。
3. 优先替换 `Workbench.cs` 里的 `scrub`（TrackBar）和 `layout` / `window`（ComboBox）。
4. `build.ps1` 增加对应 `/r:` 引用；`package.ps1` 把 DLL 一起打包。"单 exe"变成"exe + 几个 dll"，用户体验基本不变。
5. 用 `build.ps1 -Test` 跑 `tests/` 下的现有测试（`BenchTests`、`PortTests`、`WavePhysicsTests`）确认功能未破坏；`tests/desktop_smoke.py` 做界面冒烟。

## 约束

- 目标环境是实验室 Windows 电脑，要求解压即用、无需管理员权限、无运行时依赖安装。
- 不要改动数据采集、计算、文件格式相关代码（`SerialCapture.cs`、`WavePhysics.cs`、`Data.cs`、`VendorImport.cs`、`VendorTdms.cs`）。
