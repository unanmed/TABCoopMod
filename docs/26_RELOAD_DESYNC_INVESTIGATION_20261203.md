# 26 — 重载/空转后模拟漂移调查（汇总，最后更新 2026-12-04）

> 目标：定位“快照/自动同步重载后，甚至完全空转也会漂移”的根因。
> **本文件为唯一汇总文档**（原 26–30 已合并）。顶部=当前现状；其后=证据/机制/时间线。
> 历史逐轮细节已压缩，避免旧结论干扰。

---

## 0. 当前结论（一句话）

- 空转长测下，模拟在**没有玩家操作、视角不动**时也会漂；**初始读档通常干净**，漂移是**运行期逐渐出现**。
- 已确认**至少两类触发机制**并存（多因）：**Stage 5A 休眠(dorm)** 与 **Stage 5B 行为 LOD**，二者共同点是“**跳过某些实体的更新**”。
- 另有 **5C（Phys1 旁路）**：只在 dorm 开启时才生效。
- **全关**（dorm/5B/5C/async 都关）→ 两次独立测试 **19.4k tick 完全确定**（30fps vs 15fps 也干净）。
- 已排除：RNG（synced/aux/scene）、GameTime、物理子步数、实体/物理体顺序、刷怪时序、async tick、相机、预感知、音频、生命/掉血型。
- **仍缺一环**：出现“士兵先漂”的轮次说明还有作用于**单位**的原因（或上报口径假象）；并且“全关干净、LOD 一开就漂”与“LOD 判定是确定函数”之间存在**未解释的矛盾**（见 §6 盲点）。

---

## 1. 确定性基线（全关）

环境：`TABCOOP_DISABLE_ZOMBIE_DORMANCY=1` + `TABCOOP_DISABLE_BEHAVIOUR_LOD=1` + `TABCOOP_DISABLE_PHYS1_BYPASS=1` + `TABCOOP_DISABLE_ASYNC_TICK=1`。

- 两次独立测试：**19.4k tick 内 `z/s/mod/ordB/dorm/dyn/iter/rngS/rngA/rngSc` 全部无分叉；SOFT/TRANSIENT/HARD=0**。
- 即使一端 ~30fps、一端 ~15fps，仍完全一致。
- 仅两处恒差：`o`（客户端多 2 个已知 client-only `DXEntity`）与 `rngR`（渲染流，天然分叉、隔离）。
- 结论：**根因/触发机制基本囊括在 {async, dorm(5A), 5B, 5C} 覆盖的机制内**。

---

## 2. 已确认的触发源（多因，独立）

| 触发源 | 隔离配置 | 结果 | 首漂 |
|---|---|---|---|
| **5B 行为 LOD** | dorm 关 + 5C 关 + async 关、**5B 开** | 漂 | 僵尸 |
| **5A 休眠（+5C）** | 5B 关 + async 关、**dorm 开**（自动带起 5C，见下） | 漂 | ZombieWeakA |
| **5A 单独** | dorm 开 + 5B 关 + **5C 关** + async 关（02:48 轮） | 漂 | ZombieStrongA |
| **全关** | 全部关 | **干净** | — |

- `5C` 依赖 dorm：`TryRunFilteredStartUpdatePhysics` 要求 `EffectiveDormancyEnabled && dormant≥256` → “只开 dorm”会同时启用 5A+5C；02:48 轮（5C 关）仍漂 → **5A 单独即可触发**。
- 共性：**跳过实体行为/物理更新** → 位置先漂，再级联。

### 首漂实体/时间（隔离轮，读档 gt=6,031,533 = Day 72 19:17）

| 轮次 | 首 `z` 分叉 | DriftOnset（实体/位置） | 游戏内时间 |
|---|---|---|---|
| dorm 开（02:11，dorm+5C） | 204237 | ZombieWeakA (257.8,192.0) | Day 74 03:23 |
| 5B 开（00:54） | 204502 | ZombieWeakC (195.7,227.2) | Day 74 06:15 |
| dorm-only（02:48，5C 关） | 204647 | ZombieStrongA (299.0,340.4) | Day 74 ~11:24 |

