Shader "PhotonVR/TheaterFloorReflection"
{
    Properties
    {
        _BaseColor ("Dark Theater Floor Base", Color) = (0.025, 0.028, 0.036, 1.0)
        _AmbientLeft ("Ambient Left Color", Color) = (0, 0, 0, 1)
        _AmbientRight ("Ambient Right Color", Color) = (0, 0, 0, 1)
        _AmbientBottom ("Ambient Bottom Color", Color) = (0, 0, 0, 1)
        _ReflectionStrength ("Floor Bounce Strength", Range(0.0, 1.0)) = 0.38
        _FadeRadius ("Radial Edge Fade", Range(0.1, 0.5)) = 0.46
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Transparent"
            "Queue" = "Transparent-20"
            "RenderPipeline" = "UniversalPipeline"
        }

        Blend SrcAlpha OneMinusSrcAlpha
        ZWrite Off
        Cull Back

        Pass
        {
            Name "TheaterFloorForward"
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
                half4 _BaseColor;
                half4 _AmbientLeft;
                half4 _AmbientRight;
                half4 _AmbientBottom;
                float _ReflectionStrength;
                float _FadeRadius;
            CBUFFER_END
            half _PhotonEnvExposure;

            Varyings vert(Attributes IN)
            {
                Varyings OUT;
                UNITY_SETUP_INSTANCE_ID(IN);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(OUT);
                OUT.positionCS = TransformObjectToHClip(IN.positionOS.xyz);
                OUT.uv = IN.uv;
                return OUT;
            }

            half4 frag(Varyings IN) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(IN);

                float2 c = IN.uv - 0.5;
                float dist = length(c);
                float vignette = smoothstep(_FadeRadius, 0.06, dist);

                // Soft directional light pool matching Left / Bottom / Right screen colors
                half3 lrMix = lerp(_AmbientLeft.rgb, _AmbientRight.rgb, (half)smoothstep(0.2, 0.8, IN.uv.x));
                half3 bounce = lerp(_AmbientBottom.rgb, lrMix, 0.55h);
                float pool = pow(saturate(1.0 - dist * 2.2), 1.8) * _ReflectionStrength;

                half3 finalCol = _BaseColor.rgb + bounce * (half)pool;
                return half4(finalCol * _PhotonEnvExposure, (half)vignette);
            }
            ENDHLSL
        }
    }
}
