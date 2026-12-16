using UnityEngine;
using UnityEngine.Rendering;
using DarwinPark.Core;

namespace DarwinPark.Planet
{
    /// <summary>★ 新增：独立海面、体积云和薄大气层；不改变地形碰撞及气候数据。</summary>
    [RequireComponent(typeof(PlanetTerrainMeshBuilder))]
    public sealed class PlanetWeatherVisuals : MonoBehaviour
    {
        public Shader oceanShader, cloudShader, atmosphereShader;
        [Header("海洋")]
        public Color shallowWater = new Color(.15f, .64f, .72f);
        public Color deepWater = new Color(.026f, .20f, .39f);
        public float shelfDepth = 5f;
        [Min(.1f)] public float underwaterVisibility = 11f;
        [Range(0f,.25f)] public float oceanWaveStrength = .065f;
        [Header("降雨视觉")]
        public bool showRain = true;
        [Tooltip("相机距当地地表的淡出高度（起点、终点，世界单位）")]
        public Vector2 rainAltitude = new Vector2(55, 145);
        [Tooltip("当地气候降水指数的雨效强度范围（0～100）")]
        public Vector2 rainPrecipitation = new Vector2(12, 55);
        [Min(1f)] public float rainCycleSeconds = 85f;
        [Range(0,1)] public float cameraFillIntensity = .38f;
        [Tooltip("聚光束的半角（内圈、外圈，度）")]
        public Vector2 cameraFillAngles = new Vector2(4f,10f);
        [Header("云层（海平面以上高度，山峰可穿出云层）")]
        public bool showClouds = true;
        [Tooltip("相机距海平面低于此高度时隐藏体积云，便于观察地面实体")]
        public float hideCloudsBelowAltitude = 100f;
        public float cloudClearance = 3f;
        public float cloudThickness = 5f;
        [Range(0f, 1f)] public float cloudCoverage = 0.48f;
        public float cloudFrequency = 9f;
        public float cloudDetail = 80f;
        public float cloudSpeed = 0.3f;
        public float cloudDensity = 3.5f;
        [Range(6, 24)] public int cloudSteps = 8;
        [Header("大气")]
        public float atmosphereThickness = 12f;
        public float atmosphereDensity = 0.08f;
        public Color atmosphereColor = new Color(0.2f, 0.52f, 1f);
        public Color twilightColor=new Color(1f,.3f,.09f),nightSkyColor=new Color(.008f,.015f,.045f);
        [Range(.02f,.4f)] public float twilightWidth=.16f;
        [Range(0,1)] public float nightScattering=.035f;
        private Mesh _oceanMesh, _cloudMesh, _atmosphereMesh;
        private Mesh _rainMesh;
        private Material _rainMaterial;
        private MeshRenderer _rainRenderer;
        private Material _oceanMaterial, _cloudMaterial, _atmosphereMaterial;
        private GameObject _ocean, _clouds, _atmosphere;
        private PlanetTerrainMeshBuilder _builder;
        private MaterialPropertyBlock _sourceBlock;
        private AtmospherePalette _palette;
        private float _displayLayer;
        private float _cloudHeading=float.NaN;
        private static readonly int RainStrength = Shader.PropertyToID("_PlanetVisualRain");
        private static readonly int CameraFill = Shader.PropertyToID("_PlanetCameraFill");
        private float _nextRainSample, _rainTarget, _rainStrength;
        public bool CameraFillEnabled { get; private set; }

        // ★ 新增：镜头补光只参与本机地表着色，不改变真实太阳或气候。
        public void ToggleCameraFill()
        {
            CameraFillEnabled = !CameraFillEnabled;
            float outer=Mathf.Clamp(cameraFillAngles.y,1f,45f);
            float inner=Mathf.Clamp(cameraFillAngles.x,0f,outer-.5f);
            Shader.SetGlobalVector(CameraFill,CameraFillEnabled
                ?new Vector4(cameraFillIntensity,Mathf.Cos(outer*Mathf.Deg2Rad),Mathf.Cos(inner*Mathf.Deg2Rad),0)
                :Vector4.zero);
        }

