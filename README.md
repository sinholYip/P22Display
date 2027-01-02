# P22 Display v2.2.2

轻量、黑白灰极简风格的 **MSI MPG CORELIQUID P22** 水冷圆形屏幕自定义控制工具，支持 **6 套表盘布局、自定义字号与排版、背景裁剪与倍速控制、WASAPI 实时音频频谱、SMTC 音乐播放联动（黑胶唱片 / 模糊封面 / 专辑图铺满）以及息屏/锁屏/全屏/夜间场景联动**。

> A lightweight, zero-dependency monochrome custom LCD controller for **MSI MPG CORELIQUID P22** (`VID_0DB0&PID_037F`) on the 540×540 circular IPS display — featuring multi-dial layouts, native MP4/GIF zoom/pan/speed playback, WASAPI audio spectrum visualizer, SMTC vinyl/album-cover music mode, and scene automation.

![P22 Display GUI](gui_preview.png)

## ✨ 主要特性 / Features

- **6 套表盘布局 + 自定义排版**：
  - 支持「**经典监控**」「**精简时钟**」「**四宫格监控**（CPU/GPU 温度 + 负载 + 内存占用）」「**双仪表盘**（240° 发光弧形表）」「**极简纯背景**」「**黑胶音乐**」6 套风格一键切换。
  - 支持自定义时间与数据字号缩放（60%~150%）以及垂直位置偏移（-80px~+80px）。
- **音乐播放联动（SMTC 原生零依赖）**：
  - 兼容网易云音乐、QQ 音乐、Spotify、酷狗、Apple Music 等桌面音乐客户端（自动过滤 Chrome / Edge 等浏览器，刷网页视频不误触），播放音乐时自动切入音乐模式，暂停指定秒数后自动切回监控表盘。
  - 提供 3 种音乐视觉风格：**经典旋转黑胶唱片**（带同心沟槽与唱针）、**模糊封面卡片**、**专辑图铺满**（540×540 高清铺满 + 底部柔和暗角渐变压底），并支持外圈实时播放进度弧线。
- **动态背景增强 + WASAPI 实时音频频谱**：
  - 支持 JPG / PNG / GIF / **MP4 / AVI / MOV / WMV / MKV**（原生 Windows Media Foundation 解码，**零 FFmpeg 依赖**）。
  - 支持缩放（100%~250%）、X/Y 偏移裁剪（可直接在左侧圆形预览图上**滚轮缩放 + 左键拖拽**）、播放倍速（0.5x~2.0x）与帧率调节（10~24 FPS）。
  - 内置原生 **WASAPI Loopback** 实时音频频谱分析（3 种风格：**外圈放射频谱** / **底部跳动柱状** / **低音光环律动** + 灵敏度与颜色调节，关闭时零后台占用）。
- **智能场景联动与自动调光**：
  - **息屏 / 锁屏联动**：可选自动黑屏保护屏幕或切换指定方案。
  - **自由拖拽优先级**：支持左右拖拽「**音乐背景 / 游戏背景**」互换显示优先级（「默认背景」固定锁定在最底层兜底；例如将游戏背景拖至第 1 位，打游戏时后台听歌不会挡住温度监控）。
  - **游戏 / 应用全屏联动**：支持全屏时临时切换指定方案；启动游戏时自动显示**游戏封面图 / 256px 高清游戏图标柔和模糊背景**（仅启动时生成一次，上方时钟与温度数据完全不变，退出游戏恢复默认背景）。
  - **定时 / 夜间自动降亮度**：设定夜间时段与目标亮度，自动降低夜间光污染且不覆盖白天设置。
- **低延迟精准传感 & 极致轻量化**：
  - NVIDIA 独显直连 `nvml.dll` 读取温度与 GPU 占用，CPU 温度通过 `HWiNFO64.dll` 读取，CPU 负载与内存占用通过 Win32 原生 API 读取。
  - 静态画面脏帧检测跳过冗余重绘与 JPEG 编码，仅每 `1.0s` 复发缓存 USB 帧维持硬件看门狗在线；禁用 Win11 EcoQoS 后台节流。
- **方案库 & 纯 C# 单文件安装向导**：
  - 底部缩略图方案库打包完整表盘/排版/背景/频谱配置一键切换，默认配置高权限开机静默自启计划任务，附带纯 C# 编译的 `P22Display_Setup.exe` 与 `Uninstall.exe`。
  - Windows 登录后立即触发静默启动。水冷屏先显示表盘，温度在传感器就绪前显示为 `--°C`。可在 `p22_status.log` 中查看首帧发送和传感器初始化的耗时，均从主窗体开始初始化时计时。
