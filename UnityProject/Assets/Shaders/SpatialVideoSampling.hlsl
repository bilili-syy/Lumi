#ifndef PHOTON_VIDEO_SAMPLING
#define PHOTON_VIDEO_SAMPLING
// Layout values mirror VideoStereoLayout. In mono rendering preview the left eye.
half3 PhotonVideoCAS(float2 localUV, float2 dx, float2 dy, float sharpness)
{
    float eye = 0;
    #if defined(USING_STEREO_MATRICES)
        eye = unity_StereoEyeIndex;
    #endif
    if (_SwapEyes > .5) eye = 1 - eye;
    bool sbs = _StereoLayout == 2;
    bool tb = _StereoLayout == 3;
    float2 scale = float2(sbs ? .5 : 1, tb ? .5 : 1);
    float2 origin = float2(sbs ? eye*.5 : 0, tb ? (1-eye)*.5 : 0);
    float2 uv = origin + localUV * scale;
    float2 texel = abs(_MainTex_TexelSize.xy);
    dx *= scale;
    dy *= scale;
    float2 margin = .5 * texel;
    if (sbs || tb)
    {
        // A base-level clamp alone still leaks via trilinear filtering. Bound the footprint
        // of the coarser participating mip. Never sample a mip whose center texel spans eyes.
        float2 px = dx * _MainTex_TexelSize.zw, py = dy * _MainTex_TexelSize.zw;
        float span = exp2(ceil(.5 * log2(max(1.0, max(dot(px,px),dot(py,py))))));
        float axis = sbs ? _MainTex_TexelSize.z : _MainTex_TexelSize.w;
        if (fmod(axis, 2*span) != 0 || span * 4 >= axis)
        {
            dx = dy = 0;
            span = 1;
        }
        float pad = (span * .5 + .5 * fmod(axis, 2)) / max(axis,1.0);
        if (sbs) margin.x = pad; else margin.y = pad;
    }
    float2 low = origin + margin, high = origin + scale - margin;
    #define PHOTON_TAP(coord) SAMPLE_TEXTURE2D_GRAD(_MainTex, sampler_MainTex, clamp(coord, low, high), dx, dy).rgb
    half3 e = PHOTON_TAP(uv);
    if (sharpness <= .001) return e;
    half3 b = PHOTON_TAP(uv - float2(0,texel.y));
    half3 h = PHOTON_TAP(uv + float2(0,texel.y));
    half3 d = PHOTON_TAP(uv - float2(texel.x,0));
    half3 f = PHOTON_TAP(uv + float2(texel.x,0));
    #undef PHOTON_TAP
    #if !defined(UNITY_COLORSPACE_GAMMA)
        b = sqrt(saturate(b)); d = sqrt(saturate(d)); e = sqrt(saturate(e));
        f = sqrt(saturate(f)); h = sqrt(saturate(h));
    #endif
    float3 mn = min(min(min(d,e),min(f,b)),h);
    float3 mx = max(max(max(d,e),max(f,b)),h);
    float3 w = -.2 * saturate(sharpness) * sqrt(saturate(min(mn,1.0-mx) / max(mx,.0001)));
    float3 color = saturate(((b+d+f+h)*w + e) / (1.0+4.0*w));
    #if !defined(UNITY_COLORSPACE_GAMMA)
        color *= color;
    #endif
    return (half3)color;
}
#endif