        private void ApplyPalette()
        {
            var palette=AtmospherePalette.Current;if(_atmosphereMaterial==null||ReferenceEquals(_palette,palette))return;_palette=palette;
            atmosphereColor=palette.Day;twilightColor=palette.Twilight;nightSkyColor=palette.Night;
            _atmosphereMaterial.SetColor("_ScatterColor",atmosphereColor);_atmosphereMaterial.SetColor("_TwilightColor",twilightColor);_atmosphereMaterial.SetColor("_NightColor",nightSkyColor);
            // ★ 新增：昼夜只上传一个全局向量，不遍历实体、逐顶点改色或重建任何网格。
            Shader.SetGlobalVector("_PlanetDayNight",new Vector4(palette.nightSurfaceBrightness,palette.terminatorWidth,palette.enableDayNight?1:0,_displayLayer));
        }

        public void Rebuild()
        {
            _builder = GetComponent<PlanetTerrainMeshBuilder>();
            var data = _builder.Data;
            if (data == null) return;
            Release();
            float sea = _builder.WaterRadius;
            // ★ 适配：轨道相机必须停在海面以上，不能只靠海底碰撞体限制拉近。
            var orbit=Camera.main != null ? Camera.main.GetComponent<OrbitCamera>() : null;
            if(orbit != null) orbit.minimumSurfaceRadius=sea;
            // ★ 修复（防Bug回归）：云层以海平面为基准，否则一座山会将全球云层撑成远离地表的空心壳。
            float cloudBottom = sea + cloudClearance;
            float cloudTop = cloudBottom + cloudThickness;
            // ★ 适配：气壳覆盖实际山峰，不能只围绕海平面计算厚度。
            float atmosphereTop = AtmosphereViewPolicy.OuterRadius(data,cloudTop+atmosphereThickness,atmosphereThickness);
            _ocean = CreateShell("OceanSurface", data, sea, oceanShader, ref _oceanMesh, out _oceanMaterial);
            if (_oceanMaterial != null)
            {
                var depth = new Color[data.Vertices.Length];
                for (int i = 0; i < depth.Length; i++)
                {
                    // ★ 适配：海面顶点和海床共用索引，保留底部真实起伏和完整深度。
                    depth[i] = new Color(sea - data.Vertices[i].magnitude, 0, 0, 1);
                }
                _oceanMesh.colors = depth;
                _oceanMaterial.SetColor("_ShallowColor", shallowWater);
                _oceanMaterial.SetColor("_DeepColor", deepWater);
                _oceanMaterial.SetFloat("_OceanOptics", 1);
                _oceanMaterial.SetFloat("_ShelfDepth", Mathf.Max(.1f, shelfDepth));
                _oceanMaterial.SetFloat("_SeaRadius", sea);
                _oceanMaterial.SetFloat("_Visibility", underwaterVisibility);
                _oceanMaterial.SetFloat("_WaveStrength", oceanWaveStrength);
                ApplyOceanLayer(0);
            }
            _clouds = CreateShell("CloudVolume", data, cloudTop, cloudShader, ref _cloudMesh, out _cloudMaterial);
            if (_cloudMaterial != null)
            {
                _cloudMaterial.SetFloat("_BottomRadius", cloudBottom);
                _cloudMaterial.SetFloat("_TopRadius", cloudTop);
                _cloudMaterial.SetFloat("_LightOccluderRadius", sea);
                _cloudMaterial.SetFloat("_Coverage", cloudCoverage);
                _cloudMaterial.SetFloat("_Frequency", cloudFrequency);
                _cloudMaterial.SetFloat("_Detail", cloudDetail);
                _cloudMaterial.SetFloat("_Density", cloudDensity);
                _cloudMaterial.SetFloat("_Steps", cloudSteps);
            }
            _atmosphere = CreateShell("AtmosphericScattering", data, atmosphereTop, atmosphereShader,
                ref _atmosphereMesh, out _atmosphereMaterial);
            if (_atmosphereMaterial != null)
            {
                _atmosphereMaterial.SetFloat("_SurfaceRadius", sea);
                _atmosphereMaterial.SetFloat("_OuterRadius", atmosphereTop);
                _atmosphereMaterial.SetFloat("_Density", atmosphereDensity);
                _atmosphereMaterial.SetColor("_ScatterColor", atmosphereColor);
                // ★ 新增：天空随真实太阳方向连续变化，控制视角能区分日间、晨昏和夜空，而非只看到固定蓝壳。
                _atmosphereMaterial.SetColor("_TwilightColor",twilightColor);_atmosphereMaterial.SetColor("_NightColor",nightSkyColor);
                _atmosphereMaterial.SetFloat("_TwilightWidth",twilightWidth);_atmosphereMaterial.SetFloat("_NightScattering",nightScattering);
            }
            _sourceBlock = new MaterialPropertyBlock();
            CreateRain(data,sea);
            _displayLayer = 0;
            _cloudHeading=float.NaN;
            _nextRainSample = _rainTarget = _rainStrength = 0;
            Shader.SetGlobalFloat(RainStrength, 0);
            _palette=null;ApplyPalette();
        }

