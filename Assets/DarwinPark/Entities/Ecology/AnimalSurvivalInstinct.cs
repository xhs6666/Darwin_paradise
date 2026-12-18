using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using DarwinPark.Core;
using DarwinPark.Entities.Stats;
using UnityEngine;

namespace DarwinPark.Entities.Ecology
{
    /// <summary>
    /// ★ 新增：动物自然避险与重伤撤退本能（非人工防误杀，全走真实生物趋利避害）。
    /// 1) 幼年移动动物发现体型大于自己的非亲本移动体进入 8m 警戒圈时，主动反向冲刺逃离，降低幼体夭折率；
    /// 2) 成年移动消费者生命低于 35%（或孕育中生命低于 75%）且附近存在威胁时，主动放弃死斗并撤退休养。
    /// </summary>
    public static class AnimalSurvivalInstinct
    {
        private sealed class FleeState
        {
            public bool Active;
            public Vector3 Destination;
            public float NextCheckTime;
            public float ExpireTime;
        }

        private const float FleeDistance = 16f;
        private const float CheckInterval = 0.65f;
        private const float FleeDuration = 3.2f;

        private static ConditionalWeakTable<EntityGeneController, FleeState> _states = new();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Reset() => _states = new();

        public static bool TryGetFleeDestination(EntityGeneController genes, out Vector3 point, out float speedMultiplier)
        {
            point = genes != null ? genes.transform.position : Vector3.zero;
            speedMultiplier = 1.15f;
            if (genes == null || genes.Capabilities.BaseMoveSpeed <= 0f || genes.Capabilities.IsMicrobe || genes.Capabilities.IsSessilePlant)
                return false;

            var stats = genes.GetComponent<EntityStats>();
            if (stats == null || !stats.TryGet("health", out float hp) || hp <= 0f) return false;
            float maxHp = stats.TryGetMaximum("health", out float mh) && mh > 0f ? mh : 100f;
            float hpRatio = hp / maxHp;

            bool isJuvenile = genes.CurrentAge == AgeState.Infant;
            bool isElderCautious = genes.CurrentAge == AgeState.Elder && hpRatio < 0.65f;
            bool isInjured = hpRatio < 0.35f || (genes.IsGestating && hpRatio < 0.75f) || isElderCautious;
            if (!isJuvenile && !isInjured) return false;
            if (isJuvenile) speedMultiplier = 1.20f;

            float now = ServiceLocator.TryGet<SimulationClock>(out var clock) ? clock.GameTime : Time.time;
            var state = _states.GetOrCreateValue(genes);
            Vector3 pos = genes.transform.position;

            if (state.Active)
            {
                if (now >= state.ExpireTime || (pos - state.Destination).sqrMagnitude < 4f)
                {
                    state.Active = false;
                }
                else
                {
                    point = state.Destination;
                    return true;
                }
            }

            if (now < state.NextCheckTime) return false;
            state.NextCheckTime = now + CheckInterval;

            float ownSize = stats.TryGet("size", out float s) ? s : 1f;

            // ★ 优化：复用 EntityPerceptionCache 单次邻域感知快照，与迁徙模块共享空间查询。
            var snap = EntityPerceptionCache.Sample(genes, now, evaluateThreats: true, isJuvenile: isJuvenile, ownSize: ownSize);
            int threatCount = isInjured ? snap.InjuredThreatCount : snap.JuvenileThreatCount;
            Vector3 threatCenter = isInjured ? snap.InjuredThreatCenter : snap.JuvenileThreatCenter;

            if (threatCount == 0) return false;

            var planet = EcologyQueries.Planet;
            Vector3 away = pos - (threatCenter / threatCount);
            if (planet != null)
            {
                Vector3 up = (pos - planet.transform.position).normalized;
                away = Vector3.ProjectOnPlane(away, up);
                if (away.sqrMagnitude < 1e-4f) away = Vector3.Cross(up, Vector3.right);
                away.Normalize();
                Vector3 destDir = (pos - planet.transform.position + away * FleeDistance).normalized;
                point = EcologyQueries.Surface(planet.transform.position + destDir * (planet.radius + planet.heightScale));
            }
            else
            {
                point = pos + away.normalized * FleeDistance;
            }

            state.Active = true;
            state.Destination = point;
            state.ExpireTime = now + FleeDuration;
            return true;
        }
    }
}
