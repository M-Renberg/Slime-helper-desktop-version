using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace SlimeHelper.Tests
{
    public class SlimeAgentRunnerTests
    {
        private sealed class DummyProvider : IAiProvider
        {
            public string Name => "Dummy";
            public Task<string> GetResponseAsync(string prompt, string apiKey) =>
                Task.FromResult("ok");
            public Task<AiAgentResponse> GetAgentResponseAsync(
                string systemContext,
                IReadOnlyList<AiConversationTurn> turns,
                IReadOnlyList<AiToolDefinition>? tools,
                string apiKey,
                Action<string>? onTextDelta = null,
                CancellationToken ct = default) =>
                Task.FromResult(new AiAgentResponse("ok", []));
        }

        [Fact]
        public async Task RunAsync_SingleTurn_StreamsPreviewAndReturnsFinalResponse()
        {
            var runner = new SlimeAgentRunner();
            var previews = new List<string>();

            var result = await runner.RunAsync(new SlimeAgentRunRequest
            {
                OriginalPrompt = "Hello Slime",
                ActiveThread = "General",
                SystemContext = "sys",
                ConversationTurns = [AiConversationTurn.User("Hello Slime")],
                Tools = [],
                Provider = new DummyProvider(),
                ApiKey = "test-key",
                OnStreamPreview = p => previews.Add(p),
                AskAgentAsync = (sys, turns, tools, prov, key, onDelta, ct) =>
                {
                    onDelta?.Invoke("Hello ");
                    onDelta?.Invoke("world!");
                    return Task.FromResult(new AiAgentResponse("Hello world!", [])
                    {
                        UsedFallback = true,
                        ModelUsed = "gemini-2.5-flash"
                    });
                },
                ProcessTurnAsync = (resp, isFirst) => Task.FromResult(new SlimeAgentTurnOutput
                {
                    CleanResponse = resp.Text,
                    FollowUpPrompt = ""
                })
            });

            Assert.Equal("Hello world!", result.FinalResponse);
            Assert.Equal("gemini-2.5-flash", result.FallbackModelUsed);
            Assert.Equal(0, result.RoundsExecuted);
            Assert.Contains("Hello world!", previews);
        }

        [Fact]
        public async Task RunAsync_MultiTurnToolCall_FeedsToolResultsBackAndCompletes()
        {
            var runner = new SlimeAgentRunner();
            int callIndex = 0;
            var turns = new List<AiConversationTurn> { AiConversationTurn.User("Check status") };

            var result = await runner.RunAsync(new SlimeAgentRunRequest
            {
                OriginalPrompt = "Check status",
                ActiveThread = "General",
                SystemContext = "sys",
                ConversationTurns = turns,
                Tools = [],
                Provider = new DummyProvider(),
                ApiKey = "test-key",
                AskAgentAsync = (sys, convTurns, tools, prov, key, onDelta, ct) =>
                {
                    callIndex++;
                    if (callIndex == 1)
                    {
                        return Task.FromResult(new AiAgentResponse(
                            "",
                            [new AiToolCall("call_1", "get_status", new Dictionary<string, string>())]));
                    }
                    return Task.FromResult(new AiAgentResponse("Everything is green!", []));
                },
                ProcessTurnAsync = (resp, isFirst) =>
                {
                    if (isFirst)
                    {
                        return Task.FromResult(new SlimeAgentTurnOutput
                        {
                            CleanResponse = "Checking...",
                            FollowUpPrompt = "Status: ALL_OK"
                        });
                    }
                    return Task.FromResult(new SlimeAgentTurnOutput
                    {
                        CleanResponse = resp.Text,
                        FollowUpPrompt = ""
                    });
                }
            });

            Assert.Equal(2, callIndex);
            Assert.Equal(1, result.RoundsExecuted);
            Assert.Equal("Everything is green!", result.FinalResponse);
            Assert.Contains(turns, t => t.Role == "tool");
        }

        [Fact]
        public async Task RunAsync_EnforcesMaxRoundsSafetyCap()
        {
            var runner = new SlimeAgentRunner();
            int calls = 0;

            var result = await runner.RunAsync(new SlimeAgentRunRequest
            {
                OriginalPrompt = "Loop forever",
                ActiveThread = "General",
                SystemContext = "sys",
                ConversationTurns = [AiConversationTurn.User("Loop forever")],
                Tools = [],
                Provider = new DummyProvider(),
                ApiKey = "test-key",
                MaxRounds = 2,
                AskAgentAsync = (sys, turns, tools, prov, key, onDelta, ct) =>
                {
                    calls++;
                    return Task.FromResult(new AiAgentResponse($"Turn {calls}", []));
                },
                ProcessTurnAsync = (resp, isFirst) => Task.FromResult(new SlimeAgentTurnOutput
                {
                    CleanResponse = resp.Text,
                    FollowUpPrompt = "Still need more data"
                })
            });

            // 1 initial turn + 2 follow-up rounds = 3 total calls
            Assert.Equal(3, calls);
            Assert.Equal(2, result.RoundsExecuted);
            Assert.False(runner.IsTurnStreaming);
            Assert.Equal("Turn 3", result.FinalResponse);
        }

        [Fact]
        public async Task RunAsync_ThrowsWhenProviderReturnsError()
        {
            var runner = new SlimeAgentRunner();

            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => runner.RunAsync(new SlimeAgentRunRequest
            {
                OriginalPrompt = "Hi",
                ActiveThread = "General",
                SystemContext = "sys",
                ConversationTurns = [AiConversationTurn.User("Hi")],
                Tools = [],
                Provider = new DummyProvider(),
                ApiKey = "test-key",
                AskAgentAsync = (sys, turns, tools, prov, key, onDelta, ct) =>
                    Task.FromResult(new AiAgentResponse("429 Too Many Requests", [], IsError: true)),
                ProcessTurnAsync = (resp, isFirst) => Task.FromResult(new SlimeAgentTurnOutput())
            }));

            Assert.Contains("429", ex.Message);
        }

        [Fact]
        public void BuildToolGuidance_HandlesWriteFailuresAndCheckFailures()
        {
            string tooManyFails = SlimeAgentRunner.BuildToolGuidance("fix bug", "error", writeFailureCount: 3, modificationCount: 0);
            Assert.Contains("Stop attempting edit_file", tooManyFails);

            string checkFailed = SlimeAgentRunner.BuildToolGuidance("fix bug", "[CHECK RESULT: build - FAILED]", writeFailureCount: 0, modificationCount: 1);
            Assert.Contains("FAILED", checkFailed);
            Assert.Contains("FIX the error", checkFailed);
        }
    }
}
