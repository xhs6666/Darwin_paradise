using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using DarwinPark.Genetics;
using UnityEngine;

namespace DarwinPark.Entities.Ecology
{
    [Serializable]
    public sealed class EcologyCombinationSource
    {
        public string id;
        public EcologyRole role;
        public bool customPercent;
        public float percent;
        public string recipeJson;
        [NonSerialized] private RandomSpawnRecipe _recipe;
        public RandomSpawnRecipe Recipe
        {
            get
            {
                try{return _recipe??=string.IsNullOrEmpty(recipeJson)?null:JsonUtility.FromJson<RandomSpawnRecipe>(recipeJson);}
                catch(ArgumentException error){throw new InvalidDataException("生态组合的来源快照无效",error);}
            }
            set{_recipe=value;recipeJson=JsonUtility.ToJson(value);}
        }
    }

    // ★ 新增：组合保存来源快照，外部模板改名或删除后仍可生成和统计。
    [Serializable]
    public sealed class EcologyCombination
    {
        public string id,name;
        public EcologyRatioProfile ratio;
        public List<EcologyCombinationSource> sources=new();
        private sealed class Match { public EcologyCombinationSource source; }
        private ConditionalWeakTable<GenomeEvaluation,Match> _matches;

        public EcologyCombination Copy()=>JsonUtility.FromJson<EcologyCombination>(JsonUtility.ToJson(this));
        public void Validate(ICollection<string> catalog)
        {
            if(!Guid.TryParseExact(id,"N",out _)||string.IsNullOrWhiteSpace(name)||name.Length>64||ratio==null||sources==null||sources.Count>24)
                throw new InvalidDataException("生态组合名称或来源无效（每组最多 24 个来源）");
            ratio.Validate();var ids=new HashSet<string>();
            foreach(var item in sources)
            {
                if(item==null||!Guid.TryParseExact(item.id,"N",out _)||!ids.Add(item.id)||(uint)item.role>=3||
                    item.Recipe==null||item.Recipe.method==RandomSpawnMethod.Ecology)
                    throw new InvalidDataException("生态组合来源无效");
                item.Recipe.Validate(catalog);
            }
            for(int i=0;i<3;i++)
            {
                var role=(EcologyRole)i;
                var group=sources.Where(source=>source.role==role).ToArray();
                if(ratio.Weight(role)>0&&group.Length==0)
                    throw new InvalidDataException(EcologyRoles.Name(role)+"的比例大于零，请至少选择一个来源");
                double sum=0;int automatic=0;
                foreach(var source in group)
                {
                    if(!source.customPercent){automatic++;continue;}
                    if(!float.IsFinite(source.percent)||source.percent<0||source.percent>100)
                        throw new InvalidDataException("来源比例须为 0～100%");
                    sum+=source.percent;
                }
                if(group.Length>0&&(sum>100.0001||automatic==0&&Math.Abs(sum-100)>.0001))
                    throw new InvalidDataException(EcologyRoles.Name(role)+"来源比例须合计 100%，可留空自动分配剩余比例");
            }
            for(int i=0;i<sources.Count;i++)for(int j=0;j<i;j++)if(SameSource(sources[i].Recipe,sources[j].Recipe))
                throw new InvalidDataException("同一来源在一个组合中只能分配一次");
        }

        // ★ 新增：旧卡片和未填写的来源由同一生态位平分剩余百分比。
        public float SourcePercent(EcologyCombinationSource source)
        {
            if(source.customPercent)return source.percent;
            float occupied=0;int automatic=0;
            foreach(var item in sources)
            {
                if(item.role!=source.role)continue;
                if(item.customPercent)occupied+=item.percent;else automatic++;
            }
            return automatic>0?Mathf.Max(0,100-occupied)/automatic:0;
        }

        public float TotalPercent(EcologyCombinationSource source)=>ratio.Weight(source.role)*SourcePercent(source)/100f;

