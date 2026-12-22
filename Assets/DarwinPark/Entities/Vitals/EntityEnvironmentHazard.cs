using UnityEngine;
using DarwinPark.Core;
using DarwinPark.Environment;
using DarwinPark.Genetics;
using DarwinPark.Entities.Stats;
using DarwinPark.Planet;

namespace DarwinPark.Entities.Vitals
{
    /// <summary>
    /// 温度与溺水环境伤害。
    /// ★ 新增：环境伤害从 EntityVitals 中独立出来，便于单独配置、调试和回滚。
    /// 所有阈值/伤害值来自 EnvironmentConfig（JSON），基因只提供“环境抵抗力”与耐寒/耐热方向。
    /// </summary>
    [RequireComponent(typeof(EntityStats), typeof(EntityGeneController))]
    public class EntityEnvironmentHazard : MonoBehaviour
    {
        private EntityStats _stats;
        private EntityGeneController _genes;
        private EntityWaterStamina _waterStamina;
        private Rigidbody _rb;
        private PlanetTerrainMeshBuilder _planetBuilder;
        private Collider _bodyCollider;
        private PlanetTerrainData _submersionTerrain;
        private Vector3 _submersionLocal;
        private bool _submerged;

        private EnvironmentConfig _config;
        private bool _loggedMissingConfig;

        public float CurrentTemperature { get; private set; }
        internal bool HasTemperatureReading {get;private set;}
        public float CurrentHumidity { get; private set; }
        public bool IsDrowning { get; private set; }
        public bool IsStranded { get; private set; }
        // ★ 适配：直接使用强类型能力快照判断纯水生与水下呼吸，消除高频字符串查表。
        private bool IsStrictlyAquatic() => _genes != null && _genes.Capabilities.IsStrictlyAquatic;
        // ★ 修复（防Bug回归）：AI 和手动行动共用实时水位判断，不能用上一帧的溺水伤害状态允许水中奔跑。
        public bool IsSubmerged
        {
            get
            {
                FindPlanetBuilder();
                if (_planetBuilder == null || _planetBuilder.Data == null) return false;
                // ★ 适配：相同局部坐标上的补步复用精确水位；传送、星球移动和地形替换立即采样。
                var local = _planetBuilder.transform.InverseTransformPoint(transform.position);
                var terrain = _planetBuilder.Data;
                if (!ReferenceEquals(terrain, _submersionTerrain) || !local.Equals(_submersionLocal))
                {
                    _submerged = _planetBuilder.IsSubmergedLocal(local);
                    _submersionTerrain = terrain;
                    _submersionLocal = local;
                }
                return _submerged;
            }
        }
        /// <summary>0~1，环境已经“压不住”的程度。</summary>
        public float StressLevel { get; private set; }

        private bool _isColdHazard;
        private bool _isHeatHazard;
        private float _lastTemperatureSeverity;
        private float _temperatureDamageScale;
        private float _lastDrowningSeverity;
        /// <summary>当前温度方向上的适应系数：1=完全适应，0.3=方向相反，0=没有适应基因。</summary>
        private float _adaptationFactor;
        private GenomeEvaluation _adaptationEvaluation;
        private string _coldAdaptedId,_heatAdaptedId;
        private bool _coldAdapted,_heatAdapted;
        private bool _hasClimateSample;
        private PlanetClimateSystem _cachedClimateSystem;
        private float _climateSampleTime,_cachedTemperature,_cachedHumidity;
        private Vector3 _climateSamplePos;

        private void Awake()
        {
            _stats = GetComponent<EntityStats>();
            _genes = GetComponent<EntityGeneController>();
            _bodyCollider = GetComponent<Collider>();
            _rb = GetComponent<Rigidbody>();
            _waterStamina = GetComponent<EntityWaterStamina>() ?? gameObject.AddComponent<EntityWaterStamina>();
        }

        private void Start()
        {
            FindPlanetBuilder();
        }

