# 26 — 自动同步重载（post-resync）不同步排查 2026-12-03

> 目标：搞清“自动同步（快照重载）后完全空转仍会不同步”的根因。本文件记录测试方法、
> 指纹数据、结论与下一步，避免后续遗忘或上下文丢失。

## 0. 结论速览

- 测试：本机双开 + FRP，只操作主机，用“拆建筑”等操作主动触发不同步；触发自动同步后
  完全空转。两次 HARD→自动同步（约 Day 72.8、Day 78.9），之后无任何操作。
- 新增的 `[ReloadFP]` 每 tick 状态指纹对比结果：
  - **初始读档（干净进入关卡）：900 tick 全部类别完全一致**（含 dyn/mod/dorm/iter/async）。
  - **每次自动同步重载后 +6~+8 tick 就开始分叉**，而且都是**数量完全相同、只有位置哈希变化**；
    即**现有动态实体的微小位置差**，不是 ID/刷怪/数量问题。
  - 重载1：最先漂的是 `u`（玩家单位，主机 `PosDriftStats` 确认 `SoldierRegular`，9 个，max 0.0995）。
  - 重载2：最先漂的是 `z`+`c`（僵尸+僵尸尸体，主机确认 `ZombieWorkerA`，1207 个，max 1.59）；
    **抛射物 `p` 要到 +17 tick 才分叉**，是下游结果。
- 结论：问题在**“进行中的关卡原地重载（resync reload）”**——重载后第一个物理步就把现有移动
  实体算出了差异；**初始加载（干净进入）没有这个问题**。最可能是：
  1. 原生物理空间 / body 瞬时态（速度、力、sleep、arbiter/contact 缓存、PhysicPosition）没有在
     重载时被彻底归一；或
  2. CMovable 每单位路径/目标/跳跃 与 CSprite 动画（CurAnim/TimeAnimationStart）瞬时态未归一；或
  3. 重载不是在“暂停 + 模拟线程空闲（sim-idle）”的干净边界上执行，两端进入新状态时残留不同。
- 抛射物、尸体不是本次首因：尸体就是死掉的僵尸（同一物理体），随僵尸一起漂；抛射物更晚才漂。

## 1. 测试环境与日志

- 分支：`debug/reload-fingerprint`（基于 master 新建，含诊断代码，不动 master）。
- 提交：
  - `7c6efb0 debug(reload): per-tick state fingerprint for 30s after snapshot reload`（首版）
  - `b8ae687 debug(reload): per-entity detail + sim-idle/physics + snapshot hash`（逐实体明细版）
- 测试方式：本机双开、FRP 网络、仅操作主机。
- 日志（游戏目录 `TABCoopMod_Logs`）：
  - Host：`TABCoopMod_v0.2.22-6p_20261203_010222_p56920.log`
  - Client：`TABCoopMod_v0.2.22-6p_20261203_010222_p65096.log`
- 关键事件：
  - 初始加载：tick `197208`
  - HARD #1：tick `203160`（`L2:asyncEconFallback x6`）→ 自动同步 → 重载 `203825`
  - HARD #2：tick `219120`（`L2:asyncEconFallback x6`）→ 自动同步 → 重载 `220822`（约 Day 78.9）
- 指纹内容（每 tick，重载后 900 tick）：
  - `[ReloadFP] t=.. all=.. z=.. c=.. u=.. p=.. k=.. s=.. o=.. dyn=.. mod=.. dorm=.. iter=.. async=..`
  - 各类别 = `数量/顺序无关位置哈希`（位置量化到 0.001；抛射物含速度）。
  - 重载后前 30 tick 额外 `[ReloadFP-U]`（单位）、`[ReloadFP-Z]`（僵尸，`d` 前缀=尸体）逐实体
    `id:type:x,y:vx,vy`；以及 `[SnapshotHash] role=Host ...`（客户端已有 `check=` 对比）。

## 2. 两端逐 tick 对比结果

