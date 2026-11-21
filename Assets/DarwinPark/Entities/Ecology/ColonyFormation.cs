using System;
using System.Collections.Generic;
using System.Linq;
using DarwinPark.Entities.Stats;
using DarwinPark.Planet;
using UnityEngine;

namespace DarwinPark.Entities.Ecology
{
    // ★ 修复（防Bug回归）：休息/跟随不再以王后身体为共同终点；出生避开占位，行动只添加球面切向避让，不传送成员。
    public static class ColonyFormation
    {
        [Serializable] private sealed class Config {public float spacing=2.4f,margin=.35f,avoidanceRadius=6,avoidanceStrength=1.8f,birthRadiusRatio=.9f;public int birthAttempts=32;}
        private static Config _config;
        private static Config Settings
        {
            get
            {
                if(_config!=null)return _config;var asset=Resources.Load<TextAsset>("Entities/colony_formation");if(asset==null)throw new InvalidOperationException("缺少 Entities/colony_formation");
                var value=JsonUtility.FromJson<Config>(asset.text);if(value==null||new[]{value.spacing,value.margin,value.avoidanceRadius,value.avoidanceStrength,value.birthRadiusRatio}.Any(v=>!float.IsFinite(v)||v<=0)||value.birthRadiusRatio>=1||value.birthAttempts<1)throw new InvalidOperationException("蚁群队形配置无效");return _config=value;
            }
        }
        private static readonly List<DarwinEntity> Neighbors=new();
        private static int Slot(AntColonyMember member)
        {
            if(string.IsNullOrEmpty(member.GroupId))return 0;
            var group=PopulationGroupIndex.FormationGroup(member.Population);
            var slots=group.formationSlots??=new Dictionary<AntColonyMember,int>();
            // ★ 修复（防Bug回归）：其他群的出生、死亡或换班不会导致本群重新排序站位。
            if(group.formationRevision!=group.revision)
            {
                long revision=group.revision;
                slots.Clear();
                int index=0;
                foreach(var peer in member.Group.OrderBy(m=>m.Population.JoinOrder).ThenBy(m=>m.Id))
                    slots[peer]=index++;
                group.formationRevision=revision;
            }
            return slots.TryGetValue(member,out int slot)?slot:0;
        }
        private static Vector3 Offset(Vector3 center,float radius,float angle)
        {
            var up=EcologyQueries.Up(center);var side=Vector3.Cross(up,Mathf.Abs(up.y)>.9f?Vector3.right:Vector3.up).normalized;
            var offset=(side*Mathf.Cos(angle)+Vector3.Cross(up,side)*Mathf.Sin(angle))*radius;
            var planet=EcologyQueries.Planet;return planet!=null?planet.transform.position+(center-planet.transform.position+offset).normalized*(center-planet.transform.position).magnitude:center+offset;
        }
        public static Vector3 Home(AntColonyMember member,Vector3 center,float radius)
        {
            int slot=Slot(member)+1;float distance=Mathf.Min(radius,Settings.spacing*Mathf.Sqrt(slot));
            return Landward(member,Offset(center,distance,slot*2.39996323f));
        }

