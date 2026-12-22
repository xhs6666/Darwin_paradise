using UnityEngine;
using DarwinPark.Core;
using DarwinPark.Entities.Stats;
using DarwinPark.Planet;

// ★ 修复（防Bug回归）：普通CPU层级确认空组件诊断字符串仍在生命/基因等高频入口分配；正常缺失改TryGet即时读取。
namespace DarwinPark.Entities.Vitals
{
    public class EntityVitals : MonoBehaviour
    {
        private EntityStats _stats;
        private EntityGeneController _genes;
        private EntityEnvironmentHazard _environment;
        private int _repairRevision = -1;
        private float _repairEfficiency, _repairCapability;

        [Header("代谢设置")]
        public float baseMetabolism = 1.0f;
        // ★ 修复（防Bug回归）：原移动消耗每秒约为一口猎食收益的数倍，改为可持续的运动代谢。
        public float moveMetabolism = 0.06f;

        private void Awake()
        {
            _stats = GetComponent<EntityStats>();
            _genes = GetComponent<EntityGeneController>();
        }

        private void OnEnable() => Simulation.EntityCoreTickBatch.Register(this);
        private void OnDisable() => Simulation.EntityCoreTickBatch.Unregister(this);

        // ★ 架构优化：由 EntityCoreTickBatch 集中驱动，消除 1000+ 实体的逐个 Update() 托管跨界调用与重复时钟查询。
        internal void TickFromBatch(float dt)
        {
            // ★ 适配：静止合并组由代表结算，不能同帧再扣一次个体代谢。
            if (Simulation.EntityWorkScheduler.Dormant(_genes)) return;
            AdvanceShared(dt);
        }

        // ★ 新增（阶段 4.1 + Phase B Burst SIMD）：采集线性代谢与 4 维特殊营养输入。
        internal bool TryGatherLinearInput(out float rate, out float nutrient, out Vector4 special)
        {
            rate = 0f;
            nutrient = 0f;
            special = default;
            if (_genes == null || _stats == null || Simulation.EntityWorkScheduler.Dormant(_genes) || IsIncubating())
                return false;
            if (_stats.CapacityRemaining("health") > 0f || !_stats.TryGet("nutrient", out nutrient) || nutrient <= 4f)
                return false;
            rate = Ecology.EcologyEnergyBudget.Consumption(_genes, baseMetabolism, moveMetabolism);
            special = _stats.SpecialNutrients;
            return true;
        }

        internal void CommitFastLinearMetabolism(float consumed, Vector4 updatedSpecial, byte gateMask)
        {
            if (gameObject.activeInHierarchy && _stats != null)
            {
                _stats.TryAdvanceLinearMetabolism(consumed, false);
                _stats.CommitSpecialNutrients(updatedSpecial, gateMask);
            }
        }

        // ★ 适配：同一次生命结算内物理姿态不变，移动代谢只取样一次。饱食、修复和伤害仍按原小步结算。
        public void AdvanceShared(float dt)
        {
            int steps=SimulationSubsteps.Count(dt);
            if(steps==0)return;
            if(IsIncubating()){AdvanceIncubating();return;}
            using var performance=PerformanceTimings.Measure(PerformanceTimings.Area.Vitals);
            float rate=Ecology.EcologyEnergyBudget.Consumption(_genes,baseMetabolism,moveMetabolism);
            // ★ 适配：1 倍速通常只有一个子步。稳定生命状态可直接扣粮，省去每个活体的修复和仓储重复读取。
            if(gameObject.activeInHierarchy&&_stats.TryAdvanceLinearMetabolism(rate*dt,steps>1)){_stats.DecaySpecialNutrients(dt);return;}
            for(int i=0;i<steps&&gameObject.activeInHierarchy;i++)
                ApplyVitalsStep(SimulationSubsteps.Slice(dt,i,steps),rate);
        }

