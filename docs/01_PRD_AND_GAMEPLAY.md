# 01 — 产品需求与玩法交互设计 (PRD & Gameplay Specification)

> **状态**: 活跃规范（截至 **`v0.3.0+`**：模式一「执政官模式」与模式二「多阵营独立基地模式」均已正式实装交付，支持 Steam 原版 & `TABModLoader` 双运行时、自定义 `.zxmap`、联合扩展科技树与原生同步一键上塔）

---

## 1. 项目愿景与核心目标

为《亿万僵尸》（They Are Billions）打造原汁原味、零服务器门槛的 **2~3 人 Steam P2P 合作联机 Mod**：
- **无需公网 IP 或自建专用服务器**：依托 Steamworks P2P（`SteamMatchmaking` Lobby + `SteamNetworking`）、IPv4/IPv6 UDP 直连自动升级（`DirectFastPath`）与局域网/直连 TCP 通道（`LanTcpUpgradeManager`），支持好友直接创建房间、邀请加入，并提供本机 TCP Loopback（`127.0.0.1:27099`）用于无双账号测试。
- **双模式架构（均已正式交付）**：
  1. **模式一：执政官模式（Archon Mode / 共控一族）** —— 2~3 名玩家共同执掌同一个人类帝国殖民地，分工负责运营建造、多线清图、暴兵与尸潮防守。
  2. **模式二：独立基地模式（Multi-Faction / Independent Bases Mode）** —— 自 `v0.2.0` 起实装（并在 `v0.2.1 ~ v0.3.0+` 持续深化）：每名玩家拥有独立出生基地、独立五资源与人口/电力账本、独立市长抽签（配额按全图人数动态划分）及奇观众筹/跨阵营资源援助，协同抵御终极尸潮。

---

## 2. 模式一：执政官模式（Archon Mode）交互设计

在执政官模式下，游戏底层仍然只有 1 个人类阵营（`ZXTeamType.Player`），但允许 2~3 名玩家以**完全独立的视角与交互上下文**同时操作。

### 2.1 玩家身份与色彩标识
房间内支持最多 3 名玩家，固定分配高辨识度主题色（见 `AllyOverlayRenderer.GetPlayerColor`）：
- **Player 1 (Host / 房主)**：皇家蓝（`Color.DodgerBlue` / `#1E90FF`）
- **Player 2 (Client 1)**：翡翠绿（`Color.SpringGreen` / `#00FF7F`）
- **Player 3 (Client 2)**：琥珀橙（`Color.Orange` / `#FFA500`）

### 2.2 本地独立状态 vs 全局共享状态

| 维度 | 状态归属 | 交互表现说明 | 实现状态 |
| :--- | :--- | :--- | :-: |
| **摄像机视野 (Camera)** | **本地独立** | 每名玩家自由平移、缩放各自的屏幕，互不拉扯视角。 | ✅ |
| **单位/建筑框选 (Selection)** | **本地独立** | 各自下方属性栏与右下方命令面板显示自己选中的对象，绝不互相顶掉。 | ✅ |
| **编队快捷键 (1~8)** | **本地独立** | 每名玩家的编队保存在各自客户端本地；`v0.1.7` 起局内 `Auto-resync` 重载快照前会按实体 ID 备份并在载入后还原各自本地 `1~8` 编队并刷新左下角 HUD 槽位。 | ✅ |
| **建筑建造预览 (Build Ghost)** | **本地独立** | 拉电塔/木墙网格预览时不影响队友；左键确认落地瞬间再全局同步生成；确认后显示本地半透明待建幽灵框与资源预扣。 | ✅ |
| **资源与电力/食物池** | **全局共享** | 金/木/石/铁/油、电力、食物、工人全员共享，实时统一扣减。 | ✅ |
| **单位与建筑控制权** | **全局共享** | 任何人都可以选中并下达移动/攻击/技能指令，按统一 `TargetSimTick` 顺序执行；`async_align` 下按最后下令者维护短时控制权租约。 | ✅ |
| **战争迷雾 (Fog of War)** | **全局共享** | 共享全部人类建筑与单位的视野层。 | ✅ |

