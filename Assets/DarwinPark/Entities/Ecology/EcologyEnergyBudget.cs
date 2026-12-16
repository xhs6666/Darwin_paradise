using DarwinPark.Entities.Simulation; // ★ 适配：同步模拟批内复用组件，不缓存实时状态数值。
using DarwinPark.Core;
using DarwinPark.Entities.Logic;
using DarwinPark.Entities.Stats;
using DarwinPark.Genetics;
using DarwinPark.Planet;
using UnityEngine;

// ★ 适配：降低获取速度时只扣实际转移量，避免营养凭空损失。
namespace DarwinPark.Entities.Ecology
{
    // ★ 新增：生产只有一个入口，溢出统一入库；移动开销按实际切向速度与模拟倍率换算。
    public static class EcologyEnergyBudget
    {
        public static bool IsStarving(EntityStats stats)=>stats!=null&&
            stats.TryGet(EcologyBalanceSettings.Current.nutrientAttribute,out float food)&&food<=0;

        // ★ 修复（防Bug回归）：繁殖预算不足时允许满饱食继续进食溢出入库（原 food >= 9.0 提前返回导致无法越过 10.0 饱食上限向 storedNutrient 溢出，消费者长期储粮不足无法增长）；储备充足后只在饥饿时觅食。
        public static bool WantsFood(EntityGeneController genes,EntityStats stats,float hungerThreshold)
        {
            var settings=EcologyBalanceSettings.Current;
            if(!stats.TryGet(settings.nutrientAttribute,out float food))return false;
            if(food<hungerThreshold)return true;
            if(genes.CurrentAge==AgeState.Elder||!stats.TryGet(settings.reserveAttribute,out float reserve))return false;
            if(!stats.TryGet(settings.sizeAttribute,out float size))return false;
            float requiredReserve = MultipleBirthPolicy.RequiredReserve(genes, LifeCycleSettings.Load().nutrientCost, Mathf.Max(settings.minimumReproductionSize,size));
            if (EcologyRoles.Classify(genes) == EcologyRole.Consumer) requiredReserve *= ProducerConsumerCoupling.ConsumerReserveScale;
            if(reserve>=requiredReserve)return false;
            return genes.Evaluation.Genes.Exists(g=>g.IsActive&&genes.GetLogic(g.Gene) is ReproductionGeneLogic);
        }
        // ★ 修复（防Bug回归）：比例规则和空间竞争共用已存在的表达分类；不能在每个繁殖检查重复遍历并走零速度修饰链。
        public static bool IsProducer(EntityGeneController genes)=>ProducerClassification.IsProducer(genes);
        public static float Competition(EntityGeneController genes)
        {
            // ★ 适配：按真实距离统计同一批生产者，帧内子步共用竞争结果，消除逐实体逐子步全图扫描。
            return EntityNeighborhood.Competition(genes);
        }
        internal static float AutotrophyShare(GenomeEvaluation evaluation,string sourceId,EcologyBalanceSettings settings,out string state,GeneEvaluation source)
        {
            state=source?.IsActive==true?source.State?.StateId:null;
            if(state==null)return 0;
            float own=0,total=0;
            foreach(var item in evaluation.Genes)
                if(item.IsActive&&item.Definition.LogicScriptId=="AutotrophyGeneLogic"&&item.AttributeContributions.TryGetValue(settings.absorptionAttribute,out float contribution))
                {total+=contribution;if(item.Definition.Id==sourceId)own+=contribution;}
            return total>0?own/total:0;
        }

        internal static void Produce(EntityGeneController genes,EcologyBalanceSettings settings,string state,float share,float dt)
        {
            var stats=ActiveSimulationBatch.Read<EntityStats>(genes);if(stats==null)return;
            float efficiency=genes.GetAttribute(settings.absorptionAttribute)*share;
            if(efficiency<=0)return;
            if(state==settings.photoState)
            {
                efficiency*=genes.Plant?.Production??1f;
                if(efficiency<=0)return;
                stats.Feed(efficiency*settings.photoProductionRate*dt*Mathf.Max(0,Vector3.Dot(EcologyQueries.Up(genes.transform.position),SunSystem.LightDirection))*GameplayTuning.Current.nutritionGainMultiplier/EntityNeighborhood.ProductionCompetition(genes));
            }
            else if(state==settings.chemicalState&&PlanetOreSystem.Instance!=null)
                stats.Feed(PlanetOreSystem.Instance.ConsumeOre(genes.transform.position,efficiency*settings.mineralExtractionRate*dt*GameplayTuning.Current.nutritionGainMultiplier));
            else if(state=="aquatic_photo")
            {
                // ★ 新增：水中自养仅在水体浸没环境下生效，吸收水下散射光与溶解养分产粮。
                var hazard=ActiveSimulationBatch.Read<Vitals.EntityEnvironmentHazard>(genes);
                if(hazard==null||!hazard.IsSubmerged)return;
                float light=Mathf.Max(0.25f,Vector3.Dot(EcologyQueries.Up(genes.transform.position),SunSystem.LightDirection));
                stats.Feed(efficiency*settings.photoProductionRate*dt*light*GameplayTuning.Current.nutritionGainMultiplier/EntityNeighborhood.ProductionCompetition(genes));
            }
        }
        public static float Consumption(EntityGeneController genes,float baseRate,float movementRate)
        {
            var settings=EcologyBalanceSettings.Current;float speed=0;
            var tuning=GameplayTuning.Current;
            // ★ 修复（防Bug回归）：零基础行动无法被乘法角色修饰变成正速度，静止实体不必逐小步读取刚体/时钟/光环。
            if(genes.Plant is PlantPhenology plant)
                return baseRate*settings.baseMetabolismScale*tuning.baseMetabolismMultiplier*plant.Metabolism;
            if(movementRate<=0||tuning.movementMetabolismMultiplier<=0||genes.Evaluation==null||!genes.Evaluation.Attributes.TryGetValue(settings.movementAttribute,out float basic)||basic<=0)
                return baseRate*settings.baseMetabolismScale*tuning.baseMetabolismMultiplier;
            var body=ActiveSimulationBatch.Read<Rigidbody>(genes);/* ★ 适配：与实际交付模拟时间一致。 */ float scale=ServiceLocator.TryGet<SimulationClock>(out var clock)?clock.MotionTimeScale:1;
            float movement=body!=null&&scale>0?genes.GetAttribute(settings.movementAttribute):0;
            if(movement>0)speed=Mathf.Min(movement,Vector3.ProjectOnPlane(body.linearVelocity,EcologyQueries.Up(genes.transform.position)).magnitude/scale);
            // ★ 适配：全局可编辑倍率在最终收支入口应用，消费者额外叠加生产者-消费者联动代谢缩放。
            float total = baseRate*settings.baseMetabolismScale*tuning.baseMetabolismMultiplier+movementRate*settings.movementMetabolismScale*speed*tuning.movementMetabolismMultiplier;
            if (EcologyRoles.Classify(genes) == EcologyRole.Consumer) total *= ProducerConsumerCoupling.ConsumerMetabolismScale;
            return total;
        }
    }
}
