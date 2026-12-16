using System.Collections.Generic;
using System.Linq;
using DarwinPark.Core;
using DarwinPark.Entities;
using DarwinPark.Entities.Ecology;
using DarwinPark.Environment;
using DarwinPark.Genetics;
using DarwinPark.Planet;
using UnityEngine;

namespace DarwinPark.UI
{
    // ✦ 新增：服务端与离线权威共用的编辑执行器。
    public static class LanEditExecutor
    {
        public static bool Apply(LanCommand command,LanSession session)
        {
            if(command==null||WorldRuntimeGate.Loading)return false;
            var entity=EcologyIdentity.Find(command.entity);
            switch(command.kind)
            {
                // ★ 适配：年龄及数值也经过同一服务端权限检查。
                case "entityStage":return EntityStateEditor.SetStage(entity,(AgeState)command.count);
                case "entityStat":return EntityStateEditor.SetStat(entity,command.parameter,command.value);
                // ★ 新增：部件和任务同样由服务端验证，客户端无法绕过范围或类型限制。
                case "bodyPart":return EntityBodyEditor.Apply(entity,command.bodyPart,!command.enabled);
                case "activityPlan":return EntityActivityPlan.Apply(entity,command.activityPlan);
                case "worldSettings":return WorldEntityActions.SetLimit(command.count,command.running);
                case "clearEntities":return WorldEntityActions.ClearAll();
                case "gene":
                    if(!EcologyQueries.Alive(entity)||!LanSession.Finite(command.value))return false;
                    var gene=entity.Genes.Genome.Find(command.gene);if(gene==null)return false;
                    if(!string.IsNullOrEmpty(command.parameter))
                    {
                        int sep=command.parameter.LastIndexOf(':');
                        if(sep<=0||!int.TryParse(command.parameter.Substring(sep+1),out int channel))return false;
                        if(!SkinColorGene.SetChannel(gene,command.parameter.Substring(0,sep),channel,command.value))return false;
                    }
                    else
                    {
                        gene.Value=Mathf.Clamp(command.value,0,100);
                        if(SkinColorGene.IsMultiPartColor(gene.DefinitionId))SkinColorGene.SyncHeadRedFromValue(gene);
                    }
                    OptionalComponent.Read<AntColonyMember>(entity)?.AcceptManualGeneEdit();
                    entity.Genes.Recalculate();return true;
                case "addGene":
                    if(!EcologyQueries.Alive(entity)||entity.Genes.Genome.Genes.Count>=LanSettings.Current.maximumGenomeGenes)return false;var definition=GeneDatabase.All.FirstOrDefault(g=>g.Id==command.gene);if(definition==null)return false;
                    var createdGene=GeneInstance.Create(definition.Id,50,definition.Tier);
                    if(SkinColorGene.IsMultiPartColor(definition))SkinColorGene.InitializeForGenome(createdGene,entity.Genes.Genome,true);
                    entity.Genes.Genome.Add(createdGene);entity.Genes.Recalculate();return true;
                case "rename":
                    if(!EcologyQueries.Alive(entity))return false;entity.Rename(string.IsNullOrWhiteSpace(command.name)?entity.Genes.GetRandomName():command.name.Trim().Substring(0,Mathf.Min(command.name.Trim().Length,64)));return true;
                case "populationFavorite":
                    if(!PopulationArchive.SetFavorite(command.target,command.enabled))return false;
                    Object.FindFirstObjectByType<WorldSessionManager>()?.SaveNow();
                    return true;
                case "spawn":
                    if(!EntityPopulationLimit.CanSpawn||!LanSession.Finite(command.point)||!ValidGenome(command.genome)||DarwinEntity.Spawner==null)return false;
                    var surfacePoint=EcologyQueries.Surface(command.point);float altitude=Vector3.Dot(command.point-surfacePoint,EcologyQueries.Up(surfacePoint));
                    if(!LanSession.Finite(altitude))return false;DarwinEntity.Spawner(Genome.Copy(command.genome),surfacePoint+EcologyQueries.Up(surfacePoint)*Mathf.Clamp(altitude,0,EcologyQueries.Planet.heightScale),"");return true;
                case "batch":
                    if(!LanSession.Finite(command.point)||!LanSession.Finite(command.value)||!LanSession.Finite(command.scale))return false;
                    var planet=Object.FindFirstObjectByType<PlanetTerrainMeshBuilder>();if(planet==null)return false;var point=EcologyQueries.Surface(command.point);
                    return WorldEntityActions.SpawnBatch(command.genome,point,EcologyQueries.Up(point),Mathf.Clamp(command.value,0,planet.heightScale),Mathf.Clamp(command.count,1,RandomPlanetSpawner.Ensure(ServiceLocator.Get<SimulationClock>().gameObject).maxCount),Mathf.Clamp(command.scale,0,LanSettings.Current.rtsPickRadius))>0;
                case "random":
                    return ValidGenome(command.genome)&&RandomPlanetSpawner.Ensure(ServiceLocator.Get<SimulationClock>().gameObject).StartBatch(command.genome,command.count,command.landOnly);
                case "randomRecipe":return RandomPlanetSpawner.Ensure(ServiceLocator.Get<SimulationClock>().gameObject).StartRecipe(command.recipe,command.count,command.landOnly);
                case "maintenanceSet":return PopulationMaintenance.Set(command.maintenanceRule);
                case "ecologyRatio":return PopulationMaintenance.SetEcology(command.ecologyRatio);
                case "ecologyCombinations":return PopulationMaintenance.SetCombinations(command.ecologyCombinations,command.enabled);
                case "ecologyDetectionThreshold":return PopulationMaintenance.SetDetectionThreshold(command.value);
                case "maintenanceRemove":return PopulationMaintenance.Remove(command.target);
                // ★ 适配：默认规则由房主一次性校验/应用，客户端不自行创建另一份生态。
                case "ecologyDefaults":return EcologyDefaults.ApplyRules();
                case "randomCancel":RandomPlanetSpawner.Ensure(ServiceLocator.Get<SimulationClock>().gameObject).Cancel();return true;
                case "time":
                    if(!LanSession.Finite(command.scale)||command.scale<0||command.scale>LanSettings.Current.maximumTimeScale)return false;var clock=ServiceLocator.Get<SimulationClock>();clock.SetTimeScale(command.scale);if(command.running)clock.Play();else clock.Pause();return true;
                case "parameter":
                    if(command.name==null&&!LanSession.Finite(command.value))return false;
                    return WorldParameterUpdate.Ensure().Request(command.parameter,command.name??command.value.ToString("R",System.Globalization.CultureInfo.InvariantCulture),out _);
                case "profile":
                    if(command.definitions==null||command.definitions.Count>LanSettings.Current.maximumGeneDefinitions||command.tree==null)return false;var catalog=command.definitions.ToDictionary(d=>d.id,d=>d.json);
                    foreach(var pair in catalog){var parsed=JsonUtility.FromJson<GeneDefinitionJson>(pair.Value);if(!System.Text.RegularExpressions.Regex.IsMatch(pair.Key,"^[A-Za-z0-9_-]+$")||parsed==null||parsed.id!=pair.Key||!System.Enum.TryParse<GeneCategory>(parsed.category,true,out _))return false;}
                    if(catalog.Count==0||EntityRegistry.All.Any(e=>e.Genes.Genome.Genes.Any(g=>!catalog.ContainsKey(g.DefinitionId))))return false;GeneTreeStorage.Validate(command.tree,catalog);
                    // ★ 适配：正在使用的维持条件/模板同样依赖定义库，不能删除后让自动补充永久卡在无效任务。
                    PopulationMaintenance.Validate(PopulationMaintenance.Capture(),catalog.Keys);
                    GeneRuntimeProfile.Catalog=catalog;GeneRuntimeProfile.Tree=command.tree;GeneDatabase.Reload();GeneDatabase.EnsureLoaded();foreach(var current in EntityRegistry.All)current.Genes.Recalculate();return true;
                case "save":Object.FindFirstObjectByType<WorldSessionManager>().SaveNow();return true;
                default:return false;
            }
        }
        private static bool ValidGenome(Genome genome)
        {
            if(genome==null)return true;
            if(genome.Genes==null||genome.Genes.Count>LanSettings.Current.maximumGenomeGenes)return false;
            try{MorphologyRegistry.ValidateGenome(genome);}catch(System.Exception){return false;}
            return genome.Genes.All(g=>g!=null&&g.MissingStateIds!=null&&LanSession.Finite(g.CopyStrength)&&g.CopyStrength>=0&&LanSession.Finite(g.Value)&&g.Value>=0&&g.Value<=100&&GeneDatabase.All.Any(d=>d.Id==g.DefinitionId));
        }
    }
}
