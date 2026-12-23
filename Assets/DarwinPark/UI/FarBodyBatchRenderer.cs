using System;
using System.Collections.Generic;
using DarwinPark.Core;
using DarwinPark.Genetics;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using UnityEngine;
using UnityEngine.Rendering;

namespace DarwinPark.UI
{
    // ★ 新增：远景与共享网格实体统一通过 RenderMeshInstanced 按网格分桶批量提交，消除 MaterialPropertyBlock 导致的逐实体 Draw Call 膨胀。
    // ★ 升级（阶段 4.4 Burst & NativeArray SIMD）：6 平面 AABB 视锥裁剪与屏幕像素投影升级为 [BurstCompile] IJobParallelFor + 非托管 NativeArray。
    internal sealed class FarBodyBatchRenderer
    {
        [BurstCompile]
        private struct FrustumCullJob : IJobParallelFor
        {
            [ReadOnly] public NativeArray<Vector3> Centers;
            [ReadOnly] public NativeArray<Vector3> Extents;
            [ReadOnly] public NativeArray<Vector3> PlaneNormals;
            [ReadOnly] public NativeArray<Vector3> PlaneAbsNormals;
            [ReadOnly] public NativeArray<float> PlaneDistances;
            public NativeArray<byte> Flags;

            public Vector3 CameraPosition;
            public Vector3 Forward;
            public Vector3 PlanetCenter;
            public float PlanetHorizonRadiusSq;
            public float Factor;
            public float NearClip;
            public float FarPixels;
            public float NearShadowDistance;
            public byte Orthographic;
            public byte BatchMid;
            public byte UseHorizonCull;

            public void Execute(int i)
            {
                if (Flags[i] == 0) return;
                Vector3 c = Centers[i];
                Vector3 e = Extents[i];
                // ★ P4 优化（星球背面半球地平线剔除）：轨道或近地视角下，被不透明星球本体遮挡在背面地平线以下的实体直接零开销剔除。
                if (UseHorizonCull != 0)
                {
                    Vector3 camRel = CameraPosition - PlanetCenter;
                    Vector3 entRel = c - PlanetCenter;
                    float camDistSq = camRel.x * camRel.x + camRel.y * camRel.y + camRel.z * camRel.z;
                    if (camDistSq > PlanetHorizonRadiusSq)
                    {
                        float dotVal = camRel.x * entRel.x + camRel.y * entRel.y + camRel.z * entRel.z;
                        if (dotVal < PlanetHorizonRadiusSq * 0.92f)
                        {
                            Flags[i] = 0;
                            return;
                        }
                    }
                }
                float radius = Mathf.Sqrt(e.x * e.x + e.y * e.y + e.z * e.z);
                float depth = (c.x - CameraPosition.x) * Forward.x + (c.y - CameraPosition.y) * Forward.y + (c.z - CameraPosition.z) * Forward.z - radius;
                bool isSmallFar = depth > NearClip && (radius * Factor / (Orthographic != 0 ? 1f : depth)) <= FarPixels;
                if (!isSmallFar && BatchMid == 0) { Flags[i] = 0; return; }

                bool inside = true;
                for (int p = 0; p < 6; p++)
                {
                    Vector3 n = PlaneNormals[p];
                    Vector3 an = PlaneAbsNormals[p];
                    float s = n.x * c.x + n.y * c.y + n.z * c.z + an.x * e.x + an.y * e.y + an.z * e.z + PlaneDistances[p];
                    if (s < 0f) { inside = false; break; }
                }
                if (!inside) { Flags[i] = 0; return; }
                if (isSmallFar) Flags[i] = 2;
                else Flags[i] = depth < NearShadowDistance ? (byte)3 : (byte)1;
            }
        }
        // ★ Phase IV 优化：提升单批实例容量至 Unity 原生上限 1023（原 256），合批提交次数与 MaterialPropertyBlock 上传直降 4×。
        private const int BatchSize = 1023;
        // ★ 阶段 A（近景柔影分桶）：仅相机 48m 内的非远景实例开启投影，远处保持零阴影开销，兼顾森林柔影层次与大群帧率。
        private const float NearShadowDistance = 48f;
        private static readonly int BaseColor = Shader.PropertyToID("_BaseColor");
        private static readonly int BodyColor = Shader.PropertyToID("_BodyColor");
        private static readonly int FarBody = Shader.PropertyToID("_FarBody");
        private static readonly int OrganDynamicScale = Shader.PropertyToID("_OrganDynamicScale");

