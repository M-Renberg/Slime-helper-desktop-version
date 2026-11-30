using System.IO;
using System.Text.RegularExpressions;

namespace SlimeHelper
{
    public static partial class SlimeToolManager
    {
        public sealed record WebQueryRequest(
            string Kind, // "search" or "fetch"
            string QueryOrUrl);

        private static readonly List<WebQueryRequest> PendingWebQueries = new();

        public static Func<string, string?>? WebFetchProvider { get; set; }
        public static Func<string, string?>? WebSearchProvider { get; set; }

        public static List<WebQueryRequest> TakePendingWebQueries()
        {
            lock (PendingWebQueries)
            {
                var copy = PendingWebQueries.ToList();
                PendingWebQueries.Clear();
                return copy;
            }
        }

        private static readonly System.Net.Http.HttpClient WebHttpClient = CreateWebHttpClient();

        private static System.Net.Http.HttpClient CreateWebHttpClient()
        {
            var handler = new System.Net.Http.SocketsHttpHandler
            {
                AutomaticDecompression = System.Net.DecompressionMethods.All,
                AllowAutoRedirect = false, // Validate every redirect hop against SSRF rules
                PooledConnectionLifetime = TimeSpan.FromMinutes(10)
            };
            var client = new System.Net.Http.HttpClient(handler)
            {
                Timeout = TimeSpan.FromSeconds(10),
                MaxResponseContentBufferSize = 2 * 1024 * 1024 // Cap response buffer at 2 MB
            };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) SlimeHelper/4.0");
            return client;
        }

