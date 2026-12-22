using System.Collections.Generic;
using DarwinPark.Core;
using DarwinPark.Entities.Ecology;
using DarwinPark.Entities.Stats;
using DarwinPark.Entities.Vitals;
using UnityEngine;

namespace DarwinPark.Entities.Simulation
{
    /// <summary>
    /// ★ 架构优化：集中式实体核心批处理驱动器。
    /// 将原本分散在 1000+ 实体上的 EntityVitals.Update()、EntityEnvironmentHazard.Update() 与 EntityStats.LateUpdate()
    /// 统一收口到单次 Update / LateUpdate 循环：
    /// 1) 消除每帧 3000+ 次 Unity C++→C# 托管消息跨界调用；
    /// 2) SimulationClock / dt / WorldAuthority 每帧仅查询一次；
    /// 3) EntityStats 外观配色仅在种群显示版本或群组版本实际变动时刷新，常规帧 0 遍历。
    /// </summary>
    [DefaultExecutionOrder(-50)]
    public sealed class EntityCoreTickBatch : MonoBehaviour
    {
        private static EntityCoreTickBatch _instance;
        private static readonly List<EntityVitals> Vitals = new(1024);
        private static readonly Dictionary<EntityVitals, int> VitalsIndex = new(1024);
        private static readonly List<EntityEnvironmentHazard> Hazards = new(1024);
        private static readonly Dictionary<EntityEnvironmentHazard, int> HazardsIndex = new(1024);
        private static readonly List<EntityStats> Stats = new(1024);
        private static readonly Dictionary<EntityStats, int> StatsIndex = new(1024);

        private static long _lastDisplayRev = -1;
        private static long _lastGroupRev = -1;
        // ★ 架构优化（Phase I 8 分片时间片）：高人口时按 2/4/8 分片累加精确 dt，削减 50%~87.5% 逐帧代谢与环境开销且总模拟时间零误差。
        private static readonly float[] VitalsBucketDt = new float[8];
        private static readonly float[] HazardsBucketDt = new float[8];
        private static int _lastVitalsMask = 0;
        private static int _lastHazardsMask = 0;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatic()
        {
            _instance = null;
            Vitals.Clear();
            VitalsIndex.Clear();
            Hazards.Clear();
            HazardsIndex.Clear();
            Stats.Clear();
            StatsIndex.Clear();
            _lastDisplayRev = -1;
            _lastGroupRev = -1;
            System.Array.Clear(VitalsBucketDt, 0, 8);
            System.Array.Clear(HazardsBucketDt, 0, 8);
            _lastVitalsMask = 0;
            _lastHazardsMask = 0;
        }

        private static void EnsureRunner()
        {
            if (_instance != null || !Application.isPlaying) return;
            var go = new GameObject("EntityCoreTickBatch");
            DontDestroyOnLoad(go);
            _instance = go.AddComponent<EntityCoreTickBatch>();
        }

        public static void Register(EntityVitals item)
        {
            if (item == null || VitalsIndex.ContainsKey(item)) return;
            EnsureRunner();
            VitalsIndex[item] = Vitals.Count;
            Vitals.Add(item);
        }

        public static void Unregister(EntityVitals item)
        {
            if (item == null || !VitalsIndex.TryGetValue(item, out int idx)) return;
            int last = Vitals.Count - 1;
            if (idx != last)
            {
                var moved = Vitals[last];
                Vitals[idx] = moved;
                VitalsIndex[moved] = idx;
            }
            Vitals.RemoveAt(last);
            VitalsIndex.Remove(item);
        }

        public static void Register(EntityEnvironmentHazard item)
        {
            if (item == null || HazardsIndex.ContainsKey(item)) return;
            EnsureRunner();
            HazardsIndex[item] = Hazards.Count;
            Hazards.Add(item);
        }

        public static void Unregister(EntityEnvironmentHazard item)
        {
            if (item == null || !HazardsIndex.TryGetValue(item, out int idx)) return;
            int last = Hazards.Count - 1;
            if (idx != last)
            {
                var moved = Hazards[last];
                Hazards[idx] = moved;
                HazardsIndex[moved] = idx;
            }
            Hazards.RemoveAt(last);
            HazardsIndex.Remove(item);
        }

        public static void Register(EntityStats item)
        {
            if (item == null || StatsIndex.ContainsKey(item)) return;
            EnsureRunner();
            StatsIndex[item] = Stats.Count;
            Stats.Add(item);
        }

        public static void Unregister(EntityStats item)
        {
            if (item == null || !StatsIndex.TryGetValue(item, out int idx)) return;
            int last = Stats.Count - 1;
            if (idx != last)
            {
                var moved = Stats[last];
                Stats[idx] = moved;
                StatsIndex[moved] = idx;
            }
            Stats.RemoveAt(last);
            StatsIndex.Remove(item);
        }

