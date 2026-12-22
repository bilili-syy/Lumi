Shader "PhotonVR/EnvLanternHalo"
{
    Properties
    {
        _GlowColor ("Warm Halo Color", Color) = (1.0, 0.56, 0.20, 0.32)
        _EnvAlpha ("Environment Transition Exposure", Range(0.0, 1.0)) = 1.0
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Transparent"
            "Queue" = "Transparent-100"
            "RenderPipeline" = "UniversalPipeline"
        }

        Blend One One
        ZWrite Off
        ZTest LEqual
        Cull Off

        Pass
        {
            Name "EnvLanternHaloForward"
            Tags { "LightMode" = "UniversalForward" }

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                float2 uv         : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv         : TEXCOORD0;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            CBUFFER_START(UnityPerMaterial)
                half4 _GlowColor;
                float _EnvAlpha;
            CBUFFER_END
            half _PhotonEnvExposure;

            Varyings vert(Attributes IN)
            {
                Varyings OUT;
                UNITY_SETUP_INSTANCE_ID(IN);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(OUT);
                float3 posWS = TransformObjectToWorld(IN.positionOS.xyz);
                OUT.positionCS = TransformWorldToHClip(posWS);
                OUT.uv = IN.uv;
                return OUT;
            }

            half4 frag(Varyings IN) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(IN);
                float2 d = IN.uv * 2.0 - 1.0;
                float r2 = dot(d, d);
                if (r2 >= 1.0) discard;
                float falloff = exp(-r2 * 4.2) * (1.0 - r2);
                half3 col = _GlowColor.rgb * (half)(_GlowColor.a * falloff * saturate(_EnvAlpha));
                return half4(col * _PhotonEnvExposure, 1.0h);
            }
            ENDHLSL
        }
    }
}
