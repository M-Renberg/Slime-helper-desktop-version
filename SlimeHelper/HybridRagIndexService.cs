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
    /// Zero-dependency local Hybrid RAG index backed by Windows' built-in SQLite (winsqlite3.dll):
    /// combines SQLite FTS5 BM25 lexical search and SIMD-accelerated float32 BLOB vector cosine
    /// similarity merged via Reciprocal Rank Fusion (RRF), with incremental SHA-256 indexing
    /// of SlimeMemory and Obsidian vaults.
    /// </summary>
    public sealed class HybridRagIndexService : IDisposable
    {
        private const double RrfK = 60.0;
        private const int MaxChunkChars = 1200;

        private sealed class LegacyStoredChunk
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

        private readonly SlimeDatabase _db;
        private readonly bool _ownsDb;
        private readonly LocalHashedEmbeddingProvider _fallbackEmbedder = new();

        public string DatabasePath => _db.DatabasePath;

        public HybridRagIndexService(SlimeDatabase sharedDb)
        {
            _db = sharedDb ?? throw new ArgumentNullException(nameof(sharedDb));
            _ownsDb = false;
            EnsureSchema();
            MigrateLegacyJsonIfPresent();
        }

        public HybridRagIndexService(string? indexPathOverride = null)
        {
            _db = new SlimeDatabase(indexPathOverride);
            _ownsDb = true;
            EnsureSchema();
            if (string.IsNullOrWhiteSpace(indexPathOverride))
            {
                MigrateLegacyJsonIfPresent();
            }
        }

        private void EnsureSchema()
        {
            _db.ExecuteScript(@"
                CREATE TABLE IF NOT EXISTS rag_chunks (
                    source_id TEXT PRIMARY KEY,
                    source_type TEXT NOT NULL,
                    title TEXT NOT NULL,
                    content TEXT NOT NULL,
                    tags TEXT NOT NULL,
                    content_hash TEXT NOT NULL,
                    embedding_model TEXT NOT NULL,
                    embedding BLOB NOT NULL,
                    updated_at TEXT NOT NULL
                );
                CREATE INDEX IF NOT EXISTS idx_rag_chunks_source_type ON rag_chunks(source_type);
            ");

            if (_db.SupportsFts5)
            {
                _db.ExecuteScript(@"
                    CREATE VIRTUAL TABLE IF NOT EXISTS rag_chunks_fts USING fts5(
                        source_id UNINDEXED,
                        source_type UNINDEXED,
                        title,
                        tags,
                        content,
                        tokenize='unicode61'
                    );
                ");
            }
        }

        private void MigrateLegacyJsonIfPresent()
        {
            try
            {
                string? dir = Path.GetDirectoryName(_db.DatabasePath);
                if (string.IsNullOrEmpty(dir)) return;

                string legacyPath = Path.Combine(dir, "slime_rag_index.json");
                if (!File.Exists(legacyPath)) return;

                long existingCount = _db.ExecuteScalarInt64("SELECT COUNT(*) FROM rag_chunks;");
                if (existingCount == 0)
                {
                    var items = JsonSerializer.Deserialize<List<LegacyStoredChunk>>(File.ReadAllText(legacyPath));
                    if (items != null && items.Count > 0)
                    {
                        _db.RunInTransaction(db =>
                        {
                            foreach (var u in items)
                            {
                                if (string.IsNullOrWhiteSpace(u.SourceId)) continue;
                                UpsertChunkInTransaction(
                                    db, u.SourceId, u.SourceType, u.Title, u.Content,
                                    u.Tags, u.ContentHash, u.EmbeddingModel, u.Embedding, u.UpdatedAt);
                            }
                        });
                    }
                }

                // Remove obsolete JSON index after successful migration
                File.Delete(legacyPath);
            }
            catch { }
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

            var existingRows = _db.Query(
                "SELECT source_id, content_hash, embedding_model FROM rag_chunks WHERE source_type = ?;",
                r => (Id: r.GetString(0), Hash: r.GetString(1), Model: r.GetString(2)),
                sourceType);

            var existing = existingRows.ToDictionary(x => x.Id, x => (x.Hash, x.Model), StringComparer.Ordinal);
            var liveIds = new HashSet<string>(items.Select(i => i.SourceId), StringComparer.Ordinal);
            var toUpsert = new List<(string SourceId, string Title, string Content, string Tags, string Hash, string Model, float[] Vec)>();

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

                toUpsert.Add((item.SourceId, item.Title, item.Content, item.Tags, hash, usedModel, vec));
            }

            var staleIds = existing.Keys.Where(k => !liveIds.Contains(k)).ToList();
            if (toUpsert.Count == 0 && staleIds.Count == 0) return 0;

            string nowIso = DateTime.UtcNow.ToString("O");
            _db.RunInTransaction(db =>
            {
                foreach (string staleId in staleIds)
                {
                    db.ExecuteNonQuery("DELETE FROM rag_chunks WHERE source_id = ?;", staleId);
                    if (db.SupportsFts5)
                    {
                        db.ExecuteNonQuery("DELETE FROM rag_chunks_fts WHERE source_id = ?;", staleId);
                    }
                }

                foreach (var u in toUpsert)
                {
                    UpsertChunkInTransaction(
                        db, u.SourceId, sourceType, u.Title, u.Content,
                        u.Tags, u.Hash, u.Model, u.Vec, nowIso);
                }
            });

            return toUpsert.Count;
        }

        private static void UpsertChunkInTransaction(
            SlimeDatabase db,
            string sourceId,
            string sourceType,
            string title,
            string content,
            string tags,
            string contentHash,
            string embeddingModel,
            float[] embedding,
            string updatedAt)
        {
            db.ExecuteNonQuery(
                @"INSERT OR REPLACE INTO rag_chunks
                  (source_id, source_type, title, content, tags, content_hash, embedding_model, embedding, updated_at)
                  VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?);",
                sourceId,
                sourceType,
                title,
                content,
                tags,
                contentHash,
                embeddingModel,
                SlimeDatabase.FloatsToBlob(embedding),
                updatedAt);

            if (db.SupportsFts5)
            {
                db.ExecuteNonQuery("DELETE FROM rag_chunks_fts WHERE source_id = ?;", sourceId);
                db.ExecuteNonQuery(
                    "INSERT INTO rag_chunks_fts (source_id, source_type, title, tags, content) VALUES (?, ?, ?, ?, ?);",
                    sourceId,
                    sourceType,
                    title,
                    tags,
                    content);
            }
        }

        public async Task<List<RagSearchHit>> SearchAsync(
            string query,
            IEmbeddingProvider? embedder = null,
            string? sourceTypeFilter = null,
            int limit = 5,
            CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(query) || limit <= 0) return [];

            // Short-circuit before any remote embedding HTTP call when the index is empty
            long totalCount = string.IsNullOrWhiteSpace(sourceTypeFilter)
                ? _db.ExecuteScalarInt64("SELECT COUNT(*) FROM rag_chunks;")
                : _db.ExecuteScalarInt64("SELECT COUNT(*) FROM rag_chunks WHERE source_type = ?;", sourceTypeFilter);
            if (totalCount == 0) return [];

            int candidatePool = Math.Max(limit * 4, 20);

            // 1. Lexical BM25 ranking via SQLite FTS5
            var lexicalRanks = QueryFts5Ranks(query, sourceTypeFilter, candidatePool);

            // 2. Semantic SIMD cosine similarity ranking over binary BLOB vectors
            var activeEmbedder = embedder ?? _fallbackEmbedder;
            float[]? queryVec = await activeEmbedder.EmbedAsync(query, ct);
            string queryModel = activeEmbedder.ModelName;
            if (queryVec == null || queryVec.Length == 0)
            {
                queryVec = await _fallbackEmbedder.EmbedAsync(query, ct);
                queryModel = _fallbackEmbedder.ModelName;
            }

            var vectorRows = string.IsNullOrWhiteSpace(sourceTypeFilter)
                ? _db.Query(
                    "SELECT source_id, embedding_model, embedding FROM rag_chunks;",
                    r => (SourceId: r.GetString(0), Model: r.GetString(1), Blob: r.GetBlob(2)))
                : _db.Query(
                    "SELECT source_id, embedding_model, embedding FROM rag_chunks WHERE source_type = ?;",
                    r => (SourceId: r.GetString(0), Model: r.GetString(1), Blob: r.GetBlob(2)),
                    sourceTypeFilter);

            var semanticScores = new List<(string SourceId, float Sim)>();
            float[]? fallbackQueryVec = null;

            foreach (var row in vectorRows)
            {
                if (row.Blob.Length < sizeof(float)) continue;
                float[] docVec = SlimeDatabase.BlobToFloats(row.Blob);

                float[]? activeQ = null;
                if (queryVec != null &&
                    string.Equals(row.Model, queryModel, StringComparison.Ordinal) &&
                    docVec.Length == queryVec.Length)
                {
                    activeQ = queryVec;
                }
                else if (string.Equals(row.Model, _fallbackEmbedder.ModelName, StringComparison.Ordinal))
                {
                    fallbackQueryVec ??= LocalHashedEmbeddingProvider.ComputeVector(query);
                    if (docVec.Length == fallbackQueryVec.Length) activeQ = fallbackQueryVec;
                }

                if (activeQ == null) continue;

                float sim = CosineSimilarity(activeQ, docVec);
                if (float.IsNaN(sim) || sim < 0.12f) continue;

                semanticScores.Add((row.SourceId, sim));
            }

            var semanticRanks = semanticScores
                .OrderByDescending(x => x.Sim)
                .Take(candidatePool)
                .Select((x, idx) => (x.SourceId, Rank: idx + 1))
                .ToDictionary(x => x.SourceId, x => x.Rank, StringComparer.Ordinal);

            // 3. Reciprocal Rank Fusion (RRF)
            var allIds = lexicalRanks.Keys.Union(semanticRanks.Keys, StringComparer.Ordinal).ToList();
            if (allIds.Count == 0) return [];

            var topScoredIds = allIds
                .Select(id =>
                {
                    bool hasLex = lexicalRanks.TryGetValue(id, out int lexRank);
                    bool hasSem = semanticRanks.TryGetValue(id, out int semRank);
                    double score = (hasLex ? 1.0 / (RrfK + lexRank) : 0.0)
                                 + (hasSem ? 1.0 / (RrfK + semRank) : 0.0);
                    return (Id: id, Score: score, HasLex: hasLex, HasSem: hasSem);
                })
                .OrderByDescending(x => x.Score)
                .Take(limit)
                .ToList();

            var fused = new List<RagSearchHit>(topScoredIds.Count);
            foreach (var item in topScoredIds)
            {
                var rows = _db.Query(
                    "SELECT source_type, title, content FROM rag_chunks WHERE source_id = ? LIMIT 1;",
                    r => (SourceType: r.GetString(0), Title: r.GetString(1), Content: r.GetString(2)),
                    item.Id);

                if (rows.Count == 0) continue;
                var doc = rows[0];
                string snippet = doc.Content.Length > 360 ? doc.Content[..357].TrimEnd() + "..." : doc.Content;

                fused.Add(new RagSearchHit(
                    doc.SourceType,
                    item.Id,
                    doc.Title,
                    snippet,
                    Math.Round(item.Score, 6),
                    item.HasLex,
                    item.HasSem));
            }

            return fused;
        }

        private Dictionary<string, int> QueryFts5Ranks(string query, string? sourceTypeFilter, int maxHits)
        {
            var ranks = new Dictionary<string, int>(StringComparer.Ordinal);
            if (!_db.SupportsFts5) return ranks;

            string ftsQuery = SlimeDatabase.BuildSafeFts5Query(query);
            if (string.IsNullOrWhiteSpace(ftsQuery)) return ranks;

            try
            {
                List<string> ids = string.IsNullOrWhiteSpace(sourceTypeFilter)
                    ? _db.Query(
                        "SELECT source_id FROM rag_chunks_fts WHERE rag_chunks_fts MATCH ? ORDER BY bm25(rag_chunks_fts) LIMIT ?;",
                        r => r.GetString(0),
                        ftsQuery,
                        maxHits)
                    : _db.Query(
                        "SELECT source_id FROM rag_chunks_fts WHERE rag_chunks_fts MATCH ? AND source_type = ? ORDER BY bm25(rag_chunks_fts) LIMIT ?;",
                        r => r.GetString(0),
                        ftsQuery,
                        sourceTypeFilter,
                        maxHits);

                for (int i = 0; i < ids.Count; i++)
                {
                    ranks[ids[i]] = i + 1;
                }
            }
            catch { }

            return ranks;
        }

        public RagIndexStats GetStats()
        {
            int total = (int)_db.ExecuteScalarInt64("SELECT COUNT(*) FROM rag_chunks;");
            int mem = (int)_db.ExecuteScalarInt64("SELECT COUNT(*) FROM rag_chunks WHERE source_type = 'memory';");
            int obs = (int)_db.ExecuteScalarInt64("SELECT COUNT(*) FROM rag_chunks WHERE source_type = 'obsidian';");
            string model = _db.ExecuteScalarString("SELECT embedding_model FROM rag_chunks WHERE embedding_model != '' LIMIT 1;") ?? "";
            return new RagIndexStats(total, mem, obs, model);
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
            if (_ownsDb)
            {
                _db.Dispose();
            }
        }
    }
}
