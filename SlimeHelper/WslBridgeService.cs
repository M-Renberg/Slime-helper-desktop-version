using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace SlimeHelper
{
    /// <summary>
    /// Zero-dependency Windows Subsystem for Linux (WSL) bridge:
    /// discovers installed WSL distros, converts seamlessly between Linux paths (/home/...)
    /// and Windows UNC paths (\\wsl.localhost\&lt;distro&gt;\...), and runs git/shell commands
    /// natively inside WSL when targeting WSL-hosted repositories.
    /// </summary>
    public static class WslBridgeService
    {
        private static readonly object CacheLock = new();
        private static List<string>? _cachedDistros;
        private static DateTime _cachedAtUtc = DateTime.MinValue;

        public static bool IsWslUncPath(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            string p = path.Trim();
            return p.StartsWith(@"\\wsl.localhost\", StringComparison.OrdinalIgnoreCase) ||
                   p.StartsWith(@"\\wsl$\", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Parses a Windows WSL UNC path (e.g. <c>\\wsl.localhost\Ubuntu\home\mikko\app</c> or <c>\\wsl$\Ubuntu\...</c>)
        /// into its distro name and Linux absolute path (<c>/home/mikko/app</c>).
        /// </summary>
        public static bool TryParseWslUncPath(string? path, out string distro, out string linuxPath)
        {
            distro = "";
            linuxPath = "";
            if (string.IsNullOrWhiteSpace(path)) return false;

            string p = path.Trim();
            string rest;
            if (p.StartsWith(@"\\wsl.localhost\", StringComparison.OrdinalIgnoreCase))
            {
                rest = p[@"\\wsl.localhost\".Length..];
            }
            else if (p.StartsWith(@"\\wsl$\", StringComparison.OrdinalIgnoreCase))
            {
                rest = p[@"\\wsl$\".Length..];
            }
            else
            {
                return false;
            }

            rest = rest.TrimStart('\\', '/');
            if (string.IsNullOrWhiteSpace(rest)) return false;

            int sep = rest.IndexOfAny(['\\', '/']);
            if (sep < 0)
            {
                distro = rest;
                linuxPath = "/";
                return true;
            }

            distro = rest[..sep].Trim();
            if (string.IsNullOrWhiteSpace(distro)) return false;

            string tail = rest[(sep + 1)..].Replace('\\', '/').TrimStart('/');
            linuxPath = "/" + tail;
            return true;
        }

        /// <summary>
        /// Converts a WSL distro name and Linux path (e.g. <c>/home/mikko/repos</c>)
        /// into a Windows UNC path (<c>\\wsl.localhost\Ubuntu\home\mikko\repos</c>).
        /// </summary>
        public static string ToWslUncPath(string distro, string? linuxPath = "/")
        {
            string d = (distro ?? "").Trim();
            if (string.IsNullOrWhiteSpace(d)) return "";

            string lp = (linuxPath ?? "/").Trim().Replace('/', '\\').TrimStart('\\');
            return string.IsNullOrEmpty(lp)
                ? $@"\\wsl.localhost\{d}"
                : $@"\\wsl.localhost\{d}\{lp}";
        }

        /// <summary>
        /// Normalizes a user-configured WSL root: accepts either a UNC path (<c>\\wsl.localhost\Ubuntu\home\...</c>)
        /// or a Linux path (<c>/home/user/repos</c>) paired with a distro name.
        /// </summary>
        public static string ResolveConfiguredWslRoot(string? configuredRoot, string? defaultDistro = null)
        {
            if (string.IsNullOrWhiteSpace(configuredRoot)) return "";
            string raw = configuredRoot.Trim();
            if (IsWslUncPath(raw)) return raw;

            if (raw.StartsWith('/'))
            {
                string distro = !string.IsNullOrWhiteSpace(defaultDistro)
                    ? defaultDistro.Trim()
                    : (ListDistros().FirstOrDefault() ?? "");
                if (!string.IsNullOrWhiteSpace(distro))
                {
                    return ToWslUncPath(distro, raw);
                }
            }

            return raw;
        }

        /// <summary>
        /// Parses raw stdout from <c>wsl.exe -l -q</c> (which is UTF-16LE on Windows and often contains null chars / BOM).
        /// </summary>
        public static List<string> ParseDistroListOutput(string? rawOutput)
        {
            if (string.IsNullOrWhiteSpace(rawOutput)) return [];
            string cleaned = rawOutput.Replace("\0", "").Replace("\uFEFF", "");
            return cleaned
                .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                .Select(line => line.Trim())
                .Where(line => !string.IsNullOrWhiteSpace(line) &&
                               !line.StartsWith("Windows Subsystem", StringComparison.OrdinalIgnoreCase) &&
                               !line.StartsWith("docker-desktop", StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        public static List<string> ListDistros(bool forceRefresh = false)
        {
            lock (CacheLock)
            {
                if (!forceRefresh && _cachedDistros != null && (DateTime.UtcNow - _cachedAtUtc).TotalMinutes < 5)
                {
                    return [.. _cachedDistros];
                }
            }

            var distros = new List<string>();
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "wsl.exe",
                    Arguments = "-l -q",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.Unicode
                };

                using var proc = Process.Start(psi);
                if (proc != null)
                {
                    string stdout = proc.StandardOutput.ReadToEnd();
                    if (!proc.WaitForExit(3000))
                    {
                        try { proc.Kill(entireProcessTree: true); } catch { }
                    }
                    else if (proc.ExitCode == 0)
                    {
                        distros = ParseDistroListOutput(stdout);
                    }
                }
            }
            catch { }

            lock (CacheLock)
            {
                _cachedDistros = distros;
                _cachedAtUtc = DateTime.UtcNow;
            }

            return [.. distros];
        }

        /// <summary>
        /// Discovers accessible Windows UNC roots inside WSL (configured root first, then /home/&lt;user&gt; in each installed distro).
        /// </summary>
        public static List<string> DiscoverSearchRoots(string? configuredWslRoot = null)
        {
            var roots = new List<string>();
            var distros = ListDistros();
            string? firstDistro = distros.FirstOrDefault();

            string resolvedConfigured = ResolveConfiguredWslRoot(configuredWslRoot, firstDistro);
            if (!string.IsNullOrWhiteSpace(resolvedConfigured) && Directory.Exists(resolvedConfigured))
            {
                roots.Add(resolvedConfigured);
            }

            foreach (string distro in distros)
            {
                string homeRoot = ToWslUncPath(distro, "/home");
                try
                {
                    if (!Directory.Exists(homeRoot)) continue;
                    foreach (string userDir in Directory.EnumerateDirectories(homeRoot))
                    {
                        string name = Path.GetFileName(userDir);
                        if (!string.IsNullOrWhiteSpace(name) && !name.StartsWith('.'))
                        {
                            roots.Add(userDir);
                        }
                    }
                }
                catch { }
            }

            return roots
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        public static ProcessStartInfo BuildWslCommandStartInfo(string distro, string linuxWorkDir, string bashCommand)
        {
            var psi = new ProcessStartInfo
            {
                FileName = "wsl.exe",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            psi.ArgumentList.Add("-d");
            psi.ArgumentList.Add(distro);
            psi.ArgumentList.Add("--cd");
            psi.ArgumentList.Add(string.IsNullOrWhiteSpace(linuxWorkDir) ? "/" : linuxWorkDir);
            psi.ArgumentList.Add("--");
            psi.ArgumentList.Add("bash");
            psi.ArgumentList.Add("-lc");
            psi.ArgumentList.Add(bashCommand);
            return psi;
        }

        public static ProcessStartInfo BuildWslExecStartInfo(string distro, string linuxWorkDir, string executable, IEnumerable<string> args)
        {
            var psi = new ProcessStartInfo
            {
                FileName = "wsl.exe",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            psi.ArgumentList.Add("-d");
            psi.ArgumentList.Add(distro);
            psi.ArgumentList.Add("--cd");
            psi.ArgumentList.Add(string.IsNullOrWhiteSpace(linuxWorkDir) ? "/" : linuxWorkDir);
            psi.ArgumentList.Add("--");
            psi.ArgumentList.Add(executable);
            foreach (string a in args)
            {
                psi.ArgumentList.Add(a);
            }
            return psi;
        }

        public static async Task<(int ExitCode, string Output, bool TimedOut)> RunWslShellCommandAsync(
            string distro,
            string linuxWorkDir,
            string command,
            int timeoutSeconds = 30,
            CancellationToken ct = default)
        {
            var psi = BuildWslCommandStartInfo(distro, linuxWorkDir, command);
            using var proc = Process.Start(psi);
            if (proc == null) return (-1, "Failed to start wsl.exe.", false);

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(timeoutSeconds, 5, 120)));

            var stdoutTask = proc.StandardOutput.ReadToEndAsync(timeoutCts.Token);
            var stderrTask = proc.StandardError.ReadToEndAsync(timeoutCts.Token);

            try
            {
                await proc.WaitForExitAsync(timeoutCts.Token);
            }
            catch (OperationCanceledException)
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
                return (-1, $"WSL command timed out after {timeoutSeconds}s.", true);
            }

            string stdout = await stdoutTask;
            string stderr = await stderrTask;
            string combined = string.IsNullOrWhiteSpace(stderr)
                ? stdout
                : (string.IsNullOrWhiteSpace(stdout) ? stderr : $"{stdout.TrimEnd()}\n[stderr]\n{stderr.TrimEnd()}");

            if (combined.Length > 12_000)
            {
                combined = combined[..12_000] + "\n...[truncated]";
            }

            return (proc.ExitCode, combined.Trim(), false);
        }
    }
}
