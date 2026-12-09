using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Google.Apis.Auth.OAuth2;
using Google.Apis.Util.Store;

namespace SlimeHelper
{
    public sealed record GmailMessageSummary(
        string Id,
        string ThreadId,
        string From,
        string Subject,
        string Date,
        string Snippet);

    public sealed record GmailMessageDetail(
        string Id,
        string ThreadId,
        string From,
        string To,
        string Subject,
        string Date,
        string BodyText);

    /// <summary>
    /// Lightweight Gmail REST API v1 client reusing the existing Google.Apis.Auth OAuth2
    /// credentials.json with a dedicated local token store (gmail_token.json) and minimal
    /// scopes (gmail.readonly + gmail.compose for drafts only).
    /// </summary>
    public sealed class GmailService : IDisposable
    {
        private const string GmailApiBase = "https://gmail.googleapis.com/gmail/v1/users/me";
        private const int MaxBodyChars = 6000;

        private static readonly string[] Scopes =
        [
            "https://www.googleapis.com/auth/gmail.readonly",
            "https://www.googleapis.com/auth/gmail.compose"
        ];

        private readonly HttpClient _httpClient;
        private readonly bool _ownsHttpClient;
        private readonly SemaphoreSlim _authLock = new(1, 1);
        private UserCredential? _cachedCredential;

        public GmailService(HttpClient? httpClient = null)
        {
            if (httpClient != null)
            {
                _httpClient = httpClient;
                _ownsHttpClient = false;
            }
            else
            {
                _httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
                _httpClient.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("SlimeHelper", "4.0"));
                _ownsHttpClient = true;
            }
        }

        public static bool HasCredentialsFile() => CalendarWatcher.HasCredentialsFile();

        public static string GetTokenStorePath() =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SlimeHelper", "gmail_token.json");

        public static bool HasSavedToken() => Directory.Exists(GetTokenStorePath()) &&
            Directory.GetFiles(GetTokenStorePath()).Length > 0;

        private async Task<string> GetAccessTokenAsync(CancellationToken ct)
        {
            string credPath = CalendarWatcher.ResolveCredentialsPath();
            if (!File.Exists(credPath))
            {
                throw new FileNotFoundException("Google OAuth credentials.json was not found next to SlimeHelper.", credPath);
            }

            if (_cachedCredential == null)
            {
                await _authLock.WaitAsync(ct);
                try
                {
                    if (_cachedCredential == null)
                    {
                        using var stream = new FileStream(credPath, FileMode.Open, FileAccess.Read);
                        _cachedCredential = await GoogleWebAuthorizationBroker.AuthorizeAsync(
                            GoogleClientSecrets.FromStream(stream).Secrets,
                            Scopes,
                            "user",
                            ct,
                            new FileDataStore(GetTokenStorePath(), true));
                    }
                }
                finally
                {
                    _authLock.Release();
                }
            }

            return await _cachedCredential.GetAccessTokenForRequestAsync(null, ct);
        }

        public async Task<List<GmailMessageSummary>> SearchEmailsAsync(
            string query,
            int maxResults = 10,
            CancellationToken ct = default)
        {
            int limit = Math.Clamp(maxResults, 1, 20);
            string token = await GetAccessTokenAsync(ct);

            string url = $"{GmailApiBase}/messages?maxResults={limit}";
            if (!string.IsNullOrWhiteSpace(query))
            {
                url += $"&q={Uri.EscapeDataString(query.Trim())}";
            }

            string listJson = await SendAuthorizedGetAsync(url, token, ct);
            var listNode = JsonNode.Parse(listJson);
            var messagesArr = listNode?["messages"]?.AsArray();
            if (messagesArr == null || messagesArr.Count == 0) return [];

            var ids = messagesArr
                .Select(m => m?["id"]?.GetValue<string>())
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .Cast<string>()
                .Take(limit)
                .ToList();

            using var gate = new SemaphoreSlim(4, 4);
            var tasks = ids.Select(async id =>
            {
                await gate.WaitAsync(ct);
                try
                {
                    string metaUrl = $"{GmailApiBase}/messages/{Uri.EscapeDataString(id)}?format=metadata&metadataHeaders=From&metadataHeaders=Subject&metadataHeaders=Date";
                    string json = await SendAuthorizedGetAsync(metaUrl, token, ct);
                    return ParseSummary(json);
                }
                catch
                {
                    return null;
                }
                finally
                {
                    gate.Release();
                }
            });

            var results = await Task.WhenAll(tasks);
            return results.Where(r => r != null).Cast<GmailMessageSummary>().ToList();
        }

