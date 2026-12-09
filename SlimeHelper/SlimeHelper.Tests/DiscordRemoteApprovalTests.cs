using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace SlimeHelper.Tests
{
    public class DiscordRemoteApprovalTests
    {
        private sealed class FakeDiscordHttpHandler : HttpMessageHandler
        {
            public List<(string Url, string Body)> SentRequests { get; } = [];
            public string? LastRequestId { get; private set; }
            public TaskCompletionSource<string> MessagePostedTcs { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                string url = request.RequestUri?.ToString() ?? "";
                string body = request.Content != null ? await request.Content.ReadAsStringAsync(cancellationToken) : "";
                SentRequests.Add((url, body));

                var match = Regex.Match(body, @"slime_approve:([a-zA-Z0-9]+)");
                if (match.Success)
                {
                    LastRequestId = match.Groups[1].Value;
                    MessagePostedTcs.TrySetResult(LastRequestId);
                }

                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("{\"id\":\"msg_1\"}", Encoding.UTF8, "application/json")
                };
            }
        }

        [Fact]
        public async Task RemoteApproval_ApprovesForAllowlistedUser_AndRejectsUnauthorizedUser()
        {
            var handler = new FakeDiscordHttpHandler();
            using var http = new HttpClient(handler);
            using var bridge = new DiscordBridgeService(http);

            var approvalTask = bridge.RequestRemoteApprovalAsync(
                channelId: "chan_123",
                title: "Comment on PR #42",
                details: "LGTM!",
                timeoutSeconds: 10,
                tokenOverride: "bot_tok");

            string reqId = await handler.MessagePostedTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));

            // 1. Unauthorized user taps Approve -> must NOT resolve the approval!
            var unauthPayload = JsonNode.Parse($$"""
            {
              "id": "int_1",
              "token": "tok_1",
              "user": { "id": "intruder_999" },
              "data": { "custom_id": "slime_approve:{{reqId}}" }
            }
            """)!;
            bool unauthHandled = await bridge.HandleInteractionPayloadAsync(unauthPayload, allowedUserId: "owner_777");
            Assert.False(unauthHandled);
            Assert.False(approvalTask.IsCompleted);

            // 2. Authorized owner taps Approve -> resolves true and updates message!
            var ownerPayload = JsonNode.Parse($$"""
            {
              "id": "int_2",
              "token": "tok_2",
              "member": { "user": { "id": "owner_777" } },
              "data": { "custom_id": "slime_approve:{{reqId}}" }
            }
            """)!;
            bool ownerHandled = await bridge.HandleInteractionPayloadAsync(ownerPayload, allowedUserId: "owner_777");
            Assert.True(ownerHandled);
            Assert.True(await approvalTask.WaitAsync(TimeSpan.FromSeconds(5)));

            // Verify callback was sent to remove buttons
            Assert.Contains(handler.SentRequests, r => r.Url.Contains("/interactions/int_2/tok_2/callback") && r.Body.Contains("\"type\":7"));
        }

        [Fact]
        public async Task RemoteApproval_DeclinesWhenOwnerClicksDecline_AndDefaultsFalseOnTimeout()
        {
            var handler = new FakeDiscordHttpHandler();
            using var http = new HttpClient(handler);
            using var bridge = new DiscordBridgeService(http);

            var declineTask = bridge.RequestRemoteApprovalAsync("chan_1", "Run shell", "dotnet test", timeoutSeconds: 10, tokenOverride: "bot_tok");
            string reqId = await handler.MessagePostedTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));

            var declinePayload = JsonNode.Parse($$"""
            {
              "id": "int_3",
              "token": "tok_3",
              "user": { "id": "owner_777" },
              "data": { "custom_id": "slime_decline:{{reqId}}" }
            }
            """)!;
            await bridge.HandleInteractionPayloadAsync(declinePayload, allowedUserId: "owner_777");
            Assert.False(await declineTask.WaitAsync(TimeSpan.FromSeconds(5)));

            // Timeout defaults to false
            var timeoutHandler = new FakeDiscordHttpHandler();
            using var timeoutHttp = new HttpClient(timeoutHandler);
            using var timeoutBridge = new DiscordBridgeService(timeoutHttp);
            bool timedOutResult = await timeoutBridge.RequestRemoteApprovalAsync("chan_1", "Timeout test", "details", timeoutSeconds: 1, tokenOverride: "bot_tok");
            Assert.False(timedOutResult);
        }
    }
}
