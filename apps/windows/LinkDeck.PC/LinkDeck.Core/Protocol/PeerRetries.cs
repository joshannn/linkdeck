using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using LinkDeck.Core.Logging;

namespace LinkDeck.Core.Protocol;

internal sealed class PeerRetries(Func<int, CancellationToken, Task>? pause = null)
{
    private readonly Dictionary<string, CancellationTokenSource> _jobs = new();
    private readonly Func<int, CancellationToken, Task> _delay = pause ?? Task.Delay;

    internal bool Pending(string id) { lock (_jobs) return _jobs.ContainsKey(id); }

    internal void Schedule(string id, Func<bool> eligible, Func<CancellationToken, Task> attempt)
    {
        lock (_jobs)
        {
            if (_jobs.ContainsKey(id) || !eligible()) return;
            var job = new CancellationTokenSource();
            _jobs.Add(id, job);
            _ = RunAsync(id, job, eligible, attempt);
        }
    }

    private async Task RunAsync(string id, CancellationTokenSource job, Func<bool> eligible,
        Func<CancellationToken, Task> attempt)
    {
        try
        {
            long wait = 0;
            while (!job.IsCancellationRequested && eligible())
            {
                wait = ConnectionManager.GetNextBackoffDelay(wait);
                await _delay((int)wait, job.Token).ConfigureAwait(false);
                if (job.IsCancellationRequested || !eligible()) break;
                await attempt(job.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (job.IsCancellationRequested) { }
        catch (Exception ex) { FileLogger.Warning("Reconnect", $"Retry ended ({ex.GetType().Name})"); }
        finally
        {
            lock (_jobs)
            {
                if (_jobs.GetValueOrDefault(id) == job) _jobs.Remove(id);
                job.Dispose();
            }
        }
    }

    internal void Reset(string id)
    {
        lock (_jobs)
            if (_jobs.Remove(id, out var job)) job.Cancel();
    }

    internal void Stop()
    {
        lock (_jobs)
            foreach (var id in new List<string>(_jobs.Keys)) Reset(id);
    }
}