### 2.3 时间控制（原版暂停键、倍速与 3 秒倒计时）
《亿万僵尸》重度依赖“暂停建房、暂停拉兵”，联机下的暂停体验要求如下：
1. **暂停触发与横幅提示**：
   - 任意玩家按下游戏当前设置的暂停快捷键（通过 `GameBridge.IsKeyBoundToCommand` 读取玩家当前 `ZXKeyboardCommand.Pause` 绑定，兼容 `Standard`、`CameraWASD` 与 `Custom` 自定义键位，不再硬编码空格）或点击右上角暂停按钮时，发送 `NetCommandType.SetPaused` 至 `CoopSessionManager` 同步至全员；客机按下时立即显示 `"Pause requested..."` 本地横幅反馈。
   - 屏幕顶部中央显示横幅提示：`Player <ID> Paused Game`（使用 `durationMs=0` 确保冻结帧下文字立即 100% 不透明显示）。
   - 请求恢复运行时，先在屏幕顶居中显示 **`Resume in 3... 2... 1...`** 悬浮倒计时框（支持右上角 `ResumeCountdownToggleButton` 切换开/关恢复倒计时），倒计时结束由 Host 统一发出 `SetPaused(false)` 在同 Tick 恢复世界模拟。
2. **暂停期间的实时微操**：
   - 暂停期间（`PausedBySession == true`）游戏逻辑帧 `SimTick` 与 `GameTime` **严格冻结**，但主渲染帧与网络心跳照常运行。
   - 玩家在暂停期间的放置建筑、移动/攻击/取消、兵营排队等操作，会**即时广播并执行渲染**（不等待解冻），与单机暂停微操体验一致。
3. **游戏倍速切换**：
   - 支持 `+` / `-` 快捷键或指令同步调节游戏倍速（`SetGameSpeed`，0..20）。

### 2.4 市长选举（Mayor Selection）同步机制
当殖民地人口达到阈值（30 / 200 / 600 / 1200）触发市长选举弹窗（`ZXGame.#=zcITiOSD6YNmD()`）：
- 弹窗抽样前按 `(SyncedRandomSeed, mayorLevel)` 重设 `DXLevel.Current.Random`，保证全员同时弹出**完全一致**的两位候选市长（不再受弹窗墙钟延迟与当前 tick 差异影响）。
- 拦截市长应用（`MayorSyncPatch`），发送携带 `MayorId` 的 `NetCommandType.MayorVoteOrSelect`，各端按 ID 从 `ZXMayor.#=zoTuFkHI=` 查找应用且幂等去重；客机或房主任一方选定后，对端立即自动关闭尚未点选的弹窗，防止重复领取。
- 针对市长赠送的**额外单位**（如 2 名游侠）与**奖励建筑**（如电塔/惊吓塔），`NetCommand` 按 `EntityTypeName + NSlot` 槽位敏感匹配回放，并准确核销 `BonusEntityTemplates` 剩余次数。
- **进阶规划**：支持客机点选意向高亮（`"[玩家2 推荐]"`）+ 房主拍板模式。

### 2.5 盟友态势感知与协同操作（Co-op UX）
1. **小地图队友视野框**（✅ 已落地）：在右下角 `OMiniMap` 上除本地白框外，实时绘制每位队友代表色（2px 像素边框）的当前相机视野矩形框。
2. **地面队友光标、建造预览与告警控制**（✅ 已落地）：通过 20Hz Unreliable 通道广播本地鼠标世界坐标与视野范围，渲染队友地面标记、建筑预览/队列虚影与右上角 `AllyAlertToggleButton`（可一键静音队友防线受击红框告警）。
3. **小地图与地面信号打点（Tactical Ping）**（✅ 已落地）：支持发送 `PacketType.TacticalPing`，调用 `OMiniMap.#=zvr$ku1Q=` 播放雷达闪烁波纹动画。
4. **原生确定性一键上塔 / 撤兵（`TowerGarrisonManager`）**（✅ 已落地 `v0.3.0`）：选中步兵按 `F`（可通过 `TABCoopMod_Prefs.txt` 自定义热键与半径）按就近+在途预占分流进入空位防卫塔；多阵营模式下优先入驻己方塔，余兵可智能借用队友空位塔；按 `V` 或 `Alt+F` 支持从选中塔 / 鼠标悬停队友塔 / 半径内防卫塔**仅撤出本人所属士兵**（精确 slot ID + 归属双鉴权，不踢队友兵）。

