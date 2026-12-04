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

## 11. LOCK_FRAME_TO_TICK 干净 + 多 tick 路径静查 + 位置量化开关（2026-12-04）

### 诊断开关与结果
- 新增 `TABCOOP_LOCK_FRAME_TO_TICK=1`（commit 1194b91）：`maxTicksThisFrame` 强制 ≤1，且帧间隔下限锁到 `floor(MsPerLogicTick)=33ms`，使帧率≈tick rate、永不在一帧跑多 tick。
- 实测轮（13:37）：两端都开 LOCK、async=0、**LOD/dorm 全开**、不设帧率上限、两端 ~37-38ms（≈1 tick/帧）：
  - **19,408 tick `z/s/mod/ordB/dorm/dyn/iter/rngS/rngA/rngSc` 全无分叉；SOFT/TRANSIENT/HARD=0**。
  - 对比：同配置但多 tick/帧（不 LOCK）会漂 → **"一帧多 tick / 帧- tick 相位"是必要条件**（1 tick/帧 + LOD 开 = 干净）。
  - 注意：单轮干净不等于证明；且 LOCK 会让跑不到 30fps 的端变慢动作。

### 位置/速度量化
- 位置：`TABCOOP_PHYSICS_QUANT`，默认 1024(=1/1024)；**设 0 关闭**（`QuantizeScalar` 在 scale<=0 时原样返回）。
- 速度：`TABCOOP_PHYSICS_VEL_QUANT`，默认 0(关)。
- 时序：`QuantizePhysicsBodiesPostStep()` 在 `UpdatePhysics_Exit`（每物理步后）对 Dynamic 体量化位置；**默认不量化速度**。
- 推断：位置量化只把**<半格(~0.00049)**的差藏起来；**持续的速度/力微差每步重新把位置推开**，超过半格后两端落入不同 1/1024 桶 → 差跳到 ~0.001 并继续增长。→ 正好解释"前几千 tick 差<0.001 被藏、204647 跨过 0.001、再加速"。

### 单帧多 tick 路径静查
- **per-tick 缓存是每 tick 重建**：`ZombieWatcherCoarseGrid`/`ActiveUpdateEntityManager`/`ZombieSimulationLodManager`/`PrecomputedPerception` 的 `RebuildForTick` 在 `ZXSystemGameLevel.OnStartUpdate` 的 **Postfix**；`OnStartUpdate` 在游戏 `UpdateGameLogic` 的 `while(GameTime>=...)` 体里，**每 tick 一次**；mod 的 `for` 每 tick 调一次 `_fastRunLogicLambda`（=该 while 体）。→ **"每帧清空、多 tick 未清空"对 LOD 缓存不成立**；2 tick/帧也不改变 tick 内 FP 运算顺序。
- **真正的"按帧"且可能进入模拟的状态**：
  - `CSprite.CurAnim / TimeAnimationStart / AnimProgress` 只在 `UpdateSceneObjectParallel`（渲染帧、相机可见实体）更新；**CMovable 步态/跳跃力读 AnimProgress**。mod 的 `CMovableSpriteProgressSyncPatch` 在 CMovable 读取前按 `simTimeInt - TimeAnimationStart` **每 tick 重算 AnimProgress**，但 **`TimeAnimationStart/CurAnim` 的切换仍按帧/可见性**。→ **多 tick/帧时第二个 tick 复用同一帧的动画相位**，与 1 tick/帧不同（`[ReloadFP-ANIM]` 的 `as/ap` 分叉与此相关，虽此前看似下游）。
  - `SetCamera`/`UpdateSceneObjectParallel`/系统 `OnStartFrame`/`OnFinishFrame` 每帧一次（非每 tick）；`CurrentFrameIAFactor`/`Render_Iteration` 主要用于视觉。

### 下一步（进行中）
1. `TABCOOP_PHYSICS_QUANT=0`（关位置量化）+ 多 tick/帧 + LOD 开 → 看漂移是否**明显更早**（验证"sub-1/1024 微差被量化掩盖、缓慢积累"）。
2. 加"每 tick 动画/gait 状态"只读日志（`TimeAnimationStart/CurAnim/AnimProgress/gaitFactor/原生速度`），在"多 tick/帧"与"LOCK 1 tick/帧"下对比，确认"帧→动画→步态力→速度→位置"链条。

## 12. 关闭位置量化 → 漂移反而推迟（量化是放大器，不是掩盖）

- 实测轮（14:05）：`physQuant=0/0`（**位置+速度量化都关**）、LOD/dorm 全开、async=0、不 LOCK、帧率 40ms vs 67ms（多 tick/帧）。
- 结果：`z` 首分叉 **t=213275**、`DriftOnset t=213420`（ZombieDressedA，0.29）。
  - 对比 quant=1024 的轮次（首漂常在 **202k–205k**）→ **关掉位置量化后漂移推迟了 ~8–10k tick**（与用户"不同步反而变少"一致）。
  - 注意 `mod=`（被量化修改的体数）在 quant off 下恒为 0，该指标失效。
- **结论（反转"量化掩盖 ULP"的假设）**：1/1024 位置量化在**同机**场景里更像是**放大器**——它每物理步把位置四舍五入并**写回** body；当两端未量化位置有微小差时，越过 1/1024 桶边界会让它们**四舍五入到相邻桶**，这个 ±1 格的误差随后被积分 → 比"纯 δv 累积"更快发散。关掉它 → 只剩 δv 的自然累积 → 漂移**更晚**（但**没有消失**，213k 仍漂）。
- 含义：
  - **根因仍是** LOD×多tick 造成的**每 tick 微小差**；位置量化只是叠加在上面的**非线性放大器**。
  - 量化（1/1024）本是为跨机 FP 尾差设计的；**同机**时可能利大于弊。可尝试：不同 `TABCOOP_PHYSICS_QUANT`（如 32768 更细）、或只量化速度 `TABCOOP_PHYSICS_VEL_QUANT`、或对桶边界做迟滞/不在边界写回。
  - 但**不要把 quant off 当修复**：它只推迟；真正的种子仍是 LOD 跳过 + 每帧多 tick（LOCK=1 tick/帧 时干净）。

## 13. 单帧多 tick 下"未每 tick 推进"的状态：CSprite 动画选择

