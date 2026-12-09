# 04 — 网络通信协议与状态校验规范 (Network Protocol & State Checksum Specification)

> **状态**: 已与源码 [`INetworkTransport.cs`](../src/TABCoopMod/Networking/INetworkTransport.cs)、[`DirectFastPath.cs`](../src/TABCoopMod/Networking/DirectFastPath.cs)、[`SteamP2PTransport.cs`](../src/TABCoopMod/Networking/SteamP2PTransport.cs)、[`LanTcpUpgradeManager.cs`](../src/TABCoopMod/Networking/LanTcpUpgradeManager.cs)、[`MultipathCmdSequencer.cs`](../src/TABCoopMod/Networking/MultipathCmdSequencer.cs)、[`NetCommand.cs`](../src/TABCoopMod/Commands/NetCommand.cs) 与 [`StateHasher.cs`](../src/TABCoopMod/Determinism/StateHasher.cs) 对齐（**`v0.3.0+`**）。

---

## 1. 传输层抽象接口 (`INetworkTransport`)

为了同时支持 **Steam P2P 正式联机（含 `DirectFastPath` 双栈直连加速）** 与 **本机 TCP 环回自动化测试（Loopback + `ChaosTransport`）**，底层统一抽象为 `INetworkTransport`：

```csharp
namespace TABCoopMod.Networking
{
    public enum SendChannel : byte
    {
        ReliableOrdered = 0,     // 大体积可靠同步 (Snapshot, PosDriftSync, StateChecksumReport)
        UnreliableSequenced = 1, // 低延迟非可靠状态 (AllyCursorAndCamera, RttPing/Pong)
        ReliableCommand = 2      // 高优先级可靠指令 (Inputs, Turns, Lobby, SessionStart, LevelEnded)
    }

    public interface ITransportDiagnostics
    {
        bool IsDirectConnected { get; }
        string ActivePathSummary { get; }
        double ActiveDirectRttMs { get; }
        string GetDebugStatsLine();
        bool TryGetPeerDiagnostics(byte peerId, out bool isDirect, out string pathSummary, out double rttMs, out int unackedBulk, out int pendingCmds);
        bool TryGetPeerOutboundBulkPendingBytes(byte peerId, out int pendingBytes);
    }

    // 注：INetworkTransport 还包含 DisconnectPeer(byte targetPlayerId, string reason = null) 与 PeerInfo.FactionSlot 等扩展成员（完整签名见源码）。

    public interface INetworkTransport : IDisposable
    {
        bool IsActive { get; }
        bool IsHost { get; }
        byte LocalPlayerId { get; } // 1 = Host, 2 = Client1, 3 = Client2
        IReadOnlyList<PeerInfo> ConnectedPeers { get; }

        event Action<byte, PacketType, BinaryReader> OnPacketReceived;
        event Action<PeerInfo> OnPeerConnected;
        event Action<byte> OnPeerDisconnected;
        event Action<string, string, string> OnVersionMismatch;

        void StartHost(int maxPlayers = 3);
        void ConnectToHost(string targetAddressOrSteamId); // SteamId64 或 "127.0.0.1:27099"
        void SendToPeer(byte targetPlayerId, SendChannel channel, PacketType type, Action<BinaryWriter> writePayload);
        void Broadcast(SendChannel channel, PacketType type, Action<BinaryWriter> writePayload);
        void PollEvents(); // 每渲染帧由主线程调用
        void SyncPeers(IEnumerable<PeerInfo> peers); // 房主全量同步成员与准备状态
    }
}
```

### 1.1 实现类与多路加速说明
- **`SteamP2PTransport`**：复用内嵌 `Steamworks.NET` v10（`SteamMatchmaking` + `SteamNetworking`），按 `SendChannel` 映射到独立虚拟通道 `nChannel`（`2` 高优指令可靠包、`0` 大块数据可靠包、`1` 低延迟非可靠包）；支持最小空闲槽位复用、`CSteamID` 幂等去重、双端版本一致性校验（`OnVersionMismatch`）、`ModLoaderSubModAuditor` 环境签名校验、`DisconnectPeer` 与邀请监听销毁注销。
- **`DirectFastPathManager`**：挂载于 `SteamP2PTransport` 之上的双栈（IPv4 / IPv6）UDP 直连加速层（`TBDP` 分片 + `64-bit SACK` 窗口、大厅 STUN 保活与对局假死指数退避回退/熔断；回退时对齐 `Tx.AckBase` 与 `Rx.ExpectedSeq`，并将超过限制的 `DirectFallbackBatch` 按块安全分片经 Steam 发送）。
- **`LanTcpUpgradeManager` & `MultipathCmdSequencer`**：`v0.2.21` 新增局域网/直连高吞吐 TCP 升级管理器（`LanTcpEndpointExchange` / `LanTcpCutoverSync` / 带宽探针 `BandwidthProbeChunk/Ack`）；`v0.2.23` 新增 `MultipathCmdSequencer`（经 `MultipathCmdEnvelope` 实现双通道冗余序偶去重与抖动平滑）。
- **`LocalTcpLoopbackTransport` & `ChaosTransport`**：Host 监听 `127.0.0.1:27099`；支持 `ChaosTransport` 确定性网络故障注入（延迟/抖动/丢包/断连窗口）。

