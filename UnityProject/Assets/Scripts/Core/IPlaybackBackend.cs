using System;

namespace PhotonVR.Core
{
    /// <summary>
    /// Abstraction over concrete playback paths:
    /// - Path A: Unity VideoPlayer -> RenderTexture (sampleable)
    /// - Path B: Media3 ExoPlayer -> Android Surface -> XR Composition Layer (M2 comparison)
    /// - Hosted: Official closed SDK view adapter (if D0 channel requires it)
    /// </summary>
    public interface IPlaybackBackend
    {
        string BackendName { get; }
        PlaybackOutputType OutputType { get; }
        bool CanSampleTexture { get; }

        double CurrentTimeSeconds { get; }
        double DurationSeconds { get; }
        bool IsPlaying { get; }

        event Action<long> Prepared;
        event Action<long> FirstFrameSubmitted;
        event Action<long> FirstFrameDisplayed;
        event Action<long, int, int, int, float> VideoGeometryReady;
        event Action<long, PlaybackErrorKind, string> PlaybackFailed;
        event Action<long> PlaybackCompleted;

        void Prepare(MediaItem item, long requestId);
        void Play();
        void Pause();
        void StopAudioImmediately();
        void Seek(double seconds);
        void SetMuted(bool muted);
        void SetPlaybackSpeed(float speed);
        void Release();
    }
}
