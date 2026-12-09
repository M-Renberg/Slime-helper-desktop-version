using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace SlimeHelper
{
    public sealed record ActivitySessionRecord(
        long Id,
        DateTimeOffset StartedAt,
        DateTimeOffset EndedAt,
        int DurationSeconds,
        string ProcessName,
        string WindowTitle,
        string Category,
        string OcrText);

    public sealed record ActivityAppSummary(
        string ProcessName,
        string Category,
        int TotalSeconds,
        int SessionCount);

    public sealed record ActivityTimelineStats(
        int TotalSessions,
        int SessionsWithOcr,
        int TodayMinutes,
        string DatabasePath);

    /// <summary>
    /// Local SQLite-backed activity timeline with built-in Privacy Guard,
    /// automatic session merging, optional local OCR text indexing via FTS5,
    /// and SQL time aggregation for standup summaries.
    /// </summary>
    public sealed class ActivityTimelineService : IDisposable
    {
        private const int MergeWindowSeconds = 180;
        private const int MaxOcrCharsPerSession = 1200;

        /// <summary>
        /// Hard-coded privacy exclusions that are NEVER logged or OCR'd regardless of user settings.
        /// </summary>
        public static readonly string[] BuiltInBlockedPatterns =
        [
            "1password",
            "bitwarden",
            "keepass",
            "lastpass",
            "dashlane",
            "nordpass",
            "protonpass",
            "incognito",
            "inprivate",
            "private browsing",
            "privatsurf",
            "bankid",
            "swedbank",
            "handelsbanken",
            "nordea",
            "seb.se",
            "avanza",
            "klarna",
            "paypal",
            ".env",
            "credential manager"
        ];

        private static readonly Regex SecretRedactionRegex = new(
            @"(?:sk-[A-Za-z0-9_\-]{16,}|ghp_[A-Za-z0-9]{20,}|github_pat_[A-Za-z0-9_]{20,}|AIza[0-9A-Za-z\-_]{25,}|xox[baprs]-[0-9A-Za-z\-]{15,}|Bearer\s+[A-Za-z0-9\._\-]{20,})",
            RegexOptions.Compiled);

        private readonly SlimeDatabase _db;
        private readonly bool _ownsDb;

        public string DatabasePath => _db.DatabasePath;

        public ActivityTimelineService(SlimeDatabase sharedDb)
        {
            _db = sharedDb ?? throw new ArgumentNullException(nameof(sharedDb));
            _ownsDb = false;
            EnsureSchema();
        }

        public ActivityTimelineService(string? dbPathOverride = null)
        {
            _db = new SlimeDatabase(dbPathOverride);
            _ownsDb = true;
            EnsureSchema();
        }

        private void EnsureSchema()
        {
            _db.ExecuteScript(@"
                CREATE TABLE IF NOT EXISTS activity_sessions (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    started_at TEXT NOT NULL,
                    ended_at TEXT NOT NULL,
                    duration_sec INTEGER NOT NULL,
                    process_name TEXT NOT NULL,
                    window_title TEXT NOT NULL,
                    category TEXT NOT NULL,
                    ocr_text TEXT NOT NULL DEFAULT ''
                );
                CREATE INDEX IF NOT EXISTS idx_activity_started_at ON activity_sessions(started_at);
                CREATE INDEX IF NOT EXISTS idx_activity_process ON activity_sessions(process_name);
            ");

            if (_db.SupportsFts5)
            {
                _db.ExecuteScript(@"
                    CREATE VIRTUAL TABLE IF NOT EXISTS activity_sessions_fts USING fts5(
                        session_id UNINDEXED,
                        process_name,
                        window_title,
                        ocr_text,
                        tokenize='unicode61'
                    );
                ");
            }
        }

        /// <summary>
        /// Returns true if the process or window title matches built-in privacy exclusions
        /// or any user-configured exclusion pattern.
        /// </summary>
        public static bool IsBlocked(string? processName, string? windowTitle, string? customExclusions = null)
        {
            string proc = (processName ?? "").Trim();
            string title = (windowTitle ?? "").Trim();
            if (string.IsNullOrWhiteSpace(proc) && string.IsNullOrWhiteSpace(title)) return true;

            // Never record SlimeHelper's own process, while still allowing editors working on a "SlimeHelper" repo
            if (proc.Equals("SlimeHelper", StringComparison.OrdinalIgnoreCase)) return true;

            foreach (string pattern in BuiltInBlockedPatterns)
            {
                if (proc.Contains(pattern, StringComparison.OrdinalIgnoreCase) ||
                    title.Contains(pattern, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            if (!string.IsNullOrWhiteSpace(customExclusions))
            {
                var parts = customExclusions.Split([',', ';', '\n'], StringSplitOptions.RemoveEmptyEntries);
                foreach (string raw in parts)
                {
                    string p = raw.Trim();
                    if (p.Length < 2) continue;
                    if (proc.Contains(p, StringComparison.OrdinalIgnoreCase) ||
                        title.Contains(p, StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        public static string RedactSecrets(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return "";
            return SecretRedactionRegex.Replace(text, "[REDACTED]");
        }

        /// <summary>
        /// Records an active window sample. Merges into the most recent session when the user
        /// stays on the same process and window title within 3 minutes to keep the database compact.
        /// Returns the affected session ID, or 0 if blocked by the Privacy Guard.
        /// </summary>
        public long RecordWindowSample(
            string processName,
            string windowTitle,
            string? category = null,
            int sampleSeconds = 30,
            string? customExclusions = null,
            DateTimeOffset? nowOverride = null)
        {
            if (IsBlocked(processName, windowTitle, customExclusions)) return 0;

            string proc = processName.Trim();
            string title = windowTitle.Trim();
            if (title.Length > 240) title = title[..237] + "...";
            string cat = string.IsNullOrWhiteSpace(category) ? "GENERAL" : category.Trim().ToUpperInvariant();
            int dur = Math.Clamp(sampleSeconds, 1, 3600);
            DateTimeOffset now = (nowOverride ?? DateTimeOffset.UtcNow).ToUniversalTime();
            string nowIso = now.ToString("O");

            // Check if the latest session matches and is within the merge window
            var latest = _db.Query(
                "SELECT id, ended_at, duration_sec, process_name, window_title FROM activity_sessions ORDER BY id DESC LIMIT 1;",
                r => (Id: r.GetInt64(0), EndedAt: r.GetString(1), Dur: r.GetInt32(2), Proc: r.GetString(3), Title: r.GetString(4)));

            if (latest.Count == 1)
            {
                var prev = latest[0];
                if (string.Equals(prev.Proc, proc, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(prev.Title, title, StringComparison.Ordinal) &&
                    DateTimeOffset.TryParse(prev.EndedAt, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var prevEnded) &&
                    (now - prevEnded).TotalSeconds >= 0 &&
                    (now - prevEnded).TotalSeconds <= MergeWindowSeconds)
                {
                    _db.ExecuteNonQuery(
                        "UPDATE activity_sessions SET ended_at = ?, duration_sec = duration_sec + ? WHERE id = ?;",
                        nowIso,
                        dur,
                        prev.Id);
                    return prev.Id;
                }
            }

            long insertedId = 0;
            _db.RunInTransaction(db =>
            {
                insertedId = db.ExecuteInsertReturningRowId(
                    @"INSERT INTO activity_sessions (started_at, ended_at, duration_sec, process_name, window_title, category, ocr_text)
                      VALUES (?, ?, ?, ?, ?, ?, '');",
                    nowIso, nowIso, dur, proc, title, cat);

                if (db.SupportsFts5)
                {
                    db.ExecuteNonQuery(
                        "INSERT INTO activity_sessions_fts (session_id, process_name, window_title, ocr_text) VALUES (?, ?, ?, '');",
                        insertedId, proc, title);
                }
            });

            return insertedId;
        }

        /// <summary>
        /// Attaches redacted local OCR text to an existing activity session and updates the FTS5 index.
        /// </summary>
        public bool AttachOcrText(long sessionId, string? rawOcrText)
        {
            if (sessionId <= 0 || string.IsNullOrWhiteSpace(rawOcrText)) return false;

            string sanitized = RedactSecrets(rawOcrText).Trim();
            if (sanitized.Length > MaxOcrCharsPerSession)
            {
                sanitized = sanitized[..MaxOcrCharsPerSession].TrimEnd();
            }
            if (string.IsNullOrWhiteSpace(sanitized)) return false;

            var existing = _db.Query(
                "SELECT process_name, window_title, ocr_text FROM activity_sessions WHERE id = ? LIMIT 1;",
                r => (Proc: r.GetString(0), Title: r.GetString(1), Ocr: r.GetString(2)),
                sessionId);
            if (existing.Count == 0) return false;

            if (string.Equals(existing[0].Ocr, sanitized, StringComparison.Ordinal)) return false;

            _db.RunInTransaction(db =>
            {
                db.ExecuteNonQuery(
                    "UPDATE activity_sessions SET ocr_text = ? WHERE id = ?;",
                    sanitized,
                    sessionId);

                if (db.SupportsFts5)
                {
                    db.ExecuteNonQuery("DELETE FROM activity_sessions_fts WHERE session_id = ?;", sessionId);
                    db.ExecuteNonQuery(
                        "INSERT INTO activity_sessions_fts (session_id, process_name, window_title, ocr_text) VALUES (?, ?, ?, ?);",
                        sessionId, existing[0].Proc, existing[0].Title, sanitized);
                }
            });

            return true;
        }

        public List<ActivitySessionRecord> QuerySessions(
            DateTimeOffset fromUtc,
            DateTimeOffset toUtc,
            string? searchQuery = null,
            int limit = 25)
        {
            string fromIso = fromUtc.ToUniversalTime().ToString("O");
            string toIso = toUtc.ToUniversalTime().ToString("O");
            int safeLimit = Math.Clamp(limit, 1, 100);

            if (!string.IsNullOrWhiteSpace(searchQuery))
            {
                string fts = SlimeDatabase.BuildSafeFts5Query(searchQuery);
                if (_db.SupportsFts5 && !string.IsNullOrWhiteSpace(fts))
                {
                    try
                    {
                        return _db.Query(
                            @"SELECT s.id, s.started_at, s.ended_at, s.duration_sec, s.process_name, s.window_title, s.category, s.ocr_text
                              FROM activity_sessions s
                              INNER JOIN activity_sessions_fts f ON f.session_id = s.id
                              WHERE f.activity_sessions_fts MATCH ?
                                AND s.ended_at >= ? AND s.started_at <= ?
                              ORDER BY bm25(activity_sessions_fts), s.started_at DESC
                              LIMIT ?;",
                            MapSessionRow,
                            fts, fromIso, toIso, safeLimit);
                    }
                    catch { }
                }

                string like = $"%{searchQuery.Trim()}%";
                return _db.Query(
                    @"SELECT id, started_at, ended_at, duration_sec, process_name, window_title, category, ocr_text
                      FROM activity_sessions
                      WHERE ended_at >= ? AND started_at <= ?
                        AND (window_title LIKE ? OR process_name LIKE ? OR ocr_text LIKE ?)
                      ORDER BY started_at DESC
                      LIMIT ?;",
                    MapSessionRow,
                    fromIso, toIso, like, like, like, safeLimit);
            }

            return _db.Query(
                @"SELECT id, started_at, ended_at, duration_sec, process_name, window_title, category, ocr_text
                  FROM activity_sessions
                  WHERE ended_at >= ? AND started_at <= ?
                  ORDER BY started_at DESC
                  LIMIT ?;",
                MapSessionRow,
                fromIso, toIso, safeLimit);
        }

        public List<ActivityAppSummary> SummarizeByApp(DateTimeOffset fromUtc, DateTimeOffset toUtc, int limit = 10)
        {
            string fromIso = fromUtc.ToUniversalTime().ToString("O");
            string toIso = toUtc.ToUniversalTime().ToString("O");
            int safeLimit = Math.Clamp(limit, 1, 50);

            return _db.Query(
                @"SELECT process_name, MAX(category), SUM(duration_sec), COUNT(*)
                  FROM activity_sessions
                  WHERE ended_at >= ? AND started_at <= ?
                  GROUP BY process_name
                  ORDER BY SUM(duration_sec) DESC
                  LIMIT ?;",
                r => new ActivityAppSummary(r.GetString(0), r.GetString(1), r.GetInt32(2), r.GetInt32(3)),
                fromIso, toIso, safeLimit);
        }

        /// <summary>
        /// Builds a concise, LLM- and user-friendly timeline report with app totals and matching sessions.
        /// Accepts natural range shortcuts ("today", "yesterday", "week") or ISO dates.
        /// </summary>
        public string BuildFormattedReport(
            string? fromSpec = null,
            string? toSpec = null,
            string? query = null,
            int maxSessions = 15,
            DateTimeOffset? nowOverride = null)
        {
            var (fromUtc, toUtc, label) = ResolveTimeRange(fromSpec, toSpec, nowOverride);
            var appSummaries = SummarizeByApp(fromUtc, toUtc, 8);
            var sessions = QuerySessions(fromUtc, toUtc, query, maxSessions);

            var sb = new StringBuilder();
            sb.AppendLine($"[ACTIVITY TIMELINE — {label}]");
            if (!string.IsNullOrWhiteSpace(query))
            {
                sb.AppendLine($"Filter query: \"{query.Trim()}\"");
            }

            if (appSummaries.Count == 0 && sessions.Count == 0)
            {
                sb.AppendLine("No activity recorded for this period.");
                return sb.ToString().TrimEnd();
            }

            if (string.IsNullOrWhiteSpace(query) && appSummaries.Count > 0)
            {
                int totalSec = appSummaries.Sum(a => a.TotalSeconds);
                sb.AppendLine($"Total active time tracked: {FormatDuration(totalSec)}");
                sb.AppendLine("Top apps:");
                foreach (var app in appSummaries)
                {
                    sb.AppendLine($"- {app.ProcessName} ({app.Category}): {FormatDuration(app.TotalSeconds)} ({app.SessionCount} sessions)");
                }
            }

            if (sessions.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine(string.IsNullOrWhiteSpace(query) ? "Recent windows:" : $"Matching sessions ({sessions.Count}):");
                foreach (var s in sessions)
                {
                    var localStart = s.StartedAt.ToLocalTime();
                    string ocrPart = string.IsNullOrWhiteSpace(s.OcrText)
                        ? ""
                        : $" | OCR: \"{(s.OcrText.Length > 140 ? s.OcrText[..137] + "..." : s.OcrText)}\"";
                    sb.AppendLine($"- [{localStart:MM-dd HH:mm}] {s.ProcessName} ({FormatDuration(s.DurationSeconds)}) — {s.WindowTitle}{ocrPart}");
                }
            }
            else if (!string.IsNullOrWhiteSpace(query))
            {
                sb.AppendLine("No sessions matched that query in this time range.");
            }

            return sb.ToString().TrimEnd();
        }

        public int PruneOlderThanDays(int retentionDays, DateTimeOffset? nowOverride = null)
        {
            int days = Math.Clamp(retentionDays, 1, 365);
            string cutoffIso = (nowOverride ?? DateTimeOffset.UtcNow).ToUniversalTime().AddDays(-days).ToString("O");
            int deleted = 0;

            _db.RunInTransaction(db =>
            {
                if (db.SupportsFts5)
                {
                    db.ExecuteNonQuery(
                        "DELETE FROM activity_sessions_fts WHERE session_id IN (SELECT id FROM activity_sessions WHERE ended_at < ?);",
                        cutoffIso);
                }
                deleted = db.ExecuteNonQuery("DELETE FROM activity_sessions WHERE ended_at < ?;", cutoffIso);
            });

            return deleted;
        }

        public int Clear(bool todayOnly = false, DateTimeOffset? nowOverride = null)
        {
            int deleted = 0;
            if (todayOnly)
            {
                var nowLocal = (nowOverride ?? DateTimeOffset.Now).ToLocalTime();
                string startOfTodayUtc = new DateTimeOffset(nowLocal.Date, nowLocal.Offset).ToUniversalTime().ToString("O");
                _db.RunInTransaction(db =>
                {
                    if (db.SupportsFts5)
                    {
                        db.ExecuteNonQuery(
                            "DELETE FROM activity_sessions_fts WHERE session_id IN (SELECT id FROM activity_sessions WHERE started_at >= ?);",
                            startOfTodayUtc);
                    }
                    deleted = db.ExecuteNonQuery("DELETE FROM activity_sessions WHERE started_at >= ?;", startOfTodayUtc);
                });
            }
            else
            {
                _db.RunInTransaction(db =>
                {
                    if (db.SupportsFts5)
                    {
                        db.ExecuteNonQuery("DELETE FROM activity_sessions_fts;");
                    }
                    deleted = db.ExecuteNonQuery("DELETE FROM activity_sessions;");
                });
            }

            return deleted;
        }

        public ActivityTimelineStats GetStats(DateTimeOffset? nowOverride = null)
        {
            var nowLocal = (nowOverride ?? DateTimeOffset.Now).ToLocalTime();
            string startOfTodayUtc = new DateTimeOffset(nowLocal.Date, nowLocal.Offset).ToUniversalTime().ToString("O");

            int total = (int)_db.ExecuteScalarInt64("SELECT COUNT(*) FROM activity_sessions;");
            int withOcr = (int)_db.ExecuteScalarInt64("SELECT COUNT(*) FROM activity_sessions WHERE ocr_text != '';");
            long todaySec = _db.ExecuteScalarInt64("SELECT COALESCE(SUM(duration_sec), 0) FROM activity_sessions WHERE ended_at >= ?;", startOfTodayUtc);
            return new ActivityTimelineStats(total, withOcr, (int)Math.Round(todaySec / 60.0), _db.DatabasePath);
        }

        public static (DateTimeOffset FromUtc, DateTimeOffset ToUtc, string Label) ResolveTimeRange(
            string? fromSpec,
            string? toSpec,
            DateTimeOffset? nowOverride = null)
        {
            var nowLocal = (nowOverride ?? DateTimeOffset.Now).ToLocalTime();
            var startOfToday = new DateTimeOffset(nowLocal.Date, nowLocal.Offset);
            string f = (fromSpec ?? "").Trim().ToLowerInvariant();

            if (string.IsNullOrEmpty(f) || f == "today" || f == "idag")
            {
                return (startOfToday.ToUniversalTime(), nowLocal.ToUniversalTime(), "Today");
            }
            if (f == "yesterday" || f == "igår" || f == "igar")
            {
                var startYest = startOfToday.AddDays(-1);
                var endYest = startOfToday.AddSeconds(-1);
                return (startYest.ToUniversalTime(), endYest.ToUniversalTime(), "Yesterday");
            }
            if (f == "week" || f == "7d" || f == "vecka")
            {
                return (startOfToday.AddDays(-7).ToUniversalTime(), nowLocal.ToUniversalTime(), "Last 7 days");
            }

            DateTimeOffset from = DateTimeOffset.TryParse(fromSpec, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var parsedFrom)
                ? parsedFrom.ToUniversalTime()
                : startOfToday.AddDays(-1).ToUniversalTime();

            DateTimeOffset to = !string.IsNullOrWhiteSpace(toSpec) &&
                DateTimeOffset.TryParse(toSpec, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var parsedTo)
                ? (toSpec.Trim().Length <= 10
                    ? new DateTimeOffset(parsedTo.Date, parsedTo.Offset).AddDays(1).AddSeconds(-1)
                    : parsedTo).ToUniversalTime()
                : nowLocal.ToUniversalTime();

            return (from, to, $"{from.ToLocalTime():yyyy-MM-dd HH:mm} to {to.ToLocalTime():yyyy-MM-dd HH:mm}");
        }

        private static ActivitySessionRecord MapSessionRow(SlimeDatabase.SlimeDbRow r)
        {
            DateTimeOffset.TryParse(r.GetString(1), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var started);
            DateTimeOffset.TryParse(r.GetString(2), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var ended);
            return new ActivitySessionRecord(
                r.GetInt64(0),
                started,
                ended,
                r.GetInt32(3),
                r.GetString(4),
                r.GetString(5),
                r.GetString(6),
                r.GetString(7));
        }

        private static string FormatDuration(int seconds)
        {
            if (seconds < 60) return $"{seconds}s";
            int mins = (int)Math.Round(seconds / 60.0);
            if (mins < 60) return $"{mins}m";
            return $"{mins / 60}h {mins % 60}m";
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
