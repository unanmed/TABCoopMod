# 26 — 自动同步重载后漂移调查（汇总，2026-12-03）

> 目标：定位“快照/自动同步重载后，即使完全空转也会漂移”的根因。
> 本文件为**唯一**汇总文档（原 26–30 已合并归档），只记录关键信息；新发现请追加到本文。

## 0. 结论速览

- **初始读档**大多干净（900 tick 全一致）；偶发 +411 tick 才由僵尸开始漂。
- **每次重载（自动同步或 F9 手动同步）后 +6~+8 tick 稳定开始漂**，实体数量一致、只有位置/速度变。
- 最早差异在**原生物理速度 `nv`**（native `cpBody.v`，偏移 0x30），而 `pos/pc/lpc/pp/mv/tgt/pn` 当时相同。
- 已排除：并行寻路/物理量化（`WORKERS=1` 仍漂）、async tick（历史测试仍漂）、原生 cpSpace 残留
  （两端重载都执行 `DXPhysicWorld.Clear` 重建）、ID/数量、抛射物首因、**相机→LOD**（见下）。
- 剩余嫌疑：**每帧/渲染耦合的模拟输入**——CSprite 动画状态（`AnimProgress`）喂给 CMovable 步态/跳跃力；
  以及物理子步（12Hz）在确定性模式下挂在 `SetCamera`/渲染上的相位/数量。

## 1. 关键时间线（天≈GameTime/84000；1 天≈84s）

| 运行 | 环境 | 初始 | HARD→重载 | 重载后首分叉 | 证据 |
|---|---|---|---|---|---|
| A 12-02 | 真 3 机+FRP | 240337 | 257820→ | ≈259860 | DELL 696 / Guang 8571 个 >0.001 |
| A | | | 263520→ | ≈264120 | 继续扩大 |
| B 12-03 01:02 | 本机双开 | 197208（干净） | 203160→203825 | +8（203833） | `u` 单位（SoldierRegular 9 个 max0.0995） |
| B | | | 219120→220822 | +6（220828） | `z`+`c`（WorkerA 1207 max1.59），`p`+17 |
| C 12-03 01:29 | 本机双开 | 197208（+411 僵尸漂） | 204660→205493 | +6（205499） | `u` 单位速度先差 |
| D 12-03 01:56 | 本机双开 WORKERS=1 | 197208（干净） | 218160→220492 | +6（220498） | `z`+`u`，**native nv 先差**；+68 真实位置漂 max0.886→~10 |

规律：重载后 +6~+8 tick 必漂；首类别随当时在移动的实体而变；抛射物更晚；数量一致。

## 2. 诊断构建（debug 分支 `debug/reload-fingerprint`）

- 重载后每 tick 打 `[ReloadFP]`（各类别 数量/顺序无关位置哈希 + dyn/mod/dorm/iter/async）。
- 前 30 tick 逐实体 `[ReloadFP-U]`（单位，含 `mv/nv/pc/lpc/pp/tgt/pn`）与 `[ReloadFP-Z]`（僵尸/尸体，`d`=死）。
- `[SnapshotHash] role=Host`、`[CmdTrace]`（玩家操作）。
- 关键含义：`nv` = 原生 `cpBody` 线速度（`NativePhysicsDirectAccessor.ReadVel`，偏移 0x30），是物理真正
  积分位置用的速度；`mv` 只是 managed 镜像。

## 3. 已排除的假设

- **相机→LOD**：`ZombieSimulationLodManager` 用本地 `_localCamSceneBounds` 跳过的分支**仅作用于
  `ZombieKind_CosmeticLocal`**（Colonist/Raven 等 `0x8000…` 本地装饰实体），不进模拟。相机位置不同
  不会导致模拟漂移。
- **原生空间残留**：两端重载都执行 `DXPhysicWorld.Clear -> reset cpSpace and DXPool`。
- **并行**：`TABCOOP_PARALLEL_WORKERS=1` 确认生效仍漂。
- **async tick**：此前实测仍漂（无精确指纹）。

## 4. 目前最强方向（待验证）

- **每帧/渲染耦合**：`UpdateSceneObjectParallel` 在渲染帧、只对本地相机可见实体更新
  `CSprite.CurAnim/TimeAnimationStart/AnimProgress`（`LockstepClock.cs:220/6762`）；`CMovable` 的
  步态加速度/跳跃读 `AnimProgress` → 渲染帧节奏/可见性差异会改变步态力 → native 速度。
- **物理子步**：物理 12Hz、逻辑 30Hz；确定性下 `UpdatePhysics` 挂在 `SetCamera`（`LockstepClock.cs:3955`，
  `AllowPhysicsThisFrame` 门控）→ 帧节奏可能改变子步相位/数量。

## 5. 下一步测试（简单、针对性）

- 测试：进游戏读档 → **仅移动视角**（此前已证明单独不会不同步）→ 在完全同步时按 **F9 手动同步**
  触发重载 → 空转观察。
- 判读：若重载后仍漂 → `SetCamera`/渲染帧耦合嫌疑升高；若不漂 → 也不能完全排除（只是支持度下降）。
- 静态可并行：追 `UpdateSceneObjectParallel` 动画状态写入是否可由逻辑 tick 决定；物理子步是否严格按
  逻辑 tick 固定；确认 `GetSelectionGroups` 不参与哈希/模拟。

## 6. 手动 F9（同步态）重载结果 — 2026-12-03 13:39

- 操作：读档后**只移动视角**，完全同步时按 F9 手动同步触发重载，然后空转。
- 结果：F9 重载 tick `200122`（gt=6,003,666 ≈ Day 72.5），两端 `[ReloadFP]` **900 tick 完全一致
  （firstDiff=none）** → **没有漂移**。
- 意义：`SetCamera`/渲染帧耦合嫌疑降低；“同步态重载”本身是干净的。
- **但存在混杂**：这次在 Day 72.5（较安静），此前漂移的自动同步都在 Day 79（最终尸潮、接触极多）；
  且 01:29 运行里**初始读档也会漂**（+411 tick 僵尸）。所以“没漂”不能完全归因于“重载前未发散”，
  也可能部分因为场景更轻。
- 因此当前两个并存方向：
  1. **重载未完全重置/恢复某些 sim 相关状态**，自动同步（从已发散态重载）把差异继承下来；F9（从同步态）
     干净。（用户倾向）
  2. 原生物理/接触在重载后、复杂场景下的固有非确定性（与“重载前是否发散”无关）。
- 若要区分（后续可做，不必现在盲目测）：在**同一重场景**（如 Final Swarm 附近、仍完全同步时）做一次
  F9 重载；若那时仍干净则强支持 1，若也漂则指向 2。

## 7. 待静态审计的“未恢复干净”状态（候选）

`ApplyDeterministicLevelBaseline` / `NormalizeMovablesAndPhysicsState` 只做了：实体/组件/物理体/格子排序、
ID 计数器、Level/GameState/Behaviour RNG 重种、路径缓存清空、managed 速度/力清零、时钟对齐、相机 intro
冻结、殖民者/驻军归一。**未覆盖**（可能被重载继承）：
- `CMovable` 内部：gait 因子、路径进度/索引、`PendingPathRequest`、卡住/转向累积（`TargetPosition`/`Path`
  本身在指纹里匹配，说明部分被保存/恢复）。
- `CSprite` 动画：`CurAnim / TimeAnimationStart / AnimProgress`。
- `DXPhysicBody`：managed `Velocity`、`PositionComputed / LastPositionComputed / PhysicPosition`、
  原生 `cpBody.v`/`f`（`NormalizeMovablesAndPhysicsState` 只清 managed 的 `PhysicVelocity/Force`）。
- 选中/编队：mod 主动捕获/恢复（设计如此），需确认不参与哈希/模拟。

下一步（静态）：反编译 `CMovable`/`CSprite` 枚举这些字段，确认 `.zxsav` 是否保存；对未保存且影响力/速度的
字段，在重载时做**确定性归一**（使重载结果完全由快照决定，而不依赖重载前的内存状态）。

## 8. CMovable / CSprite 字段静态审计（2026-12-03）

