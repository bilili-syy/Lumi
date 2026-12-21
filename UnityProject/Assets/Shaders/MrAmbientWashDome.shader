Shader "PhotonVR/MrAmbientWashDome"
{
    Properties
    {
        _Dimming ("Room dimming", Range(0, .85)) = .25
        _AmbientIntensity ("Ambient intensity", Range(0, 1.5)) = 1
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "Queue"="Transparent-20" "RenderType"="Transparent" }
        ZWrite Off
        Cull Back
        Blend SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha
        Pass
        {
            Tags { "LightMode"="UniversalForward" }
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            TEXTURE2D(_PhotonAmbientTex);
            float _IsUnderlayVideo;
            // Per-view geometry comes from the active screen, outside the material layout.
            float4x4 _WorldToVideo;
            float4 _ScreenSizeMeters;
            CBUFFER_START(UnityPerMaterial)
                float _Dimming;
                float _AmbientIntensity;
            CBUFFER_END
            struct Attributes { float4 positionOS : POSITION; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 eye : TEXCOORD0;
                float3 ray : TEXCOORD1;
                UNITY_VERTEX_OUTPUT_STEREO
            };
            Varyings Vert(Attributes input)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                float3 world = TransformObjectToWorld(input.positionOS.xyz);
                o.positionCS = TransformWorldToHClip(world);
                o.eye = mul(_WorldToVideo, float4(GetCameraPositionWS(), 1)).xyz;
                o.ray = mul((float3x3)_WorldToVideo, world - GetCameraPositionWS());
                return o;
            }
            half4 Frag(Varyings i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                float3 ray = normalize(i.ray);
                // No eye-buffer contribution over the MR underlay. Intersect each eye's ray with
                // the quad or the same cylinder (centre z = -radius) as SpatialCurvedMeshGenerator.
                if (_IsUnderlayVideo > .5 && ray.z > .0001)
                {
                    float t = -i.eye.z / ray.z;
                    float radius = _ScreenSizeMeters.z;
                    if (radius > 0)
                    {
                        float2 origin = i.eye.xz + float2(0, radius);
                        float a = dot(ray.xz, ray.xz);
                        float b = dot(origin, ray.xz);
                        float h = b*b - a*(dot(origin, origin) - radius*radius);
                        t = h < 0 ? -1.0 : (sqrt(max(0, h)) - b) / max(a, .00001);
                    }
                    float3 hit = i.eye + ray*t;
                    if (t > 0 && all(abs(hit.xy) <= _ScreenSizeMeters.xy + .001)) return 0;
                }
                float3 toScreen = -i.eye * rsqrt(max(dot(i.eye, i.eye), 1e-6));
                float forward = saturate(dot(ray, toScreen));
                if (forward <= 0 || _AmbientIntensity <= 0) return half4(0, 0, 0, _Dimming);
                float2 uv = saturate(.5 + (ray.xy - toScreen.xy) * .68);
                float3 tint = saturate(SAMPLE_TEXTURE2D_LOD(_PhotonAmbientTex, sampler_LinearClamp, uv, 0).rgb);
                float peak = max(tint.r, max(tint.g, tint.b));
                // Compose a colored wash over a neutral black veil. The fixed-function
                // blend multiplies by alpha once, so emit straight RGB even at high dimming.
                float wash = .54 * _AmbientIntensity * forward * sqrt(forward * peak);
                float alpha = _Dimming + (1 - _Dimming) * wash;
                float3 hue = tint / max(peak, .045);
                return half4(hue * (wash / max(alpha, .0001)), alpha);
            }
            ENDHLSL
        }
    }
}
