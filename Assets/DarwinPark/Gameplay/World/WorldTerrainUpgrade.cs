using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using DarwinPark.Genetics;
using DarwinPark.Planet;
using UnityEngine;

namespace DarwinPark.UI
{
    // ★ 新增：离线重建和安置在独立数据中完成，失败不会触碰来源或当前世界。
    public static class WorldTerrainUpgrade
    {
        [Serializable] private sealed class EnvironmentBaseline { public float BaseTemperature=20,BaseHumidity=44; }
        public static async Task<(WorldSaveData world,int moved)> Run(string path,string activeId)
        {
            string backup=WorldSaveBackups.Create(path,activeId);
            var data=WorldSaveBackups.ReadVerified(backup);
            if(LandformSaveCompatibility.ReadVersion(data.terrainParameters)>=LandformSettings.CurrentVersion)
                throw new InvalidOperationException("存档已经使用当前地貌版本");

            var planet=UnityEngine.Object.FindFirstObjectByType<PlanetTerrainMeshBuilder>();
            if(planet==null||PlanetClimateSystem.Instance==null)throw new InvalidOperationException("星球生成组件尚未初始化");
            var matrix=Matrix4x4.TRS(planet.transform.position,data.planetRotation,planet.transform.lossyScale);
            var climate=JsonUtility.FromJson<PlanetClimateConfig>(JsonUtility.ToJson(PlanetClimateSystem.Instance.config));
            var environment=JsonUtility.FromJson<EnvironmentBaseline>(data.environmentParameters);
            // ★ 适配：复用正常建图的 Inspector 参数转换，临时物体保持禁用，避免触发生成或改变当前场景。
            var temporary=new GameObject("Offline terrain settings");
            temporary.SetActive(false);
            PlanetTerrainConfig config;
            float sea,land;
            try
            {
                var builder=temporary.AddComponent<PlanetTerrainMeshBuilder>();
                JsonUtility.FromJsonOverwrite(data.terrainParameters,builder);
                // ★ 适配：第九版已有同一套卷积参数，升级副本保留原来的地形调参。
                if(builder.landforms is {enabled:true,version:9})
                    builder.landforms.version=LandformSettings.CurrentVersion;
                else
                    builder.landforms=new LandformSettings();
                sea=builder.seaLevelRatio;land=builder.continentRatio;
                config=builder.CaptureConfiguration();
                data.terrainParameters=JsonUtility.ToJson(builder);
            }
            finally { UnityEngine.Object.Destroy(temporary); }
            WorldSaveStore.Validate(data);

            var breathing=data.definitions.Select(entry=>JsonUtility.FromJson<GeneDefinitionJson>(entry.json))
                .Where(definition=>definition.attributeCurves?.Any(curve=>curve.attributeId=="waterBreathing"&&
                    (curve.maxValue>0||curve.minValue>0))==true)
                .ToDictionary(definition=>definition.id);
            bool[] aquatic=data.entities.Select(entity=>entity.genome.Genes.Any(gene=>gene.Enabled&&
                breathing.TryGetValue(gene.DefinitionId,out var definition)&&
                definition.attributeCurves.Any(curve=>curve.attributeId=="waterBreathing"&&
                    Mathf.Lerp(curve.minValue,curve.maxValue,gene.Value*.01f)>0))).ToArray();

            int moved=await Task.Run(()=>
            {
                var terrain=PlanetTerrainGenerator.Generate(config,sea,land,climate,
                    environment.BaseTemperature-climate.baseTemperatureReference,environment.BaseHumidity-climate.baseHumidityReference);
                return Relocate(data,terrain,matrix,aquatic);
            });
            return (WorldSaveBackups.PublishUpgrade(backup,data),moved);
        }

        private static int Relocate(WorldSaveData data,PlanetTerrainData terrain,Matrix4x4 matrix,bool[] aquatic)
        {
            var inverse=matrix.inverse;
            List<Vector3> land=null,water=null;
            int moved=0;
            Vector3 Place(Vector3 point,bool wet,bool optional=false)
            {
                if(optional&&point==Vector3.zero)return point;
                if(!float.IsFinite(point.x)||!float.IsFinite(point.y)||!float.IsFinite(point.z)||point.sqrMagnitude<.001f)
                    throw new InvalidDataException("存档中有无效球面坐标");
                Vector3 direction=point.normalized;
                bool TryPlace(Vector3 dir,out Vector3 at)
                {
                    var sample=PlanetCoordinate.AtLocal(terrain,dir);
                    const float clearance=.35f;
                    float radius=wet?(sample.GroundRadius+sample.WaterRadius)*.5f:sample.GroundRadius+clearance;
                    at=dir*radius;
                    return wet?sample.WaterDepth>=2*clearance:sample.WaterRadius<=sample.GroundRadius;
                }
                if(TryPlace(direction,out var anchored))return anchored;
                var candidates=wet?water:land;
                if(candidates==null)
                {
                    candidates=new List<Vector3>();
                    var graph=terrain.Navigation;
                    for(int cell=0;cell<graph.Directions.Length;cell++)
                        if((wet||graph.Walkable[cell])&&TryPlace(graph.Directions[cell],out var at))candidates.Add(at);
                    if(wet)water=candidates;else land=candidates;
                }
                if(candidates.Count==0)throw new InvalidDataException(wet?"新版世界没有有效水生落点":"新版世界没有有效陆地落点");
                float best=float.NegativeInfinity;
                foreach(var candidate in candidates)
                {
                    float alignment=Vector3.Dot(direction,candidate.normalized);
                    if(alignment<=best)continue;
                    best=alignment;anchored=candidate;
                }
                return anchored;
            }
            for(int i=0;i<data.entities.Count;i++)
            {
                var entity=data.entities[i];
                var previous=inverse.MultiplyPoint3x4(entity.position);
                try
                {
                    var next=Place(previous,aquatic[i]);
                    if(Vector3.Angle(previous,next)>.001f)moved++;
                    entity.position=matrix.MultiplyPoint3x4(next);
                    entity.rotation=Quaternion.FromToRotation(matrix.MultiplyVector(previous),matrix.MultiplyVector(next))*entity.rotation;
                    var ecology=entity.ecology;
                    if(ecology==null)continue;
                    ecology.center=Place(ecology.center,aquatic[i],true);
                    ecology.threat=Place(ecology.threat,aquatic[i],true);
                    ecology.commandPoint=Place(ecology.commandPoint,aquatic[i],true);
                    if(ecology.rts!=null)ecology.rts.point=Place(ecology.rts.point,aquatic[i],true);
                    if(ecology.ant==null)continue;
                    ecology.ant.foundingPoint=Place(ecology.ant.foundingPoint,false,true);
                    ecology.ant.deliveryPoint=Place(ecology.ant.deliveryPoint,false,true);
                    var supply=ecology.ant.supplyPoints;
                    if(supply!=null)for(int p=0;p<supply.Count;p++)supply[p]=Place(supply[p],false,true);
                }
                catch(InvalidDataException error){throw new InvalidDataException("无法安置实体 "+entity.name+"："+error.Message,error);}
            }
            if(data.colony?.resources!=null)
                foreach(var resource in data.colony.resources)resource.local=Place(resource.local,false,true);
            return moved;
        }
    }
}
