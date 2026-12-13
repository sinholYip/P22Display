# P22 Display

轻量、黑白灰极简风格的 **MSI MPG CORELIQUID P22** 水冷圆形屏幕自定义控制工具，让 **时间 / 日期 / CPU 温度 / GPU 温度** 真正同屏显示（替代官方软件单指标轮播的限制）。

> A lightweight, monochrome custom LCD controller for **MSI MPG CORELIQUID P22** (`VID_0DB0&PID_037F`) that renders **Time, Date, CPU Temp, and GPU Temp simultaneously** on the 540×540 circular IPS display, with native MP4/GIF/image backgrounds and preset management.

![P22 Display GUI](gui_preview.png)

## ✨ 主要特性 / Features

- **多指标同屏显示**：同时显示时间、日期/星期、CPU 整数温度、GPU 整数温度与随温度平滑变色（白 → 冰蓝 → 金黄 → 橙 → 红）的温控进度条。
- **低延迟精准传感**：NVIDIA 独显优先直连驱动自带的 `nvml.dll`（~0.05ms，避免误读核显），CPU 温度通过 `HWiNFO64.dll` 定向读取（如 `CPU (Tctl/Tdie)`）。
- **原生视频 / 动图背景**：支持 JPG / PNG / GIF / **MP4 / AVI / MOV / WMV / MKV** 动态背景，直接调用 Windows 原生 Media Foundation 解码，**零 FFmpeg 依赖**。
- **方案库一键切换**：底部横向缩略图方案库，将「字体 / 配色 / 亮度 / 旋转 / 背景图片或视频」打包成独立方案，支持一键切换与保存。
- **极致轻量化与稳定防黑屏**：
  - 静态画面无变化时自动跳过 GDI 重绘与 JPEG 编码，仅每 `1.0s` 复发内存缓存的 USB 帧包维持硬件看门狗在线（后台接近 0% CPU 占用、不黑屏）。
  - 独立后台推帧线程 + 禁用 Windows 11 后台 EcoQoS 节流，最小化到托盘后依然稳定刷新。
- **默认开机静默自启动**：通过高权限计划任务 `\MSI_P22_CustomDisplay` 延迟 3 秒静默启动至托盘（`--minimized`），无 UAC 弹窗。
- **自带单文件安装/卸载向导**：提供纯 C# 编译的极简风格 `P22Display_Setup.exe` 安装包与独立 `Uninstall.exe`，无需 Inno Setup / NSIS。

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

无需安装 Visual Studio，仅需 Windows 自带的 **.NET Framework 4.x (`csc.exe`)**。

### 1. 准备 `HWiNFO64.dll`（用于 CPU 温度读取）

出于第三方版权合规考虑，本仓库不包含 `HWiNFO64.dll`。请从官方 `MSI EZ Display P22` 安装目录（通常为 `C:\Program Files (x86)\MSI_EZ_Display_P22\HWiNFO64.dll`）复制 `HWiNFO64.dll` 到项目根目录。

> 注：未放置 `HWiNFO64.dll` 时程序仍可正常编译和运行，NVIDIA 显卡温度通过系统驱动 `nvml.dll` 照常显示。

### 2. 编译主程序

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

将在项目根目录生成 `P22Display.exe`。

### 3. 打包单文件安装程序 (`Setup.exe`)

确保根目录已有 `HWiNFO64.dll`，然后运行：

```powershell
powershell -ExecutionPolicy Bypass -File .\installer\pack_setup.ps1
```

将在 `dist\P22Display_Setup.exe` 生成独立单文件安装程序（支持 `/S` 静默安装与 `/D="路径"` 自定义目录）。

## 📁 目录结构

```text
├── P22Display.cs             # 主程序源码（WinUSB 通讯、传感读取、Media Foundation 渲染、黑白灰 UI）
├── app.manifest              # 管理员权限清单
├── app.ico                   # 多分辨率黑白极简应用图标
├── build.ps1                 # 一键编译脚本
├── gui_preview.png           # 控制面板预览图
└── installer/
    ├── Setup.cs              # 单文件安装向导源码（内嵌压缩包释放、快捷方式、卸载注册、计划任务）
    ├── Uninstall.cs          # 独立卸载程序源码
    ├── pack_setup.ps1        # 一键打包脚本
    └── setup_preview.png     # 安装向导预览图
```

## ⚠️ 免责声明 / Disclaimer

本项目为社区爱好者逆向开发的非官方工具，与 MSI（微星）无官方关联。使用前请先退出官方 `MSI EZ Display P22` 以避免 USB 句柄冲突。

## 📄 License

[MIT License](LICENSE)
