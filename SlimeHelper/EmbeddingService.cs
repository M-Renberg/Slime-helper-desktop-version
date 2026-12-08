using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace SlimeHelper
{
    public interface IEmbeddingProvider
    {
        string ModelName { get; }
        Task<float[]?> EmbedAsync(string text, CancellationToken ct = default);
    }

    /// <summary>
    /// Zero-dependency, deterministic local dense vector embedder (256-dim L2-normalized)
    /// combining word tokens, light Swedish/English stems, and character trigrams.
    /// Always available offline as a fast fallback when no neural embedding API is configured.
    /// </summary>
    public sealed class LocalHashedEmbeddingProvider : IEmbeddingProvider
    {
        public const int VectorDimensions = 256;
        public string ModelName => "local-hashed-ngram-256";

        public Task<float[]?> EmbedAsync(string text, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(text)) return Task.FromResult<float[]?>(null);
            return Task.FromResult<float[]?>(ComputeVector(text));
        }

        public static float[] ComputeVector(string text)
        {
            var vec = new float[VectorDimensions];
            string lower = text.ToLowerInvariant();
            var tokens = Regex.Matches(lower, @"[a-z0-9åäö]{2,}")
                .Select(m => m.Value)
                .ToList();

            foreach (string token in tokens)
            {
                AddFeature(vec, "w:" + token, 2.0f);
                string stem = LightStem(token);
                if (stem != token) AddFeature(vec, "s:" + stem, 1.5f);

                if (token.Length >= 3)
                {
                    string padded = $"^{token}$";
                    for (int i = 0; i <= padded.Length - 3; i++)
                    {
                        AddFeature(vec, "g:" + padded.Substring(i, 3), 0.75f);
                    }
                }
            }

            // L2 normalize so cosine similarity is a pure dot product
            double normSq = 0;
            for (int i = 0; i < vec.Length; i++) normSq += vec[i] * (double)vec[i];
            if (normSq > 0)
            {
                float invNorm = (float)(1.0 / Math.Sqrt(normSq));
                for (int i = 0; i < vec.Length; i++) vec[i] *= invNorm;
            }

            return vec;
        }

        private static void AddFeature(float[] vec, string feature, float weight)
        {
            uint h = 2166136261u;
            foreach (char c in feature)
            {
                h ^= c;
                h *= 16777619u;
            }
            int idx = (int)(h % (uint)vec.Length);
            float sign = ((h >> 16) & 1) == 0 ? 1f : -1f;
            vec[idx] += sign * weight;
        }

        private static string LightStem(string token)
        {
            if (token.Length <= 4) return token;
            foreach (string suffix in new[] { "erna", "arna", "ande", "ende", "tion", "ing", "ers", "het", "en", "et", "er", "ar", "ed", "es", "s" })
            {
                if (token.Length - suffix.Length >= 3 && token.EndsWith(suffix, StringComparison.Ordinal))
                {
                    return token[..^suffix.Length];
                }
            }
            return token;
        }
    }

    public sealed class OllamaEmbeddingProvider : IEmbeddingProvider
    {
        private readonly string _baseUrl;
        private readonly string _model;
        private readonly HttpClient _http;

        public string ModelName => $"ollama:{_model}";

        public OllamaEmbeddingProvider(string baseUrl = "http://localhost:11434", string model = "nomic-embed-text", HttpClient? httpClient = null)
        {
            string trimmed = (baseUrl ?? "http://localhost:11434").Trim().TrimEnd('/');
            if (trimmed.EndsWith("/v1", StringComparison.OrdinalIgnoreCase))
            {
                trimmed = trimmed[..^3];
            }
            _baseUrl = trimmed;
            _model = string.IsNullOrWhiteSpace(model) ? "nomic-embed-text" : model.Trim();
            _http = httpClient ?? AiMemoryStorage.SharedHttpClient;
        }

        public async Task<float[]?> EmbedAsync(string text, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            try
            {
                var payload = new JsonObject
                {
                    ["model"] = _model,
                    ["input"] = text.Length > 6000 ? text[..6000] : text
                };
                using var req = new HttpRequestMessage(HttpMethod.Post, $"{_baseUrl}/api/embed")
                {
                    Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json")
                };
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeoutCts.CancelAfter(TimeSpan.FromSeconds(10));

                using var resp = await _http.SendAsync(req, timeoutCts.Token);
                if (!resp.IsSuccessStatusCode) return null;

                var root = JsonNode.Parse(await resp.Content.ReadAsStringAsync(timeoutCts.Token));
                if (root?["embeddings"] is JsonArray arr && arr.Count > 0 && arr[0] is JsonArray firstVec)
                {
                    return ParseFloatArray(firstVec);
                }
                if (root?["embedding"] is JsonArray legacyVec)
                {
                    return ParseFloatArray(legacyVec);
                }
            }
            catch { }
            return null;
        }

        internal static float[]? ParseFloatArray(JsonArray arr)
        {
            if (arr.Count == 0) return null;
            var vec = new float[arr.Count];
            for (int i = 0; i < arr.Count; i++)
            {
                vec[i] = arr[i]?.GetValue<float>() ?? 0f;
            }
            return vec;
        }
    }

    public sealed class GeminiEmbeddingProvider : IEmbeddingProvider
    {
        private readonly string _apiKey;
        private readonly string _model;
        private readonly HttpClient _http;

        public string ModelName => $"gemini:{_model}";

        public GeminiEmbeddingProvider(string apiKey, string model = "text-embedding-004", HttpClient? httpClient = null)
        {
            _apiKey = apiKey ?? "";
            _model = string.IsNullOrWhiteSpace(model) ? "text-embedding-004" : model.Trim();
            _http = httpClient ?? AiMemoryStorage.SharedHttpClient;
        }

        public async Task<float[]?> EmbedAsync(string text, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(text) || string.IsNullOrWhiteSpace(_apiKey)) return null;
            try
            {
                string url = $"https://generativelanguage.googleapis.com/v1beta/models/{_model}:embedContent?key={Uri.EscapeDataString(_apiKey)}";
                var payload = new JsonObject
                {
                    ["model"] = $"models/{_model}",
                    ["content"] = new JsonObject
                    {
                        ["parts"] = new JsonArray { new JsonObject { ["text"] = text.Length > 6000 ? text[..6000] : text } }
                    }
                };

                using var req = new HttpRequestMessage(HttpMethod.Post, url)
                {
                    Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json")
                };
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeoutCts.CancelAfter(TimeSpan.FromSeconds(12));

                using var resp = await _http.SendAsync(req, timeoutCts.Token);
                if (!resp.IsSuccessStatusCode) return null;

                var root = JsonNode.Parse(await resp.Content.ReadAsStringAsync(timeoutCts.Token));
                if (root?["embedding"]?["values"] is JsonArray vals)
                {
                    return OllamaEmbeddingProvider.ParseFloatArray(vals);
                }
            }
            catch { }
            return null;
        }
    }

    public sealed class OpenAiCompatibleEmbeddingProvider : IEmbeddingProvider
    {
        private readonly string _baseUrl;
        private readonly string _apiKey;
        private readonly string _model;
        private readonly HttpClient _http;

        public string ModelName => $"openai:{_model}";

        public OpenAiCompatibleEmbeddingProvider(string baseUrl, string apiKey, string model = "text-embedding-3-small", HttpClient? httpClient = null)
        {
            _baseUrl = (baseUrl ?? "https://api.openai.com/v1").Trim().TrimEnd('/');
            _apiKey = apiKey ?? "";
            _model = string.IsNullOrWhiteSpace(model) ? "text-embedding-3-small" : model.Trim();
            _http = httpClient ?? AiMemoryStorage.SharedHttpClient;
        }

        public async Task<float[]?> EmbedAsync(string text, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            try
            {
                var payload = new JsonObject
                {
                    ["model"] = _model,
                    ["input"] = text.Length > 6000 ? text[..6000] : text
                };

                using var req = new HttpRequestMessage(HttpMethod.Post, $"{_baseUrl}/embeddings")
                {
                    Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json")
                };
                if (!string.IsNullOrWhiteSpace(_apiKey))
                {
                    req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _apiKey);
                }

                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeoutCts.CancelAfter(TimeSpan.FromSeconds(12));

                using var resp = await _http.SendAsync(req, timeoutCts.Token);
                if (!resp.IsSuccessStatusCode) return null;

                var root = JsonNode.Parse(await resp.Content.ReadAsStringAsync(timeoutCts.Token));
                if (root?["data"] is JsonArray data && data.Count > 0 && data[0]?["embedding"] is JsonArray emb)
                {
                    return OllamaEmbeddingProvider.ParseFloatArray(emb);
                }
            }
            catch { }
            return null;
        }
    }

    /// <summary>
    /// Resolves the best available embedding provider from SlimeSettings,
    /// always falling back cleanly to the zero-dependency offline embedder.
    /// </summary>
    public static class EmbeddingProviderFactory
    {
        public static IEmbeddingProvider Resolve(SlimeSettings? settings, HttpClient? httpClient = null)
        {
            if (settings != null)
            {
                if (!string.IsNullOrWhiteSpace(settings.GeminiKey) && settings.GeminiKey != "Enter your Key here!")
                {
                    return new GeminiEmbeddingProvider(settings.GeminiKey, httpClient: httpClient);
                }

                if (!string.IsNullOrWhiteSpace(settings.OpenAiCompatibleApiKey) &&
                    !string.IsNullOrWhiteSpace(settings.OpenAiCompatibleBaseUrl) &&
                    settings.OpenAiCompatibleBaseUrl.Contains("openai.com", StringComparison.OrdinalIgnoreCase))
                {
                    return new OpenAiCompatibleEmbeddingProvider(
                        settings.OpenAiCompatibleBaseUrl,
                        settings.OpenAiCompatibleApiKey,
                        httpClient: httpClient);
                }

                if (string.Equals(settings.SelectedProvider, "Ollama", StringComparison.OrdinalIgnoreCase))
                {
                    return new OllamaEmbeddingProvider(settings.OpenAiCompatibleBaseUrl, httpClient: httpClient);
                }

                if (settings.HybridRoutingEnabled && string.Equals(settings.FastProvider, "Ollama", StringComparison.OrdinalIgnoreCase))
                {
                    return new OllamaEmbeddingProvider(settings.FastBaseUrl, httpClient: httpClient);
                }
            }

            return new LocalHashedEmbeddingProvider();
        }
    }
}
