Shader "PhotonVR/SpatialEnvWarmLounge"
{
    Properties
    {
        _BaseColor ("Base Architectural Color", Color) = (0.015, 0.013, 0.012, 1.0)
        _AccentColor ("Warm Cove Glow Color", Color) = (0.68, 0.36, 0.15, 1.0)
        _SurfaceRole ("Role: 0=WallsDome, 1=TimberFloor, 2=SlatPanel, 3=LampGlow", Float) = 0
        _EnvAlpha ("Environment Fade Alpha", Range(0.0, 1.0)) = 1.0
        _BounceStrength ("Floor Screen Bounce", Range(0.0, 0.5)) = 0.16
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
            Name "WarmLoungeForward"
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
                float3 worldPos   : TEXCOORD0;
                float2 uv         : TEXCOORD1;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            TEXTURE2D(_PhotonAmbientTex);
            SAMPLER(sampler_PhotonAmbientTex);
            float _PhotonAmbientStrength;

            CBUFFER_START(UnityPerMaterial)
                half4 _BaseColor;
                half4 _AccentColor;
                float _SurfaceRole;
                float _EnvAlpha;
                float _BounceStrength;
            CBUFFER_END
            half _PhotonEnvExposure;

            float Hash21(float2 p)
            {
                p = frac(p * float2(123.34, 456.21));
                p += dot(p, p + 45.32);
                return frac(p.x * p.y);
            }

            float Noise2D(float2 p)
            {
                float2 i = floor(p);
                float2 f = frac(p);
                float2 u = f * f * (3.0 - 2.0 * f);
                float a = Hash21(i);
                float b = Hash21(i + float2(1.0, 0.0));
                float c = Hash21(i + float2(0.0, 1.0));
                float d = Hash21(i + float2(1.0, 1.0));
                return lerp(lerp(a, b, u.x), lerp(c, d, u.x), u.y);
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
                float3 col = _BaseColor.rgb;

                // Soft indirect warm architectural floor lamps tucked safely on far left & right flanks
                float3 lampL = float3(-3.35, 1.30, 2.35);
                float3 lampR = float3( 3.35, 1.30, 2.35);
                float dL = length(wp - lampL);
                float dR = length(wp - lampR);
                float warmWash = 1.0 / (1.0 + dL * dL * 0.42) + 1.0 / (1.0 + dR * dR * 0.42);

                if (_SurfaceRole < 0.5)
                {
                    // Role 0: Moody Architectural Warm Acoustic Plaster Dome (Linear calibrated!)
                    float azim = atan2(wp.x, max(wp.z, -5.0));
                    float sideMask = smoothstep(0.38, 1.20, abs(azim));
                    float plaster = (Noise2D(wp.xz * 3.1 + wp.y * 2.2) - 0.5) * 0.0025;

                    float hNorm = saturate(wp.y / 4.35);
                    float baseboardShadow = smoothstep(0.0, 0.08, hNorm);
                    float coveWash = exp(-pow((hNorm - 0.72) * 6.5, 2.0)) * (0.032 + 0.055 * sideMask);
                    float ceilingTint = smoothstep(0.76, 1.0, hNorm);

                    // Calm dark matte plaster directly ahead (+Z); warmer brushed tone on flanks
                    col = lerp(float3(0.009, 0.008, 0.0085), float3(0.017, 0.014, 0.0125), sideMask) * lerp(0.55, 1.0, baseboardShadow);
                    col += plaster;
                    col += _AccentColor.rgb * warmWash * (0.048 + 0.068 * sideMask);
                    col += _AccentColor.rgb * coveWash;
                    col = lerp(col, float3(0.012, 0.010, 0.010), ceilingTint * 0.72);

                    // Whisper-subtle screen ambient bounce on front wall (never creates a second ring)
                    float frontFace = saturate(wp.z / 5.5) * (1.0 - smoothstep(0.0, 0.75, abs(azim))) * smoothstep(0.10, 0.45, hNorm) * (1.0 - smoothstep(0.65, 0.90, hNorm));
                    half3 amb = SAMPLE_TEXTURE2D(_PhotonAmbientTex, sampler_PhotonAmbientTex, float2(0.5, 0.5)).rgb;
                    col += (float3)amb * (_PhotonAmbientStrength * 0.024 * frontFace);
                }
                else if (_SurfaceRole < 1.5)
                {
                    // Role 1: Deep Brushed Espresso Walnut Floor (narrow architectural floorboards + subtle sheen)
                    float plankU = wp.x * 5.2;
                    float plankId = floor(plankU);
                    float fracU = frac(plankU);
                    float seamX = smoothstep(0.025, 0.06, fracU) * smoothstep(0.025, 0.06, 1.0 - fracU);
                    float grain = Noise2D(float2(wp.x * 22.0, wp.z * 2.8 + plankId * 4.3));
                    float plankTone = 0.84 + 0.24 * Hash21(float2(plankId, 1.7)) + (grain - 0.5) * 0.16;

                    float radial = length(wp.xz - float2(0.0, 1.2));
                    float floorFade = 1.0 - smoothstep(4.2, 6.1, radial);

                    col = float3(0.012, 0.0082, 0.0060) * plankTone * lerp(0.55, 1.0, seamX);
                    col += _AccentColor.rgb * warmWash * 0.082;

                    // Soft screen reflection pool on brushed dark walnut floor
                    float poolDist = length((wp.xz - float2(0.0, 2.05)) * float2(0.55, 0.75));
                    float poolMask = exp(-poolDist * poolDist * 1.6);
                    half3 ambBot = SAMPLE_TEXTURE2D(_PhotonAmbientTex, sampler_PhotonAmbientTex, float2(saturate(wp.x * 0.25 + 0.5), 0.18)).rgb;
                    col += (float3)ambBot * (_PhotonAmbientStrength * _BounceStrength * poolMask);
                    return half4((half3)col * _PhotonEnvExposure, (half)(_EnvAlpha * floorFade));
                }
                else if (_SurfaceRole < 2.5)
                {
                    // Role 2: Fine Architectural Fluted Walnut Timber Slats (40+ crisp narrow slats per wall!)
                    float flute = sin(IN.uv.x * 265.0) * 0.5 + 0.5;
                    float rib = smoothstep(0.20, 0.78, flute);
                    float woodVar = 0.88 + 0.18 * Noise2D(IN.uv * float2(34.0, 5.0));
                    // Soft architectural shadow recess at top, bottom, and side borders of slat panel
                    float edgeV = smoothstep(0.0, 0.06, IN.uv.y) * (1.0 - smoothstep(0.94, 1.0, IN.uv.y));
                    float edgeH = smoothstep(0.0, 0.05, IN.uv.x) * (1.0 - smoothstep(0.95, 1.0, IN.uv.x));
                    float edgeMask = edgeV * edgeH;

                    float3 grooveCol = float3(0.005, 0.0038, 0.0032);
                    float3 slatCol = float3(0.018, 0.0115, 0.0075) * woodVar;
                    col = lerp(grooveCol, slatCol, rib);

                    // Grazing warm amber uplight & side lamp highlight along wood ribs
                    float topCove = exp(-pow((1.0 - IN.uv.y) * 5.2, 2.0)) * 0.055;
                    col += _AccentColor.rgb * (warmWash * 0.095 + topCove) * lerp(0.15, 1.0, rib);
                    return half4((half3)col * _PhotonEnvExposure, (half)(_EnvAlpha * edgeMask));
                }
                else
                {
                    // Role 3: Frosted Alabaster Peripheral Floor Lamp Shade (soft warm diffuser, never glaring)
                    float vSoft = sin(saturate(IN.uv.y) * 3.14159);
                    col = lerp(float3(0.045, 0.025, 0.014), _AccentColor.rgb * 0.42, 0.25 + 0.65 * vSoft);
                }

                return half4((half3)col * _PhotonEnvExposure, (half)_EnvAlpha);
            }
            ENDHLSL
        }
    }
}
