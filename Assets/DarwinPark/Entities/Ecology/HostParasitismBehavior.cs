using System.Collections.Generic;
using DarwinPark.Core;
using DarwinPark.Entities.Logic;
using DarwinPark.Entities.Stats;
using DarwinPark.Genetics;
using UnityEngine;

namespace DarwinPark.Entities.Ecology
{
    /// <summary>
    /// ★ 新增：宿主寄生行为组件，支持营养寄生（吸取饱食度/储粮繁殖）、血量寄生（扣除宿主血量上限快速多胎繁殖）与控制寄生（接管宿主状态并绑定疾病）。
    /// </summary>
    [DefaultExecutionOrder(-175)]
    public sealed class HostParasitismBehavior : MonoBehaviour
    {
        private readonly List<EntityCoordinate> _coordinates = new();
        private EntityGeneController _genes;
        private DarwinEntity _entity;
        private EntityStats _stats;
        private DarwinEntity _candidate;
        private EntityDiseaseHost _attachedHostState;
        private float _scanTimer;
        private float _idleSearchElapsed;
        private int _cachedProfileRevision = -1;
        private MicrobeTropismProfile _tropism;

        public DarwinEntity Host { get; private set; }
        public DiseaseEntityStateEntry ActiveDisease { get; private set; }
        public string ActiveStateId { get; private set; } = "";
        public string SpeciesId => _genes != null ? (_genes.EcologySourceId ?? _entity?.MaternalName ?? "") : "";
        public ulong AntigenHash { get { EnsureTropismProfile(); return _tropism.AntigenHash; } }
        public MicrobeTropismProfile Tropism { get { EnsureTropismProfile(); return _tropism; } }
        public bool IsUnderImmuneAttack { get; internal set; }

        public bool Active
        {
            get
            {
                if (_genes == null || _genes.Evaluation == null || _genes.IsIncubating) return false;
                if (!EcologyQueries.Alive(_entity)) return false;
                var doc = DiseaseEntityStateRegistry.Current;
                var gene = EcologyQueries.Active(_genes, doc.parasiteGeneId);
                return gene?.State != null;
            }
        }

        public bool IsHealthParasitism => Active && ActiveDisease?.parasiteStateId == "health_parasitism";
        public bool IsControlParasitism => Active && ActiveDisease?.parasiteStateId == "control_parasitism";

        private void Awake()
        {
            _genes = GetComponent<EntityGeneController>();
            _entity = GetComponent<DarwinEntity>();
            _stats = GetComponent<EntityStats>();
        }

        private void OnDisable() => Detach();

        private void Update()
        {
            if (WorldAuthority.IsReplica) return;
            float dt = ServiceLocator.TryGet<SimulationClock>(out var clock) ? clock.GameDeltaTime : Time.deltaTime;
            if (dt <= 0f) return;
            Advance(dt);
        }

        public void Advance(float dt)
        {
            RefreshActiveDisease();
            if (!Active || ActiveDisease == null)
            {
                Detach();
                return;
            }

            if (Host != null && !EcologyQueries.Alive(Host)) Detach();
            if (dt <= 0f) return;

            var settings = DiseaseEntityStateRegistry.Current.microorganismSettings;

            if (Host != null)
            {
                _idleSearchElapsed = 0f;
                ApplyParasiticEffect(dt);
                FollowHost();
                return;
            }

            IsUnderImmuneAttack = false;
            _idleSearchElapsed += dt;
            _scanTimer -= dt;
            if (_scanTimer <= 0f)
            {
                // ★ 优化：随机错峰扫描（0.6~1.0s），游离超过 15s 未找到合适宿主时自动退避至 2.0s，防止空转卡顿。
                float baseInterval = _idleSearchElapsed > 15f ? 2.0f : Mathf.Max(0.6f, settings.scanInterval);
                _scanTimer = baseInterval + UnityEngine.Random.Range(0f, 0.35f);
                _candidate = FindNearestHost(settings.searchRadius);
            }

            if (CanHost(_candidate))
            {
                float reach = settings.attachReach + (_candidate.GetComponent<Collider>()?.bounds.extents.magnitude ?? 0f);
                if (EcologyQueries.Distance(transform.position, _candidate.transform.position) <= reach)
                    TryAttach(_candidate);
            }
        }

