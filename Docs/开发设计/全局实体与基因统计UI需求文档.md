# 全局实体与基因统计 UI 与信息需求文档

[返回文档目录](../README.md) · [基因与生态](基因与生态.md) · [基因与注册表审计](基因/基因与注册表审计.md)

文档版本：v1.0 · 创建日期：2026-11-30  
适用模块：`DarwinPark.Genetics` / `DarwinPark.Entities` / `DarwinPark.Gameplay` / `DarwinPark.UI`  
适用模式：自由模式、生存模式、联机房主/成员（全模式统一只读开放）

---

## 1. 需求背景与目标

当前底栏第一页（世界页）的 `MapEntityStatisticsUI` 仅提供实体总数、幼/成/老分布和单基因快速筛选；底栏第二页的 `PopulationWorkbench` 聚焦于「种群（蚁群/狼群）」档案。随着系统引入 **31 个内置基因**、**无实体微生物与三态寄生**、**数据驱动栖息地（陆生/水生/两栖）** 以及 **隐藏基因来源 ID（`OriginGeneId`）**，玩家与开发者缺少一个全局视角来观察：

1. 全星球存活实体的宏观结构（生态位、栖息地、健康/疾病、死亡归因、生存模式谱系占比）；
2. 全部基因在当前世界中的携带率、生效/失效率与状态分化；
3. **每个变异基因的演化起源**（最早由哪一个实体变异产生、经过多少代扩散到多少现存个体）；
4. **现存实体与初始始祖实体的血缘/演化关系**（初始投放模板与初始个体各自繁衍了多少后代、派生出了哪些新基因）。

本文档明确第一页入口改造、统计独立页面的 UI 布局、信息架构、底层数据契约、性能预算与分工验收标准，供协作开发直接落地。

---

## 2. 页面入口与导航流程

```mermaid
flowchart LR
    P1["底栏第一页 · 独立「全局统计」卡片"] -->|"点击「进入全局统计页面」或快捷页签按钮"| MODAL["全局统计窗口 GlobalEntityStatisticsWorkbench"]
    MODAL --> T1["页签1：全局总览"]
    MODAL --> T2["页签2：全局基因统计"]
    MODAL --> T3["页签3：基因来源与初始实体关系"]
```

### 2.1 第一页（世界页）入口规范

- **挂载位置**：底栏第一页独立卡片 `GlobalEntityStatisticsCardUI`（[GlobalEntityStatisticsCardUI.cs](../../Assets/DarwinPark/UI/GlobalEntityStatisticsCardUI.cs)），紧接 `SimulationRulesPanel` 右侧排列（`240×164`，与统计卡、规则卡同高同皮肤）；窄屏宽度不足时自动折叠为右上角独立「全局统计」入口按钮。
- **卡片内容**：
  - 实时摘要展示：存活实体数与活跃基因种数、初始始祖谱系数与已记录变异株系数、陆/水/两栖/微生物栖息地分布。
  - 操作按钮：主按钮 **「进入全局统计页面」**（打开总览）及快捷入口 **「基因统计」**、**「基因来源」**。
  - 自由模式与生存模式下均保持可见且可点击，自动跟随左侧卡片位置自适应排版。
- **交互行为**：
  - 点击后调用 `GlobalEntityStatisticsWorkbench.Ensure().Open(defaultTab)`。
  - 若当前处于放置模式或实体操控模式，自动执行 `EntityPlacementTool.Instance?.CancelPlacement()` 与 `EntityPossessionInput.Suspend()`。

---

## 3. 统计页面整体布局规范

复用 `PopulationWorkbench`（[PopulationWorkbench.cs](../../Assets/DarwinPark/UI/PopulationWorkbench.cs)）已验证的模态窗口范式，确保视觉风格、输入门控与分辨率自适应完全一致：

- **窗口尺寸**：居中模态窗 `min(1140, Screen.width - 24) × min(720, Screen.height - 24)`，`GUI.depth = -950`，皮肤 `RuntimeMenuTheme.Apply()`。
- **防穿透遮罩**：在 `UIRoot.MainCanvas` 上创建全屏透明 `Image` 遮罩（同 `PopulationWorkbenchInputBlocker`），阻断点击穿透到底栏与星球射线。
- **输入与时钟门控**：
  - 打开时：单人模式自动暂停 `SimulationClock`（记录 `_wasRunning`），设置 `GameInputGate.Blocked = true`，解锁并显示鼠标指针。
  - 关闭时（点击右上角「关闭」或按 `Esc`）：销毁遮罩、恢复 `GameInputGate.Blocked`、光标状态与原时钟运行状态。
  - 需将 `GlobalEntityStatisticsWorkbench.Instance?.Visible == true` 纳入 `GameMainMenu.Update()` 与 `WorldHudInputLifecycle.cs` 的模态判定，避免 `Esc` 同帧误弹暂停菜单。

