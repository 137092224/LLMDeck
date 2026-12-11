# LLMDeck

<div align="center">

**本地大模型部署控制台** — 一个面板，管住 llama.cpp / ollama / vLLM 三个引擎

English | [简体中文](#简体中文)

</div>

---

## English

LLMDeck is a lightweight Windows desktop control panel (WinForms, .NET Framework 4.8, single ~200 KB exe, **no runtime install needed**) for running and managing local LLM inference servers.

### Features

- **Three engines, one panel** — llama.cpp (`llama-server`), ollama, and vLLM. Pick an engine card and only that engine's settings show up.
- **One-click engine download** — detects your GPU and downloads the best ollama build (CPU ≈ 31 MB, Vulkan ≈ 43 MB, CUDA v12 ≈ 1.06 GB, CUDA v13 ≈ 0.70 GB). Only the files you actually need are pulled from the official zip (HTTP Range + central directory parsing), with resume support, mirror rotation, live speed and ETA.
- **One-click model pull** — streams ollama `/api/pull` progress; import local `.gguf` files as ollama models.
- **Real startup checks** — model file, engine exe, GPU library, port; a green ✓ when everything passes.
- **Multiple API keys** — each with a name and enable switch, auto-saved, passed to the server via `--api-key-file` (keys never appear on the command line or in logs).
- **Three run presets** — High / Balanced / Eco (internally `performance` / `standard` / `efficiency`), each with its own parameters and per-preset reset. Defaults are **VRAM-aware**: on small-VRAM cards the High preset offloads MoE experts to system RAM, while on >= 20 GB cards (RTX 3090/4090/5090) it keeps every expert on the GPU, enables dual concurrency and a larger context for maximum throughput.
- **Live metrics** — tok/s, uptime, GPU/memory usage (via WMI / `nvidia-smi`).
- **System tray** — minimize to tray, start/stop from the tray menu, auto-start on boot, dark/light theme, 100/125/150 % UI scaling.
- **Single instance** — starting a second copy just focuses the existing window.

### Requirements

- Windows 10 / 11 x64. The .NET Framework 4.8 runtime is built into Windows — nothing to install.
- An engine: llama.cpp binaries, ollama (can be downloaded from within the app), or a Python env with vLLM.
- A model (`.gguf` file / ollama tag / HuggingFace repo).

### Build from source

```bash
dotnet build -c Release          # any .NET SDK 8+ can cross-compile net48 WinForms
# output: bin/Release/net48/LLMDeck.exe
```

See [BUILD.md](BUILD.md) for the full development history and design notes (written in Chinese).

### License

[Apache License 2.0](LICENSE)

---

## 简体中文

LLMDeck 是一个轻量的 Windows 桌面控制面板（WinForms，.NET Framework 4.8，单个约 200 KB 的 exe，**不需要安装任何运行时**），用来运行和管理本地大模型推理服务。

### 功能

- **三个引擎，一个面板** — llama.cpp（`llama-server`）、ollama、vLLM。点哪张引擎卡片，就只显示哪个引擎的配置页。
- **引擎一键下载** — 自动检测显卡并下载最优的 ollama 构建（CPU ≈ 31 MB、Vulkan ≈ 43 MB、CUDA v12 ≈ 1.06 GB、CUDA v13 ≈ 0.70 GB）。只从官方 zip 里取你真正用得上的文件（解析中央目录 + HTTP Range），支持断点续传、多镜像轮换、实时速度和预计剩余时间。
- **模型一键拉取** — 流式显示 ollama `/api/pull` 进度；也可把本地 `.gguf` 导入成 ollama 模型。
- **一键检查** — 模型文件、引擎 exe、GPU 库、端口逐项检查，全部通过显示绿色 ✓。
- **多个 API 密钥** — 每个可命名、可单独启停，改动立即自动保存；通过 `--api-key-file` 传给服务端（密钥不进命令行、不进日志）。
- **三档运行预设** — 高 / 中 / 低，各存一份参数，"恢复默认"只针对当前档。默认值随显存自适应：小显存"高"档把 MoE 专家分流到内存，≥20GB 大显存（3090/4090/5090）则专家全放显卡 + 双并发 + 大上下文，开箱即用。
- **实时指标** — tok/s、运行时长、GPU / 内存占用（WMI / `nvidia-smi`）。
- **系统托盘** — 最小化到托盘、托盘启停、开机自启、深浅主题、100/125/150 % 界面缩放。
- **单实例保护** — 双开只会唤起已有窗口。

### 使用要求

- Windows 10 / 11 x64。.NET Framework 4.8 已内置于系统，无需额外安装。
- 一个引擎：llama.cpp 的二进制、ollama（可在程序里一键下载）或装好 vLLM 的 Python 环境。
- 一个模型（`.gguf` 文件 / ollama 标签 / HuggingFace 仓库）。

### 从源码构建

```bash
dotnet build -c Release          # .NET 8+ SDK 可以交叉编译 net48 WinForms
# 产物: bin/Release/net48/LLMDeck.exe
```

完整的开发历程和设计说明见 [BUILD.md](BUILD.md)（中文）。

### 许可证

[Apache License 2.0](LICENSE)