        internal static Vector3 Landward(AntColonyMember member,Vector3 destination)
        {
            var planet=EcologyQueries.Planet;
            var graph=planet?.Data?.Navigation;
            if(graph==null||member.Genes.GetAttribute("swimSpeed")>0)return destination;
            var transform=planet.transform;
            var desired=PlanetTerrainSampler.WorldToLocalDirection(transform,destination);
            if(graph.Dry(desired))return destination;
            var current=PlanetTerrainSampler.WorldToLocalDirection(transform,member.transform.position);
            for(int step=1;step<=4;step++)
            {
                var candidate=Vector3.Slerp(desired,current,step*.2f);
                if(graph.Dry(candidate))
                    return transform.TransformPoint(candidate*PlanetCoordinate.SurfaceRadius(graph.Terrain,candidate));
            }
            return member.transform.position;
        }
        public static float BodyRadius(DarwinEntity entity)
        {
            var collider=DarwinPark.Core.OptionalComponent.Read<Collider>(entity);
            if(collider==null)return Settings.spacing*.25f;
            var extents=collider.bounds.extents;
            return Mathf.Max(extents.x,Mathf.Max(extents.y,extents.z));
        }
        public static Vector3 Avoid(EntityGeneController genes,Vector3 desired,float speed)
        {
            // ★ 适配：同群避让作为行动子项单独采样，便于优先优化密集种群。
            using var performance=DarwinPark.Core.PerformanceTimings.Measure(DarwinPark.Core.PerformanceTimings.Area.Formation);
            var member=Simulation.ActiveSimulationBatch.Read<AntColonyMember>(genes);if(member==null||!member.Active||member.Role==AntRole.Queen||member.Young&&!member.ReliefWorker||speed<=0)return desired;
            string group=member.GroupId,mode=member.Population.Mode;
            var settings=Settings;
            var here=genes.transform.position;var up=EcologyQueries.Up(here);var away=Vector3.zero;float radius=BodyRadius(member.Entity);EntityNeighborhood.Query(here,settings.avoidanceRadius,Neighbors);
            foreach(var other in Neighbors)
            {
                // ★ 适配：先排除异群候选；Population.Active 已包含实时生命检查。
                if(other==null||other==member.Entity||
                    DarwinPark.Core.OptionalComponent.Read<PopulationBehavior>(other) is not { } peer||
                    peer.GroupId!=group||peer.Mode!=mode||!peer.Active||IsHidden(other))continue;
                Vector3 delta=Vector3.ProjectOnPlane(here-other.transform.position,up);
                float squared=delta.sqrMagnitude,clearance=Mathf.Max(settings.spacing*.5f,radius+BodyRadius(other)+settings.margin);
                if(squared>=clearance*clearance)continue;
                float distance=Mathf.Sqrt(squared);
                if(distance<.001f){bool first=string.CompareOrdinal(member.Id,EcologyIdentity.Of(other))<0;delta=Vector3.ProjectOnPlane(Mathf.Abs(up.y)>.9f?Vector3.right:Vector3.up,up).normalized*(first?1:-1);}
                away+=delta.normalized*(1-distance/clearance);
            }
            Neighbors.Clear();return Vector3.ClampMagnitude(desired+away*speed*settings.avoidanceStrength,speed);
        }
        private static bool IsHidden(DarwinEntity entity)=>DarwinPark.Core.OptionalComponent.Read<NutritionParasite>(entity)?.Host!=null||AntColonyWorker.IsCarried(entity);
        public static bool TryBirthPosition(AntColonyMember queen,out Vector3 point)
        {
            float body=BodyRadius(queen.Entity),minimum=Mathf.Max(Settings.spacing,body*2+Settings.margin),maximum=Mathf.Max(minimum,AntColonySettings.Current.feedRadius*Settings.birthRadiusRatio);
            for(int attempt=0;attempt<Settings.birthAttempts;attempt++)
            {
                point=EcologyQueries.Surface(Offset(queen.transform.position,UnityEngine.Random.Range(minimum,maximum),UnityEngine.Random.Range(0,Mathf.PI*2)));
                EntityNeighborhood.Query(point,Settings.avoidanceRadius,Neighbors);bool free=true;
                foreach(var entity in Neighbors)if(EcologyQueries.Alive(entity)&&!IsHidden(entity)&&EcologyQueries.Distance(point,entity.transform.position)<Mathf.Max(Settings.spacing,body+BodyRadius(entity)+Settings.margin)){free=false;break;}
                Neighbors.Clear();if(free)return true;
            }
            point=default;return false;
        }
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)] private static void Reset(){Neighbors.Clear();_config=null;}
    }
}
