using System;
using System.IO;
using DarwinPark.Core;
using DarwinPark.Genetics;
using UnityEngine;

namespace DarwinPark.Entities.Logic
{
    [Serializable] public sealed class MultipleBirthState {public int planned,remaining;}
    // ★ 新增：多胎只扩展一次孕育的后代数；每个后代仍独立检查出生位置、上限和卵寄生宿主。
    public static class MultipleBirthPolicy
    {
        public static int Count(EntityGeneController genes)
        {
            var gene=Ecology.EcologyQueries.Active(genes,MultipleBirthEvolutionUpgrade.GeneId);
            int maximum=Mathf.FloorToInt(GameplayTuning.Current.multipleBirthMaximum);
            float size=1f;
            var stats=genes!=null?genes.GetComponent<Stats.EntityStats>():null;
            if(stats!=null&&stats.TryGet("size",out float s))size=Mathf.Max(0.3f,s);

            int count;
            var tier = EntityAgeSizeModifiers.ClassifySize(size);
            if(gene==null)
            {
                // ★ 升级：五档体型 r/K 策略——微型/小型移动消费者具备 2~3 胎基础生育潜力，中大型保持单胎。
                bool mobileAnimal=genes!=null&&!genes.Capabilities.IsSessilePlant&&!genes.Capabilities.IsMicrobe&&genes.Capabilities.BaseMoveSpeed>0f;
                if (mobileAnimal && tier == BodySizeTier.Tiny) count = Mathf.Min(3, Mathf.Max(1, maximum));
                else if (mobileAnimal && tier == BodySizeTier.Small) count = Mathf.Min(2, Mathf.Max(1, maximum));
                else count = 1;
            }
            else
            {
                // ★ 升级：五档体型多胎修正（微型+2、小型+1、中型0、大型-1、巨型-2，保底 1 胎）。
                int baseCount=2+Mathf.FloorToInt(Mathf.Clamp01(gene.EffectiveStrength/100f)*Mathf.Max(0,maximum-2));
                int sizeDelta = tier switch
                {
                    BodySizeTier.Tiny => 2,
                    BodySizeTier.Small => 1,
                    BodySizeTier.Large => -1,
                    BodySizeTier.Giant => -2,
                    _ => 0
                };
                count=Mathf.Clamp(baseCount+sizeDelta,1,maximum);
            }
            // ★ 新增（丰年多胎弹性）：当 P/C > 7.5 植物极丰茂时，中小型移动消费者单胎产仔额外 +1（不超上限）。
            bool isSmallMedConsumer = genes != null && !genes.Capabilities.IsSessilePlant && !genes.Capabilities.IsMicrobe
                && genes.Capabilities.BaseMoveSpeed > 0f && tier <= BodySizeTier.Medium;
            if (isSmallMedConsumer && Ecology.ProducerConsumerCoupling.ProducerToConsumerRatio > 7.5f)
                count = Mathf.Clamp(count + 1, 1, maximum);
            // ★ 新增：血量寄生激活时进一步促进多胎基因，提高单次孕育胚胎数量（不超过存档校验上限16）。
            var parasite=OptionalComponent.Read<Ecology.HostParasitismBehavior>(genes);
            if(parasite!=null&&parasite.IsHealthParasitism&&parasite.ActiveDisease!=null&&parasite.ActiveDisease.extraEmbryos>0)
                count=Mathf.Clamp(count+parasite.ActiveDisease.extraEmbryos,1,Mathf.Min(16,Mathf.Max(maximum,count+parasite.ActiveDisease.extraEmbryos)));
            return count;
        }
        // ★ 修复（防Bug回归）：觅食目标与孕育扣款共用所需储粮，避免多胎按单胎提前停止储粮。
        public static float RequiredReserve(EntityGeneController genes, float nutrientCost, float size)
        {
            float reserve = nutrientCost * size * Count(genes);
            // ★ 修复：微生物分裂繁殖储粮门槛降至 0.25x，避免在宿主免疫清除前无法完成繁殖。
            if (genes != null && genes.Capabilities.IsMicrobe) return reserve * 0.25f;
            // ★ 修复（v14 植物再生受压根因）：五档体型储粮缩放仅作用于移动动物，不再对大型木本植物额外加收 20%~45% 储粮门槛。
            if (genes != null && genes.Capabilities.IsSessilePlant) return reserve;
            return reserve * EntityAgeSizeModifiers.SizeReserveScale(size);
        }

        public static MultipleBirthState Begin(EntityGeneController genes)
        {
            int count = Count(genes);
            return new MultipleBirthState { planned = count, remaining = count };
        }
        public static MultipleBirthState Copy(MultipleBirthState value)=>value==null||value.planned==0&&value.remaining==0?null:new MultipleBirthState{planned=value.planned,remaining=value.remaining};
        public static void Validate(MultipleBirthState value)
        {
            // ★ 适配：旧档没有胎数视为单胎，已怀孕的合法胎数不受后续外部上限调整影响。
            // ★ 修复（防Bug回归）：Unity内联JSON会把null子对象还原成全零对象；全零仍表示旧档缺省单胎。
            if(value!=null&&!(value.planned==0&&value.remaining==0)&&(value.planned<1||value.planned>16||value.remaining<0||value.remaining>value.planned))throw new InvalidDataException("多胎孕育数量无效");
        }
        public static bool Deliver(ref MultipleBirthState state,Func<bool> spawn,Action afterBirth=null)
        {
            if(state==null||state.planned==0&&state.remaining==0)state=new MultipleBirthState{planned=1,remaining=1};
            while(state.remaining>0)
            {
                if(!EntityPopulationLimit.CanSpawn||!spawn())return false;
                state.remaining--;afterBirth?.Invoke();
            }
            return true;
        }
    }
    public sealed class MultipleBirthGeneLogic:ReproductionGeneLogic { }
}
