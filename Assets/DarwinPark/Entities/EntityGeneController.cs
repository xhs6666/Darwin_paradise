using DarwinPark.Core;
using DarwinPark.Entities.Logic;
using DarwinPark.Entities.Stats;
using DarwinPark.Genetics;
using DarwinPark.Genetics.Mutation;
using System;
using System.Collections.Generic;
using UnityEngine;

// ★ 修复（防Bug回归）：普通CPU层级确认空组件诊断字符串仍在生命/基因等高频入口分配；正常缺失改TryGet即时读取。
// ★ 修复（防Bug回归）：可选组件允许正常缺失，使用即时TryGet，保留安装/销毁可见性并消除编辑器空查询分配。
namespace DarwinPark.Entities
{
    // ★ 核心修复：新增实体自带生命阶段枚举
    public enum AgeState { Infant, Adult, Elder }

    public class EntityGeneController : MonoBehaviour
    {
        public Genome Genome = new();
        public GenomeEvaluation Evaluation { get; private set; }
        // ★ 适配：强类型热路径能力快照，随评估更新，避免高频字符串字典查询。
        public EntityCapabilitySnapshot Capabilities { get; private set; }
        // ★ 新增（基因—部件—营养一体化重构 Phase A）：64B 事件驱动器官机能烘焙快照，热循环 O(1) 只读、零部件遍历。
        public BakedOrganProfile OrganProfile { get; private set; }

        public void SyncOrganProfile(IReadOnlyList<ExpressedPart> parts)
        {
            if (Evaluation == null) return;
            OrganProfile = OrganProfileBaker.Bake(Evaluation, parts, (ushort)(LogicRevision & 0xFFFF));
        }
        public int LogicRevision {get;private set;}
        public string EcologySourceId {get;set;}
        // ★ 适配：孵化组件在 Begin 登记，常见非卵实体在子步中无需反复查找缺失组件。
        internal Ecology.EggIncubation Incubation {get;set;}
        internal bool IsIncubating=>Incubation!=null&&Incubation.Incubating;
        // ★ 适配：欠算的模拟时间属于个体，存档后继续补算，不能因拆组/读档丢失。
        [HideInInspector] public float PendingSimulationTime;
        public event Action<GenomeEvaluation> OnEvaluationChanged;

        [Header("成长设置")]
        public float growthInterval = 5f;
        public float mutationChance = 0.3f;
        // ★ 适配：mutationChance仅保留旧档兼容；自然变异的名额与频率由全局规则卡控制。
        [HideInInspector] public bool IsGestating = false;

        [Header("环境选择压力（由 EntityEnvironmentHazard 写入）")]
        [HideInInspector] public float EnvironmentGeneSuppression = 0f;
        [HideInInspector] public float EnvironmentMutationChance = 0f;
        [HideInInspector] public string EnvironmentGeneId = "gene_environment";
        [HideInInspector] public float EnvironmentAdaptationTarget = -1f;

        // ★ 核心修复：新增 CurrentAge 属性，供繁殖和生长逻辑调用
        public AgeState CurrentAge { get; set; } = AgeState.Infant;

        private Dictionary<GeneInstance, IGeneLogic> _activeLogics = new();
        private readonly List<IGeneLogic> _simulationLogics=new List<IGeneLogic>();
        private readonly Dictionary<string,GeneEvaluation> _evaluations=new Dictionary<string,GeneEvaluation>(StringComparer.Ordinal);
        private readonly HashSet<GeneInstance> _genomeMembership=new HashSet<GeneInstance>();
        private readonly List<GeneInstance> _removedLogics=new List<GeneInstance>();
        private GeneEvaluation _nullIdEvaluation;
        private int _snapshotRevision=-1;
        // ★ 适配：活跃执行计划独立管理过滤和批内组件复用，不改变个体生命周期/营养的时间交付。
        private readonly Simulation.ActiveSimulationPlan _activePlan=new();
        public int LogicSnapshotBuilds {get;private set;}
        private static NamePoolJson _namePool;private static bool _namePoolLoaded;
        private bool _isRecalculating = false;
        private EntityLifeCycle _life;private Ecology.CombatIntent _combat;private Ecology.EntityStateController _state;
        private Logic.CentralGeneLogic _frameCentral;
        public Ecology.PlantPhenology Plant {get;private set;}
        internal EntityManualControl ManualControl;
        internal float AttackCooldown;
        private int _mutatedStages;
        public int StageMutationChecks {get;private set;}
        // ★ 适配：恢复已登记的阶段，读档不重复触发生命阶段事件。
        public int MutatedStageMask=>_mutatedStages;
        public void RestoreStageState(AgeState age,int mask,int checks){CurrentAge=age;_mutatedStages=mask;StageMutationChecks=checks;}