- `CSprite.TimeAnimationStart` 全代码**只有一处赋值**：`CSprite.#=zHT0zbX8=(SpriteAnimation anim, bool force)`（动画切换 setter）：`#=za7pUzvqbWjrs = anim; TimeAnimationStart = DXGame.Current.GameTimeInt;`。
- 该 setter 的调用来源是**动画选择**；按 mod 自己的注释，原版动画在 **`UpdateSceneObjectParallel`（渲染帧、仅本地相机可见实体）** 里更新选择。→ **`CurAnim / TimeAnimationStart` 不是每逻辑 tick 推进**。
- mod 的 `CMovableSpriteProgressSyncPatch` 只对"CMovable 读取前"按 `simTimeInt - TimeAnimationStart` **重算 `AnimProgress`**，**不重算/不推进 `CurAnim` 与 `TimeAnimationStart`**。
- 后果（单帧多 tick）：一帧内 tick #1 与 tick #2..N 共用**同一帧起始时的动画选择/起始时刻**；而 1 tick/帧 时每个 tick 之间有帧更新。CMovable 的**步态加速度/跳跃力读 `AnimProgress`/动画相位** → 多 tick/帧 与 1 tick/帧 的步态力不同 → 速度/位置微差（随后被位置量化放大）。
- 这与实测一致：`LOCK_FRAME_TO_TICK`(1 tick/帧) 干净；多 tick/帧 漂；且 `[ReloadFP-ANIM]` 里 `as/ap` 会分叉（此前看似的"下游"，可能是**帧→动画→步态**这条桥）。
- 待验证/修复方向：让**动画选择**也按逻辑 tick 确定（例如每 tick 对所有 movable 调一次选择 setter，或把选择逻辑从 `UpdateSceneObjectParallel` 移到 tick），或对首漂实体逐 tick 记录 `CurAnim/TimeAnimationStart/AnimProgress/gaitFactor/nv` 在"多 tick/帧 vs LOCK"下对比。

## 14. 量化放大器的对照（quant-on 长跑 vs quant-off）

- quant-on（14:23 轮）：`physQuant=1024/0`、LOD/dorm 全开、async=0、帧率 32ms vs 67ms（多 tick/帧）。
  - Host：**HARD=4、SOFT=14、TRANSIENT=22**；block0 `z` 首分叉 **t=201702**、ordB 201897、dorm 202035。
  - `[DriftOnset]`：t=201720 SoldierRegular(0.069)、t=207240 WeakC(1.456)；中途 **HARD 触发自动重载**（SessionStart tick 206603）。
- quant-off（14:05 轮）：`physQuant=0/0`、同 LOD/async/多 tick；**HARD=0**、`z` 首分叉 **t=213275**、DriftOnset 213420。
- 对比：quant-on 比 quant-off **首分叉早 ~11.5k tick、并出现 4 次 HARD**（quant-off 0 次 HARD）。
  → **量化（1/1024）确实是强放大器**：它把 <1/1024 的原始微差在桶边界放大成整 1 格并写回物理，使漂移更早、更易 HARD。
  - 与 §12（关量化解推迟漂移）一致。
- 注意（混杂因素）：两轮 **seed 不同**（1732164116 vs -819919828）、且用户中途离开（动作/时长可能不同）→ 不是严格对照。
  - 建议若要做铁证对照：**同一 seed、同一动作/时长**下仅切换 `TABCOOP_PHYSICS_QUANT=1024` vs `0`，比较首分叉/HARD。
- 结论：量化不是根因（quant-off 仍会漂），但**强烈放大**漂移/加速 HARD；根因仍是 LOD×多tick 的每 tick 微差。

## 15. 更正 §13：动画"选择"是逻辑 tick，非渲染帧；被相机裁剪的是"进度/拉拽"

- **选择**（放哪个动画 Walk/Run/Fly/Jump/Die…）：由 **AI 行为树 `DXBehaviour` 节点**（反编译里大量 `DXBehaviour.New(..., delegate{ CSprite.#=zHT0zbX8=(new SpriteAnimation(...)) })`）在**逻辑 tick** 决定，并同时设 `MovementMode`。`CSprite.#=zHT0zbX8=` 是唯一设 `CurAnim` 与 `TimeAnimationStart = DXGame.Current.GameTimeInt` 的地方。→ **选择不是每帧、也不被相机裁剪**，§13 的"选择按帧"不准确。
- **进度**（`#=zbBN4HvXVWuDv` = AnimProgress）：原版只在 **`UpdateSceneObjectParallel`（渲染期）** 且**仅本地相机可见、图集帧推进**时更新；CMovable 的 **僵尸步态加速度 / Harpy 跳跃时机** 读它。→ **是的，摄像机之外的动画进度在 vanilla 是冻结/被裁剪的**。**但 mod 已修**：`CMovableSpriteProgressSyncPatch` 在 CMovable 力计算前按 tick 对**所有 movable** 重算 `AnimProgress`（不需要可见）。
- **拉拽/移动模式动画同步**（`CSprite.#=zykGuoNdyOv10tsMpy8FzNkE=`）：原版同样在 `UpdateSceneObjectParallel` 里、按相机可见+帧推进执行；**mod 已修**：`CSpritePullIsolationPatch` 按**物理步**对**所有 `CanBePulled`** 实体执行。
- 结论：动画管线三层里，**选择=逻辑 tick（不裁剪）**；**进度/拉拽=vanilla 渲染期+相机裁剪，mod 已各自改为按 tick/物理步全量**。因此 **§13 把"选择"当多 tick/帧 的桥是错的**；多 tick/帧 的剩余根因需另找（或需验证这两个 patch 是否真的覆盖全部步态/跳跃路径、LOD 跳过时是否仍被覆盖）。

## 16. TABCOOP_ANIM_TRACE：逐 tick 动画/步态/跳跃/拉拽跟踪

- 用途：验证多 tick/帧 下 `AnimProgress/TimeAnimationStart/gait/JumpDestiny/CanBePulled` 是否与 1 tick/帧（LOCK）不同，定位"帧→动画→步态"链。
- 开关（环境变量）：
  - `TABCOOP_ANIM_TRACE=1`：对**每个逻辑 tick**输出 `[ReloadFP-ANIM] ... trace=1`，对象为**正在移动或跳跃的 movable**（`gaitFactor>0` 或 `JumpDestiny.HasValue`），每 tick 上限 600 条。
  - `TABCOOP_ANIM_TRACE_IDS=id1,id2`：只跟踪指定实体（即使静止也记录）。
