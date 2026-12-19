Shader "PhotonVR/SpatialVectorIcon"
{
    Properties
    {
        _Color ("Icon Color", Color) = (0.953, 0.965, 0.980, 1.0)
        _IconId ("Icon Id (0=Heart,1=Comment,2=Danmaku,3=Vol,4=Prev,5=Play,6=Pause,7=Next,8=More)", Float) = 5
        _Filled ("Filled / Alt State (0 or 1)", Float) = 0
        _StrokeWidth ("Stroke Width (24-unit grid)", Range(1.0, 3.0)) = 1.85
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Transparent"
            "Queue" = "Transparent+5"
            "RenderPipeline" = "UniversalPipeline"
        }

        Blend SrcAlpha OneMinusSrcAlpha
        ZWrite Off
        Cull Back

        Pass
        {
            Name "SpatialVectorIconForward"
            Tags { "LightMode" = "UniversalForward" }

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing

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

            float _PhotonHudFadeOut;

            CBUFFER_START(UnityPerMaterial)
                half4 _Color;
                float _IconId;
                float _Filled;
                float _StrokeWidth;
            CBUFFER_END

            float SdSegment(float2 p, float2 a, float2 b)
            {
                float2 pa = p - a;
                float2 ba = b - a;
                float h = saturate(dot(pa, ba) / max(dot(ba, ba), 0.0001));
                return length(pa - ba * h);
            }

            float SdRoundBox(float2 p, float2 b, float r)
            {
                float2 q = abs(p) - b + r;
                return length(max(q, 0.0)) + min(max(q.x, q.y), 0.0) - r;
            }

            float SdCircle(float2 p, float2 c, float r)
            {
                return length(p - c) - r;
            }

            float SdTriangle(float2 p, float2 p0, float2 p1, float2 p2)
            {
                float2 e0 = p1 - p0, e1 = p2 - p1, e2 = p0 - p2;
                float2 v0 = p - p0,  v1 = p - p1,  v2 = p - p2;
                float2 pq0 = v0 - e0 * saturate(dot(v0, e0) / dot(e0, e0));
                float2 pq1 = v1 - e1 * saturate(dot(v1, e1) / dot(e1, e1));
                float2 pq2 = v2 - e2 * saturate(dot(v2, e2) / dot(e2, e2));
                float s = sign(e0.x * e2.y - e0.y * e2.x);
                float2 d = min(min(
                    float2(dot(pq0, pq0), s * (v0.x * e0.y - v0.y * e0.x)),
                    float2(dot(pq1, pq1), s * (v1.x * e1.y - v1.y * e1.x))),
                    float2(dot(pq2, pq2), s * (v2.x * e2.y - v2.y * e2.x)));
                return -sqrt(d.x) * sign(d.y);
            }

            float SdHeart(float2 p)
            {
                // Clean symmetric vector heart matched in optical weight to 16-unit comment/danmaku icons
                float2 q = p / 10.6;
                q.y += 0.44;
                q.x = abs(q.x);
                if (q.y + q.x > 1.0)
                {
                    return (sqrt(dot(q - float2(0.25, 0.75), q - float2(0.25, 0.75))) - 0.35355) * 10.6;
                }
                float d1 = dot(q - float2(0.0, 1.0), q - float2(0.0, 1.0));
                float m = 0.5 * max(q.x + q.y, 0.0);
                float d2 = dot(q - float2(m, m), q - float2(m, m));
                return sqrt(min(d1, d2)) * sign(q.x - q.y) * 10.6;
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

                // Unified 24x24 icon coordinate space centered at (0, 0): [-12..+12]
                float2 p = (IN.uv - 0.5) * 24.0;
                float halfStroke = _StrokeWidth * 0.5;
                int id = (int)round(_IconId);
                bool filled = _Filled > 0.5;

                float d = 100.0;

                if (id == 0) // Heart (outline or solid coral fill)
                {
                    float h = SdHeart(p);
                    d = filled ? h : (abs(h) - halfStroke);
                }
                else if (id == 1) // Comment bubble + 3 dots
                {
                    float body = SdRoundBox(p - float2(0.0, 0.8), float2(7.6, 5.8), 4.6);
                    float tail = SdTriangle(p, float2(-4.4, -4.4), float2(-6.4, -7.8), float2(-1.4, -4.6)) - 0.4;
                    float shape = min(body, tail);
                    float dots = min(
                        SdCircle(p, float2(-3.2, 0.8), 1.05),
                        min(SdCircle(p, float2(0.0, 0.8), 1.05), SdCircle(p, float2(3.2, 0.8), 1.05)));
                    if (filled)
                    {
                        d = max(shape, -dots); // Solid bubble with knocked-out dots
                    }
                    else
                    {
                        d = min(abs(shape) - halfStroke, dots);
                    }
                }
                else if (id == 2) // Danmaku / Subtitle box
                {
                    float frame = SdRoundBox(p, float2(8.0, 5.8), 2.2);
                    float line1 = SdSegment(p, float2(-4.6, 1.8), float2(1.4, 1.8)) - 0.85;
                    float line2 = SdSegment(p, float2(3.6, 1.8), float2(4.6, 1.8)) - 0.85;
                    float line3 = SdSegment(p, float2(-4.6, -1.8), float2(-1.4, -1.8)) - 0.85;
                    float line4 = SdSegment(p, float2(0.8, -1.8), float2(4.6, -1.8)) - 0.85;
                    float lines = min(min(line1, line2), min(line3, line4));
                    if (filled)
                    {
                        d = max(frame, -lines);
                    }
                    else
                    {
                        d = min(abs(frame) - halfStroke, lines);
                    }
                }
                else if (id == 3) // Volume / Mute (filled=1 => muted with diagonal slash)
                {
                    float box = SdRoundBox(p - float2(-6.0, 0.0), float2(2.2, 2.8), 0.7);
                    float cone = SdTriangle(p, float2(-5.4, 0.0), float2(0.2, 6.0), float2(0.2, -6.0)) - 0.6;
                    float speaker = min(box, cone);
                    float speakerStroke = abs(speaker) - halfStroke;
                    if (filled)
                    {
                        // Muted: crisp X next to speaker
                        float x1 = SdSegment(p, float2(3.2, 2.8), float2(8.2, -2.8)) - halfStroke;
                        float x2 = SdSegment(p, float2(3.2, -2.8), float2(8.2, 2.8)) - halfStroke;
                        d = min(speakerStroke, min(x1, x2));
                    }
                    else
                    {
                        // Two curved sound arcs
                        float r1 = abs(length(p - float2(0.4, 0.0)) - 4.4) - halfStroke;
                        float r2 = abs(length(p - float2(0.4, 0.0)) - 7.6) - halfStroke;
                        float arcClip = max(p.x - 1.8, 0.0) > 0.0 ? -1.0 : 1.0;
                        float angClip = abs(p.y) - (p.x - 0.2) * 1.15;
                        float arcs = max(min(r1, r2), max(angClip, 1.8 - p.x));
                        d = min(speakerStroke, arcs);
                    }
                }
                else if (id == 4) // Previous |<
                {
                    float bar = SdRoundBox(p - float2(-5.4, 0.0), float2(1.15, 5.4), 0.7);
                    float tri = SdTriangle(p, float2(-3.2, 0.0), float2(5.4, 5.4), float2(5.4, -5.4)) - 0.7;
                    d = min(bar, tri);
                }
                else if (id == 5) // Play solid rounded triangle
                {
                    d = SdTriangle(p, float2(-4.4, 6.2), float2(-4.4, -6.2), float2(6.6, 0.0)) - 1.0;
                }
                else if (id == 6) // Pause solid rounded bars
                {
                    float b1 = SdRoundBox(p - float2(-3.4, 0.0), float2(1.85, 6.0), 1.0);
                    float b2 = SdRoundBox(p - float2(3.4, 0.0), float2(1.85, 6.0), 1.0);
                    d = min(b1, b2);
                }
                else if (id == 7) // Next >|
                {
                    float bar = SdRoundBox(p - float2(5.4, 0.0), float2(1.15, 5.4), 0.7);
                    float tri = SdTriangle(p, float2(3.2, 0.0), float2(-5.4, -5.4), float2(-5.4, 5.4)) - 0.7;
                    d = min(bar, tri);
                }
                else if (id == 8) // More •••
                {
                    float c1 = SdCircle(p, float2(-5.4, 0.0), 1.55);
                    float c2 = SdCircle(p, float2(0.0, 0.0), 1.55);
                    float c3 = SdCircle(p, float2(5.4, 0.0), 1.55);
                    d = min(c1, min(c2, c3));
                }

                float aa = max(fwidth(d), 0.25);
                float hudVis = 1.0 - saturate(_PhotonHudFadeOut);
                float alpha = (1.0 - smoothstep(-aa, aa, d)) * _Color.a * hudVis;
                if (alpha <= 0.005)
                {
                    discard;
                }
                return half4(_Color.rgb, (half)alpha);
            }
            ENDHLSL
        }
    }
}
