using DarwinPark.Entities.Stats;
using UnityEngine;
using System.Collections.Generic;

namespace DarwinPark.Entities.Ecology
{
    // ★ 新增：使用基因相互促进/抑制后的孵化属性计时，遗传原值不再绕过表达结果。
    public static class EcologyReproductionTiming
    {
        private static readonly List<DarwinEntity> Neighbors=new List<DarwinEntity>();
        public static float GestationSeconds(EntityGeneController genes,float size)
        {
            var settings=EcologyBalanceSettings.Current;var timing=GestationTimingSettings.Current;
            float days=timing.DaysFor(genes.Evaluation);
            float speed=Mathf.Max(settings.minimumReproductionSpeed,genes.GetAttribute(settings.reproductionSpeedAttribute));
            // ★ 适配：有界保留体型、孵化效率和食物压力，避免它们淹没已配置的基因时长差异。
            days*=Mathf.Clamp(size,timing.minimumSizeMultiplier,timing.maximumSizeMultiplier);
            days*=Mathf.Clamp(settings.referenceReproductionSpeed/speed,timing.minimumSpeedMultiplier,timing.maximumSpeedMultiplier);
            float efficiency=genes.GetAttribute(settings.gestationEfficiencyAttribute);
            if(efficiency>0)days*=Mathf.Clamp(1/efficiency,timing.minimumEfficiencyMultiplier,timing.maximumEfficiencyMultiplier);
            if(timing.maximumFoodPressureMultiplier>1&&!EcologyEnergyBudget.IsProducer(genes))
                days*=Mathf.Min(timing.maximumFoodPressureMultiplier,FoodPressure(genes));
            float resultDays=Mathf.Clamp(days,timing.minimumDays,timing.maximumDays);
            // ★ 新增：无实体微生物与血量寄生可突破普通大型生物最短孕育下限，加快繁殖节奏。
            float speedMultiplier=1f;
            if(Logic.MicroorganismGeneLogic.IsMicroorganism(genes))
                speedMultiplier*=Mathf.Clamp(Genetics.DiseaseEntityStateRegistry.Current.microorganismSettings.microbeGestationMultiplier,0.1f,2f);
            var parasite=DarwinPark.Core.OptionalComponent.Read<HostParasitismBehavior>(genes);
            if(parasite!=null&&parasite.IsHealthParasitism&&parasite.ActiveDisease!=null)
                speedMultiplier*=Mathf.Clamp(parasite.ActiveDisease.gestationTimeMultiplier,0.1f,2f);
            // ★ 新增（丰年快繁基因 + Phase C 生殖果糖门控）：P/C > 6.5 且不缺生殖果糖时缩短孕育期 15%。
            var stCheck=genes.GetComponent<EntityStats>();
            bool hasFruitSugar=stCheck==null||!stCheck.HasNutrientDeficit(Genetics.NutrientGateFlags.LowFruit);
            if(!EcologyEnergyBudget.IsProducer(genes)&&hasFruitSugar&&ProducerConsumerCoupling.ProducerToConsumerRatio>6.5f&&EcologyQueries.Active(genes,"gene_boom_breeding")!=null)
                speedMultiplier*=0.85f;
            return Mathf.Max(0.5f,resultDays*speedMultiplier)*LifeCycleSettings.Load().secondsPerDay;
        }
        public static float CooldownSeconds(EntityGeneController genes)
        {
            var settings=EcologyBalanceSettings.Current;
            var pace=NaturalPopulationPace.Current;
            bool isProducer=EcologyEnergyBudget.IsProducer(genes);
            // ★ 适配：自然年限下区分生产者与消费者产后冷却天数，避免 9 年超长冷却锁死种群更替。
            float baseSeconds=pace.enabled
                ? (isProducer?pace.producerPostpartumDays:pace.consumerPostpartumDays)*LifeCycleSettings.Load().secondsPerDay
                : (isProducer?settings.producerCooldownDays:settings.consumerCooldownDays)*LifeCycleSettings.Load().secondsPerDay;
            float mult=1f;
            if(Logic.MicroorganismGeneLogic.IsMicroorganism(genes))
                mult*=Mathf.Clamp(Genetics.DiseaseEntityStateRegistry.Current.microorganismSettings.microbeCooldownMultiplier,0.05f,2f);
            var parasite=DarwinPark.Core.OptionalComponent.Read<HostParasitismBehavior>(genes);
            if(parasite!=null&&parasite.IsHealthParasitism&&parasite.ActiveDisease!=null)
                mult*=Mathf.Clamp(parasite.ActiveDisease.cooldownTimeMultiplier,0.05f,2f);
            // ★ 适配：生态比例不足时加快自然繁殖恢复节奏（0.45x~0.85x 产后冷却）；消费者幼年后代不足时主动加快求偶复产（0.65x）。
            mult*=PopulationMaintenance.UnderQuotaRecoveryMultiplier(genes);
            if(!isProducer)
            {
                // ★ 新增：ProducerConsumerCoupling 联动产后冷却（P/C > 7.0 缩短至 0.65x）+ 丰年快繁基因叠加（合算下限 0.45x）。
                float couplingCd=ProducerConsumerCoupling.ConsumerPostpartumCooldownScale;
                if(ProducerConsumerCoupling.ProducerToConsumerRatio>6.5f&&EcologyQueries.Active(genes,"gene_boom_breeding")!=null)
                    couplingCd*=Mathf.Clamp(genes.GetAttribute("boomCooldownScale"),0.55f,0.85f);
                mult*=Mathf.Max(0.45f,couplingCd);
                if(AnimalMateSeeking.NeedsOffspringReplenishment(genes))mult*=0.65f;
            }
            return baseSeconds*mult;
        }
        // ★ 新增：附近可食生产者不足时减慢孕育，避免已有储粮在食物衰退期间继续造成数量过冲；不直接增删实体。
        public static float FoodPressure(EntityGeneController genes)
        {
            var settings=EcologyBalanceSettings.Current;int producers=0,consumers=0;Vector3 position=genes.transform.position;
            // ★ 适配：食物压力只检查半径内共享快照，保留食性、体型和生产者判定。
            EntityNeighborhood.Query(position,settings.consumerFoodCompetitionRadius,Neighbors);
            foreach(var entity in Neighbors)
            {
                if(entity==null||(entity.transform.position-position).sqrMagnitude>settings.consumerFoodCompetitionRadius*settings.consumerFoodCompetitionRadius||!EcologyQueries.Alive(entity))continue;
                if(EcologyEnergyBudget.IsProducer(entity.Genes))
                {if(PredationSizePolicy.Allows(genes,entity))producers++;}
                else if(entity.Genes.GetAttribute(settings.movementAttribute)>0)consumers++;
            }
            // ★ 修复（防Bug回归）：临时查询结果用后清空引用，退出有消费者的世界后不保留旧实体。
            Neighbors.Clear();
            float pressure=consumers/(Mathf.Max(1,producers)*settings.consumersPerProducer);
            return 1+Mathf.Max(0,pressure-1)*settings.consumerFoodPressureStrength;
        }
    }
}
