Shader "PhotonVR/EnvLakeWater"
{
    Properties
    {
        _SkyTex ("4K Dusk Lake Panorama", 2D) = "black" {}
        _DeepColor ("Deep Lake Water Base", Color) = (0.014, 0.026, 0.046, 1.0)
        _BollardLightA ("Left Pier Lantern (XYZ=Pos, W=Strength)", Vector) = (-2.35, 0.86, 3.22, 0.55)
        _BollardLightB ("Right Pier Lantern (XYZ=Pos, W=Strength)", Vector) = (2.35, 0.86, 3.22, 0.55)
        _LanternColor ("Pier Lantern Reflection Color", Color) = (1.0, 0.62, 0.26, 1.0)
        _EnvAlpha ("Environment Transition Exposure", Range(0.0, 1.0)) = 1.0
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Opaque"
            "Queue" = "Geometry+5"
            "RenderPipeline" = "UniversalPipeline"
        }

        ZWrite On
        ZTest LEqual
        Cull Back

        Pass
        {
            Name "EnvLakeWaterForward"
            Tags { "LightMode" = "UniversalForward" }

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 posLS      : TEXCOORD0;
                float3 viewDirLS  : TEXCOORD1;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            TEXTURE2D(_SkyTex);
            SAMPLER(sampler_SkyTex);

            CBUFFER_START(UnityPerMaterial)
                half4 _DeepColor;
                float4 _BollardLightA;
                float4 _BollardLightB;
                half4 _LanternColor;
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
                // Lake mesh sits at localPosition (0, -0.38, 0) under Env_DuskLake -> keep water shading 100% room-space invariant!
                OUT.posLS = IN.positionOS.xyz + float3(0.0, -0.38, 0.0);
                OUT.viewDirLS = TransformWorldToObject(_WorldSpaceCameraPos) - IN.positionOS.xyz;
                return OUT;
            }

            float2 PreFilteredWaveSlope(float2 p, float distAtten)
            {
                // Non-periodic multi-angle gentle capillary swells, strictly distance-damped so zero white-noise shimmer!
                float t = _Time.y * 0.22;
                float w1 = sin(dot(p, float2(1.45, 2.85)) + t);
                float w2 = sin(dot(p, float2(-2.10, 1.92)) - t * 0.85 + 1.4);
                float w3 = cos(dot(p, float2(0.75, 4.30)) + t * 0.65 - 0.8);
                float sx = (w1 * 0.45 - w2 * 0.35 + w3 * 0.20) * 0.022 * distAtten;
                float sz = (w1 * 0.55 + w2 * 0.42 + w3 * 0.35) * 0.032 * distAtten;
                return float2(sx, sz);
            }

            half3 SampleSkyReflect(float3 rDir)
            {
                float phi = atan2(rDir.x, rDir.z);
                float u = frac(phi / (2.0 * PI) + 0.5);
                float v = clamp(asin(clamp(abs(rDir.y), 0.02, 0.99)) / PI + 0.5, 0.505, 0.995);
                return SAMPLE_TEXTURE2D_LOD(_SkyTex, sampler_SkyTex, float2(u, v), 1.5).rgb;
            }

            half3 BollardStreak(float3 posLS, float3 N, float3 V, float4 lamp)
            {
                float3 toL = lamp.xyz - posLS;
                float dist = length(toL);
                float3 L = toL / max(dist, 0.01);
                float3 H = normalize(L + V);
                float streak = pow(saturate(dot(N, H)), 38.0) * exp(-dist * 0.26) * lamp.w;
                return _LanternColor.rgb * (half)streak;
            }

            half4 frag(Varyings IN) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(IN);
                float3 V = normalize(IN.viewDirLS);
                float dist = length(IN.posLS.xz);
                // Distance & grazing pre-filter prevents moire aliasing completely!
                float distAtten = saturate(1.0 - dist / 28.0) * saturate(V.y * 3.5);
                float2 slope = PreFilteredWaveSlope(IN.posLS.xz, distAtten);
                float3 N = normalize(float3(slope.x, 1.0, slope.y));

                float3 R = reflect(-V, N);
                half3 skyRefl = SampleSkyReflect(R);
                float fresnel = lerp(0.18, 0.78, pow(1.0 - saturate(dot(N, V)), 3.2));

                half3 col = lerp(_DeepColor.rgb, skyRefl * 0.85h, (half)fresnel);
                col += BollardStreak(IN.posLS, N, V, _BollardLightA);
                col += BollardStreak(IN.posLS, N, V, _BollardLightB);

                // Smoothly blend distant water edge into horizon sky so zero hard circular boundary ever shows
                float horizonFade = smoothstep(26.0, 50.0, dist);
                col = lerp(col, skyRefl * 0.72h, (half)horizonFade);
                return half4(col * (half)saturate(_EnvAlpha) * _PhotonEnvExposure, 1.0h);
            }
            ENDHLSL
        }
    }
}
