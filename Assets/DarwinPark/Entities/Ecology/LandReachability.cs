using System.Runtime.CompilerServices;
using DarwinPark.Planet;
using UnityEngine;
namespace DarwinPark.Entities.Ecology
{
    // ★ 新增：目标选择复用地表连通区，拒绝隔海食物/猎物，避免任务永远锁在无法抵达的目标。
    public static class LandReachability
    {
        private sealed class Entry {public LandNavigationGraph graph;public Vector3 point;public Matrix4x4 matrix;public int region;}
        private static ConditionalWeakTable<Object,Entry> _entries=new();
        private static int Region(Object owner,Vector3 point,PlanetTerrainMeshBuilder planet)
        {var graph=planet.Data.Navigation;var matrix=planet.transform.worldToLocalMatrix;var entry=_entries.GetOrCreateValue(owner);if(entry.graph!=graph||entry.point!=point||entry.matrix!=matrix){entry.graph=graph;entry.point=point;entry.matrix=matrix;int cell=graph.Closest(matrix.MultiplyPoint3x4(point).normalized);entry.region=cell<0?0:graph.Regions[cell];}return entry.region;}
        public static bool CanReach(EntityGeneController genes,ColonyResource resource)
        {
            var planet=EcologyQueries.Planet;
            if(planet?.Data?.Navigation==null||genes.Capabilities.BaseSwimSpeed>0||genes.Capabilities.BaseMoveSpeed<=0)return true;
            // ★ 修复（防Bug回归）：禁止陆生食腐/觅食者锁定水下或水线边缘的尸体与果实，防止被水边资源吸引落水溺亡。
            if(!IceAgeSystem.IsIceAgeActive&&resource!=null)
            {
                Vector3 resPos=resource.transform.position;
                if(planet.IsSubmerged(resPos))return false;
                Vector3 localDir=planet.transform.InverseTransformPoint(resPos).normalized;
                if(!EntityWaterNavigation.HasSafeShoreBuffer(planet.Data.Navigation,localDir,1.0f))return false;
            }
            int a=Region(genes,genes.transform.position,planet);
            return a>0&&a==Region(resource,resource.transform.position,planet);
        }
        public static bool CanReach(EntityGeneController genes,DarwinEntity target)
        {var planet=EcologyQueries.Planet;if(planet?.Data?.Navigation==null||genes.GetAttribute("swimSpeed")>0)return true;int a=Region(genes,genes.transform.position,planet);return a>0&&a==Region(target,target.transform.position,planet);}
        // ✦ 修复（Bug回归）：感知选目标时使用已观察坐标，不从可达性判断旁路读取目标的新位置。
        public static bool CanReach(EntityGeneController genes,DarwinEntity target,Vector3 observedPosition)
        {var planet=EcologyQueries.Planet;if(planet?.Data?.Navigation==null||genes.GetAttribute("swimSpeed")>0)return true;int a=Region(genes,genes.transform.position,planet);return a>0&&a==Region(target,observedPosition,planet);}
        internal static bool CanReach(EntityGeneController genes,Vector3 point)
        {
            var planet=EcologyQueries.Planet;var graph=planet?.Data?.Navigation;
            if(graph==null||genes.GetAttribute("swimSpeed")>0)return true;
            int source=Region(genes,genes.transform.position,planet);
            if(source<=0)return false;
            int destination=graph.Closest(planet.transform.InverseTransformPoint(point).normalized);
            return destination>=0&&graph.Regions[destination]==source;
        }
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]private static void Reset()=>_entries=new();
    }
}
