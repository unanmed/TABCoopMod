# 02 — 核心技术架构设计 (Technical Architecture Design)

> **状态**: 已实机验证定型（`v0.1.7` 基线：Gate A1/A2/B1/B2/C/D、Chaos 故障注入、生存新局平衡与异构算力压测全通过）

---

## 1. 架构选型总览：Deterministic Lockstep + Native Save-Stream Snapshot

《亿万僵尸》（TAB）在生存中后期同屏存在 **10,000 ~ 33,000+ 个实体**（如 `6666.zxsav` 含 33,555 实体）：
- **纯状态同步不可行**：全量实体状态广播带宽高达数 MB/s，远超 Steam P2P 转发能力。
- **纯指令帧同步痛点**：无法低成本支持开局随机地图同步与极偶发算力漂移自愈。

因此本项目采用 **“确定性指令帧同步为主 + 原生存档流快照秒传为辅”** 的混合架构：

```text
+-----------------------------------------------------------------------------------+
|                              TABCoopMod 运行时架构                                 |
+-----------------------------------------------------------------------------------+
|                                                                                   |
|  [无损注入层 Bootstrap]                                                            |
|   TheyAreBillions.exe.config -> ModAppDomainManager (AssemblyLoad)                |
|   -> <Module>..cctor -> GameBridge.InitializeAndValidate() -> Harmony 逐类容错加载  |
|   -> Patch_DXRender_VirtualDisplayFallback (无物理显示器 Direct3DEx 兼容)           |
|                                                                                   |
|  +-------------------------------+  +------------------------------------------+  |
|  | 确定性沙盒层 (Determinism)     |  | 指令拦截与无状态回放层 (Command Sync)     |  |
|  | - DXGame.IsIADeterministic=true| | - CommandInterceptorPatch (主入口+幽灵预扣)| |
|  | - DeterministicPathfindingPatch| | - PauseAndSpeedInputPatch (查询原版键位表)| |
|  | - DeterministicTaskPatch       | | - MayorSyncPatch (同池定种+按ID+自动关窗) | |
|  |   (InPhysicsStep + 步末1/256量化)| | - LevelEndSyncPatch (胜负结算权威同步)   | |
|  | - DXGuid / VisualVfx / Audio   | | - CommandExecutor (全 object+反射，不碰    | |
|  |   & DXRandom 多维隔离与线程边界 | |   CSelectable，槽位敏感+Shift状态模拟)    | |
|  +---------------+---------------+  +--------------------+---------------------+  |
|                  |                                        |                        |
|                  v                                        v                        |
|  +-----------------------------------------------------------------------------+  |
|  | 帧同步编排层 (CoopSessionManager & TurnInputTickGate & PauseSyncController)  |  |
|  | - 30Hz 固定步长 (33.33ms/tick)，TurnInputTickGate 门控 + 自适应延迟/反压流控 |  |
|  | - PausedBySession 冻结 SimTick，OnFrameTick 刷新暂停/弹窗微操 + 保活心跳     |  |
|  | - 浅栈快照分片 + 60-tick 均摊 StateHasher v3 + 控制权反向对齐 + 重同步保留编队|  |
|  +---------------------------------------+-------------------------------------+  |
|                                          |                                        |
|                                          v                                        |
|  +-----------------------------------------------------------------------------+  |
|  | 混合传输抽象层 (INetworkTransport & DirectFastPathManager)                    |  |
|  | - SteamP2PTransport: Steam Lobby 信令 + 3通道隔离 + 槽位复用 + 版本校验       |  |
|  | - DirectFastPath: 双栈 IPv4/IPv6 UDP 直连升级 (64-bit SACK) + 3s 无损回退     |  |
|  | - LocalTcpLoopbackTransport: 127.0.0.1:27099 (支持 ChaosTransport 故障注入)  |  |
|  +-----------------------------------------------------------------------------+  |
+-----------------------------------------------------------------------------------+
```

---

## 2. 无损注入与显示兼容（Bootstrap & Render Compat）

