using System;
using System.Text;
using UnityEngine;

namespace DarwinPark.Entities.Ecology
{
    /// <summary>
    /// ★ 新增：动植物/微生物分组人口统计学分类。
    /// </summary>
    public enum DemographicGroup
    {
        Animal = 0,
        Plant = 1,
        Microbe = 2
    }

    /// <summary>
    /// ★ 新增：用于压测或分段采样做精准差值计算的累计人口快照。
    /// </summary>
    public sealed class DemographicSnapshot
    {
        public double RealTimeSeconds;
        public long AnimalBirths;
        public long PlantBirths;
        public long MicrobeBirths;
        public long AnimalDeaths;
        public long PlantDeaths;
        public long MicrobeDeaths;
        public long AnimalJuvenileDeaths;
        public long[] AnimalDeathsByCause;
        public long[] PlantDeathsByCause;
    }

    /// <summary>
    /// ★ 新增：指定时间窗口（如近5分钟、近15分钟或全程累计）的动植物出生率/死亡率/净增长率汇总。
    /// </summary>
    public struct DemographicWindowSummary
    {
        public int RequestedMinutes;
        public float EffectiveMinutes;
        public long AnimalBirths;
        public long AnimalDeaths;
        public long AnimalJuvenileDeaths;
        public long PlantBirths;
        public long PlantDeaths;
        public long MicrobeBirths;
        public long MicrobeDeaths;

        // 相对于当前种群基数的百分比（%），更直观反映出生/死亡/净增长强度
        public float AnimalBirthRatePct;
        public float AnimalDeathRatePct;
        public float AnimalNetGrowthPct;
        public float AnimalJuvenileMortalityPct;
        public float PlantBirthRatePct;
        public float PlantDeathRatePct;
        public float PlantNetGrowthPct;
        public float MicrobeBirthRatePct;
        public float MicrobeDeathRatePct;

        // 动物专属死因统计（剔除植物枯死干扰）
        public long AnimalStarvation;
        public long AnimalCombat;
        public long AnimalDrowning;
        public long AnimalTemperature;
        public long AnimalLifespan;
        public long AnimalDisease;

        // 植物主要死因统计
        public long PlantStarvation;
        public long PlantCombat;
        public long PlantTemperature;
        public long PlantLifespan;
    }

    /// <summary>
    /// ★ 新增：分动植物/微生物、分时间窗口的人口统计学追踪器（零 GC 环形分钟桶 + 全程累计）。
    /// 统一在 EcologyReproduction.Spawn 与 EntityDeathSettlement.Die 记账，供全局统计面板与长时压测报告读取。
    /// </summary>
    public static class EcologyDemographicsTracker
    {
        private const int MaxRollingMinutes = 60;
        private static readonly int CauseCount = Enum.GetValues(typeof(EntityLossCause)).Length;

        private sealed class MinuteBucket
        {
            public long MinuteIndex = -1;
            public int AnimalBirths;
            public int PlantBirths;
            public int MicrobeBirths;
            public int AnimalDeaths;
            public int PlantDeaths;
            public int MicrobeDeaths;
            public int AnimalJuvenileDeaths;
            public readonly int[] AnimalCauseCounts = new int[CauseCount];
            public readonly int[] PlantCauseCounts = new int[CauseCount];

            public void Clear(long minuteIndex)
            {
                MinuteIndex = minuteIndex;
                AnimalBirths = 0;
                PlantBirths = 0;
                MicrobeBirths = 0;
                AnimalDeaths = 0;
                PlantDeaths = 0;
                MicrobeDeaths = 0;
                AnimalJuvenileDeaths = 0;
                Array.Clear(AnimalCauseCounts, 0, AnimalCauseCounts.Length);
                Array.Clear(PlantCauseCounts, 0, PlantCauseCounts.Length);
            }
        }

        private static readonly MinuteBucket[] Buckets = CreateBuckets();
        private static readonly long[] TotalAnimalDeathsByCause = new long[CauseCount];
        private static readonly long[] TotalPlantDeathsByCause = new long[CauseCount];
        private static readonly long[] TotalMicrobeDeathsByCause = new long[CauseCount];

        public static long TotalAnimalBirths { get; private set; }
        public static long TotalPlantBirths { get; private set; }
        public static long TotalMicrobeBirths { get; private set; }
        public static long TotalAnimalDeaths { get; private set; }
        public static long TotalPlantDeaths { get; private set; }
        public static long TotalMicrobeDeaths { get; private set; }
        public static long TotalAnimalJuvenileDeaths { get; private set; }

