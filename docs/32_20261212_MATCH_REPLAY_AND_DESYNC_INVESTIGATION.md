# 32 — 2026-12-12 实战联机录像回放偏差与不同步排查记录

## 1. 实战对局基线信息（Game 3）

- **对局**：战役关卡 `R05`（骸骨之湾），2P 联机（Host P1 + Client P2 `DDD`）
- **构建版本**：`v0.3.4-6p`（Build `2026-12-12 02:24:07`，基线 commit `6a5442a`）
- **核心参数**：`seed = 1552665635`，`inputDelay = 2`，`physQuant = 1024/0`，`preset = Vanilla`，`swarmOpt = (M5A=True@25000, M5B=True, M6=True>=10000)`
- **原始日志与录像**（位于 `F:\SteamLibrary\steamapps\common\They Are Billions\TABCoopMod_Logs\`）：
  - 房主日志：`TABCoopMod_v0.3.4-6p_20261212_213641_p52836.log`
  - 全量录像：`record_host_20261212_134106_p52836.jsonl`（Game 3 位于第 592 行 `# startSave=...20261212_214815_tick0_clean... tick=0` 之后至第 10779 行之前）
  - 开局干净存档备份：`E:\Documents\My Games\They Are Billions\Saves\coop_session_starts\20261212_214815_tick0_clean\coop_start_20261212_214815_tick0.zxsav`（含 `.zxcheck`，**切勿覆盖备份目录**）
- **实战参考校验和（`ORIG` Host & Client(2) 一致）**：
  - `Tick 1` (Day 0 `00:00`): `0x1CD49E081B89D459`
  - `Tick 840` (Day 0 `07:12`): `0x5632F7B1F84FD664`
  - `Tick 1740` (Day 0 `14:55`): `0x3ED927AC2759BCC5`
  - `Tick 2640` (Day 0 `22:38`): `0x7AAC96FB66BCE599`
  - `Tick 3540` (Day 1 `06:21`): `0xBBC09B4582235413`
  - `Tick 4440` (Day 1 `14:03`): `0x20438CF33BBE48F8`
  - `Tick 5340` (Day 1 `21:46`): `0x2286696E178D689D`
  - `Tick 6240` (Day 2 `05:29`): `0x1A17B86B0D3BFE22`
  - `Tick 7200` (Day 2 `13:43`): `0xEEA3634367B7930C`
  - `Tick 8100` (Day 2 `21:26`): `0x9F061B1652CA4D90`
  - `Tick 9000` (Day 3 `05:09`): `0xC70142F079A5D0F1`
- **实战首次不同步（终极待定位目标）**：
  - Host 与 Client(2) 从 `Tick 1` 一直咬合至 `Tick 47,880`。
  - **首次漂移**：`Tick 47,940`（**Day 17 `02:55`**，`47940*30 = 1,438,200 ms`）：`SOFT POS DRIFT Client(2) at Tick 47940 (Life/Aggro/Entity/Proj/Econ MATCH! CoarseDiff=False)`，`[PosDriftStats] Drifted(>0.001=1) MaxDelta=0.0022 Type=Ranger`。
  - 后续经 `FactionUnitPosAlign` / `ClientZombieKill` / `ZombieFavorAlign` 扩大，导致 `Tick 62,071` 手动同步，以及 `Tick 68,650`、`Tick 98,295` L2 自动重同步。

---

## 2. 回放测试规范（已同步至 `AGENTS.md`）

1. **启动后延迟读档 + 卡死自愈**：游戏启动后等待约 **20s** 再触发加载存档；如加载阶段出现进程未响应/超时（原版引擎偶发问题，不纳入联机排查范围），脚本需自动强杀并重启重试。
2. **对齐 `input-delay`**：回放时强制 `TABCOOP_FORCE_INPUT_DELAY=2`，与原始录像完全一致。
3. **十倍速拉满算力，不作门禁（必须在真正解除暂停且 `tick >= 1` 后设置）**：回放设置 `set_game_speed = 10` 以尽量吃满 CPU（实际可能仅跑 ~5x），**严禁将达到 10x 作为成败门禁**。
   - **关键踩坑经验（2026-12-13 实测确认）**：原版引擎 `DXVision.DXGame.set_Paused(bool)` 在 `value == false` 时会**无条件将 `GameSpeed` 重置为 `1.0`**；而 `request_pause(paused=false)` 默认开启 **3 秒恢复倒计时**（`resumeCountdownEnabled=true`），倒计时结束后才真正下发 `NetCommandType.SetPaused(false)` 并执行 `DXGame.Current.Paused = false`（`NetCommand.cs:557`）。若在倒计时期间或 `tick == 0` 提前调用 `set_game_speed(10)`，随后的 `SetPaused(false)`（以及首帧 `LockstepClock` 清除加载暂停的 `__instance.Paused = false`）会静默把倍速覆盖回 `1.0x`（实测表现为 `avgTPS ≈ 29.3`）。
   - **正确做法**：先关闭倒计时（`set_resume_countdown(enabled=false)`）或等待 `game_state` 确认 `paused == false && countdownActive == false && tick >= 1` 后，再调用 `set_game_speed(speed=10)`，并在下一轮 `game_state` 校验 `gameSpeed == 10` 确认生效。
4. **忽略非逻辑控制指令**：过滤 `SetPaused (6)`、`SetGameSpeed (7)` 及内部锁步指令（`type >= 14`），并切出干净的 Game 3 指令区间（剔除历史切档残留的 68 条 Game 1/2 `tick=0` 指令）。注意不要让 `set_game_speed(10)` 恰好落在某条建筑/造兵指令的同一 tick 上（会递增 `CurrentTickCommandOrdinal`，改变新建实体 ID）。
5. **允许本地回环**：历史录像回放验证可使用 `127.0.0.1` 本地回环双开。
6. **哈希 `0.001` 量化滞后原则**（已同步至 `AGENTS.md`）：`StateChecksum` / `PosDrift` 位置精度为 `0.001`，真实不同步往往从亚 `0.001` 浮点误差逐步累积，因此一旦在 tick `T` 出现哈希不一致或软漂移，实际分叉通常早在 `T - 200` ~ `T - 1000+` 之前就已经发生，需向前检查 `RawFP`/未量化浮点，不可只看 tick `T` 本身。

---

## 3. 已排除假设与关键发现

### 3.1 已排除：按住攻击键 + 左键快点取消游侠攻击后摇未回放
- **事实核查**：
  - 原始录像与 `replay_cut_game3_20261212.jsonl` 中，游侠 `7357003156710689227` 在 `t = 6718..6964`（Day 2 `09:35 ~ 11:41`，间隔 11~19 ticks）的全部高频 `Attack` 指令（`cmdId = 868794430`）均完整录制且按原 tick 注入。
  - 原版取消攻击后摇机制：`ZXSystemGameLevel.#=zN0jTYBQMVgRf` 将 `CBehaviour.set_PerformResetMemNodes(true)`，重置行为树记忆节点从而清空 `WaitDuration`/`WaitStart`（攻击后摇计时）。
  - 联机回放路径：`CommandExecutor.ExecuteSingleOrBatchCommand` 调用 `GameBridge.NotifyUnitCommandExecuted`，已显式调用 `_mBehavSetResetMem(cbehav, true)` 并处理奇偶帧唤醒（`origHash ^ 1`）。
  - **决定性证据**：实战中客机 Client(2) 对 P1 游侠无本地输入，走的正是与回放完全一致的 `CommandExecutor.Execute` 路径，但主客机从 `Tick 1` 到 `Tick 47,880` 始终逐帧哈希完全一致（包括 Day 2 `12:00` 前后的全部微操）。

### 3.2 实际分叉点早于 Day 2：回放在 `Tick 120 ~ 180`（Day 0 `01:00 ~ 01:32`）已偏离实战
- 对比 `ORIG` 与此前 6 轮回放日志（`R2321 ~ R0037`）：
  - `Tick 1`：实战与 6 轮回放校验和完全一致（`0x1CD49E081B89D459`）。
  - `Tick 60 / 120`：`[Perf]` 计数完全一致（`t=120: movSync=87/t, pullSync=43/p, quant=888/2347, zDorm=1319/2342`）。
  - **`Tick 180`**（紧接 `t=146, 154, 165, 177` 对单位 `5751812344010659111` 的 `GroupMove` 之后）：实战 `pullSync=72/p, quant=861/2347`，全部 6 轮回放均为 `pullSync=73/p, quant=862/2347`。
  - `Tick 480`：实战 `movSync=190/t, pullSync=136/p, quant=676/2347` vs 回放 `188/t, 134/p, 662/2347`。
  - `Tick 720`：`actEnt` 出现数量差（实战 `2509/6130` vs 回放 `2508/6129`）。
  - `Tick 4440`（Day 1 `14:03`）：实战 `0x20438CF33BBE48F8` vs 回放 `0x58B40635448F4D07`。
  - 注：6 轮回放彼此 100% 确定性一致，且 Day 2 `12:00` 游侠死亡只是早期偏差经数千 tick 滚雪球后的结果。

