using System;
using System.Threading;
using System.Threading.Tasks;

namespace PhotonVR.Core
{
    /// <summary>
    /// Fire-and-forget task observation helpers.
    /// Pure C# 5.0 with zero UnityEngine dependencies.
    /// </summary>
    public static class TaskSafety
    {
        /// <summary>
        /// Safely observes faults on a fire-and-forget <see cref="Task"/> so unobserved exceptions
        /// never escalate to <see cref="TaskScheduler.UnobservedTaskException"/>.
        /// Ignores <see cref="OperationCanceledException"/> and canceled tasks.
        /// </summary>
        public static void Forget(Task task, Action<Exception> onError = null)
        {
            if (task == null)
            {
                return;
            }

            if (task.IsCompleted)
            {
                if (task.IsFaulted)
                {
                    ReportFault(task.Exception, onError);
                }
                return;
            }

            task.ContinueWith(
                delegate(Task completed)
                {
                    ReportFault(completed.Exception, onError);
                },
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }

        private static void ReportFault(AggregateException aggregate, Action<Exception> onError)
        {
            if (aggregate == null)
            {
                return;
            }

            AggregateException flattened = aggregate.Flatten();
            Exception firstNonCancel = null;
            int nonCancelCount = 0;

            for (int i = 0; i < flattened.InnerExceptions.Count; i++)
            {
                Exception inner = flattened.InnerExceptions[i];
                if (inner is OperationCanceledException)
                {
                    continue;
                }
                if (firstNonCancel == null)
                {
                    firstNonCancel = inner;
                }
                nonCancelCount++;
            }

            if (nonCancelCount == 0 || onError == null)
            {
                return;
            }

            try
            {
                onError(nonCancelCount == 1 ? firstNonCancel : flattened);
            }
            catch
            {
                // Swallow callback failures so the observer continuation itself never faults.
            }
        }
    }
}
