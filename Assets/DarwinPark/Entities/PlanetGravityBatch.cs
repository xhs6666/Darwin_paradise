using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using DarwinPark.Core;
using DarwinPark.Entities.CoreSim;
using DarwinPark.Planet;
using Unity.Collections;
using Unity.Jobs;
using UnityEngine;

namespace DarwinPark.Entities
{
    // ★ 新增：一个物理回调按星球共享该步的不变数据，刚体接触及手控仍由原有物理入口处理。
    internal sealed class PlanetGravityBatch : MonoBehaviour
    {
        private static PlanetGravityBatch _instance;
        internal static int StepCounter { get; private set; }
        private readonly List<PlanetGravity> _bodies = new();
        private readonly Dictionary<Transform, PlanetGroundFrame> _frames = new();
        private readonly List<(PlanetGravity body, Transform planet)> _groundRequests = new();
        private Vector3[] _parPositions = Array.Empty<Vector3>();
        private Vector3[] _parLocals = Array.Empty<Vector3>();
        private EntityGroundSample[] _parSamples = Array.Empty<EntityGroundSample>();
        private RadialSurfaceHit[] _parSurfaces = Array.Empty<RadialSurfaceHit>();
        private float[] _parWaters = Array.Empty<float>();
        private bool[] _parFound = Array.Empty<bool>();
        // ★ 阶段 A（Hybrid DOD M1）：Burst 并行地形探针非托管缓冲（替代 .NET Parallel.For，零 GC / 无线程池争用）
        private NativeArray<Vector3> _burstPositions;
        private NativeArray<BurstGravityProbeOutput> _burstOutputs;
        private NativeArray<float> _dummyShoreField;

        private void EnsureBurstBuffers(int needed)
        {
            if (!_dummyShoreField.IsCreated)
                _dummyShoreField = new NativeArray<float>(1, Allocator.Persistent);
            if (_burstPositions.IsCreated && _burstPositions.Length >= needed) return;
            int cap = Mathf.Max(256, needed + (needed >> 2));
            if (_burstPositions.IsCreated) _burstPositions.Dispose();
            if (_burstOutputs.IsCreated) _burstOutputs.Dispose();
            _burstPositions = new NativeArray<Vector3>(cap, Allocator.Persistent);
            _burstOutputs = new NativeArray<BurstGravityProbeOutput>(cap, Allocator.Persistent);
        }

        private void DisposeBurstBuffers()
        {
            if (_burstPositions.IsCreated) _burstPositions.Dispose();
            if (_burstOutputs.IsCreated) _burstOutputs.Dispose();
            if (_dummyShoreField.IsCreated) _dummyShoreField.Dispose();
        }

        private void Awake()
        {
            ApplyPhysicsStepBudget();
        }

        private void OnEnable()
        {
            ApplyPhysicsStepBudget();
        }

        private static void ApplyPhysicsStepBudget()
        {
            // ★ P0 优化：统一物理步长为 25Hz（0.04s）且单帧上限 1 步（0.041s），彻底打破“掉帧 -> 每帧跑多次 FixedUpdate -> 更卡”的死循环；
            // 当前最高移速已收紧至 6.0 m/s（单步位移 <= 0.24m < 0.5m 半径），零穿模、零抖动，进一步削减 FixedBehaviourUpdate 耗时。
            if (Time.fixedDeltaTime < 0.038f) Time.fixedDeltaTime = 1f / 25f;
            if (Time.maximumDeltaTime > 0.045f) Time.maximumDeltaTime = 0.041f;
        }

        internal static void Register(PlanetGravity body)
        {
            if (_instance == null)
                _instance = new GameObject(nameof(PlanetGravityBatch)).AddComponent<PlanetGravityBatch>();
            if (body.BatchIndex >= 0 && body.BatchIndex < _instance._bodies.Count &&
                ReferenceEquals(_instance._bodies[body.BatchIndex], body)) return;
            body.BatchIndex = _instance._bodies.Count;
            _instance._bodies.Add(body);
        }