- 二者**未见自身 Read/Write/Serialize 方法**（存档序列化在别处/基类处理），故无法从类型直接判定
  哪些字段被存档保存；下面按“影响力/速度/步态/动画”的瞬时字段列出，作为“重载继承”候选。
- `CMovable` 候选（obf=混淆名）：
  - `#=zx1L3mWRqDcT7` `TargetPosition`（指纹里 `tgt` 匹配 → 可能被保存/恢复）
  - `#=zzsKawqw=` / `#=z9teJYIu8Eo6C` / `#=zdzxO_Le$3wwY` 路径列表（`pn` 只记 count，内容/索引进度未校验）
  - `#=z0l82Y9z76YJp58yPhQ==` gait 因子（步态力）
  - `#=ziMavkfK9ZJji` `PathFindingRequest`（待处理寻路）
  - `#=zLnAE$gO8EOG2` 缓存速度（mod 已在 `NormalizeMovablesAndPhysicsState` 重算）
  - 多个 `PointF`（`float.MinValue` 初值）转向/平滑态、多个 bool（stuck/waiting 等）
- `CSprite` 候选：
  - `#=zbBN4HvXVWuDv` `AnimProgress`（CMovable 步态/跳跃读它）
  - `TimeAnimationStart`（public int；动画开始时设为 `GameTimeInt - (int)ID % Duration`）
  - `#=za7pUzvqbWjrs` `SpriteAnimation`（当前动画）

### 建议的确定性归一（重载基线补充）

目标：让重载后的结果完全由“快照 + 确定性推导”决定，不继承重载前内存。
- `CSprite`：对所有 sprite 设 `TimeAnimationStart = GameTimeInt - ((int)ID % Duration)` 并重算
  `AnimProgress`（可复用 `CMovableSpriteProgressSyncPatch` 的反射字段）。
- `CMovable`：清 `PendingPathRequest`、重置路径索引进度/gait 到确定初值（或按 `TargetPosition` 重算）。
- `DXPhysicBody`：除 managed `PhysicVelocity/Force` 外，再清 managed `Velocity`、`PositionComputed/
  LastPositionComputed/PhysicPosition = Position`，并写原生 `cpBody.v/f = 0`。
- 若归一后自动同步仍漂，则剩余为原生接触非确定性（另议）。

## 9. 上游 v0.2.23 已针对此问题（2026-12-03 确认）

- 上游 `upstream/master` v0.2.23（提交 `a5c50a0`）新增重载归一化，正对应本调查结论：
  - 新 `ZXGameResetWorldStatePatch`（hook `ZXGame.ResetWorldState`，`#=zFi4bPug=`）：
    - Prefix：`InvalidateAllStage4Caches()`；
    - Postfix：`DXPhysicWorld.PostMethods.Clear()`、**`DXEntityPool.Clear()`**、`DXPool.Clear()`、
      `ZeroGameClockForWorldReset(DXGame.Current)`。
  - `ZeroGameClockForWorldReset`：`GameTime=0`、`IAIteration=0`、`IAIterationInt=0`、
    `LastGameTimeIAUpdate=0`、`LastGameTimeUpdatePhysics=0`。
  - `DXPhysicWorld.Clear` 补丁额外 **`DXEntityPool.Clear()`**（日志改为 reset cpSpace, DXEntityPool, DXPool）。
  - 扩展 `NormalizeMovablesAndPhysicsState`：`e.LastPosition = e.Position`；`body.Velocity = Empty`；
    `body.PositionComputed = e.Position`；`body.LastPositionComputed = e.Position`；多阵营下归一并
    `CMovable` 质量与快速跑步长。
- 我方版本（0.2.22 + 6p）**缺少以上**：只 `DXPool.Clear()`；无 `ZXGameResetWorldStatePatch`；无
  `ZeroGameClockForWorldReset`；`NormalizeMovablesAndPhysicsState` 只清 managed `PhysicVelocity/Force`。
  → “局内重载瞬态残留继承”问题**确实存在**。
- 机制解释（与实测吻合）：`DXEntityPool` 未清 → 池化实体/组件带旧瞬时态（CMovable gait/路径、CSprite 动画等）
  被重载复用；GameTime 未归零 + body/LastPosition 未对齐 → 重载后从“已发散”的旧状态继续；同步态重载
  （F9）因旧状态相同所以不漂。
- 建议移植（只取重载归一化，不含 v0.2.23 的 Workshop/多阵营等无关改动）：
  1. `DXPhysicWorldClearPatch` 加 `DXEntityPool.Clear()`。
  2. 新增 `ZXGameResetWorldStatePatch` + `ZeroGameClockForWorldReset`（hook `Method_ZXGame_ResetWorldState`，
     符号我们已有）。
  3. `NormalizeMovablesAndPhysicsState` 增加 `e.LastPosition=e.Position`、`body.Velocity=Empty`、
     `PositionComputed/LastPositionComputed=e.Position`（多阵营质量/步长块可选一起带）。

## 10. 已移植 v0.2.23 重载归一化（debug）

- 提交：`1aeb39b`（`debug/reload-fingerprint`），已 `install_mod.ps1` 装机
  （DLL SHA256 `07DF247CF07D0AC35B38C578739F3B21CEFE1B5F0A2566EDCD48FEB12BC605D1`）。
- 内容：`ZXGameResetWorldStatePatch`（ResetWorldState 前后清 PostMethods/DXEntityPool/DXPool、归零时钟）+
  `DXPhysicWorld.Clear` 加 `DXEntityPool.Clear()` + `ZeroGameClockForWorldReset` +
  `NormalizeMovablesAndPhysicsState` 增加 `LastPosition/Velocity/PositionComputed/LastPositionComputed`
  （及多阵营质量/步长）。
- 验证方式（用户自行启动，勿代启动）：用操作触发一次自动同步（从发散态重载），之后空转，看是否不再漂。

## 11. v0.2.23 重载归一化移植后的实测（2026-12-03 14:01）

- 补丁生效：日志出现 `DXPhysicWorld.Clear -> reset cpSpace, DXEntityPool, and DXPool`。
- 事件：初始 197208；HARD 225900 → 自动同步重载 229093（Day 82.8）；重载后无任何操作（CmdTrace=0）。
- **即时重载漂移已消失**：重载后 `[ReloadFP]` 900 tick（229093–229992）**全类别 firstDiff=none**。
- **但仍会在更晚处漂**：约 tick 233040（重载后 +3947 tick）开始，Host `PosDriftStats`/Client `DriftOnset`
  显示 `Type=Sniper/SoldierRegular`、`Missing=0`，max 4.89 → 15.77（233580）持续扩大；属玩家单位、战斗中。
- 结论：v0.2.23 移植**修掉了“重载瞬态残留导致的即时漂移”**（与之前 +6 tick 必漂相比明显改善），
  但**仍存在重载后较慢（数千 tick）的战斗期分歧**，可能是基础原生接触/求解器非确定性，或另一未归一状态。
- 下一步（诊断）：把指纹窗口从 900 延长到 ~5000–6000 tick（或重载后持续），以捕获 233040 附近的
  “首次分叉类别/实体/是位置还是速度”，再判断是否与之前的 native velocity 同因。

## 12. 指纹窗口延长（debug）

- 提交 `34714d2`（`debug/reload-fingerprint`）：`[ReloadFP]` 默认窗口 **900→9000 tick（~5 分钟）**，
  可用 `TABCOOP_RELOAD_FP_TICKS` 覆盖；聚合行每 tick，单位逐实体明细每 30 tick（全程）+ 前 30 tick 每 tick，
  僵尸明细前 30 tick，抛射物明细前 300 tick。
- 已装机：DLL SHA256 `716AD3EA8F7B5AA6206B417B3F980CA071D6881B4FF59C2975859D42630DF967`（未启动游戏）。
- 用途：配合“稳固防线存档 + 纯空转”长时间测试，捕获重载后 ~3 分钟的慢漂移（首次分叉 tick/类别/实体）。

## 13. 稳固防线 + 纯空转长测（2026-12-03 14:38）