> 多数首漂是**僵尸**；历史上也有 **Soldier/Sniper** 先漂的轮次（未归因，见 §6）。

---

## 3. 已排除项（附证据）

- **RNG（synced/aux/scene）**：`rngS/rngA/rngSc` 每 tick 全程一致（MT 状态不可逆）；`rngR` 分叉但在**全关干净**轮也存在 → 渲染流分叉不足以致漂。RNG 非根因。
- **GameTime**：`gt=` 两端全程 diff=0。
- **物理子步数**：`iter` 全程一致（10/7 分布相同）。
- **实体/物理体顺序**：`ordB` 首叉晚于位置（t=202985 > z 202707）。
- **刷怪时序**：`[GenSpawn]` 多轮 byte-identical（330/352/369 批全同）；Doom 摧毁/持续刷怪均同步；建筑感染刷怪（`z` +6）两端一致。
- **async tick**：`DISABLE_ASYNC_TICK=1` 仍漂。
- **相机/视角**：动/不动、是否一致，均不影响结论。
- **预感知预计算**：默认关（`PrecomputeEnabled=False`），仅计数/日志。
- **音频**：`PickFromList` 走 `DXRandom.Global`→音频上下文 `rngR`（隔离）；干净轮 `syncFp` 355/355 一致、`args` 347/355 相同（差异是不同音效事件）；从不改 synced RNG。
- **生命/掉血（`pendingDelta`/`HasFullLife`/`WasAttacked`）**：
  - 荒野型首漂（02:48 StrongA 距最近单位 36.8 格、01:17 Harpy 50.6 格，30 格内 0 单位）→ 打不到、不会掉血；
  - 己方攻击建筑对 35HP Weak 是**秒杀**，无“掉一半血”；
  - → 生命差**不是**荒野型的原因（近战型如 5B 00:54 WeakC 距 Sniper 9 格，仍可能，但不是普遍根因）。

---

## 4. 代码级机制（静态）

### 跳过判定（LOD）
- **5A dorm**（`UpdateEntitySlotInDeterministicLoop`）：远场 + `bodyAtRest`（原生 `v² < 0.0025`）+ 无 `UrgentActive/AttackCC/HasGoalOrTarget` → 判 dormant，跳过行为；`phase%60` 刷新唤醒。
- **5B LOD**：
  ```
  skipLodStep = 5B启用
    && !UrgentActive
    && MovableMarchFar        // CMovable.TargetPosition.HasValue && distSq > 4.0 && 无 pending 路径
    && !Zone0                 // 不在玩家单位/墙附近(<=3~5格)
    && ( Zone1 ? (phase%6)!=0 : (phase&7)!=0 )   // phase = simTick + entity.HashCode
  ```
  跳过 `ZXBehaviour.Run`（目标/仇恨重评估）+ `CMovable` 转向/拉直/卡住检查。
- **`CheckMovableFrameGate`**（transpiler）：与原生 `%2` 等价，唯一额外分支 `_activeSequentialSkipStep && entity==_activeSequentialZombie` → 强制 false（跳）。
- **5C Phys1 旁路**：对 resting dormant 体跳过 `StartUpdatePhysics`（原生 `v²<0.0001 && force==0`），**要求 dorm 开启**。
- **`StateBit_UrgentActive`** 输入：`ForcedActivityCell`、`Life==null`、`Life.pendingDelta!=0`、`!IsAlive`、`!HasFullLife`(非满血)、`Watcher.WasAttacked`；`HasGoalOrTarget` = `WasAttacked || Watcher.Target!=null || BData目标/噪声 || CMovable路径/目标`。

