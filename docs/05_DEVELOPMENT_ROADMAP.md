# 05 — 分阶段开发路线图与门禁标准 (Development Roadmap & WBS)

> **状态**: Phase 0 ~ Phase 5（含执政官模式、多阵营独立基地模式 M1~M4、Stage 4/5 + `M1~M6` 极限尸潮性能套件、联机扩展科技树、`TABModLoader` 双运行时兼容、原生一键上塔、Event-level `WorldSpawnScheduler` 与 `tests/` 离线单测）已全面落地交付（截至 `v0.3.0+`）；持续推进跨机多网络拓扑长期实玩与模组生态回归。

---

## 阶段总览 (Milestone Overview)

| 阶段 | 名称 | 核心交付目标 | 当前状态 |
| :---: | :--- | :--- | :---: |
| **Phase 0** | **工具链就位与注入破冰** | 提取内嵌 SDK，搭建 `TABCoopMod.csproj`，实现 `AppDomainManager` 无损注入、`GameBridge` 自检（0 missing）、逐类容错 Harmony 加载、`ModInfo`/`ModLogger` 版本化归档与主菜单按钮。 | ✅ 已完成 (100%) |
| **Phase 1** | **确定性沙盒与指令回放** | 确定性时钟与 `DedicatedSimWorker` 副核隔离、同步寻路、物理步端 `1/1024` 仅位置量化与 `ZombieMidpointCanceller`、4 段 `DXGuid`（含 `0x6000` 因果水线）、8 层 `RngScopeFrame`、`VisualVfxIsolationPatch`、20 类 `NetCommand` 压缩序列化、`StateHasher` v3。通过多存档双进程零分叉回放门禁。 | ✅ 已完成 (100%) |
| **Phase 2** | **双模混合网络层与内存存档流** | `LocalTcpLoopbackTransport`、`SteamP2PTransport`（3 通道隔离 + 槽位复用 + 版本与子模组门控）、`DirectFastPathManager`（双栈 UDP 直连 + 64-bit SACK + 熔断退避）、`LanTcpUpgradeManager`（局域网/直连 TCP 通道升级）、`MultipathCmdSequencer`、`ChaosTransport`；`coop_host_snapshot` 快照直传、精准补片（`SnapshotChunkRequest`）与主机平滑反压。 | ✅ 已完成 (100%) |
| **Phase 3** | **执政官模式协同 UX 与全量联调** | `TurnInputTickGate`、读取原版绑定的暂停冻结 + 暂停微操、可选 3 秒恢复倒计时、市长同池抽取/奖励同步/自动关窗、胜负同步与断线提示浮窗、`NativeUiToolkit` 传统 RTS 等候大厅（含三档预设与席位交换）、队友视野/光标/幽灵框/Ping、静音切换与局内重同步保留本地编队。 | ✅ 已完成 (100%) |
| **Phase 4** | **独立基地模式（M1~M4，Multi-Faction）** | 对称多阵营大地图生成（2P `360×360` / 3P `416×416`）、`FactionContextManager` 与 `FactionOwnershipTracker`、独立经济/建筑上限/奇观众筹与资源援助（`TransferResource`）、市长人数配额划分、流亡指挥中心 14s 重整、`FactionUnitPosSync` + `ClientZombieKill` 非对称协同与 `Balanced`/`BalancedPlus` 僵尸升格模型。 | ✅ 已完成 (100%) |
| **Phase 5** | **极限性能套件、扩展科技与 `TABModLoader` 生态 (`v0.2.1~v0.3.0+`)** | Stage 4/5 休眠与三段式行为树 LOD、`SwarmAlgorithmicOptManager`（`M1~M6` 可开关算法替换）、`CoopTechManager` 4 项联机扩展科技、全套异构 CPU 压测（`H1~H4`）、`TABModLoader` 双运行时兼容与 `ModLoaderSubModAuditor` 子模组安全审计、`TowerGarrisonManager` 原生一键上塔/撤兵、`WorldSpawnScheduler` 事件级定时刷新、核心大文件 partial 拆分与 `tests/TABCoopMod.Tests/` 17 项离线单元测试。 | ✅ 已完成 (100%) |