### 2.1 `.NET AppDomainManager` 引导（`ModAppDomainManager.cs`）
由于 `TheyAreBillions.exe` 内置 Eazfuscator 完整性与 `StackTrace.GetFrame(3)` 校验，Mod 保持主程序磁盘字节 100% 不变，仅通过 `TheyAreBillions.exe.config` 注入 `ModAppDomainManager`：
1. 在 `InitializeNewDomain` 初始化日志与全局异常监听，订阅 `AppDomain.CurrentDomain.AssemblyLoad`。
2. 当 `TheyAreBillions` 加载完成时，先执行 `RuntimeHelpers.RunModuleConstructor(loaded.ManifestModule.ModuleHandle)` 注册内置资源解密器（`DXVision` / `Steamworks.NET` / `DXPlatform_Desktop`）。
3. 调用 `ModEntry.Initialize()` → `GameBridge.InitializeAndValidate()`（启动自检必须 `0 missing`）→ 逐类 `PatchClassProcessor.Patch()` 包 `try/catch` 应用全部 Harmony 补丁（实机 `Classes OK=64, failed-tolerant=0`）。

### 2.2 虚拟显示器 `Direct3DEx` 回退（`Patch_DXRender_VirtualDisplayFallback`）
在无物理显示器的虚拟显示环境（如远程虚拟屏适配器报错 `D3DERR_NOTAVAILABLE`）下，对纯 C# 封装类 `DXPlatform_Desktop.DXRender_SlimDX` 的 9 个方法应用 IL Transpiler：当 `Direct3D.GetDeviceCaps` 失败时自动回退至 `SlimDX.Direct3D9.Direct3DEx`，并将 `Pool.Managed` 纹理替换为 `Pool.Default | Usage.Dynamic`（避开直接补丁 C++/CLI 混合程序集 `SlimDX.dll` 导致的 `InvalidProgramException`）。

---

## 3. 确定性沙盒层（Determinism Sandbox）

核心代码位于 `src/TABCoopMod/Determinism/`（`LockstepClock.cs`、`DeterministicTaskPatch.cs`、`DXRandomCtorPatch.cs`、`TickGate.cs`、`StateHasher.cs`）：

### 3.1 固定步长时钟与 `TurnInputTickGate`
- **开启确定性主循环**：`DXGame.IsIADeterministic = true`，阻止 `LoadPhysics`/`LoadPhysicsOld` 启动异步计时线程。
- **固定步长推进与异步流水线**：在 `UpdateGameLogic_Prefix` 中检查 `LockstepClock.TickGate.IsTickReady(nextTick)`。
  - 若 `PausedBySession == true` 或 `!CurrentGameSystem.Enabled` 或 `IsLevelEnded()`：通过 `HoldClocks(__instance)` 冻结 `GameTime` 与 `LastGameTimeIAUpdate`，**真正冻结 `SimTick`**。
  - 若运行中且 Gate 就绪：按固定步长 `FixedStepMs = 33.333333333333336` 推进；单 tick 正常步进允许主线程渲染与工作线程 `_TaskLogic` 异步重叠（`canOverlapAsync`，仅在 `maxTicksThisFrame == 1` 时开启，慢客机即使单 tick `>16ms` 仍保留 1-tick 异步重叠；多 tick 追帧转为同步多步并放宽预算至 `28ms`），并在物理步后、校验和计算前统一排空 `PostMethods` 队列。
  - 关卡加载完成及基线对齐时通过 `GameBridge.AlignSimulationClocks()` 将 `LastGameTimeIAUpdate` 与 `DXPhysicWorld.LastGameTimeUpdatePhysics`、`TimeBodyPosition`、`TimeLastBodyPosition` 同步对齐到 `GameTime`；`GameSetGameTimePatch` 放行 `DXGame.SetGameTime(0.0)` 重置（防止新开生存局继承上一局天数）。
- **窗口焦点、线程边界与帧模数隔离**：联机与测试模式下强制 `DXGame.Focused/Visible = true`；通过精确的 `LogicThreadId`（由 `_TaskLogic` 首帧捕获）区分仿真工作线程与主渲染线程，确保 `ShowBannerOutsideDet` 清除外层 `InDeterministicContext`；`FrameSceneModuleDeterminismPatch` 将 `DXGame.IsFrameSceneModule(n)` 改为按 `IAIterationInt % n` 判定。

