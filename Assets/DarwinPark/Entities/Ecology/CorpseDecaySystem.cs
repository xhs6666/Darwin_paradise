using System.Collections.Generic;
using DarwinPark.Core;
using UnityEngine;

namespace DarwinPark.Entities.Ecology
{
    /// <summary>
    /// ★ 新增：尸体与无主能量果自然腐败系统。
    /// 按游戏模拟时间持续衰减无人领取尸体的能量，能量耗尽后自动腐化清除，
    /// 解决长时运行尸体无限累积拖累帧率的问题。
    /// </summary>
    public static class CorpseDecaySystem
    {
        private const float TickInterval = 2.0f;            // 每 2 模拟秒结算一次腐败，低开销
        private const float CorpseDecayPerSecond = 0.14f;   // 尸体自然腐败速率（约 12~35 游戏天腐尽）
        private const float FruitDecayPerSecond = 0.06f;    // 无主掉落果实/能量块缓慢腐败速率
        private const float MinSurvivingEnergy = 0.15f;

        private static float _accumulatedDt;
        private static readonly List<ColonyResource> Snapshot = new(256);

        public static long DecayedCount { get; private set; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Reset()
        {
            _accumulatedDt = 0f;
            DecayedCount = 0;
            Snapshot.Clear();
        }

        public static void Advance(float dt)
        {
            if (dt <= 0f || WorldAuthority.IsReplica) return;
            _accumulatedDt += dt;
            if (_accumulatedDt < TickInterval) return;

            float step = _accumulatedDt;
            _accumulatedDt = 0f;

            Snapshot.Clear();
            foreach (var r in ColonyResource.All)
            {
                if (r != null && r.State != null) Snapshot.Add(r);
            }

            // ★ 适配：240 资源软上限改为可开关规则（GameplayTuning.resourceSoftCapEnabled / resourceSoftCap）。
            var tuning = GameplayTuning.Current;
            int softCap = Mathf.Max(1, tuning.resourceSoftCap);
            float overflowMult = tuning.resourceSoftCapEnabled && Snapshot.Count > softCap
                ? 1f + (Snapshot.Count - softCap) / 80f
                : 1f;

            for (int i = 0; i < Snapshot.Count; i++)
            {
                var r = Snapshot[i];
                if (r == null || !r.isActiveAndEnabled || r.State == null || r.HasLiveClaim) continue;

                float rate = 0f;
                if (r.State.kind == ColonyResourceKind.Corpse)
                    rate = CorpseDecayPerSecond * overflowMult;
                else if (r.State.kind == ColonyResourceKind.Energy && string.IsNullOrEmpty(r.State.group))
                    rate = FruitDecayPerSecond * overflowMult;
                else
                    continue;

                r.State.energy -= rate * step;
                if (r.State.energy <= MinSurvivingEnergy)
                {
                    r.Remove();
                    DecayedCount++;
                }
            }
            Snapshot.Clear();
        }
    }
}
