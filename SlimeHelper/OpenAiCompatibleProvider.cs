using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace SlimeHelper
{
    /// <summary>
    /// Universal OpenAI-compatible chat completions provider supporting OpenAI, OpenRouter,
    /// DeepSeek, Groq, and local Ollama / LM Studio endpoints with SSE streaming and native tool calling.
    /// </summary>
    public sealed class OpenAiCompatibleProvider : IAiProvider
    {
        public string BaseUrl { get; }
        public string Model { get; }

        public bool IsLocalEndpoint
        {
            get
            {
                if (Uri.TryCreate(BaseUrl, UriKind.Absolute, out var uri))
                {
                    return uri.IsLoopback ||
                           string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase) ||
                           uri.Host == "127.0.0.1";
                }
                return false;
            }
        }

        public OpenAiCompatibleProvider(string? baseUrl = null, string? model = null)
        {
            BaseUrl = string.IsNullOrWhiteSpace(baseUrl)
                ? "https://api.openai.com/v1"
                : baseUrl.Trim().TrimEnd('/');
            Model = string.IsNullOrWhiteSpace(model) ? "gpt-4o-mini" : model.Trim();
        }

        private string ResolveCompletionsUrl()
        {
            if (BaseUrl.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase))
                return BaseUrl;
            return BaseUrl + "/chat/completions";
        }

        public async Task<string> GetResponseAsync(string prompt, string apiKey)
        {
            var resp = await GetAgentResponseAsync(
                AiService.DefaultPersona,
                [AiConversationTurn.User(prompt)],
                tools: null,
                apiKey: apiKey);

            return resp.Text;
        }

        public async Task<AiAgentResponse> GetAgentResponseAsync(
            string systemInstruction,
            IReadOnlyList<AiConversationTurn> turns,
            IReadOnlyList<AiToolDefinition>? tools,
            string apiKey,
            Action<string>? onTextDelta = null,
            CancellationToken cancellationToken = default)
        {
            var messages = new JsonArray();
            if (!string.IsNullOrWhiteSpace(systemInstruction))
            {
                messages.Add(new JsonObject
                {
                    ["role"] = "system",
                    ["content"] = systemInstruction
                });
            }

            foreach (var turn in turns)
            {
                if (turn.Role == "tool" && turn.ToolResults.Count > 0)
                {
                    foreach (var tr in turn.ToolResults)
                    {
                        messages.Add(new JsonObject
                        {
                            ["role"] = "tool",
                            ["tool_call_id"] = string.IsNullOrWhiteSpace(tr.CallId) ? "call_0" : tr.CallId,
                            ["content"] = tr.Result ?? ""
                        });
                    }
                }
                else if (turn.Role == "assistant")
                {
                    var msgObj = new JsonObject
                    {
                        ["role"] = "assistant",
                        ["content"] = string.IsNullOrEmpty(turn.Text) ? null : turn.Text
                    };

                    if (turn.ToolCalls.Count > 0)
                    {
                        var tcArr = new JsonArray();
                        foreach (var tc in turn.ToolCalls)
                        {
                            tcArr.Add(new JsonObject
                            {
                                ["id"] = string.IsNullOrWhiteSpace(tc.Id) ? Guid.NewGuid().ToString("N")[..8] : tc.Id,
                                ["type"] = "function",
                                ["function"] = new JsonObject
                                {
                                    ["name"] = tc.Name,
                                    ["arguments"] = JsonSerializer.Serialize(tc.Arguments)
                                }
                            });
                        }
                        msgObj["tool_calls"] = tcArr;
                    }

                    messages.Add(msgObj);
                }
                else
                {
                    var validImages = turn.Images
                        .Where(i => !string.IsNullOrWhiteSpace(i.Base64Data) &&
                                    (string.IsNullOrWhiteSpace(i.MimeType) || i.MimeType.StartsWith("image/", StringComparison.OrdinalIgnoreCase)))
                        .ToList();

                    if (validImages.Count > 0)
                    {
                        var contentParts = new JsonArray();
                        if (!string.IsNullOrWhiteSpace(turn.Text))
                        {
                            contentParts.Add(new JsonObject
                            {
                                ["type"] = "text",
                                ["text"] = turn.Text
                            });
                        }
                        foreach (var img in validImages)
                        {
                            string mime = string.IsNullOrWhiteSpace(img.MimeType) ? "image/png" : img.MimeType;
                            contentParts.Add(new JsonObject
                            {
                                ["type"] = "image_url",
                                ["image_url"] = new JsonObject
                                {
                                    ["url"] = $"data:{mime};base64,{img.Base64Data}"
                                }
                            });
                        }
                        messages.Add(new JsonObject
                        {
                            ["role"] = "user",
                            ["content"] = contentParts
                        });
                    }
                    else
                    {
                        messages.Add(new JsonObject
                        {
                            ["role"] = "user",
                            ["content"] = turn.Text ?? ""
                        });
                    }
                }
            }

            var body = new JsonObject
            {
                ["model"] = Model,
                ["messages"] = messages,
                ["stream"] = onTextDelta != null
            };

            if (tools != null && tools.Count > 0)
            {
                var toolArr = new JsonArray();
                foreach (var t in tools)
                {
                    var propsObj = new JsonObject();
                    foreach (var kv in t.Properties)
                    {
                        var pObj = new JsonObject
                        {
                            ["type"] = string.IsNullOrWhiteSpace(kv.Value.Type) ? "string" : kv.Value.Type,
                            ["description"] = kv.Value.Description ?? ""
                        };
                        if (kv.Value.EnumValues is { Length: > 0 })
                        {
                            var enumArr = new JsonArray();
                            foreach (var ev in kv.Value.EnumValues) enumArr.Add(ev);
                            pObj["enum"] = enumArr;
                        }
                        propsObj[kv.Key] = pObj;
                    }

                    var reqArr = new JsonArray();
                    foreach (var r in t.Required) reqArr.Add(r);

                    toolArr.Add(new JsonObject
                    {
                        ["type"] = "function",
                        ["function"] = new JsonObject
                        {
                            ["name"] = t.Name,
                            ["description"] = t.Description ?? "",
                            ["parameters"] = new JsonObject
                            {
                                ["type"] = "object",
                                ["properties"] = propsObj,
                                ["required"] = reqArr
                            }
                        }
                    });
                }
                body["tools"] = toolArr;
            }

            using var request = new HttpRequestMessage(HttpMethod.Post, ResolveCompletionsUrl());
            if (!string.IsNullOrWhiteSpace(apiKey) &&
                apiKey != "Enter your key here!" &&
                apiKey != "Enter your Key here!")
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey.Trim());
            }
            request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");

            try
            {
                using var response = await AiMemoryStorage.SharedHttpClient.SendAsync(
                    request,
                    onTextDelta != null ? HttpCompletionOption.ResponseHeadersRead : HttpCompletionOption.ResponseContentRead,
                    cancellationToken);

                if (!response.IsSuccessStatusCode)
                {
                    string err = await response.Content.ReadAsStringAsync(cancellationToken);
                    if (err.Length > 400) err = err[..400] + "...";
                    return new AiAgentResponse($"OpenAI-compatible API error ({(int)response.StatusCode}): {err}", [], IsError: true);
                }

                string mediaType = response.Content.Headers.ContentType?.MediaType ?? "";
                if (onTextDelta != null && mediaType.Contains("text/event-stream", StringComparison.OrdinalIgnoreCase))
                {
                    return await ParseSseStreamAsync(response, onTextDelta, cancellationToken);
                }

                string json = await response.Content.ReadAsStringAsync(cancellationToken);
                return ParseNonStreamingResponse(json, onTextDelta);
            }
            catch (Exception ex)
            {
                return new AiAgentResponse($"Connection error to {BaseUrl}: {ex.Message}", [], IsError: true);
            }
        }

        private static async Task<AiAgentResponse> ParseSseStreamAsync(
            HttpResponseMessage response,
            Action<string> onTextDelta,
            CancellationToken ct)
        {
            var textBuilder = new StringBuilder();
            var partialCalls = new Dictionary<int, (string Id, string Name, StringBuilder Args)>();

            using var stream = await response.Content.ReadAsStreamAsync(ct);
            using var reader = new StreamReader(stream, Encoding.UTF8);

            while (!ct.IsCancellationRequested)
            {
                string? line = await reader.ReadLineAsync(ct);
                if (line == null) break;
                if (!line.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) continue;

                string data = line[5..].Trim();
                if (data == "[DONE]") break;
                if (string.IsNullOrWhiteSpace(data)) continue;

                JsonNode? chunk;
                try { chunk = JsonNode.Parse(data); }
                catch { continue; }

                var delta = chunk?["choices"]?[0]?["delta"];
                if (delta == null) continue;

                string? contentDelta = delta["content"]?.GetValue<string>();
                if (!string.IsNullOrEmpty(contentDelta))
                {
                    textBuilder.Append(contentDelta);
                    onTextDelta(contentDelta);
                }

                if (delta["tool_calls"] is JsonArray tcArr)
                {
                    foreach (var tcNode in tcArr)
                    {
                        int idx = tcNode?["index"]?.GetValue<int>() ?? 0;
                        if (!partialCalls.TryGetValue(idx, out var entry))
                        {
                            entry = (Guid.NewGuid().ToString("N")[..8], "", new StringBuilder());
                        }

                        string? id = tcNode?["id"]?.GetValue<string>();
                        if (!string.IsNullOrWhiteSpace(id)) entry.Id = id;

                        string? fnName = tcNode?["function"]?["name"]?.GetValue<string>();
                        if (!string.IsNullOrWhiteSpace(fnName)) entry.Name += fnName;

                        string? fnArgs = tcNode?["function"]?["arguments"]?.GetValue<string>();
                        if (!string.IsNullOrEmpty(fnArgs)) entry.Args.Append(fnArgs);

                        partialCalls[idx] = entry;
                    }
                }
            }

            var finalizedCalls = new List<AiToolCall>();
            foreach (var kv in partialCalls.OrderBy(k => k.Key))
            {
                if (string.IsNullOrWhiteSpace(kv.Value.Name)) continue;
                finalizedCalls.Add(new AiToolCall(
                    kv.Value.Id,
                    kv.Value.Name,
                    ParseArgumentsJson(kv.Value.Args.ToString())));
            }

            return new AiAgentResponse(textBuilder.ToString(), finalizedCalls);
        }

        private static AiAgentResponse ParseNonStreamingResponse(string json, Action<string>? onTextDelta)
        {
            var root = JsonNode.Parse(json);
            var msg = root?["choices"]?[0]?["message"];
            if (msg == null)
            {
                return new AiAgentResponse("Empty response from OpenAI-compatible endpoint.", [], IsError: true);
            }

            string text = msg["content"]?.GetValue<string>() ?? "";
            if (!string.IsNullOrEmpty(text)) onTextDelta?.Invoke(text);

            var calls = new List<AiToolCall>();
            if (msg["tool_calls"] is JsonArray tcArr)
            {
                foreach (var tcNode in tcArr)
                {
                    string id = tcNode?["id"]?.GetValue<string>() ?? Guid.NewGuid().ToString("N")[..8];
                    string name = tcNode?["function"]?["name"]?.GetValue<string>() ?? "";
                    string argsStr = tcNode?["function"]?["arguments"]?.GetValue<string>() ?? "{}";
                    if (!string.IsNullOrWhiteSpace(name))
                    {
                        calls.Add(new AiToolCall(id, name, ParseArgumentsJson(argsStr)));
                    }
                }
            }

            return new AiAgentResponse(text, calls);
        }

        private static Dictionary<string, string> ParseArgumentsJson(string rawJson)
        {
            var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(rawJson)) return dict;
            try
            {
                using var doc = JsonDocument.Parse(rawJson);
                if (doc.RootElement.ValueKind != JsonValueKind.Object) return dict;
                foreach (var prop in doc.RootElement.EnumerateObject())
                {
                    dict[prop.Name] = prop.Value.ValueKind == JsonValueKind.String
                        ? (prop.Value.GetString() ?? "")
                        : prop.Value.ToString();
                }
            }
            catch { }
            return dict;
        }
    }
}
