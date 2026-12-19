Shader "PhotonVR/SpatialLoadingCard"
{
    // R17: placeholder shown while the next clip loads. Same rounded shape and Photon alpha feather
    // as the video, a soft graphite fill with a slow light sweep, and a thin spinning arc.
    Properties
    {
        _TintColor ("Fill (rgb) / Opacity (a)", Color) = (0.06, 0.065, 0.075, 1)
        _AspectRatio ("Display Aspect (W/H)", Float) = 0.5625
        _CornerRadius ("Corner Radius (Short-Edge Norm)", Range(0.0, 0.25)) = 0.042
        _FeatherWidth ("Edge Feather Width (Picture-Height Norm)", Range(0.0, 0.12)) = 0.042
        _SpinnerAlpha ("Spinner Opacity", Range(0.0, 1.0)) = 1.0
    }

    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent" "RenderPipeline" = "UniversalPipeline" }
        Blend SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha
        ZWrite Off
        Cull Back

        Pass
        {
            Name "SpatialLoadingCardForward"
            Tags { "LightMode" = "UniversalForward" }

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            struct Attributes { float4 positionOS : POSITION; float2 uv : TEXCOORD0; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct Varyings { float4 positionCS : SV_POSITION; float2 uv : TEXCOORD0; UNITY_VERTEX_OUTPUT_STEREO };

            CBUFFER_START(UnityPerMaterial)
                float4 _TintColor;
                float _AspectRatio;
                float _CornerRadius;
                float _FeatherWidth;
                float _SpinnerAlpha;
            CBUFFER_END

            float _PhotonImmersive;
            float _PhotonFeatherSoftness;

            float RoundedBoxSDF(float2 p, float2 halfSize, float radius)
            {
                float2 q = abs(p) - halfSize + radius;
                return min(max(q.x, q.y), 0.0) + length(max(q, 0.0)) - radius;
            }

            Varyings vert(Attributes IN)
            {
                Varyings OUT;
                UNITY_SETUP_INSTANCE_ID(IN);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(OUT);
                OUT.positionCS = TransformObjectToHClip(IN.positionOS.xyz);
                OUT.uv = IN.uv;
                return OUT;
            }

            half4 frag(Varyings IN) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(IN);
                float aspect = max(_AspectRatio, 0.1);
                float2 scale = aspect >= 1.0 ? float2(aspect, 1.0) : float2(1.0, 1.0 / aspect);
                float2 p = (IN.uv - 0.5) * scale;
                float d = RoundedBoxSDF(p, 0.5 * scale, clamp(_CornerRadius, 0.0, 0.45));
                float aa = max(fwidth(d), 0.0009);
                float coverage = 1.0 - smoothstep(-aa, aa, d);

                // Photon normal-mode feather, identical to the video screen so the card and video match.
                float dist = d / max(scale.y, 0.0001);
                float width = max(_FeatherWidth, 0.001) * lerp(0.6, 1.0, saturate(_PhotonFeatherSoftness)) * lerp(1.0, 1.6, saturate(_PhotonImmersive));
                float g = 1.0 - saturate(-dist / width);
                float g3 = g * g * g;
                float shape = 1.0 - (4.0 * g3 - 3.0 * g3 * g);
                const float q = 0.4;
                float k = 16.0 * 0.084 / width;
                float knee = -2.0 * q / (k * (1.0 - q));
                float n = k * dist * (1.0 - q) + 2.0 * q;
                float intensity = saturate(dist > 0.0 ? (1.0 - q) / (1.0 + k * dist) : (dist < knee ? 1.0 : 1.0 - n * n / (4.0 * q)));
                float leak = (1.0 - shape) * intensity;
                coverage *= saturate(shape * intensity / max(1.0 - leak, 0.001));

                // Fill: a gentle top-lit gradient plus a slow diagonal light sweep.
                float3 col = _TintColor.rgb * lerp(0.82, 1.22, IN.uv.y);
                float sweepPos = frac(_Time.y * 0.42) * 2.6 - 1.3;
                float diag = (p.x / scale.x) * 0.55 + (p.y / scale.y) * 0.45;
                float sweep = exp(-pow((diag - sweepPos) / 0.16, 2.0));
                col += sweep * 0.028;

                // Spinner: a thin arc with a fading tail, plus a faint full track.
                float r = length(p);
                const float R = 0.048;
                const float th = 0.0042;
                float ring = 1.0 - smoothstep(th - aa, th + aa, abs(r - R));
                float ang = atan2(p.y, p.x);
                float lag = frac((_Time.y * 0.9) - ang / 6.2831853);
                float tail = pow(saturate(1.0 - lag / 0.34), 1.6);
                float spin = ring * (0.10 + 0.80 * tail) * saturate(_SpinnerAlpha);
                col = lerp(col, float3(0.92, 0.94, 0.97), spin);

                return half4(col, coverage * saturate(_TintColor.a));
            }
            ENDHLSL
        }
    }
}
