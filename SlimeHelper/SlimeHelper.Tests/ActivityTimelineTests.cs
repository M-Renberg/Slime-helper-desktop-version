using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using SlimeHelper;
using Xunit;

namespace SlimeHelper.Tests
{
    public sealed class ActivityTimelineTests : IDisposable
    {
        private readonly string _tempDir;
        private readonly string _dbPath;

        public ActivityTimelineTests()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "SlimeTimelineTests_" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(_tempDir);
            _dbPath = Path.Combine(_tempDir, "slime.db");
        }

        public void Dispose()
        {
            try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true); } catch { }
        }

        [Fact]
        public void SlimeDatabase_OpensWinSqlite3WithFts5_AndRoundTripsUtf8AndBlobs()
        {
            using var db = new SlimeDatabase(_dbPath);
            Assert.True(db.SupportsFts5);
            Assert.False(string.IsNullOrWhiteSpace(SlimeDatabase.SqliteVersion));

            db.ExecuteScript("CREATE TABLE kv (k TEXT PRIMARY KEY, v TEXT, b BLOB);");
            float[] vec = [0.25f, -0.5f, 1.75f, 42.125f];
            db.ExecuteNonQuery("INSERT INTO kv (k, v, b) VALUES (?, ?, ?);", "svenska", "ÅÄÖ åäö 🚀", SlimeDatabase.FloatsToBlob(vec));

            var rows = db.Query("SELECT v, b FROM kv WHERE k = ?;", r => (r.GetString(0), SlimeDatabase.BlobToFloats(r.GetBlob(1))), "svenska");
            Assert.Single(rows);
            Assert.Equal("ÅÄÖ åäö 🚀", rows[0].Item1);
            Assert.Equal(vec, rows[0].Item2);
        }

        [Fact]
        public void PrivacyGuard_BlocksSensitiveAppsIncognitoBanksAndCustomPatterns()
        {
            Assert.True(ActivityTimelineService.IsBlocked("1Password", "Vault"));
            Assert.True(ActivityTimelineService.IsBlocked("chrome", "GitHub - Incognito"));
            Assert.True(ActivityTimelineService.IsBlocked("msedge", "Login - InPrivate"));
            Assert.True(ActivityTimelineService.IsBlocked("chrome", "Swedbank Internetbank - BankID"));
            Assert.True(ActivityTimelineService.IsBlocked("SlimeHelper", "Slime Chat"));
            Assert.True(ActivityTimelineService.IsBlocked("code", ".env - SlimeHelper"));
            Assert.True(ActivityTimelineService.IsBlocked("Signal", "Chat", customExclusions: "signal, payroll"));

            Assert.False(ActivityTimelineService.IsBlocked("Code", "SlimeDatabase.cs - SlimeHelper", customExclusions: "signal, payroll"));
        }

        [Fact]
        public void RedactSecrets_StripsApiKeysAndTokensBeforeStoringOcr()
        {
            string raw = "Error calling OpenAI with key sk-proj1234567890abcdef1234 and GitHub ghp_1234567890abcdefghij123456";
            string redacted = ActivityTimelineService.RedactSecrets(raw);

            Assert.DoesNotContain("sk-proj", redacted);
            Assert.DoesNotContain("ghp_1234", redacted);
            Assert.Contains("[REDACTED]", redacted);
        }

        [Fact]
        public void RecordWindowSample_MergesConsecutiveSameWindow_AndAggregatesByApp()
        {
            using var timeline = new ActivityTimelineService(_dbPath);
            var t0 = DateTimeOffset.Parse("2026-12-09T09:00:00Z");

            long id1 = timeline.RecordWindowSample("Code", "MainWindow.xaml.cs - SlimeHelper", "CODING", 30, nowOverride: t0);
            long id2 = timeline.RecordWindowSample("Code", "MainWindow.xaml.cs - SlimeHelper", "CODING", 30, nowOverride: t0.AddSeconds(30));
            long id3 = timeline.RecordWindowSample("chrome", "SQLite FTS5 Documentation", "BROWSING", 30, nowOverride: t0.AddMinutes(2));

            // Blocked window should return 0 and not be stored
            long blocked = timeline.RecordWindowSample("chrome", "My Vault - Bitwarden", "BROWSING", 30, nowOverride: t0.AddMinutes(3));

            Assert.True(id1 > 0);
            Assert.Equal(id1, id2);
            Assert.NotEqual(id1, id3);
            Assert.Equal(0, blocked);

            var apps = timeline.SummarizeByApp(t0.AddMinutes(-5), t0.AddMinutes(10));
            Assert.Equal(2, apps.Count);
            Assert.Equal("Code", apps[0].ProcessName);
            Assert.Equal(60, apps[0].TotalSeconds);
            Assert.Equal(1, apps[0].SessionCount);
            Assert.Equal("chrome", apps[1].ProcessName);
            Assert.Equal(30, apps[1].TotalSeconds);
        }

        [Fact]
        public void AttachOcrText_IndexesIntoFts5_AndSupportsSearchAndPruning()
        {
            using var timeline = new ActivityTimelineService(_dbPath);
            var oldTime = DateTimeOffset.Parse("2026-10-01T10:00:00Z");
            var now = DateTimeOffset.Parse("2026-12-09T10:00:00Z");

            timeline.RecordWindowSample("Code", "OldFile.cs", "CODING", 120, nowOverride: oldTime);
            long id = timeline.RecordWindowSample("WindowsTerminal", "PowerShell", "TERMINAL", 60, nowOverride: now);

            bool attached = timeline.AttachOcrText(id, "NullReferenceException in SlimeDatabase.cs line 42 key sk-abcdef1234567890abcdef");
            Assert.True(attached);

            // Search via FTS5 matches OCR text and preserves redaction
            var hits = timeline.QuerySessions(now.AddHours(-1), now.AddHours(1), searchQuery: "NullReferenceException");
            Assert.Single(hits);
            Assert.Equal(id, hits[0].Id);
            Assert.Contains("[REDACTED]", hits[0].OcrText);
            Assert.DoesNotContain("sk-abcdef", hits[0].OcrText);

            // Prune older than 30 days removes the October entry but keeps today's
            int pruned = timeline.PruneOlderThanDays(30, nowOverride: now);
            Assert.Equal(1, pruned);
            Assert.Equal(1, timeline.GetStats(now).TotalSessions);
        }

        [Fact]
        public async Task SharedSlimeDatabase_PowersBothHybridRagAndActivityTimeline()
        {
            using var db = new SlimeDatabase(_dbPath);
            using var rag = new HybridRagIndexService(db);
            using var timeline = new ActivityTimelineService(db);

            var nodes = new List<MemoryNode>
            {
                new() { Key = "sqlite-wal", Category = MemoryCategory.Architecture, Content = "SlimeHelper uses Windows built-in winsqlite3.dll in WAL mode with FTS5.", Tags = ["sqlite", "performance"] }
            };

            int indexed = await rag.IndexMemoryNodesAsync(nodes);
            Assert.Equal(1, indexed);

            var ragHits = await rag.SearchAsync("winsqlite3 WAL FTS5");
            Assert.Single(ragHits);
            Assert.True(ragHits[0].MatchedLexical);

            long sessionId = timeline.RecordWindowSample("Code", "HybridRagIndexService.cs", "CODING", 60);
            Assert.True(sessionId > 0);
            Assert.True(SlimeToolManager.IsReadOnlyTool("query_activity_timeline"));
        }
    }
}
