using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using DarwinPark.Entities.Logic;
using DarwinPark.Genetics;
using UnityEngine;

namespace DarwinPark.Entities.Ecology
{
    public enum EcologyRole { Producer, Consumer, Decomposer, Unclassified }

    [Serializable]
    public sealed class EcologyRatioProfile
    {
        public int version;
        public float producer, consumer, decomposer;
        public bool enabled;

        // ★ 调优（生态金字塔比例）：默认 78% 生产者 / 16% 消费者 / 6% 分解者，贴近真实营养级金字塔并显著提升千级实体实机帧率。
        public static EcologyRatioProfile Default()=>Create(78,16,6);
        public static EcologyRatioProfile Create(float producer,float consumer,float decomposer)
        {
            var profile=new EcologyRatioProfile{version=1,producer=producer,consumer=consumer,decomposer=decomposer,enabled=true};
            profile.Validate();return profile;
        }
        public static bool Present(EcologyRatioProfile profile)=>profile!=null&&
            (profile.version!=0||profile.producer!=0||profile.consumer!=0||profile.decomposer!=0||profile.enabled);
        public EcologyRatioProfile Copy()=>(EcologyRatioProfile)MemberwiseClone();
        public void Validate()
        {
            if(version!=1||!ValidPercent(producer)||!ValidPercent(consumer)||!ValidPercent(decomposer)||
                Math.Abs((double)producer+consumer+decomposer-100)>.0001)
                throw new InvalidDataException("生产者、消费者和分解者的比例须为 0～100，合计 100%");
        }
        private static bool ValidPercent(float value)=>float.IsFinite(value)&&value>=0&&value<=100;
        public float Weight(EcologyRole role)=>role switch
        {EcologyRole.Producer=>producer,EcologyRole.Consumer=>consumer,EcologyRole.Decomposer=>decomposer,_=>0};

        // ★ 新增：按最大余数分配整数名额，保留总数，0% 的类别永远不参与补舍入。
        public int[] Allocate(int total)
        {
            Validate();if(total<0)throw new ArgumentOutOfRangeException(nameof(total));
            return Allocate(total,new[]{producer,consumer,decomposer});
        }

        internal static int[] Allocate(int total,IReadOnlyList<float> weights)
        {
            var quotas=new int[weights.Count];var remainders=new double[weights.Count];
            double sum=0;foreach(float weight in weights)sum+=weight;
            if(sum<=0)return quotas;
            int remaining=total;
            for(int i=0;i<quotas.Length;i++)
            {
                double quota=total*(double)weights[i]/sum;
                quotas[i]=(int)Math.Floor(quota);remainders[i]=quota-quotas[i];remaining-=quotas[i];
            }
            while(remaining-->0)
            {
                int highest=0;
                for(int i=1;i<remainders.Length;i++)if(remainders[i]>remainders[highest])highest=i;
                quotas[highest]++;remainders[highest]=-1;
            }
            return quotas;
        }

        internal static EcologyRatioProfile Migrate(IEnumerable<PopulationMaintenanceRule> rules)
        {
            // ★ 适配：旧模板规则无法唯一映射到生态角色。仅承接旧生态生产者目标，其余给消费者和分解者。
            var result=Default();bool any=false,enabledRule=false;
            foreach(var rule in rules)
            {
                any=true;enabledRule|=rule.enabled;
                if(rule.category!=PopulationRuleCategory.Producers)continue;
                result.producer=100*rule.ratio;
                result.decomposer=Mathf.Min(10,100-result.producer);
                result.consumer=100-result.producer-result.decomposer;
            }
            result.enabled=!any||enabledRule;return result;
        }
    }

    public static class EcologyRoles
    {
        private sealed class CachedRole {public EcologyRole role;}
        private static readonly ConditionalWeakTable<GenomeEvaluation,CachedRole> Roles=new();
        public static string Name(EcologyRole role)=>role switch
        {EcologyRole.Producer=>"生产者",EcologyRole.Consumer=>"消费者",EcologyRole.Decomposer=>"分解者",_=>"未分类"};

        public static EcologyRole Classify(EntityGeneController genes)=>genes!=null&&!genes.IsIncubating
            ?Classify(genes.Evaluation):EcologyRole.Unclassified;

        // ★ 新增：按有效营养表达归入唯一分类。模板名、是否移动和遗传原值均不参与计数。
        public static EcologyRole Classify(GenomeEvaluation evaluation)=>evaluation==null?EcologyRole.Unclassified:
            Roles.GetValue(evaluation,value=>new CachedRole{role=Evaluate(value)}).role;

        private static EcologyRole Evaluate(GenomeEvaluation evaluation)
        {
            var biology=BiologySettings.Current;var nutrition=NutritionEcologySettings.Current;
            float scavengeStrength=0f,heteroStrength=0f;
            bool hasScavenge=false,hasConsumer=false;
            foreach(var item in evaluation.Genes)
            {
                if(!item.IsActive||item.Definition==null)continue;
                string id=item.Definition.Id;
                if(id==biology.photoGene||id==biology.mineralGene||id=="gene_aquatic_autotrophy")return EcologyRole.Producer;
                if(id==nutrition.scavengerGene){hasScavenge=true;scavengeStrength=Mathf.Max(scavengeStrength,item.Gene?.Value??50f);}
                else if(id==nutrition.heterotrophyGene&&(item.State?.StateId==nutrition.digestState||item.State?.StateId==nutrition.parasiteState)||
                        id==nutrition.nutrientParasiteGene&&item.State?.StateId==nutrition.parasiteState)
                {hasConsumer=true;heteroStrength=Mathf.Max(heteroStrength,item.Gene?.Value??50f);}
            }
            // ★ 适配：兼容异养与食腐基因时，仅当食腐基因占主导或无异养基因时归为分解者，防止普通消费者因轻微食腐突变被单向转籍。
            if(hasScavenge&&(!hasConsumer||scavengeStrength>=heteroStrength))return EcologyRole.Decomposer;
            return hasConsumer?EcologyRole.Consumer:EcologyRole.Unclassified;
        }
    }
}
