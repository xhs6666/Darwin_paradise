using System;
using System.Collections.Generic;
using DarwinPark.Core;
using DarwinPark.Genetics;
using UnityEngine;

namespace DarwinPark.Entities.Ecology
{
    /// <summary>
    /// ★ 新增（阶段 1.1）：水系流域污染传播与病死尸体残留传染系统。
    /// - 患病个体死亡后，尸体在 120 游戏秒内保留病原指纹（DiseaseId + 64 位 AntigenHash），食腐者进食或近距经过时触发传染检定；
    /// - 患病个体入水后在当地水域形成 45 游戏秒的污染区（半径 18m，最多 16 个环形槽），同流域浸水个体周期性接受水源暴露检定；
    /// - 全程由低频集中 Tick（每 2.5s）驱动，零逐实体 Update 开销，且全部受 SpecificImmunityBank 特异性免疫约束。
    /// </summary>
    public static class DiseaseTransmissionSystem
    {
        private struct InfectedCorpseRecord
        {
            public string DiseaseId;
            public string StrainKey;
            public ulong AntigenHash;
            public float ExpiryGameTime;
        }

        private struct WaterContaminationZone
        {
            public Vector3 Position;
            public string DiseaseId;
            public string StrainKey;
            public ulong AntigenHash;
            public float ExpiryGameTime;
        }

        private const int MaxWaterZones = 16;
        private const float WaterZoneRadius = 18f;
        private const float WaterZoneDuration = 45f;
        private const float CorpseInfectDuration = 120f;
        private const float TickInterval = 2.5f;

        private static readonly Dictionary<string, InfectedCorpseRecord> InfectedCorpses = new(StringComparer.Ordinal);
        private static readonly WaterContaminationZone[] WaterZones = new WaterContaminationZone[MaxWaterZones];
        private static readonly List<EntityCoordinate> QueryBuffer = new(24);
        private static readonly List<string> ExpiredCorpseKeys = new(16);
        private static int _waterZoneCursor;
        private static double _nextTickTime;