- 日志：Host `..._143823_p68192.log`、Client `..._143824_p61344.log`。
- 事件：初始加载 tick 201049（Day 72.8）；**整局 HARD=0、AutoResync=0**（未触发自动同步，只有初始快照一次）。
- 指纹窗口 9000 tick（201049–210048，约 5 分钟）：
  - **僵尸/单位/尸体/抛射物/可拾取/建筑 全部一致**（`z/c/u/p/k/s` firstDiff=none）。
  - 但 `o`（other）**从第 1 tick 起就不同且持续**：Host `o=86`，Client `o=88`（Client 多 2 个“其他”实体，
    总数 8101 vs 8103）；非僵尸/单位/建筑/拾取/抛射物，疑似本地/装饰或被漏分类实体。需另行确认。
- **真正的漂移在窗口之外**：`DriftOnset Tick=220020`（Day ~78，加载后 ~10.5 分钟），首个实体
  `EntityId=170157 ZombieWeakC`，max 0.37；随后 `DressedA/WorkerB/MediumA` 扩散，max 到 ~13 格，
  `LifeDiff/Missing` 很小；仅 TRANSIENT/软漂移，未 HARD。与“结算时杀死感染/感染居民差几个”一致
  （真实但小幅的漂移）。
- 结论：这支持“**模拟本身在长时间空转下会缓慢漂移**”（约 10 分钟起、从既有僵尸位置微差开始），
  与重载/操作无关；5 分钟指纹窗口太短没覆盖到 onset。
- 下一步：无需重新编译，启动时设 `TABCOOP_RELOAD_FP_TICKS=18000`（10 分钟）即可覆盖 onset；另
  单独查清“other 多 2 个”的实体类型。

## 14. 新增 `[ReloadFP-O]`（other 明细）

- 提交 `d9c484b`（`debug/reload-fingerprint`）：重载后前 30 tick 额外输出 `[ReloadFP-O] id:Type:pos:team`，
  列出归入 “other” 的实体（非 抛射物/僵尸/尸体/玩家单位/可拾取/建筑），用于确认加载时客户端多出的 2 个实体。
- 已装机：DLL SHA256 `0BCF86566C4434FFAC96BD53F8973256337BE14297FA699ACE6175450B95AEE4`（未启动游戏）。
- 下次加载后对比两端 `[ReloadFP-O]` 即可看到具体类型/ID。

- 追加（提交 `b85c809`）：`[ReloadFP]` 默认窗口改为 **36000 tick（20 分钟）**（可用 `TABCOOP_RELOAD_FP_TICKS`
  覆盖）。已装机：DLL SHA256 `2E18EC0889BB60CD2603A836A57A8D30C8C3255060D0F83B04BE04E543E9BC72`（未启动游戏）。

## 15. 长测 2（2026-12-03 15:26）：出现自动同步，确认“模拟本身不稳定 + harpy 首漂”

- 日志：Host `..._152618_p54884.log`、Client `..._152617_p69908.log`。
- 事件：初始 201049；**HARD 220020**（`asyncEconFallback x6`）→ 自动同步重载 222135（Day 79.3）。
- 两端指纹 block0（201049–220025）首次分叉：`z` **203955**、`p` 207172、`c` 207177、`s` 217944、`u` 219750 → HARD 220020。
- 首次检测：`Tick 204060`，`ZombieHarpy`(id 184015) max 0.8993，随后 harpy 扩散（3→8→13…）。
  → 与最早“harpy 跳跃/动画相位”机制一致；说明**基础模拟（harpy 动画/步态）在长时间空转下不确定**。
- 对比上一次长测（14:38）：那次 9000 tick 内 `z` 全一致、到 220020 才漂；本次 203955 就漂。
  → **每次 onset 不一致**，坐实模拟本身存在不确定性（非重载残留单一原因）。
- `[ReloadFP-O]`：客户端多 2 个是**纯 `DXEntity`（Team 空）**：`6295666340459319004`(309.5,250.5)、
  `4937975582380884506`(288.5,267.5)。像装饰/道具/残留，非玩法实体（但保留观察）。
- 重载后 block1（222135–222672，仅 538 tick）全一致（测试结束较早）。
- 结论/下一步：重载残留（v0.2.23）已修；剩余是**基础模拟的 harpy 动画/步态不确定性**。下一步应针对
  `CSprite.CurAnim/TimeAnimationStart/AnimProgress` 是否随渲染帧/可见性两端不同而分叉，考虑把动画相位改为
  逻辑 tick 确定（或对 harpy 同步动画起始 tick），并延长僵尸明细窗口以捕获 204060 的 harpy 状态。

## 16. 用户澄清：视角完全一致仍漂；排除视角与实体哈希顺序

- 用户反馈：读档后两个实例**视角完全没动、完全一致**，仍出现漂移（Harpy 首漂）。
  → 基本排除“视角/可见性差异”作为原因。
- 另核实：`DXVision.DXEntity.HashCode=(int)ID` 且 `GetHashCode()` 直接返回 `HashCode`
  → `HashSet<DXEntity>`/`Dictionary<DXEntity,...>` 的迭代顺序由 ID 决定，ID 一致时确定；排除“实体哈希顺序”。
- 首漂类型两次不同（上次 `ZombieWeakC@220020`；这次 `ZombieHarpy@204060`）→ 进一步说明是**运行时不确定性**，
  不是某个固定实体/视图。
- 剩余候选（相机无关）：
  1. **渲染帧节奏（FPS）驱动的每帧逻辑**：`UpdateSceneObjectParallel` 是渲染帧更新 `CSprite` 动画状态
     （`CurAnim/TimeAnimationStart/AnimProgress`），若两进程帧率不同（前台/后台窗口），动画切换被检测到的
     逻辑 tick 可能不同 → 动画相位/步态力不同 → 僵尸位置漂移（与相机是否相同无关）。
  2. 原生接触/求解器或线程时序的非确定性（同机两进程）。
- 下一步诊断：针对首漂实体（harpy + 普通僵尸）记录 `CurAnim/TimeAnimationStart/AnimProgress/nv`，覆盖整个窗口，
  确认动画状态是否在首漂处先分叉；或直接把动画相位改成逻辑 tick 确定做修复尝试。

## 17. 动画日志 + 帧率限制测试准备（2026-12-03）

- 静态：`ZX.Entities.ZombieVenom`/`ZombieHarpy` 子类几乎为空（仅 `FactorDelayPathFindingPerformace` 等）；
  `ZombieVenomAttack` 也空；特殊逻辑在通用 `CMovable`(跳跃)、`CSprite`(动画)、武器/抛射组件里，静态难定位。
- 新增 `[ReloadFP-ANIM]`（提交 `e79d132`，已装机 SHA `B437B335…`）：每 ~1s 输出所有 **Harpy/Venom**
  （前缀 `*`）及 5 个普通僵尸采样：`id:Type:pos:nv:as=<TimeAnimationStart>:ap=<AnimProgress>`，
  用于确认动画状态是否先于位置/速度分叉。
- 帧率限制：已有 `TABCOOP_SIM_MIN_FRAME_MS`（每帧最低耗时 ms，模拟低 FPS 端）。可只给一个实例设大值
  （如 33≈30fps、66≈15fps、100≈10fps），拉大两端帧率差，观察不同步概率是否升高。
- 建议测试：一个实例正常，另一个设 `TABCOOP_SIM_MIN_FRAME_MS=66/100`，读稳固防线档、空转 20 分钟；
  对比 `[ReloadFP-ANIM]` 中 Harpy/Venom 的 `as/ap` 是否先分叉。

## 18. 限帧实例长测（2026-12-03 16:03）：帧率差 2x，明显更快不同步

- 日志：Host `..._160358_p60436.log`；Client 根目录 `TABCoopMod.manual.client.log`（被限帧实例）。
- 帧时间：Host `frame≈35–43ms`，Client `≈67–70ms`（`TABCOOP_SIM_MIN_FRAME_MS` 生效，约 2x 差）。
- 事件：初始 201049；**HARD 206280**（~2.9 分钟，全部 True）→ reload 206867；**PosDrift 220560**
  （MaxDelta 26.2, NearDrifted5=2572）→ reload 222098。**两次自动同步**。
- 指纹（block0 201049–206284）首次分叉：`z` **203077**（~1.1 分钟）、`u` 203852、`c` 203854、`p` 204108、
  `k` 204446。重载 block1（206867–220574）：`u` **+8（206875）**、`z` +31、`c` 206929、`p` 207276、`s` 218515。
  → 限帧下“重载即时漂”复现（等帧率时被 v0.2.23 修复为 900 tick 干净）。
