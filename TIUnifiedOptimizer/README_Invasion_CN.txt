TI Invasion MC Indulgence 1.0.0 — 让外星入侵任务豁免任务控制(MC)闸门
适配 Terra Invicta 1.0.65（与提供的 Assembly-CSharp.dll 对应）。

【它解决什么】
外星人养了远超 MC 收入的舰队（你的存档：MC 用量 1411，年收入约 310），
通用 MC 额度恒为 0。入侵地球任务和理事运输任务没有"MC 豁免权"，于是
AIDailyFactionPlanner.UpdateShipyardQueues 里那道
"GrantMissionControlIndulgence || AI_AnyAvailabeGenericMissionControl"
下单闸门永远过不去——突击舰和理事运输舰一艘都造不出来，入侵计划长期停滞。
加金属没用，因为闸门是 MC，不是金属。

【原理】
游戏本身只给"建基地/建空间站"这类目标任务 MC 豁免权
（FactionGoal_BuildHab / FactionGoal_FoundHab 重写了 GrantMissionControlIndulgence）。
本 Mod 用 Harmony 在基类 TIFactionGoalState 的 GrantMissionControlIndulgence
getter 上挂 postfix：当任务是 FactionGoal_InvadeEarth（入侵地球）或
FactionGoal_TransportCouncilorsWithFleet（理事运输）时，把返回值改为 true。
这样它们就和建基地任务一样，绕过通用 MC 闸门，可以正常下单造舰。
其他任务（防御、攻击等）保持原样；建基地任务用的是自己被重写的 getter，不受影响。
不修改存档格式，不改动舰队数据，只改 AI 下单判定。

【安装】
1. 完全退出游戏。
2. 把本文件夹（TIInvasionMCIndulgence）解压到游戏根目录
   （即包含 TerraInvicta_Data 的那一层）。
3. 双击 BUILD_INSTALL.bat。它会用 Windows 自带的 .NET Framework C# 编译器
   现场编译 Indulgence.cs，并把生成的 DLL 装到 Mods\Enabled\TIInvasionMCIndulgence。
   也可手动指定游戏根目录：BUILD_INSTALL.bat "D:\路径\Terra Invicta"
4. 需要已安装 Unity Mod Manager 和 Harmony 2（游戏 Mods 框架）。
5. 启动游戏，Ctrl+F10 打开 UMM，展开 TI Invasion MC Indulgence，应显示 READY。

【验证生效】
UMM 面板里有计数器：
  InvadeEarth indulgence grants：入侵任务获得豁免的次数
  Transport indulgence grants：运输任务获得豁免的次数
读取你的存档后，让游戏跑一段时间（入侵任务存在时），这两个计数应大于 0。
随后外星船厂应开始下单陆军航母（AlienCouncilShipTemplate1）和理事运输舰，
入侵任务陆续获得 pendingFleets / assignedFleet。
若入侵任务存在但计数始终为 0，说明补丁没挂上 getter（可能游戏版本不符），
面板会显示 INACTIVE 及原因；把 build.log 发回即可排查。

【选项】
"Also exempt councilor transport goals"：默认开启，同时让理事运输任务豁免，
恢复向地球投送理事。若只想恢复突击舰登陆、不想恢复理事运输，可关掉。
设置保存在 config.txt。

【注意】
- 豁免只是让"造舰下单"通过 MC 闸门；入侵舰队是否真的飞往地球，还受
  ShouldWaitToInvade / GetAlienQuietness（外星人是否保持低调）影响。
  你的存档里人类已多次与外星交战，quietness 应已很低，通常会正常进攻。
- 外星阵营对 MC 超支本就没有惩罚，本 Mod 让其继续超编造舰，符合游戏既有行为。
- 启动时会校验属性形状，以及入侵/运输任务是否仍继承基类 getter；
  若未来版本给它们加了重写，补丁会拒绝生效并提示，而不是静默失效。

【卸载】
在 UMM 里禁用本 Mod，退出并重启游戏即可。或直接删除
Mods\Enabled\TIInvasionMCIndulgence 文件夹。无存档格式改动。
旧版本会被安装脚本备份到游戏根目录的 TI_Mod_Backup。