- 新增字段（每条）：`aa=Action/Duration`、`cp=CanBePulled(0/1)`、`g=gaitFactor`、`jd=JumpDestiny(或-)`；原有 `nv/v2/bt/as/ap/tgt/pn`。
- 字段来源：`CSprite.#=za7pUzvqbWjrs`(CurAnim).Action/Duration、`TimeAnimationStart`、`#=zbBN4HvXVWuDv`(AnimProgress)、`CanBePulled`；`CMovable.#=z0l82Y9z76YJp58yPhQ==`(gaitFactor)、`JumpDestiny`。
- 对比方法：主机/客户端日志按 `t=`（=`IAIterationInt`，逻辑 tick）对齐；多 tick/帧 时同一帧内出现连续 t，LOCK 时 1 tick/帧。看首个分叉实体的第二 tick 的 `g/jd/as/ap/aa` 是否与 LOCK 不一致。
- 提交 `1806fac`；已打包安装，DLL SHA256 `26D28B92C31D5E7B72CBA7C21BF6F72B03A0436FE2B2AF1E3E4D327F1CAA65BD`。

## 17. anim trace 实测（15:13 轮）：有真实分叉但很晚；ap 差异是采样相位伪影

- 配置：`physQuant=1024/0`、LOD/dorm 全开、async=0、多 tick/帧（host 26ms / client 69ms），`TABCOOP_ANIM_TRACE=1`。
- 结果：**HARD=0 / SOFT=0 / TRANSIENT=0 / DriftOnset=0**，但 `z` 首分叉 **t=220477**（host 最后 t=220536）→ **确有真实但很小、很晚的位置分叉**（跑完前未达报告阈值）。
- `[ReloadFP-ANIM]` 抓到：t=220478 实体 **164419 ZombieWeakA**，`as=6573980 / aa=Run/1000 / pos / g=0.30 / nv / jd` 全同，仅 **`ap`=0.19(H) vs 0.15(C)**。
  - 算术：`aa=Run/1000`，`as=6573980`，t=220478 的 `gt≈6679165` → elapsed≈105185ms，`elapsed%1000=185→0.185≈0.19(H)`；client 0.15≈elapsed%1000=150 → 约**早 1 个 tick**。
  - 即 **client 的 `ap` 对应 t=220477 的 elapsed**（少 1 tick）。
- 结论：这唯一的 `ap` 差异是**采样相位/1-tick 陈旧伪影**——`ap` 由 mod 的 fastSync **惰性**重算（仅在 jump/gait 路径），而 `[ReloadFP-ANIM]` 在主线程 `OnLogicTick` 采样；两端“采样 vs 重算”的相位差 1 tick 就会让 `ap` 差一个 tick。**不能据此判定 AnimProgress 真的分叉**。
- 本轮 **anim trace 未证实** AnimProgress 是根因；真正的证据仍只是 `z` 在 220477 的微小位置分叉。
- 下一步（让 trace 可靠）：
  1. trace 里**按需重算** `ap = CurAnim.GetProgress(thisTick.simTimeInt - as)`（用当前 tick 的 GameTime），不要读可能陈旧的存储字段；并打印实际 `simTimeInt`。
  2. 定位分叉僵尸：在首个 `z` 分叉 tick 打印**全部僵尸**的 F3/F4 位置（或提高 cap 并用 F4），找出第一个位置不同的 ID。

## 18. 结论修正：动画几乎可以排除；新增首个分叉实体探针

- 用户关键点：读档后**全程视角在基地、未移动视角/未操作**，短期内视野内没有僵尸。
- 分析：
  - 原版 `AnimProgress` 确实只在**相机可见**时更新；**但 mod 的 `CMovableSpriteProgressSyncPatch` 已改为每 tick 对所有 movable（含视野外）重算** `ap = CurAnim.GetProgress(simTimeInt - TimeAnimationStart)`。`CurAnim/TimeAnimationStart` 由**行为树逻辑 tick**设置（非相机）。→ 同步模式下 `ap` 是 `(tick, as, anim)` 的**确定性函数**，视野外也照常按 tick 推进。
  - 15:13 轮证据：相机不动，远处僵尸（如 231,265）`ap` 仍随时间变化（0.59→0.19），说明 mod 在视野外也在推进 `ap`。→ **不存在"视野裁剪导致 ap 不推进"的分叉**。
  - 唯一 `ap` 差异（0.19 vs 0.15）已证明是 **1-tick 采样相位伪影**（H=tick N，C=tick N-1），不是真实模拟差异。
  - ⇒ **动画不是根因；anim trace 未证实动画分叉。** 期间唯一真实证据仍是 `z` 在 t=220477 的微小位置分叉。
- 新探针（提交 `1fd7b89`）：环境变量 **`TABCOOP_DRIFT_ONSET_EPS`**（默认 0.05）同时用于
  - receiver `[DriftOnset]`（L7746）与
  - sender `[OnsetState]`（L9574）。
  设为如 **`0.001`** 时，首个 ≥0.001 的位置差会立即打印：
  - `[DriftOnset] ... EntityId=<id> Type=<type> Pos=... MaxDelta=...`（含实体 id）
  - `[OnsetState] role=sender/receiver ... id=... pos=... vel=... force=... idle=... sleeping=... tgt=...`（含速度/力/静止/目标）
  → 直接得到**首个分叉实体**及其完整状态，再回溯它的 LOD 跳过/目标/路径。
- 已打包安装；DLL SHA256 `089C517FB63A46A107AB172C34785C1846CB15B1FF1ED120D0C349BFE6338455`。
- 下一轮建议：`TABCOOP_DRIFT_ONSET_EPS=0.001`（可选仍开 `TABCOOP_ANIM_TRACE=1`），跑同样的多 tick/帧 复现；拿到 `[DriftOnset]`/`[OnsetState]` 的实体 id 后，用 `TABCOOP_ANIM_TRACE_IDS=<id>` 精确跟踪。

## 19. 位级（raw float32）探针：绕开量化，一次跑饱

- **确认现有通道看不到 ULP**：
  - `[ReloadFP] z` 用 `Math.Round(pos*1000)` → 分辨率 **1e-3**（`HashEntity` L554）。
  - 漂移统计比较的快照位置用 `TryPackPos5B` → 分辨率 **1/256≈0.0039**（`CoopSessionManager.TryPackPos5B`）。
  - ⇒ `TABCOOP_DRIFT_ONSET_EPS` 设 0.05/0.001/1e-6 都无用：数据到达比较前已被量化；`DriftOnset` 报的是“越过台阶后当下 max-delta”的晚实体。
