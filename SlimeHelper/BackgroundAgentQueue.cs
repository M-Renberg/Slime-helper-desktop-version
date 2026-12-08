using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SlimeHelper
{
    public enum BackgroundJobStatus
    {
        Queued,
        Running,
        Completed,
        Failed,
        Cancelled
    }

    public sealed class BackgroundAgentJob
    {
        public string Id { get; init; } = "bg-" + Guid.NewGuid().ToString("N")[..6];
        public string Title { get; init; } = "";
        public string Prompt { get; init; } = "";
        public string ThreadId { get; init; } = "General";
        public string? WorkingDir { get; init; }
        public string Source { get; init; } = "Background";
        public BackgroundJobStatus Status { get; set; } = BackgroundJobStatus.Queued;
        public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.Now;
        public DateTimeOffset? StartedAt { get; set; }
        public DateTimeOffset? CompletedAt { get; set; }
        public string Result { get; set; } = "";
        public string Error { get; set; } = "";

        public TimeSpan? Duration => StartedAt.HasValue
            ? (CompletedAt ?? DateTimeOffset.Now) - StartedAt.Value
            : null;
    }

    /// <summary>
    /// Manages asynchronous background agent jobs (e.g. /bg commands and scheduled tasks)
    /// with bounded concurrency, per-job cancellation, and status events so the foreground chat stays responsive.
    /// </summary>
    public sealed class BackgroundAgentQueue : IDisposable
    {
        private readonly Func<BackgroundAgentJob, CancellationToken, Task<string>> _executor;
        private readonly SemaphoreSlim _concurrencyGate;
        private readonly int _maxHistory;
        private readonly object _historyLock = new();
        private readonly List<BackgroundAgentJob> _jobs = new();
        private readonly ConcurrentDictionary<string, CancellationTokenSource> _activeTokens = new(StringComparer.OrdinalIgnoreCase);
        private bool _disposed;

        public event Action<BackgroundAgentJob>? JobStarted;
        public event Action<BackgroundAgentJob>? JobCompleted;
        public event Action<BackgroundAgentJob>? JobFailed;
        public event Action<BackgroundAgentJob>? JobCancelled;

        public BackgroundAgentQueue(
            Func<BackgroundAgentJob, CancellationToken, Task<string>> executor,
            int maxConcurrentJobs = 2,
            int maxHistory = 25)
        {
            _executor = executor ?? throw new ArgumentNullException(nameof(executor));
            _concurrencyGate = new SemaphoreSlim(Math.Max(1, maxConcurrentJobs), Math.Max(1, maxConcurrentJobs));
            _maxHistory = Math.Max(5, maxHistory);
        }

        public BackgroundAgentJob Enqueue(
            string title,
            string prompt,
            string threadId = "General",
            string? workingDir = null,
            string source = "Background")
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            string cleanTitle = string.IsNullOrWhiteSpace(title)
                ? (prompt.Length > 48 ? prompt[..48] + "..." : prompt)
                : title.Trim();

            var job = new BackgroundAgentJob
            {
                Title = cleanTitle,
                Prompt = prompt,
                ThreadId = string.IsNullOrWhiteSpace(threadId) ? "General" : threadId,
                WorkingDir = workingDir,
                Source = string.IsNullOrWhiteSpace(source) ? "Background" : source,
                Status = BackgroundJobStatus.Queued
            };

            var cts = new CancellationTokenSource();
            _activeTokens[job.Id] = cts;

            lock (_historyLock)
            {
                _jobs.Add(job);
                TrimHistoryLocked();
            }

            _ = Task.Run(() => RunJobAsync(job, cts));
            return job;
        }

        public bool Cancel(string jobId)
        {
            if (string.IsNullOrWhiteSpace(jobId)) return false;
            if (_activeTokens.TryGetValue(jobId.Trim(), out var cts))
            {
                try { cts.Cancel(); } catch { }
                return true;
            }
            return false;
        }

        public void CancelAll()
        {
            foreach (var kv in _activeTokens)
            {
                try { kv.Value.Cancel(); } catch { }
            }
        }

        public BackgroundAgentJob? GetJob(string jobId)
        {
            if (string.IsNullOrWhiteSpace(jobId)) return null;
            lock (_historyLock)
            {
                return _jobs.FirstOrDefault(j => string.Equals(j.Id, jobId.Trim(), StringComparison.OrdinalIgnoreCase));
            }
        }

        public List<BackgroundAgentJob> ListJobs()
        {
            lock (_historyLock)
            {
                return _jobs.OrderByDescending(j => j.CreatedAt).ToList();
            }
        }

        public int ActiveCount => _activeTokens.Count;

        private async Task RunJobAsync(BackgroundAgentJob job, CancellationTokenSource cts)
        {
            bool acquired = false;
            try
            {
                await _concurrencyGate.WaitAsync(cts.Token);
                acquired = true;

                job.Status = BackgroundJobStatus.Running;
                job.StartedAt = DateTimeOffset.Now;
                JobStarted?.Invoke(job);

                string output = await _executor(job, cts.Token);

                job.Result = output ?? "";
                job.Status = BackgroundJobStatus.Completed;
                job.CompletedAt = DateTimeOffset.Now;
                JobCompleted?.Invoke(job);
            }
            catch (OperationCanceledException)
            {
                job.Status = BackgroundJobStatus.Cancelled;
                job.CompletedAt = DateTimeOffset.Now;
                JobCancelled?.Invoke(job);
            }
            catch (Exception ex)
            {
                job.Error = ex.Message;
                job.Status = BackgroundJobStatus.Failed;
                job.CompletedAt = DateTimeOffset.Now;
                JobFailed?.Invoke(job);
            }
            finally
            {
                if (acquired)
                {
                    try { _concurrencyGate.Release(); } catch { }
                }
                if (_activeTokens.TryRemove(job.Id, out var removed))
                {
                    removed.Dispose();
                }
            }
        }

        private void TrimHistoryLocked()
        {
            while (_jobs.Count > _maxHistory)
            {
                int idx = _jobs.FindIndex(j => j.Status is BackgroundJobStatus.Completed or BackgroundJobStatus.Failed or BackgroundJobStatus.Cancelled);
                if (idx < 0) break;
                _jobs.RemoveAt(idx);
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            CancelAll();
            _concurrencyGate.Dispose();
        }
    }
}