### 3.1 窗口骨架划分

```text
+----------------------------------------------------------------------------------+
| [标题] 全局实体与基因统计   |  [世界模式徽章: 自由/生存]   存活实体: 842  [刷新] [关闭] |
+----------------------------------------------------------------------------------+
| [总览]  [全局基因统计]  [基因来源与初始实体]                                          |
+----------------------------------------------------------------------------------+
|                                                                                  |
|                           当前页签内容区（独立滚动/分页）                           |
|                                                                                  |
+----------------------------------------------------------------------------------+
| [底部状态栏] 上次采样时间：第 3 年 4 月 12 日 · 数据口径：当前存活实体（含历史起源档案）  |
+----------------------------------------------------------------------------------+
```

---

## 4. 四大页签信息与交互明细

### Tab 1：全局总览（Overview）

采用 **2×2 卡片网格** 展示世界宏观运行状态：

| 卡片区域 | 展示指标 | 数据来源 |
| --- | --- | --- |
| **1. 实体规模与年龄结构** | 存活总数、世界实体上限（`EntityPopulationLimit.Maximum`）、**年龄结构纵向排列**（幼年 / 成年 / 老年各自独立一行 + 进度条 + 数量与占比）、历史最高生存占比（仅生存模式显示） | `EntityRegistry.All`、`EntityPopulationLimit` |
| **2. 生态位与栖息地分布** | 生态位：生产者 / 消费者 / 分解者 / 无实体微生物 / 未分类（数量 + 占比条）；栖息地：陆生 / 水生 / 两栖（数量 + 占比条） | `EcologyRoles.Classify`、`MicroorganismGeneLogic.IsMicroorganism`、`SpawnHabitatRegistry.Resolve` |
| **3. 健康与寄生态势** | 健康个体数、患病（`diseased`）个体数、被寄生控制（`parasite_controlled`）个体数、按疾病类型（营养衰竭症/蚀血热/神经寄生操控）细分计数 | `EntityDiseaseHost`、`DiseaseEntityStateRegistry` |
| **4. 死亡归因统计** | 累计死亡总数与分项计数：饥饿、溺水、温度压力、溺水+温度、战斗、寿终、共享结算、其他 | `EntityDeathSettlement.LossCount(EntityLossCause)` |

---

### Tab 2：全局基因统计（Global Gene Analytics）

采用 **顶部筛选条 + 左列表 / 右详情双栏布局**：

- **顶部筛选条**：
  - 分类下拉框：全部分类 / 生长与修复 / 营养 / 行动 / 生殖 / 环境适应 / 探测 / 中枢 / 社会；
  - 排序方式：按携带实体数降序（默认） / 按生效数降序 / 按层级（Tier）升序 / 按变异株系（不同 `OriginGeneId` 数量）降序；
  - 搜索框：按基因中文名或 ID 过滤。
- **左侧基因总表（每页 14 行）**：
  - 列项：`图标 + 基因名 (Tier)` | `携带数 (占存活%)` | `生效数 / 失效数` | `变异株系数` | `平均基因值`
  - 选中任意基因后，右侧刷新详情面板。
- **右侧基因详情面板**：
  1. **状态分支分布**：列出该基因所有 `states` 的当前激活实体数与横向柱状占比（例如 `gene_host_parasitism` 分别展示营养寄生/血量寄生/控制寄生人数）。
  2. **失效原因 Top 3**：汇总 `GeneFailureReasons`（如缺少前置依赖、被 `gene_reproduction` 抑制、有效强度不足 10）。
  3. **快捷跳转**：按钮 **「查看该基因的所有变异来源 →」**（跳转至 Tab 3 并自动按该 `DefinitionId` 过滤）。

---

### Tab 3：基因来源与初始实体关系（Gene Origin & Founder Lineage）

本页签为核心分析页面，包含 **子切换开关**：`[按基因来源株系查看]` 与 `[按初始实体谱系查看]`。

> **隐私/显示原则**：`GeneInstance.OriginGeneId`（格式 `{8位16进制实体ID}_{基因ID}`）属于**内部隐藏溯源键**，UI **不得直接裸露原始字符串**给普通玩家；界面统一展示由起源档案映射出的可读名称（如「突变株 #01 · 源自 初始实体『青岚』」）。仅当开启开发者诊断开关时，可在悬浮提示中附带内部 8 位十六进制来源码以便排查。

#### 子视图 A：基因来源株系（Gene Origin Strains）