---

## 各阶段核心交付物（对应当前实际源码）

### Phase 0：工具链与注入地基 ✅
- 工具脚本：[`scripts/extract_sdk.ps1`](../scripts/extract_sdk.ps1)、[`scripts/decompile_type.ps1`](../scripts/decompile_type.ps1)、[`scripts/install_mod.ps1`](../scripts/install_mod.ps1)、[`scripts/uninstall_mod.ps1`](../scripts/uninstall_mod.ps1)、[`scripts/package_release.ps1`](../scripts/package_release.ps1)、[`scripts/generate_modloader_symbol_map.ps1`](../scripts/generate_modloader_symbol_map.ps1)
- 注入与核心：[`Bootstrap/ModAppDomainManager.cs`](../src/TABCoopMod/Bootstrap/ModAppDomainManager.cs)、[`Core/ObfuscatedSymbols.cs`](../src/TABCoopMod/Core/ObfuscatedSymbols.cs)、`Core/GameBridge`（[`01_BindingsAndInit`](../src/TABCoopMod/Core/GameBridge.01_BindingsAndInit.cs) ~ [`06_MultiBaseSwarmAndCoopTech`](../src/TABCoopMod/Core/GameBridge.06_MultiBaseSwarmAndCoopTech.cs)）、[`Core/ModLoaderCompat.cs`](../src/TABCoopMod/Core/ModLoaderCompat.cs)、[`Core/ModLoaderSubModAuditor.cs`](../src/TABCoopMod/Core/ModLoaderSubModAuditor.cs)、[`Core/ModInfo.cs`](../src/TABCoopMod/Core/ModInfo.cs)、[`Core/ModLogger.cs`](../src/TABCoopMod/Core/ModLogger.cs)
- 入口 UI：[`Patches/MainMenuPatch.cs`](../src/TABCoopMod/Patches/MainMenuPatch.cs)

### Phase 1 & Phase 5（内核确定性与极限尸潮性能）：✅
- 确定性内核：`Determinism/LockstepClock`（[`01_CoreAndWorker`](../src/TABCoopMod/Determinism/LockstepClock.01_CoreAndWorker.cs) ~ [`06_ParallelPerception`](../src/TABCoopMod/Determinism/LockstepClock.06_ParallelPerception.cs)）、[`Determinism/DeterministicTaskPatch.cs`](../src/TABCoopMod/Determinism/DeterministicTaskPatch.cs)、[`Determinism/DXRandomCtorPatch.cs`](../src/TABCoopMod/Determinism/DXRandomCtorPatch.cs)、[`Determinism/TickGate.cs`](../src/TABCoopMod/Determinism/TickGate.cs)、[`Determinism/StateHasher.cs`](../src/TABCoopMod/Determinism/StateHasher.cs)
- 增量纠偏与性能套件：[`Determinism/ZombieMidpointCanceller.cs`](../src/TABCoopMod/Determinism/ZombieMidpointCanceller.cs)、[`Determinism/ZombieSimulationLodManager.cs`](../src/TABCoopMod/Determinism/ZombieSimulationLodManager.cs)、[`Determinism/SwarmAlgorithmicOptManager.cs`](../src/TABCoopMod/Determinism/SwarmAlgorithmicOptManager.cs)、[`Determinism/FogAndWatcherSyncPatch.cs`](../src/TABCoopMod/Determinism/FogAndWatcherSyncPatch.cs)
- 指令与回放：[`Commands/NetCommand.cs`](../src/TABCoopMod/Commands/NetCommand.cs)、[`Patches/CommandInterceptorPatch.cs`](../src/TABCoopMod/Patches/CommandInterceptorPatch.cs)
- 离线单元测试与实机验证台：[`tests/TABCoopMod.Tests/`](../tests/TABCoopMod.Tests/)（17 项离线 L1 测试）；[`Testing/`](../src/TABCoopMod/Testing/) 全套诊断/控制/回放模块（含 [`ControlServer.cs`](../src/TABCoopMod/Testing/ControlServer.cs)、[`DeterministicReplayVerifier.cs`](../src/TABCoopMod/Testing/DeterministicReplayVerifier.cs)、[`TestHarnessConfig.cs`](../src/TABCoopMod/Testing/TestHarnessConfig.cs) 等）