- **新增位级指纹（提交 `7bf434e`）**：`[ReloadFP]` 每 tick 追加
  - `rawA`（所有非 UI：`Position`+`PhysicPosition`+`Velocity` 原始 float32 位的无序哈希和）
  - `rawZ`（僵尸同上）、`rawU`（单位同上）。
  - 两端逐 tick 比对 → **第一个位级分叉的 tick**（远早于 1e-3）。
- **新增逐实体变更 dump**：`TABCOOP_RAW_DUMP=1`（可选 `TABCOOP_RAW_DUMP_IDS=id1,id2` 限定）→ 在游戏目录写 `TABCoopMod.rawdump_Host.log` / `TABCoopMod.rawdump_Client.log`。
  - 每 tick 只写**状态位发生变化的僵尸/单位**（按 raw 位哈希变化判定），每条含：
    `t id Type z p=px,py pp=ppx,ppy v=vx,vy nv=nvx,nvy f=fx,fy idle slp rest pd g tg pn as aa ap life`（数值均为 `X8` 原始位，`ap` 为 AnimProgress 位）。
  - 定位方法：先用 `rawA/rawZ` 找到首个分叉 tick，再在该 tick 的 dump 里找 `p/pp/v/nv/f` 位不同的实体与字段。
- 注意：`rawA/rawZ/rawU` 常开（开销小）；`RAW_DUMP` 文件可能较大（仅变动实体，闲置基地场景可控）。
- 已打包安装；DLL SHA256 `064E91A5E6CF8737E8067BF7A01B14ACEE9AFF668D80498FE50853A1327B9495`。

## 20. frp 实测（16:53 无dump / 17:16 带dump）：首因是 5B 路径/转向，不是 5A dorm、不是动画

环境（两轮相同）：host 无限帧 `0.0.0.0:27099`；client `TABCOOP_SIM_MIN_FRAME_MS=66` 经 `frp-hip.com:11070`；`physQuant=1024`、async 关、dorm+5B 开；读档 `Survival.zxsav`（加载后**存档会被消耗**，下次必须重新复制）。空转到 ~220560（≈day 80）结束。

### Run A（16:53，无 rawdump）
- `rawA` t=201049 差异 = **client 多 2 个 "other" 实体**（`o` 86 vs 88）→ 良性（已知 client-only）。
- **`rawZ` 首分叉 t=203497**；F3 `z` 到 t=203897（**慢，~400 tick**）；`DormFP dec` 到 **209825**（晚 ~6300 tick）。iter/rngS 干净。
- host HARD=2/SOFT=16/TRANS=22；自动重载 221535。

### Run B（17:16，fresh + `TABCOOP_RAW_DUMP=1`）
- **`rawZ` 首分叉 t=205650；`z` 仅晚 2 tick（205652）** → 这次是**离散跳变**（非慢积累）；`DormFP dec` 207566、ordB 217897（都更晚）。HARD=2/SOFT=14/TRANS=13；重载 221271。
- rawdump 定位首个分叉实体：**ZombieDressedA id=168759 @ t=205650**
  - `p / pp / tg / f / g / as / ap / life / rest / slp` **全部相同**；位置完全相同。
  - **仅 `v`(速度) 不同**：H≈(+2.54,-0.68) vs C≈(-2.00,-0.68)（X 反向）；
  - **`pn`(CMovable.Path.Count) 不同：H=8 vs C=4**；
  - t=205645 时两端 `pn=0` 完全一致；205650 两端都重新生成了路径，但**同一目标 `tg` 下得到不同路径**（8 vs 4）。
- ⇒ **首因是 CMovable 路径/转向（5B 行为 LOD 区）**：同目标、同先前状态，路径结果却不同 → 速度反向 → 位置分叉。**5A dorm(dec) 更晚，是下游；动画无关。**

### 结论 / 下一步
- 两轮首因**形态不同**（A：慢 ULP 级累积；B：离散路径跳变），但都发生在 **LOD 跳过改变“每 tick 更新集合/顺序”** 的框架内：
  - A 更像 LOD 跳过导致逐 tick 亚量化差累积；
  - B 明确是 **5B 路径/转向在同一目标下产生不同路径**（路径点数 8 vs 4）。
- 首选下一步（二选一/可同跑）：
  1. 加 **5B 决策指纹**（每 tick 对进入 5B 判定的僵尸累计 `skipLodStep` 的 id/标志哈希）+ **路径重算事件日志**（id/tick/target/结果 pn），直接对比两端 5B skip 与路径结果。
  2. 隔离测试：仅关 5B（`TABCOOP_DISABLE_BEHAVIOUR_LOD=1`，5A 保持开）看首个 `rawZ`/路径分叉是否消失；再仅关 5A 对照。
- 每次测试前必须**重新复制 `Survival.zxsav/.zxcheck`**，否则提示存档失效。

## 21. 合并上游 v0.2.26 后复测（frp，fresh）：问题仍存在，首因仍是 5B 目标/转向

- 构建安装：`v0.2.26-6p`（DLL SHA256 `50AB798B...`），合并上游 `99ed3f7`。fresh 启动，配置同前（host 无限帧 27099；client `SIM_MIN_FRAME_MS=66` 经 `frp-hip.com:11070`；quant1024、async 关、dorm+5B 开）。空转到 tick **222612**（≈day 80）。
- **仍不同步**：host `HARD=2 / SOFT=6 / TRANSIENT=13`，**221609 自动重载**；client `DriftOnset=1`。
- 位级：**`rawZ` 首分叉 t=213215，`z` 仅晚 2 tick（213217，离散）**；`dorm` 219179、`ordB` 218147（都更晚）；`iter/rngS` 干净。
- rawdump 首个分叉实体：**ZombieDressedA id=171225 @ t=213215**
  - `p / pp / f / g(0.300) / rest(1) / slp / as / aa=Walk/2000 / pn(1) / life` **相同**；
  - **`tg` 不同：Host=`-`（无目标），Client=`4369E5A8,43A4D6E0`（有目标）**；
  - `v`/`nv` 不同（都很小，近静止）；`ap` 略差（0.6455 vs 0.6625）。
