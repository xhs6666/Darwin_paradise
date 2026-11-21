using DarwinPark.Planet;
using UnityEngine;

namespace DarwinPark.Entities
{
    /// <summary>★ 新增：幼体沿亲本所在球面周围随机落在真实地面，不使用三维球内偏移导致重叠或埋地。</summary>
    public static class OffspringPlacement
    {
        public static bool TryGetPosition(Vector3 parent,bool spread,out Vector3 position,bool requireDryGround=false)
        {
            // ★ 适配：真实出生定位计时，保留地形射线语义。
            using var performance=DarwinPark.Core.PerformanceTimings.Measure(DarwinPark.Core.PerformanceTimings.Area.BirthPlacement);
            position=parent;
            var builder=DarwinPark.Entities.Ecology.EcologyQueries.Planet;
            var ground=builder!=null?builder.GetComponent<MeshCollider>():null;
            if(ground==null || builder.Data==null){Debug.LogWarning("[繁殖] 地形未就绪，暂缓出生");return false;}
            var settings=LifeCycleSettings.Load();var up=(parent-builder.transform.position).normalized;
            var a=Vector3.Cross(up,Mathf.Abs(up.y)>.95f?Vector3.right:Vector3.up).normalized;var b=Vector3.Cross(up,a);
            float min=spread?settings.stationaryBirthMinRadius:settings.movingBirthRadius;
            float max=spread?settings.stationaryBirthMaxRadius:settings.movingBirthRadius;
            // ★ 修复（防Bug回归）：岸边父母周围可能有水下地面。陆生后代只接受实际干地，避开河湖和海底。
            int attempts=requireDryGround?6:1;
            for(int attempt=0;attempt<attempts;attempt++)
            {
                float radius=Mathf.Sqrt(Random.Range(min*min,max*max));float angle=Random.Range(0,Mathf.PI*2);
                var direction=(parent-builder.transform.position+(a*Mathf.Cos(angle)+b*Mathf.Sin(angle))*radius).normalized;
                if(!TryGetSurface(builder,ground,settings,direction,out var point))continue;
                if(requireDryGround&&builder.IsSubmerged(point))continue;
                position=point+direction*settings.birthHeight;
                return true;
            }
            return false;
        }

        // ★ 适配：尝试多个候选也共用原来的地表三角形与射线回退语义。
        private static bool TryGetSurface(PlanetTerrainMeshBuilder builder,MeshCollider ground,LifeCycleSettings settings,Vector3 direction,out Vector3 point)
        {
            // ★ 修复（防Bug回归）：已生成地形直接定位相同真实三角形，出生不反复搜索场景或射线遍历大网格。
            if(DarwinPark.Core.SimulationOptimization.Current.directGroundQueries&&RadialTerrainSurface.TrySample(builder,ground,builder.transform.position+direction*(builder.radius+builder.heightScale),out var surface))
            {point=surface.point;return true;}
            float outside=ground.bounds.extents.magnitude+settings.birthHeight;
            bool found=ground.Raycast(new Ray(builder.transform.position+direction*outside,-direction),out var hit,outside);
            point=hit.point;return found;
        }
    }
}
