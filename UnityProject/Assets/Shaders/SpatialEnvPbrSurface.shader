Shader "PhotonVR/EnvPbrSurface"
{
    Properties
    {
        _BaseColor ("Base Color Tint", Color) = (1.0, 1.0, 1.0, 1.0)
        _BaseMap ("Base Albedo Map (2K PBR)", 2D) = "white" {}
        _BumpMap ("Normal Map (OpenGL)", 2D) = "bump" {}
        _BumpScale ("Normal Strength", Range(0.0, 2.0)) = 1.0
        _RoughMap ("Roughness Map", 2D) = "white" {}
        _Roughness ("Roughness Multiplier", Range(0.08, 1.0)) = 0.65
        _Metallic ("Metallic", Range(0.0, 1.0)) = 0.0
        _UvScale ("UV Tile Scale", Vector) = (1.0, 1.0, 0.0, 0.0)
        _AmbientSky ("Ambient Sky Fill", Color) = (0.04, 0.06, 0.11, 1.0)
        _AmbientGround ("Ambient Ground Fill", Color) = (0.025, 0.020, 0.018, 1.0)
        _KeyLightDir ("Key Light Dir (XYZ=Dir, W=Intensity)", Vector) = (0.35, 0.65, 0.55, 0.55)
        _KeyLightColor ("Key Light Color", Color) = (0.72, 0.80, 0.96, 1.0)
        _PointLightA ("Warm Accent Light A (XYZ=Pos, W=Radius)", Vector) = (-2.65, 0.52, 3.25, 4.8)
        _PointColorA ("Warm Accent Color A", Color) = (1.0, 0.58, 0.24, 1.35)
        _PointLightB ("Warm Accent Light B (XYZ=Pos, W=Radius)", Vector) = (2.78, 0.45, 3.38, 4.4)
        _PointColorB ("Warm Accent Color B", Color) = (1.0, 0.56, 0.22, 1.15)
        _CoveParams ("Perimeter Cove (X=HalfW, Y=CeilY, Z=FrontZ, W=Intensity)", Vector) = (3.45, 3.16, 3.92, 0.0)
        _CoveColor ("Perimeter Cove Glow Color", Color) = (1.0, 0.56, 0.20, 1.0)
        _EmissiveColor ("Local Emissive Accent", Color) = (0.0, 0.0, 0.0, 1.0)
        _VideoBounce ("Subtle Video Bounce Strength", Range(0.0, 0.25)) = 0.04
        _SnowCap ("Upward Snow Cap Blend", Range(0.0, 1.0)) = 0.0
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
            Name "EnvPbrSurfaceForward"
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
                float4 tangentOS  : TANGENT;
                float2 uv         : TEXCOORD0;
                half4  color      : COLOR; // Baked vertex AO in R, contact shadow in G, local accent mask in B
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv         : TEXCOORD0;
                float3 posLS      : TEXCOORD1;
                float3 normalLS   : TEXCOORD2;
                float3 tangentLS  : TEXCOORD3;
                float3 bitangentLS: TEXCOORD4;
                float3 viewDirLS  : TEXCOORD5;
                half4  color      : COLOR;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            TEXTURE2D(_BaseMap);
            SAMPLER(sampler_BaseMap);
            TEXTURE2D(_BumpMap);
            SAMPLER(sampler_BumpMap);
            TEXTURE2D(_RoughMap);
            SAMPLER(sampler_RoughMap);
            TEXTURE2D(_PhotonAmbientTex);
            SAMPLER(sampler_PhotonAmbientTex);
            float _PhotonAmbientStrength;

            CBUFFER_START(UnityPerMaterial)
                half4 _BaseColor;
                float _BumpScale;
                float _Roughness;
                float _Metallic;
                float4 _UvScale;
                half4 _AmbientSky;
                half4 _AmbientGround;
                float4 _KeyLightDir;
                half4 _KeyLightColor;
                float4 _PointLightA;
                half4 _PointColorA;
                float4 _PointLightB;
                half4 _PointColorB;
                float4 _CoveParams;
                half4 _CoveColor;
                half4 _EmissiveColor;
                float _VideoBounce;
                float _SnowCap;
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
                OUT.uv = IN.uv * _UvScale.xy + _UvScale.zw;
                // Evaluate room lighting in local/object space so aligning Env_* roots to the user's seated yaw keeps all lanterns, coves & floor bounces locked to the room!
                OUT.posLS = IN.positionOS.xyz;
                OUT.normalLS = IN.normalOS;
                float3 tanLS = IN.tangentOS.xyz;
                OUT.tangentLS = tanLS;
                OUT.bitangentLS = cross(IN.normalOS, tanLS) * (IN.tangentOS.w < 0.0 ? -1.0 : 1.0);
                OUT.viewDirLS = TransformWorldToObject(_WorldSpaceCameraPos) - IN.positionOS.xyz;
                OUT.color = IN.color;
                return OUT;
            }

            half3 EvalPointLight(float3 posWS, float3 N, float3 V, float4 lightPosRad, half4 lightColInt, half3 albedo, float rough, float metallic)
            {
                float radius = max(lightPosRad.w, 0.01);
                if (lightColInt.a <= 0.001h) return half3(0.0h, 0.0h, 0.0h);
                float3 toL = lightPosRad.xyz - posWS;
                float dist = length(toL);
                float3 L = toL / max(dist, 0.001);
                float atten = saturate(1.0 - dist / radius);
                atten = atten * atten / (1.0 + dist * dist * 0.42);

                float ndl = saturate(dot(N, L));
                float3 H = normalize(L + V);
                float ndh = saturate(dot(N, H));
                float specPow = lerp(96.0, 8.0, rough);
                float specNorm = lerp(0.55, 0.08, rough);
                float spec = pow(ndh, specPow) * specNorm * lerp(0.35, 1.0, metallic);

                half3 rad = lightColInt.rgb * (half)(lightColInt.a * atten);
                return rad * (albedo * (half)ndl + (half3)spec);
            }

            half4 frag(Varyings IN) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(IN);

                half3 albedo = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, IN.uv).rgb * _BaseColor.rgb;
                float roughSample = SAMPLE_TEXTURE2D(_RoughMap, sampler_RoughMap, IN.uv).r;
                float rough = clamp(roughSample * _Roughness, 0.10, 0.98);

                float3 nTS = UnpackNormalScale(SAMPLE_TEXTURE2D(_BumpMap, sampler_BumpMap, IN.uv), _BumpScale);
                float3x3 tbn = float3x3(normalize(IN.tangentLS), normalize(IN.bitangentLS), normalize(IN.normalLS));
                float3 N = normalize(mul(nTS, tbn));
                float3 V = normalize(IN.viewDirLS);

                // Optional moonlight snow-cap dusting on upward-facing boulder slopes
                if (_SnowCap > 0.01)
                {
                    float upMask = smoothstep(0.45, 0.85, N.y) * _SnowCap;
                    albedo = lerp(albedo, half3(0.54h, 0.62h, 0.76h), (half)upMask);
                    rough = lerp(rough, 0.72, upMask);
                }

                // Baked vertex AO + grounded contact shadow
                half ao = saturate(IN.color.r) * saturate(IN.color.g);

                // Hemisphere sky/ground ambient bounce
                float hemi = N.y * 0.5 + 0.5;
                half3 amb = lerp(_AmbientGround.rgb, _AmbientSky.rgb, (half)hemi) * albedo * ao;

                // Key directional light (window twilight / lunar moonlight)
                float3 Lkey = normalize(_KeyLightDir.xyz);
                float ndlKey = saturate(dot(N, Lkey));
                float3 Hkey = normalize(Lkey + V);
                float specKey = pow(saturate(dot(N, Hkey)), lerp(72.0, 10.0, rough)) * lerp(0.38, 0.05, rough);
                half3 keyDiff = _KeyLightColor.rgb * (half)(_KeyLightDir.w * ndlKey) * albedo * ao;
                half3 keySpec = _KeyLightColor.rgb * (half)(_KeyLightDir.w * specKey) * ao;

                // Two local warm accent lights (cabin lanterns / pier bollards)
                half3 ptA = EvalPointLight(IN.posLS, N, V, _PointLightA, _PointColorA, albedo, rough, _Metallic) * ao;
                half3 ptB = EvalPointLight(IN.posLS, N, V, _PointLightB, _PointColorB, albedo, rough, _Metallic) * ao;

                // Analytic warm architectural side-wall cove bounce (concentrated on left/right flanks, softly dimmed at front-center!)
                half3 coveWash = half3(0.0h, 0.0h, 0.0h);
                if (_CoveParams.w > 0.001)
                {
                    float dxL = abs(IN.posLS.x + _CoveParams.x);
                    float dxR = abs(IN.posLS.x - _CoveParams.x);
                    float dzF = abs(IN.posLS.z - _CoveParams.z);
                    float dy  = abs(IN.posLS.y - _CoveParams.y);
                    float dSide = sqrt(min(dxL, dxR) * min(dxL, dxR) + dy * dy);
                    float dFront = sqrt(dzF * dzF + dy * dy);
                    // Attenuate front cove contribution near screen center (x ~ 0) so video top remains calm & focused!
                    float centerDim = lerp(0.18, 0.72, smoothstep(0.6, 2.8, abs(IN.posLS.x)));
                    float sideFall = exp(-dSide * 1.25);
                    float frontFall = exp(-dFront * 1.55) * centerDim;
                    float coveMask = max(sideFall, frontFall) * (0.40 + 0.60 * saturate(-N.y * 0.6 + abs(N.x) * 0.5 + 0.30));
                    coveWash = _CoveColor.rgb * albedo * (half)(_CoveParams.w * coveMask) * ao;
                }

                // Subtle restrained video color bounce on nearby floor/deck surfaces
                half3 bounce = half3(0.0h, 0.0h, 0.0h);
                if (_VideoBounce > 0.001)
                {
                    float floorMask = saturate(N.y) * exp(-length(IN.posLS.xz - float2(0.0, 2.2)) * 0.38);
                    half3 vidCol = SAMPLE_TEXTURE2D(_PhotonAmbientTex, sampler_PhotonAmbientTex, float2(saturate(IN.posLS.x * 0.16 + 0.5), 0.18)).rgb;
                    bounce = vidCol * albedo * (half)(_VideoBounce * floorMask * _PhotonAmbientStrength * (1.0 - rough * 0.5));
                }

                half3 finalCol = amb + keyDiff + keySpec + ptA + ptB + coveWash + bounce + _EmissiveColor.rgb;
                return half4(finalCol * (half)saturate(_EnvAlpha) * _PhotonEnvExposure, 1.0h);
            }
            ENDHLSL
        }
    }
}