        public bool Destination(out Vector3 point)
        {
            point = transform.position;
            if (!Active || Host != null || !CanHost(_candidate)) return false;
            point = _candidate.transform.position;
            return true;
        }

        public bool TryAttach(DarwinEntity host)
        {
            if (!Active || !CanHost(host)) return false;
            RefreshActiveDisease();
            if (ActiveDisease == null) return false;

            // ★ 新增：基于 64 位抗原哈希的特异性免疫拦截检定（精确命中 / 同表位家族交叉免疫 / 先天屏障）。
            EnsureTropismProfile();
            var bank = SpecificImmunityBank.Ensure(host);
            if (bank != null && bank.TryBlockInfection(_tropism.AntigenHash, out _))
            {
                _candidate = null;
                _scanTimer = 1.5f;
                return false;
            }

            Detach();
            Host = host;
            _attachedHostState = EntityDiseaseHost.Ensure(host);
            _attachedHostState?.Register(this);
            FollowHost();
            return true;
        }

        private void EnsureTropismProfile()
        {
            if (_genes == null || _genes.Genome == null) return;
            if (_cachedProfileRevision == _genes.LogicRevision && _tropism.IsValid) return;
            _cachedProfileRevision = _genes.LogicRevision;
            _tropism = AntigenHashUtility.ComputeMicrobeProfile(_genes.Genome, ActiveStateId);
        }

        public void Detach()
        {
            if (_attachedHostState != null)
            {
                _attachedHostState.Unregister(this);
                _attachedHostState = null;
            }
            if (Host != null)
            {
                Host = null;
                _candidate = null;
                _scanTimer = 0f;
            }
        }

        private void LateUpdate()
        {
            if (Host != null) FollowHost();
        }

        private void FollowHost()
        {
            if (Host == null) return;
            transform.position = Host.transform.position;
            EntityNeighborhood.ObservePosition(_genes);
        }

        private void RefreshActiveDisease()
        {
            var doc = DiseaseEntityStateRegistry.Current;
            var gene = EcologyQueries.Active(_genes, doc.parasiteGeneId);
            string stateId = gene?.State?.StateId ?? "";
            bool revChanged = _genes != null && _cachedProfileRevision != _genes.LogicRevision;
            if (!revChanged && stateId == ActiveStateId && (string.IsNullOrEmpty(stateId) || ActiveDisease != null)) return;

            ActiveStateId = stateId;
            EnsureTropismProfile();
            // ★ 新增：根据抗原哈希派生 7 大致病型（若哈希派生未注册则回退至主寄生分支）。
            var derived = !string.IsNullOrEmpty(_tropism.DerivedDiseaseId) ? doc.GetDisease(_tropism.DerivedDiseaseId) : null;
            ActiveDisease = derived ?? doc.ForParasiteState(stateId);
            _attachedHostState?.RefreshState();
        }

