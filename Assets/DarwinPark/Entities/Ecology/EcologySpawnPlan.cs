using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DarwinPark.Genetics;
using UnityEngine;

namespace DarwinPark.Entities.Ecology
{
    // ★ 新增：批次开始时固定角色名额与有效来源，只在真实生成成功后消耗一个角色名额。
    public sealed class EcologySpawnPlan
    {
        private readonly EcologyRole[] _sequence;
        private readonly List<RandomSpawnRecipe>[] _land={new(),new(),new()};
        private readonly List<RandomSpawnRecipe>[] _water={new(),new(),new()};
        private readonly (EcologyCombinationSource source,bool land,bool water)[] _customSequence;
        private readonly bool _hasCombination;

        public EcologySpawnPlan(EcologyRatioProfile profile,int count,bool landOnly,ICollection<string> catalog,EcologyCombination combination=null)
        {
            _hasCombination=!string.IsNullOrEmpty(combination?.id);
            if(_hasCombination){combination.Validate(catalog);profile=combination.ratio;}
            profile.Validate();
            int[] quotas=profile.Allocate(count);
            _sequence=Schedule(quotas,count).Select(index=>(EcologyRole)index).ToArray();

            if(_hasCombination)
            {
                var custom=new List<(EcologyCombinationSource source,bool land,bool water)>[]{new(),new(),new()};
                foreach(var source in combination.sources)
                {
                    if(combination.SourcePercent(source)<=0)continue;
                    bool random=source.Recipe.method==RandomSpawnMethod.Genes;
                    var habitat=random?SpawnHabitat.Amphibious:SpawnHabitatRegistry.Resolve(source.Recipe.template);
                    bool allowsLand=random||SpawnHabitatRegistry.Allows(habitat,false);
                    bool allowsWater=random||SpawnHabitatRegistry.Allows(habitat,true);
                    if(landOnly&&!allowsLand)continue;
                    custom[(int)source.role].Add((source,allowsLand,allowsWater));
                }
                var roleSequences=new int[3][];
                for(int role=0;role<quotas.Length;role++)
                {
                    if(quotas[role]==0)continue;
                    if(custom[role].Count==0)throw new InvalidDataException(EcologyRoles.Name((EcologyRole)role)+"没有适合所选地表的正比例来源");
                    // ★ 新增：先分生态位名额，再分给来源，落点重试保留同一来源名额。
                    var weights=custom[role].Select(entry=>combination.SourcePercent(entry.source)).ToArray();
                    roleSequences[role]=Schedule(EcologyRatioProfile.Allocate(quotas[role],weights),quotas[role]);
                }
                _customSequence=new (EcologyCombinationSource source,bool land,bool water)[count];
                var cursors=new int[3];
                for(int i=0;i<count;i++)
                {
                    int role=(int)_sequence[i];
                    _customSequence[i]=custom[role][roleSequences[role][cursors[role]++]];
                }
                return;
            }

            foreach(var template in EcologyDefaults.Current.templates)Add(template,catalog);
            var bundled=Resources.Load<TextAsset>("Entities/ecology_defaults");
            if(bundled!=null)
            {
                var preferred=EcologyDefaults.Parse(bundled.text).templates;
                for(int role=0;role<quotas.Length;role++)
                {
                    if(quotas[role]==0||_land[role].Count>0||!landOnly&&_water[role].Count>0)continue;
                    foreach(var template in preferred)Add(template,catalog,(EcologyRole)role);
                }
            }
            for(int role=0;role<quotas.Length;role++)
                if(quotas[role]>0&&_land[role].Count==0&&(landOnly||_water[role].Count==0))
                    throw new InvalidDataException("当前世界缺少可用于投放的"+EcologyRoles.Name((EcologyRole)role)+"来源");
        }

        private static int[] Schedule(int[] quotas,int count)
        {
            var result=new int[count];var used=new int[quotas.Length];
            for(int step=0;step<count;step++)
            {
                int next=-1;long best=long.MinValue;
                for(int i=0;i<quotas.Length;i++)
                {
                    if(used[i]>=quotas[i])continue;
                    long deficit=(step+1L)*quotas[i]-(long)used[i]*count;
                    if(deficit>best){best=deficit;next=i;}
                }
                result[step]=next;used[next]++;
            }
            return result;
        }

        private void Add(EcologyDefaultTemplate template,ICollection<string> catalog,EcologyRole required=EcologyRole.Unclassified)
        {
            if(template.genes.Any(g=>!catalog.Contains(g.id)))return;
            var recipe=template.Recipe();var expression=GeneValueResolver.Resolve(recipe.template);
            var role=EcologyRoles.Classify(expression);
            if(role==EcologyRole.Unclassified||required!=EcologyRole.Unclassified&&required!=role)return;
            // ★ 适配：采用数据驱动生成区域配置判定陆生/水生/两栖，避免游泳类实体误投到陆地。
            var habitat=SpawnHabitatRegistry.Resolve(expression);
            if(SpawnHabitatRegistry.Allows(habitat,false))_land[(int)role].Add(recipe);
            if(SpawnHabitatRegistry.Allows(habitat,true))_water[(int)role].Add(recipe);
        }

        public bool TryCreate(int created,bool submerged,out Genome genome,out string name)
            =>TryCreate(created,submerged,out genome,out name,out _);

        public static bool CanBreatheWater(Genome genome)=>GeneValueResolver.Resolve(genome).Attributes.TryGetValue("waterBreathing",out var breath)&&breath>0;

        public bool TryCreate(int created,bool submerged,out Genome genome,out string name,out string sourceId)
        {
            sourceId=null;
            if(_hasCombination)
            {
                var option=_customSequence[created];
                if(submerged?option.water:option.land)
                {
                    var recipe=option.source.Recipe;
                    var result=recipe.CreateGenome();
                    if(recipe.method!=RandomSpawnMethod.Genes||SpawnHabitatRegistry.Allows(SpawnHabitatRegistry.Resolve(result),submerged))
                    {genome=result;name=recipe.name;sourceId=option.source.id;return true;}
                }
                genome=null;name=null;return false;
            }
            var templates=(submerged?_water:_land)[(int)_sequence[created]];
            if(templates.Count==0){genome=null;name=null;return false;}
            var source=templates[UnityEngine.Random.Range(0,templates.Count)];
            genome=source.CreateGenome();name=source.name;return true;
        }
    }
}
