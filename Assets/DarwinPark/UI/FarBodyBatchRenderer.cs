using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using DarwinPark.Core;
using DarwinPark.Genetics;
using UnityEngine;
using UnityEngine.Rendering;

namespace DarwinPark.UI
{
    // ★ 新增：远景与共享网格实体统一通过 RenderMeshInstanced 按网格分桶批量提交，消除 MaterialPropertyBlock 导致的逐实体 Draw Call 膨胀。
    internal sealed class FarBodyBatchRenderer
    {
        private const int BatchSize = 256;
        private static readonly int BaseColor = Shader.PropertyToID("_BaseColor");
        private static readonly int BodyColor = Shader.PropertyToID("_BodyColor");
        private static readonly int FarBody = Shader.PropertyToID("_FarBody");

        private sealed class MeshBucket
        {
            public Mesh Mesh;
            public int Layer = -1;
            public int Count;
            public Bounds Bounds;
            public readonly Matrix4x4[] Matrices = new Matrix4x4[BatchSize];
            public readonly Vector4[] Colors = new Vector4[BatchSize];
            public readonly Vector4[] Tints = new Vector4[BatchSize];
            public readonly float[] FarFlags = new float[BatchSize];
            public readonly MaterialPropertyBlock Block = new();
        }

        private readonly Plane[] _planes = new Plane[6];
        private readonly Vector3[] _planeNormals = new Vector3[6];
        private readonly Vector3[] _planeAbsNormals = new Vector3[6];
        private readonly float[] _planeDistances = new float[6];
        // ★ 多核优化（P1）：预分配连续视锥剔除缓冲，高实体量（≥400）下纯数学并行执行 6 平面 AABB 裁剪与屏幕像素投影。
        private Vector3[] _cullCenter = Array.Empty<Vector3>();
        private Vector3[] _cullExtents = Array.Empty<Vector3>();
        private Matrix4x4[] _cullMatrices = Array.Empty<Matrix4x4>();
        private MeshRenderer[] _cullRenderers = Array.Empty<MeshRenderer>();
        private int[] _cullLayers = Array.Empty<int>();
        private byte[] _cullFlags = Array.Empty<byte>(); // 0=跳过/裁剪, 1=中景合批, 2=远景简化合批
        private readonly Dictionary<Mesh, MeshBucket> _buckets = new();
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
                int frameSlice = Time.frameCount & 3;
                bool staggerLod = views.Count > 600;
                bool useParallelCull = canSubmit && views.Count >= 400 && settings.multicoreGeneEvaluation;