### 相关系统
- `WatchIntervalGate`：`num∈{1,3,5}` 原由 `IsExplored/IsWatched` 决定；mod 替换为 **15 格玩家邻近** coarse grid（离散 5x 节奏开关，放大器）。
- `Wait/WaitSeconds` 用 **`DXGame.GameTime`**（同步，非帧）。
- `CurrentFrameIAFactor` 仅用于**视觉插值**（SceneObject.Center/角度），不进模拟。
- `LayerActivity`：噪声 `Interlocked.Add`（逻辑侧）+ 衰减 `IsFrameIAModule(60)`（**逻辑 tick** `%30`）→ 确定性。
- **帧边界耦合**：引擎 `OnRender()` 里执行 `PostMethods_OnStartFrame/OnFinishFrame.ExecuteAll()`；刷怪真正 `AddToScene` 被 `InvokeOnStartFrame/FinishFrame` 推迟到帧边界。mod 在 tick 末预 drain 使其回到确定性 tick（`[GenSpawn]` 已验证入场 tick 一致）。

---

## 5. 血量表（来自 mod 快照转储 `Life` 列）

| 类型 | HP |
|---|---|
| ZombieWeakA / WeakB / WeakC | **35** |
| ZombieMediumA/B、WorkerA/B | 45 |
| ZombieDressedA | 80 |
| ZombieHarpy / Venom | 120 |
| ZombieStrongA | 500 |
| ZombieGiant | 10000 |

---

## 6. 盲点 / 矛盾（最可能藏根因）

1. **“全关干净 vs LOD 确定函数”的矛盾**：若全关时位置/生命完全一致，而 LOD 跳/不跳是状态的确定函数，那么 LOD 一开也不该分叉。出现分叉说明存在**非状态/进程级**输入或执行顺序问题。候选：
   - `_activeSequentialSkipStep` / `_activeSequentialZombie` 是**普通 static（非 ThreadStatic）**：若有并发/重入，会**错跳到别的实体**（纯进程级非确定）。← 未验证。
   - `bodyAtRest`/`MovableMarchFar` 是**对原生速度/距离的阈值**，若在 tick 内**不同相位**采样（如物理步前后），两端可能不同。
2. **LOD 开关本身可能两端不一致**：`EffectiveBehaviourLodEnabled = IsInSyncedLevel ? SyncedBehaviourLod : !本地env`；若某一刻 `IsInSyncedLevel` 两端不同，一端用同步值、一端用本地 env → **一端跳 5B、一端不跳**。← 未记录/未验证。
3. **“士兵先漂”轮次**：dorm/5B/5C 只作用僵尸，解释不了单位先漂。候选：**async**（唯一影响所有实体）或非环境变量原因；也可能是 `[DriftOnset]` **只报 max-delta** 的上报口径假象（真正的首个分叉可能更早/是别的实体）。
4. **`[OnsetState]` 只在客户端触发**（比较/应用逻辑跑在客户端，host 未 dump）→ 缺 host 侧对照。需补 host 侧或把宿主状态塞进快照。
5. **active-list 槽位映射**：`ActiveUpdateEntityManager` 的 `SlotHashCode/SlotRawIndex/ParkedTilePlusOne` 若因 `_Entities` 顺序（增删/刷怪）错位，dorm/停放会作用到错误实体。顺序指纹 `ordB` 已测，但**槽位映射**未单独指纹。
6. **首漂定位口径**：`[DriftOnset]` 报 max-delta，不是最早分叉。需“低阈值、最早分叉实体列表”才能分辨“僵尸先漂 / 士兵先漂”真伪。

---

## 7. 当前仪器（debug 分支 `debug/reload-fingerprint`）

