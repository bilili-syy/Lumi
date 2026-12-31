#ifndef PHOTON_VIDEO_SAMPLING
#define PHOTON_VIDEO_SAMPLING
float _PhotonVideoNoMips;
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
        float axis = sbs ? _MainTex_TexelSize.z : _MainTex_TexelSize.w;
        float span = 1.0;
        if (_PhotonVideoNoMips >= .5)
        {
            // Bilinear sampling only needs the base texel guard, even under strong minification.
            dx = dy = 0;
        }
        else
        {
            // Bound the coarser trilinear footprint without sampling a mip that spans eyes.
            float2 px = dx * _MainTex_TexelSize.zw, py = dy * _MainTex_TexelSize.zw;
            span = exp2(ceil(.5 * log2(max(1.0, max(dot(px,px),dot(py,py))))));
            if (fmod(axis, 2*span) != 0 || span * 4 >= axis)
            {
                dx = dy = 0;
                span = 1;
            }
        }
        float pad = (span * .5 + .5 * fmod(axis, 2)) / max(axis, 1.0);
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

#if defined(PHOTON_DEPTH_3D_ENABLED)
// Preprocess already applied the source rotation and flip. Stay in display space.
float PhotonPortraitMatte(float2 displayUV)
{
    float rawAlpha = SAMPLE_TEXTURE2D_LOD(_MatteTex, sampler_MatteTex, displayUV, 0).r;
    return smoothstep(_MatteEdgeRange.x, _MatteEdgeRange.y, rawAlpha);
}

float PhotonDepthSampleNearRaw(float2 displayUV)
{
    float2 depthUV = (_DepthRotated > 0.5)
        ? float2(1.0 - displayUV.y, displayUV.x)
        : displayUV;
    return SAMPLE_TEXTURE2D_LOD(_DepthTex, sampler_DepthTex, saturate(depthUV), 0.0).r;
}

float PhotonFrameMask(float2 uv, float width)
{
    float2 border = min(uv, 1.0 - uv);
    return smoothstep(0.0, width, min(border.x, border.y));
}

float PhotonDepthCross(float2 uv)
{
    float2 texel = abs(_DepthTex_TexelSize.xy);
    if (_DepthRotated > 0.5) texel = texel.yx;
    float2 dx = float2(texel.x, 0), dy = float2(0, texel.y);
    float axial = PhotonDepthSampleNearRaw(uv - dx) + PhotonDepthSampleNearRaw(uv + dx) +
                  PhotonDepthSampleNearRaw(uv - dy) + PhotonDepthSampleNearRaw(uv + dy);
    float diagonal = PhotonDepthSampleNearRaw(uv - dx - dy) + PhotonDepthSampleNearRaw(uv + dx - dy) +
                     PhotonDepthSampleNearRaw(uv - dx + dy) + PhotonDepthSampleNearRaw(uv + dx + dy);
    return (4.0 * PhotonDepthSampleNearRaw(uv) + 2.0 * axial + diagonal) / 16.0;
}

float3 PhotonDisplaceVertexOS(float3 posOS, float2 uv)
{
    if (_StereoLayout >= 1.5 || _DepthDebugView >= 0.5) return posOS;
    bool portrait = _MatteStrength > 0.001;
    if (portrait ? max(_PortraitReliefDiopter, _PortraitReliefMeters) <= 0.0005 : _Depth2D3DStrength <= 0.0005) return posOS;

    // The centre eye defines one physical surface. Each XR eye projects that same surface.
    float3 eye = _DepthEyeLocalPos.xyz;
    float3 ray = posOS - eye;
    float d = max(length(ray), 0.35);
    float invD = 1.0 / d;
    float deltaInvD;
    if (portrait)
    {
        float shape = SAMPLE_TEXTURE2D_LOD(_PortraitReliefTex, sampler_PortraitReliefTex, uv, 0).r;
        // Preserve the explicit metre override used by SetPortraitMattingVisuals.
        float relief = _PortraitReliefMeters > 0.0
            ? 1.0 / max(d - _PortraitReliefMeters, 0.54) - invD : _PortraitReliefDiopter;
        deltaInvD = relief * shape * PhotonFrameMask(uv, 2.0 / 64.0);
    }
    else
    {
        float parallaxDiopter = 0.62 * _Depth2D3DStrength;
        deltaInvD = (PhotonDepthCross(uv) - _DepthConvergence) * parallaxDiopter * PhotonFrameMask(uv, 0.05);
    }
    if (deltaInvD == 0.0) return posOS;
    float targetInvD = clamp(invD + deltaInvD, 0.14, portrait ? 1.85 : 1.80);
    // Keep the shared depth and colour surface in front of the room and dock glass.
    float maxDist = min(d + _DepthMaxRecessMeters, 5.20);
    float targetD = clamp(1.0 / targetInvD, 0.55, maxDist);
    return eye + ray * (targetD / d);
}

// Monoscopic diagnostic only. Actual XR stereo uses the displaced mesh above.
float2 PhotonDepthPreviewUV(float2 uv, float eye)
{
    float shift = (PhotonDepthSampleNearRaw(uv) - _DepthConvergence) * PhotonFrameMask(uv, 0.05);
    float k = 0.015 * _Depth2D3DStrength * min(1.0, 1.35 / max(_AspectRatio, 0.5));
    return saturate(uv + float2((eye > 0.5 ? 1.0 : -1.0) * shift * k, 0));
}

half3 PhotonDepthHeatmap(float near01)
{
    float t = saturate(near01);
    // Blue (far) -> Cyan -> Green (mid) -> Yellow -> Red (near)
    float3 c0 = float3(0.05, 0.12, 0.72);
    float3 c1 = float3(0.05, 0.72, 0.88);
    float3 c2 = float3(0.14, 0.85, 0.28);
    float3 c3 = float3(0.98, 0.86, 0.12);
    float3 c4 = float3(0.95, 0.14, 0.10);

    float3 col;
    if (t < 0.25)
        col = lerp(c0, c1, t * 4.0);
    else if (t < 0.50)
        col = lerp(c1, c2, (t - 0.25) * 4.0);
    else if (t < 0.75)
        col = lerp(c2, c3, (t - 0.50) * 4.0);
    else
        col = lerp(c3, c4, (t - 0.75) * 4.0);

    return (half3)col;
}
#endif
#endif
