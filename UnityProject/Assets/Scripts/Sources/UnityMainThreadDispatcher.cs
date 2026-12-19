using System;
using System.Collections.Generic;
using UnityEngine;

namespace PhotonVR.Sources
{
    /// <summary>
    /// Marshals asynchronous Android Java bridge callbacks safely onto Unity's main thread.
    /// </summary>
    public sealed class UnityMainThreadDispatcher : MonoBehaviour
    {
        private static UnityMainThreadDispatcher _instance;
        private readonly Queue<Action> _queue = new Queue<Action>();
        private readonly object _lock = new object();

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
            while (true)
            {
                Action next = null;
                lock (_lock)
                {
                    if (_queue.Count > 0)
                    {
                        next = _queue.Dequeue();
                    }
                }
                if (next == null) break;
                try
                {
                    next();
                }
                catch (Exception ex)
                {
                    Debug.LogError("[MainThreadDispatcher] Callback exception: " + ex.Message);
                }
            }
        }
    }
}
