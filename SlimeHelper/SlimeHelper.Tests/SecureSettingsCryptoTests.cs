using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Xunit;

namespace SlimeHelper.Tests
{
    public class SecureSettingsCryptoTests
    {
        [Fact]
        public void ProtectAndUnprotect_RoundTripsSecret_AndUsesDpapiPrefix()
        {
            const string secret = "sk-test-secret-key-1234567890";

            string encrypted = SecureSettingsCrypto.Protect(secret);

            Assert.True(SecureSettingsCrypto.IsEncrypted(encrypted));
            Assert.NotEqual(secret, encrypted);
            Assert.DoesNotContain(secret, encrypted, StringComparison.Ordinal);
            Assert.Equal(secret, SecureSettingsCrypto.Unprotect(encrypted));
        }

        [Fact]
        public void Protect_IsIdempotent_WhenAlreadyEncrypted()
        {
            string encryptedOnce = SecureSettingsCrypto.Protect("my-token");
            string encryptedTwice = SecureSettingsCrypto.Protect(encryptedOnce);

            Assert.Equal(encryptedOnce, encryptedTwice);
            Assert.Equal("my-token", SecureSettingsCrypto.Unprotect(encryptedTwice));
        }

        [Fact]
        public void Unprotect_ReturnsLegacyPlaintextUnchanged_AndHandlesCorruptedCiphertextSafely()
        {
            Assert.Equal("legacy-plaintext-key", SecureSettingsCrypto.Unprotect("legacy-plaintext-key"));
            Assert.Equal("", SecureSettingsCrypto.Unprotect("dpapi:not-valid-base64!!!"));
            Assert.Equal("", SecureSettingsCrypto.Unprotect(""));
            Assert.Equal("", SecureSettingsCrypto.Unprotect(null));
        }

        [Fact]
        public void SlimeSettings_SaveAndLoad_EncryptsSecretsOnDisk_DeletesLegacyTemp_AndPreservesInMemoryObject()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "SlimeTests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                string primaryPath = Path.Combine(tempDir, "primary", "slime_settings.json");
                string legacyPath = Path.Combine(tempDir, "legacy_temp_settings.json");
                File.WriteAllText(legacyPath, "{\"GeminiKey\":\"old-plaintext-leak\"}");

                var settings = new SlimeSettings
                {
                    GeminiKey = "AIza-secret-gemini",
                    ClaudeKey = "sk-ant-secret-claude",
                    GitHubToken = "ghp_secret_github",
                    SlackToken = "xoxp-secret-slack",
                    DiscordBotToken = "discord-secret-token",
                    OpenAiCompatibleApiKey = "sk-openai-secret",
                    McpServers =
                    [
                        new McpServerConfig
                        {
                            Name = "linear",
                            Transport = "http",
                            Url = "https://mcp.linear.app/mcp",
                            Headers = new Dictionary<string, string> { ["Authorization"] = "Bearer lin_secret_123" }
                        },
                        new McpServerConfig
                        {
                            Name = "local-tool",
                            Transport = "stdio",
                            Command = "npx",
                            Arguments = "-y some-mcp",
                            Env = new Dictionary<string, string> { ["API_TOKEN"] = "env_secret_456" }
                        }
                    ]
                };

                SlimeSettings.Save(settings, primaryPath, legacyPath);

                // In-memory object must NOT be mutated
                Assert.Equal("AIza-secret-gemini", settings.GeminiKey);
                Assert.Equal("Bearer lin_secret_123", settings.McpServers[0].Headers["Authorization"]);
                Assert.Equal("env_secret_456", settings.McpServers[1].Env["API_TOKEN"]);

                // Legacy temp file must be deleted
                Assert.False(File.Exists(legacyPath));

                // Disk JSON must NOT contain any plaintext secrets
                string diskJson = File.ReadAllText(primaryPath);
                Assert.DoesNotContain("AIza-secret-gemini", diskJson);
                Assert.DoesNotContain("sk-ant-secret-claude", diskJson);
                Assert.DoesNotContain("ghp_secret_github", diskJson);
                Assert.DoesNotContain("lin_secret_123", diskJson);
                Assert.DoesNotContain("env_secret_456", diskJson);
                Assert.Contains("dpapi:", diskJson);

                // Load must decrypt everything transparently
                var loaded = SlimeSettings.Load(primaryPath, legacyPath);
                Assert.Equal("AIza-secret-gemini", loaded.GeminiKey);
                Assert.Equal("sk-ant-secret-claude", loaded.ClaudeKey);
                Assert.Equal("ghp_secret_github", loaded.GitHubToken);
                Assert.Equal("xoxp-secret-slack", loaded.SlackToken);
                Assert.Equal("discord-secret-token", loaded.DiscordBotToken);
                Assert.Equal("sk-openai-secret", loaded.OpenAiCompatibleApiKey);
                Assert.Equal("Bearer lin_secret_123", loaded.McpServers[0].Headers["Authorization"]);
                Assert.Equal("env_secret_456", loaded.McpServers[1].Env["API_TOKEN"]);
            }
            finally
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }

        [Fact]
        public void SlimeSettings_Load_AutoMigratesLegacyPlaintextFileToDpapi()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "SlimeTests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                string primaryPath = Path.Combine(tempDir, "slime_settings.json");
                string legacyPath = Path.Combine(tempDir, "legacy.json");

                var legacyPlain = new SlimeSettings { GeminiKey = "plaintext-gemini-999" };
                File.WriteAllText(legacyPath, JsonSerializer.Serialize(legacyPlain));

                var loaded = SlimeSettings.Load(primaryPath, legacyPath);

                Assert.Equal("plaintext-gemini-999", loaded.GeminiKey);
                Assert.True(File.Exists(primaryPath));
                Assert.False(File.Exists(legacyPath));
                Assert.DoesNotContain("plaintext-gemini-999", File.ReadAllText(primaryPath));
                Assert.Contains("dpapi:", File.ReadAllText(primaryPath));
            }
            finally
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }
    }
}
