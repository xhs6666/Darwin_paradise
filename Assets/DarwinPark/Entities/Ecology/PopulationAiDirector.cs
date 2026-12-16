using System;
using System.Collections.Generic;
using DarwinPark.Core;
using UnityEngine;

namespace DarwinPark.Entities.Ecology
{
    public enum PopulationAiState
    {
        Develop = 0,
        Patrol = 1,
        ExpandWar = 2,
        DefendWar = 3,
        Retreat = 4
    }

    /// <summary>
    /// ★ 新增：AI 控制种群五态宏观战略大脑（每 2.5s 低频刷新，零逐帧开销）。
    /// 负责评估领地竞争宣战、战时集火反击、20% 战损收缩撤退；自动跳过玩家所属种群，不干扰玩家 RTS 微操。
    /// </summary>
    public sealed class PopulationAiDirector : MonoBehaviour
    {
        private const float TickIntervalSeconds = 2.5f;
        private const float BorderFrictionDistance = 55f;

        private readonly List<PopulationSummary> _summaries = new(24);
        private readonly List<PopulationWarRecord> _wars = new(8);
        private readonly Dictionary<string, PopulationAiState> _states = new(StringComparer.Ordinal);
        private float _nextTick;

        public PopulationAiState GetState(string groupId)
            => !string.IsNullOrEmpty(groupId) && _states.TryGetValue(groupId, out var st) ? st : PopulationAiState.Develop;

        private void Update()
        {
            if (WorldAuthority.IsReplica || !WorldRuntimeGate.Ready || WorldRuntimeGate.Loading) return;
            float now = ServiceLocator.TryGet<SimulationClock>(out var clock) ? clock.GameTime : Time.time;
            if (now < _nextTick) return;
            _nextTick = now + TickIntervalSeconds;

            TickAiPopulations();
        }

        private void TickAiPopulations()
        {
            PopulationDiplomacyManager.CollectPopulationSummaries(_summaries);
            if (_summaries.Count == 0) return;

            for (int i = 0; i < _summaries.Count; i++)
            {
                var pop = _summaries[i];
                if (pop == null || pop.IsPlayerPopulation || pop.MemberCount < 2) continue;

                PopulationDiplomacyManager.GetActiveWarsFor(pop.GroupId, _wars);
                if (_wars.Count > 0)
                {
                    // 检查是否处于战损收缩/请求投降态
                    bool retreating = false;
                    for (int w = 0; w < _wars.Count; w++)
                    {
                        if (string.Equals(_wars[w].PendingSurrenderFrom, pop.GroupId, StringComparison.Ordinal)
                            || _wars[w].LossRatioOf(pop.GroupId) >= PopulationDiplomacyManager.SurrenderLossThreshold)
                        {
                            retreating = true;
                            break;
                        }
                    }

                    if (retreating)
                    {
                        _states[pop.GroupId] = PopulationAiState.Retreat;
                        IssueRetreatToCenter(pop);
                    }
                    else
                    {
                        _states[pop.GroupId] = PopulationAiState.DefendWar;
                        // 集结本群空闲战斗单位向主要交战方发起协同反击
                        PopulationDiplomacyManager.RallyPopulationAttack(pop.GroupId, _wars[0].OpponentOf(pop.GroupId));
                    }
                    continue;
                }

                // 和平态评估：休养发展 vs 领地警戒 vs 扩张宣战
                if (pop.CombatantCount < 6 || pop.AvgHealthRatio < 0.75f || pop.AvgNutrientRatio < 0.45f)
                {
                    _states[pop.GroupId] = PopulationAiState.Develop;
                    continue;
                }

                // 寻找附近领地冲突且兵力弱于我方的邻群（单个 AI 种群一次最多宣战 1 个目标）
                PopulationSummary bestTarget = null;
                float bestDistSq = BorderFrictionDistance * BorderFrictionDistance;
                for (int j = 0; j < _summaries.Count; j++)
                {
                    if (i == j) continue;
                    var other = _summaries[j];
                    if (other == null || other.MemberCount < 2) continue;
                    if (PopulationDiplomacyManager.IsInTruce(pop.GroupId, other.GroupId)) continue;
                    if (pop.TotalCombatPower < other.TotalCombatPower * 1.15f) continue;

                    float dSq = (other.CenterPosition - pop.CenterPosition).sqrMagnitude;
                    if (dSq < bestDistSq)
                    {
                        bestDistSq = dSq;
                        bestTarget = other;
                    }
                }

                if (bestTarget != null)
                {
                    _states[pop.GroupId] = PopulationAiState.ExpandWar;
                    PopulationDiplomacyManager.DeclareWar(pop.GroupId, bestTarget.GroupId, rallyInitiator: true);
                }
                else
                {
                    _states[pop.GroupId] = PopulationAiState.Patrol;
                }
            }
        }

        private static void IssueRetreatToCenter(PopulationSummary pop)
        {
            var members = PopulationBehavior.RegisteredMembers;
            for (int i = 0; i < members.Count; i++)
            {
                var pb = members[i];
                if (pb == null || !pb.Active || !string.Equals(pb.GroupId, pop.GroupId, StringComparison.Ordinal)) continue;
                var e = pb.GetComponent<DarwinEntity>();
                if (e == null || !EcologyQueries.Alive(e)) continue;
                var rts = OptionalComponent.Read<RtsOrderController>(e);
                if (rts != null && rts.State.active && rts.State.kind == RtsOrderKind.Attack)
                {
                    rts.Issue(RtsOrderKind.Move, pop.CenterPosition);
                }
            }
        }
    }
}
