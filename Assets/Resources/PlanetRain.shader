Shader "DarwinPark/PlanetRain"
{
    Properties
    {
        [HideInInspector] _SeaRadius("Sea radius", Float)=300
        _Spacing("Rain spacing",Float)=1.55
        _FallSpeed("Fall speed",Float)=7
        _Radius("Draw radius",Float)=14
        _Tint("Rain tint",Color)=(.63,.78,.9,.65)
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Transparent" "Queue"="Transparent+17" }
        ZWrite Off Cull Off
        Blend SrcAlpha OneMinusSrcAlpha
        Pass
        {
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "../DarwinPark/Planet/Terrain/PlanetSurfaceDetail.hlsl"
            #include "../DarwinPark/Planet/Terrain/WeatherDisasterRegions.hlsl"
            CBUFFER_START(UnityPerMaterial)
            float _SeaRadius,_Spacing,_FallSpeed,_Radius;
            float4 _Tint;
            CBUFFER_END
            float _PlanetVisualRain;

            struct A { float3 cell:POSITION; float2 corner:TEXCOORD0; };
            struct V { float4 clip:SV_POSITION; float2 uv:TEXCOORD0; float opacity:TEXCOORD1; };
            V Vert(A input)
            {
                V o;
                o.clip=float4(0,0,0,1);
                o.uv=input.corner;
                o.opacity=0;
                float3 eye=TransformWorldToObject(GetCameraPositionWS());
                float3 axis=abs(eye);
                float3 face=axis.x>=max(axis.y,axis.z)?float3(sign(eye.x),0,0):
                    axis.y>=axis.z?float3(0,sign(eye.y),0):float3(0,0,sign(eye.z));
                float3 east=normalize(cross(abs(face.y)>.5?float3(1,0,0):float3(0,1,0),face));
                float3 north=cross(face,east);
                float spacing=max(.5,_Spacing);
                float travel=fmod(_Time.y*_FallSpeed/spacing,256);
                float2 angle=float2(dot(eye,east),dot(eye,north))/max(.001,dot(eye,face));
                float3 grid=float3(angle*_SeaRadius/spacing,length(eye)/spacing+travel);
                float3 cell=floor(grid)+input.cell;
                float3 key=float3(cell.xy,cell.z-256*floor(cell.z/256))+face*113;
                float seed=SurfaceHash(key+6.9);
                float3 jitter=float3(seed,SurfaceHash(key+43.1),SurfaceHash(key+21.3))-.5;
                float3 sampleGrid=cell+.5+jitter*.66;
                angle=sampleGrid.xy*(spacing/_SeaRadius);
                float3 up=normalize(face+east*angle.x+north*angle.y);
                float radius=(sampleGrid.z-travel)*spacing;
                if(radius<_SeaRadius)return o;

                float3 center=up*radius;
                float range=distance(center,eye);
                if(range>_Radius)return o;
                float strength=_PlanetVisualRain;
                [branch] if(_DisasterRegionCount>0)
                {
                    float coverage;
                    int weather=RegionWeather(up,coverage);
                    if(weather>=0)strength=lerp(strength,weather==0?1:0,coverage);
                }
                if(strength<.01)return o;
                float3 centerVS=TransformWorldToView(TransformObjectToWorld(center));
                if(centerVS.z>-.25)return o;
                float3 upVS=mul((float3x3)GetWorldToViewMatrix(),TransformObjectToWorldDir(up));
                float2 side=SafeNormalize(float3(-upVS.y,upVS.x,0)).xy;
                if(dot(side,side)<.001)side=float2(1,0);
                float halfLength=lerp(.10,.21,seed);
                float width=max(.005,range*.00095);
                float3 positionVS=centerVS+upVS*input.corner.y*halfLength+float3(side*input.corner.x*width,0);
                o.clip=mul(UNITY_MATRIX_P,float4(positionVS,1));
                o.opacity=strength*lerp(.48,1,seed)*smoothstep(.45,2,range)*(1-smoothstep(_Radius*.72,_Radius,range));
                return o;
            }
            half4 Frag(V i):SV_Target
            {
                float profile=(1-smoothstep(.35,1,abs(i.uv.x)))*(1-smoothstep(.64,1,abs(i.uv.y)));
                return half4(_Tint.rgb,_Tint.a*i.opacity*profile);
            }
            ENDHLSL
        }
    }
}