        internal static void Unregister(PlanetGravity body)
        {
            int index = body.BatchIndex;
            body.BatchIndex = -1;
            if (_instance == null) return;
            var bodies = _instance._bodies;
            if (index < 0 || index >= bodies.Count || !ReferenceEquals(bodies[index], body)) return;
            int last = bodies.Count - 1;
            if (index != last)
            {
                bodies[index] = bodies[last];
                bodies[index].BatchIndex = index;
            }
            bodies.RemoveAt(last);
        }

        private void FixedUpdate()
        {
            if (Physics.simulationMode == SimulationMode.Script) return;
            StepCounter++;
            using var performance = PerformanceTimings.Measure(PerformanceTimings.Area.GravityBatch);
            _frames.Clear();
            _groundRequests.Clear();
            var options = SimulationOptimization.Current;
            bool paused = ServiceLocator.TryGet<SimulationClock>(out var clock) && !clock.IsRunning;
            Transform sharedPlanet=null;
            PlanetGroundFrame sharedFrame=default;
            for (int index = 0; index < _bodies.Count; index++)
            {
                var body = _bodies[index];
                if (!body.HasDynamicBody) continue;
                var planet = body.planet;
                if (!options.sharePlanetPhysicsFrame || paused || planet == null)
                {
                    body.AdvancePhysics(paused);
                    continue;
                }

                PlanetGroundFrame frame;
                // ★ 适配：主星球实体直接共用上下文，队列收集和消费都免去逐体词典查找。
                if(ReferenceEquals(planet,sharedPlanet))frame=sharedFrame;
                else if (!_frames.TryGetValue(planet, out frame))
                {
                    frame = new PlanetGroundFrame(planet, options);
                    _frames.Add(planet, frame);
                    if(sharedPlanet==null){sharedPlanet=planet;sharedFrame=frame;}
                }
                if(!options.queuedGroundUpdates)
                    body.AdvancePhysics(paused, frame);
                else if(!body.TryAdvanceWithGroundSnapshot(frame))
                    _groundRequests.Add((body,planet));
            }
            // ★ 新增：只处理失效样本，在 PhysX 开始前完成，避免移动、传送或地形变化多等一个物理步。
            int reqCount = _groundRequests.Count;
            if (reqCount == 0) return;

            // ★ 阶段 A（Hybrid DOD M1）：优先使用 [BurstCompile] BurstGravityProbeJob（AVX2 SIMD，零线程池争用），
            // 与 RadialTerrainSurface.TrySampleLocal 几何 100% 等价；近岸（<16m）仍走精确河网水位，远离水体内陆直取海平面半径。
            if (options.parallelGravityProbe && reqCount >= 32 &&
                sharedPlanet != null && sharedFrame.direct && sharedFrame.data != null &&
                PlanetBurstFieldCache.EnsureTerrainMeshBaked(sharedFrame.data))
            {
                bool allShared = true;
                for (int i = 0; i < reqCount; i++)
                {
                    if (!ReferenceEquals(_groundRequests[i].planet, sharedPlanet)) { allShared = false; break; }
                }

                if (allShared)
                {
                    EnsureBurstBuffers(reqCount);
                    for (int i = 0; i < reqCount; i++)
                        _burstPositions[i] = _groundRequests[i].body.RawPosition;

                    bool hasShore = PlanetBurstFieldCache.IsReady ||
                        (sharedFrame.builder != null && PlanetBurstFieldCache.EnsureBaked(sharedFrame.builder));
                    if (PlanetBurstFieldCache.IsTerrainMeshReady || PlanetBurstFieldCache.EnsureTerrainMeshBaked(sharedFrame.data))
                    {
                    var job = new BurstGravityProbeJob
                    {
                        WorldPositions = _burstPositions,
                        TerrainVertices = PlanetBurstFieldCache.TerrainVertices,
                        TerrainTriangles = PlanetBurstFieldCache.TerrainTriangles,
                        ShoreDistanceField = hasShore ? PlanetBurstFieldCache.ShoreDistance : _dummyShoreField,
                        ToLocal = sharedFrame.toLocal,
                        ToWorld = sharedFrame.toWorld,
                        PlanetRotation = sharedFrame.rotation,
                        PlanetCenter = sharedFrame.center,
                        Subdivisions = PlanetBurstFieldCache.TerrainSubdivisions,
                        NavWidth = hasShore ? PlanetBurstFieldCache.Width : 0,
                        NavHeight = hasShore ? PlanetBurstFieldCache.Height : 0,
                        HasShoreField = hasShore ? (byte)1 : (byte)0,
                        Outputs = _burstOutputs
                    };
                    job.Schedule(reqCount, 32).Complete();

                    var data = sharedFrame.data;
                    for (int i = 0; i < reqCount; i++)
                    {
                        var body = _groundRequests[i].body;
                        var res = _burstOutputs[i];
                        bool found = res.Found != 0;
                        if (found || !sharedFrame.enabled)
                        {
                            // ★ 修复（防原地闪退）：始终调用精确 PlanetCoordinate.WaterSurfaceRadius（内部已有 _possibleRiver O(1) 掩码），
                            // 严禁用粗格 ShoreDistance 跳过水位查询，彻底杜绝山涧细河误判导致的落水回退闪跳。
                            Vector3 dir = res.LocalRadius > 1e-6f ? res.LocalPosition / res.LocalRadius : Vector3.up;
                            float localWater = PlanetCoordinate.WaterSurfaceRadius(data, dir);
                            float immersion = localWater - res.LocalRadius;
                            var sample = new EntityGroundSample(
                                _burstPositions[i], sharedFrame.center, res.Up,
                                res.SurfacePointWorld, res.SurfaceNormalWorld,
                                res.Distance, found, immersion > 0f, sharedFrame.ground, immersion);
                            var surface = new RadialSurfaceHit(res.SurfacePointLocal, res.SurfaceNormalLocal, res.TriangleIndex);
                            body.Grounding.CommitParallelDirectSample(in sharedFrame, _burstPositions[i], in sample, res.LocalPosition, in surface, localWater, found);
                            body.AdvancePhysics(false, sharedFrame, prepared: sample, awake: true);
                        }
                        else
                        {
                            // 若直采落于网格接缝之外则交回原射线兜底路径
                            body.AdvancePhysics(false, sharedFrame, awake: true);
                        }
                    }
                    return;
                    }
                }
            }

            if (options.parallelGravityProbe && reqCount >= options.geneParallelBatchThreshold &&
                sharedPlanet != null && sharedFrame.direct && sharedFrame.data != null)
            {
                if (_parPositions.Length < reqCount)
                {
                    _parPositions = new Vector3[reqCount];
                    _parLocals = new Vector3[reqCount];
                    _parSamples = new EntityGroundSample[reqCount];
                    _parSurfaces = new RadialSurfaceHit[reqCount];
                    _parWaters = new float[reqCount];
                    _parFound = new bool[reqCount];
                }

                bool allShared = true;
                for (int i = 0; i < reqCount; i++)
                {
                    var req = _groundRequests[i];
                    if (!ReferenceEquals(req.planet, sharedPlanet)) { allShared = false; break; }
                    _parPositions[i] = req.body.RawPosition;
                }

                if (allShared)
                {
                    var frame = sharedFrame;
                    var positions = _parPositions;
                    var locals = _parLocals;
                    var samples = _parSamples;
                    var surfaces = _parSurfaces;
                    var waters = _parWaters;
                    var foundArr = _parFound;

                    Parallel.For(0, reqCount, i =>
                    {
                        EntityGroundProbe.ComputeDirectSampleParallel(
                            in frame,
                            positions[i],
                            out samples[i],
                            out locals[i],
                            out surfaces[i],
                            out waters[i],
                            out foundArr[i]);
                    });

                    for (int i = 0; i < reqCount; i++)
                    {
                        var body = _groundRequests[i].body;
                        if (foundArr[i] || !sharedFrame.enabled)
                        {
                            body.Grounding.CommitParallelDirectSample(in sharedFrame, positions[i], in samples[i], locals[i], in surfaces[i], waters[i], foundArr[i]);
                            body.AdvancePhysics(false, sharedFrame, prepared: samples[i], awake: true);
                        }
                        else
                        {
                            // 若直采落于网格接缝之外则交回原射线兜底路径
                            body.AdvancePhysics(false, sharedFrame, awake: true);
                        }
                    }
                    return;
                }
            }

            foreach (var request in _groundRequests)
                request.body.AdvancePhysics(false, ReferenceEquals(request.planet, sharedPlanet) ? sharedFrame : _frames[request.planet], awake: true);
        }