        private void Update()
        {
            if (WorldAuthority.IsReplica) return;
            bool hasClock = ServiceLocator.TryGet<SimulationClock>(out var clock);
            if (hasClock && !clock.IsRunning) return;
            float dt = hasClock ? clock.GameDeltaTime : Time.deltaTime;
            if (dt <= 0f) return;

            // ★ Phase I 优化：>600 实体 Vitals 2 分片、>1400 实体 4 分片；配合修复后的 ParallelVitalsBatch（无多子步回退）彻底消灭主线程代谢热点。
            int frame = Time.frameCount;
            int vMask = Vitals.Count > 1400 ? 3 : (Vitals.Count > 600 ? 1 : 0);
            if (vMask != _lastVitalsMask)
            {
                // 分片模式切换时清零旧桶避免跨档跳变
                System.Array.Clear(VitalsBucketDt, 0, 8);
                _lastVitalsMask = vMask;
            }
            if (vMask == 0)
            {
                if (!ParallelVitalsBatch.TryExecute(Vitals, dt, 0, 0))
                {
                    for (int i = Vitals.Count - 1; i >= 0; i--)
                    {
                        if (i >= Vitals.Count) continue;
                        var v = Vitals[i];
                        if (v != null && v.isActiveAndEnabled)
                            v.TickFromBatch(dt);
                    }
                }
            }
            else
            {
                for (int b = 0; b <= vMask; b++) VitalsBucketDt[b] += dt;
                int activeSlice = frame & vMask;
                float sliceDt = VitalsBucketDt[activeSlice];
                VitalsBucketDt[activeSlice] = 0f;
                if (!ParallelVitalsBatch.TryExecute(Vitals, sliceDt, vMask, activeSlice))
                {
                    for (int i = Vitals.Count - 1; i >= 0; i--)
                    {
                        if (i >= Vitals.Count) continue;
                        var v = Vitals[i];
                        if (v != null && v.isActiveAndEnabled && (v.GetInstanceID() & vMask) == activeSlice)
                            v.TickFromBatch(sliceDt);
                    }
                }
            }

            // ★ Phase I 优化：环境温度/湿度/溺水本身低频变化，>300 实体即启 4 分片（15Hz），>1200 实体启 8 分片（7.5Hz），精确累加 sliceDt 零误差，直降 75%~87.5% 环境开销。
            int hMask = Hazards.Count > 1200 ? 7 : (Hazards.Count > 300 ? 3 : 0);
            if (hMask != _lastHazardsMask)
            {
                System.Array.Clear(HazardsBucketDt, 0, 8);
                _lastHazardsMask = hMask;
            }
            if (hMask == 0)
            {
                for (int i = Hazards.Count - 1; i >= 0; i--)
                {
                    if (i >= Hazards.Count) continue;
                    var h = Hazards[i];
                    if (h != null && h.isActiveAndEnabled)
                        h.TickFromBatch(dt);
                }
            }
            else
            {
                for (int b = 0; b <= hMask; b++) HazardsBucketDt[b] += dt;
                int activeSlice = frame & hMask;
                float sliceDt = HazardsBucketDt[activeSlice];
                HazardsBucketDt[activeSlice] = 0f;
                for (int i = Hazards.Count - 1; i >= 0; i--)
                {
                    if (i >= Hazards.Count) continue;
                    var h = Hazards[i];
                    if (h != null && h.isActiveAndEnabled && (h.GetInstanceID() & hMask) == activeSlice)
                        h.TickFromBatch(sliceDt);
                }
            }

            // ★ Phase III 优化：维护近景物理代理预算池（上限 64）并对远景已卸载移动实体执行 Burst 球面运动学推进。
            CoreSim.EntityPhysicsProxyBudget.Tick(dt);
        }

        private void LateUpdate()
        {
            long displayRev = PopulationArchive.DisplayRevision;
            long groupRev = PopulationGroupIndex.Revision;
            if (displayRev == _lastDisplayRev && groupRev == _lastGroupRev)
                return;

            _lastDisplayRev = displayRev;
            _lastGroupRev = groupRev;

            for (int i = Stats.Count - 1; i >= 0; i--)
            {
                if (i >= Stats.Count) continue;
                var s = Stats[i];
                if (s != null && s.isActiveAndEnabled)
                    s.RefreshAppearanceIfNeeded(displayRev);
            }
        }

        private void OnDisable() => ParallelVitalsBatch.CompletePending();

        private void OnDestroy()
        {
            ParallelVitalsBatch.CompletePending();
            CoreSim.SimSpatialAndEventPipeline.DisposeAll();
            CoreSim.PlanetBurstFieldCache.DisposeAll();
            CoreSim.EntitySimStore.DisposeAll();
            if (_instance == this) _instance = null;
        }
    }
}
