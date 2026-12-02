# 29 — 自动同步（重载）后漂移：全部时间线汇总 2026-12-03

> 汇总目前所有“自动同步重载后漂移”的实测时间线，供静态分析使用。日期换算：
> 逻辑 tick = 33.333ms（30Hz）；按 3.5s=1 游戏小时 → 1 游戏天 = 84,000ms GameTime；
> 天号 ≈ GameTime/84000（+1，若第 1 天从 GameTime=0 起算）。

## 0. 现状一句话

- **初始读档**：多数运行 900 tick 完全一致；偶尔在 +411 tick 才由僵尸开始漂（01:29 那次）。
- **每次自动同步重载**：**稳定地在 +6~+8 tick 内开始漂**，与 WORKERS/async/原生空间是否重建无关；
  实体数量一致、仅位置/速度变，最早差异在**原生物理速度 nv**（run3）。
- 已排除：并行寻路/并行物理量化（WORKERS=1 仍漂）、async tick（此前测过仍漂）、
  原生 cpSpace 残留（两端重载都执行 `DXPhysicWorld.Clear` 重建）、ID/数量（Missing≈0）。
- 剩余最强嫌疑：**物理“输入力”**——CMovable 步态力读取 CSprite 动画进度，而重载未归一动画状态
  （`CurAnim/TimeAnimationStart/AnimProgress`）。

## 1. 运行 A — 2026-12-02 真实 3 机（Host p43032；Client DELL p290808；Guang）
日志：`..._20261202_214925_p43032.log`（Host）。无 `[ReloadFP]`（指纹尚未加入）。

| 事件 | tick | ≈游戏内 | 说明 |
|---|---:|---|---|
| 进入同步关卡 | 240337 | Day 86 | Host/Client MATCH |
| 初始段软漂移 | 240420 / 240780 | Day 86 | Client(2) 先、DELL 后；当时 entity 数一致 |
| HARD #1 | 257820 | Day 93 ~18:30 | Client(3)=DELL，`asyncEconFallback x19` |
| 重载后漂移 | 259860 | Day 93 | 指纹无；Host PosDrift: DELL 696、Guang 8571（>0.001） |
| HARD #2 | 263520 | Day 95 ~06:20 | Client(2)=Guang，`nonZombieDelta=61` |
| 重载后漂移 | 264120 / 265500 | Day 95 | DELL WorkerA 2.2；Guang 继续扩大 |

## 2. 运行 B — 2026-12-03 01:02 本机双开（Host p56920 / Client p65096）— 指纹 v1
日志：`..._20261203_010222_p56920.log`（Host）。`seed=-269141666`。

| 事件 | tick | gt | ≈游戏内 |
|---|---:|---:|---|
| 初始加载 | 197208 | 5,916,266 | Day 71 |
| HARD #1 | 203160 | — | `asyncEconFallback x6` |
| 重载 #1 BEGIN | 203825 | 6,114,766 | Day 73 ~19:00 |
| 重载 #1 首分叉 | 203833（+8） | — | `u`（单位）；Host PosDrift 203940 SoldierRegular 9 个 max 0.0995 |
| HARD #2 | 219120 | — | `asyncEconFallback x6` |
| 重载 #2 BEGIN | 220822 | 6,624,666 | Day 79 ~20:40 |
| 重载 #2 首分叉 | 220828（+6） | — | `z`+`c`；Host 220920 ZombieWorkerA 1207 max 1.59；`p` 220839（+17） |
| 初始段 | 197208–198107 | — | 900 tick 全一致 |

## 3. 运行 C — 2026-12-03 01:29 本机双开（Host p57244 / Client p17180）— 指纹 v2（逐实体）
日志：`..._20261203_012931_p57244.log`（Host）。`seed=-1753676708`。

| 事件 | tick | gt | ≈游戏内 |
|---|---:|---:|---|
| 初始加载 | 197208 | 5,916,266 | Day 71 |
| 初始段漂移 | 197619（+411） | — | `z`（僵尸）；本次初始段不干净 |
| HARD | 204660 | — | `asyncEconFallback x6` |
| 重载 BEGIN | 205493 | 6,164,799 | Day 74 ~09:20 |
| 重载首分叉 | 205499（+6） | — | `u`（单位）；逐实体为 Sniper/SoldierRegular 的**速度**先差 |

## 4. 运行 D — 2026-12-03 01:56 本机双开 WORKERS=1（Host p62056 / Client p55644）— 指纹 v3
日志：`..._20261203_015557_p62056.log`（Host）。`seed=843206219`。已确认 `workers=1`。

| 事件 | tick | gt | ≈游戏内 |
|---|---:|---:|---|
| 初始加载 | 197208 | 5,916,266 | Day 71 |
| 初始段 | 197208–198107 | — | 900 tick 全一致 |
| HARD | 218160 | — | `asyncEconFallback x6` |
| 重载 BEGIN | 220492 | 6,614,766 | Day 79 ~18:00 |
| 重载首分叉 | 220498（+6） | — | `z`+`u`；`c` 220521、`p` 220511；**native 速度 nv 先差**，pos/tgt/pn/mv 相同 |
| 真实位置漂移 | 220560（+68） | — | Host PosDrift: 2329 个 >0.001、max 0.886（WorkerB）；221160 max 10.06 |

## 5. 共性规律

1. **重载后 +6~+8 tick 必漂**（A/B/C/D 全部），与 WORKERS、async、原生空间重建无关。
2. 首分叉类别随“当时哪些实体在移动”而变：单位（士兵/狙击）或僵尸/尸体；**抛射物通常更晚**。
3. 数量一致（`Missing≈0`），差异是**速度/位置**；run3 逐实体证明 `nv`（native）先于位置变化。
4. 初始加载大多干净 900 tick，偶发 +411 tick 的僵尸漂移 → 初始段确定性更好但不绝对。
5. 重载发生在 HARD 之后约 +665~+2332 tick（导出/传输/加载窗口）；快照字节数两端一致。

## 6. 已排除 / 待查

- 已排除：并行寻路/物理量化（WORKERS=1）、async tick（历史测试）、原生 cpSpace 残留
  （`DXPhysicWorld.Clear` 两端均重建）、ID/数量、抛射物首因。
- 待查（建议静态分析，不盲目测试）：
  1. **CSprite 动画状态**（`CurAnim/TimeAnimationStart/AnimProgress`）在重载后是否两端一致；
     CMovable 步态力读它，`ApplyDeterministicLevelBaseline` 未归一。
  2. **`PhysicForce`/native force** 与 CMovable 内部步态/路径进度是否在重载后一致。
  3. `.zxsav` 是否保存/恢复上述瞬时态；若不保存，加载时如何重建、是否依赖相机/可见性。
  4. 是否存在“重载时两端物理 body/shape 插入顺序”差异（影响 cpBBTree/arbiter 遍历序）。