### 3.3 已确认代码缺陷：`SwarmAlgorithmicOptManager` M3（`OptFlatMarch`）冷启动缓存初始化竞态
- **现象**：实战日志中 `flat = 296 ~ 422/t`；而全部 6 轮全新进程回放日志中 **`flat = 0/t`**。
- **根因**：`src/TABCoopMod/Determinism/SwarmAlgorithmicOptManager.cs` 的 `ClassifyStandardZombieUpdateTypeSlow` 未先调用 `if (!_metaInit) EnsureMeta();`。在全新进程首次进图时，`ZombieSimulationLodManager` 先于 `SwarmAlgorithmicOptManager.EnsureMeta()` 调用 `IsStandardZombieUpdateType`，此时 `_mZombieOnUpdate == null`，导致所有僵尸类型被永久缓存为 `2`（非标准类型，M3 全程失效）。实战中因 Game 3 是同一进程的第 3 局，`EnsureMeta()` 已在 Game 1 完成。
- **同类隐患**：`ClassifyStandardPhys1TypeSlow` 存在相同未先调用 `EnsureMeta()` 的模式。
- **修复**：在 `ClassifyStandardZombieUpdateTypeSlow` 与 `ClassifyStandardPhys1TypeSlow` 入口处（`_typeCacheLock` 之前）补充 `if (!_metaInit) EnsureMeta();`。
- **关键验证问题**：修复 M3 初始化使新进程回放恢复 `flat > 0/t`（同时清理 68 条残留 `tick=0` 指令）后，验证 `Tick 180 / 840 / 4440 / 7200` 是否立刻与实战 `ORIG` 比特级对齐：
  - 若对齐：说明 **M3 (`flat`) 与原版 `DXEntity.Update` 存在非等价差异**（既是回放偏离根因，也是新开进程客机 vs 续局主机之间的真实联机不同步隐患），需进一步定位 M3 非等价点。
  - 若仍偏离：说明 `t=120..180` 另有非 M3 差异，需通过 `RawFP`/实体快照精确定位首个差异实体。

---

## 4. 实验记录

### Run 1（2026-12-13 02:32，commit `9b6b060`，手动提前中止于 `Tick 4500`）
- **配置**：`TABCOOP_SEED=1552665635`, `TABCOOP_FORCE_INPUT_DELAY=2`, `TABCOOP_AUTOLOAD_DELAY_MS=20000`, `TABCOOP_START_PAUSED=1`, 本地回环 `127.0.0.1:27099`，干净切片 `replay_g3_clean_20261212.jsonl`（10,143 条指令，无残留 `tick=0` 指令）。
- **日志**：`TABCoopMod.g3_m3fix_host_20261213_023225.log`、`record_host_20261212_183326_p55820.jsonl`
- **十倍速未生效原因确认**：`record_host_20261212_183326_p55820.jsonl` 记录 `tick=0` 先执行 `type=7 (speed=10, trace=1)`、后执行 `type=6 (paused=false, trace=2)`；因 `request_pause(false)` 触发 3s 倒计时，500ms 后发的 `set_game_speed(10)` 被 2.5s 后到达的 `SetPaused(false) -> DXGame.Paused = false -> GameSpeed = 1.0` 覆盖，导致全程以 `1.0x`（`~29.3 TPS`）运行。
- **M3 修复验证与关键排除结论**（虽提前中止于 `t=4500`，但已给出决定性证据）：
  1. **补丁已加载并执行**：`[Perf]` 显示 `flat = 296/t (t=60) -> 344/t (t=120) -> 346/t (t=180) -> 422/t (t=840)`，与实战 `ORIG` 完全一致（此前 6 轮全为 `flat=0/t`）。
  2. **证明 M3 (`flat`) 与原版 `flat=0/t` 100% 比特级等价**：
     - `Tick 900`: `0x0D3CC7D2ECDB9666`（与 `R2356` `flat=0/t` 完全一致）
     - `Tick 1800`: `0x8384154E91066D9E`（与 `R2356` `flat=0/t` 完全一致）
     - `Tick 2700`: `0x2BFE7E45F5F3A3EE`，`Tick 3600`: `0x0EB240675E23F08C`，`Tick 4500`: `0xA056B763E4AE3E00`
  3. **排除 M3 与 68 条残留 `tick=0` 指令为 `t=120..180` 回放偏离根因**：
     - `t=180` 仍为 `pullSync=73/p, quant=862/2347`（实战 `ORIG` 为 `pullSync=72/p, quant=861/2347`）；`t=720` `actEnt` 仍为 `2508/6129`（实战 `2509/6130`）。
- **下一步排查方向**（聚焦 `t=120..180` 与实战的剩余差异）：见下方 Run 2–7 逐项排除结论。

### Run 2 ~ Run 7（2026-12-13 02:57 ~ 03:48，10x 速回放 `TargetTick=900`，约 60–70s/轮，实测 180–218 TPS）

| 轮次 | Tag / 变量 | 关键日志 | `t=60 skip` | `t=180 pullSync/quant` | `t=840` 哈希 | 结论 |
|---|---|---|---|---|---|---|
| **ORIG** | 实战 `6a5442a`（Game 3，`R05`） | `TABCoopMod_v0.3.4-6p_20261212_213641_p52836.log` | `1457/p` | `72/p`, `861/2347` | `0x5632F7B1F84FD664` | 基准（Host == Client(2) 至 `t=47,880`） |
| **Run 2** | `speed10_v1`（10x 速 + `VERBOSE_LOG=1`） | `g3_speed10_v1_host_20261213_025759.log` | `1397/p` | `73/p`, `862/2347` | `0x2F1192A820C77C6B` | 验证 10x 速生效（~200 TPS），且与 1x 速 Run 1 **100% 比特一致**（`t=900 = 0x0D3CC7D2ECDB9666`） |
| **Run 3** | `notest_nosilent`（`TABCOOP_TEST=0; TABCOOP_SILENT=0`） | `g3_notest_nosilent_host_20261213_030533.log` | `1397/p` | `73/p`, `862/2347` | `0x2F1192A820C77C6B` | 排除 `TABCOOP_TEST=1`（首载 `Seed=20261109`）与 `TABCOOP_SILENT=1`；自动复录 `.jsonl` 与 `ORIG` 前 15 条逐字符一致 |
| **Run 4** | `reload_idem`（加载 Run 3 写出的 `coop_start_20261213_030634_tick0.zxsav`） | `g3_reload_idem_host_20261213_031937.log` | `1397/p` | `73/p`, `862/2347` | `0x2F1192A820C77C6B` | `t=1..1020` 与 Run 3 逐帧完全一致：验证 `coop_start` 再次存取本身幂等 |
| **Run 5** | `pause36`（`StartPaused=0`，在 `t=47` 暂停 3s，61t 恰逢 `SetGameSpeed(10)`） | `g3_pause36_host_20261213_032635.log` | `1397/p` | `73/p`, `862/2347` | `0xA950183F1A0817B0`（仅因 `t=61` `SetGameSpeed` 撞同 tick 改变 Ballista ID） | 排除 `TABCOOP_START_PAUSED=1`；`t=180 / 840 / 900` 全部 `[Perf]` 计数与 Run 3 完全一致 |
| **Run 6** | `shift_p1`（全部指令后移 `+1` tick） | `g3_shift_p1_host_20261213_033753.log` | `1397/p` | `75/p`, `859/2347` | `0x08263F5DB0D1250F` | `t=61 -> 62` 立刻破坏 `t=120` 对齐（`movSync 87->88`, `zDorm 1319->1321`），证实 `shift=0` 精确无误 |
| **Run 7** | `preverify_nostagec`（预验证 `NativePhysicsDirectAccessor` + 跳过 Load#1 StageC 物理恢复） | `g3_preverify_nostagec_host_20261213_034706.log` | **`1457/p`**（对齐 ORIG） | `73/p`, `862/2347` | `0x2F1192A820C77C6B` | 排除冷启动 `NativePhysicsDirectAccessor`（首步 `skip=1397 vs 1457`）与 Load#1 StageC 物理恢复；同时 `[BaselineDiag]` 确认存档内 `Campaign id=Reconquest diff=6 mission=R05 techUnlocked(11)=[Quarry,WoodWorkshop,Soldier,Farm,Market,SoldierArmors,BonusSoldier,AdvancedArrows,Ballista,WatchTowerWood,BonusBallista]` |

### 逐 60-tick `[Perf]` 细粒度对比（`ORIG` vs `Run 3/7`）
- `t=60`：全一致（Run 7 连 `skip=1457/p` 也完全一致）。
- `t=120`：全一致（`movSync=87/t, pullSync=43/p, skip=1314/p, quant=888/2347, zDorm=1319/2342, behSkip=7/t, actEnt=2505/6126, scoped=32, gen=32, flat=344/t`）。
- `t=180`：`pullSync` `72/p` vs `73/p`，`quant` `861/2347` vs `862/2347`（其余全一致；`pullSync`/`quant` 为整数除法 `total / 25`，单个实体 1 个物理步差异即可翻转）。
- `t=240`：`quant` `837` vs `839`；`t=300`：所有计数重新一致（`quant=791`）；`t=360`：`754` vs `753`；`t=420`：`728` vs `724`；`t=480`：`movSync 190 vs 188`, `pullSync 136 vs 134`, `quant 676 vs 662`；`t=600`：`ORIG scoped=33 gen=34` vs `R3 scoped=34 gen=34`；`t=720`：`actEnt 2509/6130` vs `2508/6129`。
- 录像完整性核验：`ORIG` 主机 `traceId` 在 Game 2 末（`396`）到 Game 3 前 10 条（`397..406`）严格连续无漏；`[LatencyStats]` `cmdN=7` 与前 7 条 P1 指令完全吻合。

