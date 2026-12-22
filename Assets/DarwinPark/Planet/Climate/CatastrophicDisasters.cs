using System;
using System.Collections.Generic;
using DarwinPark.Core;
using UnityEngine;

namespace DarwinPark.Planet
{
    /// <summary>
    /// 扩展灾变类型（与原有暴雨/降雪气象灾害互补，不破坏原有气象着色器区域协议）。
    /// </summary>
    public enum CatastrophicDisasterKind
    {
        Meteor = 0,     // 陨石撞击
        Volcano = 1,    // 火山喷发
        Heatwave = 2,   // 气温骤升（极端热浪）
        ColdSnap = 3,   // 气温骤降（极寒冰期）
        AcidRain = 4,   // 酸雨腐蚀
        Drought = 5     // 持续干旱
    }

    /// <summary>
    /// 灾害事件系统可选的统一灾害类型。
    /// </summary>
    public enum DisasterEventKind
    {
        Random = 0,
        Rain = 1,
        Snow = 2,
        Meteor = 3,
        Volcano = 4,
        Heatwave = 5,
        ColdSnap = 6,
        AcidRain = 7,
        Drought = 8
    }

    [Serializable]
    public sealed class CatastrophicDisaster
    {
        public string id;
        public CatastrophicDisasterKind kind;
        public Vector3 centerDirection;
        public float radiusRadians;
        public float durationDays;
        public float startedAt;
        public float endsAt;
        public float temperatureDelta;
        public bool isGlobal;
        public bool impactApplied;

        public bool Contains(Vector3 localDirection)
        {
            if (isGlobal) return true;
            return Vector3.Dot(centerDirection, localDirection) >= Mathf.Cos(Mathf.Max(0.01f, radiusRadians));
        }

        public float Progress(float gameTime)
        {
            float span = Mathf.Max(0.01f, endsAt - startedAt);
            return Mathf.Clamp01((gameTime - startedAt) / span);
        }
    }

    /// <summary>
    /// ★ 新增：陨石撞击、火山喷发与气温大幅变化（热浪/极寒）运行态管理与气候叠加层。
    /// </summary>
    public static class CatastrophicDisasters
    {
        public const int Capacity = 8;
        public const float GameSecondsPerDay = WeatherDisasters.GameSecondsPerDay;
        public const float DefaultTempDelta = 28f;

        private static readonly List<CatastrophicDisaster> Active = new();
        private static int _seq;

        public static IReadOnlyList<CatastrophicDisaster> Current => Active;
        public static event Action<CatastrophicDisaster> OnDisasterStarted;

        public static string KindLabel(CatastrophicDisasterKind kind) => kind switch
        {
            CatastrophicDisasterKind.Meteor => "陨石撞击",
            CatastrophicDisasterKind.Volcano => "火山喷发",
            CatastrophicDisasterKind.Heatwave => "气温骤升",
            CatastrophicDisasterKind.ColdSnap => "气温骤降",
            CatastrophicDisasterKind.AcidRain => "酸雨",
            CatastrophicDisasterKind.Drought => "干旱",
            _ => "未知灾害"
        };

        public static string EventKindLabel(DisasterEventKind kind) => kind switch
        {
            DisasterEventKind.Random => "随机灾害",
            DisasterEventKind.Rain => "暴雨",
            DisasterEventKind.Snow => "降雪",
            DisasterEventKind.Meteor => "陨石撞击",
            DisasterEventKind.Volcano => "火山喷发",
            DisasterEventKind.Heatwave => "气温骤升",
            DisasterEventKind.ColdSnap => "气温骤降",
            DisasterEventKind.AcidRain => "酸雨",
            DisasterEventKind.Drought => "干旱",
            _ => "随机灾害"
        };

        public static bool TryStart(
            CatastrophicDisasterKind kind,
            Vector3 centerDirection,
            float areaPercent,
            float days,
            float tempDelta = DefaultTempDelta,
            bool isGlobal = false,
            bool fromEventSystem = false)
        {
            if (!WorldRuntimeGate.Ready || !ServiceLocator.TryGet<SimulationClock>(out var clock)) return false;
            if (!fromEventSystem && (WorldAuthority.Online || !WorldAuthority.CanSandboxEdit)) return false;

            Expire(clock.GameTime);
            if (Active.Count >= Capacity) return false;

            float clampedDays = Mathf.Clamp(float.IsFinite(days) ? days : 3f, 0.2f, 365f);
            float clampedArea = Mathf.Clamp(float.IsFinite(areaPercent) ? areaPercent : 0.75f, 0.03f, 5f);
            float clampedDelta = Mathf.Clamp(float.IsFinite(tempDelta) ? Mathf.Abs(tempDelta) : DefaultTempDelta, 5f, 60f);

            Vector3 dir = centerDirection.sqrMagnitude > 0.0001f ? centerDirection.normalized : UnityEngine.Random.onUnitSphere;
            float radius = isGlobal ? Mathf.PI : WeatherDisasters.RadiusForArea(DisasterShape.Circle, clampedArea);

            var entry = new CatastrophicDisaster
            {
                id = $"cat_{++_seq}_{Mathf.FloorToInt(clock.GameTime)}",
                kind = kind,
                centerDirection = dir,
                radiusRadians = radius,
                durationDays = clampedDays,
                startedAt = clock.GameTime,
                endsAt = clock.GameTime + clampedDays * GameSecondsPerDay,
                temperatureDelta = clampedDelta,
                isGlobal = isGlobal,
                impactApplied = false
            };

            Active.Add(entry);
            OnDisasterStarted?.Invoke(entry);
            return true;
        }