- `[ReloadFP-ANIM]`：首个 harpy 差异 t=203358 为**位置/nv 差、as/ap 相同**；自 **203418** 起
  578 个 tick 出现 `as/ap`（TimeAnimationStart/AnimProgress）差异。→ 动画相位确实分叉，但**晚于**位置/速度。
- 结论：
  - **帧率差越大，不同步越快/越易**（本次 ~2.9 分钟即 HARD，等帧率时 ~10 分钟才 onset）。
  - 最早种子是**位置/速度（物理/时序）微差**；动画（步态/跳跃）是**放大器**，不是最初种子。
  - 物理步数早期两端相同（x23/24、pIter=7），差异更像物理/逻辑/渲染的**子步相位/时序**而非步数。
- 下一步：找“帧率敏感”的时序路径（物理子步相对逻辑 tick 的相位、`UpdatePhysics` 由 `SetCamera` 驱动、
  动画更新频率等）；可试 `TABCOOP_ADAPTIVE_PHYS_ITER=0` 或固定物理/动画相位来验证。

## 19. 首分叉实体 & ANIM 日志解读（run 16:03 限帧）

- 首个漂移实体（这次）：`Tick 203280` **ZombieDressedA**（id 184175，max 0.37，>0.001=2）；随后
  `Tick 204000` ZombieHarpy、`204180` ZombieWorkerA。→ **首个是普通僵尸（DressedA）**，不是 Harpy/Venom。
- 历史首漂类型各异：WeakC（14:38）、Harpy（15:26）、DressedA（16:03）、重载后常是单位 SoldierRegular（+8 tick）。
- `[ReloadFP-ANIM]`：
  - 分叉 tick 次数（按类型）：ZombieVenom 20923、ZombieHarpy 15604、ZombieGiant 391、WeakB 68、WeakA 48。
  - 各类型首次分叉：Harpy t=203358、Venom t=204048、Giant t=207286、WeakB t=218536、WeakA t=219136。
  - **首次 ANIM 差异都是“位置 + native 速度 `nv`”不同，而 `as`(TimeAnimationStart)/`ap`(AnimProgress) 相同**。
    例：Harpy t=203358 `nv=0.24,-0.13` vs `0.09,0.06`，as/ap 均相同；Venom t=204048 `nv=1.56,-0.25` vs `1.50,0.51`，as/ap 相同。
  - **首个 `as/ap` 分叉在 t=203418（Harpy）**：as Host=6100790 vs Client=6109599（差 ~8.8s），ap 仍 0.50。
    → 动画起始时刻分叉**晚于**位置/速度分叉。
- 结论：**seed 是普通僵尸的位置/速度（物理/时序）**；Harpy/Venom 的动画（跳跃/远程）是**下游放大器**，
  不是最初原因。Venom 的 `nv` 早期差得很明显（y: -0.25 vs +0.51），但那时动画状态仍相同。

## 20. 速度大小分析：多为“同速、不同方向”→ 更像目标点不同（非物理速度）

- 对 run 16:03 block0 (202950–206000) 的 ANIM 分叉对（698 个 entity-tick）统计：
  - **sameSpeed（|Δ|v|| ≤0.05 或 ≤10%）= 446（约 64%）**；
  - **方向差 ≥30° = 263（约 38%）**。
  - 例：Venom id166809 t=204048 Host |v|=1.580 (1.56,-0.25) vs Client |v|=1.584 (1.50,+0.51) —— **大小几乎相同、方向相反**。
  - Harpy 是跳跃单位，瞬时 |v| 会随跳跃相位变化，故不一定同速。
  - 其余 ~36% 大小不同：多见一端已停（|v|=0，到达目标）或跳跃相位差。
- 结合“无尸潮、僵尸几乎静止、仅少量与推图士兵作战”的观察：
  - **不是物理计算导致的速度跳变**（否则大小应普遍不同），而更像**少量活跃僵尸在两端选择了不同的目标/路点**
    （同速、不同方向；或一端先到达而另一端继续）。
- 方向推测：僵尸的 **wander/目标选择（AI + RNG）** 在两端不同；可能与 RNG 抽取顺序/帧节奏相关
  （若随机数在渲染帧/动画路径上被抽取，帧率差会移动流）。这也能解释为何平静期能撑很久、只有少数
  交战僵尸先出现“同速换向”的突然分叉。
- 下一步（建议）：
  1. 在 ANIM/Z 明细里加 `CMovable.TargetPosition`/路径（`tgt/pn`），直接确认分叉僵尸的目标点是否不同。
  2. 静态审计僵尸 wander/目标选择的 RNG 来源与抽取时机（是否按渲染帧抽取、是否重种、是否与其他流共享）。

## 21. 游走随机数机制（静态）+ 新增 ROAM/ANIM 目标日志

- **游走目标代码**（`ZXBehaviour.#=zxLay8zPafKGD` 节点委托）：
  `x = DXBehaviour<BData>.GlobalRandom.NextSign()*NextFloat(MinRoamingDist, MaxRoamingDist+1)`，`y` 同理，
  相对当前格偏移。
- **随机数实际是“按实体作用域化”的**：`genrand_uint32` 补丁（`LockstepClock.cs:7079-7086`）在非渲染流且
  有 `ZXBehaviour.Run` 作用域时，把任意 `DXRandom` 的抽取替换成
  `TryNextScopedRandomUInt` = `hash(entityId, domain, seed, **tick**, **drawIdx**)`。
  → 与遍历顺序/共享流无关，但**依赖 tick 与 drawIdx**。
- **Run（含游走抽取）是否执行**由跳过判定决定：
  - `ZXBehaviourRunRngScopePatch.Prefix`：`ShouldSkipZombieBehaviourThisTick`（目前仅 `_activeSequentialSkipStep`）。
  - `ZombieSimulationLodManager.UpdateEntitySlotInDeterministicLoop`：Stage5A 休眠（`bodyAtRest = 原生 vel² < 0.0025`
    且非 `phase%60` 刷新 tick）、Stage5B LOD（`phase%6`/`&7`）会直接跳过 `InvokeEntityUpdate`（即不跑 Run）。
  → 若两端某实体的“跳过/刷新”tick 不同，则游走抽取的 `tick` 不同 → **目标格完全不同**（同速、不同方向、突然跳变）。
- **新增日志**（提交 `b9553c9`，已装机 SHA `09D51346…`）：
  - `[ReloadFP-ROAM]`：每次 `PickRoamingCell.OnOpen` 记录 `t/id/Type/pos/v2/bt/目标格`，**仅重载后前 9000 tick**。
  - `[ReloadFP-ANIM]` 扩展：加 `v2`、`bt`(bodyAtRest)、`tgt`(CMovable 目标)、`pn`(路径点数)。
- 下一步：用这些日志确认“同一僵尸是否在不同 tick 选游走格/目标不同”，以及跳变时 `bt`/`tgt` 是否先变。

## 22. 游走 tick 差值量化：多为大差值，但**晚于**首次位置漂移（下游）

- 本次 run 17:03（HARD 219840→reload 221936）。共同游走实体 4435。
- 首次游走目标不同 28 个；|Δtick|：min 0、max 1440、avg 418.5。
  - 分桶：≤10:4、11–60:2、61–120:2、**>120:20**；Δt%60 不集中（非单纯 60-tick 休眠边界）。
  - 例：Venom dt=924、Harpy dt=432/1396、WeakC dt=1026/1440、DressedA dt=10/202/250…；另有 3 个 dt=0 但目标不同（drawIdx/状态差异）。
- **完整游走序列**（每实体 tick 集合的对称差）：342 个实体出现游走 tick 分歧；**最早 203167**；
  且 **0 个早于 202740**。
- 而**首次位置/速度漂移在 Tick 202740**（Host PosDriftStats / Client DriftOnset：`ZombieWorkerA`，max 1.81）。
- 结论：**游走 tick/目标分歧是下游结果，不是根因**（最早游走分歧 203167 晚于首次移动分歧 202740）。
  动画分歧（Harpy 203358+）同样在下游。真正 seed 是 **~202740 的移动/路径分歧（WorkerA）**。
