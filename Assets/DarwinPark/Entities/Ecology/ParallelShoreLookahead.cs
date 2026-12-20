using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using DarwinPark.Core;
using DarwinPark.Planet;
using UnityEngine;

namespace DarwinPark.Entities.Ecology
{
    /// <summary>
    /// ★ 新增（阶段 4.2 多核优化）：近岸移动实体 11 角度海岸前瞻多核预计算缓存。
    /// - 每帧在模拟批次前基于只读 LandNavigationGraph.ShoreDistance 预筛近岸陆生移动个体（<= 6.5m）；
    /// - 在 Parallel.For 中纯数学执行 11 角度 Segment 前瞻，输出安全切向方向至帧内缓存；
    /// - EntityWaterNavigation.SteerSafeVelocity 若命中同帧同向缓存直接 O(1) 返回，消除主线程岸线绕行瓶颈。
    /// </summary>
    public static class ParallelShoreLookahead
    {
        private const float CoastalFilterMeters = 6.5f;
        private const int ParallelThreshold = 32;
        private const int ChunkSize = 16;

        private static readonly float[] SteerAngles = { 25f, -25f, 50f, -50f, 80f, -80f, 110f, -110f, 145f, -145f, 180f };

        private struct InputItem
        {
            public int InstanceId;
            public Vector3 WorldPos;
            public Vector3 StartLocal;
            public Vector3 RadialWorld;
            public Vector3 DesiredDir;
            public float Speed;
            public float BodyRadius;
        }

        public struct CachedResult
        {
            public Vector3 DesiredDir;
            public Vector3 SafeDir;
            public float SpeedScale;
            public bool ShoreBlocked;
            public bool Valid;
        }

        private static InputItem[] _inputs = Array.Empty<InputItem>();
        private static CachedResult[] _outputs = Array.Empty<CachedResult>();
        private static readonly Dictionary<int, CachedResult> FrameCache = new(128);
        private static int _lastFrame = -1;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        public static void Reset()
        {
            _inputs = Array.Empty<InputItem>();
            _outputs = Array.Empty<CachedResult>();
            FrameCache.Clear();
            _lastFrame = -1;
        }