### 3.2 同步寻路接管（`DeterministicPathfindingPatch`）
- **根因**：原版 `ZXGame.#=zB3Vhdin5PerfrubjO4AblAA=()`（`IsMultiplayer`）仅 6~8 字节 IL，会被 x64 RyuJIT 内联进 `CMovable.#=zUPt0E_k=`，导致 `ZXGameMultiplayerModePatch` 被绕过、寻路落入后台多线程 `FindPathConcurrent` 产生 A/B 二值轨迹分叉。
- **架构**：直接拦截引擎层 `DXVision.DXWorldGrid.FindPathConcurrent` 与 `FindPathConcurrentWithHighPriority`（位于 `DXVision.dll`，不会被内联），在当前逻辑线程同步调用 `DXWorldGrid.FindPath`（保留单位体型 `cellSize` 与空路径字段 `#=ziMavkfK9ZJji` 清空逻辑，规避原版多人分支的体型硬编码与递归栈溢出 Bug）。

### 3.3 仅在物理步进串行化并行任务（`DeterministicTaskPatch`）
- 反编译全部 `DXHelper_Task.For` 调用点确认：读档期（`DXLevel.LoadTable`）与场景渲染裁剪（`DXScene.UpdateObjects`）是只读/独立任务，**只有 `DXPhysicWorld.UpdateDefaultTime()` 内的两次循环影响模拟状态**。
- 因此 `DeterministicTaskPatch` 仅在 `LockstepClock.IsDeterministicModeActive && LockstepClock.InPhysicsStep` 为 `true` 时将 `DXHelper_Task.For` 转为单线程顺序执行，同时在 `SortEntitiesById` 中剔除 `null` 与 `DXPhysicBody.Handle == IntPtr.Zero` 的空句柄并按 ID 升序排列。大存档 `6666.zxsav`（33,555 实体）得以保持 **~7.8 秒**原生级加载速度。
- 在 `UpdatePhysics_Exit` 中接入 `QuantizePhysicsBodiesPostStep()`（`TABCOOP_PHYSICS_QUANT=256`，即 `1/256` 格量化写回刚体坐标与速度，同时保留移动体 `Last*` 供渲染插值），大幅消除密集碰撞下的微步漂移。

### 3.4 `DXGuid` 双轨分流与 `DXRandom` 多维定种
1. **`DXGuid.New()` 双轨分流**：
   - 仅当处于确定性逻辑/命令上下文（`IsLogicWorkerActive() || IsPhysicsThreadActive() || InDeterministicContext` 且非加载/音频/视效隔离期）时消耗同步 ID 计数器（`_syncedEntityIdCounter`，支持校准与 `SnapshotBegin` / `StateChecksumReport` 校验同步）；
   - 加载期、本地 UI/渲染特效及受本地视野门控的 `ZXMapEvent`（`.ctor`/`OnPoolNew`）与 `OMessageQueue`（`VisualVfxIsolationPatch`）一律分配高位 ID（`0x8000000000000000UL | localCounter`），`StateHasher` 自动忽略高位 ID。
2. **`DXRandom` 全域隔离与按实体行为随机流**：
   - `DXRandomCtorPatch` 拆分同步模拟线程与非模拟/渲染线程的种子计数器，防止主线程动画插队污染逻辑序列。
   - `ZXBehaviourRunRngScopePatch`（`DynamicMethod TABCoop_GetBehavOwnerEntityId`）将 `ZXBehaviour.Run()` 内的行为随机调用拦截到基于 `(SyncedRandomSeed, SimTick, Entity.ID, drawIdx)` 的无状态 SplitMix64 序列，消除单个游荡僵尸消耗共享 RNG 造成的级联漂移。
   - `LockstepClock` 对 `DXRandom.Global` 按上下文分流（`synced` / `aux` / `render`）；同步重置 `DXLevel.Random`、`SysColonists` 游标与列表、`BHFarmer` 农田选格随机，并隔离音频（`AudioRngIsolationPatch`）、纯视觉特效与告警（`VisualVfxIsolationPatch`）、帧时间冻结（`GameTimeIsolationPatch`）、视口精灵拉取（`CSpritePullIsolationPatch` / `CMovableSpriteProgressSyncPatch`）的污染；同时通过 `SetCameraVisualPassPatch` / `UpdateVisibleCellsVisualPassPatch` 全场景插值（含 `CShadow`、Z 深度与视觉 `GameTime` 余数，位置纠偏残差按 `VisualSnapExpireMs = 600.0`、`VisualSnapTauMs = 180.0` 指数衰减）与 `SmoothCameraPanPatch` 保障渲染帧间移动与平移平滑。

