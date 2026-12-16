using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using DarwinPark.Core;
using DarwinPark.Entities.Ecology;
using DarwinPark.Genetics;
using UnityEngine;

namespace DarwinPark.Entities
{
    public enum RandomSpawnMethod {Template,Genes,Ecology}
    // ★ 新增：模板复制与基因约束随机是互斥来源；条件按携带判定，不把禁用/抑制误当成基因缺失。
    [Serializable] public sealed class RandomSpawnRecipe
    {
        public RandomSpawnMethod method;public string name="默认实体";public Genome template;
        public List<string> included=new(),excluded=new();
        public EcologyRatioProfile ecology;
        public EcologyCombination combination;
        public static Genome DefaultGenome()
        {
            var asset=Resources.Load<TextAsset>("Entities/entity_default");if(asset==null)throw new InvalidDataException("缺少 Entities/entity_default");
            var data=JsonUtility.FromJson<EntityGeneData>(asset.text);var result=new Genome();foreach(var gene in data.genes)result.Add(GeneInstance.Create(gene.definitionId,gene.value,gene.tier));return result;
        }
        public static Genome Clone(Genome source)
        {if(source==null)return DefaultGenome();var result=JsonUtility.FromJson<Genome>(JsonUtility.ToJson(source));foreach(var gene in result.Genes)gene.InstanceId=Guid.NewGuid().ToString("N");return result;}
        public Genome CreateGenome()
        {
            if(method==RandomSpawnMethod.Ecology)throw new InvalidOperationException("生态生成需先分配整批名额");
            if(method==RandomSpawnMethod.Template)return Clone(template);
            var result=new Genome();var settings=PopulationMaintenanceSettings.Current;
            var candidates=GeneDatabase.All.Where(d=>!excluded.Contains(d.Id)&&!included.Contains(d.Id)).OrderBy(_=>UnityEngine.Random.value).ToList();
            foreach(string id in included)result.Add(GeneInstance.Create(id,UnityEngine.Random.Range(settings.minimumGeneValue,settings.maximumGeneValue),GeneDatabase.Get(id).Tier));
            int extra=UnityEngine.Random.Range(settings.minimumAdditionalGenes,settings.maximumAdditionalGenes+1);if(result.Genes.Count==0)extra=Mathf.Max(1,extra);
            foreach(var definition in candidates.Take(Mathf.Min(extra,settings.maximumGenomeGenes-result.Genes.Count)))result.Add(GeneInstance.Create(definition.Id,UnityEngine.Random.Range(settings.minimumGeneValue,settings.maximumGeneValue),definition.Tier));return result;
        }
        public bool Matches(Genome genome)
        {
            if(genome?.Genes==null)return false;
            if(method==RandomSpawnMethod.Ecology)return false;
            // ★ 适配：优化重复计算，匹配是繁殖/数量扫描热路径；显式循环保持携带条件，避免每次All/Any产生闭包和枚举对象。
            if(method==RandomSpawnMethod.Genes)
            {
                for(int i=0;i<included.Count;i++)if(!Carries(genome,included[i]))return false;
                for(int i=0;i<excluded.Count;i++)if(Carries(genome,excluded[i]))return false;
                return true;
            }
            var expected=template??DefaultGenome();if(expected.Genes.Count!=genome.Genes.Count)return false;
            // 复制基因同样比较重数，模板实例ID不参与统计，出生生成的实例具有各自身份。
            foreach(var gene in expected.Genes)
            {
                int own=0,actual=0;foreach(var other in expected.Genes)if(Same(gene,other))own++;foreach(var other in genome.Genes)if(Same(gene,other))actual++;if(own!=actual)return false;
            }
            return true;
        }
        private static bool Carries(Genome genome,string id)
        {for(int i=0;i<genome.Genes.Count;i++)if(genome.Genes[i].DefinitionId==id)return true;return false;}
        // ★ 修复（防Bug回归）：数量扫描不为每个实体/基因拼接浮点字符串，避免维持模板带来持续GC。
        private static bool Same(GeneInstance a,GeneInstance b)=>a.DefinitionId==b.DefinitionId&&a.Value==b.Value&&a.Tier==b.Tier&&a.Enabled==b.Enabled&&a.CopyStrength==b.CopyStrength&&a.MissingStateIds.SequenceEqual(b.MissingStateIds);
        public void Validate(ICollection<string> catalog)
        {
            if(!Enum.IsDefined(typeof(RandomSpawnMethod),method)||string.IsNullOrWhiteSpace(name)||name.Length>128||included==null||excluded==null||included.Count!=included.Distinct().Count()||excluded.Count!=excluded.Distinct().Count()||included.Intersect(excluded).Any()||included.Concat(excluded).Any(id=>!catalog.Contains(id)))throw new InvalidDataException("随机生成来源或基因条件无效");
            if(method==RandomSpawnMethod.Ecology)
            {
                if(!string.IsNullOrEmpty(combination?.id))combination.Validate(catalog);
                else {if(ecology==null)throw new InvalidDataException("缺少生态比例");ecology.Validate();}
            }
            else if(method==RandomSpawnMethod.Template)
            {if(template==null)template=DefaultGenome();var genes=template.Genes;if(genes==null||genes.Count==0||genes.Count>PopulationMaintenanceSettings.Current.maximumGenomeGenes||genes.Any(g=>g==null||!catalog.Contains(g.DefinitionId)||!float.IsFinite(g.Value)||g.Value<0||g.Value>100||!float.IsFinite(g.CopyStrength)||g.CopyStrength<0||g.MissingStateIds==null))throw new InvalidDataException("随机生成模板基因无效");}
            else if(included.Count>PopulationMaintenanceSettings.Current.maximumGenomeGenes||catalog.All(excluded.Contains))throw new InvalidDataException("基因条件没有可生成的基因或必选基因过多");
        }
    }
    [Serializable] public sealed class PopulationMaintenanceRule
    {public string id;public bool enabled=true,landOnly=true;public float ratio=.3f;public RandomSpawnRecipe source=new();
        // ★ 适配：普通来源规则保留旧语义；默认生态规则按实际能力统计，并可设置保底数量。
        public PopulationRuleCategory category;public int minimumCount;}
    [Serializable] public sealed class PopulationMaintenanceState
    {public int version=1;public List<PopulationMaintenanceRule> rules=new();public EcologyRatioProfile ecology;public EcologyCombinationSettings combinations;public PopulationDetection detection;}
    [Serializable] public sealed class PopulationMaintenanceSettings
    {
        public int maximumRules=8,maximumRefillPerCycle=12,emptyWorldSeedCount=10,maximumGenomeGenes=32,minimumAdditionalGenes=1,maximumAdditionalGenes=5;
        public float pollGameSeconds=1,extraBreedingDelaySeconds=30,minimumGeneValue=1,maximumGeneValue=100;
        public float detectionThresholdPercent=5;
        private static PopulationMaintenanceSettings _current;
        public static PopulationMaintenanceSettings Current
        {
            get
            {
                if(_current!=null)return _current;var asset=Resources.Load<TextAsset>("Entities/population_maintenance");if(asset==null)throw new InvalidDataException("缺少 Entities/population_maintenance");var value=JsonUtility.FromJson<PopulationMaintenanceSettings>(asset.text);
                if(value==null||value.maximumRules<1||value.maximumRules>16||value.maximumRefillPerCycle<1||value.emptyWorldSeedCount<1||value.maximumGenomeGenes<1||value.minimumAdditionalGenes<0||value.maximumAdditionalGenes<value.minimumAdditionalGenes||!float.IsFinite(value.pollGameSeconds)||value.pollGameSeconds<=0||!float.IsFinite(value.extraBreedingDelaySeconds)||value.extraBreedingDelaySeconds<=0||!float.IsFinite(value.minimumGeneValue)||!float.IsFinite(value.maximumGeneValue)||value.minimumGeneValue<0||value.maximumGeneValue>100||value.maximumGeneValue<value.minimumGeneValue||!PopulationDetection.ValidThreshold(value.detectionThresholdPercent))throw new InvalidDataException("数量维持配置无效");return _current=value;
            }
        }
    }
    // ★ 新增：比例是世界数据；总规则默认关闭，启用后只用额外繁殖间隔调节超额类别，不直接补员。
    public static class PopulationMaintenance
    {
        private static readonly List<PopulationMaintenanceRule> Items=new();private static readonly Dictionary<string,int> Counts=new();private static HashSet<string> RoundedPartitions=new();private static int _frame=-1;private static long _membership=-1;
        public static IReadOnlyList<PopulationMaintenanceRule> Rules=>Items;public static int Total {get;private set;}
        private static EcologyRatioProfile _ecology;
        private static EcologyCombinationSettings _combinations=new();
        private sealed class CardObservation
        {
            public EcologyCombination card;
            public EcologyMaintenanceTarget target;
            public int total,sourceCount,sourceScaleOffset;
            public int[] sourceCounts;
            public Dictionary<EcologyCombinationSource,int> sourceIndexes;
            public readonly int[] roleCounts=new int[3];
        }
        private sealed class CachedCardScale { public float value; }
        private static CardObservation[] _activeCards=Array.Empty<CardObservation>();
        private static int _sourceScaleCount;
        private static ConditionalWeakTable<GenomeEvaluation,CachedCardScale> _cardScaleCache=new();
        private static PopulationDetection _detection=PopulationDetection.Create();
        public static float DetectionThreshold=>_detection.thresholdPercent;
        public static PopulationDetection DetectionSnapshot()=>JsonUtility.FromJson<PopulationDetection>(JsonUtility.ToJson(_detection));