### Run 8 ~ Run 21（2026-12-13 13:30 ~ 14:25）：回放偏离实战（`ORIG` vs `CoopStart`）根因定位与修复

#### 关键实验记录
| 轮次 | 实验目的 / 配置 | 关键日志 / 产物 | 结果与结论 |
|---|---|---|---|
| **Run 8** | `ballista_only`（仅放 `t=61` 弩塔，去掉 `t=146..177` 玩家移动） | `g3_ballista_only_host_*.log` | 零玩家移动指令下 `t=180/240` `quant` 仍偏离 → 排除 `t=146..177` 移动指令，确认是**僵尸自身**先分歧 |
| **Run 9** | `params_check`（`[BaselineDiag]` 读取实际 `ZXCampaignDifficulty` 与 `GetEntityDefaultParamsBoxed`） | `g3_params_check_host_*.log` | 证实主菜单读 `.zxsav` 时 `ZXCampaignDifficulty_Apocalypse`（800%）与全部 11 项科技均已 100% 生效（`SoldierRegular arm=0.6`, `Ranger ws=0.5,rs=4,hp=60`） |
| **Run 10+11** | `hub_r05`（从战役枢纽开新局 `R05`）vs `verify_hub_coop_start`（读 Run 10 写出的 `coop_start`） | `coop_start_20261213_135315_tick0.zxsav` | **100% 按需复现 `ORIG` vs 回放分歧！** `Tick 1`（`0xA10AB7689FE5977D`）与 `Tick 60` 一致，`Tick 120` 即分歧（`0x912558675834B6AD` vs `0x40245907308FBC4F`），`Tick 180` `quant=865` vs `863` |
| **Run 12+13** | `trace_hub` vs `trace_coop_start`（`TABCOOP_TRACE_TICK_WINDOW=0:125`） | `trace_r12_hub.txt` / `trace_r13_coop_start.txt` | 473 个 `(tick, phase)` 逐项比对：**首次分歧锁定在 `T=0005 P=PostPhys`（第 2 次物理步 `physN=2`）**！`T=0001..T=0005 P=PostStep` 全部 `uP/uB/uV/uPV/uPF/uPM/zH/sH/rngS=1259/rngT=1263/guid=0` 100% 逐比特一致，仅 `T=0005 P=PostPhys` `zH` 首次分歧 |
| **Run 14+15** | `zdump_hub` vs `zdump_save`（全量 2,342 僵尸原始位级转储 `T=0..6`） | `z_r14_hub.txt` / `z_r15_save.txt` | `T=0001..T=0005 P=PostLogic` 全部 2,342 僵尸全字段 100% 逐比特一致；**`T=0005 P=PostStep` 仅 `(109.5, 131.5)` 附近 13 只重叠僵尸的 `PhysicVelocity` 出现 `1e-6` 级差异**（其中 7 只 `ZombieWeakB` 初始重合于 `(109.5, 131.5)`），随后在 `T=0008 P=PostPhys`（`physN=3`）积分为位置 `zH` 差异 |
| **Run 16+17** | `near109_hub` vs `near109_save`（转储 `(109.5, 131.5)` 邻域原生 `cpBody`/`cpShape` 与全部静态体） | `near109_r16_hub.txt` / `near109_r17_save.txt` | **一锤定音发现根因！** `T=0001 P=PreCmd` 与 `T=0005 P=PostLogic` 中所有静态体、动态体位置/速度/质量/掩码/shapeIdCnt(`67883`)/时钟 100% 一致，**唯一非指针差异是原生 `cpShape->bb`（偏移 `0x28..0x3C` 的缓存 AABB）**：例如 `ZombieWeakC #103290` 在 `HubFresh` 中 `cpShape->bb` 中心为未量化坐标 `(105.44060, 132.22991)`，而在 `CoopStart` 中为量化后坐标 `(105.44040, 132.22951)` |
| **Run 18+19** | 仅修复 `QuantizeAllDynamicBodiesBaseline` 重建 `cpBBTree` | `g3_fix_hub_host_20261213_141000.log` / `g3_fix_save_host_20261213_141050.log` | 按修复验证规范查日志发现 `movedCount==0` 未触发——因为早在 `ApplyDeterministicLevelBaseline()` 中 `NormalizeMovablesAndPhysicsState()`（第 1382 行）就已经在 `SortEntitiesById(rebuildDynamicBodies: true)`（第 1380 行）**之后**把 `e.Position` 量化到了 `1/1024`！ |
| **Run 20+21** | **完整修复（Repeat 1/3）**：将 `NormalizeMovablesAndPhysicsState()` 提前到 `SortEntitiesById(rebuildDynamicBodies: true)` 之前，并保留 `QuantizeAllDynamicBodiesBaseline` 的 `movedCount > 0` 同基址 `cpBBTree` 重建兜底（commit `2e4118f`） | `g3_fix2_hub_host_20261213_142025.log` / `g3_fix2_save_host_20261213_142116.log` | **1/3 洁净通过！** `quant=1171/1087`；`T=0..15` 57/57 phase `diffs=0`；`Tick 1 = 0x19398EEC60A38CA3` 一致；`Tick 60/120/180/240/300` 全 `[Perf]` 计数 `perfDiffs=[]` |
| **Run 22+23** | **Repeat 2/3**（同配置 `TABCOOP_TRACE_TICK_WINDOW=0:15`, `seed=1552665635`, `inputDelay=2`） | `g3_fix_rep2_hub_host_20261213_142458.log` / `g3_fix_rep2_save_host_20261213_142550.log` | **2/3 洁净通过！** `quant=1171/1087`；`T=0..15` 57/57 phase `diffs=0`；`Tick 1 = 0xE437CDC300133839` 一致；`Tick 60/120/180/240` 全 `[Perf]` 计数 `perfDiffs=[]` |
| **Run 24+25** | **Repeat 3/3**（同配置 `TABCOOP_TRACE_TICK_WINDOW=0:15`, `seed=1552665635`, `inputDelay=2`） | `g3_fix_rep3_hub_host_20261213_142646.log` / `g3_fix_rep3_save_host_20261213_142740.log` | **3/3 洁净通过！** `quant=1171/1087`；`T=0..15` 57/57 phase `diffs=0`；`Tick 1 = 0xDF57B44BF5530E73` 一致；`Tick 60/120/180/240/300` 全 `[Perf]` 计数 `perfDiffs=[]`（满足 ≥3 次洁净复测规范） |

#### 根因总结（为什么 12-12 回放与实战偏离、导致 Day 2 `12:00` 游侠死亡）
1. **不是攻击后摇取消录制/回放缺失**：实战与回放早在 **`Tick 5`（游戏开始后 0.16 秒，第 2 次物理步 `physN=2`）** 就已分歧。
2. **精确根因（`cpShape->bb` / `cpBBTree` 陈旧 AABB 顺序错位 bug）**：
   - 修复前 `LockstepClock.ApplyDeterministicLevelBaseline()` 先调用 `GameBridge.SortEntitiesById(rebuildDynamicBodies: true)` 用**未量化**的 `e.Position` 创建全部 2,347 个动态刚体并构建 Chipmunk2D `cpSpace->dynamicShapes`（`cpBBTree`），**随后**才调用 `NormalizeMovablesAndPhysicsState()` 将 `e.Position` 与 `body.PhysicPosition` 量化到 `1/1024`。
   - 修改 `body.PhysicPosition` 不会更新原生 `cpShape->bb` 或重索引 `cpBBTree`。
   - `HubFresh`（12-12 实战 `ORIG`）中，刚体的 `cpShape->bb` 与 `cpBBTree` 拓扑基于**地图生成原始未量化浮点坐标**（例如 `105.44060`），而 `EnterSyncedLevel()` 写出的 `coop_start_20261212_214815_tick0.zxsav` 保存的是**量化后**的坐标（`105.44043`，且 SharpSerializer 文本序列化会四舍五入为 4 位小数 `105.4404`）。
   - 回放加载 `coop_start` 时，`SortEntitiesById(rebuildDynamicBodies: true)` 用已量化的坐标构建 `cpBBTree`，导致 `cpBBTree` 树拓扑与重叠刚体对遍历顺序不同 → `T=0005`（`physN=2`）时 `(109.5, 131.5)` 处 7 只完全重合的 `ZombieWeakB` 在 Gauss-Seidel 碰撞求解中产生 `1e-6` 级速度差 → `T=0008`（`physN=3`）积分为位置差 → `Tick 120` 全图哈希分歧 → 蝴蝶效应放大到 Day 2 `12:00` 游侠死亡。