        private void ApplyParasiticEffect(float dt)
        {
            if (Host == null || ActiveDisease == null || _stats == null) return;
            var hostStats = Host.GetComponent<EntityStats>();
            if (hostStats == null) return;

            float tuning = GameplayTuning.Current.nutritionGainMultiplier;

            // ★ 适配：营养寄生扣除宿主饱食度，不足时继续消耗宿主储存营养以支持繁殖。
            if (ActiveDisease.parasiteStateId == "nutrient_parasitism")
            {
                float rate = Mathf.Max(0.1f, _genes.GetAttribute(ActiveDisease.drainAttribute));
                float want = Mathf.Min(rate * dt * tuning, NutritionTransfer.Room(_stats));
                if (want <= 0f) return;

                float drained = 0f;
                if (hostStats.TryGet("nutrient", out float food))
                {
                    float fromFood = Mathf.Min(want, Mathf.Max(0f, food - ActiveDisease.hostProtectedNutrient));
                    if (fromFood > 0f)
                    {
                        hostStats.Modify("nutrient", -fromFood, false);
                        drained += fromFood;
                        want -= fromFood;
                    }
                }

                if (want > 0f && ActiveDisease.drainFromStoredToo && hostStats.TryGet("storedNutrient", out float stored))
                {
                    float fromStored = Mathf.Min(want, Mathf.Max(0f, stored - ActiveDisease.hostProtectedStoredNutrient));
                    if (fromStored > 0f)
                    {
                        hostStats.Modify("storedNutrient", -fromStored, false);
                        drained += fromStored;
                    }
                }

                if (drained > 0f) _stats.Feed(drained);
                return;
            }

            // ★ 适配：血量寄生持续削减宿主血量上限并夹紧当前生命值，同时为自身提供高额繁育营养。
            if (ActiveDisease.parasiteStateId == "health_parasitism")
            {
                if (!hostStats.TryGetMaximum("health", out float currentMax)) return;
                float attrRate = !string.IsNullOrEmpty(ActiveDisease.drainAttribute) ? _genes.GetAttribute(ActiveDisease.drainAttribute) : 0f;
                float rate = Mathf.Max(ActiveDisease.healthMaxDrainPerSecond, attrRate);
                float drain = Mathf.Min(currentMax - ActiveDisease.minimumHostMaxHealth, Mathf.Max(0f, rate) * dt * tuning);
                if (drain <= 0f) return;

                float newMax = Mathf.Max(ActiveDisease.minimumHostMaxHealth, currentMax - drain);
                hostStats.SetMax("health", newMax);
                if (hostStats.TryGet("health", out float hp) && hp > newMax)
                    hostStats.Modify("health", -(hp - newMax), false);

                float nutrientGain = drain * Mathf.Max(0f, ActiveDisease.healthDrainGainRatio);
                if (nutrientGain > 0f) _stats.Feed(nutrientGain);

                if (newMax <= 0.01f)
                {
                    EntityDeathSettlement.Die(Host, _entity, EntityLossCause.Unknown);
                    Detach();
                }
                return;
            }

            // ★ 适配：控制寄生由宿主疾病组件推进状态与传播目标，并在无饱食压力时维持微弱基础生存能量。
            if (ActiveDisease.parasiteStateId == "control_parasitism")
            {
                _attachedHostState?.Advance(0f);
                if (_stats.TryGet("storedNutrient", out float stored) && stored < 20f)
                    _stats.Feed(0.4f * dt);
            }
        }

        private bool CanHost(DarwinEntity host)
        {
            if (host == null || host == _entity || !EcologyQueries.Alive(host)) return false;
            if (MicroorganismGeneLogic.IsMicroorganism(host.Genes)) return false;
            if (AntColonyWorker.IsCarried(host)) return false;
            if (OptionalComponent.Read<EggIncubation>(host)?.Incubating == true) return false;
            if (OptionalComponent.Read<NutritionParasite>(host)?.Active == true) return false;

            // ★ 新增：O(1) 位掩码宿主靶向判定，将微生物感染范围精准圈定在哈希映射的宿主基因与数值区间内。
            EnsureTropismProfile();
            if (_tropism.IsValid)
            {
                var bank = SpecificImmunityBank.Ensure(host);
                if (bank != null)
                {
                    ulong hostMask = bank.GetHostGeneMask(out float[] hostVals);
                    if (!AntigenHashUtility.MatchesTropism(in _tropism, hostMask, hostVals))
                    {
                        SpecificImmunityBank.RecordTropismReject();
                        return false;
                    }
                }
            }
            return true;
        }

        private DarwinEntity FindNearestHost(float radius)
        {
            if (radius <= 0f) return null;
            EntityCoordinateGrid.Query(transform.position, radius, _coordinates);
            DarwinEntity best = null;
            float bestSqr = radius * radius;
            // ★ 优化：每次扫描最多评估 16 个近邻候选，防止高密度区域退化为 O(N²)。
            int checkedCount = 0;
            for (int i = 0; i < _coordinates.Count && checkedCount < 16; i++)
            {
                var candidate = _coordinates[i].entity;
                if (candidate == null || candidate == _entity) continue;
                checkedCount++;
                if (!CanHost(candidate)) continue;
                float sqr = (_coordinates[i].position - transform.position).sqrMagnitude;
                if (sqr < bestSqr)
                {
                    bestSqr = sqr;
                    best = candidate;
                }
            }
            _coordinates.Clear();
            return best;
        }
    }
}
