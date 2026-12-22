using System.Collections.Generic;
using DarwinPark.Core;
using DarwinPark.Genetics;
using UnityEngine;

namespace DarwinPark.Entities.Ecology
{
    /// <summary>
    /// ★ 新增（阶段 1.2）：动物食果延迟远距离排泄播撒种子系统（Zoochory）。
    /// 当移动动物啃食携带 gene_fruit_seed（肉质果实态 fleshy_fruit）的木本植物时，有概率吞入种子；
    /// 经过 25~55 游戏秒消化随动物移动至远方后，在干燥宜居陆地排泄萌发新树苗，实现跨大陆森林自然扩散。
    /// 全程集中低频结算（每 3s），零逐实体 Update 开销。
    /// </summary>
    public static class SeedCarrier
    {
        private struct CarriedSeed
        {
            public DarwinEntity Carrier;
            public Genome SeedGenome;
            public string TemplateName;
            public string FounderHexId;
            public int Generation;
            public float DepositAtGameTime;
        }

        private const int MaxGlobalPendingSeeds = 64;
        private const float TickInterval = 3.0f;

        private static readonly List<CarriedSeed> Pending = new(32);
        private static readonly List<EntityCoordinate> DensityBuffer = new(16);
        private static double _nextTickTime;
        public static long DispersedSeedlings { get; private set; }
        // ★ 新增（阶段 2.1 遥测）：吞入种子数、携带者死亡丢失数、落点不合法（水域/岸缘/人口上限）失败数与当前体内待排种子数。
        public static long IngestedSeeds { get; private set; }
        public static long LostSeeds { get; private set; }
        public static long FailedDeposits { get; private set; }
        public static int PendingSeeds => Pending.Count;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        public static void Reset()
        {
            Pending.Clear();
            _nextTickTime = 0d;
            DispersedSeedlings = 0;
            IngestedSeeds = 0;
            LostSeeds = 0;
            FailedDeposits = 0;
        }

        /// <summary>当移动动物啃食肉质果实植物时，按 30% 概率吞入一颗待传播种子。</summary>
        public static void TryIngestFromPlant(DarwinEntity consumer, DarwinEntity plant)
        {
            if (WorldAuthority.IsReplica || consumer == null || plant == null || Pending.Count >= MaxGlobalPendingSeeds) return;
            if (consumer.Genes == null || plant.Genes == null || plant.Genes.Genome == null) return;
            if (consumer.Genes.Capabilities.IsSessilePlant || consumer.Genes.Capabilities.IsMicrobe) return;

            var fruitEval = EcologyQueries.Active(plant.Genes, "gene_fruit_seed");
            if (fruitEval?.State?.StateId != "fleshy_fruit") return;
            // ★ 调优（v15 乔木膨胀收敛）：吞种概率从 30% 下调至 12%，保持远距离扩散而不把植物推高到 2000+ 乔木。
            if (UnityEngine.Random.value > 0.12f) return;

            // ★ 适配（Phase B 颊囊联动）：普通动物最多同时携带 2 颗种子，拥有 cheek_pouch 颊囊部件者最多可携带 4 颗。
            int maxOwned = consumer.Genes.OrganProfile.HasCapability(OrganCapabilities.CheekPouch) ? 4 : 2;
            int owned = 0;
            for (int i = 0; i < Pending.Count; i++)
                if (Pending[i].Carrier == consumer && ++owned >= maxOwned) return;

            float now = ServiceLocator.TryGet<SimulationClock>(out var clock) ? clock.GameTime : Time.time;
            Pending.Add(new CarriedSeed
            {
                Carrier = consumer,
                SeedGenome = Genome.Copy(plant.Genes.Genome),
                TemplateName = plant.FounderTemplateName,
                FounderHexId = plant.FounderEntityHexId,
                Generation = plant.Generation + 1,
                DepositAtGameTime = now + UnityEngine.Random.Range(25f, 55f)
            });
            IngestedSeeds++;
        }

        /// <summary>集中低频结算到期的体内种子排泄萌发。</summary>
        public static void Tick(double gameTime)
        {
            if (WorldAuthority.IsReplica || !WorldRuntimeGate.Ready || WorldRuntimeGate.Loading) return;
            if (Pending.Count == 0 || gameTime < _nextTickTime) return;
            _nextTickTime = gameTime + TickInterval;
            float now = (float)gameTime;

            var planet = EcologyQueries.Planet;
            for (int i = Pending.Count - 1; i >= 0; i--)
            {
                var item = Pending[i];
                if (item.Carrier == null || !EcologyQueries.Alive(item.Carrier))
                {
                    Pending.RemoveAt(i);
                    LostSeeds++;
                    continue;
                }
                if (now < item.DepositAtGameTime) continue;

                Pending.RemoveAt(i);
                if (!EntityPopulationLimit.CanSpawn || planet == null) { FailedDeposits++; continue; }

                Vector3 pos = EcologyQueries.Surface(item.Carrier.transform.position);
                if ((pos - planet.transform.position).magnitude <= planet.LocalWaterRadius(pos) + 1.2f) { FailedDeposits++; continue; }
                if (planet.Data?.Navigation != null)
                {
                    Vector3 localDir = planet.transform.InverseTransformPoint(pos).normalized;
                    if (!EntityWaterNavigation.HasSafeShoreBuffer(planet.Data.Navigation, localDir, 2.2f)) { FailedDeposits++; continue; }
                }

                // ★ 新增（v15 乔木膨胀收敛）：落点 8m 邻域内已有 >= 2 株固着植物时放弃萌发，避免原地堆叠森林。
                DensityBuffer.Clear();
                EntityCoordinateGrid.Query(pos, 8f, DensityBuffer);
                int nearbyPlants = 0;
                for (int d = 0; d < DensityBuffer.Count; d++)
                {
                    var cand = DensityBuffer[d].entity;
                    if (cand != null && EcologyQueries.Alive(cand) && cand.Genes != null && cand.Genes.Capabilities.IsSessilePlant)
                        if (++nearbyPlants >= 2) break;
                }
                DensityBuffer.Clear();
                if (nearbyPlants >= 2) { FailedDeposits++; continue; }

                var seedling = EntitySpawnCapture.Create(item.SeedGenome, pos);
                if (seedling != null)
                {
                    seedling.AssignFounder(item.FounderHexId, item.TemplateName, item.Generation);
                    PopulationMaintenance.RecordBirth();
                    EcologyDemographicsTracker.RecordBirth(seedling);
                    DispersedSeedlings++;
                }
            }
        }
    }
}