### Phase 2 ~ Phase 5（网络、会话、多阵营、科技树、双运行时与协同 UX）：✅
- 网络传输：[`Networking/INetworkTransport.cs`](../src/TABCoopMod/Networking/INetworkTransport.cs)、[`Networking/SteamP2PTransport.cs`](../src/TABCoopMod/Networking/SteamP2PTransport.cs)、[`Networking/DirectFastPath.cs`](../src/TABCoopMod/Networking/DirectFastPath.cs)、[`Networking/LanTcpUpgradeManager.cs`](../src/TABCoopMod/Networking/LanTcpUpgradeManager.cs)、[`Networking/MultipathCmdSequencer.cs`](../src/TABCoopMod/Networking/MultipathCmdSequencer.cs)、[`Networking/ChaosTransport.cs`](../src/TABCoopMod/Networking/ChaosTransport.cs)
- 会话、平衡、科技与多阵营同步：`Sync/CoopSessionManager`（[`01_StateAndReset`](../src/TABCoopMod/Sync/CoopSessionManager.01_StateAndReset.cs) ~ [`07_PosDriftCaptureAndClientSnapshot`](../src/TABCoopMod/Sync/CoopSessionManager.07_PosDriftCaptureAndClientSnapshot.cs)）、[`Sync/PauseSyncController.cs`](../src/TABCoopMod/Sync/PauseSyncController.cs)、[`Sync/CoopBalanceManager.cs`](../src/TABCoopMod/Sync/CoopBalanceManager.cs)、[`Sync/FactionContextManager.cs`](../src/TABCoopMod/Sync/FactionContextManager.cs)、[`Sync/FactionOwnershipTracker.cs`](../src/TABCoopMod/Sync/FactionOwnershipTracker.cs)、[`Sync/WonderCrowdfundManager.cs`](../src/TABCoopMod/Sync/WonderCrowdfundManager.cs)、[`Sync/CoopTechManager.cs`](../src/TABCoopMod/Sync/CoopTechManager.cs)、[`Sync/TowerGarrisonManager.cs`](../src/TABCoopMod/Sync/TowerGarrisonManager.cs)
- 交互拦截与 UI：[`Patches/`](../src/TABCoopMod/Patches/)（含 `PauseAndSpeedInputPatch`、`MayorSyncPatch`、`LevelEndSyncPatch`、`SurvivalBalancePatch`、`MultiBaseGenPatches`、`Faction*`、`CoopTechPatches`、`EnergyGridMultiBasePatch`、`WorldSpawnSchedulePatches`、`AllyAlertIsolationPatch`、`CustomLevelPatches`）与 [`UI/`](../src/TABCoopMod/UI/)（`CoopLobbyWindow`、`AllyOverlayRenderer`、`NativeUiToolkit`、`DisconnectNoticeOverlay`、`Faction*`、`MultiFactionHudRenderer`）

#### 持续验收与打磨方向
1. **跨机多网络拓扑长期实玩**：在双/三 Steam 账号、混合 NAT / `LanTcp` / IPv6 `DirectFastPath` / Steam SDR 中继与原版/`TABModLoader` 跨端协同下积累全战役与 900% 终极波实战稳定性数据。
2. **多人 UX 细节与生态拓展**：持续收录第三方 `TABModLoader` 常见辅助子模组安全签名至 `ModLoaderSubModAuditor` 白名单并按实玩反馈打磨提示文案与热键体验。