3. **对 12-12 旧存档 `coop_start_20261212_214815_tick0.zxsav` 的客观影响**：
   - 该旧存档是在旧版本 `6a5442a` 上于量化**之后**写出的，原始未量化小数尾数（`< 1/1024` 位）在写档时已永久丢失，因此旧存档本身无法还原旧版 `ORIG` 当时错位的未量化 `cpBBTree`。
   - **修复后的新版本**：`HubFresh` 与 `CoopStart` 均在 `CreateBody()` / 构建 `cpBBTree` **之前**完成 `1/1024` 量化，两者 `cpShape->bb` 与 `cpBBTree` 100% 逐比特一致，**后续任何新录制的联机对局均可用 `coop_start` + `.jsonl` 100% 逐比特复现**。

#### 代码修改（已编译安装）
- `src/TABCoopMod/Core/GameBridge.02_CoreAndDeterminism.cs`：新增 `LastDynamicShapeIdBase` 与 `SortEntitiesById(..., bool reuseLastDynamicShapeIdBase = false)`，确保二次重建动态体复用同一 `shapeIDCounter` 基址（`65536`）。
- `src/TABCoopMod/Determinism/LockstepClock.01_CoreAndWorker.cs`：
  1. `ApplyDeterministicLevelBaseline()` 中将 `NormalizeMovablesAndPhysicsState()` 提前至 `GameBridge.SortEntitiesById(rebuildDynamicBodies: true)` 之前，并记录量化数量日志。
  2. `QuantizeAllDynamicBodiesBaseline()` 中若 `movedCount > 0`（如 Client 收到不同 `SyncedPhysicsPosQuantScale`），在保留速度/力/质量/掩码/`idleTime` 的前提下以同 `shapeID` 基址重建 `cpBBTree`。

#### 实战 `Tick 47,940`（Day 17 `02:55`）游侠首次不同步线索与下一步
- 审阅 `ORIG` 日志（`TABCoopMod_v0.3.4-6p_20261212_213641_p52836.log` L2027–2048）与 `replay_g3_clean_20261212.jsonl`（`t=46,800..47,960`）：
  - `Tick 1..47,880`（约 26.6 分钟）Host 与 Client(2) 连续 100% MATCH；
  - 首次漂移在 **`Tick 47,940`（Day 17 `02:54:51`）**：`SOFT POS DRIFT Client(2)`, `Drifted(>0.001=1) MaxDelta=0.0022 Type=Ranger`（`FactionUnitPosAlign` 在此之前从未触发，首次触发在漂移后的 `Tick 48,075`）。
  - 漂移前 `t=47,071..47,879` 期间，P2 正在高频操作 11–13 名游侠（反复 `type=2 cid=1952427338 Travel` 移动拉扯 + 多次全队同 tick 发送 `type=1 cid=-1201535524` 攻击/指令，其中 `t=47,879` 指向游侠实体 `tgt=7974263954748735497`）。
- **下一步**：
  1. 针对 `Tick 47,940` 游侠 `MaxDelta=0.0022` 漂移，两条线推进：
     - **静态代码审计 + 针对性双机压测**：重点检查 P2 高频移动+攻击打断（`cid=-1201535524`）、`p1Par` 并行物理（`ORIG` 在 `t=47,280..47,940` 活跃 `p1Par=716/901`）、以及跨 PC 异构浮点（`heteroUlp`/`heteroFtz` 测试开关）在游侠高频走A操作下是否会提前引入 `1e-5..1e-4` 浮点差并在数百 tick 内累积超过 `0.001`；
     - **新对局录像复现**：使用本次修复后的版本再录一局带走A操作的实战，若出现任何不同步，即可用 100% 逐比特对齐的 `coop_start` + `.jsonl` 10x 速直接定位到首次漂移前数百 tick 的 `RawFP`。

---

## 二、中期存档 `111_Backup.zxsav` 双机实测：定位并根治 3 个真实联机不同步 Bug（2026-12-13 14:40 ~ 16:08）

### 1. 复现素材与背景
- 经核查，联机自动同步（`Tick 62071 / 68650 / 98295`）产生的临时快照文件 `__tabcoop_tmp_lvl` 会在重载后自动删除，未保留在磁盘上。
- 但游戏自带的自动备份保留了本局中期的原始存档 **`111_Backup.zxsav`**（写盘时间 `2026-12-12 22:08:15`，进入同步关卡时 **`Tick = 35,885`**，0-indexed 游戏时间 **Day 12, `19:33`**），已安全备份至：
  - `E:\Documents\My Games\They Are Billions\Saves\coop_session_starts\20261212_220815_111_Backup_midgame\111_Backup.zxsav`（及 `.zxcheck`）
- 从原录像切片出 `Tick 35,924..105,997`（共 8,069 条指令）：
  - `F:\SteamLibrary\steamapps\common\They Are Billions\TABCoopMod_Logs\replay_g3_from_35880.jsonl`
- 在本地双实例回环（`127.0.0.1:27099`，`inputDelay=2`，`ReplaySpeed=10.0`，`Tick 35,885 → 42,200` 覆盖一波完整的尸潮与城门建造）上直接跑双机对照，**连续复现并彻底定位了 3 个真实的 Host-vs-Client 实战联机不同步根因**。

### 2. 发现并修复的 3 个真实联机不同步根因

#### Fix #2（commit `0b74890`）：同步主线程补帧 vs 异步工作线程的 `DXGame.IDThreadDrawing` 分支不同步
- **首次现象**：在 `111_Backup.zxsav` 双机回放中，`Tick 36,009`（Day 12 `20:15`）即在兵营训练出兵瞬间出现 `u` 单位位置/状态分歧。
- **精确根因**：原版 `DXEntity.InvokeAddToScene()` / `InvokeRemoveFromScene()` 内部通过 `DXGame.Current.IsDrawingThread`（即 `Thread.CurrentThread.ManagedThreadId == DXGame.IDThreadDrawing`）分流：
  - 在异步工作线程（`DedicatedSimWorker`）跑 tick 时，`IsDrawingThread == false`，新实体加入场景被延迟到 `TickEnd` 队列；
  - 在主线程同步补帧（`RunBoundedPostRenderCatchupTicks` / `UpdateGameLogic_Prefix`）跑 tick 时，`IsDrawingThread == true`，实体在 `UpdateIA` 当场加入场景并立刻参与本 tick 的 `UpdatePhysics`！
  - 双机任意一侧因帧率抖动切入主线程补帧，就会在出兵/造建筑的同一 tick 产生不可逆分歧。
- **修复**：在 `src/TABCoopMod/Determinism/LockstepClock.02_SandboxAndVisualPatches.cs` 中新增 `EnterNonDrawingLogicContext()` / `ExitNonDrawingLogicContext()`，主线程同步执行模拟 tick 时临时隔离 `DXGame.IDThreadDrawing`（并在日志中输出 `SyncTick IsDrawingThread isolation armed (setterBound=True)` 确认生效）。
- **结果**：`Tick 36,009` 分歧 100% 消失。

#### Fix #3（commit `c63330a`）：城门（`Gate`）建造 200ms `DXClip` 落下动画按渲染帧率递增 `cpSpace->shapeIDCounter` 导致尸潮大面积物理雪崩不同步（核心尸潮元凶！）
- **首次现象**：修复 Fix #2 后，`Tick 35,885 → 38,817` 连续近 3,000 tick 全量实体 100% 逐比特一致，但到了 **`Tick 38,818`（Day 13 `20:51`，尸潮接触城防瞬间）** `P=PostStep` 突然在单次物理步内爆发 **132 只碰撞僵尸 `118,370 ULP` 级速度分歧**，迅速在 `Tick 38,880` 放大为 `MaxDelta=0.0809`，`Tick 39,120` 放大为 `MaxDelta=1.3137`（与实战尸潮频繁软漂移→自动同步现象高度吻合！）。
- **精确根因（经 `ilspycmd` 反编译 `ZX.Commands.Build` L224–249 + `ZX.Entities.Gate` L195 + `TickBisectionShapeCreateTracePatch` 100% 实证）**：
  1. 每当玩家建造木门/石门（`GateWood`/`GateStone`，本回放于 `Tick 38,201` 建造），原版 `ZX.Commands.Build` 会挂接一个 200ms 实时动画 `DXClip`（建造落下特效），并在其 **`OnAdvance`（每渲染帧触发！）** 与 **`OnFinished`** 回调中反复调用 `(zXEntity as Gate)?.#=zjW0eE04hU68t()` → `DXPhysicWorld.Invoke(#=z0g2AslxLdgl7dquPS648JS0=)`。
  2. 每次冗余调用都会销毁并重建城门的 3 个静态 Chipmunk2D 矩形刚体（`CreateRectangle` × 3），导致原生 `cpSpace->shapeIDCounter`（`[DXPhysicWorld.Handle + 0x58]`）**每渲染帧 `+3`**（完全依赖本机实时 FPS！）。
  3. 当 Host 与 Client 在这 200ms 内渲染的帧数相差哪怕 1 帧，双机 `cpSpace->shapeIDCounter` 就会永久差出 `±3 / ±6 / ±9 ...`（实测 `T=38208..38223` 出现 9 次 `SHAPE` 不一致）。
  4. 此后所有新刷出的尸潮僵尸（如 `T=38818` 刷出的 `16041..16044`）获得不同的 `cpShape->hashid`，导致 `cpSpaceStep` 中 `CP_HASH_PAIR(a->hashid, b->hashid)` 碰撞仲裁表哈希桶与求解顺序完全不同 → 尸潮密集碰撞时一步炸出 132 只僵尸大面积漂移！
