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
            // ★ 修改：微生物分裂繁殖消耗宿主储备粮，无需自身囤积 storedNutrient。
            if(genes.Capabilities.IsMicrobe)return false;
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
                // ★ 适配（Phase A 器官烘焙联动）：光合产粮乘以实际叶冠受光面积倍率（FoliageArea: 0.72x ~ 1.45x）。
                float foliageScale = genes.OrganProfile.FoliageArea > 0.1f ? genes.OrganProfile.FoliageArea : 1f;
                efficiency*=(genes.Plant?.Production??1f)*EntityAgeSizeModifiers.AgePlantProductionMultiplier(genes.CurrentAge)*foliageScale;
                if(EntityDiseaseHost.Read(genes)?.HasVascularWilt==true)efficiency*=0.45f;
                // ★ 新增：适度放牧超补偿再生——根系健康(hp>=25%)但营养刚被采食偏低(<50%)的固着植物获得 1.35x 快速光合恢复。
                if(genes.Capabilities.IsSessilePlant
                    && stats.TryGet("health",out float hp)&&stats.TryGetMaximum("health",out float maxHp)&&maxHp>0f&&hp>=maxHp*0.25f
                    && stats.TryGet(settings.nutrientAttribute,out float curNut)&&stats.TryGetMaximum(settings.nutrientAttribute,out float maxNut)&&maxNut>0f&&curNut<maxNut*0.50f)
                {
                    efficiency*=1.35f;
                }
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
            if(genes.Capabilities.IsMicrobe)
            {
                // ★ 修复：游离态（无宿主）微生物进入孢子休眠模式（0.15x 代谢），寄生态维持 0.65x 代谢，避免离体后瞬间饿死。
                var parasite=OptionalComponent.Read<HostParasitismBehavior>(genes);
                float sporeScale=(parasite==null||parasite.Host==null)?0.15f:0.65f;
                return baseRate*settings.baseMetabolismScale*tuning.baseMetabolismMultiplier*sporeScale;
            }
            if(movementRate<=0||tuning.movementMetabolismMultiplier<=0||genes.Evaluation==null||!genes.Evaluation.Attributes.TryGetValue(settings.movementAttribute,out float basic)||basic<=0)
                return baseRate*settings.baseMetabolismScale*tuning.baseMetabolismMultiplier;
            var body=ActiveSimulationBatch.Read<Rigidbody>(genes);/* ★ 适配：与实际交付模拟时间一致。 */ float scale=ServiceLocator.TryGet<SimulationClock>(out var clock)?clock.MotionTimeScale:1;
            float movement=body!=null&&scale>0?genes.GetAttribute(settings.movementAttribute):0;
            if(movement>0)speed=Mathf.Min(movement,Vector3.ProjectOnPlane(body.linearVelocity,EcologyQueries.Up(genes.transform.position)).magnitude/scale);
            // ★ 适配：全局可编辑倍率在最终收支入口应用，叠加克莱伯定律(S^0.75)、年龄段代谢与生产者-消费者联动代谢缩放。
            float sz = 1f;
            var st = ActiveSimulationBatch.Read<EntityStats>(genes);
            if (st != null && st.TryGet(settings.sizeAttribute, out float sVal)) sz = sVal;
            float bioMetabScale = EntityAgeSizeModifiers.SizeMetabolismMultiplier(sz) * EntityAgeSizeModifiers.AgeMetabolismMultiplier(genes.CurrentAge);
            // ★ 新增：免疫防御基因常驻代谢维持代价（先天 +5% / 适应 +10% / 发热 +7%），避免零成本满免疫。
            var immuneEval = EcologyQueries.Active(genes, "gene_immune");
            if (immuneEval?.State != null)
            {
                float immuneSurcharge = immuneEval.State.StateId switch
                {
                    "adaptive_immunity" => 0.10f,
                    "fever_response" => 0.07f,
                    _ => 0.05f
                };
                // ★ 新增（阶段 1.3）：免疫耐受共生个体不主动清除病原，免疫维持附加代谢降低 70%；烈性排异额外 +4%。
                if (EcologyQueries.Active(genes, "gene_immune_tolerance") != null) immuneSurcharge *= 0.30f;
                else if (EcologyQueries.Active(genes, "gene_cytokine_burst") != null) immuneSurcharge += 0.04f;
                bioMetabScale *= 1f + immuneSurcharge;
            }
            float total = baseRate*settings.baseMetabolismScale*tuning.baseMetabolismMultiplier*bioMetabScale+movementRate*settings.movementMetabolismScale*speed*tuning.movementMetabolismMultiplier;
            // ★ 新增：玩家休整蓄力状态下基础代谢降至 0.45x，减少空闲期饱食度焦虑。
            if (PlayerIdleActions.IsResting(genes)) total *= 0.45f;
            if (EcologyRoles.Classify(genes) == EcologyRole.Consumer) total *= ProducerConsumerCoupling.ConsumerMetabolismScale;
            return total;
        }
    }
}