- 因此“让游走随机数去 tick 依赖”只是表面修复；真正要查的是 **~202740 那只 WorkerA 为何移动/路径不同**：
  很可能是 **CMovable 的 Path/TargetPosition/路点（寻路结果）** 在两端不同或在不同的 tick 重算。
- 下一步：对“有路径的僵尸”加日志（`[ReloadFP-PATH]`：tick/id/type/pos/target/pathCount/pathHead/pathProgress），
  重点看 202740 前后的 WorkerA 及其它首批分叉僵尸的路径/目标是否不同。

## 23. 新增 `[ReloadFP-TGT]`（所有目标/路点变化）

- 提交 `47e8962`（debug，已装机 SHA `F6D19E1C…`）：对僵尸/单位，每 30 tick（1s）采样
  `CMovable.TargetPosition + Path.Count + Path[0]`，**仅在目标/路径变化时**输出：
  `[ReloadFP-TGT] t=<> id=<> Type=<> pos=<> tgt=(x,y|-) pn=<> head=(x,y|-)`，覆盖重载后前 6000 tick（~3.3 分钟）。
- 目的：确认**目标/路点变化**是否早于首次位置漂移（上轮首个位置漂移在 Tick 202740 WorkerA），
  从而判断根因是“随机目标/移动方式选择”还是单纯物理漂移。
- 判读：
  - 若 202740 之前出现某僵尸（如 WorkerA）的 `[ReloadFP-TGT]` 目标/路径两端不同 →
    支持“目标/路点选择是根因”。
  - 若目标/路径在位置漂移前完全一致、之后再分叉 → 目标选择是下游，seed 仍是物理/时序。

## 24. 僵尸生成速率分析（首漂前后 + 生成高峰）— 关键发现

- 位置：首漂僵尸在**世界 (214,187)/512**（约中心偏上、略偏右，屏幕≈(275,200)）。用户指出该处对应存档里一个
  **厄运小屋(Doom)**：周围噪声大时会生成僵尸；读档后推图士兵继续骚扰 → 噪声 → 刷怪。
- 用 `[ReloadFP]` 每 tick 的僵尸数 `z=` 求净变化（`net60=z(t)-z(t-60)`，`grossPos`=窗口内正增量之和）：
  - 201349: net −73；201649: net **−256**；201949: net −211（尸潮被清，快速下降）
  - 202249: net −21；202549: −27；202849: **−4**；203149: **−1**（gross +9~+11）→ **明显变慢/持平**
  - 首漂 202717（Day 73 11:10）正好落在“由快速下降转为持平、开始持续小量生成”的转折点
  - 205789: net **+135**（gross +139）；单 tick 尖峰 205745–205759（+30/+28/+18…）
  - HARD 206340（Day 74 ~16:05），紧跟 205745 的大生成高峰（~20 秒后）
- 时间锚点：读档 201049=Day 72 19:17；首漂 202717=**Day 73 11:10**；大生成高峰 205745=**Day 74 16:01**；
  HARD 206340=**Day 74 ~16:05**；重载 206936=Day 74 21:45。
- 结论：
  1. 首漂附近**没有大爆发**，但存在**持续涓流刷怪**（Doom 噪声触发）：净下降从 −211/−256 收敛到 ≈0，
     gross +9~+11/60。
  2. 真正的一波**大生成高峰在 205745（Day 74 16:01）**，约 20 秒后触发 HARD（206340）——后期刷怪/战斗把
     已累积的漂移推成硬不同步。
  3. 即：Doom 小屋在士兵骚扰下持续/阶段刷怪，与首漂（Day 73 11:10）和大 HARD（Day 74 16:05）都相关；
     后续应把“新僵尸生成/实体创建”视为重要诱因之一（会扰动 ID/RNG/更新调度）。

## 25. Doom 刷怪坐标使用全局 RNG + ReloadFP 增加 RNG 流指纹（静态结论）

- `ZX.Components.CUnitGenerator`（Doom/感染巢的刷怪组件）在 `#=zzHXxhbjNa0Zf()` 中：
  - 生成数量：`new DXRandom(generationRequest.GenerationSeed)`（固定种子，确定性）。
  - 生成坐标：`dXEntity.Position = @this.GetRandomPoint()`（`@this = base.Entity.Area`，RectangleF）；
    且 `MaxCellDispersionGeneration` 分支用 `GetRandomPoint(0f, new DXRandom(seed))`。
- `DXVision.DXExtensions_Rectangle.GetRandomPoint(this RectangleF, float margin=0, DXRandom rand=null)`：
  **当 `rand==null` 时用 `DXRandom.Global`**。故普通 Doom 刷怪坐标来自**全局共享流**（顺序相关）。
- mod 已把 `DXRandom.Global` getter 按上下文重定向：逻辑/加载→`GetSyncedGlobalRandom()`，
  物理线程→`GetAuxGlobalRandom()`，音频/VFX/渲染→`GetRenderGlobalRandom()`（LockstepClock.cs:2838）。
  刷怪在逻辑 tick 内，应走 synced 流；但 synced 流是**单一顺序流**，任何消费者抽取次数不同都会整体平移。
- 关键风险：刷怪的 `while(num7<=200)` 重试循环（`IsCellAvailable` 失败就再抽一次坐标）会因**占位/实体状态
  细微差异**改变重试次数 → 平移 synced 流 → 后续所有 spawn/全局 RNG 消费者一起漂移，形成正反馈。
- 已加仪器：`[ReloadFP]` 每 tick 新增 `rngS=`/`rngA=`/`rngR=`（synced/aux/render 三条流指纹，只读不推进）。
  可定位**哪条流先分叉**：若 `rngS` 先于位置漂移分叉 → 全局流消费差异（刷怪/逻辑）是根因；若位置先于 `rngS`
  → 物理/碰撞顺序是根因。构建已安装（RNG 指纹版），待实机测试。

## 26. 建筑受损/感染音效核查（AudioDiag）— 关键发现

- 音效来自 `AudioDiagnosticsPatch` 的 `[AudioDiag]`（记录 tick/method/实体/位置/syncFp）。
- **建筑被感染** `InfectionBuilding_Small/Medium*`：仅出现在 **t≈219035–220995**（首次 HARD 206340 与重载之后），**不在首漂 202717 附近**。
- **建筑被毁** `Explosion_Small/BigBuilding*`：
  - Client：**t=201384/201518/201924**（DoomBuildingSmall）、**204796/205128**（DoomBuildingMedium）。
  - Host：**完全没有** Doom 建筑爆炸音；Host 首次 `Explosion_SmallBuilding` 在 **218543/218637/218803**（作用在 WallStone）。
- **建筑被攻击/受损警报** `Officer_InfectedAttackingBuildings/Walls`：仅 Client，**t=207610 / 208124 / 209031**（均在首次 HARD 之后）；Host 无。
- 但同 tick `[ReloadFP]` 对比：**结构 `s=` 计数/哈希两端完全一致**（772→770→765…），说明**建筑销毁/受损本身同步**；
  差异是 **Host 不播放/不记录这些音效**，最可能是**本地相机/听者位置不同导致的音频裁剪**（Client 在推 Doom、镜头在此；
  Host 镜头不在），属本地表现差异，不直接改模拟。
- 首漂 202717 的同 tick 首个分叉：**`z`（僵尸）哈希分叉** + **`mod` 1380 vs 1379（1 个物理体状态差）**；
  `s` 仍一致，`o` 恒定差 2（已知 client-only `DXEntity`）。→ 首漂是**僵尸位置+1 个 body**，非建筑音效触发。
- 结论：建筑受损/感染音效**存在但不在首漂时点**；Host 缺失更像相机裁剪而非模拟分叉。Client 独有的建筑爆炸音与
  `+2 DXEntity` 提示**本地 VFX 路径可能生成 client-only 实体**，值得后续检查其是否进入模拟/空间查询。

## 27. 建筑摧毁/感染刷僵尸的确定性漏洞（SpawnInfectedUnits → finish-frame → Render RNG）

