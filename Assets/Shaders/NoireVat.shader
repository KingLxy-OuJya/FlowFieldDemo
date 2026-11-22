Shader "RTS/NoireVat"
{
    Properties
    {
        _BaseMap ("Base Map", 2D) = "white" {}
        _BaseColor ("Base Color", Color) = (1, 1, 1, 1)
        _FrameCount ("Frame Count", Float) = 22
        _VertexCount ("Vertex Count", Float) = 10908
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Opaque"
            "RenderPipeline" = "UniversalPipeline"
        }

        Pass
        {
            Name "Forward"
            Tags { "LightMode" = "UniversalForward" }

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            CBUFFER_START(UnityPerMaterial)
            half4 _BaseColor;
            float _FrameCount;
            float _VertexCount;
            CBUFFER_END

            TEXTURE2D(_BaseMap);
            SAMPLER(sampler_BaseMap);

            StructuredBuffer<float4> _VatBuffer;
            StructuredBuffer<float4> _AnimBuffer;
            int _BatchIDBase;

            struct Attributes
            {
                uint vertexID : SV_VertexID;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 normalWS : TEXCOORD0;
                float2 uv : TEXCOORD1;
            };

            Varyings vert(Attributes input)
            {
                Varyings output;

                UNITY_SETUP_INSTANCE_ID(input);

                int id = _BatchIDBase + (int)input.instanceID;
                float4 anim = _AnimBuffer[id];

                uint stride = (uint)(_VertexCount * 2);
                uint v = input.vertexID * 2;

                uint base0 = (uint)anim.x * stride + v;
                uint base1 = (uint)anim.y * stride + v;

                float4 p0 = _VatBuffer[base0];
                float4 n0 = _VatBuffer[base0 + 1];
                float4 p1 = _VatBuffer[base1];
                float4 n1 = _VatBuffer[base1 + 1];

                float3 posOS = lerp(p0.xyz, p1.xyz, anim.z);
                float3 nrmOS = normalize(lerp(n0.xyz, n1.xyz, anim.z));

                float3 posWS = TransformObjectToWorld(posOS);

                output.positionCS = TransformWorldToHClip(posWS);
                output.normalWS = TransformObjectToWorldNormal(nrmOS);
                output.uv = input.uv;

                return output;
            }

            half4 frag(Varyings input) : SV_Target
            {
                half4 baseMap = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, input.uv);
                half3 albedo = baseMap.rgb * _BaseColor.rgb;

                Light mainLight = GetMainLight();
                half ndl = saturate(dot(normalize(input.normalWS), mainLight.direction));

                half3 color = albedo * (ndl * mainLight.color + half3(0.18, 0.18, 0.22));

                return half4(color, 1.0);
            }
            ENDHLSL
        }
    }

    Fallback Off
}