        public static bool SetDetectionThreshold(float percentage)
        {
            if(WorldAuthority.IsReplica||!WorldAuthority.CanEdit||!PopulationDetection.ValidThreshold(percentage))return false;
            _detection.thresholdPercent=percentage;
            if(ServiceLocator.TryGet<SimulationClock>(out var clock))PollDetection(clock.GameTime);
            return true;
        }

        public static void PollDetection(double gameTime)
        {
            if(_ecology==null||WorldAuthority.IsReplica||!WorldRuntimeGate.Ready||WorldRuntimeGate.Loading)return;
            if(_detection.Observe(EntityRegistry.All.Count,gameTime))Rebalance();
        }

        internal static void RecordBirth()
        {if(_ecology!=null&&!WorldAuthority.IsReplica&&WorldRuntimeGate.Ready&&!WorldRuntimeGate.Loading)_detection.pendingBirths++;}
        internal static void RecordDeath()
        {if(_ecology!=null&&!WorldAuthority.IsReplica&&WorldRuntimeGate.Ready&&!WorldRuntimeGate.Loading)_detection.pendingDeaths++;}

        private static void Rebalance()
        {
            _frame=-1;Refresh();
            _cardScaleCache=new();
            float pressure=_detection.Pressure();
            for(int i=0;i<RoleCounts.Length;i++)
                _detection.breedingScales[i]=Scale(RoleCounts[i],_classified,_ecology.Weight((EcologyRole)i),pressure);
            _detection.cardScales=new float[_activeCards.Length*3];
            _detection.sourceScales=new float[_sourceScaleCount];
            Array.Fill(_detection.sourceScales,1f);
            // ★ 新增：每张卡独立统计和调节，避免把不同组合的活体混成一个分母。
            for(int n=0;n<_activeCards.Length;n++)
            {
                var observed=_activeCards[n];
                bool single=!string.IsNullOrEmpty(observed.target.sourceId);
                for(int i=0;i<3;i++)
                    _detection.cardScales[n*3+i]=Scale(single?observed.sourceCount:observed.roleCounts[i],observed.total,
                        single?observed.target.sourcePercent:observed.card.ratio.Weight((EcologyRole)i),pressure);
                if(single)continue;
                var weightedRoles=observed.card.sources.Where(source=>source.customPercent).Select(source=>source.role).ToHashSet();
                for(int i=0;i<observed.card.sources.Count;i++)
                {
                    var source=observed.card.sources[i];
                    if(weightedRoles.Contains(source.role))_detection.sourceScales[observed.sourceScaleOffset+i]=
                        Scale(observed.sourceCounts[i],observed.total,observed.card.TotalPercent(source),pressure);
                }
            }
        }

