Shader "PhotonVR/CenterPlaybackToast"
{
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "Queue"="Transparent+190" "RenderType"="Transparent" }
        Blend SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha
        ZWrite Off
        ZTest Always
        Cull Off
        Pass
        {
            Tags { "LightMode"="SRPDefaultUnlit" }
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            TEXTURE2D(_PhotonAmbientTex);
            float _PhotonAmbientStrength;
            CBUFFER_START(UnityPerMaterial)
                float4 _BadgeState;
            CBUFFER_END
            struct Attributes { float4 positionOS : POSITION; float2 uv : TEXCOORD0; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct Varyings { float4 positionCS : SV_POSITION; float2 uv : TEXCOORD0; UNITY_VERTEX_OUTPUT_STEREO };
            Varyings Vert(Attributes i)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(i);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.positionCS = TransformObjectToHClip(i.positionOS.xyz);
                o.uv = i.uv;
                return o;
            }
            half4 Frag(Varyings i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                float2 p = i.uv - .5;
                float r = length(p);
                float aa = max(.001, fwidth(r));
                float disk = 1 - smoothstep(.477-aa, .477+aa, r);
                float rim = smoothstep(.45-aa, .464+aa, r);
                float2 bars = abs(float2(abs(p.x)-.092, p.y)) - float2(.037,.158);
                float pauseD = length(max(bars,0)) + min(max(bars.x,bars.y),0) - .016;
                float playD = max(-p.x-.117, abs(p.y)+p.x*.63-.134);
                float glyph = 1 - smoothstep(-aa, aa, lerp(playD, pauseD, _BadgeState.x));
                half3 glass = half3(.028,.036,.055) + .09h * _PhotonAmbientStrength * SAMPLE_TEXTURE2D(_PhotonAmbientTex,sampler_LinearClamp,i.uv).rgb;
                glass += (.12 + .16 * i.uv.y) * rim + .048 * i.uv.y * i.uv.y;
                return half4(lerp(glass, half3(1,1,1), glyph), disk * (.74 + .26 * glyph) * _BadgeState.y);
            }
            ENDHLSL
        }
    }
}