- **修复**：在 `src/TABCoopMod/Determinism/LockstepClock.04_LifecycleAndRngPatches.cs` 新增 `GatePhysicsRebuildIsolationPatch`（符号注册于 `src/TABCoopMod/Core/ObfuscatedSymbols.cs`），当城门两根门柱静态体已存活（`Handle != IntPtr.Zero`）且 `(CellArea, IsRotated)` 未变时，跳过 `DXClip` 触发的冗余 `#=z0g2AslxLdgl7dquPS648JS0=` / `#=zwIbbDTpF$pio9Vot_kG315Y=` 重建调用；视觉落下动画、旋转变化、拆除回收及 `Gate.OnUpdate()` 开关门（`#=zl$da8xyiKSOjn7Y4hg==` / `#=zgNkYRUPPH4hKNiTQPA==`）均 100% 保持原样。
- **中间验证（`mid111_gatefix1..3`）**：3/3 次 `SHAPE` 差异从 9 降至 **`0 / 366`**，`Tick 35,885 → 42,200` 全程 **0 处**活僵尸（`zH/zPP/zPV/zPF/zSlp`）、死僵尸（`dzH`）、建筑（`sH`）、投射物（`prH`）、其他实体（`oH`）或单位位置（`uP/uB`）分歧；日志明确记录 `GatePhysicsRebuildIsolationPatch armed (methods=2, pillarsBound=True)` 与 `skipped redundant Gate physics rebuild #1..#5`。

#### Fix #4（commit `c76c840`）：单阵营 / Archon 模式 `ZXLevelState` 资源/金币/电力统计仅在渲染帧更新导致的经济不同步与误报 `SOFT POS DRIFT`
- **首次现象**：在 `mid111_gatefix1..3` 中，虽然全部实体位置/速度/状态 100% 一致，但仍在 `Tick 36,060 / 37,380 / 40,380 / 40,500 / 40,620 / 42,120` 出现少量 `SOFT POS DRIFT`，且在 `mid111_zphys3`（`Tick 36,180` `+6 Gold`）与 `mid111_gatefix3`（`Tick 40,380` `-15 Gold`）出现**真实金币差**！
- **精确根因（反编译 `#=zxRcpu6e7NYzT7tGWqPjpOkc=` L2353–2607 + `TABCOOP_VERBOSE_LOG=1` 实证）**：
  - 原版游戏只在 `ZXGameSystemLevel.OnStartFrame()`（**渲染帧节奏**）调用 `ZXLevelState.#=zgW9mPqUC4s5b()`（`UpdateResourcesStats`），在逻辑 tick 循环 `OnStartUpdate()` 中**从不调用**！
  - Multi-Faction 模式此前已在 `Patch_CResourceGenerator_Update_Context.Prefix` 与 `StateHasher.FinalizeDigest` 中补了 `RecalculateAllFactions()`，但 **Archon / 单阵营模式（`!IsMultiFactionActive`）漏掉了全部刷新点**！
  - 因此一旦发生多 tick 连续补帧或后台 `[BackgroundPump]`（期间没有渲染帧）：
    1. `CommandCenter` 8 小时结算读到陈旧的 `GoldProduction` → **产生真实 `+6` / `-15` 金币不同步**；
    2. `SystemForBuildings`（每 20 tick 低电断电检查）与 `NetCommand` 建造/训练校验可能读到陈旧的 `EnergyFree / WorkersFree / FoodFree`；
    3. `StateHasher.FinalizeDigest` 读到陈旧的 `Food/Workers/Energy/Houses` 写入 `HardHash`/`FullHash` → 触发虚假 `SOFT POS DRIFT`（注：其中日志里 `AsyncPosAlign MaxDelta=0.0022` 是 `CoopSessionManager.07_PosDriftCaptureAndClientSnapshot.cs:278` 的 `< 0.002f` 基线差分抑制所致，并非真实位置漂移）。
- **修复（commit `c76c840`）**：
  - `src/TABCoopMod/Core/GameBridge.05_MultiFactionCoreAndEconomy.cs`：`CallLevelStateRecalculate()` 在确定性模式下自动先调用 `InvalidateAllBuildingsEnhancerCache()`。
  - `src/TABCoopMod/Patches/FactionEconomyAndWonderPatches.cs`：在 Archon 模式的 `CommandCenter` 8 小时结算（`Patch_CResourceGenerator_Update_Context.Prefix`）及每 20 tick 电力断电检查（`Patch_SystemForBuildings_EnergyDisable_MultiFaction`）前确定性刷新 `GameBridge.CallLevelStateRecalculate()`。
  - `src/TABCoopMod/Commands/NetCommand.cs`：在 Archon 模式执行 `ExecuteCommand` / `PlaceBuilding` 前确定性刷新 `GameBridge.CallLevelStateRecalculate()`。
  - `src/TABCoopMod/Determinism/StateHasher.cs`：在 Archon 模式 `FinalizeDigest` 读取供应/预留字段前确定性刷新 `GameBridge.CallLevelStateRecalculate()`。

### 3. 全量修复（Fixes #1 + #2 + #3 + #4）≥3 次连续复测验证（2026-12-13 15:57 ~ 16:05）

- **统一测试配置**：
  - 存档：`111_Backup.zxsav`（`Tick 35,885`，Day 12 `19:33`）→ 目标 `Tick 42,200`（Day 15 `01:40`，完整跨越建门 + 尸潮接敌 + 多轮 8 小时金币结算）
  - 回放：`replay_g3_from_35880.jsonl`（1,601 条指令注入，`inputDelay=2`，`ReplaySpeed=10.0`，本地回环 `127.0.0.1:27099`）
  - 环境变量：`ExtraEnv = "TABCOOP_TRACE_TICK_WINDOW=35885:42200;TABCOOP_VERBOSE_LOG=1"`
  - 代码版本：commit `c76c840`（`debug/campaign-drift-20261212`，Release 构建安装，0 警告 0 错误）

| 轮次 | Tag | Host / Client 完整日志 | 补丁生效证据（日志核实） | `StateChecksum` 匹配 | 漂移 / 不同步 | 29,084 行 `TickBisectionTracer` 逐阶段比对 | 跨轮次哈希一致性 |
|---|---|---|---|---|---|---|---|
| **Repeat 1/3** | `mid111_econfix1` | `TABCoopMod.g3_mid111_econfix1_{host,client}_20261213_155728.log` | `IsDrawingThread` armed (`setterBound=True`) + `GatePhysicsRebuildIsolationPatch` armed & skipped `#1..#5` | **108 / 108 MATCH**（`35885..42360`） | **0** `SOFT`/`TRANSIENT`/`HARD`/`AsyncPosAlign` | 0 僵尸/死尸/建筑/投射物/单位位置差（仅 `T=39108..39173` 静止单位极微 `uPV` 瞬态差并自消） | `T=42240`: `0x04DA3E80875DC265`<br>`T=42360`: `0x17CE22EB013CEC5B` |
| **Repeat 2/3** | `mid111_econfix2` | `TABCoopMod.g3_mid111_econfix2_{host,client}_20261213_160035.log` | `IsDrawingThread` armed + `GatePhysicsRebuildIsolationPatch` armed & skipped `#1..#5` | **106 / 106 MATCH**（`35885..42240`） | **0** `SOFT`/`TRANSIENT`/`HARD`/`AsyncPosAlign` | **0 / 29,084** 非 `cH` 阶段差异（全量逐比特零差异） | `T=42240`: `0x04DA3E80875DC265`（**与 R1 逐比特一致**） |
| **Repeat 3/3** | `mid111_econfix3` | `TABCoopMod.g3_mid111_econfix3_{host,client}_20261213_160304.log` | `IsDrawingThread` armed + `GatePhysicsRebuildIsolationPatch` armed & skipped `#1..#4` | **108 / 108 MATCH**（`35885..42360`） | **0** `SOFT`/`TRANSIENT`/`HARD`/`AsyncPosAlign` | 0 实体/物理/僵尸/单位/建筑/投射物差异（全量物理与状态零差异） | `T=42360`: `0x17CE22EB013CEC5B`（**与 R1 逐比特一致**） |

### 4. 结论与待办
- 在本测试环境（`111_Backup.zxsav` `Tick 35,885 → 42,200+`，本地双实例回环）下，**3/3 次连续洁净通过**，所有已复现的 4 类确定性 bug（`cpBBTree` 陈旧 AABB、`IDThreadDrawing` 补帧分支、`Gate` 落下动画 FPS 污染 `cpSpace->shapeIDCounter`、Archon `ZXLevelState` 渲染帧刷新滞后）均已根治并构建安装就绪。

---

## 三、2026-12-13 晚 2 小时双人战役实测与 R08（风暴角）冷/热进程分叉根因定位（2026-12-13 20:51 ~ 2026-12-14 00:10）

