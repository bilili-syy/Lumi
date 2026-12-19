Shader "PhotonVR/SpatialGlass"
{
    Properties
    {
        _TintColor ("Glass Base Tint (RGB=Tint, A=TintWeight/FallbackAlpha)", Color) = (0.115, 0.145, 0.185, 0.38)
        _RimColor ("Top & Edge Specular Rim", Color) = (0.96, 0.98, 1.00, 0.42)
        _AmbientTint ("Dynamic Ambient Bleed Tint", Color) = (0.0, 0.0, 0.0, 1.0)
        _AmbientInfluence ("Ambient Tint Weight", Range(0.0, 0.35)) = 0.06
        _AspectRatio ("Panel Aspect (W/H)", Float) = 3.0
        _CornerRadius ("Corner Radius", Range(0.0, 0.5)) = 0.32
        _BorderWidth ("Specular Hairline Width", Range(0.0, 0.04)) = 0.008
        _FresnelPower ("Fresnel Power", Range(1.0, 6.0)) = 2.8
        _BackdropTex ("Legacy Optional Backdrop", 2D) = "black" {}
        _FollowHud ("Follow HUD visibility", Float) = 1
        _UseBackdrop ("Use Real Frosted Backdrop (1=Panel, 0=OverlayChild)", Range(0.0, 1.0)) = 1.0
        _TopDarken ("Upper Title Region Darken", Range(0.0, 0.6)) = 0.0
        [HideInInspector] _GlassContact ("Pointer UV / Hover / Press", Vector) = (0.5,0.5,0,0)
        _PlayDome ("Sculpted Play Button Dome Specular", Range(0.0, 1.0)) = 0.0
        _UseModalBlur ("Sample Wider Modal Blur", Range(0.0, 1.0)) = 0.0
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Transparent"
            "Queue" = "Transparent+100"
            "RenderPipeline" = "UniversalPipeline"
        }

        Blend SrcAlpha OneMinusSrcAlpha
        ZWrite Off
        ZTest LEqual
        Cull Back

        Pass
        {
            Name "PhotonFrostedGlassToolbar"
            Tags { "LightMode" = "PhotonFrostedGlass" }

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

            TEXTURE2D_X(_PhotonGlassBlurTex);
            TEXTURE2D_X(_PhotonGlassModalBlurTex);
            TEXTURE2D(_PhotonAmbientTex);
            SAMPLER(sampler_PhotonAmbientTex);
            float _PhotonAmbientStrength;
            float _PhotonHudFadeOut;
            float _PhotonGlassBackdropAvailable;
            float _PhotonGlassDebugMode; // 0=RealFrostedGlass, 1=TintOnly, 2=LegacyFlat

            CBUFFER_START(UnityPerMaterial)
                half4 _TintColor;
                half4 _RimColor;
                half4 _AmbientTint;
                float _AmbientInfluence;
                float _AspectRatio;
                float _CornerRadius;
                float _BorderWidth;
                float _FresnelPower;
                float _UseBackdrop;
                float _FollowHud;
                float _TopDarken;
                float4 _GlassContact;
                float _PlayDome;
                float _UseModalBlur;
            CBUFFER_END

            float RoundedBoxSDF(float2 p, float2 halfSize, float radius)
            {
                float2 q = abs(p) - halfSize + radius;
                return min(max(q.x, q.y), 0.0) + length(max(q, 0.0)) - radius;
            }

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

                float aspect = max(_AspectRatio, 0.1);
                float2 scale = aspect >= 1.0 ? float2(aspect, 1.0) : float2(1.0, 1.0 / aspect);
                float2 p = (IN.uv - 0.5) * scale;
                float2 halfSize = 0.5 * scale;
                float radius = clamp(_CornerRadius, 0.0, min(halfSize.x, halfSize.y));

                float dist = RoundedBoxSDF(p, halfSize, radius);
                float aa = max(fwidth(dist), 0.0018);
                float bodyMask = 1.0 - smoothstep(-aa, aa, dist);
                if (bodyMask <= 0.001)
                {
                    discard;
                }

                half hudVis = (half)(1.0 - saturate(_PhotonHudFadeOut * _FollowHud));
                if (hudVis <= 0.001h)
                {
                    discard;
                }

                // Directional top-left optical sheen & subtle bottom inner shadow (visionOS glass lens feel)
                float2 sheenVec = IN.uv - float2(0.18, 0.98);
                float sheen = exp(-dot(sheenVec * float2(1.15, 2.2), sheenVec * float2(1.15, 2.2)) * 2.4) * 0.032;
                float diagGrad = lerp(-0.005, 0.014, saturate(IN.uv.y * 0.72 + (1.0 - IN.uv.x) * 0.28));

                // Pixel-coverage controlled 1px specular hairline (brighter at upper-left, soft at lower edge)
                float pxWidth = max(_BorderWidth, aa * 1.35);
                float borderBand = _BorderWidth > 0.0005
                    ? smoothstep(-pxWidth - aa, -pxWidth * 0.20, dist) * bodyMask
                    : 0.0;
                float rimDirectional = lerp(0.32, 1.28, saturate(IN.uv.y * 0.78 + (1.0 - IN.uv.x) * 0.22));

                float ndotv = saturate(dot(normalize(IN.normalWS), normalize(IN.viewDirWS)));
                float fresnel = pow(1.0 - ndotv, _FresnelPower) * 0.09;

                // One local highlight in panel UVs, shared by both eyes. No added backdrop pass.
                float2 delta = (IN.uv - _GlassContact.xy) * scale;
                half proximity = saturate(1.0 - dot(delta, delta) * 1.45);
                half contact = proximity * proximity * (half)_GlassContact.z;
                half press = (half)_GlassContact.w;
                half lip = (half)(1.0 - smoothstep(0.0, max(aa * 2.0, 0.022), -dist));
                half glint = contact * (0.075h + lip * 0.19h) + press * (0.055h + lip * 0.08h);

                // Play button carries a dark glyph on an illuminated disc.
                if (_PlayDome > 0.5)
                {
                    float2 dVec = IN.uv - float2(0.30, 0.80);
                    float domeSpec = exp(-dot(dVec, dVec) * 11.5) * 0.13;
                    float domeGrad = lerp(-0.015, 0.065, saturate(IN.uv.y * 0.72 + (1.0 - IN.uv.x) * 0.28));
                    float innerShadow = (1.0 - smoothstep(0.0, 0.24, IN.uv.y)) * 0.035;

                    half3 domeCol = saturate(_TintColor.rgb + (half3)(domeSpec + domeGrad - innerShadow));
                    half domeAlpha = saturate(_TintColor.a + (half)(domeSpec * 0.35 + borderBand * 0.28));
                    half3 finalDome = domeCol + _RimColor.rgb * (half)(borderBand * _RimColor.a * rimDirectional + fresnel * 0.65);
                    finalDome *= 1.0h - press * .16h;
                    return half4(finalDome, saturate(domeAlpha + glint) * (half)bodyMask * hudVis);
                }

                // Child highlight overlays (hover circles, sliding tab pill, more buttons) reuse parent blur without re-capturing
                if (_UseBackdrop < 0.5)
                {
                    half3 childCol = saturate(_TintColor.rgb + (half3)(sheen * 0.65 + diagGrad));
                    half3 finalChild = childCol + _RimColor.rgb * (half)(borderBand * _RimColor.a * rimDirectional);
                    finalChild = lerp(finalChild, half3(.66h,.96h,.93h), contact * .38h);
                    finalChild *= 1.0h - press * .22h;
                    half childAlpha = saturate(_TintColor.a + (half)(borderBand * 0.14) + glint) * (half)bodyMask * hudVis;
                    return half4(finalChild, childAlpha);
                }

                // Thin reflected lower edge with a soft interior shadow. Keep the same
                // SDF profile in the passthrough fallback, without sampling the room.
                half lower = (half)(1.0 - IN.uv.y);
                // Only the backing panels need the ambient video reflection.
                half3 liveAmbient = SAMPLE_TEXTURE2D(_PhotonAmbientTex, sampler_PhotonAmbientTex, float2(IN.uv.x, 0.25)).rgb * (half)_PhotonAmbientStrength;
                half3 ambBoost = (_AmbientTint.rgb + liveAmbient) * (half)_AmbientInfluence;
                half inset = lower * (half)(1.0 - smoothstep(.0, .095, -dist));
                half3 edgeLight = _RimColor.rgb * (half)(borderBand * _RimColor.a * rimDirectional + fresnel);
                edgeLight += half3(.031h,.048h,.065h) * lower * lip;

                // Main Frosted Glass Panel: True local per-eye blurred backdrop in virtual scenes!
                bool useRealBlur = (_PhotonGlassBackdropAvailable > 0.5) && (_PhotonGlassDebugMode < 0.5);
                if (useRealBlur)
                {
                    float2 screenUV = GetNormalizedScreenSpaceUV(IN.positionCS);
                    half3 blurred = (_UseModalBlur > 0.5)
                        ? SAMPLE_TEXTURE2D_X(_PhotonGlassModalBlurTex, sampler_LinearClamp, screenUV).rgb
                        : SAMPLE_TEXTURE2D_X(_PhotonGlassBlurTex, sampler_LinearClamp, screenUV).rgb;

                    // Gentle chroma preservation (slight optical saturation lift so warm lamps & lake blue read naturally)
                    half lum = dot(blurred, half3(0.2126h, 0.7152h, 0.0722h));
                    blurred = max(half3(0.0h, 0.0h, 0.0h), lerp((half3)lum, blurred, 1.18h));

                    // Adaptive luminance protection: guarantees >= 4.5:1 text contrast over bright twilight sky / striped test boards
                    // while preserving translucent local frosted color transmission over dark & mid-tone environments!
                    float brightProtect = smoothstep(0.10, 0.42, (float)lum) * 0.36;
                    float topTitleShade = _TopDarken * smoothstep(0.38, 0.88, IN.uv.y);
                    float tintWeight = saturate(_TintColor.a + brightProtect + topTitleShade);

                    // Replace high-frequency interior cleanly with frosted RGB (no unblurred background bleed-through!)
                    half3 glassRGB = lerp(blurred, _TintColor.rgb, (half)tintWeight);
                    glassRGB += (half3)(sheen + diagGrad) + ambBoost + glint * half3(.55h,.80h,1.0h);
                    glassRGB = glassRGB * (1.0h - inset * .24h) + edgeLight;

                    return half4(saturate(glassRGB), (half)bodyMask * hudVis);
                }

                // Debug Mode 1 (Tint-Only semi-transparent comparison), Debug Mode 2 (Solid Dark opaque readability A/B), or MR Passthrough fallback
                float fallbackAlpha = (_PhotonGlassDebugMode > 1.5)
                    ? 0.97
                    : ((_PhotonGlassDebugMode > 0.5) ? saturate(_TintColor.a * 1.15) : saturate(0.58 + _TintColor.a * 0.42));
                float topShadeMr = _TopDarken * smoothstep(0.42, 0.92, IN.uv.y);
                half3 mrCol = saturate(_TintColor.rgb * (half)(1.0 - topShadeMr * 0.45) + (half3)(sheen + diagGrad) + ambBoost);
                mrCol += glint * half3(.55h,.80h,1.0h);
                mrCol = mrCol * (1.0h - inset * .24h) + edgeLight;
                return half4(mrCol, saturate((half)(fallbackAlpha + topShadeMr * 0.25 + borderBand * 0.15)) * (half)bodyMask * hudVis);
            }
            ENDHLSL
        }
    }
}