---

## 2. 二进制封包格式规范（Wire Framing）

所有消息采用小端序（Little-Endian）二进制编码（`BinaryWriter` / `BinaryReader`）：

### 2.1 通用包头（Packet Header — 8 Bytes）
```text
+-------------------+-------------------+-------------------+------------------------+
| Magic (2 Bytes)   | MsgType (1 Byte)  | SenderId (1 Byte) | PayloadLength (4 Bytes)|
| 0x54, 0x42 ("TB") | PacketType Enum   | 1..3              | Int32                  |
+-------------------+-------------------+-------------------+------------------------+
```
*(注：`LocalTcpLoopbackTransport` 与 `SteamP2PTransport` 均使用上述 8 字节头；`DirectFastPathManager` UDP 分片外层使用 `TBDP` 帧头封装分片序号、`MsgId`、`Flags` 与 SACK 位图，重组还原为同一 `PacketType` 载荷。)*

### 2.2 消息类型枚举 (`PacketType : byte`)

| 值 | 枚举名 | 通道 | 方向 | 说明 |
| :-: | :--- | :---: | :---: | :--- |
| `0x01` | `HandshakeRequest` | ReliableCommand | C -> H | 客机请求加入，携带玩家名与 `ModInfo.Version` |
| `0x02` | `HandshakeAccept` | ReliableCommand | H -> All | 房主分配 `PlayerId (1..3)`、同步成员列表（含 `IsReady`）并附带房主 `ModInfo.Version` |
| `0x06` | `LobbyProbe` | TCP Pre-Handshake | C -> H | 客机探测本地主机是否在线（触发新连接预握手通道，不加入成员列表） |
| `0x07` | `LobbyProbeAck` | TCP Pre-Handshake | H -> C | 返回协议版本、在线玩家数、上限、当前 `LobbyRoomPhase` 与房主名 |
| `0x08` | `LobbyRosterSync` | ReliableCommand | H -> All | 房主广播房间列表、准备状态、`LobbyRoomPhase`、生存平衡预设与本地 Chaos 参数 |
| `0x09` | `ClientReadyState` | ReliableCommand | C -> H | 客机切换准备 / 取消准备状态 |
| `0x0A` | `LobbyHostNotice` | ReliableCommand | H -> All | 房主操作通知（选图中 / 加载中 / `ReturnToLobby` 召回客机退回主菜单重开大厅 / 房主退房） |
| `0x0B` | `DirectEndpointExchange` | ReliableCommand | All <-> All | `DirectFastPath` 交换候选 IPv4/IPv6 端点与探测令牌 |
| `0x0C` | `DirectCutoverSync` | ReliableCommand | All <-> All | 双方确认直连通道验证完成并同步切换至 UDP Fast-Path |
| `0x0D` | `DirectFallbackBatch` | ReliableCommand / Ordered | All <-> All | 直连通道假死/断开时通过 Steam 可靠通道无损补传未确认消息批次 |
| `0x0E` | `LobbySeatSwapRequest` | ReliableCommand | H <-> All | 大厅玩家席位/阵营槽位交换请求 |
| `0x0F` | `PeerDisconnectNotice` | ReliableCommand | H -> All | 通知对端成员断开连接与原因（触发 `DisconnectNoticeOverlay`） |
| `0x10` | `SnapshotBegin` | ReliableOrdered | H -> All | 宣告开始传输 `.zxsav` 快照（总字节数、分片数、`.zxcheck` 内容、初始种子、ID 计数器等） |
| `0x11` | `SnapshotChunk` | ReliableOrdered | H -> All | 存档字节流分片（Steam 48KB / 直连最大 256KB，按索引乱序缓冲组装） |
| `0x12` | `SnapshotLoadedAck` | ReliableCommand | C -> H | 客机完成读档并上报初始状态就绪 |
| `0x13` | `SessionStart` | ReliableCommand | H -> All | 全员就绪，对齐并进入 Lockstep 步进（携带起始 tick、seed、idCounter、`InputDelayTicks` 与特性/性能优化标志位） |
| `0x14` | `JoinRejected` | ReliableCommand | H -> C | 房主因版本冲突或 `TABModLoader` 危险子模组拒绝客机加入 |
| `0x15` | `SnapshotChunkRequest` | ReliableCommand | C -> H | 客机向房主请求缺漏的特定快照分片序号精准重传 |
| `0x16` | `BandwidthProbeChunk` | ReliableOrdered | All <-> All | `LanTcp` / 直连路径吞吐带宽探测数据包 |
| `0x17` | `BandwidthProbeAck` | ReliableCommand | All <-> All | 带宽探针确认响应 |
| `0x18` | `LanTcpEndpointExchange` | ReliableCommand | All <-> All | `LanTcpUpgradeManager` 交换局域网/直连 TCP 监听端点与令牌 |
| `0x19` | `LanTcpCutoverSync` | ReliableCommand | All <-> All | `LanTcp` TCP 直连通道验证就绪并切换通信 |
| `0x20` | `ClientInputReport` | ReliableCommand | C -> H | 客机上报本人在当前 Turn 提交的 `NetCommand[]` 列表，并捎带客机当前 `SimTick` |
| `0x21` | `TurnInputBroadcast` | ReliableCommand | H -> All | 房主汇总全员在 `TargetSimTick` 的指令批次并广播（含空心跳包） |
| `0x22` | `HostPauseKeepalive` | ReliableCommand | H -> All | 房主暂停或打开模态弹窗时周期保活心跳，区分于真实断线/失联 |
| `0x23` | `LevelEnded` | ReliableCommand | H -> All | 房主权威同步关卡胜利/战败结算（`won`, `endTick`），客机立即弹出 `游戏结束` 并抑制暂停误报 |
| `0x24` | `SymmetricTurnInput` | ReliableCommand | C -> H / H -> All | 对称回合输入分发通道包 |
| `0x25` | `PauseSyncControl` | ReliableCommand | All <-> All | 跨端暂停/恢复倒计时实时同步控制信令 |
| `0x26` | `TurnInputGapRequest` | ReliableCommand | C -> H | 客机请求补发遗漏/缺口 Turn 输入帧 |
| `0x30` | `StateChecksumReport` | ReliableOrdered | All -> H | 每 60 逻辑帧上报 `StateHasher` v3 摘要、16 分桶哈希、投射物/实体计数器与多阵营状态校验 |
| `0x31` | `DesyncDetectedAlert` | ReliableCommand | H -> All | 房主检测到状态不一致时下发告警并触发自动快照 `Auto-resync`（L3） |
| `0x32` | `PosDriftSyncChunk` | ReliableOrdered | H -> C | 房主分片下发动态实体/生命/经济/扩展科技增量化对齐（L1） |
| `0x33` | `PosDriftStatsReport` | ReliableOrdered | C -> H | 客机回传本轮 `PosDriftSync` 应用计数、偏差统计与 `MissingOnHost`/`MissingOnClient` |
| `0x34` | `StateChecksumDetailRequest` | ReliableOrdered | H -> C | 房主针对局部差异桶向客机请求细分实体清单 |
| `0x35` | `StateChecksumDetailResponse` | ReliableOrdered | C -> H | 客机返回差异桶或特定实体诊断明细 |
| `0x36` | `ManualResyncRequest` | ReliableCommand | All <-> All | 房主/客机手动触发 L3 快照重同步请求 |
| `0x37` | `ZombieMidpointSync` | UnreliableSequenced | H -> All | 物理步动态刚体（僵尸及非平民战斗单位）中点抵消高频同步包 |
| `0x38` | `FactionUnitPosSync` | UnreliableSequenced | All <-> All | 多阵营模式下由拥有主权端发送的玩家作战单位/市长状态权威位置流 |
| `0x39` | `ClientZombieKill` | ReliableCommand | C -> H | 客机防线击杀反馈包，避免客机与主机判死时间差引发空降/拉回 |
| `0x3A` | `L2ManualResyncAdvisory` | ReliableCommand | H -> All | 非阻断 L2 手动重同步建议通知 |
| `0x3B` | `HostBossFastSync` | ReliableCommand | H -> All | 房主关键 Boss / 巨型僵尸高速对齐同步 |
| `0x3C` | `MultipathCmdEnvelope` | ReliableCommand / Unreliable | All <-> All | `MultipathCmdSequencer` 多路冗余序偶封包信封 |
| `0x3D` | `WorldSpawnTriggerNotify` | ReliableCommand | All <-> All | `WorldSpawnScheduler` 事件级刷怪触发确定性对齐通知 |
| `0x40` | `AllyCursorAndCamera` | UnreliableSequenced | All <-> All | 20Hz 广播本地鼠标世界坐标、视野矩形并捎带发送方当前 `SimTick` |
| `0x41` | `TacticalPing` | ReliableCommand | All <-> All | 小地图/地面战术信号打点 |
| `0x42` | `RttPing` | UnreliableSequenced | H -> All | 局内 `500ms` 周期下发 `Stopwatch` 时间戳与 `CurrentSmoothedRttMs` 探测包 |
| `0x43` | `RttPong` | UnreliableSequenced | C -> H | 客机回显 `RttPing` 并捎带实时 `SimTick`，供房主自适应调整与反压流控 |