        public static void UpdateForFrame()
        {
            int frame = Time.frameCount;
            if (frame == _lastFrame) return;
            _lastFrame = frame;
            FrameCache.Clear();

            if (!SimulationOptimization.Current.multicoreGeneEvaluation) return;
            var planet = EcologyQueries.Planet;
            var graph = planet?.Data?.Navigation;
            if (graph == null || graph.ShoreDistance == null) return;

            var all = EntityRegistry.All;
            if (all.Count < 64) return;

            Matrix4x4 toLocal = planet.transform.worldToLocalMatrix;
            Matrix4x4 toWorld = planet.transform.localToWorldMatrix;
            Vector3 planetCenter = planet.transform.position;

            // 1) 主线程轻量筛选近岸活跃移动陆生实体
            int count = 0;
            foreach (var e in all)
            {
                if (e == null || !EcologyQueries.Alive(e) || e.Genes == null) continue;
                var caps = e.Genes.Capabilities;
                if (caps.IsSessilePlant || caps.IsMicrobe || caps.BaseMoveSpeed <= 0f || caps.BaseSwimSpeed > 0f || caps.WaterBreathing > 0f)
                    continue;

                var rb = e.GetComponent<Rigidbody>();
                if (rb == null || rb.isKinematic) continue;
                Vector3 vel = rb.linearVelocity;
                if (vel.sqrMagnitude < 0.04f) continue;

                Vector3 worldPos = e.transform.position;
                Vector3 startLocal = toLocal.MultiplyPoint3x4(worldPos);
                Vector3 startDir = startLocal.normalized;
                int cell = graph.Cell(startDir);
                if (cell < 0 || cell >= graph.ShoreDistance.Length) continue;
                if (graph.ShoreDistance[cell] > CoastalFilterMeters || !graph.Dry(startDir)) continue;

                Vector3 radial = (worldPos - planetCenter).normalized;
                Vector3 tangent = Vector3.ProjectOnPlane(vel, radial);
                float speed = tangent.magnitude;
                if (speed < 0.1f) continue;

                if (count >= _inputs.Length)
                {
                    int cap = Mathf.Max(64, _inputs.Length == 0 ? 128 : _inputs.Length * 2);
                    Array.Resize(ref _inputs, cap);
                    Array.Resize(ref _outputs, cap);
                }

                _inputs[count++] = new InputItem
                {
                    InstanceId = e.GetInstanceID(),
                    WorldPos = worldPos,
                    StartLocal = startLocal,
                    RadialWorld = radial,
                    DesiredDir = tangent / speed,
                    Speed = speed,
                    BodyRadius = 0.55f
                };
            }

            if (count == 0) return;

            // 2) 并行 11 角度 Segment 前瞻（纯数学，只读 LandNavigationGraph）
            var inputs = _inputs;
            var outputs = _outputs;
            Action<int> evalOne = idx =>
            {
                ref readonly var item = ref inputs[idx];
                float lookDist = Mathf.Clamp(Mathf.Max(item.Speed * 0.35f, item.BodyRadius + 1.25f), 0.6f, 3.2f);
                if (IsLandDirectionSafePure(graph, toLocal, toWorld, item.StartLocal, item.DesiredDir, lookDist, item.BodyRadius))
                {
                    outputs[idx] = new CachedResult
                    {
                        DesiredDir = item.DesiredDir,
                        SafeDir = item.DesiredDir,
                        SpeedScale = 1f,
                        ShoreBlocked = false,
                        Valid = true
                    };
                    return;
                }

                for (int a = 0; a < SteerAngles.Length; a++)
                {
                    float angle = SteerAngles[a];
                    Vector3 candDir = Vector3.ProjectOnPlane(Quaternion.AngleAxis(angle, item.RadialWorld) * item.DesiredDir, item.RadialWorld).normalized;
                    if (candDir.sqrMagnitude < 0.5f) continue;
                    float candLook = Mathf.Abs(angle) > 100f ? lookDist * 0.75f : lookDist;
                    if (IsLandDirectionSafePure(graph, toLocal, toWorld, item.StartLocal, candDir, candLook, item.BodyRadius))
                    {
                        float speedScale = Mathf.Abs(angle) <= 60f ? 0.90f : (Mathf.Abs(angle) <= 100f ? 0.78f : 0.65f);
                        outputs[idx] = new CachedResult
                        {
                            DesiredDir = item.DesiredDir,
                            SafeDir = candDir,
                            SpeedScale = speedScale,
                            ShoreBlocked = true,
                            Valid = true
                        };
                        return;
                    }
                }

                outputs[idx] = default;
            };

            if (count >= ParallelThreshold)
            {
                int chunks = (count + ChunkSize - 1) / ChunkSize;
                Parallel.For(0, chunks, c =>
                {
                    int start = c * ChunkSize;
                    int end = start + ChunkSize;
                    if (end > count) end = count;
                    for (int i = start; i < end; i++) evalOne(i);
                });
            }
            else
            {
                for (int i = 0; i < count; i++) evalOne(i);
            }

            // 3) 写入帧内只读缓存
            for (int i = 0; i < count; i++)
            {
                if (_outputs[i].Valid)
                    FrameCache[_inputs[i].InstanceId] = _outputs[i];
            }
        }

        public static bool TryConsume(object ownerKey, Vector3 desiredDir, float speed, out Vector3 steeredVelocity, out bool shoreBlocked)
        {
            steeredVelocity = Vector3.zero;
            shoreBlocked = false;
            if (FrameCache.Count == 0 || ownerKey is not Component comp) return false;
            if (!FrameCache.TryGetValue(comp.GetInstanceID(), out var res) || !res.Valid) return false;
            // 仅当当前期望航向与本帧预计算航向夹角 <= 25° 时直接复用
            if (Vector3.Dot(desiredDir, res.DesiredDir) < 0.90f) return false;
            shoreBlocked = res.ShoreBlocked;
            steeredVelocity = res.SafeDir * (speed * res.SpeedScale);
            return true;
        }

        private static bool IsLandDirectionSafePure(
            LandNavigationGraph graph,
            Matrix4x4 toLocal,
            Matrix4x4 toWorld,
            Vector3 startLocal,
            Vector3 worldDir,
            float lookDist,
            float bodyRadius)
        {
            Vector3 localDir = toLocal.MultiplyVector(worldDir);
            float localMag = localDir.magnitude;
            if (localMag < 1e-5f) return true;
            Vector3 endLocal = startLocal + localDir * (lookDist / localMag);
            if (!graph.Segment(startLocal, endLocal)) return false;

            float sideOffset = Mathf.Max(0.25f, bodyRadius * 0.75f);
            Vector3 radialLocal = startLocal.normalized;
            Vector3 sideLocal = Vector3.Cross(radialLocal, localDir / localMag);
            if (sideLocal.sqrMagnitude < 1e-5f) return true;
            sideLocal.Normalize();
            Vector3 leftEnd = endLocal + sideLocal * sideOffset;
            Vector3 rightEnd = endLocal - sideLocal * sideOffset;
            return graph.Dry(leftEnd.normalized) && graph.Dry(rightEnd.normalized);
        }
    }
}
