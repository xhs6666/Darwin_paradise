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
            var population=DarwinPark.Core.OptionalComponent.Read<PopulationBehavior>(attacker);float absorbed=0;
            if(population!=null&&population.Active)
            {
                var recipients=population.GroupMembers.Where(m=>m!=population&&EcologyQueries.Distance(attacker.transform.position,m.transform.position)<=population.Aura).ToArray();
                if(recipients.Length>0)
                {
                    float share=budget*Mathf.Clamp01(EcologySettings.Load().shareFraction)/recipients.Length;
                    foreach(var recipient in recipients)absorbed+=Feed(recipient.GetComponent<EntityStats>(),share);
                }
            }
            return absorbed+Feed(attacker.GetComponent<EntityStats>(),budget-absorbed);
        }
    }
}