- 反编译 `ZX.Entities.ZXEntity.SpawnInfectedUnits()` 确认两条触发：
  1) `ConvertibleInZombie && Life.DiedByZombie`（被僵尸摧毁时放出单位）；
  2) `Infectable`（建筑被感染时放出单位，数量含 `ExtraUnitsWhenInfected`）。
  墙不可感染/不可转换→不刷；Doom/可转换建筑被摧毁→刷；普通建筑被感染→刷。
- 刷怪通过 `DXGame.Current.InvokeOnFinishFrame(delegate{...})` **延迟到帧末**；内部用
  `source.RandomElement()`（DXLinq → `DXScene.GlobalRandom`）和 `position.GetRandom(base.Radius)`
  （PointF 扩展 → `DXRandom.Global`）。
- `DXGame.InvokeOnFinishFrame(a)` = `PostMethods_OnFinishFrame.Invoke(a)`。
- `LockstepClock` tick 末 drain `PostMethods_OnFinishFrame.ExecuteAll()` 时设 `InDeterministicContext=false`、
  `LogicThreadId=0` → `DXRandom.Global`/`DXScene.GlobalRandom` getter 落到 **RenderGlobalRandom（帧相关）**。
  于是建筑被毁/被感染刷出的僵尸**类型/位置依赖本地渲染帧计数** → Host/Client 不同 → 漂移。
- 与现象吻合：墙不刷；Doom 被摧毁刷；10 分钟后靠**建筑感染（Infectable）**仍能触发（日志 `InfectionBuilding_*`
  在 219035+）；15fps 放大帧差更易漂。
- 修复：新增 `BuildingInfectionSpawnDeterminismPatch`——在 `SpawnInfectedUnits` 执行期间给其排队的 finish-frame
  回调打标记，执行时包 `LockstepClock.RunInDeterministicContext(...)`，使 spawn 的 `RandomElement/GetRandom`
  走 synced 流；`[InfSpawnDet]` 每 tick 至多一条日志便于验证。已构建安装，待实机测试。

## 28. 第二轮验证：建筑摧毁与渲染帧耦合（补丁未生效 + drain 修复）

- 本轮（18:59 日志）已含 `rngS/rngA/rngR` 指纹。结果：
  - **`rngS`、`rngA` 全程无分叉**（synced/aux 流一致）；`rngR`（渲染流）t=202390 才分叉。
  - **`z`(位置) t=202227 先分叉**、`mod` t=202265 → 位置先漂，RNG 后分（渲染 RNG 非首因）。
  - `s`(结构) t=218508 分叉：Host 762 / Client 763，持续 ~22 tick 后 Client 也变 762 → **销毁时点差 ~22 tick**。
  - HARD t=206220（Entity=True 实体集也差）。
- **上一版修复未生效**：`[Harmony] Skipped patch class BuildingInfectionFinishFrameDeterminismPatch:
  HarmonyException: Patching exception in method DXVision.DXGame::InvokeOnFinishFrame(System.Action)`
  → `InvokeOnFinishFrame` 无法被 Harmony 改写；本轮等于旧行为（`InfSpawnDet`=0 也是此原因）。
- 摧毁/渲染耦合证据：
  - 首漂 202227 前 175 tick，Client 记录 `Explosion_SmallBuilding` on **`DoomBuildingSmall(100011)`**（t=202052，位置 219.5,195.5）。
  - `ZX.Components.CLife` 死亡处理大量使用 `InvokeOnStartFrame`/`InvokeOnFinishFrame`，`OnSceneRemoved`→`RemoveFromScene`；
    且 `CLife` 中有 `SceneObject.IsPixelAreaVisible`/`Opacity` 等**视角相关**判断。
  - 故“摧毁”本身通过帧初/帧末回调与渲染帧边界耦合，且部分判断依赖视角。
- 采用**不依赖 Harmony 改写 `InvokeOnFinishFrame`** 的修复：tick 末 drain 时让 `PostMethods_OnFinishFrame`
  与 `PostMethods_OnStartFrame` 在 `InDeterministicContext=true` 下执行（`OnSafeLogicAndDrawing` 仍非 det）。
  这样死亡/刷怪回调里的 `DXRandom.Global`/`DXScene.GlobalRandom` 走 synced 流。已构建安装（SHA 0387B8A5…），待测。

## 29. 第三轮验证：drain det 生效但仍漂；补 `_syncedSceneRandom` 指纹

- 19:24 轮（未移动相机，已含 drain det 修复）：
  - 首漂 **t=203555**（上轮 202227），HARD **t=219540**（上轮 206220）→ drain det 有效**推迟**但未根除。
  - **`rngS`/`rngA` 仍全程一致**；`rngR` t=203674（晚于位置 203555）→ 仍位置先漂、RNG 后分。
  - 首漂实体 `ZombieWorkerB`，MaxDelta≈2.46。
  - `o`（other，含 Doom 建筑）逐 tick：Host/Client 差值保持 +2（t=205102 瞬时 +3，疑为 client-only 爆炸/VFX 实体，随即恢复）→ **Doom 建筑销毁本身是同步的**；Host 不播爆炸音只是相机裁剪。
  - `s`（结构）t=218102 分叉（H 761 / C 762）→ 后段仍有销毁时点差（疑为前序漂移的后果）。
- 关键盲点：`DXLinq.RandomElement()` 用的是 `DXScene.GlobalRandom` → det 下走 **`_syncedSceneRandom`**，
  而此前只指纹了 synced/aux/render 三条，**没有指纹 `_syncedSceneRandom`**。已新增 `rngSc=` 到 `[ReloadFP]`。
- 已构建安装（SHA 见聊天），待测：若 `rngSc` 先于/与位置同时分叉 → 场景 RNG 是根；若 `rngSc` 也始终一致 →
  根因在物理/更新顺序/寻路，而非任何 RNG 流。

## 30. 第四轮验证：RNG 全部排除，根因转向物理/更新顺序

- 19:45 轮（含 `rngSc` 指纹）：
  - **`rngS`/`rngA`/`rngSc` 全部全程无分叉** → synced、aux、synced-scene 三条确定性流一致，**RNG 可彻底排除**。
  - `rngR`(渲染) t=201114 即分（视角不同，属正常、且隔离）。
  - **`iter`(物理子步) 全程一致=10** → 不是子步数差异。
  - 首漂 **t=202622**：`ZombieWeakA`，MaxDelta≈0.156（很小），随后 202980 已 47 个、203160 已 82 个 → 小误差快速扩散。
  - `mod` t=202852、`dyn` t=203077、`dorm` t=203651，均**晚于**位置 → 是后果，不是首因。
  - `s`（结构）本轮无分叉；HARD t=206220（`Entity=False`，纯位置）。
- 结论：**不是 RNG、不是物理子步数**；是**物理/更新顺序的数值差异**（body/entity/grid 列表顺序，或 dormancy 反馈）。
- 下一步：加**顺序敏感指纹**（`_Entities`/`DXPhysicWorld.Bodies` 按列表顺序的 ID FNV），确认顺序是否在 202622 前分叉；
  若顺序分叉，修复方向是**在实体/物理体增删后按 ID 规范化重排**（当前只在读档时排序，运行期是追加）。

## 31. 顺序敏感指纹 ordE / ordB（诊断 A）

- `[ReloadFP]` 新增：
  - `ordE=`：按 `DXGame.Entities` 列表顺序对实体 ID 做 FNV（跳过 null/disposed/local-UI）。
  - `ordB=`：按 `DXPhysicWorld.Bodies` 列表顺序对 `GameEntity.ID` 做 FNV（跳过 local-UI）。
- 目的：类别哈希是**顺序无关求和**，无法判断物理/更新迭代顺序是否分叉；`ordE/ordB` 可检测增删导致的顺序差异。
- 判读：若 `ordE` 或 `ordB` 在首漂（上一轮 t=202622）**之前/同时**分叉 → 证实顺序问题；
  若二者也一直一致 → 顺序不是根因，需转向其它数值路径。已构建安装（SHA 7238586F…），待测。

## 32. 第五轮（ordE/ordB）：顺序不是根因

- `[ReloadFP]` 增 `ordE`/`ordB` 后结果：
  - `ordB`（`DXPhysicWorld.Bodies` 顺序）首次分叉 **t=202985**，**晚于**位置 `z` t=202707 → 物理体顺序不是首因。
  - `ordE` 从读档 t=201049 就分叉，因两个已知 client-only 实体被计入（污染）；但 body 顺序相同 → 顺序基本排除。
  - 仍：`rngS/rngA/rngSc` 全一致、`iter` 全一致；HARD t=206280（Entity=False）。
