using System;
using Unity.Collections;

namespace PhotonVR.Rendering.Depth3D
{
    /// <summary>
    /// Asynchronous monocular video depth inference provider contract.
    /// Implementations must never block the Unity main thread during frame submission or result polling,
    /// and native handles must be strictly owned by the background worker thread.
    /// </summary>
    public interface IVideoDepthProvider : IDisposable
    {
        int InputWidth { get; }
        int InputHeight { get; }
        bool IsReady { get; }
        bool IsInitializing { get; }
        bool HasInitFailed { get; }
        int ConsecutiveErrors { get; }
        bool IsHealthy { get; }
        string BackendName { get; }
        string LastError { get; }
        float LastInferMs { get; }
        long CompletedFrames { get; }

        void EnsureInitialized();
        void RetryInitialize();
        void NotifyVideoChanged(long depthVersion);

        /// <summary>
        /// Submits the latest RGBA8 frame into a single-slot mailbox (overwriting any unconsumed frame).
        /// Returns false if not ready/healthy or input dimensions mismatch.
        /// </summary>
        bool SubmitRgbaFrame(
            NativeArray<byte> rgba,
            int width,
            int height,
            bool flipY,
            long depthVersion,
            bool rotatedPortrait);

        /// <summary>
        /// Consumes the latest completed R8 nearness map matching <paramref name="expectedDepthVersion"/>.
        /// Returns false if no new matching frame is ready.
        /// </summary>
        bool TryConsumeLatest(
            long expectedDepthVersion,
            byte[] destR8,
            out bool rotatedPortrait,
            out float inferMs,
            out bool sceneCut);
    }
}