        private void Awake()
        {
            LoadGenesFromJson("entity_default");
            Recalculate();
        }

        private void Update()
        {
            // ★ 优化：EntityWorkScheduler 活跃时直接单次静态布尔返回，消除 1,200+ 实体每帧重复 ServiceLocator 与字典哈希查表。
            if (Simulation.EntityWorkScheduler.IsActive) return;
            // ★ 修复（防Bug回归）：基因逻辑、成长及突变共用模拟时间，不能只让日历加速。
            float dt = ServiceLocator.TryGet<SimulationClock>(out var clock) ? clock.GameDeltaTime : Time.deltaTime;
            if (Simulation.EntityWorkScheduler.Handled(this)) return;
            Simulation.EntityWorkScheduler.AdvanceUnscheduled(this, dt);
        }

        public void AdvanceSimulation(float dt)=>AdvanceSimulation(dt,true);
        internal void AdvanceSimulation(float dt,bool advancePlant)
        {
            // ★ 适配：只在主动性能采样期间计时，定位完整场景的实际消耗。
            using var performance=DarwinPark.Core.PerformanceTimings.Measure(DarwinPark.Core.PerformanceTimings.Area.Genes);
            // ★ 适配：联机生态只在管理员进程推进，副本不能发生独立变异或出生。
            if (dt <= 0f||WorldAuthority.IsReplica) return;
            // ★ 适配：物理/搬运改变位置后更新已存在的邻居快照，不在每个小步重建索引。
            Ecology.EntityNeighborhood.ObservePosition(this);
            // ★ 适配：卵孵化前不登记出生阶段或执行普通基因行为，孵化后从幼年开始。
            if(IsIncubating){Incubation.Advance(dt);return;}
            if (_isRecalculating) return;
            if(advancePlant)Plant?.Advance(dt);
            // ★ 修复（防Bug回归）：生命与反击组件在实体生命周期内复用，不能每个模拟子步重复GetComponent。
            if(_life==null){_life=GetComponent<EntityLifeCycle>();if(_life==null&&GetComponent<EntityStats>()!=null)_life=gameObject.AddComponent<EntityLifeCycle>();}
            if(_combat==null)_combat=DarwinPark.Core.OptionalComponent.Read<Ecology.CombatIntent>(this)??gameObject.AddComponent<Ecology.CombatIntent>();
            // ★ 关键修复：4 分片累积 dt（通常 0.15~0.40s）若按 0.1s 切 4 个子步，会把分片省下的 75% CPU 算力全部抵消并引发低帧子步雪崩！
            // 仅在极端单步跨度（>0.45s，如高倍加速或休眠大跨度补算）时才拆分子步，常规分片合并步直接 1 步完成。
            int steps = dt <= 0.45f ? 1 : DarwinPark.Core.SimulationSubsteps.Count(dt);
            // ★ 适配：行为计时仍逐小步，物理转向只在本批最后一步执行。
            Simulation.ActionMotionBatch.Begin(this,dt);
            // ★ 修复（防Bug回归）：禁用组件复用时不建批缓存；两项均关闭时直接运行原逻辑快照，作为真实回退路径。
            bool reuse=SimulationOptimization.Current.activeComponentReuse;
            bool planned=SimulationOptimization.Current.activeExecutionPlan||reuse;
            if(reuse)Simulation.ActiveSimulationBatch.Begin(this,_activePlan);
            try
            {
            for(int index=0;index<steps;index++)
            {
                float step=DarwinPark.Core.SimulationSubsteps.Slice(dt,index,steps);
                Simulation.ActionMotionBatch.Step(this,index==steps-1);
                // ★ 适配：寿命由单一组件推进，基因复制/失效/重新挂载不会重置或重复推进年龄。
                _life?.Advance(step);
                if(_life!=null && _life.HasDied)return;
                // ★ 适配：反击记忆随模拟步长推进，暂停或倍率切换不会消耗真实秒数。
                _combat.Advance(step);
                // ★ 适配：独立状态机先按配置选择意图，所有复制行动基因随后共用一个行为写入者。
                if(_snapshotRevision==LogicRevision&&_frameCentral==null)_state?.Advance(step);
                // ★ 新增：显式任务按模拟时间推进，暂停不消耗计划；植物的补给/休息无需安装大脑。
                Simulation.ActiveSimulationBatch.Read<Ecology.EntityActivityPlan>(this)?.Advance(step);
                // ★ 修复（防Bug回归）：仍使用逻辑快照防止重算时修改集合，但复用缓冲区，避免每个实体每个子步分配新列表。
                // ★ 适配：优化重复计算，只在逻辑重算后重建快照；回调中的重算仅标记失效，不能修改正在遍历的列表。
                if(_snapshotRevision!=LogicRevision)
                {
                    _simulationLogics.Clear();
                    _frameCentral=null;
                    foreach(var logic in _activeLogics.Values)
                    {
                        // ★ 适配：仅内置中枢移出子步。扩展逻辑继续按原小步运行。
                        if(logic.GetType()==typeof(Logic.CentralGeneLogic))
                        {
                            _frameCentral??=Logic.GeneBehaviorAuthority.Primary<Logic.CentralGeneLogic>(this);
                            if(_frameCentral?.GetType()==typeof(Logic.CentralGeneLogic))continue;
                            _frameCentral=null;
                        }
                        _simulationLogics.Add(logic);
                    }
                    _snapshotRevision=LogicRevision;_activePlan.Invalidate();LogicSnapshotBuilds++;
                    if(_frameCentral==null)_state?.Advance(step);
                }
                if(planned)_activePlan.Run(this,_simulationLogics,step);
                else foreach(var logic in _simulationLogics)logic.OnUpdate(step);
            }
            // ★ 适配：位置与刚体只在这批最后写一次；代谢、寿命、显式任务保留实际模拟步长。
            var central=_snapshotRevision==LogicRevision?_frameCentral:Logic.GeneBehaviorAuthority.Primary<Logic.CentralGeneLogic>(this);
            // ★ 修复（防Bug回归）：玩家攻击由控制入口消费，失去中枢或中枢受抑不会吞掉输入。
            if(ManualControl!=null)ManualControl.AdvanceAttack(dt);
            if(central?.GetType()==typeof(Logic.CentralGeneLogic))central.OnUpdate(dt);
            }
            finally{if(reuse)Simulation.ActiveSimulationBatch.End(this);Simulation.ActionMotionBatch.End(this);}
        }

