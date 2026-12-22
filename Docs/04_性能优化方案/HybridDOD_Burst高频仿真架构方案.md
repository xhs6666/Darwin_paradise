# 《达尔文乐园》Hybrid DOD 高频仿真架构方案
> **核心策略**：**Burst + Job System + 自研 `EntitySimStore`（SoA 非托管数组）+ `RenderMeshInstanced`** 跑高频仿真，低频业务（UI、42 基因编辑、存档、RTS 外交、灾害配置）留在 C#——以约 **15% 的改造成本** 拿到完整 Unity DOTS **85%~90% 的性能**。  
> **视觉融合方案**：[画面表现升级与视频目标对齐方案.md](../02_系统策划案/画面表现升级与视频目标对齐方案.md)（偏真实低模部件 + 硬面着色 + 分级阴影 + 稀疏事件微粒，与本架构共享同一条 `EntitySimStore → Burst → RenderMeshInstanced` 数据流）。  
> **目标**：1,000 实体（含 ~300 活跃移动动物，2560×1385 实机）稳定 **55~60 FPS**；2,500 实体稳定 **40~50 FPS**；5,000 实体稳定 **30+ FPS**。

---

## 一、前置历史踩坑与防复发硬约束（遵循 `agent.md` 规则 0）

在设计本方案前已核对 `agent.md` 规则 4 与 `Docs/06_历史验证归档/2026-12-21专项验证/`，以下 6 条为**不可突破的红线**：
1. **不禁用可交互实体 `Collider`、不强改移动动物 `isKinematic`**：避免拉远观察时实体停滞或右键无法打开信息面板。
2. **不在 `FixedUpdate` 追帧步跳过动态刚体引力**：避免无重力漂移后下一帧拉回造成前进后退抖动。
3. **不用粗格 `ShoreDistance` 绕过河道认证**：细河位于两格之间，必须通过已认证的 `LandMotionCorridors`（含细河与坡度认证）放行，防止踩河后 `TryRecoverShallowShore` 原地闪退。
4. **分片步长与子步协同**：`_injured` 与 `_active` 共享总活跃分片，常规合并步 `dt <= 0.45s` 单步推进且分片路径不重复调用 `AdvanceCore`。
5. **保持完整焊接球面地形网格**：仅关闭 `PlanetTerrain` 的 `shadowCastingMode = Off`（已消除 400 万~1,208 万阴影面），不做非整除低模替换避免六面接缝与河海 Z-fighting 闪烁。
6. **固着植物接地低速即锁定 `isKinematic`**：避免斜坡上数百株植物滞留物理求解。

---

## 二、架构边界划分（15% 改造面 vs 85% 零重写面）

```mermaid
flowchart LR
    subgraph CSharp["保留 C# 低频业务层（零重写 · 85% 代码量）"]
        U1["UI 面板 / 食物网 / 趋势图 / 基因树"]
        U2["42 基因 JSON / 突变 / 部件拼接"]
        U3["存档序列化 / RTS 外交 / 灾害规则 / 玩家手控"]
    end

    subgraph DOD["Hybrid DOD 高频非托管内核（仅改造 15% 热路径）"]
        S["EntitySimStore<br/>NativeArray&lt;SimTransform / SimVitals / BakedOrganProfile&gt;<br/>O(1) Swap-Back 稠密存储"]
        P1["Pipeline 1: Burst 地面直采 + 走廊认证 Job<br/>替代 PlanetGravityBatch .NET Parallel.For"]
        P2["Pipeline 2: Burst 代谢 + 环境伤害双缓冲 Job<br/>合并 ParallelVitalsBatch + EntityEnvironmentHazard"]
        P3["Pipeline 3: Burst CSR 空间网格 + 觅食感知 Job<br/>替代 ParallelPerceptionBatch + EntityNeighborhood"]
        P4["Pipeline 4: Burst 视锥裁剪 + 矩阵打包 Job<br/>直通 FarBodyBatchRenderer RenderMeshInstanced"]
        S --> P1
        S --> P2
        S --> P3
        S --> P4
    end

    CSharp <-->|低频稀疏事件 / 属性变更通知| DOD
```

---

## 三、四条高频 Burst 管线详细设计

### 管线 1：物理地面直采与岸线走廊 Burst 化（直击当前 #1 热点）
- **现状痛点**：`PlanetGravityBatch.FixedUpdate` 使用 `.NET Parallel.For` 抢占线程池，且 `LandMotionCorridors.ContainsSweep` 与地形三角形采样在主线程/托管对象上反复指针跳转。
- **改造方案**：
  1. 新建 `Assets/DarwinPark/Planet/Terrain/LandCorridorNativeCache.cs`：地形建图后将 `LandMotionCorridors` 的分块认证表（每块安全水面上界、最小陆地半径、通行位图）与 `PlanetTerrainData.FaceHeights` 一次性拷贝为只读 `NativeArray`（仅占 ~4 MB）。
  2. 新建 `Assets/DarwinPark/Entities/CoreSim/BurstGravityProbeJob.cs`（`[BurstCompile] IJobParallelFor`）：
     - 在工作线程中对本物理步所有动态体并行计算：**局部方向 → 地表三角形法线与高度 → 水位浸没深度 → `LandMotionCorridors` 精确安全扫掠认证（含细河与坡度）**。
     - 输出紧凑 `NativeArray<BurstGroundResult>`（`SurfacePoint`, `Normal`, `Altitude`, `Underwater`, `CorridorSafe`）。
  3. 主线程 `PlanetGravityBatch.FixedUpdate` 只需 1 次紧凑循环，把 `BurstGroundResult` 应用到 `Rigidbody`（`AddForce` / 缓存 `Align` / 仅对 `!CorridorSafe` 的 ~15% 近岸实体执行 `SafeVelocityLocal`）。
