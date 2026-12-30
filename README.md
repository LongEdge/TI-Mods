# TI-Mods

Mods for **Terra Invicta / 地球不屈**.

## TI Unified Optimizer — v2.1.0

A modular performance optimization and diagnostic mod for Terra Invicta, built on Unity Mod Manager and Harmony.

[**Download v2.1.0 ZIP**](https://github.com/LongEdge/TI-Mods/raw/main/downloads/TI_Unified_Optimizer_2.1.0.zip) · [Source code](TIUnifiedOptimizer/) · [中文详细说明](TIUnifiedOptimizer/README_CN.txt)

### Features / 功能

- **Fleet Value** — scoped fleet combat-value calculations and reduced repetitive fleet management work. / 舰队战力计算优化。
- **Formation** — fleet formation calculation optimizations. / 舰队编队计算优化。
- **AI Low-frame** — scoped caching for repetitive AI calculations. / AI 低帧尖峰优化。
- **Diplomacy** — candidate indexing, relationship checks, alliance calculations, and scoped land-pathfinding optimizations. / 外交候选关系、目标索引与陆军寻路优化。
- **Diagnostics** — frame timing, targeted profiling and an external watchdog. / 专项性能诊断与外部看门狗。
- **Invasion MC** — optional gameplay-changing invasion MC adjustment, **disabled by default**. / 可选入侵 MC 调整，默认关闭，并非纯性能优化。

### Installation / 安装

1. Exit the game completely. / 完全退出游戏。
2. Extract the ZIP into the Terra Invicta game directory, with the `TIUnifiedOptimizer` folder directly inside it. / 将压缩包内的文件夹解压至游戏根目录。
3. Run `TIUnifiedOptimizer/BUILD_INSTALL.bat`. It compiles against your own locally installed game and Unity Mod Manager DLLs. / 运行脚本，调用本机游戏依赖进行编译。
4. Launch the game, press **Ctrl+F10**, and open **TI Unified Optimizer** in Unity Mod Manager. / 启动游戏并打开 Mod 设置。

The installer backs up existing versions of the integrated modules into `TI_Mod_Backup`; do not run both the old standalone modules and the unified mod simultaneously.

### Compatibility and testing / 兼容性与测试

This is an experimental mod developed against Terra Invicta 1.0.65 game assemblies. It has passed compilation, simulated installation and IL fingerprint checks, but the full 2.1.0 release has not been verified in a live Unity game session. No universal compatibility or performance improvement is guaranteed. Individual incompatible patches can become INACTIVE; disable modules if you encounter unexpected AI behavior. Back up your saves before testing.

本版本已通过编译、模拟安装与 IL 校验，尚未完成真实游戏内的全面验证。建议先备份存档，逐项开启或关闭优化，观察 AI 行为及 Low 帧。出现问题可在 Issues 附上脱敏后的诊断报告。

### Documentation / 详细说明

- [Overview / 总览](TIUnifiedOptimizer/README_CN.txt)
- [Fleet Value / 舰队战力](TIUnifiedOptimizer/README_Fleet_CN.txt)
- [Formation / 编队](TIUnifiedOptimizer/README_Formation_CN.txt)
- [Diplomacy / 外交](TIUnifiedOptimizer/README_Diplomacy_CN.txt)
- [Diagnostics / 诊断](TIUnifiedOptimizer/README_Diagnostics_CN.txt)
- [Invasion MC / 入侵 MC](TIUnifiedOptimizer/README_Invasion_CN.txt)

The repository contains mod source and installer files, not the game's proprietary assemblies or decompiled game source. No affiliation with the game's developers is implied.
