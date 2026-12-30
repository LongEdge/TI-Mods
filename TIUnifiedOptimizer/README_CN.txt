TI Unified Optimizer 2.1.0
=========================
整合 TI Fleet Value Approx 1.2.0、TI Formation Optimizer 1.1.0、TI Invasion MC Indulgence 1.0.0、TI Sim Companion 0.2.0，并增加 AI Low-frame 六项优化。
单一 UMM 条目、模块总开关、分页设置、独立统计。所有设置保存在 Mod 目录。游戏存档格式不变。

安装：
1. 完全退出游戏。
2. 将 TIUnifiedOptimizer 文件夹解压到游戏根目录。
3. 运行 BUILD_INSTALL.bat（根据游戏自身 DLL 编译，无需额外依赖）。
4. 编译成功后，自动备份 Mods\Enabled 中的这四个旧 Mod 和已有统一 Mod（如果存在）。
   原目录、旧统计、配置、诊断报告全部留在游戏根目录 TI_Mod_Backup。已存在的设置尝试迁移。
   如发现其他名称/位置的重复安装，请手动禁用，不能同时启用新旧版本。
5. 启动游戏，Ctrl+F10 展开 TI Unified Optimizer。

默认 Fleet Value、Formation、AI Low-frame、Diagnostics 开启。Diagnostics 默认只待机，需要手动开始。
Invasion MC 是玩法调整，不是性能优化，因此默认关闭；需要原来的 MC 豁免时自行开启。
所有子模块可以独立关停。原始 Fleet Value 的增量缓存、拆分、目标、重复重置、空记录、
快速列表校验、视觉合并分别可关停；Formation 仍保留 Vanilla/Guarded/Balanced 和数学优化设置。
旧模块说明详见各 README_*_CN.txt（其中原来的单独安装步骤和旧文件名已被本 README 替代）。

AI Low-frame 六项（默认开启；仅已知游戏 DLL，主线程、非玩家、非战斗的批次）：
1. Shipyard weight reuse（造船厂权重缓存）
   仅 GetOrderedShipyards 的加权随机抽样循环：缓存每个候选的权重，仍调用原随机抽样方法，
   保留随机数调用次数、原始选择顺序算法、后续优先调整及资源支付行为。
2. Goal fleet value reuse（目标结算船队价值）
   ResolveGoals 的检查阶段，限定进攻目标的 ShouldDiscardGoal 及其所用攻击战力计算中
   的舰队求和调用；不同舰队分别缓存，不缓存整个目标结果。开始完成/删除目标前停止缓存。
3. Colonization safety reuse（殖民安全性）
   同一检查阶段中，缓存相同参数的安全性结果及两个原版全局舰队实力 Sum。
   每个不同天体的独立检查仍执行；不修改殖民规则。
4. Survey fleet index（勘探舰队索引）
   检查阶段内第一次 FleetSurveyingPlanet 相关调用建立当前阵营正在勘探的天体集合，
   后续集合查询，索引失败回退原函数。
5. Nation common calculations（国家公共计算）
   一次 SetRawNationPayoffsByFaction 中，共用同国家研究收益和防空覆盖率。
   保留每个控制点的特殊权重、维护费和评分，不变更国家数据。
6. Diplomatic score reuse（外交评分）
   单次 ManageAlliancesAndRivalries 候选评分阶段，缓存相同国家对、关系变化类型、同阵营标志。
   首个关系修改执行前停止缓存，保留完整外交操作流程。

兼容性：
- 新模块逐个验证目标及关键依赖方法 IL 指纹、方法 token、名称和实际调用指令，不支持的版本会显示 INACTIVE；不同功能单独安装。
- 只替换已核对的调用点，不扫描其他 Mod。其他 Mod 若让原本只读计算具有副作用或在检查期间改变状态，
  缓存可能导致行为差别。各项应当针对真实游戏分别验证；异常则关闭相应开关。
- 不做跨帧拆分或并行修改模拟状态。异常沿原路径传播，批次 finalizer 恢复临时状态。
- 诊断新增 GetOrderedShipyards、IsSystemContested、IsSafeForColonization、进攻/殖民/勘探目标等，
  以及 MissionPhasePrep 子函数；默认仍是 Standard，非捕获时不安装诊断方法探针。
- 保留原外部看门狗：游戏假死时可运行 RUN_EXTERNAL_WATCHDOG.bat，输出独立的进程采样。
- 分别导出 fleet_performance.txt、formation_performance.txt、lowframe_performance.txt。
  lowframe_patch_status.txt 记录新优化安装状态，reports 目录保留诊断结果；MC 统计在面板。
- 目前新模块已按用户提供的 DLL 和反编译 IL 验证编译，真实 Unity/Harmony 运行仍需游戏中测试。

新增缓存模拟测试通过：权重复用、批次退出、舰队值、全局求和、殖民、勘探索引、国家复用、外交提交、嵌套、异常和玩家旁路；模拟游戏目录安装与旧Mod备份测试通过。

2.0.1 修复：不再因 Assembly-CSharp.dll 的整个文件哈希不同而拒绝全部新 AI 优化；仅验证各模块涉及的方法。调用点计数不符则该模块独立回滚。只修改挂载/校验逻辑，优化算法不变。


2.1.0 新增 Diplomacy 独立模块（默认开启）。具体开关、统计、适用范围与风险见 README_Diplomacy_CN.txt。
