using System;
using UnityEngine;
using UnityEngine.Rendering;
#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
using System.Collections.Generic;
using System.Threading;
using PhotonVR.Sources;
using UnityEngine.Scripting;
#endif

namespace PhotonVR.UI
{
    /// <summary>
    /// Decodes downloaded image bytes into a Texture2D.
    /// On Android (ENABLE_PERSONAL_DOUYIN), prefers off-main-thread downscaling via
    /// DouyinUnityBridge.transcodeImageToJpegAsync before Unity runs Texture2D.LoadImage;
    /// on Editor/clean offline builds, falls back to synchronous LoadImage plus GPU downscale safety.
    /// </summary>
    public static class SpatialImageDecoder
    {
        public const int DefaultMaxDim = 384;

#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
        private const string BridgeClassName = "com/photonvr/douyin/DouyinUnityBridge";
        private const string BytesCallbackClassName = "com.photonvr.douyin.DouyinUnityBridge$BytesCallback";
        private const string TranscodeMethodName = "transcodeImageToJpeg";
        private const string TranscodeMethodSig = "([BI)[B";
        private const string TranscodeAsyncMethodName = "transcodeImageToJpegAsync";
        private const string TranscodeAsyncMethodSig = "([BILcom/photonvr/douyin/DouyinUnityBridge$BytesCallback;)V";

        private static IntPtr s_bridgeClassGlobalRef;
        private static IntPtr s_transcodeMethodId;
        private static IntPtr s_transcodeAsyncMethodId;
        private static bool s_bridgeLookupFailed;
        private static readonly object s_proxyLock = new object();
        private static readonly HashSet<BytesCallbackProxy> s_inFlightProxies = new HashSet<BytesCallbackProxy>();

        private static void RegisterInFlightProxy(BytesCallbackProxy proxy)
        {
            if (proxy == null) return;
            lock (s_proxyLock)
            {
                s_inFlightProxies.Add(proxy);
            }
        }

        private static void ReleaseInFlightProxy(BytesCallbackProxy proxy)
        {
            if (proxy == null) return;
            lock (s_proxyLock)
            {
                s_inFlightProxies.Remove(proxy);
            }
        }

        [Preserve]
        private sealed class BytesCallbackProxy : AndroidJavaProxy
        {
            private readonly UnityMainThreadDispatcher _dispatcher;
            private Action<byte[]> _onReady;

            public BytesCallbackProxy(UnityMainThreadDispatcher dispatcher, Action<byte[]> onReady)
                : base(BytesCallbackClassName)
            {
                _dispatcher = dispatcher;
                _onReady = onReady;
            }