---

## 3. 局内操作指令集与紧凑线格式 (`NetCommand`)

`NetCommand` 显式携带 `ExecutorEntityIds`，回放侧严禁读取本地 `CSelectable`：

```csharp
public enum NetCommandType : byte
{
    None = 0,
    ExecuteCommand = 1,          // 通用命令: 攻击、训练、研发、拆除、修理、市场、集结点、上塔/抽槽、取出奖励单位等
    GroupMoveOrPatrol = 2,       // 群体移动/巡逻/散开
    PlaceBuilding = 3,           // 放置建筑（含 EntityBonusCreation 市长奖励建筑）
    CancelCurrentOrder = 4,      // 取消当前执行命令/建造
    CancelQueuedOrder = 5,       // 取消生产队列槽位
    SetPaused = 6,               // 切换会话暂停/恢复状态
    SetGameSpeed = 7,            // 修改游戏倍速 (0..20)
    MayorVoteOrSelect = 8,       // 市长选择（按 MayorId 与阵营槽位确定性应用）
    TransferResource = 9,        // 多阵营玩家间资源交易援助
    WonderContribute = 10,       // 多阵营联合奇观众筹注资
    WonderWithdraw = 11,         // 多阵营奇观众筹撤资退款
    TestTriggerFinalSwarm = 12,  // 测试控制用终极尸潮触发
    TestForcePlaceBuilding = 13, // 测试控制用强行放建筑
    PickupItem = 14,             // 多阵营地图可拾取物/宝箱锁定同步拾取
    SyncEntityIdCounter = 15,    // 同步推进/对齐全局实体 ID 计数器
    SyncPhysicsIterations = 16,  // 主机权威同拍切换 Chipmunk2D iterations (10/7/6)
    SyncCommandCenterState = 17, // 多阵营指挥中心状态/流亡重整同步
    ScheduledWorldSpawn = 18,    // WorldSpawnScheduler 事件级嵌套/建筑刷怪调度指令
    ScheduledBossIntent = 19     // WorldSpawnScheduler 确定性 Boss/特殊波次意图指令
}
```