        // ★ 适配：只有进入修复分支才解析环境组件，失败时允许后续安装。
        private EntityEnvironmentHazard ReadEnvironment()
        {
            if(_environment==null)_environment=OptionalComponent.Read<EntityEnvironmentHazard>(this);
            return _environment;
        }

        private bool IsIncubating()=>_genes!=null&&_genes.IsIncubating;
        private void AdvanceIncubating()
        {
            if(_stats.TryGet("health",out float health)&&health<=0)
                Ecology.EntityDeathSettlement.Die(GetComponent<DarwinEntity>());
        }

        private void AdvanceVitals(float dt)
        {
            if(IsIncubating()){AdvanceIncubating();return;}
            ApplyVitalsStep(dt,Ecology.EcologyEnergyBudget.Consumption(_genes,baseMetabolism,moveMetabolism));
        }

        private void ApplyVitalsStep(float dt,float consumptionRate)
        {
            // 1. 营养吸收与消耗
            // ★ 修复（防Bug回归）：营养基因已结算生产，此处重复凭空产粮会掩盖生态收支；这里只计算消耗。
            float consumed = consumptionRate*dt;
            _stats.Modify("nutrient", -consumed);

            // 核心机制 2：饱食度低于 4 时，自动从仓库提取
            if (_stats.TryGet("nutrient", out var hunger) && _stats.TryGet("storedNutrient", out var stored))
            {
                if (hunger < 4f && stored > 0f)
                {
                    // 从仓库提取 10 点填满上限为 10 的饱食度
                    float transfer = Mathf.Min(10f * dt, stored);
                    _stats.Modify("storedNutrient", -transfer);
                    _stats.Modify("nutrient", transfer);
                }
            }

            // 修复逻辑
            // ★ 修复（防Bug回归）：满血或无口粮时不能修复，无须为每个健康个体重复查询两项基因属性。
            if (_stats.TryGet("health", out var hp) && hp<100f && _stats.TryGet("nutrient", out var nut2) && nut2>5f)
            {
                if(_repairRevision!=_genes.LogicRevision)
                {
                    _repairRevision=_genes.LogicRevision;
                    _repairEfficiency=_genes.GetAttribute("repairEfficiency");
                    _repairCapability=_genes.GetAttribute("repairCapability");
                }
                // ★ 修复（防Bug回归）：缺氧溺水期间暂停自然修复，避免持续伤害被同帧修复抵消成“不掉血”。
                if (hp < 100f && hp > _repairCapability && nut2 > 5f && _repairEfficiency > 0f &&
                    ReadEnvironment()?.IsInWater != true)
                {
                    float hpToRepair = _repairEfficiency * dt;
                    _stats.Modify("health", hpToRepair);
                    // ★ 适配：修复和饥饿数值与行动代谢一起由全局配置管理。
                    _stats.Modify("nutrient", -hpToRepair * GameplayTuning.Current.repairFoodPerHealth);
                }
            }

            // ★ 修复（防Bug回归）：旧版用 heightScale * seaLevelRatio 估算水位，
            // 与真实海平面 Data.SeaLevel 不一致，导致陆地低地被误判为水下。
            // 溺水与温度伤害已迁移到 EntityEnvironmentHazard，由 EnvironmentConfig 数据驱动。

            bool starving=_stats.TryGet("nutrient",out var finalNutrient)&&finalNutrient<=0f;
            if (starving)
            {
                // ★ 修复（防Bug回归）：断粮是持续失血，逐帧重启受击协程会放大大群同时断粮的负载。
                _stats.Modify("health", -GameplayTuning.Current.starvationDamagePerSecond * dt * Ecology.NaturalPopulationPace.ChronicStressScale, false);
            }

            if (_stats.TryGet("health", out var finalHp) && finalHp <= 0f)
                Ecology.EntityDeathSettlement.Die(GetComponent<DarwinEntity>(),cause:starving?Ecology.EntityLossCause.Starvation:Ecology.EntityLossCause.Unknown);
        }
    }
}