- **筛选器**：按基因类型筛选、按“仅看现存传播株系 / 含已灭绝株系”切换、排序（按现存携带数 / 首次变异时间）。
- **左侧株系列表（按 `OriginGeneId` 聚合，分页展示）**：
  - `株系标签`（如 `水中自养 · 突变株 #02`）
  - `最早变异实体`（起源实体名称 + 存活状态徽章：`存活` / `已故`）
  - `所属初始始祖`（关联到该起源实体追溯至的初始实体名称/模板）
  - `现存携带数`（占全图携带该基因实体的比例 %）
- **右侧株系详情**：
  1. **起源档案卡**：最早变异实体名称、变异发生游戏时间（第 X 年 X 月 X 日）、发生世代（第 N 代）、变异类型（出错迁移 / 复制进化 / 数值偏移）。
  2. **与初始实体关系链**：展示 `初始始祖（模板名） → (间隔世代数) → 最早变异实体 → 当前现存后代（N 个）`。
  3. **扩散分布**：该株系在各个现存种群（`PopulationBehavior.GroupId`）中的分布人数。
  4. **操作按钮**：若起源实体仍存活，显示 **「定位起源实体」**；始终提供 **「在名录中查看全部携带体」**（跳 Tab 4）。

#### 子视图 B：初始实体谱系关系（Founder Lineage Overview）

- **初始实体定义**：新世界初次生态投放（`NaturalWorldSeeder`）、或自由模式手动放置/随机生成且无亲本的初代实体（`Generation == 0`，其 `FounderEntityHexId = EntityHexId`）。
- **左侧初始实体列表（按现存后代数降序，分页展示）**：
  - `始祖名称` + `初始模板标签`（如 `默认生产者` / `默认移动者` / `无实体微生物` / `手动投放`）
  - `始祖状态`（存活 / 已故）
  - `现存直系与旁系后代数` & `占全图存活总数比例 (%)`
  - `最高繁衍世代`（Max Generation）
  - `原生变异基因数`（该初始实体谱系最早变异出的独立基因株系数量）
- **右侧始祖谱系详情**：
  1. **谱系扩张指标**：现存后代数、占全图比例进度条、后代年龄分布（幼/成/老）、现存生态位构成（是否从生产者演化出消费者或水生分支）。
  2. **由本始祖谱系最早变异出的基因清单**：列出所有起源实体归属该 `FounderEntityHexId` 的基因株系（基因名、现存携带数、是否跨出本谱系通过有性繁殖流入其他始祖谱系）。
  3. **基因交流关系（有性繁殖杂交）**：展示「本始祖后代携带了多少来自其他始祖的变异基因」以及「本始祖产生的变异基因流入了哪些其他始祖谱系」。

---

### Tab 4：实体名录与快速定位（Entity Directory）

- **组合过滤条件**：支持从 Tab 2/Tab 3 带入筛选条件（`基因 ID`、`OriginGeneId 株系`、`FounderEntityHexId 始祖`、`仅存活/仅患病/仅受控`、关键词搜索）。
- **列表项（每页 12 行）**：实体名、年龄、生态位、当前实体状态（含患病/寄生控制）、世代（第 N 代）、所属初始始祖。
- **单行操作**：`[定位]`（关闭窗口并将 `OrbitCamera` 聚焦到该实体）、`[详情]`（打开 `GeneInspectorUI` 查看完整面板）。

---

## 5. 数据契约与后端补充需求

### 5.1 现有已落地可直接复用的数据

| 数据项 | 现有位置 | 说明 |
| --- | --- | --- |
| 实体 8 位 16 进制 ID | `DarwinEntity.EntityHexId` | 唯一短标识，已接入 `EntitySaveState` 持久化 |
| 隐藏基因来源 ID | `GeneInstance.OriginGeneId` | 格式 `{8位16进制实体ID}_{基因ID}`，变异时写入、繁殖时继承 |
| 亲本名与来源模板 | `DarwinEntity.MaternalName`、`EntityGeneController.EcologySourceId` | 已有谱系基础字段 |
| 死亡归因计数 | `EntityDeathSettlement.LossCount(EntityLossCause)` | 已按死因实时统计 |
| 疾病与寄生状态 | `EntityDiseaseHost`、`DiseaseEntityStateRegistry` | 已记录当前疾病与控制状态 |
| 生成区域（栖息地） | `SpawnHabitatRegistry.Resolve(GenomeEvaluation)` | 数据驱动陆生/水生/两栖分类 |

### 5.2 协作开发需补充的最小数据模型

为保证**始祖实体或最早变异实体死亡后，统计页仍能完整回溯「基因来源」与「与初始实体关系」**，需在 `DarwinPark.Entities` 与 `WorldSaveData` 中补充以下轻量结构：

