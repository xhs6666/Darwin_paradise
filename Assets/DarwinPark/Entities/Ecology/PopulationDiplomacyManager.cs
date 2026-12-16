using System;
using System.Collections.Generic;
using DarwinPark.Core;
using DarwinPark.Entities.Stats;
using UnityEngine;

namespace DarwinPark.Entities.Ecology
{
    public enum PopulationDiplomaticState
    {
        Peace = 0,
        AtWar = 1,
        Truce = 2
    }

    public sealed class PopulationWarRecord
    {
        public string GroupA;
        public string GroupB;
        public PopulationDiplomaticState State;
        public float StartTime;
        public float TruceUntil;
        public int InitialCountA;
        public int InitialCountB;
        public int CasualtiesA;
        public int CasualtiesB;
        public string PendingSurrenderFrom; // 非空表示该方正在向对方请求投降
        public float LastSurrenderRequestTimeA = -999f;
        public float LastSurrenderRequestTimeB = -999f;
        public string LastEventNote = "";

        public bool Involves(string groupId)
            => !string.IsNullOrEmpty(groupId) && (string.Equals(GroupA, groupId, StringComparison.Ordinal) || string.Equals(GroupB, groupId, StringComparison.Ordinal));

        public string OpponentOf(string groupId)
            => string.Equals(GroupA, groupId, StringComparison.Ordinal) ? GroupB : GroupA;

        public float LossRatioOf(string groupId)
        {
            if (string.Equals(GroupA, groupId, StringComparison.Ordinal))
                return CasualtiesA / (float)Mathf.Max(1, InitialCountA);
            return CasualtiesB / (float)Mathf.Max(1, InitialCountB);
        }

        public int CasualtiesOf(string groupId)
            => string.Equals(GroupA, groupId, StringComparison.Ordinal) ? CasualtiesA : CasualtiesB;

        public int InitialCountOf(string groupId)
            => string.Equals(GroupA, groupId, StringComparison.Ordinal) ? InitialCountA : InitialCountB;
    }

    public sealed class PopulationSummary
    {
        public string GroupId;
        public string DisplayName;
        public int MemberCount;
        public int CombatantCount;
        public float TotalCombatPower;
        public float AvgHealthRatio;
        public float AvgNutrientRatio;
        public float AvgAttack;
        public Vector3 CenterPosition;
        public int CumulativeKills;
        public int WarsWon;
        public bool IsPlayerPopulation;
    }

    /// <summary>
    /// ★ 新增：种群战争、自动反击、20% 战损自动投降请求与 AI 形势裁决总控。
    /// </summary>
    public static class PopulationDiplomacyManager
    {
        public const float CounterAttackRadius = 28f;
        public const float SurrenderLossThreshold = 0.20f;
        public const float SurrenderCooldownSeconds = 45f;
        public const float TruceDurationSeconds = 90f;

        private static readonly Dictionary<string, PopulationWarRecord> Relations = new(StringComparer.Ordinal);
        private static readonly Dictionary<string, int> GroupKills = new(StringComparer.Ordinal);
        private static readonly Dictionary<string, int> GroupWarsWon = new(StringComparer.Ordinal);
        private static readonly Dictionary<string, string> GroupDisplayNames = new(StringComparer.Ordinal);
        // ★ 架构优化：复用汇总字典与对象池，消除 CollectPopulationSummaries 定时/每帧 GC 分配。
        private static readonly Dictionary<string, PopulationSummary> SummaryMapScratch = new(32, StringComparer.Ordinal);
        private static readonly List<PopulationSummary> SummaryPool = new(32);
        private static int _playerLineageKills;
        private static int _playerSurrendersForced;

