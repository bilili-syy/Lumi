Shader "PhotonVR/SpatialVideoPanorama"
{
    Properties
    {
        _MainTex ("Video", 2D) = "black" {}
        _StereoLayout ("Stereo layout", Float) = 1
        _SwapEyes ("Swap eyes", Float) = 0
        _HalfDome ("180 degrees", Float) = 0
        _YawOffset ("Heading", Float) = 0
        _PitchOffset ("Elevation", Float) = 0
        _Brightness ("Brightness", Float) = 1
        _Sharpness ("Sharpness", Float) = .38
        _FlipY ("Vertical flip", Float) = 0
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Opaque" "Queue"="Geometry" }
        Pass
        {
            Tags { "LightMode"="UniversalForward" }
            Cull Front ZWrite On ZTest LEqual
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            TEXTURE2D(_MainTex); SAMPLER(sampler_MainTex);
            float4 _MainTex_TexelSize;
            CBUFFER_START(UnityPerMaterial)
                float _StereoLayout, _SwapEyes, _HalfDome, _YawOffset, _PitchOffset;
                float _Brightness, _Sharpness, _FlipY;
            CBUFFER_END
            #include "SpatialVideoSampling.hlsl"
            struct Attributes { float4 positionOS : POSITION; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct Varyings { float4 positionCS : SV_POSITION; float3 dir : TEXCOORD0; UNITY_VERTEX_OUTPUT_STEREO };
            Varyings vert(Attributes v)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                // Rotate the shell about its center, including the actual cut edge of the hemisphere.
                float sy,cy,sp,cp;
                sincos(radians(_YawOffset),sy,cy);
                sincos(radians(_PitchOffset),sp,cp);
                float3 p = v.positionOS.xyz;
                o.dir = p;
                p.yz = float2(cp*p.y + sp*p.z, -sp*p.y + cp*p.z);
                p.xz = float2(cy*p.x + sy*p.z, -sy*p.x + cy*p.z);
                o.positionCS = TransformObjectToHClip(p);
                return o;
            }
            half4 frag(Varyings i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                float3 d = normalize(i.dir);
                float3 gx = ddx(d), gy = ddy(d);
                float turns = (_HalfDome > .5 ? 1.0 : .5) / PI;
                float horizontal = max(1e-7, dot(d.xz,d.xz));
                float2 uv = float2(.5 + atan2(d.x,d.z)*turns, .5 + asin(clamp(d.y,-1,1))/PI);
                if (_FlipY > .5) uv.y = 1-uv.y;
                // Differentiate the continuous ray, never the wrapped longitude.
                float2 gradX = float2((d.z*gx.x-d.x*gx.z)*turns/horizontal, ddx(uv.y));
                float2 gradY = float2((d.z*gy.x-d.x*gy.z)*turns/horizontal, ddy(uv.y));
                return half4(PhotonVideoCAS(uv,gradX,gradY,_Sharpness)*_Brightness,1);
            }
            ENDHLSL
        }
    }
}