- ⇒ 0.2.26 **没有修复**该漂移；首因仍是 **5B 行为 LOD 下 CMovable 目标/转向（`tg` 存在性 + 速度）**，不是 5A dorm、不是动画。dorm 分叉在 219179，属下游。
- 备注：`Survival.zxsav` 加载后仍会被消耗，下轮测试前需重新复制。

## 22. 复测 LOCK（强制 1 帧 1 tick，0.2.26-6p + frp）：**仍然漂**，multi-tick 不是根因

- 配置：两端 `TABCOOP_LOCK_FRAME_TO_TICK=1`、async 关、quant1024、dorm+5B 开、rawdump+dormtrace；host 27099、client `frp-hip.com:11070`（rtt≈81ms）、不额外设帧长。Perf 显示 `want=1 ran=1`（确为 1 tick/帧）。跑到 tick **222498**（≈day 80）。
- **仍不同步**：host `HARD=2 / SOFT=15 / TRANSIENT=10`，**220799 自动重载**；client `DriftOnset=1`。
- `z` 在 t=201183 出现**瞬时**数量差（H z=6920/c=171 vs C z=6921/c=170），**t=201184 即恢复一致** → 是“宿主权威死亡”导致客户端晚 1 tick 变尸体（z↔c 转移），**良性，非模拟分叉**（rawZ 含死亡僵尸、不受此影响）。
- **首个真实位级分叉：`rawZ` t=204667**（`rawU` 无分叉；dorm 214298、ordB 218152 更晚；iter/rngS 干净）。
- 首个分叉实体：**ZombieWeakA id=172091 @ t=204667**
  - `p / pp / f / g(0.300) / as / aa=Walk/2000 / life` 相同；位置完全相同；
  - **`tg`：Host=`-`（无目标），Client=有目标**；**`pn`：1 vs 2**；`v` 不同；`rest` H=1/C=0。
- ⇒ **与多 tick/帧 无关**：即便 1 帧 1 tick，首因仍是 **CMovable 漫游目标/路径（5B 行为）的确定性**（一端有 wander 目标、另一端没有 → 路径/速度分叉）。**之前"LOCK 干净"只跑过一次，本轮不可复现。**
- 推断（下一步查）：漫游/repath 若用**帧数/墙钟计时**（而非 sim tick），即使 1 tick/帧，两端帧计数/时序仍不同 → 一端 repath/设目标、另一端没有。需审 `CMovable`/`ZXBehaviour` 的 roam/repath 计时来源（`FrameIndex`/`CurrentFrameIAFactor`/`DXHelper_Environment.Ticks`/`AnimProgress` 等）并改为 sim-tick 确定；同时给 roam/repath 加事件日志（id/tick/目标/是否 repath）。

## 23. all-off 亚量化复测（0.2.26-6p + frp，多 tick）：**bit-exact，无漂移**

- 配置：dorm/5B/5C **全关**、async 关、**LOCK 关（多 tick/帧）**、`PHYSICS_QUANT=1024`；host 无限帧 `27099`、client `SIM_MIN_FRAME_MS=66` 经 `frp-hip.com:11070`；`TABCOOP_RAW_DUMP=1`。跑到 tick **220428**（host 末段 clientLag≈9t，确有多 tick/帧差）。
- 结果：**`rawZ`（僵尸原始 float32 pos/physpos/velocity 位）无分叉；`rawU`、`z`、`dorm`、`ordB`、`iter`、`rngS` 全部无分叉**（匹配 ~19380 tick）。
  - host `HARD=0 / SOFT=0 / TRANSIENT=1`（单次瞬态、无位置漂移、无重载）；client 全 0；reload 仅 201049（无自动重载）。
- 含义（重要，且**推翻“LOD/dorm/fps/tick/quant 都是放大器、根因在基础层竞态/无序”**的表述）：
  - 在**亚 1/1024（原始 float32 速度/位置位）**精度下，**去掉 LOD/dorm 后，即使多 tick/帧、两端帧率不同、quant=1024，仿真仍 bit-exact**。
  - ⇒ **fps / tick rate / 多 tick / 量化本身不产生漂移**（连“放大器”都不是必需：没有 LOD/dorm 就没有漂移）。
  - ⇒ **基础模拟没有竞态/无序不确定性问题**；确定性缺陷**位于 LOD/dorm 的实现路径内**（即用户点1/2的“竞态 / 无序集合遍历”若存在，也只可能在 LOD/dorm 代码里，例如 `_activeSequentialSkipStep/_activeSequentialZombie` 普通 static、parked/active 列表或 HashSet 遍历顺序）。
- 下一步（区分点1竞态 vs 点2无序遍历）：保持 LOD/dorm **开**，设 `TABCOOP_PARALLEL_WORKERS=1`（单 worker）再跑。
  - 若单 worker 下漂移消失 → **多线程竞态**（点1）。
  - 若仍漂 → 非线程竞态，更可能是**遍历/排序不一致或逻辑**（点2/逻辑）。

## 24. 修复 CosmeticLocal 相机剔除 + 验证：视觉 bug，非逻辑根因

- 改动（commit 见下）：`ZombieSimulationLodManager` 的 `ZombieKind_CosmeticLocal`（Colonist/Raven，bit63 视觉）默认**不再按本地相机范围 `_localCamSceneBounds` 剔除**，每 tick 都更新；保留 `TABCOOP_COSMETIC_CAM_CULL=1` 回退旧行为。
  - 这修复了“居民/乌鸦在两端不一致”的视觉现象（此前 LOD/dorm 开时按本地相机 cull；两端视口不同 → 视觉分叉；全关时 `_fieldReadyForTick=false` 走快速路径全更新 → 视觉一致）。
- 验证轮（LOD/dorm 开、async 关、LOCK 关=多 tick、quant1024、host 无限帧/27099、client 66ms/frp、fresh、rawdump）：跑到 tick 220450。
  - host `HARD=0 / SOFT=5 / TRANSIENT=2`；client `DriftOnset=1`。
  - **`dorm` 决策全程无分叉**（`DormFP dec` 无 diff）→ 非 5A；`iter/rngS` 干净。
  - 首个真实分叉（忽略 `ap` 1-tick 采样伪影）：**ZombieDressedA id=180247 @ t=208222**：`tg`(目标)**相同**、`as/aa` 相同、`g=0`，但 **`pn`=1 vs 2**、位置不同。
