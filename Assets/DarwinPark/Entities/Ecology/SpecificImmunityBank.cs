using System;
using System.Threading;
using DarwinPark.Core;
using DarwinPark.Genetics;
using UnityEngine;

namespace DarwinPark.Entities.Ecology
{
    /// <summary>
    /// ★ 新增：特异性免疫匹配级别（精确命中 / 同表位家族交叉免疫 / 陌生逃逸）。
    /// </summary>
    public enum ImmunityMatchLevel
    {
        None = 0,
        CrossReactive = 1,
        Exact = 2
    }

    /// <summary>
    /// ★ 新增：单条抗体记忆槽（纯值类型，零 GC）。
    /// </summary>
    public struct AntibodySlot
    {
        public ulong AntigenHash;
        public float ExpiryGameTime;
        public float Potency;
        public byte Hits;
    }

    /// <summary>
    /// ★ 新增：基于 64 位抗原哈希的宿主特异性免疫记忆库 + 宿主基因位掩码缓存组件。
    /// - 使用定长 8 槽结构体数组，零 Dictionary/GC；
    /// - 抗体过期惰性检查，不增加任何 Update() 开销；
    /// - 仅在 LogicRevision 变化时刷新 ActiveGeneMask，实现 O(1) 靶向匹配。
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class SpecificImmunityBank : MonoBehaviour
    {
        public const int MaxSlots = 8;

        private readonly AntibodySlot[] _slots = new AntibodySlot[MaxSlots];
        private readonly float[] _hostGeneValues = new float[AntigenHashUtility.MaxGeneBits];
        private EntityGeneController _genes;
        private int _cachedMaskRevision = -1;
        private ulong _cachedGeneMask;

        // ★ 轻量原子遥测计数（零 GC，用于统计面板与压测验证）
        private static long _tropismRejectCount;
        private static long _specificBlockCount;
        private static long _crossBlockCount;
        private static long _immuneKillCount;

        public static long TropismRejectCount => Interlocked.Read(ref _tropismRejectCount);
        public static long SpecificBlockCount => Interlocked.Read(ref _specificBlockCount);
        public static long CrossBlockCount => Interlocked.Read(ref _crossBlockCount);
        public static long ImmuneKillCount => Interlocked.Read(ref _immuneKillCount);

        public static void RecordTropismReject() => Interlocked.Increment(ref _tropismRejectCount);
        public static void RecordImmuneKill() => Interlocked.Increment(ref _immuneKillCount);

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetTelemetry()
        {
            _tropismRejectCount = 0;
            _specificBlockCount = 0;
            _crossBlockCount = 0;
            _immuneKillCount = 0;
        }

        private void Awake() => _genes = GetComponent<EntityGeneController>();

        public static SpecificImmunityBank Ensure(DarwinEntity entity)
        {
            if (entity == null) return null;
            return OptionalComponent.Read<SpecificImmunityBank>(entity) ?? entity.gameObject.AddComponent<SpecificImmunityBank>();
        }

        public static SpecificImmunityBank Read(Component source) => OptionalComponent.Read<SpecificImmunityBank>(source);

        /// <summary>O(1) 获取宿主当前活跃基因位掩码（仅 LogicRevision 变更时重算）。</summary>
        public ulong GetHostGeneMask(out float[] geneValues)
        {
            if (_genes == null) _genes = GetComponent<EntityGeneController>();
            if (_genes != null && _genes.LogicRevision != _cachedMaskRevision)
            {
                _cachedMaskRevision = _genes.LogicRevision;
                _cachedGeneMask = AntigenHashUtility.BuildHostGeneSnapshot(_genes.Genome, _hostGeneValues);
            }
            geneValues = _hostGeneValues;
            return _cachedGeneMask;
        }

        /// <summary>检查当前是否持有至少一条未过期抗体。</summary>
        public bool HasAnyActiveAntibody()
        {
            return ActiveAntibodyCount() > 0;
        }

        /// <summary>★ 新增（阶段 2.2）：返回当前仍在有效期内的特异性抗体株数（0~8）。</summary>
        public int ActiveAntibodyCount()
        {
            float now = CurrentGameTime();
            int count = 0;
            for (int i = 0; i < MaxSlots; i++)
                if (_slots[i].AntigenHash != 0UL && _slots[i].ExpiryGameTime > now) count++;
            return count;
        }

        /// <summary>三级特异性匹配：精确命中（64位全等） > 交叉免疫（高32位表位家族一致） > 无匹配。</summary>
        public ImmunityMatchLevel Evaluate(ulong antigenHash, out float potency)
        {
            potency = 0f;
            if (antigenHash == 0UL) return ImmunityMatchLevel.None;
            float now = CurrentGameTime();
            uint targetFamily = (uint)(antigenHash >> 32);

            ImmunityMatchLevel best = ImmunityMatchLevel.None;
            int bestIdx = -1;
            for (int i = 0; i < MaxSlots; i++)
            {
                var s = _slots[i];
                if (s.AntigenHash == 0UL || s.ExpiryGameTime <= now) continue;
                if (s.AntigenHash == antigenHash)
                {
                    best = ImmunityMatchLevel.Exact;
                    potency = s.Potency;
                    bestIdx = i;
                    break;
                }
                if ((uint)(s.AntigenHash >> 32) == targetFamily && s.Potency > potency)
                {
                    best = ImmunityMatchLevel.CrossReactive;
                    potency = s.Potency;
                    bestIdx = i;
                }
            }

            if (bestIdx >= 0 && _slots[bestIdx].Hits < byte.MaxValue)
                _slots[bestIdx].Hits++;
            return best;
        }

        /// <summary>计算对指定抗原哈希的最终拦截概率（综合特异性抗体 + 先天免疫基因）。</summary>
        public bool TryBlockInfection(ulong antigenHash, out ImmunityMatchLevel matchLevel)
        {
            matchLevel = Evaluate(antigenHash, out float potency);
            string immuneState = GetImmuneStateId();
            float blockChance;

            if (matchLevel == ImmunityMatchLevel.Exact)
            {
                blockChance = Mathf.Clamp01(0.90f * potency);
                if (UnityEngine.Random.value < blockChance)
                {
                    Interlocked.Increment(ref _specificBlockCount);
                    return true;
                }
                return false;
            }

            if (matchLevel == ImmunityMatchLevel.CrossReactive)
            {
                float crossBase = immuneState == "adaptive_immunity" ? 0.65f : 0.50f;
                blockChance = Mathf.Clamp01(crossBase * potency);
                if (UnityEngine.Random.value < blockChance)
                {
                    Interlocked.Increment(ref _crossBlockCount);
                    return true;
                }
                return false;
            }

            // 陌生/逃逸毒株：先天免疫态额外提供 +20% 屏障阻断
            if (_genes != null)
            {
                float baseRes = Mathf.Clamp(_genes.GetAttribute("immuneResistance"), 0f, 0.45f);
                if (immuneState == "innate_defense") baseRes = Mathf.Clamp01(baseRes + 0.20f);
                if (baseRes > 0f && UnityEngine.Random.value < baseRes) return true;
            }
            return false;
        }

        /// <summary>感染痊愈或免疫击杀微生物后，写入/加强该抗原哈希的抗体记忆。</summary>
        public void RecordAntibody(ulong antigenHash, float durationMultiplier = 1f)
        {
            if (antigenHash == 0UL) return;
            if (_genes == null) _genes = GetComponent<EntityGeneController>();

            string stateId = GetImmuneStateId();
            bool hasImmuneGene = !string.IsNullOrEmpty(stateId);
            int allowedSlots = hasImmuneGene ? (stateId == "adaptive_immunity" ? 8 : 6) : 2;
            float maxPotency = hasImmuneGene ? 1.0f : 0.65f;

            float days = 20f;
            if (_genes != null)
            {
                float mem = _genes.GetAttribute("antibodyMemoryDays");
                if (mem > 0f) days = mem;
                if (stateId == "adaptive_immunity") days *= 1.60f;
            }
            float now = CurrentGameTime();
            float expiry = now + Mathf.Max(10f, days * durationMultiplier) * LifeCycleSettings.Load().secondsPerDay;

            // 若已有同哈希槽位，直接加强效价与延长期限
            int replaceIdx = -1;
            float worstScore = float.MaxValue;
            for (int i = 0; i < allowedSlots; i++)
            {
                if (_slots[i].AntigenHash == antigenHash)
                {
                    _slots[i].ExpiryGameTime = Mathf.Max(_slots[i].ExpiryGameTime, expiry);
                    _slots[i].Potency = Mathf.Min(maxPotency, _slots[i].Potency + 0.25f);
                    return;
                }
                if (_slots[i].AntigenHash == 0UL || _slots[i].ExpiryGameTime <= now)
                {
                    replaceIdx = i;
                    worstScore = -1f;
                }
                else
                {
                    float score = _slots[i].Potency * 100f + _slots[i].Hits * 10f;
                    if (score < worstScore)
                    {
                        worstScore = score;
                        replaceIdx = i;
                    }
                }
            }

            if (replaceIdx >= 0)
            {
                _slots[replaceIdx] = new AntibodySlot
                {
                    AntigenHash = antigenHash,
                    ExpiryGameTime = expiry,
                    Potency = hasImmuneGene ? 0.85f : 0.60f,
                    Hits = 0
                };
            }
        }

        /// <summary>母源抗体垂直继承：将母体效价最高的 1~2 条有效抗体传递给新生后代（持续 25 游戏天）。</summary>
        public static void InheritMaternalAntibodies(DarwinEntity parent, DarwinEntity child)
        {
            if (parent == null || child == null) return;
            var parentBank = Read(parent);
            if (parentBank == null) return;
            float now = CurrentGameTime();

            int copied = 0;
            float secPerDay = LifeCycleSettings.Load().secondsPerDay;
            float childExpiry = now + 25f * secPerDay;
            // ★ 新增（阶段 1.3）：母源抗体基因——亲代携带时最多传 3 株抗体，持续 maternalAntibodyDays(30~90) 天，效价折损更低。
            int maxCopy = 2;
            float potencyKeep = 0.75f;
            var parentGenes = parent.GetComponent<EntityGeneController>();
            if (parentGenes != null && EcologyQueries.Active(parentGenes, "gene_antibody_inheritance") != null)
            {
                maxCopy = 3;
                potencyKeep = 0.90f;
                childExpiry = now + Mathf.Clamp(parentGenes.GetAttribute("maternalAntibodyDays"), 30f, 90f) * secPerDay;
            }

            for (int i = 0; i < MaxSlots && copied < maxCopy; i++)
            {
                var s = parentBank._slots[i];
                if (s.AntigenHash == 0UL || s.ExpiryGameTime <= now || s.Potency < 0.4f) continue;
                var childBank = Ensure(child);
                if (childBank == null) return;
                childBank._slots[copied] = new AntibodySlot
                {
                    AntigenHash = s.AntigenHash,
                    ExpiryGameTime = childExpiry,
                    Potency = Mathf.Clamp(s.Potency * potencyKeep, 0.35f, 0.90f),
                    Hits = 0
                };
                copied++;
            }
        }

        public string GetImmuneStateId()
        {
            if (_genes == null) _genes = GetComponent<EntityGeneController>();
            return _genes != null ? EcologyQueries.Active(_genes, "gene_immune")?.State?.StateId ?? "" : "";
        }

        private static float CurrentGameTime()
            => ServiceLocator.TryGet<SimulationClock>(out var clock) ? clock.GameTime : Time.time;
    }
}