### 1. 实战表现与回放异常现象
- **实战结果**：2026-12-13 20:51 ~ 22:58 在 `master`（`d4db124`）上进行 2+ 小时 2P 战役联机（共 16 关/重试），**全程 0 漂移、0 不同步、0 自动重同步、0 报错**（完整日志 `TABCoopMod_v0.3.4-6p_20261213_204216_p63336.log`，完整录像 `record_host_20261213_124316_p63336.jsonl`，16 份开局存档位于 `Saves\coop_session_starts\`）。
- **回放分歧现象**：切出第 16 关 **R08 风暴角**（`coop_start_20261213_223828_tick10963.zxsav`，`seed=69516259`，`inputDelay=2`，`replay_r08_20261213_223828.jsonl`，2,790 条指令，`Tick 10,963 → 46,662`）在冷启动双实例上重放时：
  - `Tick 10,963 → 16,560`（前 7/7 实战检查点）100% 逐位一致；
  - 但在 `Tick 16,560 → 17,460`（Day 6 `05:36`，约 +2.3h 后）**实战与冷启动回放分叉**（LIVE `0x23B095F0AEB3DD19` vs REPLAY `0x65AE9DEDACFE9326`），最终回放在 `Tick 43,751` 灭城失败。
  - 同时冷启动回放内 Host vs Client 自身却 547/547 全程匹配。

### 2. 排除的假设与对照实验
在 `coop_start_20261213_223828_tick10963.zxsav` 上系统排除以下变量：
1. **排除倍速/补帧**：`1x`（`r08_1x_verify`）vs `10x`（`r08_live_verify`）0/110 哈希差、0/109 Perf 差，均为 `0x65AE9DEDACFE9326`。
2. **排除 `coop_start` 存档往返丢失**：重读 Run 2 产出的 `coop_start_20261213_231627_tick10963.zxsav`（`r08_roundtrip_check`），0/110 哈希差。
3. **排除 `StartPaused` / `TABCOOP_SILENT`**：`r08_nopause_nosilent`（`StartPaused=0, Silent=0`）仍产出完全相同的 `0x65AE9DEDACFE9326`。
4. **排除录像指令保真度**：比对原录像与回放二次录制的 214/214 条指令（`10,963..17,500`），tick 与所有字段 0 差异。
5. **排除镜头平移导致的视口 `Colonist` 节流**：`r08_cam_pan_test` 仅将客机镜头移至 `(10, 10)`，客机实体数少 18 个（复现了 `actEnt` 差异），但 Host vs Client 直到 `Tick 18,088` 仍完全一致（`quant=313/3873`）。
6. **命中根因 — 热进程重载对照实验（`r08_warm_reload_test`）**：
   - 先跑约 80 tick 热身（`ReloadGeneration=1`），再返回大厅在同一热进程内重新加载同一 `coop_start` 存档（`ReloadGeneration=2`）重放：
   - `t=11,023` 立刻由冷启动的 `skip=2999/p, p1Par=0/0` 变为实战完全一致的 **`skip=3130/p, p1Par=31/34`**；
   - `t=16,843` 由 `quant=313/3873` 变为实战的 **`quant=312/3873`**；
   - **`Tick 17,460` 哈希直接从 `0x65AE9DEDACFE9326` 变为实战逐位一致的 `0x23B095F0AEB3DD19`**！

### 3. Fix #5：冷启动进程延迟初始化 `NativePhysicsDirectAccessor` / LOD / SwarmOpt 委托导致冷热双端首步不同步
- **精确根因**：
  - `NativePhysicsDirectAccessor.TryVerifyAndEnable()` 仅在首次执行 `EnsureMergedPhysicsAccessors()`（即首帧物理步 **Phase 2**）时才延迟运行。
  - 在**冷启动进程（`ReloadGeneration=1`）**进入关卡至首个物理步结束前（`Tick 0..2`），`NativePhysicsDirectAccessor.IsEnabled == false`，而**热进程（`ReloadGeneration >= 2`，已打过任意一局/重载过）**此时已经为 `true`，导致冷热双端在首步即产生 3 处确定性分叉：
    1. `QuantizeAllDynamicBodiesBaseline`、`TryRestoreDeterministicStateFromLevelScriptVariables` 与 `CaptureCurrentSavePayload` 中的 `ReadIdleTimeIfAwake` / `WriteIdleTimeIfAwake` 在冷进程静默返回 `0f` / 无操作，丢失刚体 `IdleTime`；
    2. `ZombieSimulationLodManager.PreClassifySlots`（L1845）与 `UpdateEntitySlotInDeterministicLoop`（L2015）在 `directPhys == false` 时跳过速度读取，将移动中的僵尸误判为 `bodyAtRest = true` 提前休眠；
    3. 首步 `TryRunFilteredStartUpdatePhysics` 与 `TryRunParallelStartUpdatePhysics` 因 `!IsEnabled` 退回原版路径，唤醒/触碰不同数量的刚体。
  - **实战危害**：只要房主是热进程（连打多局/重开）而客机冷重启加入（或反之），双方读取同一份快照也会在进入关卡前几个 tick 埋下亚 0.001 级误差，数千 tick 后雪崩不同步。
- **修复**：
  - `src/TABCoopMod/Determinism/LockstepClock.01_CoreAndWorker.cs`：新增线程安全的 `PreWarmDeterminismDelegates()`（同步预热 `NativePhysicsDirectAccessor.TryVerifyAndEnable()`、`EnsureMergedPhysicsAccessors()`、`ZombieSimulationLodManager.EnsureInitialized()`、`SwarmAlgorithmicOptManager.EnsureInitialized()`），并在 `ApplyDeterministicLevelBaseline`（Stage-C 恢复与基线量化之前）、`QuantizeAllDynamicBodiesBaseline` 及 `CaptureCurrentSavePayload` 入口调用。
  - `src/TABCoopMod/Determinism/ZombieSimulationLodManager.cs`：`PreClassifySlots` 与 `UpdateEntitySlotInDeterministicLoop` 在 `NativePhysicsDirectAccessor.IsEnabled == false` 时回退读取 `body.PhysicVelocity`，绝不盲目假设 `bodyAtRest = true`。

### 4. Fix #5 统计验证（3/3 连续纯冷启动复测）
- **统一配置**：纯冷启动（`ReloadGeneration=1`，`-WarmReloadOnce 0`），`coop_start_20261213_223828_tick10963.zxsav`，`replay_r08_20261213_223828.jsonl`，`ExtraEnv = "TABCOOP_SEED=69516259;TABCOOP_VERBOSE_LOG=1"`，`inputDelay=2`，`ReplaySpeed=10.0`。

| 轮次 | Tag | 区间 | Host 日志 | 补丁生效证据 | 对比实战 LIVE 检查点 | Host vs Client 误差 | 关键哈希 / Perf |
|---|---|---|---|---|---|---|---|
| **Repeat 1/3（全 20 分钟整局）** | `r08_cold_fix_full` | `10,963 → 46,703`（2,790 条指令） | `TABCoopMod.g3_r08_cold_fix_full_host_20261213_235907.log` | `[T1] NativePhysicsDirectAccessor self-check VERIFIED` 在进入关卡前完成；`t=11023 skip=3130/p p1Par=31/34` | **39 / 39 MATCH（0 DIFF）** | **0** | `T17460=0x23B095F0AEB3DD19`<br>`T46320=0xE8CDD5BADD60D3C8` |
| **Repeat 2/3** | `r08_cold_fix_r2` | `10,963 → 18,500+` | `TABCoopMod.g3_r08_cold_fix_r2_host_20261214_000527.log` | 同上（`t=11023 skip=3130/p p1Par=31/34`） | **9 / 9 MATCH（0 DIFF）** | **0** | `T17460=0x23B095F0AEB3DD19`<br>`T18420=0xD89B96A0DBC04E7B` |
| **Repeat 3/3** | `r08_cold_fix_r3` | `10,963 → 18,714` | `TABCoopMod.g3_r08_cold_fix_r3_host_20261214_000756.log` | 同上（`t=11023 skip=3130/p p1Par=31/34`） | **9 / 9 MATCH（0 DIFF）** | **0** | `T17460=0x23B095F0AEB3DD19`<br>`T18420=0xD89B96A0DBC04E7B` |

- **结论**：在本测试环境下，3/3 次纯冷启动回放均 100% 逐位复现了实战热进程（包括全 20 分钟、35,740 tick、2,790 条指令的整局 R08 风暴角全部 39/39 个检查点），彻底消除了冷/热进程首步初始化差异导致的真实联机分叉隐患。

---

## 九、2026-12-14 实战战役 R08（风暴角后半程 + 最终尸潮）两处不同步根因与修复（`Fix #6` & `Fix #7`）

