Shader "PhotonVR/PlayerChrome"
{
    Properties
    {
        _MainTex ("Art", 2D) = "white" {}
        _Color ("Color", Color) = (1,1,1,1)
        _IconId ("Glyph", Float) = -1
        _Filled ("Selected", Float) = 0
        _Backdrop ("Frosted", Float) = 0
        [HideInInspector] _Crop ("Image scale, aspect and radius", Vector) = (1,1,1,.08)
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "Queue"="Transparent+100" "RenderType"="Transparent" }
        Blend SrcAlpha OneMinusSrcAlpha
        ZWrite Off
        Pass
        {
            // Sort plates alongside SpatialGlass. The later text pass would cover seek and hover feedback.
            Tags { "LightMode" = "PhotonFrostedGlass" }
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            TEXTURE2D(_MainTex); SAMPLER(sampler_MainTex);
            TEXTURE2D_X(_PhotonGlassBlurTex);
            TEXTURE2D(_PhotonAmbientTex);
            float _PhotonAmbientStrength, _PhotonIsMR;
            float _PhotonHudFadeOut, _PhotonGlassBackdropAvailable, _PhotonGlassDebugMode;
            CBUFFER_START(UnityPerMaterial)
                half4 _Color;
                float _IconId, _Filled, _Backdrop;
                float4 _Crop;
            CBUFFER_END
            struct Attributes { float4 vertex : POSITION; float2 uv : TEXCOORD0; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct Varyings { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; UNITY_VERTEX_OUTPUT_STEREO };
            Varyings vert(Attributes v)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.pos = TransformObjectToHClip(v.vertex.xyz);
                o.uv = v.uv;
                if (_IconId >= 0)
                {
                    uint id = (uint)_IconId;
                    if (_Filled > .5) id = id == 0u ? 14u : (id == 12u ? 15u : id);
                    o.uv = (float2(id & 3u, id >> 2u) + lerp(.0625,.9375,v.uv)) * .25;
                }
                return o;
            }
            half4 frag(Varyings i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                float2 uv = _IconId < -2.5 ? (i.uv - .5) * _Crop.xy + .5 : i.uv;
                half4 art = SAMPLE_TEXTURE2D(_MainTex,sampler_MainTex,uv);
                half4 c = art * _Color;
                if (_IconId < -2.5)
                {
                    float2 ext = .5 * float2(_Crop.z,1);
                    float2 q = abs(i.uv-.5) * 2 * ext - ext + _Crop.w;
                    float d = length(max(q,0)) + min(max(q.x,q.y),0) - _Crop.w;
                    c.a *= saturate(.5 - d / max(.0001,fwidth(d)));
                    if (_Filled > .5)
                    {
                        float2 p = (i.uv-.5) * float2(_Crop.z,1);
                        float head = length(p-float2(0,.115))-.14;
                        float shoulders = length(p-float2(0,-.35))-.27;
                        float play = max(-p.x-.075,abs(p.y)+p.x*.62-.08);
                        float shape = _Crop.w > .4 ? min(head,shoulders) : play;
                        c.rgb = lerp(c.rgb,half3(.84,.90,.96),saturate(.5-shape/max(.0001,fwidth(shape))));
                    }
                }
                else if (_IconId < -1.5)
                {
                    float r = length(i.uv - .5);
                    float aa = max(.001, fwidth(r));
                    c.a *= 1 - smoothstep(.5-aa,.5,r);
                }
                if (_Backdrop > .5 && _PhotonGlassBackdropAvailable > .5 && _PhotonGlassDebugMode < .5)
                {
                    half3 blurred = SAMPLE_TEXTURE2D_X(_PhotonGlassBlurTex,sampler_LinearClamp,GetNormalizedScreenSpaceUV(i.pos)).rgb;
                    c.rgb = lerp(blurred,c.rgb,_Color.a);
                    c.a = art.a;
                }
                if (_PhotonIsMR > .5 && _PhotonAmbientStrength > 0 && _Backdrop > .5)
                    c.rgb += SAMPLE_TEXTURE2D(_PhotonAmbientTex, sampler_LinearClamp, i.uv).rgb * (_PhotonAmbientStrength * .14h);
                c.a *= saturate(1 - _PhotonHudFadeOut);
                return c;
            }
            ENDHLSL
        }
    }
}
