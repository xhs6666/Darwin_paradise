Shader "DarwinPark/URP_PlanetSurface"
{
    Properties
    {
        // ★ 新增：图三风格地形配色与高度阈值独立配置，气候图层仍使用真实气候数据。
        _DetailScale ("Surface detail scale", Float) = 85
        _DetailStrength ("Surface detail strength", Range(0,1)) = 0.35
        _NearDetailDensity ("Near detail per metre", Float) = 4
        _NearDetailStrength ("Near detail contrast", Range(0,1)) = 0.45
        _NearDetailFade ("Near detail fade metres", Vector) = (20,100,0,0)
        _LowlandColor ("Lowland", Color) = (0.29, 0.51, 0.31, 1)
        _HillColor ("Foothills", Color) = (0.62, 0.62, 0.42, 1)
        _RockColor ("Mountain rock", Color) = (0.48, 0.42, 0.34, 1)
        _PeakColor ("Peak", Color) = (0.90, 0.93, 0.94, 1)
        _BeachColor ("Coastal sand", Color) = (0.75, 0.69, 0.49, 1)
        _ElevationBands ("Elevation bands", Vector) = (0.08, 0.23, 0.36, 0.62)
        _SeaLevel ("Sea Level", Float) = 0.45
        _PlanetRadius ("Planet Radius", Float) = 300.0
        _HeightScale ("Height Scale", Float) = 90.0
        _MaxHeight ("Max Normalized Height", Float) = 1.0
        _LayerMode ("Layer Mode", Float) = 0 
        _OreMap ("Ore Map", 2D) = "black" {} 
        _ClimateMap ("Climate Map", 2D) = "gray" {} 
        [HideInInspector] _BiomeColorMap ("Continuous biome tint", 2D) = "gray" {}
        _ClimateReady ("Climate Ready", Float) = 0
        [HideInInspector] _KoppenActive ("Koppen display", Float) = 0
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" "RenderPipeline"="UniversalPipeline" }
        LOD 100
        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode"="UniversalForward" }
            Cull Off 
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.5
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            #include "Terrain/PlanetSurfaceDetail.hlsl"
            #include "Terrain/PlanetNearSurfaceDetail.hlsl"
            #include "Terrain/PopulationRangeOverlay.hlsl"
            #include "Terrain/PlanetDayNight.hlsl"
            #include "Terrain/WeatherDisasterRegions.hlsl"

            struct Attributes { float4 positionOS : POSITION; float3 normalOS : NORMAL; half4 color : COLOR; };
            struct Varyings { float4 positionCS : SV_POSITION; float3 normalWS : TEXCOORD0; float3 viewDirWS : TEXCOORD1; float3 positionWS : TEXCOORD2; float3 positionOS : TEXCOORD3; float2 surface : TEXCOORD4; };

            CBUFFER_START(UnityPerMaterial)
                float4 _LowlandColor, _HillColor, _RockColor, _PeakColor, _ElevationBands;
                float4 _BeachColor;
                float _DetailScale, _DetailStrength;
                float _NearDetailDensity, _NearDetailStrength;
                float4 _NearDetailFade;
                float _SeaLevel; 
                float _PlanetRadius;
                float _HeightScale;
                float _MaxHeight;
                float _LayerMode;
                float _ClimateReady;
                float _KoppenActive;
                float _LakeBedReady;
            CBUFFER_END

            TEXTURE2D(_OreMap); SAMPLER(sampler_OreMap);
            TEXTURE2D(_ClimateMap); SAMPLER(sampler_ClimateMap);
            TEXTURE2D(_BiomeColorMap); SAMPLER(sampler_BiomeColorMap);
            float _PlanetVisualRain;

            Varyings vert(Attributes input)
            {
                Varyings output;
                VertexPositionInputs vertexInput = GetVertexPositionInputs(input.positionOS.xyz);
                VertexNormalInputs normalInput = GetVertexNormalInputs(input.normalOS);
                output.positionCS = vertexInput.positionCS;
                output.normalWS = normalInput.normalWS;
                output.viewDirWS = GetCameraPositionWS() - vertexInput.positionWS;
                output.positionWS = vertexInput.positionWS;
                // ★ 修复：UV 不能在顶点里算完再插值。等距柱状投影在 x=0,z<0
                // 的经线处 u 从 ~1 跳回 ~0，跨接缝的三角形会把整张气候图
                // 横向压缩进一条窄带，形成一条笔直的“断层”。改为把物体空间
                // 坐标传到片元，在片元里逐像素求 UV。
                output.positionOS = input.positionOS.xyz;
                output.surface=float2(input.color.r*_LakeBedReady,length(input.positionOS.xyz));
                return output;
            }

            float2 SphereUVFromDirection(float3 dir)
            {
                dir = normalize(dir);
                float u = atan2(dir.x, dir.z) / (2.0 * 3.14159265) + 0.5;
                float v = asin(clamp(dir.y, -1.0, 1.0)) / 3.14159265 + 0.5;
                return float2(u, v);
            }

            float3 LandClimateColor(float2 uv,float2 uvDx,float2 uvDy,float3 fallback)
            {
                float4 biome=SAMPLE_TEXTURE2D_GRAD(_BiomeColorMap,sampler_BiomeColorMap,uv,uvDx,uvDy);
                // ★ 修复：过滤后剔除无陆地色的权重，防止海岸取样出现蓝斑或黑边。
                return biome.a>.005?saturate(biome.rgb/biome.a):fallback;
            }

            half4 frag(Varyings input) : SV_Target
            {
                float3 normalWS = normalize(input.normalWS);
                float3 viewDirWS = normalize(input.viewDirWS);
                if (dot(normalWS, viewDirWS) < 0.0) normalWS = -normalWS;

                float2 sphereUV = SphereUVFromDirection(input.positionOS);
                float2 uvDx=ddx(sphereUV),uvDy=ddy(sphereUV);
                uvDx.x-=round(uvDx.x);
                uvDy.x-=round(uvDy.x);

                // ★ 核心修复：使用动态传入的半径和高度倍数
                // ★ 修复（防Bug回归）：高度与地形生成共用本地空间，星球移动不应把整片陆地变成高山雪地。
                // ★ 修复：地形和海面三角形共用顶点方向。片元位置的弦长会把贴着海平面的河床误判为海底，沿河显露一串沙色圆斑。
                float distanceToCenter = input.surface.y;
                float heightRatio = (distanceToCenter - _PlanetRadius) / _HeightScale; 
                
                float seaLevel = _SeaLevel;
                float3 surfaceColor = float3(0,0,0);
                bool isMapLayer = false; 

                if (_LayerMode < 0.5) // === 0: 默认地形 ===
                {
                    if (heightRatio < seaLevel) {
                        // ★ 适配：薄水层下透出沙色，岸外逐渐过渡到有起伏的蓝色海床。
                        float depth = max(0, (seaLevel - heightRatio) * _HeightScale);
                        float3 seabed = lerp(float3(.018,.12,.20),float3(.006,.026,.069),smoothstep(2,28,depth));
                        surfaceColor = lerp(_BeachColor.rgb,seabed,smoothstep(.045,.88,depth));
                    } else {
                        // ★ 修复（防Bug回归）：默认地形应呈现山系/低地层次，不能用气候纹理把所有山地刷成同一绿色。
                        float landH = saturate((heightRatio - seaLevel) / max(0.01, _MaxHeight - seaLevel));
                        // ★ 适配：连续三维微地貌为平原、山脊增加地表层次；只修饰颜色，不改变真实气候与碰撞。
                        float detail = SurfaceDetail(normalize(input.positionOS), _DetailScale);
                        float reliefH = saturate(landH + (detail - .5) * _DetailStrength * .22);
                        surfaceColor = lerp(_LowlandColor.rgb, _HillColor.rgb,
                            smoothstep(_ElevationBands.x, _ElevationBands.y, reliefH));
                        surfaceColor = lerp(surfaceColor, _RockColor.rgb,
                            smoothstep(_ElevationBands.y, _ElevationBands.z, reliefH));
                        surfaceColor = lerp(surfaceColor, _PeakColor.rgb,
                            smoothstep(_ElevationBands.z, _ElevationBands.w, reliefH));
                        // ★ 修复：实景和气候图共用气候底色，山体层次由岩雪气候与地形明暗表达。
                        if(_ClimateReady>.5)
                            surfaceColor=LandClimateColor(sphereUV,uvDx,uvDy,surfaceColor);
                        surfaceColor *= lerp(1.0 - _DetailStrength, 1.0 + _DetailStrength * .25, detail);
                    }
                }
                else if (_LayerMode < 1.5) // === 1: 高程图 ===
                {
                    isMapLayer = true;
                    if (heightRatio < seaLevel) {
                        surfaceColor = lerp(float3(0.0, 0.0, 0.4), float3(0.1, 0.4, 0.8), heightRatio / seaLevel);
                    } else {
                        float t = saturate((heightRatio - seaLevel) / max(0.01, _MaxHeight - seaLevel));
                        // ★ 修复：旧版用 if/else 分四段硬切颜色，高程图会出现明显的等高线色带。
                        // 改成连续 lerp，山体起伏才能平滑显示。
                        float3 low = float3(0.2, 0.8, 0.2);      // 平原绿
                        float3 mid = float3(0.8, 0.8, 0.2);      // 丘陵黄
                        float3 high = float3(0.8, 0.4, 0.1);     // 高山橙
                        float3 peak = float3(1.0, 1.0, 1.0);     // 峰顶白
                        surfaceColor = lerp(low, mid, smoothstep(0.08, 0.30, t));
                        surfaceColor = lerp(surfaceColor, high, smoothstep(0.30, 0.62, t));
                        surfaceColor = lerp(surfaceColor, peak, smoothstep(0.68, 0.92, t));
                    }
                }
                else if (_LayerMode < 2.5) // === 2: 真实气候图 ===
                {
                    isMapLayer = true;
                    if (_ClimateReady > 0.5) {
                        // ★ 修复：气候图已经在 CPU 端平滑混合为连续颜色，海洋区域直接输出海蓝色，避免海岸与海洋发灰。
                        if (heightRatio < seaLevel && _KoppenActive < 0.5)
                            surfaceColor = float3(0.08, 0.28, 0.48);
                        else
                            surfaceColor = _KoppenActive>.5
                                ? SAMPLE_TEXTURE2D(_ClimateMap,sampler_ClimateMap,sphereUV).rgb
                                : LandClimateColor(sphereUV,uvDx,uvDy,_LowlandColor.rgb);
                    } else {
                        // 气候图尚未生成时的程序化兜底：连续色带，绝不能输出全白。
                        float latAbs = abs(normalize(input.positionOS).y);
                        // ★ 修复（防Bug回归）：浮点归一化的微小越界会让分数次pow收到负底数，发布版Shader编译也会告警。
                        float temp = lerp(32.0, -35.0, pow(saturate(1.0 - latAbs), 1.2));
                        temp -= saturate((heightRatio - seaLevel) / max(0.01, _MaxHeight - seaLevel)) * 25.0;
                        float hum = lerp(80.0, 40.0, latAbs);
                        float cold = 1.0 - smoothstep(-8.0, 6.0, temp);
                        float wet = smoothstep(30.0, 75.0, hum);
                        surfaceColor = lerp(float3(0.42, 0.58, 0.32), float3(0.18, 0.42, 0.22), wet);
                        surfaceColor = lerp(surfaceColor, float3(0.80, 0.71, 0.48), (1.0 - wet) * smoothstep(10.0, 28.0, temp));
                        surfaceColor = lerp(surfaceColor, float3(0.92, 0.94, 0.98), cold);
                    }
                }
                else if(_LayerMode<3.5) // === 3: 矿石图 ===
                {
                    isMapLayer = true;
                    float oreAmount = SAMPLE_TEXTURE2D(_OreMap, sampler_OreMap, sphereUV).r;
                    // 确保底色纯黑，矿石纯黄
                    surfaceColor = lerp(float3(0.02, 0.02, 0.02), float3(1.0, 0.85, 0.0), oreAmount);
                }
                else
                {
                    // ★ 新增：环流箭头使用低饱和地形底图，真实岸线由原网格提供。
                    isMapLayer=true;
                    float elevation=smoothstep(seaLevel,_MaxHeight,heightRatio);
                    surfaceColor=lerp(float3(.13,.16,.17),float3(.32,.35,.33),elevation);
                }

                // ★ 适配：近看时叠加米级地表纹理；矿量等数据图层不添加颜色噪声。
                if (_LayerMode < .5 && heightRatio >= seaLevel)
                    surfaceColor = ApplyNearSurfaceDetail(surfaceColor,input.positionOS,length(input.viewDirWS),
                        _NearDetailDensity,_NearDetailStrength,_NearDetailFade.xy);
                if (_LayerMode < .5 && input.surface.x > .001)
                {
                    float sediment = SurfaceDetail(normalize(input.positionOS), _DetailScale * 2.5);
                    float3 bed = lerp(float3(.39,.30,.18),float3(.062,.18,.17),smoothstep(.12,.7,input.surface.x));
                    surfaceColor = lerp(surfaceColor,bed * lerp(.78,1.14,sediment),smoothstep(.01,.23,input.surface.x));
                }
                Light mainLight = GetMainLight();
                float ndl = saturate(dot(normalWS, mainLight.direction));
                [branch] if(!isMapLayer&&heightRatio>=seaLevel&&(_DisasterRegionCount>0||_PlanetVisualRain>.06))
                {
                    // ★ 新增：平坦地表出现积水高光，降雪在地表形成不均匀覆盖。无需额外网格或碰撞修改。
                    float coverage=0;
                    int eventWeather=-1;
                    float3 radial=normalize(input.positionOS);
                    if(_DisasterRegionCount>0)eventWeather=RegionWeather(radial,coverage);
                    float wet=eventWeather==0?max(_PlanetVisualRain,coverage):_PlanetVisualRain;
                    float strength=eventWeather==1?coverage:wet;
                    if(strength>.06)
                    {
                        float3 up=TransformObjectToWorldDir(radial);
                        float flat=saturate(dot(up,normalWS));
                        float grain=SurfaceNoise(input.positionOS*.65);
                        if(eventWeather==1)
                        {
                            float snow=smoothstep(.2,.7,grain)*smoothstep(.62,.93,flat)*strength;
                            surfaceColor=lerp(surfaceColor,float3(.84,.91,.96),snow*.89);
                        }
                        else
                        {
                            float puddle=smoothstep(.49,.68,grain)*smoothstep(.94,.996,flat)*strength;
                            float reflectSky=pow(1-saturate(dot(up,viewDirWS)),2);
                            float glint=pow(saturate(dot(up,SafeNormalize(viewDirWS+mainLight.direction))),30)*ndl;
                            surfaceColor=lerp(surfaceColor,surfaceColor*.38+float3(.09,.17,.24)*(.35+reflectSky)+glint*.2,puddle*.83);
                        }
                    }
                }
                
                if (isMapLayer) {
                    // ★ 修复：数据图层也叠加轻微山体阴影，山脉/盆地不会因“无光照”而看起来是平的。
                    float mapShade = 0.78 + 0.22 * ndl;
                    return half4(surfaceColor * mapShade, 1.0);
                }

                // 将光照的乘算系数从 1.5 降到 1.0，防止过曝
                // ★ 修复（防Bug回归）：URP 光方向指向光源，旧符号反转把受光面变成黑坑。
                // 地图风格保留可读的环境照明，同时让山脊坡度清楚可辨。
                float3 litColor = surfaceColor * (0.60 + mainLight.color * ndl * 0.55);
                // ★ 修复（防Bug回归）：固定0.60底光曾掩盖夜半球；地形坡度照明后再按球面太阳高度衰减。
                litColor *= PlanetSurfaceNightFactor(input.positionOS,mainLight.direction,input.positionWS);
                // ★ 适配：范围只在原地表最终颜色上透明混合，无额外球壳网格和共面闪烁。
                return half4(ApplyPopulationRange(litColor,input.positionOS), 1.0);
            }
            ENDHLSL
        }
     // ★ 修复（防Bug回归）：天气积分需要地形/海面的真实深度，深度预通道也必须绘制这些不透明表面。
 UsePass "Universal Render Pipeline/Lit/DepthOnly"
 UsePass "Universal Render Pipeline/Lit/DepthNormals"
}
}