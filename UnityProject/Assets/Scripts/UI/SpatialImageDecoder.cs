#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
using System;
#endif
using UnityEngine;

namespace PhotonVR.UI
{
    /// <summary>
    /// Decodes downloaded image bytes into a Texture2D.
    /// Fast-paths Unity's built-in JPEG/PNG LoadImage; on Android falls back to
    /// DouyinUnityBridge.transcodeImageToJpeg for signed WebP/HEIC/GIF live covers and avatars.
    /// </summary>
    public static class SpatialImageDecoder
    {
#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
        private const string BridgeClassName = "com/photonvr/douyin/DouyinUnityBridge";
        private const string TranscodeMethodName = "transcodeImageToJpeg";
        private const string TranscodeMethodSig = "([BI)[B";

        private static IntPtr s_bridgeClassGlobalRef;
        private static IntPtr s_transcodeMethodId;
        private static bool s_bridgeLookupFailed;
#endif

        public static bool TryLoadImage(Texture2D tex, byte[] bytes, int maxDim = 512)
        {
            if (tex == null || bytes == null || bytes.Length == 0)
            {
                return false;
            }

            if (tex.LoadImage(bytes, markNonReadable: false))
            {
                return true;
            }

#if UNITY_ANDROID && !UNITY_EDITOR && ENABLE_PERSONAL_DOUYIN
            byte[] transcoded = TranscodeViaAndroid(bytes, maxDim);
            if (transcoded != null && transcoded.Length > 0)
            {
                return tex.LoadImage(transcoded, markNonReadable: false);
            }
#endif
            return false;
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

        private static bool EnsureBridgeMethod()
        {
            if (s_bridgeClassGlobalRef != IntPtr.Zero && s_transcodeMethodId != IntPtr.Zero)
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

                IntPtr methodId = AndroidJNI.GetStaticMethodID(localClass, TranscodeMethodName, TranscodeMethodSig);
                if (ClearJniExceptionIfAny("GetStaticMethodID") || methodId == IntPtr.Zero)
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

                s_bridgeClassGlobalRef = globalClass;
                s_transcodeMethodId = methodId;
                return true;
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

        private static byte[] TranscodeViaAndroid(byte[] rawBytes, int maxDim)
        {
            if (rawBytes == null || rawBytes.Length == 0 || !EnsureBridgeMethod())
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
                args[1].i = maxDim > 0 ? maxDim : 512;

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