        public static int PlayerLineageKills => _playerLineageKills;
        public static int PlayerSurrendersForced => _playerSurrendersForced;
        public static string LastDiplomacyToast { get; private set; } = "";
        public static float LastDiplomacyToastUntil { get; private set; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetOnReload() => ClearAll();

        public static void ClearAll()
        {
            Relations.Clear();
            GroupKills.Clear();
            GroupWarsWon.Clear();
            GroupDisplayNames.Clear();
            _playerLineageKills = 0;
            _playerSurrendersForced = 0;
            LastDiplomacyToast = "";
            LastDiplomacyToastUntil = 0f;
        }

        private static float Now => ServiceLocator.TryGet<SimulationClock>(out var clock) ? clock.GameTime : Time.time;

        private static string PairKey(string a, string b)
            => string.CompareOrdinal(a, b) <= 0 ? (a + "|" + b) : (b + "|" + a);

        public static void PushToast(string message, float duration = 4.5f)
        {
            if (string.IsNullOrEmpty(message)) return;
            LastDiplomacyToast = message;
            LastDiplomacyToastUntil = Time.unscaledTime + duration;
        }

        public static string GetPopulationGroupId(DarwinEntity entity)
        {
            if (entity == null) return "";
            var pop = OptionalComponent.Read<PopulationBehavior>(entity);
            if (pop != null && pop.Active && !string.IsNullOrEmpty(pop.GroupId))
                return pop.GroupId;
            var ant = OptionalComponent.Read<AntColonyMember>(entity);
            if (ant != null && ant.Active && !string.IsNullOrEmpty(ant.GroupId))
                return ant.GroupId;
            return "";
        }

        public static string GetPlayerPopulationGroupId()
        {
            var primary = PlayerLineageTracker.FindAliveEntity(PlayerLineageTracker.PrimaryEntityHexId);
            if (primary != null)
            {
                string g = GetPopulationGroupId(primary);
                if (!string.IsNullOrEmpty(g)) return g;
            }
            return "";
        }

        public static int GetGroupKills(string groupId)
            => !string.IsNullOrEmpty(groupId) && GroupKills.TryGetValue(groupId, out int k) ? k : 0;

        public static int GetGroupWarsWon(string groupId)
            => !string.IsNullOrEmpty(groupId) && GroupWarsWon.TryGetValue(groupId, out int w) ? w : 0;

        public static PopulationWarRecord GetRelation(string groupA, string groupB)
        {
            if (string.IsNullOrEmpty(groupA) || string.IsNullOrEmpty(groupB) || string.Equals(groupA, groupB, StringComparison.Ordinal))
                return null;
            if (!Relations.TryGetValue(PairKey(groupA, groupB), out var rec))
                return null;
            if (rec.State == PopulationDiplomaticState.Truce && Now >= rec.TruceUntil)
                rec.State = PopulationDiplomaticState.Peace;
            return rec;
        }

        public static bool AreAtWar(string groupA, string groupB)
        {
            var rec = GetRelation(groupA, groupB);
            return rec != null && rec.State == PopulationDiplomaticState.AtWar;
        }

        public static bool IsInTruce(string groupA, string groupB)
        {
            var rec = GetRelation(groupA, groupB);
            return rec != null && rec.State == PopulationDiplomaticState.Truce && Now < rec.TruceUntil;
        }

        public static int CountActiveWarsFor(string groupId, out int pendingIncomingSurrenders)
        {
            pendingIncomingSurrenders = 0;
            if (string.IsNullOrEmpty(groupId)) return 0;
            int wars = 0;
            float now = Now;
            foreach (var rec in Relations.Values)
            {
                if (rec.State == PopulationDiplomaticState.Truce && now >= rec.TruceUntil)
                    rec.State = PopulationDiplomaticState.Peace;
                if (rec.State != PopulationDiplomaticState.AtWar || !rec.Involves(groupId)) continue;
                wars++;
                if (!string.IsNullOrEmpty(rec.PendingSurrenderFrom) && !string.Equals(rec.PendingSurrenderFrom, groupId, StringComparison.Ordinal))
                    pendingIncomingSurrenders++;
            }
            return wars;
        }

        public static void GetActiveWarsFor(string groupId, List<PopulationWarRecord> results)
        {
            results.Clear();
            if (string.IsNullOrEmpty(groupId)) return;
            foreach (var rec in Relations.Values)
            {
                if (rec.State == PopulationDiplomaticState.AtWar && rec.Involves(groupId))
                    results.Add(rec);
            }
        }

        /// <summary>采集当前全星球所有活跃种群的实时兵力、战力与击杀汇总（零 GC 复用池）。</summary>
        public static void CollectPopulationSummaries(List<PopulationSummary> results)
        {
            results.Clear();
            SummaryMapScratch.Clear();
            int poolUsed = 0;
            string playerGroup = GetPlayerPopulationGroupId();

            var members = PopulationBehavior.RegisteredMembers;
            for (int i = 0; i < members.Count; i++)
            {
                var pb = members[i];
                if (pb == null || !pb.Active || string.IsNullOrEmpty(pb.GroupId)) continue;
                var entity = pb.GetComponent<DarwinEntity>();
                if (entity == null || !EcologyQueries.Alive(entity) || entity.Genes == null) continue;

                string gid = pb.GroupId;
                if (!SummaryMapScratch.TryGetValue(gid, out var sum))
                {
                    if (!GroupDisplayNames.TryGetValue(gid, out string disp) || string.IsNullOrEmpty(disp))
                    {
                        disp = string.IsNullOrWhiteSpace(entity.DisplayName) ? ("种群 " + gid.Substring(0, Math.Min(4, gid.Length))) : (entity.DisplayName + "种群");
                        GroupDisplayNames[gid] = disp;
                    }
                    if (poolUsed < SummaryPool.Count)
                    {
                        sum = SummaryPool[poolUsed++];
                    }
                    else
                    {
                        sum = new PopulationSummary();
                        SummaryPool.Add(sum);
                        poolUsed++;
                    }
                    sum.GroupId = gid;
                    sum.DisplayName = disp;
                    sum.MemberCount = 0;
                    sum.CombatantCount = 0;
                    sum.TotalCombatPower = 0f;
                    sum.AvgHealthRatio = 0f;
                    sum.AvgNutrientRatio = 0f;
                    sum.AvgAttack = 0f;
                    sum.CenterPosition = Vector3.zero;
                    sum.CumulativeKills = 0;
                    sum.WarsWon = 0;
                    sum.IsPlayerPopulation = !string.IsNullOrEmpty(playerGroup) && string.Equals(gid, playerGroup, StringComparison.Ordinal);
                    SummaryMapScratch[gid] = sum;
                }

                sum.MemberCount++;
                sum.CenterPosition += entity.transform.position;

                float atk = entity.Genes.GetAttribute("attack");
                float spd = entity.Genes.GetAttribute("moveSpeed");
                var stats = entity.GetComponent<EntityStats>();
                float hp = stats != null && stats.TryGet("health", out float h) ? h : 50f;
                float maxHp = stats != null && stats.TryGetMaximum("health", out float mh) && mh > 0f ? mh : 100f;
                float nut = stats != null && stats.TryGet("nutrient", out float n) ? n : 10f;
                float maxNut = stats != null && stats.TryGetMaximum("nutrient", out float mn) && mn > 0f ? mn : 20f;
                float size = stats != null && stats.TryGet("size", out float s) ? s : 1f;

                sum.AvgHealthRatio += Mathf.Clamp01(hp / maxHp);
                sum.AvgNutrientRatio += Mathf.Clamp01(nut / maxNut);
                sum.AvgAttack += atk;

                bool isCombatant = IsCombatUnit(entity);
                if (isCombatant) sum.CombatantCount++;
                sum.TotalCombatPower += (atk * 2.2f + maxHp * 0.25f) * Mathf.Clamp(size, 0.5f, 3f);
            }

            foreach (var sum in SummaryMapScratch.Values)
            {
                if (sum.MemberCount > 0)
                {
                    sum.CenterPosition /= sum.MemberCount;
                    sum.AvgHealthRatio /= sum.MemberCount;
                    sum.AvgNutrientRatio /= sum.MemberCount;
                    sum.AvgAttack /= sum.MemberCount;
                }
                sum.CumulativeKills = GetGroupKills(sum.GroupId);
                sum.WarsWon = GetGroupWarsWon(sum.GroupId);
                results.Add(sum);
            }
            SummaryMapScratch.Clear();
        }

        public static bool IsCombatUnit(DarwinEntity entity)
        {
            if (entity == null || !EcologyQueries.Alive(entity) || entity.Genes == null) return false;
            if (entity.Genes.CurrentAge == AgeState.Infant || entity.Genes.IsIncubating) return false;
            if (entity.Genes.GetAttribute("attack") <= 0.1f || entity.Genes.GetAttribute("moveSpeed") <= 0.05f) return false;
            return true;
        }

        public static int CountGroupAlive(string groupId)
        {
            if (string.IsNullOrEmpty(groupId)) return 0;
            int count = 0;
            var members = PopulationBehavior.RegisteredMembers;
            for (int i = 0; i < members.Count; i++)
            {
                var pb = members[i];
                if (pb != null && pb.Active && string.Equals(pb.GroupId, groupId, StringComparison.Ordinal))
                    count++;
            }
            return count;
        }

        /// <summary>
        /// 实体受击回调：触发受害者所属种群 28m 内战斗单位自动反击，并在两支种群冲突时自动进入交战态。
        /// </summary>
        public static void OnEntityAttacked(DarwinEntity victim, DarwinEntity attacker, float actualDamage)
        {
            if (victim == null || attacker == null || actualDamage <= 0f || WorldAuthority.IsReplica) return;
            if (!EcologyQueries.Alive(attacker)) return;

            string victimGroup = GetPopulationGroupId(victim);
            if (string.IsNullOrEmpty(victimGroup)) return;

            string attackerGroup = GetPopulationGroupId(attacker);
            if (string.Equals(victimGroup, attackerGroup, StringComparison.Ordinal)) return;

            // 1) 受害者同种群 28m 内空闲战斗单位自动反击攻击者
            TriggerAlliedCounterAttack(victimGroup, victim.transform.position, attacker);

            // 2) 若双方均为种群成员，自动确立/刷新交战状态
            if (!string.IsNullOrEmpty(attackerGroup))
                EnsureWarStarted(victimGroup, attackerGroup, "成员遇袭触发反击交战");
        }

        private static void TriggerAlliedCounterAttack(string defenderGroup, Vector3 incidentPos, DarwinEntity attacker)
        {
            float radSq = CounterAttackRadius * CounterAttackRadius;
            var members = PopulationBehavior.RegisteredMembers;
            int rallied = 0;
            for (int i = 0; i < members.Count && rallied < 8; i++)
            {
                var pb = members[i];
                if (pb == null || !pb.Active || !string.Equals(pb.GroupId, defenderGroup, StringComparison.Ordinal))
                    continue;
                var ally = pb.GetComponent<DarwinEntity>();
                if (ally == null || !IsCombatUnit(ally)) continue;
                if ((ally.transform.position - incidentPos).sqrMagnitude > radSq) continue;

                // 若玩家正手动对该单位下达强制移动/停止指令，则尊重玩家微操不覆盖
                var rts = OptionalComponent.Read<RtsOrderController>(ally);
                if (rts != null && rts.State.active && (rts.State.kind == RtsOrderKind.Move || rts.State.kind == RtsOrderKind.Stop))
                    continue;

                if (!EcologyMotion.CanHunt(ally.Genes, attacker)) continue;
                rts = RtsOrderController.Ensure(ally);
                if (rts.Issue(RtsOrderKind.Attack, attacker.transform.position, attacker))
                    rallied++;
            }
        }

        /// <summary>实体死亡回调：记录击杀数、更新战争战损，达到 20% 战损时自动触发投降请求。</summary>
        public static void OnEntityKilled(DarwinEntity victim, DarwinEntity attacker)
        {
            if (victim == null || attacker == null || WorldAuthority.IsReplica) return;

            string victimGroup = GetPopulationGroupId(victim);
            string attackerGroup = GetPopulationGroupId(attacker);

            // 1) 累计击杀数（用于「我无敌了」胜利判定与战力榜，仅统计动物类敌对击杀）
            bool victimIsAnimal = victim.Genes != null && !victim.Genes.Capabilities.IsSessilePlant && !victim.Genes.Capabilities.IsMicrobe;
            if (victimIsAnimal && !string.Equals(victimGroup, attackerGroup, StringComparison.Ordinal))
            {
                if (!string.IsNullOrEmpty(attackerGroup))
                    GroupKills[attackerGroup] = GetGroupKills(attackerGroup) + 1;

                string playerGroup = GetPlayerPopulationGroupId();
                if ((!string.IsNullOrEmpty(playerGroup) && string.Equals(attackerGroup, playerGroup, StringComparison.Ordinal))
                    || attacker.HasTrait("survival_lineage"))
                {
                    _playerLineageKills++;
                }
            }

            if (string.IsNullOrEmpty(victimGroup)) return;

            // 2) 更新所有涉及受害者种群的活跃战争战损
            foreach (var rec in Relations.Values)
            {
                if (rec.State != PopulationDiplomaticState.AtWar || !rec.Involves(victimGroup))
                    continue;

                // 若击杀者属于另一交战方，或交战期间非自然死亡，均计入该方战损
                if (!string.IsNullOrEmpty(attackerGroup) && !string.Equals(attackerGroup, rec.OpponentOf(victimGroup), StringComparison.Ordinal))
                    continue;

                if (string.Equals(rec.GroupA, victimGroup, StringComparison.Ordinal))
                    rec.CasualtiesA++;
                else
                    rec.CasualtiesB++;

                CheckAutoSurrenderThreshold(rec, victimGroup);
            }
        }

        private static void CheckAutoSurrenderThreshold(PopulationWarRecord war, string losingGroup)
        {
            if (war == null || war.State != PopulationDiplomaticState.AtWar) return;
            float lossRatio = war.LossRatioOf(losingGroup);
            if (lossRatio < SurrenderLossThreshold) return;

            float now = Now;
            bool isA = string.Equals(war.GroupA, losingGroup, StringComparison.Ordinal);
            float lastReq = isA ? war.LastSurrenderRequestTimeA : war.LastSurrenderRequestTimeB;
            if (now - lastReq < SurrenderCooldownSeconds) return;

            if (isA) war.LastSurrenderRequestTimeA = now;
            else war.LastSurrenderRequestTimeB = now;

            string opponent = war.OpponentOf(losingGroup);
            string playerGroup = GetPlayerPopulationGroupId();

            // 若受损方是玩家种群：仅提醒不强制投降
            if (!string.IsNullOrEmpty(playerGroup) && string.Equals(losingGroup, playerGroup, StringComparison.Ordinal))
            {
                war.LastEventNote = $"我方战损已达 {lossRatio * 100f:F0}%，可在战斗界面随时请求停战";
                PushToast(war.LastEventNote);
                return;
            }

            // 受损方是 AI 种群：自动发起请求投降
            war.PendingSurrenderFrom = losingGroup;
            if (!string.IsNullOrEmpty(playerGroup) && string.Equals(opponent, playerGroup, StringComparison.Ordinal))
            {
                string loserName = GetGroupName(losingGroup);
                war.LastEventNote = $"「{loserName}」战损达 {lossRatio * 100f:F0}%，已向我方请求投降！";
                PushToast(war.LastEventNote, 6f);
                return;
            }

            // 对手同样是 AI 种群：由 AI 形势评估函数裁决
            bool accepted = EvaluateAiSurrenderAcceptance(opponent, losingGroup, war, out string reason);
            if (accepted)
            {
                ConcludeTruce(war, winnerGroup: opponent, loserGroup: losingGroup, $"AI 同意停战：{reason}");
            }
            else
            {
                war.PendingSurrenderFrom = "";
                war.LastEventNote = $"AI 拒绝投降：{reason}";
            }
        }

        /// <summary>主动宣战（玩家在战斗界面点击「发起战斗」或 AI 战略大脑宣战）。</summary>
        public static PopulationWarRecord DeclareWar(string initiatorGroup, string targetGroup, bool rallyInitiator = true)
        {
            var war = EnsureWarStarted(initiatorGroup, targetGroup, "主动发起种群战斗");
            if (war != null && rallyInitiator)
                RallyPopulationAttack(initiatorGroup, targetGroup);
            return war;
        }

        public static PopulationWarRecord EnsureWarStarted(string groupA, string groupB, string note)
        {
            if (string.IsNullOrEmpty(groupA) || string.IsNullOrEmpty(groupB) || string.Equals(groupA, groupB, StringComparison.Ordinal))
                return null;

            string key = PairKey(groupA, groupB);
            if (!Relations.TryGetValue(key, out var rec))
            {
                rec = new PopulationWarRecord { GroupA = groupA, GroupB = groupB };
                Relations[key] = rec;
            }

            if (rec.State != PopulationDiplomaticState.AtWar)
            {
                rec.State = PopulationDiplomaticState.AtWar;
                rec.StartTime = Now;
                rec.InitialCountA = Mathf.Max(1, CountGroupAlive(rec.GroupA));
                rec.InitialCountB = Mathf.Max(1, CountGroupAlive(rec.GroupB));
                rec.CasualtiesA = 0;
                rec.CasualtiesB = 0;
                rec.PendingSurrenderFrom = "";
                rec.LastEventNote = note ?? "";

                string playerGroup = GetPlayerPopulationGroupId();
                if (!string.IsNullOrEmpty(playerGroup) && rec.Involves(playerGroup))
                    PushToast($"与「{GetGroupName(rec.OpponentOf(playerGroup))}」爆发种群战斗！");
            }
            return rec;
        }

        /// <summary>玩家主动向交战中的敌对种群发起「请求停止战斗」。</summary>
        public static bool RequestPeace(string requesterGroup, string opponentGroup, out string feedback)
        {
            feedback = "双方当前未处于交战状态";
            var war = GetRelation(requesterGroup, opponentGroup);
            if (war == null || war.State != PopulationDiplomaticState.AtWar) return false;

            bool accepted = EvaluateAiSurrenderAcceptance(opponentGroup, requesterGroup, war, out string reason);
            if (accepted)
            {
                ConcludeTruce(war, winnerGroup: opponentGroup, loserGroup: requesterGroup, $"对方同意停战：{reason}");
                feedback = $"对方同意停止战斗（{reason}），进入 {TruceDurationSeconds:F0} 秒休战期。";
                PushToast(feedback, 5f);
                return true;
            }
            else
            {
                war.LastEventNote = $"对方拒绝停战：{reason}";
                feedback = $"对方拒绝停战（{reason}），战斗继续！";
                PushToast(feedback, 5f);
                return false;
            }
        }

        /// <summary>玩家回应敌方 AI 发来的投降请求。</summary>
        public static void RespondToSurrender(string playerGroup, string surrenderingGroup, bool accept)
        {
            var war = GetRelation(playerGroup, surrenderingGroup);
            if (war == null || war.State != PopulationDiplomaticState.AtWar) return;

            if (accept)
            {
                _playerSurrendersForced++;
                ConcludeTruce(war, winnerGroup: playerGroup, loserGroup: surrenderingGroup, "我方接受对方投降，进入休战期");
                PushToast($"已接受「{GetGroupName(surrenderingGroup)}」投降，进入 {TruceDurationSeconds:F0} 秒停战期！", 5f);
            }
            else
            {
                war.PendingSurrenderFrom = "";
                war.LastEventNote = "我方拒绝投降，继续战斗";
                PushToast($"已拒绝「{GetGroupName(surrenderingGroup)}」的投降请求！");
            }
        }

        private static void ConcludeTruce(PopulationWarRecord war, string winnerGroup, string loserGroup, string note)
        {
            war.State = PopulationDiplomaticState.Truce;
            war.TruceUntil = Now + TruceDurationSeconds;
            war.PendingSurrenderFrom = "";
            war.LastEventNote = note;
            if (!string.IsNullOrEmpty(winnerGroup))
                GroupWarsWon[winnerGroup] = GetGroupWarsWon(winnerGroup) + 1;

            // 停战后清除双方针对彼此的 RTS 攻击指令，避免停战后继续互咬
            ClearCrossGroupAttackOrders(war.GroupA, war.GroupB);
        }

        private static void ClearCrossGroupAttackOrders(string groupA, string groupB)
        {
            var members = PopulationBehavior.RegisteredMembers;
            for (int i = 0; i < members.Count; i++)
            {
                var pb = members[i];
                if (pb == null || !pb.Active) continue;
                bool inA = string.Equals(pb.GroupId, groupA, StringComparison.Ordinal);
                bool inB = string.Equals(pb.GroupId, groupB, StringComparison.Ordinal);
                if (!inA && !inB) continue;
                var rts = OptionalComponent.Read<RtsOrderController>(pb);
                if (rts != null && rts.State.active && rts.State.kind == RtsOrderKind.Attack)
                {
                    var target = EcologyIdentity.Find(rts.State.target);
                    string tg = GetPopulationGroupId(target);
                    if ((inA && string.Equals(tg, groupB, StringComparison.Ordinal)) || (inB && string.Equals(tg, groupA, StringComparison.Ordinal)))
                        rts.State.active = false;
                }
            }
        }

        /// <summary>
        /// AI 形势评估模型：根据自身战损、实力对比、饥饿压力、物种攻击倾向与战果满足度决定是否同意停战/投降。
        /// </summary>
        public static bool EvaluateAiSurrenderAcceptance(string aiGroup, string enemyGroup, PopulationWarRecord war, out string reason)
        {
            var summaries = new List<PopulationSummary>(16);
            CollectPopulationSummaries(summaries);
            PopulationSummary aiSum = null, enemySum = null;
            for (int i = 0; i < summaries.Count; i++)
            {
                if (string.Equals(summaries[i].GroupId, aiGroup, StringComparison.Ordinal)) aiSum = summaries[i];
                else if (string.Equals(summaries[i].GroupId, enemyGroup, StringComparison.Ordinal)) enemySum = summaries[i];
            }

            if (aiSum == null || aiSum.MemberCount == 0) { reason = "对方种群已溃散"; return true; }

            float aiLoss = war.LossRatioOf(aiGroup);
            float enemyLoss = war.LossRatioOf(enemyGroup);
            float duration = Mathf.Max(0f, Now - war.StartTime);

            // 1) 自身疲惫与战损
            float wFatigue = aiLoss * 80f + Mathf.Min(35f, duration * 0.25f);
            // 2) 双方综合战力比（敌强我弱加正分，我方碾压扣负分）
            float ratio = (enemySum != null ? enemySum.TotalCombatPower : 1f) / Mathf.Max(1f, aiSum.TotalCombatPower);
            float wBalance = Mathf.Clamp((ratio - 1f) * 55f, -35f, 40f);
            // 3) 群内饥饿压力
            float wHunger = aiSum.AvgNutrientRatio < 0.40f ? (aiSum.AvgAttack > 18f ? -20f : 28f) : 0f;
            // 4) 物种攻击倾向（温和 vs 好战）
            float wTemperament = aiSum.AvgAttack < 12f ? 25f : (aiSum.AvgAttack > 22f ? -20f : 5f);
            // 5) 战果满足度
            float wOverkill = enemyLoss >= 0.35f ? 25f : 0f;

            float score = wFatigue + wBalance + wHunger + wTemperament + wOverkill;
            if (score >= 0f)
            {
                if (wFatigue >= 28f) reason = "对方战损疲惫，愿意休战";
                else if (wBalance >= 15f) reason = "对方评估兵力劣势，同意停战";
                else if (wOverkill > 0f) reason = "对方已取得优势，接受停战";
                else reason = "对方倾向休养生息";
                return true;
            }
            else
            {
                if (wBalance <= -18f) reason = "对方兵力占优，拒绝停战";
                else if (wHunger < 0f) reason = "对方极度饥饿，拒绝停火";
                else reason = "对方好战倾向强，战意未消";
                return false;
            }
        }

        /// <summary>集结指定种群的战斗单位向目标种群推进发起攻击。</summary>
        public static int RallyPopulationAttack(string attackerGroup, string targetGroup)
        {
            if (string.IsNullOrEmpty(attackerGroup) || string.IsNullOrEmpty(targetGroup)) return 0;
            var targets = new List<DarwinEntity>(16);
            var members = PopulationBehavior.RegisteredMembers;
            for (int i = 0; i < members.Count; i++)
            {
                var pb = members[i];
                if (pb == null || !pb.Active || !string.Equals(pb.GroupId, targetGroup, StringComparison.Ordinal)) continue;
                var e = pb.GetComponent<DarwinEntity>();
                if (e != null && EcologyQueries.Alive(e)) targets.Add(e);
            }
            if (targets.Count == 0) return 0;

            int sent = 0;
            for (int i = 0; i < members.Count; i++)
            {
                var pb = members[i];
                if (pb == null || !pb.Active || !string.Equals(pb.GroupId, attackerGroup, StringComparison.Ordinal)) continue;
                var ally = pb.GetComponent<DarwinEntity>();
                if (ally == null || !IsCombatUnit(ally)) continue;

                // 为每名战斗单位挑选最近的敌方目标
                DarwinEntity bestTarget = null;
                float bestDistSq = float.PositiveInfinity;
                Vector3 pos = ally.transform.position;
                for (int t = 0; t < targets.Count; t++)
                {
                    if (!EcologyMotion.CanHunt(ally.Genes, targets[t])) continue;
                    float dSq = (targets[t].transform.position - pos).sqrMagnitude;
                    if (dSq < bestDistSq)
                    {
                        bestDistSq = dSq;
                        bestTarget = targets[t];
                    }
                }
                if (bestTarget == null) continue;
                var rts = RtsOrderController.Ensure(ally);
                if (rts.Issue(RtsOrderKind.Attack, bestTarget.transform.position, bestTarget))
                    sent++;
            }
            return sent;
        }

        public static string GetGroupName(string groupId)
        {
            if (string.IsNullOrEmpty(groupId)) return "未知种群";
            if (GroupDisplayNames.TryGetValue(groupId, out string name) && !string.IsNullOrEmpty(name))
                return name;
            return "种群 " + groupId.Substring(0, Math.Min(4, groupId.Length));
        }

        /// <summary>供 UI 层（如 RtsHotkeyHUD）读取本种群与交战敌对种群的活跃成员以绘制高亮环。</summary>
        public static void CollectHighlightMembers(string playerGroupId, List<(DarwinEntity entity, bool isOwn)> results)
        {
            results.Clear();
            if (string.IsNullOrEmpty(playerGroupId)) return;
            var members = PopulationBehavior.RegisteredMembers;
            for (int i = 0; i < members.Count; i++)
            {
                var pb = members[i];
                if (pb == null || !pb.Active || string.IsNullOrEmpty(pb.GroupId)) continue;
                bool isOwn = string.Equals(pb.GroupId, playerGroupId, StringComparison.Ordinal);
                if (!isOwn && !AreAtWar(playerGroupId, pb.GroupId)) continue;
                var entity = pb.GetComponent<DarwinEntity>();
                if (entity != null && EcologyQueries.Alive(entity))
                    results.Add((entity, isOwn));
            }
        }
    }
}
