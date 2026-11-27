Shader "DarwinPark/PlanetScattering"
{
 Properties {
 _SurfaceRadius("Sea radius",Float)=340
 _OuterRadius("Atmosphere radius",Float)=375
 _Density("Optical density",Float)=.08
 _ScatterColor("Rayleigh color",Color)=(.2,.52,1,1)
 _EntitySkyDensity("Inside sky density",Float)=1
 _TwilightColor("Twilight color",Color)=(1,.3,.09,1)
 _NightColor("Night sky color",Color)=(.008,.015,.045,1)
 _TwilightWidth("Twilight elevation range",Float)=.16
 _NightScattering("Night scattering",Float)=.035
 _OrbitScaleHeight("Orbital rim scale height",Float)=5
 _StormCloudHeight("Storm cloud height above sea",Float)=19
 }
 SubShader {
 Tags {"RenderType"="Transparent" "Queue"="Transparent+10" "RenderPipeline"="UniversalPipeline"}
 // ★ 修复（防Bug回归）：背面代理覆盖整条视线，近距离进入气壳时仍可渲染；遮挡由真实深度截断。
 Blend One OneMinusSrcAlpha ZWrite Off Cull Front ZTest Always
 Pass {
 HLSLPROGRAM
 #pragma vertex vert
 #pragma target 3.5
 #pragma fragment frag
 #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
 #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
 #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
 #include "Terrain/PlanetDayNight.hlsl"
 #include "Terrain/PlanetSurfaceDetail.hlsl"
 #include "Terrain/WeatherDisasterRegions.hlsl"
 CBUFFER_START(UnityPerMaterial)
 float _SurfaceRadius,_OuterRadius,_Density,_EntitySkyDensity;float4 _ScatterColor;
 float4 _TwilightColor,_NightColor;
 float _TwilightWidth,_NightScattering,_OrbitScaleHeight,_StormCloudHeight;
 CBUFFER_END
 float _PlanetVisualRain;
 struct A{float4 p:POSITION;};struct V{float4 p:SV_POSITION;float3 local:TEXCOORD0;};
 V vert(A i){V o;o.p=TransformObjectToHClip(i.p.xyz);o.local=i.p.xyz;return o;}

 float SnowFlakes(float2 pixel,float airDistance)
 {
  float2 grid=pixel/GetScaledScreenParams().y*37;
  grid.x+=sin(grid.y*.4+_Time.y*.9)*.24;
  #if UNITY_UV_STARTS_AT_TOP
   grid.y-=_Time.y*3;
  #else
   grid.y+=_Time.y*3;
  #endif
  float2 cell=floor(grid);
  float seed=SurfaceHash(float3(cell,52));
  float2 offset=frac(grid)-(.22+.56*float2(seed,SurfaceHash(float3(cell,61))));
  return (1-smoothstep(.035,.13,length(offset)))*smoothstep(.12,.8,seed)*smoothstep(.05,2.2,airDistance);
 }

 half4 frag(V i):SV_Target{
  float3 origin=TransformWorldToObject(GetCameraPositionWS()),ray=normalize(i.local-origin);
  float b=dot(origin,ray),c=dot(origin,origin),h=b*b-c+_OuterRadius*_OuterRadius;
  if(h<=0)return 0;
  float start=max(0,-b-sqrt(h)),atmosphereEnd=-b+sqrt(h),end=atmosphereEnd;
  float ground=b*b-c+_SurfaceRadius*_SurfaceRadius;
  if(ground>0 && -b-sqrt(ground)>0)end=min(end,-b-sqrt(ground));
  float2 uv=GetNormalizedScreenSpaceUV(i.p);
  float depth=SampleSceneDepth(uv);
  #if !UNITY_REVERSED_Z
   depth=lerp(UNITY_NEAR_CLIP_VALUE,1,depth);
  #endif
  float3 scene=TransformWorldToObject(ComputeWorldSpacePosition(uv,depth,UNITY_MATRIX_I_VP));
  // ★ 修复（防Bug回归）：近景高地的海平面指数密度极低，天空看起来像无大气；仅对完整穿过气壳的天空射线增强。
  // 海平面的解析截断也不能被误当作天空，否则向下看海会放大散射。
  float sceneDistance=length(scene-origin);bool sky=sceneDistance>=atmosphereEnd;end=min(end,sceneDistance);
  int weather=-1;
  float coverage=0;
  [branch] if(_DisasterRegionCount>0&&_PlanetDayNight.w<.5)
  {
   // ★ 新增：地表像素独立判断灾害范围；水平看向天空时用镜头附近的区域。
   float3 location=sky?(ground>0&&-b-sqrt(ground)>0?origin+ray*(-b-sqrt(ground)):origin):scene;
   weather=RegionWeather(normalize(location),coverage);
  }
  bool raining=(_PlanetVisualRain>.002||weather>=0)&&_PlanetDayNight.w<.5;
  if(end<=start && !raining)return 0;
  float step=max(0,end-start)/8;
  float groundScale=max(.1,(_OuterRadius-_SurfaceRadius)*.18);
  float orbit=smoothstep(80,380,length(origin)-_SurfaceRadius);
  float scale=lerp(groundScale,min(groundScale,max(.1,_OrbitScaleHeight)),orbit);
  float optical=0;
  float3 scatter=0;
  float3 light=normalize(TransformWorldToObjectDir(GetMainLight().direction));
  float alignment=dot(ray,light);
  float rayleigh=.72+.40*alignment*alignment;
  float forwardGlow=pow(saturate(alignment),16);
  float seaRadiusSquared=_SurfaceRadius*_SurfaceRadius;
  float twilightWidth=max(.02,_TwilightWidth);
  float brightest=max(.01,max(_ScatterColor.r,max(_ScatterColor.g,_ScatterColor.b)));
  float3 rimTint=lerp(_ScatterColor.rgb/brightest,float3(1,1,1),.46)*sqrt(brightest);
  [unroll]for(int n=0;n<8;n++){
   float3 p=origin+ray*(start+(n+.5)*step);
   float radius=length(p);
   float altitude=max(0,radius-_SurfaceRadius);
   // ★ 适配：地表进入夜面时，高空仍可能受到日照。
   float horizon=-sqrt(saturate(1-seaRadiusSquared/max(1e-4,radius*radius)));
   float aboveHorizon=dot(p,light)/max(radius,.001)-horizon;
   float daylight=smoothstep(-.018,.032,aboveHorizon);
   float warm=(1-smoothstep(.009,twilightWidth*.55,aboveHorizon))*exp(-altitude/(scale*1.5));
   float3 blue=_ScatterColor.rgb*lerp(float3(1,1,1),float3(.76,1.24,1.07),saturate(altitude/(scale*1.6)));
   // ★ 适配：轨道上亮侧边缘呈浅青色，低空仍保留可配置的暖色晨昏。
   float rim=(1-smoothstep(.04,.48,abs(dot(ray,p)/radius)))*orbit;
   float3 coolRim=lerp(blue*rayleigh,rimTint,.65);
   float3 dayColor=lerp(blue*rayleigh,coolRim,rim);
   dayColor=lerp(dayColor,float3(.93,1.07,1.08),smoothstep(0,.34,warm)*(1-.54*orbit));
   dayColor=lerp(dayColor,_TwilightColor.rgb*1.25,smoothstep(.40,.92,warm)*(1-.70*orbit));
   dayColor+=forwardGlow*(1.15+warm)*float3(.91,1.03,1.06);
   float density=exp(-altitude/scale)*step/scale;
   float night=saturate(_NightScattering)*(1-daylight);
   optical+=density*(daylight+night);
   scatter+=density*(dayColor*daylight+_NightColor.rgb*night);
  }
  float alpha=saturate(1-exp(-optical*_Density*(sky?max(1,_EntitySkyDensity):1)));
  float3 atmosphere=scatter*(alpha/max(.0001,optical));
  // ★ 新增：风暴云以球壳高度取样，和雨雪范围共用球面坐标，在侧视和轨道视角也可看到。
  [branch] if(_PlanetDayNight.w<.5&&(_DisasterRegionCount>0||_PlanetVisualRain>.06))
  {
   float cloudRadius=min(_OuterRadius-.1,_SurfaceRadius+_StormCloudHeight);
   float cloudHit=b*b-c+cloudRadius*cloudRadius;
   if(cloudHit>0)
   {
    float root=sqrt(cloudHit);
    float cloudT=-b-root;
    if(cloudT<=0)cloudT=-b+root;
    if(cloudT>0&&cloudT<min(sceneDistance,ground>0&&-b-sqrt(ground)>0?-b-sqrt(ground):atmosphereEnd))
    {
     float3 cloudPoint=origin+cloudT*ray;
     float3 cloudDir=normalize(cloudPoint);
     float3 wind=cloudDir+float3(_Time.y*.0007,0,0);
     // ★ 修复：降水范围只定位云区。扭曲边界并用多尺度密度打散，让圆形选区形成不规则云团。
     float3 billow=float3(SurfaceNoise(wind*25+7),SurfaceNoise(wind*25+29),SurfaceNoise(wind*25+61))-.5;
     float cloudCoverage=0;
     int cloudWeather=RegionWeather(normalize(cloudDir+billow*.09),cloudCoverage,.09);
     float localRain=_PlanetVisualRain*(1-smoothstep(35,125,cloudT));
     cloudCoverage=cloudWeather>=0?max(localRain,cloudCoverage):localRain;
     if(cloudCoverage>.001)
     {
      float mass=SurfaceDetail(wind,32);
      float edge=SurfaceNoise(wind*88+17);
      float clusters=smoothstep(.38,.68,mass+.25*(edge-.5));
      float opacity=min(.88,clusters*cloudCoverage*1.35);
      float lightAmount=smoothstep(-.2,.65,dot(normalize(cloudPoint),light));
      float3 cloudColor=lerp(float3(.032,.045,.065),
          cloudWeather==1?float3(.66,.73,.81):lerp(float3(.13,.17,.23),float3(.44,.48,.53),mass),lightAmount);
      atmosphere=lerp(atmosphere,cloudColor,opacity);
      alpha=lerp(alpha,1,opacity);
     }
    }
   }
  }
  [branch] if(!raining) return half4(atmosphere,alpha);
  // ★ 修复：雨丝使用镜头到真实陆地的距离，独立于海平面及大气积分区间。
  float airDistance=min(sceneDistance,24);
  // ★ 新增：近地阵雨压低地表亮度，与蓝灰雨丝共用现有大气混合，不额外抓取屏幕颜色。
  float strength=weather>=0?max(_PlanetVisualRain,coverage):_PlanetVisualRain;
  float nearWeather=1-smoothstep(65,155,length(origin)-_SurfaceRadius);
  // ★ 修复：阴雨压暗主要由云层贡献，减少盖在整片地形上的灰色平面感。
  float storm=strength*smoothstep(0,16,airDistance)*.10*nearWeather;
  float3 weatherTint=weather==1?float3(.22,.31,.39):float3(.007,.028,.049);
  atmosphere=lerp(atmosphere,weatherTint,storm);
  alpha=lerp(alpha,1,storm);
  float rain=0;
  [branch] if(weather==1&&nearWeather>.01)
   rain=SnowFlakes(i.p.xy,airDistance)*strength*nearWeather;
  float rainLight=lerp(.64,1,smoothstep(-.18,.55,dot(normalize(origin),light)));
  float rainAlpha=rain*.72;
  float3 streakColor=float3(.93,.97,1);
  return half4(atmosphere*(1-rainAlpha)+streakColor*rainAlpha*rainLight,
   alpha*(1-rainAlpha)+rainAlpha);
 }
 ENDHLSL
 }
 }
}