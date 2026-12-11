using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SlimeHelper
{
    public static partial class SlimeToolManager
    {
        // Mappar som aldrig ska visas i fillistan (brus / genererat)
        private static readonly HashSet<string> IgnoredDirs = new(StringComparer.OrdinalIgnoreCase)
        {
            "bin", "obj", "node_modules", "packages", "dist", "build", "out",
            "target", "__pycache__", "venv", ".venv", "coverage", "publish"
        };

        private const int ListMaxDepth = 4;
        private const int ListMaxEntries = 300;
        private const int ListMaxFilesPerDir = 15;

        private const int MaxReadsPerResponse = 5;
        private const int MaxReadRangeLines = 400;
        private const int MaxEditBlocksPerResponse = 5;
        private const int MaxReadChars = 20000;

        // Sökning (SEARCH_FILES)
        private const int SearchMaxResultsPerKind = 40;
        private const int SearchMaxLinesPerFile = 3;
        private const int SearchMaxFilesScanned = 3000;
        private const long SearchMaxFileBytes = 500_000;

        private static readonly HashSet<string> BinaryExtensions = new(StringComparer.OrdinalIgnoreCase)
        {
            ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".ico", ".webp", ".svgz",
            ".wav", ".mp3", ".mp4", ".mov", ".avi", ".ogg",
            ".zip", ".7z", ".gz", ".tar", ".rar", ".vsix", ".nupkg",
            ".dll", ".exe", ".pdb", ".so", ".dylib", ".class", ".jar", ".bin", ".dat",
            ".pdf", ".woff", ".woff2", ".ttf", ".otf", ".eot", ".db", ".sqlite"
        };

        // --- SKYDD: känsliga filer och skrivförbjudna mappar ---
        // Mönster som aldrig får läsas eller skrivas (hemligheter, nycklar, inloggningsuppgifter).
        // Lägg till fler här vid behov. * fungerar som jokertecken.
        private static readonly string[] SensitiveFilePatterns =
        {
            ".env", ".env.*",
            "*.pem", "*.key", "*.pfx", "*.p12", "*.keystore", "*.jks",
            "id_rsa*", "id_dsa*", "id_ecdsa*", "id_ed25519*",
            "secrets.json", "secrets.yml", "secrets.yaml", "secrets.toml", "secrets.xml", "secrets.ini", "secrets.txt",
            "secret.json", "secret.yml", "secret.yaml",
            "*.secrets.json", "local.settings.json",
            "credentials", "credentials.json", "credentials.yml", "credentials.yaml", "credentials.xml", "credentials.ini", "credentials.txt",
            ".credentials", ".npmrc", ".netrc", ".pgpass", ".git-credentials"
        };

        // Mallfiler utan riktiga hemligheter får läsas
        private static readonly HashSet<string> SafeTemplateNames = new(StringComparer.OrdinalIgnoreCase)
        {
            ".env.example", ".env.sample", ".env.template", ".env.dist"
        };

        // Mappar vars innehåll aldrig får läsas
        private static readonly HashSet<string> SensitiveDirNames = new(StringComparer.OrdinalIgnoreCase)
        {
            ".git", ".ssh", ".aws", ".gnupg"
        };

        // Mappar där hon aldrig får skriva (git-interna filer och hooks körs som kod)
        private static readonly HashSet<string> NoWriteDirNames = new(StringComparer.OrdinalIgnoreCase)
        {
            ".git", ".githooks", ".ssh", ".aws", ".gnupg"
        };

        // Modellen härmar historikformatet ("System: ...", "Slime: ...") och hittar på egna turer.
        private static readonly Regex AppStatusLineRegex =
            new(@"^[ \t]*\*\((?:utfört:|Jag |Bygger|⚠ Nothing was|(?:Scheduling|Moving|Cancelling) ""[^""]+"" in Google Calendar|(?=[^\r\n]*(?:📝|💻|🧠|🔒|❌|✏|📖|🔍|📂|🔨|🛠|📅|⏰|🐙|✅|🌐|⏳|📋|💬|🖥️|this time))I(?: (?:saved|created|wrote|edited|tried|couldn't|linked|recalled|forgot|searched|found|set|scheduled|removed|committed|added|resolved)|'m (?:reading|searching|looking|running|not allowed|fetching|preparing|checking)))[^\r\n]*\)\*[ \t]*\r?$\n?", RegexOptions.Multiline);

        /// <summary>
        /// Tar bort appens statusrader ("*(I edited X ✏️)*" och de gamla svenska varianterna) ur en text.
        /// Används på historiken: modellen får aldrig se dem, annars skriver hon egna i stället för verktygsblock.
        /// </summary>
        public static string RemoveStatusLines(string text)
        {
            if (string.IsNullOrEmpty(text)) return text;
            string cleaned = AppStatusLineRegex.Replace(text, "");
            cleaned = Regex.Replace(cleaned, @"(\r?\n){3,}", "\n\n");
            return cleaned.Trim();
        }

        // --- Kontroll av påståenden: hon får inte säga att hon ändrat något som appen aldrig skrev ---

        /// <summary>Antal lyckade skrivningar (fil ändrad/skapad, anteckning sparad) sedan senaste ResetModificationCount.</summary>
        public static int ModificationCount { get; private set; }

        public sealed record CalendarEventRequest(
            string Title,
            DateTimeOffset Start,
            int DurationMinutes,
            string? Description,
            string? ParseError,
            bool IsMove = false,
            bool IsDelete = false,
            DateTimeOffset? OldStartHint = null);

        public sealed record GitHubQueryRequest(
            string Kind, // "failure" or "prs"
            long? RunId = null,
            string? RepoHint = null);

        public sealed record SlackSendRequest(
            string Channel,
            string Text,
            string? ThreadTs = null);

        public sealed record GitHubPrCommentRequest(
            int PrNumber,
            string Body,
            string? RepoHint = null);

        public sealed record ShellCommandRequest(
            string Command,
            string? Reason = null);

        private static readonly List<CalendarEventRequest> PendingCalendarEvents = new();
        private static readonly List<int> PendingCalendarQueries = new();
        private static readonly List<GitHubQueryRequest> PendingGitHubQueries = new();
        private static readonly List<int> PendingSlackQueries = new();
        private static readonly List<string> PendingScreenCaptures = new();
        private static readonly List<SlackSendRequest> PendingSlackSends = new();
        private static readonly List<GitHubPrCommentRequest> PendingGitHubPrComments = new();
        private static readonly List<ShellCommandRequest> PendingShellCommands = new();

        public static string CurrentObsidianVaultPath { get; set; } = "";
        public static string CurrentReposRootPath { get; set; } = "";
        public static string CurrentWslReposRootPath { get; set; } = "";
        public static Func<int, string?>? CalendarSummaryProvider { get; set; }
        public static Func<long?, string?>? GitHubFailureProvider { get; set; }
        public static Func<string?>? GitHubOpenPrsProvider { get; set; }
        public static Func<int, string?>? SlackUnansweredProvider { get; set; }

        public static List<string> TakePendingScreenCaptures()
        {
            lock (PendingScreenCaptures)
            {
                var copy = PendingScreenCaptures.ToList();
                PendingScreenCaptures.Clear();
                return copy;
            }
        }

        public static List<SlackSendRequest> TakePendingSlackSends()
        {
            lock (PendingSlackSends)
            {
                var copy = PendingSlackSends.ToList();
                PendingSlackSends.Clear();
                return copy;
            }
        }

        public static List<GitHubPrCommentRequest> TakePendingGitHubPrComments()
        {
            lock (PendingGitHubPrComments)
            {
                var copy = PendingGitHubPrComments.ToList();
                PendingGitHubPrComments.Clear();
                return copy;
            }
        }

        public static List<ShellCommandRequest> TakePendingShellCommands()
        {
            lock (PendingShellCommands)
            {
                var copy = PendingShellCommands.ToList();
                PendingShellCommands.Clear();
                return copy;
            }
        }

        private static readonly Regex ForbiddenShellCommandRegex = new(
            @"(?:^|[;&|]\s*)(?:git(?:\.exe)?\b[^\r\n;&|]*\bpush\b|format\s+[a-z]:|diskpart\b|bcdedit\b|shutdown\b|restart-computer\b|stop-computer\b|rm\s+-rf\s+[/~]|del\s+/[sqf]+\s+[""']?[a-z]:\\|(?:remove-item|ri|rd|rmdir)\b(?:[^\r\n;&|]*-recurse[^\r\n;&|]*[""']?[a-z]:\\(?:(?:users|windows|program\s+files(?:\s*\(x86\))?|programdata)(?:\\|[""']|\s|$)|[""']|\s|$)|[^\r\n;&|]*[""']?[a-z]:\\(?:(?:users|windows|program\s+files(?:\s*\(x86\))?|programdata)(?:\\|[""']|\s|$)|[""']|\s)[^\r\n;&|]*-recurse))",
            RegexOptions.IgnoreCase);

        public static bool IsForbiddenShellCommand(string command, out string reason)
        {
            reason = "";
            if (string.IsNullOrWhiteSpace(command))
            {
                reason = "Command cannot be empty.";
                return true;
            }
            if (ForbiddenShellCommandRegex.IsMatch(command))
            {
                reason = "This command matches a blocked destructive or forbidden operation (such as git push, disk format, or recursive root deletion).";
                return true;
            }
            return false;
        }

        private static readonly HashSet<string> PcSearchSkippedDirs = new(StringComparer.OrdinalIgnoreCase)
        {
            ".git", ".ssh", ".aws", ".gnupg", ".vs", ".cache", ".npm", ".nvm", ".cargo", ".rustup", ".local",
            "node_modules", "bin", "obj",
            "packages", "__pycache__", ".venv", "venv", "Windows", "Program Files",
            "Program Files (x86)", "ProgramData", "AppData", "$Recycle.Bin", "System Volume Information"
        };

        /// <summary>
        /// Safely searches common user folders (or an explicit root directory) for folders and/or files
        /// matching <paramref name="query"/> with strict depth, result count, and time limits.
        /// </summary>
        public static string ExecuteFindOnPc(string query, string kind = "all", string rootArg = "auto")
        {
            string needle = (query ?? "").Trim();
            if (needle.Length < 2)
                return "[FIND_ON_PC]\nPlease provide a search query of at least 2 characters.";

            bool matchFolders = kind is "all" or "folder" or "folders" or "dir" or "directory";
            bool matchFiles = kind is "all" or "file" or "files";
            if (!matchFolders && !matchFiles) { matchFolders = true; matchFiles = true; }

            var roots = new List<string>();
            string rootLower = (rootArg ?? "auto").Trim().ToLowerInvariant();
            string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

            if (rootLower is "" or "auto")
            {
                if (!string.IsNullOrWhiteSpace(CurrentReposRootPath) && Directory.Exists(CurrentReposRootPath))
                    roots.Add(CurrentReposRootPath);
                if (!string.IsNullOrWhiteSpace(CurrentObsidianVaultPath) && Directory.Exists(CurrentObsidianVaultPath))
                    roots.Add(CurrentObsidianVaultPath);
                roots.Add(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
                roots.Add(Environment.GetFolderPath(Environment.SpecialFolder.Desktop));
                string downloads = Path.Combine(userProfile, "Downloads");
                if (Directory.Exists(downloads)) roots.Add(downloads);
                foreach (var wslRoot in WslBridgeService.DiscoverSearchRoots(CurrentWslReposRootPath))
                    roots.Add(wslRoot);
            }
            else if (rootLower == "repos")
            {
                if (!string.IsNullOrWhiteSpace(CurrentReposRootPath) && Directory.Exists(CurrentReposRootPath))
                    roots.Add(CurrentReposRootPath);
                else if (Directory.Exists(Path.Combine(userProfile, "repos")))
                    roots.Add(Path.Combine(userProfile, "repos"));
                foreach (var wslRoot in WslBridgeService.DiscoverSearchRoots(CurrentWslReposRootPath))
                    roots.Add(wslRoot);
            }
            else if (rootLower is "wsl" or "linux")
            {
                foreach (var wslRoot in WslBridgeService.DiscoverSearchRoots(CurrentWslReposRootPath))
                    roots.Add(wslRoot);
            }
            else if (rootLower == "documents") roots.Add(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
            else if (rootLower == "desktop") roots.Add(Environment.GetFolderPath(Environment.SpecialFolder.Desktop));
            else if (rootLower == "downloads") roots.Add(Path.Combine(userProfile, "Downloads"));
            else
            {
                string candidate = WslBridgeService.ResolveConfiguredWslRoot(rootArg);
                if (!string.IsNullOrWhiteSpace(candidate) && Directory.Exists(candidate))
                    roots.Add(candidate);
                else
                    return $"[FIND_ON_PC]\nSearch root '{rootArg}' does not exist.";
            }

            var distinctRoots = roots
                .Where(r => !string.IsNullOrWhiteSpace(r) && Directory.Exists(r))
                .Select(Path.GetFullPath)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (distinctRoots.Count == 0)
                return "[FIND_ON_PC]\nNo valid directories available to search.";

            var matches = new List<string>();
            var sw = Stopwatch.StartNew();
            const int maxResults = 30;
            const int maxDepth = 4;
            int timeoutMs = distinctRoots.Any(WslBridgeService.IsWslUncPath) ? 4500 : 2500;
            bool timedOut = false;

            foreach (var root in distinctRoots)
            {
                var stack = new Stack<(string Dir, int Depth)>();
                stack.Push((root, 0));

                while (stack.Count > 0 && matches.Count < maxResults)
                {
                    if (sw.ElapsedMilliseconds > timeoutMs) { timedOut = true; break; }
                    var (current, depth) = stack.Pop();

                    IEnumerable<string> subDirs;
                    try { subDirs = Directory.EnumerateDirectories(current); }
                    catch { continue; }

                    foreach (var dir in subDirs)
                    {
                        if (matches.Count >= maxResults || sw.ElapsedMilliseconds > timeoutMs) break;
                        string name = Path.GetFileName(dir);
                        if (string.IsNullOrEmpty(name) || PcSearchSkippedDirs.Contains(name)) continue;

                        if (matchFolders && name.Contains(needle, StringComparison.OrdinalIgnoreCase))
                        {
                            matches.Add($"[Folder] {dir}");
                        }

                        if (depth < maxDepth)
                        {
                            stack.Push((dir, depth + 1));
                        }
                    }

                    if (matchFiles && matches.Count < maxResults)
                    {
                        IEnumerable<string> files;
                        try { files = Directory.EnumerateFiles(current); }
                        catch { continue; }

                        foreach (var file in files)
                        {
                            if (matches.Count >= maxResults || sw.ElapsedMilliseconds > timeoutMs) break;
                            string fname = Path.GetFileName(file);
                            if (string.IsNullOrEmpty(fname)) continue;
                            if (IsSensitiveFileName(fname)) continue;

                            if (fname.Contains(needle, StringComparison.OrdinalIgnoreCase))
                            {
                                matches.Add($"[File] {file}");
                            }
                        }
                    }
                }

                if (timedOut || matches.Count >= maxResults) break;
            }

            if (matches.Count == 0)
            {
                return $"[FIND_ON_PC: \"{needle}\"]\nNo matching {(kind == "all" ? "folders or files" : kind)} found in: {string.Join(", ", distinctRoots)}.";
            }

            var sb = new System.Text.StringBuilder();
            sb.AppendLine($"[FIND_ON_PC: \"{needle}\" ({matches.Count} match(es))]");
            foreach (var item in matches) sb.AppendLine($"- {item}");
            if (matches.Count >= maxResults) sb.AppendLine("... (result limit reached; narrow your query or specify a root folder)");
            if (timedOut) sb.AppendLine("... (search time limit reached; specify a narrower root folder for deeper results)");
            return sb.ToString().TrimEnd();
        }

        public static List<int> TakePendingSlackQueries()
        {
            lock (PendingSlackQueries)
            {
                var copy = PendingSlackQueries.ToList();
                PendingSlackQueries.Clear();
                return copy;
            }
        }

        public static List<CalendarEventRequest> TakePendingCalendarEvents()
        {
            lock (PendingCalendarEvents)
            {
                var copy = PendingCalendarEvents.ToList();
                PendingCalendarEvents.Clear();
                return copy;
            }
        }

        public static List<int> TakePendingCalendarQueries()
        {
            lock (PendingCalendarQueries)
            {
                var copy = PendingCalendarQueries.ToList();
                PendingCalendarQueries.Clear();
                return copy;
            }
        }

        public static List<GitHubQueryRequest> TakePendingGitHubQueries()
        {
            lock (PendingGitHubQueries)
            {
                var copy = PendingGitHubQueries.ToList();
                PendingGitHubQueries.Clear();
                return copy;
            }
        }

        private static readonly Dictionary<string, DayOfWeek> WeekdayLookup = new(StringComparer.OrdinalIgnoreCase)
        {
            ["monday"] = DayOfWeek.Monday, ["mon"] = DayOfWeek.Monday, ["måndag"] = DayOfWeek.Monday, ["mån"] = DayOfWeek.Monday,
            ["tuesday"] = DayOfWeek.Tuesday, ["tue"] = DayOfWeek.Tuesday, ["tues"] = DayOfWeek.Tuesday, ["tisdag"] = DayOfWeek.Tuesday, ["tis"] = DayOfWeek.Tuesday,
            ["wednesday"] = DayOfWeek.Wednesday, ["wed"] = DayOfWeek.Wednesday, ["onsdag"] = DayOfWeek.Wednesday, ["ons"] = DayOfWeek.Wednesday,
            ["thursday"] = DayOfWeek.Thursday, ["thu"] = DayOfWeek.Thursday, ["thur"] = DayOfWeek.Thursday, ["thurs"] = DayOfWeek.Thursday, ["torsdag"] = DayOfWeek.Thursday, ["tors"] = DayOfWeek.Thursday,
            ["friday"] = DayOfWeek.Friday, ["fri"] = DayOfWeek.Friday, ["fredag"] = DayOfWeek.Friday, ["fre"] = DayOfWeek.Friday,
            ["saturday"] = DayOfWeek.Saturday, ["sat"] = DayOfWeek.Saturday, ["lördag"] = DayOfWeek.Saturday, ["lör"] = DayOfWeek.Saturday,
            ["sunday"] = DayOfWeek.Sunday, ["sun"] = DayOfWeek.Sunday, ["söndag"] = DayOfWeek.Sunday, ["sön"] = DayOfWeek.Sunday
        };

        /// <summary>
        /// Parses exact or relative date/time strings in English or Swedish (e.g. "2026-11-23 16:00",
        /// "today 16.00", "idag kl 16:00", "tomorrow at 10:30", "imorgon 09.00", "på fredag 14:00",
        /// "next monday 10:00", or bare time "16:00" / "16.00" defaulting to today).
        /// </summary>
        public static bool TryParseFlexibleDateTime(string input, out DateTimeOffset result, DateTimeOffset? nowOverride = null)
        {
            result = default;
            if (string.IsNullOrWhiteSpace(input)) return false;

            var now = nowOverride ?? DateTimeOffset.Now;
            string text = input.Trim();

            // Normalize Swedish/European time formats like "kl 16.00", "kl. 16:00", or "16.00" -> "16:00"
            string normalized = Regex.Replace(text, @"\bkl\.?\s*", "", RegexOptions.IgnoreCase);
            normalized = Regex.Replace(normalized, @"(?<=\b\d{1,2})\.(?=\d{2}\b)", ":");

            // 1. Try explicit ISO / standard date-time first when an explicit date or month is present
            bool hasRelativeKeyword = Regex.IsMatch(
                normalized,
                @"\b(today|idag|tomorrow|imorgon|i\s+morgon|övermorgon|i\s+övermorgon|yesterday|igår|i\s+går|next|nästa|this|denna|på|on|monday|tuesday|wednesday|thursday|friday|saturday|sunday|mon|tue|wed|thu|fri|sat|sun|måndag|tisdag|onsdag|torsdag|fredag|lördag|söndag)\b",
                RegexOptions.IgnoreCase);

            bool isTimeOnly = Regex.IsMatch(normalized.Trim(), @"^\d{1,2}:\d{2}(?:\s*(?:am|pm))?$", RegexOptions.IgnoreCase);

            if (!hasRelativeKeyword && !isTimeOnly)
            {
                if (DateTimeOffset.TryParse(normalized, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeLocal, out result) ||
                    DateTimeOffset.TryParse(normalized, System.Globalization.CultureInfo.CurrentCulture, System.Globalization.DateTimeStyles.AssumeLocal, out result))
                {
                    return true;
                }
            }

            // 2. Extract time of day (HH:mm or h:mm am/pm)
            int hour = 9;
            int minute = 0;
            bool foundTime = false;
            var timeMatch = Regex.Match(normalized, @"\b(?<h>\d{1,2}):(?<m>\d{2})(?:\s*(?<ampm>am|pm))?\b", RegexOptions.IgnoreCase);
            if (!timeMatch.Success)
            {
                timeMatch = Regex.Match(normalized, @"\b(?:at|kl\.?)\s*(?<h>\d{1,2})(?:\s*(?<ampm>am|pm))?\b", RegexOptions.IgnoreCase);
            }

            if (timeMatch.Success && int.TryParse(timeMatch.Groups["h"].Value, out int parsedH))
            {
                int parsedM = timeMatch.Groups["m"].Success && int.TryParse(timeMatch.Groups["m"].Value, out int mVal) ? mVal : 0;
                string ampm = timeMatch.Groups["ampm"].Value.ToLowerInvariant();
                if (ampm == "pm" && parsedH < 12) parsedH += 12;
                else if (ampm == "am" && parsedH == 12) parsedH = 0;

                if (parsedH is >= 0 and <= 23 && parsedM is >= 0 and <= 59)
                {
                    hour = parsedH;
                    minute = parsedM;
                    foundTime = true;
                }
            }

            // 3. Determine target date (explicit yyyy-MM-dd inside string, relative day keyword, weekday, or today if time was provided)
            DateTime targetDate = now.Date;
            bool foundDate = false;

            var isoDateMatch = Regex.Match(normalized, @"\b(?<y>\d{4})-(?<mo>\d{1,2})-(?<d>\d{1,2})\b");
            if (isoDateMatch.Success &&
                int.TryParse(isoDateMatch.Groups["y"].Value, out int y) &&
                int.TryParse(isoDateMatch.Groups["mo"].Value, out int mo) &&
                int.TryParse(isoDateMatch.Groups["d"].Value, out int d) &&
                mo is >= 1 and <= 12 && d is >= 1 and <= 31)
            {
                try
                {
                    targetDate = new DateTime(y, mo, d);
                    foundDate = true;
                }
                catch { }
            }

            if (!foundDate)
            {
                if (Regex.IsMatch(normalized, @"\b(day\s+after\s+tomorrow|i\s+övermorgon|övermorgon)\b", RegexOptions.IgnoreCase))
                {
                    targetDate = now.Date.AddDays(2);
                    foundDate = true;
                }
                else if (Regex.IsMatch(normalized, @"\b(tomorrow|imorgon|i\s+morgon)\b", RegexOptions.IgnoreCase))
                {
                    targetDate = now.Date.AddDays(1);
                    foundDate = true;
                }
                else if (Regex.IsMatch(normalized, @"\b(yesterday|igår|i\s+går)\b", RegexOptions.IgnoreCase))
                {
                    targetDate = now.Date.AddDays(-1);
                    foundDate = true;
                }
                else if (Regex.IsMatch(normalized, @"\b(today|idag|i\s+dag|tonight|ikväll)\b", RegexOptions.IgnoreCase))
                {
                    targetDate = now.Date;
                    foundDate = true;
                }
                else
                {
                    foreach (var kvp in WeekdayLookup)
                    {
                        var wdMatch = Regex.Match(normalized, $@"\b(?<next>next|nästa\s+)?{Regex.Escape(kvp.Key)}\b", RegexOptions.IgnoreCase);
                        if (wdMatch.Success)
                        {
                            int daysAhead = ((int)kvp.Value - (int)now.DayOfWeek + 7) % 7;
                            if (daysAhead == 0 && wdMatch.Groups["next"].Success)
                            {
                                daysAhead = 7;
                            }
                            targetDate = now.Date.AddDays(daysAhead);
                            foundDate = true;
                            break;
                        }
                    }
                }
            }

            if (!foundDate && !foundTime)
            {
                return false;
            }

            result = new DateTimeOffset(targetDate.Year, targetDate.Month, targetDate.Day, hour, minute, 0, now.Offset);
            return true;
        }

        public static CalendarEventRequest ParseCalendarEventRequest(string header, string? description = null, DateTimeOffset? nowOverride = null)
        {
            var parts = header.Split('|', StringSplitOptions.TrimEntries);
            string title = parts.Length > 0 ? parts[0].Trim() : "";
            if (string.IsNullOrWhiteSpace(title))
                return new CalendarEventRequest("", default, 60, description, "Missing event title.");

            if (parts.Length < 2 || string.IsNullOrWhiteSpace(parts[1]))
                return new CalendarEventRequest(title, default, 60, description, $"Missing date/time for '{title}'. Use yyyy-MM-dd HH:mm (or relative e.g. 'today 16:00').");

            string dateText = parts[1].Trim();
            if (!TryParseFlexibleDateTime(dateText, out var start, nowOverride))
            {
                return new CalendarEventRequest(title, default, 60, description, $"Could not parse date/time '{dateText}'. Use yyyy-MM-dd HH:mm (or relative e.g. 'today 16:00').");
            }

            int duration = 60;
            if (parts.Length >= 3 && int.TryParse(parts[2], out int parsedDur) && parsedDur > 0)
            {
                duration = Math.Clamp(parsedDur, 5, 24 * 60);
            }

            DateTimeOffset? oldStartHint = null;
            if (parts.Length >= 4 && !string.IsNullOrWhiteSpace(parts[3]) &&
                TryParseFlexibleDateTime(parts[3].Trim(), out var parsedOldStart, nowOverride))
            {
                oldStartHint = parsedOldStart;
            }

            return new CalendarEventRequest(title, start, duration, string.IsNullOrWhiteSpace(description) ? null : description.Trim(), null, OldStartHint: oldStartHint);
        }

        public static CalendarEventRequest ParseDeleteCalendarRequest(string header, DateTimeOffset? nowOverride = null)
        {
            var parts = header.Split('|', StringSplitOptions.TrimEntries);
            string title = parts.Length > 0 ? parts[0].Trim() : "";
            if (string.IsNullOrWhiteSpace(title))
                return new CalendarEventRequest("", default, 60, null, "Missing event title to cancel/delete.", IsDelete: true);

            DateTimeOffset? targetTime = null;
            if (parts.Length >= 2 && !string.IsNullOrWhiteSpace(parts[1]) &&
                TryParseFlexibleDateTime(parts[1].Trim(), out var parsedTarget, nowOverride))
            {
                targetTime = parsedTarget;
            }

            return new CalendarEventRequest(
                title,
                targetTime ?? default,
                60,
                null,
                null,
                IsDelete: true,
                OldStartHint: targetTime);
        }

        public static void ResetModificationCount()
        {
            ModificationCount = 0;
            WriteFailureCount = 0;
            lock (Activity) { Activity.Clear(); }
            lock (PendingCalendarEvents) { PendingCalendarEvents.Clear(); }
            lock (PendingCalendarQueries) { PendingCalendarQueries.Clear(); }
            lock (PendingGitHubQueries) { PendingGitHubQueries.Clear(); }
            lock (PendingWebQueries) { PendingWebQueries.Clear(); }
            lock (PendingSlackQueries) { PendingSlackQueries.Clear(); }
        }

        public static void RecordExternalModification()
        {
            ModificationCount++;
        }

        private static string DecodeUtf8Base64Safe(string? b64)
        {
            if (string.IsNullOrWhiteSpace(b64)) return "";
            try { return System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(b64.Trim())); }
            catch { return b64.Trim(); }
        }

        /// <summary>
        /// Validates that a direct local/WSL write path is inside one of the user's allowed roots
        /// (ReposRootPath, WSL home/repos, ObsidianVaultPath, Documents, Desktop) and is not a protected/secret file.
        /// </summary>
        public static bool IsSafeAllowedLocalWritePath(string? rawPath, out string resolvedFullPath, out string error)
        {
            resolvedFullPath = "";
            error = "";
            if (string.IsNullOrWhiteSpace(rawPath))
            {
                error = "Target file path cannot be empty.";
                return false;
            }

            string candidate = WslBridgeService.ResolveConfiguredWslRoot(rawPath.Trim());
            string full;
            try { full = Path.GetFullPath(candidate); }
            catch (Exception ex) { error = $"Invalid path: {ex.Message}"; return false; }

            string fileName = Path.GetFileName(full);
            if (string.IsNullOrWhiteSpace(fileName) || IsSensitiveFileName(fileName))
            {
                error = $"Refused to write protected/secret file '{fileName}'.";
                return false;
            }

            var pathSegments = full.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
            if (pathSegments.Any(seg => NoWriteDirNames.Contains(seg)))
            {
                error = "Refused to write inside a protected directory (.git, node_modules, bin, obj, etc.).";
                return false;
            }

            var allowedRoots = new List<string>();
            if (!string.IsNullOrWhiteSpace(CurrentReposRootPath)) allowedRoots.Add(CurrentReposRootPath);
            if (!string.IsNullOrWhiteSpace(CurrentObsidianVaultPath)) allowedRoots.Add(CurrentObsidianVaultPath);
            string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            string desktop = Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
            if (!string.IsNullOrWhiteSpace(docs)) allowedRoots.Add(docs);
            if (!string.IsNullOrWhiteSpace(desktop)) allowedRoots.Add(desktop);
            allowedRoots.AddRange(WslBridgeService.DiscoverSearchRoots(CurrentWslReposRootPath));

            foreach (string root in allowedRoots.Where(r => !string.IsNullOrWhiteSpace(r)))
            {
                try
                {
                    string normRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
                    if (full.StartsWith(normRoot, StringComparison.OrdinalIgnoreCase))
                    {
                        resolvedFullPath = full;
                        return true;
                    }
                }
                catch { }
            }

            error = $"Path '{full}' is outside allowed user folders (Repos, WSL home, Obsidian, Documents, Desktop).";
            return false;
        }

        /// <summary>Antal misslyckade ändringar/skrivningar (används för att inte bygga kod som ändringen aldrig nådde).</summary>
        public static int WriteFailureCount { get; private set; }

        // Appens egna statusrader (och bygg-resultat) under den här frågan, i tidsordning. Visas i CLI:t.
        private static readonly List<string> Activity = new();

        private static void AddActivity(string line)
        {
            if (string.IsNullOrWhiteSpace(line)) return;
            lock (Activity) { Activity.Add(line.Trim()); }
        }

        private static string SummarizeCheckResult(string result)
        {
            const string prefix = "[CHECK RESULT: ";
            string header = result;
            if (result.StartsWith(prefix))
            {
                int end = result.IndexOf(']');
                header = end > prefix.Length ? result.Substring(prefix.Length, end - prefix.Length) : result.Substring(prefix.Length);
            }
            int dot = header.IndexOf(". ");
            if (dot > 0) header = header.Substring(0, dot);
            return $"*(🔨 {header.Trim()})*";
        }

        /// <summary>
        /// Texten som visas i CLI:t: hela händelsekedjan under frågan (läste, ändrade, byggde, resultat) följt av hennes svar.
        /// Hennes svar får bara med sina egna ord; appens statusrader flyttas till kedjan så att inget visas två gånger.
        /// </summary>
        public static string ComposeCliText(string cleanResponse)
        {
            List<string> lines;
            lock (Activity) { lines = Activity.ToList(); }
            if (lines.Count == 0) return cleanResponse;

            const int maxLines = 30;
            if (lines.Count > maxLines)
            {
                int cut = lines.Count - maxLines;
                lines = lines.Skip(cut).ToList();
                lines.Insert(0, $"*(... {cut} earlier steps not shown)*");
            }

            string prose = RemoveStatusLines(cleanResponse);
            return string.Join("\n", lines) + (prose.Length > 0 ? "\n\n" + prose : "");
        }

        private static readonly Regex ClaimVerbRegex = new(
            @"\bI(?:['’]ve| have)?\s+(?:(?:just|finally|now|already|successfully|also)\s+)*(?:added|removed|deleted|changed|edited|created|updated|written|wrote|fixed|replaced|renamed|inserted|shoved|put|moved|modified|implemented|refactored|appended|saved|stored|rewrote|patched|tweaked)\b",
            RegexOptions.IgnoreCase);

        private static readonly Regex ClaimObjectRegex = new(
            @"(?:`[^`]+`|\b\w[\w.\-/]*\.(?:cs|js|ts|tsx|jsx|json|md|txt|xaml|csproj|py|java|html|css|yml|yaml|sql|sh|ps1)\b|\b(?:method|function|class|file|code|line|lines|semicolon|variable|property|field|test|tests|comment|import|using|bug|note|folder|memory)\b)",
            RegexOptions.IgnoreCase);

        /// <summary>
        /// True om texten (hennes egna ord, utan appens statusrader) påstår att hon ändrat, skapat eller sparat något,
        /// t.ex. "I've added your Greet() method to SlimeMemory.cs". Kräver både ett "I added"-verb och något kod-/filrelaterat i samma mening.
        /// </summary>
        public static bool ClaimsChange(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;

            foreach (var raw in Regex.Split(text, @"(?<=[.!?])\s+|\r?\n"))
            {
                string sentence = raw.Replace("*", "");
                if (ClaimVerbRegex.IsMatch(sentence) && ClaimObjectRegex.IsMatch(sentence)) return true;
            }
            return false;
        }

        // Frågor om det som redan gjorts ("what did you change?") ska hon få svara sanningsenligt på utan att räknas som lögn
        private static readonly Regex AboutPastActionsRegex = new(
            @"^\W*(?:what (?:did|have) you|did you|have you|how did you|why did you|show me what you|vad (?:gjorde|har) du|gjorde du|har du|hur gjorde du|varför gjorde du)\b",
            RegexOptions.IgnoreCase);

        public static bool IsAboutPastActions(string prompt)
        {
            return !string.IsNullOrWhiteSpace(prompt) && AboutPastActionsRegex.IsMatch(prompt);
        }

        // --- Begäran om ändring: utgår från det DU bad om, inte från hennes ordval ---
        // (hon kan skriva "Adding X to Y..." eller "Creating 'folder'..." och inte göra något alls)

        private static readonly Regex ChangeRequestRegex = new(
            @"\b(?:add|create|make|write|edit|change|modify|update|fix|remove|delete|rename|replace|insert|implement|refactor|append|save|remember|store|move|start|set\s+up|lägg\s+till|lägga\s+till|lägg\s+in|lägga\s+in|gör|göra|ändra|byt|byta|skapa|skriv|skriva|fixa|rätta|ta\s+bort|radera|uppdatera|flytta|spara|kom\s+ihåg|implementera|döp\s+om|starta)\b",
            RegexOptions.IgnoreCase);

        // Frågor och rådfrågningar ("how do I add...", "vad gör...") är inte en begäran om att hon ska ändra något
        private static readonly Regex QuestionStartRegex = new(
            @"^\W*(?:how|why|what|which|when|where|who|should|is|are|does|do|hur|varför|vad|vilken|vilket|vilka|när|var|ska|bör|finns|är)\b",
            RegexOptions.IgnoreCase);

        /// <summary>True om prompten ber henne ändra, skapa eller spara något (och inte är en fråga eller en fråga om det som redan gjorts).</summary>
        public static bool IsChangeRequest(string prompt)
        {
            return !string.IsNullOrWhiteSpace(prompt)
                   && ChangeRequestRegex.IsMatch(prompt)
                   && !QuestionStartRegex.IsMatch(prompt)
                   && !IsAboutPastActions(prompt);
        }

        public enum UnbackedKind { None, Claim, Request }

        /// <summary>
        /// Claim: hon påstår en ändring som appen inte skrev. Request: du bad om en ändring och appen skrev ingenting.
        /// None: allt stämmer, eller frågan gällde det som redan gjorts.
        /// </summary>
        public static UnbackedKind CheckUnbacked(string cleanResponse, string prompt)
        {
            if (ModificationCount != 0 || IsAboutPastActions(prompt)) return UnbackedKind.None;
            if (ClaimsChange(RemoveStatusLines(cleanResponse))) return UnbackedKind.Claim;
            if (IsChangeRequest(prompt)) return UnbackedKind.Request;
            return UnbackedKind.None;
        }

        /// <summary>Hon påstår en ändring (eller har inte gjort den du bad om), men appen har inte skrivit något under den här frågan.</summary>
        public static bool HasUnbackedClaim(string cleanResponse, string prompt)
        {
            return CheckUnbacked(cleanResponse, prompt) != UnbackedKind.None;
        }

        /// <summary>Ska hon få en rättelse och en ny chans? (Bara om hon har verktyg, alltså inte i General.)</summary>
        public static bool ShouldCorrectFalseClaim(string cleanResponse, string activeThread, int correctionsLeft, string prompt)
        {
            return correctionsLeft > 0 && activeThread != "General" && HasUnbackedClaim(cleanResponse, prompt);
        }

        /// <summary>Rättelsen som skickas till henne: olika text beroende på om hon påstod något eller bara pratade.</summary>
        public static string CorrectionFor(string cleanResponse, string prompt)
        {
            return CheckUnbacked(cleanResponse, prompt) == UnbackedKind.Request ? UnfulfilledRequestCorrection : FalseClaimCorrection;
        }

        /// <summary>Varningen som läggs till i svaret när det fortfarande inte finns någon verklig ändring bakom. Null om allt stämmer.</summary>
        public static string? WarningFor(string cleanResponse, string prompt, string activeThread)
        {
            if (CheckUnbacked(cleanResponse, prompt) == UnbackedKind.None) return null;
            return activeThread == "General" ? NothingChangedNoToolsWarning : NothingChangedWarning;
        }

        /// <summary>Anteckningen som hamnar i historiken, så att hon inte tror att ändringen finns.</summary>
        public static string NoteFor(string cleanResponse, string prompt)
        {
            return CheckUnbacked(cleanResponse, prompt) == UnbackedKind.Request ? NothingChangedRequestNote : NothingChangedNote;
        }

        public const string FalseClaimCorrection =
            "[SYSTEM INJECTION: You said you changed, created or saved something, but the application did NOT write anything during this request, so NOTHING changed. " +
            "Status lines are written by the application, never by you. Do the work now by outputting the tool blocks (READ_FILE first if you have not read the file, " +
            "then EDIT_FILE or WRITE_CODE, or SAVE_NOTE for memory). If you cannot or should not make the change, say so honestly. " +
            "Do not claim that anything is done until the application confirms it.]";

        public const string UnfulfilledRequestCorrection =
            "[SYSTEM INJECTION: The user asked you to change, create or save something, but the application did NOT write anything during this request. You only talked about it, so NOTHING changed. " +
            "Do the work now by outputting the tool blocks (READ_FILE first if you have not read the file, then EDIT_FILE or WRITE_CODE, or SAVE_NOTE for memory). " +
            "Never announce an action instead of doing it. If you cannot or should not make the change, say so plainly and explain why.]";

        public const string NothingChangedNoToolsWarning =
            "*(⚠ Nothing was saved or changed yet — clarify where to save it, or mention a #repo / @subject if it belongs to a specific project.)*";

        public const string NothingChangedRequestNote =
            "[SYSTEM NOTE: The user asked for a change, but the application wrote NOTHING. That change does NOT exist.]";

        public const string NothingChangedWarning =
            "*(⚠ Nothing was actually changed: no file or note was written during this request.)*";

        public const string NothingChangedNote =
            "[SYSTEM NOTE: Your last reply claimed a change, but the application wrote NOTHING. That change does NOT exist.]";

        private static readonly Regex FakeTurnRegex =
            new(@"^[ \t]*(?:System|Slime|User):[ \t]|\[SYSTEM INJECTION", RegexOptions.Multiline);

        // Tydliga sökfrågor på svenska/engelska där söktermen går att plocka ut säkert.
        // Används för att söka åt henne direkt i stället för att hoppas att modellen väljer rätt verktyg.
        private static readonly Regex[] SearchIntentPatterns =
        {
            // Svenska
            new(@"\bmed\s+ordet\s+[""'`]?(?<t>[^\s""'`,.?!]{2,})", RegexOptions.IgnoreCase),
            new(@"\bordet\s+[""'`]?(?<t>[^\s""'`,.?!]{2,})", RegexOptions.IgnoreCase),
            new(@"\bmed\s+[""'`]?(?<t>[^\s""'`,.?!]{2,})[""'`]?\s+i\s+sig\b", RegexOptions.IgnoreCase),
            new(@"\b(?:innehåller|nämner|refererar\s+till)\s+[""'`]?(?<t>[^\s""'`,.?!]{2,})", RegexOptions.IgnoreCase),
            new(@"\bvar\s+(?:används|anropas|definieras|refereras)\s+[""'`]?(?<t>[^\s""'`,.?!]{2,})", RegexOptions.IgnoreCase),
            new(@"\banvändningar\s+av\s+[""'`]?(?<t>[^\s""'`,.?!]{2,})", RegexOptions.IgnoreCase),

            // Engelska
            new(@"\b(?:with|has|have)\s+the\s+word\s+[""'`]?(?<t>[^\s""'`,.?!]{2,})", RegexOptions.IgnoreCase),
            new(@"\bthe\s+word\s+[""'`]?(?<t>[^\s""'`,.?!]{2,})", RegexOptions.IgnoreCase),
            new(@"\bwith\s+[""'`]?(?<t>[^\s""'`,.?!]{2,})[""'`]?\s+in\s+(?:it|them)\b", RegexOptions.IgnoreCase),
            new(@"\b(?:containing|contains?|mentioning|mentions?)\s+(?:the\s+)?[""'`]?(?<t>[^\s""'`,.?!]{2,})", RegexOptions.IgnoreCase),
            new(@"\bwhere\s+is\s+[""'`]?(?<t>[^\s""'`,.?!]{2,})[""'`]?\s+(?:used|called|defined|referenced)", RegexOptions.IgnoreCase),
            new(@"\busages?\s+of\s+[""'`]?(?<t>[^\s""'`,.?!]{2,})", RegexOptions.IgnoreCase)
        };

        private static readonly HashSet<string> SearchStopWords = new(StringComparer.OrdinalIgnoreCase)
        {
            "the", "a", "an", "en", "ett", "att", "som", "och", "för", "from", "till", "något", "någon", "några", "that", "this", "det", "den", "ordet", "word"
        };

        /// <summary>
        /// Returnerar söktermen om prompten tydligt ber om en sökning ("filer med ordet X i sig", "var används X",
        /// "files containing X"). Annars null.
        /// </summary>
        public static string? ExtractSearchTerm(string prompt)
        {
            if (string.IsNullOrWhiteSpace(prompt)) return null;

            foreach (var pattern in SearchIntentPatterns)
            {
                var m = pattern.Match(prompt);
                if (!m.Success) continue;

                string term = m.Groups["t"].Value.Trim();
                if (term.Length >= 2 && !SearchStopWords.Contains(term)) return term;
            }
            return null;
        }

        /// <summary>Kör samma sökning som SEARCH_FILES-verktyget (namn + innehåll).</summary>
        public static string RunSearch(string basePath, string term) => SearchWorkspace(basePath, term);

        /// <summary>
        /// Tar bort ett inledande "Slime:" och klipper svaret vid första påhittade "System:/Slime:/User:"-tur,
        /// så att bara hennes egentliga svar (och riktiga verktygstaggar före det) behålls.
        /// </summary>
        public static string StripHallucinatedTurns(string response)
        {
            if (string.IsNullOrEmpty(response)) return response;

            response = Regex.Replace(response, @"^\s*Slime:[ \t]*", "");

            // Statusrader som "*(Jag ändrade X ✏️)*" skrivs bara av appen efter att ett verktyg faktiskt körts.
            // Skriver modellen en själv (härmar historiken) tas den bort, så att den aldrig ser ut som ett bevis.
            response = AppStatusLineRegex.Replace(response, "");

            var m = FakeTurnRegex.Match(response);
            return m.Success ? response.Substring(0, m.Index).TrimEnd() : response;
        }

        public static string GetMemoryToolInstructions()
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("[Memory & Calendar Tools (SlimeBrain)]");
            sb.AppendLine(ContextManager.BuildDateTimeReference());
            sb.AppendLine("You do NOT have code/file editing tools in General, but you DO have your Memory Bank and Google Calendar tools.");
            sb.AppendLine("When the user shares their name, preferences, or important facts (e.g. \"I'm Mikko\"), proactively save them with:");
            sb.AppendLine("[REMEMBER: key | Category | #tag1, #tag2]\nfact content\n[/REMEMBER]");
            sb.AppendLine("Use key `user_name` when saving the user's name (e.g. [REMEMBER: user_name | Fact | #identity]Mikko[/REMEMBER]).");
            sb.AppendLine("Categories: Fact, UserPreference, ProjectDecision, Architecture, Concept, Rule.");
            sb.AppendLine("To link memories: [CONNECT_MEMORY: source_key -> relation -> target_key]");
            sb.AppendLine("To search memories: [RECALL_MEMORY: query or #tag]");
            sb.AppendLine("To forget a memory: [FORGET_MEMORY: key]");
            sb.AppendLine("To add an event to the user's Google Calendar (only when asked to schedule/add an event):");
            sb.AppendLine("[ADD_CALENDAR: Event Title | yyyy-MM-dd HH:mm | 60]");
            sb.AppendLine("(Optional 3rd field is duration in minutes, default 60. You can pass exact 'yyyy-MM-dd HH:mm' OR relative terms like 'today 16:00' / 'tomorrow 10:00'. NEVER ask the user what date 'today' is!)");
            sb.AppendLine("To move or reschedule an existing Google Calendar event:");
            sb.AppendLine("[MOVE_CALENDAR: Existing Event Title | yyyy-MM-dd HH:mm | 60]");
            sb.AppendLine("To cancel or delete an existing Google Calendar event:");
            sb.AppendLine("[DELETE_CALENDAR: Existing Event Title | optional date/time]");
            sb.AppendLine("To check upcoming Google Calendar events: [GET_CALENDAR: 14]");
            sb.AppendLine("To set a persistent reminder or timer (e.g. '20m', '1h 30m', '14:30', 'tomorrow 09:00'):");
            sb.AppendLine("[REMIND_ME: 20m | Check if PR 874 passed]");
            sb.AppendLine("To list active reminders: [LIST_REMINDERS]");
            sb.AppendLine("To schedule a recurring autonomous task or briefing (e.g. 'weekdays 08:30', 'daily 09:00', 'fridays 15:00', 'every 2h'):");
            sb.AppendLine("[SCHEDULE_TASK: weekdays 08:30 | Morning Briefing | Check my calendar, open PRs, unanswered Slack messages, and today's daily note and give me a morning briefing]");
            sb.AppendLine("To list scheduled tasks: [LIST_SCHEDULED_TASKS]");
            sb.AppendLine("To delete a scheduled task by ID or keyword: [DELETE_SCHEDULED_TASK: id or keyword]");
            sb.AppendLine("To visually inspect the user's active window or full screen on demand: [CAPTURE_SCREEN: active_window] or [CAPTURE_SCREEN: full_screen]");
            sb.AppendLine("To inspect the latest failed GitHub Actions CI run and its failure log: [GET_GH_FAILURE]");
            sb.AppendLine("To list open GitHub Pull Requests: [GET_OPEN_PRS]");
            sb.AppendLine("To comment on a GitHub Pull Request (requires user approval): [COMMENT_GH_PR: 42 | Comment text]");
            sb.AppendLine("To check Slack for unanswered @mentions and unanswered Direct Messages (DMs): [GET_SLACK_UNANSWERED]");
            sb.AppendLine("To send a Slack message or thread reply (requires user approval): [SEND_SLACK: C01234567 | Message text]");
            sb.AppendLine("To run a local PowerShell command (requires user approval; git push & destructive commands blocked): [RUN_COMMAND: command | optional reason]");
            sb.AppendLine("To search the web for current information, docs, or answers: [SEARCH_WEB: search query]");
            sb.AppendLine("To read the content of a specific web URL or documentation page: [FETCH_URL: https://example.com/docs]");
            sb.AppendLine("To track something the user is waiting on from a person or project: [ADD_WAITING: Who or Project | What is being waited for]");
            sb.AppendLine("To list all active 'Waiting On' items: [LIST_WAITING]");
            sb.AppendLine("To mark a 'Waiting On' item as resolved: [RESOLVE_WAITING: id or keyword]");
            sb.AppendLine("To prepare a pre-meeting cheat sheet (notes, memories, open todos, waiting-on) for a person/meeting: [MEETING_PREP: Meeting or Person Name]");
            sb.AppendLine("To view open To-Do items: [GET_TODOS]");
            sb.AppendLine("To read today's Obsidian daily note: [GET_DAILY_NOTE]");
            sb.AppendLine("To search Obsidian & SlimeBrain notes: [SEARCH_NOTES: query]");
            sb.AppendLine("To check which repositories have uncommitted changes: [GET_DIRTY_REPOS]");
            return sb.ToString();
        }

        public static string GetToolInstructions(string targetRepoPath)
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("\n[AVAILABLE TOOLS - CRITICAL SYSTEM REQUIREMENT]");
            sb.AppendLine("You are an AUTONOMOUS AGENT. DO NOT tell the user to run bash/terminal commands (like 'touch' or 'echo'). DO NOT just provide code blocks for the user to copy-paste.");
            sb.AppendLine("You MUST execute actions yourself by outputting EXACTLY these tags in your response. The system will parse them and write the files automatically.");

            // NYTT: Stenhård regel för Obsidian och minnet!
            sb.AppendLine("\n*** CRITICAL RULE: OBSIDIAN & MEMORY ***");
            sb.AppendLine("If the user mentions 'Obsidian', 'memory', 'brain', or asks for a 'to-do list', they are ALWAYS referring to your internal knowledge base. You MUST use the [SAVE_NOTE] tool for these requests. NEVER use [WRITE_DOC] or [WRITE_CODE] for Obsidian or memory tasks.");

            sb.AppendLine("\n1. SAVE TO INTERNAL MEMORY (SlimeBrain / Obsidian):");
            sb.AppendLine("Use this to save personal notes, to-do lists, or information about Subjects (@).");
            sb.AppendLine("You can freely CREATE FOLDERS in your memory by including them in the path!");
            sb.AppendLine("[SAVE_NOTE: folder_name/filename.md]\n# content\n[/SAVE_NOTE]");
            sb.AppendLine("A request to remember or save something MUST contain a [SAVE_NOTE] block. Saying that you saved it without the block saves nothing.");

            sb.AppendLine("\n1b. LOCAL MEMORY BANK & KNOWLEDGE NETWORK (SlimeBrain):");
            sb.AppendLine("To store structured facts, user preferences, project decisions, or architectural rules in your interconnected memory network, use:");
            sb.AppendLine("[REMEMBER: key | Category | #tag1, #tag2]\nfact or insight content\n[/REMEMBER]");
            sb.AppendLine("Categories: Fact, UserPreference, ProjectDecision, Architecture, Concept, Rule (default is Fact).");
            sb.AppendLine("When the user shares their name or important personal facts/preferences (e.g. \"I'm Mikko\"), save it proactively with [REMEMBER: user_name | Fact | #identity]Mikko[/REMEMBER].");
            sb.AppendLine("To link memories in your knowledge network: [CONNECT_MEMORY: source_key -> relation -> target_key]");
            sb.AppendLine("To search your memory network: [RECALL_MEMORY: query or #tag]");
            sb.AppendLine("To remove an outdated memory: [FORGET_MEMORY: key]");
            sb.AppendLine($"To add a Google Calendar event (current local date/time: {DateTime.Now:yyyy-MM-dd (dddd) HH:mm}):");
            sb.AppendLine("[ADD_CALENDAR: Event Title | yyyy-MM-dd HH:mm | 60]");
            sb.AppendLine("To move or reschedule an existing Google Calendar event: [MOVE_CALENDAR: Existing Event Title | yyyy-MM-dd HH:mm | 60]");
            sb.AppendLine("To cancel or delete an existing Google Calendar event: [DELETE_CALENDAR: Existing Event Title | optional date/time]");
            sb.AppendLine("To read upcoming Google Calendar events: [GET_CALENDAR: 14]");
            sb.AppendLine("To set a persistent reminder or timer: [REMIND_ME: 20m | message]");
            sb.AppendLine("To list active reminders: [LIST_REMINDERS]");
            sb.AppendLine("To schedule a recurring autonomous task or briefing: [SCHEDULE_TASK: weekdays 08:30 | Morning Briefing | prompt]");
            sb.AppendLine("To list scheduled tasks: [LIST_SCHEDULED_TASKS]");
            sb.AppendLine("To delete a scheduled task: [DELETE_SCHEDULED_TASK: id or keyword]");
            sb.AppendLine("To capture and visually inspect the user's active window or full screen: [CAPTURE_SCREEN: active_window]");
            sb.AppendLine("To fetch the latest failed GitHub Actions CI run and its failure log tail: [GET_GH_FAILURE]");
            sb.AppendLine("To list open GitHub Pull Requests: [GET_OPEN_PRS]");
            sb.AppendLine("To comment on a GitHub Pull Request (requires user approval): [COMMENT_GH_PR: 42 | Comment text]");
            sb.AppendLine("To check Slack for unanswered @mentions and unanswered Direct Messages (DMs): [GET_SLACK_UNANSWERED]");
            sb.AppendLine("To send a Slack message or thread reply (requires user approval): [SEND_SLACK: C01234567 | Message text]");
            sb.AppendLine("To run a local PowerShell command (requires user approval; git push & destructive commands blocked): [RUN_COMMAND: command | optional reason]");
            sb.AppendLine("To search the web for current information, docs, or answers: [SEARCH_WEB: search query]");
            sb.AppendLine("To read the content of a specific web URL or documentation page: [FETCH_URL: https://example.com/docs]");
            sb.AppendLine("To track something the user is waiting on from a person or project: [ADD_WAITING: Who or Project | What is being waited for]");
            sb.AppendLine("To list all active 'Waiting On' items: [LIST_WAITING]");
            sb.AppendLine("To mark a 'Waiting On' item as resolved: [RESOLVE_WAITING: id or keyword]");
            sb.AppendLine("To prepare a pre-meeting cheat sheet for a person/meeting: [MEETING_PREP: Meeting or Person Name]");
            sb.AppendLine("To fetch open To-Do items on demand: [GET_TODOS]");
            sb.AppendLine("To read today's Obsidian daily note on demand: [GET_DAILY_NOTE]");
            sb.AppendLine("To search Obsidian & SlimeBrain notes on demand: [SEARCH_NOTES: query]");
            sb.AppendLine("To check which repositories have uncommitted changes: [GET_DIRTY_REPOS]");

            if (!string.IsNullOrEmpty(targetRepoPath))
            {
                sb.AppendLine($"\n2. WRITE DOCUMENTATION TO WORKSPACE ({targetRepoPath}):");
                sb.AppendLine("Use this ONLY to create readmes, instructions, or markdown files directly in the user's project code.");
                sb.AppendLine("[WRITE_DOC: relative_path/filename.md]\n# content\n[/WRITE_DOC]");

                sb.AppendLine($"\n3. WRITE SOURCE CODE TO WORKSPACE ({targetRepoPath}):");
                sb.AppendLine("Use this ONLY to create or update source code files (.cs, .js, .ts, etc.) in the user's project.");
                sb.AppendLine("[WRITE_CODE: relative_path/filename.ext]\n// raw code content here\n[/WRITE_CODE]");

                sb.AppendLine($"\n4. READ FILE FROM WORKSPACE ({targetRepoPath}):");
                sb.AppendLine("To read an existing file's content before editing, use:");
                sb.AppendLine("[READ_FILE: relative_path/filename.ext]");
                sb.AppendLine("IMPORTANT: ALL paths are relative to the workspace root. NEVER prefix paths with the repo name or the #tag (the repo's README is simply README.md, not repo/README.md).");
                sb.AppendLine("You can read several files in ONE response by outputting several [READ_FILE: ...] tags (max 5 per response). Large files are truncated.");
                sb.AppendLine("For a large file, read just a part by adding a line range (max 400 lines): [READ_FILE: relative_path/filename.ext | 100-200]. SEARCH_FILES gives you line numbers to aim at.");

                sb.AppendLine($"\n5. LIST FILES IN WORKSPACE ({targetRepoPath}):");
                sb.AppendLine("To see the project's folder/file structure, use this BEFORE guessing file names. Use '.' for the project root, or a relative folder path:");
                sb.AppendLine("[LIST_FILES: .]");
                sb.AppendLine("[LIST_FILES: src/Services]");
                sb.AppendLine("After you see the listing, use READ_FILE to open the files you actually need.");

                sb.AppendLine($"\n6. SEARCH THE WORKSPACE ({targetRepoPath}):");
                sb.AppendLine("To find files by NAME or CONTENT (e.g. 'every file mentioning X', 'where is Y used'), use this. It searches all file names and all text file contents (case-insensitive) and returns matching paths with the matching line. NEVER guess which files contain something - search for it:");
                sb.AppendLine("[SEARCH_FILES: text to find]");
                sb.AppendLine("A directory listing (LIST_FILES) is limited and does not show file contents, so it cannot answer 'which files contain X'.");

                sb.AppendLine("\nWHICH TOOL TO USE (the user may write in any language, e.g. Swedish):");
                sb.AppendLine("- Show the folder structure, or what a folder contains -> LIST_FILES.");
                sb.AppendLine("- 'which files contain / mention / use / have the word X in them', 'list all files with X in them', 'filer med ordet X i sig', 'var används X', 'hitta X' -> SEARCH_FILES with X as the text. NEVER answer these from a LIST_FILES result: a listing only shows names, not contents.");
                sb.AppendLine("- Open one specific file -> READ_FILE.");
                sb.AppendLine("- Change part of an existing file (add, replace or delete code) -> EDIT_FILE.");
                sb.AppendLine("- Create a NEW file -> WRITE_CODE (code) or WRITE_DOC (documentation).");
                sb.AppendLine("- Compile, test or lint the project (verify your work) -> RUN_CHECK.");

                sb.AppendLine($"\n7. EDIT AN EXISTING FILE ({targetRepoPath}):");
                sb.AppendLine("To change part of an existing file use find-and-replace blocks. This is the PREFERRED way to modify code. You may put several FIND/REPLACE pairs in one EDIT_FILE block; they are applied in order, all or nothing.");
                sb.AppendLine("[EDIT_FILE: relative_path/filename.ext]");
                sb.AppendLine("[FIND]");
                sb.AppendLine("exact existing text copied from the file (a few unique lines)");
                sb.AppendLine("[/FIND]");
                sb.AppendLine("[REPLACE]");
                sb.AppendLine("the new text");
                sb.AppendLine("[/REPLACE]");
                sb.AppendLine("[/EDIT_FILE]");

                sb.AppendLine($"\n8. VERIFY YOUR WORK ({targetRepoPath}):");
                sb.AppendLine("To compile or test the project (this runs the project's own build/test commands), use one of:");
                sb.AppendLine("[RUN_CHECK: build]");
                sb.AppendLine("[RUN_CHECK: test]");
                sb.AppendLine("[RUN_CHECK: lint]");
                sb.AppendLine("If the repo has several projects, name one: [RUN_CHECK: build | relative/path/to/Project.sln-or-folder]. Supported: .NET (dotnet build / dotnet test) and Node (npm run build / npm test / npm run lint, only when the script exists). Nothing else can be run. The user may be asked to approve it, and you get the errors back to fix.");

                sb.AppendLine($"\n9. GIT INSPECTION & SAFE LOCAL COMMIT ({targetRepoPath}):");
                sb.AppendLine("To check branch and modified/untracked files: [GIT_STATUS]");
                sb.AppendLine("To inspect uncommitted diffs (whole repo or one file): [GIT_DIFF] or [GIT_DIFF: relative_path/file.cs]");
                sb.AppendLine("To inspect recent commit history: [GIT_LOG: 10]");
                sb.AppendLine("To stage modified files (excluding secrets) and create a LOCAL commit (user confirmation dialog will be shown; NEVER pushes to remote): [GIT_COMMIT: commit message]");

                sb.AppendLine("\nCODING RULES:");
                sb.AppendLine("- LANGUAGE: Follow the [Language Rule] in the system context (match the user's language in Auto mode, or use the configured language), and never use emojis in what you say.");
                sb.AppendLine("- When the user asks you to change, create or save something, your reply MUST contain the tool blocks (or native tool calls) that do it. Announcing it (\"Adding X to Y...\", \"Creating a folder...\") without a tool block does NOTHING - the application only acts on tool blocks.");
                sb.AppendLine("- You MUST read a file with READ_FILE before you edit or overwrite it (use a line range for big files). Edits to files you have not read are rejected. Never guess what a file contains.");
                sb.AppendLine("- FIND must match the file EXACTLY (characters and indentation) and must be unique in the file, so include enough surrounding lines. Never put line numbers or ``` fences inside FIND or REPLACE.");
                sb.AppendLine("- Keep edits small and focused. Do not rewrite whole files, and follow the existing code style and indentation.");
                sb.AppendLine("- To INSERT code, FIND one existing line next to the insertion point and REPLACE it with that same line plus the new code. Never move or repeat the class's or method's own { } braces: an edit that makes the { } unbalanced is rejected.");
                sb.AppendLine("- In C# files, all methods, properties and fields MUST be placed INSIDE the class body before the class's closing '}' brace. NEVER place a method after the class's closing brace (this causes compiler error CS1519/CS0116 and will be rejected). To insert at the end of a class, match the member immediately preceding the closing '}' and place the new method inside.");
                sb.AppendLine("- Use WRITE_CODE only to create NEW files. Existing files larger than 20000 characters cannot be overwritten - use EDIT_FILE.");
                sb.AppendLine("- Do not paste the code again in your normal reply. Briefly say what you changed and why.");
                sb.AppendLine("- If an edit fails you will be told why. Read the file again and retry with corrected FIND text.");
                sb.AppendLine("- Every file you change is backed up automatically.");
                sb.AppendLine("- After you change code, verify it with RUN_CHECK build (and RUN_CHECK test when the project has tests). If it fails, read the errors, fix them with EDIT_FILE and run the check again. Stop after 3 failed attempts and tell the user what is still failing. Never claim that the code builds or that tests pass unless a CHECK RESULT says SUCCEEDED. Skip the check for documentation-only changes.");
                sb.AppendLine("\nEXAMPLE. The user asks: add a method Hello() that returns \"hi\" to Greeter.cs. Your first reply is one short sentence plus the read block:");
                sb.AppendLine("[READ_FILE: Greeter.cs]");
                sb.AppendLine("After the file contents come back, you reply with one short sentence plus the edit and the build check (no code in the sentence):");
                sb.AppendLine("[EDIT_FILE: Greeter.cs]");
                sb.AppendLine("[FIND]");
                sb.AppendLine("    public string Name { get; set; }");
                sb.AppendLine("[/FIND]");
                sb.AppendLine("[REPLACE]");
                sb.AppendLine("    public string Name { get; set; }");
                sb.AppendLine("");
                sb.AppendLine("    public string Hello()");
                sb.AppendLine("    {");
                sb.AppendLine("        return \"hi\";");
                sb.AppendLine("    }");
                sb.AppendLine("[/REPLACE]");
                sb.AppendLine("[/EDIT_FILE]");
                sb.AppendLine("[RUN_CHECK: build]");
                sb.AppendLine("");
                sb.AppendLine("- NEVER claim that you read, created or changed a file unless you output the tool block for it in THIS response. Status lines like *(I edited ...)* or *(I read ...)* are written by the application only - never write them yourself.");

                sb.AppendLine("\nPROTECTED FILES: secrets and credentials (.env files, private keys, certificates, credentials files) and .git internals can NEVER be read or written. Files marked (protected) in a listing are off-limits - do not try to open them. If the user asks for one, explain that it is protected.");
            }

            return sb.ToString();
        }

        public static string ProcessResponse(string response, string activeThread, string targetRepoPath, SlimeBrainManager brainManager, out string followUpPrompt)
        {
            return ProcessResponse(response, activeThread, targetRepoPath, brainManager, out followUpPrompt, out _);
        }

        /// <summary>
        /// Som ovan, men returnerar också RUN_CHECK-begäranden. De körs asynkront av anroparen
        /// (RunCheckRequestsAsync) så att UI-tråden inte fryser under bygget.
        /// </summary>
        public static string ProcessResponse(string response, string activeThread, string targetRepoPath, SlimeBrainManager brainManager, out string followUpPrompt, out List<CheckRequest> checks)
        {
            string cleanResponse = response;
            string localFollowUp = "";
            checks = new List<CheckRequest>();
            int failuresBefore = WriteFailureCount;

            // Verktyg 1 (Spara i hjärnan)
            cleanResponse = ExtractAndExecute(cleanResponse, "[SAVE_NOTE:", "[/SAVE_NOTE]", (filename, content) =>
            {
                if (!brainManager.SaveRepoNote(activeThread, filename, content))
                    return $"\n*(I couldn't save the note {filename}: that path is not allowed 🔒)*\n";
                ModificationCount++;
                return $"\n*(I saved the note: {filename} in my memory! 🧠)*\n";
            });

            // Memory Bank Tool: REMEMBER
            cleanResponse = ExtractAndExecute(cleanResponse, "[REMEMBER:", "[/REMEMBER]", (header, content) =>
            {
                var parts = header.Split('|', StringSplitOptions.TrimEntries);
                string key = parts[0];
                var category = MemoryCategory.Fact;
                if (parts.Length > 1 && Enum.TryParse<MemoryCategory>(parts[1], true, out var parsedCat))
                {
                    category = parsedCat;
                }
                var tags = new List<string>();
                if (parts.Length > 2)
                {
                    tags = parts[2].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
                }

                string? repoTag = activeThread.StartsWith("#") ? activeThread : null;
                var (ok, msg, node) = brainManager.RememberFact(key, content, category, tags, repoTag);
                if (ok && node != null)
                {
                    ModificationCount++;
                    return $"\n*(I saved this memory in my memory bank: {node.Key}! 🧠)*\n";
                }
                return $"\n*(I couldn't save memory '{key}': {msg} 🔒)*\n";
            });

            // Memory Bank Tool: CONNECT_MEMORY
            cleanResponse = Regex.Replace(cleanResponse, @"\[CONNECT_MEMORY:\s*([^\]\->]+?)\s*->\s*([^\]\->]+?)\s*->\s*([^\]]+?)\]", m =>
            {
                string from = m.Groups[1].Value.Trim();
                string rel = m.Groups[2].Value.Trim();
                string to = m.Groups[3].Value.Trim();
                var (ok, msg) = brainManager.ConnectMemories(from, to, rel);
                if (ok)
                {
                    ModificationCount++;
                    return $"\n*(I linked memories: {from} -> {rel} -> {to} in my memory network! 🧠)*\n";
                }
                return $"\n*(I couldn't link memories: {msg} 🔒)*\n";
            }, RegexOptions.IgnoreCase);

            // Google Calendar Tool: ADD_CALENDAR (single-pass so document order is preserved for both single-line and block forms)
            cleanResponse = Regex.Replace(
                cleanResponse,
                @"\[ADD_CALENDAR:\s*([^\]]+)\](?:\s*\r?\n((?:(?!\[ADD_CALENDAR:)[\s\S])*?)\[/ADD_CALENDAR\])?",
                m =>
                {
                    string? body = m.Groups[2].Success ? m.Groups[2].Value : null;
                    var req = ParseCalendarEventRequest(m.Groups[1].Value.Trim(), body);
                    lock (PendingCalendarEvents) { PendingCalendarEvents.Add(req); }
                    if (req.ParseError == null)
                    {
                        ModificationCount++;
                        string line = $"*(Scheduling \"{req.Title}\" in Google Calendar... 📅)*";
                        AddActivity(line);
                        return $"\n{line}\n";
                    }
                    return $"\n*(I couldn't schedule that calendar event: {req.ParseError})*\n";
                },
                RegexOptions.IgnoreCase);

            // Google Calendar Tool: MOVE_CALENDAR (moves or updates an existing event's start time)
            cleanResponse = Regex.Replace(
                cleanResponse,
                @"\[MOVE_CALENDAR:\s*([^\]]+)\]",
                m =>
                {
                    var req = ParseCalendarEventRequest(m.Groups[1].Value.Trim(), null) with { IsMove = true };
                    lock (PendingCalendarEvents) { PendingCalendarEvents.Add(req); }
                    if (req.ParseError == null)
                    {
                        ModificationCount++;
                        string line = $"*(Moving \"{req.Title}\" in Google Calendar... 📅)*";
                        AddActivity(line);
                        return $"\n{line}\n";
                    }
                    return $"\n*(I couldn't move that calendar event: {req.ParseError})*\n";
                },
                RegexOptions.IgnoreCase);

            // Google Calendar Tool: DELETE_CALENDAR (cancels/removes an existing event)
            cleanResponse = Regex.Replace(
                cleanResponse,
                @"\[DELETE_CALENDAR:\s*([^\]]+)\]",
                m =>
                {
                    var req = ParseDeleteCalendarRequest(m.Groups[1].Value.Trim());
                    lock (PendingCalendarEvents) { PendingCalendarEvents.Add(req); }
                    if (req.ParseError == null)
                    {
                        ModificationCount++;
                        string line = $"*(Cancelling \"{req.Title}\" in Google Calendar... 📅)*";
                        AddActivity(line);
                        return $"\n{line}\n";
                    }
                    return $"\n*(I couldn't cancel that calendar event: {req.ParseError})*\n";
                },
                RegexOptions.IgnoreCase);

            // Persistent Reminder Tool: REMIND_ME
            cleanResponse = Regex.Replace(
                cleanResponse,
                @"\[REMIND_ME:\s*([^\]]+)\]",
                m =>
                {
                    var parts = m.Groups[1].Value.Split('|', 2, StringSplitOptions.TrimEntries);
                    string whenPart = parts.Length >= 1 ? parts[0] : "";
                    string msgPart = parts.Length >= 2 && !string.IsNullOrWhiteSpace(parts[1]) ? parts[1] : "Reminder";
                    if (string.IsNullOrWhiteSpace(whenPart))
                    {
                        return "\n*(I couldn't set that reminder: use [REMIND_ME: when | optional message] ❌)*\n";
                    }
                    var (ok, msg, reminder) = brainManager.AddReminder(whenPart, msgPart, activeThread);
                    if (ok && reminder != null)
                    {
                        ModificationCount++;
                        string line = $"*(I set a reminder for {reminder.DueAt:yyyy-MM-dd HH:mm}: \"{reminder.Message}\" ⏰)*";
                        AddActivity(line);
                        return $"\n{line}\n";
                    }
                    return $"\n*(I couldn't set that reminder: {msg} ❌)*\n";
                },
                RegexOptions.IgnoreCase);

            // List Active Reminders Tool: LIST_REMINDERS
            cleanResponse = Regex.Replace(
                cleanResponse,
                @"\[LIST_REMINDERS(?::\s*[^\]]*)?\]",
                _ =>
                {
                    var active = brainManager.GetActiveReminders();
                    if (active.Count == 0)
                    {
                        localFollowUp += "\n[ACTIVE REMINDERS]\nNo active reminders scheduled.\n";
                    }
                    else
                    {
                        var sbRem = new System.Text.StringBuilder();
                        sbRem.AppendLine($"\n[ACTIVE REMINDERS ({active.Count})]");
                        foreach (var r in active)
                        {
                            sbRem.AppendLine($"- [{r.DueAt:yyyy-MM-dd HH:mm}] {r.Message} ({r.ThreadId})");
                        }
                        localFollowUp += sbRem.ToString();
                    }
                    return "\n*(I'm looking at your active reminders... ⏰)*\n";
                },
                RegexOptions.IgnoreCase);

            // Recurring Scheduled Task Tool: SCHEDULE_TASK
            cleanResponse = Regex.Replace(
                cleanResponse,
                @"\[SCHEDULE_TASK:\s*([^\]]+)\]",
                m =>
                {
                    var parts = m.Groups[1].Value.Split('|', 3, StringSplitOptions.TrimEntries);
                    string schedulePart = parts.Length >= 1 ? parts[0] : "";
                    string namePart = parts.Length == 3 ? parts[1] : "";
                    string promptPart = parts.Length == 3 ? parts[2] : (parts.Length == 2 ? parts[1] : "");

                    if (string.IsNullOrWhiteSpace(schedulePart) || string.IsNullOrWhiteSpace(promptPart))
                    {
                        return "\n*(I couldn't schedule that task: use [SCHEDULE_TASK: schedule | name | prompt] ❌)*\n";
                    }

                    var (ok, msg, task) = brainManager.AddScheduledTask(schedulePart, promptPart, namePart, activeThread);
                    if (ok && task != null)
                    {
                        ModificationCount++;
                        string line = $"*(I scheduled \"{task.Name}\" ({task.Schedule}, next run {task.NextRunAt:yyyy-MM-dd HH:mm}) ⏰)*";
                        AddActivity(line);
                        return $"\n{line}\n";
                    }
                    return $"\n*(I couldn't schedule that task: {msg} ❌)*\n";
                },
                RegexOptions.IgnoreCase);

            // List Scheduled Tasks Tool: LIST_SCHEDULED_TASKS
            cleanResponse = Regex.Replace(
                cleanResponse,
                @"\[LIST_SCHEDULED_TASKS(?::\s*[^\]]*)?\]",
                _ =>
                {
                    var tasks = brainManager.GetScheduledTasks();
                    if (tasks.Count == 0)
                    {
                        localFollowUp += "\n[SCHEDULED TASKS]\nNo recurring scheduled tasks configured.\n";
                    }
                    else
                    {
                        var sbTasks = new System.Text.StringBuilder();
                        sbTasks.AppendLine($"\n[SCHEDULED TASKS ({tasks.Count})]");
                        foreach (var t in tasks)
                        {
                            string state = t.Enabled ? "enabled" : "disabled";
                            sbTasks.AppendLine($"- [{t.Id}] \"{t.Name}\" ({t.Schedule}, {state}, next: {t.NextRunAt:yyyy-MM-dd HH:mm}, thread: {t.ThreadId}) -> {t.Prompt}");
                        }
                        localFollowUp += sbTasks.ToString();
                    }
                    return "\n*(I'm checking your scheduled tasks... ⏰)*\n";
                },
                RegexOptions.IgnoreCase);

            // Delete Scheduled Task Tool: DELETE_SCHEDULED_TASK
            cleanResponse = Regex.Replace(
                cleanResponse,
                @"\[DELETE_SCHEDULED_TASK:\s*([^\]]+)\]",
                m =>
                {
                    var (ok, msg) = brainManager.DeleteScheduledTask(m.Groups[1].Value.Trim());
                    if (ok)
                    {
                        ModificationCount++;
                        string line = $"*(I removed scheduled task: {msg} ⏰)*";
                        AddActivity(line);
                        return $"\n{line}\n";
                    }
                    return $"\n*(I couldn't delete that scheduled task: {msg} ❌)*\n";
                },
                RegexOptions.IgnoreCase);

            // Event-Driven Automation Rules (#17): CREATE_RULE / LIST_RULES / DELETE_RULE
            cleanResponse = Regex.Replace(
                cleanResponse,
                @"\[CREATE_RULE:\s*([^\]]+)\]",
                m =>
                {
                    if (CurrentRuleEngine == null) return "\n*(Automation rule engine is not active.)*\n";
                    var parts = m.Groups[1].Value.Split('|', 5);
                    string trigger = parts.Length > 0 ? parts[0].Trim() : "";
                    string filter = parts.Length > 1 ? parts[1].Trim() : "";
                    string name = parts.Length > 2 ? parts[2].Trim() : "";
                    int cooldown = parts.Length > 3 && int.TryParse(parts[3].Trim(), out int cd) ? cd : 20;
                    string promptTxt = parts.Length > 4 ? parts[4].Trim() : "";

                    var (ok, msg, _) = CurrentRuleEngine.AddRule(trigger, name, promptTxt, filter, activeThread, cooldown);
                    if (ok)
                    {
                        ModificationCount++;
                        string line = $"*(I created automation rule: {msg} ⚡)*";
                        AddActivity(line);
                        return $"\n{line}\n";
                    }
                    return $"\n*(Could not create rule: {msg} ❌)*\n";
                },
                RegexOptions.IgnoreCase);

            if (Regex.IsMatch(cleanResponse, @"\[LIST_RULES\]", RegexOptions.IgnoreCase))
            {
                cleanResponse = Regex.Replace(cleanResponse, @"\[LIST_RULES\]", "", RegexOptions.IgnoreCase);
                var rules = CurrentRuleEngine?.ListRules() ?? [];
                var rsb = new System.Text.StringBuilder("\n[AUTOMATION RULES]\n");
                if (rules.Count == 0)
                {
                    rsb.AppendLine("No event-driven automation rules configured yet.");
                }
                else
                {
                    foreach (var r in rules)
                    {
                        string filterPart = string.IsNullOrWhiteSpace(r.Filter) ? "" : $" | filter='{r.Filter}'";
                        rsb.AppendLine($"- {r.Id} [{(r.Enabled ? "ON" : "OFF")}] {r.Name}: on `{r.Trigger}`{filterPart} (cooldown {r.CooldownMinutes}m, runs {r.TriggerCount}) -> {r.PromptOrSkill}");
                    }
                }
                localFollowUp += rsb.ToString();
            }

            cleanResponse = Regex.Replace(
                cleanResponse,
                @"\[DELETE_RULE:\s*([^\]]+)\]",
                m =>
                {
                    if (CurrentRuleEngine == null) return "\n*(Automation rule engine is not active.)*\n";
                    string target = m.Groups[1].Value.Trim();
                    if (CurrentRuleEngine.DeleteRule(target))
                    {
                        ModificationCount++;
                        string line = $"*(I deleted automation rule `{target}` ⚡)*";
                        AddActivity(line);
                        return $"\n{line}\n";
                    }
                    return $"\n*(No automation rule matching `{target}` was found ❌)*\n";
                },
                RegexOptions.IgnoreCase);

            // Local Activity Timeline & OCR Query Tool (#11): QUERY_TIMELINE
            cleanResponse = Regex.Replace(
                cleanResponse,
                @"\[QUERY_TIMELINE:\s*([^\]]*)\]",
                m =>
                {
                    if (CurrentTimelineService == null)
                    {
                        localFollowUp += "\n[ACTIVITY TIMELINE]\nActivity timeline service is not initialized.\n";
                        return "\n*(Activity timeline is unavailable.)*\n";
                    }
                    var parts = m.Groups[1].Value.Split('|', 3);
                    string fromSpec = parts.Length > 0 ? parts[0].Trim() : "today";
                    string toSpec = parts.Length > 1 ? parts[1].Trim() : "";
                    string q = parts.Length > 2 ? parts[2].Trim() : "";
                    localFollowUp += "\n" + CurrentTimelineService.BuildFormattedReport(fromSpec, toSpec, q) + "\n";
                    return "\n*(I'm checking your local activity timeline... 🕒)*\n";
                },
                RegexOptions.IgnoreCase);

            // Gmail Integration (#16): SEARCH_EMAILS / READ_EMAIL / CREATE_EMAIL_DRAFT
            cleanResponse = Regex.Replace(
                cleanResponse,
                @"\[SEARCH_EMAILS:\s*([^\]]*)\]",
                m =>
                {
                    var s = SlimeSettings.Load();
                    if (!s.GmailEnabled)
                    {
                        localFollowUp += "\n[GMAIL]\nGmail integration is disabled. Enable it via Settings -> Integrations or `/gmail on`.\n";
                        return "\n*(Gmail integration is currently disabled. Enable it with `/gmail on`.)*\n";
                    }
                    if (CurrentGmailService == null || !GmailService.HasCredentialsFile())
                    {
                        localFollowUp += "\n[GMAIL]\nGoogle credentials.json was not found next to SlimeHelper.\n";
                        return "\n*(Gmail requires Google OAuth credentials.json.)*\n";
                    }
                    var parts = m.Groups[1].Value.Split('|', 2);
                    int maxRes = parts.Length > 0 && int.TryParse(parts[0].Trim(), out int parsedMax) ? parsedMax : 8;
                    string query = parts.Length > 1 ? parts[1].Trim() : "";
                    try
                    {
                        var emails = Task.Run(() => CurrentGmailService.SearchEmailsAsync(query, maxRes)).GetAwaiter().GetResult();
                        var gsb = new System.Text.StringBuilder($"\n[GMAIL SEARCH: \"{query}\" ({emails.Count} results)]\n");
                        if (emails.Count == 0)
                        {
                            gsb.AppendLine("No matching emails found.");
                        }
                        else
                        {
                            foreach (var e in emails)
                            {
                                gsb.AppendLine($"- ID: `{e.Id}` | Thread: `{e.ThreadId}` | Date: {e.Date} | From: {e.From} | Subject: {e.Subject}\n  Snippet: {e.Snippet}");
                            }
                        }
                        localFollowUp += gsb.ToString();
                        return "\n*(I'm searching your Gmail inbox... 📧)*\n";
                    }
                    catch (Exception ex)
                    {
                        localFollowUp += $"\n[GMAIL ERROR]\n{ex.Message}\n";
                        return "\n*(Couldn't search Gmail ❌)*\n";
                    }
                },
                RegexOptions.IgnoreCase);

            cleanResponse = Regex.Replace(
                cleanResponse,
                @"\[READ_EMAIL:\s*([^\]]+)\]",
                m =>
                {
                    var s = SlimeSettings.Load();
                    if (!s.GmailEnabled)
                    {
                        localFollowUp += "\n[GMAIL]\nGmail integration is disabled. Enable it via `/gmail on`.\n";
                        return "\n*(Gmail integration is currently disabled.)*\n";
                    }
                    if (CurrentGmailService == null)
                    {
                        localFollowUp += "\n[GMAIL]\nGmail service is unavailable.\n";
                        return "\n*(Gmail service unavailable.)*\n";
                    }
                    string msgId = m.Groups[1].Value.Trim();
                    try
                    {
                        var email = Task.Run(() => CurrentGmailService.ReadEmailAsync(msgId)).GetAwaiter().GetResult();
                        if (email == null)
                        {
                            localFollowUp += $"\n[GMAIL]\nEmail `{msgId}` not found.\n";
                        }
                        else
                        {
                            localFollowUp += $"\n[GMAIL MESSAGE `{email.Id}` (Thread `{email.ThreadId}`)]\n" +
                                             $"From: {email.From}\nTo: {email.To}\nDate: {email.Date}\nSubject: {email.Subject}\n\n{email.BodyText}\n";
                        }
                        return "\n*(I'm reading that email... 📩)*\n";
                    }
                    catch (Exception ex)
                    {
                        localFollowUp += $"\n[GMAIL ERROR]\n{ex.Message}\n";
                        return "\n*(Couldn't read email ❌)*\n";
                    }
                },
                RegexOptions.IgnoreCase);

            cleanResponse = Regex.Replace(
                cleanResponse,
                @"\[CREATE_EMAIL_DRAFT:\s*([^\]]+)\]",
                m =>
                {
                    var s = SlimeSettings.Load();
                    if (!s.GmailEnabled)
                    {
                        localFollowUp += "\n[GMAIL]\nGmail integration is disabled. Enable it via `/gmail on`.\n";
                        return "\n*(Gmail integration is currently disabled.)*\n";
                    }
                    if (CurrentGmailService == null)
                    {
                        localFollowUp += "\n[GMAIL]\nGmail service is unavailable.\n";
                        return "\n*(Gmail service unavailable.)*\n";
                    }
                    var parts = m.Groups[1].Value.Split('|', 4);
                    string to = parts.Length > 0 ? parts[0].Trim() : "";
                    string subj = parts.Length > 1 ? parts[1].Trim() : "";
                    string threadId = parts.Length > 2 ? parts[2].Trim() : "";
                    string bodyB64 = parts.Length > 3 ? parts[3].Trim() : "";
                    string body = "";
                    try { body = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(bodyB64)); }
                    catch { body = bodyB64; }

                    string preview = body.Length > 500 ? body[..497] + "..." : body;
                    bool allowed = false;
                    try
                    {
                        allowed = ConfirmRun?.Invoke(
                            "Create Gmail Draft",
                            $"Save a draft in your Gmail Drafts folder (will NOT send automatically):\n\nTo: {to}\nSubject: {subj}\n\n{preview}") ?? false;
                    }
                    catch { allowed = false; }

                    if (!allowed)
                    {
                        localFollowUp += "\n[GMAIL DRAFT CANCELLED]\nUser declined creating the Gmail draft.\n";
                        return "\n*(Cancelled Gmail draft creation.)*\n";
                    }

                    try
                    {
                        var (ok, _, msg) = Task.Run(() => CurrentGmailService.CreateDraftAsync(to, subj, body, threadId)).GetAwaiter().GetResult();
                        if (ok)
                        {
                            ModificationCount++;
                            AddActivity($"📧 {msg}");
                            localFollowUp += $"\n[GMAIL DRAFT CREATED]\n{msg}\n";
                            return $"\n*(Saved Gmail draft to {to} 📧)*\n";
                        }
                        localFollowUp += $"\n[GMAIL DRAFT ERROR]\n{msg}\n";
                        return "\n*(Failed to create Gmail draft ❌)*\n";
                    }
                    catch (Exception ex)
                    {
                        localFollowUp += $"\n[GMAIL ERROR]\n{ex.Message}\n";
                        return "\n*(Failed to create Gmail draft ❌)*\n";
                    }
                },
                RegexOptions.IgnoreCase);

            // On-Demand Screen Capture Tool: CAPTURE_SCREEN
            cleanResponse = Regex.Replace(
                cleanResponse,
                @"\[CAPTURE_SCREEN(?::\s*([^\]]*))?\]",
                m =>
                {
                    string target = m.Groups[1].Success && !string.IsNullOrWhiteSpace(m.Groups[1].Value)
                        ? m.Groups[1].Value.Trim().ToLowerInvariant()
                        : "active_window";
                    if (target != "full_screen") target = "active_window";
                    lock (PendingScreenCaptures)
                    {
                        if (PendingScreenCaptures.Count == 0)
                        {
                            PendingScreenCaptures.Add(target);
                        }
                    }
                    return "\n*(I'm looking at your screen... 🖥️)*\n";
                },
                RegexOptions.IgnoreCase);

            // Two-Way GitHub PR Comment Tool: COMMENT_GH_PR (executed with Human-in-the-Loop approval in MainWindow)
            cleanResponse = Regex.Replace(
                cleanResponse,
                @"\[COMMENT_GH_PR:\s*([^\]]+)\]",
                m =>
                {
                    var parts = m.Groups[1].Value.Split('|', 2, StringSplitOptions.TrimEntries);
                    string prSpec = parts.Length >= 1 ? parts[0] : "";
                    string? repoHint = null;
                    int atIdx = prSpec.IndexOf('@');
                    if (atIdx > 0)
                    {
                        repoHint = prSpec[(atIdx + 1)..].Trim();
                        prSpec = prSpec[..atIdx].Trim();
                    }
                    if (parts.Length < 2 || !int.TryParse(prSpec.TrimStart('#'), out int prNum) || prNum <= 0 || string.IsNullOrWhiteSpace(parts[1]))
                    {
                        return "\n*(I couldn't prepare that PR comment: use [COMMENT_GH_PR: pr_number | body] ❌)*\n";
                    }
                    string body = parts[1].Replace("\\n", "\n");
                    lock (PendingGitHubPrComments)
                    {
                        PendingGitHubPrComments.Add(new GitHubPrCommentRequest(prNum, body, repoHint));
                    }
                    return $"\n*(I'm preparing a comment on PR #{prNum} for your approval... 🐙)*\n";
                },
                RegexOptions.IgnoreCase);

            // Two-Way Slack Send Tool: SEND_SLACK (executed with Human-in-the-Loop approval in MainWindow)
            cleanResponse = Regex.Replace(
                cleanResponse,
                @"\[SEND_SLACK:\s*([^\]]+)\]",
                m =>
                {
                    var parts = m.Groups[1].Value.Split('|', 3, StringSplitOptions.TrimEntries);
                    string channel = parts.Length >= 1 ? parts[0] : "";
                    string? threadTs = parts.Length == 3 ? parts[1] : null;
                    string text = parts.Length == 3 ? parts[2] : (parts.Length == 2 ? parts[1] : "");
                    if (string.IsNullOrWhiteSpace(channel) || string.IsNullOrWhiteSpace(text))
                    {
                        return "\n*(I couldn't prepare that Slack message: use [SEND_SLACK: channel | message] ❌)*\n";
                    }
                    text = text.Replace("\\n", "\n");
                    lock (PendingSlackSends)
                    {
                        PendingSlackSends.Add(new SlackSendRequest(channel, text, threadTs));
                    }
                    return $"\n*(I'm preparing a Slack message to {channel} for your approval... 💬)*\n";
                },
                RegexOptions.IgnoreCase);

            // Safe Direct Local/WSL File Write Tool: WRITE_LOCAL_FILE (single diff-approval dialog, works in any context)
            cleanResponse = Regex.Replace(
                cleanResponse,
                @"\[WRITE_LOCAL_FILE:\s*([^\]]+)\]",
                m =>
                {
                    var parts = m.Groups[1].Value.Split('|', 2, StringSplitOptions.TrimEntries);
                    string rawPath = DecodeUtf8Base64Safe(parts.Length > 0 ? parts[0] : "");
                    string content = DecodeUtf8Base64Safe(parts.Length > 1 ? parts[1] : "");

                    if (!IsSafeAllowedLocalWritePath(rawPath, out string fullPath, out string pathErr))
                    {
                        localFollowUp += $"\n[WRITE_LOCAL_FILE: BLOCKED]\n{pathErr}\n";
                        return $"\n*(I'm not allowed to write that file: {pathErr} 🔒)*\n";
                    }

                    bool existed = File.Exists(fullPath);
                    string oldContent = existed ? (File.ReadAllText(fullPath) ?? "") : "";
                    var diff = LineDiffEngine.ComputeDiff(fullPath, oldContent, content, maxOutputLines: 80);
                    var diffSb = new System.Text.StringBuilder();
                    diffSb.AppendLine(existed ? $"Overwrite file: {fullPath}" : $"Create new file: {fullPath}");
                    diffSb.AppendLine($"Changes: +{diff.AddedCount} / -{diff.RemovedCount} lines\n");
                    foreach (var line in diff.Lines)
                    {
                        diffSb.AppendLine($"{line.Prefix} {line.Text}");
                    }

                    bool allowed = false;
                    try
                    {
                        allowed = ConfirmRun?.Invoke(
                            existed ? $"Update {Path.GetFileName(fullPath)}" : $"Create {Path.GetFileName(fullPath)}",
                            diffSb.ToString().TrimEnd()) ?? false;
                    }
                    catch { allowed = false; }

                    if (!allowed)
                    {
                        localFollowUp += $"\n[WRITE_LOCAL_FILE: DECLINED]\nUser declined writing '{fullPath}'.\n";
                        return $"\n*(Cancelled writing `{Path.GetFileName(fullPath)}`.)*\n";
                    }

                    try
                    {
                        string? dir = Path.GetDirectoryName(fullPath);
                        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                        File.WriteAllText(fullPath, content, new System.Text.UTF8Encoding(false));
                        ModificationCount++;
                        string okMsg = $"✅ {(existed ? "Updated" : "Created")} `{fullPath}` ({content.Length} chars).";
                        AddActivity(okMsg);
                        localFollowUp += $"\n[WRITE_LOCAL_FILE: SUCCESS]\n{okMsg}\n";
                        return $"\n*({okMsg})*\n";
                    }
                    catch (Exception ex)
                    {
                        localFollowUp += $"\n[WRITE_LOCAL_FILE: ERROR]\n{ex.Message}\n";
                        return $"\n*(Failed to write `{Path.GetFileName(fullPath)}`: {ex.Message} ❌)*\n";
                    }
                },
                RegexOptions.IgnoreCase);

            // Controlled Shell Command Tool (Base64-safe for ']', '|', checkboxes, and newlines): RUN_COMMAND_B64
            cleanResponse = Regex.Replace(
                cleanResponse,
                @"\[RUN_COMMAND_B64:\s*([^\]]+)\]",
                m =>
                {
                    var parts = m.Groups[1].Value.Split('|', 2, StringSplitOptions.TrimEntries);
                    string cmd = DecodeUtf8Base64Safe(parts.Length >= 1 ? parts[0] : "");
                    string? reason = parts.Length == 2 ? DecodeUtf8Base64Safe(parts[1]) : null;
                    if (string.IsNullOrWhiteSpace(reason)) reason = null;
                    if (IsForbiddenShellCommand(cmd, out string blockReason))
                    {
                        localFollowUp += $"\n[RUN_COMMAND: BLOCKED]\n{blockReason}\n";
                        return $"\n*(I'm not allowed to run that command: {blockReason} 🔒)*\n";
                    }
                    lock (PendingShellCommands)
                    {
                        PendingShellCommands.Add(new ShellCommandRequest(cmd, reason));
                    }
                    return $"\n*(I'm asking permission to run a terminal command... 💻)*\n";
                },
                RegexOptions.IgnoreCase);

            // Controlled Shell Command Tool (legacy plain text tag): RUN_COMMAND
            cleanResponse = Regex.Replace(
                cleanResponse,
                @"\[RUN_COMMAND:\s*([^\]]+)\]",
                m =>
                {
                    var parts = m.Groups[1].Value.Split('|', 2, StringSplitOptions.TrimEntries);
                    string cmd = parts.Length >= 1 ? parts[0] : "";
                    string? reason = parts.Length == 2 ? parts[1] : null;
                    if (IsForbiddenShellCommand(cmd, out string blockReason))
                    {
                        localFollowUp += $"\n[RUN_COMMAND: BLOCKED]\n{blockReason}\n";
                        return $"\n*(I'm not allowed to run that command: {blockReason} 🔒)*\n";
                    }
                    lock (PendingShellCommands)
                    {
                        PendingShellCommands.Add(new ShellCommandRequest(cmd, reason));
                    }
                    return $"\n*(I'm asking permission to run a terminal command... 💻)*\n";
                },
                RegexOptions.IgnoreCase);

            // On-Demand Markdown Skills: LIST_SKILLS, LOAD_SKILL, SAVE_SKILL
            cleanResponse = Regex.Replace(
                cleanResponse,
                @"\[LIST_SKILLS(?::\s*[^\]]*)?\]",
                _ =>
                {
                    var skills = brainManager.ListSkills();
                    if (skills.Count == 0)
                    {
                        localFollowUp += "\n[SKILLS]\nNo custom skills saved in SlimeBrain/skills/ yet.\n";
                    }
                    else
                    {
                        var sbSkills = new System.Text.StringBuilder();
                        sbSkills.AppendLine($"\n[SKILLS ({skills.Count})]");
                        foreach (var s in skills)
                        {
                            sbSkills.AppendLine($"- {s.Name}: {s.Description}");
                        }
                        localFollowUp += sbSkills.ToString();
                    }
                    return "\n*(I'm checking my skills catalog... 📚)*\n";
                },
                RegexOptions.IgnoreCase);

            cleanResponse = Regex.Replace(
                cleanResponse,
                @"\[LOAD_SKILL:\s*([^\]]+)\]",
                m =>
                {
                    var (found, skillName, content) = brainManager.LoadSkill(m.Groups[1].Value.Trim());
                    localFollowUp += found
                        ? $"\n[SKILL LOADED: {skillName}]\n{content}\n"
                        : $"\n[SKILL NOT FOUND]\n{content}\n";
                    return $"\n*(I'm loading skill \"{skillName}\"... 📚)*\n";
                },
                RegexOptions.IgnoreCase);

            // Safe Local PC File & Folder Search: FIND_ON_PC
            cleanResponse = Regex.Replace(
                cleanResponse,
                @"\[FIND_ON_PC:\s*([^\]]+)\]",
                m =>
                {
                    var parts = m.Groups[1].Value.Split('|', 3, StringSplitOptions.TrimEntries);
                    string query = parts.Length >= 1 ? parts[0] : "";
                    string kind = parts.Length >= 2 && !string.IsNullOrWhiteSpace(parts[1]) ? parts[1].ToLowerInvariant() : "all";
                    string rootArg = parts.Length >= 3 ? parts[2] : "auto";
                    localFollowUp += "\n" + ExecuteFindOnPc(query, kind, rootArg) + "\n";
                    return $"\n*(I'm searching your computer for \"{query}\"... 🔍)*\n";
                },
                RegexOptions.IgnoreCase);

            cleanResponse = Regex.Replace(
                cleanResponse,
                @"\[SAVE_SKILL:\s*([^\]]+)\]\s*([\s\S]*?)\s*\[/SAVE_SKILL\]",
                m =>
                {
                    var headerParts = m.Groups[1].Value.Split('|', 2, StringSplitOptions.TrimEntries);
                    string skillName = headerParts.Length >= 1 ? headerParts[0] : "";
                    string skillDesc = headerParts.Length == 2 ? headerParts[1] : "";
                    string body = m.Groups[2].Value.Trim();
                    var (ok, msg) = brainManager.SaveSkill(skillName, skillDesc, body);
                    if (ok)
                    {
                        ModificationCount++;
                        string line = $"*(I saved skill \"{skillName}\" 📚)*";
                        AddActivity(line);
                        return $"\n{line}\n";
                    }
                    return $"\n*(I couldn't save that skill: {msg} ❌)*\n";
                },
                RegexOptions.IgnoreCase);

            // GitHub Failure Logs Tool: GET_GH_FAILURE
            cleanResponse = Regex.Replace(
                cleanResponse,
                @"\[GET_GH_FAILURE(?::\s*([^\]]*))?\]",
                m =>
                {
                    long? runId = null;
                    string? repoHint = null;
                    if (m.Groups[1].Success)
                    {
                        var parts = m.Groups[1].Value.Split('|', 2, StringSplitOptions.TrimEntries);
                        if (parts.Length > 0 && long.TryParse(parts[0].TrimStart('#'), out long parsedId) && parsedId > 0)
                        {
                            runId = parsedId;
                        }
                        if (parts.Length > 1 && !string.IsNullOrWhiteSpace(parts[1]))
                        {
                            repoHint = parts[1];
                        }
                    }

                    if (GitHubFailureProvider != null && string.IsNullOrWhiteSpace(repoHint))
                    {
                        string? summary = GitHubFailureProvider(runId);
                        localFollowUp += $"\n[GITHUB ACTIONS FAILURE LOGS]\n{(string.IsNullOrWhiteSpace(summary) ? "No failed runs found." : summary)}\n";
                    }
                    else
                    {
                        lock (PendingGitHubQueries) { PendingGitHubQueries.Add(new GitHubQueryRequest("failure", runId, repoHint)); }
                    }
                    return "\n*(I'm fetching the GitHub Actions failure logs... 🐙)*\n";
                },
                RegexOptions.IgnoreCase);

            // GitHub Open Pull Requests Tool: GET_OPEN_PRS
            cleanResponse = Regex.Replace(
                cleanResponse,
                @"\[GET_OPEN_PRS(?::\s*([^\]]*))?\]",
                m =>
                {
                    string? repoHint = m.Groups[1].Success ? m.Groups[1].Value.Trim() : null;
                    if (string.IsNullOrWhiteSpace(repoHint)) repoHint = null;

                    if (GitHubOpenPrsProvider != null && repoHint == null)
                    {
                        string? prs = GitHubOpenPrsProvider();
                        localFollowUp += $"\n[OPEN GITHUB PULL REQUESTS]\n{(string.IsNullOrWhiteSpace(prs) ? "No open pull requests found." : prs)}\n";
                    }
                    else
                    {
                        lock (PendingGitHubQueries) { PendingGitHubQueries.Add(new GitHubQueryRequest("prs", null, repoHint)); }
                    }
                    return "\n*(I'm checking open GitHub Pull Requests... 🐙)*\n";
                },
                RegexOptions.IgnoreCase);

            // Slack Unanswered @Mentions & DMs Tool: GET_SLACK_UNANSWERED / GET_SLACK_MENTIONS
            cleanResponse = Regex.Replace(
                cleanResponse,
                @"\[(?:GET_SLACK_UNANSWERED|GET_SLACK_MENTIONS)(?::\s*([^\]]*))?\]",
                m =>
                {
                    int hours = 72;
                    if (m.Groups[1].Success && int.TryParse(m.Groups[1].Value.Trim(), out int parsedHours) && parsedHours > 0)
                    {
                        hours = Math.Clamp(parsedHours, 1, 336);
                    }

                    if (SlackUnansweredProvider != null)
                    {
                        string? slackSummary = SlackUnansweredProvider(hours);
                        localFollowUp += $"\n[SLACK UNANSWERED @MENTIONS & DMS (Last {hours}h)]\n{(string.IsNullOrWhiteSpace(slackSummary) ? "No unanswered @mentions or DMs found on Slack." : slackSummary)}\n";
                    }
                    else
                    {
                        lock (PendingSlackQueries) { PendingSlackQueries.Add(hours); }
                    }
                    return "\n*(I'm checking your unanswered Slack @mentions and DMs... 💬)*\n";
                },
                RegexOptions.IgnoreCase);

            // Web Search Tool: SEARCH_WEB
            cleanResponse = Regex.Replace(
                cleanResponse,
                @"\[SEARCH_WEB:\s*([^\]]+)\]",
                m =>
                {
                    string q = m.Groups[1].Value.Trim();
                    if (WebSearchProvider != null)
                    {
                        string res = SearchWebSync(q);
                        localFollowUp += $"\n[WEB SEARCH RESULTS FOR \"{q}\"]\n{res}\n";
                    }
                    else
                    {
                        lock (PendingWebQueries) { PendingWebQueries.Add(new WebQueryRequest("search", q)); }
                    }
                    return $"\n*(I searched the web for \"{q}\"... 🌐)*\n";
                },
                RegexOptions.IgnoreCase);

            // Web URL Reader Tool: FETCH_URL
            cleanResponse = Regex.Replace(
                cleanResponse,
                @"\[FETCH_URL:\s*([^\]]+)\]",
                m =>
                {
                    string url = m.Groups[1].Value.Trim();
                    if (WebFetchProvider != null)
                    {
                        string content = FetchUrlContentSync(url);
                        localFollowUp += $"\n[FETCHED URL CONTENT ({url})]\n{content}\n";
                    }
                    else
                    {
                        lock (PendingWebQueries) { PendingWebQueries.Add(new WebQueryRequest("fetch", url)); }
                    }
                    return $"\n*(I'm reading the web page {url}... 🌐)*\n";
                },
                RegexOptions.IgnoreCase);

            // Project & Waiting-On Tracker Tool: ADD_WAITING
            cleanResponse = Regex.Replace(
                cleanResponse,
                @"\[ADD_WAITING:\s*([^\]]+)\]",
                m =>
                {
                    var parts = m.Groups[1].Value.Split('|', 2, StringSplitOptions.TrimEntries);
                    if (parts.Length < 2 || string.IsNullOrWhiteSpace(parts[0]) || string.IsNullOrWhiteSpace(parts[1]))
                    {
                        return "\n*(I couldn't save that Waiting-On item: use [ADD_WAITING: Who/Project | Description] ❌)*\n";
                    }
                    var (ok, msg, item) = brainManager.AddWaitingOn(parts[0], parts[1], activeThread);
                    if (ok && item != null)
                    {
                        ModificationCount++;
                        string line = $"*(I added Waiting-On #{item.Id} ({item.WhoOrProject}): \"{item.Description}\" ⏳)*";
                        AddActivity(line);
                        return $"\n{line}\n";
                    }
                    return $"\n*(I couldn't save that Waiting-On item: {msg} ❌)*\n";
                },
                RegexOptions.IgnoreCase);

            // List Active Waiting-On Items Tool: LIST_WAITING
            cleanResponse = Regex.Replace(
                cleanResponse,
                @"\[LIST_WAITING(?::\s*[^\]]*)?\]",
                _ =>
                {
                    var items = brainManager.GetActiveWaitingOn();
                    if (items.Count == 0)
                    {
                        localFollowUp += "\n[ACTIVE WAITING-ON ITEMS]\nNo active Waiting-On items.\n";
                    }
                    else
                    {
                        var sbW = new System.Text.StringBuilder();
                        sbW.AppendLine($"\n[ACTIVE WAITING-ON ITEMS ({items.Count})]");
                        foreach (var w in items)
                        {
                            int days = Math.Max(0, (int)(DateTimeOffset.Now - w.CreatedAt).TotalDays);
                            sbW.AppendLine($"- [#{w.Id}] {w.WhoOrProject}: {w.Description} (since {w.CreatedAt:yyyy-MM-dd}, {days}d ago)");
                        }
                        localFollowUp += sbW.ToString();
                    }
                    return "\n*(I'm checking your Waiting-On tracker... ⏳)*\n";
                },
                RegexOptions.IgnoreCase);

            // Resolve Waiting-On Item Tool: RESOLVE_WAITING
            cleanResponse = Regex.Replace(
                cleanResponse,
                @"\[RESOLVE_WAITING:\s*([^\]]+)\]",
                m =>
                {
                    string target = m.Groups[1].Value.Trim();
                    var (ok, msg) = brainManager.ResolveWaitingOn(target);
                    if (ok)
                    {
                        ModificationCount++;
                        string line = $"*(I resolved Waiting-On item: {msg} ✅)*";
                        AddActivity(line);
                        return $"\n{line}\n";
                    }
                    return $"\n*(I couldn't resolve Waiting-On '{target}': {msg} ❌)*\n";
                },
                RegexOptions.IgnoreCase);

            // Meeting Secretary Pre-Meeting Cheat Sheet Tool: MEETING_PREP
            cleanResponse = Regex.Replace(
                cleanResponse,
                @"\[MEETING_PREP:\s*([^\]]+)\]",
                m =>
                {
                    string topic = m.Groups[1].Value.Trim();
                    string prep = brainManager.BuildMeetingPrepSummary(topic, CurrentObsidianVaultPath, activeThread);
                    localFollowUp += $"\n[MEETING PREP SUMMARY]\n{prep}\n";
                    return $"\n*(I'm preparing your meeting brief for \"{topic}\"... 📋)*\n";
                },
                RegexOptions.IgnoreCase);

            // Memory Bank Tool: RECALL_MEMORY
            cleanResponse = Regex.Replace(cleanResponse, @"\[RECALL_MEMORY:\s*([^\]]+?)\]", m =>
            {
                string query = m.Groups[1].Value.Trim();
                string? repoTag = activeThread.StartsWith("#") ? activeThread : null;
                var matches = brainManager.FindMemories(query, repoTag, 5);
                if (matches.Count > 0)
                {
                    var sbRecall = new System.Text.StringBuilder();
                    sbRecall.AppendLine($"\n[RECALLED MEMORIES FOR \"{query}\"]");
                    foreach (var node in matches)
                    {
                        sbRecall.AppendLine($"- [{node.Category}] {node.Key}: {node.Content}");
                        foreach (var r in node.Relations)
                        {
                            sbRecall.AppendLine($"  ↳ {r.RelationType} -> {r.TargetKey}");
                        }
                    }
                    localFollowUp += sbRecall.ToString();
                    return $"\n*(I recalled {matches.Count} related memories for '{query}' from my memory bank! 🧠)*\n";
                }
                localFollowUp += $"\n[RECALL_MEMORY: No memories found matching '{query}']\n";
                return $"\n*(I found no memories matching '{query}' in my memory bank 🧠)*\n";
            }, RegexOptions.IgnoreCase);

            // Memory Bank Tool: FORGET_MEMORY
            cleanResponse = Regex.Replace(cleanResponse, @"\[FORGET_MEMORY:\s*([^\]]+?)\]", m =>
            {
                string key = m.Groups[1].Value.Trim();
                var (ok, msg) = brainManager.ForgetMemory(key);
                if (ok)
                {
                    ModificationCount++;
                    return $"\n*(I forgot memory '{key}' from my memory bank! 🧠)*\n";
                }
                return $"\n*(I couldn't forget memory '{key}': {msg} 🔒)*\n";
            }, RegexOptions.IgnoreCase);

            // Google Calendar Read Tool: GET_CALENDAR
            cleanResponse = Regex.Replace(cleanResponse, @"\[GET_CALENDAR(?::\s*([^\]]*))?\]", m =>
            {
                int days = 14;
                if (m.Groups[1].Success && int.TryParse(m.Groups[1].Value.Trim(), out int parsedDays) && parsedDays > 0)
                {
                    days = Math.Clamp(parsedDays, 1, 60);
                }

                if (CalendarSummaryProvider != null)
                {
                    string? summary = CalendarSummaryProvider(days);
                    localFollowUp += $"\n[UPCOMING CALENDAR EVENTS (Next {days} days)]\n{(string.IsNullOrWhiteSpace(summary) ? "No upcoming events found." : summary)}\n";
                }
                else
                {
                    lock (PendingCalendarQueries) { PendingCalendarQueries.Add(days); }
                }

                return $"\n*(I'm looking at your calendar for the next {days} days... 🔍)*\n";
            }, RegexOptions.IgnoreCase);

            // Dynamic Context Tool: GET_TODOS
            cleanResponse = Regex.Replace(cleanResponse, @"\[GET_TODOS(?::\s*[^\]]*)?\]", _ =>
            {
                string[] folders = brainManager.GetTodoScanFolders(activeThread, CurrentObsidianVaultPath);
                var items = NotesManager.ListUnfinishedTodos(folders);
                if (items.Count == 0)
                {
                    localFollowUp += "\n[ACTIVE TO-DO TASKS]\nNo open '- [ ]' To-Do tasks found.\n";
                }
                else
                {
                    var sbTodos = new System.Text.StringBuilder();
                    sbTodos.AppendLine($"\n[ACTIVE TO-DO TASKS ({items.Count} open)]");
                    foreach (var item in items.Take(20))
                    {
                        sbTodos.AppendLine($"{item.Index}. [ ] {item.Text} ({Path.GetFileName(item.FilePath)})");
                    }
                    localFollowUp += sbTodos.ToString();
                }
                return "\n*(I'm looking at your To-Do list... 📝)*\n";
            }, RegexOptions.IgnoreCase);

            // Dynamic Context Tool: GET_DAILY_NOTE
            cleanResponse = Regex.Replace(cleanResponse, @"\[GET_DAILY_NOTE(?::\s*[^\]]*)?\]", _ =>
            {
                string snippet = ObsidianService.GetDailyNoteSnippet(CurrentObsidianVaultPath, 2000);
                if (string.IsNullOrWhiteSpace(snippet))
                {
                    localFollowUp += "\n[TODAY'S DAILY NOTE]\nNo daily note found for today.\n";
                }
                else
                {
                    localFollowUp += $"\n[TODAY'S DAILY NOTE]\n{snippet}\n";
                }
                return "\n*(I'm reading today's daily note... 📖)*\n";
            }, RegexOptions.IgnoreCase);

            // Dynamic Context Tool: SEARCH_NOTES
            cleanResponse = Regex.Replace(cleanResponse, @"\[SEARCH_NOTES:\s*([^\]]+?)\]", m =>
            {
                string query = m.Groups[1].Value.Trim();
                var matches = new List<string>();
                if (!string.IsNullOrWhiteSpace(CurrentObsidianVaultPath) && Directory.Exists(CurrentObsidianVaultPath))
                {
                    matches.AddRange(ObsidianService.SearchVaultContent(CurrentObsidianVaultPath, query, 5));
                }
                string generalNotes = brainManager.GetGeneralNotesFolder();
                if (Directory.Exists(generalNotes))
                {
                    foreach (var hit in ObsidianService.SearchVaultContent(generalNotes, query, 3))
                    {
                        if (!matches.Contains(hit)) matches.Add(hit);
                    }
                }
                if (!activeThread.Equals("General", StringComparison.OrdinalIgnoreCase))
                {
                    string repoBrain = brainManager.GetRepoBrainPath(activeThread);
                    if (!string.IsNullOrEmpty(repoBrain) && Directory.Exists(repoBrain))
                    {
                        foreach (var hit in ObsidianService.SearchVaultContent(repoBrain, query, 3))
                        {
                            if (!matches.Contains(hit)) matches.Add(hit);
                        }
                    }
                }

                if (matches.Count > 0)
                {
                    localFollowUp += $"\n[NOTE SEARCH RESULTS FOR \"{query}\"]\n" + string.Join("\n", matches) + "\n";
                    return $"\n*(I searched your notes for '{query}' and found {matches.Count} matches! 🔍)*\n";
                }

                localFollowUp += $"\n[NOTE SEARCH RESULTS FOR \"{query}\"]\nNo matching notes found.\n";
                return $"\n*(I searched your notes for '{query}' but found no matches 🔍)*\n";
            }, RegexOptions.IgnoreCase);

            // Dynamic Context Tool: GET_DIRTY_REPOS
            cleanResponse = Regex.Replace(cleanResponse, @"\[GET_DIRTY_REPOS(?::\s*[^\]]*)?\]", _ =>
            {
                var dirty = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (!string.IsNullOrWhiteSpace(CurrentReposRootPath) && Directory.Exists(CurrentReposRootPath))
                {
                    foreach (var d in RepoScannerService.ScanDirtyRepos(CurrentReposRootPath)) dirty.Add(d);
                }
                foreach (var kv in brainManager.GetBoundRepos())
                {
                    if (!string.IsNullOrWhiteSpace(kv.Value) && Directory.Exists(Path.Combine(kv.Value, ".git")))
                    {
                        string st = RunReadOnlyGit(kv.Value, "status --porcelain");
                        if (!string.IsNullOrWhiteSpace(st)) dirty.Add($"{kv.Key} ({Path.GetFileName(kv.Value)})");
                    }
                }

                localFollowUp += dirty.Count > 0
                    ? $"\n[UNCOMMITTED REPOSITORIES]\n{string.Join(", ", dirty)}\n"
                    : "\n[UNCOMMITTED REPOSITORIES]\nAll scanned repositories are clean.\n";
                return "\n*(I'm looking at repository status... 📂)*\n";
            }, RegexOptions.IgnoreCase);

            if (!string.IsNullOrEmpty(targetRepoPath))
            {
                // Verktyg 2 (Skriva dokumentation)
                cleanResponse = ExtractAndExecute(cleanResponse, "[WRITE_DOC:", "[/WRITE_DOC]", (filename, content) =>
                {
                    if (!TryWriteFile(targetRepoPath, StripTagPrefix(targetRepoPath, filename, activeThread), content, brainManager, activeThread, out string error))
                    { WriteFailureCount++; return $"\n*(I couldn't write {filename}: {error} 🔒)*\n"; }
                    return $"\n*(I created the documentation {filename} in your project! 📝)*\n";
                });

                // Verktyg 3 (Skriva källkod)
                cleanResponse = ExtractAndExecute(cleanResponse, "[WRITE_CODE:", "[/WRITE_CODE]", (filename, content) =>
                {
                    if (!TryWriteFile(targetRepoPath, StripTagPrefix(targetRepoPath, filename, activeThread), content, brainManager, activeThread, out string error))
                    { WriteFailureCount++; return $"\n*(I couldn't write {filename}: {error} 🔒)*\n"; }
                    return $"\n*(I wrote source code to {filename} in your project! 💻)*\n";
                });

                // Fallback: Om hon hittar på "CREATE_FILE" istället för våra officiella taggar
                cleanResponse = ExtractAndExecute(cleanResponse, "[CREATE_FILE:", "[/CREATE_FILE]", (filename, content) =>
                {
                    if (filename.StartsWith(activeThread, StringComparison.OrdinalIgnoreCase))
                    {
                        filename = filename.Substring(activeThread.Length).Trim('/', '\\');
                    }

                    if (!TryWriteFile(targetRepoPath, filename, content, brainManager, activeThread, out string error))
                    { WriteFailureCount++; return $"\n*(I couldn't write {filename}: {error} 🔒)*\n"; }
                    return $"\n*(I created the file {filename} in your project! 📝)*\n";
                });

                // Tool 5 (List files) - runs before READ_FILE so both can be used in the same response
                cleanResponse = ProcessListFiles(cleanResponse, targetRepoPath, activeThread, ref localFollowUp);

                // Tool 6 (Search files by name and content)
                cleanResponse = ProcessSearchFiles(cleanResponse, targetRepoPath, activeThread, ref localFollowUp);

                // Tool 4 (Read files) - runs before EDIT_FILE so reading and editing in the same response succeeds
                cleanResponse = ProcessReadFiles(cleanResponse, targetRepoPath, activeThread, ref localFollowUp);

                // Safe Read-Only Git Tools: GIT_STATUS, GIT_DIFF, GIT_LOG
                cleanResponse = ProcessGitReadTools(cleanResponse, targetRepoPath, activeThread, ref localFollowUp);

                // Tool 7 (Edit existing file with FIND/REPLACE)
                cleanResponse = ProcessEditFiles(cleanResponse, targetRepoPath, activeThread, brainManager, ref localFollowUp);

                // Tool 8 (Build/test/lint) - run asynchronously by caller, only tags read here
                // If an edit failed in this response, disk code is not what was intended: do not build it
                bool editFailedHere = WriteFailureCount > failuresBefore;
                cleanResponse = ProcessCheckTags(cleanResponse, checks, editFailedHere);
            }

            followUpPrompt = localFollowUp;

            // Allt appen själv skrev i det här svaret (modellens egna påhitt är redan bortrensade) sparas i händelsekedjan
            foreach (Match m in AppStatusLineRegex.Matches(cleanResponse)) AddActivity(m.Value);

            return cleanResponse.Trim();
        }

        // --- Läs-före-ändra: hon får inte ändra eller skriva över en fil hon inte har läst ---

        private static readonly Dictionary<string, DateTime> RecentlyRead = new(StringComparer.OrdinalIgnoreCase);
        private static readonly TimeSpan ReadValidity = TimeSpan.FromMinutes(30);

        private static void MarkRead(string fullPath)
        {
            lock (RecentlyRead) { RecentlyRead[fullPath] = DateTime.UtcNow; }
        }

        private static bool HasReadRecently(string fullPath)
        {
            lock (RecentlyRead)
            {
                return RecentlyRead.TryGetValue(fullPath, out var t) && DateTime.UtcNow - t < ReadValidity;
            }
        }

        // --- Klammerkontroll: en ändring får inte göra { } obalanserade i kodfiler ---

        private static readonly HashSet<string> BraceCheckExtensions = new(StringComparer.OrdinalIgnoreCase)
        {
            ".cs", ".js", ".jsx", ".ts", ".tsx", ".mjs", ".cjs", ".java", ".kt", ".c", ".cpp", ".h", ".hpp",
            ".go", ".rs", ".php", ".swift", ".css", ".scss", ".json"
        };

        /// <summary>
        /// Calculates the net balance of curly braces { - }, ignoring braces inside
        /// comments (single-line // and multi-line /* */), character literals ('{'),
        /// and string literals ("...", @"...", $"", and raw string literals """...""").
        /// </summary>
        private static int BraceBalance(string text)
        {
            if (string.IsNullOrEmpty(text)) return 0;

            int n = 0;
            int len = text.Length;
            int i = 0;

            while (i < len)
            {
                char c = text[i];

                // Single-line comment: // ...
                if (c == '/' && i + 1 < len && text[i + 1] == '/')
                {
                    i += 2;
                    while (i < len && text[i] != '\n') i++;
                    continue;
                }

                // Multi-line comment: /* ... */
                if (c == '/' && i + 1 < len && text[i + 1] == '*')
                {
                    i += 2;
                    while (i + 1 < len && !(text[i] == '*' && text[i + 1] == '/')) i++;
                    if (i + 1 < len) i += 2;
                    else i = len;
                    continue;
                }

                // Character literal: '...'
                if (c == '\'')
                {
                    i++;
                    while (i < len && text[i] != '\'')
                    {
                        if (text[i] == '\\' && i + 1 < len) i += 2;
                        else if (text[i] == '\n') break;
                        else i++;
                    }
                    if (i < len && text[i] == '\'') i++;
                    continue;
                }

                // String literals: raw string literals ("""..."""), verbatim (@"..."),
                // interpolated ($"..."), or standard string literals ("...")
                if (c == '$' || c == '@' || c == '"')
                {
                    int p = i;
                    int dollars = 0;
                    bool hasAt = false;

                    while (p < len && (text[p] == '$' || text[p] == '@'))
                    {
                        if (text[p] == '$') dollars++;
                        else if (text[p] == '@') hasAt = true;
                        p++;
                    }

                    if (p < len && text[p] == '"')
                    {
                        // Check for raw string literals: 3 or more double quotes
                        int quoteCount = 0;
                        while (p + quoteCount < len && text[p + quoteCount] == '"') quoteCount++;

                        if (quoteCount >= 3)
                        {
                            p += quoteCount;
                            while (p < len)
                            {
                                if (text[p] == '"')
                                {
                                    int matchQuotes = 0;
                                    while (p + matchQuotes < len && text[p + matchQuotes] == '"') matchQuotes++;
                                    if (matchQuotes >= quoteCount)
                                    {
                                        p += matchQuotes;
                                        break;
                                    }
                                    p += matchQuotes;
                                }
                                else
                                {
                                    p++;
                                }
                            }
                            i = p;
                            continue;
                        }

                        // Verbatim string literal: @"..." or $@"...""
                        if (hasAt)
                        {
                            p++; // Skip opening quote
                            while (p < len)
                            {
                                if (text[p] == '"')
                                {
                                    if (p + 1 < len && text[p + 1] == '"')
                                    {
                                        p += 2; // Escaped quote ""
                                    }
                                    else
                                    {
                                        p++; // Closing quote
                                        break;
                                    }
                                }
                                else
                                {
                                    p++;
                                }
                            }
                            i = p;
                            continue;
                        }

                        // Regular or interpolated string: "..." or $"..."
                        p++; // Skip opening quote
                        while (p < len)
                        {
                            if (text[p] == '\\' && p + 1 < len)
                            {
                                p += 2; // Skip escaped character
                            }
                            else if (text[p] == '"')
                            {
                                p++; // Closing quote
                                break;
                            }
                            else if (text[p] == '\n')
                            {
                                break;
                            }
                            else
                            {
                                p++;
                            }
                        }
                        i = p;
                        continue;
                    }
                }

                // Template literal (JS/TS): `...`
                if (c == '`')
                {
                    i++;
                    while (i < len)
                    {
                        if (text[i] == '\\' && i + 1 < len) i += 2;
                        else if (text[i] == '`') { i++; break; }
                        else i++;
                    }
                    continue;
                }

                if (c == '{') n++;
                else if (c == '}') n--;

                i++;
            }

            return n;
        }

        /// <summary>
        /// Replaces the contents of comments and string literals with spaces,
        /// preserving line breaks, line numbers, and brace characters outside comments/strings.
        /// </summary>
        public static string StripCommentsAndStrings(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";

            char[] chars = text.ToCharArray();
            int len = chars.Length;
            int i = 0;

            while (i < len)
            {
                char c = chars[i];

                // Single-line comment: // ...
                if (c == '/' && i + 1 < len && chars[i + 1] == '/')
                {
                    chars[i] = ' ';
                    chars[i + 1] = ' ';
                    i += 2;
                    while (i < len && chars[i] != '\n' && chars[i] != '\r')
                    {
                        chars[i] = ' ';
                        i++;
                    }
                    continue;
                }

                // Multi-line comment: /* ... */
                if (c == '/' && i + 1 < len && chars[i + 1] == '*')
                {
                    chars[i] = ' ';
                    chars[i + 1] = ' ';
                    i += 2;
                    while (i + 1 < len && !(chars[i] == '*' && chars[i + 1] == '/'))
                    {
                        if (chars[i] != '\r' && chars[i] != '\n') chars[i] = ' ';
                        i++;
                    }
                    if (i + 1 < len)
                    {
                        chars[i] = ' ';
                        chars[i + 1] = ' ';
                        i += 2;
                    }
                    else if (i < len)
                    {
                        if (chars[i] != '\r' && chars[i] != '\n') chars[i] = ' ';
                        i++;
                    }
                    continue;
                }

                // Character literal: '...'
                if (c == '\'')
                {
                    chars[i] = ' ';
                    i++;
                    while (i < len && chars[i] != '\'')
                    {
                        if (chars[i] == '\\' && i + 1 < len)
                        {
                            chars[i] = ' ';
                            chars[i + 1] = ' ';
                            i += 2;
                        }
                        else if (chars[i] == '\n' || chars[i] == '\r')
                        {
                            break;
                        }
                        else
                        {
                            chars[i] = ' ';
                            i++;
                        }
                    }
                    if (i < len && chars[i] == '\'')
                    {
                        chars[i] = ' ';
                        i++;
                    }
                    continue;
                }

                // String literals: raw string literals ("""..."""), verbatim (@"..."),
                // interpolated ($"..."), or standard string literals ("...")
                if (c == '$' || c == '@' || c == '"')
                {
                    int p = i;
                    bool hasAt = false;

                    while (p < len && (chars[p] == '$' || chars[p] == '@'))
                    {
                        if (chars[p] == '@') hasAt = true;
                        p++;
                    }

                    if (p < len && chars[p] == '"')
                    {
                        // Check for raw string literals: 3 or more double quotes
                        int quoteCount = 0;
                        while (p + quoteCount < len && chars[p + quoteCount] == '"') quoteCount++;

                        if (quoteCount >= 3)
                        {
                            for (int k = i; k < p + quoteCount; k++) chars[k] = ' ';
                            p += quoteCount;
                            while (p < len)
                            {
                                if (chars[p] == '"')
                                {
                                    int matchQuotes = 0;
                                    while (p + matchQuotes < len && chars[p + matchQuotes] == '"') matchQuotes++;
                                    if (matchQuotes >= quoteCount)
                                    {
                                        for (int k = 0; k < matchQuotes; k++) chars[p + k] = ' ';
                                        p += matchQuotes;
                                        break;
                                    }
                                    for (int k = 0; k < matchQuotes; k++) chars[p + k] = ' ';
                                    p += matchQuotes;
                                }
                                else
                                {
                                    if (chars[p] != '\r' && chars[p] != '\n') chars[p] = ' ';
                                    p++;
                                }
                            }
                            i = p;
                            continue;
                        }

                        // Verbatim string literal: @"..." or $@"...""
                        if (hasAt)
                        {
                            for (int k = i; k <= p; k++) chars[k] = ' ';
                            p++;
                            while (p < len)
                            {
                                if (chars[p] == '"')
                                {
                                    if (p + 1 < len && chars[p + 1] == '"')
                                    {
                                        chars[p] = ' ';
                                        chars[p + 1] = ' ';
                                        p += 2;
                                    }
                                    else
                                    {
                                        chars[p] = ' ';
                                        p++;
                                        break;
                                    }
                                }
                                else
                                {
                                    if (chars[p] != '\r' && chars[p] != '\n') chars[p] = ' ';
                                    p++;
                                }
                            }
                            i = p;
                            continue;
                        }

                        // Regular or interpolated string: "..." or $"..."
                        for (int k = i; k <= p; k++) chars[k] = ' ';
                        p++;
                        while (p < len)
                        {
                            if (chars[p] == '\\' && p + 1 < len)
                            {
                                chars[p] = ' ';
                                chars[p + 1] = ' ';
                                p += 2;
                            }
                            else if (chars[p] == '"')
                            {
                                chars[p] = ' ';
                                p++;
                                break;
                            }
                            else if (chars[p] == '\n' || chars[p] == '\r')
                            {
                                break;
                            }
                            else
                            {
                                chars[p] = ' ';
                                p++;
                            }
                        }
                        i = p;
                        continue;
                    }
                }

                i++;
            }

            return new string(chars);
        }

        /// <summary>
        /// Validates that in C# files with a namespace, methods and properties are not declared
        /// directly at namespace scope outside any class, struct, record, or interface.
        /// Returns an error message if a misplaced member is detected, or null if valid.
        /// </summary>
        public static string? CheckCSharpMethodPlacement(string content)
        {
            if (string.IsNullOrWhiteSpace(content)) return null;

            string clean = StripCommentsAndStrings(content);
            if (!Regex.IsMatch(clean, @"\bnamespace\b")) return null;

            bool hasBlockNamespace = Regex.IsMatch(clean, @"\bnamespace\s+[\w\.]+\s*\{");
            int targetDepth = hasBlockNamespace ? 1 : 0;
            int depth = 0;
            string[] lines = clean.Split('\n');
            bool inTypeHeader = false;
            bool inAttribute = false;

            for (int lineIndex = 0; lineIndex < lines.Length; lineIndex++)
            {
                string line = lines[lineIndex].Trim();
                int beforeDepth = depth;

                foreach (char c in line)
                {
                    if (c == '{') depth++;
                    else if (c == '}') depth--;
                }

                if (inAttribute)
                {
                    if (line.Contains("]")) inAttribute = false;
                    continue;
                }

                if (inTypeHeader)
                {
                    if (line.Contains("{") || line.Contains(";")) inTypeHeader = false;
                    continue;
                }

                if (beforeDepth == targetDepth)
                {
                    if (string.IsNullOrEmpty(line)) continue;
                    if (line.StartsWith("using ", StringComparison.Ordinal) ||
                        line.StartsWith("global using ", StringComparison.Ordinal) ||
                        line.StartsWith("#"))
                    {
                        continue;
                    }

                    if (line.StartsWith("["))
                    {
                        if (!line.Contains("]")) inAttribute = true;
                        continue;
                    }

                    if (Regex.IsMatch(line, @"\bnamespace\b")) continue;

                    if (Regex.IsMatch(line, @"\b(?:class|struct|interface|record|enum|delegate)\b"))
                    {
                        if (!line.Contains("{") && !line.Contains(";")) inTypeHeader = true;
                        continue;
                    }

                    // Check for method signatures or members with access modifiers at namespace level
                    bool isMethod = Regex.IsMatch(line, @"\b(?:public|private|protected|internal|static|async|virtual|override|void)\b.*?\w+\s*\([^;{}]*\)\s*(?:\{|=>|$)");
                    bool isMemberWithModifier = Regex.IsMatch(line, @"^\s*(?:public|private|protected|internal)\s+");

                    if (isMethod || isMemberWithModifier)
                    {
                        return $"the edit placed a method or member outside of any class or struct (at line {lineIndex + 1}: '{line}'). " +
                               "In C#, methods and properties MUST be placed INSIDE the class body before the closing '}'. " +
                               "Read the file, check the class closing brace, and place the method inside the class.";
                    }
                }
            }

            return null;
        }

        // --- READ_FILE (flera per svar, med valfritt radintervall) ---

        private static string ProcessReadFiles(string text, string basePath, string activeThread, ref string followUpPrompt)
        {
            const string tagStart = "[READ_FILE:";
            var injected = new List<string>();
            int reads = 0;

            int idx = text.IndexOf(tagStart);
            while (idx != -1)
            {
                int end = text.IndexOf("]", idx);
                if (end == -1) break;

                string filename = text.Substring(idx + tagStart.Length, end - (idx + tagStart.Length)).Trim();
                string tagBlock = text.Substring(idx, (end + 1) - idx);
                string uiMessage;

                // Radintervall: [READ_FILE: path | 100-200]
                string requested = filename;
                int rangeFrom = 0, rangeTo = 0;
                int bar = filename.IndexOf('|');
                if (bar >= 0)
                {
                    requested = filename.Substring(0, bar).Trim();
                    var rm = Regex.Match(filename.Substring(bar + 1), @"(\d+)\s*-\s*(\d+)");
                    if (rm.Success)
                    {
                        int.TryParse(rm.Groups[1].Value, out rangeFrom);
                        int.TryParse(rm.Groups[2].Value, out rangeTo);
                    }
                }
                bool ranged = rangeFrom > 0 && rangeTo >= rangeFrom;

                if (reads >= MaxReadsPerResponse)
                {
                    injected.Add($"[SKIPPED: {requested} - only {MaxReadsPerResponse} files can be read per response. Ask for it again if you still need it.]");
                    uiMessage = $"\n*(I couldn't read {requested} this time - max {MaxReadsPerResponse} files at a time.)*\n";
                }
                else
                {
                    reads++;
                    string stripped = StripTagPrefix(basePath, requested, activeThread);
                    string? directPath = ResolveSafePath(basePath, stripped);
                    string? fullPath = directPath;

                    if (directPath != null && File.Exists(directPath))
                    {
                        fullPath = directPath;
                    }
                    else if (directPath != null)
                    {
                        string? uniqueMatch = FindUniqueMatchingFile(basePath, stripped, out string? ambigMsg);
                        if (ambigMsg != null)
                        {
                            injected.Add($"[AMBIGUOUS FILE: {ambigMsg}]");
                            uiMessage = $"\n*(I tried to read {requested}, but {ambigMsg} ❌)*\n";
                            text = text.Replace(tagBlock, uiMessage);
                            idx = text.IndexOf(tagStart);
                            continue;
                        }
                        if (uniqueMatch != null)
                        {
                            fullPath = uniqueMatch;
                        }
                    }

                    if (fullPath != null && IsSensitivePath(basePath, fullPath))
                    {
                        injected.Add($"[ACCESS DENIED: {requested} is a protected file (secrets/credentials) and cannot be read. Tell the user that it is protected.]");
                        uiMessage = $"\n*(I'm not allowed to read {requested} - protected file 🔒)*\n";
                    }
                    else if (fullPath != null && File.Exists(fullPath))
                    {
                        MarkRead(fullPath);
                        if (directPath != null && !directPath.Equals(fullPath, StringComparison.OrdinalIgnoreCase))
                        {
                            MarkRead(directPath);
                        }
                        string normalized = File.ReadAllText(fullPath).Replace("\r\n", "\n");
                        string[] allLines = normalized.Split('\n');
                        int totalLines = allLines.Length;

                        if (ranged && rangeFrom > totalLines)
                        {
                            injected.Add($"[FILE: {requested}] has only {totalLines} lines, so the requested range {rangeFrom}-{rangeTo} is past the end of the file.");
                            uiMessage = $"\n*(I tried to read lines {rangeFrom}-{rangeTo} of {requested}, but the file only has {totalLines} lines ❌)*\n";
                        }
                        else
                        {
                            string content = normalized;
                            string header = $"[FILE: {requested} ({totalLines} lines)]";
                            string rangeInfo = "";

                            if (ranged)
                            {
                                int a = Math.Max(1, rangeFrom);
                                int b = Math.Min(totalLines, Math.Min(rangeTo, a + MaxReadRangeLines - 1));
                                content = string.Join("\n", allLines.Skip(a - 1).Take(b - a + 1));
                                header = $"[FILE: {requested} (lines {a}-{b} of {totalLines})]";
                                rangeInfo = $" (lines {a}-{b})";
                            }

                            bool truncated = content.Length > MaxReadChars;
                            if (truncated) content = content.Substring(0, MaxReadChars);

                            injected.Add($"{header}\n```\n{content}\n```" +
                                         (truncated ? $"\n(Truncated after {MaxReadChars} characters. The file has {totalLines} lines - read other parts with [READ_FILE: {requested} | start-end]. To change a large file use EDIT_FILE, never rewrite it.)" : ""));
                            uiMessage = $"\n*(I'm reading the file {requested}{rangeInfo}... 📖)*\n";
                        }
                    }
                    else
                    {
                        injected.Add($"[FILE NOT FOUND: {requested} does not exist in {basePath}. Tell the user, or use LIST_FILES to find the right path.]");
                        uiMessage = $"\n*(I tried to read {requested}, but couldn't find it! ❌)*\n";
                    }
                }

                text = text.Replace(tagBlock, uiMessage);
                idx = text.IndexOf(tagStart);
            }

            if (injected.Count > 0)
            {
                string readFollowUp = $"[SYSTEM INJECTION: You asked to read {injected.Count} file(s). Here are the results:]\n\n"
                                      + string.Join("\n\n", injected)
                                      + "\n\nNow continue fulfilling the user's request based on this content.";

                followUpPrompt = string.IsNullOrEmpty(followUpPrompt)
                    ? readFollowUp
                    : followUpPrompt + "\n\n" + readFollowUp;
            }

            return text;
        }

        // --- EDIT_FILE (FIND/REPLACE på befintliga filer) ---

        private static readonly Regex EditBlockRegex =
            new(@"\[EDIT_FILE:\s*(?<path>[^\]\r\n]+?)\s*\](?<body>.*?)\[/EDIT_FILE\]", RegexOptions.Singleline);

        private static readonly Regex FindReplaceRegex =
            new(@"\[FIND\]\r?\n?(?<find>.*?)\r?\n?\[/FIND\]\s*\[REPLACE\]\r?\n?(?<replace>.*?)\r?\n?\[/REPLACE\]", RegexOptions.Singleline);

        private static string ProcessEditFiles(string text, string basePath, string activeThread, SlimeBrainManager brainManager, ref string followUpPrompt)
        {
            var followUps = new List<string>();
            int handled = 0;

            string result = EditBlockRegex.Replace(text, m =>
            {
                string filename = m.Groups["path"].Value.Trim();

                if (handled++ >= MaxEditBlocksPerResponse)
                {
                    followUps.Add($"[SYSTEM INJECTION: EDIT_FILE for {filename} was SKIPPED - only {MaxEditBlocksPerResponse} edit blocks are processed per response. Send it again.]");
                    WriteFailureCount++;
                    return $"\n*(I couldn't edit {filename} this time.)*\n";
                }

                var edits = new List<(string Find, string Replace)>();
                foreach (Match fr in FindReplaceRegex.Matches(m.Groups["body"].Value))
                {
                    edits.Add((fr.Groups["find"].Value, fr.Groups["replace"].Value));
                }

                if (edits.Count == 0)
                {
                    followUps.Add($"[SYSTEM INJECTION: EDIT_FILE for {filename} had no valid [FIND]...[/FIND] followed by [REPLACE]...[/REPLACE], so NOTHING was changed. Use exactly that format.]");
                    WriteFailureCount++;
                    return $"\n*(I tried to edit {filename}, but the format was wrong ❌)*\n";
                }

                string rel = StripTagPrefix(basePath, filename, activeThread);
                if (TryEditFile(basePath, rel, edits, brainManager, activeThread, out string error, out int addedLines, out int removedLines))
                {
                    return $"\n*(I edited {filename}: {edits.Count} change{(edits.Count == 1 ? "" : "s")} (+{addedLines} / -{removedLines} lines) ✏️)*\n";
                }

                followUps.Add($"[SYSTEM INJECTION: EDIT_FILE on {filename} FAILED and NOTHING was changed: {error}. Read the relevant part of the file again (READ_FILE, optionally with a line range) and retry with FIND text copied exactly from the file.]");
                WriteFailureCount++;
                return $"\n*(I couldn't edit {filename}: {error} ❌)*\n";
            });

            if (followUps.Count > 0)
            {
                string combined = string.Join("\n\n", followUps);
                followUpPrompt = string.IsNullOrEmpty(followUpPrompt) ? combined : followUpPrompt + "\n\n" + combined;
            }

            return result;
        }

        public static (int Added, int Removed) ComputeLineDiffStats(string oldText, string newText)
        {
            string[] oldLines = (oldText ?? "").Replace("\r\n", "\n").Split('\n');
            string[] newLines = (newText ?? "").Replace("\r\n", "\n").Split('\n');

            var oldCounts = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var l in oldLines)
            {
                oldCounts[l] = oldCounts.TryGetValue(l, out int c) ? c + 1 : 1;
            }

            int common = 0;
            foreach (var l in newLines)
            {
                if (oldCounts.TryGetValue(l, out int c) && c > 0)
                {
                    common++;
                    oldCounts[l] = c - 1;
                }
            }

            int removed = Math.Max(0, oldLines.Length - common);
            int added = Math.Max(0, newLines.Length - common);
            return (added, removed);
        }

        /// <summary>
        /// Tillämpar FIND/REPLACE på en befintlig fil. Allt eller inget: misslyckas en ändring skrivs ingenting.
        /// Bevarar BOM och radslut (CRLF/LF), och säkerhetskopierar filen först.
        /// </summary>
        private static bool TryEditFile(string basePath, string relative, List<(string Find, string Replace)> edits,
                                        SlimeBrainManager brain, string tag, out string error, out int addedLines, out int removedLines)
        {
            error = "";
            addedLines = 0;
            removedLines = 0;

            string? directPath = ResolveSafePath(basePath, relative);
            if (directPath == null) { error = "the path is outside the project"; return false; }

            string? fullPath = directPath;
            if (!File.Exists(directPath))
            {
                string? uniqueMatch = FindUniqueMatchingFile(basePath, relative, out string? ambigMsg);
                if (ambigMsg != null)
                {
                    error = ambigMsg;
                    return false;
                }
                if (uniqueMatch != null)
                {
                    fullPath = uniqueMatch;
                }
                else
                {
                    error = "the file was not found in the workspace (use SEARCH_FILES to find its location)";
                    return false;
                }
            }

            if (IsNoWritePath(basePath, fullPath)) { error = "protected folder (.git, hooks, etc.)"; return false; }
            if (IsSensitivePath(basePath, fullPath)) { error = "protected file (secrets/keys)"; return false; }
            if (!HasReadRecently(fullPath) && (directPath == null || !HasReadRecently(directPath)))
            {
                error = "you have not read this file yet - read it with READ_FILE first so the FIND text is based on what is actually in it";
                return false;
            }

            try
            {
                byte[] bytes = File.ReadAllBytes(fullPath);
                bool hasBom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
                int skip = hasBom ? 3 : 0;

                string original;
                try
                {
                    original = new System.Text.UTF8Encoding(false, true).GetString(bytes, skip, bytes.Length - skip);
                }
                catch (System.Text.DecoderFallbackException)
                {
                    error = "the file is not UTF-8 and cannot be edited safely";
                    return false;
                }

                bool crlf = original.Contains("\r\n");
                string content = original.Replace("\r\n", "\n");

                for (int i = 0; i < edits.Count; i++)
                {
                    string find = edits[i].Find.Replace("\r\n", "\n");
                    string replacement = edits[i].Replace.Replace("\r\n", "\n");
                    string label = edits.Count > 1 ? $"change {i + 1}: " : "";

                    if (find.Length == 0) { error = label + "FIND is empty"; return false; }

                    int first = content.IndexOf(find, StringComparison.Ordinal);
                    if (first >= 0)
                    {
                        if (content.IndexOf(find, first + 1, StringComparison.Ordinal) >= 0)
                        {
                            error = label + "the FIND text appears in several places - include more surrounding lines so it becomes unique";
                            return false;
                        }

                        content = content.Substring(0, first) + replacement + content.Substring(first + find.Length);
                    }
                    else
                    {
                        // Fallback: line-based whitespace-normalized match
                        string[] contentLines = content.Split('\n');
                        string[] findLines = find.Split('\n');

                        string NormLine(string s) => s.Replace("\t", "    ").TrimEnd();

                        int k = findLines.Length;
                        var matchIndices = new List<int>();

                        for (int start = 0; start <= contentLines.Length - k; start++)
                        {
                            bool matches = true;
                            for (int j = 0; j < k; j++)
                            {
                                if (NormLine(contentLines[start + j]) != NormLine(findLines[j]))
                                {
                                    matches = false;
                                    break;
                                }
                            }
                            if (matches)
                            {
                                matchIndices.Add(start);
                            }
                        }

                        if (matchIndices.Count == 0)
                        {
                            for (int start = 0; start <= contentLines.Length - k; start++)
                            {
                                bool matches = true;
                                for (int j = 0; j < k; j++)
                                {
                                    if (contentLines[start + j].Trim() != findLines[j].Trim())
                                    {
                                        matches = false;
                                        break;
                                    }
                                }
                                if (matches)
                                {
                                    matchIndices.Add(start);
                                }
                            }
                        }

                        if (matchIndices.Count == 0)
                        {
                            error = label + "the FIND text does not match the file exactly (check characters, indentation and line breaks)";
                            return false;
                        }
                        if (matchIndices.Count > 1)
                        {
                            error = label + "the FIND text appears in several places - include more surrounding lines so it becomes unique";
                            return false;
                        }

                        int matchedStart = matchIndices[0];
                        string[] targetLines = contentLines.Skip(matchedStart).Take(k).ToArray();
                        string[] replacementLines = replacement.Split('\n');

                        var adjustedReplacement = AdjustReplacementIndentation(targetLines, findLines, replacementLines);

                        var newContentLines = new List<string>();
                        newContentLines.AddRange(contentLines.Take(matchedStart));
                        newContentLines.AddRange(adjustedReplacement);
                        newContentLines.AddRange(contentLines.Skip(matchedStart + k));

                        content = string.Join("\n", newContentLines);
                    }
                }

                string result = crlf ? content.Replace("\n", "\r\n") : content;
                if (result == original) { error = "the edit would not change anything in the file"; return false; }

                if (BraceCheckExtensions.Contains(Path.GetExtension(fullPath)))
                {
                    int before = BraceBalance(original);
                    int after = BraceBalance(content);
                    if (before != after)
                    {
                        error = $"the edit would unbalance the curly braces {{ }} (net difference {after - before}). " +
                                "Include whole blocks in FIND/REPLACE, and never add a { without its matching }. Do not move or repeat the class's or method's own braces";
                        return false;
                    }
                }

                if (Path.GetExtension(fullPath).Equals(".cs", StringComparison.OrdinalIgnoreCase))
                {
                    string? placementError = CheckCSharpMethodPlacement(content);
                    if (placementError != null)
                    {
                        error = placementError;
                        return false;
                    }
                }

                if (!brain.BackupFile(tag, basePath, fullPath))
                {
                    error = "could not make a backup, so the file was left untouched";
                    return false;
                }

                File.WriteAllText(fullPath, result, new System.Text.UTF8Encoding(hasBom));
                (addedLines, removedLines) = ComputeLineDiffStats(original, content);
                MarkRead(fullPath);
                if (directPath != null && !directPath.Equals(fullPath, StringComparison.OrdinalIgnoreCase))
                {
                    MarkRead(directPath);
                }
                NoteFileChanged(basePath, fullPath);
                ModificationCount++;
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        // --- RUN_CHECK (bygg, test, lint) ---

        public sealed class CheckRequest
        {
            public string Kind { get; set; } = "";
            public string? Target { get; set; }
            public string? Error { get; set; }
        }

        private sealed class CheckPlan
        {
            public string Tool { get; set; } = "";
            public string FileName { get; set; } = "";
            public List<string> Args { get; set; } = new();
            public string WorkDir { get; set; } = "";
            public string Target { get; set; } = "";
            public string Description { get; set; } = "";
        }

        private const int MaxChecksPerResponse = 2;
        private const int CheckTimeoutSeconds = 120;
        private const int CheckOutputMaxChars = 6000;

        private static readonly char[] DirSeps = { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar };

        /// <summary>
        /// Sätts av MainWindow och visar en Ja/Nej-dialog (titel, text). Utan den körs ingenting.
        /// </summary>
        public static Func<string, string, bool>? ConfirmRun { get; set; }

        // Repos där användaren godkänt körning. Godkännandet gäller tills appen startas om,
        // eller tills hon ändrar en byggfil (då frågar vi igen).
        private static readonly HashSet<string> TrustedRepos = new(StringComparer.OrdinalIgnoreCase);
        private static bool _checkRunning;

        private static readonly HashSet<string> BuildDefinitionExtensions = new(StringComparer.OrdinalIgnoreCase)
        {
            ".csproj", ".fsproj", ".vbproj", ".props", ".targets", ".sln", ".slnx", ".proj",
            ".cmd", ".bat", ".ps1", ".sh", ".gradle"
        };

        private static readonly HashSet<string> BuildDefinitionNames = new(StringComparer.OrdinalIgnoreCase)
        {
            "package.json", ".npmrc", "nuget.config", "global.json", "Makefile",
            "Directory.Build.props", "Directory.Build.targets", "Directory.Packages.props"
        };

        private static string NormalizeRepoKey(string basePath) => Path.GetFullPath(basePath).TrimEnd(DirSeps);

        // Ändrar hon en fil som styr bygget/testerna måste användaren godkänna körning igen.
        private static void NoteFileChanged(string basePath, string fullPath)
        {
            string name = Path.GetFileName(fullPath);
            bool isBuildDefinition = BuildDefinitionNames.Contains(name)
                                     || BuildDefinitionExtensions.Contains(Path.GetExtension(name))
                                     || name.Contains(".config.", StringComparison.OrdinalIgnoreCase);
            if (isBuildDefinition)
            {
                lock (TrustedRepos) { TrustedRepos.Remove(NormalizeRepoKey(basePath)); }
            }
        }

        private static readonly Regex RunCheckRegex =
            new(@"\[RUN_CHECK:\s*(?<kind>[A-Za-z_]+)\s*(?:\|\s*(?<target>[^\]\r\n]*?))?\s*\]", RegexOptions.IgnoreCase);

        private static string ProcessCheckTags(string text, List<CheckRequest> checks, bool editFailedInThisReply = false)
        {
            int handled = 0;

            return RunCheckRegex.Replace(text, m =>
            {
                string kind = m.Groups["kind"].Value.ToLowerInvariant();
                string target = m.Groups["target"].Success ? m.Groups["target"].Value.Trim() : "";

                if (editFailedInThisReply)
                {
                    handled++;
                    checks.Add(new CheckRequest
                    {
                        Kind = kind,
                        Error = "an edit or write in this same reply FAILED, so the code on disk is not what you intended and a build would only check the OLD code. Fix the edit first (READ_FILE, then EDIT_FILE), and only then run the check"
                    });
                    return $"\n*(I couldn't run the {kind} check: an edit in the same reply failed ❌)*\n";
                }

                if (handled++ >= MaxChecksPerResponse)
                {
                    checks.Add(new CheckRequest { Kind = kind, Error = $"only {MaxChecksPerResponse} checks can be run per response" });
                    return $"\n*(I couldn't run the {kind} check this time.)*\n";
                }

                if (kind != "build" && kind != "test" && kind != "lint")
                {
                    checks.Add(new CheckRequest { Kind = kind, Error = $"unknown check '{kind}' (use build, test or lint)" });
                    return $"\n*(I couldn't run '{kind}' - unknown check ❌)*\n";
                }

                checks.Add(new CheckRequest { Kind = kind, Target = string.IsNullOrWhiteSpace(target) ? null : target });
                return $"\n*(I'm running the {kind} check... 🔨)*\n";
            });
        }

        /// <summary>
        /// Kör de begärda kontrollerna (asynkront, UI-tråden blockeras inte) och returnerar uppföljningstexten
        /// till modellen med resultatet. Anropas på UI-tråden eftersom bekräftelsedialogen visas där.
        /// </summary>
        public static async Task<string> RunCheckRequestsAsync(List<CheckRequest> requests, string basePath, string activeThread, string existingFollowUp)
        {
            if (requests == null || requests.Count == 0) return existingFollowUp;

            var results = new List<string>();
            foreach (var req in requests)
            {
                string result = await RunSingleCheckAsync(req, basePath, activeThread);
                AddActivity(SummarizeCheckResult(result));
                results.Add(result);
            }

            bool anyFailed = results.Any(r =>
                r.Contains("- FAILED") ||
                r.Contains("- TIMED OUT") ||
                r.Contains("[CHECK RESULT: NOT RUN"));

            string instructionSuffix = anyFailed
                ? "\n\nNow continue fulfilling the user's request. A check FAILED with errors shown above. Read the errors, fix them (READ_FILE, then EDIT_FILE) and run the check again - " +
                  "but stop after 3 failed attempts and tell the user what is still failing. " +
                  "Never claim that the code builds or that tests pass unless a CHECK RESULT says SUCCEEDED."
                : "\n\nAll checks SUCCEEDED! Now continue fulfilling the user's request by confirming to the user that the code builds and changes are verified. Do NOT output [EDIT_FILE] or repeat the changes.";

            string combined = string.Join("\n\n", results) + instructionSuffix;

            return string.IsNullOrEmpty(existingFollowUp) ? combined : existingFollowUp + "\n\n" + combined;
        }

        private static async Task<string> RunSingleCheckAsync(CheckRequest req, string basePath, string activeThread)
        {
            if (req.Error != null) return $"[CHECK RESULT: NOT RUN - {req.Error}]";

            var plan = ResolveCheckPlan(basePath, activeThread, req.Kind, req.Target, out string planError);
            if (plan == null) return $"[CHECK RESULT: NOT RUN ({req.Kind}) - {planError}]";

            string repoKey = NormalizeRepoKey(basePath);
            bool trusted;
            lock (TrustedRepos) { trusted = TrustedRepos.Contains(repoKey); }

            if (!trusted)
            {
                string message = $"Slime wants to run:\n\n    {plan.Description}\n\nin {repoKey}\n\n" +
                                 "This executes code from the repo (build scripts, tests). Allow it?\n\n" +
                                 "Yes = allow, and don't ask again for this repo until Slime restarts or she edits a build file.\n" +
                                 "No = don't run it.";

                bool allowed = false;
                try { allowed = ConfirmRun?.Invoke("Slime wants to run a check", message) ?? false; }
                catch { allowed = false; }

                if (!allowed)
                {
                    return $"[CHECK RESULT: NOT RUN - the user did not approve running \"{plan.Description}\". Tell the user it was not run, and do not try again unless they ask.]";
                }

                lock (TrustedRepos) { TrustedRepos.Add(repoKey); }
            }

            if (_checkRunning) return "[CHECK RESULT: NOT RUN - another check is already running. Try again in a moment.]";

            _checkRunning = true;
            try
            {
                var (exitCode, output, timedOut, seconds) = await RunProcessAsync(plan, CheckTimeoutSeconds);
                string formatted = FormatCheckOutput(plan, req.Kind, output, basePath);

                string status = timedOut
                    ? $"TIMED OUT after {CheckTimeoutSeconds}s (the process was killed)"
                    : exitCode == 0 ? "SUCCEEDED" : $"FAILED (exit code {exitCode})";

                return $"[CHECK RESULT: {plan.Description} - {status} in {seconds:0.0}s]\n```\n{formatted}\n```";
            }
            finally
            {
                _checkRunning = false;
            }
        }

        private static CheckPlan? ResolveCheckPlan(string basePath, string activeThread, string kind, string? target, out string error)
        {
            error = "";
            string root = NormalizeRepoKey(basePath);
            List<CheckPlan> plans;

            if (!string.IsNullOrWhiteSpace(target))
            {
                string? full = ResolveSafePath(basePath, StripTagPrefix(basePath, target, activeThread));
                if (full == null) { error = "the target is outside the project"; return null; }

                if (File.Exists(full))
                {
                    string name = Path.GetFileName(full);
                    string ext = Path.GetExtension(full).ToLowerInvariant();
                    plans = new List<CheckPlan>();

                    if (ext is ".sln" or ".slnx" or ".csproj" or ".fsproj" or ".vbproj")
                    {
                        if (kind == "lint") { error = "lint is only available for package.json projects"; return null; }
                        plans.Add(DotnetPlan(kind, full, root));
                    }
                    else if (name.Equals("package.json", StringComparison.OrdinalIgnoreCase))
                    {
                        if (!PackageHasScript(full, kind)) { error = $"that package.json has no \"{kind}\" script"; return null; }
                        plans.Add(NodePlan(kind, full, root));
                    }
                    else
                    {
                        error = "the target must be a .sln/.slnx/.csproj file, a package.json, or a folder";
                        return null;
                    }
                }
                else if (Directory.Exists(full))
                {
                    plans = DiscoverPlans(full, root, kind);
                }
                else
                {
                    error = $"the target '{target}' does not exist";
                    return null;
                }
            }
            else
            {
                plans = DiscoverPlans(root, root, kind);
            }

            if (plans.Count == 0)
            {
                error = $"no {kind} command found. Supported: .NET solutions/projects (dotnet build/test) and package.json scripts (npm run build / npm test / npm run lint)";
                return null;
            }
            if (plans.Count > 1)
            {
                error = "several possible targets: " + string.Join("; ", plans.Select(p => p.Target)) +
                        $". Name one with [RUN_CHECK: {kind} | relative/path]";
                return null;
            }

            return plans[0];
        }

        private static List<CheckPlan> DiscoverPlans(string searchRoot, string repoRoot, string kind)
        {
            var plans = new List<CheckPlan>();

            // .NET
            if (kind == "build" || kind == "test")
            {
                var solutions = EnumerateFilesLimited(searchRoot, 3, n => n.EndsWith(".sln", StringComparison.OrdinalIgnoreCase)
                                                                             || n.EndsWith(".slnx", StringComparison.OrdinalIgnoreCase));
                var projects = EnumerateFilesLimited(searchRoot, 4, n => n.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)
                                                                           || n.EndsWith(".fsproj", StringComparison.OrdinalIgnoreCase)
                                                                           || n.EndsWith(".vbproj", StringComparison.OrdinalIgnoreCase));

                if (kind == "build")
                {
                    foreach (var t in solutions.Count > 0 ? solutions : projects) plans.Add(DotnetPlan("build", t, repoRoot));
                }
                else
                {
                    // Utan testprojekt finns inget att köra (annars skulle "dotnet test" lura henne att allt gått bra)
                    var testProjects = projects.Where(IsTestProject).ToList();
                    if (testProjects.Count > 0)
                    {
                        foreach (var t in solutions.Count > 0 ? solutions : testProjects) plans.Add(DotnetPlan("test", t, repoRoot));
                    }
                }
            }

            // Node
            var packages = EnumerateFilesLimited(searchRoot, 2, n => n.Equals("package.json", StringComparison.OrdinalIgnoreCase));
            string? rootPackage = packages.FirstOrDefault(pk => string.Equals(Path.GetDirectoryName(pk), searchRoot.TrimEnd(DirSeps), StringComparison.OrdinalIgnoreCase));

            if (rootPackage != null && PackageHasScript(rootPackage, kind))
            {
                plans.Add(NodePlan(kind, rootPackage, repoRoot));
            }
            else
            {
                foreach (var pk in packages)
                {
                    if (pk != rootPackage && PackageHasScript(pk, kind)) plans.Add(NodePlan(kind, pk, repoRoot));
                }
            }

            return plans;
        }

        private static CheckPlan DotnetPlan(string kind, string targetFull, string repoRoot)
        {
            string rel = Path.GetRelativePath(repoRoot, targetFull).Replace('\\', '/');

            // -nodeReuse:false och UseSharedCompilation=false så att inga bakgrundsprocesser blir kvar efter bygget
            var args = new List<string> { kind, targetFull, "--nologo", "-v:q", "-nodeReuse:false", "-p:UseSharedCompilation=false" };
            if (kind == "test")
            {
                args.Add("--logger");
                args.Add("console;verbosity=normal");
            }

            return new CheckPlan
            {
                Tool = "dotnet",
                FileName = "dotnet",
                Args = args,
                WorkDir = Path.GetDirectoryName(targetFull) ?? repoRoot,
                Target = rel,
                Description = $"dotnet {kind} {rel}"
            };
        }

        private static CheckPlan NodePlan(string kind, string packageJsonFull, string repoRoot)
        {
            string dir = Path.GetDirectoryName(packageJsonFull) ?? repoRoot;
            string relDir = Path.GetRelativePath(repoRoot, dir).Replace('\\', '/');
            string where = relDir == "." ? "the repo root" : relDir;

            // På Windows är npm ett .cmd-skript (eller en shim, t.ex. Volta). Att starta "npm.cmd" direkt går inte alltid,
            // men cmd.exe hittar rätt oavsett hur npm är installerat. Argumenten är fasta (kind är redan validerad).
            var npmArgs = kind == "test" ? new List<string> { "test" } : new List<string> { "run", kind };
            bool windows = OperatingSystem.IsWindows();

            return new CheckPlan
            {
                Tool = "npm",
                FileName = windows ? "cmd.exe" : "npm",
                Args = windows ? new List<string> { "/d", "/c", "npm" }.Concat(npmArgs).ToList() : npmArgs,
                WorkDir = dir,
                Target = Path.GetRelativePath(repoRoot, packageJsonFull).Replace('\\', '/'),
                Description = (kind == "test" ? "npm test" : $"npm run {kind}") + $" in {where}"
            };
        }

        private static bool PackageHasScript(string packageJsonPath, string script)
        {
            try
            {
                var options = new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
                using var doc = JsonDocument.Parse(File.ReadAllText(packageJsonPath), options);
                return doc.RootElement.TryGetProperty("scripts", out var scripts)
                       && scripts.ValueKind == JsonValueKind.Object
                       && scripts.TryGetProperty(script, out var value)
                       && value.ValueKind == JsonValueKind.String
                       && !string.IsNullOrWhiteSpace(value.GetString());
            }
            catch
            {
                return false;
            }
        }

        private static bool IsTestProject(string projectPath)
        {
            try
            {
                string text = File.ReadAllText(projectPath);
                return text.Contains("Microsoft.NET.Test.Sdk", StringComparison.OrdinalIgnoreCase)
                       || text.Contains("<IsTestProject>true", StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        private static List<string> EnumerateFilesLimited(string root, int maxDepth, Func<string, bool> fileNameFilter)
        {
            var result = new List<string>();
            var stack = new Stack<(string Dir, int Depth)>();
            stack.Push((root, 0));

            while (stack.Count > 0)
            {
                var (dir, depth) = stack.Pop();

                string[] files;
                string[] subDirs;
                try
                {
                    files = Directory.GetFiles(dir);
                    subDirs = Directory.GetDirectories(dir);
                }
                catch
                {
                    continue;
                }

                foreach (var f in files)
                {
                    if (fileNameFilter(Path.GetFileName(f))) result.Add(f);
                }

                if (depth >= maxDepth) continue;

                foreach (var d in subDirs)
                {
                    if (IsSkippedDir(Path.GetFileName(d)) || IsLink(d)) continue;
                    stack.Push((d, depth + 1));
                }
            }

            result.Sort(StringComparer.OrdinalIgnoreCase);
            return result;
        }

        private static async Task<(int ExitCode, string Output, bool TimedOut, double Seconds)> RunProcessAsync(CheckPlan plan, int timeoutSeconds)
        {
            var psi = new ProcessStartInfo
            {
                FileName = plan.FileName,
                WorkingDirectory = plan.WorkDir,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardOutputEncoding = System.Text.Encoding.UTF8,
                StandardErrorEncoding = System.Text.Encoding.UTF8
            };
            foreach (var a in plan.Args) psi.ArgumentList.Add(a);

            // Icke-interaktivt: inga väntelägen, ingen telemetri, inga bakgrundsprocesser som hänger kvar
            psi.Environment["CI"] = "true";
            psi.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
            psi.Environment["DOTNET_NOLOGO"] = "1";
            psi.Environment["MSBUILDDISABLENODEREUSE"] = "1";

            var sb = new System.Text.StringBuilder();
            var gate = new object();
            const int outputCap = 2_000_000;

            using var process = new Process { StartInfo = psi };
            process.OutputDataReceived += (_, e) => { if (e.Data != null) lock (gate) { if (sb.Length < outputCap) sb.AppendLine(e.Data); } };
            process.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (gate) { if (sb.Length < outputCap) sb.AppendLine(e.Data); } };

            var watch = Stopwatch.StartNew();

            try
            {
                process.Start();
            }
            catch (Exception ex)
            {
                return (-1, $"could not start '{plan.FileName}': {ex.Message}. Is it installed and on PATH?", false, 0);
            }

            try { process.StandardInput.Close(); } catch { } // inget ska vänta på inmatning
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            // Vänta med HasExited i stället för WaitForExit, så att vi inte fastnar på kvarlevande barnprocesser som håller rören öppna
            bool timedOut = false;
            while (!process.HasExited)
            {
                if (watch.Elapsed.TotalSeconds > timeoutSeconds)
                {
                    timedOut = true;
                    try { process.Kill(entireProcessTree: true); } catch { }
                    break;
                }
                await Task.Delay(200);
            }

            await Task.Delay(400); // låt sista utdata hinna komma

            string output;
            lock (gate) { output = sb.ToString(); }

            int exitCode = -1;
            try { if (process.HasExited) exitCode = process.ExitCode; } catch { }

            return (exitCode, output, timedOut, watch.Elapsed.TotalSeconds);
        }

        private static string FormatCheckOutput(CheckPlan plan, string kind, string raw, string basePath)
        {
            string text = (raw ?? "").Replace("\r\n", "\n");

            // Kortare sökvägar: gör dem relativa till repot så att hon kan använda dem direkt i READ_FILE/EDIT_FILE
            string prefix = NormalizeRepoKey(basePath) + Path.DirectorySeparatorChar;
            text = Regex.Replace(text, Regex.Escape(prefix), "", RegexOptions.IgnoreCase);
            text = Regex.Replace(text, Regex.Escape(prefix.Replace('\\', '/')), "", RegexOptions.IgnoreCase);

            var lines = text.Split('\n').Select(l => l.TrimEnd()).Where(l => l.Length > 0).ToList();
            var sb = new System.Text.StringBuilder();
            bool keepEnd = true;

            if (plan.Tool == "dotnet")
            {
                // MSBuild lägger på "[projekt.csproj]" sist på varje rad och rapporterar ofta samma fel flera gånger
                var errors = lines
                    .Where(l => Regex.IsMatch(l, @"\berror\s+[A-Za-z]+\d+"))
                    .Select(l => Regex.Replace(l, @"\s*\[[^\]]+\.(?:csproj|fsproj|vbproj|sln|slnx)\]\s*$", ""))
                    .Distinct()
                    .ToList();
                int warnings = lines.Count(l => Regex.IsMatch(l, @"\bwarning\s+[A-Za-z]+\d+"));

                if (errors.Count > 0)
                {
                    keepEnd = false;
                    sb.AppendLine($"Errors ({errors.Count}):");
                    foreach (var e in errors.Take(30)) sb.AppendLine(e);
                    if (errors.Count > 30) sb.AppendLine($"... (+{errors.Count - 30} more errors)");

                    bool hasOutsideClassError = errors.Any(e =>
                        e.Contains("CS1519") || e.Contains("CS0116") || e.Contains("CS1513") || e.Contains("CS8802"));
                    if (hasOutsideClassError)
                    {
                        sb.AppendLine("\n[DIAGNOSTIC HINT: CS1519/CS0116/CS1513 indicates a method or member was placed OUTSIDE a class body at namespace scope, or a closing brace '}' prematurely closed the class. In C#, all methods and properties MUST be placed INSIDE the class body before the class's closing '}' brace.]");
                    }

                    AppendFailingFileContext(sb, errors, basePath);
                }

                if (warnings > 0) sb.AppendLine($"({warnings} warnings, not shown)");

                if (errors.Count == 0)
                {
                    // Test-sammanfattningen och misslyckade tester ligger sist
                    var tail = lines.Where(l => !Regex.IsMatch(l, @"\bwarning\s+[A-Za-z]+\d+")).TakeLast(80);
                    foreach (var l in tail) sb.AppendLine(l);
                }
            }
            else
            {
                foreach (var l in lines.TakeLast(100)) sb.AppendLine(l);
            }

            string result = sb.ToString().TrimEnd();
            if (result.Length == 0) return "(no output)";

            if (result.Length > CheckOutputMaxChars)
            {
                result = keepEnd
                    ? "... (earlier output omitted)\n" + result.Substring(result.Length - CheckOutputMaxChars)
                    : result.Substring(0, CheckOutputMaxChars) + "\n... (truncated)";
            }

            return result;
        }

        private static void AppendFailingFileContext(System.Text.StringBuilder sb, List<string> errors, string basePath)
        {
            var filesSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var err in errors.Take(3))
            {
                var match = Regex.Match(err, @"^(?<file>[^(:)]+?\.(?:cs|ts|js))\((?<line>\d+)");
                if (!match.Success) continue;

                string rel = match.Groups["file"].Value.Trim().Replace('\\', '/');
                if (!int.TryParse(match.Groups["line"].Value, out int errLine)) errLine = 1;

                if (!filesSeen.Add(rel)) continue;

                string? full = ResolveSafePath(basePath, rel);
                if (full == null && !Path.IsPathRooted(rel))
                {
                    full = FindUniqueMatchingFile(basePath, rel, out _);
                }
                if (full == null || !File.Exists(full)) continue;

                try
                {
                    string[] allLines = File.ReadAllText(full).Replace("\r\n", "\n").Split('\n');
                    sb.AppendLine($"\nCurrent file content on disk for {rel}:");
                    sb.AppendLine("```");

                    int start = 1;
                    int end = allLines.Length;
                    if (allLines.Length > 60)
                    {
                        start = Math.Max(1, errLine - 15);
                        end = Math.Min(allLines.Length, errLine + 15);
                    }

                    for (int i = start; i <= end; i++)
                    {
                        sb.AppendLine($"{i,4}: {allLines[i - 1]}");
                    }
                    if (end < allLines.Length) sb.AppendLine($"... (+{allLines.Length - end} more lines)");
                    sb.AppendLine("```");
                }
                catch
                {
                    // Ignore file read exceptions in diagnostics
                }
            }
        }

        // --- SEARCH_FILES ---

        private static string ProcessSearchFiles(string text, string basePath, string activeThread, ref string followUpPrompt)
        {
            const string tagStart = "[SEARCH_FILES";
            int handled = 0;
            int idx = text.IndexOf(tagStart);

            while (idx != -1 && handled < 3)
            {
                int end = text.IndexOf("]", idx);
                if (end == -1) break;

                string query = text.Substring(idx + tagStart.Length, end - (idx + tagStart.Length))
                                   .TrimStart(':').Trim().Trim('"', '\'', '`');
                if (query.Length > 100) query = query.Substring(0, 100);

                string tagBlock = text.Substring(idx, (end + 1) - idx);
                handled++;

                string followUp;
                string uiMessage;

                if (string.IsNullOrWhiteSpace(query))
                {
                    followUp = "[SYSTEM INJECTION: Your SEARCH_FILES call had no search text. Tell the user, or try again with the text to search for.]";
                    uiMessage = "\n*(I tried to search but forgot what to look for ❌)*\n";
                }
                else
                {
                    string results = SearchWorkspace(basePath, query);
                    followUp = $"[SYSTEM INJECTION: Search results for \"{query}\" in the workspace:]\n\n```\n{results}\n```\n\n" +
                               "Now continue fulfilling the user's request. Show the user the matching files from these results. " +
                               "Use the exact paths shown. If a section ends with '... (+N more)', tell the user that N more exist that you were not shown. Never add entries that are not in the results.";
                    uiMessage = $"\n*(I'm searching the project for \"{query}\"... 🔍)*\n";
                }

                followUpPrompt = string.IsNullOrEmpty(followUpPrompt) ? followUp : followUpPrompt + "\n\n" + followUp;
                text = text.Replace(tagBlock, uiMessage);
                idx = text.IndexOf(tagStart);
            }

            return text;
        }

        private static bool IsSkippedDir(string name)
        {
            return IgnoredDirs.Contains(name)
                   || (name.StartsWith(".") && !name.Equals(".github", StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// Söker i filnamn och textinnehåll (skiftlägesokänsligt). Hoppar över byggmappar, dolda mappar, länkar,
        /// binärfiler, stora filer och skyddade filer (deras innehåll läses aldrig).
        /// </summary>
        private static string SearchWorkspace(string rootPath, string query)
        {
            var nameHits = new List<string>();
            var contentHits = new List<string>();
            int nameTotal = 0, contentTotal = 0, scanned = 0;
            bool scanLimitHit = false;

            var pending = new Stack<string>();
            pending.Push(rootPath);

            while (pending.Count > 0 && !scanLimitHit)
            {
                string dir = pending.Pop();

                string[] files;
                string[] subDirs;
                try
                {
                    files = Directory.GetFiles(dir);
                    subDirs = Directory.GetDirectories(dir);
                }
                catch
                {
                    continue;
                }

                foreach (var f in files.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                {
                    if (++scanned > SearchMaxFilesScanned) { scanLimitHit = true; break; }

                    string name = Path.GetFileName(f);
                    string rel = Path.GetRelativePath(rootPath, f).Replace('\\', '/');
                    bool sensitive = IsSensitiveFileName(name);

                    if (name.Contains(query, StringComparison.OrdinalIgnoreCase))
                    {
                        nameTotal++;
                        if (nameHits.Count < SearchMaxResultsPerKind)
                            nameHits.Add(sensitive ? rel + " (protected)" : rel);
                    }

                    if (sensitive || IsLink(f)) continue;

                    if (TryFindInFile(f, query, out int matches, out List<string> matchLines))
                    {
                        contentTotal++;
                        if (contentHits.Count < SearchMaxResultsPerKind)
                        {
                            var entry = new System.Text.StringBuilder();
                            entry.Append($"{rel} ({matches} match{(matches == 1 ? "" : "es")})");
                            foreach (var ml in matchLines) entry.Append("\n      " + ml);
                            if (matches > matchLines.Count) entry.Append($"\n      ... (+{matches - matchLines.Count} more matches in this file)");
                            contentHits.Add(entry.ToString());
                        }
                    }
                }

                // Läggs på stacken i omvänd ordning så att mapparna besöks i bokstavsordning
                foreach (var d in subDirs.OrderByDescending(x => x, StringComparer.OrdinalIgnoreCase))
                {
                    if (IsSkippedDir(Path.GetFileName(d)) || IsLink(d)) continue;
                    pending.Push(d);
                }
            }

            var sb = new System.Text.StringBuilder();
            string rootName = Path.GetFileName(rootPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            sb.AppendLine($"Search for \"{query}\" in {rootName}/ ({Math.Min(scanned, SearchMaxFilesScanned)} files scanned; build folders, hidden folders, binary files and protected files' contents are skipped)");

            sb.AppendLine();
            sb.AppendLine($"Files whose NAME contains it ({nameTotal}):");
            if (nameHits.Count == 0) sb.AppendLine("  (none)");
            foreach (var h in nameHits) sb.AppendLine("  " + h);
            if (nameTotal > nameHits.Count) sb.AppendLine($"  ... (+{nameTotal - nameHits.Count} more)");

            sb.AppendLine();
            sb.AppendLine($"Files whose CONTENT contains it ({contentTotal}):");
            if (contentHits.Count == 0) sb.AppendLine("  (none)");
            foreach (var h in contentHits) sb.AppendLine("  " + h);
            if (contentTotal > contentHits.Count) sb.AppendLine($"  ... (+{contentTotal - contentHits.Count} more)");

            if (scanLimitHit)
            {
                sb.AppendLine();
                sb.AppendLine($"(The search stopped after {SearchMaxFilesScanned} files. Use a more specific search text to narrow it down.)");
            }

            return sb.ToString().TrimEnd();
        }

        private static bool TryFindInFile(string path, string query, out int matches, out List<string> matchLines)
        {
            matches = 0;
            matchLines = new List<string>();

            try
            {
                if (BinaryExtensions.Contains(Path.GetExtension(path))) return false;

                long length = new FileInfo(path).Length;
                if (length == 0 || length > SearchMaxFileBytes) return false;
                if (LooksBinary(path)) return false;

                int lineNo = 0;
                foreach (var line in File.ReadLines(path))
                {
                    lineNo++;
                    if (!line.Contains(query, StringComparison.OrdinalIgnoreCase)) continue;

                    matches++;
                    if (matchLines.Count < SearchMaxLinesPerFile)
                    {
                        string trimmed = line.Trim();
                        if (trimmed.Length > 100) trimmed = trimmed.Substring(0, 100) + "...";
                        matchLines.Add($"line {lineNo}: {trimmed}");
                    }
                }

                return matches > 0;
            }
            catch
            {
                return false;
            }
        }

        // En fil med NUL-byte i början räknas som binär
        private static bool LooksBinary(string path)
        {
            try
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                byte[] buffer = new byte[4096];
                int read = fs.Read(buffer, 0, buffer.Length);
                for (int i = 0; i < read; i++)
                {
                    if (buffer[i] == 0) return true;
                }
                return false;
            }
            catch
            {
                return true;
            }
        }

        // --- LIST_FILES ---

        private static string ProcessListFiles(string text, string basePath, string activeThread, ref string followUpPrompt)
        {
            int listIndex = text.IndexOf("[LIST_FILES");
            if (listIndex == -1) return text;

            int endIndex = text.IndexOf("]", listIndex);
            if (endIndex == -1) return text;

            // Stödjer både [LIST_FILES: path] och [LIST_FILES]
            string inner = text.Substring(listIndex + "[LIST_FILES".Length, endIndex - (listIndex + "[LIST_FILES".Length));
            string relative = inner.TrimStart(':').Trim();
            if (string.IsNullOrEmpty(relative)) relative = ".";
            else relative = StripTagPrefix(basePath, relative, activeThread);

            string tagBlock = text.Substring(listIndex, (endIndex + 1) - listIndex);
            string? fullPath = ResolveSafePath(basePath, relative);
            string listFollowUp;
            string uiMessage;

            if (fullPath != null && Directory.Exists(fullPath))
            {
                string tree = BuildTree(fullPath);
                listFollowUp = $"[SYSTEM INJECTION: The user asked you to list {relative}. Here is the file tree (build folders and hidden folders are omitted):]\n\n```\n{tree}\n```\n\nNow continue fulfilling the user's request. Use READ_FILE to open specific files if you need their content.";
                uiMessage = $"\n*(I'm looking in the folder {relative}... 📂)*\n";
            }
            else
            {
                listFollowUp = $"[SYSTEM INJECTION: You tried to list {relative}, but that folder does not exist in the workspace. Tell the user.]";
                uiMessage = $"\n*(I tried to list {relative}, but there is no such folder! ❌)*\n";
            }

            followUpPrompt = string.IsNullOrEmpty(followUpPrompt)
                ? listFollowUp
                : followUpPrompt + "\n\n" + listFollowUp;

            return text.Replace(tagBlock, uiMessage);
        }

        private static string BuildTree(string rootPath)
        {
            var sb = new System.Text.StringBuilder();
            int count = 0;
            sb.AppendLine(Path.GetFileName(rootPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)) + "/");
            AppendTree(rootPath, 1, sb, ref count);

            if (count >= ListMaxEntries)
                sb.AppendLine($"... (listing truncated at {ListMaxEntries} entries - list a subfolder to see more)");

            return sb.ToString().TrimEnd();
        }

        private static void AppendTree(string dir, int depth, System.Text.StringBuilder sb, ref int count)
        {
            if (depth > ListMaxDepth || count >= ListMaxEntries) return;

            string indent = new string(' ', depth * 2);

            try
            {
                // Filer först (begränsat per mapp) så att t.ex. README/package.json i roten alltid syns,
                // och så att en mapp med hundratals filer inte äter hela budgeten.
                var files = Directory.GetFiles(dir)
                    .OrderBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase)
                    .ToList();

                foreach (var f in files.Take(ListMaxFilesPerDir))
                {
                    if (count >= ListMaxEntries) return;
                    string fname = Path.GetFileName(f);
                    sb.AppendLine($"{indent}{fname}{(IsSensitiveFileName(fname) ? " (protected)" : "")}");
                    count++;
                }
                if (files.Count > ListMaxFilesPerDir)
                {
                    sb.AppendLine($"{indent}... (+{files.Count - ListMaxFilesPerDir} more files)");
                }

                var dirs = Directory.GetDirectories(dir)
                    .Where(d =>
                    {
                        string name = Path.GetFileName(d);
                        return !IgnoredDirs.Contains(name)
                               && !(name.StartsWith(".") && !name.Equals(".github", StringComparison.OrdinalIgnoreCase))
                               && !IsLink(d);
                    })
                    .OrderBy(d => Path.GetFileName(d), StringComparer.OrdinalIgnoreCase);

                foreach (var d in dirs)
                {
                    if (count >= ListMaxEntries) return;
                    sb.AppendLine($"{indent}{Path.GetFileName(d)}/");
                    count++;
                    AppendTree(d, depth + 1, sb, ref count);
                }
            }
            catch (UnauthorizedAccessException) { }
            catch (IOException) { }
        }

        /// <summary>
        /// AI:n skriver ibland repo-namnet/#taggen som om det vore en mapp ("slimefolder/README.md").
        /// Tar bort prefixet om det inte finns en riktig mapp med det namnet.
        /// "slimefolder" ensamt tolkas som repots rot.
        /// </summary>
        private static string StripTagPrefix(string basePath, string relative, string activeThread)
        {
            string cleaned = (relative ?? "").Trim().Replace('\\', '/').TrimStart('/');
            string tagName = (activeThread ?? "").TrimStart('#');

            if (string.IsNullOrEmpty(tagName) || tagName.Equals("General", StringComparison.OrdinalIgnoreCase))
                return cleaned;

            bool ExistsAsIs()
            {
                string? asIs = ResolveSafePath(basePath, cleaned);
                return asIs != null && (File.Exists(asIs) || Directory.Exists(asIs));
            }

            // Bara taggen/repo-namnet = roten
            if (cleaned.Equals(tagName, StringComparison.OrdinalIgnoreCase) ||
                cleaned.Equals("#" + tagName, StringComparison.OrdinalIgnoreCase))
            {
                return ExistsAsIs() ? cleaned : ".";
            }

            foreach (var prefix in new[] { "#" + tagName + "/", tagName + "/" })
            {
                if (cleaned.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && !ExistsAsIs())
                {
                    string stripped = cleaned.Substring(prefix.Length);
                    return stripped.Length == 0 ? "." : stripped;
                }
            }

            return cleaned;
        }

        /// <summary>
        /// Löser en relativ sökväg mot basePath och returnerar null om resultatet hamnar utanför basePath.
        /// </summary>
        private static string? ResolveSafePath(string basePath, string relative)
        {
            try
            {
                char sep = Path.DirectorySeparatorChar;
                char[] seps = { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar };

                string baseFull = Path.GetFullPath(basePath).TrimEnd(seps) + sep;
                string cleaned = (relative ?? "").Trim().TrimStart('/', '\\');
                string full = Path.GetFullPath(Path.Combine(baseFull, cleaned));
                string fullWithSep = full.TrimEnd(seps) + sep;

                if (!fullWithSep.StartsWith(baseFull, StringComparison.OrdinalIgnoreCase)) return null;

                // Symlänkar/junctions inuti projektet kan peka utanför det, så de släpps inte igenom
                if (HasLinkBelow(baseFull, full)) return null;

                return full;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// Finds all files in basePath whose filename matches the specified name,
        /// skipping ignored directories (bin, obj, node_modules, etc.), sensitive directories,
        /// hidden directories, and symlinks.
        /// </summary>
        public static List<string> FindMatchingFiles(string basePath, string filename)
        {
            var matches = new List<string>();
            if (string.IsNullOrWhiteSpace(basePath) || string.IsNullOrWhiteSpace(filename) || !Directory.Exists(basePath))
                return matches;

            var stack = new Stack<string>();
            stack.Push(Path.GetFullPath(basePath));

            while (stack.Count > 0)
            {
                string dir = stack.Pop();
                string[] files;
                string[] subDirs;
                try
                {
                    files = Directory.GetFiles(dir);
                    subDirs = Directory.GetDirectories(dir);
                }
                catch
                {
                    continue;
                }

                foreach (var f in files)
                {
                    if (IsLink(f)) continue;
                    string fname = Path.GetFileName(f);
                    if (fname.Equals(filename, StringComparison.OrdinalIgnoreCase))
                    {
                        matches.Add(Path.GetFullPath(f));
                    }
                }

                foreach (var d in subDirs)
                {
                    string dname = Path.GetFileName(d);
                    if (IgnoredDirs.Contains(dname) ||
                        SensitiveDirNames.Contains(dname) ||
                        NoWriteDirNames.Contains(dname) ||
                        (dname.StartsWith(".") && !dname.Equals(".github", StringComparison.OrdinalIgnoreCase)) ||
                        IsLink(d))
                    {
                        continue;
                    }
                    stack.Push(d);
                }
            }

            matches.Sort(StringComparer.OrdinalIgnoreCase);
            return matches;
        }

        /// <summary>
        /// Finds a unique matching file in the workspace if the relative path does not exist directly.
        /// Returns null and sets ambiguousMessage if multiple candidates exist.
        /// </summary>
        public static string? FindUniqueMatchingFile(string basePath, string relative, out string? ambiguousMessage)
        {
            ambiguousMessage = null;
            string? direct = ResolveSafePath(basePath, relative);
            if (direct == null) return null;

            if (File.Exists(direct))
                return direct;

            string fileName = Path.GetFileName(relative);
            if (string.IsNullOrEmpty(fileName))
                return null;

            var matches = FindMatchingFiles(basePath, fileName);
            if (matches.Count == 1)
            {
                return matches[0];
            }
            if (matches.Count > 1)
            {
                string candidates = string.Join(", ", matches.Select(m => Path.GetRelativePath(basePath, m).Replace('\\', '/')));
                ambiguousMessage = $"multiple files named '{fileName}' were found in the workspace ({candidates}) - specify the exact relative path";
                return null;
            }

            return null;
        }

        private static string GetLeadingWhitespace(string s)
        {
            int i = 0;
            while (i < s.Length && (s[i] == ' ' || s[i] == '\t')) i++;
            return s.Substring(0, i);
        }

        private static List<string> AdjustReplacementIndentation(string[] targetLines, string[] findLines, string[] replacementLines)
        {
            string targetFirstIndent = targetLines.Length > 0 ? GetLeadingWhitespace(targetLines[0]) : "";
            string findFirstIndent = findLines.Length > 0 ? GetLeadingWhitespace(findLines[0]) : "";

            bool targetPrefersTabs = targetFirstIndent.Contains('\t');
            int tabSize = 4;

            var result = new List<string>();

            foreach (var rLine in replacementLines)
            {
                if (string.IsNullOrWhiteSpace(rLine))
                {
                    result.Add("");
                    continue;
                }

                string rIndent = GetLeadingWhitespace(rLine);
                string rContent = rLine.Substring(rIndent.Length);

                string finalIndent;
                if (findFirstIndent.Length > 0 && rIndent.StartsWith(findFirstIndent))
                {
                    string relativeIndent = rIndent.Substring(findFirstIndent.Length);
                    finalIndent = targetFirstIndent + relativeIndent;
                }
                else if (findFirstIndent.Length == 0 && targetFirstIndent.Length > 0)
                {
                    finalIndent = targetFirstIndent + rIndent;
                }
                else
                {
                    finalIndent = rIndent;
                }

                if (targetPrefersTabs)
                {
                    int spaces = 0;
                    var sbIndent = new System.Text.StringBuilder();
                    foreach (char ch in finalIndent)
                    {
                        if (ch == '\t')
                        {
                            if (spaces > 0)
                            {
                                sbIndent.Append(new string('\t', (spaces + tabSize - 1) / tabSize));
                                spaces = 0;
                            }
                            sbIndent.Append('\t');
                        }
                        else if (ch == ' ')
                        {
                            spaces++;
                            if (spaces == tabSize)
                            {
                                sbIndent.Append('\t');
                                spaces = 0;
                            }
                        }
                    }
                    if (spaces > 0) sbIndent.Append(new string(' ', spaces));
                    finalIndent = sbIndent.ToString();
                }
                else if (targetFirstIndent.Length > 0 && !targetPrefersTabs)
                {
                    finalIndent = finalIndent.Replace("\t", new string(' ', tabSize));
                }

                result.Add(finalIndent + rContent);
            }

            return result;
        }

        /// <summary>
        /// Skriver en fil i projektet. Nekar sökvägar utanför projektet, länkar, känsliga filer och skrivförbjudna mappar.
        /// Befintliga filer säkerhetskopieras först, och BOM och radslut bevaras. Stora befintliga filer får inte skrivas
        /// över i sin helhet (hon ser bara första delen av dem), de ska ändras med EDIT_FILE.
        /// </summary>
        private static bool TryWriteFile(string basePath, string relativeFilename, string content,
                                         SlimeBrainManager brain, string tag, out string error)
        {
            error = "";

            string? fullPath = ResolveSafePath(basePath, relativeFilename);
            if (fullPath == null) { error = "the path is outside the project"; return false; }
            if (Directory.Exists(fullPath)) { error = "the path is a folder"; return false; }
            if (IsNoWritePath(basePath, fullPath)) { error = "protected folder (.git, hooks, etc.)"; return false; }
            if (IsSensitivePath(basePath, fullPath)) { error = "protected file (secrets/keys)"; return false; }

            try
            {
                bool hasBom = false;
                bool crlf = false;

                if (File.Exists(fullPath))
                {
                    if (!HasReadRecently(fullPath))
                    {
                        error = "the file already exists. Read it with READ_FILE first so you do not overwrite content you have not seen (and prefer EDIT_FILE)";
                        return false;
                    }

                    if (new FileInfo(fullPath).Length > MaxReadChars)
                    {
                        error = $"the file is large (over {MaxReadChars} characters), use EDIT_FILE to change parts of it instead of overwriting the whole file";
                        return false;
                    }

                    byte[] head = new byte[3];
                    using (var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    {
                        int n = fs.Read(head, 0, 3);
                        hasBom = n == 3 && head[0] == 0xEF && head[1] == 0xBB && head[2] == 0xBF;
                    }
                    crlf = File.ReadAllText(fullPath).Contains("\r\n");

                    if (!brain.BackupFile(tag, basePath, fullPath))
                    {
                        error = "could not make a backup, so the file was left untouched";
                        return false;
                    }
                }
                else
                {
                    // Prevent creating an orphaned duplicate file in the root if a file with the same name exists in a subfolder
                    string fileName = Path.GetFileName(relativeFilename);
                    var matches = string.IsNullOrEmpty(fileName) ? new List<string>() : FindMatchingFiles(basePath, fileName);
                    if (matches.Count == 1)
                    {
                        string existingRel = Path.GetRelativePath(basePath, matches[0]).Replace('\\', '/');
                        error = $"a file named '{fileName}' already exists at '{existingRel}'. Use EDIT_FILE to modify it, or specify '{existingRel}' if you intend to overwrite it";
                        return false;
                    }
                    if (matches.Count > 1)
                    {
                        string candidates = string.Join(", ", matches.Select(m => Path.GetRelativePath(basePath, m).Replace('\\', '/')));
                        error = $"multiple files named '{fileName}' already exist in the workspace ({candidates}). Specify the full relative path";
                        return false;
                    }
                }

                if (crlf) content = content.Replace("\r\n", "\n").Replace("\n", "\r\n");

                if (Path.GetExtension(fullPath).Equals(".cs", StringComparison.OrdinalIgnoreCase))
                {
                    string? placementError = CheckCSharpMethodPlacement(content);
                    if (placementError != null)
                    {
                        error = placementError;
                        return false;
                    }
                }

                Directory.CreateDirectory(Path.GetDirectoryName(fullPath) ?? basePath);
                File.WriteAllText(fullPath, content, new System.Text.UTF8Encoding(hasBom));
                MarkRead(fullPath);
                NoteFileChanged(basePath, fullPath);
                ModificationCount++;
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        // --- Hjälpmetoder för skydd ---

        private static bool IsSensitiveFileName(string name)
        {
            if (string.IsNullOrEmpty(name) || SafeTemplateNames.Contains(name)) return false;
            return SensitiveFilePatterns.Any(p => WildcardMatch(name, p));
        }

        private static bool IsSensitivePath(string basePath, string fullPath)
        {
            if (IsSensitiveFileName(Path.GetFileName(fullPath))) return true;
            return RelativeSegments(basePath, fullPath).Any(seg => SensitiveDirNames.Contains(seg));
        }

        private static bool IsNoWritePath(string basePath, string fullPath)
        {
            return RelativeSegments(basePath, fullPath).Any(seg => NoWriteDirNames.Contains(seg));
        }

        private static string[] RelativeSegments(string basePath, string fullPath)
        {
            string rel = Path.GetRelativePath(basePath, fullPath);
            return rel.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
        }

        private static bool WildcardMatch(string text, string pattern)
        {
            string regex = "^" + Regex.Escape(pattern).Replace("\\*", ".*") + "$";
            return Regex.IsMatch(text, regex, RegexOptions.IgnoreCase);
        }

        // Symlänk eller junction (OneDrive-platshållare räknas inte, de saknar LinkTarget)
        private static bool IsLink(string path)
        {
            try
            {
                FileSystemInfo info = Directory.Exists(path) ? new DirectoryInfo(path) : new FileInfo(path);
                return info.LinkTarget != null;
            }
            catch
            {
                return false;
            }
        }

        private static bool HasLinkBelow(string baseFull, string full)
        {
            char[] seps = { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar };
            string stop = baseFull.TrimEnd(seps);
            string current = full.TrimEnd(seps);

            while (current.Length > stop.Length)
            {
                if ((File.Exists(current) || Directory.Exists(current)) && IsLink(current)) return true;

                string? parent = Path.GetDirectoryName(current);
                if (string.IsNullOrEmpty(parent) || parent.Length >= current.Length) break;
                current = parent;
            }
            return false;
        }

        private static string ExtractAndExecute(string text, string startTag, string endTag, Func<string, string, string> action)
        {
            string result = text;
            int startIndex = result.IndexOf(startTag);
            int safetyLimit = 0;

            while (startIndex != -1 && safetyLimit++ < 10)
            {
                int endHeaderIndex = result.IndexOf("]", startIndex);
                if (endHeaderIndex != -1)
                {
                    string filename = result.Substring(startIndex + startTag.Length, endHeaderIndex - (startIndex + startTag.Length)).Trim();
                    int endBlockIndex = result.IndexOf(endTag, endHeaderIndex);

                    if (endBlockIndex != -1)
                    {
                        string content = result.Substring(endHeaderIndex + 1, endBlockIndex - (endHeaderIndex + 1)).Trim();
                        string uiMessage = action(filename, content);
                        string fullBlock = result.Substring(startIndex, (endBlockIndex + endTag.Length) - startIndex);
                        result = result.Replace(fullBlock, uiMessage);
                        startIndex = result.IndexOf(startTag);
                        continue;
                    }
                }
                startIndex = result.IndexOf(startTag, startIndex + startTag.Length);
            }
            return result;
        }
    }
}
