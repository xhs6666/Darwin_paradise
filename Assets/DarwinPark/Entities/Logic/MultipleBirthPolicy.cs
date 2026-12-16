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
            if(gene==null)
            {
                // ★ 适配：r-策略自然规律——中小型移动消费者（体型 <= 1.15）天生具备 2 胎基础生育潜力，大型生物保持单胎。
                bool smallMobileConsumer=genes!=null&&!genes.Capabilities.IsSessilePlant&&!genes.Capabilities.IsMicrobe&&genes.Capabilities.BaseMoveSpeed>0f&&size<=1.15f;
                count=smallMobileConsumer?Mathf.Min(2,Mathf.Max(1,maximum)):1;
            }
            else
            {
                // ★ 新增：多胎基因引入体型因素——体型越小单胎产仔数越多（<=0.85 额外 +1），体型越大越趋向少胎（>=1.45 减 1）。
                int baseCount=2+Mathf.FloorToInt(Mathf.Clamp01(gene.EffectiveStrength/100f)*Mathf.Max(0,maximum-2));
                int sizeDelta=size<=0.85f?1:(size>=1.45f?-1:0);
                count=Mathf.Clamp(baseCount+sizeDelta,1,maximum);
            }
            // ★ 新增：血量寄生激活时进一步促进多胎基因，提高单次孕育胚胎数量（不超过存档校验上限16）。
            var parasite=OptionalComponent.Read<Ecology.HostParasitismBehavior>(genes);
            if(parasite!=null&&parasite.IsHealthParasitism&&parasite.ActiveDisease!=null&&parasite.ActiveDisease.extraEmbryos>0)
                count=Mathf.Clamp(count+parasite.ActiveDisease.extraEmbryos,1,Mathf.Min(16,Mathf.Max(maximum,count+parasite.ActiveDisease.extraEmbryos)));
            return count;
        }
        // ★ 修复（防Bug回归）：觅食目标与孕育扣款共用所需储粮，避免多胎按单胎提前停止储粮。
        public static float RequiredReserve(EntityGeneController genes, float nutrientCost, float size)
            => nutrientCost * size * Count(genes);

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
