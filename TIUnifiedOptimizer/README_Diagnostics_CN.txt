TI Sim Companion 0.2.0 — 完整诊断版
适用：Windows Terra Invicta，Unity Mod Manager + Harmony 2（沿用 0.1.0 的 Mod ID）。
这是诊断版，不负责改变游戏规则或优化计算。原 0.1.0 的可选“扩展舰队编队缓存”已从本版移除，避免干扰测量；独立的 TI Formation Optimizer 无需卸载，其设置不受影响。

【安装/升级】
1. 完全退出游戏。将整个 TISimCompanion 文件夹解压到 Terra Invicta 游戏根目录（有 TerraInvicta_Data 文件夹的位置）。
2. 双击 BUILD_INSTALL.bat。脚本使用游戏本机的 Unity、UMM、Harmony 库编译；成功后安装到 Mods\Enabled\TISimCompanion。
3. 若已安装旧版，脚本先编译，成功后才把旧目录（包括旧报告）整体移到游戏根目录 TI_Mod_Backup，避免两个版本同时加载。
4. 如果提示编译失败，请发 build.log 本身；旧安装不会在编译失败时被移动。勿将源码文件夹手动放入 Mods\Enabled。
5. 启动游戏，读取发生卡顿的存档，Ctrl+F10 展开 TI Sim Companion - Full Diagnostics。

【建议诊断流程】
- 先用 Baseline 60 秒（没有 Harmony 方法计时，作为低干扰对照），随后 Standard 180 秒。开始前暂停游戏，点击 Start diagnostic capture，关闭 UMM 菜单，恢复到平时卡顿时的游戏速度。
- 如果卡顿很快出现，默认捕获两次 >=1 秒的卡顿，再记录 5 秒并自动导出。也可 Stop and export，或等待选定时长。
- 如果 Standard 报告显示大量 unattributed_ms，而 Baseline/Standard 都有卡顿，再选 Deep 60–180 秒。Deep 覆盖更广，打补丁耗时及测量开销也更高。
- 如果卡顿频繁到游戏窗口无法操作，提前单独双击 RUN_EXTERNAL_WATCHDOG.bat（游戏必须已启动）。默认外部监视 300 秒，500ms 周期。在外部控制台按 Q 结束并导出；无需切回游戏。进程外查看器不会修改游戏。
- 也可以在 PowerShell 运行：
  .\EXTERNAL_WATCHDOG.ps1 -Seconds 600 -IntervalMs 500
  （可选 -Checkpoint：每 30 秒写一批外部监测数据；默认只在结束时写。为了研究磁盘 I/O，默认不用 -Checkpoint。）
- 独立诊断期间关闭其它正在运行的性能探针（Allocation Probe、各种 Trace 类不必卸载但不要同时录制）。保留平时的优化/存档/研究 Mod 状态；重复测量时保持同一设置、存档与速度。
- 不要在窗口保持打开的情况下跑测量，不建议在编队窗口/战斗中做战略卡顿对比，除非卡顿正发生在该场景。

【本次覆盖范围】
- 逐帧 UMM Update 间隔：均值、P50/P95/P99/P99.9/max、>=33/100/500/1000ms 次数、最慢 32 帧内的各方法。
- 每个观测方法的 inclusive/self 耗时、调用次数、最大单次耗时、异常数、主线程/worker 分开统计；Coroutine/Task 的 MoveNext 和部分闭包、原有 Harmony 回调、相关 Mod 的直调入口。
- 保留经旧版程序集确认的目标名称；额外按运行时名称查找存档/序列化、研究、舰队、轨道转移、AI、国家/阵营更新、UI、事件、空间站等方法。通过名称而不是固定 metadata token，兼容性更好，但并非全游戏所有调用。
- 进程 CPU 时间、主线程 OS CPU 时间、I/O 请求次数/传输字节数、working set、private bytes、页错误累计数。每约 250ms 独立采样，捕获时不持续写文件。
- GC 各代次数、Mono 已用/堆大小、可用时线程分配计数与 Unity ProfilerRecorder 原始标记。线程分配 API 需通过两次 64KiB 自校验，无效则记录不可用；不改变 GC 模式、不执行 GC.Collect、不强制使用 Unity profiler。
- 现有程序集、Harmony owner 和成功/失败的探针目标覆盖情况。有方法找不到或无法打补丁时继续；不修改存档、AI 决策、舰队状态、存档间隔，也不会吞掉原游戏异常。

