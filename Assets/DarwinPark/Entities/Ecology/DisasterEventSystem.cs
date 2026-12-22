using System;
using System.Collections.Generic;
using DarwinPark.Core;
using DarwinPark.Entities.Stats;
using DarwinPark.Genetics;
using DarwinPark.Planet;
using UnityEngine;

namespace DarwinPark.Entities.Ecology
{
    public enum DisasterEventTriggerKind
    {
        SpecificYear = 0,   // 特殊年份出现某类灾害
        PeriodicRandom = 1, // 每隔 N 年随机灾害
        GeneEmergence = 2,  // 某些基因出现触发灾害
        GeneRatio = 3,      // 某个基因占比达到/降至阈值触发灾害
        EntityCount = 4     // 实体数量达到/降低至某个数量触发灾害
    }

    [Serializable]
    public sealed class DisasterEventRule
    {
        public string id;
        public string name;
        public bool enabled = true;
        public DisasterEventTriggerKind triggerKind;
        public DisasterEventKind disasterKind = DisasterEventKind.Random;

        // 触发条件参数
        public int targetYear = 1;
        public int intervalYears = 3;
        public string targetGeneId = "";
        public bool compareAtMost; // false = >= (达到/超过), true = <= (降低至)
        public float threshold = 50f;
        public bool repeatable;
        public float cooldownYears = 1f;

        // 灾害强度与范围参数
        public float durationDays = 7f;
        public float areaPercent = 0.75f;
        public float temperatureDelta = 28f;
        public bool globalTemperature = true;

        // 运行态（随存档持久化）
        public bool hasFired;
        public int fireCount;
        public float lastTriggeredGameTime = -9999f;
        public int lastTriggeredYear = -1;

        public string Summary()
        {
            string geneName = string.IsNullOrEmpty(targetGeneId) ? "任意基因" : (GeneDatabase.Get(targetGeneId)?.DisplayName ?? targetGeneId);
            string cmp = compareAtMost ? "≤" : "≥";
            string cond = triggerKind switch
            {
                DisasterEventTriggerKind.SpecificYear => $"第 {targetYear} 年",
                DisasterEventTriggerKind.PeriodicRandom => $"每 {Mathf.Max(1, intervalYears)} 年",
                DisasterEventTriggerKind.GeneEmergence => $"基因「{geneName}」出现",
                DisasterEventTriggerKind.GeneRatio => $"基因「{geneName}」占比 {cmp} {threshold:0.#}%",
                DisasterEventTriggerKind.EntityCount => $"实体数量 {cmp} {Mathf.RoundToInt(threshold)}",
                _ => "自定义条件"
            };
            return $"{cond} → {CatastrophicDisasters.EventKindLabel(disasterKind)}";
        }
    }

    [Serializable]
    public sealed class DisasterEventLogEntry
    {
        public float gameTime;
        public string ruleSummary;
        public string disasterLabel;
        public int affectedEntities;
    }

    [Serializable]
    public sealed class DisasterEventSave
    {
        public int version = 1;
        public bool enabled = true;
        // ★ 新增：开局 180 游戏天生态保护期可作为规则开关，默认开启。
        public bool initialGracePeriodEnabled = true;
        public float initialGracePeriodDays = 180f;
        public List<DisasterEventRule> rules = new();
        public List<DisasterEventLogEntry> logs = new();
    }

    /// <summary>
    /// ★ 新增：灾害事件系统 + 灾变实体伤害结算。
    /// 负责评估特殊年份、每N年随机、基因出现、基因占比、实体数量五类灾害触发规则，
    /// 并对处于陨石撞击/火山喷发区域的实体执行冲击波与持续高温伤害。
    /// </summary>
    public static class DisasterEventSystem
    {
        public const float GameSecondsPerYear = WeatherDisasters.GameSecondsPerDay * 365f;
        private const int MaxLogs = 24;

        public static bool Enabled { get; set; } = true;
        public static bool InitialGracePeriodEnabled { get; set; } = true;
        public static float InitialGracePeriodDays { get; set; } = 180f;
        private static readonly List<DisasterEventRule> _rules = new();
        private static readonly List<DisasterEventLogEntry> _logs = new();
        private static readonly List<DarwinEntity> _scratchEntities = new(256);
        private static float _nextEvalTime;
        private static float _nextHazardTime;
        private static int _ruleSeq;