        /// <summary>
        /// Validates that a URL is an external public http/https URL (rejects file://, localhost, loopback, IPv6 local, and private/link-local IPs).
        /// </summary>
        public static bool IsSafePublicHttpUrl(string? rawUrl, out Uri? validUri, out string error)
        {
            validUri = null;
            error = "";
            if (string.IsNullOrWhiteSpace(rawUrl))
            {
                error = "URL cannot be empty.";
                return false;
            }

            string candidate = rawUrl.Trim();
            if (candidate.Contains("://", StringComparison.Ordinal))
            {
                if (!candidate.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                    !candidate.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    error = "Only http:// and https:// URLs are allowed.";
                    return false;
                }
            }
            else
            {
                candidate = "https://" + candidate;
            }

            if (!Uri.TryCreate(candidate, UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                error = "Only http:// and https:// URLs are allowed.";
                return false;
            }

            string host = uri.Host.ToLowerInvariant().Trim('[', ']');
            if (host is "localhost" or "127.0.0.1" or "::1" or "0.0.0.0" or "::" ||
                host.EndsWith(".local", StringComparison.OrdinalIgnoreCase) ||
                host.EndsWith(".internal", StringComparison.OrdinalIgnoreCase))
            {
                error = "Localhost and internal network addresses are blocked for security.";
                return false;
            }

            if (System.Net.IPAddress.TryParse(host, out var ip))
            {
                if (ip.IsIPv4MappedToIPv6)
                {
                    ip = ip.MapToIPv4();
                }

                if (System.Net.IPAddress.IsLoopback(ip) ||
                    ip.Equals(System.Net.IPAddress.Any) ||
                    ip.Equals(System.Net.IPAddress.IPv6Any) ||
                    ip.IsIPv6LinkLocal ||
                    ip.IsIPv6SiteLocal)
                {
                    error = "Loopback and local IP addresses are blocked.";
                    return false;
                }

                byte[] bytes = ip.GetAddressBytes();
                if (bytes.Length == 4)
                {
                    // Block 0.0.0.0/8, 10.0.0.0/8, 127.0.0.0/8, 172.16.0.0/12, 192.168.0.0/16, 169.254.0.0/16
                    if (bytes[0] == 0 ||
                        bytes[0] == 10 ||
                        bytes[0] == 127 ||
                        (bytes[0] == 172 && bytes[1] is >= 16 and <= 31) ||
                        (bytes[0] == 192 && bytes[1] == 168) ||
                        (bytes[0] == 169 && bytes[1] == 254))
                    {
                        error = "Private and link-local IP addresses are blocked.";
                        return false;
                    }
                }
                else if (bytes.Length == 16)
                {
                    // Block IPv6 Unique Local Addresses (fc00::/7 -> 0xFC or 0xFD)
                    if ((bytes[0] & 0xFE) == 0xFC)
                    {
                        error = "Private IPv6 unique local addresses are blocked.";
                        return false;
                    }
                }
            }

            validUri = uri;
            return true;
        }

        /// <summary>
        /// Converts raw HTML into clean, readable Markdown-like text for LLM consumption.
        /// </summary>
        public static string ConvertHtmlToReadableText(string? html, int maxChars = 10000)
        {
            if (string.IsNullOrWhiteSpace(html)) return "";

            string text = html;
            // Remove script, style, svg, noscript, nav, footer blocks
            text = Regex.Replace(text, @"<(?:script|style|svg|noscript|head|iframe)[^>]*>[\s\S]*?</(?:script|style|svg|noscript|head|iframe)>", " ", RegexOptions.IgnoreCase);
            text = Regex.Replace(text, @"<!--[\s\S]*?-->", " ");

            // Convert headings, list items, paragraphs, and line breaks into readable structure
            text = Regex.Replace(text, @"<h[1-6][^>]*>([\s\S]*?)</h[1-6]>", "\n\n## $1\n", RegexOptions.IgnoreCase);
            text = Regex.Replace(text, @"<li[^>]*>([\s\S]*?)</li>", "\n- $1", RegexOptions.IgnoreCase);
            text = Regex.Replace(text, @"<(?:p|div|section|article|tr|br|hr)[^>]*>", "\n", RegexOptions.IgnoreCase);
            text = Regex.Replace(text, @"<[^>]+>", " ");

            text = System.Net.WebUtility.HtmlDecode(text);
            // Collapse horizontal whitespace
            text = Regex.Replace(text, @"[ \t]+", " ");
            text = Regex.Replace(text, @"(\r?\n\s*){3,}", "\n\n");
            text = text.Trim();

            if (text.Length > maxChars)
            {
                text = text.Substring(0, maxChars) + "\n... [Content truncated]";
            }

            return text;
        }

        private static async Task<string> ReadBoundedResponseStringAsync(System.Net.Http.HttpResponseMessage resp, int maxBytes = 512 * 1024)
        {
            using var stream = await resp.Content.ReadAsStreamAsync();
            using var reader = new StreamReader(stream, System.Text.Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            char[] buffer = new char[Math.Min(maxBytes, 64 * 1024)];
            int totalRead = 0;
            var sb = new System.Text.StringBuilder();
            while (totalRead < maxBytes)
            {
                int toRead = Math.Min(buffer.Length, maxBytes - totalRead);
                int read = await reader.ReadAsync(buffer, 0, toRead);
                if (read <= 0) break;
                sb.Append(buffer, 0, read);
                totalRead += read;
            }
            return sb.ToString();
        }

        public static async Task<string> FetchUrlContentAsync(string rawUrl, int maxChars = 10000)
        {
            if (WebFetchProvider != null)
            {
                return WebFetchProvider(rawUrl) ?? "";
            }

            if (!IsSafePublicHttpUrl(rawUrl, out var currentUri, out string err) || currentUri == null)
            {
                return $"Blocked URL '{rawUrl}': {err}";
            }

            try
            {
                const int maxRedirects = 5;
                for (int hop = 0; hop <= maxRedirects; hop++)
                {
                    using var req = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Get, currentUri);
                    using var resp = await WebHttpClient.SendAsync(req, System.Net.Http.HttpCompletionOption.ResponseHeadersRead);

                    int code = (int)resp.StatusCode;
                    if (code is 301 or 302 or 303 or 307 or 308 && resp.Headers.Location != null)
                    {
                        if (hop == maxRedirects)
                        {
                            return $"Too many redirects when fetching {rawUrl}.";
                        }

                        Uri nextUri = resp.Headers.Location.IsAbsoluteUri
                            ? resp.Headers.Location
                            : new Uri(currentUri, resp.Headers.Location);

                        if (!IsSafePublicHttpUrl(nextUri.ToString(), out var safeNext, out string redirErr) || safeNext == null)
                        {
                            return $"Blocked redirect from '{currentUri}' to '{nextUri}': {redirErr}";
                        }

                        currentUri = safeNext;
                        continue;
                    }

                    if (!resp.IsSuccessStatusCode)
                    {
                        return $"HTTP {code} ({resp.ReasonPhrase}) when fetching {currentUri}";
                    }

                    string raw = await ReadBoundedResponseStringAsync(resp);
                    string contentType = resp.Content.Headers.ContentType?.MediaType ?? "";
                    if (contentType.Contains("json", StringComparison.OrdinalIgnoreCase) ||
                        contentType.Contains("plain", StringComparison.OrdinalIgnoreCase) ||
                        contentType.Contains("markdown", StringComparison.OrdinalIgnoreCase))
                    {
                        return raw.Length > maxChars ? raw.Substring(0, maxChars) + "\n... [Content truncated]" : raw;
                    }

                    return ConvertHtmlToReadableText(raw, maxChars);
                }

                return $"Could not fetch '{rawUrl}'.";
            }
            catch (Exception ex)
            {
                return $"Error fetching '{currentUri}': {ex.Message}";
            }
        }

        public static string FetchUrlContentSync(string rawUrl, int maxChars = 10000) =>
            FetchUrlContentAsync(rawUrl, maxChars).GetAwaiter().GetResult();

        public static async Task<string> SearchWebAsync(string query, int maxResults = 6)
        {
            if (WebSearchProvider != null)
            {
                return WebSearchProvider(query) ?? "";
            }

            if (string.IsNullOrWhiteSpace(query))
                return "Search query cannot be empty.";

            try
            {
                string url = $"https://html.duckduckgo.com/html/?q={Uri.EscapeDataString(query.Trim())}";
                using var req = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Get, url);
                using var resp = await WebHttpClient.SendAsync(req, System.Net.Http.HttpCompletionOption.ResponseHeadersRead);
                if (!resp.IsSuccessStatusCode)
                {
                    return $"Web search returned HTTP {(int)resp.StatusCode}.";
                }

                string html = await ReadBoundedResponseStringAsync(resp);
                var matches = Regex.Matches(
                    html,
                    @"<a[^>]*class=""result__a""[^>]*href=""(?<href>[^""]+)""[^>]*>(?<title>[\s\S]*?)</a>[\s\S]*?(?:<a[^>]*class=""result__snippet""[^>]*>(?<snippet>[\s\S]*?)</a>|<div[^>]*class=""result__snippet""[^>]*>(?<snippet>[\s\S]*?)</div>)",
                    RegexOptions.IgnoreCase);

                var sb = new System.Text.StringBuilder();
                int count = 0;
                foreach (Match m in matches)
                {
                    if (count >= maxResults) break;
                    string title = ConvertHtmlToReadableText(m.Groups["title"].Value, 200).Replace("\n", " ").Trim();
                    string snippet = ConvertHtmlToReadableText(m.Groups["snippet"].Value, 350).Replace("\n", " ").Trim();
                    string href = System.Net.WebUtility.HtmlDecode(m.Groups["href"].Value);

                    var uddgMatch = Regex.Match(href, @"[?&]uddg=([^&]+)");
                    if (uddgMatch.Success)
                    {
                        href = Uri.UnescapeDataString(uddgMatch.Groups[1].Value);
                    }

                    if (string.IsNullOrWhiteSpace(title)) continue;
                    count++;
                    sb.AppendLine($"{count}. {title}");
                    if (!string.IsNullOrWhiteSpace(href)) sb.AppendLine($"   URL: {href}");
                    if (!string.IsNullOrWhiteSpace(snippet)) sb.AppendLine($"   Snippet: {snippet}");
                }

                if (count == 0)
                {
                    string fallbackText = ConvertHtmlToReadableText(html, 2500);
                    return string.IsNullOrWhiteSpace(fallbackText)
                        ? $"No web search results found for '{query}'."
                        : fallbackText;
                }

                return sb.ToString().TrimEnd();
            }
            catch (Exception ex)
            {
                return $"Web search error: {ex.Message}";
            }
        }

        public static string SearchWebSync(string query, int maxResults = 6) =>
            SearchWebAsync(query, maxResults).GetAwaiter().GetResult();
    }
}