【容错】
- 游戏主线程正常更新时，捕获数据在固定大小内存数组中，避免逐帧写磁盘或无限增长。
- 单个反射目标、计数器或方法探针出现异常时独立失败；继续其他采集。高频探针超过 4096 次后每 16 次采一次，报告标为 measured lower bounds，不放大原始样本。
- 独立后台线程从“armed”阶段就采样；主更新心跳超过 8 秒将只尝试写一次 HANG_watchdog.txt，记录最后观测到的主线程标记、心跳年龄、最近系统采样。即使游戏后来没有恢复，也可以找这份文件；如果有 .tmp，保留它一并发送。
- 停止先封存并导出，然后仅卸载本 Mod 的 Harmony 钩子。如果卸载失败，coverage.txt 会记录并建议重启。已打开的原本游戏回调不会被改变。
- Mono 整体 GC 暂停、OS 卡死、进程终止时，游戏内后台线程也可能无法运行。外部监视器独立于 Unity，可以继续拿到进程级计数；仍不能保证 OS 卡死/断电时采到数据。Windows 窗口挂起判断仅为辅助。
- 若点击 Start 后在“安装探针”阶段卡死（尚未 armed），看门狗还没有开始；可重启后先用 Baseline，并提前启动外部监视器。

【需要发给我的文件】
游戏 Mod 内：
<游戏根目录>\Mods\Enabled\TISimCompanion\reports\yyyyMMdd_HHmmss_fff\
整个目录压缩成 ZIP 发给我，最好不要只发 SUMMARY。包括：
 SUMMARY.txt — 总览、最慢窗口、主/worker 排名、UTC 对齐锚点
 frames.csv — 逐帧记录，含游戏日期近似值（若 API 可用）
 worst_frames.csv — 最慢 32 个窗口的主线程方法明细
 methods.csv — 主/worker 方法累计、覆盖、调用次数及分配
 calls.csv — >=20ms、>=1MiB 分配或异常调用的有界事件
 system.csv — 独立采样：CPU/I/O/内存、心跳、最后活动方法 ID
 unity_markers_slow_frames.csv — 慢帧附近 Unity 可用标记的原始值
 coverage.txt — 加载中的程序集、Harmony owner、失败/跳过目标、卸载结果
 HANG_watchdog.txt（若发生 >=8 秒主更新停顿）
 EXPORT_ERROR.txt（若导出中途失败，保留已有文件）

外部监视器：
解压出来的源码文件夹\external_reports\External_*.csv 和同名 .txt。
用 SUMMARY.txt 的 utc_anchor + elapsed_ms 与 external_reports 的 UTC 对齐。

【怎样解释】
- “unattributed_ms”不是 GPU 耗时，而是没有被已跟踪方法 self 时间覆盖的更新间隔；可能包括原生渲染、等待、未覆盖方法、GC、OS 调度等。
- 方法 self 只扣除同线程、被探针实际测到的嵌套方法；inclusive 重叠、worker 总时长可以超过墙钟时间。高频采样会低估累计值。
- I/O 计数是进程发出的读写请求和字节（可能包含缓存、设备等），不是物理硬盘 I/O。主线程 CPU vs I/O 增量可以帮助建立线索，而非单独证明根因。
- Unity marker 可能不可用或全 0，原始值没有强行转换为 GPU 时间。GC collection 次数不是 GC pause 时长。时间窗口以 UMM Update 间隔而非严格渲染帧为基准。
- 由于本机未获得当前版本的完整游戏程序集及 Unity 实际运行环境，已通过 C# 5 编译、真实 UMM/Harmony 引用检查、模拟帧/worker/看门狗与外部监视器测试；游戏内实际兼容性仍需你首次运行验证。

【卸载/回滚】
退出游戏。把 Mods\Enabled\TISimCompanion 移出 Mods（保留 reports），从 TI_Mod_Backup 中找到之前的版本目录，将其恢复为 Mods\Enabled\TISimCompanion。不要把备份目录留在 Mods\Enabled 下面。
