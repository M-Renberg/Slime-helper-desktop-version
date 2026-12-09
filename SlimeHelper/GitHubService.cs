using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace SlimeHelper
{
    #region Models

    public class GitHubWorkflowRun
    {
        [JsonPropertyName("id")]
        public long Id { get; set; }

        [JsonPropertyName("name")]
        public string Name { get; set; } = "";

        [JsonPropertyName("head_branch")]
        public string HeadBranch { get; set; } = "";

        [JsonPropertyName("head_sha")]
        public string HeadSha { get; set; } = "";

        [JsonPropertyName("status")]
        public string Status { get; set; } = ""; // queued, in_progress, completed, waiting

        [JsonPropertyName("conclusion")]
        public string? Conclusion { get; set; } // success, failure, neutral, cancelled, timed_out, action_required

        [JsonPropertyName("html_url")]
        public string HtmlUrl { get; set; } = "";

        [JsonPropertyName("created_at")]
        public DateTimeOffset CreatedAt { get; set; }

        [JsonPropertyName("updated_at")]
        public DateTimeOffset UpdatedAt { get; set; }

        [JsonPropertyName("event")]
        public string Event { get; set; } = "";

        [JsonPropertyName("display_title")]
        public string DisplayTitle { get; set; } = "";
    }

    public class GitHubJob
    {
        [JsonPropertyName("id")]
        public long Id { get; set; }

        [JsonPropertyName("run_id")]
        public long RunId { get; set; }

        [JsonPropertyName("name")]
        public string Name { get; set; } = "";

        [JsonPropertyName("status")]
        public string Status { get; set; } = "";

        [JsonPropertyName("conclusion")]
        public string? Conclusion { get; set; }

        [JsonPropertyName("html_url")]
        public string HtmlUrl { get; set; } = "";

        [JsonPropertyName("started_at")]
        public DateTimeOffset? StartedAt { get; set; }

        [JsonPropertyName("completed_at")]
        public DateTimeOffset? CompletedAt { get; set; }

        [JsonPropertyName("steps")]
        public List<GitHubStep> Steps { get; set; } = [];
    }

    public class GitHubStep
    {
        [JsonPropertyName("name")]
        public string Name { get; set; } = "";

        [JsonPropertyName("status")]
        public string Status { get; set; } = "";

        [JsonPropertyName("conclusion")]
        public string? Conclusion { get; set; }

        [JsonPropertyName("number")]
        public int Number { get; set; }
    }

    public class GitHubPullRequest
    {
        [JsonPropertyName("id")]
        public long Id { get; set; }

        [JsonPropertyName("number")]
        public int Number { get; set; }

        [JsonPropertyName("title")]
        public string Title { get; set; } = "";

        [JsonPropertyName("state")]
        public string State { get; set; } = "";

        [JsonPropertyName("html_url")]
        public string HtmlUrl { get; set; } = "";

        public string UserLogin { get; set; } = "";
        public string HeadBranch { get; set; } = "";
        public string BaseBranch { get; set; } = "";
    }

    internal class GitHubRunsResponse
    {
        [JsonPropertyName("total_count")]
        public int TotalCount { get; set; }

        [JsonPropertyName("workflow_runs")]
        public List<GitHubWorkflowRun> WorkflowRuns { get; set; } = [];
    }

    internal class GitHubJobsResponse
    {
        [JsonPropertyName("total_count")]
        public int TotalCount { get; set; }

        [JsonPropertyName("jobs")]
        public List<GitHubJob> Jobs { get; set; } = [];
    }

    internal class GitHubUserResponse
    {
        [JsonPropertyName("login")]
        public string Login { get; set; } = "";

        [JsonPropertyName("name")]
        public string? Name { get; set; }
    }

    #endregion

    public class GitHubService
    {
        private static readonly HttpClient _httpClient;
        private static readonly JsonSerializerOptions _jsonOptions = new()
        {
            PropertyNameCaseInsensitive = true
        };

        public int LastRateRemaining { get; private set; } = 5000;
        public DateTimeOffset LastRateReset { get; private set; } = DateTimeOffset.UtcNow;

        static GitHubService()
        {
            var handler = new SocketsHttpHandler
            {
                AllowAutoRedirect = false, // Critical for 302 log redirect handling
                AutomaticDecompression = DecompressionMethods.All,
                PooledConnectionLifetime = TimeSpan.FromMinutes(15)
            };

            _httpClient = new HttpClient(handler)
            {
                BaseAddress = new Uri("https://api.github.com/"),
                Timeout = TimeSpan.FromSeconds(20)
            };
            _httpClient.DefaultRequestHeaders.Add("User-Agent", "SlimeHelper");
            _httpClient.DefaultRequestHeaders.Add("Accept", "application/vnd.github+json");
        }

        #region Token and Repo Discovery

        public static string? TryGetGhCliToken()
        {
            try
            {
                var startInfo = new ProcessStartInfo
                {
                    FileName = "gh",
                    Arguments = "auth token",
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };

                using var process = Process.Start(startInfo);
                if (process == null) return null;

                string output = process.StandardOutput.ReadToEnd().Trim();
                process.WaitForExit(3000);

                if (process.ExitCode == 0 && !string.IsNullOrWhiteSpace(output))
                {
                    return output;
                }
            }
            catch
            {
                // gh CLI not installed or failed on Windows
            }

            // Fallback: check if GitHub CLI (gh) is authenticated inside WSL
            try
            {
                foreach (string distro in WslBridgeService.ListDistros())
                {
                    var psi = WslBridgeService.BuildWslExecStartInfo(distro, "/", "gh", ["auth", "token"]);
                    using var proc = Process.Start(psi);
                    if (proc == null) continue;
                    var stdoutTask = proc.StandardOutput.ReadToEndAsync();
                    if (!proc.WaitForExit(3000))
                    {
                        try { proc.Kill(entireProcessTree: true); } catch { }
                        continue;
                    }
                    string output = stdoutTask.GetAwaiter().GetResult().Trim();
                    if (proc.ExitCode == 0 && !string.IsNullOrWhiteSpace(output))
                    {
                        return output;
                    }
                }
            }
            catch { }

            return null;
        }

        public static string? TryGetRepoNameFromUrl(string? htmlUrl)
        {
            if (string.IsNullOrWhiteSpace(htmlUrl)) return null;
            var match = Regex.Match(htmlUrl, @"github\.com/([^/]+/[^/]+)", RegexOptions.IgnoreCase);
            return match.Success ? match.Groups[1].Value : null;
        }

        public static string ResolveToken(string? explicitToken = null)
        {
            if (!string.IsNullOrWhiteSpace(explicitToken))
                return explicitToken.Trim();

            string? cliToken = TryGetGhCliToken();
            if (!string.IsNullOrWhiteSpace(cliToken))
                return cliToken.Trim();

            string? envToken = Environment.GetEnvironmentVariable("GITHUB_TOKEN")
                            ?? Environment.GetEnvironmentVariable("GH_TOKEN");
            if (!string.IsNullOrWhiteSpace(envToken))
                return envToken.Trim();

            return "";
        }

        public static (string owner, string repo)? GetRepoInfo(string workingDirectory)
        {
            return GetRepoInfoFromDirectory(workingDirectory);
        }

        public static (string owner, string repo)? GetRepoInfoFromDirectory(string directory)
        {
            if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
                return null;

            string? remoteUrl = GetGitRemoteOriginUrl(directory);
            if (string.IsNullOrWhiteSpace(remoteUrl))
            {
                remoteUrl = ReadGitRemoteUrlFromConfig(directory);
            }

            if (string.IsNullOrWhiteSpace(remoteUrl))
                return null;

            return ParseGitHubUrl(remoteUrl);
        }

        public static (string owner, string repo)? ParseGitHubUrl(string url)
        {
            if (string.IsNullOrWhiteSpace(url))
                return null;

            string cleaned = url.Trim();
            if (cleaned.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
            {
                cleaned = cleaned.Substring(0, cleaned.Length - 4);
            }

            // Patterns:
            // git@github.com:owner/repo
            // ssh://git@github.com/owner/repo
            // https://github.com/owner/repo
            // http://github.com/owner/repo
            // https://token@github.com/owner/repo

            var match = Regex.Match(cleaned, @"(?:https?:\/\/(?:[^@\/]+@)?|ssh:\/\/git@|git@)github\.com[:\/]([a-zA-Z0-9_\-\.]+)\/([a-zA-Z0-9_\-\.]+)");
            if (match.Success && match.Groups.Count >= 3)
            {
                string owner = match.Groups[1].Value.Trim();
                string repo = match.Groups[2].Value.Trim();
                if (!string.IsNullOrEmpty(owner) && !string.IsNullOrEmpty(repo))
                {
                    return (owner, repo);
                }
            }

            return null;
        }

        /// <summary>
        /// Resolves a GitHub (owner, repo) pair from an optional hint:
        /// supports 'owner/repo', a Windows path, a WSL UNC path (\\wsl.localhost\...),
        /// a Linux path (/home/...), or a short repo folder name (e.g. 'brandaboutme')
        /// searched across bound repos, Windows ReposRootPath, and WSL home/repos directories.
        /// </summary>
        public static (string owner, string repo)? ResolveRepoInfo(
            string? repoHint,
            string? fallbackWorkingDir = null,
            IReadOnlyDictionary<string, string>? boundRepos = null,
            string? windowsReposRoot = null,
            string? wslReposRoot = null)
        {
            if (!string.IsNullOrWhiteSpace(repoHint))
            {
                string hint = repoHint.Trim();

                // 1. Direct "owner/repo" format (must not start with '/' or contain '\')
                if (!hint.StartsWith('/') && !hint.Contains('\\') && !hint.Contains(':'))
                {
                    var slashParts = hint.Split('/', StringSplitOptions.RemoveEmptyEntries);
                    if (slashParts.Length == 2 &&
                        Regex.IsMatch(slashParts[0], @"^[a-zA-Z0-9_\-\.]+$") &&
                        Regex.IsMatch(slashParts[1], @"^[a-zA-Z0-9_\-\.]+$"))
                    {
                        return (slashParts[0], slashParts[1]);
                    }
                }

                // 2. Explicit GitHub URL
                var fromUrl = ParseGitHubUrl(hint);
                if (fromUrl.HasValue) return fromUrl;

                // 3. Explicit Windows, WSL UNC, or Linux path
                string resolvedPath = WslBridgeService.ResolveConfiguredWslRoot(hint);
                if (!string.IsNullOrWhiteSpace(resolvedPath) && Directory.Exists(resolvedPath))
                {
                    var fromPath = GetRepoInfo(resolvedPath);
                    if (fromPath.HasValue) return fromPath;
                }

                // 4. Short repo name match against bound repos, Windows ReposRootPath, and WSL search roots
                if (boundRepos != null)
                {
                    foreach (var kv in boundRepos)
                    {
                        if (kv.Key.Equals(hint, StringComparison.OrdinalIgnoreCase) ||
                            Path.GetFileName(kv.Value.TrimEnd('\\', '/')).Equals(hint, StringComparison.OrdinalIgnoreCase))
                        {
                            var info = GetRepoInfo(kv.Value);
                            if (info.HasValue) return info;
                        }
                    }
                }

                if (!hint.Contains("..") && !hint.Contains('/') && !hint.Contains('\\'))
                {
                    var searchRoots = new List<string>();
                    if (!string.IsNullOrWhiteSpace(windowsReposRoot) && Directory.Exists(windowsReposRoot))
                        searchRoots.Add(windowsReposRoot);
                    searchRoots.AddRange(WslBridgeService.DiscoverSearchRoots(wslReposRoot));

                    foreach (string root in searchRoots.Distinct(StringComparer.OrdinalIgnoreCase))
                    {
                        string[] candidates =
                        [
                            Path.Combine(root, hint),
                            Path.Combine(root, "repos", hint),
                            Path.Combine(root, "projects", hint),
                            Path.Combine(root, "dev", hint)
                        ];
                        foreach (string cand in candidates)
                        {
                            if (Directory.Exists(cand))
                            {
                                var info = GetRepoInfo(cand);
                                if (info.HasValue) return info;
                            }
                        }
                    }
                }

                // Explicit repoHint was provided but did not resolve — do NOT silently fall back to an unrelated workspace repo
                return null;
            }

            if (!string.IsNullOrWhiteSpace(fallbackWorkingDir) && Directory.Exists(fallbackWorkingDir))
            {
                var fallbackInfo = GetRepoInfo(fallbackWorkingDir);
                if (fallbackInfo.HasValue) return fallbackInfo;
            }

            if (boundRepos != null)
            {
                foreach (var kv in boundRepos)
                {
                    var info = GetRepoInfo(kv.Value);
                    if (info.HasValue) return info;
                }
            }

            return null;
        }

        private static string? GetGitRemoteOriginUrl(string directory)
        {
            try
            {
                ProcessStartInfo startInfo = WslBridgeService.TryParseWslUncPath(directory, out string distro, out string linuxDir)
                    ? WslBridgeService.BuildWslExecStartInfo(distro, linuxDir, "git", ["config", "--get", "remote.origin.url"])
                    : new ProcessStartInfo
                    {
                        FileName = "git",
                        Arguments = "config --get remote.origin.url",
                        WorkingDirectory = directory,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        UseShellExecute = false,
                        CreateNoWindow = true
                    };

                using var process = Process.Start(startInfo);
                if (process == null) return null;

                string output = process.StandardOutput.ReadToEnd().Trim();
                process.WaitForExit(3000);

                if (process.ExitCode == 0 && !string.IsNullOrWhiteSpace(output))
                {
                    return output;
                }
            }
            catch { }

            return null;
        }

        private static string? ReadGitRemoteUrlFromConfig(string directory)
        {
            try
            {
                var dir = new DirectoryInfo(directory);
                while (dir != null)
                {
                    string gitDir = Path.Combine(dir.FullName, ".git");
                    if (Directory.Exists(gitDir))
                    {
                        string configFile = Path.Combine(gitDir, "config");
                        if (File.Exists(configFile))
                        {
                            return ParseRemoteFromGitConfigFile(configFile);
                        }
                    }
                    else if (File.Exists(gitDir)) // Submodule or worktree .git pointer
                    {
                        string content = File.ReadAllText(gitDir).Trim();
                        if (content.StartsWith("gitdir:", StringComparison.OrdinalIgnoreCase))
                        {
                            string targetPath = content.Substring(7).Trim();
                            if (!Path.IsPathRooted(targetPath))
                            {
                                targetPath = Path.GetFullPath(Path.Combine(dir.FullName, targetPath));
                            }
                            string configFile = Path.Combine(targetPath, "config");
                            if (File.Exists(configFile))
                            {
                                return ParseRemoteFromGitConfigFile(configFile);
                            }
                        }
                    }

                    dir = dir.Parent;
                }
            }
            catch { }

            return null;
        }

        private static string? ParseRemoteFromGitConfigFile(string configFilePath)
        {
            try
            {
                var lines = File.ReadAllLines(configFilePath);
                bool inOriginSection = false;

                foreach (var rawLine in lines)
                {
                    string line = rawLine.Trim();
                    if (line.StartsWith("[remote \"origin\"]", StringComparison.OrdinalIgnoreCase))
                    {
                        inOriginSection = true;
                        continue;
                    }
                    else if (line.StartsWith("["))
                    {
                        inOriginSection = false;
                        continue;
                    }

                    if (inOriginSection && line.StartsWith("url =", StringComparison.OrdinalIgnoreCase))
                    {
                        return line.Substring(5).Trim();
                    }
                }
            }
            catch { }

            return null;
        }

        #endregion

        #region REST API Operations

        public async Task<(bool Ok, string UserLogin, int RateRemaining)> TestConnectionAsync(string? token = null)
        {
            string resolvedToken = ResolveToken(token);
            if (string.IsNullOrWhiteSpace(resolvedToken))
            {
                return (false, "No GitHub token configured or detected.", 0);
            }

            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, "user");
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", resolvedToken);

                using var response = await _httpClient.SendAsync(request);
                UpdateRateLimitHeaders(response.Headers);

                if (response.IsSuccessStatusCode)
                {
                    string json = await response.Content.ReadAsStringAsync();
                    var user = JsonSerializer.Deserialize<GitHubUserResponse>(json, _jsonOptions);
                    return (true, user?.Login ?? "authenticated", LastRateRemaining);
                }

                if (response.StatusCode == HttpStatusCode.Unauthorized)
                {
                    return (false, "Invalid or expired token (401 Unauthorized).", LastRateRemaining);
                }

                return (false, $"GitHub API returned {(int)response.StatusCode} {response.ReasonPhrase}", LastRateRemaining);
            }
            catch (Exception ex)
            {
                return (false, $"Connection error: {ex.Message}", LastRateRemaining);
            }
        }

        /// <summary>
        /// Posts a conversation comment on a GitHub Pull Request (via the Issues Comments REST endpoint).
        /// </summary>
        public async Task<(bool Ok, string Message)> CommentOnPullRequestAsync(
            string owner,
            string repo,
            int prNumber,
            string body,
            string? token = null)
        {
            string resolvedToken = ResolveToken(token);
            if (string.IsNullOrWhiteSpace(resolvedToken))
                return (false, "No GitHub token configured or detected.");

            if (prNumber <= 0)
                return (false, "Pull Request number must be a positive integer.");

            if (string.IsNullOrWhiteSpace(body))
                return (false, "Comment body cannot be empty.");

            try
            {
                string url = $"repos/{owner}/{repo}/issues/{prNumber}/comments";
                using var request = new HttpRequestMessage(HttpMethod.Post, url);
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", resolvedToken);
                request.Content = new StringContent(
                    JsonSerializer.Serialize(new { body = body.Trim() }),
                    Encoding.UTF8,
                    "application/json");

                using var response = await _httpClient.SendAsync(request);
                UpdateRateLimitHeaders(response.Headers);

                if (response.IsSuccessStatusCode)
                {
                    return (true, $"Posted comment on {owner}/{repo}#{prNumber}.");
                }

                string errBody = await response.Content.ReadAsStringAsync();
                if (errBody.Length > 300) errBody = errBody[..300] + "...";
                return (false, $"GitHub API returned {(int)response.StatusCode} {response.ReasonPhrase}: {errBody}");
            }
            catch (Exception ex)
            {
                return (false, $"GitHub comment failed: {ex.Message}");
            }
        }

        public async Task<List<GitHubWorkflowRun>> GetLatestRunsAsync(string owner, string repo, string? branch = null, int limit = 5, string? token = null)
        {
            string resolvedToken = ResolveToken(token);
            string url = $"repos/{owner}/{repo}/actions/runs?per_page={Math.Clamp(limit, 1, 30)}";
            if (!string.IsNullOrWhiteSpace(branch))
            {
                url += $"&branch={Uri.EscapeDataString(branch)}";
            }

            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                if (!string.IsNullOrWhiteSpace(resolvedToken))
                {
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", resolvedToken);
                }

                using var response = await _httpClient.SendAsync(request);
                UpdateRateLimitHeaders(response.Headers);

                if (!response.IsSuccessStatusCode)
                    return [];

                string json = await response.Content.ReadAsStringAsync();
                var result = JsonSerializer.Deserialize<GitHubRunsResponse>(json, _jsonOptions);
                return result?.WorkflowRuns ?? [];
            }
            catch
            {
                return [];
            }
        }

        public async Task<GitHubWorkflowRun?> GetRunAsync(string owner, string repo, long runId, string? token = null)
        {
            string resolvedToken = ResolveToken(token);
            string url = $"repos/{owner}/{repo}/actions/runs/{runId}";

            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                if (!string.IsNullOrWhiteSpace(resolvedToken))
                {
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", resolvedToken);
                }

                using var response = await _httpClient.SendAsync(request);
                UpdateRateLimitHeaders(response.Headers);

                if (!response.IsSuccessStatusCode)
                    return null;

                string json = await response.Content.ReadAsStringAsync();
                return JsonSerializer.Deserialize<GitHubWorkflowRun>(json, _jsonOptions);
            }
            catch
            {
                return null;
            }
        }

        public async Task<List<GitHubJob>> GetRunJobsAsync(string owner, string repo, long runId, string? token = null)
        {
            string resolvedToken = ResolveToken(token);
            string url = $"repos/{owner}/{repo}/actions/runs/{runId}/jobs";

            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                if (!string.IsNullOrWhiteSpace(resolvedToken))
                {
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", resolvedToken);
                }

                using var response = await _httpClient.SendAsync(request);
                UpdateRateLimitHeaders(response.Headers);

                if (!response.IsSuccessStatusCode)
                    return [];

                string json = await response.Content.ReadAsStringAsync();
                var result = JsonSerializer.Deserialize<GitHubJobsResponse>(json, _jsonOptions);
                return result?.Jobs ?? [];
            }
            catch
            {
                return [];
            }
        }

        /// <summary>
        /// Retrieves the tail of a job log. Correctly handles GitHub's 302 Found redirect
        /// to pre-signed cloud storage by omitting the Authorization header on redirect.
        /// </summary>
        public async Task<string> GetJobLogTailAsync(string owner, string repo, long jobId, int maxLines = 150, string? token = null)
        {
            string resolvedToken = ResolveToken(token);
            string url = $"repos/{owner}/{repo}/actions/jobs/{jobId}/logs";

            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                if (!string.IsNullOrWhiteSpace(resolvedToken))
                {
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", resolvedToken);
                }

                using var response = await _httpClient.SendAsync(request);
                UpdateRateLimitHeaders(response.Headers);

                HttpResponseMessage logResponse;

                if (response.StatusCode == HttpStatusCode.Found ||
                    response.StatusCode == HttpStatusCode.SeeOther ||
                    response.StatusCode == HttpStatusCode.TemporaryRedirect)
                {
                    Uri? redirectUri = response.Headers.Location;
                    if (redirectUri == null)
                        return "Failed to retrieve logs: empty redirect location.";

                    // CRITICAL: Fetch redirect WITHOUT Authorization header
                    using var redirectRequest = new HttpRequestMessage(HttpMethod.Get, redirectUri);
                    logResponse = await _httpClient.SendAsync(redirectRequest);
                }
                else if (response.IsSuccessStatusCode)
                {
                    logResponse = response;
                }
                else
                {
                    return $"Could not fetch log. HTTP {(int)response.StatusCode} {response.ReasonPhrase}";
                }

                using (logResponse)
                {
                    if (!logResponse.IsSuccessStatusCode)
                    {
                        return $"Log download returned {(int)logResponse.StatusCode}";
                    }

                    using var stream = await logResponse.Content.ReadAsStreamAsync();
                    using var reader = new StreamReader(stream, Encoding.UTF8);

                    var tailQueue = new Queue<string>(maxLines);
                    string? line;
                    while ((line = await reader.ReadLineAsync()) != null)
                    {
                        if (tailQueue.Count >= maxLines)
                        {
                            tailQueue.Dequeue();
                        }
                        tailQueue.Enqueue(line);
                    }

                    return string.Join(Environment.NewLine, tailQueue);
                }
            }
            catch (Exception ex)
            {
                return $"Error reading job log: {ex.Message}";
            }
        }

        public async Task<List<GitHubPullRequest>> GetOpenPullRequestsAsync(
            string owner,
            string repo,
            int limit = 10,
            string? token = null)
        {
            string resolvedToken = ResolveToken(token);
            string url = $"repos/{owner}/{repo}/pulls?state=open&per_page={Math.Clamp(limit, 1, 30)}";

            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                if (!string.IsNullOrWhiteSpace(resolvedToken))
                {
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", resolvedToken);
                }

                using var response = await _httpClient.SendAsync(request);
                UpdateRateLimitHeaders(response.Headers);

                if (!response.IsSuccessStatusCode)
                    return [];

                string json = await response.Content.ReadAsStringAsync();
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind != JsonValueKind.Array)
                    return [];

                var list = new List<GitHubPullRequest>();
                foreach (var elem in doc.RootElement.EnumerateArray())
                {
                    var pr = new GitHubPullRequest
                    {
                        Id = elem.TryGetProperty("id", out var idEl) && idEl.TryGetInt64(out long idVal) ? idVal : 0,
                        Number = elem.TryGetProperty("number", out var numEl) && numEl.TryGetInt32(out int numVal) ? numVal : 0,
                        Title = elem.TryGetProperty("title", out var tEl) ? tEl.GetString() ?? "" : "",
                        State = elem.TryGetProperty("state", out var sEl) ? sEl.GetString() ?? "open" : "open",
                        HtmlUrl = elem.TryGetProperty("html_url", out var uEl) ? uEl.GetString() ?? "" : "",
                        UserLogin = elem.TryGetProperty("user", out var usrEl) && usrEl.ValueKind == JsonValueKind.Object && usrEl.TryGetProperty("login", out var lEl)
                            ? lEl.GetString() ?? ""
                            : "",
                        HeadBranch = elem.TryGetProperty("head", out var hEl) && hEl.ValueKind == JsonValueKind.Object && hEl.TryGetProperty("ref", out var hrEl)
                            ? hrEl.GetString() ?? ""
                            : "",
                        BaseBranch = elem.TryGetProperty("base", out var bEl) && bEl.ValueKind == JsonValueKind.Object && bEl.TryGetProperty("ref", out var brEl)
                            ? brEl.GetString() ?? ""
                            : ""
                    };
                    list.Add(pr);
                }
                return list;
            }
            catch
            {
                return [];
            }
        }

        public async Task<string> GetFailureSummaryWithLogAsync(
            string owner,
            string repo,
            long? runId = null,
            int maxLines = 100,
            string? token = null)
        {
            string resolvedToken = ResolveToken(token);
            GitHubWorkflowRun? targetRun = null;

            if (runId.HasValue && runId.Value > 0)
            {
                targetRun = await GetRunAsync(owner, repo, runId.Value, resolvedToken);
            }
            else
            {
                var runs = await GetLatestRunsAsync(owner, repo, limit: 10, token: resolvedToken);
                targetRun = runs.FirstOrDefault(r =>
                    string.Equals(r.Conclusion, "failure", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(r.Conclusion, "timed_out", StringComparison.OrdinalIgnoreCase));
            }

            if (targetRun == null)
            {
                return $"No failed GitHub Actions workflow runs found in {owner}/{repo}.";
            }

            var sb = new StringBuilder();
            sb.AppendLine($"Workflow Run #{targetRun.Id}: {targetRun.Name} ({targetRun.HeadBranch})");
            sb.AppendLine($"Status: {targetRun.Conclusion ?? targetRun.Status} | Commit: {targetRun.DisplayTitle}");
            sb.AppendLine($"URL: {targetRun.HtmlUrl}");

            var jobs = await GetRunJobsAsync(owner, repo, targetRun.Id, resolvedToken);
            var failedJob = jobs.FirstOrDefault(j =>
                string.Equals(j.Conclusion, "failure", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(j.Conclusion, "timed_out", StringComparison.OrdinalIgnoreCase)) ?? jobs.FirstOrDefault();

            if (failedJob != null)
            {
                var failedStep = failedJob.Steps.FirstOrDefault(s =>
                    string.Equals(s.Conclusion, "failure", StringComparison.OrdinalIgnoreCase));
                sb.AppendLine($"Failed Job: {failedJob.Name}" + (failedStep != null ? $" (Step #{failedStep.Number}: {failedStep.Name})" : ""));

                string rawLog = await GetJobLogTailAsync(owner, repo, failedJob.Id, maxLines: Math.Clamp(maxLines, 30, 250), token: resolvedToken);
                if (!string.IsNullOrWhiteSpace(rawLog))
                {
                    sb.AppendLine("--- Failure Log Tail ---");
                    sb.AppendLine(rawLog.Trim());
                }
            }

            return sb.ToString().TrimEnd();
        }

        public async Task<(bool Success, string Message, string? Url)> CreatePullRequestAsync(
            string owner,
            string repo,
            string title,
            string headBranch,
            string baseBranch = "main",
            string body = "",
            string? token = null)
        {
            if (string.IsNullOrWhiteSpace(title))
                return (false, "PR title cannot be empty.", null);

            if (string.IsNullOrWhiteSpace(headBranch))
                return (false, "Head branch cannot be empty.", null);

            if (string.Equals(headBranch.Trim(), baseBranch.Trim(), StringComparison.OrdinalIgnoreCase))
                return (false, "Head branch and base branch cannot be the same.", null);

            string resolvedToken = ResolveToken(token);
            if (string.IsNullOrWhiteSpace(resolvedToken))
                return (false, "No GitHub token available for PR creation.", null);

            string url = $"repos/{owner}/{repo}/pulls";
            var payload = new
            {
                title = title.Trim(),
                head = headBranch.Trim(),
                @base = baseBranch.Trim(),
                body = body ?? ""
            };

            try
            {
                string jsonPayload = JsonSerializer.Serialize(payload);
                using var request = new HttpRequestMessage(HttpMethod.Post, url)
                {
                    Content = new StringContent(jsonPayload, Encoding.UTF8, "application/json")
                };
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", resolvedToken);

                using var response = await _httpClient.SendAsync(request);
                UpdateRateLimitHeaders(response.Headers);

                string responseText = await response.Content.ReadAsStringAsync();

                if (response.IsSuccessStatusCode)
                {
                    using var doc = JsonDocument.Parse(responseText);
                    var root = doc.RootElement;
                    int prNumber = root.GetProperty("number").GetInt32();
                    string htmlUrl = root.GetProperty("html_url").GetString() ?? "";

                    return (true, $"Pull Request #{prNumber} created: {htmlUrl}", htmlUrl);
                }

                // Error handling
                string errorMessage = response.ReasonPhrase ?? "Unknown error";
                try
                {
                    using var errDoc = JsonDocument.Parse(responseText);
                    if (errDoc.RootElement.TryGetProperty("message", out var msgElem))
                    {
                        errorMessage = msgElem.GetString() ?? errorMessage;
                    }
                }
                catch { }

                return (false, $"GitHub PR failed ({(int)response.StatusCode}): {errorMessage}", null);
            }
            catch (Exception ex)
            {
                return (false, $"Network error creating PR: {ex.Message}", null);
            }
        }

        private void UpdateRateLimitHeaders(HttpHeaders headers)
        {
            if (headers.TryGetValues("x-ratelimit-remaining", out var remVals) &&
                int.TryParse(remVals.FirstOrDefault(), out int remaining))
            {
                LastRateRemaining = remaining;
            }

            if (headers.TryGetValues("x-ratelimit-reset", out var resetVals) &&
                long.TryParse(resetVals.FirstOrDefault(), out long resetUnix))
            {
                LastRateReset = DateTimeOffset.FromUnixTimeSeconds(resetUnix);
            }
        }

        #endregion
    }
}