        public static IReadOnlyList<DisasterEventRule> Rules => _rules;
        public static IReadOnlyList<DisasterEventLogEntry> Logs => _logs;
        // ★ 新增：灾害触发广播事件，供生存模式 HUD 预警横幅实时提示玩家应对。
        public static event Action<DisasterEventLogEntry, DisasterEventKind> DisasterTriggered;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStaticEvents() => DisasterTriggered = null;

        public static string TriggerKindLabel(DisasterEventTriggerKind kind) => kind switch
        {
            DisasterEventTriggerKind.SpecificYear => "特殊年份",
            DisasterEventTriggerKind.PeriodicRandom => "每N年随机",
            DisasterEventTriggerKind.GeneEmergence => "基因出现",
            DisasterEventTriggerKind.GeneRatio => "基因占比",
            DisasterEventTriggerKind.EntityCount => "实体数量",
            _ => "未知触发"
        };

        public static DisasterEventRule AddRule(DisasterEventRule rule)
        {
            if (rule == null) return null;
            if (string.IsNullOrEmpty(rule.id))
                rule.id = $"rule_{++_ruleSeq}_{DateTime.UtcNow.Ticks % 100000}";
            _rules.Add(rule);
            return rule;
        }

        public static bool RemoveRule(string id)
        {
            int idx = _rules.FindIndex(r => r.id == id);
            if (idx < 0) return false;
            _rules.RemoveAt(idx);
            return true;
        }

        public static void Clear()
        {
            Enabled = true;
            _rules.Clear();
            _logs.Clear();
            _nextEvalTime = 0f;
            _nextHazardTime = 0f;
        }

        public static DisasterEventSave Capture()
        {
            var save = new DisasterEventSave
            {
                enabled = Enabled,
                initialGracePeriodEnabled = InitialGracePeriodEnabled,
                initialGracePeriodDays = InitialGracePeriodDays
            };
            for (int i = 0; i < _rules.Count; i++) save.rules.Add(CloneRule(_rules[i]));
            for (int i = 0; i < _logs.Count; i++) save.logs.Add(new DisasterEventLogEntry
            {
                gameTime = _logs[i].gameTime,
                ruleSummary = _logs[i].ruleSummary,
                disasterLabel = _logs[i].disasterLabel,
                affectedEntities = _logs[i].affectedEntities
            });
            return save;
        }

        public static DisasterEventSave LoadDefaults()
        {
            var asset = Resources.Load<TextAsset>("disaster_event_defaults");
            if (asset == null || string.IsNullOrWhiteSpace(asset.text))
            {
                Debug.LogWarning("[灾害事件] 缺少 Resources/disaster_event_defaults.json，使用空规则列表");
                return new DisasterEventSave();
            }
            var parsed = JsonUtility.FromJson<DisasterEventSave>(asset.text);
            return parsed ?? new DisasterEventSave();
        }

        public static void Restore(DisasterEventSave save, bool applyDefaultsIfMissing = false)
        {
            Clear();
            // ★ 新增：新建世界或未保存灾害配置的旧档自动载入策划案默认灾害规则预设，已有自定义配置原样保留。
            if (save == null || (applyDefaultsIfMissing && (save.rules == null || save.rules.Count == 0)))
                save = LoadDefaults();
            if (save == null) return;
            Enabled = save.enabled;
            InitialGracePeriodEnabled = save.initialGracePeriodEnabled;
            InitialGracePeriodDays = save.initialGracePeriodDays > 0f ? save.initialGracePeriodDays : 180f;
            if (save.rules != null)
            {
                for (int i = 0; i < save.rules.Count; i++)
                {
                    if (save.rules[i] != null) _rules.Add(CloneRule(save.rules[i]));
                }
            }
            if (save.logs != null)
            {
                for (int i = 0; i < save.logs.Count && _logs.Count < MaxLogs; i++)
                {
                    if (save.logs[i] != null) _logs.Add(save.logs[i]);
                }
            }
        }

