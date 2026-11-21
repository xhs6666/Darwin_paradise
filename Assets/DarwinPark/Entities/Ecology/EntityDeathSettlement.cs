using System;
using DarwinPark.Core;
using DarwinPark.Entities.Stats;
using UnityEngine;

// ★ 修复（防Bug回归）：可选组件允许正常缺失，使用即时TryGet，保留安装/销毁可见性并消除编辑器空查询分配。
namespace DarwinPark.Entities.Ecology
{
    public enum EntityLossCause { Unknown,Starvation,Drowning,Temperature,DrowningAndTemperature,Combat,Lifespan,SharedSettlement,Harvest,Manual }

    // ★ 新增：所有真正死亡统一结算一次；清场、读档、工匠整株转化不是死亡，不在OnDestroy里制造尸体。
    public sealed class EntityDeathSettlement:MonoBehaviour
    {
        private bool _settled;
        // ★ 新增：只在移除时发出归因，专项采样不必为每个实体逐帧跟踪生命属性。
        public static event Action<DarwinEntity,EntityLossCause> LossObserved;
        internal static void ObserveLoss(DarwinEntity victim,EntityLossCause cause)=>LossObserved?.Invoke(victim,cause);
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetObservers()=>LossObserved=null;

        public static ColonyResource Die(DarwinEntity victim,DarwinEntity attacker=null,EntityLossCause cause=EntityLossCause.Unknown)
        {
            if(victim==null||WorldAuthority.IsReplica)return null;
            var marker=victim.GetComponent<EntityDeathSettlement>()??victim.gameObject.AddComponent<EntityDeathSettlement>();
            if(marker._settled)return null;marker._settled=true;
            // ★ 适配：自然和战斗死亡在唯一结算入口计数，清场及读档不会进入此入口。
            PopulationMaintenance.RecordDeath();
            ObserveLoss(victim,cause==EntityLossCause.Unknown&&attacker!=null?EntityLossCause.Combat:cause);
            float remaining=ColonyResource.Biomass(victim);remaining-=NutritionTransfer.Digest(attacker,remaining);
            var member=attacker!=null?DarwinPark.Core.OptionalComponent.Read<AntColonyMember>(attacker):null;
            string group=AntColonyCombat.IsSoldier(member)?member.GroupId:"";
            ColonyResource corpse=null;if(remaining>0){corpse=ColonyResource.LeaveCorpse(victim,group);corpse.State.energy=remaining;}
            DarwinPark.Core.OptionalComponent.Read<NutritionParasite>(victim)?.Detach();DarwinPark.Core.OptionalComponent.Read<EntityManualControl>(victim)?.Release();
            victim.gameObject.SetActive(false);Destroy(victim.gameObject);return corpse;
        }
    }
}