        public static void Expire(float gameTime)
        {
            for (int i = Active.Count - 1; i >= 0; i--)
            {
                if (Active[i].endsAt <= gameTime)
                    Active.RemoveAt(i);
            }
        }

        public static void Clear()
        {
            Active.Clear();
        }

        public static void ApplyClimate(Vector3 localDirection, ref ClimateData climate)
        {
            if (Active.Count == 0) return;
            float now = ServiceLocator.TryGet<SimulationClock>(out var clock) ? clock.GameTime : 0f;

            for (int i = 0; i < Active.Count; i++)
            {
                var d = Active[i];
                if (d.endsAt <= now) continue;
                if (!d.Contains(localDirection)) continue;

                switch (d.kind)
                {
                    case CatastrophicDisasterKind.Heatwave:
                        climate.Temperature += d.temperatureDelta;
                        climate.Humidity = Mathf.Clamp(climate.Humidity - 25f, 0f, 100f);
                        break;
                    case CatastrophicDisasterKind.ColdSnap:
                        climate.Temperature -= d.temperatureDelta;
                        break;
                    case CatastrophicDisasterKind.AcidRain:
                        // ★ 新增（阶段 2.6）：酸雨提升局部湿度并略微降温，伴随绿色酸雾视觉与轻度酸蚀。
                        climate.Humidity = Mathf.Clamp(climate.Humidity + 35f, 0f, 100f);
                        climate.Temperature -= 3f;
                        break;
                    case CatastrophicDisasterKind.Drought:
                        // ★ 新增（阶段 2.6）：持续干旱大幅削减湿度并抬升气温，伴随琥珀色热霾与扬尘粒子。
                        climate.Humidity = Mathf.Clamp(climate.Humidity - 45f, 0f, 100f);
                        climate.Temperature += Mathf.Clamp(d.temperatureDelta * 0.4f, 6f, 16f);
                        break;
                    case CatastrophicDisasterKind.Volcano:
                        climate.Temperature += 42f;
                        climate.Humidity = Mathf.Clamp(climate.Humidity - 30f, 0f, 100f);
                        break;
                    case CatastrophicDisasterKind.Meteor:
                    {
                        float p = d.Progress(now);
                        // 撞击初期短时高温冲击，随后进入扬尘核冬降温期
                        if (p < 0.2f)
                            climate.Temperature += 35f;
                        else
                            climate.Temperature -= 16f;
                        break;
                    }
                }
            }
        }

        public static CatastrophicDisaster[] Capture()
        {
            if (ServiceLocator.TryGet<SimulationClock>(out var clock)) Expire(clock.GameTime);
            var arr = new CatastrophicDisaster[Active.Count];
            for (int i = 0; i < Active.Count; i++) arr[i] = Clone(Active[i]);
            return arr;
        }

        public static void Restore(CatastrophicDisaster[] entries, float gameTime)
        {
            Active.Clear();
            if (entries == null) return;
            for (int i = 0; i < entries.Length && Active.Count < Capacity; i++)
            {
                var e = entries[i];
                if (e == null || e.endsAt <= gameTime) continue;
                if (!Enum.IsDefined(typeof(CatastrophicDisasterKind), e.kind)) continue;
                if (!float.IsFinite(e.radiusRadians) || !float.IsFinite(e.endsAt)) continue;
                Active.Add(Clone(e));
            }
        }

        private static CatastrophicDisaster Clone(CatastrophicDisaster src) => new()
        {
            id = src.id,
            kind = src.kind,
            centerDirection = src.centerDirection.sqrMagnitude > 0.0001f ? src.centerDirection.normalized : Vector3.up,
            radiusRadians = src.radiusRadians,
            durationDays = src.durationDays,
            startedAt = src.startedAt,
            endsAt = src.endsAt,
            temperatureDelta = src.temperatureDelta,
            isGlobal = src.isGlobal,
            impactApplied = src.impactApplied
        };
    }
}
