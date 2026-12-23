using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using DarwinPark.Core;
using DarwinPark.Entities.Ecology;
using DarwinPark.Entities.Stats;
using DarwinPark.Entities.Vitals;
using UnityEngine;

// ★ 修复（防Bug回归）：可选组件允许正常缺失，使用即时TryGet，保留安装/销毁可见性并消除编辑器空查询分配。
namespace DarwinPark.Entities.Simulation
{
    // ★ 新增：由GameBootstrap运行时挂载。交互/受伤实体先算，静止近邻共享基础变化，个体身份和繁殖不合并。
    [DefaultExecutionOrder(-100)] public sealed class EntityWorkScheduler:MonoBehaviour
    {
        private static EntityWorkScheduler _instance;
        private readonly Dictionary<EntityGeneController,EntityScheduleEntry> _entries=new Dictionary<EntityGeneController,EntityScheduleEntry>();
        private readonly List<EntityScheduleEntry> _active=new List<EntityScheduleEntry>();
        private readonly List<EntityScheduleEntry> _controlled=new List<EntityScheduleEntry>(),_injured=new List<EntityScheduleEntry>();
        private readonly List<StationaryCohort> _groups=new List<StationaryCohort>();
        private readonly List<StationaryCohort> _pool=new List<StationaryCohort>();private int _usedGroups;
        private readonly Dictionary<(Vector3Int,CohortCompatibility),StationaryCohort> _cells=new Dictionary<(Vector3Int,CohortCompatibility),StationaryCohort>();
        // ★ 适配：结构化基因组签名替代巨型 StringBuilder 拼接，消除 float.ToString("R") 字符串分配。
        private sealed class GenomeSignatureKey : IEquatable<GenomeSignatureKey>
        {
            private readonly struct GeneFields
            {
                public readonly string DefinitionId;
                public readonly string StateId;
                public readonly int ValueBits;
                public readonly int Tier;
                public readonly bool Enabled;
                public readonly int CopyStrengthBits;
                public readonly string[] MissingStateIds;

                public GeneFields(DarwinPark.Genetics.GeneInstance gene)
                {
                    DefinitionId = gene.DefinitionId;
                    StateId = gene.StateId;
                    ValueBits = BitConverter.SingleToInt32Bits(gene.Value);
                    Tier = gene.Tier;
                    Enabled = gene.Enabled;
                    CopyStrengthBits = BitConverter.SingleToInt32Bits(gene.CopyStrength);
                    var m = gene.MissingStateIds;
                    int count = m?.Count ?? 0;
                    if (count > 0)
                    {
                        MissingStateIds = new string[count];
                        for (int i = 0; i < count; i++) MissingStateIds[i] = m[i];
                    }
                    else
                    {
                        MissingStateIds = Array.Empty<string>();
                    }
                }
            }

            private readonly int _hashCode;
            private readonly GeneFields[] _genes;

            public GenomeSignatureKey(EntityGeneController controller)
            {
                ulong h = EntityGeneController.ComputeSignatureHash(controller.Genome);
                _hashCode = unchecked((int)(h ^ (h >> 32)));
                var list = controller.Genome?.Genes;
                int count = list?.Count ?? 0;
                _genes = count == 0 ? Array.Empty<GeneFields>() : new GeneFields[count];
                for (int i = 0; i < count; i++) _genes[i] = new GeneFields(list[i]);
            }

            public override int GetHashCode() => _hashCode;
            public override bool Equals(object obj) => obj is GenomeSignatureKey other && Equals(other);

            public bool Equals(GenomeSignatureKey other)
            {
                if (ReferenceEquals(this, other)) return true;
                if (other == null || _hashCode != other._hashCode || _genes.Length != other._genes.Length) return false;
                for (int i = 0; i < _genes.Length; i++)
                {
                    ref readonly var a = ref _genes[i];
                    ref readonly var b = ref other._genes[i];
                    if (a.ValueBits != b.ValueBits || a.Tier != b.Tier || a.Enabled != b.Enabled || a.CopyStrengthBits != b.CopyStrengthBits) return false;
                    if (!string.Equals(a.DefinitionId, b.DefinitionId, StringComparison.Ordinal)) return false;
                    if (!string.Equals(a.StateId, b.StateId, StringComparison.Ordinal)) return false;
                    if (a.MissingStateIds.Length != b.MissingStateIds.Length) return false;
                    for (int m = 0; m < a.MissingStateIds.Length; m++)
                        if (!string.Equals(a.MissingStateIds[m], b.MissingStateIds[m], StringComparison.Ordinal)) return false;
                }
                return true;
            }
        }

        private readonly Dictionary<GenomeSignatureKey,int> _signatures=new Dictionary<GenomeSignatureKey,int>();
        private readonly HashSet<int> _liveSignatures=new HashSet<int>();private readonly List<GenomeSignatureKey> _retiredSignatures=new List<GenomeSignatureKey>();
        private int _nextSignature;private bool _signaturesDirty;
        private readonly HashSet<EntityGeneController> _present=new HashSet<EntityGeneController>();
        private readonly List<EntityGeneController> _removed=new List<EntityGeneController>();
        private long _membership=-1;
        private double _simulationTime;private float _phaseInterval,_phaseRadius;private int _phaseBuckets;private bool _stagger;
        public long RepresentativeSteps {get;private set;}
        public long SharedMemberSteps {get;private set;}
        public int DormantMembers {get;private set;}
        public int CohortPoolSize=>_pool.Count;
        public int SignatureCacheSize=>_signatures.Count;
        public static void Ensure(GameObject owner){if(_instance==null)owner.AddComponent<EntityWorkScheduler>();}
        private void Awake(){if(_instance!=null&&_instance!=this){Destroy(this);return;}_instance=this;}
        private void OnDestroy(){if(_instance==this)_instance=null;_entries.Clear();}
        public static bool IsActive => _instance != null && _instance.isActiveAndEnabled;
        public static bool Handled(EntityGeneController genes)=>_instance!=null&&_instance.isActiveAndEnabled&&_instance._entries.TryGetValue(genes,out var entry)&&entry.frame==Time.frameCount;
        // ★ 适配：环境与代谢均只查一次调度条目，避免同帧重复散列相同实体。
        public static bool Dormant(EntityGeneController genes)=>_instance!=null&&_instance.isActiveAndEnabled&&
            _instance._entries.TryGetValue(genes,out var entry)&&entry.frame==Time.frameCount&&entry.dormant;
        public static void Wake(EntityGeneController genes){if(genes!=null&&_instance!=null&&_instance._entries.TryGetValue(genes,out var entry)){entry.quiet=0;entry.revision=-1;}}
        public static void AdvanceUnscheduled(EntityGeneController genes,float dt)
        {
            if(dt<=0||WorldAuthority.IsReplica)return;
            float owed=Mathf.Min(genes.PendingSimulationTime,GameplayTuning.Current.mergeMaximumCatchupSeconds);genes.PendingSimulationTime-=owed;
            genes.AdvanceSimulation(dt+owed);
            if(owed>0&&genes!=null&&genes.gameObject.activeInHierarchy){StationaryCohortKernel.AdvanceCore(genes,owed);}
        }
        public static bool TryCohortOrdinal(EntityGeneController genes,out int ordinal,out int count)
        {
            ordinal=0;count=1;
            if(_instance==null||!_instance.isActiveAndEnabled||!_instance._entries.TryGetValue(genes,out var entry)||entry.frame!=Time.frameCount)return false;
            ordinal=entry.ordinal;count=entry.count;return count>1;
        }
        private EntityScheduleEntry Get(EntityGeneController genes)
        {
            if(_entries.TryGetValue(genes,out var entry))return entry;
            entry=new EntityScheduleEntry{genes=genes,entity=genes.GetComponent<DarwinEntity>(),stats=genes.GetComponent<EntityStats>(),life=genes.GetComponent<EntityLifeCycle>(),vitals=genes.GetComponent<EntityVitals>(),environment=genes.GetComponent<EntityEnvironmentHazard>(),position=genes.transform.position};
            _entries.Add(genes,entry);return entry;
        }
        // ★ 适配：全局每帧一次检查自然数值的热加载，不在每个实体的生命小步访问磁盘。
        private void Update()
        {
            NaturalPopulationPace.Poll();
            bool hasClock=ServiceLocator.TryGet<SimulationClock>(out var clock);
            // ★ 多核优化：高人口下在模拟批次前异步/批量刷新 CSR 扁平空间网格并行感知与近岸 11 角度海岸前瞻。
            if(hasClock&&clock.IsRunning)
            {
                ParallelPerceptionBatch.UpdateIfNeeded(clock.GameTime);
                CoreSim.PlanetBurstClimateCache.UpdateIfNeeded(clock.GameTime);
                ParallelShoreLookahead.UpdateForFrame();
            }
            Advance(hasClock?clock.GameDeltaTime:Time.deltaTime);
            // ★ 适配：模拟批次完成之后统一检查总数，避免每次出生或死亡分类全世界。
            if(hasClock)
            {
                PopulationMaintenance.PollDetection(clock.GameTime);
                ProducerConsumerCoupling.Tick(clock.GameTime);
            }
        }
        public void Advance(float dt)
        {
            // ★ 适配：只在主动性能采样期间计时，定位完整场景的实际消耗。
            using var performance=DarwinPark.Core.PerformanceTimings.Measure(DarwinPark.Core.PerformanceTimings.Area.Scheduler);
            if(dt<=0||WorldAuthority.IsReplica)return;
            RefreshMembership();
            foreach(var previous in _groups){previous.members.Clear();previous.next=null;}
            _active.Clear();_controlled.Clear();_injured.Clear();_groups.Clear();_cells.Clear();_usedGroups=0;DormantMembers=0;
            var tuning=GameplayTuning.Current;
            double frameStart=_simulationTime;_simulationTime+=dt;
            bool phaseChanged=_phaseInterval!=tuning.mergeInterval||_phaseRadius!=tuning.mergeRadius||_phaseBuckets!=tuning.mergePhaseBuckets||_stagger!=tuning.mergeStaggerBatches;
            _phaseInterval=tuning.mergeInterval;_phaseRadius=tuning.mergeRadius;_phaseBuckets=tuning.mergePhaseBuckets;_stagger=tuning.mergeStaggerBatches;
            // ★ 修复（防Bug回归）：出生/死亡会改注册表，推进前先完成调度快照，不能边枚举边生成。
            CollectEntries(dt, tuning, frameStart, phaseChanged);
            if(_signaturesDirty)TrimSignatures();
            // 三档优先级用线性分桶，普通实体不再付出O(n log n)组件查询成本。
            foreach(var group in _groups)foreach(var member in group.members)member.count=group.members.Count;
            // ★ 关键修复：高人口下 _injured（含大量被啃食植物与轻伤个体）若禁止分片会完全绕过 4 分片，导致每帧 370+ 次全量 AdvanceSimulation！
            // 仅玩家主控实体（_controlled）保持每帧 100% 更新；_injured 与 _active 共用总活跃人口档位自动 2/4 分片（精确累加 dt 零误差）。
            int totalActive = _injured.Count + _active.Count;
            int sharedMask = totalActive > 240 ? 3 : (totalActive > 100 ? 1 : 0);
            int farMask = totalActive > 240 ? 7 : sharedMask;
            var mainCam = Camera.main;
            bool hasCam = mainCam != null;
            Vector3 camPos = hasCam ? mainCam.transform.position : Vector3.zero;
            AdvanceActive(_controlled, dt, tuning, 0, 0, false, camPos);
            AdvanceActive(_injured, dt, tuning, sharedMask, farMask, hasCam, camPos);
            AdvanceActive(_active, dt, tuning, sharedMask, farMask, hasCam, camPos);
            // 最久未结算者优先，持续生成近邻组不会饿死远处组。
            SettleGroups(tuning);
        }

        // ✅ 适配：成员变更、候选收集与分组结算各有边界，调用顺序与原实现一致。
        private void RefreshMembership()
        {
            if(_membership!=EntityRegistry.MembershipRevision)
            {
                _present.Clear();foreach(var entity in EntityRegistry.All)if(entity!=null&&entity.Genes!=null)_present.Add(entity.Genes);
                _removed.Clear();foreach(var key in _entries.Keys)if(key==null||!_present.Contains(key))_removed.Add(key);
                foreach(var key in _removed)_entries.Remove(key);
                if(_removed.Count>0)_signaturesDirty=true;
                if(_entries.Count==0){_signatures.Clear();_nextSignature=0;_simulationTime=0;}
                foreach(var genes in _present)Get(genes);
                _membership=EntityRegistry.MembershipRevision;
            }
        }

        private void CollectEntries(float dt, GameplayTuning tuning, double frameStart, bool phaseChanged)
        {
            // ★ 适配：帧编号和移动阈值是一批内常量，避免逐实体重复读取和乘法。
            int frame=Time.frameCount;
            float wakeDistanceSquared=tuning.mergeWakeDistance*tuning.mergeWakeDistance;
            foreach(var entry in _entries.Values)
            {
                var genes=entry.genes;if(genes==null||!genes.isActiveAndEnabled)continue;
                if(entry.life==null)entry.life=genes.GetComponent<EntityLifeCycle>();
                // ★ 性能优化：直接读取 EntityGeneController.ManualControl 字段，消除每帧 1300+ 次 TryGetComponent<EntityManualControl>。
                entry.manual=genes.ManualControl;
                entry.frame=frame;entry.ordinal=0;entry.count=1;
                // ★ 修复（防Bug回归）：关闭合并时不做空间/签名检查；优先级只取样一次，不能在排序比较器里反复GetComponent。
                if(!tuning.mergeStationaryEntities){entry.dormant=false;entry.quiet=0;entry.nextDue=double.NaN;QueueActive(entry);continue;}
                if(phaseChanged)entry.nextDue=double.NaN;
                if(entry.revision!=genes.LogicRevision)
                {
                    entry.revision=genes.LogicRevision;entry.supported=StationaryCohortKernel.Supported(genes);entry.quiet=0;entry.nextDue=double.NaN;
                    entry.state=DarwinPark.Core.OptionalComponent.Read<EntityStateController>(genes);entry.signature=0;_signaturesDirty=true;
                    entry.optionalRefreshFrame=-100;
                    if(entry.supported){var signature=SignatureKey(genes);if(!_signatures.TryGetValue(signature,out entry.signature)){entry.signature=++_nextSignature;_signatures.Add(signature,entry.signature);}}
                }
                // ★ 适配：规格上无法合批的移动实体直接进入活跃队列；每 8 帧刷新一次位置快照以驱动远景 45m 8 分片。
                if(!entry.supported)
                {
                    if(((frame + genes.GetInstanceID()) & 7) == 0) entry.position = genes.transform.position;
                    entry.dormant=false;QueueActive(entry);continue;
                }
                var point=genes.transform.position;
                bool stationary=(point-entry.position).sqrMagnitude<=wakeDistanceSquared;
                entry.position=point;
                string currentState=entry.state?.Current?.id??"";
                if(entry.stateId!=currentState){entry.stateId=currentState;entry.quiet=0;}
                // ★ 性能优化：可选组件（寄生/孵化/活动计划）按 16 帧错峰刷新，削减 93% 每帧 TryGetComponent 原生跨界开销。
                if(frame - entry.optionalRefreshFrame >= 16)
                {
                    entry.optionalRefreshFrame = frame - (genes.GetInstanceID() & 15);
                    entry.nutritionParasite=OptionalComponent.Read<NutritionParasite>(genes);
                    entry.parasite=OptionalComponent.Read<ParasiteBehavior>(genes);
                    entry.egg=OptionalComponent.Read<EggIncubation>(genes);
                    entry.activityPlan=OptionalComponent.Read<EntityActivityPlan>(genes);
                }
                bool eligible=stationary&&Eligible(entry);
                entry.quiet=eligible?entry.quiet+dt:0;
                entry.dormant=eligible&&entry.quiet>=tuning.mergeQuietSeconds;
                if(!entry.dormant){entry.nextDue=double.NaN;QueueActive(entry);continue;}
                DormantMembers++;entry.pending+=dt;
                // ★ 修复（防Bug回归）：到期按空间/基因相位错开，欠账仍完整保存；预算延期不能重置截止时间。
                if(_stagger)
                {
                    if(double.IsNaN(entry.nextDue))entry.nextDue=CohortDeadline.Next(frameStart,entry.position,entry.signature,tuning.mergeRadius,tuning.mergeInterval,tuning.mergePhaseBuckets);
                    if(_simulationTime>=entry.nextDue)AddGroup(entry,tuning);
                }
                else if(entry.pending+0.00001f>=tuning.mergeInterval)AddGroup(entry,tuning);
            }
        }

        private void SettleGroups(GameplayTuning tuning)
        {
            _groups.Sort((a,b)=>b.priority.CompareTo(a.priority));
            int budget=Mathf.FloorToInt(tuning.mergeGroupsPerFrame);
            foreach(var group in _groups)
            {
                if(budget--<=0)break;
                var first=group.members[0];// ★ 修复（防Bug回归）：轮到后补算累计时间，不能固定只算一个间隔而在高倍率下永远追不上。
                float elapsed=Mathf.Min(group.time,tuning.mergeMaximumCatchupSeconds);
                foreach(var entry in group.members)
                {
                    entry.pending=Mathf.Max(0,entry.pending-elapsed);
                    if(_stagger)entry.nextDue=CohortDeadline.Next(_simulationTime,entry.position,entry.signature,tuning.mergeRadius,tuning.mergeInterval,tuning.mergePhaseBuckets);
                }
                // ★ 修复（防Bug回归）：孤立实体没有共享收益，沿逐体入口补算；不为单成员反复验证代表、取样和复制环境。
                if(group.members.Count==1)
                {
                    if(first.genes!=null&&first.genes.isActiveAndEnabled){SingletonSettlement.Advance(first.genes,elapsed);}
                    continue;
                }
                int steps=SimulationSubsteps.Count(elapsed);
                for(int step=0;step<steps;step++)
                {
                    float slice=SimulationSubsteps.Slice(elapsed,step,steps);
                    // ★ 修复（防Bug回归）：阶段切换/受伤/基因变化后立刻拆组；余下小步独立处理，不能沿用旧代表。
                    // ★ 适配：先推进各植物自己的计时，只有效果一致才共享收支。
                    bool plant=first.genes.Plant!=null;
                    if(plant)foreach(var entry in group.members)
                        if(entry.genes!=null&&entry.genes.isActiveAndEnabled)entry.genes.Plant?.Advance(slice);
                    bool share=CanShare(group,first);
                    if(share)
                    {
                        float speed=StationaryCohortKernel.LifeSpeed(first.genes);var delta=StationaryCohortKernel.Sample(first.genes,first.stats,first.environment,first.vitals,slice);RepresentativeSteps++;
                        for(int index=0;index<group.members.Count;index++)
                        {
                            var entry=group.members[index];if(index>0){StationaryCohortKernel.Apply(first.environment,entry.genes,entry.stats,entry.environment,entry.entity,delta);SharedMemberSteps++;}
                            entry.life?.AdvanceShared(slice,speed);
                            if(entry.genes.gameObject.activeInHierarchy&&entry.life?.HasDied!=true)
                            {
                                // ★ 修复（防Bug回归）：阶段/孕育重算后才重新取主繁殖逻辑，静止小步不再遍历整份基因。
                                if(entry.reproductionRevision!=entry.genes.LogicRevision){entry.reproduction=StationaryCohortKernel.PrimaryReproduction(entry.genes);entry.reproductionRevision=entry.genes.LogicRevision;}
                                entry.reproduction?.OnUpdate(slice);
                            }
                        }
                    }
                    else foreach(var entry in group.members)
                    {
                        if(entry.genes==null||!entry.genes.gameObject.activeInHierarchy)continue;
                        entry.genes.AdvanceSimulation(slice,!plant);StationaryCohortKernel.AdvanceCore(entry.genes,slice);
                    }
                }
            }
        }
        private void TrimSignatures()
        {
            // ★ 修复（防Bug回归）：签名共享表只能保留仍被实体引用的版本，连续出生/变异不能累积已灭绝基因字符串。
            _liveSignatures.Clear();foreach(var entry in _entries.Values)if(entry.signature!=0)_liveSignatures.Add(entry.signature);
            _retiredSignatures.Clear();foreach(var pair in _signatures)if(!_liveSignatures.Contains(pair.Value))_retiredSignatures.Add(pair.Key);
            foreach(var signature in _retiredSignatures)_signatures.Remove(signature);_retiredSignatures.Clear();_signaturesDirty=false;
        }
        private void QueueActive(EntityScheduleEntry entry)
        {
            if(entry.manual?.IsControlled==true)_controlled.Add(entry);
            else if(entry.stats!=null&&entry.stats.CapacityRemaining("health")>0)_injured.Add(entry);
            else _active.Add(entry);
        }
        private static void AdvanceActive(List<EntityScheduleEntry> entries,float dt,GameplayTuning tuning,int nearMask,int farMask,bool hasCam,Vector3 camPos)
        {
            // ★ P2 架构优化：近景（<45m）保持 2/4 分片保证高响应；远景（>=45m）高活跃人口下扩至 8 分片，
            // 非当前分片帧仅精确累加 pending 时间（代谢/成长/繁殖 100% 守恒），物理移动仍每步连续推进。
            const float farDistSq = 45f * 45f;
            int frame = Time.frameCount;
            foreach(var entry in entries)
            {
                // ★ 修复（防Bug回归）：高优先级攻击可能已杀死后面的快照成员；不能让死者再推进孕育。
                if(entry.genes==null||!entry.genes.isActiveAndEnabled)continue;
                int mask = nearMask;
                if (farMask > nearMask && hasCam && (entry.position - camPos).sqrMagnitude >= farDistSq)
                    mask = farMask;
                if(mask!=0&&(entry.genes.GetInstanceID()&mask)!=(frame&mask))
                {
                    entry.pending+=dt;
                    continue;
                }
                float owed=Mathf.Min(entry.pending,tuning.mergeMaximumCatchupSeconds);entry.pending-=owed;
                // ★ 关键修复：非休眠分片活跃实体的 Vitals/Environment 已由 EntityCoreTickBatch 逐帧通过 Burst/分片推进，
                // 不应在此重复调用 StationaryCohortKernel.AdvanceCore(owed)（否则会造成代谢与环境双倍重算并绕过 Burst）！
                entry.genes.AdvanceSimulation(dt+owed);
                if(mask==0&&owed>0&&entry.genes!=null&&entry.genes.gameObject.activeInHierarchy)StationaryCohortKernel.AdvanceCore(entry.genes,owed);
            }
        }
        private static bool CanShare(StationaryCohort group,EntityScheduleEntry first)
        {
            int? plantMode=first.genes.Plant?.Mode;
            foreach(var entry in group.members)
                if(entry.genes==null||!entry.genes.isActiveAndEnabled||entry.revision!=entry.genes.LogicRevision||!Eligible(entry)||entry.genes.CurrentAge!=first.genes.CurrentAge||entry.genes.IsGestating!=first.genes.IsGestating||entry.genes.Plant?.Mode!=plantMode)return false;
            return true;
        }
        private static bool Eligible(EntityScheduleEntry entry)
        {
            var genes=entry.genes;
            if(!entry.supported||entry.stats==null||entry.life==null||entry.life.HasDied||entry.stats.CapacityRemaining("health")>0||!entry.stats.TryGet("health",out var hp)||hp<=0||!entry.stats.TryGet("nutrient",out var food)||food<=0)return false;
            if(entry.activityPlan!=null&&entry.activityPlan.Active)return false;
            // ★ 修复（防Bug回归）：每帧刷新可附着组件引用，小步内直接检查实时字段；零基础速度无需重复走群体/寄生修饰链。
            // ★ 修复：孕育中的实体不进入静止休眠合批，确保时间加速时怀孕倒计时严格同步加速推进。
            if(genes.IsGestating)return false;
            if(genes.EnvironmentGeneSuppression>0||entry.environment?.StressLevel>0||entry.environment?.IsDrowning==true||entry.environment?.IsInWater==true||entry.manual?.IsControlled==true||entry.nutritionParasite?.Host!=null||entry.parasite?.Active==true||entry.egg?.Incubating==true||AntColonyWorker.IsCarried(entry.entity))return false;
            if(genes.Evaluation.Attributes.TryGetValue("moveSpeed",out var move)&&move>0&&genes.GetAttribute("moveSpeed")>0)return false;
            return entry.supported;
        }
        private void AddGroup(EntityScheduleEntry entry,GameplayTuning tuning)
        {
            Vector3 point=entry.position;float radius=tuning.mergeRadius;var cell=new Vector3Int(Mathf.FloorToInt(point.x/radius),Mathf.FloorToInt(point.y/radius),Mathf.FloorToInt(point.z/radius));
            var shared=new CohortCompatibility(entry,tuning);StationaryCohort found=null;
            for(int x=-1;x<=1&&found==null;x++)for(int y=-1;y<=1&&found==null;y++)for(int z=-1;z<=1&&found==null;z++)
            {
                if(!_cells.TryGetValue((cell+new Vector3Int(x,y,z),shared),out var candidate))continue;
                for(var group=candidate;group!=null;group=group.next)
                    if(group.members.Count<tuning.mergeMaximumMembers&&(group.members[0].position-point).sqrMagnitude<=radius*radius){found=group;break;}
            }
            if(found==null)
            {
                // ★ 修复（防Bug回归）：组与成员数组在结算之间复用；桶用单链表，避免每次到期为每个格子分配List。
                if(_usedGroups==_pool.Count)_pool.Add(new StationaryCohort());
                found=_pool[_usedGroups++];found.time=found.priority=entry.pending;_groups.Add(found);
                var key=(cell,shared);_cells.TryGetValue(key,out found.next);_cells[key]=found;
            }
            found.time=Mathf.Min(found.time,entry.pending);found.priority=Mathf.Max(found.priority,entry.pending);entry.ordinal=found.members.Count;found.members.Add(entry);
        }
        private static GenomeSignatureKey SignatureKey(EntityGeneController genes)
        {
            // ★ 适配：按需区分重算、签名与实际行为成本。
            using var performance=DarwinPark.Core.PerformanceTimings.Measure(DarwinPark.Core.PerformanceTimings.Area.GeneSignature);
            return new GenomeSignatureKey(genes);
        }
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)] private static void Reset()=>_instance=null;
    }
}