### 1. 实战背景与复现资产
- **实战版本**：`v0.3.4-6p`（commit `c016c9f`），双人（Host + `DDD`）实网游玩战役；其中 R06（20 分钟）与 R04（25 分钟）全程 **0 漂移**，R08（风暴角后半程 + 12,867 僵尸最终尸潮，`Tick 46,666 → 104,580+`）出现 4 次漂移 / 3 次自动重同步。
- **关键分段复现资产**（本地回环 `127.0.0.1:27099`，`inputDelay=2`，`ReplaySpeed=10.0`）：
  - **Seg 1（`Tick 46,666 → 54,966`，Day 16 15:59 → Day 19 15:08）**：开局存档 `coop_start_20261214_213538_tick46666.zxsav` + `replay_20261214_seg1_46666.jsonl`（501 条指令），`TABCOOP_SEED=-2022024609`。
  - **Seg 2（`Tick 54,788 → 64,083`，Day 19 13:37 → Day 22 21:20）**：重同步快照 `coop_resync_20261214_214015_tick54788_g2.zxsav` + `replay_20261214_seg2_54788.jsonl`（3,755 行，1,570 条有效指令），`TABCOOP_SEED=-2022024609`。
  - **Seg 4（`Tick 104,047 → 104,605`，Day 37 03:49 → Day 37 08:36，12,870 僵尸最终尸潮，M6 `fKin > 4,500`）**：重同步快照 `coop_resync_20261214_221003_tick104047_g4.zxsav` + `replay_20261214_seg4_104047.jsonl`，`TABCOOP_SEED=-2022024609`。

---

### 2. Fix #6（Seg 1：`DXPhysicsNative.dll` 全局静态 `g_Space` Use-After-Free）

#### 根因（通过 `DXPhysicsNative.dll` 反汇编 + 6/6 100% 复现确证）
1. `DXPhysicsNative.dll` 在 RVA `0x3AE38` 维护了一个**进程级全局静态指针 `g_Space`**：
   - `Space_Create()`（`0x1800014ef`）末尾将新建的 `cpSpace*` 写入 `g_Space`；
   - `Body_SetAngle()`（`0x180002645`）直接读取全局 `g_Space` 并调用 `cpSpaceReindexShape(g_Space, shape)`。
2. 冷启动 Client 首次加载关卡时，`DXPhysicWorld.Init(10)` 先运行（把 `g_Space` 指向 Client 存活的 `cpSpace`），随后 `ApplyDeterministicLevelBaseline` 首次调用 `NativePhysicsDirectAccessor.RunSandboxVerification()`，后者调用 `Space_Create()` + `Space_Dispose()` —— **将全局 `g_Space` 覆写为了已释放的沙盒 `cpSpace` 指针（Use-After-Free）**！而 Host 进行了第 2 次重读快照，`DXPhysicWorld.Init(10)` 在沙盒验证**之后**运行，把 Host 的 `g_Space` 恢复成了存活 `cpSpace`。
3. 战役地图 R08 含有火车（`Locomotive` + 3 节 `TrainCarriage`），每物理步 `TrainCarriage.OnStartUpdatePhysics()` 均设置 `Body.PhysicAngle = Angle`：
   - Host 调用 `cpSpaceReindexShape(liveSpace, ...)` 使存活 `cpBBTree` 的 `dynTree->stamp` 每步 `+4` 并重排树节点；
   - Client 对已释放的沙盒指针执行 UAF 并跳过存活 `cpBBTree` 重建；
   - 导致 `T=46668` 起 `cpBBTree` 拓扑分叉、`T=46670 P=PostStep` 士兵仲裁列表（`ARB[109..121]` vs `ARB[163..175]`）在 6/6 复现中 100% 产生相同哈希分叉（Host `F5BFF550EE596B24` vs Client `AD8ECE6A208E431C`），精确复现实战 `Tick 48,420`（Day 17 06:58）首次漂移（`ZombieWorkerA`, `MaxDelta=0.4995`）。

#### 修复（`master`）
- `src/TABCoopMod/Determinism/LockstepClock.04_LifecycleAndRngPatches.cs`：新增 `DXPhysicWorldInitPreWarmPatch`（`DXPhysicWorld.Init(int)` Prefix），并在 `DXPhysicWorldClearPatch.Postfix` 加双保险，确保 `NativePhysicsDirectAccessor.TryVerifyAndEnable()` 永远在 `DXPhysicWorld.Init(10)` 调用 `Space_Create()` **之前**完成沙盒校验，绝不覆写存活 `g_Space`。
- `src/TABCoopMod/Determinism/LockstepClock.01_CoreAndWorker.cs`：在 `NativePhysicsDirectAccessor self-check VERIFIED` 日志追加 `liveSpaceExists=...` 便于验真。

#### 统计验证（3/3 连续干净复测 + Seg 2 全段通过）
- 统一参数：`TABCOOP_SEED=-2022024609;TABCOOP_TRACE_TICK_WINDOW=46666:49000`，双端日志均验证 `liveSpaceExists=False`。

| 轮次 | Tag | 区间 | 日志（Host / Client） | 结果 |
|---|---|---|---|---|
| **Repeat 1/3（全段）** | `seg1_fix_r1` | `46,666 → 54,966`（8,300 ticks, 501/501 cmds） | `TABCoopMod.g3_seg1_fix_r1_{host,client}_20261214_235704.log` | **0 漂移**，138/138 `StateChecksum MATCH`，7,502/7,502 trace 行 `simDiffs=0` |
| **Repeat 2/3** | `seg1_fix_r2` | `46,666 → 48,979` | `TABCoopMod.g3_seg1_fix_r2_{host,client}_20261215_000806.log` | **0 漂移**，7,502/7,502 trace 行 `simDiffs=0` |
| **Repeat 3/3** | `seg1_fix_r3` | `46,666 → 48,980` | `TABCoopMod.g3_seg1_fix_r3_{host,client}_20261215_001005.log` | **0 漂移**，7,502/7,502 trace 行 `simDiffs=0` |
| **Seg 2 复测** | `seg2_54788_check` | `54,788 → 64,083`（9,295 ticks, 1,570 cmds） | `TABCoopMod.g3_seg2_54788_check_{host,client}_20261215_000413.log` | **0 漂移**，155/155 `StateChecksum MATCH`（越过实战 `62,820/63,420/63,540`） |

---

### 3. Fix #7（Seg 4：M6 `_stagedDesiredIdByRawIdx` 缺少 `DXEntity._Index` 冲突保护导致僵尸滞留运动学池）

#### 现象与首漂信息（符合 Drift/Onset 规范）
- **发生时刻**：`T=104473 P=PostStep`（MATCH）→ `T=104473 P=PostPhys`（仅 `zH` 分叉）；对应 **Day 37, 07:28**（`104473 * 30 = 3,134,190 ms`，距 `Tick 104,047` 加载基线 `+426 ticks / +3.65 小时`）。
- **首漂实体**：`EntityId=9143371641147909269`，`Type=ZombieMediumB`；位置 `(54.595, 61.539)`（基地 `(106,89)` 西北约 59 格，45° 等距 `u≈-6.9, v≈116.1`，处于 M6 远场运动学区）；类别：**最终尸潮地图内行军僵尸（in-map swarm）**。
- **关键证据**：
  1. 两次独立复现（修复前 `seg4_104047_trace` 与仅加 `CountSyncedCellCrowd` 后的 `seg4_fix_r3`）在 `T=104473 P=PostPhys` 产生**完全一致的 64 位 XOR 差值 `0xCE3F7F1021084426`**，但 Host/Client 极性相反。
  2. `seg4_fix_r3` 的 `Perf` 显示：`tick=104467` 双端均为 `fKin=4376(q=3764)`，而 `tick=104527` 变为 **Host `fKin=4519` / `p1Par=8181/8385` vs Client `fKin=4520` / `p1Par=8175/8384`** —— 恰好相差 **1 个停泊在 M6 运动学池的僵尸**！

#### 根因（`DXVision.DXGame` 反编译 + `SwarmAlgorithmicOptManager.cs` 审计确证）
1. `DXVision.DXGame` 添加实体时赋 `entity._Index = _Entities.Count`，但 `RemoveEntityFromList` 调用 `_Entities.RemoveAt(num)` 时**从不更新后续存活实体的 `_Index`**。因此只要有实体死亡或本地 VFX 过期，新生成实体的 `_Index` 就会与现有存活实体冲突；并且 `_Entities` 包含纯本地高比特 VFX 实体（双端 `actEnt` 随时差 `1..19` 个），导致双端对新僵尸分配的 `_Index` 不同，冲突组合也随机不同。
2. `_parkedEntityIdByRawIdx` 已有 `MultiOccupantSentinel` 冲突回退，但 **`_stagedDesiredIdByRawIdx` 遗漏了冲突保护**：
   - 当共享同一 `_Index` 的实体 B 写入 `WriteStagedDesiredIdLocked(B, rawIdx, true/false)`（包括 B 从未停泊却被无条件写 `IntPtr.Zero`）时，会直接覆盖已停泊僵尸 A 的 `Entity.ID`；
   - 随后 `TryReadFastDesiredPark(A, rawIdx, out desired)` 读到 `arr[rawIdx] != ID_A` 却仍返回 `true`（权威声明 `desired = false`）；
   - 导致 `NeedsKinematicEligibilityUpdate`、`UpdateZombieKinematicEligibility` 与 `UnparkKinematicBody` 全部误判僵尸 A 未停泊而提前返回，**僵尸 A 永久滞留 M6 运动学池无法解泊**！

