using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace SlimeHelper
{
    /// <summary>
    /// Executes independent read-only tool batches concurrently with bounded parallelism
    /// while preserving deterministic output order.
    /// </summary>
    public static class ParallelToolExecutor
    {
        public const int DefaultMaxConcurrency = 4;

        /// <summary>
        /// Runs up to <paramref name="maxConcurrency"/> async operations simultaneously
        /// and returns their results in the exact order of <paramref name="operations"/>.
        /// </summary>
        public static async Task<T[]> RunBoundedAsync<T>(
            IReadOnlyList<Func<CancellationToken, Task<T>>> operations,
            int maxConcurrency = DefaultMaxConcurrency,
            CancellationToken ct = default)
        {
            if (operations == null || operations.Count == 0) return [];

            int limit = Math.Max(1, maxConcurrency);
            using var gate = new SemaphoreSlim(limit, limit);
            var tasks = new Task<T>[operations.Count];

            for (int i = 0; i < operations.Count; i++)
            {
                var op = operations[i];
                tasks[i] = RunSingleAsync(op, gate, ct);
            }

            return await Task.WhenAll(tasks);
        }

        /// <summary>
        /// Runs independent read-only query batches (Calendar, GitHub, Web, Slack) in parallel
        /// and appends each non-empty batch output in deterministic order to <paramref name="initialFollowUp"/>.
        /// </summary>
        public static async Task<string> RunReadOnlyBatchesAsync(
            string initialFollowUp,
            IReadOnlyList<Func<CancellationToken, Task<string>>> readOnlyBatches,
            int maxConcurrency = DefaultMaxConcurrency,
            CancellationToken ct = default)
        {
            if (readOnlyBatches == null || readOnlyBatches.Count == 0)
            {
                return initialFollowUp ?? "";
            }

            string[] outputs = await RunBoundedAsync(readOnlyBatches, maxConcurrency, ct);

            var sb = new StringBuilder(initialFollowUp ?? "");
            foreach (string part in outputs)
            {
                if (!string.IsNullOrWhiteSpace(part))
                {
                    if (sb.Length > 0 && !sb.ToString().EndsWith('\n'))
                    {
                        sb.AppendLine();
                    }
                    sb.Append(part);
                }
            }

            return sb.ToString();
        }

        private static async Task<T> RunSingleAsync<T>(
            Func<CancellationToken, Task<T>> operation,
            SemaphoreSlim gate,
            CancellationToken ct)
        {
            await gate.WaitAsync(ct);
            try
            {
                return await operation(ct);
            }
            finally
            {
                gate.Release();
            }
        }
    }
}
