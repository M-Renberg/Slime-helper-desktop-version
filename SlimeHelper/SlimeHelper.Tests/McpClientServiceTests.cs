using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace SlimeHelper.Tests
{
    public class McpClientServiceTests
    {
        private sealed class FakeMcpHttpHandler : HttpMessageHandler
        {
            public List<(string Method, string? SessionId, string? AuthHeader)> ObservedRequests { get; } = [];
            private readonly bool _useSseForTools;
            private bool _expireNextToolCall;
            private int _sessionCounter;

            public FakeMcpHttpHandler(bool useSseForTools = false, bool expireFirstToolCall = false)
            {
                _useSseForTools = useSseForTools;
                _expireNextToolCall = expireFirstToolCall;
            }

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                string body = request.Content != null ? await request.Content.ReadAsStringAsync(cancellationToken) : "";
                var json = JsonNode.Parse(body);
                string method = json?["method"]?.GetValue<string>() ?? "";
                int id = json?["id"]?.GetValue<int?>() ?? 0;

                string? sessionId = request.Headers.TryGetValues("Mcp-Session-Id", out var sVals) ? sVals.FirstOrDefault() : null;
                string? auth = request.Headers.TryGetValues("Authorization", out var aVals) ? aVals.FirstOrDefault() : null;
                ObservedRequests.Add((method, sessionId, auth));

                if (method == "notifications/initialized")
                {
                    return new HttpResponseMessage(HttpStatusCode.Accepted);
                }

                if (method == "tools/call" && _expireNextToolCall)
                {
                    _expireNextToolCall = false;
                    return new HttpResponseMessage(HttpStatusCode.NotFound)
                    {
                        Content = new StringContent("Session expired", Encoding.UTF8, "text/plain")
                    };
                }

                string responseJson = method switch
                {
                    "initialize" => $$"""
                    {
                      "jsonrpc": "2.0",
                      "id": {{id}},
                      "result": {
                        "protocolVersion": "2025-03-26",
                        "capabilities": { "tools": {}, "resources": {}, "prompts": {} },
                        "serverInfo": { "name": "mock-http-mcp", "version": "1.0" }
                      }
                    }
                    """,
                    "tools/list" => $$"""
                    {
                      "jsonrpc": "2.0",
                      "id": {{id}},
                      "result": {
                        "tools": [
                          {
                            "name": "search_issues",
                            "description": "Search issues",
                            "inputSchema": {
                              "type": "object",
                              "properties": { "query": { "type": "string", "description": "Query string" } },
                              "required": ["query"]
                            }
                          }
                        ]
                      }
                    }
                    """,
                    "resources/list" => $$"""
                    {
                      "jsonrpc": "2.0",
                      "id": {{id}},
                      "result": {
                        "resources": [
                          { "uri": "docs://guide", "name": "Guide", "description": "Main guide", "mimeType": "text/markdown" }
                        ]
                      }
                    }
                    """,
                    "resources/read" => $$"""
                    {
                      "jsonrpc": "2.0",
                      "id": {{id}},
                      "result": {
                        "contents": [
                          { "uri": "docs://guide", "mimeType": "text/markdown", "text": "# Hello from MCP Resource" }
                        ]
                      }
                    }
                    """,
                    "prompts/list" => $$"""
                    {
                      "jsonrpc": "2.0",
                      "id": {{id}},
                      "result": {
                        "prompts": [
                          {
                            "name": "triage",
                            "description": "Triage a bug",
                            "arguments": [{ "name": "issue_id" }]
                          }
                        ]
                      }
                    }
                    """,
                    "prompts/get" => $$"""
                    {
                      "jsonrpc": "2.0",
                      "id": {{id}},
                      "result": {
                        "messages": [
                          { "role": "user", "content": { "type": "text", "text": "Please triage issue #42." } }
                        ]
                      }
                    }
                    """,
                    "tools/call" => $$"""
                    {
                      "jsonrpc": "2.0",
                      "id": {{id}},
                      "result": {
                        "content": [{ "type": "text", "text": "Found 2 matching issues." }]
                      }
                    }
                    """,
                    _ => $$"""{ "jsonrpc": "2.0", "id": {{id}}, "error": { "code": -32601, "message": "Method not found" } }"""
                };

                var resp = new HttpResponseMessage(HttpStatusCode.OK);
                if (method == "initialize")
                {
                    _sessionCounter++;
                    resp.Headers.TryAddWithoutValidation("Mcp-Session-Id", _sessionCounter == 1 ? "sess-abc-123" : $"sess-reinit-{_sessionCounter}");
                }

                if (_useSseForTools && method == "tools/list")
                {
                    string sse = $"event: message\ndata: {{\"jsonrpc\":\"2.0\",\"method\":\"notifications/progress\"}}\n\nevent: message\ndata: {responseJson.Replace("\r", "").Replace("\n", "")}\n\n";
                    resp.Content = new StringContent(sse, Encoding.UTF8, "text/event-stream");
                }
                else
                {
                    resp.Content = new StringContent(responseJson, Encoding.UTF8, "application/json");
                }

                return resp;
            }
        }

        [Fact]
        public async Task StreamableHttp_DiscoversToolsResourcesPrompts_PropagatesSessionAndHeaders()
        {
            var handler = new FakeMcpHttpHandler(useSseForTools: true);
            using var httpClient = new HttpClient(handler);
            using var mcp = new McpClientService(httpClient);

            var servers = new List<McpServerConfig>
            {
                new()
                {
                    Name = "linear",
                    Transport = "http",
                    Url = "https://mock.mcp.local/mcp",
                    Headers = new Dictionary<string, string> { ["Authorization"] = "Bearer secret-tok" },
                    Enabled = true
                }
            };

            var tools = await mcp.GetToolsAsync(servers);
            Assert.Contains(tools, t => t.Name == "mcp__linear__search_issues");
            Assert.Contains(tools, t => t.Name == "mcp__linear__read_resource");

            string toolOutput = await mcp.CallToolAsync("mcp__linear__search_issues", new Dictionary<string, string> { ["query"] = "bug" });
            Assert.Equal("Found 2 matching issues.", toolOutput);

            string resourceOutput = await mcp.CallToolAsync("mcp__linear__read_resource", new Dictionary<string, string> { ["uri"] = "docs://guide" });
            Assert.Equal("# Hello from MCP Resource", resourceOutput);

            var resources = await mcp.ListResourcesAsync(servers);
            Assert.Single(resources);
            Assert.Equal("docs://guide", resources[0].Uri);

            var prompts = await mcp.ListPromptsAsync(servers);
            Assert.Single(prompts);
            Assert.Equal("triage", prompts[0].Name);

            string promptText = await mcp.GetPromptAsync(servers, "linear", "triage", new Dictionary<string, string> { ["issue_id"] = "42" });
            Assert.Equal("Please triage issue #42.", promptText);

            // Verify custom Authorization header was forwarded and Mcp-Session-Id was propagated after initialize
            Assert.All(handler.ObservedRequests, r => Assert.Equal("Bearer secret-tok", r.AuthHeader));
            Assert.Null(handler.ObservedRequests.First(r => r.Method == "initialize").SessionId);
            Assert.Equal("sess-abc-123", handler.ObservedRequests.First(r => r.Method == "tools/list").SessionId);
        }

        [Fact]
        public void ParseSseJsonRpcResponse_MatchesExpectedRequestId()
        {
            const string sse =
                "event: message\n" +
                "data: {\"jsonrpc\":\"2.0\",\"id\":1,\"result\":{\"ok\":false}}\n\n" +
                "event: message\n" +
                "data: {\"jsonrpc\":\"2.0\",\"id\":2,\"result\":{\"ok\":true}}\n\n";

            var node = McpClientService.ParseSseJsonRpcResponse(sse, expectedId: 2);

            Assert.NotNull(node);
            Assert.Equal(2, node!["id"]?.GetValue<int>());
            Assert.True(node["result"]?["ok"]?.GetValue<bool>());
        }

        [Fact]
        public async Task StreamableHttp_ReinitializesAndRetries_WhenSessionExpiresWith404()
        {
            var handler = new FakeMcpHttpHandler(useSseForTools: false, expireFirstToolCall: true);
            using var httpClient = new HttpClient(handler);
            using var mcp = new McpClientService(httpClient);

            var servers = new List<McpServerConfig>
            {
                new()
                {
                    Name = "linear",
                    Transport = "http",
                    Url = "https://mock.mcp.local/mcp",
                    Enabled = true
                }
            };

            await mcp.GetToolsAsync(servers);
            string output = await mcp.CallToolAsync("mcp__linear__search_issues", new Dictionary<string, string> { ["query"] = "retry" });

            Assert.Equal("Found 2 matching issues.", output);
            Assert.Equal(2, handler.ObservedRequests.Count(r => r.Method == "initialize"));
            Assert.Equal("sess-reinit-2", handler.ObservedRequests.Last(r => r.Method == "tools/call").SessionId);
        }

        [Theory]
        [InlineData("https://mcp.example.com/mcp", true)]
        [InlineData("http://localhost:8080/mcp", true)]
        [InlineData("file:///C:/secret.txt", false)]
        [InlineData("ftp://example.com/mcp", false)]
        [InlineData("not-a-url", false)]
        [InlineData("", false)]
        public void IsValidHttpUrl_ValidatesSchemeAndFormat(string url, bool expected)
        {
            Assert.Equal(expected, McpClientService.IsValidHttpUrl(url));
        }
    }
}
