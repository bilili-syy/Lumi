using System;
using System.Collections.Generic;
using System.Diagnostics;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace PhotonVR.Sources
{
    /// <summary>
    /// Marshals asynchronous Android Java bridge callbacks safely onto Unity's main thread
    /// with a bounded per-frame budget to protect 90Hz XR frame pacing.
    /// </summary>
    public sealed class UnityMainThreadDispatcher : MonoBehaviour
    {
        public const int MaxActionsPerFrame = 32;
        public const double MaxFrameBudgetMs = 2.5;

        private static UnityMainThreadDispatcher _instance;
        private readonly Queue<Action> _queue = new Queue<Action>();
        private readonly object _lock = new object();
        private readonly Stopwatch _frameBudgetWatch = new Stopwatch();

        public static UnityMainThreadDispatcher Instance
        {
            get
            {
                if (_instance == null)
                {
                    var go = new GameObject("PhotonVR_MainThreadDispatcher");
                    DontDestroyOnLoad(go);
                    _instance = go.AddComponent<UnityMainThreadDispatcher>();
                }
                return _instance;
            }
        }

        public void Enqueue(Action action)
        {
            if (action == null) return;
            lock (_lock)
            {
                _queue.Enqueue(action);
            }
        }

        private void Update()
        {
            Action next = null;
            lock (_lock)
            {
                if (_queue.Count > 0)
                {
                    next = _queue.Dequeue();
                }
            }
            if (next == null) return;

            int processed = 0;
            _frameBudgetWatch.Restart();
            while (true)
            {
                processed++;
                try
                {
                    next();
                }
                catch (Exception ex)
                {
                    Debug.LogError("[MainThreadDispatcher] Callback exception: " + ex.Message);
                }

                if (processed >= MaxActionsPerFrame || _frameBudgetWatch.Elapsed.TotalMilliseconds >= MaxFrameBudgetMs)
                {
                    break;
                }

                next = null;
                lock (_lock)
                {
                    if (_queue.Count > 0)
                    {
                        next = _queue.Dequeue();
                    }
                }
                if (next == null) break;
            }
            _frameBudgetWatch.Stop();
        }
    }
}
