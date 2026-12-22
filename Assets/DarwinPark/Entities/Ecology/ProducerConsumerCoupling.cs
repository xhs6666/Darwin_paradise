using System;
using DarwinPark.Core;
using DarwinPark.Genetics;
using UnityEngine;

namespace DarwinPark.Entities.Ecology
{
    /// <summary>
    /// ★ 新增：生产者-消费者双向联动耦合调节器 + 微生物保底自然滋生机制。
    /// 1) 不采用生硬砍死植物繁殖的方式，而是当生产者相对过剩（P/C > 6.5）时自动加强消费者消化效率、
    ///    啃食消耗倍率并降低消费者基础代谢与繁殖储备门槛，促使消费者随生产者同步增长并自然啃食压低植物；
    ///    反之当生产者偏少（P/C < 4.0）时消费者自然回落，实现两者同步升降的真实 Lotka-Volterra 平衡。
    /// 2) 当全星球存活微生物低于 5 只时，每 30 游戏秒从腐败尸体/有机质附近自然滋生 1 只微生物，
    ///    防止长时演化后疾病与免疫进化压力断档。
    /// </summary>
    public static class ProducerConsumerCoupling
    {
        private const float RefreshIntervalSeconds = 3f;
        private const float MicrobeFloorCheckInterval = 30f;
        private const int MicrobeFloorMinimum = 8;

        public static float ProducerToConsumerRatio { get; private set; } = 5f;
        public static float ConsumerGrazingYieldMultiplier { get; private set; } = 1f;
        public static float PlantGrazingDrainMultiplier { get; private set; } = 1f;
        public static float ConsumerMetabolismScale { get; private set; } = 1f;
        public static float ConsumerReserveScale { get; private set; } = 1f;
        // ★ 新增：产后冷却联动系数（P/C > 7.0 平滑缩短至 0.65x）与高食物丰度标记（P/C > 6.0 杂食优先食草/护幼）。
        public static float ConsumerPostpartumCooldownScale { get; private set; } = 1f;
        public static bool IsPlantAbundant => ProducerToConsumerRatio > 6.0f;

        private static double _nextRefreshTime = -1d;
        private static double _nextMicrobeCheckTime = 60d;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Reset()
        {
            ProducerToConsumerRatio = 5f;
            ConsumerGrazingYieldMultiplier = 1f;
            PlantGrazingDrainMultiplier = 1f;
            ConsumerMetabolismScale = 1f;
            ConsumerReserveScale = 1f;
            ConsumerPostpartumCooldownScale = 1f;
            _nextRefreshTime = -1d;
            _nextMicrobeCheckTime = 60d;
        }

        public static void Tick(double gameTime)
        {
            if (WorldAuthority.IsReplica || !WorldRuntimeGate.Ready || WorldRuntimeGate.Loading) return;

            if (gameTime >= _nextRefreshTime)
            {
                _nextRefreshTime = gameTime + RefreshIntervalSeconds;
                RefreshCoupling();
            }

            if (gameTime >= _nextMicrobeCheckTime)
            {
                _nextMicrobeCheckTime = gameTime + MicrobeFloorCheckInterval;
                EnsureMicrobeFloor();
            }

            // ★ 适配：复用全局生态 Tick 低频推进水域/尸体传染与动物食果播撒种子（零额外 Update）。
            DiseaseTransmissionSystem.Tick(gameTime);
            SeedCarrier.Tick(gameTime);
        }

