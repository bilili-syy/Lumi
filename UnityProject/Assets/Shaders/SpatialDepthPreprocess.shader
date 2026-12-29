Shader "PhotonVR/SpatialDepthPreprocess"
{
    Properties
    {
        _MainTex ("Video Texture", 2D) = "black" {}
        _RotationDeg ("Rotation Metadata (0/90/180/270)", Float) = 0
        _FlipY ("Vertical Flip (0 or 1)", Float) = 0
        _PreprocessFlipY ("Normalize GPU readback rows", Float) = 0
        _RotatePortrait ("Rotate Portrait 90 (0 or 1)", Float) = 0
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Opaque"
            "Queue" = "Geometry"
            "RenderPipeline" = "UniversalPipeline"
        }

        Cull Off
        ZWrite Off
        ZTest Always

        Pass
        {
            Name "SpatialDepthPreprocessBlit"
            Tags { "LightMode" = "UniversalForward" }

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_local_fragment _ _CALIBRATION_MODE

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
                float _RotationDeg;
                float _FlipY;
                float _RotatePortrait;
                float _PreprocessFlipY;
            CBUFFER_END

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

            Varyings vert(Attributes IN)
            {
                Varyings OUT;
                UNITY_SETUP_INSTANCE_ID(IN);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(OUT);
                OUT.positionCS = TransformObjectToHClip(IN.positionOS.xyz);
                // Normalize the RT row axis before portrait packing swaps the axes.
                OUT.uv = IN.uv;
                if (_PreprocessFlipY > 0.5) OUT.uv.y = 1.0 - OUT.uv.y;
                return OUT;
            }

            half4 frag(Varyings IN) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(IN);
#if defined(_CALIBRATION_MODE)
                return IN.uv.y > 0.5 ? half4(1, 1, 1, 1) : half4(0, 0, 0, 1);
#else

                // For portrait videos, pack the upright 9:16 frame across the landscape 320x192 RT:
                // output landscape UV m=(mx,my) samples upright display UV d=(my, 1-mx).
                float2 displayUV = (_RotatePortrait > 0.5)
                    ? float2(IN.uv.y, 1.0 - IN.uv.x)
                    : IN.uv;

                float2 sampleUV = ApplyDisplayUV(displayUV, _RotationDeg, _FlipY);
                half3 rgb = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, saturate(sampleUV)).rgb;
                return half4(rgb, 1.0h);
#endif
            }
            ENDHLSL
        }
    }
}
