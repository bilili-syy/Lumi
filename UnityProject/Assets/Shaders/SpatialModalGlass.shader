Shader "PhotonVR/SpatialModalGlass"
{
    Properties
    {
        _TintColor ("Modal Glass Tint (RGB=Tint, A=TintWeight)", Color) = (0.072, 0.095, 0.125, 0.58)
        _RimColor ("Modal Specular Rim", Color) = (0.94, 0.97, 1.00, 0.44)
        _AspectRatio ("Panel Aspect (W/H)", Float) = 1.32
        _CornerRadius ("Corner Radius", Range(0.0, 0.5)) = 0.14
        _BorderWidth ("Border Width", Range(0.0, 0.06)) = 0.010
        _FresnelPower ("Fresnel Power", Range(1.0, 6.0)) = 2.6
        _UseBackdrop ("Use Modal Blur Backdrop (1=Card, 0=InnerControl)", Range(0.0, 1.0)) = 1.0
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Transparent"
            "Queue" = "Transparent+150"
            "RenderPipeline" = "UniversalPipeline"
        }

        Blend SrcAlpha OneMinusSrcAlpha
        ZWrite Off
        ZTest LEqual
        Cull Back

        Pass
        {
            Name "PhotonFrostedGlassModal"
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

            TEXTURE2D_X(_PhotonGlassModalBlurTex);
            float _PhotonGlassBackdropAvailable;
            float _PhotonGlassDebugMode;

            CBUFFER_START(UnityPerMaterial)
                half4 _TintColor;
                half4 _RimColor;
                float _AspectRatio;
                float _CornerRadius;
                float _BorderWidth;
                float _FresnelPower;
                float _UseBackdrop;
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

                float2 sheenVec = IN.uv - float2(0.16, 0.96);
                float sheen = exp(-dot(sheenVec * float2(1.1, 2.0), sheenVec * float2(1.1, 2.0)) * 2.2) * 0.055;
                float topLift = smoothstep(0.65, 1.0, IN.uv.y) * 0.028;
                float bottomShade = smoothstep(0.35, 0.0, IN.uv.y) * 0.022;

                float ndotv = saturate(dot(normalize(IN.normalWS), normalize(IN.viewDirWS)));
                float fresnel = pow(1.0 - ndotv, _FresnelPower) * 0.10;
                float pxWidth = max(_BorderWidth, aa * 1.45);
                float borderBand = _BorderWidth > 0.0005
                    ? smoothstep(-pxWidth - aa, -pxWidth * 0.25, dist) * bodyMask
                    : 0.0;
                float rimDir = lerp(0.45, 1.30, saturate(IN.uv.y * 0.8 + (1.0 - IN.uv.x) * 0.2));

                bool useRealBlur = (_UseBackdrop > 0.5) && (_PhotonGlassBackdropAvailable > 0.5) && (_PhotonGlassDebugMode < 0.5);
                if (useRealBlur)
                {
                    float2 screenUV = GetNormalizedScreenSpaceUV(IN.positionCS);
                    half3 blurred = SAMPLE_TEXTURE2D_X(_PhotonGlassModalBlurTex, sampler_LinearClamp, screenUV).rgb;
                    half lum = dot(blurred, half3(0.2126h, 0.7152h, 0.0722h));
                    blurred = max(half3(0.0h, 0.0h, 0.0h), lerp((half3)lum, blurred, 1.14h));

                    // Modals sit deeper (55%-72% tint mix) so big color blocks glow gently while video text NEVER bleeds through!
                    float brightProtect = smoothstep(0.22, 0.65, (float)lum) * 0.20;
                    float tintWeight = saturate(_TintColor.a + brightProtect);

                    half3 glassRGB = lerp(blurred, _TintColor.rgb, (half)tintWeight);
                    glassRGB += (half3)(sheen + topLift - bottomShade);
                    glassRGB += _RimColor.rgb * (half)(fresnel + borderBand * _RimColor.a * rimDir);
                    return half4(saturate(glassRGB), (half)bodyMask);
                }

                // Pure luminous perimeter rim mode (used by Scene Picker active card ring: zero solid interior fill!)
                if (_UseBackdrop < 0.5 && _TintColor.a < 0.005)
                {
                    half rimAlpha = (half)(borderBand * _RimColor.a);
                    return half4(_RimColor.rgb * (half)lerp(0.82, 1.15, IN.uv.y), rimAlpha);
                }

                // Inner modal buttons / Tint-Only comparison / MR Passthrough fallback
                float alphaOut = (_UseBackdrop < 0.5)
                    ? _TintColor.a
                    : ((_PhotonGlassDebugMode > 0.5 && _PhotonGlassDebugMode < 1.5) ? saturate(_TintColor.a * 0.92) : max(0.84, _TintColor.a));
                half3 baseCol = saturate(_TintColor.rgb + (half3)(sheen + topLift - bottomShade));
                half3 finalCol = baseCol + _RimColor.rgb * (half)(fresnel + borderBand * _RimColor.a * rimDir);
                return half4(finalCol, saturate((half)(alphaOut + borderBand * 0.16)) * (half)bodyMask);
            }
            ENDHLSL
        }
    }
}