        internal void RefreshMovementState(float dt)=>_state?.Advance(dt);

        // ★ 新增：基因纯计算流水线的输入/输出快照，实现工作线程纯数学求值与主线程状态提交解耦。
        internal readonly struct PureEvaluationInput
        {
            public readonly Genome Genome;
            public readonly bool IsGestating;
            public readonly float EnvironmentGeneSuppression;
            public readonly IReadOnlyDictionary<string, float> AdditionalSuppression;
            public readonly AgeState Age;
            public readonly float Size;
            public readonly bool InitializeSex;
            public readonly bool UseSeededRng;
            public readonly ulong SexSeed;
            public readonly int ExpectedRevision;

            public PureEvaluationInput(
                Genome genome,
                bool isGestating,
                float environmentGeneSuppression,
                IReadOnlyDictionary<string, float> additionalSuppression,
                AgeState age,
                float size,
                bool initializeSex,
                bool useSeededRng,
                ulong sexSeed,
                int expectedRevision)
            {
                Genome = genome;
                IsGestating = isGestating;
                EnvironmentGeneSuppression = environmentGeneSuppression;
                AdditionalSuppression = additionalSuppression;
                Age = age;
                Size = size;
                InitializeSex = initializeSex;
                UseSeededRng = useSeededRng;
                SexSeed = sexSeed;
                ExpectedRevision = expectedRevision;
            }
        }

