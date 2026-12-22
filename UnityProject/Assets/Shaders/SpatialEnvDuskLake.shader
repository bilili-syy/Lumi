Shader "PhotonVR/SpatialEnvDuskLake"
{
    Properties
    {
        _SkyZenith ("Twilight Zenith", Color) = (0.0045, 0.0085, 0.024, 1.0)
        _SkyMid ("Twilight Mid", Color) = (0.016, 0.028, 0.064, 1.0)
        _SkyHorizon ("Muted Dusk Horizon", Color) = (0.072, 0.042, 0.058, 1.0)
        _SurfaceRole ("Role: 0=SkyDome, 1=CalmLake, 2=MountainRing, 3=CedarPier", Float) = 0
        _LayerDepth ("Mountain Layer 0..1", Range(0.0, 1.0)) = 0.5
        _EnvAlpha ("Environment Fade Alpha", Range(0.0, 1.0)) = 1.0
        _BounceStrength ("Deck Screen Bounce", Range(0.0, 0.5)) = 0.14
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Transparent"
            "Queue" = "Background+50"
            "RenderPipeline" = "UniversalPipeline"
        }

        Blend SrcAlpha OneMinusSrcAlpha
        ZWrite Off
        Cull Off

        Pass
        {
            Name "DuskLakeForward"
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
                float3 worldPos   : TEXCOORD0;
                float2 uv         : TEXCOORD1;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            TEXTURE2D(_PhotonAmbientTex);
            SAMPLER(sampler_PhotonAmbientTex);
            float _PhotonAmbientStrength;

            CBUFFER_START(UnityPerMaterial)
                half4 _SkyZenith;
                half4 _SkyMid;
                half4 _SkyHorizon;
                float _SurfaceRole;
                float _LayerDepth;
                float _EnvAlpha;
                float _BounceStrength;
            CBUFFER_END
            half _PhotonEnvExposure;

            float Hash11(float p)
            {
                p = frac(p * 0.1031);
                p *= p + 33.33;
                p *= p + p;
                return frac(p);
            }

            // Quintic C2-smooth 1D noise -> silky organic Alpine mountain ridges (zero blocky steps!)
            float SmoothNoise1D(float x)
            {
                float i = floor(x);
                float f = frac(x);
                float u = f * f * f * (f * (f * 6.0 - 15.0) + 10.0);
                return lerp(Hash11(i), Hash11(i + 1.0), u);
            }

            float SmoothRidge(float angle, float seed)
            {
                // Seamless periodic harmonic + smooth noise blend so 360 wrap has ZERO seam!
                float v = 0.42
                    + 0.24 * sin(angle * 2.0 + seed)
                    + 0.14 * cos(angle * 3.0 - seed * 1.4)
                    + 0.09 * sin(angle * 5.0 + seed * 2.1)
                    + 0.05 * cos(angle * 9.0 - seed * 0.7)
                    + 0.025 * sin(angle * 15.0 + seed * 3.2);
                return saturate(v);
            }

            Varyings vert(Attributes IN)
            {
                Varyings OUT;
                UNITY_SETUP_INSTANCE_ID(IN);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(OUT);
                float3 wp = TransformObjectToWorld(IN.positionOS.xyz);
                OUT.worldPos = wp;
                OUT.uv = IN.uv;
                OUT.positionCS = TransformWorldToHClip(wp);
                return OUT;
            }

            half4 frag(Varyings IN) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(IN);
                if (_EnvAlpha <= 0.002) discard;

                float3 wp = IN.worldPos;
                float3 dir = normalize(wp - float3(0.0, 1.35, 0.0));
                // Keep horizon gently below center eye (-5.5 deg) so it frames beneath the video!
                float elev = dir.y + 0.095;
                float azim = atan2(dir.x, dir.z);

                if (_SurfaceRole < 0.5)
                {
                    // Role 0: Seamless 360 Blue-Hour Alpine Twilight Sky Dome (Linear calibrated!)
                    float tLow = saturate(elev * 3.6);
                    float tHigh = saturate(elev * 1.35);
                    float3 sky = lerp(_SkyHorizon.rgb, _SkyMid.rgb, smoothstep(0.0, 1.0, tLow));
                    sky = lerp(sky, _SkyZenith.rgb, smoothstep(0.14, 1.0, tHigh));

                    // Delicate off-axis sunset afterglow toward left-horizon (-60 deg, never glaring behind center video!)
                    float afterglow = exp(-pow((azim + 1.05) * 0.85, 2.0)) * exp(-pow(elev * 5.5, 2.0));
                    sky += float3(0.052, 0.024, 0.026) * afterglow;

                    // Quiet subtle twilight cloud strata overhead when reclining
                    float veil = (sin(azim * 3.0 + elev * 11.0) * 0.5 + 0.5) * (cos(azim * 5.0 - elev * 7.0) * 0.5 + 0.5);
                    sky += float3(0.006, 0.008, 0.015) * smoothstep(0.18, 0.72, elev) * veil;

                    float below = smoothstep(0.02, -0.09, elev);
                    sky = lerp(sky, float3(0.008, 0.012, 0.024), below);
                    return half4((half3)sky * _PhotonEnvExposure, (half)_EnvAlpha);
                }
                else if (_SurfaceRole < 1.5)
                {
                    // Role 1: Silky Dark Twilight Mountain Lake (subtle calm reflection, zero flicker!)
                    float dist = length(wp.xz);
                    float fresnel = smoothstep(2.5, 28.0, dist);
                    float ripple = sin(wp.z * 2.6 + sin(wp.x * 0.65) * 1.4) * 0.5 + 0.5;
                    float3 waterNear = float3(0.006, 0.010, 0.020);
                    float3 waterFar  = lerp(_SkyMid.rgb * 0.58, _SkyHorizon.rgb * 0.50, 0.42);
                    float3 col = lerp(waterNear, waterFar, fresnel * 0.78);
                    col *= (0.90 + 0.14 * ripple);

                    // Soft elongated off-axis dusk reflection on left water surface
                    float leftRefl = exp(-pow((atan2(wp.x, max(wp.z, 0.1)) + 1.05) * 1.35, 2.0)) * smoothstep(3.5, 20.0, dist);
                    col += float3(0.032, 0.016, 0.020) * leftRefl * (0.78 + 0.22 * ripple);

                    // Muted distant screen glow reflection across calm lake
                    float lakeScreenMask = exp(-pow(wp.x * 0.30, 2.0)) * smoothstep(2.6, 5.8, wp.z) * (1.0 - smoothstep(10.0, 22.0, wp.z));
                    half3 amb = SAMPLE_TEXTURE2D(_PhotonAmbientTex, sampler_PhotonAmbientTex, float2(0.5, 0.2)).rgb;
                    col += (float3)amb * (_PhotonAmbientStrength * 0.055 * lakeScreenMask);

                    float edgeFade = 1.0 - smoothstep(26.0, 36.0, dist);
                    return half4((half3)col * _PhotonEnvExposure, (half)(_EnvAlpha * edgeFade));
                }
                else if (_SurfaceRole < 2.5)
                {
                    // Role 2: Silky Organic Multi-Depth Mountain Silhouettes with Atmospheric Mist!
                    float angle = atan2(wp.x, wp.z);
                    // Frame peaks gracefully on left & right while dipping calm in front of video (+Z)
                    float valleyDip = 0.46 + 0.54 * smoothstep(0.22, 1.35, abs(angle));
                    float ridge = SmoothRidge(angle, 1.7 + _LayerDepth * 4.3);
                    float peakNorm = saturate(0.14 + ridge * 0.70 * valleyDip);

                    if (IN.uv.y > peakNorm) discard;
                    float edgeAA = smoothstep(peakNorm, peakNorm - 0.022, IN.uv.y);

                    // True linear atmospheric perspective: near mountain dark cool slate, far ridge misty twilight blue
                    float3 nearCol = float3(0.005, 0.008, 0.016);
                    float3 farCol  = float3(0.017, 0.022, 0.044);
                    float3 mtnCol = lerp(nearCol, farCol, _LayerDepth);

                    // Soft lake valley mist fading mountain base smoothly into horizon water
                    float baseMist = smoothstep(0.38, 0.0, IN.uv.y);
                    float3 mistCol = lerp(_SkyMid.rgb * 0.52, _SkyHorizon.rgb * 0.45, 0.35);
                    mtnCol = lerp(mtnCol, mistCol, baseMist * (0.48 + 0.32 * _LayerDepth));
                    return half4((half3)mtnCol * _PhotonEnvExposure, (half)(_EnvAlpha * edgeAA));
                }
                else
                {
                    // Role 3: Dark Charred-Cedar Lakeside Pier Deck (fine timber planks + soft warm side step glow)
                    float plank = frac(wp.z * 4.8);
                    float seam = smoothstep(0.035, 0.08, plank) * smoothstep(0.035, 0.08, 1.0 - plank);
                    float grain = SmoothNoise1D(wp.x * 8.5 + floor(wp.z * 4.8) * 3.1);
                    float3 wood = float3(0.011, 0.0095, 0.0115) * (0.82 + 0.28 * grain) * lerp(0.50, 1.0, seam);

                    // Delicate warm concealed step light ONLY along left & right outer pier rails
                    float sideGlow = exp(-pow((abs(wp.x) - 2.02) * 5.2, 2.0)) * smoothstep(-1.4, 0.0, wp.z) * (1.0 - smoothstep(2.5, 3.0, wp.z));
                    wood += float3(0.28, 0.15, 0.075) * sideGlow * 0.30;

                    // Soft screen bounce on cedar deck
                    float poolDist = length((wp.xz - float2(0.0, 1.95)) * float2(0.55, 0.72));
                    float pool = exp(-poolDist * poolDist * 1.6);
                    half3 amb = SAMPLE_TEXTURE2D(_PhotonAmbientTex, sampler_PhotonAmbientTex, float2(saturate(wp.x * 0.25 + 0.5), 0.18)).rgb;
                    wood += (float3)amb * (_PhotonAmbientStrength * _BounceStrength * pool);
                    return half4((half3)wood * _PhotonEnvExposure, (half)_EnvAlpha);
                }
            }
            ENDHLSL
        }
    }
}
