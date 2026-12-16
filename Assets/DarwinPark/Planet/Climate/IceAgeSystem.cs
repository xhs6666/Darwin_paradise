using DarwinPark.Core;
using UnityEngine;

namespace DarwinPark.Planet
{
    /// <summary>
    /// ★ 新增：冰期与海冰陆桥系统。
    /// 当全球进入周期性冰期、触发寒潮/冰期灾害或局部气温低于冰点(-4°C)时，海面冻结形成可通行冰桥，
    /// 允许陆生生物安全渡海迁徙至新大陆（不溺水，但仍受低温适应选择压力）。
    /// </summary>
    public static class IceAgeSystem
    {
        public static bool PeriodicIceAgeEnabled { get; set; } = true;
        public static bool ManualIceAgeOverride { get; set; }
        public static float CycleYears { get; set; } = 10f;
        public static float DurationYears { get; set; } = 2f;
        public static float SeaFreezeTempC { get; set; } = -4f;

        private const float SecondsPerYear = 3650f; // 365天 * 10秒

        /// <summary>当前星球是否正处于冰期（周期冰期 / 手动冰期 / 寒潮灾害 / 全球低温）。</summary>
        public static bool IsIceAgeActive
        {
            get
            {
                if (ManualIceAgeOverride) return true;
                if (ClimateDataHub.BaseTemperature <= 6f) return true;

                // 检查当前是否有活跃寒潮/冰期灾变
                var active = CatastrophicDisasters.Current;
                if (active != null && active.Count > 0)
                {
                    float now = ServiceLocator.TryGet<SimulationClock>(out var clk) ? clk.GameTime : 0f;
                    for (int i = 0; i < active.Count; i++)
                    {
                        var d = active[i];
                        if (d.endsAt > now && d.kind == CatastrophicDisasterKind.ColdSnap)
                            return true;
                    }
                }

                // 周期性冰期（如每 10 游戏年出现 2 年冰期，首轮从第 8 年开始）
                if (PeriodicIceAgeEnabled && ServiceLocator.TryGet<SimulationClock>(out var clock))
                {
                    float years = clock.GameTime / SecondsPerYear;
                    if (years >= 8f)
                    {
                        float cycle = Mathf.Max(3f, CycleYears);
                        float phase = (years - 8f) % cycle;
                        if (phase < Mathf.Clamp(DurationYears, 0.5f, cycle * 0.5f))
                            return true;
                    }
                }
                return false;
            }
        }

        /// <summary>判断指定世界坐标处的海面是否已结冰形成可通行海冰陆桥。</summary>
        public static bool IsSeaFrozenAt(Vector3 worldPos)
        {
            if (IsIceAgeActive) return true;
            var climate = PlanetClimateSystem.Instance;
            if (climate == null) return false;
            climate.GetTemperatureHumidity(worldPos, out float temp, out _);
            return temp <= SeaFreezeTempC;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Reset()
        {
            PeriodicIceAgeEnabled = true;
            ManualIceAgeOverride = false;
        }
    }
}
