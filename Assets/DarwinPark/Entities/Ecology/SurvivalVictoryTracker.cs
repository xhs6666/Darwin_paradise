using System;
using System.Collections.Generic;
using DarwinPark.Core;
using DarwinPark.Genetics;
using UnityEngine;

namespace DarwinPark.Entities.Ecology
{
    public enum SurvivalVictoryKind
    {
        None = 0,
        BugForever = 1,       // 虫子永远存在（动物数量全星球最大）
        Invincible = 2,       // 我无敌了（综合战斗力最强，按过往击杀数与总战力判定）
        EvolutionApex = 3,    // 演化巅峰（已解锁基因图鉴占比 + 最高平均基因阶位）
        EcoOverlord = 4,      // 生态霸主（全星球生态占比 >= 45% 或迫使 >= 3 支种群投降）
        EternalBloodline = 5  // 永恒血脉（高世代延续 + 长纪元存活且综合评分第一）
    }

    public sealed class VictoryProgressItem
    {
        public SurvivalVictoryKind Kind;
        public string Title;
        public string Category;
        public string RequirementSummary;
        public string CurrentStatus;
        public float Progress01;
        public int PlayerRank;
        public bool Achieved;
    }

    /// <summary>
    /// ★ 新增：仿《文明6》生存模式五路径胜利进度追踪器（每秒低频采样一次，支持达成后「再来一回合」）。
    /// </summary>
    public sealed class SurvivalVictoryTracker : MonoBehaviour
    {
        private const float SampleInterval = 1.0f;
        private const float MinGameDaysForVictory = 120f;
        private const int BugForeverMinCount = 60;
        private const float BugForeverHoldDays = 30f;
        private const int InvincibleMinKills = 50;
        private const float EvolutionUnlockTargetRatio = 0.65f;
        private const float EcoOverlordShareTarget = 0.45f;
        private const int EcoOverlordSurrendersTarget = 3;
        private const int EternalMinGeneration = 15;
        private const float EternalTargetDays = 600f;

        public static SurvivalVictoryTracker Instance { get; private set; }

        private readonly List<VictoryProgressItem> _items = new(5);
        private readonly List<PopulationSummary> _popScratch = new(24);
        // ★ 架构优化：复用动物统计字典，消除每秒采样时的 3 次 Dictionary 堆分配。
        private readonly Dictionary<string, int> _animalGroupCounts = new(64, StringComparer.Ordinal);
        private readonly Dictionary<string, float> _animalGroupTierSum = new(64, StringComparer.Ordinal);
        private readonly Dictionary<string, int> _animalGroupTierCnt = new(64, StringComparer.Ordinal);
        private float _nextSample;
        private float _bugForeverLeadStartDay = -1f;

        public IReadOnlyList<VictoryProgressItem> Items => _items;
        public SurvivalVictoryKind AchievedKind { get; private set; } = SurvivalVictoryKind.None;
        public bool ContinuePlaying { get; set; }
        public bool PendingCelebrationPopup { get; set; }
        public float BestProgress01 { get; private set; }
        public string BestProgressTitle { get; private set; } = "胜利进度";

        private void Awake()
        {
            Instance = this;
            InitItems();
        }

        private void OnDestroy()
        {
            if (Instance == this) Instance = null;
        }

