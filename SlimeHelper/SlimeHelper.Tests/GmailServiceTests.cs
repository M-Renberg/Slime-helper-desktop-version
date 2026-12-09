using System;
using System.Text;
using System.Text.Json.Nodes;
using SlimeHelper;
using Xunit;

namespace SlimeHelper.Tests
{
    public sealed class GmailServiceTests
    {
        [Fact]
        public void BuildRawMimeBase64Url_EncodesSwedishUtf8AndPreventsHeaderInjection()
        {
            string raw = GmailService.BuildRawMimeBase64Url(
                to: "alice@example.com\r\nBcc: evil@example.com",
                subject: "Möte imorgon kl 09:00 — ÅÄÖ",
                body: "Hej! Här är utkastet för sprint-mötet.");

            string mime = GmailService.DecodeBase64Url(raw);
            // Header injection CR/LF must be stripped onto a single To: line
            Assert.DoesNotContain("\r\nBcc:", mime);
            Assert.Contains("To: alice@example.com", mime);
            // Non-ASCII subject must be RFC 2047 UTF-8 Base64 encoded
            Assert.Contains("Subject: =?UTF-8?B?", mime);
            Assert.Contains("Content-Type: text/plain; charset=\"UTF-8\"", mime);

            // Base64 body decodes back to exact Swedish UTF-8 text
            int splitIdx = mime.IndexOf("\r\n\r\n", StringComparison.Ordinal);
            Assert.True(splitIdx > 0);
            string bodyB64 = mime[(splitIdx + 4)..].Trim();
            string decodedBody = Encoding.UTF8.GetString(Convert.FromBase64String(bodyB64));
            Assert.Equal("Hej! Här är utkastet för sprint-mötet.", decodedBody);
        }

        [Fact]
        public void ParseDetail_ExtractsPlainTextFromMultipartPayload()
        {
            string plainB64 = GmailService.EncodeBase64Url(Encoding.UTF8.GetBytes("Hello from plain text part!\nLine 2."));
            string htmlB64 = GmailService.EncodeBase64Url(Encoding.UTF8.GetBytes("<p>Hello from <b>HTML</b></p>"));

            string json = $$"""
            {
              "id": "msg-123",
              "threadId": "thr-456",
              "snippet": "Hello from plain",
              "payload": {
                "mimeType": "multipart/alternative",
                "headers": [
                  { "name": "From", "value": "Bob <bob@example.com>" },
                  { "name": "To", "value": "me@example.com" },
                  { "name": "Subject", "value": "Weekly Sync" },
                  { "name": "Date", "value": "Wed, 9 Dec 2026 10:00:00 +0100" }
                ],
                "parts": [
                  { "mimeType": "text/plain", "body": { "data": "{{plainB64}}" } },
                  { "mimeType": "text/html", "body": { "data": "{{htmlB64}}" } }
                ]
              }
            }
            """;

            var detail = GmailService.ParseDetail(json);
            Assert.NotNull(detail);
            Assert.Equal("msg-123", detail!.Id);
            Assert.Equal("thr-456", detail.ThreadId);
            Assert.Equal("Bob <bob@example.com>", detail.From);
            Assert.Equal("Weekly Sync", detail.Subject);
            Assert.Contains("Hello from plain text part!", detail.BodyText);
        }

        [Fact]
        public void StripHtml_RemovesScriptsStylesAndTagsCleanly()
        {
            string html = "<html><head><style>.x{color:red;}</style><script>alert(1)</script></head><body><p>Hello &amp; welcome!</p><div>Second line</div></body></html>";
            string text = GmailService.StripHtml(html);

            Assert.DoesNotContain("alert", text);
            Assert.DoesNotContain("color:red", text);
            Assert.Contains("Hello & welcome!", text);
            Assert.Contains("Second line", text);
        }

        [Fact]
        public void NativeToolClassification_SearchAndReadAreReadOnly_DraftIsNot()
        {
            Assert.True(SlimeToolManager.IsReadOnlyTool("search_emails"));
            Assert.True(SlimeToolManager.IsReadOnlyTool("read_email"));
            Assert.False(SlimeToolManager.IsReadOnlyTool("create_email_draft"));
        }
    }
}