        /// <summary>
        /// ★ 新增：生存模式默认灾害与世界规则保障。
        /// 强制启用灾害引擎与开局 180 游戏天生态保护期，并在生存世界缺少规则或仍为自由模式默认包时，
        /// 注入适配生存 100 起步规模的 6 条全类型灾害演替规则（暴雨/周期随机/热浪/火山/陨石/大冰期）。
        /// </summary>
        public static void EnsureSurvivalDefaults()
        {
            Enabled = true;
            if (InitialGracePeriodDays <= 0f) InitialGracePeriodDays = 180f;

            // 若已有用户或生存模式已初始化的规则包（含 survival_ 前缀）则保留存档进度
            for (int i = 0; i < _rules.Count; i++)
            {
                if (!string.IsNullOrEmpty(_rules[i].id) && _rules[i].id.StartsWith("survival_", StringComparison.Ordinal))
                    return;
            }

            // 生存模式新建世界默认开启 180 天开局保护期
            InitialGracePeriodEnabled = true;
            _rules.Clear();

            AddRule(new DisasterEventRule
            {
                id = "survival_year2_rain",
                name = "第 2 年季风暴雨试炼",
                enabled = true,
                triggerKind = DisasterEventTriggerKind.SpecificYear,
                disasterKind = DisasterEventKind.Rain,
                targetYear = 2,
                durationDays = 7f,
                areaPercent = 1.2f,
                repeatable = false
            });
            AddRule(new DisasterEventRule
            {
                id = "survival_periodic_climate",
                name = "纪元周期气候波动",
                enabled = true,
                triggerKind = DisasterEventTriggerKind.PeriodicRandom,
                disasterKind = DisasterEventKind.Random,
                intervalYears = 4,
                durationDays = 12f,
                areaPercent = 1.5f,
                temperatureDelta = 22f,
                globalTemperature = true,
                repeatable = true,
                cooldownYears = 1f
            });
            AddRule(new DisasterEventRule
            {
                id = "survival_locomotion_heatwave",
                name = "陆生繁盛热浪试炼",
                enabled = true,
                triggerKind = DisasterEventTriggerKind.GeneRatio,
                disasterKind = DisasterEventKind.Heatwave,
                targetGeneId = "gene_locomotion",
                compareAtMost = false,
                threshold = 40f,
                durationDays = 18f,
                areaPercent = 1.5f,
                temperatureDelta = 25f,
                globalTemperature = true,
                repeatable = false
            });
            AddRule(new DisasterEventRule
            {
                id = "survival_periodic_volcano",
                name = "地壳周期火山喷发",
                enabled = true,
                triggerKind = DisasterEventTriggerKind.PeriodicRandom,
                disasterKind = DisasterEventKind.Volcano,
                intervalYears = 7,
                durationDays = 8f,
                areaPercent = 1.0f,
                temperatureDelta = 42f,
                globalTemperature = false,
                repeatable = true,
                cooldownYears = 2f
            });
            AddRule(new DisasterEventRule
            {
                id = "survival_overload_meteor",
                name = "生态过载陨石调控",
                enabled = true,
                triggerKind = DisasterEventTriggerKind.EntityCount,
                disasterKind = DisasterEventKind.Meteor,
                compareAtMost = false,
                threshold = 650f,
                durationDays = 10f,
                areaPercent = 2.0f,
                temperatureDelta = 28f,
                globalTemperature = false,
                repeatable = true,
                cooldownYears = 4f
            });
            AddRule(new DisasterEventRule
            {
                id = "survival_year10_iceage",
                name = "第 10 年大冰期浩劫",
                enabled = true,
                triggerKind = DisasterEventTriggerKind.SpecificYear,
                disasterKind = DisasterEventKind.ColdSnap,
                targetYear = 10,
                durationDays = 30f,
                areaPercent = 2.5f,
                temperatureDelta = 30f,
                globalTemperature = true,
                repeatable = false
            });
        }

        /// <summary>
        /// 每帧由 Gameplay 主循环调用（内部自行限频，开销极低）。
        /// </summary>
        public static void Tick()
        {
            if (!WorldRuntimeGate.Ready || WorldRuntimeGate.Loading || WorldAuthority.IsReplica) return;
            if (!ServiceLocator.TryGet<SimulationClock>(out var clock) || !clock.IsRunning) return;

            float unscaled = Time.unscaledTime;
            float gameTime = clock.GameTime;

            // 1. 结算陨石/火山对区域内实体的伤害（0.5s 周期）
            if (CatastrophicDisasters.Current.Count > 0 && unscaled >= _nextHazardTime)
            {
                _nextHazardTime = unscaled + 0.5f;
                ApplyCatastrophicEntityEffects(gameTime, 0.5f * Mathf.Max(0.25f, clock.TimeScale));
            }

            // 2. 评估灾害事件规则（0.6s 周期；若开启开局保护期规则，前 N 游戏天不触发天灾）
            if (!Enabled || _rules.Count == 0 || unscaled < _nextEvalTime) return;
            _nextEvalTime = unscaled + 0.6f;
            if (InitialGracePeriodEnabled)
            {
                float graceSeconds = Mathf.Max(1f, InitialGracePeriodDays) * LifeCycleSettings.Load().secondsPerDay;
                if (gameTime < graceSeconds) return;
            }

            EvaluateRules(gameTime);
        }