        internal readonly struct PureEvaluationResult
        {
            public readonly GenomeEvaluation Evaluation;
            public readonly ulong SignatureHash;
            public readonly int GeneCount;

            public PureEvaluationResult(GenomeEvaluation evaluation, ulong signatureHash, int geneCount)
            {
                Evaluation = evaluation;
                SignatureHash = signatureHash;
                GeneCount = geneCount;
            }
        }

        internal static ulong ComputeSignatureHash(Genome genome)
        {
            ulong h = 14695981039346656037UL;
            if (genome?.Genes == null) return h;
            var genes = genome.Genes;
            for (int i = 0; i < genes.Count; i++)
            {
                var g = genes[i];
                h = MixText(h, g.DefinitionId);
                h = MixText(h, g.StateId);
                h = Mix(h, (uint)BitConverter.SingleToInt32Bits(g.Value));
                h = Mix(h, (uint)g.Tier);
                h = Mix(h, g.Enabled ? 1UL : 0UL);
                h = Mix(h, (uint)BitConverter.SingleToInt32Bits(g.CopyStrength));
                var missing = g.MissingStateIds;
                int mCount = missing?.Count ?? 0;
                h = Mix(h, (uint)mCount);
                for (int m = 0; m < mCount; m++) h = MixText(h, missing[m]);
            }
            return h;

            static ulong Mix(ulong hash, ulong val) => unchecked((hash ^ val) * 1099511628211UL);
            static ulong MixText(ulong hash, string text)
            {
                if (text == null) return Mix(hash, 0x9E3779B97F4A7C15UL);
                hash = Mix(hash, (uint)text.Length);
                return Mix(hash, (uint)StringComparer.Ordinal.GetHashCode(text));
            }
        }

        // ★ 新增：纯 C# 无 Unity API 求值内核，可直接在 ThreadPool/Parallel.For 中并发执行。
        internal static PureEvaluationResult EvaluatePure(in PureEvaluationInput input)
        {
            if (input.InitializeSex)
            {
                if (input.UseSeededRng)
                {
                    var rng = new DeterministicRng(input.SexSeed);
                    SexTraits.Initialize(input.Genome, ref rng);
                }
                else
                {
                    SexTraits.Initialize(input.Genome);
                }
            }

            var evaluation = GeneValueResolver.Resolve(
                input.Genome,
                input.IsGestating,
                input.EnvironmentGeneSuppression,
                additionalSuppression: input.AdditionalSuppression);

            evaluation.Attributes = EntityAttributeProcessor.Process(
                evaluation.Attributes,
                evaluation.Genes,
                input.Age,
                input.Size,
                input.IsGestating);

            ulong signatureHash = ComputeSignatureHash(input.Genome);
            return new PureEvaluationResult(evaluation, signatureHash, input.Genome?.Genes.Count ?? 0);
        }

        internal bool TryBeginGather(bool useSeededRng, ulong sexSeed, out PureEvaluationInput input)
        {
            if (_isRecalculating || Genome == null)
            {
                input = default;
                return false;
            }
            Simulation.ActiveSimulationBatch.Invalidate(this);
            Simulation.EntityWorkScheduler.Wake(this);
            DarwinPark.Core.OptionalComponent.Read<Ecology.AntColonyMember>(this)?.EnforceGenome();

            var stats = GetComponent<EntityStats>();
            float size = 1f;
            if (stats != null && stats.TryGet("size", out float s)) size = s;

            input = new PureEvaluationInput(
                Genome,
                IsGestating,
                EnvironmentGeneSuppression,
                Ecology.AntColonyMember.ExpressionSuppression(this),
                CurrentAge,
                size,
                !WorldAuthority.IsReplica,
                useSeededRng,
                sexSeed,
                LogicRevision);
            return true;
        }