        private void CreateRain(PlanetTerrainData data,float sea)
        {
            var shader=Resources.Load<Shader>("PlanetRain");
            if(shader==null||!shader.isSupported)
            {
                Debug.LogError("[天气] 缺少 PlanetRain 着色器",this);
                return;
            }
            // ★ 新增：复用一个固定容量的雨滴网格，GPU 定位每个雨滴。屏幕变大不会增加逐像素雨滴搜索。
            const int half=10, side=2*half+1;
            var vertices=new Vector3[side*side*side*4];
            var uv=new Vector2[vertices.Length];
            var triangles=new int[side*side*side*6];
            var corners=new[]{new Vector2(-1,-1),new Vector2(-1,1),new Vector2(1,1),new Vector2(1,-1)};
            int drop=0;
            for(int z=-half;z<=half;z++)
            for(int y=-half;y<=half;y++)
            for(int x=-half;x<=half;x++,drop++)
            {
                int v=drop*4,t=drop*6;
                for(int i=0;i<4;i++){vertices[v+i]=new Vector3(x,y,z);uv[v+i]=corners[i];}
                triangles[t]=v;triangles[t+1]=v+1;triangles[t+2]=v+2;
                triangles[t+3]=v;triangles[t+4]=v+2;triangles[t+5]=v+3;
            }
            _rainMesh=new Mesh{name="PlanetRainGrid",vertices=vertices,uv=uv,triangles=triangles};
            _rainMesh.bounds=new Bounds(Vector3.zero,Vector3.one*(2*(data.Radius+data.HeightScale+170)));
            _rainMesh.UploadMeshData(true);
            var go=new GameObject("Rainfall",typeof(MeshFilter),typeof(MeshRenderer));
            go.layer=gameObject.layer;
            go.transform.SetParent(transform,false);
            go.GetComponent<MeshFilter>().sharedMesh=_rainMesh;
            _rainRenderer=go.GetComponent<MeshRenderer>();
            _rainMaterial=new Material(shader);
            _rainMaterial.SetFloat("_SeaRadius",sea);
            _rainRenderer.sharedMaterial=_rainMaterial;
            _rainRenderer.shadowCastingMode=ShadowCastingMode.Off;
            _rainRenderer.receiveShadows=false;
            _rainRenderer.enabled=false;
        }