        private static void ApplyCatastrophicEntityEffects(float gameTime, float simDelta)
        {
            var planet = EcologyQueries.Planet;
            Transform planetTx = planet != null ? planet.transform : null;
            if (planetTx == null) return;

            var active = CatastrophicDisasters.Current;
            bool needScan = false;
            for (int i = 0; i < active.Count; i++)
            {
                var d = active[i];
                if (d.endsAt <= gameTime) continue;
                if (d.kind == CatastrophicDisasterKind.Meteor && !d.impactApplied) { needScan = true; break; }
                if (d.kind == CatastrophicDisasterKind.Volcano) { needScan = true; break; }
            }
            if (!needScan) return;

            _scratchEntities.Clear();
            foreach (var e in EntityRegistry.All)
            {
                if (EcologyQueries.Alive(e)) _scratchEntities.Add(e);
            }

            for (int i = 0; i < active.Count; i++)
            {
                var d = active[i];
                if (d.endsAt <= gameTime) continue;

                if (d.kind == CatastrophicDisasterKind.Meteor && !d.impactApplied)
                {
                    d.impactApplied = true;
                    float cosOuter = Mathf.Cos(Mathf.Max(0.02f, d.radiusRadians));
                    float cosInner = Mathf.Cos(Mathf.Max(0.01f, d.radiusRadians * 0.55f));
                    for (int j = 0; j < _scratchEntities.Count; j++)
                    {
                        var entity = _scratchEntities[j];
                        if (!EcologyQueries.Alive(entity)) continue;
                        Vector3 dir = planetTx.InverseTransformPoint(entity.transform.position).normalized;
                        float dot = Vector3.Dot(d.centerDirection, dir);
                        if (dot < cosOuter) continue;

                        if (dot >= cosInner)
                        {
                            EntityDeathSettlement.Die(entity, null, EntityLossCause.Temperature);
                        }
                        else
                        {
                            var stats = entity.GetComponent<EntityStats>();
                            if (stats != null && stats.TryGet("health", out float hp))
                            {
                                float maxHp = stats.TryGetMaximum("health", out float mhp) && mhp > 0 ? mhp : 100f;
                                float dmg = maxHp * 0.65f;
                                stats.Modify("health", -dmg, false);
                                if (hp - dmg <= 0f)
                                    EntityDeathSettlement.Die(entity, null, EntityLossCause.Temperature);
                            }
                        }
                    }
                }
                else if (d.kind == CatastrophicDisasterKind.Volcano)
                {
                    float cosOuter = Mathf.Cos(Mathf.Max(0.02f, d.radiusRadians));
                    float damage = 14f * Mathf.Clamp(simDelta, 0.1f, 3f);
                    for (int j = 0; j < _scratchEntities.Count; j++)
                    {
                        var entity = _scratchEntities[j];
                        if (!EcologyQueries.Alive(entity)) continue;
                        var stats = entity.GetComponent<EntityStats>();
                        if (stats == null) continue;
                        Vector3 dir = planetTx.InverseTransformPoint(entity.transform.position).normalized;
                        if (Vector3.Dot(d.centerDirection, dir) < cosOuter) continue;

                        if (stats.TryGet("health", out float hp))
                        {
                            stats.Modify("health", -damage, false);
                            if (hp - damage <= 0f)
                                EntityDeathSettlement.Die(entity, null, EntityLossCause.Temperature);
                        }
                    }
                }
            }
        }