        public static bool SameSource(RandomSpawnRecipe first,RandomSpawnRecipe second)
            =>first.method==second.method&&(first.method==RandomSpawnMethod.Template
                ?first.Matches(second.template)&&second.Matches(first.template)
                :first.included.Count==second.included.Count&&first.excluded.Count==second.excluded.Count&&
                    first.included.All(second.included.Contains)&&first.excluded.All(second.excluded.Contains));

        internal EcologyCombinationSource Find(EntityGeneController genes)
        {
            if(genes==null||genes.IsIncubating||genes.Evaluation==null)return null;
            // ★ 适配：精准模板先于宽泛的基因条件，重叠条件按卡片顺序只计一次。
            var evaluation=genes.Evaluation;
            _matches??=new();
            if(_matches.TryGetValue(evaluation,out var match))return match.source;
            var source=sources.Find(s=>s.id==genes.EcologySourceId&&s.Recipe.Matches(genes.Genome))??
                sources.Find(s=>s.Recipe.method==RandomSpawnMethod.Template&&s.Recipe.Matches(genes.Genome))??
                sources.Find(s=>s.Recipe.method==RandomSpawnMethod.Genes&&s.Recipe.Matches(genes.Genome));
            _matches.Add(evaluation,new Match{source=source});
            return source;
        }
    }

    [Serializable]
    public sealed class EcologyMaintenanceTarget
    {
        public string combinationId,sourceId;
        public float sourcePercent;
        public bool disabled;
    }

    [Serializable]
    public sealed class EcologyCombinationSettings
    {
        public List<EcologyCombination> cards=new();
        public List<EcologyMaintenanceTarget> targets=new();
        // ★ 适配：读取旧世界内的唯一选择并转成一张启用卡片。
        public string combinationId,sourceId;
        public float sourcePercent;

        public static bool Present(EcologyCombinationSettings settings)=>settings!=null&&
            (settings.cards?.Count>0||settings.targets?.Count>0||!string.IsNullOrEmpty(settings.combinationId)||!string.IsNullOrEmpty(settings.sourceId)||settings.sourcePercent!=0);
        public EcologyCombinationSettings Copy()=>JsonUtility.FromJson<EcologyCombinationSettings>(JsonUtility.ToJson(this));

        internal void UpgradeSelection()
        {
            targets??=new();
            if(targets.Count==0&&!string.IsNullOrEmpty(combinationId))
                targets.Add(new EcologyMaintenanceTarget{combinationId=combinationId,sourceId=sourceId,sourcePercent=sourcePercent});
            combinationId=sourceId=null;sourcePercent=0;
        }

        public void Validate(ICollection<string> catalog)
        {
            if(cards==null||cards.Count>12||!float.IsFinite(sourcePercent)||sourcePercent<0||sourcePercent>100)
                throw new InvalidDataException("生态卡片数量或单来源比例无效");
            var ids=new HashSet<string>();
            foreach(var card in cards)
            {
                if(card==null||!ids.Add(card.id))throw new InvalidDataException("生态组合编号重复或缺失");
                card.Validate(catalog);
            }
            if(targets?.Count>cards.Count)throw new InvalidDataException("维持卡片数量超过已保存的组合数");
            var selected=new HashSet<string>();
            foreach(var target in targets??Enumerable.Empty<EcologyMaintenanceTarget>())
            {
                if(target==null||!selected.Add(target.combinationId))
                    throw new InvalidDataException("同一生态组合只能启用一次");
                ValidateTarget(target.combinationId,target.sourceId,target.sourcePercent);
            }
            if(!string.IsNullOrEmpty(combinationId)||!string.IsNullOrEmpty(sourceId))
                ValidateTarget(combinationId,sourceId,sourcePercent);

            void ValidateTarget(string id,string source,float percent)
            {
                var card=cards.Find(item=>item.id==id);
                if(card==null||!float.IsFinite(percent)||percent<0||percent>100||
                    !string.IsNullOrEmpty(source)&&!card.sources.Any(item=>item.id==source))
                    throw new InvalidDataException("维持目标比例无效或引用的来源不存在");
            }
        }
    }
}