        private GameObject CreateShell(string name, PlanetTerrainData data, float radius, Shader shader,
            ref Mesh mesh, out Material material)
        {
            material = null;
            if (shader == null || !shader.isSupported)
            {
                Debug.LogError($"[PlanetWeather] {name} 缺少可用 Shader，请检查场景引用。", this);
                return null;
            }
            // ★ 适配：海面保留原深度顶点；云和大气改用外接低模代理，解析积分和地形碰撞保持原逻辑。
            mesh=WeatherShellGeometry.Create(data,radius,name);
            var go = new GameObject(name, typeof(MeshFilter), typeof(MeshRenderer));
            go.layer = gameObject.layer;
            go.transform.SetParent(transform, false);
            go.GetComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = go.GetComponent<MeshRenderer>();
            material = new Material(shader) { name = name + " (Runtime)" };
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            return go;
        }

        private void LateUpdate()
        {
            if(ServiceLocator.TryGet<SimulationClock>(out var weatherClock))
            {
                if(WeatherDisasters.Current.Count>0)WeatherDisasters.Expire(weatherClock.GameTime);
                if(CatastrophicDisasters.Current.Count>0)CatastrophicDisasters.Expire(weatherClock.GameTime);
            }
            if(CatastrophicDisasters.Current.Count>0&&GetComponent<CatastrophicDisasterVisuals>()==null)
                gameObject.AddComponent<CatastrophicDisasterVisuals>();
            // ★ 新增：解耦抽帧在跳过渲染帧时免除天气球壳属性、气候采样和云层旋转更新。
            if (!RenderDecouplingRuntime.WillRenderFrame) return;
            if (_builder == null || _sourceBlock == null) return;
            GetComponent<MeshRenderer>().GetPropertyBlock(_sourceBlock);
            float layer = _sourceBlock.GetFloat("_LayerMode");
            // ★ 适配：图层只在切换时上传，河湖共享这一标记，数据视图沿用原有可读颜色。
            if(layer!=_displayLayer){_displayLayer=layer;_palette=null;ApplyOceanLayer(layer);}
            // 数据图层关闭天气遮挡，海面延续同一气候/矿石图，保持图层切换完整。
            // ★ 修复（防Bug回归）：靠近地表自动隐藏云层；拉远恢复，独立保留用户总开关与数据层规则。
            var camera = Camera.main;
            // ★ 适配：每颗星球统一检查一次配色文件，修改后只更新材质，不重建世界网格。
            AtmospherePalette.Poll();ApplyPalette();
            AtmosphereViewPolicy.Apply(_atmosphereMaterial,camera);
            float altitude = camera != null ? transform.InverseTransformPoint(camera.transform.position).magnitude - _builder.WaterRadius : float.MaxValue;
            UpdateRain(camera, layer, altitude);
            if(_rainRenderer!=null)
                _rainRenderer.enabled=layer<.5f&&altitude>=-.15f&&altitude<rainAltitude.y&&
                    (_rainStrength>.01f||WeatherDisasters.Current.Count>0);
            if (_clouds != null) _clouds.SetActive(showClouds && layer < 0.5f && altitude > hideCloudsBelowAltitude);
            if (_oceanMaterial != null)
            {
                _oceanMaterial.SetFloat("_LayerMode", layer);
                _oceanMaterial.SetTexture("_OreMap", _sourceBlock.GetTexture("_OreMap"));
            }
            if(_clouds!=null&&_clouds.activeSelf&&ServiceLocator.TryGet<SimulationClock>(out var clock))
            {
                float heading=Mathf.Repeat(clock.GameTime*cloudSpeed,360f);
                if(heading!=_cloudHeading)
                {
                    _cloudHeading=heading;
                    _clouds.transform.localRotation=Quaternion.AngleAxis(heading,Vector3.up);
                }
            }
        }