        private void OnEnable() => Simulation.EntityCoreTickBatch.Register(this);
        private void OnDisable() => Simulation.EntityCoreTickBatch.Unregister(this);

        // ★ 架构优化：由 EntityCoreTickBatch 集中驱动，消除 1000+ 实体的逐个 Update() 跨界调用与重复时钟查表。
        internal void TickFromBatch(float dt)
        {
            if (_stats == null) return;
            // ★ 适配：休眠时冻结个体感知，由近邻代表取样；活跃者仍逐帧检查自身环境。
            if (!Simulation.EntityWorkScheduler.Dormant(_genes)) AdvanceShared(dt);
        }
        public void CopySharedReadings(EntityEnvironmentHazard source)
        {
            HasTemperatureReading=source.HasTemperatureReading;
            CurrentTemperature=source.CurrentTemperature;CurrentHumidity=source.CurrentHumidity;IsDrowning=source.IsDrowning;StressLevel=source.StressLevel;
            _genes.ApplyEnvironmentPressure(source._genes.EnvironmentGeneSuppression,source._genes.EnvironmentMutationChance,source._genes.EnvironmentGeneId,source._genes.EnvironmentAdaptationTarget);
        }
        public void AdvanceShared(float dt)
        {
            // ★ 适配：只在主动性能采样期间计时，定位完整场景的实际消耗。
            using var performance=DarwinPark.Core.PerformanceTimings.Measure(DarwinPark.Core.PerformanceTimings.Area.Environment);
            if(dt<=0||_stats==null)return;
            if (_config == null && ServiceLocator.TryGet<EnvironmentSystem>(out var env))
                _config = env.Config;
            if (_config == null)
            {
                if (!_loggedMissingConfig)
                {
                    _loggedMissingConfig = true;
                    Log.Error(Log.Tag.Environment, $"{name} 找不到 EnvironmentConfig，环境伤害使用默认值");
                }
                _config = new EnvironmentConfig();
            }

            UpdateTemperature(dt);
            UpdateDrowning(dt);
            ApplySelectionPressure();

            if (_stats.TryGet("health", out float hp) && hp <= _config.deathHealthThreshold)
            {
                // ★ 优化：高密度（>120 实体）下跳过逐个体死亡日志字符串拼接与堆栈抓取，消除高频 GC 尖峰。
                if (EntityRegistry.All.Count <= 120)
                {
                    string exposure = IsDrowning
                        ? (_temperatureDamageScale > 0 ? "溺水、温度压力" : "溺水")
                        : (_temperatureDamageScale > 0 ? "温度压力" : "无当步环境暴露");
                    Log.Info(Log.Tag.Entity, $"{name} 在环境结算时死亡（{exposure}）");
                }
                // ★ 适配：环境死亡与战斗、饥饿共用尸体结算，不直接删除剩余营养。
                var cause=IsDrowning
                    ?(_temperatureDamageScale>0?Ecology.EntityLossCause.DrowningAndTemperature:Ecology.EntityLossCause.Drowning)
                    :(_temperatureDamageScale>0?Ecology.EntityLossCause.Temperature:Ecology.EntityLossCause.Unknown);
                Ecology.EntityDeathSettlement.Die(GetComponent<DarwinEntity>(),cause:cause);
            }
        }

