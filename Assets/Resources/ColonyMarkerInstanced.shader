Shader "DarwinPark/ColonyMarkerInstanced"
{
    Properties { _MarkerColor("Marker color", Color) = (1,1,1,1) }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Opaque" "Queue"="Geometry" }
        Cull Off
        Pass
        {
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            // ★ 适配：与原 LineRenderer 一样沿相机方向展开线宽，种群色作为实例属性提交。
            UNITY_INSTANCING_BUFFER_START(Ring)
                UNITY_DEFINE_INSTANCED_PROP(float4, _MarkerColor)
            UNITY_INSTANCING_BUFFER_END(Ring)

            struct Input { float3 position : POSITION; float3 tangent : NORMAL; float2 side : TEXCOORD0; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct Output { float4 position : SV_POSITION; half4 color : COLOR; };

            Output Vert(Input input)
            {
                UNITY_SETUP_INSTANCE_ID(input);
                float3 position = TransformObjectToWorld(input.position);
                float3 tangent = TransformObjectToWorldDir(input.tangent);
                float3 side = SafeNormalize(cross(tangent, GetWorldSpaceNormalizeViewDir(position)));
                Output output;
                output.position = TransformWorldToHClip(position + side * (input.side.x * 0.03));
                output.color = UNITY_ACCESS_INSTANCED_PROP(Ring, _MarkerColor);
                return output;
            }
            half4 Frag(Output input) : SV_Target { return input.color; }
            ENDHLSL
        }
    }
}