        private static float Scale(int count,int total,float percent,float pressure)
        {
            float target=percent/100f;
            float share=total>0?count/(float)total:0;
            if(share<=target||target>0&&count-target*total<1)return 1;
            if(target==0)return 0;
            // ★ 适配：超额强刹——超过目标占比 20% 时保留 0.15x 缓速（不彻底锁死生产者导致后期萎缩）；超过 10% 按指数拉长等待。
            float excess=share-target;
            if(excess>0.20f)return 0.15f;
            float ratio=target/share;
            if(excess>0.10f)ratio=Mathf.Pow(ratio,2.5f);
            return Mathf.Lerp(1,ratio,Mathf.Max(pressure,0.65f));
        }

        // ★ 新增：双向稳态调节——占比低于目标的生态位自动缩短产后冷却（0.50x~0.85x），不凭空补员但显著加快自然恢复。
        public static float UnderQuotaRecoveryMultiplier(EntityGeneController genes)
        {
            if(genes==null||(!GameplayTuning.Current.populationRatioControlEnabled&&!WorldAuthority.IsSurvival))return 1f;
            if(_ecology==null||!_ecology.enabled)return 1f;
            var role=EcologyRoles.Classify(genes);
            if(role==EcologyRole.Unclassified)return 1f;
            Refresh();
            if(_classified<20)return 1f;
            float target=_ecology.Weight(role)/100f;
            if(target<=0.001f)return 1f;
            float share=RoleCounts[(int)role]/(float)_classified;
            if(share>=target*0.90f)return 1f;
            float minMult=role==EcologyRole.Consumer?0.45f:0.50f;
            return Mathf.Clamp(Mathf.Lerp(minMult,0.85f,share/target),minMult,0.85f);
        }

