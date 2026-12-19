Shader "PhotonVR/EnvSkyboxPanorama"
{
    Properties
    {
        _MainTex ("4K Graded Equirectangular Panorama", 2D) = "black" {}
        _Exposure ("Exposure", Range(0.1, 2.0)) = 1.0
        _HorizonTint ("Subtle Horizon Fog Tint", Color) = (0.04, 0.06, 0.11, 0.0)
        _HorizonHeight ("Horizon Fog Height", Range(0.01, 0.4)) = 0.08
        _YawOffset ("Yaw Offset (Radians)", Float) = 0.0
        _SunsetGlow ("Subtle Warm Right-Horizon Afterglow", Color) = (0.0, 0.0, 0.0, 0.0)
        _EnvAlpha ("Environment Transition Exposure", Range(0.0, 1.0)) = 1.0
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Opaque"
            "Queue" = "Geometry+10"
            "RenderPipeline" = "UniversalPipeline"
        }

        ZWrite On
        ZTest LEqual
        Cull Front

        Pass
        {
            Name "EnvSkyboxPanoramaForward"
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
                float3 dirOS      : TEXCOORD0;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            TEXTURE2D(_MainTex);
            SAMPLER(sampler_MainTex);

            CBUFFER_START(UnityPerMaterial)
                float _Exposure;
                half4 _HorizonTint;
                float _HorizonHeight;
                float _YawOffset;
                half4 _SunsetGlow;
                float _EnvAlpha;
            CBUFFER_END

            Varyings vert(Attributes IN)
            {
                Varyings OUT;
                UNITY_SETUP_INSTANCE_ID(IN);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(OUT);
                float3 posWS = TransformObjectToWorld(IN.positionOS.xyz);
                OUT.positionCS = TransformWorldToHClip(posWS);
                OUT.dirOS = IN.positionOS.xyz;
                return OUT;
            }

            half4 frag(Varyings IN) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(IN);
                float3 d = normalize(IN.dirOS);
                float phi = atan2(d.x, d.z) + _YawOffset;
                float u = frac(phi / (2.0 * PI) + 0.5);
                float v = clamp(asin(clamp(d.y, -0.9995, 0.9995)) / PI + 0.5, 0.002, 0.998);

                half3 sky = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, float2(u, v)).rgb * (half)_Exposure;
                float horizonMask = exp(-abs(d.y) / max(_HorizonHeight, 0.01)) * _HorizonTint.a;
                sky = lerp(sky, _HorizonTint.rgb, (half)horizonMask);
                if (_SunsetGlow.a > 0.001h)
                {
                    // Gentle warm twilight right-horizon glow (balances cool twilight blue on left with warm amber-rose on right)
                    float rightMask = smoothstep(-0.15, 0.72, d.x) * smoothstep(-0.08, 0.06, d.y) * exp(-max(d.y - 0.04, 0.0) * 3.8);
                    sky += _SunsetGlow.rgb * (half)(rightMask * _SunsetGlow.a);
                }
                return half4(sky * (half)saturate(_EnvAlpha), 1.0h);
            }
            ENDHLSL
        }
    }
}
