using System;
using System.Collections.Generic;
using UnityEngine;
// ★ 修复（防Bug回归）：可选组件允许正常缺失，使用即时TryGet，保留安装/销毁可见性并消除编辑器空查询分配。
namespace DarwinPark.Entities.Ecology
{
    [Serializable] public sealed class EcologySaveState
    {
        public string id,groupId,mode,targetId,hostId;public long joinOrder;public bool leader,hasCenter,hostKinematic;
        // ★ 适配：独立实体状态按注册表 ID 持久化，不能用显示名称或基因值代替。
        public string entityStateId;
        public bool plantDormant;
        public float plantConditionSeconds,plantDefenseRemaining;
        // ★ 适配：固定分工、运输、孕育、巡逻休息与反击记忆成对保存。
        public AntColonyMemberSave ant;
        public PatrolRhythmSave patrol;
        public CombatIntentSave combat;
        public RtsOrderSave rts;
        // ★ 适配：普通实体的能量块/食腐计划也成对保存，资源稍后恢复后按ID继续。
        public EntityResourcePlanSave resourcePlan;
        public EntityActivityPlanSave activityPlan;
        public Vector3 center,threat,commandPoint,hostOffset;
        public float evictionRemaining,commandRemaining,manualRemaining,duelRemaining,incubationRemaining;
        public PopulationCommand command;
        public bool hostDetected;public float hostDetectionRemaining;
        // ★ 适配：营养寄生与外来卵分别持久化；旧hostId仍属于已改名的旧寄生，不能混入新食性。
        public NutritionParasiteSave nutritionParasite;
        public int nutritionParasiteCount;
        public List<ForeignEggSave> foreignEggs;
        // ★ 修复（防Bug回归）：Unity 内联类缺字段时可能生成空对象；仅完全空的生态记录视作旧档无此字段。
        public bool IsEmpty=>string.IsNullOrEmpty(id)&&string.IsNullOrEmpty(groupId)&&string.IsNullOrEmpty(mode)&&string.IsNullOrEmpty(targetId)&&string.IsNullOrEmpty(hostId)&&
            (activityPlan==null||activityPlan.tasks?.Count==0)&&(resourcePlan==null||resourcePlan.IsEmpty)&&string.IsNullOrEmpty(entityStateId)&&joinOrder==0&&!leader&&!hasCenter&&!hostKinematic&&!hostDetected&&center==Vector3.zero&&threat==Vector3.zero&&commandPoint==Vector3.zero&&hostOffset==Vector3.zero&&
            evictionRemaining==0&&commandRemaining==0&&manualRemaining==0&&duelRemaining==0&&incubationRemaining==0&&hostDetectionRemaining==0&&command==PopulationCommand.None&&ant?.HasData!=true&&string.IsNullOrEmpty(nutritionParasite?.host)&&nutritionParasiteCount==0&&(foreignEggs==null||foreignEggs.Count==0);
        // ★ 新增：先保存本体与稳定标识，再在所有实体创建后恢复群体目标和宿主引用，不依赖加载先后顺序。
        public static EcologySaveState Capture(DarwinEntity entity)
        {
            var state=new EcologySaveState{id=EcologyIdentity.Of(entity)};var territory=DarwinPark.Core.OptionalComponent.Read<TerritoryBehavior>(entity);
            if(territory!=null){state.hasCenter=territory.HasCenter;state.center=territory.CenterLocal;state.threat=territory.ThreatLocal;state.evictionRemaining=territory.EvictionRemaining;}
            var pop=DarwinPark.Core.OptionalComponent.Read<PopulationBehavior>(entity);
            if(pop!=null){state.groupId=pop.GroupId;state.joinOrder=pop.JoinOrder;state.leader=pop.IsLeader;state.mode=pop.Mode;state.command=pop.Command;state.commandRemaining=pop.CommandRemaining;state.commandPoint=pop.CommandPointLocal;state.manualRemaining=pop.ManualRemaining;state.duelRemaining=pop.DuelRemaining;state.targetId=pop.Target!=null?EcologyIdentity.Of(pop.Target):null;}
            var parasite=DarwinPark.Core.OptionalComponent.Read<ParasiteBehavior>(entity);
            if(parasite!=null&&parasite.Host!=null){state.hostId=EcologyIdentity.Of(parasite.Host);state.hostOffset=parasite.Offset;state.hostKinematic=parasite.OriginalKinematic;state.hostDetected=parasite.DetectedByHost;state.hostDetectionRemaining=parasite.DetectionRemaining;}
            state.nutritionParasite=DarwinPark.Core.OptionalComponent.Read<NutritionParasite>(entity)?.Capture();state.nutritionParasiteCount=NutritionParasite.CountOn(entity);state.foreignEggs=entity.GetComponent<EggHostPregnancy>()?.Capture();
            state.entityStateId=DarwinPark.Core.OptionalComponent.Read<EntityStateController>(entity)?.Current.id;
            entity.Genes.Plant?.Capture(state);
            state.ant=DarwinPark.Core.OptionalComponent.Read<AntColonyMember>(entity)?.Capture();state.patrol=DarwinPark.Core.OptionalComponent.Read<PatrolRhythm>(entity)?.Capture();state.combat=DarwinPark.Core.OptionalComponent.Read<CombatIntent>(entity)?.Capture();
            state.resourcePlan=EntityResourcePlan.Capture(entity.Genes);
            state.activityPlan=DarwinPark.Core.OptionalComponent.Read<EntityActivityPlan>(entity)?.Capture();
            state.rts=DarwinPark.Core.OptionalComponent.Read<RtsOrderController>(entity)?.Capture();state.incubationRemaining=DarwinPark.Core.OptionalComponent.Read<EggIncubation>(entity)?.Remaining??0;return state;
        }
        public void Restore(DarwinEntity entity)
        {
            EcologyIdentity.Ensure(entity.gameObject).Restore(id);
            EntityResourcePlan.Restore(entity.Genes,resourcePlan);
            if(activityPlan?.tasks?.Count>0)EntityActivityPlan.Ensure(entity).Restore(activityPlan);
            if(foreignEggs?.Count>0)(entity.GetComponent<EggHostPregnancy>()??entity.gameObject.AddComponent<EggHostPregnancy>()).Restore(foreignEggs);
            // ★ 适配：RTS目标使用持久ID和本地坐标，与实体按任意顺序恢复兼容。
            if(rts?.active==true)RtsOrderController.Ensure(entity).Restore(rts);
            DarwinPark.Core.OptionalComponent.Read<TerritoryBehavior>(entity)?.Restore(center,hasCenter,evictionRemaining,threat);
            DarwinPark.Core.OptionalComponent.Read<PopulationBehavior>(entity)?.Restore(this);
            if(ant?.HasData==true)
            {var population=DarwinPark.Core.OptionalComponent.Read<PopulationBehavior>(entity)??entity.gameObject.AddComponent<PopulationBehavior>();population.Restore(this);AntColonyMember.Ensure(population).Restore(ant);}
            if(patrol!=null)PatrolRhythm.Ensure(entity.gameObject).Restore(patrol);
            if(incubationRemaining>0){(DarwinPark.Core.OptionalComponent.Read<EggIncubation>(entity)??entity.gameObject.AddComponent<EggIncubation>()).Begin(incubationRemaining);entity.GetComponent<EntityLifeCycle>()?.WaitForHatch();}
            DarwinPark.Core.OptionalComponent.Read<EntityStateController>(entity)?.Restore(entityStateId);
            RestorePlant(entity);
        }
        // ★ 适配：客户端可单独应用权威物候状态，避免每个网络帧重复恢复种群、宿主及任务。
        public void RestorePlant(DarwinEntity entity)=>entity.Genes.Plant?.Restore(this);
        public void Resolve(DarwinEntity entity,Dictionary<string,DarwinEntity> entities)
        {
            entities.TryGetValue(targetId??"",out var target);DarwinPark.Core.OptionalComponent.Read<PopulationBehavior>(entity)?.RestoreTarget(target);
            if(combat!=null){entities.TryGetValue(combat.target??"",out var attacker);(DarwinPark.Core.OptionalComponent.Read<CombatIntent>(entity)??entity.gameObject.AddComponent<CombatIntent>()).Restore(attacker,combat.remaining);}
            if(!string.IsNullOrEmpty(hostId)&&entities.TryGetValue(hostId,out var host))
            {var parasite=DarwinPark.Core.OptionalComponent.Read<ParasiteBehavior>(entity);if(parasite!=null&&parasite.TryAttach(host,true,hostOffset,hostKinematic))parasite.RestoreDetection(hostDetected,hostDetectionRemaining);}
            if(!string.IsNullOrEmpty(nutritionParasite?.host)&&entities.TryGetValue(nutritionParasite.host,out var feedingHost))DarwinPark.Core.OptionalComponent.Read<NutritionParasite>(entity)?.TryAttach(feedingHost,nutritionParasite);
        }
    }
}