        private void InitItems()
        {
            _items.Clear();
            _items.Add(new VictoryProgressItem
            {
                Kind = SurvivalVictoryKind.BugForever,
                Title = "虫子永远存在",
                Category = "数量胜利",
                RequirementSummary = $"动物数量居全星球第一（≥{BugForeverMinCount}只）并维持 {BugForeverHoldDays:F0} 游戏天"
            });
            _items.Add(new VictoryProgressItem
            {
                Kind = SurvivalVictoryKind.Invincible,
                Title = "我无敌了",
                Category = "武力胜利",
                RequirementSummary = $"过往击杀数排名第一（≥{InvincibleMinKills}只）且综合战力全星球最强"
            });
            _items.Add(new VictoryProgressItem
            {
                Kind = SurvivalVictoryKind.EvolutionApex,
                Title = "演化巅峰",
                Category = "基因胜利",
                RequirementSummary = $"已解锁基因图鉴 ≥{EvolutionUnlockTargetRatio * 100f:F0}% 且平均基因阶位全星球第一"
            });
            _items.Add(new VictoryProgressItem
            {
                Kind = SurvivalVictoryKind.EcoOverlord,
                Title = "生态霸主",
                Category = "统治胜利",
                RequirementSummary = $"全星球存活占比 ≥{EcoOverlordShareTarget * 100f:F0}% 或迫使 ≥{EcoOverlordSurrendersTarget} 支种群投降"
            });
            _items.Add(new VictoryProgressItem
            {
                Kind = SurvivalVictoryKind.EternalBloodline,
                Title = "永恒血脉",
                Category = "纪元胜利",
                RequirementSummary = $"谱系延续 ≥{EternalMinGeneration} 代且存活满 {EternalTargetDays:F0} 游戏天并位居综合评分第一"
            });
        }

        private void Update()
        {
            if (!WorldAuthority.IsSurvival || !WorldRuntimeGate.Ready || WorldRuntimeGate.Loading) return;
            if (Time.unscaledTime < _nextSample) return;
            _nextSample = Time.unscaledTime + SampleInterval;
            Evaluate();
        }