        private void UpdateTemperature(float dt)
        {
            float temperature;
            float humidity;

            var climateSystem = PlanetClimateSystem.Instance;
            if (climateSystem != null)
            {
                // ★ 阶段 C（Hybrid DOD M3）：优先 O(1) 读取 Burst 预计算的球面温湿度缓存，消除高实体量下逐实体托管气候采样。
                var owner = _genes != null ? Simulation.ActiveSimulationBatch.Read<DarwinEntity>(_genes) : null;
                if (owner != null && CoreSim.PlanetBurstClimateCache.TryReadSample(owner.SimHandle, out temperature, out humidity))
                {
                    _cachedClimateSystem = climateSystem;
                    _hasClimateSample = true;
                    _cachedTemperature = temperature;
                    _cachedHumidity = humidity;
                }
                else
                {
                // ★ 适配：未发生显著位移（>2m）、气候系统未重建且在采样刷新周期内时复用温湿度，消除千实体每帧重复双线性气候查表。
                float interval = SimulationOptimization.Current.environmentSampleSeconds;
                float now = Time.unscaledTime;
                Vector3 pos = transform.position;
                if (_hasClimateSample && ReferenceEquals(_cachedClimateSystem, climateSystem) &&
                    interval > 0 && now - _climateSampleTime < interval &&
                    (pos - _climateSamplePos).sqrMagnitude <= 4f)
                {
                    temperature = _cachedTemperature;
                    humidity = _cachedHumidity;
                }
                else
                {
                    climateSystem.GetTemperatureHumidity(pos, out temperature, out humidity);
                    _cachedClimateSystem = climateSystem;
                    _hasClimateSample = true;
                    _climateSampleTime = now;
                    _climateSamplePos = pos;
                    _cachedTemperature = temperature;
                    _cachedHumidity = humidity;
                }
                }
            }
            else if (ServiceLocator.TryGet<EnvironmentSystem>(out var env))
            {
                // 气候系统未就绪时的最小回退，只使用全局温度。
                temperature = env.CurrentTemperature;
                humidity = env.CurrentHumidity;
            }
            else
            {
                HasTemperatureReading=false;
                _temperatureDamageScale = 0f;
                _lastTemperatureSeverity = 0f;
                _adaptationFactor = 0f;
                _isColdHazard = false;
                _isHeatHazard = false;
                return;
            }

            HasTemperatureReading=true;
            CurrentTemperature = temperature;
            CurrentHumidity = humidity;
            _isColdHazard = temperature < _config.coldThreshold;
            _isHeatHazard = temperature > _config.heatThreshold;
            _temperatureDamageScale = 0f;

            if (!_isColdHazard && !_isHeatHazard)
            {
                _lastTemperatureSeverity = 0f;
                _adaptationFactor = 0f;
                return;
            }

            float rawDeviation = _isColdHazard
                ? _config.coldThreshold - temperature
                : temperature - _config.heatThreshold;
            // ★ 升级：引入伯格曼法则（大体型耐寒但微怕酷热，小体型耐热但怕冷）与年龄段温度脆弱度（幼/老 1.25x）。
            float ownSize = _stats.TryGet("size", out float sVal) ? sVal : 1f;
            float deviation = EntityAgeSizeModifiers.BergmannEffectiveDeviation(rawDeviation, ownSize, _isColdHazard);
            float ageTempMult = _genes != null ? EntityAgeSizeModifiers.AgeTempDamageMultiplier(_genes.CurrentAge) : 1f;
            // ★ 新增：热冷失调热使宿主的极端温差伤害放大 1.8x。
            float diseaseTempMult = Ecology.EntityDiseaseHost.Read(this)?.HasThermoHypersensitivity == true ? 1.8f : 1f;
            float severity = Mathf.Clamp01(deviation / Mathf.Max(0.1f, _config.severityReferenceDelta)) * ageTempMult * diseaseTempMult;
            _lastTemperatureSeverity = severity;

            float resistance = GetEnvironmentResistance();
            float stateFactor = GetAdaptationStateFactor(_isColdHazard);
            // ★ 修复（防Bug回归）：方向匹配但抵抗不足时仍有适应缺口。
            _adaptationFactor = Mathf.Clamp01(resistance / 100f) * stateFactor;
            float mitigation = Mathf.Clamp01(resistance / 100f)
                * _config.maxEnvironmentResistance
                * stateFactor;
            float damageScale = severity * (1f - mitigation);
            _temperatureDamageScale = damageScale;

            if (damageScale <= 0f) return;

            // 环境压力同时消耗饱食度和生命值。用 Modify(..., false) 避免每帧闪红。
            // ★ 修复（防Bug回归）：慢性温差每天的额外代谢和失血一起随日长换算，轻微冷热不会吞掉整日光合收入。
            float exposureTime=damageScale*dt*Ecology.NaturalPopulationPace.ChronicStressScale;
            _stats.Modify("nutrient", -_config.temperatureNutrientDrainPerSecond * exposureTime * GameplayTuning.Current.baseMetabolismMultiplier, false);
            _stats.Modify("health", -_config.temperatureHealthDamagePerSecond * exposureTime, false);
        }