        private static void EvaluateRules(float gameTime)
        {
            int currentYear = Mathf.FloorToInt(gameTime / GameSecondsPerYear);

            // 仅在存在基因/数量规则时扫描实体
            bool needEntityScan = false;
            for (int i = 0; i < _rules.Count; i++)
            {
                var r = _rules[i];
                if (!r.enabled) continue;
                if (r.triggerKind == DisasterEventTriggerKind.GeneEmergence ||
                    r.triggerKind == DisasterEventTriggerKind.GeneRatio ||
                    r.triggerKind == DisasterEventTriggerKind.EntityCount)
                {
                    needEntityScan = true;
                    break;
                }
            }

            int totalAlive = 0;
            Dictionary<string, int> geneCounts = null;
            if (needEntityScan)
            {
                geneCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                foreach (var entity in EntityRegistry.All)
                {
                    if (!EcologyQueries.Alive(entity) || entity.Genes == null) continue;
                    totalAlive++;
                    var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var g in entity.Genes.Genome.Genes)
                    {
                        if (string.IsNullOrEmpty(g.DefinitionId) || !seen.Add(g.DefinitionId)) continue;
                        geneCounts.TryGetValue(g.DefinitionId, out int c);
                        geneCounts[g.DefinitionId] = c + 1;
                    }
                }
            }

            for (int i = 0; i < _rules.Count; i++)
            {
                var r = _rules[i];
                if (!r.enabled) continue;
                if (!r.repeatable && r.hasFired && r.triggerKind != DisasterEventTriggerKind.PeriodicRandom) continue;

                float cooldownSec = Mathf.Max(0.1f, r.cooldownYears) * GameSecondsPerYear;
                if (r.hasFired && r.triggerKind != DisasterEventTriggerKind.PeriodicRandom &&
                    gameTime - r.lastTriggeredGameTime < cooldownSec)
                    continue;

                bool triggered = false;
                switch (r.triggerKind)
                {
                    case DisasterEventTriggerKind.SpecificYear:
                        if (!r.hasFired && currentYear >= Mathf.Max(0, r.targetYear))
                            triggered = true;
                        break;

                    case DisasterEventTriggerKind.PeriodicRandom:
                    {
                        int interval = Mathf.Max(1, r.intervalYears);
                        if (currentYear >= interval && currentYear % interval == 0 && r.lastTriggeredYear != currentYear)
                            triggered = true;
                        break;
                    }

                    case DisasterEventTriggerKind.GeneEmergence:
                        if (geneCounts != null && !string.IsNullOrEmpty(r.targetGeneId) &&
                            geneCounts.TryGetValue(r.targetGeneId, out int emergeCount) && emergeCount > 0)
                            triggered = true;
                        break;

                    case DisasterEventTriggerKind.GeneRatio:
                        if (geneCounts != null && totalAlive > 0 && !string.IsNullOrEmpty(r.targetGeneId))
                        {
                            geneCounts.TryGetValue(r.targetGeneId, out int c);
                            float pct = c * 100f / totalAlive;
                            triggered = r.compareAtMost ? (pct <= r.threshold) : (pct >= r.threshold);
                        }
                        break;

                    case DisasterEventTriggerKind.EntityCount:
                        triggered = r.compareAtMost
                            ? (totalAlive <= Mathf.RoundToInt(r.threshold))
                            : (totalAlive >= Mathf.RoundToInt(r.threshold));
                        break;
                }

                if (triggered)
                {
                    ExecuteRule(r, gameTime, currentYear);
                }
            }
        }

        public static bool TriggerRuleNow(DisasterEventRule rule)
        {
            if (rule == null || !ServiceLocator.TryGet<SimulationClock>(out var clock)) return false;
            int year = Mathf.FloorToInt(clock.GameTime / GameSecondsPerYear);
            return ExecuteRule(rule, clock.GameTime, year);
        }