        public void Evaluate()
        {
            if (_items.Count == 0) InitItems();

            float gameTime = ServiceLocator.TryGet<SimulationClock>(out var clock) ? clock.GameTime : 0f;
            // 默认 1 游戏天约等于 10 游戏秒（与 SimulationCalendar 保持直观换算）
            float gameDays = gameTime / 10f;
            bool pastMinAge = gameDays >= MinGameDaysForVictory;

            PopulationDiplomacyManager.CollectPopulationSummaries(_popScratch);
            string playerGroupId = PopulationDiplomacyManager.GetPlayerPopulationGroupId();

            int totalAlive = 0;
            int playerAlive = 0;
            int playerAnimalAlive = 0;
            int maxGen = 0;
            float playerTierSum = 0f;
            int playerTierCount = 0;
            float playerLineagePower = 0f;

            // 按种群/谱系统计动物数量、战力、平均 Tier（复用字典零分配）
            _animalGroupCounts.Clear();
            _animalGroupTierSum.Clear();
            _animalGroupTierCnt.Clear();
            var animalGroupCounts = _animalGroupCounts;
            var animalGroupTierSum = _animalGroupTierSum;
            var animalGroupTierCnt = _animalGroupTierCnt;

            foreach (var e in EntityRegistry.All)
            {
                if (!EcologyQueries.Alive(e) || e.Genes == null) continue;
                totalAlive++;

                bool isPlayerLineage = e.HasTrait("survival_lineage");
                string gid = PopulationDiplomacyManager.GetPopulationGroupId(e);
                bool isPlayerPop = !string.IsNullOrEmpty(playerGroupId) && string.Equals(gid, playerGroupId, StringComparison.Ordinal);
                bool belongsToPlayer = isPlayerPop || isPlayerLineage;

                if (belongsToPlayer)
                {
                    playerAlive++;
                    if (e.Generation > maxGen) maxGen = e.Generation;
                }

                bool isAnimal = !e.Genes.Capabilities.IsSessilePlant && !e.Genes.Capabilities.IsMicrobe;
                if (!isAnimal) continue;

                if (belongsToPlayer) playerAnimalAlive++;

                string bucket = !string.IsNullOrEmpty(gid) ? ("G:" + gid) : ("F:" + (e.FounderEntityHexId ?? "wild"));
                animalGroupCounts[bucket] = animalGroupCounts.TryGetValue(bucket, out int bc) ? bc + 1 : 1;

                float avgT = ComputeEntityAvgTier(e);
                animalGroupTierSum[bucket] = (animalGroupTierSum.TryGetValue(bucket, out float ts) ? ts : 0f) + avgT;
                animalGroupTierCnt[bucket] = (animalGroupTierCnt.TryGetValue(bucket, out int tc) ? tc : 0) + 1;

                if (belongsToPlayer)
                {
                    playerTierSum += avgT;
                    playerTierCount++;
                    float atk = e.Genes.GetAttribute("attack");
                    playerLineagePower += atk * 2.2f + 25f;
                }
            }

            // 1) 虫子永远存在：数量达到动物中最大
            int maxOtherAnimalCount = 0;
            int countRank = 1;
            string myBucket = !string.IsNullOrEmpty(playerGroupId) ? ("G:" + playerGroupId) : "";
            foreach (var kv in animalGroupCounts)
            {
                if (!string.IsNullOrEmpty(myBucket) && kv.Key == myBucket) continue;
                if (kv.Value > maxOtherAnimalCount) maxOtherAnimalCount = kv.Value;
                if (kv.Value > playerAnimalAlive) countRank++;
            }
            bool leadingCount = playerAnimalAlive >= BugForeverMinCount && playerAnimalAlive >= maxOtherAnimalCount;
            if (leadingCount)
            {
                if (_bugForeverLeadStartDay < 0f) _bugForeverLeadStartDay = gameDays;
            }
            else
            {
                _bugForeverLeadStartDay = -1f;
            }
            float holdDays = _bugForeverLeadStartDay >= 0f ? Mathf.Max(0f, gameDays - _bugForeverLeadStartDay) : 0f;
            float countRatio = Mathf.Clamp01(playerAnimalAlive / (float)Mathf.Max(BugForeverMinCount, maxOtherAnimalCount));
            float holdRatio = Mathf.Clamp01(holdDays / BugForeverHoldDays);
            var itemBug = _items[0];
            itemBug.PlayerRank = countRank;
            itemBug.Progress01 = Mathf.Clamp01(countRatio * 0.7f + holdRatio * 0.3f);
            itemBug.CurrentStatus = $"我方动物 {playerAnimalAlive} 只（全星球第 {countRank} 名，最高他群 {maxOtherAnimalCount} 只）· 维持 {holdDays:F0}/{BugForeverHoldDays:F0}天";
            itemBug.Achieved = pastMinAge && leadingCount && holdDays >= BugForeverHoldDays;

            // 2) 我无敌了：过往击杀数与综合战斗力最强
            int playerKills = Mathf.Max(PopulationDiplomacyManager.PlayerLineageKills, PopulationDiplomacyManager.GetGroupKills(playerGroupId));
            int maxOtherKills = 0;
            float maxOtherPower = 0f;
            float playerPower = playerLineagePower;
            int killRank = 1;
            for (int i = 0; i < _popScratch.Count; i++)
            {
                var p = _popScratch[i];
                if (p.IsPlayerPopulation)
                {
                    playerPower = Mathf.Max(playerPower, p.TotalCombatPower);
                    continue;
                }
                if (p.CumulativeKills > maxOtherKills) maxOtherKills = p.CumulativeKills;
                if (p.CumulativeKills > playerKills) killRank++;
                if (p.TotalCombatPower > maxOtherPower) maxOtherPower = p.TotalCombatPower;
            }
            float killProg = Mathf.Clamp01(playerKills / (float)Mathf.Max(InvincibleMinKills, maxOtherKills));
            float powerProg = Mathf.Clamp01(playerPower / Mathf.Max(1f, maxOtherPower));
            var itemInv = _items[1];
            itemInv.PlayerRank = killRank;
            itemInv.Progress01 = Mathf.Clamp01(killProg * 0.65f + powerProg * 0.35f);
            itemInv.CurrentStatus = $"累计击杀 {playerKills}（第 {killRank} 名，对手最高 {maxOtherKills}）· 综合战力 {playerPower:F0} / {Mathf.Max(playerPower, maxOtherPower):F0}";
            itemInv.Achieved = pastMinAge && playerKills >= InvincibleMinKills && playerKills >= maxOtherKills && playerPower >= maxOtherPower;

            // 3) 演化巅峰：已解锁基因图鉴 >= 65% 且平均基因阶位第一
            var doc = GeneTreeStorage.Active;
            int totalGenes = Mathf.Max(1, doc?.nodes?.Count ?? 32);
            int unlocked = PlayerUnlockedGeneArchive.Count;
            float unlockRatio = unlocked / (float)totalGenes;
            float playerAvgTier = playerTierCount > 0 ? playerTierSum / playerTierCount : 1f;
            int tierRank = 1;
            foreach (var kv in animalGroupTierSum)
            {
                if (!string.IsNullOrEmpty(myBucket) && kv.Key == myBucket) continue;
                float otherTier = kv.Value / Mathf.Max(1, animalGroupTierCnt[kv.Key]);
                if (otherTier > playerAvgTier + 0.05f) tierRank++;
            }
            var itemEvo = _items[2];
            itemEvo.PlayerRank = tierRank;
            itemEvo.Progress01 = Mathf.Clamp01(unlockRatio / EvolutionUnlockTargetRatio);
            itemEvo.CurrentStatus = $"已解锁基因 {unlocked}/{totalGenes}（{unlockRatio * 100f:F0}%）· 平均基因阶位 {playerAvgTier:F2}（第 {tierRank} 名）";
            itemEvo.Achieved = pastMinAge && unlockRatio >= EvolutionUnlockTargetRatio && tierRank == 1;

            // 4) 生态霸主：全星球存活占比 >= 45% 或迫使 >= 3 支种群投降
            float ecoShare = totalAlive > 0 ? playerAlive / (float)totalAlive : 0f;
            int surrenders = PopulationDiplomacyManager.PlayerSurrendersForced;
            var itemEco = _items[3];
            itemEco.PlayerRank = countRank;
            itemEco.Progress01 = Mathf.Clamp01(Mathf.Max(ecoShare / EcoOverlordShareTarget, surrenders / (float)EcoOverlordSurrendersTarget));
            itemEco.CurrentStatus = $"全星球存活占比 {ecoShare * 100f:F1}%（目标 {EcoOverlordShareTarget * 100f:F0}%）· 迫使投降 {surrenders}/{EcoOverlordSurrendersTarget} 支";
            itemEco.Achieved = pastMinAge && (ecoShare >= EcoOverlordShareTarget || surrenders >= EcoOverlordSurrendersTarget);

            // 5) 永恒血脉：世代 >= 15 且存活满 600 游戏天且综合评分第一
            float genProg = Mathf.Clamp01(maxGen / (float)EternalMinGeneration);
            float dayProg = Mathf.Clamp01(gameDays / EternalTargetDays);
            var itemEter = _items[4];
            itemEter.PlayerRank = countRank;
            itemEter.Progress01 = Mathf.Clamp01(genProg * 0.45f + dayProg * 0.55f);
            itemEter.CurrentStatus = $"最高延续第 {maxGen}/{EternalMinGeneration} 代 · 已存活 {gameDays:F0}/{EternalTargetDays:F0} 游戏天";
            itemEter.Achieved = maxGen >= EternalMinGeneration && gameDays >= EternalTargetDays && (countRank == 1 || killRank == 1);

            // 刷新最高进度与胜利触发
            BestProgress01 = 0f;
            BestProgressTitle = _items[0].Title;
            for (int i = 0; i < _items.Count; i++)
            {
                if (_items[i].Progress01 > BestProgress01)
                {
                    BestProgress01 = _items[i].Progress01;
                    BestProgressTitle = _items[i].Title;
                }
                if (AchievedKind == SurvivalVictoryKind.None && _items[i].Achieved)
                {
                    AchievedKind = _items[i].Kind;
                    PendingCelebrationPopup = true;
                }
            }
        }

        private static float ComputeEntityAvgTier(DarwinEntity entity)
        {
            var genes = entity?.Genes?.Genome?.Genes;
            if (genes == null || genes.Count == 0) return 1f;
            float sum = 0f;
            int cnt = 0;
            for (int i = 0; i < genes.Count; i++)
            {
                if (genes[i] == null || !genes[i].Enabled) continue;
                sum += Mathf.Max(1, genes[i].Tier);
                cnt++;
            }
            return cnt > 0 ? sum / cnt : 1f;
        }
    }
}