- 结论：首因既不是 RNG、不是物理子步数、也不是物理体/实体顺序；落到**单实体的更新/休眠(LOD)跳过决策**，或未被覆盖的网格/组件迭代路径。
- 下一步建议：给"休眠/跳过集合"加**无序指纹**（按 dormant ID 的 FNV），看该集合是否在首漂前分叉；若分叉 → dormancy 根因。

## 33. 刷怪时机调用路径（静态确认）——入场由渲染帧驱动

两条刷怪路径，真正 AddToScene 都被推迟到帧边界：
- **Doom（CInfectionNest → CUnitGenerator）**：
  `CUnitGenerator.#=zzHXxhbjNa0Zf()`（逻辑 tick，`IsIAFrameModule(GeneratorSpeed)` 判定）
  → 建 unit 加入内部 list → `DXGame.InvokeOnStartFrame(#=zAZJ4tgeYrmPb...)`；
  回调里 `for(...) unit.AddToScene();` 并置 `#=zMwkvE_GtpeRV=true`（**闸住下次刷怪直到本次入场完成**）。
- **建筑感染/被毁（#=z5GPRaBw= → ZXEntity.SpawnInfectedUnits）**：
  感染事件 → `building.SpawnInfectedUnits()` → `DXGame.InvokeOnFinishFrame(delegate{...AddToScene...})`；
  同处播放 `SoundsOnInfection`（即 `InfectionBuilding_*`，被相机裁剪）。

引擎侧（DXVision.DXGame）：
- `InvokeOnStartFrame(a)` → `PostMethods_OnStartFrame.Invoke(a)`；`InvokeOnFinishFrame(a)` → `PostMethods_OnFinishFrame.Invoke(a)`。
- **`OnRender()`（渲染帧）** 里依次：`StartFrame(); PostMethods_OnStartFrame.ExecuteAll(); RenderFrame(); FinishFrame(); PostMethods_OnFinishFrame.ExecuteAll();`
- `SetCamera()` 里：`WaitForGameLogic(); ...; PostMethods_OnSafeLogicAndDrawing.ExecuteAll(); OnStartFrame();`
- 即：**两个帧末/帧初队列由渲染帧（OnRender）执行**，原生就是帧率相关。

- `DXEntity.IsIAFrameModule(n)` = `(IAIterationInt + HashCode) % (n>>1) == 0`（逻辑 tick 确定性）；
  刷怪**判定**确定性，但**入场 AddToScene 与 CUnitGenerator 的闸门标志**依赖帧末回调的执行时机。
- mod 在 `LockstepClock` tick 末预先 drain 这两个队列（本次已让其在 det 上下文执行），目的是把入场压回确定性 tick。
  若某帧 `OnRender` 先于该 tick 的 drain 执行（或 SetCamera 路径先跑），引擎就会在渲染帧消费队列 → tick 差。
- 结论：**刷怪时机确实与渲染帧耦合**；首漂实体为 spawner-scoped ID（0x6…）的 Doom 刷出单位，与此一致。

## 34. 修复：确定性模式下禁止引擎在 OnRender 消费 Start/Finish 帧队列

- 新增 `RenderFramePostMethodGatePatch`：
  - patch `DXGame.OnRender`（前缀/后缀置线程标志 `_inOnRender`）。
  - patch `DXPostMethodManager.ExecuteAll`：当处于 `_inOnRender` + `IsDeterministicModeActive` + 非暂停/非加载，
    且实例是 `PostMethods_OnStartFrame`/`PostMethods_OnFinishFrame` 时 **返回 false（跳过）**。
  - 这样刷怪的 `AddToScene`（Doom 的 `InvokeOnStartFrame`、感染的 `InvokeOnFinishFrame`）只会由
    `LockstepClock` 在 **每个逻辑 tick 末**（det 上下文）执行，不再落在渲染帧上。
  - `[RenderDrainGate]` 日志（前 5 次 + 每 5000 次）用于确认生效。
- 暂停/加载时仍让引擎 drain，避免 UI/视觉回调卡住。
- 已构建安装（SHA 211360D6…），待测：看 `[RenderDrainGate]` 是否出现、首漂/HARD 是否消失或推迟。
- 风险：若 `OnRender` 也像 `InvokeOnFinishFrame` 那样被 Harmony 跳过（Eazfuscator/MonoMod），
  日志会出现 `Skipped patch class RenderFramePostMethodGatePatch`，则需换 transpiler 方案。

## 35. 回退 OnRender gate（破坏尸潮逻辑）

- 实测 `[RenderDrainGate]` 已生效，但该 patch **在 tick=0 / 加载阶段也跳过了引擎 drain**
  （`Skipped patch class` 未出现，说明挂上了）。这会影响**所有**依赖 Start/Finish 帧回调的系统（尸潮/刷怪等），
  且不同步仍未解决。
- 已删除 `RenderFramePostMethodGatePatch.cs`，恢复到"tick 末 drain（det 上下文）"版本（= commit 0d79437 行为）。
  重新构建安装（SHA E596C575…）。
- 结论：**不能全局禁掉引擎 OnRender drain**。若仍要改，必须只针对刷怪的那两个 callback，
  而不是整个 `PostMethods_OnStartFrame/OnFinishFrame` 队列。
- 后续可行方向（未实现，待定）：
  1) 只把 `CUnitGenerator`/`SpawnInfectedUnits` 的 AddToScene 动作重定向到 mod 自有队列（tick 末执行），不碰引擎队列；
  2) 或在逻辑 tick 内同步执行这两个 AddToScene（需注意集合迭代安全）；
  3) 或只为这两个 callback 打标记，在 `ExecuteAll` 里只跳过被标记的 action（保留其它帧回调）。

## 36. 首漂位置复盘：并非都在厄运小屋（旧多轮客户端日志证据）

- `[DriftOnset]`（带坐标）只在**客户端**日志出现（`role=Client`）。近期轮只有 Host 日志（客户端日志被重定向覆盖），但旧的客户端会话日志保留：
  - 199320 ZombieWorkerB (137.602,189.285) — 远离 Doom
  - 203940 SoldierRegular (198.728,202.273)
  - 220920 ZombieWorkerA (285.269,226.665) — 远
  - 197820 ZombieWeakA (161.213,257.884) — 远
  - 205560 SoldierRegular (220.579,189.193) — Doom 附近
  - 198720 ZombieMediumB (219.350,197.900) — Doom 上
  - 220560 ZombieWorkerB (317.246,316.250) — 远
  - 198840 ZombieStrongA (174.111,139.552) — 远
  - 233040 Sniper (362.378,246.264) — 远
  - 198960 SoldierRegular (228.529,273.976) — 远
  - 220020 ZombieWeakC (250.769,293.754) — 远
  - 204060 ZombieHarpy (388.562,285.951) — 远
  → 仅约 2/12 在 Doom 附近；多数在**全图各处**，且常是 **Soldier 单位或旧 ID 的普通僵尸**（非刷出单位）。
- 结论：**"首漂总在厄运小屋"不成立**；此前基于该前提的刷怪/Doom 假设方向需修正。
- 已加**只读**诊断：`[DriftOnset]` 额外追加到游戏目录 `TABCoopMod.drift_onsets.log`（跨轮保留），
  便于在稳定模组状态下多跑几轮、统计首漂位置分布。未改任何模拟/网络逻辑。已构建安装（SHA 2A0A53DD…）。

## 38. 只读诊断：CUnitGenerator 刷怪入场 tick（[GenSpawn]）

- `CUnitGenerator`（Doom/感染巢持续刷怪）真正入场在 OnStartFrame 回调
  `#=zAZJ4tgeYrmPbJ8GzhCRqLYY=()`（`for(...) list[i].AddToScene(); list.Clear();`）。
- 新增只读 patch `UnitGeneratorSpawnTimingPatch`（前缀，不改逻辑）：
  `[GenSpawn] role=<Host/Client> tick=<IAIterationInt> n=<数量> det=<0/1> ids=[id:Type@x,y;...]`
  —— 记录**真正 AddToScene 那一刻**的 tick 与单位 ID/类型/坐标。
