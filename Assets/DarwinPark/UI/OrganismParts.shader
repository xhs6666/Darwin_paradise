Shader "DarwinPark/OrganismParts"
{
 Properties
 {
  _BaseColor("Status tint",Color)=(1,1,1,1)
  _BodyColor("Far body color",Color)=(.6,.7,.5,1)
  _FarBody("Simplified body",Float)=0
  _OrganDynamicScale("Organ dynamic scale",Vector)=(0.5,0,1,1)
  _FlatShading("Flat Shading",Range(0,1))=0.88
  _RimColor("Warm Rim Color",Color)=(1.0,0.93,0.74,1)
  _RimStrength("Rim Strength",Range(0,1))=0.34
  _WindStrength("Wind Sway",Range(0,0.2))=0.032
 }
 SubShader
 {
  Tags{"RenderType"="Opaque" "RenderPipeline"="UniversalPipeline"}
  Pass
  {
   Name "ForwardLit"
   Tags{"LightMode"="UniversalForward"}
   ZWrite On Cull Back
   HLSLPROGRAM
   #pragma vertex vert
   #pragma fragment frag
   #pragma multi_compile_instancing
   #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
   #pragma multi_compile_fragment _ _SHADOWS_SOFT
   #pragma multi_compile_fog
   #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
   #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

   // ★ 升级（画面表现对齐）：零额外顶点 Flat Shading + 半球天空/草地环境光 + 暖金轮廓 Rim Light + 眼睛高光 + GPU 顶点微风摇曳，
   // 完整保留 GPU Instancing 合批与 _OrganDynamicScale / _BaseColor 受击闪白兼容。
   CBUFFER_START(UnityPerMaterial)
   float _FlatShading;
   float4 _RimColor;
   float _RimStrength;
   float _WindStrength;
   CBUFFER_END

   struct A
   {
    float4 positionOS:POSITION;
    float3 normalOS:NORMAL;
    float4 color:COLOR;
    float2 uv2:TEXCOORD1;
    UNITY_VERTEX_INPUT_INSTANCE_ID
   };

   struct V
   {
    float4 p:SV_POSITION;
    float3 normal:TEXCOORD0;
    float3 posWS:TEXCOORD1;
    float fogFactor:TEXCOORD2;
    float4 color:COLOR;
    UNITY_VERTEX_INPUT_INSTANCE_ID
   };

   UNITY_INSTANCING_BUFFER_START(BodyProps)
   UNITY_DEFINE_INSTANCED_PROP(float4,_BaseColor)
   UNITY_DEFINE_INSTANCED_PROP(float4,_BodyColor)
   UNITY_DEFINE_INSTANCED_PROP(float,_FarBody)
   UNITY_DEFINE_INSTANCED_PROP(float4,_OrganDynamicScale)
   UNITY_INSTANCING_BUFFER_END(BodyProps)

   V vert(A i)
   {
    V o;
    UNITY_SETUP_INSTANCE_ID(i);
    UNITY_TRANSFER_INSTANCE_ID(i,o);
    float3 pos=i.positionOS.xyz;
    float farFlag=UNITY_ACCESS_INSTANCED_PROP(BodyProps,_FarBody);
    if(farFlag<0.5 && i.uv2.x>0.5)
    {
     float4 dyn=UNITY_ACCESS_INSTANCED_PROP(BodyProps,_OrganDynamicScale);
     float tag=i.uv2.x;
     float inflate=0.0;
     if(tag<1.5)inflate=(dyn.x-0.45)*0.18;       // 1=储囊：空瘪->饱满鼓胀
     else if(tag<2.5)inflate=dyn.y*0.16;         // 2=孕囊：孕期膨大
     else if(tag<3.5)inflate=(dyn.z-0.65)*0.07;  // 3=叶冠：被采萎蔫->再生舒展
     else inflate=(dyn.w-0.5)*0.10;              // 4=果实：成熟饱满/采完收缩
     pos+=i.normalOS*(inflate*i.uv2.y);

     // ★ GPU 零 CPU 成本微风摇曳：仅对叶冠(3)与挂果(4)施加按世界锚点错相的轻柔摆动
     if(tag>=2.5 && _WindStrength>0.0001)
     {
      float3 anchor=UNITY_MATRIX_M._m03_m13_m23;
      float phase=_Time.y*1.85+dot(anchor,float3(0.47,0.31,0.59));
      float amp=_WindStrength*saturate(i.uv2.y)*(tag<3.5?1.0:1.25);
      pos.x+=sin(phase+pos.y*2.1)*amp;
      pos.z+=cos(phase*0.83+pos.x*1.7)*amp*0.65;
     }
    }
    float3 posWS=TransformObjectToWorld(pos);
    o.p=TransformWorldToHClip(posWS);
    o.posWS=posWS;
    o.normal=TransformObjectToWorldNormal(i.normalOS);
    o.fogFactor=ComputeFogFactor(o.p.z);
    o.color=i.color;
    return o;
   }

   half4 frag(V i):SV_Target
   {
    UNITY_SETUP_INSTANCE_ID(i);
    float farFlag=UNITY_ACCESS_INSTANCED_PROP(BodyProps,_FarBody);
    float4 tint=UNITY_ACCESS_INSTANCED_PROP(BodyProps,_BaseColor);
    float3 baseCol=lerp(i.color.rgb,UNITY_ACCESS_INSTANCED_PROP(BodyProps,_BodyColor).rgb,farFlag);
    float tintWeight=saturate(length(tint.rgb-1.0));
    float3 albedo=lerp(baseCol,tint.rgb,tintWeight);

    // 1) 零额外顶点 Flat Shading（按平滑法线矫正方向，跨平台 DX12/Vulkan/GL 一致）
    float3 smoothN=normalize(i.normal);
    float3 dpdx=ddx(i.posWS);
    float3 dpdy=ddy(i.posWS);
    float3 crossN=cross(dpdx,dpdy);
    float crossLenSq=dot(crossN,crossN);
    float3 flatN=crossLenSq>1e-10?crossN*rsqrt(crossLenSq):smoothN;
    if(dot(flatN,smoothN)<0.0)flatN=-flatN;
    float3 N=normalize(lerp(smoothN,flatN,_FlatShading*(1.0-farFlag*0.65)));

    // 2) 主光 Half-Lambert + 柔和蓝绿阴影提亮
    float4 shadowCoord=TransformWorldToShadowCoord(i.posWS);
    Light mainLight=GetMainLight(shadowCoord);
    float ndl=dot(N,mainLight.direction);
    float halfLambert=saturate(ndl*0.52+0.48);
    float shadowAtten=lerp(0.60,1.0,mainLight.shadowAttenuation);
    float3 directLit=mainLight.color*(halfLambert*shadowAtten*0.78);

    // 3) 球面半球环境光：上方青蓝天光 + 下方暖绿草地反弹
    float3 planetUp=normalize(i.posWS+float3(0.0,1e-4,0.0));
    float hemi=saturate(dot(N,planetUp)*0.5+0.5);
    float3 ambient=lerp(float3(0.24,0.34,0.27),float3(0.38,0.50,0.54),hemi);

    // 4) 暖金轮廓光 Rim Light + 眼睛/有机高光
    float3 V=GetWorldSpaceNormalizeViewDir(i.posWS);
    float rim=pow(1.0-saturate(dot(N,V)),3.2)*saturate(ndl*0.5+0.65);
    float3 rimLight=_RimColor.rgb*(rim*_RimStrength*(1.0-farFlag));

    float3 specLight=0.0;
    if(farFlag<0.5)
    {
     float3 H=normalize(mainLight.direction+V);
     float ndh=saturate(dot(N,H));
     float lum=dot(baseCol,float3(0.299,0.587,0.114));
     float isEye=step(lum,0.14);
     float specPow=lerp(18.0,56.0,isEye);
     float specInt=lerp(0.07,0.85,isEye)*mainLight.shadowAttenuation;
     specLight=mainLight.color*(pow(ndh,specPow)*specInt);
    }

    float3 finalColor=albedo*(ambient+directLit)+rimLight+specLight;
    finalColor=MixFog(finalColor,i.fogFactor);
    return half4(finalColor,1.0);
   }
   ENDHLSL
  }
  UsePass "Universal Render Pipeline/Lit/ShadowCaster"
  UsePass "Universal Render Pipeline/Lit/DepthOnly"
  UsePass "Universal Render Pipeline/Lit/DepthNormals"
 }
}
