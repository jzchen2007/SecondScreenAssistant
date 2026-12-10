# SecondScreenAssistant · 副屏助手

专为 **笔记本 + 外接显示器**（尤其是主屏全屏工作/游戏、副屏为竖屏或闲置）场景打造的 Windows 原生高性能副屏控制中心与媒体镶嵌工具。

基于 **.NET 8 + WPF** 原生硬件加速构建，支持 **PerMonitorV2** 跨 DPI 多屏定位与 **液态玻璃（Liquid Glass）** 暗色护眼界面。

---

## 核心特性

### 1. 液态玻璃视觉与多屏跨 DPI 自适应
- **液态玻璃（Liquid Glass）UI**：斜向半透明深色玻璃卡片、Fresnel 菲涅尔高光描边与顶部折射反光带，搭配内置 9:16 竖屏暗色流光背景图（`Assets/wallpaper.png`），独立阴影层保证文字锐利。
- **跨 DPI 精准定位**：启动自动识别并定位到竖屏副屏，支持在主/副屏之间跨 DPI（如 100% ↔ 150%）无溢出切换与一键铺满全屏。

### 2. 16:9 可折叠「窗口镶嵌媒体框」
- **拖入即嵌**：将任意视频播放器（PotPlayer、B站客户端、浏览器视频页等）直接拖入顶部 16:9 媒体框区域，松手后自动以 **16:9 无边框** 方式贴合嵌入，无需副屏全屏即可惬意追剧/看视频。
- **保留硬解与 HDR**：采用视觉贴合与无边框接管方案（而非容易黑屏的 `SetParent`），100% 保留播放器的硬件加速、高刷与 HDR 效果。
- **收起联动 & 全局媒体快捷键**：点击胶囊可平滑展开或收起 16:9 媒体框；胶囊栏内置 `⏮` `⏯` `⏭` 媒体快捷键，收起时也能直接切歌、暂停，并支持一键「无边框/还原边框」与「释放窗口」。

### 3. 不抢主屏焦点（`WS_EX_NOACTIVATE`）
- 主屏全屏打游戏、写代码或看电影时，点击副屏上的音量、亮度、静音、键鼠切档或专注按钮**不会打断主屏全屏状态或导致输入法失焦**。支持随时在顶部切换开关。

### 4. 脱离主屏状态栏的系统控制中心
- **音量与分应用混音**：主音量滑块 + 一键静音 + 输出设备一键切换（耳机 / 外放 / 显示器）+ 正在发声应用的独立音量滑块（每 ~6 秒自动同步活跃应用）。
- **鼠标滚轮微调**：悬停在任意音量或亮度滑块上，直接滚动鼠标滚轮即可 ±4% 精细调节。
- **双屏独立亮度**：支持笔记本内屏（WMI）与外接显示器（DDC/CI）亮度独立调节。
- **网络、电池与防休眠**：实时显示 Wi-Fi 名称、上传/下载网速、电池电量/充电状态，以及一键**防休眠**开关。

### 5. 独立「键鼠配置」栏（首批支持 ATK HUB）
- **原生 USB HID 直连**：基于 `HidSharp` 直连 CompX / ATK 2.4G 接收器与有线设备，无需后台常驻 ATK HUB 客户端。
- **板载配置一键切换**：支持在副屏直接切换 **板载 1 ~ 板载 4** 槽位（DPI 与侧键连点宏等硬件配置同步切换），并实时读取鼠标当前档位与电量状态。

### 6. 专注番茄钟模式 & 一键全屏
- **中心放大专注模式**：点击「开始专注」后，自动收起 16:9 媒体框并隐藏繁杂卡片，在屏幕正中心放大显示番茄钟倒计时与进度条，底部仅保留极简系统状态摘要。
- **一键全屏占用**：顶部支持 `全屏: 开/关` 切换，可一键铺满副屏完整分辨率（覆盖副屏任务栏）。

---

## 环境要求

- **操作系统**：Windows 10 / Windows 11 (x64)
- **运行环境**：[.NET 8.0 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/8.0)（若下载 Release 中的便携包，系统已安装 .NET 8 桌面运行时即可直接运行）

---

## 本地构建与运行

```powershell
# 克隆仓库
git clone https://github.com/jzchen2007/SecondScreenAssistant.git
cd SecondScreenAssistant

# Release 编译
dotnet build -c Release

# 运行
.\bin\Release\net8.0-windows\SecondScreenAssistant.exe
```

---

## 项目结构

```text
SecondScreenAssistant/
├── Assets/
│   └── wallpaper.png             # 内置 9:16 竖屏深色液态玻璃流光背景
├── Interop/
│   └── NativeMethods.cs          # Win32 / DWM / WinEventHook / DDC-CI / 媒体键互操作
├── Services/
│   ├── AtkMouseService.cs        # ATK / CompX USB HID 直连切档与电量查询服务
│   ├── AudioService.cs           # CoreAudio 主音量、输出设备切换、分应用混音
│   ├── BrightnessService.cs      # WMI 内屏亮度与 DDC/CI 外接屏亮度控制
│   ├── MonitorService.cs         # 多显示器枚举与竖屏副屏自动定位
│   ├── SystemMonitorService.cs   # CPU / 内存 / 网速 / Wi-Fi / 电池与防休眠
│   └── WindowDockService.cs      # 16:9 拖拽感应与外部窗口吸附接管引擎
├── App.xaml / App.xaml.cs        # 液态玻璃样式资源与启动/诊断入口
├── MainWindow.xaml / .cs         # 主界面、16:9 媒体框、键鼠配置与专注模式逻辑
├── app.manifest                  # PerMonitorV2 DPI 声明
└── SecondScreenAssistant.csproj
```

---

## License

[MIT License](LICENSE) © 2026 jzchen2007
