# 30 — native 速度 nv 的含义 + 相机/视角耦合 LOD 的线索 2026-12-03

> 用户提示：快照同步不会同步所有状态，有些状态继承而不重置（编队、选中保留；视角不保留、同步为主机视角）。
> 本文记录 `nv` 的准确含义，以及“相机/视角 → LOD/物理”耦合这一新的静态排查方向。

## 1. `nv` 是什么

- `nv` 来自 `NativePhysicsDirectAccessor.ReadVel(handle)`：
  `*(PointF*)((byte*)handle + 0x30)`（`DXPhysicsNative.dll`，原生 `cpBody` 结构，`0xB8` 字节）。
  即 **原生 Chipmunk `cpBody` 的线速度**（`BodyVelOffset=0x30`；位置 `0x28`、力 `0x38`、角 `0x40`、
  idleTime `0xB0`、sleepingRoot `0xA0`）。
- 它负责：每个物理步 `Space_Step` 用它**积分位置**，并被力/重力/碰撞冲量修改 → 就是单位/僵尸/抛射物
  实际移动速度。`nv` 分叉 = 移动分叉。
- `mv` 是 managed `DXPhysicBody.Velocity`，由物理读回/量化后写回的**镜像**（`LockstepClock.cs:1667/1672/
  1678/1679` 等），不是原生求解器的权威速度。
- 对应实体：所有 `PhysicalType=Dynamic` 的实体——玩家单位（Sniper/SoldierRegular/Worker）、僵尸
  （WorkerB/DressedA/MediumA/B/StrongA）、抛射物、可拾取物、尸体。

## 2. 用户线索与代码印证

- **编队/选中保留**：mod 在 resync 时**显式捕获/恢复选区组**：
  `CoopSessionManager.cs:2706 _pendingResyncSelectionGroups = GameBridge.CaptureSelectionGroupEntityIds();`
  `CoopSessionManager.cs:2719 GameBridge.RestoreSelectionGroupEntityIds(saved);`
  （`GameBridge.cs:1618/1658`，基于 `ZXLevelState.GetSelectionGroups`）。
- **视角同步为主机**：相机不保留，会被同步到主机视角（用户实测）。
- **相机/视角是“会影响逻辑”的状态**：
  - `ZombieSimulationLodManager` 每 tick 用**本地相机**算 LOD 边界：
    `_localCamSceneBounds = RectangleF.Inflate(DXScene.Current.CameraArea, 16, 16)`（`ZombieSimulationLodManager.cs:901-908`），
    并在 `1091-1095` 用它 `Contains` 判定来**跳过（休眠）僵尸**。
    → **LOD/休眠是相机依赖的**：相机不一致，则“被跳过更新的僵尸”集合不同 → 位置/物理速度漂移。
  - `DXGame.SetCamera` 在 `IsIADeterministic` 时会同步调用 `UpdatePhysics`（`LockstepClock.cs:3955` 注释），
    且 `UpdatePhysics_Enter` 对 async/main 线程有门控（`3975-3982`）→ 相机更新与物理步是耦合的。

## 3. 新的静态假设

- resync 后相机被同步为主机视角，但若**同步时机/首帧相机状态**在两端不完全一致（客户端在同步前仍用自己的
  相机），则 `_localCamSceneBounds` 不同 → **相机依赖的 LOD 跳过不同** → 僵尸更新/休眠集合不同 →
  native 速度/位置分叉（正是 +6 tick、nv 先差、数量一致的现象）。
- 选区/编队被保留，属于本地 UI 状态；目前看对“空转”模拟影响不大，但需确认其未进入被哈希/参与逻辑的状态。
- 相机本身是 sim-relevant（LOD/SetCamera→physics），所以“相机同步为主机”是必要的；关键是**时序**与
  是否在首帧 tick 前达到一致。

## 4. 建议的静态排查（不盲目测试）

1. **相机同步路径与时序**：客户端在何处、何时把相机设为主机视角（`SetCameraWorld`/`OnSetCamera`/
   SessionStart）；是否保证在重载后第一个 sim tick 之前完成；两端 `DXScene.Current.CameraArea` 在 tick 0
   是否严格相等。
2. **相机依赖 LOD**：`ZombieSimulationLodManager` 的 `_localCamSceneBounds` 用法是否应改为**与相机无关**
   （例如用模拟状态/Watcher，而不是本地 CameraArea），或在 tick 0 强制两端相机一致后再允许 LOD。
3. **SetCamera → UpdatePhysics 门控**：确认相机 pass 触发的物理步在两端一致（`AllowPhysicsThisFrame`/
   `_asyncTickInFlight` 门控），不会因相机调用次数/线程不同而多/少走物理步。
4. **选区/编队**：确认 `GetSelectionGroups` 不在 `StateHasher`/确定性逻辑中读取；若会，则需同样归一。

## 5. 更正（重要）

- 上文的“相机→LOD→模拟”假设**不成立**：`ZombieSimulationLodManager` 里用 `_localCamSceneBounds`
  跳过更新的分支**只作用于 `ZombieKind_CosmeticLocal`**（`ZombieSimulationLodManager.cs:1086-1105`），
  该类注释为 `Colonist, Raven (0x8000... non-synced ambient visuals)`，是**本地装饰/视觉实体**，
  ID 高 bit 置位、不进确定性模拟。真实僵尸走后面的 tile/zone/watcher 路径，不使用相机。
  → 因此“主机/客机视角不同会立刻漂移”不成立；相机位置本身不是漂移根因。
- 真正“渲染相关但影响逻辑”的耦合更可能在：
  1. **CSprite 动画状态**：`UpdateSceneObjectParallel` 在**渲染帧**、仅对**本地相机可见实体**更新
     `CurAnim/TimeAnimationStart/AnimProgress`（`LockstepClock.cs:220/6762`）；`CMovable` 步态/跳跃读
     `AnimProgress`。渲染帧节奏或可见性不同 → 动画状态不同 → 步态力不同 → native 速度分叉。
  2. **物理子步调度**：物理 12Hz、逻辑 30Hz；确定性模式下 `UpdatePhysics` 会挂在 `SetCamera`/渲染
     （`LockstepClock.cs:3955`，`AllowPhysicsThisFrame` 门控）。帧节奏不同 → 子步相位/数量不同 → 速度。
- 下一步静态目标改为：核查 `UpdateSceneObjectParallel` 对动画状态的写入是否与渲染帧/可见性强耦合、
  `CMovableSpriteProgressSyncPatch` 是否足以消除该依赖；以及物理子步是否严格由逻辑 tick 驱动而非渲染帧。
