using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace SlimeHelper.Tests
{
    public class ThreadCompactionServiceTests
    {
        private sealed class FakeSummaryProvider : IAiProvider
        {
            private readonly Func<string, string> _responder;
            public string Name => "FakeSummary";

            public FakeSummaryProvider(Func<string, string> responder) => _responder = responder;

            public Task<string> GetResponseAsync(string prompt, string apiKey) =>
                Task.FromResult(_responder(prompt));

            public Task<AiAgentResponse> GetAgentResponseAsync(
                string systemContext,
                IReadOnlyList<AiConversationTurn> turns,
                IReadOnlyList<AiToolDefinition>? tools,
                string apiKey,
                Action<string>? onTextDelta = null,
                CancellationToken ct = default) =>
                Task.FromResult(new AiAgentResponse("unused", []));
        }

        [Fact]
        public void ParseCompactionPayload_HandlesFencedJson_ClampsImportance_AndCapsAtThreeMemories()
        {
            const string raw = """
                Here is the result:
                ```json
                {
                  "summary": "Goal: Add DPAPI encryption. Decision: Use CryptProtectData.",
                  "memories": [
                    { "key": "DPAPI Choice!", "category": "Architecture", "content": "Secrets use Windows DPAPI.", "tags": ["#security", "dpapi"], "importance": 9 },
                    { "key": "second_mem", "category": "UserPreference", "content": "User prefers Swedish replies.", "tags": ["lang"], "importance": 0 },
                    { "key": "third_mem", "category": "UnknownCat", "content": "Third fact.", "tags": [], "importance": 4 },
                    { "key": "fourth_should_be_capped", "category": "Fact", "content": "Fourth fact.", "tags": [], "importance": 3 }
                  ]
                }
                ```
                """;

            var payload = ThreadCompactionService.ParseCompactionPayload(raw);

            Assert.NotNull(payload);
            Assert.Contains("DPAPI encryption", payload!.Summary);
            Assert.Equal(3, payload.Memories.Count);
            Assert.Equal("dpapi_choice", payload.Memories[0].Key);
            Assert.Equal(MemoryCategory.Architecture, payload.Memories[0].Category);
            Assert.Equal(5, payload.Memories[0].Importance);
            Assert.Equal(["security", "dpapi"], payload.Memories[0].Tags);
            Assert.Equal(1, payload.Memories[1].Importance);
            Assert.Equal(MemoryCategory.Fact, payload.Memories[2].Category);
        }

        [Fact]
        public async Task CompactAndExtractAsync_UpdatesSummaryAndPersistsDeduplicatedMemories()
        {
            string tempBrain = Path.Combine(Path.GetTempPath(), "SlimeCompactTests_" + Guid.NewGuid().ToString("N"));
            try
            {
                var brain = new SlimeBrainManager(brainRootOverride: tempBrain);
                brain.RememberFact("existing_pref", "User prefers concise Swedish answers in chat.", MemoryCategory.UserPreference);

                var provider = new FakeSummaryProvider(_ => """
                {
                  "summary": "Goals: Upgrade Slime memory. Decisions: Use LLM compaction with deduplication.",
                  "memories": [
                    { "key": "dup_pref", "category": "UserPreference", "content": "User prefers concise Swedish answers in chat.", "tags": ["style"], "importance": 4 },
                    { "key": "compaction_arch", "category": "Architecture", "content": "Thread compaction runs in background via ThreadCompactionService.", "tags": ["memory"], "importance": 5 }
                  ]
                }
                """);

                using var svc = new ThreadCompactionService();
                var rolled = new List<SlimeMemoryMessage>
                {
                    new() { Role = "User", Content = "Let's add LLM compaction to SlimeBrain." },
                    new() { Role = "Slime", Content = "Great idea, I'll design ThreadCompactionService." }
                };

                var result = await svc.CompactAndExtractAsync("#slime", "Earlier note", rolled, brain, provider, "test-key");

                Assert.True(result.UsedLlm);
                Assert.Contains("LLM compaction", result.Summary);
                Assert.Equal(result.Summary, brain.GetThreadSummary("#slime"));

                // Duplicate preference must be skipped, only the new architecture node saved
                Assert.Single(result.ExtractedMemories);
                Assert.Equal("compaction_arch", result.ExtractedMemories[0].Key);
                Assert.Equal("#slime", result.ExtractedMemories[0].RelatedRepoOrTag);
            }
            finally
            {
                try { Directory.Delete(tempBrain, recursive: true); } catch { }
            }
        }

        [Fact]
        public async Task CompactAndExtractAsync_FallsBackGracefully_WhenProviderFailsOrKeyMissing()
        {
            string tempBrain = Path.Combine(Path.GetTempPath(), "SlimeCompactFallback_" + Guid.NewGuid().ToString("N"));
            try
            {
                var brain = new SlimeBrainManager(brainRootOverride: tempBrain);
                brain.SetThreadSummary("General", "Existing rolling summary");

                var throwingProvider = new FakeSummaryProvider(_ => throw new InvalidOperationException("Network down"));
                using var svc = new ThreadCompactionService();
                var rolled = new List<SlimeMemoryMessage>
                {
                    new() { Role = "User", Content = "Hello" }
                };

                var resFail = await svc.CompactAndExtractAsync("General", "Existing rolling summary", rolled, brain, throwingProvider, "test-key");
                Assert.False(resFail.UsedLlm);
                Assert.Equal("Existing rolling summary", resFail.Summary);
                Assert.Empty(resFail.ExtractedMemories);

                var resNoKey = await svc.CompactAndExtractAsync("General", "Existing rolling summary", rolled, brain, throwingProvider, "");
                Assert.False(resNoKey.UsedLlm);
                Assert.Equal("Existing rolling summary", resNoKey.Summary);
            }
            finally
            {
                try { Directory.Delete(tempBrain, recursive: true); } catch { }
            }
        }

        [Fact]
        public void SlimeBrainManager_SaveMessage_RaisesMessagesEvictedWhenExceedingMaxHistory()
        {
            string tempBrain = Path.Combine(Path.GetTempPath(), "SlimeEvictTests_" + Guid.NewGuid().ToString("N"));
            try
            {
                var brain = new SlimeBrainManager(brainRootOverride: tempBrain);
                int evictedCount = 0;
                brain.MessagesEvicted += (thread, msgs) =>
                {
                    if (thread == "General") evictedCount += msgs.Count;
                };

                for (int i = 0; i < SlimeBrainManager.MaxHistoryMessagesPerThread + 3; i++)
                {
                    brain.SaveMessage("General", "User", $"Message #{i}");
                }

                Assert.Equal(3, evictedCount);
            }
            finally
            {
                try { Directory.Delete(tempBrain, recursive: true); } catch { }
            }
        }
    }
}