        private static bool ExecuteRule(DisasterEventRule rule, float gameTime, int currentYear)
        {
            DisasterEventKind kind = rule.disasterKind;
            if (kind == DisasterEventKind.Random)
            {
                // 从全部 6 种灾害中随机挑选
                int pick = UnityEngine.Random.Range(1, 7);
                kind = (DisasterEventKind)pick;
            }

            Vector3 targetDir = PickTargetDirection();
            bool started = false;
            string label = CatastrophicDisasters.EventKindLabel(kind);

            switch (kind)
            {
                case DisasterEventKind.Rain:
                    started = WeatherDisasters.TryStart(DisasterWeather.Rain, DisasterShape.Circle,
                        Mathf.Clamp(rule.areaPercent, 0.03f, 5f), Mathf.Clamp(rule.durationDays, 0.5f, 365f),
                        new[] { targetDir }, fromEventSystem: true);
                    break;
                case DisasterEventKind.Snow:
                    started = WeatherDisasters.TryStart(DisasterWeather.Snow, DisasterShape.Circle,
                        Mathf.Clamp(rule.areaPercent, 0.03f, 5f), Mathf.Clamp(rule.durationDays, 0.5f, 365f),
                        new[] { targetDir }, fromEventSystem: true);
                    break;
                case DisasterEventKind.Meteor:
                    started = CatastrophicDisasters.TryStart(CatastrophicDisasterKind.Meteor, targetDir,
                        rule.areaPercent, rule.durationDays, rule.temperatureDelta, isGlobal: false, fromEventSystem: true);
                    break;
                case DisasterEventKind.Volcano:
                    started = CatastrophicDisasters.TryStart(CatastrophicDisasterKind.Volcano, targetDir,
                        rule.areaPercent, rule.durationDays, rule.temperatureDelta, isGlobal: false, fromEventSystem: true);
                    break;
                case DisasterEventKind.Heatwave:
                    started = CatastrophicDisasters.TryStart(CatastrophicDisasterKind.Heatwave, targetDir,
                        rule.areaPercent, rule.durationDays, rule.temperatureDelta, isGlobal: rule.globalTemperature, fromEventSystem: true);
                    break;
                case DisasterEventKind.ColdSnap:
                    started = CatastrophicDisasters.TryStart(CatastrophicDisasterKind.ColdSnap, targetDir,
                        rule.areaPercent, rule.durationDays, rule.temperatureDelta, isGlobal: rule.globalTemperature, fromEventSystem: true);
                    break;
                case DisasterEventKind.AcidRain:
                    started = CatastrophicDisasters.TryStart(CatastrophicDisasterKind.AcidRain, targetDir,
                        rule.areaPercent, rule.durationDays, rule.temperatureDelta, isGlobal: false, fromEventSystem: true);
                    break;
                case DisasterEventKind.Drought:
                    started = CatastrophicDisasters.TryStart(CatastrophicDisasterKind.Drought, targetDir,
                        rule.areaPercent, rule.durationDays, rule.temperatureDelta, isGlobal: rule.globalTemperature, fromEventSystem: true);
                    break;
            }

            if (!started) return false;

            rule.hasFired = true;
            rule.fireCount++;
            rule.lastTriggeredGameTime = gameTime;
            rule.lastTriggeredYear = currentYear;

            var entry = new DisasterEventLogEntry
            {
                gameTime = gameTime,
                ruleSummary = string.IsNullOrWhiteSpace(rule.name) ? rule.Summary() : rule.name,
                disasterLabel = label,
                affectedEntities = 0
            };
            _logs.Insert(0, entry);
            while (_logs.Count > MaxLogs) _logs.RemoveAt(_logs.Count - 1);
            DisasterTriggered?.Invoke(entry, kind);

            Debug.Log($"[灾害事件] 触发「{rule.Summary()}」→ {label}（持续 {rule.durationDays:0.#} 天）");
            return true;
        }

        private static Vector3 PickTargetDirection()
        {
            // 优先在现有存活实体附近落点（增强演化戏剧性），若无实体则星球随机位置
            var planet = UnityEngine.Object.FindFirstObjectByType<PlanetTerrainMeshBuilder>();
            if (planet != null)
            {
                _scratchEntities.Clear();
                foreach (var e in EntityRegistry.All)
                    if (EcologyQueries.Alive(e)) _scratchEntities.Add(e);
                if (_scratchEntities.Count > 0)
                {
                    var chosen = _scratchEntities[UnityEngine.Random.Range(0, _scratchEntities.Count)];
                    return planet.transform.InverseTransformPoint(chosen.transform.position).normalized;
                }
            }
            return UnityEngine.Random.onUnitSphere;
        }

        private static DisasterEventRule CloneRule(DisasterEventRule r) => new()
        {
            id = r.id,
            name = r.name,
            enabled = r.enabled,
            triggerKind = r.triggerKind,
            disasterKind = r.disasterKind,
            targetYear = r.targetYear,
            intervalYears = r.intervalYears,
            targetGeneId = r.targetGeneId,
            compareAtMost = r.compareAtMost,
            threshold = r.threshold,
            repeatable = r.repeatable,
            cooldownYears = r.cooldownYears,
            durationDays = r.durationDays,
            areaPercent = r.areaPercent,
            temperatureDelta = r.temperatureDelta,
            globalTemperature = r.globalTemperature,
            hasFired = r.hasFired,
            fireCount = r.fireCount,
            lastTriggeredGameTime = r.lastTriggeredGameTime,
            lastTriggeredYear = r.lastTriggeredYear
        };
    }
}