            [Preserve]
            public override IntPtr Invoke(string methodName, IntPtr javaArgs)
            {
                if (!string.Equals(methodName, "onBytes", StringComparison.Ordinal))
                {
                    return base.Invoke(methodName, javaArgs);
                }

                byte[] result = null;
                IntPtr jArr = IntPtr.Zero;
                try
                {
                    if (javaArgs != IntPtr.Zero && AndroidJNI.GetArrayLength(javaArgs) > 0)
                    {
                        jArr = AndroidJNI.GetObjectArrayElement(javaArgs, 0);
                        if (!ClearJniExceptionIfAny("GetObjectArrayElement") && jArr != IntPtr.Zero)
                        {
                            sbyte[] signed = AndroidJNI.FromSByteArray(jArr);
                            if (!ClearJniExceptionIfAny("FromSByteArray") && signed != null && signed.Length > 0)
                            {
                                result = new byte[signed.Length];
                                Buffer.BlockCopy(signed, 0, result, 0, signed.Length);
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    Debug.LogWarning("[SpatialImageDecoder] Async image callback failed: " + ex.Message);
                }
                finally
                {
                    if (jArr != IntPtr.Zero)
                    {
                        AndroidJNI.DeleteLocalRef(jArr);
                    }
                    ReleaseInFlightProxy(this);
                }

                Action<byte[]> cb = Interlocked.Exchange(ref _onReady, null);
                if (cb != null && _dispatcher != null)
                {
                    byte[] captured = result;
                    _dispatcher.Enqueue(() => cb(captured));
                }
                return IntPtr.Zero;
            }
        }
#endif

        public static bool TryLoadImage(Texture2D tex, byte[] bytes, int maxDim = DefaultMaxDim, bool markNonReadable = false)
        {
            if (tex == null || bytes == null || bytes.Length == 0)
            {
                return false;
            }

            if (tex.LoadImage(bytes, markNonReadable))
            {
                return true;
            }

#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
            byte[] transcoded = TranscodeViaAndroid(bytes, maxDim);
            if (transcoded != null && transcoded.Length > 0)
            {
                return tex.LoadImage(transcoded, markNonReadable);
            }
#endif
            return false;
        }

        /// <summary>
        /// On Android + ENABLE_PERSONAL_DOUYIN, decodes and downscales raw image bytes to &lt;= maxDim
        /// on Java's PhotonVR-ImageDecode background thread and marshals the compact JPEG/PNG bytes
        /// back to Unity's main thread. On non-Android/clean offline builds or if JNI is unavailable,
        /// invokes onReady with rawBytes immediately.
        /// </summary>
        public static void TryDownscaleOnBackgroundAsync(byte[] rawBytes, int maxDim, Action<byte[]> onReady)
        {
            if (onReady == null)
            {
                return;
            }
            if (rawBytes == null || rawBytes.Length == 0)
            {
                onReady(null);
                return;
            }

            int targetMaxDim = maxDim > 0 ? maxDim : DefaultMaxDim;
#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
            if (TryTranscodeViaAndroidAsync(rawBytes, targetMaxDim, onReady))
            {
                return;
            }
#endif
            onReady(rawBytes);
        }

        /// <summary>
        /// Safety downscale helper for Editor / non-Android / clean offline builds so oversized covers
        /// never remain resident in GPU memory above maxDim. Destroys and replaces tex only when oversized.
        /// </summary>
        public static Texture2D DownscaleTextureIfOversized(Texture2D tex, int maxDim = DefaultMaxDim)
        {
            if (tex == null)
            {
                return null;
            }
            int limit = maxDim > 0 ? maxDim : DefaultMaxDim;
            if (tex.width <= limit && tex.height <= limit)
            {
                return tex;
            }
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
            {
                return tex;
            }

            float scale = (float)limit / Mathf.Max(tex.width, tex.height);
            int dstW = Mathf.Max(1, Mathf.RoundToInt(tex.width * scale));
            int dstH = Mathf.Max(1, Mathf.RoundToInt(tex.height * scale));

            RenderTexture rt = RenderTexture.GetTemporary(dstW, dstH, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            RenderTexture prev = RenderTexture.active;
            Texture2D resized = null;
            try
            {
                rt.filterMode = FilterMode.Bilinear;
                Graphics.Blit(tex, rt);
                RenderTexture.active = rt;
                resized = new Texture2D(dstW, dstH, TextureFormat.RGBA32, mipChain: false, linear: false);
                resized.ReadPixels(new Rect(0, 0, dstW, dstH), 0, 0, recalculateMipMaps: false);
                resized.wrapMode = tex.wrapMode;
                resized.filterMode = tex.filterMode;
                resized.anisoLevel = tex.anisoLevel;
                resized.Apply(updateMipmaps: false, makeNoLongerReadable: false);
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[SpatialImageDecoder] DownscaleTextureIfOversized failed: " + ex.Message);
                if (resized != null)
                {
                    UnityEngine.Object.Destroy(resized);
                    resized = null;
                }
                return tex;
            }
            finally
            {
                RenderTexture.active = prev;
                RenderTexture.ReleaseTemporary(rt);
            }

            UnityEngine.Object.Destroy(tex);
            return resized;
        }

#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
        private static bool ClearJniExceptionIfAny(string op)
        {
            IntPtr ex = AndroidJNI.ExceptionOccurred();
            if (ex == IntPtr.Zero)
            {
                return false;
            }
            AndroidJNI.ExceptionClear();
            AndroidJNI.DeleteLocalRef(ex);
            Debug.LogWarning("[SpatialImageDecoder] AndroidJNI exception in " + op);
            return true;
        }

        private static bool EnsureBridgeClass()
        {
            if (s_bridgeClassGlobalRef != IntPtr.Zero)
            {
                return true;
            }
            if (s_bridgeLookupFailed)
            {
                return false;
            }

            IntPtr localClass = IntPtr.Zero;
            try
            {
                localClass = AndroidJNI.FindClass(BridgeClassName);
                if (ClearJniExceptionIfAny("FindClass") || localClass == IntPtr.Zero)
                {
                    s_bridgeLookupFailed = true;
                    return false;
                }

                IntPtr globalClass = AndroidJNI.NewGlobalRef(localClass);
                if (ClearJniExceptionIfAny("NewGlobalRef") || globalClass == IntPtr.Zero)
                {
                    s_bridgeLookupFailed = true;
                    return false;
                }

                IntPtr syncId = AndroidJNI.GetStaticMethodID(localClass, TranscodeMethodName, TranscodeMethodSig);
                if (ClearJniExceptionIfAny("GetStaticMethodID(sync)"))
                {
                    syncId = IntPtr.Zero;
                }

                IntPtr asyncId = AndroidJNI.GetStaticMethodID(localClass, TranscodeAsyncMethodName, TranscodeAsyncMethodSig);
                if (ClearJniExceptionIfAny("GetStaticMethodID(async)"))
                {
                    asyncId = IntPtr.Zero;
                }

                s_bridgeClassGlobalRef = globalClass;
                s_transcodeMethodId = syncId;
                s_transcodeAsyncMethodId = asyncId;
                return syncId != IntPtr.Zero || asyncId != IntPtr.Zero;
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[SpatialImageDecoder] Bridge lookup failed: " + ex.Message);
                s_bridgeLookupFailed = true;
                return false;
            }
            finally
            {
                if (localClass != IntPtr.Zero)
                {
                    AndroidJNI.DeleteLocalRef(localClass);
                }
            }
        }

        private static bool TryTranscodeViaAndroidAsync(byte[] rawBytes, int maxDim, Action<byte[]> onReady)
        {
            if (rawBytes == null || rawBytes.Length == 0 || !EnsureBridgeClass() || s_transcodeAsyncMethodId == IntPtr.Zero)
            {
                return false;
            }

            UnityMainThreadDispatcher dispatcher = UnityMainThreadDispatcher.Instance;
            if (dispatcher == null)
            {
                return false;
            }

            IntPtr jInput = IntPtr.Zero;
            IntPtr jProxy = IntPtr.Zero;
            BytesCallbackProxy proxy = null;
            bool registered = false;
            try
            {
                var signedInput = new sbyte[rawBytes.Length];
                Buffer.BlockCopy(rawBytes, 0, signedInput, 0, rawBytes.Length);

                jInput = AndroidJNI.ToSByteArray(signedInput);
                if (ClearJniExceptionIfAny("ToSByteArray") || jInput == IntPtr.Zero)
                {
                    return false;
                }

                proxy = new BytesCallbackProxy(dispatcher, onReady);
                jProxy = AndroidJNIHelper.CreateJavaProxy(proxy);
                if (ClearJniExceptionIfAny("CreateJavaProxy") || jProxy == IntPtr.Zero)
                {
                    return false;
                }

                RegisterInFlightProxy(proxy);
                registered = true;

                var args = new jvalue[3];
                args[0].l = jInput;
                args[1].i = maxDim > 0 ? maxDim : DefaultMaxDim;
                args[2].l = jProxy;

                AndroidJNI.CallStaticVoidMethod(s_bridgeClassGlobalRef, s_transcodeAsyncMethodId, args);
                GC.KeepAlive(proxy);
                if (ClearJniExceptionIfAny("CallStaticVoidMethod(async)"))
                {
                    ReleaseInFlightProxy(proxy);
                    registered = false;
                    return false;
                }

                return true;
            }
            catch (Exception ex)
            {
                if (registered)
                {
                    ReleaseInFlightProxy(proxy);
                }
                Debug.LogWarning("[SpatialImageDecoder] Android async image transcode dispatch failed: " + ex.Message);
                return false;
            }
            finally
            {
                if (jProxy != IntPtr.Zero)
                {
                    AndroidJNI.DeleteLocalRef(jProxy);
                }
                if (jInput != IntPtr.Zero)
                {
                    AndroidJNI.DeleteLocalRef(jInput);
                }
            }
        }

        private static byte[] TranscodeViaAndroid(byte[] rawBytes, int maxDim)
        {
            if (rawBytes == null || rawBytes.Length == 0 || !EnsureBridgeClass() || s_transcodeMethodId == IntPtr.Zero)
            {
                return null;
            }

            IntPtr jInput = IntPtr.Zero;
            IntPtr jOutput = IntPtr.Zero;
            try
            {
                var signedInput = new sbyte[rawBytes.Length];
                Buffer.BlockCopy(rawBytes, 0, signedInput, 0, rawBytes.Length);

                jInput = AndroidJNI.ToSByteArray(signedInput);
                if (ClearJniExceptionIfAny("ToSByteArray") || jInput == IntPtr.Zero)
                {
                    return null;
                }

                var args = new jvalue[2];
                args[0].l = jInput;
                args[1].i = maxDim > 0 ? maxDim : DefaultMaxDim;

                jOutput = AndroidJNI.CallStaticObjectMethod(s_bridgeClassGlobalRef, s_transcodeMethodId, args);
                if (ClearJniExceptionIfAny("CallStaticObjectMethod") || jOutput == IntPtr.Zero)
                {
                    return null;
                }

                sbyte[] signedOutput = AndroidJNI.FromSByteArray(jOutput);
                if (ClearJniExceptionIfAny("FromSByteArray") || signedOutput == null || signedOutput.Length == 0)
                {
                    return null;
                }

                var result = new byte[signedOutput.Length];
                Buffer.BlockCopy(signedOutput, 0, result, 0, signedOutput.Length);
                return result;
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[SpatialImageDecoder] Android image transcode failed: " + ex.Message);
                return null;
            }
            finally
            {
                if (jOutput != IntPtr.Zero)
                {
                    AndroidJNI.DeleteLocalRef(jOutput);
                }
                if (jInput != IntPtr.Zero)
                {
                    AndroidJNI.DeleteLocalRef(jInput);
                }
            }
        }
#endif
    }
}