```csharp
// 1. 挂载在 DarwinEntity / EntitySaveState 上的血缘字段
public string FounderEntityHexId; // 初代实体生成时等于自身 EntityHexId；繁殖时继承母本（有性繁殖同时可记录 FatherFounderHexId）
public string FounderTemplateName; // 初代实体来源模板名（如“默认生产者 · 自养繁衍”或“手动投放”）
public int Generation; // 初代为 0，每次繁殖 child.Generation = parent.Generation + 1

// 2. 世界级基因起源与始祖档案（随 WorldSaveData.ecology 或独立分区持久化）
[Serializable]
public sealed class FounderArchiveRecord
{
    public string founderHexId;
    public string displayName;
    public string templateName;
    public float createdGameTime;
}

[Serializable]
public sealed class GeneOriginArchiveRecord
{
    public string originGeneId;       // 隐藏主键：{originEntityHexId}_{definitionId}
    public string definitionId;
    public string originEntityHexId;
    public string originEntityName;
    public string founderHexId;       // 最早变异实体归属的初始始祖
    public int generation;
    public float discoveredGameTime;
    public string mutationKind;       // "Error" / "Duplicate"
}
```

> **写入时机**：
> - **初始实体创建**（`NaturalWorldSeeder` / `RandomPlanetSpawner` / `WorldEntityActions.SpawnBatch` / `EntityPlacementUtility.Spawn`）：当 `Generation == 0` 且 `FounderEntityHexId` 为空时，将其写入 `FounderArchiveRecord`。
> - **繁殖继承**（`EcologyReproduction.Spawn`）：`child.FounderEntityHexId = parent.FounderEntityHexId`，`child.Generation = parent.Generation + 1`。
> - **基因变异**（`MutationRoundController` / `StageMutationPolicy`）：当 `GeneMutator.Mutate` 产生新的 `OriginGeneId` 且档案中尚未记录时，追加一条 `GeneOriginArchiveRecord`。

---

## 6. 性能预算与工程约束

1. **禁止常驻每帧全图扫描**：窗口关闭（`!Visible`）时零计算开销；窗口打开后仅在 `Open()`、切换页签、点击「刷新」或间隔 `1.0s` 时执行一次单趟 `O(N)` 聚合快照。
2. **千实体零 GC 压力**：聚合结果缓存在复用集合（`Dictionary` / `List`）中，渲染 `OnGUI` 只遍历当前分页（每页 12～14 条），禁止在 `OnGUI` 内执行全表 LINQ 查询或字符串拼接。
3. **跨程序集依赖遵守分层**：
   - `FounderArchiveRecord` / `GeneOriginArchiveRecord` 与聚合服务 `GlobalStatisticsSnapshot` 置于 `DarwinPark.Entities`；
   - 存档读写接入 `DarwinPark.Gameplay`（`WorldSaveData` / `WorldSaveSections`），对旧存档缺省字段保持向后兼容（旧档实体若缺失 `FounderEntityHexId`，按现有实体自视为初代兜底）；
   - `GlobalEntityStatisticsWorkbench` 置于 `DarwinPark.UI`，并注册至 `DarwinPark.UI.csproj`（提供有效 32 位 `.meta` GUID，UTF-8 无 BOM）。

---

## 7. 协作分工与验收清单

| 阶段 / 责任模块 | 交付内容 | 验收标准 |
| --- | --- | --- |
| **A. 数据与血缘层**（`DarwinPark.Entities`） | `FounderEntityHexId` / `Generation` 字段与繁殖继承；`GeneOriginArchive` 世界档案；`GlobalStatisticsSnapshot` 单趟聚合器 | 1000 实体下全量聚合耗时 `< 2ms`；起源实体死亡后档案仍可查到名称与归属始祖 |
| **B. 存档兼容层**（`DarwinPark.Gameplay`） | `WorldSaveData` / `WorldSaveSections` 读写新档案字段；返回主菜单清理静态档案 | 新档保存/读档后始祖列表与基因来源数 100% 一致；旧档无报错正常加载 |
| **C. UI 表现层**（`DarwinPark.UI`） | `MapEntityStatisticsUI` 增加「全局统计」入口按钮；实现 `GlobalEntityStatisticsWorkbench` 四页签；接入 `GameMainMenu` 与 `WorldHudInputLifecycle` 模态门控 | 自由/生存模式入口排版无重叠；UI 不裸露原始 `OriginGeneId` 字符串；`Esc` 关闭不穿透到暂停菜单；定位/详情跳转准确 |
| **D. 回归与构建验收** | `dotnet build DarwinPark.Editor.csproj` 0 错误；`.NET 8` 单元测试覆盖始祖继承、基因来源聚合、跨始祖杂交流动统计 | 编译 0 错误；全项目 `.meta` 32 位 GUID 唯一无 BOM |