        private void UpdateRain(Camera camera, float layer, float altitude)
        {
            float now = Time.unscaledTime;
            var data = _builder.Data;
            if (!showRain || layer >= .5f || camera == null || PlanetClimateSystem.Instance == null ||
                altitude >= rainAltitude.y + data.HeightScale * (PlanetTerrainData.MaxNormalizedHeight - data.SeaLevel))
            {
                _rainTarget = 0;
                _nextRainSample = 0;
            }
            else if (now >= _nextRainSample)
            {
                // ★ 新增：每半秒只取相机所在方向的气候，雨丝和水面雨圈在 GPU 上共用这一个强度。
                _nextRainSample = now + .5f;
                Vector3 local = transform.InverseTransformPoint(camera.transform.position);
                Vector3 direction = local.normalized;
                var surface = PlanetCoordinate.AtLocal(data, local);
                float height = local.magnitude - Mathf.Max(surface.GroundRadius, surface.WaterRadius);
                var climate = PlanetClimateSystem.Instance.GetClimateAt(camera.transform.position,false);
                float wetness = Mathf.InverseLerp(rainPrecipitation.x, rainPrecipitation.y, climate.Precipitation);
                float phase = now / Mathf.Max(1, rainCycleSeconds) + Vector3.Dot(direction, new Vector3(.73f, .36f, .52f));
                float passingRain = Mathf.SmoothStep(0, 1, Mathf.InverseLerp(.19f, .67f, .5f + .5f * Mathf.Sin(phase * (2 * Mathf.PI))));
                bool underwater = surface.WaterRadius > surface.GroundRadius && local.magnitude < surface.WaterRadius - .15f;
                _rainTarget = underwater ? 0 : wetness * passingRain *
                    (1 - Mathf.SmoothStep(0, 1, Mathf.InverseLerp(rainAltitude.x, rainAltitude.y, height)));
            }
            float next = Mathf.MoveTowards(_rainStrength, _rainTarget, Time.unscaledDeltaTime * 2);
            if (next == _rainStrength) return;
            _rainStrength = next;
            Shader.SetGlobalFloat(RainStrength, next);
        }

        private void ApplyOceanLayer(float layer)
        {
            GetComponent<PlanetFreshWaterMesh>()?.ApplyLayer(layer);
            if (_oceanMaterial == null) return;
            // ★ 适配：观察海洋需在海床与生物之后混合；数据层仍用不透明水面保持图层可读。
            bool optical = layer < .5f;
            _oceanMaterial.renderQueue = optical ? (int)RenderQueue.Transparent - 20 : (int)RenderQueue.Geometry + 1;
            _oceanMaterial.SetFloat("_WaterDepthWrite", optical ? 0 : 1);
            _oceanMaterial.SetFloat("_WaterDstBlend", optical ? (int)BlendMode.OneMinusSrcAlpha : (int)BlendMode.Zero);
            _oceanMaterial.SetFloat("_Cull", optical ? (int)CullMode.Off : (int)CullMode.Back);
        }

        private void Release()
        {
            // 重建先停用旧壳，避免延迟销毁造成两层共面闪烁。
            foreach (var go in new[] { _ocean, _clouds, _atmosphere })
                if (go != null) { go.SetActive(false); Destroy(go); }
            foreach (var mesh in new[] { _oceanMesh, _cloudMesh, _atmosphereMesh })
                if (mesh != null) Destroy(mesh);
            foreach (var mat in new[] { _oceanMaterial, _cloudMaterial, _atmosphereMaterial })
                if (mat != null) Destroy(mat);
            if(_rainRenderer!=null){_rainRenderer.gameObject.SetActive(false);Destroy(_rainRenderer.gameObject);}
            if(_rainMesh!=null)Destroy(_rainMesh);
            if(_rainMaterial!=null)Destroy(_rainMaterial);
        }
        private void OnDestroy()
        {
            Shader.SetGlobalFloat(RainStrength, 0);
            Shader.SetGlobalVector(CameraFill,Vector4.zero);
            Release();
        }
    }
}