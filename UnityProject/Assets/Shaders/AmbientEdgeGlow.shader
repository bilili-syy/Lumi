Shader "PhotonVR/AmbientEdgeGlow"
{
    Properties
    {
        _NearEdgeTex ("Smoothed Near 64x4 Edge Band", 2D) = "black" {}
        _FarEdgeTex ("Smoothed Far 64x4 Edge Band", 2D) = "black" {}
        _AspectRatio ("Display Aspect (W/H)", Float) = 0.5625
        _CornerRadius ("Corner Radius (Short-Edge Norm)", Range(0.0, 0.25)) = 0.042
        _FeatherWidth ("Shared Video Feather Width (Short-Edge Norm)", Range(0.0, 0.06)) = 0.016
        _MarginNorm ("Outer Glow Margin (Short-Edge Norm)", Range(0.08, 0.40)) = 0.24
        _TransitionVisibility ("Transition visibility", Range(0,1)) = 1
        _NearIntensity ("Near Glow Intensity", Range(0.0, 2.0)) = 0.82
        _FarIntensity ("Far Glow Intensity", Range(0.0, 2.0)) = 0.52
        _NearHalfWidth ("Near Half-Width (Short-Edge Norm)", Range(0.005, 0.08)) = 0.020
        _FarHalfWidth ("Far Half-Width (Short-Edge Norm)", Range(0.02, 0.16)) = 0.074
        _Saturation ("Neutral Saturation", Range(0.5, 1.5)) = 1.06
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Transparent"
            "Queue" = "Transparent-10"
            "RenderPipeline" = "UniversalPipeline"
        }

        // Optical Screen-Blend RGB (luminous light scatter: NEVER darkens bright sky behind the screen!)
        // paired with Porter-Duff Alpha accumulation for crisp MR Passthrough transparency
        Blend OneMinusDstColor One, One OneMinusSrcAlpha
        ZWrite Off
        Cull Back

        Pass
        {
            Name "AmbientEdgeGlowForward"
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
                float2 localShort : TEXCOORD0;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            float _IsUnderlayVideo, _PhotonIsMR;
            TEXTURE2D(_NearEdgeTex);
            SAMPLER(sampler_NearEdgeTex);
            TEXTURE2D(_FarEdgeTex);
            SAMPLER(sampler_FarEdgeTex);

            CBUFFER_START(UnityPerMaterial)
                float _AspectRatio;
                float _CornerRadius;
                float _FeatherWidth;
                float _MarginNorm;
                float _TransitionVisibility;
                float _NearIntensity;
                float _FarIntensity;
                float _NearHalfWidth;
                float _FarHalfWidth;
                float _Saturation;
            CBUFFER_END

            float RoundedBoxSDF(float2 p, float2 halfSize, float radius)
            {
                float2 q = abs(p) - halfSize + radius;
                return min(max(q.x, q.y), 0.0) + length(max(q, 0.0)) - radius;
            }

            half3 SampleFourEdgeBands(TEXTURE2D_PARAM(tex, samp), float2 p, float2 halfSize, float avgMix)
            {
                float uHoriz = saturate((p.x / max(halfSize.x * 2.0, 0.01)) + 0.5);
                float uVert  = saturate((p.y / max(halfSize.y * 2.0, 0.01)) + 0.5);

                half3 cTop    = SAMPLE_TEXTURE2D(tex, samp, float2(uHoriz, 0.125)).rgb;
                half3 cBottom = SAMPLE_TEXTURE2D(tex, samp, float2(uHoriz, 0.375)).rgb;
                half3 cLeft   = SAMPLE_TEXTURE2D(tex, samp, float2(uVert,  0.625)).rgb;
                half3 cRight  = SAMPLE_TEXTURE2D(tex, samp, float2(uVert,  0.875)).rgb;

                // Wide seamless corner transition zone (eliminates sharp diagonal jumps at all 4 corners)
                float cornerSpan = max(_CornerRadius, 0.24);
                float overX = abs(p.x) - (halfSize.x - cornerSpan);
                float overY = abs(p.y) - (halfSize.y - cornerSpan);
                float wx = pow(max(overX, 0.0) + 0.015, 1.6);
                float wy = pow(max(overY, 0.0) + 0.015, 1.6);
                float wSum = max(wx + wy, 0.0001);
                float blendX = wx / wSum;
                float blendY = wy / wSum;

                half3 sideX = p.x >= 0.0 ? cRight : cLeft;
                half3 sideY = p.y >= 0.0 ? cTop : cBottom;
                half3 directional = sideX * (half)blendX + sideY * (half)blendY;
                half3 avgEdge = (cTop + cBottom + cLeft + cRight) * 0.25h;
                return lerp(directional, avgEdge, (half)avgMix);
            }

            half3 SoftCompressAndSaturate(half3 col)
            {
                col = max(col, 0.0h);
                col = col / (1.0h + col * 0.35h);
                half luma = dot(col, half3(0.2126h, 0.7152h, 0.0722h));
                return max(0.0h, lerp((half3)luma, col, (half)_Saturation));
            }

            Varyings vert(Attributes IN)
            {
                Varyings OUT;
                UNITY_SETUP_INSTANCE_ID(IN);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(OUT);
                OUT.positionCS = TransformObjectToHClip(IN.positionOS.xyz);
                OUT.localShort = IN.uv;
                return OUT;
            }

            half4 frag(Varyings IN) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(IN);

                float aspect = max(_AspectRatio, 0.1);
                float2 scale = aspect >= 1.0 ? float2(aspect, 1.0) : float2(1.0, 1.0 / aspect);
                float2 halfSize = 0.5 * scale;
                float radius = clamp(_CornerRadius, 0.0, 0.45);

                float dist = RoundedBoxSDF(IN.localShort, halfSize, radius);

                // R4: Extend inner glow smoothly underneath the entire video feather zone [-_FeatherWidth .. 0],
                // hiding the inner taper strictly underneath the 100% opaque video interior -> zero dark trench!
                float innerFull = -max(_FeatherWidth, 0.003);
                float innerCut  = innerFull - 0.022;
                if (dist < innerCut || dist > _MarginNorm)
                {
                    discard;
                }

                // Eye-buffer light must start outside the hidden video surface (order -1).
                float underlapMask = _IsUnderlayVideo > .5
                    ? smoothstep(0.0, max(.003, fwidth(dist)), dist)
                    : smoothstep(innerCut, innerFull - 0.002, dist);
                float dOut = max(dist, 0.0);

                // Smooth outer zero before outer ring edge -> zero visible box outline
                float outerFade = smoothstep(_MarginNorm, _MarginNorm * 0.62, dOut);

                float nearFalloff = exp(-0.693147 * (dOut / max(_NearHalfWidth, 0.003))) * outerFade;
                float farFalloff  = exp(-0.693147 * (dOut / max(_FarHalfWidth, 0.01))) * outerFade;

                half3 nearCol = SoftCompressAndSaturate(SampleFourEdgeBands(TEXTURE2D_ARGS(_NearEdgeTex, sampler_NearEdgeTex), IN.localShort, halfSize, 0.38));
                half3 farCol  = SoftCompressAndSaturate(SampleFourEdgeBands(TEXTURE2D_ARGS(_FarEdgeTex, sampler_FarEdgeTex), IN.localShort, halfSize, 0.62));

                // Smooth luminance equalization: keeps dark scenes naturally quiet while making bright vs mid-tone edges emit evenly
                half nearLuma = max(dot(nearCol, half3(0.2126h, 0.7152h, 0.0722h)), max(nearCol.r, max(nearCol.g, nearCol.b)) * 0.80h);
                half farLuma  = max(dot(farCol,  half3(0.2126h, 0.7152h, 0.0722h)), max(farCol.r,  max(farCol.g,  farCol.b)) * 0.80h);
                half nearGain = (nearLuma > 0.001h) ? (pow(saturate(nearLuma), 0.55h) / nearLuma) : 0.0h;
                half farGain  = (farLuma  > 0.001h) ? (pow(saturate(farLuma),  0.55h) / farLuma)  : 0.0h;
                nearCol *= min(nearGain, 1.75h);
                farCol  *= min(farGain,  1.75h);

                float nearW = nearFalloff * _NearIntensity;
                float farW  = farFalloff  * _FarIntensity;
                float totalW = nearW + farW;
                half3 blendedCol = (nearCol * (half)nearW + farCol * (half)farW) / max((half)totalW, 0.0001h);

                float luma = dot(blendedCol, half3(0.2126h, 0.7152h, 0.0722h));
                float maxCh = max(blendedCol.r, max(blendedCol.g, blendedCol.b));
                float colorPresence = smoothstep(0.015, 0.20, max(luma, maxCh * 0.85));

                // Distance-governed premultiplied optical scatter: uniform silky halo across all 4 edges & corners, zero opaque paint cloud
                float visibility = colorPresence * underlapMask * outerFade;
                // Soft shoulder retains slider contrast above 100% without clipping the rim.
                float mrStrength = 1.0 - exp2(-2.1 * totalW);
                float glowStrength = lerp(saturate(totalW * .62), mrStrength, _PhotonIsMR) * visibility;
                float alpha = lerp(saturate(totalW * .56), mrStrength, _PhotonIsMR) * visibility;

                if (glowStrength <= 0.002 && alpha <= 0.002)
                {
                    discard;
                }

                return half4(saturate(blendedCol) * (half)glowStrength, (half)alpha) * (half)_TransitionVisibility;
            }
            ENDHLSL
        }
    }
}
