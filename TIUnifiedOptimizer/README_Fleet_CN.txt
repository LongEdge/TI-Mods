TI Fleet Value Approx 1.2.0 — 舰队计算优化
适配用户提供的 Terra Invicta Assembly-CSharp.dll。不再验证整个 DLL 的 SHA256；逐个验证目标方法 IL 指纹，并独立检查注入调用点。
此版本覆盖安装之前的 TI Fleet Value Approx 1.0.0 / 1.1.0 / 1.1.1，保留原 OPT（TI Formation Optimizer 1.1.0）。
安装前退出游戏。将文件夹解压到游戏根目录，运行 BUILD_INSTALL.bat。
安装器自动备份已安装旧版本，并保留 config.txt；不会修改存档。

新增功能（默认启用、可单独在 Ctrl+F10 中关闭）：
1. AI split: incremental selected-ship sum
   SingleFleetOperation 中私有拆分候选舰船列表的反复求和，采用增量计算。
   保留原版选择流程、随机数调用及后续行动；首次、列表异常及每16次增量重算。
   不修改全局舰船战斗力接口。观察到校准误差 >5% 且绝对误差 >1 时自动暂停。
2. AI target evaluation: short-lived own fleet cache
   仅在 FactionGoal_Fleet.GetBestOperation 及两个已确认的目标筛选回调中，
   缓存本次决策舰队的战斗力。其他舰队、空间站和原版直接查询保持精确。
   舰队成员变化或每16次查询重新计算；校准误差 >5% 且绝对误差 >1 时自动暂停。
3. AI merge/removal: skip first redundant formation reset
   仅针对 AddShipsToFleet 和 RemoveShipsFromFleet 中连续 ResetFormation /
   TeleportAllToFormation 的第一处重置。后者本身会重置阵型，仍完整调用后者。
   不影响玩家、战斗状态、非默认阵型参数。其他 Mod 若依赖第一次重置的副作用，
   可能出现行为差异；遇到异常请单独关闭此选项并重启验证。

保留 1.0.0 的批量添加舰船战斗力缓存：默认32艘以上启用，每16艘定期校准。
所有优化仅限 AI 主线程指定调用点，不扫描其他 Mod、不分析其他 Mod 补丁。
启动时逐个验证目标方法名称、IL 指纹和目标调用点。若 IL 不匹配，界面显示具体方法名和实际/预期指纹前缀。每项新功能独立安装和回滚。
不会更改存档格式，也不会跨帧/跨 AI 决策持有缓存。原游戏异常仍传播。

近似说明：
单舰与舰队战斗力可能受其他 Mod 的动态修正影响。短时缓存和增量累计不是严格等价。
校准误差停用阈值只是已采样误差检测，不是所有时刻的误差上界。
清除 AI 失败进攻记录、拆分候选、进攻目标选择或阵型副作用均有潜在差异。
不修改整个阵营总战斗力缓存、不跨帧分批执行 AI、不重写阵型几何算法。

统计：
AI split calls / cache hits / ship queries avoided: 拆分求和调用、命中和估计免除单舰查询。
AI target exact / hits / ship queries avoided: 目标筛选精确查询、命中和估计免除单舰查询。
rebases / max delta % / stops: 校准次数、观察相对差异及自动暂停次数。
Redundant AI formation resets skipped: 跳过重复阵型重置次数。
READY: 本模块成功挂载；INACTIVE: 未安装；AUTO BYPASS: 误差触发自动暂停。
Retry AI decision caches: 重新启用被误差暂停的两项新功能。
Export statistics: 手动导出 performance.txt；建议关闭诊断的高频 Mod 回调探针再采集。

验证：真实游戏 DLL 编译，核对 IL 调用点，模拟测试覆盖缓存命中、增量、失效、
误差回退、玩家/战斗旁路和异常清理。尚未在实际游戏内验证收益或全部行为。
启动时还会写入一次 patch_status.txt，记录各模块安装状态。不会周期性写入。


=== 1.2.0 新增：更激进的批量优化（均默认开启，可独立关闭） ===

AI add: skip combat sums when failed-attack history empty
仅限 AI 非战斗批次。原 AddShipToFleet 的前后战斗力比较只用于清空失败进攻记录。
如果加入前记录为空（或 null），跳过前后两次战斗力求和；如果加入期间事件新建历史，
保留新增历史而非猜测原战斗力后清空。玩家成就判断不改动。
empty-history skips pre/post：跳过次数；estimated saved：估计省去的舰船价值查询数；
new history preserved：发生罕见的批中新增失败记录次数（存在轻微的 AI 行为差异）。
关闭此选项即可恢复 1.1.1 的近似缓存路径。跳过计算也会绕过该次计算的其他 Mod 回调。

AI add: constant-time membership check
使用 List<T> 的内部版本号验证同一列表、同一顺序或单次追加，避免对几百艘舰船每次逐一比较。
运行时先测试版本号的 Add 与下标赋值行为，不可用时自动回退到逐元素扫描。
列表变化异常会触发精确重算；不检查其他 Mod。直接反射改写列表内部数组不受支持。

AI bulk add: combine visual refreshes (experimental)
同一非战斗 AI 舰队加入至少8艘船时，仅推迟游戏自身的 SpaceObjectController.UpdateFleetComposition(ShipsAddedToFleet)。
每个控制器在批次末尾、传送编队前使用完整舰队刷新一次。仍然广播每一次原始 ShipsAddedToFleet 事件，
不拦截其他事件订阅者，不改变舰船归属、数量、最终编队或全局位置。其他 Mod 若依赖中间视觉状态，
或补丁修改该回调，可能出现短暂模型异常或重复补丁回调；此时单独关闭选项。
出现嵌套调用先刷新；异常时尝试补刷新，保留原异常；视觉刷新异常自动关闭此模块。
coalesced：合并掉的重复视觉刷新数；deferred/flushed：延迟及执行的次数。
校验四个游戏方法 IL 指纹，任一不匹配则不安装此模块。

首次测试建议保留原来的阈值32、校准16。游戏重新启动生效。
先不运行深度诊断，正常游戏遇到卡顿后导出 performance.txt，再运行 Standard 诊断。
如果舰船模型异常，优先关闭视觉合并；若 AI 行为异常关闭空历史跳过。
已针对给定游戏 DLL 编译并完成模拟测试；真实游戏的性能收益和 Mod 兼容性有待实测。