#### 修复（`master`：`src/TABCoopMod/Determinism/SwarmAlgorithmicOptManager.cs`）
1. 为 `_stagedDesiredIdByRawIdx` 引入完整的 `MultiOccupantSentinel` + `_stagedTrueRawIdxByEntity` + `_stagedDesiredRawIdxOccupants` 冲突追踪（`RegisterStagedDesiredTrueLocked` / `UnregisterStagedDesiredTrueLocked`）：
   - `TryReadFastDesiredPark` 遇到 `MultiOccupantSentinel` 时返回 `false`，回退读取权威 `_stagedKinematicDesired`；
   - 未处于 `desired=true` 的实体绝不写入/清空 `_stagedDesiredIdByRawIdx`；
   - 使用实体入表时缓存的 `rawIdx` 注销，确保实体 `Disposed`（`_Index = -1`）后也能精准清理占位计数；
   - `ApplyPendingKinematicTransitions` 的 `else` 分支先校验当前 `_stagedKinematicDesired` 已非 `true`（或已 `Disposed`）再解泊，避免跨逻辑帧 `false → true` 抖动误删；同时在 `_deferredParkOps` 跳过已 `Disposed` 实体时同步清理 staged 字典。
2. 保留同批 M6 确定性加固：`CountSyncedCellCrowd` 过滤 `0x8000...` 本地 VFX / 非 Dynamic / `Raven` / `Colonist`，且 `ApplyPendingKinematicTransitions` 只要 `addedParks > 0 && count > 1` 均按 `Entity.ID` 排序。

#### 统计验证（3/3 连续同参干净复测 + 1/1 异视角 VFX 压力测试）
- 统一参数：存档 `coop_resync_20261214_221003_tick104047_g4.zxsav`，`replay_20261214_seg4_104047.jsonl`，`-LoadTimeoutSec 240`，`ExtraEnv="TABCOOP_SEED=-2022024609;TABCOOP_TRACE_TICK_WINDOW=104047:104600"`（压测为 `:104900`）。双端均验证 `liveSpaceExists=False` 与 `[SwarmOpt-M6] ENGAGED at tick=104048`。
- 修复生效实证：`tick=104527` 的 `fKin` 从修复前的 `4519`（Host）/ `4520`（Client）统一收敛为双端一致的 **`fKin=4518`**（证实修复前双端分别有 1 个和 2 个僵尸因 `_Index` 冲突卡在 M6 池中）。

| 轮次 | Tag | 配置 / 区间 | 日志（Host / Client） | 结果 |
|---|---|---|---|---|
| **Repeat 1/3** | `seg4_idxfix_r1` | 默认视角，`104,047 → 104,605` | `TABCoopMod.g3_seg4_idxfix_r1_{host,client}_20261215_002656.log` | **0 漂移**，2,107/2,107 trace `simDiffs=0`，`fKin=4518 / 4661` 双端一致 |
| **Repeat 2/3** | `seg4_idxfix_r2` | 默认视角，`104,047 → 104,605` | `TABCoopMod.g3_seg4_idxfix_r2_{host,client}_20261215_003110.log` | **0 漂移**，2,107/2,107 trace `simDiffs=0`，`fKin=4518 / 4661` 双端一致 |
| **Repeat 3/3** | `seg4_idxfix_r3` | 默认视角，`104,047 → 104,605` | `TABCoopMod.g3_seg4_idxfix_r3_{host,client}_20261215_003459.log` | **0 漂移**，2,107/2,107 trace `simDiffs=0`，`fKin=4518 / 4661` 双端一致 |
| **异视角 VFX 压测** | `seg4_idxfix_camstress` | Client 视角 `(55, 62)`（强迫双端 `actEnt` 相差 15–19 个本地 VFX），直跑到 `T=104605` 战役结束 | `TABCoopMod.g3_seg4_idxfix_camstress_{host,client}_20261215_003919.log` | **0 漂移**，2,126/2,126 阶段实体/物理哈希 `stateDiffs=0`，`fKin=4518 / 4661` 双端一致 |

- **结论**：在本测试环境下，2026-12-14 R08 实战中可复现的两处核心不同步（`DXPhysicsNative` 全局 `g_Space` UAF 与 M6 `_stagedDesiredIdByRawIdx` `_Index` 冲突滞留）均已根治并通过 ≥3 次连续干净复测与异视角 VFX 压力验证。

---

## 十、2026-12-15 实战验证与 R04 石料周期性 `±7` 瞬时经济相位差根因及修复（`Fix #8`）

### 1. 2026-12-15 实网测试结果（`TABCoopMod_v0.3.4-6p_20261215_212240_p73388.log`）
- 约 1.5 小时实网双人战役测试（R04 鸦鸣矿井续打通关 + R09 巨人寒原重开 + R09 整局 `Tick 0 → 101,141` 通关）：
  - 全程 **0 次 `SOFT POS DRIFT`、0 次 `HARD DESYNC`、0 次自动重同步、0 条 `ERROR`**；
  - `liveSpaceExists=False` 验证生效（Fix #6）；R09 56 分钟整局全程 0 条 WARN。
- 唯一异常警告：R04 后半程 `Tick 73,140 ~ 82,380` 出现 23 次 `TRANSIENT STATE DRIFT (Econ=True)`，实体/位置/血量/仇恨全部一致，仅**石料**按严格 `+600 / +240` tick（每 `840` tick = `28,000 ms` = 8 游戏小时）交替相差 `±7`，并在下一个检查点由 `AsyncEconAlign` 拉平。

### 2. 根因（反编译 `ZX.Entities.Building` + `ZX.Components.CResourceGenerator` + `ZXSystemMapLayers` 确证）
1. `CResourceGenerator` 每 8 游戏小时（`28,000 ms = 840 ticks`）结算一次产矿；一旦建筑 `Enabled` 切换，`CResourceGenerator.OnEnabledChanged`（`#=zIk2EaEJTf3c6`）会**立即把 `Counter` 清零归 `0.0`**。
2. 录像 `record_host_20261215_132844_p73388.jsonl` 显示 Host（P1）在 `Tick 72,811` 与 `Tick 72,889` 连续建造了两座 `EnergyWoodTower`（正好对应 `73,740 - 840 = 72,900`）。
3. 原版建造模式中，本地玩家悬停特斯拉塔虚影时，UI/渲染线程直接向共享模拟数组 `ZXSystemMapLayers.EnergyGrid`（`#=zVXTH1ahoIxQNg$omKQ==`）加减 `+1/-1` 预览值（`isPreview=true`）；同时逻辑线程每 30 tick 调用 `Building.DetectIfHasEnergy`（`#=zDGe0WvyHfDUGJ1AUiA==`）：
   - 该方法既**无锁**读取被 UI 线程并发改写的 `EnergyGrid[cell]`，又读取纯本地 UI 状态 `InBuildingModeExtraEnergyEnabled` / `CurrentEntityInBuildModeValid.Cell` 并在 `InRange(ghost.Cell, this.Cell, EnergyTransferRadius + 1)` 时将门槛 `num++` 提到 `2`；
   - 鼠标移动期间 `CurrentEntityInBuildModeValid.Cell` 与 `LastCellWithEnergyTransfer`（或正在执行 `-1` 移除旧预览的瞬态窗口）错位时，单座特斯拉塔覆盖的建筑会读到 `EnergyGrid[cell] == 1 < num(2)`，仅在操作建造的本机瞬时触发 `HasEnergy = false → Enabled = false → CResourceGenerator.Counter = 0.0`！
   - 若落到采石场/锯木厂上，会产生永久性的 8 小时资源结算相位差（本局中恰好 `+600 / +240` 周期、石料 `±7`）；若落到防御塔/兵营/特斯拉塔上，甚至可能造成单端停火或训练暂停引发真正不同步。

### 3. 修复（`master`）
- **`src/TABCoopMod/Sync/CoopTechManager.cs`**：将已有的预览隔离能量网格镜像 `_realEnergyGrid` 由 `ushort[,]` 升级为 `uint[,]`，并配套独立 `Algorithms.PathFinderFast(_realEnergyGrid)`（与原版完全一致的参数配置），使增量更新（`ApplyRealEnergyCellsDelta`）与路径连通查询（`HasDeterministicEnergyPathToAnyCC`）均完全不碰被 UI 预览污染的 `ZXSystemMapLayers.EnergyGrid`。
- **`src/TABCoopMod/Patches/CoopTechPatches.cs`**：新增 `Patch_Building_DetectIfHasEnergy_Deterministic`（Harmony Prefix on `Building.#=zDGe0WvyHfDUGJ1AUiA==(bool)`），在确定性联机模式（非加载期、非 TABModLoader 运行时）下改用 `CoopTechManager` 的预览隔离网格与独立寻路器判定 `HasEnergy`，彻底剥离 `InBuildingModeExtraEnergyEnabled` / `CurrentEntityInBuildModeValid` 对逻辑模拟的干扰，同时完整保留本地绿框能量预览 UI。
- **`src/TABCoopMod/Core/ObfuscatedSymbols.cs`**、`GameBridge.01_BindingsAndInit.cs`、`GameBridge.04_MayorLobbyAndMapGen.cs`、`GameBridge.05_MultiFactionCoreAndEconomy.cs`：新增 `Field_Building_LastEnergyMapChanges`（`#=zDjMSafkpOxu$qE6IsiYr3soLEnLxLpcF_A==`）绑定与桥接访问器。
- **状态**：Release 构建通过（0 警告 / 0 错误）并已安装至本机游戏目录（未启动游戏；实机验证待下轮联机/回放测试）。






