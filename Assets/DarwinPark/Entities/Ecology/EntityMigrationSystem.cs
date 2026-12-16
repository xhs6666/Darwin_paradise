using System.Collections.Generic;
using System.Runtime.CompilerServices;
using DarwinPark.Core;
using DarwinPark.Planet;
using UnityEngine;

namespace DarwinPark.Entities.Ecology
{
    /// <summary>
    /// ★ 新增：高竞争区域自动迁徙系统。
    /// 当某区域局部竞争激烈（半径 18m 内邻居数 ≥ 8）时，移动实体自动筛选远端低密度新栖息地发起迁徙；
    /// 配合 IceAgeSystem，冰期期间可跨冻结海冰陆桥迁徙到新大陆。
    /// </summary>
    public static class EntityMigrationSystem
    {
        private sealed class MigrationState
        {
            public bool Active;
            public Vector3 Destination;
            public float NextCheckTime;
            public float ExpireTime;
        }

        private const float CrowdingRadius = 18f;
        private const int CrowdingThreshold = 8;
        private const float CheckIntervalSeconds = 4.5f;
        private const float MigrationDurationSeconds = 50f;
        private const float MinMigrationDist = 42f;
        private const float MaxMigrationDist = 105f;
        private const float ArrivalDistance = 6f;

        private static ConditionalWeakTable<EntityGeneController, MigrationState> _states = new();
        private static readonly List<EntityCoordinate> Scratch = new(64);

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Reset() => _states = new();

        public static bool TryGetDestination(EntityGeneController genes, out Vector3 point)
        {
            point = genes != null ? genes.transform.position : Vector3.zero;
            if (genes == null || genes.Capabilities.BaseMoveSpeed <= 0f || genes.Capabilities.IsMicrobe)
                return false;

            var planet = EcologyQueries.Planet;
            if (planet == null || planet.Data == null) return false;

            float now = ServiceLocator.TryGet<SimulationClock>(out var clock) ? clock.GameTime : Time.time;
            var state = _states.GetOrCreateValue(genes);
            Vector3 pos = genes.transform.position;

            if (state.Active)
            {
                if (now >= state.ExpireTime || (pos - state.Destination).sqrMagnitude <= ArrivalDistance * ArrivalDistance)
                {
                    state.Active = false;
                    state.NextCheckTime = now + CheckIntervalSeconds * 2f;
                    return false;
                }
                point = state.Destination;
                return true;
            }

            if (now < state.NextCheckTime) return false;
            state.NextCheckTime = now + CheckIntervalSeconds;

            // 1) 评估局部竞争密度或极端气候温度压力（StressLevel > 0.6 主动触发避温迁徙）
            var hazard = OptionalComponent.Read<Vitals.EntityEnvironmentHazard>(genes);
            bool thermalEscape = hazard != null && !hazard.IsDrowning && hazard.StressLevel > 0.6f;

            // ★ 优化：复用 EntityPerceptionCache 单次邻域感知快照，避免与避险本能重复查询自身周围 18m 网格。
            var snap = EntityPerceptionCache.Sample(genes, now, evaluateThreats: false, isJuvenile: false, ownSize: 1f);
            int competitors = snap.CrowdingCount;
            if (!thermalEscape && competitors < CrowdingThreshold) return false;

            // 2) 在 6 个候选远端方向中挑选密度最低且可达的新栖息地（冰期允许渡海）
            bool canCrossSea = genes.Capabilities.BaseSwimSpeed > 0f || IceAgeSystem.IsIceAgeActive;
            Vector3 up = (pos - planet.transform.position).normalized;
            Vector3 refAxis = Mathf.Abs(up.y) > 0.92f ? Vector3.right : Vector3.up;
            Vector3 t1 = Vector3.Cross(up, refAxis).normalized;
            Vector3 t2 = Vector3.Cross(up, t1).normalized;

            Vector3 bestPoint = pos;
            int bestNeighbors = int.MaxValue;
            bool found = false;

            float baseAngle = Random.Range(0f, Mathf.PI * 2f);
            for (int i = 0; i < 6; i++)
            {
                float ang = baseAngle + i * (Mathf.PI * 2f / 6f);
                float dist = Random.Range(MinMigrationDist, MaxMigrationDist);
                Vector3 tangent = t1 * Mathf.Cos(ang) + t2 * Mathf.Sin(ang);
                Vector3 dir = (pos - planet.transform.position + tangent * dist).normalized;
                Vector3 cand = EcologyQueries.Surface(planet.transform.position + dir * (planet.radius + planet.heightScale));

                bool submerged = planet.IsSubmerged(cand);
                if (submerged && !canCrossSea) continue;
                if (!canCrossSea && !LandReachability.CanReach(genes, cand)) continue;

                // 若在冰期选中冰面点，顺沿推进到干燥彼岸
                if (submerged && IceAgeSystem.IsIceAgeActive)
                {
                    float waterR = planet.LocalWaterRadius(cand);
                    cand = planet.transform.position + dir * (waterR + 0.35f);
                }

                Scratch.Clear();
                EntityCoordinateGrid.Query(cand, CrowdingRadius, Scratch);
                int candCount = Scratch.Count;
                if (candCount < bestNeighbors)
                {
                    bestNeighbors = candCount;
                    bestPoint = cand;
                    found = true;
                }
            }

            if (!found || (!thermalEscape && bestNeighbors >= competitors - 2)) return false;

            state.Active = true;
            state.Destination = bestPoint;
            state.ExpireTime = now + MigrationDurationSeconds;
            point = bestPoint;
            return true;
        }
    }
}
