using System.Collections.Generic;
using DarwinPark.Core;
using DarwinPark.Genetics;
using UnityEngine;

namespace DarwinPark.Entities.Ecology
{
    /// <summary>
    /// ★ 新增：宿主疾病与寄生感染聚合组件。
    /// 根据当前附着微生物的寄生状态，为宿主绑定注册的疾病实体状态，并在控制寄生时接管种群状态与繁殖阻断。
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class EntityDiseaseHost : MonoBehaviour
    {
        private readonly List<HostParasitismBehavior> _infections = new();
        private readonly List<EntityCoordinate> _spreadCandidates = new();
        private DarwinEntity _entity;
        private EntityGeneController _genes;
        private EntityStateController _stateController;
        private DiseaseEntityStateEntry _dominantDisease;
        private float _moveMultiplier = 1f;
        private float _attackMultiplier = 1f;
        private float _spreadScanTimer;

        public bool IsDiseased => _dominantDisease != null;
        public bool IsControlParasitized => _dominantDisease?.replacesPopulationState == true;
        public bool BlocksReproduction => _dominantDisease?.blocksReproduction == true;
        public bool ReplacesPopulationState => IsControlParasitized;
        public string ActiveDiseaseId => _dominantDisease?.diseaseId ?? "";
        public string ActiveDiseaseName => _dominantDisease?.displayName ?? "";
        public string PopulationOverrideLabel => IsControlParasitized
            ? (!string.IsNullOrEmpty(_dominantDisease.populationStatusLabel) ? _dominantDisease.populationStatusLabel : "被寄生控制")
            : "";
        public float MoveMultiplier => _moveMultiplier;
        public float AttackMultiplier => _attackMultiplier;
        public bool HasVascularWilt => ActiveDiseaseId == "vascular_wilt";
        public bool HasThermoHypersensitivity => ActiveDiseaseId == "thermo_hypersensitivity";
        public bool HasRespiratoryPlague => ActiveDiseaseId == "respiratory_plague";
        public DarwinEntity SpreadTarget { get; private set; }
        private float _immunePulseTimer;
        // ★ 新增（阶段 1.1/1.3）：水源污染上报节流计时器 + 烈性排异冷却计时器。
        private float _waterReportTimer;
        private float _cytokineCooldown;

        /// <summary>★ 新增（阶段 1.1）：宿主当前主导病原的 64 位抗原哈希（优先附着微生物，其次病程状态机主导病例）。</summary>
        public ulong PrimaryAntigenHash
        {
            get
            {
                for (int i = 0; i < _infections.Count; i++)
                {
                    var p = _infections[i];
                    if (p != null && p.isActiveAndEnabled && p.AntigenHash != 0UL) return p.AntigenHash;
                }
                var prog = OptionalComponent.Read<EntityDiseaseProgression>(this);
                return prog != null ? prog.DominantAntigenHash : 0UL;
            }
        }
        public int InfectionCount
        {
            get
            {
                Prune();
                return _infections.Count;
            }
        }

        public static EntityDiseaseHost Ensure(DarwinEntity host)
        {
            if (host == null) return null;
            return OptionalComponent.Read<EntityDiseaseHost>(host) ?? host.gameObject.AddComponent<EntityDiseaseHost>();
        }

        public static EntityDiseaseHost Read(Component source) => OptionalComponent.Read<EntityDiseaseHost>(source);

        private void Awake()
        {
            _entity = GetComponent<DarwinEntity>();
            _genes = GetComponent<EntityGeneController>();
            _stateController = OptionalComponent.Read<EntityStateController>(this);
        }

        private void OnDisable()
        {
            _infections.Clear();
            _dominantDisease = null;
            _moveMultiplier = 1f;
            _attackMultiplier = 1f;
            SpreadTarget = null;
            ApplyExternalState(null);
        }

        public void Register(HostParasitismBehavior parasite)
        {
            if (parasite == null || _infections.Contains(parasite)) return;
            _infections.Add(parasite);
            // ★ 适配：寄生附着同时触发疾病病程状态机，允许宿主进入潜伏/发病/近距传染/特异性抗体闭环。
            if (parasite.ActiveDisease != null && !parasite.ActiveDisease.replacesPopulationState)
                EntityDiseaseProgression.Ensure(_entity)?.TryExpose(parasite.ActiveDisease, parasite.SpeciesId, parasite.AntigenHash, 1f);
            RefreshState();
        }

        public void Unregister(HostParasitismBehavior parasite)
        {
            if (parasite == null) return;
            if (_infections.Remove(parasite)) RefreshState();
        }

        public bool HasParasiteFromSpecies(string sourceId)
        {
            Prune();
            for (int i = 0; i < _infections.Count; i++)
            {
                var p = _infections[i];
                if (string.IsNullOrEmpty(sourceId) || p.SpeciesId == sourceId) return true;
            }
            return false;
        }

        private void Update()
        {
            if (WorldAuthority.IsReplica) return;
            float dt = ServiceLocator.TryGet<SimulationClock>(out var clock) ? clock.GameDeltaTime : Time.deltaTime;
            if (dt <= 0f) return;
            Advance(dt);
        }

        public void Advance(float dt)
        {
            var prog = OptionalComponent.Read<EntityDiseaseProgression>(this);
            // ★ 优化：无活跃寄生与无传染病程的健康实体直接跳过每帧 RefreshState，零闲置开销。
            if (_infections.Count == 0 && _dominantDisease == null && (prog == null || prog.CurrentStage == DiseaseStage.None))
            {
                SpreadTarget = null;
                return;
            }
            prog?.Advance(dt);
            if (_infections.Count > 0 && dt > 0f)
                AdvanceImmuneClearance(dt);
            RefreshState();
            ReportWaterContamination(dt);
            if (!IsControlParasitized || dt <= 0f)
            {
                SpreadTarget = null;
                return;
            }

            _spreadScanTimer -= dt;
            if (_spreadScanTimer <= 0f || !IsValidSpreadTarget(SpreadTarget))
            {
                _spreadScanTimer = 0.45f;
                SpreadTarget = FindSpreadTarget(_dominantDisease.spreadRadius);
            }
        }

        public void RefreshState()
        {
            Prune();
            DiseaseEntityStateEntry best = null;
            int bestRank = 0;
            float moveMult = 1f;
            float atkMult = 1f;

            for (int i = 0; i < _infections.Count; i++)
            {
                var disease = _infections[i].ActiveDisease;
                if (disease == null) continue;
                moveMult = Mathf.Min(moveMult, Mathf.Clamp(disease.moveSpeedMultiplier, 0.2f, 2f));
                if (disease.moveSpeedMultiplier > 1f && disease.replacesPopulationState)
                    moveMult = Mathf.Max(moveMult, disease.moveSpeedMultiplier);
                atkMult = Mathf.Min(atkMult, Mathf.Clamp(disease.attackMultiplier, 0.2f, 2f));

                int rank = disease.replacesPopulationState ? 3 : (disease.healthMaxDrainPerSecond > 0f ? 2 : 1);
                if (rank > bestRank)
                {
                    bestRank = rank;
                    best = disease;
                }
            }

            // ★ 适配：无附着寄生体时，仍保留近距传染病程状态机中的发病/恢复期疾病效果。
            var progDisease = OptionalComponent.Read<EntityDiseaseProgression>(this)?.DominantContagiousDisease;
            if (progDisease != null)
            {
                moveMult = Mathf.Min(moveMult, Mathf.Clamp(progDisease.moveSpeedMultiplier, 0.2f, 2f));
                atkMult = Mathf.Min(atkMult, Mathf.Clamp(progDisease.attackMultiplier, 0.2f, 2f));
                int progRank = progDisease.healthMaxDrainPerSecond > 0f ? 2 : 1;
                if (progRank > bestRank)
                {
                    bestRank = progRank;
                    best = progDisease;
                }
            }

            bool controlChanged = (best?.replacesPopulationState == true) != IsControlParasitized;
            _dominantDisease = best;
            _moveMultiplier = best != null ? moveMult : 1f;
            _attackMultiplier = best != null ? atkMult : 1f;

            ApplyExternalState(best?.entityStateId);

            if (controlChanged && _genes != null)
            {
                OptionalComponent.Read<PopulationBehavior>(_genes)?.RefreshGroupIndex();
            }
        }

        private void ApplyExternalState(string stateId)
        {
            if (_stateController == null)
            {
                _stateController = OptionalComponent.Read<EntityStateController>(this);
                if (_stateController == null && !string.IsNullOrEmpty(stateId) && gameObject.activeInHierarchy)
                    _stateController = gameObject.AddComponent<EntityStateController>();
            }
            if (_stateController == null) return;

            if (string.IsNullOrEmpty(stateId)) _stateController.ClearExternalDiseaseState();
            else _stateController.SetExternalDiseaseState(stateId);
        }

        /// <summary>★ 新增（阶段 1.1）：患病个体浸水时每 3 游戏秒向流域污染系统上报一次（零 GC，节流）。</summary>
        private void ReportWaterContamination(float dt)
        {
            if (_dominantDisease == null || IsControlParasitized) return;
            _waterReportTimer -= dt;
            if (_waterReportTimer > 0f) return;
            _waterReportTimer = 3f;
            var haz = OptionalComponent.Read<Vitals.EntityEnvironmentHazard>(this);
            if (haz == null || !haz.IsSubmerged) return;
            DiseaseTransmissionSystem.ReportWaterExposure(transform.position, ActiveDiseaseId, PrimaryAntigenHash);
        }

        /// <summary>★ 新增：宿主免疫系统对附着微生物的持续特异性清除（1 秒脉冲，零 GC，杀灭后写入 64 位抗原抗体记忆）。</summary>
        private void AdvanceImmuneClearance(float dt)
        {
            _immunePulseTimer += dt;
            if (_immunePulseTimer < 1.0f) return;
            float step = _immunePulseTimer;
            _immunePulseTimer = 0f;

            if (_genes == null || _entity == null) return;
            var immuneEval = EcologyQueries.Active(_genes, "gene_immune");
            var bank = SpecificImmunityBank.Read(this);
            if (immuneEval == null && (bank == null || !bank.HasAnyActiveAntibody())) return;

            // ★ 新增（阶段 1.3）：免疫耐受共生——不主动杀灭附着微生物，宿主成为无症状携带者。
            if (EcologyQueries.Active(_genes, "gene_immune_tolerance") != null)
            {
                for (int i = 0; i < _infections.Count; i++)
                    if (_infections[i] != null) _infections[i].IsUnderImmuneAttack = false;
                return;
            }

            var hostStats = GetComponent<Stats.EntityStats>();
            // ★ 新增（阶段 1.3）：烈性排异反应——冷却 10s，触发时对附着微生物 3.0× 爆发伤害，代价为自损当前生命 12%。
            _cytokineCooldown -= step;
            float burstMult = 1f;
            if (_cytokineCooldown <= 0f && _infections.Count > 0 && EcologyQueries.Active(_genes, "gene_cytokine_burst") != null)
            {
                _cytokineCooldown = 10f;
                burstMult = Mathf.Clamp(_genes.GetAttribute("cytokineBurstPower"), 2.4f, 3.6f);
                if (hostStats != null && hostStats.TryGet("health", out float selfHp) && selfHp > 1f)
                    hostStats.Modify("health", -selfHp * 0.12f, false);
            }
            float hungerMult = (hostStats != null && hostStats.TryGet("nutrient", out float nut) && nut < 3.0f) ? 0.35f : 1.0f;
            // ★ 新增（Phase C 植化免疫素门控）：长期缺乏草本植化素时，免疫清除速率衰减 30%。
            if (hostStats != null && hostStats.HasNutrientDeficit(Genetics.NutrientGateFlags.LowPhyto)) hungerMult *= 0.70f;
            float ageMult = EntityAgeSizeModifiers.AgeImmunityMultiplier(_genes.CurrentAge);
            float baseClear = Mathf.Max(0.45f, _genes.GetAttribute("immuneClearRate"));
            string immuneState = immuneEval?.State?.StateId ?? "";
            float stateMult = immuneState switch
            {
                "fever_response" => 2.2f,
                "adaptive_immunity" => 1.8f,
                "innate_defense" => 0.85f,
                _ => 0.70f
            };

            // 发热清除额外消耗宿主少量营养
            if (immuneState == "fever_response" && hostStats != null)
                hostStats.Modify("nutrient", -0.65f * step, false);

            for (int i = _infections.Count - 1; i >= 0; i--)
            {
                var p = _infections[i];
                if (p == null || !p.isActiveAndEnabled) continue;
                ulong hash = p.AntigenHash;
                float matchBoost = 1.0f;
                if (bank != null && hash != 0UL)
                {
                    var lvl = bank.Evaluate(hash, out _);
                    if (lvl == ImmunityMatchLevel.Exact) matchBoost = 3.2f;
                    else if (lvl == ImmunityMatchLevel.CrossReactive) matchBoost = 1.8f;
                }

                float dmg = baseClear * stateMult * matchBoost * ageMult * hungerMult * burstMult * 3.5f * step;
                if (dmg <= 0f) continue;

                p.IsUnderImmuneAttack = true;
                var pStats = p.GetComponent<Stats.EntityStats>();
                if (pStats == null) continue;
                pStats.Modify("health", -dmg, false);
                if (pStats.TryGet("health", out float pHp) && pHp <= 0f)
                {
                    SpecificImmunityBank.RecordImmuneKill();
                    SpecificImmunityBank.Ensure(_entity)?.RecordAntibody(hash);
                    var microEntity = p.GetComponent<DarwinEntity>();
                    p.Detach();
                    if (microEntity != null)
                        EntityDeathSettlement.Die(microEntity, _entity, EntityLossCause.Combat);
                }
            }
        }

        private void Prune()
        {
            for (int i = _infections.Count - 1; i >= 0; i--)
            {
                var p = _infections[i];
                if (p == null || !p.isActiveAndEnabled || p.Host != _entity || !p.Active)
                    _infections.RemoveAt(i);
            }
        }

        private bool IsValidSpreadTarget(DarwinEntity target)
        {
            if (target == null || target == _entity || !EcologyQueries.Alive(target)) return false;
            if (Logic.MicroorganismGeneLogic.IsMicroorganism(target.Genes)) return false;
            var hostComp = OptionalComponent.Read<EntityDiseaseHost>(target);
            if (hostComp != null && hostComp.IsControlParasitized) return false;
            return true;
        }

        private DarwinEntity FindSpreadTarget(float radius)
        {
            if (radius <= 0f || _entity == null) return null;
            EntityCoordinateGrid.Query(transform.position, radius, _spreadCandidates);
            DarwinEntity best = null;
            float bestDist = float.MaxValue;
            for (int i = 0; i < _spreadCandidates.Count; i++)
            {
                var candidate = _spreadCandidates[i].entity;
                if (!IsValidSpreadTarget(candidate)) continue;
                float sqr = (_spreadCandidates[i].position - transform.position).sqrMagnitude;
                if (sqr < bestDist)
                {
                    bestDist = sqr;
                    best = candidate;
                }
            }
            _spreadCandidates.Clear();
            return best;
        }
    }
}
