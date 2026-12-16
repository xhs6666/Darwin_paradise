using System;
using System.Collections.Generic;
using DarwinPark.Core;
using UnityEngine;

namespace DarwinPark.Entities.Ecology
{
    /// <summary>★ 新增：全局总览 4 张卡片的单次时间序列采样点。</summary>
    [Serializable]
    public struct OverviewTrendSample
    {
        public float GameTime;
        public int TotalAlive;
        public int Infants;
        public int Adults;
        public int Elders;
        public int Producers;
        public int Consumers;
        public int Decomposers;
        public int Microbes;
        public int Healthy;
        public int Diseased;
        public int Controlled;
        public int DeathStarvation;
        public int DeathLifespan;
        public int DeathCombat;
        public int DeathTemperature;
        public int DeathDrowning;
        public int DeathDisease;
    }

    /// <summary>
    /// ★ 新增：全局总览历史趋势采样器。
    /// 随游戏时间自动记录实体规模/年龄、生态位、健康/寄生及死亡归因的变化曲线，供双击总览卡片弹出折线图使用。
    /// </summary>
    public static class GlobalOverviewTrendHistory
    {
        private const int MaxSamples = 360;
        private const float MinGameSecondsBetweenSamples = 20f; // 约每 2 游戏天采样一次

        private static readonly List<OverviewTrendSample> SamplesList = new(MaxSamples);
        private static float _lastSampleGameTime = -9999f;

        public static IReadOnlyList<OverviewTrendSample> Samples => SamplesList;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        public static void Clear()
        {
            SamplesList.Clear();
            _lastSampleGameTime = -9999f;
        }

        public static void Record(GlobalStatisticsSnapshot snap)
        {
            if (snap == null) return;
            float t = snap.SampleGameTime;
            if (SamplesList.Count > 0 && t < _lastSampleGameTime)
            {
                // 切换/重载到更早时间的世界时自动重置旧历史
                Clear();
            }
            if (SamplesList.Count > 0 && t - _lastSampleGameTime < MinGameSecondsBetweenSamples)
                return;

            _lastSampleGameTime = t;
            SamplesList.Add(new OverviewTrendSample
            {
                GameTime = t,
                TotalAlive = snap.TotalAlive,
                Infants = snap.Infants,
                Adults = snap.Adults,
                Elders = snap.Elders,
                Producers = snap.Producers,
                Consumers = snap.Consumers,
                Decomposers = snap.Decomposers,
                Microbes = snap.Microbes,
                Healthy = snap.HealthyCount,
                Diseased = snap.DiseasedCount,
                Controlled = snap.ControlledCount,
                DeathStarvation = (int)EntityDeathSettlement.LossCount(EntityLossCause.Starvation),
                DeathLifespan = (int)EntityDeathSettlement.LossCount(EntityLossCause.Lifespan),
                DeathCombat = (int)EntityDeathSettlement.LossCount(EntityLossCause.Combat),
                DeathTemperature = (int)EntityDeathSettlement.LossCount(EntityLossCause.Temperature),
                DeathDrowning = (int)(EntityDeathSettlement.LossCount(EntityLossCause.Drowning) + EntityDeathSettlement.LossCount(EntityLossCause.DrowningAndTemperature)),
                DeathDisease = (int)EntityDeathSettlement.LossCount(EntityLossCause.Disease)
            });

            // 超过容量上限时均匀抽稀保留首尾与完整演化轮廓
            if (SamplesList.Count > MaxSamples)
            {
                int write = 1;
                for (int read = 2; read < SamplesList.Count - 1; read += 2)
                    SamplesList[write++] = SamplesList[read];
                SamplesList[write++] = SamplesList[SamplesList.Count - 1];
                SamplesList.RemoveRange(write, SamplesList.Count - write);
            }
        }
    }
}
