using DarwinPark.Core;
using DarwinPark.Entities.Ecology;
using DarwinPark.Planet;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using UnityEngine;

namespace DarwinPark.Entities.CoreSim
{
    /// <summary>
    /// ★ 阶段 C（Hybrid DOD M3 · 气候场非托管缓存与 Burst 批量采样）：
    /// 将当前月份星球温度/湿度经纬网格一次性烘焙为只读 NativeArray，
    /// 由 [BurstCompile] IJobParallelFor 并发为 EntitySimStore 中所有实体预计算局部温度与湿度，
    /// 消除高实体量下 EntityEnvironmentHazard 每帧数万次托管气候采样调用。
    /// </summary>
    public static class PlanetBurstClimateCache
    {
        public struct ClimateSample
        {
            public float Temperature;
            public float Humidity;
            public byte Valid;
        }

        [BurstCompile]
        private struct BatchClimateSampleJob : IJobParallelFor
        {
            [ReadOnly] public NativeArray<SimTransform> Transforms;
            [ReadOnly] public NativeArray<float> TempGrid;
            [ReadOnly] public NativeArray<float> HumidGrid;
            public Matrix4x4 ToLocal;
            public int GridW;
            public int GridH;
            [WriteOnly] public NativeArray<ClimateSample> Samples;

            public void Execute(int i)
            {
                SimTransform tr = Transforms[i];
                if ((tr.Flags & (uint)SimEntityFlags.Dead) != 0)
                {
                    Samples[i] = default;
                    return;
                }

                Vector3 local = ToLocal.MultiplyPoint3x4(tr.Position);
                float sqr = local.sqrMagnitude;
                Vector3 dir = sqr > 1e-8f ? local / Mathf.Sqrt(sqr) : Vector3.up;

                // 与 PlanetTerrainSampler.DirectionToUV 完全一致：Atan2(x, z)
                float u = Mathf.Repeat(Mathf.Atan2(dir.x, dir.z) / (2f * Mathf.PI) + 0.5f, 1f);
                float v = Mathf.Clamp01(Mathf.Asin(Mathf.Clamp(dir.y, -1f, 1f)) / Mathf.PI + 0.5f);

                int x = Mathf.Clamp((int)(u * GridW), 0, GridW - 1);
                int y = Mathf.Clamp((int)(v * GridH), 0, GridH - 1);
                int idx = y * GridW + x;
                Samples[i] = new ClimateSample
                {
                    Temperature = TempGrid[idx],
                    Humidity = HumidGrid[idx],
                    Valid = 1
                };
            }
        }

        private const int BakeW = 48;
        private const int BakeH = 24;
        private const int BakeCells = BakeW * BakeH;
        private const int MinEntitiesForBurst = 128;

        private static PlanetClimateSystem _bakedSystem;
        private static float _lastGridBakeTime = -999f;
        private static NativeArray<float> _tempGrid;
        private static NativeArray<float> _humidGrid;
        private static NativeArray<ClimateSample> _samples;
        private static int _sampleCount;
        private static float _lastRunTime = -999f;
        private static bool _hookedQuit;

        public static bool IsReady => _samples.IsCreated && _sampleCount > 0;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatic()
        {
            DisposeAll();
            if (!_hookedQuit)
            {
                _hookedQuit = true;
                Application.quitting += DisposeAll;
            }
        }

        public static void DisposeAll()
        {
            if (_tempGrid.IsCreated) _tempGrid.Dispose();
            if (_humidGrid.IsCreated) _humidGrid.Dispose();
            if (_samples.IsCreated) _samples.Dispose();
            _bakedSystem = null;
            _lastGridBakeTime = -999f;
            _sampleCount = 0;
            _lastRunTime = -999f;
        }

        private static void EnsureSampleCapacity(int needed)
        {
            if (_samples.IsCreated && _samples.Length >= needed) return;
            int cap = Mathf.Max(1024, needed + (needed >> 1));
            if (_samples.IsCreated) _samples.Dispose();
            _samples = new NativeArray<ClimateSample>(cap, Allocator.Persistent);
        }

        private static bool EnsureClimateGridBaked(PlanetTerrainMeshBuilder planet, PlanetClimateSystem climateSystem, float gameTime)
        {
            if (planet == null || climateSystem == null) return false;
            if (ReferenceEquals(_bakedSystem, climateSystem) && _tempGrid.IsCreated && (gameTime - _lastGridBakeTime) < 12.0f)
                return true;

            if (!_tempGrid.IsCreated)
            {
                _tempGrid = new NativeArray<float>(BakeCells, Allocator.Persistent);
                _humidGrid = new NativeArray<float>(BakeCells, Allocator.Persistent);
            }

            Vector3 center = planet.transform.position;
            float sampleR = planet.WaterRadius > 1f ? planet.WaterRadius : planet.radius;
            for (int y = 0; y < BakeH; y++)
            {
                float v = (y + 0.5f) / BakeH;
                for (int x = 0; x < BakeW; x++)
                {
                    float u = (x + 0.5f) / BakeW;
                    Vector3 dir = PlanetTerrainSampler.DirectionFromUV(u, v);
                    Vector3 worldPos = center + planet.transform.TransformVector(dir * sampleR);
                    climateSystem.GetTemperatureHumidity(worldPos, out float t, out float h);
                    int idx = y * BakeW + x;
                    _tempGrid[idx] = t;
                    _humidGrid[idx] = h;
                }
            }
            _bakedSystem = climateSystem;
            _lastGridBakeTime = gameTime;
            return true;
        }

        public static void UpdateIfNeeded(float gameTime)
        {
            if (WorldAuthority.IsReplica || !SimulationOptimization.Current.multicoreGeneEvaluation) return;
            int count = EntitySimStore.Count;
            if (count < MinEntitiesForBurst || !EntitySimStore.IsCreated) return;

            float interval = count > 1000 ? 1.5f : 0.85f;
            if (gameTime - _lastRunTime < interval) return;
            _lastRunTime = gameTime;

            var planet = EcologyQueries.Planet;
            var climateSystem = PlanetClimateSystem.Instance;
            if (planet == null || climateSystem == null) return;
            if (!EnsureClimateGridBaked(planet, climateSystem, gameTime)) return;

            EnsureSampleCapacity(count);
            var job = new BatchClimateSampleJob
            {
                Transforms = EntitySimStore.Transforms,
                TempGrid = _tempGrid,
                HumidGrid = _humidGrid,
                ToLocal = planet.transform.worldToLocalMatrix,
                GridW = BakeW,
                GridH = BakeH,
                Samples = _samples
            };
            job.Schedule(count, 64).Complete();
            _sampleCount = count;
        }

        public static bool TryReadSample(EntityHandle handle, out float temperature, out float humidity)
        {
            temperature = 0f;
            humidity = 0f;
            if (!IsReady || !EntitySimStore.TryGetDenseSlot(handle, out int slot)) return false;
            if ((uint)slot >= (uint)_sampleCount) return false;
            var s = _samples[slot];
            if (s.Valid == 0) return false;
            temperature = s.Temperature;
            humidity = s.Humidity;
            return true;
        }
    }
}