- 结论：**CosmeticLocal 相机剔除是真 bug（仅视觉），但不是逻辑漂移根因**（与早期静态结论“相机不影响逻辑”一致）。逻辑根因仍是 **CMovable 路径/repath（5B 行为 LOD）在同目标下产生不同路径**。
- 备注：rawdump 只记录“变化”的实体，跨端比较存在“一端该 tick 未变化→不出现”的盲点，故 208222 这一处是可靠命中，但首个 rawZ(208220) 的实体需用“每端累积状态”重建才能精确对齐。

## 25. RNG 泄漏排除：seedC/seedN/rngS 全程一致，漂移非 RNG

- 新增指纹：`[ReloadFP] seedC=` 同步上下文 `DXRandom` 构造计数（`DXRandomCtorPatch._seedCounter`，每 tick 以 `tick<<16` 重置后按“逻辑上下文构造次数”自增）、`seedN=` 非同步（UI/渲染）构造计数。
- 复测（LOD/dorm 开、async 关、LOCK 关=多 tick、quant1024、host 无限帧/27099、client 66ms/frp）：跑到 tick 222570。
  - **`seedC` 无分叉、`seedN` 无分叉、`rngS` 无分叉**（全程）。
  - `rawZ`/`z` 首分叉同在 **t=206772**（离散）；`rawU` 221820、`dorm` 215162、`ordB` 217847；HARD=0/SOFT=14/TRANS=19，221547 自动重载。
- 结论：
  - **“视觉/装饰实体消费逻辑 RNG 导致种子错位（植被质量那类）”被排除**——同步构造计数、非同步计数、全局同步 RNG 全部逐 tick 一致。
  - CosmeticLocal 相机剔除是**纯视觉**问题（已修），与逻辑漂移无 RNG 因果。
  - 逻辑漂移是**非 RNG 的确定性/顺序问题**：与之前定位的 **CMovable 路径/repath（同目标不同 `pn`）** 和 **LOD 跳过导致的“每 tick 更新集合/顺序”差异**一致。
- 下一步：既然 RNG 已排除，查**有序遍历/寻路 tie-break/repath 触发时机**：
  - 给 `CMovable.NewPath`/`ZXBehaviour.Run` 加事件日志（id/tick/目标/是否 repath/结果 pn）；
  - 审寻路 open-set/heap tie-break 是否按节点 id 稳定排序（而非依赖字典/哈希遍历顺序）；
  - 审 5B `skipLodStep` 是否把 repath 推迟到两端不同的 tick。

## 26. 按类别原始位指纹：僵尸仍是最早分叉（Day 73 15:29）；无更早的非僵尸类别

- 新增 `[ReloadFP] rawS/rawC/rawP/rawK/rawO`（结构/尸体/投射物/可拾取/其它，均原始 float32 pos/physpos/vel 位）。
- 复测（LOD/dorm 开、async 关、LOCK 关=多 tick、quant1024、host 无限帧/27099、client 66ms/frp；rawdump+dormtrace）：跑到 tick 222552。
  - host `HARD=2 / SOFT=16 / TRANS=19`，221344 自动重载。
  - **`seedC`/`seedN`/`rngS` 全程无分叉**（再次排除 RNG）。
  - 各类别首分叉：
    - `rawO` t=201049（**已知 client 多 2 个 “other” 实体**，非逻辑，恒差）；
    - **`rawZ` t=203170 → Day 73 15:29**（僵尸，最早的真实分叉）；
    - `z` t=203172（+2 tick，离散）；
    - `rawC` t=204558 → Day 74 04:42（尸体，僵尸死亡的后续）；
    - `rawP` t=217618 → Day 79 09:05；`rawS` t=217910 → Day 79 11:52；
    - `rawU`/`rawK` 无分叉；`dorm` 219195、`ordB` 204760（更晚）。
- 结论：
  - **没有比僵尸更早的非僵尸逻辑类别**——所以“视觉不一致由更早的投射物/其它类别引起”这一支**不成立**；视觉不一致更可能是**下游/渲染侧**（非逻辑因果）。
  - 首分叉是**僵尸**，且**onset 随运行时机波动**（同 seed 20261109：上一轮 Day 75 01:47，本轮 Day 73 15:29）→ 更像**时序/顺序敏感的竞态/遍历**，而非由数据种子决定的固定事件。
  - RNG（含 ctor 计数）彻底排除。方向收敛到 **LOD 跳过时机的非确定性**（更新集合/顺序）→ 影响 `tg/pn/速度`。

## 27. 深度指纹（原生速度/力 + 目标/路径）：`rawPN`（路径点数）最先分叉

- 新增（`TABCOOP_RAW_DEEP=1`，仅僵尸每 tick）：`rawNV`(原生速度位)、`rawNF`(原生力位)、`rawTG`(CMovable 目标位+有无)、`rawPN`(Path.Count)。
- 复测（LOD/dorm 开、多 tick、frp、RAW_DEEP+RAW_DUMP）：跑到 tick 220454，HARD=0/SOFT=15。
  - 首分叉先后：**`rawPN` t=208218（Day 75 15:34）** < `rawNV`/`rawZ` t=208220 < `z` t=208222 < `rawTG` t=208254；`rawNF` 无分叉；`seedC/rngS/ordB/dorm` 无分叉。