---

## 3. 大厅、开局与热同步流程（Lobby & Session Flow）

### 3.1 主菜单入口与传统 RTS 等候房间
1. 在主菜单 `TMenuCategory.Main` 注入 **`CO-OP MULTIPLAYER`** 按钮，并随游戏生命周期挂载全局 Steam 邀请监听（`GameLobbyJoinRequested_t` 与 `+connect_lobby` 启动参数）。
2. 点击打开基于 `NativeUiToolkit` 与原版 `ZXWindow`/`ZXButtonSteam` 构建的传统 RTS 等候房间（`CoopLobbyWindow`），包含双态视图：
   - **入口视图（未加入房间）**：左侧提供 **创建 Steam 好友房间**（`SteamMatchmaking.CreateLobby`）与 **创建本地测试房间**（`127.0.0.1:27099`）；右侧通过非侵入式 `LobbyProbe`/`LobbyProbeAck` 自动探测本地已有主机并展示房主名、人数与阶段，探测就绪后方可 **加入本地房间**。
   - **等候房间视图（已连接）**：
     - 顶部状态栏实时展示当前玩家、角色、当前网络链路模式（`LAN TCP` / `Direct IPv6` / `Direct IPv4` / `Steam Relay` / `Local Loopback` 与多径激活状态）与实时 `RTT`；检测到两端 Mod 版本不一致或 `TABModLoader` 环境存在同步风险子模组（`ModLoaderSubModAuditor`）时弹窗拦截/以醒目提示标识风险。
     - 左侧展示 3 个彩色席位（`P1` 蓝、`P2` 绿、`P3` 橙）与 `★ 房主` / `✓ 已准备` / `○ 未准备` 状态徽章（支持最小空闲槽位复用与 **`LobbySeatSwapRequest` 席位顺序交换**，以及按“原版 + `TABModLoader`”双端审计红绿灯状态展示）；本地测试模式下额外提供可视化 **网络波动模拟（Chaos）** 面板，支持开关与预设切换。
     - 右侧客机切换 **进入准备状态 / 取消准备**（支持中途加入断线重连），房主可切换 **合作模式（执政官 / 独立基地）** 与 **三档生存平衡预设**（`Co-op Balanced` / `BalancedPlus` / `Vanilla`）；**至少 1 名客机入房且全员已准备** 后，房主方可选择 **从存档加载...**、**新建生存游戏...**、**自定义地图...** 或 **随机联机预设图（`CustomLevel.TABLevel`）**（直接复用单人模式原生界面，取消菜单会自动重开等候大厅）。
3. **动态随机换图、胜负同步、断线浮窗与退局回大厅**：非固定测试模式下每次建房或新开局都会生成动态随机 `SyncSeed` 下发同步；局内若发生对端失联则弹出原生非阻断提示框（`DisconnectNoticeOverlay`，支持暂停等待/存盘退出/继续单玩）；局内战败/胜利通过 `LevelEnded` 同步弹出结算界面，退回主菜单时保留双端网络连接、重置时钟与客机准备状态并清理等待光标，自动回到等候房间。

### 3.2 零地图生成差异的“内存存档流直传”开局流程
1. **房主导出快照**：房主进入关卡完成（`OnLevelLoadComplete`）后，在浅调用栈顶层调用 `WriteSaveFile` 导出临时 `.zxsav` + `.zxcheck`（统一文件名 `coop_host_snapshot.zxsav/.zxcheck`），经直连通道（最大 `256 KB` 分片）或 Steam 通道（`48 KB` 分片）与 `SnapshotChunkRequest` 精准重传广播。
2. **客机热加载**：客机按分片索引乱序安全缓冲重组并落盘，通过 `PrepareForProgrammaticLoad()` 清理状态并推进淡入动画，调用 `LoadSaveFileAndEnter` 进入完全一致的关卡状态，随后发送 `SnapshotLoadedAck` 对齐基准 Tick（同步清空首次加入快照携带的房主旧 `1~8` 本地编队，避免互串）。

