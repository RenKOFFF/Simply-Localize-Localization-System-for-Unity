using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace SimplyLocalize.Components
{
    internal sealed class LocalizationSetUsage
    {
        private Request current;
        private readonly Action ready;
        internal LocalizationSetUsage(Action ready = null) => this.ready = ready;
        internal bool Waiting => current != null && !current.HasLease;

        internal Task Bind(LocalizationRuntime runtime, string channel, string set)
        {
            if (current != null && current.Matches(runtime, channel, set)) return Task.CompletedTask;
            var previous = current;
            // Publish first: a runtime observer can rebind this component during a synchronous acquisition.
            var next = current = runtime != null && set != null ? new Request(runtime, channel, set) : null;
            if (next != null) Localization.Observe(next.Load(this));
            return previous?.Release() ?? Task.CompletedTask;
        }

        private sealed class Request
        {
            private readonly LocalizationRuntime runtime;
            private readonly string channel, set;
            private readonly CancellationTokenSource cancellation = new();
            private readonly TaskCompletionSource<LocalizationSetLease> acquired = new();
            private LocalizationSetUsage failedOwner;
            internal bool HasLease { get; private set; }

            internal Request(LocalizationRuntime runtime, string channel, string set)
            { this.runtime = runtime; this.channel = channel; this.set = set; }

            internal bool Matches(LocalizationRuntime next, string nextChannel, string nextSet) =>
                failedOwner == null && runtime == next && channel == nextChannel && set == nextSet;

            internal async Task Load(LocalizationSetUsage owner)
            {
                LocalizationSetLease lease = null;
                try { lease = await runtime.AcquireSetAsync(channel, set, cancellation.Token); }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested || runtime.IsReleased) { }
                catch
                {
                    // A second consumer can recover a temporarily unavailable table.
                    failedOwner = owner;
                    if (owner.ready != null && owner.current == this && !runtime.IsReleased)
                        runtime.Changed += RetryIfAvailable;
                    throw;
                }
                finally { HasLease = lease != null; acquired.SetResult(lease); cancellation.Dispose(); }
                // The component may have rebound (even synchronously in a Changed handler).
                if (owner.current == this && HasLease) owner.ready?.Invoke();
            }

            private void RetryIfAvailable(LocalizationRuntime sender, IReadOnlyList<string> channels)
            {
                if (failedOwner?.current == this && !runtime.IsReleased && runtime.GetChannel(channel).ActiveSetIds.Contains(set))
                    Localization.Observe(failedOwner.Bind(runtime, channel, set));
            }

            internal async Task Release()
            {
                if (failedOwner != null) runtime.Changed -= RetryIfAvailable;
                if (!acquired.Task.IsCompleted) cancellation.Cancel();
                var lease = await acquired.Task;
                if (lease != null) await lease.ReleaseAsync();
            }
        }
    }
}