                if (useParallelCull)
                {
                    if (_cullFlags.Length < views.Count)
                    {
                        int cap = Mathf.Max(512, views.Count);
                        _cullCenter = new Vector3[cap];
                        _cullExtents = new Vector3[cap];
                        _cullMatrices = new Matrix4x4[cap];
                        _cullRenderers = new MeshRenderer[cap];
                        _cullLayers = new int[cap];
                        _cullFlags = new byte[cap];
                    }

                    for (int p = 0; p < 6; p++)
                    {
                        Vector3 n = _planes[p].normal;
                        _planeNormals[p] = n;
                        _planeAbsNormals[p] = new Vector3(Mathf.Abs(n.x), Mathf.Abs(n.y), Mathf.Abs(n.z));
                        _planeDistances[p] = _planes[p].distance;
                    }

                    // 1) 主线程轻量采集 Bounds 与有效标记
                    int totalViews = views.Count;
                    for (int i = 0; i < totalViews; i++)
                    {
                        _cullFlags[i] = 0;
                        var view = views[i];
                        if (view == null || !view.HasMesh) continue;
                        if (!staggerLod || (i & 3) == frameSlice)
                            view.SetDetail(cameraPosition, catalog);
                        if (view == detail) continue;
                        var renderer = view.BodyRenderer;
                        if (renderer == null || !renderer.enabled || renderer.sharedMaterial != material) continue;
                        bool hidden = renderer.forceRenderingOff;
                        if (hidden && !_hidden.Contains(renderer)) continue;
                        view.ReadRenderTransform(renderer, out var bounds, out var matrix, out int viewLayer);
                        if ((cullingMask & (1 << viewLayer)) == 0) continue;

                        _cullCenter[i] = bounds.center;
                        _cullExtents[i] = bounds.extents;
                        _cullMatrices[i] = matrix;
                        _cullRenderers[i] = renderer;
                        _cullLayers[i] = viewLayer;
                        _cullFlags[i] = 1; // 标记待并行评估
                    }

                    // 2) 多核静态 64 分块无锁执行屏幕像素估算 + 6 平面 AABB 视锥裁剪（零 Unity API）
                    var centers = _cullCenter;
                    var extentsArr = _cullExtents;
                    var flags = _cullFlags;
                    var pNorm = _planeNormals;
                    var pAbs = _planeAbsNormals;
                    var pDist = _planeDistances;
                    float farPixels = settings.farBodyScreenPixels;
                    const int cullChunk = 64;
                    int chunks = (totalViews + cullChunk - 1) / cullChunk;

                    Parallel.For(0, chunks, cIdx =>
                    {
                        int start = cIdx * cullChunk;
                        int end = start + cullChunk;
                        if (end > totalViews) end = totalViews;
                        for (int i = start; i < end; i++)
                        {
                            if (flags[i] == 0) continue;
                            Vector3 c = centers[i];
                            Vector3 e = extentsArr[i];
                            float radius = Mathf.Sqrt(e.x * e.x + e.y * e.y + e.z * e.z);
                            float depth = (c.x - cameraPosition.x) * forward.x + (c.y - cameraPosition.y) * forward.y + (c.z - cameraPosition.z) * forward.z - radius;
                            bool isSmallFar = depth > nearClip && (radius * factor / (orthographic ? 1f : depth)) <= farPixels;
                            if (!isSmallFar && !batchMid) { flags[i] = 0; continue; }

                            bool inside = true;
                            for (int p = 0; p < 6; p++)
                            {
                                Vector3 n = pNorm[p];
                                Vector3 an = pAbs[p];
                                float s = n.x * c.x + n.y * c.y + n.z * c.z + an.x * e.x + an.y * e.y + an.z * e.z + pDist[p];
                                if (s < 0f) { inside = false; break; }
                            }
                            flags[i] = inside ? (byte)(isSmallFar ? 2 : 1) : (byte)0;
                        }
                    });

                    // 3) 主线程仅对通过裁剪的可见视图进行分桶打包
                    for (int i = 0; i < totalViews; i++)
                    {
                        byte flag = _cullFlags[i];
                        if (flag == 0) continue;
                        var view = views[i];
                        var renderer = _cullRenderers[i];
                        int viewLayer = _cullLayers[i];
                        bool isSmallFar = flag == 2;
                        Mesh submitMesh = isSmallFar ? simplifiedMesh : view.CurrentRenderMesh;
                        if (submitMesh == null) continue;

                        if (!_buckets.TryGetValue(submitMesh, out var bucket))
                        {
                            bucket = _pool.Count > 0 ? _pool.Pop() : new MeshBucket();
                            bucket.Mesh = submitMesh;
                            bucket.Count = 0;
                            bucket.Layer = -1;
                            _buckets.Add(submitMesh, bucket);
                            _activeBuckets.Add(bucket);
                        }

                        if (bucket.Count != 0 && bucket.Layer != viewLayer)
                            SubmitBucket(camera, bucket, material);

                        bucket.Layer = viewLayer;
                        int idx = bucket.Count;
                        bucket.Matrices[idx] = _cullMatrices[i];
                        bucket.Colors[idx] = view.InstanceBodyColor;
                        bucket.Tints[idx] = view.InstanceTint;
                        bucket.FarFlags[idx] = isSmallFar || view.IsFarDetail ? 1f : 0f;
                        var bounds = new Bounds(_cullCenter[i], _cullExtents[i] * 2f);
                        if (idx == 0) bucket.Bounds = bounds;
                        else bucket.Bounds.Encapsulate(bounds);
                        bucket.Count = idx + 1;

                        _visibleBatch.Add(renderer);
                        if (!renderer.forceRenderingOff) renderer.forceRenderingOff = true;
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
                    if (!staggerLod || (i & 3) == frameSlice)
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

                    if (!_buckets.TryGetValue(submitMesh, out var bucket))
                    {
                        bucket = _pool.Count > 0 ? _pool.Pop() : new MeshBucket();
                        bucket.Mesh = submitMesh;
                        bucket.Count = 0;
                        bucket.Layer = -1;
                        _buckets.Add(submitMesh, bucket);
                        _activeBuckets.Add(bucket);
                    }

                    if (bucket.Count != 0 && bucket.Layer != viewLayer)
                        SubmitBucket(camera, bucket, material);

                    bucket.Layer = viewLayer;
                    int idx = bucket.Count;
                    bucket.Matrices[idx] = renderer.localToWorldMatrix;
                    bucket.Colors[idx] = view.InstanceBodyColor;
                    bucket.Tints[idx] = view.InstanceTint;
                    bucket.FarFlags[idx] = isSmallFar || view.IsFarDetail ? 1f : 0f;
                    if (idx == 0) bucket.Bounds = bounds;
                    else bucket.Bounds.Encapsulate(bounds);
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
            bucket.Block.SetFloatArray(FarBody, bucket.FarFlags);
            var parameters = new RenderParams(material)
            {
                camera = camera,
                layer = bucket.Layer,
                worldBounds = bucket.Bounds,
                matProps = bucket.Block,
                shadowCastingMode = ShadowCastingMode.Off,
                receiveShadows = false,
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