        // ★ 新增：实体上限配额保护——总存活达到上限 85% 时，阻止超额生态位抢占最后 15% 名额，防止植物占满上限挤死消费者。
        public static bool AllowsQuotaSpawn(EntityGeneController genes)
        {
            if(genes==null||EntityPopulationLimit.Maximum<=0)return true;
            if(!GameplayTuning.Current.populationRatioControlEnabled&&!WorldAuthority.IsSurvival)return true;
            if(_ecology==null||!_ecology.enabled)return true;
            int cap=EntityPopulationLimit.Maximum;
            int alive=EntityRegistry.All.Count;
            if(alive<Mathf.FloorToInt(cap*0.85f))return true;
            return BreedingScale(genes)>=0.999f;
        }

        private static void PrepareCards()
        {
            _sourceScaleCount=0;
            var enabled=_combinations.targets.Where(target=>!target.disabled).ToArray();
            _activeCards=new CardObservation[enabled.Length];
            for(int i=0;i<_activeCards.Length;i++)
            {
                var target=enabled[i];
                var card=_combinations.cards.Find(item=>item.id==target.combinationId);
                var indices=new Dictionary<EcologyCombinationSource,int>(card.sources.Count);
                for(int s=0;s<card.sources.Count;s++)indices.Add(card.sources[s],s);
                _activeCards[i]=new CardObservation{target=target,card=card,sourceScaleOffset=_sourceScaleCount,
                    sourceCounts=new int[card.sources.Count],sourceIndexes=indices};
                _sourceScaleCount+=card.sources.Count;
            }
        }

        public static EcologyCombinationSettings Combinations()=>_combinations.Copy();
        public static EcologyCombination SavedCombination(string id)=>_combinations.cards.Find(card=>card.id==id)?.Copy();
        public static (string id,string name,bool selected)[] CombinationChoices()=>
            _combinations.cards.Select(card=>(card.id,card.name,_activeCards.Any(item=>item.card.id==card.id))).ToArray();

