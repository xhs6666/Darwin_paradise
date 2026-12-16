using System.Collections.Generic;
using System.Runtime.CompilerServices;
using DarwinPark.Core;
using DarwinPark.Entities.Logic;
using DarwinPark.Entities.Stats;
using DarwinPark.Genetics;
using UnityEngine;

namespace DarwinPark.Entities.Ecology
{
    /// <summary>
    /// ★ 新增：消费者幼年后代数量维持与主动求偶寻伴系统。
    /// 每个成年移动消费者动态追踪自己存活的幼年后代（含在孵卵）数量：
    /// 当存活幼年后代低于目标数（2~4，随多胎基因缩放）时主动开启求偶，
    /// 扩大感知半径并主动走向可达的同类成年异性配偶；后代数量达标后停止求偶，转回正常觅食与生存。
    /// </summary>
    public static class AnimalMateSeeking
    {
        private sealed class SeekState
        {
            public DarwinEntity Target;
            public float NextScanTime;
            public float NextOffspringCheckTime;
            public int CachedLivingJuveniles;
            public int CachedTargetJuveniles;
        }

        private const float ScanIntervalSeconds = 1.5f;
        private const float OffspringCheckIntervalSeconds = 2.0f;
        private const float MinSeekRadius = 45f;
        private const float MaxSeekRadius = 120f;

        private static ConditionalWeakTable<EntityGeneController, SeekState> _states = new();
        private static readonly List<EntityCoordinate> Scratch = new(64);
        // ★ 优化（算法升级）：事件驱动 O(1) 亲子幼体计数表，取代每 2 秒遍历全图 EntityRegistry.All 的 O(N) 扫描。
        private static readonly Dictionary<string, int> LivingJuvenilesByParent = new(256, System.StringComparer.Ordinal);
        private static bool _offspringIndexBuilt;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Reset()
        {
            _states = new();
            LivingJuvenilesByParent.Clear();
            _offspringIndexBuilt = false;
        }

        public static void OnJuvenileBorn(string parentHexId)
        {
            if (!_offspringIndexBuilt || string.IsNullOrEmpty(parentHexId)) return;
            LivingJuvenilesByParent[parentHexId] = LivingJuvenilesByParent.TryGetValue(parentHexId, out int c) ? c + 1 : 1;
        }

        public static void OnJuvenileRemoved(string parentHexId)
        {
            if (!_offspringIndexBuilt || string.IsNullOrEmpty(parentHexId)) return;
            if (!LivingJuvenilesByParent.TryGetValue(parentHexId, out int c)) return;
            if (c <= 1) LivingJuvenilesByParent.Remove(parentHexId);
            else LivingJuvenilesByParent[parentHexId] = c - 1;
        }

        public static void InvalidateOffspringIndex()
        {
            LivingJuvenilesByParent.Clear();
            _offspringIndexBuilt = false;
        }

        private static void EnsureOffspringIndex()
        {
            if (_offspringIndexBuilt) return;
            LivingJuvenilesByParent.Clear();
            foreach (var entity in EntityRegistry.All)
            {
                if (entity == null || string.IsNullOrEmpty(entity.ParentEntityHexId) || !EcologyQueries.Alive(entity)) continue;
                if (entity.Genes != null && (entity.Genes.CurrentAge == AgeState.Infant || entity.Genes.IsIncubating))
                {
                    string pid = entity.ParentEntityHexId;
                    LivingJuvenilesByParent[pid] = LivingJuvenilesByParent.TryGetValue(pid, out int c) ? c + 1 : 1;
                }
            }
            _offspringIndexBuilt = true;
        }

        /// <summary>
        /// 评估成年移动消费者当前存活的幼年后代是否不足（低于目标幼体数）。
        /// 供主动求偶与繁殖冷却节奏共同调用。
        /// </summary>
        public static bool NeedsOffspringReplenishment(EntityGeneController genes)
        {
            if (genes == null || genes.Evaluation == null || genes.CurrentAge != AgeState.Adult)
                return false;
            if (genes.Capabilities.BaseMoveSpeed <= 0f || genes.Capabilities.IsMicrobe || genes.Capabilities.IsSessilePlant)
                return false;
            if (AntColonyReproduction.BlocksOrdinary(genes))
                return false;

            var state = _states.GetOrCreateValue(genes);
            float now = ServiceLocator.TryGet<SimulationClock>(out var clock) ? clock.GameTime : Time.time;
            if (now >= state.NextOffspringCheckTime)
            {
                state.NextOffspringCheckTime = now + OffspringCheckIntervalSeconds;
                state.CachedTargetJuveniles = ComputeTargetJuveniles(genes);
                state.CachedLivingJuveniles = CountLivingJuvenileOffspring(genes.GetComponent<DarwinEntity>());
            }
            return state.CachedLivingJuveniles < state.CachedTargetJuveniles;
        }

        private static int ComputeTargetJuveniles(EntityGeneController genes)
        {
            int litter = MultipleBirthPolicy.Count(genes);
            return Mathf.Clamp(litter + 1, 2, 4);
        }