        private static void RefreshCoupling()
        {
            int producers = PopulationMaintenance.EcologyCount(EcologyRole.Producer);
            int consumers = PopulationMaintenance.EcologyCount(EcologyRole.Consumer);
            if (producers <= 0 && consumers <= 0)
            {
                ConsumerGrazingYieldMultiplier = 1f;
                PlantGrazingDrainMultiplier = 1f;
                ConsumerMetabolismScale = 1f;
                ConsumerReserveScale = 1f;
                ConsumerPostpartumCooldownScale = 1f;
                return;
            }

            float ratio = producers / (float)Mathf.Max(1, consumers);
            ProducerToConsumerRatio = ratio;

            if (ratio > 6.5f)
            {
                // 植物丰茂（P/C > 6.5）：强化消费者消化、啃食量与繁殖效率，实现消费者随植物同步增长
                float excess = Mathf.Clamp01((ratio - 6.5f) / 10f);
                ConsumerGrazingYieldMultiplier = Mathf.Lerp(1.0f, 1.60f, excess);
                PlantGrazingDrainMultiplier = Mathf.Lerp(1.0f, 1.45f, excess);
                ConsumerMetabolismScale = Mathf.Lerp(1.0f, 0.78f, excess);
                ConsumerReserveScale = Mathf.Lerp(1.0f, 0.78f, excess);
                float cdExcess = Mathf.Clamp01((ratio - 7.0f) / 8.0f);
                ConsumerPostpartumCooldownScale = Mathf.Lerp(1.0f, 0.65f, cdExcess);
            }
            else if (ratio < 4.0f)
            {
                // 植物偏少（P/C < 4.0）：消费者自然回落，与植物同步下降让草木喘息恢复
                float deficit = Mathf.Clamp01((4.0f - ratio) / 3.0f);
                ConsumerGrazingYieldMultiplier = Mathf.Lerp(1.0f, 0.80f, deficit);
                PlantGrazingDrainMultiplier = Mathf.Lerp(1.0f, 0.85f, deficit);
                ConsumerMetabolismScale = Mathf.Lerp(1.0f, 1.16f, deficit);
                ConsumerReserveScale = Mathf.Lerp(1.0f, 1.15f, deficit);
                ConsumerPostpartumCooldownScale = Mathf.Lerp(1.0f, 1.15f, deficit);
            }
            else
            {
                ConsumerGrazingYieldMultiplier = 1f;
                PlantGrazingDrainMultiplier = 1f;
                ConsumerMetabolismScale = 1f;
                ConsumerReserveScale = 1f;
                ConsumerPostpartumCooldownScale = 1f;
            }
        }

        private static void EnsureMicrobeFloor()
        {
            if (!EntityPopulationLimit.CanSpawn) return;
            string microId = DiseaseEntityStateRegistry.Current.microorganismGeneId;
            if (string.IsNullOrEmpty(microId) || GeneDatabase.Get(microId) == null) return;

            int microbes = 0;
            DarwinEntity fallbackHost = null;
            foreach (var e in EntityRegistry.All)
            {
                if (!EcologyQueries.Alive(e) || e.Genes == null) continue;
                if (e.Genes.Capabilities.IsMicrobe)
                {
                    microbes++;
                    if (microbes >= MicrobeFloorMinimum) return;
                }
                else if (fallbackHost == null)
                {
                    fallbackHost = e;
                }
            }

            if (microbes >= MicrobeFloorMinimum) return;

            // 优先在腐败尸体附近滋生微生物，无尸体则在任意存活生物附近滋生
            Vector3 spawnPos = Vector3.zero;
            bool foundPos = false;
            foreach (var res in ColonyResource.All)
            {
                if (res != null && res.State.kind == ColonyResourceKind.Corpse)
                {
                    spawnPos = res.transform.position;
                    foundPos = true;
                    break;
                }
            }
            if (!foundPos && fallbackHost != null)
            {
                spawnPos = fallbackHost.transform.position;
                foundPos = true;
            }
            if (!foundPos) return;

            var genome = new Genome();
            var microDef = GeneDatabase.Get(microId);
            genome.Add(GeneInstance.Create(microId, UnityEngine.Random.Range(40f, 75f), microDef.Tier));
            // ★ 修复：保底滋生的微生物必须携带宿主寄生基因，才能附着宿主吸取养分、致病与繁殖。
            string parasiteId = DiseaseEntityStateRegistry.Current.parasiteGeneId;
            var parasiteDef = !string.IsNullOrEmpty(parasiteId) ? GeneDatabase.Get(parasiteId) : null;
            if (parasiteDef != null) genome.Add(GeneInstance.Create(parasiteId, UnityEngine.Random.Range(20f, 80f), parasiteDef.Tier));
            var reproDef = GeneDatabase.Get("gene_reproduction");
            if (reproDef != null) genome.Add(GeneInstance.Create("gene_reproduction", UnityEngine.Random.Range(45f, 70f), reproDef.Tier));
            // ★ 修复：仓库中不存在 gene_metabolism，改用基础生长基因 gene_growth 消除运行期告警。
            var growthDef = GeneDatabase.Get("gene_growth");
            if (growthDef != null) genome.Add(GeneInstance.Create("gene_growth", UnityEngine.Random.Range(35f, 65f), growthDef.Tier));

            EntitySpawnCapture.Create(genome, EcologyQueries.Surface(spawnPos));
        }
    }
}