        public static bool CombinationMaintenanceEnabled=>_ecology?.enabled==true;
        public static bool SetCombinations(EcologyCombinationSettings value,bool enableMaintenance=false)
        {
            if(WorldAuthority.IsReplica||!WorldAuthority.CanEdit||value==null)return false;
            try{value.Validate(GeneDatabase.All.Select(g=>g.Id).ToHashSet());}catch(InvalidDataException){return false;}
            var next=value.Copy();next.UpgradeSelection();
            bool changed=JsonUtility.ToJson(next)!=JsonUtility.ToJson(_combinations);
            if(changed){_combinations=next;PrepareCards();}
            UseEcologyModel();if(enableMaintenance)_ecology.enabled=_activeCards.Length>0;
            if(changed||enableMaintenance)Rebalance();
            return true;
        }
        public static (int total,int producer,int consumer,int decomposer,int source) CombinationCounts(string cardId)
        {
            Refresh();
            foreach(var observed in _activeCards)if(observed.card.id==cardId)
                return (observed.total,observed.roleCounts[0],observed.roleCounts[1],observed.roleCounts[2],observed.sourceCount);
            return default;
        }
        private static readonly int[] RoleCounts=new int[3];
        private static int _classified;
        public static EcologyRatioProfile EcologyProfile=>(_ecology??EcologyRatioProfile.Default()).Copy();
        internal static void EcologyExpressionChanged(GenomeEvaluation previous,GenomeEvaluation current)
        {if(_ecology!=null&&_frame==Time.frameCount&&(_activeCards.Length>0||EcologyRoles.Classify(previous)!=EcologyRoles.Classify(current)))_frame=-1;}
        internal static void EcologyIncubationChanged(){if(_ecology!=null)_frame=-1;}

