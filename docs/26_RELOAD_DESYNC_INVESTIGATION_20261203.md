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