        internal void ApplyEvaluated(in PureEvaluationResult output, in PureEvaluationInput expected)
        {
            if (_isRecalculating) return;
            // 若在 Gather 到 Commit 之间其他实体的事件意外改写了本实体输入条件，则退回主线程同步重算一次保证一致。
            if (Genome == null || Genome.Genes.Count != output.GeneCount ||
                LogicRevision != expected.ExpectedRevision ||
                IsGestating != expected.IsGestating ||
                EnvironmentGeneSuppression != expected.EnvironmentGeneSuppression ||
                CurrentAge != expected.Age)
            {
                Recalculate();
                return;
            }

            _isRecalculating = true;
            try
            {
                // ★ 适配：优化重复计算，重算复用成员表和移除缓冲，不为每次环境表达变动重新分配集合。
                _genomeMembership.Clear();
                _genomeMembership.UnionWith(Genome.Genes);

                var previousEvaluation = Evaluation;
                Evaluation = output.Evaluation;
                // ★ 适配：只有实际生态角色改变才作废当帧统计，基因数值的普通波动沿用同一份计数。
                PopulationMaintenance.EcologyExpressionChanged(previousEvaluation, Evaluation);

                // ★ 适配：优化重复计算，建立一次实例ID索引，供重算、行动及界面查询；重复/缺省ID保持原Find的首项语义。
                _evaluations.Clear();
                _nullIdEvaluation = null;
                foreach (var evaluation in Evaluation.Genes)
                {
                    var id = evaluation.Gene.InstanceId;
                    if (id == null)
                    {
                        if (_nullIdEvaluation == null) _nullIdEvaluation = evaluation;
                    }
                    else if (!_evaluations.ContainsKey(id))
                    {
                        _evaluations.Add(id, evaluation);
                    }
                }

                // ★ 2. 清理旧逻辑：如果基因被移除、被禁用，或者因为被抑制而失效，就删掉它的逻辑
                _removedLogics.Clear();
                foreach (var kvp in _activeLogics)
                {
                    var eval = GetEvaluation(kvp.Key);

                    // 如果基因不在了，或者未启用，或者被抑制到失效 (!eval.IsActive)
                    if (!_genomeMembership.Contains(kvp.Key) || !kvp.Key.Enabled || eval == null || !eval.IsActive ||
                        kvp.Value.GetType().Name != eval.Definition.LogicScriptId)
                    {
                        _removedLogics.Add(kvp.Key);
                    }
                }
                // ★ 修复（防Bug回归）：出错变异会原地更换 DefinitionId，旧逻辑必须释放并重建，不能继续执行旧行动/旧事件。
                foreach (var g in _removedLogics)
                {
                    if (_activeLogics[g] is IDisposable disposable) disposable.Dispose();
                    _activeLogics.Remove(g);
                }

                _removedLogics.Clear();
                Capabilities = EntityCapabilitySnapshot.Build(Evaluation);
                // ★ 新增（Phase A）：无视图/无头模式先按基因评估烘焙基线器官快照，随后由 EntityBodyView 写入真实部件几何烘焙结果。
                if (OrganProfile.Revision == 0 || OrganProfile.Revision != (ushort)(LogicRevision & 0xFFFF))
                    OrganProfile = OrganProfileBaker.Bake(Evaluation, null, (ushort)(LogicRevision & 0xFFFF));
                // ★ 新增：根据基因表达与年龄阶段动态同步实体真实体型与根缩放，解决体型一致/部件固定问题。
                EntityBodySizeSystem.Sync(this, Evaluation);
                OnEvaluationChanged?.Invoke(Evaluation);

                // 3. 挂载新逻辑：只挂载有效且还未挂载的基因
                // ★ 修复（防Bug回归）：部分逻辑脚本（如微生物/寄生初始化）在 Initialize 中可能增删 Genome.Genes，改用索引遍历避免 foreach 抛出集合已修改异常。
                var catalog = CompiledGeneCatalog.Current;
                var genesList = Genome.Genes;
                for (int gi = 0; gi < genesList.Count; gi++)
                {
                    var gene = genesList[gi];
                    if (gene == null || !gene.Enabled) continue;

                    var eval = GetEvaluation(gene);
                    if (eval == null || !eval.IsActive) continue; // 被抑制失效，不挂载

                    if (_activeLogics.ContainsKey(gene)) continue;

                    GeneDefinition def = eval.Definition;
                    if (def == null)
                    {
                        def = catalog != null && catalog.TryGetEntry(gene.DefinitionId, out var entry)
                            ? entry.Definition
                            : GeneDatabase.Get(gene.DefinitionId);
                    }
                    if (def == null || string.IsNullOrEmpty(def.LogicScriptId)) continue;

                    var logic = GeneLogicRegistry.CreateLogic(def.LogicScriptId);
                    if (logic != null)
                    {
                        logic.Initialize(this, gene);
                        _activeLogics[gene] = logic;
                    }
                }
            }
            finally
            {
                // ★ 修复（防Bug回归）：订阅方/逻辑初始化失败后仍释放重算锁，并让下一子步重新捕获可能已变更的逻辑。
                _isRecalculating = false;
                _snapshotRevision = -1;
            }
            // ★ 适配：标签新增/移除、出错换基因或受抑后同步更新实体状态授权。
            Simulation.ActiveSimulationBatch.Invalidate(this);
            Ecology.EntityStateController.Rebind(this);
            _state = DarwinPark.Core.OptionalComponent.Read<Ecology.EntityStateController>(this);
            LogicRevision++;
            Plant = Ecology.PlantPhenology.Rebind(this, Plant);
            // ★ 适配：必须在新逻辑挂载和状态授权完成后刷新生产者分类，避免使用旧表达。
            Ecology.EntityNeighborhood.Changed(this);
        }

