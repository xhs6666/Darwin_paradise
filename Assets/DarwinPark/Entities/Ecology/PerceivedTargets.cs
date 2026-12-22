using UnityEngine;
namespace DarwinPark.Entities.Ecology
{
    using System.Collections.Generic;
    using DarwinPark.Entities.Logic;
    // ★ 新增：行动只筛已投递的可见候选，追击点使用观察状态提供的采样/实时坐标，不再逐子步扫全体实体。
    public static class PerceivedTargets
    {
        private static readonly List<DarwinEntity> ContactCandidates=new();
        // ★ 修复：缺少远距观察表达的捕食者仍能发现贴身猎物，只查询局部网格。
        public static bool TryLocate(EntityGeneController genes,DarwinEntity target,out Vector3 point,float maximumRange=float.PositiveInfinity)
        {
            if(EntityPerceptionHub.Range(genes)>0)return EntityPerceptionHub.TryLocate(genes,target,out point,maximumRange);
            point=default;
            float range=Mathf.Min(LocomotionSettings.Load().contactSenseRadius,maximumRange);
            if(target==null||!target.isActiveAndEnabled||range<=0||!EcologyMotion.Detectable(target,genes.transform.position,range))return false;
            point=target.transform.position;
            return true;
        }
        public static bool Valid(EntityGeneController genes,DarwinEntity target,bool graze,out Vector3 point,bool foodOnly=false,float maximumRange=float.PositiveInfinity)
        {
            point=default;return target!=null&&target.gameObject!=genes.gameObject&&EcologyQueries.Alive(target)&&!MicroorganismGeneLogic.IsMicroorganism(target.Genes)&&TryLocate(genes,target,out point,maximumRange)&&(!graze||target.Genes.GetAttribute("moveSpeed")<=0)&&(!foodOnly||NutritionTransfer.FoodTargetAllowed(genes,target))&&EcologyMotion.CanHunt(genes,target)&&LandReachability.CanReach(genes,target,point);
        }
        public static DarwinEntity Nearest(EntityGeneController genes,bool graze,DarwinEntity previous,out Vector3 point,bool foodOnly=false,float maximumRange=float.PositiveInfinity)
        {
            if(Valid(genes,previous,graze,out point,foodOnly,maximumRange))return previous;
            DarwinEntity best=null;point=default;float distance=float.PositiveInfinity;var here=genes.transform.position;
            if(EntityPerceptionHub.Range(genes)<=0)
            {
                EntityNeighborhood.Query(here,Mathf.Min(LocomotionSettings.Load().contactSenseRadius,maximumRange),ContactCandidates);
                foreach(var candidate in ContactCandidates)
                {
                    if(!Valid(genes,candidate,graze,out var seen,foodOnly,maximumRange))continue;
                    float squared=(seen-here).sqrMagnitude;
                    if(foodOnly)squared=OrganNutrientForaging.AdjustFoodDistanceSq(genes,candidate,squared);
                    if(squared>=distance)continue;
                    best=candidate;point=seen;distance=squared;
                }
                ContactCandidates.Clear();return best;
            }
            foreach(var sighting in EntityPerceptionHub.Read(genes))
            {
                if(!Valid(genes,sighting.entity,graze,out var candidate,foodOnly,maximumRange))continue;
                float squared=(candidate-here).sqrMagnitude;
                if(foodOnly)squared=OrganNutrientForaging.AdjustFoodDistanceSq(genes,sighting.entity,squared);
                if(squared>=distance)continue;
                best=sighting.entity;point=candidate;distance=squared;
            }
            return best;
        }
    }
}
