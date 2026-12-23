using DarwinPark.Planet;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace DarwinPark.UI
{
    /// <summary>
    /// ★ 新增（阶段 A · 画面表现对齐）：
    /// 独立运行时 URP 后处理与高度自适应大气控制组件。
    /// - 始终开启 ACES 色调映射、轻暖色调校正与柔和 Bloom，提升 Low-Poly 生物与草地的通透光感；
    /// - 近地表（高度 &lt; 40m）自动平滑启用轻景深（Gaussian DoF）与暖色近地空气雾；
    /// - 拉远至星球轨道（高度 &gt; 75m）平滑关闭景深与空气雾，确保太空与星球全景锐利通透。
    /// </summary>
    public sealed class CinematicAtmosphereController : MonoBehaviour
    {
        private const float SurfaceBlendStartAlt = 40f;
        private const float SurfaceBlendEndAlt = 75f;
        private const float UpdateIntervalSeconds = 0.066f;

        private static CinematicAtmosphereController _instance;

        private Volume _volume;
        private VolumeProfile _profile;
        private DepthOfField _dof;
        private Bloom _bloom;
        private ColorAdjustments _colorAdjustments;
        private Tonemapping _tonemapping;
        private MotionBlur _motionBlur;

        private Camera _cachedCamera;
        private PlanetTerrainMeshBuilder _cachedPlanet;
        private float _nextUpdateTime;
        private float _nextPlanetLookupTime;
        private float _baseFov = 60f;
        private bool _hasBaseFov;
        private float _currentBlurIntensity;
        private bool _fogOwned;

        private static readonly Color WarmSurfaceFogColor = new Color(0.76f, 0.87f, 0.90f, 1f);

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void EnsureRuntimeInstance()
        {
            if (_instance != null) return;
            var host = new GameObject(nameof(CinematicAtmosphereController));
            DontDestroyOnLoad(host);
            _instance = host.AddComponent<CinematicAtmosphereController>();
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatic()
        {
            _instance = null;
        }

        private void Awake()
        {
            if (_instance != null && _instance != this)
            {
                Destroy(gameObject);
                return;
            }
            _instance = this;
            BuildVolumeProfile();
        }

        private void BuildVolumeProfile()
        {
            _volume = gameObject.AddComponent<Volume>();
            _volume.isGlobal = true;
            _volume.priority = 5f;
            _volume.weight = 1f;

            _profile = ScriptableObject.CreateInstance<VolumeProfile>();
            _profile.name = "DarwinPark_CinematicAtmosphere_Runtime";

            _tonemapping = _profile.Add<Tonemapping>(true);
            _tonemapping.mode.Override(TonemappingMode.ACES);

            _colorAdjustments = _profile.Add<ColorAdjustments>(true);
            _colorAdjustments.postExposure.Override(0.08f);
            _colorAdjustments.contrast.Override(8f);
            _colorAdjustments.saturation.Override(10f);
            _colorAdjustments.colorFilter.Override(new Color(1.0f, 0.99f, 0.96f, 1f));

            _bloom = _profile.Add<Bloom>(true);
            _bloom.threshold.Override(0.95f);
            _bloom.intensity.Override(0.24f);
            _bloom.scatter.Override(0.62f);

            _dof = _profile.Add<DepthOfField>(true);
            _dof.mode.Override(DepthOfFieldMode.Gaussian);
            _dof.gaussianStart.Override(28f);
            _dof.gaussianEnd.Override(78f);
            _dof.gaussianMaxRadius.Override(0.65f);
            _dof.active = false;

            // ★ 新增：控制模式高速奔跑/冲刺动态模糊（低速与轨道视角自动清零，零 GC）
            _motionBlur = _profile.Add<MotionBlur>(true);
            _motionBlur.mode.Override(MotionBlurMode.CameraOnly);
            _motionBlur.quality.Override(MotionBlurQuality.Medium);
            _motionBlur.intensity.Override(0f);
            _motionBlur.active = false;

            _volume.sharedProfile = _profile;
        }

        private void LateUpdate()
        {
            float now = Time.unscaledTime;
            if (now < _nextUpdateTime) return;
            _nextUpdateTime = now + UpdateIntervalSeconds;

            var cam = ResolveMainCamera();
            if (cam == null) return;
            UpdateHighSpeedMotionFeel(cam);

            if (_cachedPlanet == null && now >= _nextPlanetLookupTime)
            {
                _nextPlanetLookupTime = now + 1.0f;
                _cachedPlanet = FindFirstObjectByType<PlanetTerrainMeshBuilder>();
            }

            if (_cachedPlanet == null)
            {
                ApplySurfaceBlend(0f);
                return;
            }

            float planetRadius = _cachedPlanet.radius > 1f ? _cachedPlanet.radius : 60f;
            float distFromCenter = (cam.transform.position - _cachedPlanet.transform.position).magnitude;
            float altitude = distFromCenter - planetRadius;

            float t = Mathf.InverseLerp(SurfaceBlendStartAlt, SurfaceBlendEndAlt, altitude);
            float surfaceBlend = 1f - Mathf.SmoothStep(0f, 1f, t);
            ApplySurfaceBlend(surfaceBlend);
        }

        private void UpdateHighSpeedMotionFeel(Camera cam)
        {
            if (!_hasBaseFov && cam != null)
            {
                _baseFov = cam.fieldOfView > 20f ? cam.fieldOfView : 60f;
                _hasBaseFov = true;
            }

            float targetBlur = 0f;
            float targetFov = _baseFov;
            var viewCtrl = EntityViewController.Instance;
            if (viewCtrl != null && viewCtrl.Target != null)
            {
                var rb = viewCtrl.Target.CachedRigidbody;
                if (rb != null)
                {
                    float speed = rb.linearVelocity.magnitude;
                    float speedT = Mathf.InverseLerp(2.4f, 5.6f, speed);
                    targetBlur = speedT * 0.42f;
                    targetFov = _baseFov + speedT * 5.5f;
                }
            }

            float lerpT = 1f - Mathf.Exp(-8f * UpdateIntervalSeconds);
            _currentBlurIntensity = Mathf.Lerp(_currentBlurIntensity, targetBlur, lerpT);
            if (_motionBlur != null)
            {
                bool active = _currentBlurIntensity > 0.015f;
                _motionBlur.active = active;
                if (active) _motionBlur.intensity.Override(_currentBlurIntensity);
            }
            if (cam != null && _hasBaseFov)
                cam.fieldOfView = Mathf.Lerp(cam.fieldOfView, targetFov, lerpT);
        }

        private Camera ResolveMainCamera()
        {
            if (_cachedCamera != null && _cachedCamera.isActiveAndEnabled) return _cachedCamera;
            _cachedCamera = Camera.main;
            if (_cachedCamera != null)
            {
                var urpData = _cachedCamera.GetUniversalAdditionalCameraData();
                if (urpData != null && !urpData.renderPostProcessing)
                    urpData.renderPostProcessing = true;
            }
            return _cachedCamera;
        }

        private void ApplySurfaceBlend(float surfaceBlend)
        {
            if (surfaceBlend <= 0.02f)
            {
                if (_dof != null && _dof.active) _dof.active = false;
                if (_fogOwned && RenderSettings.fog)
                {
                    RenderSettings.fog = false;
                    _fogOwned = false;
                }
                return;
            }

            if (_dof != null)
            {
                _dof.active = true;
                _dof.gaussianStart.Override(Mathf.Lerp(56f, 24f, surfaceBlend));
                _dof.gaussianEnd.Override(Mathf.Lerp(145f, 74f, surfaceBlend));
                _dof.gaussianMaxRadius.Override(Mathf.Lerp(0.15f, 0.70f, surfaceBlend));
            }

            RenderSettings.fog = true;
            RenderSettings.fogMode = FogMode.Linear;
            RenderSettings.fogColor = WarmSurfaceFogColor;
            RenderSettings.fogStartDistance = Mathf.Lerp(115f, 42f, surfaceBlend);
            RenderSettings.fogEndDistance = Mathf.Lerp(260f, 142f, surfaceBlend);
            _fogOwned = true;
        }

        private void OnDestroy()
        {
            if (_fogOwned)
            {
                RenderSettings.fog = false;
                _fogOwned = false;
            }
            if (_profile != null)
            {
                Destroy(_profile);
                _profile = null;
            }
            if (_instance == this) _instance = null;
        }
    }
}
