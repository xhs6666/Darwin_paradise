Shader "DarwinPark/PlanetOcean"
{
 Properties {
  _ShallowColor("Shallow water", Color)=(.12,.62,.82,1)
  _DeepColor("Deep water", Color)=(.015,.13,.32,1)
  _LayerMode("Layer",Float)=0
  _OreMap("Ore",2D)="black"{}
  [Enum(UnityEngine.Rendering.CullMode)] _Cull("Cull",Float)=2
  _FreshWater("Fresh water surface",Float)=0
  [HideInInspector] _OceanOptics("Ocean optics",Float)=0
  [HideInInspector] _WaterDepthWrite("Depth write",Float)=1
  [HideInInspector] _WaterDstBlend("Destination blend",Float)=0
  _Visibility("Visibility distance",Float)=14
  _ShelfDepth("Shelf depth",Float)=3
  [HideInInspector] _SeaRadius("Sea radius",Float)=300
  _WaveStrength("Wave strength",Range(0,.25))=.065
  _RippleScale("Ripple texture scale",Float)=3
  _RippleDetail("Ripple texture detail",Range(0,1))=.65
  _OrbitColor("Open water from orbit",Color)=(.075,.39,.64,1)
  _SandColor("Submerged sand",Color)=(.60,.51,.34,1)
  _FoamColor("Shore foam",Color)=(.53,.79,.83,1)
  _ShoreWaveWidth("Shore wave depth",Float)=.62
  _RainRingSpacing("Rain ring spacing",Float)=1.9
 }
 SubShader {
 Tags {"RenderType"="Opaque" "Queue"="Geometry+1" "RenderPipeline"="UniversalPipeline"}
 Pass {
 Blend One [_WaterDstBlend]
 ZWrite [_WaterDepthWrite] Cull [_Cull]
 HLSLPROGRAM
 #pragma vertex vert
 #pragma fragment frag
 #pragma target 3.5
 #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
 #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
 #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
 #include "Terrain/PopulationRangeOverlay.hlsl"
 #include "Terrain/PlanetDayNight.hlsl"
 #include "Terrain/PlanetSurfaceDetail.hlsl"
 #include "Terrain/WeatherDisasterRegions.hlsl"
 struct A {float4 positionOS:POSITION; float3 normalOS:NORMAL; float4 color:COLOR; float3 current:TEXCOORD1;};
 struct V {float4 positionCS:SV_POSITION; float3 positionOS:TEXCOORD0; float3 normalWS:TEXCOORD1; float2 waterBed:TEXCOORD2; float3 positionWS:TEXCOORD3; float3 current:TEXCOORD4;};
 CBUFFER_START(UnityPerMaterial)
 float4 _ShallowColor,_DeepColor; float _LayerMode,_FreshWater;
 float _OceanOptics,_Visibility,_ShelfDepth,_WaveStrength,_SeaRadius,_RippleScale,_RippleDetail;
 float4 _OrbitColor,_SandColor,_FoamColor;
 float _ShoreWaveWidth,_RainRingSpacing;
 CBUFFER_END
 float _PlanetVisualRain;
 TEXTURE2D(_OreMap); SAMPLER(sampler_OreMap);
 V vert(A i) { V o; o.positionWS=TransformObjectToWorld(i.positionOS.xyz); o.positionCS=TransformWorldToHClip(o.positionWS); o.positionOS=i.positionOS.xyz; o.normalWS=TransformObjectToWorldNormal(i.normalOS);o.waterBed=i.color.rg;o.current=i.current;return o; }

 float3 CurrentRipples(float3 p,float3 flow)
 {
  float3 crossFlow = cross(normalize(p),flow);
  float bend=sin(dot(p,float3(.82,-.32,.91)));
  float swell=sin(dot(p,float3(-.41,.89,.47))+bend);
  float3 q=p+crossFlow*(.29*bend)+flow*(.14*swell);
  float curl=sin(dot(p,float3(.91,2.91,-2.20)));
  float wave=sin(dot(q,float3(5.91,1.87,-4.45))+curl*1.4);
  float crossWave=sin(dot(q,float3(-2.27,5.09,3.37))-curl);
  float highlight=1-smoothstep(.05,.47,abs(wave+.36*crossWave));
  highlight*=smoothstep(-.6,.75,curl*crossWave+swell*.42);
  return float3(wave*crossWave,curl,highlight);
 }

 float3 FreshRipples(V i,float footprint)
 {
   // ★ 适配：交叉淡入淡出，让沿流向的波纹循环时保持连续。
  float visibility=1-smoothstep(.14,.54,footprint);
  if(visibility<=0)return 0;
  float phase=frac(_Time.y*.28);
  float other=frac(phase+.5);
  float3 a=CurrentRipples(i.positionOS-i.current*(phase*3.57),i.current);
  float3 b=CurrentRipples(i.positionOS-i.current*(other*3.57),i.current);
  return lerp(a,b,abs(2*phase-1))*visibility;
 }

 // ★ 新增：在三维网格中取一个落点，投到水面切平面。雨圈随星球旋转，不跟随相机滑动。
 float RainRings(float3 position,float footprint,float rain)
 {
  float spacing=max(.1,_RainRingSpacing);
  float visibility=1-smoothstep(.025,.11,footprint/spacing);
  [branch] if(rain<=.002 || visibility<=0) return 0;
  float3 grid=position/spacing;
  float3 cell=floor(grid);
  float seed=SurfaceHash(cell);
  float3 center=.23+.54*float3(seed,SurfaceHash(cell+11.7),SurfaceHash(cell+39.1));
  float3 offset=frac(grid)-center;
  float3 radial=normalize(position);
  float height=dot(offset,radial);
  float radius=length(offset-height*radial);
  float phase=frac(_Time.y*lerp(.66,1.17,seed)+seed*8.31);
  float edge=abs(radius-lerp(.02,.16,phase));
  float band=1-smoothstep(.005,.015+footprint/spacing*.35,edge);
  float slice=1-smoothstep(.07,.21,abs(height));
  float3 cubeEdge=min(frac(grid),1-frac(grid));
  float cellFade=smoothstep(0,.10,min(cubeEdge.x,min(cubeEdge.y,cubeEdge.z)));
  return band*slice*cellFade*(1-phase)*visibility*rain;
 }

 // ★ 修复（防Bug回归）：河湖和海面共享程序化三维纹理及动画，不为每段河流新增更新脚本或贴图接缝。
 float3 WaterNormal(V i,float3 radial,float footprint)
 {
  // ★ 适配：远景不计算已淡出的波纹，三种水面细节共用像素覆盖范围。
  [branch] if(footprint>=2)return radial;
  // ★ 新增：局部三维波纹随星球旋转，无贴图接缝，且不会移动物理水位。
  float time = _Time.y;
  float3 p = i.positionOS;
  float3 wave = float3(sin(dot(p,float3(.63,.28,.17))+time*1.6),
                      sin(dot(p,float3(.18,.47,.59))-time*1.2),
                      sin(dot(p,float3(.38,-.29,.53))+time*.8));
  // ★ 新增：细波纹叠加慢波，导数过滤分别限制细节频率，避免只有大片平滑高光而看不见纹理。
  float detailStrength=_RippleDetail*(1-smoothstep(.2,.8,footprint*_RippleScale));
  [branch] if(detailStrength>0)
  {
   float3 q=p*_RippleScale;
   float3 detail=float3(sin(dot(q,float3(.81,.31,.22))+time*2.8),sin(dot(q,float3(.24,.73,.46))-time*2.1),sin(dot(q,float3(.39,-.42,.67))+time*2.4));
   wave+=detail*detailStrength;
  }
  wave = TransformObjectToWorldDir(wave,false);
  // ★ 新增：远处波纹逐渐收敛，避免全球视角出现高频闪烁。
  float waveStrength = _WaveStrength * (1-smoothstep(.4,2,footprint));
  float3 normal = normalize(radial + waveStrength*(wave-radial*dot(radial,wave)));
  return normal;
 }
 half4 FreshWaterSurface(V i)
 {
  float3 radial=normalize(i.normalWS),sun=GetMainLight().direction;
  float footprint=max(length(ddx(i.positionOS)),length(ddy(i.positionOS)));
  float3 normal=WaterNormal(i,radial,footprint),view=GetWorldSpaceNormalizeViewDir(i.positionWS);
  float night=PlanetNightFactor(i.positionOS,sun),light=saturate(dot(radial,sun));
  float shelf=smoothstep(0,max(.01,_ShelfDepth),i.waterBed.x);
  float3 water=lerp(_ShallowColor.rgb,_DeepColor.rgb,shelf);
  // ★ 新增：波纹明暗形成连续流动纹理，远处由导数滤波收敛，物理水位和河岸保持静止。
  float ripple=dot(normal-radial,sun);
  float fresnel=pow(1-saturate(abs(dot(normal,view))),5);
  float glint=pow(saturate(dot(normal,SafeNormalize(sun+view))),80)*light;
  float3 color=(water*lerp(.55,1.12,light)*(1+ripple*2)+float3(.16,.32,.4)*fresnel*.3+glint*.12)*night;
  return half4(ApplyPopulationRange(color,i.positionOS),1);
 }

 float3 WaterDepthColor(float depth,float orbit)
 {
  float shelf=smoothstep(0,max(.01,_ShelfDepth)*lerp(1,1.8,orbit),depth);
  float bathymetry=lerp(1.17,.73,smoothstep(4,34,depth));
  float3 deep=lerp(_DeepColor.rgb,_OrbitColor.rgb*bathymetry,orbit);
  return lerp(_ShallowColor.rgb,deep,shelf);
 }

 half4 OceanSurface(V i, bool frontFace, bool freshWater)
 {
  // ★ 新增：从海底高度取得海岸带，从场景深度取得海面到海床或生物的实际视线距离。
  float3 radial = normalize(i.normalWS);
  if(freshWater)radial=normalize(lerp(TransformObjectToWorldDir(normalize(i.positionOS)),radial,.4));
  Light mainLight=GetMainLight();
  float3 sun=mainLight.direction;
  float3 view = GetWorldSpaceNormalizeViewDir(i.positionWS);
  float3 cameraOS = TransformWorldToObject(GetCameraPositionWS());
  bool underwater = freshWater ? !frontFace : dot(cameraOS,cameraOS) < _SeaRadius*_SeaRadius;
  if(!freshWater) clip(frontFace == underwater ? -1 : 1);
  float2 screenUV = GetNormalizedScreenSpaceUV(i.positionCS);
  float rawDepth = SampleSceneDepth(screenUV);
  #if !UNITY_REVERSED_Z
  rawDepth = lerp(UNITY_NEAR_CLIP_VALUE,1,rawDepth);
  #endif
  float3 behind = ComputeWorldSpacePosition(screenUV,rawDepth,UNITY_MATRIX_I_VP);
  float path = distance(behind,i.positionWS);
  if (underwater) path = distance(GetCameraPositionWS(),i.positionWS);
  // ★ 适配：淡水岸边的光学深度受真实床深限制，天空与深远背景不会把浅河画成实心。
  else if(freshWater) path = min(path,i.waterBed.x/max(.12,abs(dot(radial,view))));
  float opacity = 1-exp2(-2.3 * path / max(.01,_Visibility));

  float viewDistance=distance(GetCameraPositionWS(),i.positionWS);
  float farWater=smoothstep(70,210,viewDistance);
  float footprint=max(length(ddx(i.positionOS)),length(ddy(i.positionOS)));
  float3 normal=WaterNormal(i,radial,footprint);
  if(!freshWater&&!underwater)
  {
   // ★ 修复：远景浅滩保留水色和真实海岸轮廓，海床只在近景透出。
   opacity=max(opacity,.96*farWater);
   normal=normalize(lerp(normal,radial,.9*farWater));
  }
  float3 currentRipples=0;
  if(freshWater)
  {
   currentRipples=FreshRipples(i,footprint)*saturate(length(i.current)*2);
   float3 stream=TransformObjectToWorldDir(i.current,false);
   normal=normalize(normal+.10*(stream*currentRipples.y+cross(radial,stream)*currentRipples.x));
  }
  float rippleLight = dot(normal-radial,sun);
  normal *= underwater ? -1 : 1;
  float fresnel = .025 + .8 * pow(1-saturate(dot(normal,view)),5);
  float light = saturate(dot(radial,sun));
  float night = PlanetSurfaceNightFactor(i.positionOS,sun,i.positionWS);
  float bedDepth=max(0,i.waterBed.x);
  float orbit=freshWater?0:smoothstep(115,420,viewDistance);
  float3 baseWater=WaterDepthColor(bedDepth,orbit);
  if(!freshWater)baseWater=lerp(baseWater,_SandColor.rgb,(1-smoothstep(.025,.36,bedDepth))*(1-farWater));
  float directLight=dot(mainLight.color,float3(.2126,.7152,.0722))/3;
  float shade=.55+.57*light*directLight;
  float3 water=baseWater*shade*night;
  float3 p=i.positionOS;
  float pools=sin(dot(p,float3(.126,-.083,.153))+sin(dot(p,float3(.21,.19,-.14))+_Time.y*.16));
  water*=1+pools*.21*(1-orbit);
  water*=lerp(float3(1,1,1),float3(.48,.65,1.07),_PlanetVisualRain*(1-orbit));
  if(freshWater) water*=1+.16*currentRipples.x+.08*currentRipples.y;
  float3 reflection=lerp(water,float3(.13,.31,.46)*night,.37)*(1+rippleLight*.8);
  float3 halfDir = SafeNormalize(sun+view);
  float glint = underwater ? 0 : .21*pow(saturate(dot(normal,halfDir)),100)*light*night*directLight;
  float alpha = saturate(opacity+(1-opacity)*fresnel);
  float3 surface=lerp(water,reflection,fresnel);
  float3 rainTint=0;
  float shoreline=freshWater?smoothstep(0,.20,i.waterBed.y):1;
  if(freshWater)
  {
   // ★ 修复：河道随远景保留最低可见度，避免气候图中连续的水系在普通地图里被河床吞没。
   alpha=max(alpha,farWater*.66*smoothstep(.008,.15,bedDepth));
  }
  if(!underwater)
  {
   // ★ 新增：水深等值线限制岸浪宽度，三维噪声打断白边；远景保留连续的青色大陆架。
   float width=max(.01,_ShoreWaveWidth)*(freshWater?.65:1);
   float nearShore=(1-orbit)*(1-smoothstep(.22,.85,footprint));
   float foam=0;
   [branch] if(nearShore>.002 && bedDepth>0 && bedDepth<width*1.5)
   {
    float breakup=SurfaceNoise(p*1.17);
    float rolling=sin(_Time.y*1.7+dot(p,float3(.13,.31,.22)));
    float distanceToWave=abs(bedDepth/width-(.53+.15*rolling+.28*(breakup-.5)));
    foam=(1-smoothstep(.085,.29,distanceToWave))*smoothstep(.27,.72,breakup)*nearShore;
   }
   float rain=_PlanetVisualRain;
   [branch] if(_DisasterRegionCount>0&&farWater<1)
   {
    float coverage;
    int eventWeather=RegionWeather(normalize(p),coverage);
    if(eventWeather>=0)rain=lerp(rain,eventWeather==0?1:0,coverage);
   }
   float rings=_PlanetDayNight.w<.5?RainRings(p,footprint,rain):0;
   float sprayLight=lerp(.046,1,night)*shade;
   surface=lerp(surface,_FoamColor.rgb*sprayLight,foam*.78);
   alpha=saturate(alpha+foam*.58);
   rainTint=_FoamColor.rgb*rings*lerp(.10,.53,night)*shade;
  }
  alpha*=shoreline;
  return half4(ApplyPopulationRange(surface,i.positionOS)*alpha+(glint+rainTint)*shoreline,alpha);
 }

 half4 frag(V i, FRONT_FACE_TYPE face : FRONT_FACE_SEMANTIC):SV_Target {
  if(_OceanOptics>.5 && _LayerMode<.5) return OceanSurface(i,IS_FRONT_VFACE(face,true,false),_FreshWater>.5);
  // ★ 适配：淡水在数据图层保留旧的纯色标记，不随夜面变暗，也不采样海洋数据贴图。
  if(_FreshWater>.5&&_PlanetDayNight.w>.5)return half4(_ShallowColor.rgb,1);
  if(_FreshWater>.5) return FreshWaterSurface(i);
  float3 d=normalize(i.positionOS);
  float2 uv=float2(atan2(d.x,d.z)/6.2831853+.5,asin(clamp(d.y,-1,1))/3.14159265+.5);
  float3 color=lerp(_ShallowColor.rgb,_DeepColor.rgb,smoothstep(0,_OceanOptics>.5?_ShelfDepth:1,i.waterBed.x));
  if(_LayerMode>3.5)return half4(lerp(float3(.10,.19,.23),float3(.025,.080,.13),smoothstep(0,18,i.waterBed.x)),1);
  if(_LayerMode>2.5) return half4(lerp(float3(.02,.02,.02),float3(1,.85,0),SAMPLE_TEXTURE2D(_OreMap,sampler_OreMap,uv).r),1);
  // ★ 修复：气候模式也按真实海面网格着色，气候栅格不再把陆色色块盖在海上。
  if(_LayerMode>1.5)color=WaterDepthColor(max(0,i.waterBed.x),smoothstep(115,420,distance(GetCameraPositionWS(),i.positionWS)));
  float3 sun=GetMainLight().direction;float light=saturate(dot(normalize(i.normalWS),sun));
  // ★ 修复（防Bug回归）：普通观察显示真实夜半球，数据图层维持原亮度，避免读图困难。
  float night=_LayerMode<.5?PlanetNightFactor(i.positionOS,sun):1;
  // ★ 适配：范围跨海岸时水面也显示同一合并区域，避免被海面盖掉形成缺口。
  return half4(ApplyPopulationRange(color*lerp(.55,1.12,light)*night,i.positionOS),1);
 }
 ENDHLSL
 }
  // ★ 修复（防Bug回归）：天气积分需要地形/海面的真实深度，深度预通道也必须绘制这些不透明表面。
 UsePass "Universal Render Pipeline/Lit/DepthOnly"
 UsePass "Universal Render Pipeline/Lit/DepthNormals"
}
}
