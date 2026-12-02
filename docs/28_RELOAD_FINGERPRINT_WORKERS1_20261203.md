# 28 — 自动同步重载不同步：WORKERS=1 复测（run 3）2026-12-03

> 承接 `docs/26`、`docs/27`。本次强制 `TABCOOP_PARALLEL_WORKERS=1` 复测，排除“并行寻路/并行物理
> 量化”，并把逐实体明细升级到 `mv`(managed vel) / `nv`(native cpBody vel) / pc/lpc/pp / CMovable
> tgt/pn。

## 0. 结论速览

- `TABCOOP_PARALLEL_WORKERS=1` **确已生效**（日志 `PrewarmUniquePathsParallel ... workers=1`），
  但仍会漂 → **排除 mod 的并行寻路/物理量化**。
- 初始加载 900 tick 全一致；自动同步重载 `220492` 后 **+6 tick（220498）分叉**。
- 逐实体明细显示：**分叉在“原生物理速度 `nv`”**，而同一时刻：
  - 位置 `pos`、`pc=PositionComputed`、`lpc=LastPositionComputed`、`pp=PhysicPosition` 相同；
  - `mv`（managed velocity）相同（很多单位/僵尸此刻 `mv=0,0`）；
  - CMovable 的 `tgt`（目标）与 `pn`（路径点数）相同。
  - 例（t=220495，ZombieWorkerA）：pos `317.67,294.46` 相同，`mv=0,0`，但 `nv=-1.90,-0.86`（Host）
    vs `-1.95,-0.87`（Client）；单位同理，`nv` 先差 0.01–0.05，随后位置才变化。
- 两端 `iter` 一致（10→7），但 **`async`（IsAsyncTickInFlight）在同一 tick 经常不同**：
  220500 H=0/C=1、220501 H=1/C=0、220511 H=1/C=0、220514 H=1/C=0…
- 结论：**不是寻路目标/并行**；是**原生物理步（native velocity）**在两端产生差异，且与
  **异步 tick 的 async/sync 执行路径差异**相关。下一步应关异步 tick 验证。

## 1. 环境与日志

- 分支：`debug/reload-fingerprint`，提交 `7f956a0`（原生 vs managed 速度 + 物理位置 + CMovable 目标/路径）。
- 启动：本机双开，两个实例均设 `TABCOOP_PARALLEL_WORKERS=1`（`P1=62056`、`P2=55644`）。
- 日志：
  - Host：`TABCoopMod_v0.2.22-6p_20261203_015557_p62056.log`
  - Client：`TABCoopMod_v0.2.22-6p_20261203_015601_p55644.log`
- 事件：初始加载 `197208`；HARD `218160` → 自动同步重载 `220492`。
- workers 证据：两端 `PrewarmUniquePathsParallel ... workers=1`。

## 2. 聚合指纹

| 段 | tick 范围 | 首次分叉 | 首选类别 | 备注 |
|---|---|---|---|---|
| 初始加载 | 197208–198107 | 无 | — | 900/900 全一致 |
| 重载 | 220492–221391 | 220498（+6） | `all/z/u` | `c` 220521、`p` 220511、`s` 220775 |

首分叉处：`dyn=6465 mod=3747 dorm=1073 iter=10` 两端相同；`async` 不同（Host=0 / Client=1）。

## 3. 逐实体明细（重载后）

- t=220495 起，`[ReloadFP-Z]` 已出现 `nv` 差异（位置仍相同），如：
  ```
  ZombieWorkerA:317.67,294.46  mv=0.00,0.00  nv=-1.90,-0.86  (Host)
  ZombieWorkerA:317.67,294.46  mv=0.00,0.00  nv=-1.95,-0.87  (Client)
  ```
- t=220498 `[ReloadFP-U]` 单位开始差，`mv/nv` 同时差，但 `tgt/pn/pc/lpc/pp` 相同，例如：
  ```
  SoldierRegular:223.95,188.09  mv=0.13,0.12 nv=0.13,0.12 ... tgt=225.83,187.02 pn=0 (Host)
  SoldierRegular:223.95,188.09  mv=0.19,0.07 nv=0.19,0.07 ... tgt=225.83,187.02 pn=0 (Client)
  ```
- 说明：在位置/目标/路径完全一致的前提下，**native 速度先出现差异** → 物理步/力应用层面
  （或被异步 tick 与物理线程的时序影响）。

## 4. async 模式差异

`[ReloadFP]` 的 `async=` 在同一 tick 两端常不同（同步/异步执行路径不一致），例如：
```
t=220500 H:iter=10 async=0   C:iter=10 async=1
t=220501 H:iter=10 async=1   C:iter=10 async=0
t=220511 H:iter=7  async=1   C:iter=7  async=0
```
`iter` 两端一致；`async` 不一致说明**两端并非每 tick 都走同一条 async/sync 执行路径**。

## 5. 下一步

1. **关异步 tick 复测**：`TABCOOP_DISABLE_ASYNC_TICK=1`（+ `TABCOOP_PARALLEL_WORKERS=1`）。
   若不再漂 → 根因在 async tick（或其与物理线程的时序/线程本地状态）。
2. 若仍漂：怀疑**原生物理引擎内部多线程/时序**（`workers=1` 只控制 mod 的 worker，不控制
   `DXPhysicsNative`）；可用固定物理步/单线程物理进一步隔离。
3. 验证快照字节：对比 `[SnapshotHash]` Host `check/fnv` 与 Client 实际 `check`（当前 Client 日志只记
   `check=14 chars` 长度；如需值可在客户端也打 fnv）。
4. 若定位为 async/物理时序：在重载后首帧强制 sim-idle + 同步物理步，或让相关路径串行/固定相位。

## 6. 同日补充（用户提示 async 已测过仍漂）

- 用户记忆：此前已测过 `TABCOOP_DISABLE_ASYNC_TICK=1`，仍会漂（但无本次的精确指纹）。故不再把
  async 当首因。
- 主机权威 `PosDriftStats`（与指纹独立）证实重载后是**真实、快速扩大**的漂移：
  - Tick 220560（+68）：`>0.001=2329, max=0.886, ZombieWorkerB`
  - 221040：`>0.001=3343, max=8.88`；221160：`max=10.06`；`Missing` 基本 0。
- 两端重载都调用了 `DXPhysicWorld.Clear` 重建原生 cpSpace：
  - Host `prevPhysIdCnt=15546`、Client `15644`（重置前不同，但空间已重建）。
  - 因此**不是原生空间/arbiter 残留**。
- 逐实体：`nv`(native velocity) 先差，而 `pos/pc/lpc/pp/mv/tgt/pn` 相同 → 求解器输入（力）层面。
- **本轮最可疑的“渲染耦合逻辑”**：`CMovable` 的步态加速度读取 `CSprite.#=zbBN4HvXVWuDv`（动画进度）；
  而 `ApplyDeterministicLevelBaseline` / `NormalizeMovablesAndPhysicsState` **未归一 CSprite 动画状态**
  （`CurAnim/TimeAnimationStart/AnimProgress`）。若重载后两端动画状态不同，则步态力不同 → native 速度
  分叉 → 位置漂移（女妖跳跃放大是特例，普通僵尸步态也会受影响）。
- 下一步建议：在指纹里加 `PhysicForce` + CSprite 动画状态（`CurAnim/TimeAnimationStart/AnimProgress`）
  逐实体对比，确认“力/动画状态先差”；或直接在重载时归一 CSprite 动画状态（`TimeAnimationStart =
  GameTimeInt - (int)ID % Duration` 并重算 `AnimProgress`）作为修复尝试。
