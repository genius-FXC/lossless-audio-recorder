# Lossless Audio Recorder · 无损音频内录挂件

[![Platform](https://img.shields.io/badge/Platform-Windows%2010%20%2F%2011%20(x64)-0078D6?style=flat-square)](#系统要求)
[![Size](https://img.shields.io/badge/Binary-~62%20KB%20Native%20EXE-2ECC71?style=flat-square)](#快速开始)
[![Audio](https://img.shields.io/badge/Audio-WASAPI%20Loopback%20%7C%20Process%20Loopback-E5484D?style=flat-square)](#核心特性)
[![License](https://img.shields.io/badge/License-MIT-blue?style=flat-square)](LICENSE)

> **轻量级 Windows 原生无损内录小工具 / 系统托盘挂件** —— 无需安装虚拟声卡，仅约 62 KB 独立可执行文件，直接通过 Windows Core Audio（WASAPI）抓取电脑正在播放的原始数字音频流，支持**整机内录**与**单应用独立隔离内录**，无损输出 **FLAC 24-bit**、**WAV 32-bit Float** 或 **WAV 24-bit PCM**。
>
> *A lightweight (~62 KB), zero-driver native Windows system-tray audio recorder using WASAPI Loopback & Process Loopback to capture system or per-application playback losslessly into FLAC (24-bit) or WAV (32-bit Float / 24-bit PCM).*

---

## 核心特性

- **零驱动、纯数字无损链路**：直接调用 Windows 原生 WASAPI 接口读取音频引擎的数字 PCM 缓冲，完全不经过数模/模数转换（DAC → ADC），也无需安装 VB-Cable / Virtual Audio Cable 等虚拟声卡驱动。
- **双模式灵活采集**：
  - **整机全部声音（WASAPI Loopback）**：支持任选本机物理播放设备，严格跟随设备原生 Mix Format（采样率与声道数，绝不做二次重采样）；内置静音保活渲染流，曲间静音不丢帧、不卡顿。
  - **仅录制指定软件（WASAPI Process Loopback）**：自动扫描并高亮 `[正在发声]` 的进程，可精准单独录制某个音乐播放器、浏览器或游戏，彻底屏蔽微信消息音和系统通知音；且**不受 Windows 系统主音量滑块衰减影响**（即使把扬声器音量调低到 50%，录出的依然是 100% 原始数字电平）。
- **三种无损格式直出**：支持实时流式写入磁盘（无内存堆积，可长时间连续录制）：

| 输出格式 | 封装 / 位深 | 核心特点 | 适用场景 |
| :--- | :--- | :--- | :--- |
| **FLAC 24-bit**（默认推荐） | 无损压缩 · 24-bit PCM | 通过本机 FFmpeg 实时管道编码，保留完整 24-bit 动态范围，体积约为 WAV 的 40%–60%（无 FFmpeg 时自动无缝回退为 24-bit WAV） | 日常录歌、会议存档、兼顾无损与空间 |
| **WAV 32-bit Float** | 无压缩 · 32-bit IEEE Float | **零转换逐字节直出** WASAPI 音频引擎原始浮点样本流，保留超大动态余量 | 后期母带/混音处理、追求零运算原流 |
| **WAV 24-bit PCM** | 无压缩 · 24-bit 整型 PCM | 行业通用无损格式，兼容几乎所有播放器与音频编辑软件 | 跨平台剪辑、通用无损归档 |

- **常驻托盘 + 极简工作室风浮窗**：
  - 支持高 DPI 自适应缩放与「窗口置顶」；
  - 实时双声道对数刻度（dBFS）VU 电平表 + 峰值保持 + `CLIP` 削波指示；
  - 无损链路实时自检（显示当前采样率、位深、声道与主音量保真提示）；
  - 录完底部一键**定位文件**或**直接试听**。
- **全局快捷键**：窗口隐藏到系统托盘后依然可用：
  - `Ctrl + Shift + R`：一键开始 / 停止并保存录音
  - `Ctrl + Shift + P`：暂停 / 继续录音

---

## 系统要求

- **操作系统**：Windows 10 / Windows 11（64 位）
  - 整机内录：Windows 10 / 11 全版本均支持
  - 单应用独立内录（Process Loopback）：需要 **Windows 10 Build 20348+ 或 Windows 11**
- **运行依赖**：Windows 系统自带的 .NET Framework 4.x（开箱即用，无需额外安装）
- **可选依赖（用于 FLAC 实时压缩）**：系统 `PATH` 或 WinGet 目录中的 `ffmpeg.exe`（若未安装 FFmpeg，选 FLAC 时会自动回退为 24-bit 无损 WAV，不会丢失录音）。可通过 `winget install Gyan.FFmpeg` 一键安装。

---

## 快速开始

### 方式一：直接下载运行（推荐）

前往本仓库的 [**Releases 页面**](../../releases) 下载最新的 `LosslessRecorder.exe`，双击即可运行。

- 默认录音保存目录：`%USERPROFILE%\Music\LosslessRecordings`
- 点击窗口右上角 `×` 会最小化到右下角系统托盘，右键托盘图标可快速操作或完全退出。

### 方式二：从源码一键编译（无需 Visual Studio）

项目零第三方 NuGet 依赖，直接使用 Windows 内置的 `.NET Framework 4.x` 编译器（`csc.exe`）即可在 1 秒内完成编译：

```powershell
git clone https://github.com/genius-FXC/lossless-audio-recorder.git
cd lossless-audio-recorder
powershell -ExecutionPolicy Bypass -File build.ps1
.\LosslessRecorder.exe
```

---

## 关于「无损还原」的技术说明与最佳实践

1. **优先使用「仅录制指定软件」模式**
   Windows 的 `Process Loopback` 在主音量缩放前捕获目标进程树音频，因此既能隔离微信/系统通知音，又不受系统主音量滑块衰减影响。
2. **保持采样率一致以实现近乎逐比特还原**
   WASAPI 环回运行在共享模式（Shared Mode），会跟随输出设备在「Windows 声音属性 → 高级 → 默认格式」中设定的采样率（常见为 `48000 Hz` 或 `44100 Hz`）。如果你追求严格无重采样，请将该默认格式设为与音源一致，并关闭系统音频增强 / 空间音效。
3. **关于 WASAPI 独占模式 / ASIO**
   若播放器开启了 **WASAPI 独占模式** 或 **ASIO**，音频会绕过 Windows 音频引擎直达声卡硬件，所有无驱动的软件环回都无法捕获，此时请在播放器内切回共享模式输出（或使用虚拟声卡方案）。

---

## 端到端无损自检（Automated Verification）

内置 `--self-test` 命令行校验模式与 Python 频谱/逐比特校验脚本，可自动播放双声道低电平正弦基准音并依次验证整机 WAV 32-bit Float、单进程 FLAC 24-bit 及整机 WAV 24-bit PCM：

```powershell
$p = Start-Process -FilePath .\LosslessRecorder.exe -ArgumentList "--self-test", ".\selftest_output" -NoNewWindow -Wait -PassThru
python .\tests\verify_audio.py .\selftest_output
```

校验脚本会使用 `ffprobe` / `ffmpeg` 与 Goertzel 频谱分析自动核验：
- 容器格式、采样率、位深、声道数是否与硬件原生 Mix Format 一致；
- 左右声道捕获频率是否精确命中基准频率；
- FLAC 解码回 24-bit PCM 再重新编码后是否满足 **100% 逐比特一致（Bit-Exact）**。

---

## 项目结构

```text
lossless-audio-recorder/
├── build.ps1                    # 一键编译脚本（调用系统内置 csc.exe，生成 ~62 KB 独立 x64 EXE）
├── LICENSE                      # MIT 开源协议
├── README.md
├── src/
│   ├── Program.cs               # 程序入口、Per-Monitor DPI v2 感知、单实例互斥、CLI 自检入口
│   ├── WasapiNative.cs          # Windows Core Audio / WASAPI / Process Loopback 原生 COM 互操作定义
│   ├── AudioSessionHelper.cs    # 播放设备枚举、活跃音频会话（正在发声进程）识别、无损链路诊断
│   ├── AudioWriters.cs          # 流式 WAV（32-bit Float / 24-bit PCM）与实时 FFmpeg 管道 FLAC 编码器
│   ├── LoopbackRecorder.cs      # 核心采集引擎（整机环回 + 静音保活流 / 单进程环回 / 暂停 / 峰值计量）
│   ├── MainForm.cs              # 暗色工作室风浮窗、高 DPI 自适应排版、双声道 VU 电平表、系统托盘与热键
│   └── SelfTestRunner.cs        # 端到端基准音播放与双模式自动内录测试
└── tests/
    └── verify_audio.py          # 频谱精度、元数据及 FLAC <-> PCM24 逐比特一致性验证脚本
```

---

## 开源协议

本项目基于 [MIT License](LICENSE) 开源，欢迎 Fork、提 Issue 或 PR。