        // ✦ 新增：实时浸没深度也用于休眠分组和修复，避免岸边实体复制陆地代表的安全状态。
        public bool IsInWater => ImmersionDepth > (_config?.drowningDepthThreshold ?? 0.1f);
        public float ImmersionDepth
        {
            get
            {
                FindPlanetBuilder();
                if (_planetBuilder == null || _planetBuilder.Data == null) return 0;
                // ✦ 修复（Bug回归）：中心仍在水面之上的实体也可能已入水；取碰撞体靠近球心的实际表面。
                var coordinate = Geography;
                // ★ 适配：原规则在干地总是返回零；先判地理水体，普通陆地不再逐帧调用物理 ClosestPoint。
                if (!coordinate.IsWater) return 0f;
                float scale = _planetBuilder.transform.TransformVector(coordinate.Direction).magnitude;
                float depth = coordinate.Immersion * scale;
                if (_bodyCollider != null && _bodyCollider.enabled)
                {
                    var center = _planetBuilder.transform.position;
                    float bottomRadius = (_bodyCollider.ClosestPoint(center) - center).magnitude;
                    depth = coordinate.WaterRadius * scale - bottomRadius;
                }
                // 地表下方的水位不产生伤害，空中飞越海面也不会因下方是海洋而受伤。
                return Mathf.Min(depth, coordinate.WaterDepth * scale);
            }
        }

        private void UpdateDrowning(float dt)
        {
            // ★ 适配：直接读取强类型能力快照，无实体微生物不受水体溺水窒息伤害。
            if (_genes != null && _genes.Capabilities.IsMicrobe)
            {
                IsDrowning = false;
                _lastDrowningSeverity = 0f;
                return;
            }
            FindPlanetBuilder();
            if (_planetBuilder == null || _planetBuilder.Data == null)
            {
                IsDrowning = false;
                _lastDrowningSeverity = 0f;
                return;
            }

            float depth = ImmersionDepth;

            // ★ 新增：纯水生实体（具有水下呼吸且非两栖）滞留陆地时同样会离水缺氧扣血。
            bool stranded = IsStrictlyAquatic() && depth <= _config.drowningDepthThreshold;
            IsStranded = stranded;
            // ★ 新增：游泳与水下呼吸分别授权；冰期海冰陆桥上行走不判定为溺水窒息。
            // ★ 修复（v14 沿岸植物高频溺亡根因）：固着陆生植物允许河岸浅湿土壤耐受（深度阈值 0.35m），深水仍正常溺亡。
            float drownThreshold = (_genes != null && _genes.Capabilities.IsSessilePlant)
                ? Mathf.Max(_config.drowningDepthThreshold, 0.35f)
                : _config.drowningDepthThreshold;
            bool inWater = !stranded && depth > drownThreshold;
            bool onSeaIce = inWater && IceAgeSystem.IsSeaFrozenAt(transform.position);
            // ★ 新增：推进水中体力条；非水下呼吸的移动实体落水后先消耗水中体力，体力耗尽后无法游泳并进入溺水状态。
            float horizSpeed = _rb != null ? _rb.linearVelocity.magnitude : 0f;
            if (_waterStamina != null)
                _waterStamina.Advance(dt, inWater, onSeaIce, depth, horizSpeed);
            bool staminaProtects = _waterStamina != null && !_waterStamina.IsExempt && !_waterStamina.IsExhausted;
            IsDrowning = stranded || (inWater && !onSeaIce && _genes.Capabilities.WaterBreathing <= 0 && !staminaProtects);
            if (!IsDrowning)
            {
                _lastDrowningSeverity = 0f;
                return;
            }

            // ★ 修复（防Bug回归）：浅层浸没也有明确伤害，避免被自然修复掩盖，深水继续按深度增强；离水缺氧按稳定重度结算。
            float severity = stranded
                ? Mathf.Max(_config.minimumDrowningSeverity, 0.75f)
                : Mathf.Max(_config.minimumDrowningSeverity, Mathf.Clamp01(depth / Mathf.Max(0.1f, _config.drowningSeverityDepth)));
            _lastDrowningSeverity = severity;

            // ★ 新增：溺水/离水缺氧伤害。环境抵抗力不抵消溺水，避免耐热/耐寒基因意外获得水下呼吸。
            _stats.Modify("nutrient", -_config.drowningNutrientDrainPerSecond * severity * dt*GameplayTuning.Current.baseMetabolismMultiplier, false);
            _stats.Modify("health", -_config.drowningHealthDamagePerSecond * severity * dt, false);
        }