### 3.5 `StateHasher` v3（60-Tick 均摊与扩展域校验）
- `IncrementalEpochHasher` 按 `entity.ID % 60` 分摊计算，输出 `HardHash` 与 `FullHash`，并支持 `StateChecksumDetailRequest/Response` 快速局部比对。
- 排除裸 `DXVision.DXEntity`、`Raven`、高位 UI ID（`Bit 63`）以及已死亡僵尸（`isZombie && lifeValue <= 0`，消除尸体 6 秒淡出回池计时差导致的实体数误报）；补充 `CommandCenterStateHash`、结构性 `ReservationChecksum` 分离（小额在途自动维修波动交由 `AsyncEconAlign` 静默收敛）、Multi-Faction 账本/奇观摘要及 `CoopTechManager.ComputeHash()`。

---

## 4. 指令拦截、多阵营业务与双模式同步（`Patches/`, `Commands/`, `Sync/`）

### 4.1 指令拦截与增强（`Patches/`）
- **`CommandInterceptorPatch.cs`**：拦截建造（`Build`/`EntityBonusCreation`）、群体移动、`ZXCommand.#=zfmgzkuw=`（无条件抑制组命令后续冗余个体执行，根治 `A` 键攻击移动覆盖）、取消命令与队列槽位；带本地建造幽灵框、8 资源预扣与 0ms 音效；支持 `ExtractFromUnitHolderSlot`（携带目标兵 ID 与阵营双鉴权，配合 [`TowerGarrisonManager`](../src/TABCoopMod/Sync/TowerGarrisonManager.cs) 实现原生确定性一键上塔/撤兵）。
- **`PauseAndSpeedInputPatch.cs` / `MayorSyncPatch.cs` / `LevelEndSyncPatch.cs`**：分别接管动态键位查询后的暂停/倍速/上塔热键（兼容原版及 `TABHelper` 共存）、市长同池抽样与自动关窗/多阵营按人口比例分配（`100%/ceil(x/2)`）、胜负权威广播与退局清理。
- **多阵营、平衡与扩展科技补丁**：[`SurvivalBalancePatch.cs`](../src/TABCoopMod/Patches/SurvivalBalancePatch.cs)（`Balanced/BalancedPlus/Vanilla` 与流亡重整）、[`MultiBaseMapGenerator.cs`](../src/TABCoopMod/Sync/MultiBaseMapGenerator.cs)（多基地分叉生成与自定义地图适配）、[`FactionOwnershipPatches.cs`](../src/TABCoopMod/Patches/FactionOwnershipPatches.cs)（阵营归属与视野/告警隔离）、[`FactionEconomyAndWonderPatches.cs`](../src/TABCoopMod/Patches/FactionEconomyAndWonderPatches.cs)、[`EnergyGridMultiBasePatch.cs`](../src/TABCoopMod/Patches/EnergyGridMultiBasePatch.cs)、[`CoopTechPatches.cs`](../src/TABCoopMod/Patches/CoopTechPatches.cs)、[`WorldSpawnSchedulePatches.cs`](../src/TABCoopMod/Patches/WorldSpawnSchedulePatches.cs) 与 [`MultiWaveSwarmPatches.cs`](../src/TABCoopMod/Patches/MultiWaveSwarmPatches.cs)。

