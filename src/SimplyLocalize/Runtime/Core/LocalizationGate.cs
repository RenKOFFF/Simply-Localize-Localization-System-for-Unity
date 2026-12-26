using System.Threading;
using System.Threading.Tasks;

namespace SimplyLocalize
{
    internal sealed class LocalizationGate
    {
#if UNITY_WEBGL && !UNITY_EDITOR
        // Single-threaded WebGL cannot rely on thread-pool dispatch for contended
        // SemaphoreSlim continuations. Keep FIFO waiters on Unity's player loop.
        private readonly System.Collections.Generic.LinkedList<bool> waiters = new();
        private bool held;

        internal async Task WaitAsync(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var waiter = waiters.AddLast(true);
            try
            {
                while (held || waiters.First != waiter)
                {
                    await Task.Yield();
                    token.ThrowIfCancellationRequested();
                }
                held = true;
            }
            finally { waiters.Remove(waiter); }
        }

        internal void Release() => held = false;
#else
        private readonly SemaphoreSlim gate = new(1, 1);
        internal Task WaitAsync(CancellationToken token) => gate.WaitAsync(token);
        internal void Release() => gate.Release();
#endif
    }
}