- 解读：
  - **最早是“路径点数”变化**（某个僵尸在某一端弹出了路点/重算路径，另一端没有），2 tick 后原生速度才变、再后来目标变。→ 首因在 **CMovable 路点处理/路径**。
  - `entity.HashCode` 经查是 `(int)ID`（同步），相位本身确定；与 5B 门控 `CheckMovableFrameGate=(IAIterationInt+HashCode)%(iteration>>1)` 也是确定的。
  - 路点弹出受 5B `_activeSequentialSkipStep`（本 tick 是否跳过该实体）门控，而跳过决策依赖 `_fastInspectZombie` 的 `stateMask`（Urgent/AttackCC/**HasGoalOrTarget**：Watcher.Target/BData/WasAttacked）——这些**尚未被指纹覆盖**，是最可能的“skip 决策两端不同”的来源（感知/watcher/targeting）。
- 未定位到可确定修复点 → 按计划转 `TABCOOP_PARALLEL_WORKERS=1` 查竞态（同样的深度指纹）。

## 28. WORKERS=1 仍漂（更早）→ 非多线程竞态

- 测试：失败配置 + `TABCOOP_PARALLEL_WORKERS=1`（单 worker）+ 深度指纹；跑到 tick 222590。
  - host `HARD=2 / SOFT=4 / TRANS=62`，221544 自动重载；client DriftOnset。
  - 首分叉：**`rawPN`/`rawNV`/`rawZ` 同在 t=201602（Day 73 00:33）**；`rawTG` 201952、`rawNF` 202316、`ordB` 202317、`rawU` 203815、`dorm` 204337；`seedC`/`rngS` 无分叉。
- 结论：
  - **单 worker 并不消除漂移，反而更早** → **不是多线程竞态**（点1排除；与用户印象一致）。
  - 非 RNG、非多线程；`all-off` 又 bit-exact → 缺陷在 **LOD/dorm 跳过机制所依赖的输入**，且与线程数无关。
  - 最可能的未覆盖输入：`_fastInspectZombie` 的 `stateMask`（UrgentActive/AttackCC/**HasGoalOrTarget**：Watcher.Target / BData 目标 / WasAttacked）与/或 `bodyAtRest` 原生速度读取。这些决定 5A/5B 是否跳过 → 影响 CMovable 路点弹出/路径（`rawPN` 首变）。
- 备注：onset 波动大（不同轮 Day 73 00:33 / Day 73 15:29 / Day 75 15:34）→ 时序/顺序敏感，非固定种子事件。
- 下一步（建议）：给每只僵尸逐 tick 指纹 `stateMask`（Urgent/AttackCC/HasGoalOrTarget 位）+ `Watcher.Target`(id)/`WasAttacked`/`BData` 目标(id) → 判断“跳过决策输入”是否在 `rawPN` 之前就两端不同。若是 → 感知/watcher 确定性问题；若否 → CMovable 路点弹出本身。

## 30. 关闭 60-tick dorm 停放（refresh=1）仍漂 → 60-tick 不是触发点

- 新增 `TABCOOP_DORM_REFRESH_TICKS`（默认 60；`DormantRefreshTicks` 改为可配置）。设 `=1` 时 `%1==0` 恒真 → `bodyAtRest && !refresh` 永假 → **5A 停放不再发生**（DormFP `park=0 dormant=0`），但 dorm 标志仍开（`ShouldSuppressFarFieldIdleRoam` 仍生效）、5B 仍开。
- 测试（refresh=1、5B 开、async 关、quant1024 默认、多 tick、frp）：跑到 tick 222490。
  - **仍漂**：host `HARD=2 / SOFT=15 / TRANS=17`。
  - 首分叉：`rawPN` 202694、`rawNV/rawZ` 202695、`z` 202697、`rawTG` 203496、`rawU` 206390、`rawNF/ordB` 206694；**`dorm` 无差异（无停放）**；`seedC/rngS` 干净。
- 结论：
  - **不是 60-tick dorm 停放触发的**（关停放仍漂，且同样“路径先、速度随后”）。
  - 剩余漂移来自 **5B 行为 LOD** 和/或 **dorm 开启下的 `ShouldSuppressFarFieldIdleRoam`（远场空闲漫游抑制，dorm 开即生效，与停放无关）**。两者共同作用于 **漫游目标获取/路径（`PickRoamingCell`/`ZXBehaviour.Run` → `tg`/`pn`）**。
  - 这也**统一解释了 5A-only 与 5B-only 都会漂**：都改写了“漫游目标/路径”，而非停放本身。
- 下一步：把 `ShouldSuppressFarFieldIdleRoam` 也做成 env 开关，做 `5B off + roam-suppress off` vs `5B off + roam-suppress on` 对照，确认它是否是 5A 侧漂移的来源；并给“漫游目标获取”加逐 tick 事件日志。

## 32. CMovable 静态审查：IsIAFrameModule 是确定性的；新嫌疑=异步寻路请求时机

- **更正**：`DXVision.DXEntity.IsIAFrameModule(int iteration)` 的实现是
  `iteration<=1 ? true : (DXGame.Current.IAIterationInt + HashCode) % (iteration>>1) == 0`；
  `DXComponent.IsIAFrameModule => Entity.IsIAFrameModule`。`IAIterationInt` 同步、`HashCode=(int)ID` 同步 → **确定性**；与 mod 的 `CheckMovableFrameGate` **完全等价**（仅多一个 5B skip 短路）。
  - 另有 `IsDrawingFrameModule` 用 `DXScene.Current.Render_Iteration % iteration`（渲染帧、非确定），但**游戏里没有任何调用**（Grep 为空）→ 无关。
  - ⇒ 之前“CMovable 里未替换的 IsIAFrameModule(...) 帧制调用导致非确定”的假设**推翻**；这些 cadence 门（4/30/60/120/36×/2×/600×/360×）都是确定性的。
- CMovable 路径变化来源：
  - 路点弹出/平滑：`IsIAFrameModule(2 * cellSize)` 等；
  - **重寻路**：`CMovable.#=zUPt0E_k=(...)` 通过 `DXWorldGrid.PathFindingRequest`（`Status` = Computing/Computed/Finished/Cancelled）**异步**完成后再应用；还有 `DXWorldGrid.PendingPathfindingCount > 10 && !(is Human) → return` 的**全局节流**；以及 `IsFreePath/IsFreePhysicPath`（读物理世界）；
  - 卡住检查：`IsIAFrameModule(600×/360× cellSize)`。
- **新嫌疑（最符合现象）**：**异步寻路请求的完成时机/队列**——同一实体在新路径“就绪(Finished)”的 tick 若两端不同（受后台寻路线程/节流计数/跨帧影响），就会“路点/路径点数先变、速度/位置后变”，且与 LOD skip 集合、RNG 都无关，也解释“响应有时有有时没有”的手感与 WORKERS=1 仍漂。
- 下一步：
  1. 逐僵尸指纹**路径内容哈希**（`rawPW` = Σ Mix(waypoint 坐标)，非仅 Count）→ 看是否 Path 内容比 Count/位置更早分叉；
  2. 记录**寻路请求事件**（id/tick：enqueue、Computing、Finished、应用）→ 看同一实体路径“就绪 tick”是否两端不同；
  3. 核查 `DXWorldGrid` 寻路队列是否被 mod **按 tick 串行化/确定**（`PendingPathfindingCount` 与 request 完成顺序）。

## 33. 路径事件逐实体日志：同一 tick 同一实体，两端拿到**不同路径**（8 vs 6 点）

- 新增（`TABCOOP_RAW_DEEP=1`）`rawPW` = 僵尸路点**内容**哈希；`TABCOOP_PATH_TRACE=1` → `TABCoopMod.pathtrace_<role>.log`（每条：`tick id 路径点数 内容哈希`，路径变化时记）。
- 开跑前校验补丁：两端 `All Harmony patches applied. Classes OK=203, failed-tolerant=0`、`Transpiled CMovable.OnUpdate frame gate … replaced=1`（确认加上）。
- 结果（LOD/dorm 开、多 tick、frp，到 tick 220450）：
  - `rawPW` 与 `rawPN` **同在 t=206981（Day 75 03:47）**首分叉；`rawNV/rawZ` 206982（+1），`rawTG` 217680，`rawU` 无分叉。
  - pathtrace 首差异：**tick=206981，id=8434702389226766338** → Host 路径 **n=8**（h=5F42…），Client **n=6**（h=6934…）。**同一 tick、两端不同路径。**
- 解读（两种，均指向“寻路请求/worker 确定性”）：
  1. 对**相同输入**（同 tick、同实体、位置/目标相同——rawTG 到 217680 才分叉、rawZ 206982 才分叉），寻路算法给出**不同解**（worker/`PathFinderFast` 实例状态/tie-break 非确定）；
  2. 两端在**不同 tick 发起寻路请求**（异步/后台），世界快照略不同 → 不同路径，只是都恰在 206981 应用。
  - 二者都与 LOD 选谁、RNG 无关；与“多 tick/帧 时后台寻路来不及/排队不同 → 响应时有时无”的直觉一致。
- 下一步（区分①/②）：
  - 记录**寻路请求发起 tick**（enqueue）与目标，和“应用/路径变化 tick”配对；
  - 审 mod 的寻路确定性：`_parallelPfs`（每 worker 一个 `PathFinderFast`）、`_fastFindPath8`、`ZombieMidpointCanceller`、`_exactPathCache`/flow cache 的状态复用与 tie-break 是否与 worker/线程相关。

## 34. 确认根因方向：PathFinderFast 对“相同网格+相同查询”返回不同 A* 结果

- pathfin 增字段：`src`(cache/flow/astar/unreach)、`q/qn`(实际 queryEnd/queryNear)、`tid`、`ver`、`gp1/gp2`(p1/p2 阻挡位)、`gh`(p1..p2 走廊 ±4 区域网格哈希)。
- 过滤 bit63/排除本地 `ver`(进程本地计数) 后的首个逻辑差异：
  - tick=**202347**，id=163653，cellSize1，`p1(181,224)→p2(256,259)`，mask=FFFF86FF，near=1，maxNodes=-1；
  - Host：pn=**18**，src=**astar**，hit=0，gp1=gp2=0，q=256,259，qn=0，**gh=3FC05131CED19FAF**；
  - Client：pn=**17**，src=**astar**，hit=0，gp1=gp2=0，q=256,259，qn=0，**gh=3FC05131CED19FAF（相同）**。
  - 本 run raw：rawPW=rawPN t=202348，rawNV/rawZ 202350，rawTG 203350（path 先）。
- 结论：
  - **不是网格**（gh 全同）、**不是输入**（p1/p2/mask/near/max/q/qn 同）、**不是 flow/cache/端点**（都 astar/miss/gp=0）。
  - 是 **`PathFinderFast`（mod 同步寻路用的共享 `pfArr[0]`）对相同 grid+query 返回不同路径**——典型来源：**内部状态/历史依赖**（open/closed/heap/g 分数复用未彻底 reset），或多个线程并发使用同一实例（竞态）。
  - **帧率/LOD/dorm 是放大器**：它们改变“每 tick 发起哪些请求、以什么顺序”，从而改变共享路径器的遗留状态/并发窗口 → 同一查询得到不同解。
- 修法方向（下一步，先做最小验证）：让每次查询**与历史无关**——查询前**重置 PathFinderFast 内部状态**（或每次用全新实例/每线程实例），并**串行化**（锁）；或完全走 mod 自身的确定性 A*/流场，不经共享 `pfArr[0]`。先做“查询前 reset/串行”最小改动，看 rawPN 首分叉是否消失。