        public static long CorpseTransmissions { get; private set; }
        public static long WaterTransmissions { get; private set; }
        // ★ 新增（阶段 2.1 遥测）：病死尸体登记数、尸体接触检定数、水域污染区新建数与水源暴露检定数，用于验证传播机制是否真实触发。
        public static long InfectedCorpsesRegistered { get; private set; }
        public static long CorpseExposureChecks { get; private set; }
        public static long WaterZonesCreated { get; private set; }
        public static long WaterExposureChecks { get; private set; }
        public static int ActiveInfectedCorpses => InfectedCorpses.Count;
        public static int ActiveWaterZones
        {
            get
            {
                float now = CurrentGameTime();
                int n = 0;
                for (int i = 0; i < MaxWaterZones; i++)
                    if (WaterZones[i].ExpiryGameTime > now && !string.IsNullOrEmpty(WaterZones[i].DiseaseId)) n++;
                return n;
            }
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        public static void Reset()
        {
            InfectedCorpses.Clear();
            Array.Clear(WaterZones, 0, WaterZones.Length);
            QueryBuffer.Clear();
            ExpiredCorpseKeys.Clear();
            _waterZoneCursor = 0;
            _nextTickTime = 0d;
            CorpseTransmissions = 0;
            WaterTransmissions = 0;
            InfectedCorpsesRegistered = 0;
            CorpseExposureChecks = 0;
            WaterZonesCreated = 0;
            WaterExposureChecks = 0;
        }

        /// <summary>患病实体死亡留下尸体时，将病原指纹附着至该尸体。</summary>
        public static void OnInfectedEntityDied(DarwinEntity victim, ColonyResource corpse)
        {
            if (victim == null || corpse == null || string.IsNullOrEmpty(corpse.State.id)) return;
            var host = OptionalComponent.Read<EntityDiseaseHost>(victim);
            if (host == null || !host.IsDiseased || string.IsNullOrEmpty(host.ActiveDiseaseId)) return;

            float now = CurrentGameTime();
            ulong hash = host.PrimaryAntigenHash;
            InfectedCorpses[corpse.State.id] = new InfectedCorpseRecord
            {
                DiseaseId = host.ActiveDiseaseId,
                StrainKey = host.ActiveDiseaseId,
                AntigenHash = hash,
                ExpiryGameTime = now + CorpseInfectDuration
            };
            InfectedCorpsesRegistered++;
        }

        /// <summary>食腐者进食病死尸体时执行高概率接触传染检定。</summary>
        public static void OnCorpseConsumed(DarwinEntity feeder, ColonyResource corpse)
        {
            if (feeder == null || corpse == null || string.IsNullOrEmpty(corpse.State.id)) return;
            if (!InfectedCorpses.TryGetValue(corpse.State.id, out var rec)) return;
            if (CurrentGameTime() > rec.ExpiryGameTime)
            {
                InfectedCorpses.Remove(corpse.State.id);
                return;
            }
            var entry = DiseaseEntityStateRegistry.Current.GetDisease(rec.DiseaseId);
            if (entry == null) return;
            CorpseExposureChecks++;
            if (EntityDiseaseProgression.Ensure(feeder)?.TryExpose(entry, rec.StrainKey, rec.AntigenHash, 0.55f) == true)
                CorpseTransmissions++;
        }

        /// <summary>患病实体浸水时登记或刷新局部流域污染区。</summary>
        public static void ReportWaterExposure(Vector3 worldPos, string diseaseId, ulong antigenHash)
        {
            if (string.IsNullOrEmpty(diseaseId)) return;
            float now = CurrentGameTime();
            float mergeSq = (WaterZoneRadius * 0.6f) * (WaterZoneRadius * 0.6f);
            for (int i = 0; i < MaxWaterZones; i++)
            {
                if (WaterZones[i].ExpiryGameTime > now && WaterZones[i].DiseaseId == diseaseId
                    && (WaterZones[i].Position - worldPos).sqrMagnitude <= mergeSq)
                {
                    WaterZones[i].ExpiryGameTime = now + WaterZoneDuration;
                    return;
                }
            }
            WaterZones[_waterZoneCursor] = new WaterContaminationZone
            {
                Position = worldPos,
                DiseaseId = diseaseId,
                StrainKey = diseaseId,
                AntigenHash = antigenHash,
                ExpiryGameTime = now + WaterZoneDuration
            };
            _waterZoneCursor = (_waterZoneCursor + 1) % MaxWaterZones;
            WaterZonesCreated++;
        }

        /// <summary>低频集中推进水域污染传播与过期记录清理（每 2.5 游戏秒一次）。</summary>
        public static void Tick(double gameTime)
        {
            if (WorldAuthority.IsReplica || !WorldRuntimeGate.Ready || WorldRuntimeGate.Loading) return;
            if (gameTime < _nextTickTime) return;
            _nextTickTime = gameTime + TickInterval;
            float now = (float)gameTime;

            // 1. 清理过期尸体病原记录
            if (InfectedCorpses.Count > 0)
            {
                ExpiredCorpseKeys.Clear();
                foreach (var kv in InfectedCorpses)
                    if (kv.Value.ExpiryGameTime <= now) ExpiredCorpseKeys.Add(kv.Key);
                for (int i = 0; i < ExpiredCorpseKeys.Count; i++)
                    InfectedCorpses.Remove(ExpiredCorpseKeys[i]);
            }

            // 2. 水域污染传播（仅检查处于水体浸没中的实体，每区最多检定 12 只）
            for (int z = 0; z < MaxWaterZones; z++)
            {
                ref var zone = ref WaterZones[z];
                if (zone.ExpiryGameTime <= now || string.IsNullOrEmpty(zone.DiseaseId)) continue;
                var entry = DiseaseEntityStateRegistry.Current.GetDisease(zone.DiseaseId);
                if (entry == null) continue;

                QueryBuffer.Clear();
                EntityCoordinateGrid.QueryMobile(zone.Position, WaterZoneRadius, QueryBuffer);
                int checks = 0;
                for (int i = 0; i < QueryBuffer.Count && checks < 12; i++)
                {
                    var cand = QueryBuffer[i].entity;
                    if (cand == null || !EcologyQueries.Alive(cand) || cand.Genes == null || cand.Genes.Capabilities.IsMicrobe) continue;
                    var haz = OptionalComponent.Read<Vitals.EntityEnvironmentHazard>(cand);
                    if (haz == null || !haz.IsSubmerged) continue;
                    checks++;
                    WaterExposureChecks++;
                    if (EntityDiseaseProgression.Ensure(cand)?.TryExpose(entry, zone.StrainKey, zone.AntigenHash, 0.28f) == true)
                        WaterTransmissions++;
                }
            }
            QueryBuffer.Clear();
        }

        private static float CurrentGameTime()
            => ServiceLocator.TryGet<SimulationClock>(out var clock) ? clock.GameTime : Time.time;
    }
}
