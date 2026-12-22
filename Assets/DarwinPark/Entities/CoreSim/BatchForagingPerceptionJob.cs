using DarwinPark.Core;
using DarwinPark.Entities.Ecology;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using UnityEngine;

namespace DarwinPark.Entities.CoreSim
{
    /// <summary>
    /// ★ 阶段 B（Hybrid DOD M2）：单实体 Burst 觅食/威胁/拥挤度预计算结果（32B Blittable）。
    /// </summary>
    public struct ForagingPerceptionResult
    {
        public int NearestPlantSlot;
        public float NearestPlantDistSq;
        public int NearestPreySlot;
        public float NearestPreyDistSq;
        public int NearestThreatSlot;
        public float NearestThreatDistSq;
        public int CrowdingCount;
        public byte Valid;
    }

    /// <summary>
    /// ★ 阶段 B（Hybrid DOD M2 · Burst CSR 觅食与威胁感知管线）：
    /// 基于 EntitySimStore 非托管 SoA 数组与 SimSpatialAndEventPipeline 紧凑 CSR 球面网格，
    /// 使用 [BurstCompile] IJobParallelFor 并发扫描 3×3 球面邻域，零 GC / 无线程池争用地为所有移动动物预计算：
    /// - 最近可食植物（Producer）
    /// - 最近可捕猎物（体型 ≤ 自身 1.15×）
    /// - 最近大型威胁捕食者（体型 ≥ 自身 1.25× 且为杂食/肉食）
    /// - 18m 局部拥挤度计数
    /// </summary>
    public static class BatchForagingPerceptionJob
    {
        private const float ScanRadiusSq = 28f * 28f;
        private const float CrowdingRadiusSq = 18f * 18f;
        private const float ThreatRadiusSq = 20f * 20f;
        private const int MinEntitiesForBurst = 64;

        [BurstCompile]
        private struct ForagingScanJob : IJobParallelFor
        {
            [ReadOnly] public NativeArray<SimTransform> Transforms;
            [ReadOnly] public NativeArray<SimVitals> Vitals;
            [ReadOnly] public NativeArray<int> CellKeys;
            [ReadOnly] public NativeArray<int> CellOffsets;
            [ReadOnly] public NativeArray<int> SortedSlots;
            public int GridLon;
            public int GridLat;

            [WriteOnly] public NativeArray<ForagingPerceptionResult> Results;

            public void Execute(int i)
            {
                SimTransform selfTr = Transforms[i];
                uint selfFlags = selfTr.Flags;
                // 跳过固着植物、微生物与死亡个体（O(1) 零开销）
                const uint skipMask = (uint)(SimEntityFlags.Sessile | SimEntityFlags.Microbe | SimEntityFlags.Dead);
                if ((selfFlags & skipMask) != 0)
                {
                    Results[i] = new ForagingPerceptionResult
                    {
                        NearestPlantSlot = -1,
                        NearestPreySlot = -1,
                        NearestThreatSlot = -1,
                        Valid = 0
                    };
                    return;
                }

                SimVitals selfV = Vitals[i];
                Vector3 selfPos = selfTr.Position;
                float selfSize = selfV.Size > 0.05f ? selfV.Size : 1f;
                int selfCell = CellKeys[i];
                int cx = selfCell % GridLon;
                int cy = selfCell / GridLon;

                int bestPlant = -1;
                float bestPlantDistSq = ScanRadiusSq;
                int bestPrey = -1;
                float bestPreyDistSq = ScanRadiusSq;
                int bestThreat = -1;
                float bestThreatDistSq = ThreatRadiusSq;
                int crowding = 0;

                for (int dy = -1; dy <= 1; dy++)
                {
                    int ny = cy + dy;
                    if (ny < 0 || ny >= GridLat) continue;
                    int rowBase = ny * GridLon;
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        int nx = cx + dx;
                        if (nx < 0) nx += GridLon;
                        else if (nx >= GridLon) nx -= GridLon;

                        int cell = rowBase + nx;
                        int start = CellOffsets[cell];
                        int end = CellOffsets[cell + 1];
                        for (int k = start; k < end; k++)
                        {
                            int other = SortedSlots[k];
                            if (other == i) continue;

                            SimTransform oTr = Transforms[other];
                            if ((oTr.Flags & (uint)(SimEntityFlags.Dead | SimEntityFlags.Microbe)) != 0) continue;

                            Vector3 d = oTr.Position - selfPos;
                            float distSq = d.x * d.x + d.y * d.y + d.z * d.z;
                            if (distSq > ScanRadiusSq) continue;

                            if (distSq <= CrowdingRadiusSq) crowding++;

                            SimVitals oV = Vitals[other];
                            if (oV.Hp <= 0f) continue;

                            byte role = oV.RoleKind;
                            if (role == 0)
                            {
                                // 生产者植物
                                if (distSq < bestPlantDistSq)
                                {
                                    bestPlantDistSq = distSq;
                                    bestPlant = other;
                                }
                            }
                            else if (role >= 1 && role <= 4)
                            {
                                float oSize = oV.Size > 0.05f ? oV.Size : 1f;
                                if (oSize <= selfSize * 1.15f && distSq < bestPreyDistSq)
                                {
                                    bestPreyDistSq = distSq;
                                    bestPrey = other;
                                }
                                if ((role == 2 || role == 3) && oSize >= selfSize * 1.25f && distSq < bestThreatDistSq)
                                {
                                    bestThreatDistSq = distSq;
                                    bestThreat = other;
                                }
                            }
                        }
                    }
                }

