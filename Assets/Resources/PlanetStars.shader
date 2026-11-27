Shader "DarwinPark/PlanetStars"
{
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Transparent" "Queue"="Transparent-30" }
        Cull Off
        ZWrite Off
        Blend SrcAlpha OneMinusSrcAlpha

        Pass
        {
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                half4 color : COLOR;
                float2 uv : TEXCOORD0;
            };
            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                half4 color : COLOR;
                float2 uv : TEXCOORD0;
            };

            Varyings vert(Attributes input)
            {
                Varyings output;
                output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                output.color = input.color;
                output.uv = input.uv * 2 - 1;
                return output;
            }

            half4 frag(Varyings input) : SV_Target
            {
                // ★ 适配：解析圆形斑点保留星点亮心，软边避免星空出现白色方块。
                float radiusSquared = dot(input.uv, input.uv);
                return half4(input.color.rgb, input.color.a * (1 - smoothstep(.025, .88, radiusSquared)));
            }
            ENDHLSL
        }
    }
}
