using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace SlimeHelper
{
    /// <summary>
    /// Zero-dependency Windows DPAPI (CryptProtectData / CryptUnprotectData) helper
    /// for encrypting API keys, tokens, and MCP environment secrets bound to the current Windows user.
    /// </summary>
    public static class SecureSettingsCrypto
    {
        public const string Prefix = "dpapi:";
        private const int CryptProtectUiForbidden = 0x1;
        private static readonly byte[] EntropyBytes = Encoding.UTF8.GetBytes("SlimeHelper.Settings.DPAPI.v1");

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DataBlob
        {
            public int cbData;
            public IntPtr pbData;
        }

        [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool CryptProtectData(
            ref DataBlob pDataIn,
            string? szDataDescr,
            ref DataBlob pOptionalEntropy,
            IntPtr pvReserved,
            IntPtr pPromptStruct,
            int dwFlags,
            out DataBlob pDataOut);

        [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool CryptUnprotectData(
            ref DataBlob pDataIn,
            IntPtr ppszDataDescr,
            ref DataBlob pOptionalEntropy,
            IntPtr pvReserved,
            IntPtr pPromptStruct,
            int dwFlags,
            out DataBlob pDataOut);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr LocalFree(IntPtr hMem);

        public static bool IsEncrypted(string? value) =>
            !string.IsNullOrEmpty(value) && value.StartsWith(Prefix, StringComparison.Ordinal);

        /// <summary>
        /// Encrypts a secret string for the current Windows user using DPAPI.
        /// Already-encrypted values (prefixed with "dpapi:") are returned unchanged.
        /// </summary>
        public static string Protect(string? plainText)
        {
            if (string.IsNullOrEmpty(plainText)) return "";
            if (IsEncrypted(plainText)) return plainText;
            if (!OperatingSystem.IsWindows()) return plainText;

            byte[] inputBytes = Encoding.UTF8.GetBytes(plainText);
            byte[]? protectedBytes = CryptProtect(inputBytes, EntropyBytes);
            if (protectedBytes == null || protectedBytes.Length == 0)
            {
                throw new InvalidOperationException("Failed to encrypt secret with Windows DPAPI.");
            }

            return Prefix + Convert.ToBase64String(protectedBytes);
        }

        /// <summary>
        /// Decrypts a DPAPI-protected string. Legacy plaintext values without the "dpapi:" prefix
        /// are returned as-is to allow seamless automatic migration.
        /// </summary>
        public static string Unprotect(string? value)
        {
            if (string.IsNullOrEmpty(value)) return "";
            if (!IsEncrypted(value)) return value;
            if (!OperatingSystem.IsWindows()) return "";

            try
            {
                byte[] cipherBytes = Convert.FromBase64String(value[Prefix.Length..]);
                byte[]? plainBytes = CryptUnprotect(cipherBytes, EntropyBytes);
                return plainBytes != null ? Encoding.UTF8.GetString(plainBytes) : "";
            }
            catch
            {
                return "";
            }
        }

        /// <summary>
        /// Returns a shallow/deep copy of <paramref name="source"/> with all secret fields DPAPI-encrypted
        /// so the caller's in-memory plaintext settings instance is not mutated.
        /// </summary>
        public static SlimeSettings CreateProtectedCopy(SlimeSettings source)
        {
            var copy = new SlimeSettings
            {
                CurrentSkin = source.CurrentSkin,
                SelectedProvider = source.SelectedProvider,
                GeminiKey = Protect(source.GeminiKey),
                ClaudeKey = Protect(source.ClaudeKey),
                OpenAiCompatibleBaseUrl = source.OpenAiCompatibleBaseUrl,
                OpenAiCompatibleModel = source.OpenAiCompatibleModel,
                OpenAiCompatibleApiKey = Protect(source.OpenAiCompatibleApiKey),
                HybridRoutingEnabled = source.HybridRoutingEnabled,
                FastProvider = source.FastProvider,
                FastBaseUrl = source.FastBaseUrl,
                FastModel = source.FastModel,
                FastApiKey = Protect(source.FastApiKey),
                GitHubToken = Protect(source.GitHubToken),
                SlackToken = Protect(source.SlackToken),
                ObsidianVaultPath = source.ObsidianVaultPath,
                ReposRootPath = source.ReposRootPath,
                ResponseLanguage = source.ResponseLanguage,
                AutoStartWithWindows = source.AutoStartWithWindows,
                AllowDesktopRoaming = source.AllowDesktopRoaming,
                RequireApprovalForSensitiveActions = source.RequireApprovalForSensitiveActions,
                DiscordBridgeEnabled = source.DiscordBridgeEnabled,
                DiscordBotToken = Protect(source.DiscordBotToken),
                DiscordAllowedUserId = source.DiscordAllowedUserId,
                VoiceTtsEnabled = source.VoiceTtsEnabled,
                VoiceTtsEngine = source.VoiceTtsEngine,
                KittenTtsModel = source.KittenTtsModel,
                KittenTtsVoice = source.KittenTtsVoice,
                KittenTtsSpeed = source.KittenTtsSpeed,
                KittenPythonPath = source.KittenPythonPath,
                EdgeTtsVoice = source.EdgeTtsVoice,
                EdgeTtsRate = source.EdgeTtsRate,
                EdgeTtsPitch = source.EdgeTtsPitch,
                VoiceSttProvider = source.VoiceSttProvider,
                GroqApiKey = Protect(source.GroqApiKey),
                WhisperCliPath = source.WhisperCliPath,
                WhisperModelPath = source.WhisperModelPath,
                VoiceVadAutoStopEnabled = source.VoiceVadAutoStopEnabled,
                McpServers = new List<McpServerConfig>()
            };

            if (source.McpServers != null)
            {
                foreach (var srv in source.McpServers)
                {
                    var protectedSrv = new McpServerConfig
                    {
                        Name = srv.Name,
                        Transport = srv.Transport,
                        Command = srv.Command,
                        Arguments = srv.Arguments,
                        Url = srv.Url,
                        Enabled = srv.Enabled,
                        Env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
                        Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                    };

                    if (srv.Env != null)
                    {
                        foreach (var kv in srv.Env)
                        {
                            protectedSrv.Env[kv.Key] = Protect(kv.Value);
                        }
                    }

                    if (srv.Headers != null)
                    {
                        foreach (var kv in srv.Headers)
                        {
                            protectedSrv.Headers[kv.Key] = Protect(kv.Value);
                        }
                    }

                    copy.McpServers.Add(protectedSrv);
                }
            }

            return copy;
        }

        /// <summary>
        /// Decrypts all secret fields on <paramref name="settings"/> in-place.
        /// Sets <paramref name="hadPlaintextSecrets"/> to true if any non-empty secret was stored in plaintext.
        /// </summary>
        public static void UnprotectInPlace(SlimeSettings settings, out bool hadPlaintextSecrets)
        {
            bool foundPlaintext = false;

            string UnprotectField(string? raw)
            {
                if (string.IsNullOrEmpty(raw)) return "";
                if (!IsEncrypted(raw))
                {
                    foundPlaintext = true;
                    return raw;
                }
                return Unprotect(raw);
            }

            settings.GeminiKey = UnprotectField(settings.GeminiKey);
            settings.ClaudeKey = UnprotectField(settings.ClaudeKey);
            settings.OpenAiCompatibleApiKey = UnprotectField(settings.OpenAiCompatibleApiKey);
            settings.FastApiKey = UnprotectField(settings.FastApiKey);
            settings.GitHubToken = UnprotectField(settings.GitHubToken);
            settings.SlackToken = UnprotectField(settings.SlackToken);
            settings.DiscordBotToken = UnprotectField(settings.DiscordBotToken);
            settings.GroqApiKey = UnprotectField(settings.GroqApiKey);

            if (settings.McpServers != null)
            {
                foreach (var srv in settings.McpServers)
                {
                    if (srv.Env != null && srv.Env.Count > 0)
                    {
                        var keys = new List<string>(srv.Env.Keys);
                        foreach (string k in keys)
                        {
                            srv.Env[k] = UnprotectField(srv.Env[k]);
                        }
                    }

                    if (srv.Headers != null && srv.Headers.Count > 0)
                    {
                        var keys = new List<string>(srv.Headers.Keys);
                        foreach (string k in keys)
                        {
                            srv.Headers[k] = UnprotectField(srv.Headers[k]);
                        }
                    }
                }
            }

            hadPlaintextSecrets = foundPlaintext;
        }

        private static byte[]? CryptProtect(byte[] data, byte[] entropy)
        {
            var dataIn = new DataBlob();
            var entropyBlob = new DataBlob();
            var dataOut = new DataBlob();

            try
            {
                dataIn = CreateBlob(data);
                entropyBlob = CreateBlob(entropy);

                if (!CryptProtectData(
                    ref dataIn,
                    "SlimeHelperSecret",
                    ref entropyBlob,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    CryptProtectUiForbidden,
                    out dataOut))
                {
                    return null;
                }

                byte[] result = new byte[dataOut.cbData];
                Marshal.Copy(dataOut.pbData, result, 0, dataOut.cbData);
                return result;
            }
            finally
            {
                FreeHGlobalBlob(ref dataIn);
                FreeHGlobalBlob(ref entropyBlob);
                if (dataOut.pbData != IntPtr.Zero) LocalFree(dataOut.pbData);
            }
        }

        private static byte[]? CryptUnprotect(byte[] cipherData, byte[] entropy)
        {
            var dataIn = new DataBlob();
            var entropyBlob = new DataBlob();
            var dataOut = new DataBlob();

            try
            {
                dataIn = CreateBlob(cipherData);
                entropyBlob = CreateBlob(entropy);

                if (!CryptUnprotectData(
                    ref dataIn,
                    IntPtr.Zero,
                    ref entropyBlob,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    CryptProtectUiForbidden,
                    out dataOut))
                {
                    return null;
                }

                byte[] result = new byte[dataOut.cbData];
                Marshal.Copy(dataOut.pbData, result, 0, dataOut.cbData);
                return result;
            }
            finally
            {
                FreeHGlobalBlob(ref dataIn);
                FreeHGlobalBlob(ref entropyBlob);
                if (dataOut.pbData != IntPtr.Zero) LocalFree(dataOut.pbData);
            }
        }

        private static DataBlob CreateBlob(byte[] bytes)
        {
            IntPtr ptr = Marshal.AllocHGlobal(bytes.Length);
            Marshal.Copy(bytes, 0, ptr, bytes.Length);
            return new DataBlob { cbData = bytes.Length, pbData = ptr };
        }

        private static void FreeHGlobalBlob(ref DataBlob blob)
        {
            if (blob.pbData != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(blob.pbData);
                blob.pbData = IntPtr.Zero;
                blob.cbData = 0;
            }
        }
    }
}
