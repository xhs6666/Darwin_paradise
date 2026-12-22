using System.Collections.Generic;
using System.Linq;
using DarwinPark.Entities.Stats;
using DarwinPark.Entities.Logic;
using DarwinPark.Genetics;
using UnityEngine;

// ★ 适配：降低获取速度时只扣实际转移量，避免营养凭空损失。
// ★ 修复（防Bug回归）：可选组件允许正常缺失，使用即时TryGet，保留安装/销毁可见性并消除编辑器空查询分配。
namespace DarwinPark.Entities.Ecology
{
    // ★ 新增：吸收只扣实际增加的营养，满仓、部分消化及群体分配不能凭空吞掉剩余尸体。
    public static class NutritionTransfer
    {
        private static readonly List<EntityCoordinate> ElderAuraBuffer = new(16);
        private static readonly List<PopulationBehavior> ShareRecipientsBuffer = new(16);
        private const float ElderAuraRadius = 16f;
        private const float ElderAuraBonus = 1.10f;

        public static float Room(EntityStats stats)=>stats==null?0:stats.CapacityRemaining("nutrient")+stats.CapacityRemaining("storedNutrient");
        public static float Feed(EntityStats stats,float amount)
        {
            float accepted=Mathf.Min(Mathf.Max(0,amount),Room(stats));if(accepted>0)stats.Feed(accepted);return accepted;
        }
        public static bool CanDigest(EntityGeneController genes)
        {
            if(genes==null)return false;
            var settings=NutritionEcologySettings.Current;
            // ★ 适配：解除食腐基因对异养消化的互斥锁死，允许携带食腐基因的杂食动物兼容活体进食与食腐，防止消费者被单向虹吸清零。
            var state=EcologyQueries.Active(genes,settings.heterotrophyGene)?.State?.StateId;
            return state==settings.digestState||settings.adultParasitesDigest&&state==settings.parasiteState&&genes.CurrentAge!=AgeState.Infant;
        }
        public static bool CanHuntForFood(EntityGeneController genes)
        {
            var ant=DarwinPark.Core.OptionalComponent.Read<AntColonyMember>(genes);return AntColonyCombat.IsSoldier(ant)||CanDigest(genes);
        }
        // ★ 适配：行动的食草倾向只挑静止实体，捕猎倾向可挑移动实体；关闭人工防误杀，由消费者主动维持幼年后代数量并按需开启求偶。
        public static bool FoodTargetAllowed(EntityGeneController genes,DarwinEntity target)
        {
            if(!CanHuntForFood(genes)||!EcologyQueries.Alive(target))return false;
            return GeneCapabilities.Diet(genes)!="herbivore"||target.Genes.Capabilities.BaseMoveSpeed<=0;
        }
        public static float Digest(DarwinEntity attacker,float available)
        {
            if(!EcologyQueries.Alive(attacker)||!CanDigest(attacker.Genes))return 0;
            var soldier=DarwinPark.Core.OptionalComponent.Read<AntColonyMember>(attacker);if(AntColonyCombat.IsSoldier(soldier))return 0;
            // ★ 适配：保障消费者消化吸收保底转化率（≥0.55x），并乘以生产者-消费者协同联动系数实现两者同步升降。
            float eff=Mathf.Max(0.55f,DarwinPark.Core.GameplayTuning.Current.nutritionGainMultiplier*Mathf.Clamp01(attacker.Genes.GetAttribute(NutritionEcologySettings.Current.digestionAttribute))*1.8f);
            float budget=available*Mathf.Min(1.15f,eff)*ProducerConsumerCoupling.ConsumerGrazingYieldMultiplier;
            var population=DarwinPark.Core.OptionalComponent.Read<PopulationBehavior>(attacker);
            // ★ 新增（阶段 2.4 + 护幼育幼基因）：幼体 16m 内有同种群/同谱系老年个体陪伴时觅食转化 +10%；若周边有护幼反击态亲代额外叠加 +10%~25%。
            if(attacker.Genes.CurrentAge==AgeState.Infant)
            {
                float careBonus=ResolveJuvenileCareBonus(attacker,population);
                if(careBonus>1f)budget*=careBonus;
            }
            float absorbed=0;
            if(population!=null&&population.Active)
            {
                // ★ 性能优化（阶段 3.2）：复用静态列表替代每口进食的 LINQ Where().ToArray() 堆分配，实现零 GC 共享。
                ShareRecipientsBuffer.Clear();
                Vector3 atkPos=attacker.transform.position;
                float aura=population.Aura;
                foreach(var m in population.GroupMembers)
                    if(m!=null&&m!=population&&EcologyQueries.Distance(atkPos,m.transform.position)<=aura)
                        ShareRecipientsBuffer.Add(m);
                if(ShareRecipientsBuffer.Count>0)
                {
                    float share=budget*Mathf.Clamp01(EcologySettings.Load().shareFraction)/ShareRecipientsBuffer.Count;
                    for(int i=0;i<ShareRecipientsBuffer.Count;i++)
                        absorbed+=Feed(ShareRecipientsBuffer[i].GetComponent<EntityStats>(),share);
                }
                ShareRecipientsBuffer.Clear();
            }
            return absorbed+Feed(attacker.CachedStats,budget-absorbed);
        }

        private static float ResolveJuvenileCareBonus(DarwinEntity infant, PopulationBehavior population)
        {
            Vector3 pos = infant.transform.position;
            float bonus = 1f;
            bool elderFound = false;
            float careExtra = 0f;

            if (population != null && population.Active)
            {
                foreach (var m in population.GroupMembers)
                {
                    if (m == null || m == population) continue;
                    var mg = m.GetComponent<EntityGeneController>();
                    if (mg == null || EcologyQueries.Distance(pos, m.transform.position) > ElderAuraRadius) continue;
                    if (mg.CurrentAge == AgeState.Elder) elderFound = true;
                    if (mg.CurrentAge != AgeState.Infant && EcologyQueries.Active(mg, "gene_parental_care")?.State?.StateId == "brood_guard")
                        careExtra = Mathf.Max(careExtra, Mathf.Clamp(mg.GetAttribute("offspringCareBonus"), 0.10f, 0.25f));
                }
            }

            string founder = infant.FounderEntityHexId;
            if (!string.IsNullOrEmpty(founder) && (!elderFound || careExtra <= 0f))
            {
                ElderAuraBuffer.Clear();
                EntityCoordinateGrid.QueryMobile(pos, ElderAuraRadius, ElderAuraBuffer);
                for (int i = 0; i < ElderAuraBuffer.Count; i++)
                {
                    var cand = ElderAuraBuffer[i].entity;
                    if (cand == null || cand == infant || !EcologyQueries.Alive(cand) || cand.Genes == null) continue;
                    if (cand.FounderEntityHexId != founder) continue;
                    if (cand.Genes.CurrentAge == AgeState.Elder) elderFound = true;
                    if (cand.Genes.CurrentAge != AgeState.Infant && EcologyQueries.Active(cand.Genes, "gene_parental_care")?.State?.StateId == "brood_guard")
                        careExtra = Mathf.Max(careExtra, Mathf.Clamp(cand.Genes.GetAttribute("offspringCareBonus"), 0.10f, 0.25f));
                }
                ElderAuraBuffer.Clear();
            }

            if (elderFound) bonus *= ElderAuraBonus;
            if (careExtra > 0f) bonus *= (1f + careExtra);
            return bonus;
        }
    }
}