        private static double _startRealTime;

        private static MinuteBucket[] CreateBuckets()
        {
            var arr = new MinuteBucket[MaxRollingMinutes];
            for (int i = 0; i < arr.Length; i++) arr[i] = new MinuteBucket();
            return arr;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        public static void Reset()
        {
            TotalAnimalBirths = 0;
            TotalPlantBirths = 0;
            TotalMicrobeBirths = 0;
            TotalAnimalDeaths = 0;
            TotalPlantDeaths = 0;
            TotalMicrobeDeaths = 0;
            TotalAnimalJuvenileDeaths = 0;
            Array.Clear(TotalAnimalDeathsByCause, 0, TotalAnimalDeathsByCause.Length);
            Array.Clear(TotalPlantDeathsByCause, 0, TotalPlantDeathsByCause.Length);
            Array.Clear(TotalMicrobeDeathsByCause, 0, TotalMicrobeDeathsByCause.Length);
            for (int i = 0; i < Buckets.Length; i++) Buckets[i].Clear(-1);
            _startRealTime = Time.realtimeSinceStartupAsDouble;
        }

        public static DemographicGroup Classify(EntityGeneController genes)
        {
            if (genes == null) return DemographicGroup.Animal;
            if (genes.Capabilities.IsMicrobe) return DemographicGroup.Microbe;
            if (genes.Capabilities.IsSessilePlant || EcologyRoles.Classify(genes) == EcologyRole.Producer)
                return DemographicGroup.Plant;
            return DemographicGroup.Animal;
        }

        public static void RecordBirth(DarwinEntity child)
        {
            if (child == null) return;
            var group = Classify(child.Genes);
            var bucket = GetCurrentBucket();
            switch (group)
            {
                case DemographicGroup.Animal:
                    TotalAnimalBirths++;
                    bucket.AnimalBirths++;
                    break;
                case DemographicGroup.Plant:
                    TotalPlantBirths++;
                    bucket.PlantBirths++;
                    break;
                case DemographicGroup.Microbe:
                    TotalMicrobeBirths++;
                    bucket.MicrobeBirths++;
                    break;
            }
        }

        public static void RecordDeath(DarwinEntity victim, EntityLossCause cause)
        {
            if (victim == null) return;
            var group = Classify(victim.Genes);
            int cIdx = Mathf.Clamp((int)cause, 0, CauseCount - 1);
            var bucket = GetCurrentBucket();
            switch (group)
            {
                case DemographicGroup.Animal:
                    TotalAnimalDeaths++;
                    TotalAnimalDeathsByCause[cIdx]++;
                    bucket.AnimalDeaths++;
                    bucket.AnimalCauseCounts[cIdx]++;
                    if (victim.Genes != null && (victim.Genes.CurrentAge == AgeState.Infant || victim.Genes.IsIncubating))
                    {
                        TotalAnimalJuvenileDeaths++;
                        bucket.AnimalJuvenileDeaths++;
                    }
                    break;
                case DemographicGroup.Plant:
                    TotalPlantDeaths++;
                    TotalPlantDeathsByCause[cIdx]++;
                    bucket.PlantDeaths++;
                    bucket.PlantCauseCounts[cIdx]++;
                    break;
                case DemographicGroup.Microbe:
                    TotalMicrobeDeaths++;
                    TotalMicrobeDeathsByCause[cIdx]++;
                    bucket.MicrobeDeaths++;
                    break;
            }
        }

        public static DemographicSnapshot CaptureSnapshot()
        {
            var animalCauses = new long[CauseCount];
            var plantCauses = new long[CauseCount];
            Array.Copy(TotalAnimalDeathsByCause, animalCauses, CauseCount);
            Array.Copy(TotalPlantDeathsByCause, plantCauses, CauseCount);
            return new DemographicSnapshot
            {
                RealTimeSeconds = Time.realtimeSinceStartupAsDouble,
                AnimalBirths = TotalAnimalBirths,
                PlantBirths = TotalPlantBirths,
                MicrobeBirths = TotalMicrobeBirths,
                AnimalDeaths = TotalAnimalDeaths,
                PlantDeaths = TotalPlantDeaths,
                MicrobeDeaths = TotalMicrobeDeaths,
                AnimalJuvenileDeaths = TotalAnimalJuvenileDeaths,
                AnimalDeathsByCause = animalCauses,
                PlantDeathsByCause = plantCauses
            };
        }

        /// <summary>
        /// ★ 新增：查询最近 minutes 分钟（<= 0 表示全程累计）的动植物出生/死亡率与动物专属死因。
        /// </summary>
        public static DemographicWindowSummary QueryWindow(int minutes, int currentAnimals, int currentPlants, int currentMicrobes)
        {
            var s = new DemographicWindowSummary { RequestedMinutes = minutes };
            double now = Time.realtimeSinceStartupAsDouble;
            double totalElapsedMin = Math.Max(0.1d, (now - _startRealTime) / 60.0d);

            if (minutes <= 0)
            {
                s.EffectiveMinutes = (float)totalElapsedMin;
                s.AnimalBirths = TotalAnimalBirths;
                s.AnimalDeaths = TotalAnimalDeaths;
                s.AnimalJuvenileDeaths = TotalAnimalJuvenileDeaths;
                s.PlantBirths = TotalPlantBirths;
                s.PlantDeaths = TotalPlantDeaths;
                s.MicrobeBirths = TotalMicrobeBirths;
                s.MicrobeDeaths = TotalMicrobeDeaths;
                FillCauses(ref s, TotalAnimalDeathsByCause, TotalPlantDeathsByCause);
            }
            else
            {
                int clampedMin = Mathf.Clamp(minutes, 1, MaxRollingMinutes);
                s.EffectiveMinutes = (float)Math.Min(clampedMin, totalElapsedMin);
                long currentMinute = CurrentMinuteIndex();
                long minAllowed = currentMinute - clampedMin + 1;

                long[] aCauses = new long[CauseCount];
                long[] pCauses = new long[CauseCount];
                for (int i = 0; i < Buckets.Length; i++)
                {
                    var b = Buckets[i];
                    if (b.MinuteIndex < minAllowed || b.MinuteIndex > currentMinute) continue;
                    s.AnimalBirths += b.AnimalBirths;
                    s.AnimalDeaths += b.AnimalDeaths;
                    s.AnimalJuvenileDeaths += b.AnimalJuvenileDeaths;
                    s.PlantBirths += b.PlantBirths;
                    s.PlantDeaths += b.PlantDeaths;
                    s.MicrobeBirths += b.MicrobeBirths;
                    s.MicrobeDeaths += b.MicrobeDeaths;
                    for (int c = 0; c < CauseCount; c++)
                    {
                        aCauses[c] += b.AnimalCauseCounts[c];
                        pCauses[c] += b.PlantCauseCounts[c];
                    }
                }
                FillCauses(ref s, aCauses, pCauses);
            }

            float aBase = Mathf.Max(1, currentAnimals);
            float pBase = Mathf.Max(1, currentPlants);
            float mBase = Mathf.Max(1, currentMicrobes);

            s.AnimalBirthRatePct = s.AnimalBirths / aBase * 100f;
            s.AnimalDeathRatePct = s.AnimalDeaths / aBase * 100f;
            s.AnimalNetGrowthPct = (s.AnimalBirths - s.AnimalDeaths) / aBase * 100f;
            s.AnimalJuvenileMortalityPct = s.AnimalBirths > 0
                ? s.AnimalJuvenileDeaths / (float)s.AnimalBirths * 100f
                : (s.AnimalDeaths > 0 ? s.AnimalJuvenileDeaths / (float)s.AnimalDeaths * 100f : 0f);

            s.PlantBirthRatePct = s.PlantBirths / pBase * 100f;
            s.PlantDeathRatePct = s.PlantDeaths / pBase * 100f;
            s.PlantNetGrowthPct = (s.PlantBirths - s.PlantDeaths) / pBase * 100f;

            s.MicrobeBirthRatePct = s.MicrobeBirths / mBase * 100f;
            s.MicrobeDeathRatePct = s.MicrobeDeaths / mBase * 100f;

            return s;
        }

        public static string FormatAnimalCauseSummary(DemographicSnapshot from, DemographicSnapshot to)
        {
            if (from == null || to == null) return "-";
            long starv = DiffCause(from.AnimalDeathsByCause, to.AnimalDeathsByCause, EntityLossCause.Starvation);
            long combat = DiffCause(from.AnimalDeathsByCause, to.AnimalDeathsByCause, EntityLossCause.Combat);
            long drown = DiffCause(from.AnimalDeathsByCause, to.AnimalDeathsByCause, EntityLossCause.Drowning)
                       + DiffCause(from.AnimalDeathsByCause, to.AnimalDeathsByCause, EntityLossCause.DrowningAndTemperature);
            long temp = DiffCause(from.AnimalDeathsByCause, to.AnimalDeathsByCause, EntityLossCause.Temperature);
            long life = DiffCause(from.AnimalDeathsByCause, to.AnimalDeathsByCause, EntityLossCause.Lifespan);
            long disease = DiffCause(from.AnimalDeathsByCause, to.AnimalDeathsByCause, EntityLossCause.Disease);
            return $"饥饿{starv}/战斗{combat}/溺水{drown}/温度{temp}/寿终{life}/疾病{disease}";
        }

        public static string FormatAnimalCauseTotals()
        {
            long starv = TotalAnimalDeathsByCause[(int)EntityLossCause.Starvation];
            long combat = TotalAnimalDeathsByCause[(int)EntityLossCause.Combat];
            long drown = TotalAnimalDeathsByCause[(int)EntityLossCause.Drowning]
                       + TotalAnimalDeathsByCause[(int)EntityLossCause.DrowningAndTemperature];
            long temp = TotalAnimalDeathsByCause[(int)EntityLossCause.Temperature];
            long life = TotalAnimalDeathsByCause[(int)EntityLossCause.Lifespan];
            long disease = TotalAnimalDeathsByCause[(int)EntityLossCause.Disease];
            return $"饥饿={starv} 战斗={combat} 溺水={drown} 温度={temp} 寿终={life} 疾病={disease}";
        }

        public static string FormatPlantCauseTotals()
        {
            long starv = TotalPlantDeathsByCause[(int)EntityLossCause.Starvation];
            long combat = TotalPlantDeathsByCause[(int)EntityLossCause.Combat];
            long temp = TotalPlantDeathsByCause[(int)EntityLossCause.Temperature]
                      + TotalPlantDeathsByCause[(int)EntityLossCause.DrowningAndTemperature];
            long life = TotalPlantDeathsByCause[(int)EntityLossCause.Lifespan];
            long disease = TotalPlantDeathsByCause[(int)EntityLossCause.Disease];
            return $"饥饿/竞争={starv} 被啃食={combat} 温度={temp} 寿终={life} 疾病={disease}";
        }

        private static long DiffCause(long[] from, long[] to, EntityLossCause cause)
        {
            int idx = (int)cause;
            return Math.Max(0L, to[idx] - from[idx]);
        }

        private static void FillCauses(ref DemographicWindowSummary s, long[] aCauses, long[] pCauses)
        {
            s.AnimalStarvation = aCauses[(int)EntityLossCause.Starvation];
            s.AnimalCombat = aCauses[(int)EntityLossCause.Combat];
            s.AnimalDrowning = aCauses[(int)EntityLossCause.Drowning] + aCauses[(int)EntityLossCause.DrowningAndTemperature];
            s.AnimalTemperature = aCauses[(int)EntityLossCause.Temperature];
            s.AnimalLifespan = aCauses[(int)EntityLossCause.Lifespan];
            s.AnimalDisease = aCauses[(int)EntityLossCause.Disease];

            s.PlantStarvation = pCauses[(int)EntityLossCause.Starvation];
            s.PlantCombat = pCauses[(int)EntityLossCause.Combat];
            s.PlantTemperature = pCauses[(int)EntityLossCause.Temperature] + pCauses[(int)EntityLossCause.DrowningAndTemperature];
            s.PlantLifespan = pCauses[(int)EntityLossCause.Lifespan];
        }

        private static long CurrentMinuteIndex()
        {
            double elapsed = Math.Max(0d, Time.realtimeSinceStartupAsDouble - _startRealTime);
            return (long)(elapsed / 60.0d);
        }

        private static MinuteBucket GetCurrentBucket()
        {
            long minuteIndex = CurrentMinuteIndex();
            int slot = (int)(minuteIndex % MaxRollingMinutes);
            var bucket = Buckets[slot];
            if (bucket.MinuteIndex != minuteIndex)
                bucket.Clear(minuteIndex);
            return bucket;
        }
    }
}