        private readonly struct BucketKey : IEquatable<BucketKey>
        {
            public readonly Mesh Mesh;
            public readonly bool CastShadows;

            public BucketKey(Mesh mesh, bool castShadows)
            {
                Mesh = mesh;
                CastShadows = castShadows;
            }

            public bool Equals(BucketKey other) => ReferenceEquals(Mesh, other.Mesh) && CastShadows == other.CastShadows;
            public override bool Equals(object obj) => obj is BucketKey other && Equals(other);
            public override int GetHashCode() => ((Mesh != null ? Mesh.GetHashCode() : 0) * 397) ^ (CastShadows ? 1 : 0);
        }

        private sealed class MeshBucket
        {
            public Mesh Mesh;
            public bool CastShadows;
            public int Layer = -1;
            public int Count;
            public Vector3 MinBounds, MaxBounds;
            public readonly Matrix4x4[] Matrices = new Matrix4x4[BatchSize];
            public readonly Vector4[] Colors = new Vector4[BatchSize];
            public readonly Vector4[] Tints = new Vector4[BatchSize];
            public readonly Vector4[] OrganStates = new Vector4[BatchSize];
            public readonly float[] FarFlags = new float[BatchSize];
            public readonly MaterialPropertyBlock Block = new();
        }

        private readonly Plane[] _planes = new Plane[6];
        // ★ 升级（阶段 4.4 Burst + NativeArray SIMD）：非托管视锥剔除缓冲，零 GC 且自动在 Restore/退出时安全释放。
        private NativeArray<Vector3> _planeNormals;
        private NativeArray<Vector3> _planeAbsNormals;
        private NativeArray<float> _planeDistances;
        private NativeArray<Vector3> _cullCenter;
        private NativeArray<Vector3> _cullExtents;
        private NativeArray<byte> _cullFlags; // 0=跳过/裁剪, 1=中景无影合批, 2=远景简化合批, 3=近景(<48m)投影合批
        private Matrix4x4[] _cullMatrices = Array.Empty<Matrix4x4>();
        private MeshRenderer[] _cullRenderers = Array.Empty<MeshRenderer>();
        private int[] _cullLayers = Array.Empty<int>();
        private bool _quitHooked;

        private void EnsureNativeBuffers(int needed)
        {
            if (!_quitHooked)
            {
                _quitHooked = true;
                Application.quitting += DisposeNative;
            }
            if (!_planeNormals.IsCreated)
            {
                _planeNormals = new NativeArray<Vector3>(6, Allocator.Persistent);
                _planeAbsNormals = new NativeArray<Vector3>(6, Allocator.Persistent);
                _planeDistances = new NativeArray<float>(6, Allocator.Persistent);
            }
            if (_cullFlags.IsCreated && _cullFlags.Length >= needed) return;
            int cap = Mathf.Max(512, needed + (needed >> 2));
            if (_cullCenter.IsCreated) _cullCenter.Dispose();
            if (_cullExtents.IsCreated) _cullExtents.Dispose();
            if (_cullFlags.IsCreated) _cullFlags.Dispose();
            _cullCenter = new NativeArray<Vector3>(cap, Allocator.Persistent);
            _cullExtents = new NativeArray<Vector3>(cap, Allocator.Persistent);
            _cullFlags = new NativeArray<byte>(cap, Allocator.Persistent);
            _cullMatrices = new Matrix4x4[cap];
            _cullRenderers = new MeshRenderer[cap];
            _cullLayers = new int[cap];
        }

        public void DisposeNative()
        {
            if (_planeNormals.IsCreated) _planeNormals.Dispose();
            if (_planeAbsNormals.IsCreated) _planeAbsNormals.Dispose();
            if (_planeDistances.IsCreated) _planeDistances.Dispose();
            if (_cullCenter.IsCreated) _cullCenter.Dispose();
            if (_cullExtents.IsCreated) _cullExtents.Dispose();
            if (_cullFlags.IsCreated) _cullFlags.Dispose();
        }
        private readonly Dictionary<BucketKey, MeshBucket> _buckets = new();
        private readonly List<MeshBucket> _activeBuckets = new();
        private readonly Stack<MeshBucket> _pool = new();
        private HashSet<MeshRenderer> _hidden = new(), _visibleBatch = new();
        public int LastInstances { get; private set; }
        public int LastBatches { get; private set; }

        public static bool Enabled => SimulationOptimization.Current.farBodyBatches && SystemInfo.supportsInstancing;

