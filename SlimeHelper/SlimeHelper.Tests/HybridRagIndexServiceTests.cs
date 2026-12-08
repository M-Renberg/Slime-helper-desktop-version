using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace SlimeHelper.Tests
{
    public class HybridRagIndexServiceTests
    {
        private sealed class FakeSemanticEmbedder : IEmbeddingProvider
        {
            public string ModelName => "fake-semantic-4d";

            public Task<float[]?> EmbedAsync(string text, CancellationToken ct = default)
            {
                string lower = (text ?? "").ToLowerInvariant();
                // Map semantically related concepts (with zero shared words!) to the same vector direction
                if (lower.Contains("oauth") || lower.Contains("authentication") || lower.Contains("login"))
                    return Task.FromResult<float[]?>([1f, 0f, 0f, 0f]);
                if (lower.Contains("coffee") || lower.Contains("espresso"))
                    return Task.FromResult<float[]?>([0f, 1f, 0f, 0f]);
                return Task.FromResult<float[]?>([0f, 0f, 1f, 0f]);
            }
        }

        [Fact]
        public async Task IndexMemoryNodes_IsIncremental_AndRemovesDeletedNodes()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "SlimeRagTests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            string dbPath = Path.Combine(tempDir, "test_rag.db");

            try
            {
                using var rag = new HybridRagIndexService(dbPath);
                var nodes = new List<MemoryNode>
                {
                    new() { Key = "dpapi", Category = MemoryCategory.Architecture, Content = "Secrets are encrypted using Windows DPAPI.", Tags = ["security"] },
                    new() { Key = "mcp", Category = MemoryCategory.Architecture, Content = "MCP 2.0 supports Streamable HTTP and stdio Env.", Tags = ["mcp"] }
                };

                int firstRun = await rag.IndexMemoryNodesAsync(nodes);
                Assert.Equal(2, firstRun);

                // Unchanged nodes must be skipped via SHA-256 hash check
                int secondRun = await rag.IndexMemoryNodesAsync(nodes);
                Assert.Equal(0, secondRun);

                // Remove one node and verify stale chunk is deleted
                nodes.RemoveAt(1);
                await rag.IndexMemoryNodesAsync(nodes);
                var stats = rag.GetStats();
                Assert.Equal(1, stats.TotalChunks);
                Assert.Equal(1, stats.MemoryChunks);
            }
            finally
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }

        [Fact]
        public async Task HybridSearch_FindsPureSemanticMatchWithZeroSharedWords_AndHybridMatch()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "SlimeRagSem_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            string dbPath = Path.Combine(tempDir, "test_sem.db");
            string vaultDir = Path.Combine(tempDir, "Vault");
            Directory.CreateDirectory(vaultDir);

            try
            {
                File.WriteAllText(Path.Combine(vaultDir, "AuthNotes.md"), """
                    # Token Refresh Fix
                    Resolved the OAuth token refresh expiry race by rotating refresh tokens atomically.

                    ## Morning Routine
                    Dark roast espresso at 08:00.
                    """);

                using var rag = new HybridRagIndexService(dbPath);
                var embedder = new FakeSemanticEmbedder();

                int obsIndexed = await rag.IndexObsidianVaultAsync(vaultDir, embedder);
                Assert.Equal(2, obsIndexed);

                // Pure semantic query: shares ZERO words with "OAuth token refresh"
                var semanticHits = await rag.SearchAsync("how did we solve the authentication login bug?", embedder, limit: 2);
                Assert.NotEmpty(semanticHits);
                Assert.Contains("Token Refresh Fix", semanticHits[0].Title);
                Assert.True(semanticHits[0].MatchedSemantic);

                // Hybrid query: matches both FTS5 and vector
                var hybridHits = await rag.SearchAsync("OAuth token refresh", embedder, limit: 2);
                Assert.NotEmpty(hybridHits);
                Assert.True(hybridHits[0].MatchedLexical);
                Assert.True(hybridHits[0].MatchedSemantic);
            }
            finally
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }

        [Fact]
        public async Task SearchAsync_HandlesSpecialCharactersSafelyWithoutFtsSyntaxErrors()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "SlimeRagSpec_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            string dbPath = Path.Combine(tempDir, "test_spec.db");

            try
            {
                using var rag = new HybridRagIndexService(dbPath);
                await rag.IndexMemoryNodesAsync(
                [
                    new MemoryNode { Key = "csharp_tips", Content = "Use C# 13 collection expressions and async/await cleanly." }
                ]);

                var hits = await rag.SearchAsync("C# \"async/await\" (foo-bar)?", limit: 3);
                Assert.NotEmpty(hits);
                Assert.Equal("memory:csharp_tips", hits[0].SourceId);
            }
            finally
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }
    }
}
