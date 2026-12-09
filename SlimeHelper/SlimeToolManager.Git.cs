using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;

namespace SlimeHelper
{
    public static partial class SlimeToolManager
    {
        // --- Safe Read-Only & Local Commit Git Tools (GIT_STATUS, GIT_DIFF, GIT_LOG, GIT_COMMIT) ---

        private static string ProcessGitReadTools(string response, string basePath, string activeThread, ref string followUpPrompt)
        {
            string result = response;
            var outputs = new List<string>();

            result = Regex.Replace(result, @"\[GIT_STATUS(?::\s*[^\]]*)?\]", _ =>
            {
                if (!Directory.Exists(Path.Combine(basePath, ".git")))
                {
                    outputs.Add($"[GIT STATUS for {activeThread}]\nNot a Git repository.");
                    return "\n*(I'm looking at git status... 🔍)*\n";
                }

                string statusOut = RunReadOnlyGit(basePath, "status", "--short", "--branch");
                outputs.Add($"[GIT STATUS for {activeThread}]\n{(string.IsNullOrWhiteSpace(statusOut) ? "Clean working tree." : statusOut)}");
                return "\n*(I'm looking at git status... 🔍)*\n";
            }, RegexOptions.IgnoreCase);

            result = Regex.Replace(result, @"\[GIT_DIFF(?::\s*([^\]]*))?\]", m =>
            {
                string rawArg = m.Groups[1].Success ? m.Groups[1].Value.Trim() : "";
                string[] gitArgs = ["diff"];
                string[] cachedArgs = ["diff", "--cached"];

                if (!string.IsNullOrEmpty(rawArg))
                {
                    string rel = StripTagPrefix(basePath, rawArg, activeThread);
                    string? full = ResolveSafePath(basePath, rel);
                    if (full == null)
                    {
                        outputs.Add($"[GIT DIFF: '{rawArg}' - ACCESS DENIED: path is outside the workspace]");
                        return $"\n*(I'm not allowed to read {rawArg} 🔒)*\n";
                    }
                    if (IsSensitivePath(basePath, full))
                    {
                        outputs.Add($"[GIT DIFF: '{rawArg}' - ACCESS DENIED: '{rel}' is a protected file]");
                        return $"\n*(I'm not allowed to read {rawArg} 🔒)*\n";
                    }
                    string safeRel = Path.GetRelativePath(basePath, full).Replace('\\', '/');
                    gitArgs = ["diff", "--", safeRel];
                    cachedArgs = ["diff", "--cached", "--", safeRel];
                }

                string diffOut = RunReadOnlyGit(basePath, gitArgs);
                if (string.IsNullOrWhiteSpace(diffOut))
                {
                    diffOut = RunReadOnlyGit(basePath, cachedArgs);
                }

                const int maxDiffChars = 12000;
                if (diffOut.Length > maxDiffChars)
                {
                    diffOut = diffOut.Substring(0, maxDiffChars) + "\n... [Diff truncated after 12000 characters]";
                }

                string label = string.IsNullOrEmpty(rawArg) ? activeThread : rawArg;
                outputs.Add($"[GIT DIFF for {label}]\n{(string.IsNullOrWhiteSpace(diffOut) ? "No uncommitted diff." : diffOut)}");
                return "\n*(I'm reading git diff... 📖)*\n";
            }, RegexOptions.IgnoreCase);

            result = Regex.Replace(result, @"\[GIT_LOG(?::\s*([^\]]*))?\]", m =>
            {
                int count = 10;
                if (m.Groups[1].Success && int.TryParse(m.Groups[1].Value.Trim(), out int parsed) && parsed > 0)
                {
                    count = Math.Clamp(parsed, 1, 30);
                }

                string logOut = RunReadOnlyGit(basePath, "log", "-n", count.ToString(), "--oneline", "--decorate");
                outputs.Add($"[GIT LOG (last {count} commits)]\n{(string.IsNullOrWhiteSpace(logOut) ? "No commits found." : logOut)}");
                return "\n*(I'm reading git log... 📖)*\n";
            }, RegexOptions.IgnoreCase);

            result = Regex.Replace(result, @"\[GIT_COMMIT:\s*([^\]]+)\]", m =>
            {
                string rawMsg = m.Groups[1].Value.Trim();
                var (ok, commitFeedback, uiLine) = ExecuteSafeGitCommit(basePath, activeThread, rawMsg);
                outputs.Add(commitFeedback);
                return $"\n{uiLine}\n";
            }, RegexOptions.IgnoreCase);

            if (outputs.Count > 0)
            {
                string block = string.Join("\n\n", outputs);
                followUpPrompt = string.IsNullOrEmpty(followUpPrompt) ? block : followUpPrompt + "\n\n" + block;
            }

            return result;
        }