### 3.3 周期状态校验与分层热同步（L1 / L2 / L3 Auto-Resync）
- 每 60 逻辑帧（2 秒）计算 `StateHasher` v3 校验和（覆盖多阵营账本、奇观、扩展科技位掩码及指挥中心状态摘要，排除已死亡僵尸尸体虚增）并由客机上报房主比对。
- 在高频增量自愈与防失步上采用三层渐进收敛：
  - **L1 静默增量收敛**：通过 `PosDriftSync`、`FactionUnitPosSync (0x38)` + `ClientZombieKill (0x39)`、`HostBossFastSync (0x3B)` 与结构性 `ReservationChecksum` 分离（小额自动维修库存波动交 `AsyncEconAlign` 2 秒收敛），大幅减少整局打断；
  - **L2 手动重同步建议（`L2ManualResyncAdvisory`）**：对于远场野外离散差值等不影响玩家交火的场景提供非阻断提示，由房主按需触发；
  - **L3 强制 / 手动快传对齐（`ManualResyncRequest` / `DesyncDetectedAlert`）**：当发生无法增量自愈的结构硬分叉时由房主重传最新内存快照并在局内重同步前备份/还原各自本地 `1~8` 编队。

---

## 4. 模式二：独立基地模式（Multi-Faction Mode — ✅ 已实装交付）

自 `v0.2.0` 实装并在 `v0.2.1 ~ v0.3.0+` 全面打磨完善，支持 2~3 名玩家各自发展并协同防卫大地图（详见 [`14_MULTI_FACTION_MODE_DESIGN_AND_ROADMAP.md`](14_MULTI_FACTION_MODE_DESIGN_AND_ROADMAP.md)、[`25_COOP_TECH_MOBILITY_AND_AOE_BALANCE_DESIGN.md`](25_COOP_TECH_MOBILITY_AND_AOE_BALANCE_DESIGN.md) 与 [`27_MODLOADER_COMPAT_SUBMOD_AUDITOR_AND_NATIVE_GARRISON.md`](27_MODLOADER_COMPAT_SUBMOD_AUDITOR_AND_NATIVE_GARRISON.md)）：
1. **对称大地图与独立主堡**：2P `360×360` / 3P `416×416` 生存新局生成多处对称初始指挥中心与初始部队，并支持自由切分独立出生与经济区。
2. **多阵营账本、建筑上限与专属奇观众筹**：`FactionContextManager` + `FactionOwnershipTracker` 维护 3 玩家各自独立的金币/木/石/铁/油、电力/工人/食物、`MaxColony` 与仓库联动；市场自由交易（`TransferResource`）与全图奇观众筹（`WonderCrowdfundManager`，贡献/撤回）全部通过确定性 `NetCommand` 同步。
3. **市长同池共享与人数按比例缩放**：多阵营模式下各玩家各自独立抽取并应用市长，支持多阵营人口阈值按规模缩放；`100%/ceil(x/2)` 加成与资源/单位赠送归属精确记入对应玩家名下；某玩家基地沦陷后可进入 14 秒流亡指挥中心重整机制（或切换观战）。
4. **联机扩展科技树与战斗协同**：为多阵营 `Balanced` / `BalancedPlus` 与执政官 `BalancedPlus` 提供「电网机动（+15%/+30% 移速）」「抗酸涂层（-40% 毒液减伤）」「机械节油（机甲减半油耗）」与「电磁压制（震荡塔减速僵尸）」4 项定制联机科技；结合本地一键上塔 borrow 借防与多阵营作战单位自主对齐（`FactionUnitPosSync` + `ClientZombieKill`），完整闭环协作体验。
