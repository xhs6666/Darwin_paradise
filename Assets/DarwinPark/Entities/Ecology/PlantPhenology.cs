using DarwinPark.Genetics;
using DarwinPark.Entities.Logic;
using DarwinPark.Entities.Vitals;
using UnityEngine;

namespace DarwinPark.Entities.Ecology
{
    // ★ 新增：只为具备有效自养能力的固着植物保留状态；复用环境压力已有温度样本。
    public sealed class PlantPhenology
    {
        private readonly PlantPhenologyRules _rules;
        private EntityEnvironmentHazard _environment;
        private bool _dormant;
        private float _conditionSeconds, _defenseRemaining;

        private PlantPhenology(PlantPhenologyRules rules,EntityEnvironmentHazard environment)
        { _rules=rules; _environment=environment; }

        public int Mode => (_dormant?1:0)|(_defenseRemaining>0?2:0);
        public bool Dormant => _dormant;
        public float Production => _dormant?_rules.dormantProduction:1;
        public float Metabolism => (_dormant?_rules.dormantMetabolism:1)*(_defenseRemaining>0?_rules.defenseMetabolism:1);
        public string Label => _defenseRemaining>0?_rules.defenseLabel:_dormant?_rules.dormantLabel:_rules.growingLabel;

        internal static PlantPhenology Rebind(EntityGeneController genes,PlantPhenology previous)
        {
            var rules=Genetics.EntityStateRegistry.Current.plantPhenology;
            if(rules==null||genes.Evaluation==null||
                (genes.Evaluation.Attributes.TryGetValue(EcologyBalanceSettings.Current.movementAttribute,out float speed)&&speed>0)||
                GeneCapabilities.Active(genes,BiologySettings.Current.locomotionGene)!=null||
                GeneCapabilities.Active(genes,rules.sourceGene)?.State?.StateId!=rules.sourceState)
                return null;
            if(previous!=null&&ReferenceEquals(previous._rules,rules))
            {
                if(previous._environment==null)previous._environment=Core.OptionalComponent.Read<EntityEnvironmentHazard>(genes);
                return previous;
            }
            return new PlantPhenology(rules,Core.OptionalComponent.Read<EntityEnvironmentHazard>(genes));
        }

        internal void Advance(float elapsed)
        {
            _defenseRemaining=Mathf.Max(0,_defenseRemaining-elapsed);
            // ★ 修复（防Bug回归）：读档时环境还未发布首个样本，不能把已经保存的累计进度清零。
            if(_environment==null||!_environment.isActiveAndEnabled||!_environment.HasTemperatureReading)return;
            float temperature=_environment.CurrentTemperature;
            if(_dormant?temperature<_rules.resumeAbove:temperature>_rules.dormantBelow)
            { _conditionSeconds=0; return; }
            _conditionSeconds+=elapsed;
            if(_conditionSeconds>=(_dormant?_rules.warmSeconds:_rules.coldSeconds))
            { _dormant=!_dormant; _conditionSeconds=0; }
        }

        // ★ 适配：只有实际攻击触发防御，气候与饥饿扣血无此副作用。
        internal float DefenseOnAttack()
        {
            if(_rules.defenseSeconds<=0)return 0;
            _defenseRemaining=_rules.defenseSeconds;
            return _rules.defenseRating;
        }

        internal void Capture(EcologySaveState state)
        { state.plantDormant=_dormant; state.plantConditionSeconds=_conditionSeconds; state.plantDefenseRemaining=_defenseRemaining; }

        internal void Restore(EcologySaveState state)
        {
            _dormant=state.plantDormant;
            _conditionSeconds=Mathf.Min(state.plantConditionSeconds,_dormant?_rules.warmSeconds:_rules.coldSeconds);
            _defenseRemaining=Mathf.Min(state.plantDefenseRemaining,_rules.defenseSeconds);
        }
    }
}
