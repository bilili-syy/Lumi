Shader "PhotonVR/SpatialHandVisual"
{
    Properties
    {
        _PinchGlow ("Pinch Glow", Range(0, 1)) = 0
    }
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "Queue" = "Transparent" "RenderType" = "Transparent" }
        Pass
        {
            Name "HandGlass"
            Tags { "LightMode" = "UniversalForward" }
            Cull Back
            ZWrite Off
            ZTest LEqual
            Blend SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float _PinchGlow;
                float4 _WristWS, _PalmDirectionWS, _ThumbTipWS, _IndexTipWS;
            CBUFFER_END

            struct Attributes
            {
                float3 positionOS : POSITION;
                float3 normalOS : NORMAL;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };
            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                half3 normalWS : TEXCOORD0;
                half3 viewWS : TEXCOORD1;
                half2 mask : TEXCOORD2;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings vert(Attributes input)
            {
                Varyings output;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                float3 world = TransformObjectToWorld(input.positionOS);
                output.positionCS = TransformWorldToHClip(world);
                output.normalWS = TransformObjectToWorldNormal(input.normalOS);
                output.viewWS = GetWorldSpaceNormalizeViewDir(world);
                float along = dot(world - _WristWS.xyz, _PalmDirectionWS.xyz);
                float tip = min(distance(world, _ThumbTipWS.xyz), distance(world, _IndexTipWS.xyz));
                output.mask = half2(smoothstep(-0.004, 0.036, along), 1.0 - smoothstep(0.008, 0.032, tip));
                return output;
            }

            half4 frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                half facing = saturate(abs(dot(normalize(input.normalWS), normalize(input.viewWS))));
                half rim = (1.0h - facing) * (1.0h - facing);
                half pinch = (half)_PinchGlow * saturate(input.mask.y);
                half3 glass = lerp(half3(.48h, .71h, .90h), half3(.81h, .94h, 1.0h), rim);
                half3 color = lerp(glass, half3(.94h, .98h, 1.0h), pinch);
                half alpha = input.mask.x * (.08h + .64h * rim + .18h * pinch);
                return half4(color, saturate(alpha));
            }
            ENDHLSL
        }
    }
}
