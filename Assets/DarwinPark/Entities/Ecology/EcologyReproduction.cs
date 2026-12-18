using System.Linq;
using DarwinPark.Genetics;
using UnityEngine;
// ★ 修复（防Bug回归）：可选组件允许正常缺失，使用即时TryGet，保留安装/销毁可见性并消除编辑器空查询分配。
namespace DarwinPark.Entities.Ecology
{
    public static class EcologyReproduction
    {
        // ★ 新增：消费者累计出生计数（用于人口统计学压测监控）。
        public static long ConsumerBirthCount {get;private set;}
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetDemographics(){ConsumerBirthCount=0;}

        // ★ 新增：卵生后代先作为可攻击的独立卵存在，孵化前不进入普通生命周期。
        public static bool Spawn(EntityGeneController parent,Genome genome,Vector3 position,bool hasFather=false)
        {
            // ★ 适配：保留有限建群出生名额，实际出生仍受全局总上限约束。
            if(!ColonyContinuityPriority.CanSpawn(parent))return false;
            if(genome==null)return false;
            if(ReferenceEquals(genome,parent?.Genome))genome=Genome.Copy(genome);
            // ★ 适配：在离体卵保存前写入性别，读档和孵化沿用本胎结果。
            SexTraits.AssignOffspring(genome,hasFather);
            // ★ 适配：卵寄生将亲本已组合的后代基因放入外来孕育载荷，不读取或修改宿主的基因。
            if(EcologyQueries.Active(parent,NutritionEcologySettings.Current.eggGene)!=null)return EggHostPregnancy.TryDeposit(parent,genome);
            // ★ 适配：出生上限与投放共用，拒绝时保留母体孕育。
            if(!EntityPopulationLimit.CanSpawn)return false;
            // ★ 适配：区分实际创建与全表寻找新生者，避免将出生尖峰误归因于孕育计时。
            DarwinEntity child;
            using(DarwinPark.Core.PerformanceTimings.Measure(DarwinPark.Core.PerformanceTimings.Area.BirthFactory))child=EntitySpawnCapture.Create(genome,position);
            if(child==null)return false;
            if(parent!=null)
            {
                var parentEntity=parent.GetComponent<DarwinEntity>();
                child.MaternalName=parentEntity?.GivenName;
                child.ApplyLineageName();
                if(parentEntity!=null)
                {
                    parentEntity.EnsureEntityHexId();
                    child.ParentEntityHexId=parentEntity.EntityHexId;
                    AnimalMateSeeking.OnJuvenileBorn(parentEntity.EntityHexId);
                    child.AssignFounder(parentEntity.FounderEntityHexId,parentEntity.FounderTemplateName,parentEntity.Generation+1);
                    GlobalGeneOriginArchive.RecordFounderIfMissing(parentEntity);
                    PlayerLineageTracker.RecordBirth(parentEntity,child);
                }
                // ★ 新增：生存模式操控谱系标签沿繁殖链自动遗传，用于实时统计操控谱系占比。
                if(parentEntity!=null&&parentEntity.Traits.Contains("survival_lineage"))
                    child.EnableTrait("survival_lineage");
            }
            // ★ 适配：成功注册的后代才累计出生，独立卵随后孵化不重复计数。
            PopulationMaintenance.RecordBirth();
            EcologyDemographicsTracker.RecordBirth(child);
            if(parent!=null&&EcologyRoles.Classify(parent)==EcologyRole.Consumer)ConsumerBirthCount++;
            // ★ 新增：亲本育幼/卵黄营养继承——新生移动动物继承约 35% 繁殖营养预算，降低出生即饥饿夭折率。
            if(parent!=null&&!parent.Capabilities.IsSessilePlant&&!parent.Capabilities.IsMicrobe)
            {
                var childStats=child.GetComponent<Stats.EntityStats>();
                if(childStats!=null)
                {
                    float pSize=1f;
                    var pStats=parent.GetComponent<Stats.EntityStats>();
                    if(pStats!=null&&pStats.TryGet("size",out float ps))pSize=Mathf.Max(0.45f,ps);
                    // ★ 升级：五档体型育幼营养继承比例（微型 25% → 巨型 55%），保障 K-策略巨兽幼崽高存活率。
                    float inheritRatio = EntityAgeSizeModifiers.SizeOffspringNutritionRatio(pSize);
                    float inherited=Mathf.Clamp(LifeCycleSettings.Load().nutrientCost*pSize*inheritRatio,2.5f,22f);
                    childStats.Feed(inherited);
                }
                // ★ 新增：母源特异性抗体垂直继承（传递母体 1~2 条高效价有效抗体，持续 25 游戏天）。
                SpecificImmunityBank.InheritMaternalAntibodies(parent.GetComponent<DarwinEntity>(), child);
            }
            // ★ 新增：微生物高频抗原漂变（分裂传代基础变异率 4.5x 保底 35%，遭宿主免疫攻击时再 x1.5），驱动免疫逃逸与跨物种跳跃。
            if(parent!=null&&parent.Capabilities.IsMicrobe&&child.Genes?.Genome?.Genes!=null&&child.Genes.Genome.Genes.Count>0)
            {
                var pHost=DarwinPark.Core.OptionalComponent.Read<HostParasitismBehavior>(parent);
                float driftChance=pHost!=null&&pHost.IsUnderImmuneAttack?0.55f:0.38f;
                if(UnityEngine.Random.value<driftChance)
                {
                    var glist=child.Genes.Genome.Genes;
                    int mutCount=UnityEngine.Random.value<0.35f?2:1;
                    for(int m=0;m<mutCount;m++)
                    {
                        var targetGene=glist[UnityEngine.Random.Range(0,glist.Count)];
                        if(targetGene==null||!targetGene.Enabled)continue;
                        float delta=UnityEngine.Random.Range(8f,25f)*(UnityEngine.Random.value<0.5f?-1f:1f);
                        targetGene.Value=Mathf.Clamp(targetGene.Value+delta,0f,100f);
                    }
                    child.Genes.Recalculate();
                }
            }
            // ★ 适配：出生立即固定分工与种群标记，早于幼年变异和任何 AI 帧。
            AntColonyMember.OnBirth(parent,child);
            // ★ 修复（防Bug回归）：卵生动物瞬间产卵，但独立卵实体拥有明确的孵化时间（12~90 模拟秒）、外壳防御与卵黄营养属性。
            if(EcologyQueries.Active(parent,EcologySettings.Load().oviparousGene)!=null)
            {
                var egg=DarwinPark.Core.OptionalComponent.Read<EggIncubation>(child)??child.gameObject.AddComponent<EggIncubation>();
                float eggDef=Mathf.Max(15f,parent.GetAttribute("eggDefense"));
                float eggNut=Mathf.Clamp(parent.GetAttribute("size")*14f+10f,12f,48f);
                float incubationSec=Mathf.Clamp(EcologySettings.Load().incubationSeconds/Mathf.Max(.2f,parent.GetAttribute("hatchSpeed")),12f,90f);
                egg.Begin(incubationSec,eggDef,eggNut);
            }
            // ★ 新增：非蚁群后代若实际在外独立成群，保留来源；同群出生或加入既有群不产生虚构分支。
            var source=DarwinPark.Core.OptionalComponent.Read<PopulationBehavior>(parent);var population=DarwinPark.Core.OptionalComponent.Read<PopulationBehavior>(child);
            if(source!=null&&source.Active&&population!=null&&population.Active&&population.Mode!=EcologySettings.Load().antState)
            {population.EnsureMembership();if(population.LeaderFlag&&population.GroupId!=source.GroupId)PopulationArchive.RecordFounding(source.GroupId,population.GroupId,population.Mode,"后代独立形成新种群");}
            return true;
        }
    }
}
