using System;
using System.Threading;
using System.Threading.Tasks;

namespace SimplyLocalize.Components
{
    internal sealed class LocalizationSetUsage
    {
        private Request current;

        internal Task Bind(LocalizationRuntime runtime, string channel, string set)
        {
            if (current != null && current.Matches(runtime, channel, set)) return Task.CompletedTask;
            var previous = current;
            current = runtime != null && set != null ? new Request(runtime, channel, set) : null;
            // Publish the request before acquisition: an in-memory provider can notify subscribers synchronously.
            if (current != null) Localization.Observe(current.Load());
            return previous?.Release() ?? Task.CompletedTask;
        }

        private sealed class Request
        {
            private readonly LocalizationRuntime runtime;
            private readonly string channel, set;
            private readonly CancellationTokenSource cancellation = new();
            private readonly TaskCompletionSource<LocalizationSetLease> acquired = new();
            private bool failed;

            internal Request(LocalizationRuntime runtime, string channel, string set)
            { this.runtime = runtime; this.channel = channel; this.set = set; }

            internal bool Matches(LocalizationRuntime next, string nextChannel, string nextSet) =>
                !failed && runtime == next && channel == nextChannel && set == nextSet;

            internal async Task Load()
            {
                LocalizationSetLease lease = null;
                try { lease = await runtime.AcquireSetAsync(channel, set, cancellation.Token); }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested || runtime.IsReleased) { }
                catch { failed = true; throw; }
                finally { acquired.SetResult(lease); cancellation.Dispose(); }
            }

            internal async Task Release()
            {
                if (!acquired.Task.IsCompleted) cancellation.Cancel();
                var lease = await acquired.Task;
                if (lease != null) await lease.ReleaseAsync();
            }
        }
    }
}
