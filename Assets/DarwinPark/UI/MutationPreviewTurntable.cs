using DarwinPark.Entities;
using UnityEngine;

namespace DarwinPark.UI
{
    /// <summary>
    /// ★ 新增（阶段 C · C2 变异/基因编辑 3D 实时旋转展台）：
    /// 仅在变异弹窗或编辑弹窗开启时按需渲染一张 256×256 离屏 RenderTexture，
    /// 展示目标实体的真实 Low-Poly 网格旋转预览；弹窗关闭时相机停用，零游戏内渲染开销。
    /// </summary>
    public sealed class MutationPreviewTurntable : MonoBehaviour
    {
        private const int TextureSize = 256;
        private static readonly Vector3 StageOrigin = new Vector3(0f, -9200f, 0f);
        private static MutationPreviewTurntable _instance;

        private Camera _cam;
        private Light _keyLight;
        private RenderTexture _rt;
        private Transform _pivot;
        private MeshFilter _filter;
        private MeshRenderer _renderer;
        private float _yaw;
        private int _lastRenderFrame = -1;

        public static RenderTexture RenderPreview(DarwinEntity entity)
        {
            if (entity == null) return null;
            var view = entity.GetComponent<EntityBodyView>();
            if (view == null || !view.HasMesh || view.CurrentRenderMesh == null) return null;

            EnsureInstance();
            return _instance.RenderInternal(view.CurrentRenderMesh, EntityBodyView.BodyMaterial);
        }

        public static void Hide()
        {
            if (_instance != null && _instance._cam != null)
                _instance._cam.enabled = false;
        }

        private static void EnsureInstance()
        {
            if (_instance != null) return;
            var host = new GameObject(nameof(MutationPreviewTurntable));
            host.transform.position = StageOrigin;
            DontDestroyOnLoad(host);
            _instance = host.AddComponent<MutationPreviewTurntable>();
            _instance.InitializeStage();
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatic() => _instance = null;

        private void InitializeStage()
        {
            _rt = new RenderTexture(TextureSize, TextureSize, 16, RenderTextureFormat.ARGB32)
            {
                name = "MutationPreviewTurntable_RT",
                antiAliasing = 2
            };
            _rt.Create();

            var pivotGo = new GameObject("SpecimenPivot");
            pivotGo.transform.SetParent(transform, false);
            _pivot = pivotGo.transform;
            _filter = pivotGo.AddComponent<MeshFilter>();
            _renderer = pivotGo.AddComponent<MeshRenderer>();
            _renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            _renderer.receiveShadows = false;

            var camGo = new GameObject("TurntableCamera");
            camGo.transform.SetParent(transform, false);
            camGo.transform.localPosition = new Vector3(0f, 0.85f, -2.6f);
            camGo.transform.LookAt(StageOrigin + new Vector3(0f, 0.15f, 0f));
            _cam = camGo.AddComponent<Camera>();
            _cam.enabled = false; // 仅按需手动 Render()，平时 0 开销
            _cam.clearFlags = CameraClearFlags.SolidColor;
            _cam.backgroundColor = new Color(0.06f, 0.11f, 0.16f, 1f);
            _cam.fieldOfView = 34f;
            _cam.nearClipPlane = 0.05f;
            _cam.farClipPlane = 30f;
            _cam.targetTexture = _rt;

            var lightGo = new GameObject("TurntableKeyLight");
            lightGo.transform.SetParent(transform, false);
            lightGo.transform.rotation = Quaternion.Euler(36f, -35f, 0f);
            _keyLight = lightGo.AddComponent<Light>();
            _keyLight.type = LightType.Directional;
            _keyLight.color = new Color(1f, 0.96f, 0.88f, 1f);
            _keyLight.intensity = 1.15f;
            _keyLight.enabled = false;
        }

        private RenderTexture RenderInternal(Mesh mesh, Material material)
        {
            if (_cam == null || _rt == null || mesh == null || material == null) return null;
            if (Time.frameCount == _lastRenderFrame) return _rt;
            _lastRenderFrame = Time.frameCount;

            _filter.sharedMesh = mesh;
            _renderer.sharedMaterial = material;

            Bounds b = mesh.bounds;
            float maxExt = Mathf.Max(0.35f, b.extents.magnitude);
            float fitScale = 0.72f / maxExt;
            _pivot.localScale = Vector3.one * fitScale;
            _pivot.localPosition = -b.center * fitScale;
            _yaw = (_yaw + Time.unscaledDeltaTime * 36f) % 360f;
            _pivot.localRotation = Quaternion.Euler(0f, _yaw, 0f);

            _keyLight.enabled = true;
            _cam.Render();
            _keyLight.enabled = false;
            return _rt;
        }

        private void OnDestroy()
        {
            if (_rt != null)
            {
                _rt.Release();
                Destroy(_rt);
                _rt = null;
            }
            if (_instance == this) _instance = null;
        }
    }
}