                Results[i] = new ForagingPerceptionResult
                {
                    NearestPlantSlot = bestPlant,
                    NearestPlantDistSq = bestPlant >= 0 ? bestPlantDistSq : float.PositiveInfinity,
                    NearestPreySlot = bestPrey,
                    NearestPreyDistSq = bestPrey >= 0 ? bestPreyDistSq : float.PositiveInfinity,
                    NearestThreatSlot = bestThreat,
                    NearestThreatDistSq = bestThreat >= 0 ? bestThreatDistSq : float.PositiveInfinity,
                    CrowdingCount = crowding,
                    Valid = 1
                };
            }
        }

        private static NativeArray<ForagingPerceptionResult> _results;
        private static int _lastCount;
        private static float _lastRunTime = -999f;
        private static bool _hookedQuit;

        public static bool IsReady => _results.IsCreated && _lastCount > 0;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatic()
        {
            DisposeAll();
            if (!_hookedQuit)
            {
                _hookedQuit = true;
                Application.quitting += DisposeAll;
            }
        }

        public static void DisposeAll()
        {
            if (_results.IsCreated) _results.Dispose();
            _lastCount = 0;
            _lastRunTime = -999f;
        }

        private static void EnsureCapacity(int needed)
        {
            if (_results.IsCreated && _results.Length >= needed) return;
            int cap = Mathf.Max(1024, needed + (needed >> 1));
            if (_results.IsCreated) _results.Dispose();
            _results = new NativeArray<ForagingPerceptionResult>(cap, Allocator.Persistent);
        }

        /// <summary>按需以 Burst SIMD 并行刷新全星球移动生物的觅食/威胁/拥挤度缓存（~2.5Hz）。</summary>
        public static void UpdateIfNeeded(float gameTime)
        {
            if (WorldAuthority.IsReplica || !SimulationOptimization.Current.multicoreGeneEvaluation) return;
            int count = EntitySimStore.Count;
            if (count < MinEntitiesForBurst || !EntitySimStore.IsCreated) return;

            float interval = count > 1400 ? 0.65f : 0.40f;
            if (gameTime - _lastRunTime < interval) return;
            _lastRunTime = gameTime;

            var planet = EcologyQueries.Planet;
            Vector3 center = planet != null ? planet.transform.position : Vector3.zero;
            EntitySimStore.SyncAllFromManaged();
            SimSpatialAndEventPipeline.RebuildSpatialGridIfNeeded(center);
            if (!SimSpatialAndEventPipeline.IsGridReady) return;

            int activeCount = Mathf.Min(count, SimSpatialAndEventPipeline.LastBuiltCount);
            if (activeCount <= 0) return;

            EnsureCapacity(activeCount);
            var job = new ForagingScanJob
            {
                Transforms = EntitySimStore.Transforms,
                Vitals = EntitySimStore.Vitals,
                CellKeys = SimSpatialAndEventPipeline.CellKeys,
                CellOffsets = SimSpatialAndEventPipeline.CellOffsets,
                SortedSlots = SimSpatialAndEventPipeline.SortedSlots,
                GridLon = SimSpatialAndEventPipeline.GridLon,
                GridLat = SimSpatialAndEventPipeline.GridLat,
                Results = _results
            };
            job.Schedule(activeCount, 32).Complete();
            _lastCount = activeCount;
        }

        public static bool TryReadForagingHint(EntityHandle handle, out ForagingPerceptionResult result)
        {
            result = default;
            if (!IsReady || !EntitySimStore.TryGetDenseSlot(handle, out int slot)) return false;
            if ((uint)slot >= (uint)_lastCount) return false;
            result = _results[slot];
            return result.Valid != 0;
        }

        public static DarwinEntity ResolveManagedTarget(int denseSlot)
            => denseSlot >= 0 ? EntitySimStore.GetManagedByDenseSlot(denseSlot) : null;
    }
}