        // ★ 适配：真实世界启用统一生态维持，旧来源行继续随旧档读取，以便兼容已有配置。
        public static void UseEcologyModel(){_ecology??=EcologyRatioProfile.Migrate(Items);_frame=-1;}
        // ★ 新增：生存模式强制自动启用默认生态维持比例规则，不受本机沙盒关闭开关影响。
        public static void EnsureSurvivalEcologyEnabled()
        {
            UseEcologyModel();
            if(_ecology!=null&&!_ecology.enabled){_ecology.enabled=true;_frame=-1;}
            Rebalance();
        }
        public static bool SetEcology(EcologyRatioProfile profile)
        {
            if(WorldAuthority.IsReplica||!WorldAuthority.CanEdit||!EcologyRatioProfile.Present(profile))return false;
            try{profile.Validate();}catch(InvalidDataException){return false;}
            _ecology=profile.Copy();_combinations.targets.Clear();PrepareCards();
            Rebalance();return true;
        }
        public static int EcologyCount(EcologyRole role){Refresh();return role==EcologyRole.Unclassified?Total-_classified:RoleCounts[(int)role];}
        public static int EcologyTotal {get{Refresh();return _classified;}}
        public static void Refresh()
        {
            // ★ 修复（防Bug回归）：同帧移除再新增可保持总数不变，必须按注册版本失效，而非只比较数量。
            if(_frame==Time.frameCount&&_membership==EntityRegistry.MembershipRevision)return;_frame=Time.frameCount;_membership=EntityRegistry.MembershipRevision;Total=0;EcologyMaintenancePolicy.ResetCounts();Counts.Clear();foreach(var rule in Items)Counts[rule.id]=0;
            _classified=0;Array.Clear(RoleCounts,0,RoleCounts.Length);
            if(_ecology!=null)
            {
                foreach(var observed in _activeCards)
                {observed.total=observed.sourceCount=0;Array.Clear(observed.roleCounts,0,3);Array.Clear(observed.sourceCounts,0,observed.sourceCounts.Length);}
                foreach(var entity in EntityRegistry.All)
                {
                    if(!EcologyQueries.Alive(entity))continue;
                    Total++;
                    foreach(var observed in _activeCards)
                    {
                        var source=observed.card.Find(entity.Genes);
                        if(source==null)continue;
                        observed.total++;observed.roleCounts[(int)source.role]++;
                        observed.sourceCounts[observed.sourceIndexes[source]]++;
                        if(source.id==observed.target.sourceId)observed.sourceCount++;
                    }
                    var role=EcologyRoles.Classify(entity.Genes);
                    if(role==EcologyRole.Unclassified)continue;
                    RoleCounts[(int)role]++;_classified++;
                }
                return;
            }
            // ★ 适配：普通来源规则仍走原轻量匹配，只有生态分类规则存在时才计算实际生产/移动能力。
            bool ecological=Items.Any(r=>r.category!=PopulationRuleCategory.Source);
            foreach(var entity in EntityRegistry.All)if(EcologyQueries.Alive(entity)){Total++;var category=ecological?EcologyMaintenancePolicy.Observe(entity.Genes):PopulationRuleCategory.Source;foreach(var rule in Items)if(EcologyMaintenancePolicy.Matches(rule,entity.Genes,category))Counts[rule.id]++;}
        }
        public static int Count(PopulationMaintenanceRule rule)
        {
            Refresh();
            // ★ 适配：只在旧来源诊断显式查询时计算，生态比例的实时路径不匹配旧模板。
            if(_ecology!=null)return EntityRegistry.All.Count(entity=>EcologyQueries.Alive(entity)&&
                EcologyMaintenancePolicy.Matches(rule,entity.Genes,EcologyMaintenancePolicy.Classify(entity.Genes)));
            return Counts.TryGetValue(rule.id,out int count)?count:0;
        }
        // ★ 适配：生态70/30共享“生产者+移动者”分母，其他静止异养个体不导致两个分区无解。
        public static int Denominator(PopulationMaintenanceRule rule)
        {
            Refresh();
            if(_ecology!=null&&rule.category!=PopulationRuleCategory.Source)return EntityRegistry.All.Count(entity=>
                EcologyQueries.Alive(entity)&&EcologyMaintenancePolicy.Classify(entity.Genes)!=PopulationRuleCategory.Source);
            return EcologyMaintenancePolicy.Denominator(rule,Total);
        }
        public static int Needed(PopulationMaintenanceRule rule)
        {
            // ★ 适配：优化重复计算，停用/零目标规则无需先统计全世界。
            if(!rule.enabled||rule.ratio<=0||rule.ratio>=1)return 0;int count=Count(rule),total=Denominator(rule);
            if(count<rule.minimumCount)return Math.Min(rule.minimumCount-count,PopulationMaintenanceSettings.Current.maximumRefillPerCycle);
            if(total==0)return Math.Min(PopulationMaintenanceSettings.Current.emptyWorldSeedCount,PopulationMaintenanceSettings.Current.maximumRefillPerCycle);if(count>=total*rule.ratio)return 0;
            // 新实体同时增加分子和分母，不能用ratio*当前总数直接补差。
            return (int)Math.Min(PopulationMaintenanceSettings.Current.maximumRefillPerCycle,Math.Max(0,Math.Ceiling(((double)rule.ratio*total-count)/(1d-rule.ratio))));
        }
        private static bool Disjoint(RandomSpawnRecipe a,RandomSpawnRecipe b)
        {
            if(a.method==RandomSpawnMethod.Template)return !b.Matches(a.template);
            if(b.method==RandomSpawnMethod.Template)return !a.Matches(b.template);
            return a.included.Any(b.excluded.Contains)||b.included.Any(a.excluded.Contains);
        }
        public static bool RequiresRefill(PopulationMaintenanceRule rule)
        {
            if(Needed(rule)==0)return false;int count=Count(rule);if(count==0)return true;
            // ★ 修复（防Bug回归）：完整互斥分区按一个实体的精度维持，避免33.3%/66.7%为追逐分母而交替无限补充。
            return count<rule.minimumCount||!RoundedPartitions.Contains(rule.id)||rule.ratio*Denominator(rule)-count>=1;
        }
        public static float BreedingScale(EntityGeneController genes)
        {
            // ★ 适配：把比例规则检查从孕育总项细分出来，正常世界不可在测试中关闭。
            using var performance=PerformanceTimings.Measure(PerformanceTimings.Area.BreedingMaintenance);
            // ★ 适配：优化重复计算，保留停用目标供界面查看，总规则关闭时也不扫描全体实体。
            // ★ 适配：世界目标配置与本机规则开关分开，旧档不隐式授权繁殖干预；生存模式自动启用比例维持。
            if(!GameplayTuning.Current.populationRatioControlEnabled&&!WorldAuthority.IsSurvival)return 1;
            if(_ecology!=null)
            {
                if(!_ecology.enabled)return 1;
                if(_activeCards.Length==0)
                {
                    var role=EcologyRoles.Classify(genes);
                    return role==EcologyRole.Unclassified?1:_detection.breedingScales[(int)role];
                }
                return CardBreedingScale(genes);
            }
            bool active=false;for(int i=0;i<Items.Count;i++)if(Items[i].enabled){active=true;break;}if(!active)return 1;Refresh();float factor=1;
            foreach(var rule in Items)if(rule.enabled&&EcologyMaintenancePolicy.Matches(rule,genes)&&Denominator(rule)>0){float share=Counts[rule.id]/(float)Denominator(rule);if(share>rule.ratio)factor=Mathf.Min(factor,rule.ratio/share);}return factor;
        }

