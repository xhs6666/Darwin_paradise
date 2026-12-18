using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using DarwinPark.Entities.Stats;
using UnityEngine;

namespace DarwinPark.Entities.Ecology
{
    /// <summary>
    /// ★ 新增：单次邻域感知缓存（Single-Pass Perception Cache）。
    /// 将避险本能（AnimalSurvivalInstinct）与高密度迁徙（EntityMigrationSystem）对同一实体的空间网格扫描
    /// 合并为每 0.65 秒至多 1 次半径 18m 的单趟查询，避免多模块重复遍历 EntityCoordinateGrid。
    /// </summary>
    public static class EntityPerceptionCache
    {
        public sealed class Snapshot
        {
            public float Timestamp = -999f;
            public Vector3 Origin;
            public bool ThreatsEvaluated;
            public int CrowdingCount;
            public int InjuredThreatCount;
            public Vector3 InjuredThreatCenter;
            public int JuvenileThreatCount;
            public Vector3 JuvenileThreatCenter;
        }

        private const float ScanRadius = 18f;
        private const float JuvenileThreatRadiusSq = 8.5f * 8.5f;
        private const float InjuredThreatRadiusSq = 11f * 11f;
        private const float CacheLifetime = 0.65f;
        private const float OriginMoveToleranceSq = 4f;

        private static ConditionalWeakTable<EntityGeneController, Snapshot> _cache = new();
        private static readonly List<EntityCoordinate> Scratch = new(64);

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Reset() => _cache = new();

        /// <summary>
        /// 获取指定实体在当前时刻的邻域感知快照；若 0.65s 内已扫描且位移小于 2m 则 O(1) 复用。
        /// </summary>
        public static Snapshot Sample(EntityGeneController genes, float now, bool evaluateThreats, bool isJuvenile, float ownSize)
        {
            var snap = _cache.GetOrCreateValue(genes);
            Vector3 pos = genes.transform.position;
            // ★ 多核优化：优先 O(1) 命中 ParallelPerceptionBatch 预计算的 CSR 扁平网格并行结果，零主线程空间扫描。
            if (ParallelPerceptionBatch.TryRead(genes, now, out var par) && (pos - par.Origin).sqrMagnitude < 9f)
            {
                snap.Timestamp = now;
                snap.Origin = par.Origin;
                snap.ThreatsEvaluated = true;
                snap.CrowdingCount = par.CrowdingCount;
                snap.InjuredThreatCount = par.InjuredThreatCount;
                snap.InjuredThreatCenter = par.InjuredThreatCenter;
                snap.JuvenileThreatCount = par.JuvenileThreatCount;
                snap.JuvenileThreatCenter = par.JuvenileThreatCenter;
                return snap;
            }
            // ★ 架构优化：高人口（>1400 实体）自适应拉长邻域感知缓存期（0.65s → 1.15s），减少密集场景空间扫描。
            float lifetime = EntityRegistry.All.Count > 1400 ? 1.15f : CacheLifetime;
            if (now - snap.Timestamp < lifetime
                && (pos - snap.Origin).sqrMagnitude < OriginMoveToleranceSq
                && (!evaluateThreats || snap.ThreatsEvaluated))
                return snap;

            snap.Timestamp = now;
            snap.Origin = pos;
            snap.ThreatsEvaluated = evaluateThreats;
            snap.CrowdingCount = 0;
            snap.InjuredThreatCount = 0;
            snap.InjuredThreatCenter = Vector3.zero;
            snap.JuvenileThreatCount = 0;
            snap.JuvenileThreatCenter = Vector3.zero;

            var selfEntity = genes.GetComponent<DarwinEntity>();
            string parentId = (isJuvenile && selfEntity != null) ? selfEntity.ParentEntityHexId : null;

            Scratch.Clear();
            EntityCoordinateGrid.Query(pos, ScanRadius, Scratch);

            for (int i = 0; i < Scratch.Count; i++)
            {
                var other = Scratch[i].entity;
                if (other == null || other == selfEntity || other.Genes == genes || !EcologyQueries.Alive(other))
                    continue;

                snap.CrowdingCount++;

                if (!evaluateThreats || other.Genes == null) continue;
                var oCap = other.Genes.Capabilities;
                if (oCap.BaseMoveSpeed <= 0f || oCap.IsMicrobe) continue;

                Vector3 otherPos = Scratch[i].position;
                float distSq = (otherPos - pos).sqrMagnitude;
                if (distSq > InjuredThreatRadiusSq) continue;

                snap.InjuredThreatCenter += otherPos;
                snap.InjuredThreatCount++;

                if (isJuvenile && distSq <= JuvenileThreatRadiusSq)
                {
                    if (!string.IsNullOrEmpty(parentId) && string.Equals(other.EntityHexId, parentId, StringComparison.Ordinal))
                        continue;

                    var oStats = other.GetComponent<EntityStats>();
                    float oSize = oStats != null && oStats.TryGet("size", out float os) ? os : 1f;
                    if (oSize > ownSize * 1.08f)
                    {
                        snap.JuvenileThreatCenter += otherPos;
                        snap.JuvenileThreatCount++;
                    }
                }
            }

            Scratch.Clear();
            return snap;
        }
    }
}
