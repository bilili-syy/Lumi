Shader "PhotonVR/SpatialVideoScreen"
{
    Properties
    {
        _MainTex ("Video Texture", 2D) = "black" {}
        _AspectRatio ("Display Aspect (W/H)", Float) = 0.5625
        _CornerRadius ("Corner Radius (Short-Edge Norm)", Range(0.0, 0.25)) = 0.042
        _EdgeSoftness ("Min AA Softness", Range(0.0005, 0.01)) = 0.0018
        _FeatherWidth ("Edge Feather Width (Picture-Height Norm, Photon)", Range(0.0, 0.12)) = 0.042
        _RotationDeg ("Rotation Metadata (0/90/180/270)", Float) = 0
        _FlipY ("Vertical Flip (0 or 1)", Float) = 0
        _Brightness ("Brightness", Range(0.0, 1.5)) = 1.0
        _FadeAlpha ("Fade Alpha", Range(0.0, 1.0)) = 1.0
        _Sharpness ("Sharpness", Range(0.0, 1.0)) = 0.38
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Transparent"
            "Queue" = "Transparent"
            "RenderPipeline" = "UniversalPipeline"
        }

        // R4: True Porter-Duff coverage accumulation in Alpha channel (One OneMinusSrcAlpha)
        // prevents alpha-squaring dark dips over transparent Alpha=0 MR Passthrough!
        Blend SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha
        ZWrite Off
        Cull Back

        Pass
        {
            Name "SpatialVideoScreenForward"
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

            TEXTURE2D(_MainTex);
            SAMPLER(sampler_MainTex);

            CBUFFER_START(UnityPerMaterial)
                float _AspectRatio;
                float _CornerRadius;
                float _EdgeSoftness;
                float _FeatherWidth;
                float _RotationDeg;
                float _FlipY;
                float _Brightness;
                float _FadeAlpha;
                float _Sharpness;
            CBUFFER_END

            float4 _MainTex_TexelSize;

            // R16 globals driven by PhotonFeatherState
            float _PhotonImmersive;
            float _PhotonFeatherSoftness;

            float RoundedBoxSDF(float2 p, float2 halfSize, float radius)
            {
                float2 q = abs(p) - halfSize + radius;
                return min(max(q.x, q.y), 0.0) + length(max(q, 0.0)) - radius;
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

            // 5-tap AMD FidelityFX CAS (Contrast-Adaptive Sharpening)
            half3 SampleVideoCAS(float2 uv, float sharpness)
            {
                half3 e = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, uv).rgb;
                if (sharpness <= 0.001)
                {
                    return e;
                }

                float2 texel = _MainTex_TexelSize.xy;
                if (texel.x <= 0.0 || texel.y <= 0.0)
                {
                    return e;
                }

                float2 minUV = texel * 0.5;
                float2 maxUV = 1.0 - minUV;

                half3 b = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, clamp(uv + float2(0.0, -texel.y), minUV, maxUV)).rgb;
                half3 d = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, clamp(uv + float2(-texel.x, 0.0), minUV, maxUV)).rgb;
                half3 f = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, clamp(uv + float2(texel.x, 0.0), minUV, maxUV)).rgb;
                half3 h = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, clamp(uv + float2(0.0, texel.y), minUV, maxUV)).rgb;

                float3 mnRGB = min(min(min((float3)d, (float3)e), min((float3)f, (float3)b)), (float3)h);
                float3 mxRGB = max(max(max((float3)d, (float3)e), max((float3)f, (float3)b)), (float3)h);

                float3 rcpMRGB = rcp(max(mxRGB, 0.0001));
                float3 ampRGB = sqrt(saturate(min(mnRGB, 1.0 - mxRGB) * rcpMRGB));

                float peak = -lerp(0.0, 0.2, saturate(sharpness));
                float3 wRGB = ampRGB * peak;

                float3 rcpWeightRGB = rcp(1.0 + 4.0 * wRGB);
                float3 outRGB = saturate((((float3)b + (float3)d + (float3)f + (float3)h) * wRGB + (float3)e) * rcpWeightRGB);
                return (half3)outRGB;
            }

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

                // Short-edge normalized coordinates (short side = 1.0), interior d < 0
                float aspect = max(_AspectRatio, 0.1);
                float2 scale = aspect >= 1.0 ? float2(aspect, 1.0) : float2(1.0, 1.0 / aspect);
                float2 p = (IN.uv - 0.5) * scale;
                float2 halfSize = 0.5 * scale;
                float radius = clamp(_CornerRadius, 0.0, 0.45);

                float d = RoundedBoxSDF(p, halfSize, radius);
                float aa = max(fwidth(d), _EdgeSoftness * 0.5);
                float coverage = 1.0 - smoothstep(-aa, aa, d);

                // R16: Photon-style alpha-only feather. No coloured halo: the picture itself dissolves.
                // Distances are re-expressed in picture-height units (Photon's convention), so
                // _FeatherWidth = 0.042 means 4.2% of the picture height.
                if (_FeatherWidth > 0.0001)
                {
                    // Photon's normal-mode curve (K = 16, Q = 0.4). The edge-softness setting scales the
                    // width 0.6x / 0.8x / 1x; an idle HUD widens it a further 1.6x (immersive).
                    float dist = d / max(scale.y, 0.0001);
                    float immersive = saturate(_PhotonImmersive);
                    float softness = saturate(_PhotonFeatherSoftness);
                    float width = max(_FeatherWidth, 0.001) * lerp(0.6, 1.0, softness) * lerp(1.0, 1.6, immersive);

                    // Shape term: quartic ease from the edge inwards.
                    float g = 1.0 - saturate(-dist / width);
                    float g3 = g * g * g;
                    float shape = 1.0 - (4.0 * g3 - 3.0 * g3 * g);

                    // Intensity term: parabolic shoulder inside, hyperbolic tail outside.
                    const float q = 0.4;
                    float k = 16.0 * 0.084 / width;
                    float knee = -2.0 * q / (k * (1.0 - q));
                    float n = k * dist * (1.0 - q) + 2.0 * q;
                    float intensity = saturate(dist > 0.0 ? (1.0 - q) / (1.0 + k * dist)
                        : (dist < knee ? 1.0 : 1.0 - n * n / (4.0 * q)));

                    float leak = (1.0 - shape) * intensity;
                    coverage *= saturate(shape * intensity / max(1.0 - leak, 0.001));
                }

                if (coverage <= 0.001)
                {
                    discard;
                }

                float2 sampleUV = ApplyDisplayUV(IN.uv, _RotationDeg, _FlipY);
                half3 videoCol = SampleVideoCAS(sampleUV, _Sharpness) * (half)_Brightness;

                return half4(videoCol, (half)(coverage * _FadeAlpha));
            }
            ENDHLSL
        }
    }
}
