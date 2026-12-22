Shader "PhotonVR/EnvPaperLantern"
{
    Properties
    {
        _CoreColor ("Warm Inner Bulb Glow", Color) = (0.98, 0.64, 0.28, 1.0)
        _EdgeColor ("Washi Paper Rim Color", Color) = (0.42, 0.21, 0.09, 1.0)
        _RibCount ("Horizontal Bamboo Rib Count", Float) = 24.0
        _EnvAlpha ("Environment Transition Exposure", Range(0.0, 1.0)) = 1.0
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Opaque"
            "Queue" = "Geometry"
            "RenderPipeline" = "UniversalPipeline"
        }

        ZWrite On
        ZTest LEqual
        Cull Back

        Pass
        {
            Name "EnvPaperLanternForward"
            Tags { "LightMode" = "UniversalForward" }

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                float2 uv         : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv         : TEXCOORD0;
                float3 normalWS   : TEXCOORD1;
                float3 viewDirWS  : TEXCOORD2;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            CBUFFER_START(UnityPerMaterial)
                half4 _CoreColor;
                half4 _EdgeColor;
                float _RibCount;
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
                OUT.normalWS = TransformObjectToWorldNormal(IN.normalOS);
                OUT.viewDirWS = GetWorldSpaceNormalizeViewDir(posWS);
                return OUT;
            }

            half4 frag(Varyings IN) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(IN);
                float3 N = normalize(IN.normalWS);
                float3 V = normalize(IN.viewDirWS);
                // Outward-facing lantern globe normals: dot(N, V) peaks at 1.0 in center, drops to 0 at grazing silhouette!
                float ndotv = saturate(dot(N, V));

                // Mobile-safe vertical bulb core falloff (explicit dy*dy avoids signed pow on Adreno GPUs!)
                float dy = (IN.uv.y - 0.48) * 2.05;
                float vertCore = exp(-(dy * dy));
                float centerMask = pow(max(ndotv, 0.0001), 0.78) * lerp(0.50, 1.0, vertCore);
                float hotBulb = ndotv * ndotv * vertCore;

                // Crisp delicate horizontal bamboo ribs + subtle organic mottled Washi paper fibers
                float ribWave = sin(IN.uv.y * _RibCount * 6.2831853);
                float ribShadow = 1.0 - smoothstep(0.76, 0.99, abs(ribWave)) * 0.13;
                float fiberA = sin(IN.uv.x * 96.0 + IN.uv.y * 41.0) * sin(IN.uv.y * 79.0 - IN.uv.x * 29.0);
                float fiberB = cos(IN.uv.x * 163.0 - IN.uv.y * 67.0) * sin(IN.uv.y * 127.0 + IN.uv.x * 53.0);
                float fiber = 1.0 + (fiberA * 0.024 + fiberB * 0.014);

                // Soft wooden collar transition at top & bottom poles
                float poleCap = smoothstep(0.03, 0.14, IN.uv.y) * smoothstep(0.97, 0.86, IN.uv.y);

                // Drive lantern core/mid/rim directly from material _CoreColor & _EdgeColor (never hardcoded constants!)
                half3 edgeTint = _EdgeColor.rgb * 0.48h;
                half3 midTint  = lerp(_EdgeColor.rgb, _CoreColor.rgb, 0.62h) * 1.12h;
                half3 coreTint = _CoreColor.rgb * half3(2.35h, 2.05h, 1.65h);

                half3 glowCol = lerp(edgeTint, midTint, (half)saturate(centerMask * 1.18));
                glowCol = lerp(glowCol, coreTint, (half)saturate(hotBulb * 0.82));
                glowCol *= (half)(ribShadow * fiber * lerp(0.52, 1.0, poleCap));
                // Gentle filmic shoulder keeps luminous creamy-gold core while preserving bamboo ribs (never clipped flat white!)
                glowCol = glowCol / (1.0h + glowCol * 0.46h);
                return half4(glowCol * (half)saturate(_EnvAlpha) * _PhotonEnvExposure, 1.0h);
            }
            ENDHLSL
        }
    }
}
