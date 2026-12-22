Shader "PhotonVR/SpatialEnvMars"
{
    Properties
    {
        _MainTex ("Jezero ridge", 2D) = "white" {}
        _Dust ("Regolith", 2D) = "white" {}
        _EnvAlpha ("Visibility", Float) = 1
        _Exposure ("Exposure", Range(0.2, 1.2)) = 0.68
        _Mode ("Surface", Float) = 0
        _Cull ("Cull", Float) = 2
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Opaque" }
        Pass
        {
            Cull [_Cull]
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            TEXTURE2D(_MainTex); SAMPLER(sampler_MainTex);
            TEXTURE2D(_Dust); SAMPLER(sampler_Dust);
            CBUFFER_START(UnityPerMaterial)
                half _EnvAlpha, _Mode, _Cull, _Exposure;
            CBUFFER_END
            half _PhotonEnvExposure;
            float3 MarsSunDirection() { return normalize(float3(-.85, .37, -.38)); }
            struct Attributes { float4 vertex:POSITION; float3 normal:NORMAL; half4 color:COLOR; float2 uv:TEXCOORD0; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct Varyings { float4 pos:SV_POSITION; float3 p:TEXCOORD0; half3 color:TEXCOORD1; float2 uv:TEXCOORD2; UNITY_VERTEX_OUTPUT_STEREO };
            Varyings vert(Attributes v)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.pos = TransformObjectToHClip(v.vertex.xyz);
                o.p = v.vertex.xyz;
                o.uv = v.uv;
                half sun = saturate(dot(v.normal, MarsSunDirection()));
                o.color = v.color.rgb * (half3(.29h,.27h,.32h) + sun * half3(1.15h,1.05h,.87h));
                if (_Mode < 1.5h) o.color = v.color.rrr;
                return o;
            }
            half4 frag(Varyings i):SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                half3 c;
                if (_Mode < 1.5h)
                {
                    // Project the panorama from the nominal seated eye onto the nearby floor.
                    // Use analytical spherical derivatives from continuous direction d so ±180° atan2 wrap
                    // never spikes ddx(u) into lowest mip levels (preserves full trilinear mipmapping 360°).
                    float3 d = normalize(i.p - float3(0, _Mode < .5h ? 0 : 1.35, 0));
                    float u = atan2(d.x, d.z) / (2.0 * PI) + .656;
                    float lat = asin(clamp(d.y, -.9999, .9999));
                    float v = .701 + lat * 1.06;
                    float3 dd_dx = ddx(d);
                    float3 dd_dy = ddy(d);
                    float horiz2 = max(1e-5, d.x * d.x + d.z * d.z);
                    float inv2PiH = rcp(2.0 * PI * horiz2);
                    float2 gradX = float2((d.z * dd_dx.x - d.x * dd_dx.z) * inv2PiH, ddx(v));
                    float2 gradY = float2((d.z * dd_dy.x - d.x * dd_dy.z) * inv2PiH, ddy(v));
                    c = SAMPLE_TEXTURE2D_GRAD(_MainTex, sampler_MainTex, float2(u, clamp(v, .003, .997)), gradX, gradY).rgb;
                    if (_Mode < .5h)
                    {
                        half3 haze = lerp(half3(.395h,.196h,.082h),half3(.066h,.052h,.069h), smoothstep(.24,.95,lat));
                        c = lerp(c,haze,smoothstep(.10,.38,lat));
                        float r = length(d - MarsSunDirection());
                        c += .45h * half3(.44h,.52h,.73h) * (rcp(1+52*r*r)+.39*rcp(1+475*r*r));
                        c += 1-smoothstep(.010,.013,r);
                    }
                    else
                    {
                        half3 dust = SAMPLE_TEXTURE2D(_Dust, sampler_Dust, i.p.xz * .19).rgb;
                        half3 grit = SAMPLE_TEXTURE2D(_Dust, sampler_Dust, i.p.zx * .82).rgb;
                        half3 ground = dust * (.80h + .40h * grit.r) * i.color.r;
                        c = lerp(ground,c,smoothstep(-.62,-.29,lat));
                        c *= lerp(1,i.color.r,smoothstep(-.62,-.34,lat));
                    }
                }
                else if (_Mode < 2.5h)
                {
                    half rock = SAMPLE_TEXTURE2D(_Dust,sampler_Dust,i.uv).r;
                    c = i.color * (.30h + 1.1h * rock);
                }
                else c = i.color;
                // Unit slope at 0.5, approaching 0.9 smoothly even for the solar disc.
                c *= _Exposure;
                half3 excess = max(c - .5h, 0.0h);
                c = min(c, .5h) + excess / (1.0h + 2.5h * excess);
                return half4(c * _EnvAlpha * _PhotonEnvExposure, 1);
            }
            ENDHLSL
        }
    }
}