        public void Recalculate()
        {
            // ★ 适配：按需区分重算、签名与实际行为成本。
            using var performance = DarwinPark.Core.PerformanceTimings.Measure(DarwinPark.Core.PerformanceTimings.Area.GeneRecalculation);
            if (!TryBeginGather(false, 0, out var input)) return;
            var result = EvaluatePure(in input);
            ApplyEvaluated(in result, in input);
        }

        /// <summary>
        /// ★ 新增：环境压力写入。压力变化较大时才重算，避免每帧重建评估。
        /// </summary>
        public void ApplyEnvironmentPressure(float suppression, float mutationChance, string adaptationGeneId, float targetValue)
        {
            EnvironmentMutationChance = Mathf.Clamp01(mutationChance);
            EnvironmentGeneId = string.IsNullOrEmpty(adaptationGeneId) ? "gene_environment" : adaptationGeneId;
            EnvironmentAdaptationTarget = targetValue;

            suppression = Mathf.Max(0f, suppression);

            // ★ 修复（防Bug回归）：旧版只比较 `_lastAppliedSuppression` 且阈值 0.75，
            // 当压力从 0.4 回到 0 时差值不足 0.75，抑制值会永久残留。
            // 现在始终用当前生效值做比较，并保证“压力归零”一定能触发恢复。
            float delta = Mathf.Abs(suppression - EnvironmentGeneSuppression);
            bool mustReset = suppression <= 0.01f && EnvironmentGeneSuppression > 0.01f;
            if (delta > 0.3f || mustReset)
            {
                EnvironmentGeneSuppression = suppression;
                Recalculate();
            }
        }

        // ★ 新增：统一按实例ID查询表达，不能让每个行动/生产子步各建闭包遍历整份基因列表。
        public GeneEvaluation GetEvaluation(GeneInstance gene)
        {if(gene==null)return null;return gene.InstanceId==null?_nullIdEvaluation:_evaluations.TryGetValue(gene.InstanceId,out var value)?value:null;}

        // ★ 适配：独立静止核按原逻辑插入顺序取得快照，不能按基因列表重新排序行为。
        internal void CopySimulationLogics(List<IGeneLogic> result){result.Clear();result.AddRange(_activeLogics.Values);}

