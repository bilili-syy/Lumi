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

        public static async Task<T> RunAsync<T>(Action<Action<string>> invoke, Func<string, T> decode,
            Func<string, string, T> failure, CancellationToken ct, int timeoutMs, Action onCancel = null)
        {
            ct.ThrowIfCancellationRequested();
            var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                timeout.CancelAfter(timeoutMs);
                using (timeout.Token.Register(() => tcs.TrySetCanceled()))
                {
                    try
                    {
                        ct.ThrowIfCancellationRequested();
                        invoke(json => tcs.TrySetResult(json));
                    }
                    catch (Exception)
                    {
                        ct.ThrowIfCancellationRequested();
                        return failure("bridge", "抖音桥接调用失败");
                    }

                    // Resume on the caller's context. Timer callbacks must never call JNI or mutate Unity state.
                    string payload;
                    try { payload = await tcs.Task; }
                    catch (OperationCanceledException)
                    {
                        try { if (onCancel != null) onCancel(); }
                        catch (Exception) { /* Best effort only. Preserve the original cancellation. */ }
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
