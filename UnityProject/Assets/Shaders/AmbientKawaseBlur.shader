Shader "PhotonVR/AmbientKawaseBlur"
{
    Properties
    {
        _MainTex ("Source Texture", 2D) = "black" {}
        _PrevTex ("Previous Smoothed Texture", 2D) = "black" {}
        _TexelOffset ("Blur Offset", Float) = 1.0
        _BlendAlpha ("Temporal Blend Alpha", Range(0.0, 1.0)) = 0.2
        _MaxPeak ("Peak Clamp", Range(0.2, 1.0)) = 0.90
        _MaxLumaDelta ("Max Luminance Change Per Sample", Float) = 0
        _AspectRatio ("Display Aspect (W/H)", Float) = 0.5625
        _RotationDeg ("Rotation Metadata (0/90/180/270)", Float) = 0
        _FlipY ("Vertical Flip (0 or 1)", Float) = 0
    }

    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" }
        Cull Off
        ZWrite Off
        ZTest Always

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

        TEXTURE2D(_MainTex);
        SAMPLER(sampler_MainTex);
        TEXTURE2D(_PrevTex);
        SAMPLER(sampler_PrevTex);

        float4 _MainTex_TexelSize;
        float _TexelOffset;
        float _BlendAlpha;
        float _MaxPeak;
        float _MaxLumaDelta;
        float _AspectRatio;
        float _RotationDeg;
        float _FlipY;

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

        Varyings Vert(Attributes IN)
        {
            Varyings OUT;
            UNITY_SETUP_INSTANCE_ID(IN);
            UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(OUT);
            OUT.positionCS = TransformObjectToHClip(IN.positionOS.xyz);
            OUT.uv = IN.uv;
            return OUT;
        }

        float2 ApplyDisplayUV(float2 uv, float rotDeg, float flipY)
        {
            if (flipY > 0.5)
            {
                uv.y = 1.0 - uv.y;
            }
            float r = fmod(rotDeg + 360.0, 360.0);
            if (r > 45.0 && r <= 135.0)
            {
                return float2(1.0 - uv.y, uv.x);
            }
            if (r > 135.0 && r <= 225.0)
            {
                return float2(1.0 - uv.x, 1.0 - uv.y);
            }
            if (r > 225.0 && r <= 315.0)
            {
                return float2(uv.y, 1.0 - uv.x);
            }
            return uv;
        }
        ENDHLSL

        // Pass 0: 2D Kawase Blur (used for low-frequency 16x16 glass ambient texture)
        Pass
        {
            Name "KawaseBlur2D"
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment FragKawase2D
            #pragma multi_compile_instancing

            half4 FragKawase2D(Varyings IN) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(IN);
                float2 d = _MainTex_TexelSize.xy * (_TexelOffset + 0.5);
                half3 c = 0;
                c += SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, IN.uv + float2(-d.x, -d.y)).rgb;
                c += SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, IN.uv + float2( d.x, -d.y)).rgb;
                c += SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, IN.uv + float2(-d.x,  d.y)).rgb;
                c += SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, IN.uv + float2( d.x,  d.y)).rgb;
                return half4(c * 0.25h, 1.0h);
            }
            ENDHLSL
        }

        // Pass 1: Temporal EMA Smoothing + Soft Peak Clamp (shared by 4-edge bands & 16x16 glass RT)
        Pass
        {
            Name "TemporalSmooth"
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment FragTemporal
            #pragma multi_compile_instancing

            half4 FragTemporal(Varyings IN) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(IN);
                half3 curr = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, IN.uv).rgb;
                half3 prev = SAMPLE_TEXTURE2D(_PrevTex, sampler_PrevTex, IN.uv).rgb;
                half3 blended = lerp(prev, curr, (half)_BlendAlpha);
                half peak = max(blended.r, max(blended.g, blended.b));
                if (peak > (half)_MaxPeak && peak > 0.0001h)
                {
                    blended *= ((half)_MaxPeak / peak);
                }
                if (_MaxLumaDelta > 0.0)
                {
                    const float3 weights = float3(0.2126, 0.7152, 0.0722);
                    float prevLuma = dot((float3)prev, weights);
                    float blendedLuma = dot((float3)blended, weights);
                    if (abs(blendedLuma - prevLuma) > _MaxLumaDelta)
                    {
                        float target = clamp(blendedLuma, prevLuma - _MaxLumaDelta, prevLuma + _MaxLumaDelta);
                        float3 scaled = blendedLuma > 1e-4
                            ? (float3)blended * (target / max(blendedLuma, 1e-4))
                            : (float3)prev * (target / max(prevLuma, 1e-4));
                        // Preserve target luminance when a saturated channel would clip after scaling.
                        float scaledPeak = max(scaled.r, max(scaled.g, scaled.b));
                        if (scaledPeak > _MaxPeak)
                        {
                            float chroma = saturate((_MaxPeak - target) / max(scaledPeak - target, 1e-4));
                            scaled = lerp(target.xxx, scaled, chroma);
                        }
                        blended = (half3)scaled;
                    }
                }
                return half4(max(blended, 0.0h), 1.0h);
            }
            ENDHLSL
        }

        // Pass 2: P1 4-Edge-Band Directional Extractor (64x4 RT)
        // Row 0 = Top (left->right), Row 1 = Bottom (left->right), Row 2 = Left (bottom->top), Row 3 = Right (bottom->top)
        // Samples 4 inward taps spanning 1%..5% of the short side along each edge's inward normal!
        Pass
        {
            Name "EdgeBandExtract"
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment FragEdgeExtract
            #pragma multi_compile_instancing

            half4 FragEdgeExtract(Varyings IN) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(IN);
                float u = IN.uv.x;
                int row = (int)floor(IN.uv.y * 4.0);
                float aspect = max(_AspectRatio, 0.1);
                // Convert short-side inward fraction (1%..5%) into UV space for horizontal & vertical axes
                float invW = aspect >= 1.0 ? (1.0 / aspect) : 1.0;
                float invH = aspect >= 1.0 ? 1.0 : aspect;

                const float taps[4] = { 0.024, 0.064, 0.116, 0.176 };
                const float weights[4] = { 0.28, 0.30, 0.24, 0.18 };

                half3 acc = 0;
                [unroll]
                for (int i = 0; i < 4; i++)
                {
                    float d = taps[i];
                    float2 displayUV;
                    if (row == 0)      displayUV = float2(u, 1.0 - d * invH); // Top
                    else if (row == 1) displayUV = float2(u, d * invH);       // Bottom
                    else if (row == 2) displayUV = float2(d * invW, u);       // Left
                    else               displayUV = float2(1.0 - d * invW, u); // Right

                    float2 srcUV = ApplyDisplayUV(saturate(displayUV), _RotationDeg, _FlipY);
                    acc += SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, srcUV).rgb * (half)weights[i];
                }
                return half4(acc, 1.0h);
            }
            ENDHLSL
        }

        // Pass 3: P1 1D Along-Edge Gaussian-like Smooth (strictly along X within each edge row, zero cross-edge bleed!)
        Pass
        {
            Name "EdgeBandBlur1D"
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment FragEdgeBlur1D
            #pragma multi_compile_instancing

            half4 FragEdgeBlur1D(Varyings IN) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(IN);
                float dx = _MainTex_TexelSize.x * _TexelOffset;
                float y = IN.uv.y;

                half3 c = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, float2(IN.uv.x, y)).rgb * 0.24h;
                c += SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, float2(saturate(IN.uv.x - dx), y)).rgb * 0.20h;
                c += SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, float2(saturate(IN.uv.x + dx), y)).rgb * 0.20h;
                c += SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, float2(saturate(IN.uv.x - dx * 2.0), y)).rgb * 0.12h;
                c += SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, float2(saturate(IN.uv.x + dx * 2.0), y)).rgb * 0.12h;
                c += SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, float2(saturate(IN.uv.x - dx * 3.0), y)).rgb * 0.06h;
                c += SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, float2(saturate(IN.uv.x + dx * 3.0), y)).rgb * 0.06h;

                return half4(c, 1.0h);
            }
            ENDHLSL
        }

        Pass
        {
            Name "DisplayOrientedTint"
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment FragDisplay
            #pragma multi_compile_instancing
            half4 FragDisplay(Varyings IN) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(IN);
                return SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, ApplyDisplayUV(IN.uv, _RotationDeg, _FlipY));
            }
            ENDHLSL
        }
    }
}
