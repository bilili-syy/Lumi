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
        _StereoLayout ("Stereo layout", Float) = 1
        _SwapEyes ("Swap eyes", Float) = 0
        _MatteTex ("Portrait Matte (R8)", 2D) = "white" {}
        _PortraitReliefTex ("Portrait Relief (R8)", 2D) = "black" {}
        _PortraitReliefDiopter ("Portrait Relief (1/m)", Float) = 0.0
        _PortraitReliefMeters ("Portrait Relief Override (m)", Float) = 0.0
        _DepthEyeLocalPos ("Viewer Eye Local Pos", Vector) = (0, 0, -2, 0)
        _MatteStrength ("Portrait Matting Strength", Range(0.0, 1.0)) = 0.0
        _MatteEdgeRange ("Matte Edge Remap", Vector) = (0.08, 0.92, 0, 0)
        _DepthTex ("Depth Near Map", 2D) = "gray" {}
        _Depth2D3DStrength ("2D-to-3D Strength", Range(0.0, 1.5)) = 0.0
        _DepthMaxRecessMeters ("Maximum Depth Recess (m)", Float) = 1.45
        _DepthConvergence ("2D-to-3D Convergence", Range(0.0, 1.0)) = 0.50
        _DepthRotated ("Depth Rotated 90", Float) = 0.0
        _DepthDebugView ("2D-to-3D Debug View", Float) = 0.0
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Transparent"
            "Queue" = "Transparent"
            "RenderPipeline" = "UniversalPipeline"
        }

        HLSLINCLUDE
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
            TEXTURE2D(_MatteTex);
            SAMPLER(sampler_MatteTex);
            TEXTURE2D(_PortraitReliefTex);
            SAMPLER(sampler_PortraitReliefTex);
            TEXTURE2D(_DepthTex);
            SAMPLER(sampler_DepthTex);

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
                float _StereoLayout, _SwapEyes;
                float _Depth2D3DStrength;
                float _DepthMaxRecessMeters;
                float _DepthConvergence;
                float _DepthRotated;
                float _DepthDebugView;
                float _MatteStrength;
                float _PortraitReliefDiopter;
                float _PortraitReliefMeters;
                float4 _DepthEyeLocalPos;
                float4 _MatteEdgeRange;
            CBUFFER_END

            float4 _MainTex_TexelSize;
            float4 _DepthTex_TexelSize;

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

            #define PHOTON_DEPTH_3D_ENABLED 1
            #include "SpatialVideoSampling.hlsl"

            Varyings vert(Attributes IN)
            {
                Varyings OUT;
                UNITY_SETUP_INSTANCE_ID(IN);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(OUT);
                OUT.positionCS = TransformObjectToHClip(PhotonDisplaceVertexOS(IN.positionOS.xyz, IN.uv));
                OUT.uv = IN.uv;
                return OUT;
            }

            float ScreenCoverage(float2 uv)
            {
                // Short-edge normalized coordinates (short side = 1.0), interior d < 0
                float aspect = max(_AspectRatio, 0.1);
                float2 scale = aspect >= 1.0 ? float2(aspect, 1.0) : float2(1.0, 1.0 / aspect);
                float2 p = (uv - 0.5) * scale;
                float2 halfSize = 0.5 * scale;
                float radius = clamp(_CornerRadius, 0.0, 0.45);

                float d = RoundedBoxSDF(p, halfSize, radius);
                float aa = max(fwidth(d), _EdgeSoftness * 0.5);
                float coverage = 1.0 - smoothstep(-aa, aa, d);

                // R16: Photon-style alpha-only feather. No coloured halo: the picture itself dissolves.
                // Distances are re-expressed in picture-height units (Photon's convention), so
                // _FeatherWidth = 0.042 means 4.2% of the picture height.
                if (_MatteStrength > 0.001 && _StereoLayout < 1.5)
                {
                    float2 sourceUV = ApplyDisplayUV(uv, _RotationDeg, _FlipY);
                    float2 px = min(sourceUV, 1.0 - sourceUV) * _MainTex_TexelSize.zw;
                    coverage *= smoothstep(0.0, 3.0, min(px.x, px.y));
                }
                else if (_FeatherWidth > 0.0001)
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

                return coverage;
            }
        ENDHLSL

        // URP draws SRPDefaultUnlit before UniversalForward in its transparent object pass.
        Pass
        {
            Name "SpatialVideoDepthPrepass"
            Tags { "LightMode" = "SRPDefaultUnlit" }
            ColorMask 0
            ZWrite On
            ZTest LEqual
            Cull Back

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex vertDepth
            #pragma fragment fragDepth
            #pragma multi_compile_instancing

            Varyings vertDepth(Attributes IN)
            {
                if ((_Depth2D3DStrength <= 0.0005 && _MatteStrength <= 0.001) ||
                    _StereoLayout >= 1.5 || _DepthDebugView >= 0.5 || _FadeAlpha <= 0.001)
                {
                    Varyings OUT;
                    UNITY_SETUP_INSTANCE_ID(IN);
                    UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(OUT);
                    OUT.positionCS = float4(0, 0, 0, 1);
                    OUT.uv = IN.uv;
                    return OUT;
                }
                return vert(IN);
            }

            half4 fragDepth(Varyings IN) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(IN);
                float coverage = ScreenCoverage(IN.uv);
                clip(coverage - 0.95);
                if (_MatteStrength > 0.001) clip(PhotonPortraitMatte(IN.uv) - 0.90);
                return 0;
            }
            ENDHLSL
        }

        Pass
        {
            Name "SpatialVideoScreenForward"
            Tags { "LightMode" = "UniversalForward" }
            Blend SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha
            ZWrite Off
            ZTest LEqual
            Cull Back

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing

            half4 frag(Varyings IN) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(IN);
                float coverage = ScreenCoverage(IN.uv);
                if (coverage <= 0.001)
                {
                    discard;
                }

                half3 videoCol;
                float2 matteUV = IN.uv;
                bool allowSynthetic2D3D = _StereoLayout < 1.5;
                if (allowSynthetic2D3D && _DepthDebugView > 0.5 && _DepthDebugView < 1.5)
                {
                    float near01 = PhotonDepthSampleNearRaw(IN.uv);
                    videoCol = PhotonDepthHeatmap(near01) * (half)_Brightness;
                }
                else if (allowSynthetic2D3D && _DepthDebugView >= 1.5)
                {
                    float eye = IN.uv.x >= 0.5 ? 1.0 : 0.0;
                    float2 subUV = float2(frac(IN.uv.x * 2.0), IN.uv.y);
                    float2 warpedDisplayUV = _Depth2D3DStrength > 0.0005
                        ? PhotonDepthPreviewUV(subUV, eye)
                        : subUV;
                    matteUV = warpedDisplayUV;
                    float2 sampleUV = ApplyDisplayUV(warpedDisplayUV, _RotationDeg, _FlipY);
                    float2 contSampleUV = ApplyDisplayUV(float2(IN.uv.x * 2.0, IN.uv.y), _RotationDeg, _FlipY);
                    videoCol = PhotonVideoCAS(sampleUV, ddx(contSampleUV), ddy(contSampleUV), _Sharpness) * (half)_Brightness;
                }
                else
                {
                    float2 sampleUV = ApplyDisplayUV(IN.uv, _RotationDeg, _FlipY);
                    videoCol = PhotonVideoCAS(sampleUV, ddx(sampleUV), ddy(sampleUV), _Sharpness) * (half)_Brightness;
                }

                UNITY_BRANCH
                if (_MatteStrength > 0.001 && _StereoLayout < 1.5)
                {
                    float matteAlpha = PhotonPortraitMatte(matteUV);
                    coverage *= lerp(1.0, matteAlpha, _MatteStrength);
                    if (coverage <= 0.001) discard;
                }
                return half4(videoCol, (half)(coverage * _FadeAlpha));
            }
            ENDHLSL
        }
    }
}
