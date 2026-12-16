using System;
using System.Collections.Generic;
using DarwinPark.Entities.Logic;
using DarwinPark.Entities.Stats;
using DarwinPark.Genetics;
using UnityEngine;
namespace DarwinPark.Entities
{
    [Serializable] public class StatSaveValue {public string id;public float value,max;}
    // ★ 适配：无配偶等待与本次孤雌孕育标记成对保存，重载不能重置等待或误标成无性繁殖。
    [Serializable] public class ReproductionSaveState {public string gene;public float gestation,cooldown,mateWait,maintenanceWait;public bool parthenogenetic;public Genome partner;public MultipleBirthState litter;}
    // ★ 新增：实体快照保留遗传实例、生命周期与孕育，而非读档时重新出生。
    [Serializable] public class EntitySaveState
    {
        public string name,maternalName,ecologySourceId,entityHexId,founderEntityHexId,founderTemplateName,parentEntityHexId;
        public int generation;
        public Vector3 position,scale;public Quaternion rotation;
        public Genome genome;public AgeState age;public float lifeProgress,mutationChance,energy;
        public float pendingSimulationTime;
        public int mutatedStages,stageChecks;public bool gestating,favorite,lineageNameSaved;
        public List<string> traits=new List<string>();public List<StatSaveValue> stats=new List<StatSaveValue>();
        public List<ReproductionSaveState> reproduction=new List<ReproductionSaveState>();
        public Ecology.EcologySaveState ecology;
        [NonSerialized] public SavedBodyComposition BodyComposition;
        public static EntitySaveState Capture(DarwinEntity entity)
        {
            var genes=entity.Genes;var state=new EntitySaveState{name=entity.DisplayName,maternalName=entity.MaternalName,lineageNameSaved=true,ecologySourceId=genes.EcologySourceId,entityHexId=entity.EnsureEntityHexId(),founderEntityHexId=entity.FounderEntityHexId,founderTemplateName=entity.FounderTemplateName,parentEntityHexId=entity.ParentEntityHexId,generation=entity.Generation,position=entity.transform.position,rotation=entity.transform.rotation,scale=entity.transform.localScale,
                genome=Genome.Snapshot(genes.Genome),age=genes.CurrentAge,lifeProgress=entity.GetComponent<EntityLifeCycle>()?.Progress??0,
                pendingSimulationTime=genes.PendingSimulationTime,mutationChance=genes.mutationChance,mutatedStages=genes.MutatedStageMask,stageChecks=genes.StageMutationChecks,gestating=genes.IsGestating,energy=entity.Energy,
                traits=new List<string>(entity.Traits),stats=entity.GetComponent<EntityStats>().CaptureValues()};
            // ★ 适配：孕育的配偶可能仍存活且继续变异，后台存档必须拥有该模拟边界的独立基因组。
            foreach(var gene in genes.Genome.Genes)
                if(genes.GetLogic(gene) is ReproductionGeneLogic reproduction)
                {
                    var entry=reproduction.CaptureState();entry.partner=Genome.Snapshot(entry.partner);state.reproduction.Add(entry);
                }
            state.ecology=Ecology.EcologySaveState.Capture(entity);
            return state;
        }
        public void Restore(DarwinEntity entity)
        {
            entity.transform.SetPositionAndRotation(position,rotation);entity.transform.localScale=scale;
            bool migrateName=!lineageNameSaved&&!DarwinPark.Core.WorldAuthority.IsReplica;
            entity.DisplayName=migrateName?EntityGeneController.RestoreLegacyName(name,ecology?.id):name;
            entity.MaternalName=maternalName;
            entity.ParentEntityHexId=parentEntityHexId;
            if(!string.IsNullOrEmpty(entityHexId)&&entityHexId.Length==8)entity.EntityHexId=entityHexId;else entity.EnsureEntityHexId();
            entity.AssignFounder(string.IsNullOrEmpty(founderEntityHexId)?entity.EntityHexId:founderEntityHexId,founderTemplateName,generation);
            // ★ 适配：先恢复个体名与母名，随后由成员资格覆盖种群后缀。
            if(migrateName&&entity.DisplayName!=name)entity.ApplyLineageName();
            var genes=entity.Genes;genes.EcologySourceId=ecologySourceId;genes.PendingSimulationTime=pendingSimulationTime;genes.mutationChance=mutationChance;genes.IsGestating=gestating;genes.RestoreStageState(age,mutatedStages,stageChecks);
            entity.GetComponent<EntityLifeCycle>().RestoreProgress(lifeProgress);
            entity.GetComponent<EntityStats>().RestoreValues(stats);genes.Recalculate();
            foreach(var entry in reproduction){var gene=genes.Genome.Find(entry.gene);if(genes.GetLogic(gene) is ReproductionGeneLogic logic)logic.RestoreState(entry);}
            foreach(var trait in traits)entity.EnableTrait(trait);entity.AddEnergy(energy-entity.Energy);
            // ★ 适配：旧存档没有 ecology 字段时保留原行为，新存档恢复本体后再解析宿主/命令引用。
            if(ecology!=null&&!ecology.IsEmpty)ecology.Restore(entity);
        }
    }
}
