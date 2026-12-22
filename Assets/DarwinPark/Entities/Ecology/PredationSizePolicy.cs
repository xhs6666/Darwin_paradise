using System.Collections.Generic;
using DarwinPark.Core;
using DarwinPark.Entities.Stats;
using UnityEngine;

namespace DarwinPark.Entities.Ecology
{
    // ★ 新增：捕食比较实际 size 数值；选目标和最终咬合都检查，猎物长大后旧目标也不能绕过限制。
    // ★ 升级（Phase 2）：引入能量经济学（巨兽不追微型猎物）与狼群围猎例外（3 只以上同种群成年同伴在 10m 内协同，最高放宽捕食上限至 1.60x）。
    public static class PredationSizePolicy
    {
        private static readonly List<EntityCoordinate> PackBuffer = new(16);
        private const float PackRadius = 10f;

        public static bool Allows(EntityGeneController predator,DarwinEntity prey)
        {
            if(predator==null||prey==null||predator.gameObject==prey.gameObject)return false;
            // ★ 修复（防Bug回归）：体型捕食上限仅约束捕猎移动动物；固着草本与木本树木豁免体型上限，解决幼年消费者无法啃食成年草木与森林对消费者完全免疫的问题。
            if(prey.Genes!=null&&prey.Genes.Capabilities.IsSessilePlant)return true;
            var settings=EcologyBalanceSettings.Current;
            var a=predator.GetComponent<EntityStats>();var b=prey.GetComponent<EntityStats>();
            if(a==null||b==null||!a.TryGet(settings.sizeAttribute,out float own)||!b.TryGet(settings.sizeAttribute,out float other))return false;

            // ★ 新增（护幼育幼基因 + 高食物丰度杂食护幼）：
            // 1) 携带 gene_parental_care 的个体绝不捕猎同谱系或幼年动物；
            // 2) 当 P/C > 6.0 植物充沛时，非纯肉食（杂食）动物在非濒死（nutrient > 3.0）状态下避食幼体与同谱系，转而优先食草。
            if(prey.Genes!=null&&!prey.Genes.Capabilities.IsSessilePlant&&!prey.Genes.Capabilities.IsMicrobe)
            {
                var predEntity=predator.GetComponent<DarwinEntity>();
                bool isInfantOrKin=prey.Genes.CurrentAge==AgeState.Infant
                    ||(predEntity!=null&&!string.IsNullOrEmpty(predEntity.FounderEntityHexId)&&predEntity.FounderEntityHexId==prey.FounderEntityHexId);
                if(isInfantOrKin)
                {
                    if(EcologyQueries.Active(predator,"gene_parental_care")!=null)return false;
                    if(ProducerConsumerCoupling.IsPlantAbundant)
                    {
                        string diet=Logic.GeneCapabilities.Diet(predator);
                        bool purePredator=diet=="hunt"||diet=="carnivore";
                        if(!purePredator&&a.TryGet("nutrient",out float predNut)&&predNut>3.0f)return false;
                    }
                }
            }

            // ★ 升级：能量经济学——大型/巨型捕食者（size >= 1.80）不再专门追猎过小动物（preySize < own * 0.28），自然保护小型生态位。
            if (own >= 1.80f && other < own * 0.28f) return false;

            if (AllowsValues(own, other, settings)) return true;

            // ★ 升级：群体围猎例外——若捕食者属于活跃种群且 10m 内有 ≥ 3 只同种群成年成员协同，放宽捕食上限（最高 1.60x）。
            float maxPackLimit = own * Mathf.Max(settings.maximumPreySizeRatio, 1.60f);
            if (other > maxPackLimit) return false;

            var pop = OptionalComponent.Read<PopulationBehavior>(predator);
            if (pop == null || !pop.Active || string.IsNullOrEmpty(pop.GroupId)) return false;

            int packCount = CountNearbyPackAllies(predator, pop);
            if (packCount < 3) return false;

            float packRatio = settings.maximumPreySizeRatio + 0.15f * Mathf.Min(packCount - 1, 4);
            return other <= own * Mathf.Min(packRatio, 1.60f);
        }

        private static int CountNearbyPackAllies(EntityGeneController predator, PopulationBehavior pop)
        {
            PackBuffer.Clear();
            EntityCoordinateGrid.QueryMobile(predator.transform.position, PackRadius, PackBuffer);
            int allies = 1; // 包含自身
            for (int i = 0; i < PackBuffer.Count; i++)
            {
                var cand = PackBuffer[i].entity;
                if (cand == null || cand.gameObject == predator.gameObject || !EcologyQueries.Alive(cand)) continue;
                if (cand.Genes == null || cand.Genes.CurrentAge != AgeState.Adult) continue;
                if (pop.SameGroup(cand))
                {
                    allies++;
                    if (allies >= 5) break;
                }
            }
            PackBuffer.Clear();
            return allies;
        }

        public static bool AllowsValues(float predatorSize,float preySize,EcologyBalanceSettings settings=null)
        {
            settings=settings??EcologyBalanceSettings.Current;
            if(float.IsNaN(predatorSize)||float.IsInfinity(predatorSize)||float.IsNaN(preySize)||float.IsInfinity(preySize)||predatorSize<settings.minimumSize||preySize<settings.minimumSize)return false;
            return preySize<=predatorSize*settings.maximumPreySizeRatio;
        }
    }
}
