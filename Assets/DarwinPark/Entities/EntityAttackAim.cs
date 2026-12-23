using DarwinPark.Core;
using DarwinPark.Entities.Ecology;
using UnityEngine;

namespace DarwinPark.Entities
{
    // ★ 修复（防Bug回归）：仅扩展攻击选择框，不改变物理碰撞体；扩大球形扫掠会先碰地面，让近身实体反而无法选中。
    public static class EntityAttackAim
    {
        public static DarwinEntity Pick(GameObject self,Ray ray,float distance,float radius=0)
            =>Pick(self,ray,distance,radius,null,null,null,0);
        internal static DarwinEntity Pick(GameObject self,Ray ray,float distance,float radius,
            EntityGeneController attacker,DarwinEntity actor,Collider attackerBody,float reach)
        {
            // ★ 适配：将手动准星扫描单独计时，定位控制时的帧尖峰。
            using var performance=PerformanceTimings.Measure(PerformanceTimings.Area.ManualAim);
            DarwinEntity best=null;float nearest=distance;
            var tuning=GameplayTuning.Current;
            var padding=Vector3.one*Mathf.Max(0,radius);
            bool hasAttacker=attacker!=null;
            Vector3 attackerPos=hasAttacker?attacker.transform.position:Vector3.zero;
            // ★ 优化：近战搜索先按距离粗筛，避免每击对全星球 1300+ 实体分配 GetComponentsInChildren<Collider>[]。
            float maxCheckDistSq=hasAttacker?(reach+8f)*(reach+8f):float.PositiveInfinity;
            foreach(var entity in EntityRegistry.All)
            {
                if(entity==null||entity.gameObject==self||!EcologyQueries.Alive(entity))continue;
                if(hasAttacker&&(entity.transform.position-attackerPos).sqrMagnitude>maxCheckDistSq)continue;
                // ★ 修复：玩家手动攻击仅受同群与分工规则约束（AntColonyCombat.CanAttack），不再被 AI 自主捕食策略
                // （体型捕食上限 / 高植物丰度杂食护幼 / 巨兽能量经济学）静默拦截，解决“只有草有反应、动物打不到”的问题。
                if(hasAttacker&&!AntColonyCombat.CanAttack(actor,entity))continue;
                var cachedCol=entity.CachedCollider;
                bool useCached=cachedCol!=null&&cachedCol.enabled&&!cachedCol.isTrigger&&cachedCol.gameObject.activeInHierarchy;
                Collider[] allCols=useCached?null:entity.GetComponentsInChildren<Collider>();
                int colCount=useCached?1:(allCols!=null?allCols.Length:0);
                for(int c=0;c<colCount;c++)
                {
                    var collider=useCached?cachedCol:allCols[c];
                    if(collider==null||!collider.enabled||collider.isTrigger||!collider.gameObject.activeInHierarchy)continue;
                    // ★ 修复（防Bug回归）：相机落在扩大的选择框内时，朝反方向也会相交；先排除准星后方实体。
                    var bounds=collider.bounds;
                    if(Vector3.Dot(bounds.center-ray.origin,ray.direction)<=0)continue;
                    bounds.extents=bounds.extents*tuning.manualHitboxScale+padding;
                    if(!bounds.IntersectRay(ray,out float along)||along>nearest)continue;
                    // ★ 修复（防Bug回归）：仅可达且允许攻击的目标参与排名，扩大准星框不能吸走近战点击。
                    if(hasAttacker&&EntityCombat.Gap(attackerPos,entity.transform.position,attackerBody,collider)>reach)continue;
                    // 对真实表面检查视线，仍禁止穿过地形、墙壁或其他实体攻击。
                    Vector3 point=collider.ClosestPoint(ray.GetPoint(Mathf.Max(0,along)));
                    Vector3 toward=point-ray.origin;bool blocked=false;
                    if(toward.sqrMagnitude>.0001f)foreach(var hit in Physics.RaycastAll(ray.origin,toward.normalized,toward.magnitude,~0,QueryTriggerInteraction.Ignore))
                    {
                        var owner=hit.collider.GetComponentInParent<DarwinEntity>();
                        if(owner==entity||owner!=null&&owner.gameObject==self)continue;
                        blocked=true;break;
                    }
                    if(blocked)continue;nearest=along;best=entity;
                }
            }
            return best;
        }
    }
}