        /// <summary>
        /// ★ 修复（防Bug回归）：按有效抵抗能力与温度方向计算适应缺口，
        /// 不能仅凭存在耐寒/耐热状态就认定完全适应。环境压力抑制所有基因，
        /// 同时提高环境适应基因变异概率；溺水不定向产生耐寒/耐热突变。
        /// </summary>
        private void ApplySelectionPressure()
        {
            if (_genes == null || _config == null) return;

            // UI 仍显示最大压力（包括溺水），但基因压力只来自温度适应失败。
            StressLevel = Mathf.Max(_temperatureDamageScale, _lastDrowningSeverity);
            float suppression = 0f;
            float mutationChance = 0f;
            float targetValue = -1f;

            float temperatureStress = Mathf.Clamp01(_temperatureDamageScale);
            float adaptationGap = Mathf.Clamp01(1f - _adaptationFactor);
            bool hasTemperatureHazard = _isColdHazard || _isHeatHazard;

            if (hasTemperatureHazard
                && adaptationGap > 0.01f
                && temperatureStress > _config.environmentStressThreshold)
            {
                float t = Mathf.InverseLerp(
                    _config.environmentStressThreshold, 1f, temperatureStress);
                suppression = t * _config.maxGlobalGeneSuppression * adaptationGap;
                mutationChance = _config.adaptationMutationChance * adaptationGap;

                if (_isColdHazard) targetValue = ResolveAdaptationTarget(_config.coldAdaptedStateId, 20f);
                else targetValue = ResolveAdaptationTarget(_config.heatAdaptedStateId, 80f);
            }

            _genes.ApplyEnvironmentPressure(
                suppression, mutationChance,
                _config.environmentGeneId, targetValue);
        }

        private float ResolveAdaptationTarget(string stateId, float fallback)
        {
            var def = GeneDatabase.Get(_config.environmentGeneId);
            if (def != null)
            {
                foreach (var state in def.States)
                {
                    if (state.StateId == stateId) return state.Center;
                }
            }
            return fallback;
        }

        // ✦ 新增：供行为与伤害共享实时地理状态，不能只沿用上一帧的 IsDrowning。
        public PlanetCoordinate Geography
        {
            get
            {
                FindPlanetBuilder();
                if (Ecology.EntityGeography.TryRead(_genes, out var coordinate)) return coordinate;
                return _planetBuilder != null && _planetBuilder.Data != null ? PlanetCoordinate.At(_planetBuilder, transform.position) : default;
            }
        }

        private void FindPlanetBuilder()
        {
            if (_planetBuilder != null) return;
            _planetBuilder = Ecology.EcologyQueries.Planet;
        }