- 用途：对比两端同一 unit ID 的入场 tick 是否一致，验证"持续刷怪入场与渲染帧耦合"是否成立
  （此前已排除"摧毁刷怪"，但持续刷怪（噪声/士兵）不能排除）。
- 若 `OnRender` 被 Harmony 拒绝改写，会打印 `Skipped patch class UnitGeneratorSpawnTimingPatch`。
- 已构建安装（SHA 7293B63E…），待测。仅日志，不动模拟/网络/帧逻辑。

## 45. 诊断 A：首个位置分叉实体的子状态 dump（[OnsetState]）

- 目的：漂移时不再只知道"位置变了"，而是同时记录该实体的子状态，找**哪个子状态最先不同**。
- 新增只读：
  - `LockstepClock.NativePhysicsDirectAccessor`：`ReadForce` / `ReadIdleTime` / `IsBodySleeping`。
  - `ReloadFingerprint.LogEntityStateOnset(role, entity, tick, tag)`：输出
    `[OnsetState] role= tag= tick= id= type= pos= physDis= vel= v2= atRest= force= idle= sleeping= tgt= pn= head=`
    （CMovable 目标/路径头复用 `TryReadTarget`）。
- 调用点：
  - **sender 侧**（比较循环算出 `maxDeltaId` 处）：`maxDelta>=0.05 && maxDeltaId!=0` 的前 3 次，tag=sender。
  - **receiver 侧**（`[DriftOnset]` 处，应用 diff 时）：一次，tag=receiver。
- 用法：两端日志里找**同一 id** 的 `[OnsetState]`，对比 vel/v²/force/idle/sleeping/tgt/pn/physDis 哪个先不同。
- 已构建安装（SHA 140D22D7…），仅日志、不动模拟。

## 46. 音频流排除 + 第八轮隔离出 Stage 5B

### 音频随机流（排除为逻辑根因）
- `ZXSystemAudio.PickFromList/PickWeightedVoice` 用 `DXRandom.Global.Next(...)`；音频上下文下 getter 返回 `GetRenderGlobalRandom()`（rngR，隔离流）。
- 干净轮（round2）逐 tick 对比：**`syncFp` 355/355 完全一致**；`renderFp` 有 33/355 不同；`args`（洗牌后列表）347/355 相同，8 条差异是**完全不同的音效事件**（如 Scream vs Harvest），不是同一事件换变体。
- 结论：音频选音走**隔离的渲染/事件流**，**从不改变 synced 逻辑 RNG**（rngS/rngSc 在漂移轮也始终一致）→ 音频只能是观测/放大器，**不是逻辑漂移原因**。"尸潮语音不漂"符合不同音频路径/稳定选择。

### 第八轮：全 LOD/async 关闭 → 完全确定
- 配置：`TABCOOP_DISABLE_ASYNC_TICK=1`（async1=0）、`TABCOOP_DISABLE_ZOMBIE_DORMANCY=1`（zDorm=0）、`TABCOOP_DISABLE_BEHAVIOUR_LOD=1`（behSkip=0）、`TABCOOP_DISABLE_PHYS1_BYPASS`（physFor1 skip=0）；帧率一端 33ms、一端 69ms。
- 结果：19,394 tick 内 **z/s/mod/ordB/rngS/rngA/rngSc/dyn/dorm/iter 全部无分叉；SOFT/TRANSIENT/HARD=0**。
- 对比第六轮（async 关 + 5A 关 + **5B 开** + 5C 关）→ **漂**。两轮仅差 **5B**。
- → 在"async 关 + 5A 关 + 5C 关"前提下，**Stage 5B 行为 LOD 是漂移出现的必要环节**（必要不充分：round2 全开也偶发干净）。
- 注意：单轮干净不等于证明（round2 全开也干净过）；需**多跑几轮"只关 5B"**确认一致性。
- 下一步：静态审查 5B 的跳过判定输入（`ShouldSkipZombieBehaviourThisTick` / zone 标志 / `LayerActivity` / `StateBit_MovableMarchFar`）为何可能两端不同。

## 48. 阶段结论汇总（截至本轮，多因+放大器）

### 已确认的确定性基线
- **全关**（`TABCOOP_DISABLE_ZOMBIE_DORMANCY=1` + `TABCOOP_DISABLE_BEHAVIOUR_LOD=1` + `TABCOOP_DISABLE_PHYS1_BYPASS=1` + `TABCOOP_DISABLE_ASYNC_TICK=1`）：
  - 两次独立测试均 **19.4k tick 全程零分叉**（z/s/mod/ordB/dorm/dyn/iter/rngS/rngA/rngSc 全一致；SOFT/TRANSIENT/HARD=0），
    即使两端帧率 ~30fps vs ~15fps。
  - 仅 `o`(+2 已知 client-only 实体) 和 `rngR`(渲染流) 分叉——均为预期隔离项。
- 因此：**根因/触发机制基本囊括在这几个环境变量覆盖的 LOD/异步机制内**。

### 已确认的触发源（至少两个，独立）
- **Stage 5B 行为 LOD**：dorm 关 + 5C 关 + async 关、**5B 开** → 漂（首漂为僵尸）。
- **dorm(5A) + 5C**：5B 关 + async 关、**dorm 开**（自动带起 5C，因为 `TryRunFilteredStartUpdatePhysics` 要求 `EffectiveDormancyEnabled` 且 dormant≥256）→ 漂（首漂 ZombieWeakA）。二者尚需用 `DISABLE_PHYS1_BYPASS` 再拆一次（dorm 开 + 5C 关）。
- **共同点**：都通过"**跳过某些实体的行为/物理更新**"制造分裂 → 位置先漂，再级联。

### 已排除
RNG 四条流（synced/aux/scene 一致；rngR 分叉但隔离）、GameTime(`gt` 全程一致)、物理子步数(`iter` 一致)、
实体/物理体顺序(`ordB` 迟于位置)、刷怪时序（摧毁/持续均 byte-identical；`[GenSpawn]` 多轮 330/352/369 批全同）、
异步 tick（关掉仍漂）、相机（动/不动无影响）、预感知预计算（默认关）、音频（`PickFromList` 走 rngR/隔离，`syncFp` 355/355 一致，不改逻辑 RNG）。

### 代码级机制（静态）
- 5A dorm：远场、`bodyAtRest`(原生物理 `v²<0.0025`) 且无 Urgent/AttackCC/HasGoal → 跳过行为，`phase%60` 刷新。
- 5B：`skipLodStep` = 逻辑 tick 相位 + `MovableMarchFar`(`distSq>4` 阈值) + zone flags；跳过 `ZXBehaviour.Run` + `CMovable` 转向/卡住检查。
- 5C：对 resting dormant 体跳过 `StartUpdatePhysics`(`v²<0.0001 && force==0`)，**依赖 dorm 开启**。
- `WatchIntervalGate`：`num∈{1,3,5}` 由迷雾→替换为 **15 格玩家邻近**（离散 5x 节奏开关，放大器）。
- `Wait/WaitSeconds` 用 **GameTime**（同步）；`CurrentFrameIAFactor` 仅视觉插值；`LayerActivity` 衰减用 `IsFrameIAModule`(逻辑 tick)。

### 尚缺的一环
- 出现"**士兵先漂**"的轮次 → 说明还有作用于**单位**的原因（dorm/5B/5C 主要作用于僵尸）。候选：**async**（唯一影响所有实体的开关）或非环境变量原因，也可能是 `[DriftOnset]` 只报 max-delta 造成的**上报口径假象**。
- 需加：**低阈值、最早分叉实体列表**（id/类型/delta，而非仅 max-delta）+ 每 tick `zmtgt/zfar/zhgt/zflag` 哈希，用于给每次事件按类别归因。

### 当前仪器（留在 debug 分支）
`[ReloadFP]` 的 `rngS/rngA/rngR/rngSc/ordE/ordB`、`[ReloadFP-O/Z/-ANIM/-ROAM/-TGT]`、`[GenSpawn]`、`[OnsetState]`、持久化 `TABCoopMod.drift_onsets.log`。