        public IGeneLogic GetLogic(GeneInstance gene)
        {
            if (gene != null && _activeLogics.TryGetValue(gene, out var logic)) return logic;
            return null;
        }

        private void OnDestroy()
        {
            // ★ 适配：纯 C# 逻辑在移除/销毁时释放；仅停用控制器冻结测试时仍保留可查询的评估与逻辑。
            foreach(var logic in _activeLogics.Values)if(logic is IDisposable disposable)disposable.Dispose();
            _activeLogics.Clear();_simulationLogics.Clear();_evaluations.Clear();_genomeMembership.Clear();_removedLogics.Clear();_nullIdEvaluation=null;
        }

        public void LoadGenesFromJson(string jsonId)
        {
            var asset = Resources.Load<TextAsset>($"Entities/{jsonId}");
            if (asset == null)
            {
                Genome = GeneMutator.CreateBaseGenome();
                return;
            }

            var data = JsonUtility.FromJson<EntityGeneData>(asset.text);
            Genome = new Genome();
            foreach (var g in data.genes)
            {
                Genome.Add(GeneInstance.Create(g.definitionId, g.value, g.tier));
            }
        }

        // ★ 修复（防Bug回归）：实体只抽取本名，后缀由母系或种群身份决定。
        private static NamePoolJson NamePool()
        {
            if(!_namePoolLoaded)
            {
                _namePoolLoaded=true;
                var asset=Resources.Load<TextAsset>("Names/name_pool");
                if(asset!=null)
                    try
                    {
                        var pool=JsonUtility.FromJson<NamePoolJson>(asset.text);
                        if(pool?.givenNames==null||pool.givenNames.Count==0||
                            pool.givenNames.Exists(value=>string.IsNullOrWhiteSpace(value)||value.Trim()!=value||value.Contains('·'))||
                            new HashSet<string>(pool.givenNames,StringComparer.Ordinal).Count!=pool.givenNames.Count)
                            throw new ArgumentException("实体本名词条为空、重复或带有分隔符");
                        _namePool=pool;
                    }
                    catch(ArgumentException ex){Debug.LogWarning("[命名] Names/name_pool 无效："+ex.Message);}
                else Debug.LogWarning("[命名] 缺少 Names/name_pool，使用回退名称");
            }
            return _namePool;
        }

        public string GetRandomName()
        {
            var pool=NamePool();
            return pool==null?"无名生物":pool.givenNames[UnityEngine.Random.Range(0,pool.givenNames.Count)];
        }

        // ★ 修复（防Bug回归）：旧档只纠正配置中明确列出的模板名，并用已保存的 ID 稳定取名。
        internal static string RestoreLegacyName(string name,string entityId)
        {
            var pool=NamePool();
            if(pool==null||string.IsNullOrEmpty(name)||pool.legacyTemplateNames==null||
                !pool.legacyTemplateNames.Contains(DarwinEntity.FirstName(name)))return name;
            uint hash=2166136261;
            foreach(char value in entityId??name)hash=unchecked((hash^value)*16777619);
            return pool.givenNames[(int)(hash%(uint)pool.givenNames.Count)];
        }
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetNamePool(){_namePool=null;_namePoolLoaded=false;}

        public float GetAttribute(string id)
        {
            if(Evaluation==null)return 0;
            float value=Evaluation.Attributes.TryGetValue(id,out var v)?Ecology.EcologyMotion.ResolveAttribute(this,id,v):0;
            return id=="attack"&&value<=0?Ecology.AntColonyCombat.MinimumAttack(this):value;
        }

        public void TryStageMutation(AgeState stage)
        {
            // ★ 适配：两种模式共用旧档阶段位，切到阶段模式不能补抽已过去的阶段；调用方统一重算阶段属性。
            int bit=1<<(int)stage;if((_mutatedStages&bit)!=0)return;
            _mutatedStages|=bit;StageMutationChecks++;
            // ★ 适配：阶段模式允许一次抽签；重算仍由生命周期调用方统一执行，避免双重重算。
            Simulation.StageMutationPolicy.TryMutate(this);
        }
    }
}