| 段 | tick 范围 | 首次分叉 | 最先分叉类别 | 主机 `PosDriftStats` 佐证 |
|---|---|---|---|---|
| 初始加载 | 197208–198107 | **无** | — | 900/900 tick 全类别一致 |
| 重载1 | 203825–204724 | **203833（+8）** | `u`（单位） | Tick 203940 `SoldierRegular`，9 个，max 0.0995 |
| 重载2 | 220822–221721 | **220828（+6）** | `z`+`c`（僵尸+尸体） | Tick 220920 `ZombieWorkerA`，1207 个，max 1.59；`p` 到 220839（+17）才分叉 |

- 所有分叉都是**数量相同、仅位置哈希变**，例如：
  - 重载1 Tick 203833：host `u=142/71A4…`，client `u=142/D760…`（数量同，哈希异）。
  - 重载2 Tick 220828：host `z=5497/4DDE… c=13/B1BF…`，client `z=5497/6091… c=13/01B3…`（数量同）。
- 分叉**紧跟在重载后第一个物理步之后**：`dyn` 先 `0`（重载后约 3 tick），随后突然变 `4358`
  （重载1）/ `5658`（重载2），紧接着位置哈希开始变。

## 3. 解释

- **不是 ID/刷怪/数量**：实体数量两端一致；初始加载零差异；若是 ID 相位问题，重载后所有
  实体应立刻不同，而这里初始段一致、只在第一个物理步后出现小位置差。
- **不是抛射物首因**：重载2 里僵尸比抛射物早 11 tick 分叉。
- **尸体不是独立源**：僵尸尸体是 Life<=0 的僵尸（同一物理体），与僵尸同一 tick 一起漂。
- **最可能是重载时的物理/移动瞬时态重建不一致**：初始加载（进程刚进关卡，物理空间干净）完全
  确定；自动同步是在“跑着的关卡”里原地重载，残留的原生物理/CMovable/CSprite 状态或 sim-idle
  边界问题让第一物理步就偏了。之后被战斗/经济放大，最终 HARD。

## 4. 既有结论背景（避免遗忘）

- **GrassQuality**：跨机不同步根因（`ZXMapDrawer` 草丛按画质消耗确定性 RNG），上游 v0.2.22 已用
  隔离方案修复；我们曾在 0.2.18 强制 VeryLow。
- **感知预计算**：默认关闭（`EnablePerceptionPrecompute=false`，保留 watcher/demand 日志），避免
  不同步与 TPS 下降。
- **favor-align**：`EnableZombieFavorAlign=false`（只关利好 keep-far，保留基地安全 favor-kill）。
- **ShowFullMap**：原生每帧重复赋值，postfix 改为“仅变化时记录”。
- **`[CmdTrace]`**：全量玩家操作日志（CAP/EXEC/DO，release 也开）。
- **Harpy 动画相位**：`TimeAnimationStart = GameTimeInt - (int)ID % Duration`，新实体 ID 漂移时
  会放大成跳跃时机差异（主要影响“新刷”实体；本次重载首因不是它）。

## 5. 下一步

1. 用 `b8ae687` 的 `[ReloadFP-U]/[ReloadFP-Z]` 逐实体明细，定位重载后首个分叉的**具体实体 ID、
   类型，以及是位置(x,y)先偏还是速度(vx,vy)先偏**。
2. 对比 `[SnapshotHash]` 的主机 `check` 与客户端 `Saved received snapshot ... check=`，确认两端
   加载的是同一份快照字节。
3. 隔离测试开关（重载+空转）：`TABCOOP_DISABLE_ASYNC_TICK=1`、`TABCOOP_PARALLEL_WORKERS=1`、
   `TABCOOP_ADAPTIVE_PHYS_ITER=0`、`TABCOOP_DISABLE_ZOMBIE_DORMANCY=1`。
4. 可能的修复方向：
   - 重载时确保 **sim-idle**（暂停、async worker 停止、所有 peer 同 tick）后再导出/加载；
   - 重载时**重建物理空间并归一原生物理态**（velocity/force/sleep/PhysicPosition/contact 缓存）；
   - 归一 **CMovable path/target/jump** 与 **CSprite CurAnim/TimeAnimationStart**；
   - 若确认是“重载残留”，可在 `ApplyDeterministicLevelBaseline` 增加对应的清理/重建。
