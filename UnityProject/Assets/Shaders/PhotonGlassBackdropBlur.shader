Shader "Hidden/PhotonVR/GlassBackdropBlur"
{
    Properties
    {
        _BlurOffset ("Blur Offset Texels", Float) = 1.5
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Opaque"
            "RenderPipeline" = "UniversalPipeline"
        }

        ZTest Always
        ZWrite Off
        Cull Off

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"

        float _BlurOffset;
        float4 _PhotonBlurTexelSize;

        half4 SampleSource(float2 uv)
        {
            float2 clamped = clamp(uv, float2(0.001, 0.001), float2(0.999, 0.999));
            return SAMPLE_TEXTURE2D_X_LOD(_BlitTexture, sampler_LinearClamp, clamped, 0);
        }

        // Pass 0: Smooth 4-tap bilinear tent downsample (camera color -> 1/4 res)
        half4 FragDownsample(Varyings IN) : SV_Target
        {
            UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(IN);
            float2 uv = IN.texcoord;
            float2 d = _PhotonBlurTexelSize.xy * 1.25;
            half4 c = SampleSource(uv + float2(-d.x, -d.y));
            c += SampleSource(uv + float2( d.x, -d.y));
            c += SampleSource(uv + float2(-d.x,  d.y));
            c += SampleSource(uv + float2( d.x,  d.y));
            return c * 0.25h;
        }

        // Pass 1/2/3: Stereo-safe 9-tap weighted Kawase blur (smooth isotropic optical frost, zero banding)
        half4 FragKawaseBlur(Varyings IN) : SV_Target
        {
            UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(IN);
            float2 uv = IN.texcoord;
            float2 o = _PhotonBlurTexelSize.xy * max(_BlurOffset, 0.5);
            float2 od = o * 0.72;

            half4 sum = SampleSource(uv) * 0.20h;
            sum += SampleSource(uv + float2(-o.x,  0.0)) * 0.11h;
            sum += SampleSource(uv + float2( o.x,  0.0)) * 0.11h;
            sum += SampleSource(uv + float2( 0.0, -o.y)) * 0.11h;
            sum += SampleSource(uv + float2( 0.0,  o.y)) * 0.11h;
            sum += SampleSource(uv + float2(-od.x, -od.y)) * 0.09h;
            sum += SampleSource(uv + float2( od.x, -od.y)) * 0.09h;
            sum += SampleSource(uv + float2(-od.x,  od.y)) * 0.09h;
            sum += SampleSource(uv + float2( od.x,  od.y)) * 0.09h;
            return sum;
        }
        ENDHLSL

        Pass
        {
            Name "GlassDownsample"
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment FragDownsample
            ENDHLSL
        }

        Pass
        {
            Name "GlassKawaseBlur"
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment FragKawaseBlur
            ENDHLSL
        }
    }
}