        private float GetEnvironmentResistance()
        {
            if (_genes == null) return 0f;
            return _genes.GetAttribute(_config.environmentResistanceAttribute);
        }

        /// <summary>
        /// 耐寒基因在寒冷环境发挥 100%，在炎热环境只剩配置比例；耐热基因反之。
        /// 没有适应基因时返回 0（没有可用的抵抗方向）。
        /// </summary>
        private float GetAdaptationStateFactor(bool isColdHazard)
        {
            var expression=_genes?.Evaluation;
            if(expression==null)return 0f;
            // ★ 适配：求值已按原始基因值解析状态；环境扣粮和扣血逐次照常结算，只有表达变化才重查适应方向。
            if(!ReferenceEquals(_adaptationEvaluation,expression)||
                _coldAdaptedId!=_config.coldAdaptedStateId||_heatAdaptedId!=_config.heatAdaptedStateId)
            {
                _adaptationEvaluation=expression;
                _coldAdaptedId=_config.coldAdaptedStateId;
                _heatAdaptedId=_config.heatAdaptedStateId;
                _coldAdapted=_heatAdapted=false;
                foreach(var gene in expression.Genes)
                {
                    if(gene.State==null)continue;
                    if(gene.State.StateId==_coldAdaptedId)_coldAdapted=true;
                    else if(gene.State.StateId==_heatAdaptedId)_heatAdapted=true;
                    if(_coldAdapted&&_heatAdapted)break;
                }
            }
            if(isColdHazard?_coldAdapted:_heatAdapted)return 1f;
            return (isColdHazard?_heatAdapted:_coldAdapted)?_config.mismatchedResistanceFactor:0f;
        }

        /// <summary>供基因面板显示当前环境压力，避免玩家只能看到温度却不知道是否受伤。</summary>
        public string GetStatusLine()
        {
            float suppression = _genes != null ? _genes.EnvironmentGeneSuppression : 0f;
            string pressure = suppression > 0.5f
                ? $" | <color=#FF6B6B>适应缺口 {suppression:F0}（所有基因受抑）</color>"
                : "";

            // ★ 修复（防Bug回归）：状态读取当前身体浸没，而非上次伤害结算；刚入水或暂停查看时也不能显示为舒适。
            // 此处只展示风险，不推进伤害，暂停仍停止生命与营养损耗。
            float depth = ImmersionDepth;
            var config = _config;
            if (config == null && ServiceLocator.TryGet<EnvironmentSystem>(out var environment)) config = environment.Config;
            if (config != null && IsStrictlyAquatic() && depth <= config.drowningDepthThreshold)
            {
                float severity = Mathf.Max(config.minimumDrowningSeverity, 0.75f);
                return $"<color=#FF6B6B>离水缺氧 ({severity * 100f:F0}%) | 温度 {CurrentTemperature:F1}°C</color>{pressure}";
            }
            if (config != null && depth > config.drowningDepthThreshold && (_genes == null || _genes.GetAttribute("waterBreathing") <= 0f))
            {
                float severity = Mathf.Max(config.minimumDrowningSeverity, Mathf.Clamp01(depth / Mathf.Max(0.1f, config.drowningSeverityDepth)));
                return $"<color=#FF6B6B>溺水 ({severity * 100f:F0}%) | 温度 {CurrentTemperature:F1}°C</color>{pressure}";
            }
            if (_isColdHazard)
                return $"<color=#6EC6FF>寒冷 ({_lastTemperatureSeverity * 100f:F0}%) | 温度 {CurrentTemperature:F1}°C</color>{pressure}";
            if (_isHeatHazard)
                return $"<color=#FF9A5C>酷热 ({_lastTemperatureSeverity * 100f:F0}%) | 温度 {CurrentTemperature:F1}°C</color>{pressure}";
            return $"舒适 | 温度 {CurrentTemperature:F1}°C | 湿度 {CurrentHumidity:F1}%";
        }
    }
}
