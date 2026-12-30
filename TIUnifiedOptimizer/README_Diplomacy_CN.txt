TI Unified Optimizer 2.1.0 — Diplomacy
=====================================
目标：减少 AI 外交日结的 Low 帧，保留现有 Fleet Value、Formation、AI Low-frame、
Invasion MC、Diagnostics 模块。只在 AI ManageAlliancesAndRivalries 候选阶段启用；
不会修改玩家正常外交、玩家陆军移动、存档或实际外交执行逻辑。

安装：退出游戏，将 TIUnifiedOptimizer 文件夹解压到游戏根目录，运行 BUILD_INSTALL.bat。
用本机游戏 DLL 编译后自动安装，旧 Mod 和报告保留至 TI_Mod_Backup。
UMM Ctrl+F10 → TI Unified Optimizer → Diplomacy。独立总开关，可逐项开关。

11 个选项（默认开启）：
1. Candidate policy index + legality reuse
   保持原顺序，按候选政策索引目标列表；仅在候选阶段复用合法性判定，
   真正执行前仍使用原版判定。不会缓存 AIAgreeChance 或改变随机数。
2. Discard unused alliance search
   原版 ScoreFormAlliance 存在一个 Sum 后 pop 的无用寻路统计，跳过该统计。
   可能减少原版可达性缓存的预热，但不直接改变外交评分。
3. Goal actor/target index
   对阵营 GoalType、Actor、Target 建立周期内索引；命中后仍检查 skipGoal、InProgress。
   原版会先对无关目标执行 ShouldDiscardGoal / GoalFulfilled，新模式不执行无关检查。
   这可能改变其他 Mod 中有副作用的目标检查，出现异常可单独关闭。
   增删目标时停止当前候选周期的缓存，不改变目标顺序。
4. Alliance strength reuse
   复用联盟防御陆军、核武、军事力量计算；候选阶段内有效。
5. Direct adjacency check
   将两处 AdjacentNations(false).Contains 替换为字典成员检查；仅在外交候选阶段生效。
6. Claim existence short-circuit
   复用宣称集合索引，找到第一个符合条件的地区后提前返回。
7. Path permission memoization
   仅在 AccessibleWarEnemy 发起的顶层自定义谓词搜索中缓存通行判断。
   纳入 Army、目标国、skipWarEnemies；海路递归保持额外约束；原版缓存失效时清理。
8. Path container reuse
   复用 CanGetTo 的两个地区 Queue 和两个地区 HashSet。每次调用独立租用，
   递归不共用正在使用的容器；结束/异常后清空归还；只在当前外交周期保留。
9. Detailed diplomacy timing
   记录 planner、ScoreRelationsChange、ScoreFormAlliance、FindGoals、
   AccessibleWarEnemy、CanGetTo 的调用数、累计耗时、最大耗时、>100ms 次数。
   父子函数耗时均为 inclusive，不应直接相加；递归路径也计入调用次数。
   关闭此开关可减少统计开销，优化仍有效。
10. Share army enterable regions
   同一 AI 决策阶段中，非异形巨兽的同国陆军冷缓存共享地区集合。
   原有帧缓存已热的陆军继续原版读取，不修改陆军原版字段；
   不向正常地图移动提供共享结果。
11. Candidate country-pair index
   在候选字典 KeyCollection 上建立有向国家对索引，原版字典新增时重建；
   保留原来的联盟/敌对解除合法性判定。

容错：关键方法逐一核验 IL 指纹、目标调用位置与数量。不兼容的组标记 INACTIVE，
不安装该组；其他组仍独立工作。不扫描其他 Mod 内容。
优化过程中可恢复的异常自动关闭对应开关并回退原版。作用域 finalizer 确保异常后清理。
实际外交提交前停用候选缓存。Mod 不强行中断 BFS，也不以超时替换真实结果；
没有引入可能改变外交行为的硬时间预算或跨天结果缓存。
注意：游戏脚本本身的异常不会被吞掉；不能保证第三方 Mod 在候选阶段修改状态时完全等价。

测试：
- 使用现有 Assembly-CSharp.dll 和模拟安装目录编译通过（Unity/UMM 为测试依赖）。
- 使用 ildasm 核验相关原始调用形状与 IL 指纹。未在真实 Unity 游戏运行时进行挂载/实战测试。
- 建议先保持原来 Fleet/Formation/AI Low-frame 设置不变；测试同一重卡顿存档。
- 先不打开全诊断，运行 2~3 个游戏日，点击 Export diplomacy statistics，
  提供 Mod 目录下 diplomacy_performance.txt 和 diplomacy_patch_status.txt。
- 若仍有 Low 帧，再短时间启动全诊断 Standard，提供报告。
  本次新增了外交链条专项诊断目标；对比时注意诊断探针本身会增加开销。

全诊断报告自动附带 diplomacy_start.txt / diplomacy_end.txt，两份累计快照相减即可获得采样区间的计数与累计耗时（max 是累计峰值，不可相减）。
