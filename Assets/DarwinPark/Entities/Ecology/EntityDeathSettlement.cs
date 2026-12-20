using System;
using DarwinPark.Core;
using DarwinPark.Entities.Stats;
using UnityEngine;

// ★ 修复（防Bug回归）：可选组件允许正常缺失，使用即时TryGet，保留安装/销毁可见性并消除编辑器空查询分配。
namespace DarwinPark.Entities.Ecology
{
    // ★ 适配：追加 Disease 归因用于统计疾病致死。
    public enum EntityLossCause { Unknown,Starvation,Drowning,Temperature,DrowningAndTemperature,Combat,Lifespan,SharedSettlement,Harvest,Manual,Disease }

    // ★ 新增：所有真正死亡统一结算一次；清场、读档、工匠整株转化不是死亡，不在OnDestroy里制造尸体。
    public sealed class EntityDeathSettlement:MonoBehaviour
    {
        private bool _settled;
        private static readonly long[] LossCounts=new long[Enum.GetValues(typeof(EntityLossCause)).Length];
        private static long _consumerJuvenileDeaths;
        public static long ConsumerJuvenileDeathCount=>System.Threading.Interlocked.Read(ref _consumerJuvenileDeaths);
        public static long LossCount(EntityLossCause cause)=>System.Threading.Interlocked.Read(ref LossCounts[(int)cause]);
        public static string LossSummary()
            =>$"Starv={LossCount(EntityLossCause.Starvation)} Drown={LossCount(EntityLossCause.Drowning)} Temp={LossCount(EntityLossCause.Temperature)} DrownTemp={LossCount(EntityLossCause.DrowningAndTemperature)} Combat={LossCount(EntityLossCause.Combat)} Life={LossCount(EntityLossCause.Lifespan)} Disease={LossCount(EntityLossCause.Disease)} Shared={LossCount(EntityLossCause.SharedSettlement)} Unknown={LossCount(EntityLossCause.Unknown)}";
        // ★ 新增：只在移除时发出归因，专项采样不必为每个实体逐帧跟踪生命属性。
        public static event Action<DarwinEntity,EntityLossCause> LossObserved;
        internal static void ObserveLoss(DarwinEntity victim,EntityLossCause cause)=>LossObserved?.Invoke(victim,cause);
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetObservers(){LossObserved=null;Array.Clear(LossCounts,0,LossCounts.Length);_consumerJuvenileDeaths=0;}

        public static ColonyResource Die(DarwinEntity victim,DarwinEntity attacker=null,EntityLossCause cause=EntityLossCause.Unknown)
        {
            if(victim==null||WorldAuthority.IsReplica)return null;
            var marker=victim.GetComponent<EntityDeathSettlement>()??victim.gameObject.AddComponent<EntityDeathSettlement>();
            if(marker._settled)return null;marker._settled=true;
            // ★ 适配：自然和战斗死亡在唯一结算入口计数，清场及读档不会进入此入口。
            var resolvedCause=cause==EntityLossCause.Unknown&&attacker!=null?EntityLossCause.Combat:cause;
            System.Threading.Interlocked.Increment(ref LossCounts[(int)resolvedCause]);
            // ★ 新增：统计消费者幼体夭折数（含在孵卵期损毁），并同步 O(1) 亲子幼体计数表。
            if(victim.Genes!=null&&(victim.Genes.CurrentAge==AgeState.Infant||victim.Genes.IsIncubating))
            {
                AnimalMateSeeking.OnJuvenileRemoved(victim.ParentEntityHexId);
                if(EcologyRoles.Classify(victim.Genes)==EcologyRole.Consumer)
                    System.Threading.Interlocked.Increment(ref _consumerJuvenileDeaths);
            }
            PopulationMaintenance.RecordDeath();
            EcologyDemographicsTracker.RecordDeath(victim,resolvedCause);
            // ★ 新增：通知种群外交系统统计过往击杀数与战损率（达 20% 自动触发投降请求）。
            if(attacker!=null)PopulationDiplomacyManager.OnEntityKilled(victim,attacker);
            ObserveLoss(victim,resolvedCause);
            float remaining=ColonyResource.Biomass(victim);remaining-=NutritionTransfer.Digest(attacker,remaining);
            var member=attacker!=null?DarwinPark.Core.OptionalComponent.Read<AntColonyMember>(attacker):null;
            string group=AntColonyCombat.IsSoldier(member)?member.GroupId:"";
            ColonyResource corpse=null;if(remaining>0){corpse=ColonyResource.LeaveCorpse(victim,group);corpse.State.energy=remaining;DiseaseTransmissionSystem.OnInfectedEntityDied(victim,corpse);}
            DarwinPark.Core.OptionalComponent.Read<NutritionParasite>(victim)?.Detach();DarwinPark.Core.OptionalComponent.Read<EntityManualControl>(victim)?.Release();
            // ★ 修复：实体死亡销毁时同步清理 StationaryBodyRest 刚体接触缓存，防止长时运行积压数千条已销毁刚体键。
            StationaryBodyRest.Remove(victim.GetComponent<Rigidbody>());
            victim.gameObject.SetActive(false);Destroy(victim.gameObject);return corpse;
        }
    }
}