        public void Draw(Camera camera, IReadOnlyList<EntityBodyView> views, EntityBodyView detail)
        {
            using var performance = PerformanceTimings.Measure(PerformanceTimings.Area.BodyFarDraw);
            if (camera == null) return;
            if (camera.cameraType != CameraType.Game || !camera.CompareTag("MainCamera"))
            {
                Restore();
                return;
            }
            LastInstances = LastBatches = 0;
            var settings = SimulationOptimization.Current;
            if (!Enabled || WorldRuntimeGate.Loading || views.Count == 0)
            {
                Restore();
                return;
            }
            bool orthographic = camera.orthographic;
            float factor = camera.pixelHeight * (orthographic ? 1f / camera.orthographicSize : Mathf.Abs(camera.projectionMatrix.m11));
            float nearClip = camera.nearClipPlane;
            int cullingMask = camera.cullingMask;
            var cameraTransform = camera.transform;
            var cameraPosition = cameraTransform.position;
            var forward = cameraTransform.forward;
            var catalog = MorphologyRegistry.Settings;
            var material = EntityBodyView.BodyMaterial;
            bool canSubmit = material != null && material.enableInstancing && material.shader != null && material.shader.isSupported;
            Mesh simplifiedMesh = canSubmit ? EntityBodyView.SimplifiedModel(catalog) : null;
            bool batchMid = settings.midBodyBatches;
            GeometryUtility.CalculateFrustumPlanes(camera, _planes);

            try
            {
                int lodMask = views.Count > 400 ? 7 : (views.Count > 200 ? 3 : 0);
                int frameSlice = Time.frameCount & lodMask;
                bool staggerLod = lodMask != 0;
                bool useParallelCull = canSubmit && views.Count >= 200 && settings.multicoreGeneEvaluation;

                if (useParallelCull)
                {
                    EnsureNativeBuffers(views.Count);

                    for (int p = 0; p < 6; p++)
                    {
                        Vector3 n = _planes[p].normal;
                        _planeNormals[p] = n;
                        _planeAbsNormals[p] = new Vector3(Mathf.Abs(n.x), Mathf.Abs(n.y), Mathf.Abs(n.z));
                        _planeDistances[p] = _planes[p].distance;
                    }

                    // 1) 主线程轻量采集 Bounds 与有效标记（优先查托管 HashSet，消除每帧 2000+ 次 native forceRenderingOff/sharedMaterial 跨界）
                    int totalViews = views.Count;
                    for (int i = 0; i < totalViews; i++)
                    {
                        _cullFlags[i] = 0;
                        var view = views[i];
                        if (view == null || !view.HasMesh) continue;
                        if (!staggerLod || (i & lodMask) == frameSlice)
                            view.SetDetail(cameraPosition, catalog);
                        if (view == detail) continue;
                        var renderer = view.BodyRenderer;
                        if (renderer == null) continue;
                        bool alreadyHidden = _hidden.Contains(renderer);
                        if (!alreadyHidden && (!renderer.enabled || renderer.forceRenderingOff || renderer.sharedMaterial != material)) continue;
                        // ★ P4 深度优化：裁剪阶段仅读轻量位置与缓存半径，省去 1400+ 被剔除实体的 renderer.bounds / localToWorldMatrix 原生跨界。
                        view.ReadCullVolume(renderer, out var cullCenter, out var cullExtents, out int viewLayer);
                        if ((cullingMask & (1 << viewLayer)) == 0) continue;

                        _cullCenter[i] = cullCenter;
                        _cullExtents[i] = cullExtents;
                        _cullRenderers[i] = renderer;
                        _cullLayers[i] = viewLayer;
                        _cullFlags[i] = 1; // 标记待并行评估
                    }

                    // 2) Burst SIMD IJobParallelFor（64 分块无锁 6 平面 AABB 视锥裁剪 + 星球背面地平线剔除与像素投影）
                    var planet = DarwinPark.Entities.Ecology.EcologyQueries.Planet;
                    bool hasPlanet = planet != null && planet.radius > 10f;
                    float horizonR = hasPlanet ? Mathf.Max(10f, planet.radius - 12f) : 0f;
                    var cullJob = new FrustumCullJob
                    {
                        Centers = _cullCenter,
                        Extents = _cullExtents,
                        PlaneNormals = _planeNormals,
                        PlaneAbsNormals = _planeAbsNormals,
                        PlaneDistances = _planeDistances,
                        Flags = _cullFlags,
                        CameraPosition = cameraPosition,
                        Forward = forward,
                        PlanetCenter = hasPlanet ? planet.transform.position : Vector3.zero,
                        PlanetHorizonRadiusSq = horizonR * horizonR,
                        Factor = factor,
                        NearClip = nearClip,
                        FarPixels = settings.farBodyScreenPixels,
                        NearShadowDistance = NearShadowDistance,
                        Orthographic = orthographic ? (byte)1 : (byte)0,
                        BatchMid = batchMid ? (byte)1 : (byte)0,
                        UseHorizonCull = hasPlanet ? (byte)1 : (byte)0
                    };
                    cullJob.Schedule(totalViews, 64).Complete();

                    // 3) 主线程仅对通过裁剪的可见视图进行分桶打包
                    for (int i = 0; i < totalViews; i++)
                    {
                        byte flag = _cullFlags[i];
                        if (flag == 0) continue;
                        var view = views[i];
                        var renderer = _cullRenderers[i];
                        int viewLayer = _cullLayers[i];
                        bool isSmallFar = flag == 2;
                        bool castShadows = flag == 3;
                        Mesh submitMesh = isSmallFar ? simplifiedMesh : view.CurrentRenderMesh;
                        if (submitMesh == null) continue;

                        var key = new BucketKey(submitMesh, castShadows);
                        if (!_buckets.TryGetValue(key, out var bucket))
                        {
                            bucket = _pool.Count > 0 ? _pool.Pop() : new MeshBucket();
                            bucket.Mesh = submitMesh;
                            bucket.CastShadows = castShadows;
                            bucket.Count = 0;
                            bucket.Layer = -1;
                            _buckets.Add(key, bucket);
                            _activeBuckets.Add(bucket);
                        }

                        if (bucket.Count != 0 && bucket.Layer != viewLayer)
                            SubmitBucket(camera, bucket, material);

                        bucket.Layer = viewLayer;
                        int idx = bucket.Count;
                        bucket.Matrices[idx] = view.ReadRenderMatrix(renderer);
                        bucket.Colors[idx] = view.InstanceBodyColor;
                        bucket.Tints[idx] = view.InstanceTint;
                        bucket.OrganStates[idx] = isSmallFar ? new Vector4(0.5f, 0f, 1f, 0.5f) : view.InstanceOrganState;
                        bucket.FarFlags[idx] = isSmallFar || view.IsFarDetail ? 1f : 0f;
                        Vector3 c = _cullCenter[i];
                        Vector3 e = _cullExtents[i];
                        Vector3 mn = c - e, mx = c + e;
                        if (idx == 0) { bucket.MinBounds = mn; bucket.MaxBounds = mx; }
                        else
                        {
                            bucket.MinBounds = Vector3.Min(bucket.MinBounds, mn);
                            bucket.MaxBounds = Vector3.Max(bucket.MaxBounds, mx);
                        }
                        bucket.Count = idx + 1;

                        _visibleBatch.Add(renderer);
                        if (!_hidden.Contains(renderer)) renderer.forceRenderingOff = true;
                        if (bucket.Count == BatchSize)
                            SubmitBucket(camera, bucket, material);
                    }
                }
                else
                for (int i = 0; i < views.Count; i++)
                {
                    var view = views[i];
                    if (view == null || !view.HasMesh) continue;
                    // ★ 架构优化：高实体量（>600）下将距离 LOD 切换分摊到 4 帧（每帧仅检 1/4），每帧照常合批提交所有可见实例。
                    if (!staggerLod || (i & lodMask) == frameSlice)
                        view.SetDetail(cameraPosition, catalog);
                    if (!canSubmit || view == detail) continue;
                    var renderer = view.BodyRenderer;
                    if (renderer == null || !renderer.enabled || renderer.sharedMaterial != material) continue;
                    bool hidden = renderer.forceRenderingOff;
                    if (hidden && !_hidden.Contains(renderer)) continue;
                    int viewLayer = renderer.gameObject.layer;
                    if ((cullingMask & (1 << viewLayer)) == 0) continue;
                    var bounds = renderer.bounds;
                    float radius = bounds.extents.magnitude;
                    float depth = Vector3.Dot(bounds.center - cameraPosition, forward) - radius;
                    bool isSmallFar = depth > nearClip && radius * factor / (orthographic ? 1 : depth) <= settings.farBodyScreenPixels;
                    if (!isSmallFar && !batchMid) continue;
                    if (!GeometryUtility.TestPlanesAABB(_planes, bounds)) continue;

                    Mesh submitMesh = isSmallFar ? simplifiedMesh : view.CurrentRenderMesh;
                    if (submitMesh == null) continue;

                    bool castShadows = !isSmallFar && depth < NearShadowDistance;
                    var key = new BucketKey(submitMesh, castShadows);
                    if (!_buckets.TryGetValue(key, out var bucket))
                    {
                        bucket = _pool.Count > 0 ? _pool.Pop() : new MeshBucket();
                        bucket.Mesh = submitMesh;
                        bucket.CastShadows = castShadows;
                        bucket.Count = 0;
                        bucket.Layer = -1;
                        _buckets.Add(key, bucket);
                        _activeBuckets.Add(bucket);
                    }

                    if (bucket.Count != 0 && bucket.Layer != viewLayer)
                        SubmitBucket(camera, bucket, material);

                    bucket.Layer = viewLayer;
                    int idx = bucket.Count;
                    bucket.Matrices[idx] = renderer.localToWorldMatrix;
                    bucket.Colors[idx] = view.InstanceBodyColor;
                    bucket.Tints[idx] = view.InstanceTint;
                    bucket.OrganStates[idx] = isSmallFar ? new Vector4(0.5f, 0f, 1f, 0.5f) : view.InstanceOrganState;
                    bucket.FarFlags[idx] = isSmallFar || view.IsFarDetail ? 1f : 0f;
                    Vector3 mn = bounds.min, mx = bounds.max;
                    if (idx == 0) { bucket.MinBounds = mn; bucket.MaxBounds = mx; }
                    else
                    {
                        bucket.MinBounds = Vector3.Min(bucket.MinBounds, mn);
                        bucket.MaxBounds = Vector3.Max(bucket.MaxBounds, mx);
                    }
                    bucket.Count = idx + 1;

                    _visibleBatch.Add(renderer);
                    // ★ 修复（防Bug回归）：只在远近分组改变时切换原 Renderer，避免每帧重复写两次。
                    if (!hidden) renderer.forceRenderingOff = true;
                    if (bucket.Count == BatchSize) SubmitBucket(camera, bucket, material);
                }

                for (int b = 0; b < _activeBuckets.Count; b++)
                {
                    var bucket = _activeBuckets[b];
                    if (bucket.Count > 0) SubmitBucket(camera, bucket, material);
                    bucket.Mesh = null;
                    _pool.Push(bucket);
                }
                _buckets.Clear();
                _activeBuckets.Clear();

                foreach (var renderer in _hidden)
                    if (renderer != null && !_visibleBatch.Contains(renderer)) renderer.forceRenderingOff = false;
                (_hidden, _visibleBatch) = (_visibleBatch, _hidden);
                _visibleBatch.Clear();
            }
            catch
            {
                for (int b = 0; b < _activeBuckets.Count; b++)
                {
                    _activeBuckets[b].Count = 0;
                    _activeBuckets[b].Mesh = null;
                    _pool.Push(_activeBuckets[b]);
                }
                _buckets.Clear();
                _activeBuckets.Clear();
                Restore();
                throw;
            }
        }

