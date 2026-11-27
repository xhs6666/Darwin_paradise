Shader "DarwinPark/PlanetFlowOverlay"
{
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "Queue"="Transparent+25" "RenderType"="Transparent" }
        Cull Off
        ZWrite Off
        Blend SrcAlpha OneMinusSrcAlpha
        Pass
        {
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            struct Attributes { float4 position:POSITION; half4 color:COLOR; };
            struct Varyings { float4 position:SV_POSITION; half4 color:COLOR; };
            Varyings Vert(Attributes input)
            {
                Varyings output;
                output.position=TransformObjectToHClip(input.position.xyz);
                output.color=input.color;
                return output;
            }
            half4 Frag(Varyings input):SV_Target { return input.color; }
            ENDHLSL
        }
    }
}
