using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace SlimeHelper.Tests
{
    public class ParallelAndBackgroundTests
    {
        [Fact]
        public async Task ParallelToolExecutor_RunsConcurrentlyWithBound_AndPreservesOrder()
        {
            int current = 0;
            int peak = 0;

            var ops = new List<Func<CancellationToken, Task<string>>>
            {
                async ct => { TrackEnter(ref current, ref peak); await Task.Delay(80, ct); Interlocked.Decrement(ref current); return "first"; },
                async ct => { TrackEnter(ref current, ref peak); await Task.Delay(20, ct); Interlocked.Decrement(ref current); return "second"; },
                async ct => { TrackEnter(ref current, ref peak); await Task.Delay(50, ct); Interlocked.Decrement(ref current); return "third"; },
                async ct => { TrackEnter(ref current, ref peak); await Task.Delay(10, ct); Interlocked.Decrement(ref current); return "fourth"; }
            };

            string[] results = await ParallelToolExecutor.RunBoundedAsync(ops, maxConcurrency: 2);

            Assert.Equal(new[] { "first", "second", "third", "fourth" }, results);
            Assert.InRange(peak, 2, 2);
        }

        [Fact]
        public async Task ParallelToolExecutor_RunReadOnlyBatchesAsync_MergesNonEmptyInDeterministicOrder()
        {
            string combined = await ParallelToolExecutor.RunReadOnlyBatchesAsync(
                "[BASE]",
                [
                    async ct => { await Task.Delay(40, ct); return "[CALENDAR]"; },
                    _ => Task.FromResult(""),
                    async ct => { await Task.Delay(10, ct); return "[GITHUB]"; },
                    _ => Task.FromResult("   ")
                ]);

            int calIdx = combined.IndexOf("[CALENDAR]", StringComparison.Ordinal);
            int ghIdx = combined.IndexOf("[GITHUB]", StringComparison.Ordinal);
            Assert.StartsWith("[BASE]", combined);
            Assert.True(calIdx > 0 && ghIdx > calIdx);
        }

        [Theory]
        [InlineData("get_calendar", true)]
        [InlineData("search_web", true)]
        [InlineData("read_file", true)]
        [InlineData("get_open_prs", true)]
        [InlineData("mcp__docs__read_resource", true)]
        [InlineData("edit_file", false)]
        [InlineData("run_command", false)]
        [InlineData("send_slack_message", false)]
        [InlineData("git_commit", false)]
        [InlineData("mcp__linear__create_issue", false)]
        public void IsReadOnlyTool_ClassifiesToolsAccurately(string toolName, bool expectedReadOnly)
        {
            Assert.Equal(expectedReadOnly, SlimeToolManager.IsReadOnlyTool(toolName));
        }

        [Fact]
        public async Task BackgroundAgentQueue_CompletesJobAndRaisesCompletedEvent()
        {
            var doneTcs = new TaskCompletionSource<BackgroundAgentJob>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var queue = new BackgroundAgentQueue(async (job, ct) =>
            {
                await Task.Delay(25, ct);
                return $"Done: {job.Prompt}";
            });
            queue.JobCompleted += j => doneTcs.TrySetResult(j);

            var enqueued = queue.Enqueue("Test Job", "check status", "General");
            var finished = await doneTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.Equal(enqueued.Id, finished.Id);
            Assert.Equal(BackgroundJobStatus.Completed, finished.Status);
            Assert.Equal("Done: check status", finished.Result);
            Assert.NotNull(finished.Duration);
        }

        [Fact]
        public async Task BackgroundAgentQueue_CancelsRunningJobCleanly()
        {
            var startedTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var cancelledTcs = new TaskCompletionSource<BackgroundAgentJob>(TaskCreationOptions.RunContinuationsAsynchronously);

            using var queue = new BackgroundAgentQueue(async (job, ct) =>
            {
                startedTcs.TrySetResult();
                await Task.Delay(TimeSpan.FromSeconds(30), ct);
                return "should not finish";
            });
            queue.JobCancelled += j => cancelledTcs.TrySetResult(j);

            var job = queue.Enqueue("Long Job", "sleep", "General");
            await startedTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.True(queue.Cancel(job.Id));
            var cancelled = await cancelledTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(BackgroundJobStatus.Cancelled, cancelled.Status);
        }

        [Fact]
        public async Task BackgroundAgentQueue_CapturesFailureWithoutCrashingQueue()
        {
            var failedTcs = new TaskCompletionSource<BackgroundAgentJob>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var queue = new BackgroundAgentQueue((job, ct) =>
                throw new InvalidOperationException("Simulated API timeout"));
            queue.JobFailed += j => failedTcs.TrySetResult(j);

            var job = queue.Enqueue("Failing Job", "boom", "General");
            var failed = await failedTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.Equal(job.Id, failed.Id);
            Assert.Equal(BackgroundJobStatus.Failed, failed.Status);
            Assert.Contains("Simulated API timeout", failed.Error);
        }

        private static void TrackEnter(ref int current, ref int peak)
        {
            int now = Interlocked.Increment(ref current);
            int observed;
            do
            {
                observed = Volatile.Read(ref peak);
                if (now <= observed) break;
            } while (Interlocked.CompareExchange(ref peak, now, observed) != observed);
        }
    }
}