### 二进制序列化格式（默认开启紧凑模式 `UseCompactWireFormat = true`）
- **紧凑帧模式（`v0.2.5+` 起默认）**：
  - 使用字段存在性**位掩码（Flags bitmask）**、ZigZag Varint 变长整数编码与**排序增量差分（Delta-varint）的 `ExecutorEntityIds`**，跳过零值/空字符串字段（如建筑位置、方向、参数、TraceId 仅在非默认时写入），将单条常见编队移动或造房包体压缩约 **60%~85%**；
  - 读取端同时兼容带版本号标识的紧凑流与旧版全量固定顺序（`Legacy WriteTo/ReadFrom`）格式。

---

## 4. 确定性状态哈希计算规范 (`StateHasher` v3)

`StateHasher.IncrementalEpochHasher`（`HashVersion = 3`）按 `entity.ID % 60` 将全图摘要分摊至连续 60 个 `SimTick` 计算（亦可调用 `ComputeDigest()` 一次性全量采样），输出 FNV-1a 64-bit 摘要（全量使用 `object` + `GameBridge` 反射，顺序无关）：
1. **全局与多阵营/科技标量**：`HashVersion (3)`、`SimTick`、`GameTimeMs`、五资源及结构性 `MixLedgerReservationsOnly` / `MixReservations`（分离不含小额波动库存的结构预留摘要，避免持续自动维修误报重载）、Multi-Faction 阵营账本/奇观状态、**`CommandCenterStateHash`** 与 **`CoopTechManager.ComputeHash()`**。
2. **实体遍历与过滤**：
   - 跳过 `Disposed` 实体；
   - 跳过高位本地 UI ID（`(entity.ID & 0x8000000000000000UL) != 0`，含 `VisualVfxIsolationPatch` 隔离的视口告警与裸特效/飞鸟/平民）；
   - **跳过已死亡僵尸（`isZombie && lifeValue <= 0`）**：避免僵尸尸体播放 6 秒渐隐回池动画的两端时差虚增 `EntityCount`；单独维持存活非僵尸统计 `NonZombieEntityCount`。
3. **分项累加（顺序无关）**：投射物（`0x4000...` 段及 `IsProjectileName`）、常规单位/建筑精确与 `0.5` 格粗粒坐标、`LifeChecksum`、僵尸仇恨签名、`ProductionChecksum` 与 16 分桶摘要。
4. **双层哈希输出**：先 Mix 结构/经济/生命/战斗队列/科技扩展域得到 **`HardHash`**，再 Mix `PosChecksum` 得到 **`FullHash`**。