        private static (bool Success, string Feedback, string UiLine) ExecuteSafeGitCommit(string basePath, string activeThread, string commitMessage)
        {
            if (string.IsNullOrWhiteSpace(commitMessage))
            {
                return (false, "[GIT COMMIT: FAILED - commit message cannot be empty]", "*(I couldn't commit: empty commit message ❌)*");
            }

            if (!Directory.Exists(Path.Combine(basePath, ".git")))
            {
                return (false, $"[GIT COMMIT: FAILED - {activeThread} is not a Git repository]", "*(I couldn't commit: not a Git repository ❌)*");
            }

            // Sanitize single-line commit message
            string cleanMsg = commitMessage.Replace("\r", " ").Replace("\n", " ").Trim().Trim('"');
            if (string.IsNullOrWhiteSpace(cleanMsg))
            {
                return (false, "[GIT COMMIT: FAILED - commit message cannot be empty]", "*(I couldn't commit: empty commit message ❌)*");
            }

            string porcelain = RunReadOnlyGit(basePath, "status", "--porcelain");
            if (string.IsNullOrWhiteSpace(porcelain))
            {
                return (false, "[GIT COMMIT: NOTHING TO COMMIT - working tree is clean]", "*(I tried to commit, but there are no uncommitted changes ❌)*");
            }

            var safeFilesToStage = new List<string>();
            var skippedProtected = new List<string>();

            foreach (var rawLine in porcelain.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                string line = rawLine.TrimEnd('\r');
                if (line.Length < 4) continue;
                string relPath = line.Substring(3).Trim().Trim('"');
                int arrowIdx = relPath.IndexOf(" -> ", StringComparison.Ordinal);
                if (arrowIdx >= 0) relPath = relPath.Substring(arrowIdx + 4).Trim().Trim('"');

                string? full = ResolveSafePath(basePath, relPath);
                if (full == null || IsSensitivePath(basePath, full) || IsNoWritePath(basePath, full))
                {
                    skippedProtected.Add(relPath);
                    continue;
                }

                safeFilesToStage.Add(relPath);
            }

            if (safeFilesToStage.Count == 0)
            {
                return (false,
                        $"[GIT COMMIT: REFUSED - all modified files are protected/sensitive ({string.Join(", ", skippedProtected)}) and cannot be committed]",
                        "*(I'm not allowed to commit protected secret files 🔒)*");
            }

            string fileListPreview = string.Join("\n", safeFilesToStage.Take(15).Select(f => $"  • {f}"));
            if (safeFilesToStage.Count > 15) fileListPreview += $"\n  ... (+{safeFilesToStage.Count - 15} more)";

            string confirmText = $"Slime wants to create a LOCAL Git commit in {activeThread} ({basePath}):\n\n" +
                                 $"Commit message:\n    \"{cleanMsg}\"\n\n" +
                                 $"Files to stage & commit ({safeFilesToStage.Count}):\n{fileListPreview}\n\n" +
                                 "(Note: Slime NEVER runs git push. This only commits locally.)\n\nAllow this local commit?";

            bool allowed = false;
            try { allowed = ConfirmRun?.Invoke("Slime wants to create a local Git commit", confirmText) ?? false; }
            catch { allowed = false; }

            if (!allowed)
            {
                return (false,
                        "[GIT COMMIT: NOT RUN - the user declined the commit confirmation dialog. Do not retry unless asked.]",
                        "*(I didn't commit: cancelled by user 🔒)*");
            }

            // Unstage any protected/sensitive files in case they were previously staged in the git index
            foreach (var prot in skippedProtected)
            {
                RunGitWithArgs(basePath, ["reset", "HEAD", "--", prot]);
            }

            // Stage only the verified non-sensitive files (including deletions via -A)
            foreach (var rel in safeFilesToStage)
            {
                RunGitWithArgs(basePath, ["add", "-A", "--", rel]);
            }

            var (exitCode, commitOut) = RunGitWithArgs(basePath, ["commit", "-m", cleanMsg]);
            if (exitCode != 0)
            {
                return (false, $"[GIT COMMIT: FAILED (exit code {exitCode})]\n{commitOut}", $"*(I couldn't commit: git returned an error ❌)*");
            }

            ModificationCount++;
            string ui = $"*(I committed {safeFilesToStage.Count} file(s): \"{cleanMsg}\" ✅)*";
            AddActivity(ui);
            string skippedNote = skippedProtected.Count > 0
                ? $"\n(Skipped protected files: {string.Join(", ", skippedProtected)})"
                : "";
            return (true, $"[GIT COMMIT: SUCCEEDED]\n{commitOut}{skippedNote}", ui);
        }

