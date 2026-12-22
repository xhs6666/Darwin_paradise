using UnityEngine;
using DarwinPark.Core; // ★ 确保引入 Core 命名空间

namespace DarwinPark.Planet
{
    [DefaultExecutionOrder(-300)] public class SunSystem : MonoBehaviour
    {
        [Header("公转设置")]
        public Transform planet;
        public float distanceToPlanet = 800f;
        [Range(.12f,.8f)] public float solarAngularRadius = .56f;
        [Min(.1f)] public float solarDiscScale = 3f;
        public Color solarRimColor = new Color(1f,.68f,.28f);
        public static Vector3 LightDirection {get;private set;}=Vector3.forward;
        // ★ 方案 1（双轨解耦）：逻辑太阳方向供生态/存档保持全速精确；视觉太阳角速度封顶，高倍速下彻底消除天空盒与光照频闪。
        public static Vector3 LogicalLightDirection {get;private set;}=Vector3.forward;

        [Header("视觉昼夜防闪烁（方案 1 · 双轨解耦）")]
        [Tooltip("控制模式下视觉太阳最大角速度（度/真实秒），12°/s = 最快 30 秒一昼夜，1x 时严格同步 24 分钟一天")]
        public float controlMaxVisualDegreesPerSecond = 12f;
        [Tooltip("轨道观察模式下视觉太阳最大角速度（度/真实秒），24°/s = 最快 15 秒一昼夜，高倍速不爆闪")]
        public float orbitMaxVisualDegreesPerSecond = 24f;

        [Header("光照强度配置")]
        [Range(0f, 5f)] public float sunLightIntensity = 2.1f;
        [Range(0f, 5f)] public float ambientLightIntensity = 1.0f;

        [Header("环境光颜色配置 (受控)")]
        public Color ambientSkyColor = new Color(0.4f, 0.5f, 0.7f);
        public Color ambientEquatorColor = new Color(0.3f, 0.3f, 0.3f);
        public Color ambientGroundColor = new Color(0.1f, 0.1f, 0.1f);

        private Light _sunLight;
        private Material _solarMaterial;
        private Mesh _solarMesh;

        // ★ 修复：确保这里是带下划线的 _angle；_visualAngle 为渲染与天空盒专用的限速视觉太阳相位。
        private float _angle = 45f;
        private float _visualAngle = 45f;
        // ★ 适配：太阳公转相位成对保存/恢复，读档或显式设值时同步对齐视觉相位，避免跳变。
        public float OrbitAngle
        {
            get => _angle;
            set
            {
                _angle = Mathf.Repeat(value, 360f);
                _visualAngle = _angle;
            }
        }

        void Start()
        {
            if (planet == null) planet = GameObject.Find("Planet")?.transform;
            // ★ 新增：专服保留太阳相位与光合方向，不创建可见太阳、材质或额外灯光。
            if(DedicatedServerMode.Enabled)return;

            _sunLight = GetComponent<Light>();
            if (_sunLight == null) _sunLight = gameObject.AddComponent<Light>();
            _sunLight.type = LightType.Directional;
            _sunLight.color = Color.white;
            _sunLight.shadows = LightShadows.Soft;

            CreateSolarDisc();
            ApplyLighting();
        }

        private void CreateSolarDisc()
        {
            var shader = Resources.Load<Shader>("SolarDisc");
            if (shader == null || !shader.isSupported)
            {
                Debug.LogError("[太阳] 缺少可用的 SolarDisc 着色器。", this);
                return;
            }
            var visual = new GameObject("Sun_Visual_Model", typeof(MeshFilter), typeof(MeshRenderer));
            visual.transform.SetParent(transform, false);
            float offset=Mathf.Min(300f,distanceToPlanet*.25f);
            visual.transform.localPosition=Vector3.forward*offset;
            float discRadius=Mathf.Tan(solarAngularRadius*Mathf.Deg2Rad)*(distanceToPlanet-offset)*solarDiscScale;
            _solarMesh = new Mesh
            {
                name = "SolarDisc",
                vertices = new[] {new Vector3(-1,-1,0), new Vector3(1,-1,0), new Vector3(1,1,0), new Vector3(-1,1,0)},
                triangles = new[] {0,1,2,0,2,3},
                bounds = new Bounds(Vector3.zero, Vector3.one * (discRadius*32))
            };
            visual.GetComponent<MeshFilter>().sharedMesh = _solarMesh;
            _solarMaterial = new Material(shader) {name = "SolarDisc (Runtime)"};
            _solarMaterial.SetFloat("_DiscRadius", discRadius);
            _solarMaterial.SetColor("_RimColor", solarRimColor);
            var renderer = visual.GetComponent<MeshRenderer>();
            renderer.sharedMaterial = _solarMaterial;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;
        }

        void Update()
        {
            if (planet == null) return;

            float dt = 0f;
            if (ServiceLocator.TryGet<SimulationClock>(out var clock))
            {
                dt = clock.GameDeltaTime;
            }

            if (dt > 0)
            {
                // ★ 规则与设置三态优先级：
                // 1) 控制模式 + 规则开（默认）：覆盖设置开关，逻辑与视觉 1:1 同步且一天延长至 24 分钟（1440s）；
                // 2) 规则关（或轨道模式）+ 设置解耦开：逻辑 10s/天，视觉太阳启用方案 1 双轨限速解耦防天空盒频闪；
                // 3) 规则关 + 设置解耦关：视觉与逻辑完全不解耦，且一天保持最原始 10s。
                bool controlMode = SimulationClock.ControlModeActive;
                bool ruleOverride24Min = controlMode && SimulationClock.ControlModeRealDayRuleEnabled;
                float daySeconds = ruleOverride24Min ? SimulationClock.ControlModeDaySeconds : 10f;
                float logicalStep = (360f / daySeconds) * dt;
                _angle = Mathf.Repeat(_angle + logicalStep, 360f);

                if (ruleOverride24Min || !SimulationClock.SunVisualDecoupleEnabled)
                {
                    // 规则开启（覆盖解耦）或两者均关闭：视觉与逻辑太阳严格 1:1 同步
                    _visualAngle = _angle;
                }
                else
                {
                    // 规则关闭且设置开启：方案 1 双轨解耦，视觉角速度硬封顶防天空盒频闪
                    float realDt = Mathf.Max(0.0001f, Time.unscaledDeltaTime);
                    float maxVisualSpeed = Mathf.Max(1f, controlMode ? controlMaxVisualDegreesPerSecond : orbitMaxVisualDegreesPerSecond);
                    float maxVisualStep = maxVisualSpeed * realDt;
                    if (logicalStep > maxVisualStep)
                    {
                        _visualAngle = Mathf.Repeat(_visualAngle + maxVisualStep, 360f);
                    }
                    else
                    {
                        float catchupStep = Mathf.Max(logicalStep, maxVisualStep * 0.75f);
                        _visualAngle = Mathf.Repeat(Mathf.MoveTowardsAngle(_visualAngle, _angle, catchupStep), 360f);
                    }
                }
            }

            LogicalLightDirection = DirectionAt(_angle);
            // ★ 修复（防Bug回归）：先绕轴推进相位，再倾斜整个轨道。反过来会令太阳永远处在北半球的同一赤纬。
            ApplyPose(DirectionAt(_visualAngle), distanceToPlanet);
            ApplyLighting();
        }

        private void ApplyPose(Vector3 direction,float distance)
        {
            transform.SetPositionAndRotation(planet.position+direction*distance,Quaternion.LookRotation(-direction));
            LightDirection=direction;
        }

#if UNITY_EDITOR
        // ★ 新增：菜单拍摄可独立编排太阳轨道，光盘的位置与照向星球的方向同步。
        public void ApplyCapturePose(Vector3 discOffset)
        {
            float visualInset=Mathf.Min(300f,distanceToPlanet*.25f);
            ApplyPose(discOffset.normalized,discOffset.magnitude+visualInset);
        }

        public void RestoreCapturePose()=>ApplyPose(DirectionAt(_visualAngle),distanceToPlanet);
#endif

        public static Vector3 DirectionAt(float angle)=>Quaternion.AngleAxis(23.5f,Vector3.right)*
            (Quaternion.AngleAxis(angle,Vector3.up)*Vector3.back);

        private void ApplyLighting()
        {
            if (_sunLight != null) _sunLight.intensity = sunLightIntensity;

            RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Trilight;
            RenderSettings.ambientSkyColor = ambientSkyColor;
            RenderSettings.ambientEquatorColor = ambientEquatorColor;
            RenderSettings.ambientGroundColor = ambientGroundColor;
            RenderSettings.ambientIntensity = ambientLightIntensity;
        }

        private void OnDestroy()
        {
            if (_solarMaterial != null) Destroy(_solarMaterial);
            if (_solarMesh != null) Destroy(_solarMesh);
        }
    }
}
