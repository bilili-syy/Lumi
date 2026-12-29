using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace PhotonVR.Rendering.Depth3D
{
    // Both controllers use the same Blit pass, sRGB target and RGBA32 readback on the main thread.
    internal static class ReadbackOrientationProbe
    {
        private const int Size = 4;
        private const string CalibrationKeyword = "_CALIBRATION_MODE";
        private static readonly int PreprocessFlipY = Shader.PropertyToID("_PreprocessFlipY");
        private static RenderTexture _pending;
        private const int MaxAttempts = 3;
        private static int _failedAttempts;
        private static bool _calibrated;
        private static bool _bottomToTop = true;

        internal static void Begin(Material material)
        {
            if (_calibrated || _failedAttempts >= MaxAttempts || _pending != null) return;

            try
            {
                _pending = RenderTexture.GetTemporary(Size, Size, 0, RenderTextureFormat.ARGB32,
                    RenderTextureReadWrite.sRGB);
                var previous = RenderTexture.active;
                try
                {
                    material.EnableKeyword(CalibrationKeyword);
                    Graphics.Blit(Texture2D.blackTexture, _pending, material);
                }
                finally
                {
                    material.DisableKeyword(CalibrationKeyword);
                    RenderTexture.active = previous;
                }
                // Hold the temporary RT independently of either controller until the callback.
                AsyncGPUReadback.Request(_pending, 0, TextureFormat.RGBA32, OnReadback);
            }
            catch (Exception ex)
            {
                FailAttempt(ex.Message);
            }
        }

        internal static bool TryApply(Material material)
        {
            // Do not submit a frame until both native paths can use flipY=1 for input and output.
            if (!_calibrated && _failedAttempts < MaxAttempts)
            {
                // Both controllers retain their material, so initialization alone cannot drive retries.
                Begin(material);
                return false;
            }
            material.SetFloat(PreprocessFlipY, _bottomToTop ? 0f : 1f);
            return true;
        }

        private static void OnReadback(AsyncGPUReadbackRequest request)
        {
            try
            {
                if (request.hasError)
                {
                    FailAttempt("GPU readback error");
                    return;
                }
                var pixels = request.GetData<Color32>();
                if (pixels.Length != Size * Size)
                {
                    FailAttempt("unexpected pixel count");
                    return;
                }
                bool bottomToTop = pixels[0].r == 0;
                for (int i = 0; i < pixels.Length; ++i)
                {
                    int expected = (i < Size * Size / 2) == bottomToTop ? 0 : 255;
                    Color32 pixel = pixels[i];
                    if (pixel.r != expected || pixel.g != expected || pixel.b != expected)
                    {
                        FailAttempt("invalid black/white split");
                        return;
                    }
                }
                _bottomToTop = bottomToTop;
                _calibrated = true;
                ReleasePending();
                Debug.Log($"[PhotonDepth3D] Readback orientation calibrated: bottomToTop={bottomToTop} api={SystemInfo.graphicsDeviceType}");
            }
            catch (Exception ex)
            {
                FailAttempt(ex.Message);
            }
        }

        private static void ReleasePending()
        {
            if (_pending != null) RenderTexture.ReleaseTemporary(_pending);
            _pending = null;
        }

        private static void FailAttempt(string reason)
        {
            ReleasePending();
            if (++_failedAttempts < MaxAttempts) return;
            _bottomToTop = true;
            Debug.LogWarning($"[PhotonDepth3D] Readback calibration failed after {MaxAttempts} attempts, using bottomToTop=true api={SystemInfo.graphicsDeviceType}: {reason}");
        }
    }
}