        private static (int ExitCode, string Output) RunGitWithArgs(string workingDir, IReadOnlyList<string> args)
        {
            try
            {
                ProcessStartInfo psi;
                if (WslBridgeService.TryParseWslUncPath(workingDir, out string distro, out string linuxDir))
                {
                    psi = WslBridgeService.BuildWslExecStartInfo(distro, linuxDir, "git", args);
                }
                else
                {
                    psi = new ProcessStartInfo
                    {
                        FileName = "git",
                        WorkingDirectory = workingDir,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        StandardOutputEncoding = System.Text.Encoding.UTF8,
                        StandardErrorEncoding = System.Text.Encoding.UTF8
                    };
                    foreach (var a in args) psi.ArgumentList.Add(a);
                }

                using var proc = Process.Start(psi);
                if (proc == null) return (-1, "Could not start git.");

                var stdoutTask = proc.StandardOutput.ReadToEndAsync();
                var stderrTask = proc.StandardError.ReadToEndAsync();
                if (!proc.WaitForExit(6000))
                {
                    try { proc.Kill(true); } catch { }
                    return (-1, "Git command timed out.");
                }
                Task.WaitAll(stdoutTask, stderrTask);
                string stdout = stdoutTask.Result.Trim();
                string stderr = stderrTask.Result.Trim();
                string combined = !string.IsNullOrWhiteSpace(stdout) ? stdout : stderr;
                return (proc.ExitCode, combined);
            }
            catch (Exception ex)
            {
                return (-1, ex.Message);
            }
        }

        private static string RunReadOnlyGit(string workingDir, params string[] args)
        {
            if (string.IsNullOrWhiteSpace(workingDir) || !Directory.Exists(workingDir))
                return "";

            try
            {
                ProcessStartInfo psi;
                if (WslBridgeService.TryParseWslUncPath(workingDir, out string distro, out string linuxDir))
                {
                    psi = WslBridgeService.BuildWslExecStartInfo(distro, linuxDir, "git", args);
                }
                else
                {
                    psi = new ProcessStartInfo
                    {
                        FileName = "git",
                        WorkingDirectory = workingDir,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        StandardOutputEncoding = System.Text.Encoding.UTF8,
                        StandardErrorEncoding = System.Text.Encoding.UTF8
                    };
                    foreach (var a in args) psi.ArgumentList.Add(a);
                }

                using var proc = Process.Start(psi);
                if (proc == null) return "";

                var stdoutTask = proc.StandardOutput.ReadToEndAsync();
                var stderrTask = proc.StandardError.ReadToEndAsync();

                if (!proc.WaitForExit(4000))
                {
                    try { proc.Kill(true); } catch { }
                    return "Git command timed out.";
                }

                Task.WaitAll(stdoutTask, stderrTask);
                string stdout = stdoutTask.Result.Trim();
                string stderr = stderrTask.Result.Trim();

                return !string.IsNullOrWhiteSpace(stdout) ? stdout : stderr;
            }
            catch (Exception ex)
            {
                return $"Git error: {ex.Message}";
            }
        }
    }
}
