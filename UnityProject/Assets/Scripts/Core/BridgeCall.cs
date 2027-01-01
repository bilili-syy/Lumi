using System;
using System.Threading;
using System.Threading.Tasks;

namespace PhotonVR.Core
{
    public static class BridgeCall
    {
        public const int DefaultTimeoutMs = 18000;
        public const int LoginTimeoutMs = 15000;
        public const int DownloadTimeoutMs = 30000;

        private static void NotifyCancellation(Action onCancel)
        {
            try { if (onCancel != null) onCancel(); }
            catch (Exception) { /* Preserve cancellation even when JNI is unavailable. */ }
        }

        public static async Task<T> RunAsync<T>(Action<Action<string>> invoke, Func<string, T> decode,
            Func<string, string, T> failure, CancellationToken ct, int timeoutMs, Action onCancel = null,
            bool cancelImmediately = false)
        {
            ct.ThrowIfCancellationRequested();
            var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                timeout.CancelAfter(timeoutMs);
                // Only thread-safe cancellation hooks can run on the token's thread. Serialize
                // dispatch with cancellation so a timeout cannot slip past an unissued JNI call.
                object dispatch = new object();
                bool issued = false;
                using (timeout.Token.Register(() =>
                {
                    lock (dispatch)
                    {
                        if (tcs.TrySetCanceled() && issued && cancelImmediately)
                            NotifyCancellation(onCancel);
                    }
                }))
                {
                    try
                    {
                        lock (dispatch)
                        {
                            if (!timeout.IsCancellationRequested)
                            {
                                issued = true;
                                invoke(json => tcs.TrySetResult(json));
                            }
                        }
                    }
                    catch (Exception)
                    {
                        ct.ThrowIfCancellationRequested();
                        return failure("bridge", "抖音桥接调用失败");
                    }

                    // Decode and ordinary cleanup still run on the caller's context.
                    string payload;
                    try { payload = await tcs.Task; }
                    catch (OperationCanceledException)
                    {
                        if (issued && !cancelImmediately) NotifyCancellation(onCancel);
                        ct.ThrowIfCancellationRequested();
                        return failure("timeout", "请求超时，请重试");
                    }
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        if (!string.IsNullOrEmpty(payload)) return decode(payload);
                    }
                    catch (Exception) { ct.ThrowIfCancellationRequested(); }
                    return failure("parse", "响应格式错误");
                }
            }
        }
    }
}