        public async Task<GmailMessageDetail?> ReadEmailAsync(string messageId, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(messageId)) return null;
            string token = await GetAccessTokenAsync(ct);

            string url = $"{GmailApiBase}/messages/{Uri.EscapeDataString(messageId.Trim())}?format=full";
            string json = await SendAuthorizedGetAsync(url, token, ct);
            return ParseDetail(json);
        }

        public async Task<(bool Ok, string DraftId, string Message)> CreateDraftAsync(
            string to,
            string subject,
            string body,
            string? threadId = null,
            CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(to))
                return (false, "", "Recipient email address ('to') is required.");

            string token = await GetAccessTokenAsync(ct);
            string rawBase64Url = BuildRawMimeBase64Url(to, subject, body);

            var msgObj = new JsonObject { ["raw"] = rawBase64Url };
            if (!string.IsNullOrWhiteSpace(threadId))
            {
                msgObj["threadId"] = threadId.Trim();
            }

            var payload = new JsonObject { ["message"] = msgObj };
            using var req = new HttpRequestMessage(HttpMethod.Post, $"{GmailApiBase}/drafts")
            {
                Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json")
            };
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

            using var resp = await _httpClient.SendAsync(req, ct);
            string respBody = await resp.Content.ReadAsStringAsync(ct);
            if (!resp.IsSuccessStatusCode)
            {
                return (false, "", $"Gmail API error ({(int)resp.StatusCode}): {respBody}");
            }

            var root = JsonNode.Parse(respBody);
            string draftId = root?["id"]?.GetValue<string>() ?? "";
            return (true, draftId, $"Created Gmail draft `{draftId}` to `{to.Trim()}` (Subject: \"{(subject ?? "").Trim()}\").");
        }

        private async Task<string> SendAuthorizedGetAsync(string url, string token, CancellationToken ct)
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var resp = await _httpClient.SendAsync(req, ct);
            string body = await resp.Content.ReadAsStringAsync(ct);
            if (!resp.IsSuccessStatusCode)
            {
                throw new HttpRequestException($"Gmail API error ({(int)resp.StatusCode}): {body}");
            }
            return body;
        }

        public static GmailMessageSummary? ParseSummary(string json)
        {
            var root = JsonNode.Parse(json);
            if (root == null) return null;

            string id = root["id"]?.GetValue<string>() ?? "";
            if (string.IsNullOrWhiteSpace(id)) return null;

            string threadId = root["threadId"]?.GetValue<string>() ?? "";
            string snippet = WebUtility.HtmlDecode(root["snippet"]?.GetValue<string>() ?? "");
            var headers = ExtractHeaders(root["payload"]?["headers"]);

            return new GmailMessageSummary(
                id,
                threadId,
                headers.GetValueOrDefault("From", ""),
                headers.GetValueOrDefault("Subject", "(no subject)"),
                headers.GetValueOrDefault("Date", ""),
                snippet);
        }

        public static GmailMessageDetail? ParseDetail(string json)
        {
            var root = JsonNode.Parse(json);
            if (root == null) return null;

            string id = root["id"]?.GetValue<string>() ?? "";
            if (string.IsNullOrWhiteSpace(id)) return null;

            string threadId = root["threadId"]?.GetValue<string>() ?? "";
            var payload = root["payload"];
            var headers = ExtractHeaders(payload?["headers"]);
            string body = ExtractBodyFromPayload(payload);
            if (string.IsNullOrWhiteSpace(body))
            {
                body = WebUtility.HtmlDecode(root["snippet"]?.GetValue<string>() ?? "");
            }

            if (body.Length > MaxBodyChars)
            {
                body = body[..MaxBodyChars].TrimEnd() + "\n...[truncated]";
            }

            return new GmailMessageDetail(
                id,
                threadId,
                headers.GetValueOrDefault("From", ""),
                headers.GetValueOrDefault("To", ""),
                headers.GetValueOrDefault("Subject", "(no subject)"),
                headers.GetValueOrDefault("Date", ""),
                body.Trim());
        }

        public static string ExtractBodyFromPayload(JsonNode? payload)
        {
            if (payload == null) return "";

            string? plain = FindPartBody(payload, "text/plain");
            if (!string.IsNullOrWhiteSpace(plain)) return plain;

            string? html = FindPartBody(payload, "text/html");
            if (!string.IsNullOrWhiteSpace(html)) return StripHtml(html);

            string? directData = payload["body"]?["data"]?.GetValue<string>();
            if (!string.IsNullOrWhiteSpace(directData))
            {
                string decoded = DecodeBase64Url(directData);
                return decoded.Contains('<') ? StripHtml(decoded) : decoded;
            }

            return "";
        }

        private static string? FindPartBody(JsonNode node, string targetMimeType)
        {
            string mime = node["mimeType"]?.GetValue<string>() ?? "";
            if (string.Equals(mime, targetMimeType, StringComparison.OrdinalIgnoreCase))
            {
                string? data = node["body"]?["data"]?.GetValue<string>();
                if (!string.IsNullOrWhiteSpace(data))
                {
                    return DecodeBase64Url(data);
                }
            }

            var parts = node["parts"]?.AsArray();
            if (parts != null)
            {
                foreach (var part in parts)
                {
                    if (part == null) continue;
                    string? found = FindPartBody(part, targetMimeType);
                    if (!string.IsNullOrWhiteSpace(found)) return found;
                }
            }

            return null;
        }

        private static Dictionary<string, string> ExtractHeaders(JsonNode? headersNode)
        {
            var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var arr = headersNode?.AsArray();
            if (arr == null) return dict;

            foreach (var h in arr)
            {
                string? name = h?["name"]?.GetValue<string>();
                string? val = h?["value"]?.GetValue<string>();
                if (!string.IsNullOrWhiteSpace(name) && val != null)
                {
                    dict[name] = val;
                }
            }
            return dict;
        }

        /// <summary>
        /// Builds an RFC 2822 UTF-8 email message encoded as base64url for Gmail's drafts API.
        /// Strips CR/LF from headers to prevent header injection.
        /// </summary>
        public static string BuildRawMimeBase64Url(string to, string subject, string body)
        {
            string cleanTo = SanitizeHeaderValue(to);
            string cleanSubject = SanitizeHeaderValue(subject);
            string encodedSubject = NeedsMimeEncoding(cleanSubject)
                ? $"=?UTF-8?B?{Convert.ToBase64String(Encoding.UTF8.GetBytes(cleanSubject))}?="
                : cleanSubject;

            var sb = new StringBuilder();
            sb.Append("To: ").Append(cleanTo).Append("\r\n");
            sb.Append("Subject: ").Append(encodedSubject).Append("\r\n");
            sb.Append("MIME-Version: 1.0\r\n");
            sb.Append("Content-Type: text/plain; charset=\"UTF-8\"\r\n");
            sb.Append("Content-Transfer-Encoding: base64\r\n");
            sb.Append("\r\n");
            sb.Append(Convert.ToBase64String(Encoding.UTF8.GetBytes(body ?? "")));

            return EncodeBase64Url(Encoding.UTF8.GetBytes(sb.ToString()));
        }

        public static string EncodeBase64Url(byte[] bytes) =>
            Convert.ToBase64String(bytes).Replace('+', '-').Replace('/', '_').TrimEnd('=');

        public static string DecodeBase64Url(string? base64Url)
        {
            if (string.IsNullOrWhiteSpace(base64Url)) return "";
            string s = base64Url.Replace('-', '+').Replace('_', '/');
            int pad = (4 - (s.Length % 4)) % 4;
            if (pad > 0) s += new string('=', pad);
            try
            {
                return Encoding.UTF8.GetString(Convert.FromBase64String(s));
            }
            catch
            {
                return "";
            }
        }

        public static string StripHtml(string? html)
        {
            if (string.IsNullOrWhiteSpace(html)) return "";
            string noScripts = Regex.Replace(html, @"<(script|style)[^>]*>[\s\S]*?</\1>", " ", RegexOptions.IgnoreCase);
            string breaks = Regex.Replace(noScripts, @"<(br|p|div|li|tr)[^>]*>", "\n", RegexOptions.IgnoreCase);
            string stripped = Regex.Replace(breaks, @"<[^>]+>", " ");
            string decoded = WebUtility.HtmlDecode(stripped);
            string collapsed = Regex.Replace(decoded, @"[ \t]+", " ");
            return Regex.Replace(collapsed, @"\n{3,}", "\n\n").Trim();
        }

        private static string SanitizeHeaderValue(string? value) =>
            (value ?? "").Replace("\r", " ").Replace("\n", " ").Trim();

        private static bool NeedsMimeEncoding(string value) =>
            value.Any(c => c > 127);

        public void Dispose()
        {
            _authLock.Dispose();
            if (_ownsHttpClient)
            {
                _httpClient.Dispose();
            }
        }
    }
}
