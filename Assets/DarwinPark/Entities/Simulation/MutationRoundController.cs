using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using DarwinPark.Core;
using DarwinPark.Entities.Ecology;
using DarwinPark.Genetics;
using DarwinPark.Genetics.Mutation;
using UnityEngine;

// ★ 修复（防Bug回归）：可选组件允许正常缺失，使用即时TryGet，保留安装/销毁可见性并消除编辑器空查询分配。
namespace DarwinPark.Entities.Simulation
{
    [Serializable]public sealed class MutationRoundSave
    {
        public int version=1;public double elapsed;public long rounds,attempts,successes;
        public int population,quota,selected;public List<string> pending=new();
    }
    // ★ 新增：每轮只选一次不重复身份，逐帧消化队列；计时、剩余名单与计数随世界保存，阶段切换不再另抽。
    [DefaultExecutionOrder(-210)]public sealed class MutationRoundController:MonoBehaviour
    {
        private static MutationRoundController _instance;private static MutationRoundSave _state=new();
        private static readonly List<DarwinEntity> Candidates=new();private static readonly Queue<string> Pending=new();
        private static readonly List<EntityGeneController> BatchGenes=new();
        private static readonly HashSet<EntityGeneController> BatchSeen=new();
        private static GeneMutationSettings[] _batchSettings=Array.Empty<GeneMutationSettings>();
        private static EntityGeneController.PureEvaluationInput[] _batchInputs=Array.Empty<EntityGeneController.PureEvaluationInput>();
        private static EntityGeneController.PureEvaluationResult[] _batchResults=Array.Empty<EntityGeneController.PureEvaluationResult>();
        private static bool[] _batchSucceeded=Array.Empty<bool>();
        private static ulong[] _batchSeeds=Array.Empty<ulong>();
        private static string[] _batchEntityHexIds=Array.Empty<string>();
        public static long Rounds=>_state.rounds;public static long Attempts=>_state.attempts;public static long Successes=>_state.successes;
        public static int LastPopulation=>_state.population;public static int LastSelected=>_state.selected;public static int Queued=>Pending.Count;
        public static void Ensure(GameObject owner)
        {
            // ★ 修复（防Bug回归）：脚本重载可能清掉静态引用，读档时先认领场景已有组件，不能重复安装两个计时器。
            if(_instance!=null)return;_instance=FindFirstObjectByType<MutationRoundController>();if(_instance==null)owner.AddComponent<MutationRoundController>();
        }
        private void Awake(){if(_instance!=null&&_instance!=this){Destroy(this);return;}_instance=this;}
        private void OnDestroy(){if(_instance==this)_instance=null;}
        private void Update(){if(WorldRuntimeGate.Managed&&(!WorldRuntimeGate.Ready||WorldRuntimeGate.Loading))return;GlobalMutationManager.Advance(ServiceLocator.TryGet<SimulationClock>(out var clock)?clock.GameDeltaTime:Time.deltaTime);}
        private static bool Eligible(DarwinEntity entity)=>EcologyQueries.Alive(entity)&&entity.Genes!=null&&entity.Genes.isActiveAndEnabled&&entity.Genes.Genome?.Genes.Count>0&&DarwinPark.Core.OptionalComponent.Read<AntColonyMember>(entity)?.Frozen!=true&&DarwinPark.Core.OptionalComponent.Read<EggIncubation>(entity)?.Incubating!=true;
        public static void Advance(float dt)
        {
            if(dt<=0||WorldAuthority.IsReplica)return;var tuning=GameplayTuning.Current;if(!tuning.mutationRoundsEnabled||tuning.mutationMode!=0)return;
            using var performance=PerformanceTimings.Measure(PerformanceTimings.Area.MutationRounds);
            _state.elapsed+=dt;
            if(Pending.Count==0&&_state.elapsed>=tuning.mutationRoundSeconds)
            {
                _state.elapsed-=tuning.mutationRoundSeconds;_state.rounds++;Candidates.Clear();int population=0;
                foreach(var entity in EntityRegistry.All)if(EcologyQueries.Alive(entity)){population++;if(Eligible(entity))Candidates.Add(entity);}
                _state.population=population;_state.quota=Mathf.Min(population,Mathf.CeilToInt(population*tuning.mutationPopulationFraction));_state.selected=Mathf.Min(_state.quota,Candidates.Count);
                // 部分Fisher-Yates保证无放回随机，不会总挑同组序号或注册表前几个实体。
                for(int i=0;i<_state.selected;i++){int pick=UnityEngine.Random.Range(i,Candidates.Count);var swap=Candidates[i];Candidates[i]=Candidates[pick];Candidates[pick]=swap;Pending.Enqueue(EcologyIdentity.Of(Candidates[i]));}
                Candidates.Clear();
            }
            int budget=Mathf.FloorToInt(tuning.mutationAttemptsPerFrame);
            if(budget<=0||Pending.Count==0)return;

            var opt=SimulationOptimization.Current;
            if(!opt.multicoreGeneEvaluation||budget<opt.geneParallelBatchThreshold||Pending.Count<opt.geneParallelBatchThreshold)
            {
                while(budget-->0&&Pending.Count>0)
                {
                    var entity=EcologyIdentity.Find(Pending.Dequeue());if(!Eligible(entity))continue;
                    // ★ 新增：生存模式主控三代以内实体变异交由玩家干预弹窗决策，不静默结算。
                    if(SurvivalMutationIntervention.TryInterceptMutation(entity))continue;
                    var genes=entity.Genes;var settings=GeneMutationSettings.CreateDefault();AdaptiveMutationPressure.Apply(entity,settings);
                    _state.attempts++;var result=GeneMutator.Mutate(genes.Genome,settings,entity.EnsureEntityHexId());
                    if(result.Success){_state.successes++;GlobalGeneOriginArchive.ObserveEntityGenes(entity,result.Type.ToString());if(WorldAuthority.IsSurvival&&entity.HasTrait("survival_lineage"))PlayerUnlockedGeneArchive.ObserveEntity(entity,"谱系自然变异");CoreSim.SimVisualEventQueue.Enqueue(entity.transform.position,entity.transform.up,CoreSim.SimVisualEventKind.Mutation,new Color32(96,238,220,255),1.15f);}
                    genes.Recalculate();
                }
                return;
            }

            // ★ 新增：达到并行阈值时分批收集 -> 多核并行突变与纯求值 -> 主线程按序提交，保持独立确定性随机数序列。
            ParallelGeneEvaluator.WarmupCatalogs();
            GeneEvolutionRules.Warmup();
            GeneMutationSettings.Warmup();

            BatchGenes.Clear();
            BatchSeen.Clear();
            int cap=Mathf.Min(budget,Pending.Count);
            if(_batchSettings.Length<cap)
            {
                _batchSettings=new GeneMutationSettings[cap];
                _batchInputs=new EntityGeneController.PureEvaluationInput[cap];
                _batchResults=new EntityGeneController.PureEvaluationResult[cap];
                _batchSucceeded=new bool[cap];
                _batchSeeds=new ulong[cap];
                _batchEntityHexIds=new string[cap];
            }

            ulong batchBaseSeed=DeterministicRng.Mix((ulong)_state.rounds+1UL,(ulong)_state.attempts+1UL);
            int count=0;
            while(budget-->0&&Pending.Count>0)
            {
                var entity=EcologyIdentity.Find(Pending.Dequeue());
                if(!Eligible(entity))continue;
                // ★ 新增：生存模式主控三代以内实体变异交由玩家干预弹窗决策。
                if(SurvivalMutationIntervention.TryInterceptMutation(entity))continue;
                var genes=entity.Genes;
                // 防御重复个体引用同一 Genome 造成并行竞态
                if(!BatchSeen.Add(genes))
                {
                    var fallbackSettings=GeneMutationSettings.CreateDefault();
                    AdaptiveMutationPressure.Apply(entity,fallbackSettings);
                    _state.attempts++;
                    var res=GeneMutator.Mutate(genes.Genome,fallbackSettings,entity.EnsureEntityHexId());
                    if(res.Success){_state.successes++;CoreSim.SimVisualEventQueue.Enqueue(entity.transform.position,entity.transform.up,CoreSim.SimVisualEventKind.Mutation,new Color32(96,238,220,255),1.15f);}
                    genes.Recalculate();
                    continue;
                }

                ulong seed=DeterministicRng.Mix(batchBaseSeed,(uint)count+1UL);
                if(!genes.TryBeginGather(true,DeterministicRng.Mix(seed,0x9E3779B97F4A7C15UL),out var evalInput))
                    continue;

                var settings=GeneMutationSettings.CreateDefault();
                AdaptiveMutationPressure.Apply(entity,settings);

                _batchSettings[count]=settings;
                _batchInputs[count]=evalInput;
                _batchSeeds[count]=seed;
                _batchEntityHexIds[count]=entity.EnsureEntityHexId();
                BatchGenes.Add(genes);
                count++;
            }
            BatchSeen.Clear();

            if(count==0)return;

            var bSettings=_batchSettings;
            var bInputs=_batchInputs;
            var bResults=_batchResults;
            var bSucceeded=_batchSucceeded;
            var bSeeds=_batchSeeds;
            var bHexIds=_batchEntityHexIds;

            if(count<opt.geneParallelBatchThreshold)
            {
                for(int i=0;i<count;i++)
                {
                    var rng=new DeterministicRng(bSeeds[i]);
                    bSucceeded[i]=GeneMutator.Mutate(bInputs[i].Genome,bSettings[i],ref rng,bHexIds[i]).Success;
                    bResults[i]=EntityGeneController.EvaluatePure(in bInputs[i]);
                }
            }
            else
            {
                Parallel.For(0,count,i=>
                {
                    var rng=new DeterministicRng(bSeeds[i]);
                    bSucceeded[i]=GeneMutator.Mutate(bInputs[i].Genome,bSettings[i],ref rng,bHexIds[i]).Success;
                    bResults[i]=EntityGeneController.EvaluatePure(in bInputs[i]);
                });
            }

            for(int i=0;i<count;i++)
            {
                _state.attempts++;
                if(bSucceeded[i])
                {
                    _state.successes++;
                    var batchEntity=BatchGenes[i].GetComponent<DarwinEntity>();
                    GlobalGeneOriginArchive.ObserveEntityGenes(batchEntity,"Mutation");
                    if(WorldAuthority.IsSurvival&&batchEntity!=null&&batchEntity.HasTrait("survival_lineage"))
                        PlayerUnlockedGeneArchive.ObserveEntity(batchEntity,"谱系自然变异");
                    if(batchEntity!=null)
                        CoreSim.SimVisualEventQueue.Enqueue(batchEntity.transform.position,batchEntity.transform.up,CoreSim.SimVisualEventKind.Mutation,new Color32(96,238,220,255),1.15f);
                }
                BatchGenes[i].ApplyEvaluated(in bResults[i],in bInputs[i]);
                bSettings[i]=null;
            }
            BatchGenes.Clear();
        }
        public static MutationRoundSave Capture()
        {var save=JsonUtility.FromJson<MutationRoundSave>(JsonUtility.ToJson(_state));save.pending=new List<string>(Pending);return save;}
        public static void Restore(MutationRoundSave save)
        {
            Validate(save);Pending.Clear();Candidates.Clear();_state=save==null||save.version==0?new MutationRoundSave():JsonUtility.FromJson<MutationRoundSave>(JsonUtility.ToJson(save));
            foreach(string id in _state.pending)Pending.Enqueue(id);_state.pending.Clear();
        }
        public static void Validate(MutationRoundSave save)
        {
            if(save==null)return;
            if(save.version==0&&save.elapsed==0&&save.rounds==0&&save.attempts==0&&save.successes==0&&save.population==0&&save.quota==0&&save.selected==0&&(save.pending==null||save.pending.Count==0))return;
            if(save.version!=1||double.IsNaN(save.elapsed)||double.IsInfinity(save.elapsed)||save.elapsed<0||save.rounds<0||save.attempts<0||save.successes<0||save.successes>save.attempts||save.population<0||save.quota<0||save.quota>save.population||save.selected<0||save.selected>save.quota||save.pending==null||save.pending.Count>save.selected)throw new InvalidDataException("全局变异轮次状态无效");
            var ids=new HashSet<string>();foreach(string id in save.pending)if(!Guid.TryParseExact(id,"N",out _)||!ids.Add(id))throw new InvalidDataException("全局变异待执行名单无效或重复");
        }
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]private static void Reset(){_instance=null;Restore(null);}
    }
}