- `[ReloadFP]` 每 tick：类别位置哈希 `z/s/c/u/p/k/o` + `rngS/rngA/rngR/rngSc` + `ordE/ordB` + `dyn/mod/dorm/iter/async`。
- `[ReloadFP-U]`（单位，含 `mv/nv/pc/lpc/pp/tgt/pn`，每 30 tick 全程 + 前 30 tick 每 tick）
- `[ReloadFP-Z]`/`[ReloadFP-O]`/`[ReloadFP-ANIM]`/`[ReloadFP-ROAM]`/`[ReloadFP-TGT]`
- `[GenSpawn]`（CUnitGenerator 入场 tick/id/pos，多轮验证同步）
- `[OnsetState]`（首漂实体的 vel/force/idle/sleep/tgt/pn；仅 client 触发）
- `[AudioDiag]`（音效/`syncFp`，验证音频隔离）
- 持久化 `TABCoopMod.drift_onsets.log`（跨轮首漂坐标）
- 环境开关：`TABCOOP_DISABLE_ZOMBIE_DORMANCY` / `_BEHAVIOUR_LOD` / `_PHYS1_BYPASS` / `_ASYNC_TICK`；`TABCOOP_SIM_MIN_FRAME_MS`；`TABCOOP_PARALLEL_WORKERS`；`TABCOOP_RELOAD_FP_TICKS`。

---

## 8. 压缩时间线（关键节点）

- 早期（12-02~03）：确认“重载后 +6~+8 tick 必漂”，移植上游 v0.2.23 重载归一化（`ZXGameResetWorldStatePatch` + `DXEntityPool.Clear` + 归零时钟 + Normalize）→ **即时重载漂移消失**，但仍会在数千 tick 后漂。
- 加 RNG 指纹 → 证明 synced/aux/scene 一致、rngR 晚/隔离；加 `ordE/ordB` → 顺序晚于位置。
- 定位刷怪入场帧耦合 → `[GenSpawn]` 证明入场 tick 一致（摧毁/持续刷怪均非首因）。
- 首漂位置统计：**多数不在 Doom**；Doom/刷怪假设减弱。
- 音频：隔离（rngR），非逻辑原因。
- 开始用环境开关做**逐项排除**：async 关仍漂；dorm 单开漂；5B 单开漂；**全关干净**。
- 末轮：dorm-only（5C 关）仍漂 → 确认 5A；生命假设按“距离+秒杀”排除。

---

## 9. 下一步建议（按优先级）

1. **补 host 侧 `[OnsetState]`** + 记录两端 `IsInSyncedLevel/SyncedBehaviourLod/EffectiveBehaviourLodEnabled`（排除“开关不一致”）。
2. **加低阈值最早分叉实体列表**（id/类型/delta，而非仅 max-delta），判定士兵/僵尸谁真的先漂。
3. **加每 tick 无序哈希 `zrest/zfar/zgoal/zflag`**（atRest/MovableMarchFar/HasGoalOrTarget/zone 集合），在荒野型首漂前看哪类先分叉。
4. **静态/运行时审 `_activeSequentialSkipStep` 线程安全**（改 `[ThreadStatic]` 或确认单线程），以及 active-list 槽位映射一致性。
5. 若仍无解：抓首漂实体在 `bodyAtRest(distSq/v²)/目标/路点` 的确切取值，确认是否“状态相同却跳/不跳不同”（即执行期非确定）。

## 10. 诊断开关：锁帧到 tick（TABCOOP_LOCK_FRAME_TO_TICK=1）

- 目的：验证“低帧率下一帧跑多个 tick（tick 批处理/帧相位）”是否是漂移来源。
- 行为（两端都设）：
  - `maxTicksThisFrame` **强制 ≤1**（不会一帧跑 2+ tick）；async 开启时也因此不会走 FinishFrame 帧末补跑。
  - 帧间隔下限锁到 `floor(MsPerLogicTick)=33ms`（`StartFrame` 的 min-frame sleep），使**帧率≈30fps ≈ tick rate**，并避免 0/多 tick 抖动。
- 用法：Host 和 Client 都设 `TABCOOP_LOCK_FRAME_TO_TICK=1`，**不要**再单独设 `TABCOOP_SIM_MIN_FRAME_MS`（否则 max 会取更大值、仍降帧）。
- 判读：若多轮空转**都不漂** → 锁定“一帧多 tick / 帧相位”是根因；若仍漂 → 是每 tick 的帧相位/其它时序，而非批处理数量。
- 注意：cap=1 会让低帧率端**慢动作**（15fps→15TPS）；两端都锁 33ms 时应都约 30TPS，属受控实验。
