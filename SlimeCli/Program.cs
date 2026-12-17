using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace SlimeCli
{
    internal class Program
    {
        private static string SettingsPath
        {
            get
            {
                string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (!string.IsNullOrWhiteSpace(localAppData))
                {
                    string primary = Path.Combine(localAppData, "SlimeHelper", "slime_settings.json");
                    if (File.Exists(primary)) return primary;
                }
                return Path.Combine(Path.GetTempPath(), "slime_settings.json");
            }
        }

        private static readonly string CommandFilePath = Path.Combine(Path.GetTempPath(), "slime_command.json");

        static async Task Main(string[] args)
        {
            // Annars visas emojis som "??" och å/ä/ö blir fel i svaret
            Console.OutputEncoding = new UTF8Encoding(false);

            if (args.Length == 0 || args[0] == "help" || args[0] == "--help" || args[0] == "-h")
            {
                ShowHelp();
                return;
            }

            string command = args[0].ToLower();

            switch (command)
            {
                case "help":
                    ShowHelp();
                    break;
                case "gen":
                    if (args.Length < 2) { PrintUsage("slime gen \"<description>\""); return; }
                    await HandleGenerateAsync(string.Join(" ", args.Skip(1)));
                    break;
                case "edit":
                    if (args.Length < 3) { PrintUsage("slime edit <filename> \"<instructions>\""); return; }
                    await HandleEditAsync(args[1], string.Join(" ", args.Skip(2)));
                    break;
                case "todo":
                    if (args.Length < 2) { PrintUsage("slime todo \"<task>\""); return; }
                    HandleAddTodo(string.Join(" ", args.Skip(1)));
                    break;
                case "commit":
                    await HandleCommitAsync();
                    break;
                case "explain":
                    if (args.Length < 2) { PrintUsage("slime explain <filename>"); return; }
                    await HandleExplainAsync(args[1]);
                    break;
                case "sql":
                    if (args.Length < 2) { PrintUsage("slime sql \"<instruction>\""); return; }
                    await HandleSqlAsync(string.Join(" ", args.Skip(1)));
                    break;
                case "skin":
                    if (args.Length < 2) { PrintUsage("slime skin <color>"); return; }
                    await ForwardToDesktopAppAsync($"SET_SKIN:{args[1]}");
                    break;
                case "cal":
                    if (args.Length < 2) { PrintUsage("slime cal \"<event title>\""); return; }
                    string eventDetails = string.Join(" ", args.Skip(1));
                    await ForwardToDesktopAppAsync($"CAL_ADD:{eventDetails}");
                    break;
                case "analyze":
                    if (args.Length < 2) { PrintUsage("slime analyze <path-to-dataset.csv>"); return; }
                    await ForwardToDesktopAppAsync($"ANALYZE_DATASET:{args[1]}");
                    break;
                case "bind":
                    if (args.Length < 2) { PrintUsage("slime bind <#tag>"); return; }
                    string tag = args[1];
                    if (!tag.StartsWith("#")) tag = "#" + tag;
                    string currentDir = Directory.GetCurrentDirectory();
                    await ForwardToDesktopAppAsync($"BIND_REPO:{tag}|{currentDir}", waitForReply: true);
                    break;
                case "brief":
                    await ForwardToDesktopAppAsync("DAILY_BRIEF", waitForReply: true);
                    break;
                case "undo":
                    string undoTag = args.Length > 1 ? args[1] : "";
                    await ForwardToDesktopAppAsync($"UNDO_EDIT:{undoTag}", waitForReply: true);
                    break;
                case "hook":
                    await HandleAgentHookAsync(args.Skip(1).ToArray());
                    break;
                default:
                    string fullQuery = string.Join(" ", args);
                    await ForwardToDesktopAppAsync(fullQuery, waitForReply: true);
                    break;
            }
        }

        private static void ShowHelp()
        {
            Console.ForegroundColor = ConsoleColor.Green;
            Console.WriteLine(@"
   ____ _ _                  _   _      _                 
  / ___| (_)_ __ ___   ___  | | | | ___| |_ __   ___ _ __ 
  \___ \| | | '_ ` _ \ / _ \ | |_| |/ _ \ | '_ \ / _ \ '__|
   ___) | | | | | | | |  __/ |  _  |  __/ | |_) |  __/ |   
  |____/|_|_|_| |_| |_|\___| |_| |_|\___|_| .__/ \___|_|   
                                           |_|             ");
            Console.ResetColor();
            Console.WriteLine("Slime Helper — Your Context-Aware AI Companion\n");

            Console.ForegroundColor = ConsoleColor.Cyan;
            Console.WriteLine("COMMANDS:");
            Console.ResetColor();

            PrintCommand("slime <prompt>", "Ask Slime anything with project & Obsidian context.");
            PrintCommand("slime gen \"<prompt>\"", "Generate a new source code file.");
            PrintCommand("slime edit <file> \"<task>\"", "Refactor or edit an existing file with an interactive diff.");
            PrintCommand("slime todo \"<task>\"", "Add a new To-Do item to slime_notes.md.");
            PrintCommand("slime cal \"<titel>\" [tid]", "Add a new event to Google Calendar.");
            PrintCommand("slime hook --agent claude --event <stop|notification|permission>", "Bridge external AI agent hooks to Slime Control Tower.");
            PrintCommand("slime commit", "Generate a commit message based on staged git changes.");
            PrintCommand("slime explain <file>", "Get a quick explanation of a code file.");
            PrintCommand("slime sql \"<task>\"", "Generate raw SQL code for a specific requirement.");
            PrintCommand("slime skin <color>", "Change the Slime skin (e.g. Pink, Green, Default).");
            PrintCommand("slime analyze <file>", "Analyze a CSV dataset and generate a Jupyter Notebook.");
            PrintCommand("slime bind #<name>", "Bind repo to brain");
            PrintCommand("slime brief", "Show your daily briefing (Calendar, To-Dos, Git & CI status).");
            PrintCommand("slime undo [#tag]", "Restore the most recently edited file from Slime's backup.");
            PrintCommand("slime help", "Display this overview.");
            Console.WriteLine();
        }

        private static void PrintCommand(string cmd, string desc)
        {
            Console.ForegroundColor = ConsoleColor.Yellow;
            Console.Write($"  {cmd,-32}");
            Console.ResetColor();
            Console.WriteLine(desc);
        }

        private static void PrintUsage(string usage)
        {
            Console.ForegroundColor = ConsoleColor.Yellow;
            Console.WriteLine($"Usage: {usage}");
            Console.ResetColor();
        }

        private static async Task HandleCommitAsync()
        {
            Console.ForegroundColor = ConsoleColor.Cyan;
            Console.WriteLine("🟢 Reading git diff...");
            Console.ResetColor();

            var process = new System.Diagnostics.Process
            {
                StartInfo = new System.Diagnostics.ProcessStartInfo
                {
                    FileName = "git",
                    Arguments = "diff --cached",
                    RedirectStandardOutput = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                }
            };

            try
            {
                process.Start();
                string diff = await process.StandardOutput.ReadToEndAsync();
                await process.WaitForExitAsync();

                if (string.IsNullOrWhiteSpace(diff))
                {
                    Console.WriteLine("No staged changes found. Did you forget to 'git add' your files?");
                    return;
                }

                string prompt = "Analyze the following git diff and write a clean, professional git commit message.\n" +
                                "Format it with a short subject line, an empty line, and a brief bulleted list of changes.\n" +
                                "Do not include any markdown code blocks or introductory text, just the commit message itself.\n\n" +
                                "Diff:\n" + diff;

                string commitMessage = await QueryAiDirectAsync(prompt);

                Console.ForegroundColor = ConsoleColor.Green;
                Console.WriteLine("\n--- PROPOSED COMMIT MESSAGE ---");
                Console.ResetColor();
                Console.WriteLine(commitMessage);
                Console.WriteLine("-------------------------------\n");
            }
            catch (Exception ex)
            {
                Console.ForegroundColor = ConsoleColor.Red;
                Console.WriteLine($"Error running git: {ex.Message}");
                Console.ResetColor();
            }
        }

        private static async Task HandleExplainAsync(string targetFile)
        {
            if (!File.Exists(targetFile))
            {
                Console.ForegroundColor = ConsoleColor.Red;
                Console.WriteLine($"Error: File '{targetFile}' not found.");
                Console.ResetColor();
                return;
            }

            string content = await File.ReadAllTextAsync(targetFile);
            Console.ForegroundColor = ConsoleColor.Cyan;
            Console.WriteLine($"🟢 Slime is reading {targetFile}...");
            Console.ResetColor();

            string prompt = "Explain the purpose and functionality of the following code.\n" +
                            "Keep it brief, pedagogical, and easy to read in a terminal.\n" +
                            "Code:\n" +
                            "```\n" +
                            content + "\n" +
                            "```";

            string explanation = await QueryAiDirectAsync(prompt);
            Console.WriteLine($"\n{explanation}\n");
        }

        private static async Task HandleSqlAsync(string instructions)
        {
            Console.ForegroundColor = ConsoleColor.Cyan;
            Console.WriteLine("🟢 Slime is writing SQL...");
            Console.ResetColor();

            string prompt = $"Write a SQL script for the following requirement: {instructions}\n" +
                            "Return ONLY the raw SQL code. No markdown formatting, no explanations.";

            string sql = await QueryAiDirectAsync(prompt);
            sql = CleanCodeBlock(sql);

            Console.ForegroundColor = ConsoleColor.Magenta;
            Console.WriteLine("\n--- GENERATED SQL ---");
            Console.ResetColor();
            Console.WriteLine(sql);
            Console.WriteLine();
        }

        private static async Task HandleEditAsync(string targetFile, string instructions)
        {
            if (!File.Exists(targetFile))
            {
                Console.ForegroundColor = ConsoleColor.Red;
                Console.WriteLine($"Error: File '{targetFile}' not found in current directory.");
                Console.ResetColor();
                return;
            }

            string originalContent = await File.ReadAllTextAsync(targetFile);
            Console.ForegroundColor = ConsoleColor.Cyan;
            Console.WriteLine($"🟢 Analyzing {targetFile}...");
            Console.ResetColor();

            string prompt = "You are a precise code editor.\n" +
                            $"Task: {instructions}\n\n" +
                            $"Existing content of {targetFile}:\n" +
                            "```\n" +
                            originalContent + "\n" +
                            "```\n\n" +
                            "Return ONLY the updated file content inside a single code block without introductory explanations.";

            string newContent = await QueryAiDirectAsync(prompt);
            newContent = CleanCodeBlock(newContent);

            if (string.IsNullOrWhiteSpace(newContent) || newContent == originalContent)
            {
                Console.ForegroundColor = ConsoleColor.Yellow;
                Console.WriteLine("No changes proposed by Slime.");
                Console.ResetColor();
                return;
            }

            Console.ForegroundColor = ConsoleColor.Green;
            Console.WriteLine("\n--- PROPOSED CHANGES ---");
            Console.ResetColor();
            ShowSimpleDiff(originalContent, newContent);

            Console.Write("\nApply these changes? [y/N]: ");
            var key = Console.ReadLine()?.Trim().ToLower();

            if (key == "y" || key == "yes")
            {
                File.WriteAllText($"{targetFile}.bak", originalContent);
                await File.WriteAllTextAsync(targetFile, newContent);

                Console.ForegroundColor = ConsoleColor.Green;
                Console.WriteLine($"✔ {targetFile} updated! (Backup saved to {targetFile}.bak)");
                Console.ResetColor();
            }
            else
            {
                Console.ForegroundColor = ConsoleColor.Yellow;
                Console.WriteLine("Edit cancelled.");
                Console.ResetColor();
            }
        }

        private static async Task HandleGenerateAsync(string instructions)
        {
            Console.ForegroundColor = ConsoleColor.Cyan;
            Console.WriteLine("🟢 Slime is generating code...");
            Console.ResetColor();

            string prompt = "Generate code for the following specification:\n" +
                            instructions + "\n\n" +
                            "Return the filename as the very first line starting with '// FILENAME: filename.ext' followed immediately by the complete code in a code block.";

            string response = await QueryAiDirectAsync(prompt);
            if (response.StartsWith("Error:") || response.StartsWith("Missing API key"))
            {
                Console.ForegroundColor = ConsoleColor.Red;
                Console.WriteLine(response);
                Console.ResetColor();
                return;
            }

            string fileName = "GeneratedFile.cs";
            var lines = response.Split(new[] { "\r\n", "\r", "\n" }, StringSplitOptions.None);

            foreach (var line in lines)
            {
                if (line.Contains("FILENAME:"))
                {
                    fileName = line.Replace("// FILENAME:", "").Replace("FILENAME:", "").Trim();
                    break;
                }
            }

            string code = CleanCodeBlock(response);
            if (code.StartsWith("// FILENAME:"))
            {
                int firstBreak = code.IndexOf('\n');
                if (firstBreak > 0) code = code[(firstBreak + 1)..].TrimStart();
            }

            Console.WriteLine($"\nProposed file: {fileName}\n");
            Console.ForegroundColor = ConsoleColor.DarkGray;
            Console.WriteLine(code.Length > 300 ? code.Substring(0, 300) + "\n..." : code);
            Console.ResetColor();

            Console.Write($"\nCreate file '{fileName}'? [y/N]: ");
            if (Console.ReadLine()?.Trim().ToLower() == "y")
            {
                await File.WriteAllTextAsync(fileName, code);
                Console.ForegroundColor = ConsoleColor.Green;
                Console.WriteLine($"✔ Created {fileName}");
                Console.ResetColor();
            }
        }

        private static void HandleAddTodo(string task)
        {
            string noteFile = "slime_notes.md";
            string entry = $"- [ ] {task}\n";

            if (!File.Exists(noteFile))
            {
                File.WriteAllText(noteFile, $"# Slime Notes & TODOs\n\n{entry}");
            }
            else
            {
                File.AppendAllText(noteFile, entry);
            }

            string gitignorePath = ".gitignore";
            if (File.Exists(gitignorePath))
            {
                try
                {
                    string content = File.ReadAllText(gitignorePath);
                    if (!content.Contains(noteFile, StringComparison.OrdinalIgnoreCase))
                    {
                        string suffix = content.EndsWith("\n") ? "" : "\n";
                        File.AppendAllText(gitignorePath, $"{suffix}# Slime Helper Notes\n{noteFile}\n");
                    }
                }
                catch { }
            }

            Console.ForegroundColor = ConsoleColor.Green;
            Console.WriteLine($"✔ Added task to {noteFile}: \"{task}\"");
            Console.ResetColor();
        }

        private static string ResponseFilePath(string requestId) =>
            Path.Combine(Path.GetTempPath(), $"slime_response_{requestId}.json");

        private static async Task ForwardToDesktopAppAsync(string prompt, bool waitForReply = false)
        {
            string requestId = Guid.NewGuid().ToString("N");

            var payload = new
            {
                Action = "ASK_AI",
                Prompt = prompt,
                WorkingDir = Directory.GetCurrentDirectory(),
                RequestId = requestId,
                Timestamp = DateTime.UtcNow
            };

            string json = JsonSerializer.Serialize(payload);

            if (waitForReply) CleanupOldResponseFiles();

            await File.WriteAllTextAsync(CommandFilePath, json);

            if (!waitForReply)
            {
                Console.ForegroundColor = ConsoleColor.Green;
                Console.WriteLine($"🟢 Slime received command...");
                Console.ResetColor();
                return;
            }

            await WaitForReplyAsync(requestId);
        }

        // Väntar först på att desktop-appen plockar upp kommandot, sedan på själva svaret.
        private static async Task WaitForReplyAsync(string requestId)
        {
            // 1) Appen tömmer kommandofilen när den har tagit emot kommandot
            bool pickedUp = false;
            for (int i = 0; i < 50; i++) // ~5 sekunder
            {
                if (!CommandStillPending(requestId)) { pickedUp = true; break; }
                await Task.Delay(100);
            }

            if (!pickedUp)
            {
                Console.ForegroundColor = ConsoleColor.Yellow;
                Console.WriteLine("⚠ Slime isn't responding - is the SlimeHelper app running?");
                Console.ResetColor();
                return;
            }

            Console.ForegroundColor = ConsoleColor.Green;
            Console.WriteLine("🟢 Slime received command...");
            Console.ForegroundColor = ConsoleColor.DarkGray;
            Console.Write("Slime is thinking... 0s");

            // 2) Vänta på svaret (kan ta en stund, agent-loopen gör flera AI-anrop)
            string responsePath = ResponseFilePath(requestId);
            var started = DateTime.UtcNow;
            var deadline = started.AddSeconds(600); // a build, an approval dialog and fix rounds can take a while
            int lastShown = 0;

            while (DateTime.UtcNow < deadline)
            {
                int secs = (int)(DateTime.UtcNow - started).TotalSeconds;
                if (secs != lastShown)
                {
                    lastShown = secs;
                    Console.Write($"\rSlime is thinking... {secs}s");
                }

                if (File.Exists(responsePath))
                {
                    try
                    {
                        string text = await File.ReadAllTextAsync(responsePath);
                        using var doc = JsonDocument.Parse(text);

                        string answer = doc.RootElement.TryGetProperty("Text", out var tProp) ? tProp.GetString() ?? "" : "";
                        bool isError = doc.RootElement.TryGetProperty("IsError", out var eProp) && eProp.ValueKind == JsonValueKind.True;

                        try { File.Delete(responsePath); } catch { }

                        ClearThinkingLine();
                        Console.WriteLine();
                        if (isError) Console.ForegroundColor = ConsoleColor.Red;
                        Console.WriteLine(answer);
                        Console.ResetColor();
                        Console.WriteLine();
                        return;
                    }
                    catch (IOException) { /* filen skrivs just nu, försök igen */ }
                    catch (UnauthorizedAccessException) { /* låst av annan process, försök igen */ }
                    catch (JsonException) { /* ofullständig fil, försök igen */ }
                }

                await Task.Delay(200);
            }

            ClearThinkingLine();
            Console.ForegroundColor = ConsoleColor.Yellow;
            Console.WriteLine("⚠ No reply within 10 minutes. The answer may still show up in Slime's speech bubble.");
            Console.WriteLine($"  (the CLI was waiting for the file: {responsePath})");
            Console.ResetColor();
        }

        private static bool CommandStillPending(string requestId)
        {
            try
            {
                using var fs = new FileStream(CommandFilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var reader = new StreamReader(fs);
                return reader.ReadToEnd().Contains(requestId);
            }
            catch
            {
                return true; // låst eller saknas just nu: anta att den inte är upplockad än
            }
        }

        private static void ClearThinkingLine()
        {
            Console.Write("\r" + new string(' ', 40) + "\r");
            Console.ResetColor();
        }

        private static void CleanupOldResponseFiles()
        {
            try
            {
                foreach (var f in Directory.GetFiles(Path.GetTempPath(), "slime_response_*"))
                {
                    try
                    {
                        if (File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddHours(-1)) File.Delete(f);
                    }
                    catch { }
                }
            }
            catch { }
        }

        private static void ShowSimpleDiff(string oldText, string newText)
        {
            var oldLines = oldText.Split(new[] { "\r\n", "\r", "\n" }, StringSplitOptions.None);
            var newLines = newText.Split(new[] { "\r\n", "\r", "\n" }, StringSplitOptions.None);

            int max = Math.Max(oldLines.Length, newLines.Length);
            for (int i = 0; i < max; i++)
            {
                string? oldL = i < oldLines.Length ? oldLines[i] : null;
                string? newL = i < newLines.Length ? newLines[i] : null;

                if (oldL != newL)
                {
                    if (oldL != null)
                    {
                        Console.ForegroundColor = ConsoleColor.Red;
                        Console.WriteLine($"- {oldL}");
                    }
                    if (newL != null)
                    {
                        Console.ForegroundColor = ConsoleColor.Green;
                        Console.WriteLine($"+ {newL}");
                    }
                }
            }
            Console.ResetColor();
        }

        private static string CleanCodeBlock(string input)
        {
            var lines = input.Split(new[] { "\r\n", "\r", "\n" }, StringSplitOptions.None).ToList();

            while (lines.Count > 0 && (lines[0].Trim().StartsWith("```") || lines[0].Trim().StartsWith("// FILENAME:")))
            {
                lines.RemoveAt(0);
            }

            while (lines.Count > 0 && lines[^1].Trim().StartsWith("```"))
            {
                lines.RemoveAt(lines.Count - 1);
            }

            return string.Join(Environment.NewLine, lines).Trim();
        }

        private static string LoadBrainRulesContext()
        {
            try
            {
                string? bankPath = null;
                if (File.Exists(SettingsPath))
                {
                    using var settingsDoc = JsonDocument.Parse(File.ReadAllText(SettingsPath));
                    if (settingsDoc.RootElement.TryGetProperty("ObsidianVaultPath", out var obsProp))
                    {
                        string obs = obsProp.GetString() ?? "";
                        if (!string.IsNullOrWhiteSpace(obs) && Directory.Exists(obs))
                        {
                            string candidate = Path.Combine(obs, "SlimeBrain", "memory", "memory_bank.json");
                            if (File.Exists(candidate)) bankPath = candidate;
                        }
                    }
                }

                if (bankPath == null)
                {
                    string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                    string candidate = Path.Combine(localAppData, "SlimeHelper", "SlimeBrain", "memory", "memory_bank.json");
                    if (File.Exists(candidate)) bankPath = candidate;
                }

                if (bankPath == null || !File.Exists(bankPath)) return "";

                using var bankDoc = JsonDocument.Parse(File.ReadAllText(bankPath));
                if (!bankDoc.RootElement.TryGetProperty("Nodes", out var nodesArr) || nodesArr.ValueKind != JsonValueKind.Array)
                    return "";

                var lines = new List<string>();
                foreach (var node in nodesArr.EnumerateArray())
                {
                    string cat = node.TryGetProperty("Category", out var cProp) ? cProp.GetString() ?? "Fact" : "Fact";
                    if (cat is "UserPreference" or "Rule" or "Architecture" or "ProjectDecision")
                    {
                        string key = node.TryGetProperty("Key", out var kProp) ? kProp.GetString() ?? "" : "";
                        string content = node.TryGetProperty("Content", out var cntProp) ? cntProp.GetString() ?? "" : "";
                        if (!string.IsNullOrWhiteSpace(content))
                        {
                            lines.Add($"- [{cat}] {key}: {content}");
                        }
                    }
                }

                if (lines.Count == 0) return "";
                return "\n\n[User Preferences & Project Rules from SlimeBrain]\n" + string.Join("\n", lines.Take(10));
            }
            catch
            {
                return "";
            }
        }

        private static async Task<string> QueryAiDirectAsync(string prompt)
        {
            if (!File.Exists(SettingsPath)) return "Error: slime_settings.json not found.";

            string brainRules = LoadBrainRulesContext();
            if (!string.IsNullOrEmpty(brainRules))
            {
                prompt += brainRules;
            }

            try
            {
                var settings = JsonSerializer.Deserialize<JsonElement>(await File.ReadAllTextAsync(SettingsPath));

                string provider = settings.TryGetProperty("SelectedProvider", out var provProp) ? provProp.GetString() ?? "Gemini" : "Gemini";
                string key = "";

                bool isClaude = string.Equals(provider, "Claude", StringComparison.OrdinalIgnoreCase);

                if (isClaude && settings.TryGetProperty("ClaudeKey", out var cProp))
                {
                    key = cProp.GetString() ?? "";
                }
                else if (settings.TryGetProperty("GeminiKey", out var gProp))
                {
                    key = gProp.GetString() ?? "";
                }

                if (string.IsNullOrWhiteSpace(key) || key == "Enter your Key here!")
                {
                    return $"Error: Missing API key for {provider} in settings.";
                }

                using var client = new HttpClient();

                if (isClaude)
                {
                    string url = "https://api.anthropic.com/v1/messages";
                    string[] claudeModels = ["claude-5-5-sonnet", "claude-3-7-sonnet-latest", "claude-3-5-sonnet-20241022", "claude-3-5-sonnet-20240620"];
                    string lastErr = "Error: No response generated by AI.";

                    foreach (var model in claudeModels)
                    {
                        var body = new
                        {
                            model,
                            max_tokens = 4096,
                            messages = new[]
                            {
                                new { role = "user", content = prompt }
                            }
                        };

                        using var req = new HttpRequestMessage(HttpMethod.Post, url)
                        {
                            Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json")
                        };
                        req.Headers.Add("x-api-key", key);
                        req.Headers.Add("anthropic-version", "2023-06-01");

                        using var response = await client.SendAsync(req);
                        string json = await response.Content.ReadAsStringAsync();
                        using var doc = JsonDocument.Parse(json);

                        if (doc.RootElement.TryGetProperty("error", out var errorProp))
                        {
                            string msg = errorProp.TryGetProperty("message", out var m) ? m.GetString() ?? "Unknown error" : "Unknown error";
                            lastErr = $"API Error: {msg}";
                            if ((int)response.StatusCode is 401 or 403) return lastErr;
                            continue;
                        }

                        if (doc.RootElement.TryGetProperty("content", out var contentArray) && contentArray.GetArrayLength() > 0)
                        {
                            return contentArray[0]
                                   .GetProperty("text")
                                   .GetString() ?? "";
                        }
                    }

                    return lastErr;
                }
                else
                {
                    string[] geminiModels = ["gemini-3.8-flash", "gemini-2.5-flash", "gemini-2.5-flash-lite", "gemini-2.0-flash"];
                    var body = new { contents = new[] { new { parts = new[] { new { text = prompt } } } } };
                    string serializedBody = JsonSerializer.Serialize(body);
                    string lastErr = "Error: No response generated by AI.";

                    foreach (var model in geminiModels)
                    {
                        string url = $"https://generativelanguage.googleapis.com/v1beta/models/{model}:generateContent?key={key}";
                        using var response = await client.PostAsync(url, new StringContent(serializedBody, Encoding.UTF8, "application/json"));

                        string json = await response.Content.ReadAsStringAsync();
                        using var doc = JsonDocument.Parse(json);

                        if (doc.RootElement.TryGetProperty("candidates", out var candidates) && candidates.GetArrayLength() > 0)
                        {
                            return candidates[0]
                                   .GetProperty("content")
                                   .GetProperty("parts")[0]
                                   .GetProperty("text")
                                   .GetString() ?? "";
                        }

                        if (doc.RootElement.TryGetProperty("error", out var errorProp))
                        {
                            string msg = errorProp.TryGetProperty("message", out var m) ? m.GetString() ?? "Unknown error" : "Unknown error";
                            lastErr = $"API Error: {msg}";
                            if ((int)response.StatusCode is 401 or 403 || msg.Contains("API_KEY_INVALID", StringComparison.OrdinalIgnoreCase))
                            {
                                return lastErr;
                            }
                            continue;
                        }
                    }

                    return lastErr;
                }
            }
            catch (Exception ex)
            {
                return $"Error: {ex.Message}";
            }
        }

        private static async Task HandleAgentHookAsync(string[] hookArgs)
        {
            string agent = "claude";
            string ev = "notification";
            string? project = null;
            string? toolName = null;
            string? command = null;
            string? message = null;

            for (int i = 0; i < hookArgs.Length; i++)
            {
                string a = hookArgs[i];
                string? next = i + 1 < hookArgs.Length ? hookArgs[i + 1] : null;
                if (a.Equals("--agent", StringComparison.OrdinalIgnoreCase) && next != null) { agent = next; i++; }
                else if (a.Equals("--event", StringComparison.OrdinalIgnoreCase) && next != null) { ev = next; i++; }
                else if (a.Equals("--project", StringComparison.OrdinalIgnoreCase) && next != null) { project = next; i++; }
                else if (a.Equals("--tool", StringComparison.OrdinalIgnoreCase) && next != null) { toolName = next; i++; }
                else if (a.Equals("--command", StringComparison.OrdinalIgnoreCase) && next != null) { command = next; i++; }
                else if (a.Equals("--message", StringComparison.OrdinalIgnoreCase) && next != null) { message = next; i++; }
            }

            // Read native hook JSON from stdin when invoked by Claude Code / Antigravity hooks
            if (Console.IsInputRedirected)
            {
                try
                {
                    string stdinRaw = await Console.In.ReadToEndAsync();
                    if (!string.IsNullOrWhiteSpace(stdinRaw))
                    {
                        using var doc = JsonDocument.Parse(stdinRaw);
                        var root = doc.RootElement;
                        if (root.TryGetProperty("hook_event_name", out var hev) && hev.ValueKind == JsonValueKind.String)
                        {
                            string rawEv = hev.GetString() ?? "";
                            if (rawEv.Equals("Stop", StringComparison.OrdinalIgnoreCase)) ev = "stop";
                            else if (rawEv.Equals("PermissionRequest", StringComparison.OrdinalIgnoreCase)) ev = "permission";
                            else if (rawEv.Equals("Notification", StringComparison.OrdinalIgnoreCase)) ev = "notification";
                        }
                        if (string.IsNullOrWhiteSpace(toolName) && root.TryGetProperty("tool_name", out var tn) && tn.ValueKind == JsonValueKind.String)
                            toolName = tn.GetString();
                        if (string.IsNullOrWhiteSpace(message) && root.TryGetProperty("message", out var msgEl) && msgEl.ValueKind == JsonValueKind.String)
                            message = msgEl.GetString();
                        if (string.IsNullOrWhiteSpace(project) && root.TryGetProperty("cwd", out var cwdEl) && cwdEl.ValueKind == JsonValueKind.String)
                        {
                            string? cwd = cwdEl.GetString();
                            if (!string.IsNullOrWhiteSpace(cwd)) project = Path.GetFileName(cwd.TrimEnd('\\', '/'));
                        }
                        if (string.IsNullOrWhiteSpace(command) && root.TryGetProperty("tool_input", out var ti) && ti.ValueKind == JsonValueKind.Object)
                        {
                            if (ti.TryGetProperty("command", out var cmdEl) && cmdEl.ValueKind == JsonValueKind.String)
                                command = cmdEl.GetString();
                            else if (ti.TryGetProperty("file_path", out var fpEl) && fpEl.ValueKind == JsonValueKind.String)
                                command = $"{toolName ?? "Edit"} {fpEl.GetString()}";
                        }
                    }
                }
                catch { }
            }

            if (string.IsNullOrWhiteSpace(project))
            {
                try { project = Path.GetFileName(Directory.GetCurrentDirectory().TrimEnd('\\', '/')); } catch { }
            }

            var payload = new
            {
                agent,
                @event = ev,
                project,
                toolName,
                command,
                message
            };

            try
            {
                using var client = new NamedPipeClientStream(".", "SlimeHelper_AgentHookHub", PipeDirection.InOut, PipeOptions.Asynchronous);
                using var connectCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(1500));
                await client.ConnectAsync(connectCts.Token);

                using var writer = new StreamWriter(client, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
                using var reader = new StreamReader(client, new UTF8Encoding(false), leaveOpen: true);

                await writer.WriteLineAsync(JsonSerializer.Serialize(payload));
                using var readCts = new CancellationTokenSource(TimeSpan.FromSeconds(90));
                string? replyLine = await reader.ReadLineAsync(readCts.Token);

                if (!string.IsNullOrWhiteSpace(replyLine) && ev.Equals("permission", StringComparison.OrdinalIgnoreCase))
                {
                    using var replyDoc = JsonDocument.Parse(replyLine);
                    string decision = replyDoc.RootElement.TryGetProperty("Decision", out var d1)
                        ? d1.GetString() ?? "ask"
                        : replyDoc.RootElement.TryGetProperty("decision", out var d2)
                            ? d2.GetString() ?? "ask"
                            : "ask";

                    if (decision.Equals("allow", StringComparison.OrdinalIgnoreCase) ||
                        decision.Equals("deny", StringComparison.OrdinalIgnoreCase))
                    {
                        var hookOutput = new
                        {
                            hookSpecificOutput = new
                            {
                                hookEventName = "PermissionRequest",
                                decision = new
                                {
                                    behavior = decision.ToLowerInvariant()
                                }
                            }
                        };
                        Console.WriteLine(JsonSerializer.Serialize(hookOutput));
                    }
                }
            }
            catch
            {
                // If SlimeHelper desktop app is not running, exit cleanly so the external agent falls back to its own prompt
            }
        }
    }
}