- **预期收益**：`PlanetGravityBatch` 总耗时从 `17.8 ms → ~4.5 ms`（省 **~13 ms**），且零线程争抢、零河道闪退。

### 管线 2：代谢 + 环境温湿度/溺水 合并 Burst 双缓冲管线
- **现状痛点**：`ParallelVitalsBatch` 已经跑在 Burst 双缓冲上（已压到 `0.76 ms`），但 `EntityEnvironmentHazard`（`1.28 ms`）仍在主线程逐实体查 `PlanetClimateSystem` 温湿度与计算冷热/溺水压力。
- **改造方案**：
  1. 将 `PlanetClimateSystem` 当前月份的温湿度纹理（`256×128`）导出为只读 `NativeArray<float>`（每月变更时更新 1 次）。
  2. 将温度/湿度双线性采样、冷热适应缺口、压力抑制系数并入 `ParallelVitalsBatch` 的同一个 `[BurstCompile] VitalsAndHazardJob`（帧末 `Schedule`，下一帧首零阻塞 `Complete` 提交）。
  3. 仅当 Job 标记 `NeedSlowPath = 1`（血量低触发修复、饥饿扣血、溺水或死亡阈值）时，主线程才回调原 `EntityVitals` / `EntityEnvironmentHazard` 完整逻辑。
- **预期收益**：`EntityVitals + EntityEnvironmentHazard` 合计从 `~2.1 ms → ~0.4 ms`（省 **~1.7 ms**），零托管分配。

### 管线 3：Burst 球面 CSR 空间网格 + 并发觅食/避敌感知
- **现状痛点**：`EntityWorkScheduler` 内的 `CentralGeneLogic`（`4.54 ms`）与 `ParallelPerceptionBatch`（`.NET Task.Run` 托管数组）仍存在托管分配与主线程同步瓶颈。
- **改造方案**：
  1. 复用已建好的 [SimSpatialAndEventPipeline.cs](file:///d:/unity_project/Darwin_paradise/Assets/DarwinPark/Entities/CoreSim/SimSpatialAndEventPipeline.cs)（`[BurstCompile] ComputeCellKeysJob` + O(N) CSR 空间哈希）。
  2. 新增 `[BurstCompile] BatchForagingPerceptionJob : IJobParallelFor`：在工作线程内遍历实体所在球面格及 3×3 邻格，基于 `EntitySimStore.Transforms` + `Vitals` + `Organs`（64B `BakedOrganProfile` + 4 维营养缺口 `SpecialNutrients`）并行输出每个移动实体的 **`BestFoodSlot` / `BestPreySlot` / `NearestThreatSlot`**。
  3. `CentralGeneLogic` 直接 O(1) 读取 Burst 感知结果，无需再在主线程扫描邻居列表。
- **预期收益**：`CentralGeneLogic + EntityNeighborhood` 合计从 `~6.6 ms → ~2.0 ms`（省 **~4.6 ms**），GC 再降 **40%+**。

### 管线 4：`EntitySimStore` → `FarBodyBatchRenderer` Burst 视锥裁剪与矩阵直通
- **现状痛点**：`FarBodyBatchRenderer.Draw`（`3.78 ms`）每帧仍在主线程遍历上千个 `EntityBodyView` 读取 `MeshRenderer` 与矩阵。
- **改造方案**：
  1. 将实体的渲染原型索引（`ArchetypeId`）、颜色（`BodyColor` / `Tint`）、4Hz `OrganDynamicScale` 与缩放矩阵同步存入 `EntitySimStore` 非托管数组。
  2. `FrustumCullAndPackJob`（`[BurstCompile] IJobParallelFor`）直接从 `EntitySimStore` 并发完成 6 平面视锥裁剪、LOD 判定与 `Matrix4x4` 组装，主线程仅按原型执行 1~4 次 `Graphics.RenderMeshInstanced`（单批 1023）。
- **预期收益**：`FarBodyBatchRenderer.Draw` 从 `3.78 ms → ~0.7 ms`（省 **~3.1 ms**）。

---

## 四、分阶段实施里程碑与耗时预算

| 里程碑 | 实施内容 | 预计耗时 | 1,000 实体 (300 动物) 预期帧率 |
|---|---|---:|---:|
| **当前基线** | 已完成 P0~P3 + 关闭主地形阴影投射 | — | **~40 FPS (`25 ms`)** |
| **M1（最高 ROI）** | 管线 1：`LandCorridorNativeCache` + `BurstGravityProbeJob` 接管 `PlanetGravityBatch` | 1~2 天 | **~52~58 FPS (`17~19 ms`)** |
| **M2** | 管线 3：`BatchForagingPerceptionJob` 接入 `SimSpatialAndEventPipeline` 与 `CentralGeneLogic` | 1~2 天 | **60 FPS 满帧 (`13~15 ms`)** |
| **M3** | 管线 2 + 管线 4：气候 Burst 并入 `ParallelVitalsBatch` + `FarBodyBatchRenderer` 直读 `EntitySimStore` | 1~2 天 | **2,500 实体 45+ FPS / 5,000 实体 30+ FPS** |

> 每完成一个里程碑均独立编译验收（`verify_unity_compile.py editor` + `dotnet build` 0 错误）、保留开关支持一键回滚对照，并同步归档至 `Docs/06_历史验证归档/` 与 `agent.md` 规则 4 台账。
