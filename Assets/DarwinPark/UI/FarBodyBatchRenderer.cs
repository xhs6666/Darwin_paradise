using System.Collections.Generic;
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
                for (int i = 0; i < views.Count; i++)
                {
                    var view = views[i];
                    if (view == null || !view.HasMesh) continue;
                    // One pass updates distance LOD and gathers the explicit screen-size batches.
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