        private void SubmitBucket(Camera camera, MeshBucket bucket, Material material)
        {
            bucket.Block.SetVectorArray(BodyColor, bucket.Colors);
            bucket.Block.SetVectorArray(BaseColor, bucket.Tints);
            bucket.Block.SetVectorArray(OrganDynamicScale, bucket.OrganStates);
            bucket.Block.SetFloatArray(FarBody, bucket.FarFlags);
            var worldBounds = new Bounds((bucket.MinBounds + bucket.MaxBounds) * 0.5f, bucket.MaxBounds - bucket.MinBounds);
            var parameters = new RenderParams(material)
            {
                camera = camera,
                layer = bucket.Layer,
                worldBounds = worldBounds,
                matProps = bucket.Block,
                shadowCastingMode = bucket.CastShadows ? ShadowCastingMode.On : ShadowCastingMode.Off,
                receiveShadows = bucket.CastShadows,
                lightProbeUsage = LightProbeUsage.Off
            };
            Graphics.RenderMeshInstanced(parameters, bucket.Mesh, 0, bucket.Matrices, bucket.Count);
            LastInstances += bucket.Count;
            LastBatches++;
            bucket.Count = 0;
        }

        public void Release(MeshRenderer renderer)
        {
            if (renderer != null && _hidden.Remove(renderer)) renderer.forceRenderingOff = false;
        }

        public void Restore()
        {
            foreach (var renderer in _hidden) if (renderer != null) renderer.forceRenderingOff = false;
            foreach (var renderer in _visibleBatch) if (renderer != null) renderer.forceRenderingOff = false;
            _hidden.Clear();
            _visibleBatch.Clear();
        }
    }
}