        private static int CountLivingJuvenileOffspring(DarwinEntity parent)
        {
            if (parent == null || string.IsNullOrEmpty(parent.EntityHexId)) return 0;
            EnsureOffspringIndex();
            return LivingJuvenilesByParent.TryGetValue(parent.EntityHexId, out int count) ? count : 0;
        }

        public static bool TryGetMateDestination(EntityGeneController genes, out Vector3 point)
        {
            point = genes != null ? genes.transform.position : Vector3.zero;
            if (genes == null || genes.Evaluation == null || genes.CurrentAge != AgeState.Adult || genes.IsGestating)
                return false;
            if (genes.Capabilities.BaseMoveSpeed <= 0f || genes.Capabilities.IsMicrobe || AntColonyReproduction.BlocksOrdinary(genes))
                return false;

            // 仅当自身存活幼年后代数量不足时开启求偶寻伴
            if (!NeedsOffspringReplenishment(genes)) return false;

            // 仅对表达为有性繁殖的动物执行寻伴转向
            if (!IsSexualBreeder(genes)) return false;

            var stats = genes.GetComponent<EntityStats>();
            if (stats == null) return false;
            // 优先吃饱再求偶，不打断正常觅食
            if (stats.TryGet("nutrient", out float food) && food < 6.0f) return false;

            float size = 1f;
            if (stats.TryGet("size", out float s)) size = Mathf.Max(EcologyBalanceSettings.Current.minimumReproductionSize, s);
            float required = MultipleBirthPolicy.RequiredReserve(genes, LifeCycleSettings.Load().nutrientCost, size);
            // 无论母方（需 0.7x）还是父方（需 0.3x），储粮达到 0.35x 即主动寻找配偶相向而行
            if (!stats.TryGet("storedNutrient", out float stored) || stored < required * 0.35f)
                return false;

            var state = _states.GetOrCreateValue(genes);
            float now = ServiceLocator.TryGet<SimulationClock>(out var clock) ? clock.GameTime : Time.time;

            if (IsValidMateCandidate(genes, state.Target, required * 0.30f))
            {
                point = state.Target.transform.position;
                return true;
            }
            state.Target = null;

            if (now < state.NextScanTime) return false;
            state.NextScanTime = now + ScanIntervalSeconds;

            // 若当前完全没有存活幼年后代（0 只），放大求偶搜索半径至上限 120m
            float baseRadius = LifeCycleSettings.Load().mateSearchRadius * 2.5f;
            float seekRadius = state.CachedLivingJuveniles == 0
                ? MaxSeekRadius
                : Mathf.Clamp(baseRadius, MinSeekRadius, MaxSeekRadius);

            Vector3 pos = genes.transform.position;
            Scratch.Clear();
            // ★ 架构优化：使用移动生物独立空间桶 QueryMobile，大半径求偶直接跳过 83% 固着植物。
            EntityCoordinateGrid.QueryMobile(pos, seekRadius, Scratch);

            DarwinEntity best = null;
            float bestDistSq = float.PositiveInfinity;
            for (int i = 0; i < Scratch.Count; i++)
            {
                var cand = Scratch[i].entity;
                if (!IsValidMateCandidate(genes, cand, required * 0.30f)) continue;
                float dSq = (Scratch[i].position - pos).sqrMagnitude;
                if (dSq < bestDistSq && LandReachability.CanReach(genes, cand))
                {
                    bestDistSq = dSq;
                    best = cand;
                }
            }
            Scratch.Clear();

            if (best == null) return false;
            state.Target = best;
            point = best.transform.position;
            return true;
        }

        private static bool IsSexualBreeder(EntityGeneController genes)
        {
            if (genes?.Genome?.Genes == null) return false;
            var list = genes.Genome.Genes;
            for (int i = 0; i < list.Count; i++)
            {
                var g = list[i];
                if (genes.GetLogic(g) is ReproductionGeneLogic &&
                    GeneBehaviorAuthority.IsPrimary<ReproductionGeneLogic>(genes, g) &&
                    genes.GetEvaluation(g)?.State?.StateId == "sexual")
                    return true;
            }
            return false;
        }

        private static bool IsValidMateCandidate(EntityGeneController owner, DarwinEntity candidate, float minPartnerReserve)
        {
            if (candidate == null || candidate.Genes == null || candidate.Genes == owner) return false;
            if (!EcologyQueries.Alive(candidate) || candidate.Genes.CurrentAge != AgeState.Adult || candidate.Genes.IsGestating) return false;
            if (AntColonyReproduction.BlocksOrdinary(candidate.Genes)) return false;
            if (!SexTraits.AcceptsMate(owner.Evaluation, candidate.Genes.Evaluation)) return false;
            if (!IsSexualBreeder(candidate.Genes)) return false;
            var cStats = candidate.GetComponent<EntityStats>();
            return cStats != null && cStats.TryGet("storedNutrient", out float res) && res >= minPartnerReserve;
        }
    }
}