### 4.2 紧凑指令序列化、多阵营状态机与暂停微操
- [`NetCommand.cs`](../src/TABCoopMod/Commands/NetCommand.cs) 支持 `NetCommandType 0..19`（含多阵营转账、奇观众筹、实体/物理同步与定时刷怪事件指令），并默认开启 `UseCompactWireFormat = true`（位掩码 + ZigZag Varint + 增量 `ExecutorEntityIds`）削减网络包体积。
- `CommandExecutor` 全量使用 `object` + `GameBridge` 反射，**绝不读取或修改 `CSelectable`**；暂停期间由 `CoopSessionManager.OnFrameTick()` 在冻结拍即时执行微操并立即渲染上屏。

---

## 5. 双传输升级、快照流与分层纠偏（`Networking/`, `Sync/`）

1. **多传输加速架构**：`SteamP2PTransport`（3 通道隔离 + 版本/子模组门控）之上叠加 `DirectFastPathManager`（双栈 UDP 直连 + 64-bit SACK + 退避熔断回退）与 **`LanTcpUpgradeManager`**（`v0.2.21` 局域网/直连高吞吐 TCP 升级通道），并由 **`MultipathCmdSequencer`**（`v0.2.23`）对高频指令通道提供双路序偶保活、去重与乱序平滑重排序。
2. **浅栈快照流与本地编队保护**：`coop_host_snapshot.zxsav/.zxcheck` 支持高速分片广播与 `SnapshotChunkRequest` 缺片精准重传；屏障期内统一锁定 `InputEnabled = false`；局内重同步仅在 `_hasEnteredSyncedLevelInMatch` 门控下备份并在 `OnLevelLoadComplete` 还原本地 `1~8` 编队，初次加入则主动清零主包自带编队。
3. **平滑反压与 L1/L2/L3 分层自愈**：Host 结合直连 RTT 与 `ClientSimTick` 实施平滑反压；运行期采用 **L1（`PosDriftSync`、`FactionUnitPosSync 0x38`、`ClientZombieKill 0x39`、`HostBossFastSync 0x3B`、`ZombieMidpointSync 0x37`）→ L2（`L2ManualResyncAdvisory` 非阻断提示）→ L3（`Auto-resync` / `ManualResyncRequest`）** 三层机制在长局大地图与跨机异构 CPU 间保持零卡顿高同步率。

---

## 6. 协同 UX 与原生控件库（`UI/`）

- **[`NativeUiToolkit.cs`](../src/TABCoopMod/UI/NativeUiToolkit.cs) & [`CoopLobbyWindow.cs`](../src/TABCoopMod/UI/CoopLobbyWindow.cs)**：封装与游戏原版完全一致风格的面板、标签、列表与状态指示组件，实现传统 RTS 3 槽位等候大厅（模式切换、三档预设、席位交换、子模组红绿灯审计、Chaos 调试与链路/RTT 实时监控）以及复选菜单生命周期恢复；局内失联时展示 [`DisconnectNoticeOverlay.cs`](../src/TABCoopMod/UI/DisconnectNoticeOverlay.cs)。
- **[`AllyOverlayRenderer.cs`](../src/TABCoopMod/UI/AllyOverlayRenderer.cs) & [`MultiFactionPanel.cs`](../src/TABCoopMod/UI/MultiFactionPanel.cs)**：渲染小地图队友视野框、地面队友标记与建筑待建幽灵、[`ResumeCountdownToggleButton.cs`](../src/TABCoopMod/UI/ResumeCountdownToggleButton.cs) 与 [`AllyAlertToggleButton.cs`](../src/TABCoopMod/UI/AllyAlertToggleButton.cs) 快捷开关、[`PerfOverlayRenderer.cs`](../src/TABCoopMod/UI/PerfOverlayRenderer.cs) / [`ManualSyncButton.cs`](../src/TABCoopMod/UI/ManualSyncButton.cs) / [`SnapshotProgressOverlay.cs`](../src/TABCoopMod/UI/SnapshotProgressOverlay.cs)，以及按 **`F7`** 唤出的多阵营资源贸易与奇观众筹面板（配合 [`WonderCrowdfundManager.cs`](../src/TABCoopMod/Sync/WonderCrowdfundManager.cs)）。
- **[`PauseSyncController.cs`](../src/TABCoopMod/Sync/PauseSyncController.cs)**：暂停横幅（`durationMs = 0`）与可开关顶居中 3 秒恢复倒计时悬浮框。
