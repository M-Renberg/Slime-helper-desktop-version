using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace SlimeHelper
{
    public sealed record RagSearchHit(
        string SourceType,
        string SourceId,
        string Title,
        string Snippet,
        double Score,
        bool MatchedLexical,
        bool MatchedSemantic);

    public sealed record RagIndexStats(
        int TotalChunks,
        int MemoryChunks,
        int ObsidianChunks,
        string ActiveModel);

    /// <summary>
    /// Zero-dependency local Hybrid RAG index combining BM25 lexical ranking and SIMD-accelerated
    /// float32 dense vector cosine similarity merged via Reciprocal Rank Fusion (RRF),
    /// with incremental SHA-256 indexing of SlimeMemory and Obsidian vaults.
    /// </summary>
    public sealed class HybridRagIndexService : IDisposable
    {
        private const double RrfK = 60.0;
        private const double Bm25K1 = 1.5;
        private const double Bm25B = 0.75;
        private const int MaxChunkChars = 1200;

        private sealed class StoredChunk
        {
            public string SourceType { get; set; } = "";
            public string SourceId { get; set; } = "";
            public string Title { get; set; } = "";
            public string Content { get; set; } = "";
            public string Tags { get; set; } = "";
            public string ContentHash { get; set; } = "";
            public string EmbeddingModel { get; set; } = "";
            public float[] Embedding { get; set; } = [];
            public string UpdatedAt { get; set; } = "";
        }

        private readonly string _indexPath;
        private readonly object _storeLock = new();
        private readonly LocalHashedEmbeddingProvider _fallbackEmbedder = new();
        private Dictionary<string, StoredChunk>? _cache;

        public string DatabasePath => _indexPath;

        public HybridRagIndexService(string? indexPathOverride = null)
        {
            if (!string.IsNullOrWhiteSpace(indexPathOverride))
            {
                _indexPath = indexPathOverride;
            }
            else
            {
                string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                _indexPath = Path.Combine(localAppData, "SlimeHelper", "SlimeBrain", "slime_rag_index.json");
            }
        }

        public async Task<int> IndexMemoryNodesAsync(
            IReadOnlyList<MemoryNode> nodes,
            IEmbeddingProvider? embedder = null,
            CancellationToken ct = default)
        {
            var items = new List<(string SourceId, string Title, string Content, string Tags)>();
            if (nodes != null)
            {
                foreach (var n in nodes)
                {
                    if (string.IsNullOrWhiteSpace(n.Key) || string.IsNullOrWhiteSpace(n.Content)) continue;
                    string tags = string.Join(" ", (n.Tags ?? []).Select(t => t.TrimStart('#')));
                    if (!string.IsNullOrWhiteSpace(n.RelatedRepoOrTag))
                    {
                        tags = $"{tags} {n.RelatedRepoOrTag.TrimStart('#')}".Trim();
                    }
                    items.Add(($"memory:{n.Key}", $"{n.Key} ({n.Category})", n.Content, tags));
                }
            }

            return await SyncSourceChunksAsync("memory", items, embedder, ct);
        }

        public async Task<int> IndexObsidianVaultAsync(
            string? vaultPath,
            IEmbeddingProvider? embedder = null,
            int maxFiles = 500,
            CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(vaultPath) || !Directory.Exists(vaultPath))
            {
                return 0;
            }

            var items = new List<(string SourceId, string Title, string Content, string Tags)>();
            int count = 0;

            foreach (string file in ObsidianService.GetMarkdownFiles(vaultPath))
            {
                ct.ThrowIfCancellationRequested();
                if (++count > maxFiles) break;

                try
                {
                    var fi = new FileInfo(file);
                    if (fi.Length == 0 || fi.Length > 512_000) continue;

                    string relPath = Path.GetRelativePath(vaultPath, file).Replace('\\', '/');
                    string fileTitle = Path.GetFileNameWithoutExtension(file);
                    string rawText = File.ReadAllText(file);
                    var chunks = ChunkMarkdown(fileTitle, rawText);

                    for (int i = 0; i < chunks.Count; i++)
                    {
                        var (sectionTitle, chunkText) = chunks[i];
                        string sourceId = $"obsidian:{relPath}#{i}";
                        items.Add((sourceId, sectionTitle, chunkText, fileTitle));
                    }
                }
                catch { }
            }

            return await SyncSourceChunksAsync("obsidian", items, embedder, ct);
        }

        private async Task<int> SyncSourceChunksAsync(
            string sourceType,
            List<(string SourceId, string Title, string Content, string Tags)> items,
            IEmbeddingProvider? embedder,
            CancellationToken ct)
        {
            var activeEmbedder = embedder ?? _fallbackEmbedder;
            Dictionary<string, (string Hash, string Model)> existing;

            lock (_storeLock)
            {
                var store = LoadStoreLocked();
                existing = store.Values
                    .Where(c => string.Equals(c.SourceType, sourceType, StringComparison.OrdinalIgnoreCase))
                    .ToDictionary(c => c.SourceId, c => (c.ContentHash, c.EmbeddingModel), StringComparer.Ordinal);
            }

            var liveIds = new HashSet<string>(items.Select(i => i.SourceId), StringComparer.Ordinal);
            var toUpsert = new List<StoredChunk>();
            string nowIso = DateTime.UtcNow.ToString("O");

            foreach (var item in items)
            {
                ct.ThrowIfCancellationRequested();
                string hash = ComputeSha256($"{item.Title}\n{item.Content}\n{item.Tags}");

                if (existing.TryGetValue(item.SourceId, out var prev) &&
                    string.Equals(prev.Hash, hash, StringComparison.Ordinal) &&
                    string.Equals(prev.Model, activeEmbedder.ModelName, StringComparison.Ordinal))
                {
                    continue;
                }

                string embedInput = $"{item.Title}\n{item.Content}";
                float[]? vec = await activeEmbedder.EmbedAsync(embedInput, ct);
                string usedModel = activeEmbedder.ModelName;
                if (vec == null || vec.Length == 0)
                {
                    vec = await _fallbackEmbedder.EmbedAsync(embedInput, ct) ?? [];
                    usedModel = _fallbackEmbedder.ModelName;
                }

                toUpsert.Add(new StoredChunk
                {
                    SourceType = sourceType,
                    SourceId = item.SourceId,
                    Title = item.Title,
                    Content = item.Content,
                    Tags = item.Tags,
                    ContentHash = hash,
                    EmbeddingModel = usedModel,
                    Embedding = vec,
                    UpdatedAt = nowIso
                });
            }

            var staleIds = existing.Keys.Where(k => !liveIds.Contains(k)).ToList();
            if (toUpsert.Count == 0 && staleIds.Count == 0) return 0;

            lock (_storeLock)
            {
                var store = LoadStoreLocked();
                foreach (string staleId in staleIds) store.Remove(staleId);
                foreach (var u in toUpsert) store[u.SourceId] = u;
                SaveStoreLocked(store);
            }

            return toUpsert.Count;
        }

        public async Task<List<RagSearchHit>> SearchAsync(
            string query,
            IEmbeddingProvider? embedder = null,
            string? sourceTypeFilter = null,
            int limit = 5,
            CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(query) || limit <= 0) return [];

            List<StoredChunk> candidates;
            lock (_storeLock)
            {
                var store = LoadStoreLocked();
                candidates = string.IsNullOrWhiteSpace(sourceTypeFilter)
                    ? store.Values.ToList()
                    : store.Values.Where(c => string.Equals(c.SourceType, sourceTypeFilter, StringComparison.OrdinalIgnoreCase)).ToList();
            }

            // Short-circuit before any remote embedding HTTP call when the index is empty
            if (candidates.Count == 0) return [];

            var activeEmbedder = embedder ?? _fallbackEmbedder;
            float[]? queryVec = await activeEmbedder.EmbedAsync(query, ct);
            string queryModel = activeEmbedder.ModelName;
            if (queryVec == null || queryVec.Length == 0)
            {
                queryVec = await _fallbackEmbedder.EmbedAsync(query, ct);
                queryModel = _fallbackEmbedder.ModelName;
            }

            // 1. Lexical BM25 ranking
            var queryTokens = Tokenize(query);
            var lexicalRanks = ComputeBm25Ranks(candidates, queryTokens, Math.Max(limit * 4, 20));

            // 2. Semantic SIMD cosine similarity ranking
            var semanticScores = new List<(string SourceId, float Sim)>();
            float[]? fallbackQueryVec = null;

            foreach (var doc in candidates)
            {
                if (doc.Embedding == null || doc.Embedding.Length == 0) continue;

                float[]? activeQ = null;
                if (queryVec != null &&
                    string.Equals(doc.EmbeddingModel, queryModel, StringComparison.Ordinal) &&
                    doc.Embedding.Length == queryVec.Length)
                {
                    activeQ = queryVec;
                }
                else if (string.Equals(doc.EmbeddingModel, _fallbackEmbedder.ModelName, StringComparison.Ordinal))
                {
                    fallbackQueryVec ??= LocalHashedEmbeddingProvider.ComputeVector(query);
                    if (doc.Embedding.Length == fallbackQueryVec.Length) activeQ = fallbackQueryVec;
                }

                if (activeQ == null) continue;

                float sim = CosineSimilarity(activeQ, doc.Embedding);
                if (float.IsNaN(sim) || sim < 0.12f) continue;

                semanticScores.Add((doc.SourceId, sim));
            }

            var semanticRanks = semanticScores
                .OrderByDescending(x => x.Sim)
                .Take(Math.Max(limit * 4, 20))
                .Select((x, idx) => (x.SourceId, Rank: idx + 1))
                .ToDictionary(x => x.SourceId, x => x.Rank, StringComparer.Ordinal);

            // 3. Reciprocal Rank Fusion (RRF)
            var byId = candidates.ToDictionary(c => c.SourceId, StringComparer.Ordinal);
            var allIds = lexicalRanks.Keys.Union(semanticRanks.Keys, StringComparer.Ordinal);
            var fused = new List<RagSearchHit>();

            foreach (string id in allIds)
            {
                bool hasLex = lexicalRanks.TryGetValue(id, out int lexRank);
                bool hasSem = semanticRanks.TryGetValue(id, out int semRank);
                double score = (hasLex ? 1.0 / (RrfK + lexRank) : 0.0)
                             + (hasSem ? 1.0 / (RrfK + semRank) : 0.0);

                if (!byId.TryGetValue(id, out var doc)) continue;
                string snippet = doc.Content.Length > 360 ? doc.Content[..357].TrimEnd() + "..." : doc.Content;

                fused.Add(new RagSearchHit(
                    doc.SourceType,
                    doc.SourceId,
                    doc.Title,
                    snippet,
                    Math.Round(score, 6),
                    hasLex,
                    hasSem));
            }

            return fused
                .OrderByDescending(h => h.Score)
                .Take(limit)
                .ToList();
        }

        public RagIndexStats GetStats()
        {
            lock (_storeLock)
            {
                var store = LoadStoreLocked();
                int total = store.Count;
                int mem = store.Values.Count(c => string.Equals(c.SourceType, "memory", StringComparison.OrdinalIgnoreCase));
                int obs = store.Values.Count(c => string.Equals(c.SourceType, "obsidian", StringComparison.OrdinalIgnoreCase));
                string model = store.Values
                    .Select(c => c.EmbeddingModel)
                    .FirstOrDefault(m => !string.IsNullOrWhiteSpace(m)) ?? "";
                return new RagIndexStats(total, mem, obs, model);
            }
        }

        public static List<(string SectionTitle, string ChunkText)> ChunkMarkdown(string fileTitle, string markdown)
        {
            var results = new List<(string, string)>();
            if (string.IsNullOrWhiteSpace(markdown)) return results;

            string currentTitle = fileTitle;
            var currentBody = new StringBuilder();

            void Flush()
            {
                string body = currentBody.ToString().Trim();
                currentBody.Clear();
                if (string.IsNullOrWhiteSpace(body)) return;

                for (int offset = 0; offset < body.Length; offset += MaxChunkChars)
                {
                    int len = Math.Min(MaxChunkChars, body.Length - offset);
                    string part = body.Substring(offset, len).Trim();
                    if (!string.IsNullOrWhiteSpace(part))
                    {
                        results.Add((currentTitle, part));
                    }
                }
            }

            foreach (string rawLine in markdown.Split('\n'))
            {
                string line = rawLine.TrimEnd('\r');
                var heading = Regex.Match(line, @"^#{1,3}\s+(.+)$");
                if (heading.Success)
                {
                    Flush();
                    currentTitle = $"{fileTitle} — {heading.Groups[1].Value.Trim()}";
                }
                else
                {
                    currentBody.AppendLine(line);
                }
            }

            Flush();
            return results;
        }

        private static Dictionary<string, int> ComputeBm25Ranks(List<StoredChunk> docs, List<string> queryTokens, int maxHits)
        {
            var ranks = new Dictionary<string, int>(StringComparer.Ordinal);
            if (queryTokens.Count == 0 || docs.Count == 0) return ranks;

            var docTokens = new List<Dictionary<string, int>>(docs.Count);
            var docLengths = new int[docs.Count];
            var df = new Dictionary<string, int>(StringComparer.Ordinal);
            long totalLen = 0;

            for (int i = 0; i < docs.Count; i++)
            {
                var tokens = Tokenize($"{docs[i].Title} {docs[i].Tags} {docs[i].Content}");
                docLengths[i] = tokens.Count;
                totalLen += tokens.Count;

                var tf = new Dictionary<string, int>(StringComparer.Ordinal);
                foreach (string t in tokens)
                {
                    tf[t] = tf.TryGetValue(t, out int c) ? c + 1 : 1;
                }
                docTokens.Add(tf);

                foreach (string uniqueTerm in tf.Keys)
                {
                    df[uniqueTerm] = df.TryGetValue(uniqueTerm, out int c) ? c + 1 : 1;
                }
            }

            double avgDl = Math.Max(1.0, (double)totalLen / docs.Count);
            int n = docs.Count;
            var scored = new List<(string SourceId, double Score)>();

            for (int i = 0; i < docs.Count; i++)
            {
                double score = 0;
                var tfMap = docTokens[i];
                int dl = docLengths[i];

                foreach (string qTerm in queryTokens)
                {
                    if (!tfMap.TryGetValue(qTerm, out int tf)) continue;
                    int docFreq = df.TryGetValue(qTerm, out int d) ? d : 0;
                    double idf = Math.Log(1.0 + (n - docFreq + 0.5) / (docFreq + 0.5));
                    double denom = tf + Bm25K1 * (1.0 - Bm25B + Bm25B * (dl / avgDl));
                    score += idf * ((tf * (Bm25K1 + 1.0)) / Math.Max(0.0001, denom));
                }

                if (score > 0)
                {
                    scored.Add((docs[i].SourceId, score));
                }
            }

            int rank = 1;
            foreach (var hit in scored.OrderByDescending(s => s.Score).Take(maxHits))
            {
                ranks[hit.SourceId] = rank++;
            }

            return ranks;
        }

        private static List<string> Tokenize(string text) =>
            Regex.Matches((text ?? "").ToLowerInvariant(), @"[a-z0-9åäö]{2,}")
                .Select(m => m.Value)
                .ToList();

        private Dictionary<string, StoredChunk> LoadStoreLocked()
        {
            if (_cache != null) return _cache;
            var map = new Dictionary<string, StoredChunk>(StringComparer.Ordinal);

            try
            {
                if (File.Exists(_indexPath))
                {
                    var list = JsonSerializer.Deserialize<List<StoredChunk>>(File.ReadAllText(_indexPath));
                    if (list != null)
                    {
                        foreach (var item in list)
                        {
                            if (!string.IsNullOrWhiteSpace(item.SourceId))
                            {
                                map[item.SourceId] = item;
                            }
                        }
                    }
                }
            }
            catch { }

            _cache = map;
            return _cache;
        }

        private void SaveStoreLocked(Dictionary<string, StoredChunk> store)
        {
            try
            {
                string? dir = Path.GetDirectoryName(_indexPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

                string tmp = _indexPath + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(store.Values.ToList()), Encoding.UTF8);
                File.Move(tmp, _indexPath, overwrite: true);
            }
            catch { }
        }

        private static string ComputeSha256(string text)
        {
            byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(text));
            return Convert.ToHexString(hash);
        }

        /// <summary>
        /// SIMD-accelerated cosine similarity using built-in System.Numerics.Vector&lt;float&gt;.
        /// </summary>
        public static float CosineSimilarity(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
        {
            int len = Math.Min(a.Length, b.Length);
            if (len == 0) return 0f;

            int i = 0;
            int simdWidth = Vector<float>.Count;
            var dotVec = Vector<float>.Zero;
            var normAVec = Vector<float>.Zero;
            var normBVec = Vector<float>.Zero;

            for (; i <= len - simdWidth; i += simdWidth)
            {
                var va = new Vector<float>(a.Slice(i, simdWidth));
                var vb = new Vector<float>(b.Slice(i, simdWidth));
                dotVec += va * vb;
                normAVec += va * va;
                normBVec += vb * vb;
            }

            double dot = Vector.Sum(dotVec);
            double normA = Vector.Sum(normAVec);
            double normB = Vector.Sum(normBVec);

            for (; i < len; i++)
            {
                dot += a[i] * (double)b[i];
                normA += a[i] * (double)a[i];
                normB += b[i] * (double)b[i];
            }

            double denom = Math.Sqrt(normA) * Math.Sqrt(normB);
            return denom > 0 ? (float)(dot / denom) : 0f;
        }

        public void Dispose()
        {
            // No unmanaged handles to release
        }
    }
}