## 35. 修复验证成功：每查询用干净 PathFinderFast → 漂移消失

- 根因确认：`PathFinderFast.FindPath` 用 `mCalcGrid[].Status`(byte) 与 `mOpenNodeValue/mCloseNodeValue`(int，每次 +2、跨查询累计) 做搜索代 id；结果**依赖此前查询次数/顺序**。两端在本次查询前的寻路次数不同（被 LOD/dorm 跳过、多 tick/帧 改变）→ 代 id 相位/陈旧节点命中不同 → **相同 grid+query 得到不同路径（如 18 vs 17 点）** → 漂移。帧率/LOD/dorm 是**放大器**。
- 修复：`DeterministicPathfindingPatch` 中新增 `TABCOOP_PATH_FRESH_PF`（**默认开启**，`=0` 回退）。命中缓存 miss 时，用 `DXWorldGrid.CreatePathFinder(grid)` **为每次查询新建干净实例**（失败则回退共享 `pfArr[0]`），使结果只依赖 grid+query，与历史无关。
- 验证轮（LOD/dorm 开、多 tick、frp；补丁 `OK=203/failed-tolerant=0`、`replaced=1`；跑到 tick 220454）：
  - **`rawPW/rawPN/rawNV/rawZ/rawTG/rawU/z/ordB/seedC/rngS` 全程无分叉** → **模拟零漂移**。
  - pathfin：≤tick 220447 逻辑请求两端全同；仅 220448–220454 收尾处 62 个请求集合差（`C=<none>`），raw 未受影响。
  - 速度与之前相当（~13min 到 220454），可接受。
- 含义：之前所有“帧率/LOD/dorm/量化 是放大器”的现象，都可由这一个**寻路器历史状态残留**统一解释；LOD/dorm/多 tick 只是改变查询序列，触发同一查询得到不同路径。
- 下一步：再跑 1~2 轮确认；评估正常游玩下每查询新建 PathFinderFast 的开销（必要时改为“复用但每查询重置搜索代 id/矩阵”以省分配）；确认后把 `TABCOOP_PATH_FRESH_PF` 默认行为固化到主线。