        private static float CardBreedingScale(EntityGeneController genes)
        {
            if(genes==null||genes.IsIncubating||genes.Evaluation==null)return 1;
            var evaluation=genes.Evaluation;
            if(_cardScaleCache.TryGetValue(evaluation,out var cached))return cached.value;
            // ★ 新增：重叠规则取最严格的系数；同一表达在检测窗口内可复用结果。
            float scale=1;
            for(int n=0;n<_activeCards.Length&&scale>0;n++)
            {
                var observed=_activeCards[n];var source=observed.card.Find(genes);
                if(source==null)continue;
                if(!string.IsNullOrEmpty(observed.target.sourceId)&&source.id!=observed.target.sourceId)continue;
                scale=Mathf.Min(scale,_detection.cardScales[n*3+(int)source.role]);
                scale=Mathf.Min(scale,_detection.sourceScales[observed.sourceScaleOffset+observed.sourceIndexes[source]]);
            }
            _cardScaleCache.Add(evaluation,new CachedCardScale{value=scale});
            return scale;
        }
        public static bool BreedingReady(EntityGeneController genes,ref float waited,float dt)
        {
            float scale=BreedingScale(genes);if(scale>=1){waited=0;return true;}if(scale<=0){waited=0;return false;}
            float interval=PopulationMaintenanceSettings.Current.extraBreedingDelaySeconds;
            // ★ 适配：自然年限下按代际间隔抑制超额类别，不能让几模拟秒的等待失去实际作用。
            if(NaturalPopulationPace.Current.enabled)interval=Mathf.Max(interval,NaturalPopulationPace.Current.postpartumYears*365*LifeCycleSettings.Load().secondsPerDay);
            float delay=interval*(1/scale-1);waited=Mathf.Min(delay,waited+Mathf.Max(0,dt));return waited>=delay;
        }
        public static bool Set(PopulationMaintenanceRule rule)
        {
            if(WorldAuthority.IsReplica||!WorldAuthority.CanEdit||rule==null)return false;
            var next=Capture();int index=next.rules.FindIndex(r=>r.id==rule.id);if(index<0)next.rules.Add(rule);else next.rules[index]=rule;
            try{Validate(next,GeneDatabase.All.Select(d=>d.Id).ToArray());}catch(InvalidDataException){return false;}Restore(next);return true;
        }
        public static bool Remove(string id){if(WorldAuthority.IsReplica||!WorldAuthority.CanEdit)return false;int removed=Items.RemoveAll(r=>r.id==id);RoundedPartitions=CheckPartitions(Items);_frame=-1;return removed>0;}
        public static void SuspendAll(){foreach(var rule in Items)rule.enabled=false;if(_ecology!=null)_ecology.enabled=false;RoundedPartitions.Clear();_frame=-1;}
        public static PopulationMaintenanceState Capture()=>JsonUtility.FromJson<PopulationMaintenanceState>(JsonUtility.ToJson(new PopulationMaintenanceState{rules=Items.ToList(),ecology=_ecology,combinations=_combinations,detection=_detection}));
        public static void Validate(PopulationMaintenanceState state,ICollection<string> catalog)
        {
            if(EcologyRatioProfile.Present(state?.ecology))state.ecology.Validate();
            if(EcologyCombinationSettings.Present(state?.combinations))state.combinations.Validate(catalog);
            if(PopulationDetection.Present(state?.detection))state.detection.Validate();
            if(state==null||state.version==0&&(state.rules==null||state.rules.Count==0))return;
            if(state.version!=1||state.rules==null||state.rules.Count>PopulationMaintenanceSettings.Current.maximumRules)throw new InvalidDataException("数量维持规则版本或数量无效");var ids=new HashSet<string>();
            foreach(var rule in state.rules){if(rule==null||!Enum.IsDefined(typeof(PopulationRuleCategory),rule.category)||rule.minimumCount<0||rule.minimumCount>100000||!Guid.TryParseExact(rule.id,"N",out _)||!ids.Add(rule.id)||!float.IsFinite(rule.ratio)||rule.ratio<0||rule.ratio>1||rule.source==null||rule.source.method==RandomSpawnMethod.Ecology)throw new InvalidDataException("数量维持比例或来源无效（比例须为0到100%）");rule.source.Validate(catalog);}
            // ★ 修复（防Bug回归）：互斥条件的目标总和超过100%无解，必须在写盘/启动生成前拒绝，而非一直补到世界上限。
            CheckPartitions(state.rules);
        }
        private static HashSet<string> CheckPartitions(IEnumerable<PopulationMaintenanceRule> rules)
        {
            var result=new HashSet<string>();var enabled=rules.Where(r=>r.enabled).ToArray();var apart=new bool[enabled.Length,enabled.Length];for(int i=0;i<enabled.Length;i++)for(int j=0;j<i;j++)apart[i,j]=EcologyMaintenancePolicy.Disjoint(enabled[i],enabled[j],Disjoint);
            for(int mask=1;mask<(1<<enabled.Length);mask++){double sum=0;bool clique=true;for(int i=0;i<enabled.Length&&clique;i++)if((mask&(1<<i))!=0){sum+=enabled[i].ratio;for(int j=0;j<i;j++)if((mask&(1<<j))!=0&&!apart[i,j]){clique=false;break;}}if(!clique)continue;if(sum>1.000001)throw new InvalidDataException("互斥维持规则的目标比例总和不能超过100%");if(Math.Abs(sum-1)<.000001)for(int i=0;i<enabled.Length;i++)if((mask&(1<<i))!=0)result.Add(enabled[i].id);}
            return result;
        }
        public static void Restore(PopulationMaintenanceState state)
        {
            var snapshot=state==null?null:JsonUtility.FromJson<PopulationMaintenanceState>(JsonUtility.ToJson(state));
            var incoming=snapshot?.rules??new List<PopulationMaintenanceRule>();
            var partitions=CheckPartitions(incoming);
            var ecology=EcologyRatioProfile.Present(snapshot?.ecology)?snapshot.ecology:null;
            ecology?.Validate();
            var detection=PopulationDetection.Present(snapshot?.detection)?snapshot.detection:PopulationDetection.Create();
            detection.Validate();
            Items.Clear();Items.AddRange(incoming);RoundedPartitions=partitions;
            _ecology=ecology;
            _combinations=EcologyCombinationSettings.Present(snapshot?.combinations)?snapshot.combinations:new EcologyCombinationSettings();
            bool legacySelection=!string.IsNullOrEmpty(_combinations.combinationId)&&!(_combinations.targets?.Count>0);
            _combinations.UpgradeSelection();PrepareCards();
            _cardScaleCache=new();
            _detection=detection;
            if(_detection.cardScales?.Length!=_activeCards.Length*3)
            {
                _detection.cardScales=new float[_activeCards.Length*3];
                Array.Fill(_detection.cardScales,1f);
                if(legacySelection)Array.Copy(_detection.breedingScales,_detection.cardScales,3);
            }
            if(_detection.sourceScales?.Length!=_sourceScaleCount)
            {
                _detection.sourceScales=new float[_sourceScaleCount];
                Array.Fill(_detection.sourceScales,1f);
            }
            _frame=-1;Counts.Clear();Total=0;
        }
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)] private static void Reset()=>Restore(null);
    }
}
