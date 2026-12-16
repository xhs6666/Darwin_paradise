using DarwinPark.Planet;
using UnityEngine;

namespace DarwinPark.Entities
{
    /// <summary>★ 新增：幼体沿亲本所在球面周围随机落在真实地面，不使用三维球内偏移导致重叠或埋地。</summary>
    public static class OffspringPlacement
    {
        public static bool TryGetPosition(Vector3 parent,bool spread,out Vector3 position,bool requireDryGround=false)
            =>TryGetPosition(parent,spread,out position,requireDryGround?DarwinPark.Genetics.SpawnHabitat.Land:DarwinPark.Genetics.SpawnHabitat.Amphibious);

        public static bool TryGetPosition(Vector3 parent,bool spread,out Vector3 position,DarwinPark.Genetics.SpawnHabitat habitat)
        {
            // ★ 适配：真实出生定位计时，按数据驱动生成区域区分陆生、水生与两栖。
            using var performance=DarwinPark.Core.PerformanceTimings.Measure(DarwinPark.Core.PerformanceTimings.Area.BirthPlacement);
            position=parent;
            var builder=DarwinPark.Entities.Ecology.EcologyQueries.Planet;
            var ground=builder!=null?builder.GetComponent<MeshCollider>():null;
            if(ground==null || builder.Data==null){Debug.LogWarning("[繁殖] 地形未就绪，暂缓出生");return false;}
            var settings=LifeCycleSettings.Load();var up=(parent-builder.transform.position).normalized;
            var a=Vector3.Cross(up,Mathf.Abs(up.y)>.95f?Vector3.right:Vector3.up).normalized;var b=Vector3.Cross(up,a);
            float min=spread?settings.stationaryBirthMinRadius:settings.movingBirthRadius;
            float max=spread?settings.stationaryBirthMaxRadius:settings.movingBirthRadius;
            // ★ 修复（防Bug回归）：陆生后代只接受干地，水生/游泳后代只接受水体，两栖不限。
            int attempts=habitat==DarwinPark.Genetics.SpawnHabitat.Amphibious?1:6;
            for(int attempt=0;attempt<attempts;attempt++)
            {
                float radius=Mathf.Sqrt(Random.Range(min*min,max*max));float angle=Random.Range(0,Mathf.PI*2);
                var direction=(parent-builder.transform.position+(a*Mathf.Cos(angle)+b*Mathf.Sin(angle))*radius).normalized;
                if(!TryGetSurface(builder,ground,settings,direction,out var point))continue;
                bool submerged=builder.IsSubmerged(point);
                if(!DarwinPark.Genetics.SpawnHabitatRegistry.Allows(habitat,submerged))continue;
                position=point+direction*settings.birthHeight;
                return true;
            }
            return false;
        }

        /// <summary>★ 新增：无实体微生物在亲本/宿主附近直接分散生成，不要求干燥陆地物理落点。</summary>
        public static bool TryGetMicroorganismPosition(Vector3 parent,out Vector3 position)
        {
            position=parent;
            var builder=DarwinPark.Entities.Ecology.EcologyQueries.Planet;
            if(builder==null||builder.Data==null)return true;
            float spread=Mathf.Max(0.4f,DarwinPark.Genetics.DiseaseEntityStateRegistry.Current.microorganismSettings.offspringSpreadRadius);
            Vector3 up=(parent-builder.transform.position).normalized;
            if(up.sqrMagnitude<0.5f)up=Vector3.up;
            Vector3 a=Vector3.Cross(up,Mathf.Abs(up.y)>.95f?Vector3.right:Vector3.up).normalized;
            Vector3 b=Vector3.Cross(up,a);
            float radius=Random.Range(0.25f,spread);
            float angle=Random.Range(0f,Mathf.PI*2f);
            position=parent+(a*Mathf.Cos(angle)+b*Mathf.Sin(angle))*radius;
            return true;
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