        private void OnDestroy()
        {
            DisposeBurstBuffers();
            if (_instance == this) _instance = null;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Reset() => _instance = null;
    }

    // ★ 新增：同一批次的坐标矩阵、物理网格和配置共用一次 Unity 读取，批次外仍可现场取样。
    internal readonly struct PlanetGroundFrame
    {
        internal readonly Transform planet;
        internal readonly PlanetTerrainMeshBuilder builder;
        internal readonly PlanetTerrainData data;
        internal readonly MeshCollider ground;
        internal readonly Mesh mesh;
        internal readonly Matrix4x4 toWorld, toLocal;
        internal readonly Quaternion rotation;
        internal readonly Vector3 center;
        internal readonly float radius, height, water, boundsRadius, fixedTime, localRadiusScale;
        internal readonly bool enabled, direct;
        internal readonly SimulationOptimization options;

        internal PlanetGroundFrame(Transform planet, SimulationOptimization options)
        {
            this.planet = planet;
            this.options = options;
            fixedTime = Time.fixedTime;
            builder = OptionalComponent.Read<PlanetTerrainMeshBuilder>(planet);
            ground = OptionalComponent.Read<MeshCollider>(planet);
            data = builder != null ? builder.Data : null;
            mesh = ground != null ? ground.sharedMesh : null;
            enabled = ground != null && ground.enabled;
            toWorld = planet.localToWorldMatrix;
            toLocal = planet.worldToLocalMatrix;
            rotation = planet.rotation;
            center = planet.position;
            radius = builder != null ? builder.radius : 0;
            height = builder != null ? builder.heightScale : 0;
            water = builder != null ? builder.WaterRadius : 0;
            boundsRadius = enabled ? ground.bounds.extents.magnitude : 0;
            var scale = planet.lossyScale;
            direct = options.directGroundQueries && enabled && data != null && mesh == builder.GeneratedMesh &&
                scale.x > 0 && Mathf.Abs(scale.x - scale.y) <= .00001f && Mathf.Abs(scale.x - scale.z) <= .00001f;
            // ★ 适配：使用 Gram 矩阵最大绝对行和限制逆变换的伸长，即使父对象链带来斜切也不会缩小身体范围。
            localRadiusScale=options.certifiedLandMotion&&direct?MaximumScale(toLocal):0;
        }

        private static float MaximumScale(in Matrix4x4 matrix)
        {
            var x=matrix.MultiplyVector(Vector3.right);
            var y=matrix.MultiplyVector(Vector3.up);
            var z=matrix.MultiplyVector(Vector3.forward);
            float xy=Mathf.Abs(Vector3.Dot(x,y)),xz=Mathf.Abs(Vector3.Dot(x,z)),yz=Mathf.Abs(Vector3.Dot(y,z));
            return Mathf.Sqrt(Mathf.Max(x.sqrMagnitude+xy+xz,
                Mathf.Max(y.sqrMagnitude+xy+yz,z.sqrMagnitude+xz+yz)))*1.00001f;
        }
    }
}
