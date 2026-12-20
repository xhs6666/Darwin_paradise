using System.Collections.Generic;
using DarwinPark.Core;
using DarwinPark.Entities.Logic;
using DarwinPark.Entities.Stats;
using DarwinPark.Genetics;
using UnityEngine;

namespace DarwinPark.Entities.Ecology
{
    public enum DiseaseStage { None, Incubation, Symptomatic, Recovery }

    /// <summary>
    /// ★ 新增：完善后的疾病生命周期、近距接触传染与免疫抗体记忆系统。
    /// 挂接于宿主实体，与 EntityDiseaseHost 协同工作：
    /// 1) 4 阶段病程状态机（潜伏 → 发病 → 恢复 → 痊愈抗体记忆）；
    /// 2) 依托 EntityCoordinateGrid 的低开销近距飞沫/接触传染；
    /// 3) 与 gene_immune（先天免疫 / 适应性免疫 / 发热清除）联动，形成自然免疫博弈；
    /// 4) 病亡时统一归因至 EntityLossCause.Disease。
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class EntityDiseaseProgression : MonoBehaviour
    {
        private sealed class ActiveCase
        {
            public DiseaseEntityStateEntry Entry;
            public string StrainKey;
            public ulong AntigenHash;
            public DiseaseStage Stage;
            public float StageTimer;
            public float ClearanceProgress;
            public float SpreadTimer;
        }

        private const float DefaultIncubationSeconds = 20f;
        private const float DefaultSymptomaticDuration = 65f;
        private const float DefaultRecoverySeconds = 25f;
        private const float DefaultSpreadInterval = 6f;
        private const float DefaultContactRadius = 5.5f;

        private readonly List<ActiveCase> _cases = new();
        private readonly Dictionary<string, float> _antibodyUntil = new();
        private readonly List<EntityCoordinate> _neighbors = new();

        private DarwinEntity _entity;
        private EntityGeneController _genes;
        private EntityStats _stats;
        private EntityDiseaseHost _host;

        public bool HasSymptomaticCase
        {
            get
            {
                for (int i = 0; i < _cases.Count; i++)
                    if (_cases[i].Stage == DiseaseStage.Symptomatic) return true;
                return false;
            }
        }

        public DiseaseEntityStateEntry DominantContagiousDisease
        {
            get
            {
                DiseaseEntityStateEntry best = null;
                for (int i = 0; i < _cases.Count; i++)
                {
                    var c = _cases[i];
                    if (c.Stage == DiseaseStage.Symptomatic || c.Stage == DiseaseStage.Recovery)
                    {
                        if (best == null || c.Entry.healthMaxDrainPerSecond > best.healthMaxDrainPerSecond)
                            best = c.Entry;
                    }
                }
                return best;
            }
        }

        /// <summary>★ 新增（阶段 1.1）：当前最严重发病/恢复期病例的 64 位抗原哈希（供尸体/水源传播复用毒株指纹）。</summary>
        public ulong DominantAntigenHash
        {
            get
            {
                ulong hash = 0UL;
                float worst = -1f;
                for (int i = 0; i < _cases.Count; i++)
                {
                    var c = _cases[i];
                    if (c.Entry == null || c.AntigenHash == 0UL || c.Stage == DiseaseStage.None) continue;
                    float sev = c.Entry.healthMaxDrainPerSecond + (c.Stage == DiseaseStage.Symptomatic ? 100f : 0f);
                    if (sev > worst) { worst = sev; hash = c.AntigenHash; }
                }
                return hash;
            }
        }

        public DiseaseStage CurrentStage
        {
            get
            {
                DiseaseStage highest = DiseaseStage.None;
                for (int i = 0; i < _cases.Count; i++)
                {
                    var s = _cases[i].Stage;
                    if (s == DiseaseStage.Symptomatic) return DiseaseStage.Symptomatic;
                    if (s == DiseaseStage.Incubation && highest == DiseaseStage.None) highest = s;
                    else if (s == DiseaseStage.Recovery && highest != DiseaseStage.Symptomatic) highest = s;
                }
                return highest;
            }
        }

        public static EntityDiseaseProgression Ensure(DarwinEntity host)
        {
            if (host == null) return null;
            return OptionalComponent.Read<EntityDiseaseProgression>(host) ?? host.gameObject.AddComponent<EntityDiseaseProgression>();
        }

        private void Awake()
        {
            _entity = GetComponent<DarwinEntity>();
            _genes = GetComponent<EntityGeneController>();
            _stats = GetComponent<EntityStats>();
            _host = OptionalComponent.Read<EntityDiseaseHost>(this);
        }

        private void OnDisable()
        {
            _cases.Clear();
        }

        /// <summary>检查实体当前是否对指定病原株系具有有效抗体免疫。</summary>
        public bool HasImmunity(string strainKey)
        {
            if (string.IsNullOrEmpty(strainKey)) return false;
            float now = CurrentGameTime();
            return _antibodyUntil.TryGetValue(strainKey, out float expiry) && expiry > now;
        }

        /// <summary>尝试通过接触/飞沫/垂直途径感染宿主，受特异性抗体哈希与免疫基因抗性制约。</summary>
        public bool TryExpose(DiseaseEntityStateEntry entry, string strainKey, float baseInfectivity = 0.45f)
            => TryExpose(entry, strainKey, 0UL, baseInfectivity);

        public bool TryExpose(DiseaseEntityStateEntry entry, string strainKey, ulong antigenHash, float baseInfectivity = 0.45f)
        {
            if (entry == null || _genes == null || MicroorganismGeneLogic.IsMicroorganism(_genes)) return false;
            string key = string.IsNullOrEmpty(strainKey) ? entry.diseaseId : strainKey;

            // 已感染同种疾病或处于有效抗体保护期则拒绝重复感染
            for (int i = 0; i < _cases.Count; i++)
                if (_cases[i].StrainKey == key || _cases[i].Entry.diseaseId == entry.diseaseId) return false;
            if (HasImmunity(key)) return false;

            // ★ 新增：接入基于 64 位抗原哈希的三级特异性免疫拦截
            if (antigenHash != 0UL)
            {
                var bank = SpecificImmunityBank.Read(this);
                if (bank != null && bank.TryBlockInfection(antigenHash, out _)) return false;
            }

            float resistance = ResolveImmuneResistance();
            float finalChance = Mathf.Clamp01(baseInfectivity * (1f - resistance));
            if (Random.value > finalChance) return false;

            _cases.Add(new ActiveCase
            {
                Entry = entry,
                StrainKey = key,
                AntigenHash = antigenHash,
                Stage = DiseaseStage.Incubation,
                StageTimer = entry.diseaseId == "respiratory_plague" ? 12f : DefaultIncubationSeconds,
                ClearanceProgress = 0f,
                SpreadTimer = Random.Range(2f, DefaultSpreadInterval)
            });
            if (_host == null) _host = EntityDiseaseHost.Ensure(_entity);
            _host?.RefreshState();
            return true;
        }

        /// <summary>同步推进所有活跃传染病程（由 EntityDiseaseHost.Advance 统一驱动，避免增加额外 Update）。</summary>
        public void Advance(float dt)
        {
            if (_cases.Count == 0 || dt <= 0f || WorldAuthority.IsReplica) return;
            if (!EcologyQueries.Alive(_entity)) { _cases.Clear(); return; }

            float clearRate = ResolveImmuneClearRate(out bool feverActive);
            // ★ 升级：应用年龄段免疫倍率（幼年 0.75x / 成年 1.00x / 老年 0.70x），老弱群体对瘟疫更敏感。
            if (_genes != null) clearRate *= EntityAgeSizeModifiers.AgeImmunityMultiplier(_genes.CurrentAge);
            bool stateChanged = false;

            for (int i = _cases.Count - 1; i >= 0; i--)
            {
                var c = _cases[i];
                if (c.Stage == DiseaseStage.Incubation)
                {
                    c.StageTimer -= dt;
                    if (c.StageTimer <= 0f)
                    {
                        c.Stage = DiseaseStage.Symptomatic;
                        c.StageTimer = DefaultSymptomaticDuration;
                        stateChanged = true;
                    }
                }
                else if (c.Stage == DiseaseStage.Symptomatic)
                {
                    // 病理消耗（发热清除会额外消耗少量营养以加速清除病原）
                    ApplySymptoms(c.Entry, dt, feverActive);
                    if (!EcologyQueries.Alive(_entity)) return;

                    float specificBoost = 1f;
                    if (c.AntigenHash != 0UL)
                    {
                        var bank = SpecificImmunityBank.Read(this);
                        if (bank != null)
                        {
                            var lvl = bank.Evaluate(c.AntigenHash, out _);
                            if (lvl == ImmunityMatchLevel.Exact) specificBoost = 3.2f;
                            else if (lvl == ImmunityMatchLevel.CrossReactive) specificBoost = 1.8f;
                        }
                    }
                    c.ClearanceProgress += dt * clearRate * specificBoost;
                    if (c.ClearanceProgress >= DefaultSymptomaticDuration)
                    {
                        c.Stage = DiseaseStage.Recovery;
                        c.StageTimer = DefaultRecoverySeconds;
                        stateChanged = true;
                        continue;
                    }

                    // 近距接触/飞沫传播
                    c.SpreadTimer -= dt;
                    if (c.SpreadTimer <= 0f)
                    {
                        c.SpreadTimer = DefaultSpreadInterval;
                        TrySpreadNearby(c);
                    }
                }
                else if (c.Stage == DiseaseStage.Recovery)
                {
                    c.StageTimer -= dt;
                    if (c.StageTimer <= 0f)
                    {
                        GrantImmunity(c.StrainKey);
                        if (c.AntigenHash != 0UL)
                            SpecificImmunityBank.Ensure(_entity)?.RecordAntibody(c.AntigenHash);
                        _cases.RemoveAt(i);
                        stateChanged = true;
                    }
                }
            }

            if (stateChanged)
                _host?.RefreshState();
        }

        private void ApplySymptoms(DiseaseEntityStateEntry entry, float dt, bool feverActive)
        {
            if (_stats == null || entry == null) return;
            float dmg = entry.healthMaxDrainPerSecond > 0f ? entry.healthMaxDrainPerSecond * 0.45f : 0.25f;
            float nutDrain = feverActive ? 0.65f : 0.28f;
            // ★ 新增（阶段 1.3）：免疫耐受共生基因——无症状携带，按 symptomMitigation(45%~75%) 削减症状掉血与耗粮。
            if (_genes != null && EcologyQueries.Active(_genes, "gene_immune_tolerance") != null)
            {
                float keep = 1f - Mathf.Clamp(_genes.GetAttribute("symptomMitigation"), 0f, 0.9f);
                dmg *= keep;
                nutDrain *= keep;
            }
            _stats.Modify("nutrient", -nutDrain * dt, false);
            _stats.Modify("health", -dmg * dt, false);

            if (_stats.TryGet("health", out float hp) && hp <= 0f)
            {
                EntityDeathSettlement.Die(_entity, cause: EntityLossCause.Disease);
            }
        }

        private void TrySpreadNearby(ActiveCase c)
        {
            float radius = c.Entry.spreadRadius > 0.5f ? Mathf.Min(c.Entry.spreadRadius, 12f) : DefaultContactRadius;
            _neighbors.Clear();
            EntityCoordinateGrid.Query(_entity.transform.position, radius, _neighbors);
            int maxChecks = 6;
            for (int i = 0; i < _neighbors.Count && maxChecks > 0; i++)
            {
                var other = _neighbors[i].entity;
                if (other == null || other == _entity || !EcologyQueries.Alive(other)) continue;
                if (MicroorganismGeneLogic.IsMicroorganism(other.Genes)) continue;
                maxChecks--;
                Ensure(other)?.TryExpose(c.Entry, c.StrainKey, c.AntigenHash, c.Entry.diseaseId == "respiratory_plague" ? 0.52f : 0.32f);
            }
        }

        private void GrantImmunity(string strainKey)
        {
            if (string.IsNullOrEmpty(strainKey)) return;
            float days = 20f;
            if (_genes != null)
            {
                float mem = _genes.GetAttribute("antibodyMemoryDays");
                if (mem > 0f) days = mem;
                var immuneEval = EcologyQueries.Active(_genes, "gene_immune");
                if (immuneEval?.State?.StateId == "adaptive_immunity") days *= 1.45f;
            }
            float secondsPerDay = LifeCycleSettings.Load().secondsPerDay;
            _antibodyUntil[strainKey] = CurrentGameTime() + days * secondsPerDay;
        }

        private float ResolveImmuneResistance()
        {
            if (_genes == null) return 0f;
            float res = Mathf.Clamp(_genes.GetAttribute("immuneResistance"), 0f, 0.85f);
            var immuneEval = EcologyQueries.Active(_genes, "gene_immune");
            if (immuneEval?.State?.StateId == "innate_defense") res = Mathf.Min(0.9f, res + 0.12f);
            return res;
        }

        private float ResolveImmuneClearRate(out bool feverActive)
        {
            feverActive = false;
            if (_genes == null) return 0.55f;
            float rate = _genes.GetAttribute("immuneClearRate");
            if (rate <= 0f) rate = 0.55f;
            var immuneEval = EcologyQueries.Active(_genes, "gene_immune");
            if (immuneEval?.State?.StateId == "fever_response" && _stats != null && _stats.TryGet("nutrient", out float nut) && nut > 15f)
            {
                feverActive = true;
                rate *= 1.75f;
            }
            return rate;
        }

        private static float CurrentGameTime()
            => ServiceLocator.TryGet<SimulationClock>(out var clock) ? clock.GameTime : Time.time;
    }
}
