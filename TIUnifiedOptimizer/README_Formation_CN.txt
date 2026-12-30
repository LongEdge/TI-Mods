TI Formation Optimizer 1.1.0 — Strategic scope / equivalent math optimization
适用：Windows Terra Invicta，Unity Mod Manager + Harmony 2。沿用 1.0.0 Mod ID。
已核对你提供的 Assembly-CSharp.dll 的 RelativeShipPositions_Units、GetShipFormationOffSet 和 AssignFormation 方法 token 与 IL SHA-256。程序仍然在启动时校验 IL，版本不符自动停用对应补丁。

【安装/升级】
1. 完全退出游戏。将 TIFORMATIONOPTIMIZER 文件夹解压在 Terra Invicta 根目录（有 TerraInvicta_Data 文件夹的位置）。
2. 双击 BUILD_INSTALL.bat。使用本机游戏的 Unity、Assembly-CSharp、UMM、Harmony 库编译。
3. 编译成功后，之前的 Mods\Enabled\TIFormationOptimizer 目录整体备份到游戏根目录 TI_Mod_Backup，再安装新版。旧 preset.txt、options.txt（存在时）会复制到新目录。旧版报告留在备份。
4. 启动游戏，Ctrl+F10 展开 TI Formation Optimizer。确认 Cache 和 Algorithm 都显示 READY。
5. 如果版本校验/补丁失败，UI 显示 INACTIVE，并记录日志。可以使用仍然成功的独立部分；若全都失败，游戏保持原版计算。
6. 推荐和 TI Sim Companion 0.2.0 一起使用。不要同时加载旧版 0.1.0 Sim Companion 的扩展编队桥接，它已被此版的战略循环作用域取代。

【模式】
Vanilla：仅统计，新增缓存和算法优化全部关闭（原版行为）。
Guarded：在单次战略编队 ForEach 内复用原版返回的完整字典，每次命中完整检查舰船顺序。
Balanced（默认推荐）：同一作用域，检查舰船列表引用、版本、长度、模板、编队参数和字典数量。首个结果还会验证字典覆盖所有舰船。
旧版 Fast (preset=3) 自动映射到 Balanced。本次不在不同编队循环或舰队之间复用，避免缓存污染。
两个算法选项默认开启，可独立关闭；Vanilla 模式下即使勾选也不加速。

【为什么变快】
旧版只在 MergeFleetOperation.ExecuteOperation 期间创建缓存。新版直接用经 hash 校验的 AssignFormation 战略层 ForEach 调用建立一次 ThreadStatic 会话。这可以覆盖合并、拆分、创建、重置等所有真正进入该战略循环的调用，玩家和 AI 一视同仁。
- 第一次查询照常运行游戏方法，随后相同参数才复用结果。
- 列表版本/模板/参数不一致、缓存未覆盖全部舰船、作用域之外、嵌套编队、非主线程等情况继续使用原版。嵌套会使外层缓存失效。
- 缓存随着单次 ForEach 结束而销毁，不跨帧、不同舰队或不同循环保存。
- 不跳过 SetFormationOffset、InitiateManuever 或其他游戏副作用。战斗层不启用新的复用缓存。

两个独立的等价算法优化只作用于 RelativeShipPositions_Units 中的确切 IL：
1. 位置搜索重复：原版尝试上限为 5000。如果第一次候选位置已被拒绝，且分量全都固定（clamp 或底向量精确为 0 并且除数为正、数值有限），其余 4999 次必然产生同一个候选。将本次搜索提前结束，仍保留原代码最终添加的坐标，包括原版在搜索耗尽时添加重叠位置的行为。会实际变化的坐标完全沿用 5000 次上限，不随意截断。
2. 将这个方法中经校验的 18 处 MinBy/MaxBy 替换为不创建每元素 Tuple 的一次遍历，保留原版 Double.CompareTo、并列时首项胜出、空集合语义。只有确切 List<Vector3d> 才走优化路径，其余集合回退原版。该优化也作用于战斗中的同一原版方法，但不改变返回位置。
3. 两个算法优化在独立补丁中完成。失败会回退原版位置计算；战略缓存仍可工作。切回 Vanilla 或禁用 Mod 后，执行原版查询和原版极值搜索。

【观察】
- Strategic scopes：完成的战略循环数量；请求、hits、original_calls 包括战略循环中实际发生的方法调用。
- first misses：每个新缓存首次计算（含缓存不存在时的后续计算）；guard misses：已有缓存未通过一致性检查。
- outside scope：经过战略查询入口但未进入有效会话，不代表错误。
- wrong size/list / incomplete map：不满足保护条件，回退原版。
- fixed searches / avoided attempts：确认不变且第一次被拒绝的候选搜索次数 / 省略的重复尝试数。
- allocation-free extrema：由无 per-element Tuple 版本完成的 MinBy/MaxBy 调用次数。
- Latest / Last slow：最近一次和最近一次 >=500ms 的战略循环计时；原版查询耗时单独记录。
- Export statistics：手动写 performance.txt，默认不在游戏运行中持续写盘。设置仅在手动修改时保存。

【验证与风险】
- 真实 DLL IL 哈希核对；使用真实 Assembly-CSharp.dll 及 UMM/Harmony 2.2 引用通过 C#5 编译。
- 使用真实游戏 EnumerableExtensions 及 Vector3d 比较空列表、并列值、NaN/Infinity、随机点集共303组；等价搜索门控测试通过。
- 使用模拟舰队测试缓存作用域、配置参数变更、其他舰队、嵌套、异常回退及 Vanilla 行为。
- 验证 Harmony 注入形状与真实 IL 的局部变量和 18 个匹配点；因缺真实 UnityEngine.CoreModule 等依赖，本机无法实际装载游戏完成 Harmony detour 实机测试。请在游戏内检查 READY。
- 缓存只在短小同步循环内使用，但其他 Mod 若在舰船可视化事件中改变未体现在列表版本中的任意舰船属性，仍可能造成缓存与原版多次计算的差异；若观察到行为异常，请切换 Vanilla 或暂时禁用 OPT。
- 本版不是全新编队算法，不修正原版重叠位置生成规则，不直接修改 AI 流程、存档或程序集。
- 首次查询仍然需要计算；不断变化的候选搜索仍保留原版上限，不能保证所有低帧消失。

【回滚】
退出游戏，把 Mods\Enabled\TIFormationOptimizer 移出 Mods，然后将 TI_Mod_Backup 中对应旧文件夹恢复到 Mods\Enabled\TIFormationOptimizer。保留所有报告。