- **Windows 11 Fluent 界面优化（v2.2.2）**：
  - 支持窗口宽度自适应拖拽调节（`948–1128 px`，默认 `996 px`，右下角缩放手柄与右边缘拖拽），各卡片控件、滑块、双列偏移项、开关网格与配色按钮等比流畅重排。
  - 统一 WinUI 3 字号阶梯（×1.08）、原生 `46×32` 标题栏窗口按钮、分段选择器悬浮阴影与底部强调条、中性系统强调色下的主按钮清晰描边，并提供 `--preview-width` 预览参数。

![Setup Wizard](installer/setup_preview.png)

## 🧩 硬件协议说明 / Protocol Overview

- **设备**：`USB\VID_0DB0&PID_037F`（Windows 原生 `winusb.inf`，GUID `{88bae032-5a81-49f0-bc3d-a4ff138216d6}`）
- **端点**：Bulk OUT `0x02` / Bulk IN `0x81`
- **帧格式**：`40 字节帧头 + 540×540 JPEG`
  - `0..1`: `0x5A 0xA5` 帧头魔数
  - `2..5`: JPEG 长度（大端 32 位）
  - `6..7`: 长度字段的 Modbus CRC-16
  - `8`: 亮度（`0..100`）
  - `9`: 旋转标志（`0`）
  - `10`: 休眠模式（`0` 黑屏 / `1` 开机动画）
  - `11..39`: 保留零字节
- 仅向屏幕显存 RAM 推送图像帧，不触碰水泵/风扇调速，不写入硬件 Flash。

## 🛠️ 编译与打包 / Build & Package

无需安装 Visual Studio 或 Windows SDK，仅需 Windows 10/11 自带的 **.NET Framework 4.x (`csc.exe`)** 与系统内置 `WinMetadata`。

### 1. 准备 `HWiNFO64.dll`（用于 CPU 温度读取）

出于第三方版权合规考虑，本仓库不包含 `HWiNFO64.dll`。请从官方 `MSI EZ Display P22` 安装目录（通常为 `C:\Program Files (x86)\MSI_EZ_Display_P22\HWiNFO64.dll`）复制 `HWiNFO64.dll` 到项目根目录（打包脚本也会自动检查已安装目录）。

### 2. 编译主程序

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

将在项目根目录生成 `P22Display.exe`。

### 3. 打包单文件安装程序 (`Setup.exe`)

```powershell
powershell -ExecutionPolicy Bypass -File .\installer\pack_setup.ps1
```

将在 `dist\P22Display_Setup.exe` 生成独立单文件安装程序（支持 `/S` 静默安装与 `/D="路径"` 自定义目录）。

## 📁 目录结构

```text
├── src/
│   ├── AssemblyInfo.cs          # 程序集版本信息
│   ├── Program.cs               # 入口、单实例控制、预览图生成器
│   ├── ConfigAndPresets.cs      # INI 配置与方案库管理
│   ├── SensorReader.cs          # NVML / HWiNFO64 / CPU & 内存占用传感读取
│   ├── P22UsbClient.cs          # WinUSB 协议通讯与零开销心跳缓存
│   ├── VideoBackgroundPlayer.cs # Windows Media Foundation 倍速视频解码
│   ├── AudioSpectrum.cs         # WASAPI Loopback 实时 FFT 音频频谱分析
│   ├── MediaMonitor.cs          # Windows SMTC 全局媒体与专辑封面监控
│   ├── AutomationEngine.cs      # 息屏/锁屏/全屏检测与夜间调光
│   ├── FrameRenderer.cs         # 540×540 多表盘、黑胶音乐与频谱渲染引擎
│   ├── UiControls.cs            # 自绘黑白灰控件与交互式圆形预览控件
│   └── MainForm.cs              # 四分页控制面板、托盘、后台推帧与计划任务
├── app.manifest                 # 管理员权限清单
├── app.ico                      # 多分辨率黑白极简应用图标
├── build.ps1                    # 一键编译脚本
├── gui_preview.png              # 控制面板预览图
└── installer/
    ├── Setup.cs                 # 单文件安装向导源码
    ├── Uninstall.cs             # 独立卸载程序源码
    ├── pack_setup.ps1           # 一键打包脚本
    └── setup_preview.png        # 安装向导预览图
```

## ⚠️ 免责声明 / Disclaimer

本项目为社区爱好者逆向开发的非官方工具，与 MSI（微星）无官方关联。使用前请先退出官方 `MSI EZ Display P22` 以避免 USB 句柄冲突。

## 📄 License

[MIT License](LICENSE)
