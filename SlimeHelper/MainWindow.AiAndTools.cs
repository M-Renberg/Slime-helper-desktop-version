using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace SlimeHelper
{
    public partial class MainWindow
    {
        public void StartDiscordBridgeIfConfigured()
        {
            var settings = LoadFullSettings();
            if (!settings.DiscordBridgeEnabled)
            {
                _discordBridge.Stop();
                return;
            }

            string? token = DiscordBridgeService.ResolveToken(settings.DiscordBotToken);
            if (string.IsNullOrWhiteSpace(token) || string.IsNullOrWhiteSpace(settings.DiscordAllowedUserId))
            {
                return;
            }

            _discordBridge.Start(
                token,
                settings.DiscordAllowedUserId,
                onAuthorizedMessageAsync: async (channelId, messageText) =>
                {
                    var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
                    await Dispatcher.InvokeAsync(() =>
                    {
                        if (_isAiBusy)
                        {
                            tcs.TrySetResult("Slime is currently busy with another task on your desktop. Try again in a moment!");
                            return;
                        }
                        _activeDiscordChannelId = channelId;
                        ProcessAiRequest(
                            messageText,
                            source: "Discord",
                            onCompleted: reply => tcs.TrySetResult(reply));
                    });
                    var completed = await Task.WhenAny(tcs.Task, Task.Delay(TimeSpan.FromMinutes(3)));
                    return completed == tcs.Task
                        ? await tcs.Task
                        : "Slime timed out while processing your request on the desktop.";
                },
                onStatus: status =>
                {
                    Dispatcher.InvokeAsync(() => _chatWindow?.AddSystemMessage($"🤖 {status}"));
                });
        }

        public void ProcessAiRequest(
            string prompt,
            string? cliRequestId = null,
            string? workingDir = null,
            string? requestedThread = null,
            string source = "App",
            IReadOnlyList<AiImageAttachment>? images = null,
            Action<string>? onCompleted = null,
            ModelTier tierOverride = ModelTier.Auto)
        {
            _ = ProcessAiRequestAsync(prompt, cliRequestId, workingDir, requestedThread, source, images, onCompleted, tierOverride);
        }

        public async Task ProcessAiRequestAsync(
            string prompt,
            string? cliRequestId = null,
            string? workingDir = null,
            string? requestedThread = null,
            string source = "App",
            IReadOnlyList<AiImageAttachment>? images = null,
            Action<string>? onCompleted = null,
            ModelTier tierOverride = ModelTier.Auto)
        {
            if (_isAiBusy)
            {
                const string busyMsg = "Slime is already busy with another request. Please wait a moment and try again.";
                WriteCliResponse(cliRequestId, busyMsg, true);
                onCompleted?.Invoke(busyMsg);
                if (string.Equals(source, "ChatWindow", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(source, "Voice", StringComparison.OrdinalIgnoreCase))
                {
                    _chatWindow?.AddSystemMessage($"⏳ {busyMsg}");
                }
                return;
            }

            isInteracting = true;
            _isAiBusy = true;
            _activeRequestSource = string.IsNullOrWhiteSpace(source) ? "App" : source;
            var requestCts = new CancellationTokenSource();
            _activeRequestCts = requestCts;
            _interactionTimer?.Stop();
            RecordMoodEvent("CHAT");
            string response = "";

            try
            {
                var initialSettings = LoadFullSettings();
                SpeechText.Text = "Hmm... let me think...";
                SpeechText.Foreground = Brushes.Black;
                SpeechBubble.Visibility = VoiceService.ShouldShowChatReplyBubble(initialSettings.VoiceTtsEnabled)
                    ? Visibility.Visible
                    : Visibility.Collapsed;
                ShowSlimeReaction("THINKING", "");
                AiStatusChanged?.Invoke(SpeechText.Text);

                var settings = initialSettings;
                bool hasImages = images != null && images.Count > 0;
                bool hasExplicitBoundRepo = _brainManager.GetBoundReposFromPrompt(prompt).Count > 0 ||
                    (!string.IsNullOrEmpty(requestedThread) && requestedThread != "General" && _brainManager.GetBoundRepos().ContainsKey(requestedThread));
                var route = ModelRouterService.ResolveRoute(
                    settings,
                    prompt,
                    hasImages: hasImages,
                    hasBoundRepo: hasExplicitBoundRepo,
                    isBackgroundMaintenance: false,
                    forcedOverride: tierOverride);

                IAiProvider provider = route.Provider;
                string apiKey = route.ApiKey;

                bool requiresKey = provider is not OpenAiCompatibleProvider openAi || !openAi.IsLocalEndpoint;
                if (requiresKey && (string.IsNullOrWhiteSpace(apiKey) || apiKey == "Enter your Key here!"))
                {
                    throw new InvalidOperationException($"Missing API Key for {route.ProviderName}. Open Settings & Setup Wizard to configure it!");
                }

                // 1. Vilken konversationstråd är vi i? 
                // 1. Vilken konversationstråd är vi i?
                string activeThread = "General";
                var words = prompt.Split(new[] { ' ', '\n', '\r', ',', '.', '?', '!' }, StringSplitOptions.RemoveEmptyEntries);

                // Bundna repos nämnda i prompten (med eller utan #)
                string cwdHint = "";
                var boundRepos = _brainManager.GetBoundReposFromPrompt(prompt);
                var boundPaths = boundRepos.Select(r => r.Path).ToList();
                string targetRepoPath = boundRepos.Count > 0 ? boundRepos[0].Path : "";

                if (boundRepos.Count > 0)
                {
                    activeThread = boundRepos[0].Tag;
                }
                else if (!string.IsNullOrEmpty(requestedThread) && requestedThread != "General")
                {
                    activeThread = requestedThread;
                    var repoMap = _brainManager.GetBoundRepos();
                    if (repoMap.TryGetValue(activeThread, out var path) && Directory.Exists(path))
                    {
                        boundRepos.Add((activeThread, path));
                        boundPaths.Add(path);
                        targetRepoPath = path;
                    }
                }
                else
                {
                    void UseCwdRepo((string Tag, string Path) repo)
                    {
                        boundRepos.Add((repo.Tag, repo.Path));
                        boundPaths.Add(repo.Path);
                        targetRepoPath = repo.Path;
                        activeThread = repo.Tag;

                        string relCwd = Path.GetRelativePath(repo.Path, workingDir!).Replace('\\', '/');
                        if (relCwd == ".")
                        {
                            cwdHint = $"[CLI Location] The user's terminal is in the ROOT of the bound workspace '{repo.Tag}' ({repo.Path}).";
                        }
                        else
                        {
                            cwdHint = $"[CLI Location] The user's terminal is in the subfolder '{relCwd}' of the bound workspace '{repo.Tag}' ({repo.Path}). " +
                                      $"Relative file names the user mentions most likely refer to that folder (try '{relCwd}/<name>' first).";
                        }
                    }

                    var firstHashTag = words.FirstOrDefault(w => IsValidRepoHashTag(w, prompt));
                    var firstAtTag = words.FirstOrDefault(w => w.StartsWith("@")); // NYTT: Leta efter ämnen!

                    if (firstHashTag != null)
                    {
                        var cwdRepo = _brainManager.FindBoundRepoForDirectory(workingDir);
                        if (cwdRepo != null)
                        {
                            UseCwdRepo(cwdRepo.Value);
                        }
                        else
                        {
                            SpeechText.Text = $"I have no repo bound to {firstHashTag.ToLowerInvariant()}. Go to the repo's folder and run: slime bind {firstHashTag.TrimStart('#')}";
                            SpeechBubble.Visibility = VoiceService.ShouldShowChatReplyBubble(settings.VoiceTtsEnabled)
                                ? Visibility.Visible
                                : Visibility.Collapsed;
                            WriteCliResponse(cliRequestId, SpeechText.Text, true);
                            onCompleted?.Invoke(SpeechText.Text);
                            AiResponseReceived?.Invoke(activeThread, SpeechText.Text);
                            if (settings.VoiceTtsEnabled)
                            {
                                VoiceService.SpeakAsync(SpeechText.Text, settings);
                            }
                            TriggerTalkingForText(SpeechText.Text, "UNSURE");
                            ShowSlimeReaction("UNSURE", "");
                            StartInteractionTimer(8);
                            return;
                        }
                    }
                    else if (firstAtTag != null)
                    {
                        // Ämne/Subject upptäckt! (t.ex. @antigravity)
                        activeThread = firstAtTag.ToLowerInvariant();
                    }
                    else
                    {
                        // Ingen tagg i prompten: står CLI:t i ett bundet repo (eller en undermapp) använder vi det
                        var cwdRepo = _brainManager.FindBoundRepoForDirectory(workingDir);
                        if (cwdRepo != null)
                        {
                            UseCwdRepo(cwdRepo.Value);
                        }
                    }
                }

                // Platsraden följer alltid med när prompten kommer från CLI:t, så hon aldrig behöver gissa var användaren är
                if (string.IsNullOrEmpty(cwdHint) && !string.IsNullOrWhiteSpace(workingDir))
                {
                    cwdHint = $"[CLI Location] The user's terminal is in '{workingDir}'.";
                }
                if (!string.IsNullOrEmpty(cwdHint))
                {
                    cwdHint += " If asked where you or the user are, or what the current folder is, answer from this line and never guess.";
                }

                AiUserMessageReceived?.Invoke(activeThread, prompt, source);

                // Phase 4: Automatic background memory extraction from user prompt
                _brainManager.TryExtractAutoMemoriesFromPrompt(prompt, activeThread);

                SlimeToolManager.CurrentObsidianVaultPath = settings.ObsidianVaultPath;
                SlimeToolManager.CurrentReposRootPath = settings.ReposRootPath;

                var todoFolders = _brainManager.GetTodoScanFolders(activeThread, settings.ObsidianVaultPath);
                string standardContext = ContextManager.BuildCompactContext(settings, prompt, lastStatus, todoFolders, targetRepoPath);
                string tagContext = "";
                bool mentionsReadme = Regex.IsMatch(prompt, @"\b(readme|overview|översikt|about\s+the\s+project)\b", RegexOptions.IgnoreCase);

                foreach (var path in boundPaths)
                {
                    string repoDirName = new DirectoryInfo(path).Name;
                    tagContext += $"\n[Bound Workspace: {repoDirName} ({path})]\n";
                    string? readmeFile = Directory.GetFiles(path, "README.md", SearchOption.TopDirectoryOnly).FirstOrDefault();
                    if (readmeFile != null && mentionsReadme)
                    {
                        string readmeContent = File.ReadAllText(readmeFile);
                        tagContext += $"--- README.md ---\n{(readmeContent.Length > 1000 ? readmeContent.Substring(0, 1000) + "..." : readmeContent)}\n";
                    }
                }

                // Only pre-search internal repo notes when the prompt asks about notes/decisions/memory
                if (activeThread != "General" && Regex.IsMatch(prompt, @"\b(note|notes|anteckning|minne|remember|decision|architecture)\b", RegexOptions.IgnoreCase))
                {
                    string brainRepoPath = _brainManager.GetRepoBrainPath(activeThread);
                    if (!string.IsNullOrEmpty(brainRepoPath))
                    {
                        var brainResults = ObsidianService.SearchVaultContent(brainRepoPath, prompt, 3);
                        if (brainResults.Any())
                        {
                            tagContext += "--- Slime's Internal Notes for this Repo ---\n" + string.Join("\n", brainResults) + "\n";
                        }
                    }
                }

                string memoryContext = _brainManager.GetMemoryNetworkContext(prompt, activeThread);
                string ragContext = "";
                try
                {
                    var ragHits = await SearchHybridRagAsync(prompt, limit: 4);
                    var filteredHits = ragHits
                        .Where(h => !(h.SourceType == "memory" &&
                                      h.SourceId.StartsWith("memory:", StringComparison.Ordinal) &&
                                      !string.IsNullOrWhiteSpace(memoryContext) &&
                                      memoryContext.Contains(h.SourceId["memory:".Length..], StringComparison.OrdinalIgnoreCase)))
                        .Take(3)
                        .ToList();

                    if (filteredHits.Count > 0)
                    {
                        var ragSb = new System.Text.StringBuilder("--- Hybrid Semantic & Vault Recall (BM25 + Vector RRF) ---\n");
                        foreach (var hit in filteredHits)
                        {
                            string badge = (hit.MatchedLexical, hit.MatchedSemantic) switch
                            {
                                (true, true) => "hybrid",
                                (true, false) => "BM25",
                                _ => "vector"
                            };
                            ragSb.AppendLine($"• [{hit.SourceType}/{badge}] {hit.Title}: {hit.Snippet}");
                        }
                        ragContext = ragSb.ToString().TrimEnd();
                    }
                }
                catch { }

                var systemBuilder = new System.Text.StringBuilder();

                if (!string.IsNullOrWhiteSpace(standardContext) || !string.IsNullOrWhiteSpace(tagContext) || !string.IsNullOrWhiteSpace(memoryContext) || !string.IsNullOrWhiteSpace(ragContext))
                {
                    systemBuilder.AppendLine("[System Context]");
                    if (!string.IsNullOrWhiteSpace(_activeSkin?.Manifest.PersonaPrompt))
                    {
                        systemBuilder.AppendLine($"[Active Skin Persona ({_activeSkin.DisplayName})] {_activeSkin.Manifest.PersonaPrompt}");
                    }
                    var activeTone = SlimeProgressionService.GetActiveTone(LoadProgression());
                    if (!string.IsNullOrWhiteSpace(activeTone.PromptInstruction))
                    {
                        systemBuilder.AppendLine($"[Active Tone Pack ({activeTone.DisplayName})] {activeTone.PromptInstruction}");
                    }
                    GrantProgressionXp("chat_message");
                    if (!string.IsNullOrWhiteSpace(memoryContext)) systemBuilder.AppendLine(memoryContext);
                    if (!string.IsNullOrWhiteSpace(ragContext)) systemBuilder.AppendLine(ragContext);
                    if (!string.IsNullOrWhiteSpace(standardContext)) systemBuilder.AppendLine(standardContext);
                    if (!string.IsNullOrWhiteSpace(tagContext)) systemBuilder.AppendLine(tagContext);
                }

                if (activeThread != "General")
                {
                    systemBuilder.AppendLine(SlimeToolManager.GetToolInstructions(targetRepoPath));
                }
                else
                {
                    systemBuilder.AppendLine(SlimeToolManager.GetMemoryToolInstructions());
                }

                if (!string.IsNullOrEmpty(cwdHint)) systemBuilder.AppendLine("\n" + cwdHint);

                var userTurnBuilder = new System.Text.StringBuilder();

                // Pre-fetch search results when the user's prompt clearly asks "where is X used" / "files containing X"
                string? preSearchTerm = !string.IsNullOrEmpty(targetRepoPath) ? SlimeToolManager.ExtractSearchTerm(prompt) : null;
                if (preSearchTerm != null)
                {
                    string preResults = SlimeToolManager.RunSearch(targetRepoPath, preSearchTerm);
                    userTurnBuilder.AppendLine($"[Pre-fetched Search Results for \"{preSearchTerm}\"]");
                    userTurnBuilder.AppendLine("```");
                    userTurnBuilder.AppendLine(preResults);
                    userTurnBuilder.AppendLine("```");
                    userTurnBuilder.AppendLine("These results were already fetched for the user's request. Answer directly from them: show the actual matching files and lines, using the exact paths shown. " +
                                               "If a section ends with '... (+N more)', tell the user that N more exist that you were not shown. Never add entries that are not in the results. " +
                                               "Do NOT use LIST_FILES or SEARCH_FILES for this again.\n");
                }

                userTurnBuilder.Append(prompt);

                string threadSummary = _brainManager.GetThreadSummary(activeThread);
                if (!string.IsNullOrWhiteSpace(threadSummary))
                {
                    systemBuilder.AppendLine($"\n[Earlier Conversation Summary ({activeThread})]");
                    systemBuilder.AppendLine(threadSummary);
                }

                string skillsCatalog = _brainManager.BuildSkillsCatalogSummary();
                if (!string.IsNullOrWhiteSpace(skillsCatalog))
                {
                    systemBuilder.AppendLine();
                    systemBuilder.AppendLine(skillsCatalog);
                }

                // Carry over recent turns if the user switched threads mid-conversation (e.g. General -> @bam or #repo)
                if (!string.IsNullOrWhiteSpace(requestedThread) &&
                    !requestedThread.Equals(activeThread, StringComparison.OrdinalIgnoreCase))
                {
                    var recentSourceMsgs = _brainManager.GetHistoryMessages(requestedThread)
                        .Where(m => m.Role.Equals("User", StringComparison.OrdinalIgnoreCase) ||
                                    m.Role.Equals("Slime", StringComparison.OrdinalIgnoreCase))
                        .TakeLast(4)
                        .ToList();

                    if (recentSourceMsgs.Count > 0)
                    {
                        systemBuilder.AppendLine($"\n[Recent Context from {requestedThread} (previous messages before switching to {activeThread})]");
                        foreach (var m in recentSourceMsgs)
                        {
                            string txt = m.Role.Equals("Slime", StringComparison.OrdinalIgnoreCase)
                                ? SlimeToolManager.RemoveStatusLines(m.Content)
                                : m.Content;
                            if (!string.IsNullOrWhiteSpace(txt))
                            {
                                if (txt.Length > 500) txt = txt[..500] + "...";
                                systemBuilder.AppendLine($"{m.Role}: {txt}");
                            }
                        }
                    }
                }

                // Build structured multi-turn conversation history so the model gets clean user/assistant/tool roles
                var conversationTurns = new List<AiConversationTurn>();
                foreach (var histMsg in _brainManager.GetHistoryMessages(activeThread).TakeLast(14))
                {
                    if (histMsg.Role.Equals("User", StringComparison.OrdinalIgnoreCase))
                    {
                        conversationTurns.Add(AiConversationTurn.User(histMsg.Content));
                    }
                    else if (histMsg.Role.Equals("Slime", StringComparison.OrdinalIgnoreCase))
                    {
                        string cleanedHist = SlimeToolManager.RemoveStatusLines(histMsg.Content);
                        if (!string.IsNullOrWhiteSpace(cleanedHist))
                        {
                            conversationTurns.Add(AiConversationTurn.Assistant(cleanedHist));
                        }
                    }
                }
                conversationTurns.Add(AiConversationTurn.User(userTurnBuilder.ToString(), images));

                var nativeTools = SlimeToolManager.GetNativeTools(activeThread, targetRepoPath);
                if (route.IsLocalFastModel)
                {
                    nativeTools = ModelRouterService.FilterToolsForFastLocalModel(nativeTools);
                }
                else if (settings.McpServers != null && settings.McpServers.Count > 0)
                {
                    var mcpTools = await _mcpClient.GetToolsAsync(settings.McpServers);
                    if (mcpTools.Count > 0) nativeTools.AddRange(mcpTools);
                }
                string systemContext = systemBuilder.ToString();

                SlimeToolManager.ResetModificationCount();

                var runResult = await _agentRunner.RunAsync(new SlimeAgentRunRequest
                {
                    OriginalPrompt = prompt,
                    ActiveThread = activeThread,
                    SystemContext = systemContext,
                    ConversationTurns = conversationTurns,
                    Tools = nativeTools,
                    Provider = provider,
                    ApiKey = apiKey,
                    MaxRounds = 8,
                    OnFallbackStatus = statusMsg =>
                    {
                        Dispatcher.InvokeAsync(() =>
                        {
                            SpeechText.Text = statusMsg;
                            AiStatusChanged?.Invoke(statusMsg);
                        });
                    },
                    OnStreamPreview = preview =>
                    {
                        Dispatcher.InvokeAsync(() =>
                        {
                            if (!_agentRunner.IsTurnStreaming) return;
                            SpeechText.Text = preview;
                            AiStreamChunkReceived?.Invoke(activeThread, preview);
                        });
                    },
                    OnFollowUpRoundStarting = (intermediateResponse, shortNote) =>
                    {
                        SpeechText.Text = intermediateResponse;
                        AiStatusChanged?.Invoke(intermediateResponse);
                        _brainManager.SaveMessage(activeThread, "System", shortNote);
                    },
                    ProcessTurnAsync = async (agentResp, isFirstTurn) =>
                    {
                        await _toolDispatchLock.WaitAsync();
                        try
                        {
                            string turnClean = SlimeToolManager.ProcessAgentResponse(
                                agentResp,
                                activeThread,
                                targetRepoPath,
                                _brainManager,
                                out string turnFollowUp,
                                out var pendingChecks,
                                out _);

                            if (agentResp.ToolCalls.Count > 0)
                            {
                                foreach (var tc in agentResp.ToolCalls)
                                {
                                    string icon = tc.Name switch
                                    {
                                        var n when McpClientService.IsMcpToolName(n) => "🔌",
                                        "edit_file" or "write_code" or "write_doc" => "✏️",
                                        "run_command" or "run_check" => "💻",
                                        var n when SlimeToolManager.IsReadOnlyTool(n) => "📖",
                                        _ => "🔧"
                                    };
                                    string argSummary = tc.Arguments.Count == 0
                                        ? "no arguments"
                                        : string.Join(", ", tc.Arguments.Take(2).Select(kv =>
                                        {
                                            string v = (kv.Value ?? "").Replace("\r", " ").Replace("\n", " ");
                                            if (v.Length > 48) v = v[..45] + "...";
                                            return $"{kv.Key}={v}";
                                        }));
                                    AiToolActivityReported?.Invoke(activeThread, new ToolActivityEntry
                                    {
                                        Icon = icon,
                                        ToolName = tc.Name,
                                        Summary = argSummary
                                    });
                                }
                            }

                            if (isFirstTurn)
                            {
                                response = turnClean;
                                _brainManager.SaveMessage(activeThread, "User", prompt);
                            }

                            if (pendingChecks.Count > 0)
                            {
                                SpeechText.Text = turnClean;
                                AiStatusChanged?.Invoke(turnClean);
                                turnFollowUp = await SlimeToolManager.RunCheckRequestsAsync(pendingChecks, targetRepoPath, activeThread, turnFollowUp);
                            }

                            // Execute independent read-only query batches in parallel (Calendar, GitHub, Web, Slack)
                            turnFollowUp = await ParallelToolExecutor.RunReadOnlyBatchesAsync(
                                turnFollowUp,
                                [
                                    _ => ExecutePendingCalendarQueriesAsync(""),
                                    _ => ExecutePendingGitHubQueriesAsync("", targetRepoPath),
                                    _ => ExecutePendingWebQueriesAsync(""),
                                    _ => ExecutePendingSlackQueriesAsync("")
                                ]);

                            // Execute mutating / approval-gated operations sequentially
                            turnFollowUp = await ExecutePendingCalendarEventsAsync(turnFollowUp);
                            turnFollowUp = await ExecutePendingGitHubPrCommentsAsync(turnFollowUp, targetRepoPath);
                            turnFollowUp = await ExecutePendingSlackSendsAsync(turnFollowUp);
                            turnFollowUp = await ExecutePendingShellCommandsAsync(turnFollowUp, targetRepoPath);
                            turnFollowUp = await ExecuteMcpToolCallsAsync(agentResp, turnFollowUp);
                            turnFollowUp = ExecutePendingScreenCaptures(turnFollowUp, out var capturedImages);

                            return new SlimeAgentTurnOutput
                            {
                                CleanResponse = turnClean,
                                FollowUpPrompt = turnFollowUp,
                                CapturedImages = capturedImages
                            };
                        }
                        finally
                        {
                            _toolDispatchLock.Release();
                        }
                    }
                }, requestCts.Token);

                string cleanResponse = runResult.FinalResponse;
                string? fallbackModelUsed = runResult.FallbackModelUsed;

                _usageTracker.Record(
                    route.ProviderName,
                    string.IsNullOrWhiteSpace(fallbackModelUsed) ? route.ModelLabel : fallbackModelUsed,
                    route.Tier,
                    source,
                    ContextManager.EstimateTokens(systemContext) + conversationTurns.Sum(t => ContextManager.EstimateTokens(t.Text)),
                    ContextManager.EstimateTokens(cleanResponse),
                    route.IsLocalFastModel);

                // Save final assistant reply to persistent chat history once at completion
                _brainManager.SaveMessage(activeThread, "Slime", cleanResponse);

                // 3b. Om hon fortfarande påstår något som aldrig skrevs: säg det rakt ut, och låt henne veta det i historiken
                // Till CLI:t: hela händelsekedjan (läste, ändrade, byggde, resultat) följt av hennes svar
                string cliText = SlimeToolManager.ComposeCliText(cleanResponse);

                string? warning = SlimeToolManager.WarningFor(cleanResponse, prompt, activeThread);
                if (warning != null)
                {
                    _brainManager.SaveMessage(activeThread, "System", SlimeToolManager.NoteFor(cleanResponse, prompt));
                    cleanResponse += "\n\n" + warning;
                    cliText += "\n\n" + warning;
                }
                else if (SlimeToolManager.ModificationCount > 0 &&
                         cleanResponse.Trim().EndsWith("I'm asking permission to run a terminal command... 💻)*", StringComparison.Ordinal))
                {
                    cleanResponse += "\n\n✅ Done — your approved command completed successfully.";
                }

                string spokenResponse = cleanResponse;
                string bubbleResponse = cleanResponse;
                if (!string.IsNullOrWhiteSpace(fallbackModelUsed))
                {
                    string fallbackNoteMarkdown = $"*⚡ Primary model was overloaded — answered using fallback model `{fallbackModelUsed}`.*";
                    string fallbackNotePlain = $"⚡ Primary model was overloaded — answered using fallback model {fallbackModelUsed}.";
                    cleanResponse = string.IsNullOrWhiteSpace(cleanResponse)
                        ? fallbackNoteMarkdown
                        : cleanResponse + "\n\n" + fallbackNoteMarkdown;
                    bubbleResponse = string.IsNullOrWhiteSpace(bubbleResponse)
                        ? fallbackNotePlain
                        : bubbleResponse + "\n\n" + fallbackNotePlain;
                }

                // 4. Display the final result in the app (reload settings in case TTS was toggled mid-request)
                var finalSettings = LoadFullSettings();
                SpeechText.Text = bubbleResponse;
                SpeechBubble.Visibility = VoiceService.ShouldShowChatReplyBubble(finalSettings.VoiceTtsEnabled)
                    ? Visibility.Visible
                    : Visibility.Collapsed;
                if (!string.IsNullOrWhiteSpace(cleanResponse))
                {
                    _talkingUntil = DateTime.Now.AddMilliseconds(Math.Clamp(cleanResponse.Length * 25, 800, 2200));
                }
                AiResponseReceived?.Invoke(activeThread, cleanResponse);
                WriteCliResponse(cliRequestId, cliText);
                onCompleted?.Invoke(cleanResponse);
                if (finalSettings.VoiceTtsEnabled && !string.IsNullOrWhiteSpace(spokenResponse))
                {
                    VoiceService.SpeakAsync(spokenResponse, finalSettings);
                }
                ShowSlimeReaction("IDLE", "");
                PlaySounds("Idle.wav");
            }
            catch (OperationCanceledException) when (requestCts.IsCancellationRequested)
            {
                SpeechText.Text = "Request cancelled.";
                SpeechBubble.Visibility = Visibility.Visible;
                AiErrorOccurred?.Invoke("Request cancelled.");
                WriteCliResponse(cliRequestId, SpeechText.Text, true);
                onCompleted?.Invoke(SpeechText.Text);
                ShowSlimeReaction("IDLE", "");
            }
            catch (Exception ex)
            {
                var errorSettings = LoadFullSettings();
                SpeechText.Text = $"Brain freeze! {ex.Message}";
                SpeechBubble.Visibility = VoiceService.ShouldShowChatReplyBubble(errorSettings.VoiceTtsEnabled)
                    ? Visibility.Visible
                    : Visibility.Collapsed;
                AiErrorOccurred?.Invoke(ex.Message);
                WriteCliResponse(cliRequestId, SpeechText.Text, true);
                onCompleted?.Invoke(SpeechText.Text);
                if (errorSettings.VoiceTtsEnabled)
                {
                    VoiceService.SpeakAsync(SpeechText.Text, errorSettings);
                }
                TriggerTalkingForText(SpeechText.Text, "ERROR");
                ShowSlimeReaction("ERROR", "");
                SpeechText.Foreground = Brushes.Red;
            }
            finally
            {
                _isAiBusy = false;
                _activeRequestSource = "App";
                _activeDiscordChannelId = "";
                if (ReferenceEquals(_activeRequestCts, requestCts))
                {
                    _activeRequestCts = null;
                }
                requestCts.Dispose();
            }

            int displayTime = Math.Max(6, SpeechText.Text.Length / 20);
            StartInteractionTimer(displayTime);
        }

        public static IAiProvider GetAiProvider(string providerName, SlimeSettings? settings = null)
        {
            return (providerName ?? "Gemini").ToLowerInvariant() switch
            {
                "claude" => new ClaudeProvider(),
                "openai" or "custom" or "ollama" => new OpenAiCompatibleProvider(
                    settings?.OpenAiCompatibleBaseUrl,
                    settings?.OpenAiCompatibleModel),
                _ => new GeminiProvider()
            };
        }

        private void OnProviderChangeClick(object sender, RoutedEventArgs e)
        {
            if (sender is MenuItem item)
            {
                string selectedProvider = item.Tag?.ToString() ?? "Gemini";
                var config = LoadFullSettings();
                config.SelectedProvider = selectedProvider;
                SaveFullSettings(config);

                RefreshPhase5MenuChecks();

                ShowTempMessage($"Brain switched to {selectedProvider}!", "CUTE", 3);
            }
        }

        private void ShowSlimeReaction(string status, string message)
        {
            Dispatcher.Invoke(() =>
            {
                if (!string.IsNullOrEmpty(message))
                {
                    SpeechText.Text = message;
                    SpeechBubble.Visibility = Visibility.Visible;
                    TriggerTalkingForText(message, status);
                }

                string upper = (status ?? "").ToUpperInvariant();
                if (upper == "HURRAY")
                {
                    SpawnEmoteBurst("🎉", 3, spin: true);
                    SpawnEmoteBurst("✨", 2);
                }
                else if (upper == "STREAK")
                {
                    SpawnEmoteBurst("✨", 3);
                }
                else if (upper == "CUTE")
                {
                    SpawnEmoteBurst("💖", 2);
                }
                else if (upper == "SCARED")
                {
                    SpawnEmoteBurst("💫", 3, spin: true);
                }

                _externalAvatarController?.SendEmotion(upper);
                _ = PlayAnimationLoop(upper);
            });
        }

        private async Task<bool> ConfirmSensitiveActionAsync(string title, string details, bool alwaysRequire = false)
        {
            if (!alwaysRequire && !LoadFullSettings().RequireApprovalForSensitiveActions)
                return true;

            // Remote Discord Human-in-the-Loop approval via interactive Approve/Decline buttons (non-blocking async!)
            if (string.Equals(_activeRequestSource, "Discord", StringComparison.OrdinalIgnoreCase))
            {
                if (_discordBridge.IsRunning && !string.IsNullOrWhiteSpace(_activeDiscordChannelId))
                {
                    try
                    {
                        return await _discordBridge.RequestRemoteApprovalAsync(
                            _activeDiscordChannelId,
                            title,
                            details,
                            timeoutSeconds: 120);
                    }
                    catch
                    {
                        return false;
                    }
                }
                return false;
            }

            try
            {
                return SlimeToolManager.ConfirmRun?.Invoke(title, details) ?? false;
            }
            catch
            {
                return false;
            }
        }

        private async Task<string> ExecutePendingCalendarEventsAsync(string followUpPrompt)
        {
            var requests = SlimeToolManager.TakePendingCalendarEvents();
            if (requests.Count == 0) return followUpPrompt;

            var sb = new System.Text.StringBuilder(followUpPrompt);
            sb.AppendLine("\n[Google Calendar Results]");
            foreach (var req in requests)
            {
                if (req.ParseError != null)
                {
                    sb.AppendLine($"- FAILED ({req.Title}): {req.ParseError}");
                    continue;
                }

                string actionVerb = req.IsDelete ? "DELETE" : (req.IsMove ? "MOVE/RESCHEDULE" : "CREATE");
                string confirmDetails =
                    $"Slime wants to {actionVerb} a Google Calendar event:\n\n" +
                    $"Title: {req.Title}\n" +
                    (req.IsDelete
                        ? (req.OldStartHint.HasValue ? $"Date/Time hint: {req.OldStartHint.Value:yyyy-MM-dd HH:mm}\n" : "")
                        : $"Start: {req.Start:yyyy-MM-dd HH:mm} ({req.DurationMinutes} min)\n") +
                    (!string.IsNullOrWhiteSpace(req.Description) ? $"Description: {req.Description}\n" : "") +
                    "\nAllow this calendar change?";

                if (!await ConfirmSensitiveActionAsync("Slime wants to modify Google Calendar", confirmDetails))
                {
                    sb.AppendLine($"- DECLINED BY USER ({req.Title}): The user declined the calendar {actionVerb.ToLowerInvariant()} confirmation. Do not retry unless asked.");
                    continue;
                }

                (bool ok, string msg) = req.IsDelete
                    ? await _calendarWatcher.DeleteEventAsync(req.Title, req.OldStartHint)
                    : req.IsMove
                        ? await _calendarWatcher.MoveOrUpdateEventAsync(req.Title, req.Start, req.DurationMinutes, req.OldStartHint)
                        : await _calendarWatcher.AddStructuredEventAsync(req.Title, req.Start, req.DurationMinutes, req.Description);
                sb.AppendLine(ok ? $"- SUCCESS: {msg}" : $"- FAILED: {msg}");
            }
            return sb.ToString();
        }

        private async Task<string> ExecutePendingGitHubQueriesAsync(string followUpPrompt, string? targetRepoPath)
        {
            var queries = SlimeToolManager.TakePendingGitHubQueries();
            if (queries.Count == 0) return followUpPrompt;

            var sb = new System.Text.StringBuilder(followUpPrompt);
            var settings = LoadFullSettings();
            string? token = !string.IsNullOrWhiteSpace(settings.GitHubToken) ? settings.GitHubToken : null;

            string repoDir = !string.IsNullOrWhiteSpace(targetRepoPath) && Directory.Exists(targetRepoPath)
                ? targetRepoPath
                : (!string.IsNullOrWhiteSpace(settings.ReposRootPath) && Directory.Exists(settings.ReposRootPath)
                    ? settings.ReposRootPath
                    : Directory.GetCurrentDirectory());

            var boundRepos = _brainManager.GetBoundRepos();

            foreach (var q in queries)
            {
                var repoInfo = GitHubService.ResolveRepoInfo(
                    q.RepoHint,
                    fallbackWorkingDir: repoDir,
                    boundRepos: boundRepos,
                    windowsReposRoot: settings.ReposRootPath,
                    wslReposRoot: settings.WslReposRootPath);

                if (!repoInfo.HasValue)
                {
                    sb.AppendLine($"\n[GITHUB QUERY RESULT]\nNo GitHub repository detected for '{q.RepoHint ?? repoDir}'.");
                    continue;
                }

                var (owner, repo) = repoInfo.Value;
                if (q.Kind == "failure")
                {
                    sb.AppendLine($"\n[GITHUB ACTIONS FAILURE LOGS ({owner}/{repo})]");
                    try
                    {
                        string summary = await _gitHubWatcher.Service.GetFailureSummaryWithLogAsync(owner, repo, q.RunId, maxLines: 100, token: token);
                        sb.AppendLine(summary);
                    }
                    catch (Exception ex)
                    {
                        sb.AppendLine($"Error fetching GitHub failure logs: {ex.Message}");
                    }
                }
                else if (q.Kind == "prs")
                {
                    sb.AppendLine($"\n[OPEN GITHUB PULL REQUESTS ({owner}/{repo})]");
                    try
                    {
                        var prs = await _gitHubWatcher.Service.GetOpenPullRequestsAsync(owner, repo, limit: 10, token: token);
                        if (prs.Count == 0)
                        {
                            sb.AppendLine("No open pull requests found.");
                        }
                        else
                        {
                            foreach (var pr in prs)
                            {
                                sb.AppendLine($"- PR #{pr.Number}: {pr.Title} ({pr.HeadBranch} -> {pr.BaseBranch}) by @{pr.UserLogin} | {pr.HtmlUrl}");
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        sb.AppendLine($"Error fetching open PRs: {ex.Message}");
                    }
                }
            }

            return sb.ToString();
        }

        private async Task<string> ExecutePendingCalendarQueriesAsync(string followUpPrompt)
        {
            var queries = SlimeToolManager.TakePendingCalendarQueries();
            if (queries.Count == 0) return followUpPrompt;

            int maxDays = Math.Clamp(queries.Max(), 1, 60);
            var sb = new System.Text.StringBuilder(followUpPrompt);
            sb.AppendLine($"\n[UPCOMING CALENDAR EVENTS (Next {maxDays} days)]");

            try
            {
                var calTask = _calendarWatcher.GetUpcomingEventsSummaryAsync(maxDays, 15);
                if (await Task.WhenAny(calTask, Task.Delay(3500)) == calTask)
                {
                    string? summary = await calTask;
                    sb.AppendLine(string.IsNullOrWhiteSpace(summary) ? "No upcoming Google Calendar events found or credentials.json not configured." : summary);
                }
                else
                {
                    sb.AppendLine("Calendar check timed out.");
                }
            }
            catch (Exception ex)
            {
                sb.AppendLine($"Calendar error: {ex.Message}");
            }

            return sb.ToString();
        }

        private async Task<string> ExecutePendingWebQueriesAsync(string followUpPrompt)
        {
            var queries = SlimeToolManager.TakePendingWebQueries();
            if (queries.Count == 0) return followUpPrompt;

            var sb = new System.Text.StringBuilder(followUpPrompt);
            foreach (var q in queries)
            {
                if (string.Equals(q.Kind, "search", StringComparison.OrdinalIgnoreCase))
                {
                    string res = await SlimeToolManager.SearchWebAsync(q.QueryOrUrl);
                    sb.AppendLine($"\n[WEB SEARCH RESULTS FOR \"{q.QueryOrUrl}\"]\n{res}");
                }
                else if (string.Equals(q.Kind, "fetch", StringComparison.OrdinalIgnoreCase))
                {
                    string content = await SlimeToolManager.FetchUrlContentAsync(q.QueryOrUrl);
                    sb.AppendLine($"\n[FETCHED URL CONTENT ({q.QueryOrUrl})]\n{content}");
                }
            }

            return sb.ToString();
        }

        private async Task<string> ExecutePendingSlackQueriesAsync(string followUpPrompt)
        {
            var queries = SlimeToolManager.TakePendingSlackQueries();
            if (queries.Count == 0) return followUpPrompt;

            int maxHours = Math.Clamp(queries.Max(), 1, 336);
            var sb = new System.Text.StringBuilder(followUpPrompt);
            sb.AppendLine($"\n[SLACK UNANSWERED @MENTIONS & DMS (Last {maxHours}h)]");

            string summary = await GetFormattedSlackUnansweredAsync(maxHours);
            sb.AppendLine(summary);
            return sb.ToString();
        }

        private async Task<string> ExecutePendingSlackSendsAsync(string followUpPrompt)
        {
            var requests = SlimeToolManager.TakePendingSlackSends();
            if (requests.Count == 0) return followUpPrompt;

            var settings = LoadFullSettings();
            var sb = new System.Text.StringBuilder(followUpPrompt);
            sb.AppendLine("\n[SLACK SEND RESULTS]");

            foreach (var req in requests)
            {
                string confirmDetails =
                    $"Slime wants to send a Slack message:\n\n" +
                    $"Channel: {req.Channel}\n" +
                    (!string.IsNullOrWhiteSpace(req.ThreadTs) ? $"Thread TS: {req.ThreadTs}\n" : "") +
                    $"\nMessage:\n{req.Text}\n\n" +
                    "Send this message to Slack?";

                if (!await ConfirmSensitiveActionAsync("Slime wants to send a Slack message", confirmDetails, alwaysRequire: true))
                {
                    sb.AppendLine($"- DECLINED BY USER ({req.Channel}): The user declined sending this Slack message. Do not retry unless asked.");
                    continue;
                }

                var (ok, msg) = await _slackWatcher.Service.PostMessageAsync(req.Channel, req.Text, req.ThreadTs, settings.SlackToken);
                sb.AppendLine(ok ? $"- SUCCESS: {msg}" : $"- FAILED: {msg}");
            }

            return sb.ToString();
        }

        private async Task<string> ExecutePendingGitHubPrCommentsAsync(string followUpPrompt, string? targetRepoPath)
        {
            var requests = SlimeToolManager.TakePendingGitHubPrComments();
            if (requests.Count == 0) return followUpPrompt;

            var settings = LoadFullSettings();
            string? token = !string.IsNullOrWhiteSpace(settings.GitHubToken) ? settings.GitHubToken : null;
            string repoDir = !string.IsNullOrWhiteSpace(targetRepoPath) && Directory.Exists(targetRepoPath)
                ? targetRepoPath
                : (!string.IsNullOrWhiteSpace(settings.ReposRootPath) && Directory.Exists(settings.ReposRootPath)
                    ? settings.ReposRootPath
                    : Directory.GetCurrentDirectory());

            var boundRepos = _brainManager.GetBoundRepos();
            var sb = new System.Text.StringBuilder(followUpPrompt);
            sb.AppendLine("\n[GITHUB PR COMMENT RESULTS]");

            foreach (var req in requests)
            {
                var repoInfo = GitHubService.ResolveRepoInfo(
                    req.RepoHint,
                    fallbackWorkingDir: repoDir,
                    boundRepos: boundRepos,
                    windowsReposRoot: settings.ReposRootPath,
                    wslReposRoot: settings.WslReposRootPath);

                if (repoInfo == null)
                {
                    sb.AppendLine($"- FAILED (PR #{req.PrNumber}): Could not detect a GitHub repository for '{req.RepoHint ?? repoDir}'.");
                    continue;
                }

                string confirmDetails =
                    $"Slime wants to post a comment on GitHub Pull Request {repoInfo.Value.owner}/{repoInfo.Value.repo}#{req.PrNumber}:\n\n" +
                    $"{req.Body}\n\n" +
                    "Post this PR comment to GitHub?";

                if (!await ConfirmSensitiveActionAsync("Slime wants to comment on a GitHub PR", confirmDetails, alwaysRequire: true))
                {
                    sb.AppendLine($"- DECLINED BY USER (PR #{req.PrNumber}): The user declined posting this PR comment. Do not retry unless asked.");
                    continue;
                }

                var (ok, msg) = await _gitHubWatcher.Service.CommentOnPullRequestAsync(
                    repoInfo.Value.owner,
                    repoInfo.Value.repo,
                    req.PrNumber,
                    req.Body,
                    token);
                sb.AppendLine(ok ? $"- SUCCESS: {msg}" : $"- FAILED: {msg}");
            }

            return sb.ToString();
        }

        private async Task<string> ExecutePendingShellCommandsAsync(string followUpPrompt, string? targetRepoPath)
        {
            var requests = SlimeToolManager.TakePendingShellCommands();
            if (requests.Count == 0) return followUpPrompt;

            var settings = LoadFullSettings();
            string workDir = !string.IsNullOrWhiteSpace(targetRepoPath) && Directory.Exists(targetRepoPath)
                ? targetRepoPath
                : (!string.IsNullOrWhiteSpace(settings.ReposRootPath) && Directory.Exists(settings.ReposRootPath)
                    ? settings.ReposRootPath
                    : Directory.GetCurrentDirectory());

            var sb = new System.Text.StringBuilder(followUpPrompt);
            sb.AppendLine("\n[TERMINAL COMMAND RESULTS]");

            foreach (var req in requests)
            {
                if (SlimeToolManager.IsForbiddenShellCommand(req.Command, out string blockReason))
                {
                    sb.AppendLine($"- BLOCKED: {blockReason}");
                    continue;
                }

                bool isWslTarget = WslBridgeService.TryParseWslUncPath(workDir, out string wslDistro, out string wslLinuxDir);
                string confirmDetails = isWslTarget
                    ? $"Slime wants to run a WSL ({wslDistro}) bash command:\n\n" +
                      $"WSL working directory:\n  {wslLinuxDir}\n\n" +
                      $"Command:\n  {req.Command}\n" +
                      (!string.IsNullOrWhiteSpace(req.Reason) ? $"\nReason: {req.Reason}\n" : "") +
                      "\nAllow Slime to run this command?"
                    : $"Slime wants to run a local PowerShell command:\n\n" +
                      $"Working directory:\n  {workDir}\n\n" +
                      $"Command:\n  {req.Command}\n" +
                      (!string.IsNullOrWhiteSpace(req.Reason) ? $"\nReason: {req.Reason}\n" : "") +
                      "\nAllow Slime to run this command?";

                if (!await ConfirmSensitiveActionAsync("Slime wants to run a terminal command", confirmDetails, alwaysRequire: true))
                {
                    sb.AppendLine($"- DECLINED BY USER: The user declined running `{req.Command}`. Do not retry unless asked.");
                    continue;
                }

                try
                {
                    if (isWslTarget)
                    {
                        var (wslExit, wslOutput, wslTimedOut) = await WslBridgeService.RunWslShellCommandAsync(
                            wslDistro, wslLinuxDir, req.Command, timeoutSeconds: 30);
                        if (wslTimedOut)
                        {
                            sb.AppendLine($"- TIMED OUT (30s): `{req.Command}`");
                            continue;
                        }
                        if (wslExit == 0) SlimeToolManager.RecordExternalModification();
                        sb.AppendLine($"WSL ({wslDistro}) Command: `{req.Command}` (exit code {wslExit})");
                        sb.AppendLine(string.IsNullOrWhiteSpace(wslOutput) ? "(no output)" : wslOutput);
                        continue;
                    }

                    string encodedCommand = Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(req.Command));
                    var psi = new System.Diagnostics.ProcessStartInfo
                    {
                        FileName = "powershell.exe",
                        Arguments = $"-NoProfile -NonInteractive -EncodedCommand {encodedCommand}",
                        WorkingDirectory = workDir,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        UseShellExecute = false,
                        CreateNoWindow = true
                    };

                    using var proc = System.Diagnostics.Process.Start(psi);
                    if (proc == null)
                    {
                        sb.AppendLine($"- FAILED: Could not start PowerShell for `{req.Command}`.");
                        continue;
                    }

                    var stdoutTask = proc.StandardOutput.ReadToEndAsync();
                    var stderrTask = proc.StandardError.ReadToEndAsync();
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));

                    try
                    {
                        await proc.WaitForExitAsync(cts.Token);
                    }
                    catch (OperationCanceledException)
                    {
                        try { proc.Kill(entireProcessTree: true); } catch { }
                        sb.AppendLine($"- TIMED OUT (30s): `{req.Command}`");
                        continue;
                    }

                    string stdout = (await stdoutTask).Trim();
                    string stderr = (await stderrTask).Trim();
                    string combined = string.IsNullOrEmpty(stderr)
                        ? stdout
                        : (string.IsNullOrEmpty(stdout) ? stderr : $"{stdout}\n[stderr]\n{stderr}");

                    if (combined.Length > 8000)
                    {
                        combined = combined[..8000] + "\n... [output truncated]";
                    }

                    if (proc.ExitCode == 0) SlimeToolManager.RecordExternalModification();
                    sb.AppendLine($"Command: `{req.Command}` (exit code {proc.ExitCode})");
                    sb.AppendLine(string.IsNullOrWhiteSpace(combined) ? "(no output)" : combined);
                }
                catch (Exception ex)
                {
                    sb.AppendLine($"- FAILED (`{req.Command}`): {ex.Message}");
                }
            }

            return sb.ToString();
        }

        private async Task<string> ExecuteMcpToolCallsAsync(AiAgentResponse agentResp, string followUpPrompt)
        {
            var mcpCalls = agentResp.ToolCalls.Where(tc => McpClientService.IsMcpToolName(tc.Name)).ToList();
            if (mcpCalls.Count == 0) return followUpPrompt;

            var sb = new System.Text.StringBuilder(followUpPrompt);
            sb.AppendLine("\n[MCP TOOL RESULTS]");
            foreach (var call in mcpCalls)
            {
                string argPreview = call.Arguments.Count == 0
                    ? "(no arguments)"
                    : string.Join("\n", call.Arguments.Select(kv => $"  {kv.Key}: {kv.Value}"));
                string confirmDetails =
                    $"Slime wants to invoke external MCP tool `{call.Name}`:\n\n" +
                    $"{argPreview}\n\n" +
                    "Allow this MCP tool call?";

                if (!await ConfirmSensitiveActionAsync("Slime wants to call an external MCP tool", confirmDetails))
                {
                    sb.AppendLine($"Tool `{call.Name}`: DECLINED BY USER (or blocked from remote Discord session). Do not retry unless asked.");
                    continue;
                }

                string result = await _mcpClient.CallToolAsync(call.Name, call.Arguments);
                sb.AppendLine($"Tool `{call.Name}`:\n{result}");
            }
            return sb.ToString();
        }

        private string ExecutePendingScreenCaptures(string followUpPrompt, out List<AiImageAttachment> capturedImages)
        {
            capturedImages = [];
            var requests = SlimeToolManager.TakePendingScreenCaptures();
            if (requests.Count == 0) return followUpPrompt;

            bool fullScreen = string.Equals(requests[0], "full_screen", StringComparison.OrdinalIgnoreCase);
            var sb = new System.Text.StringBuilder(followUpPrompt);

            try
            {
                var (pngBytes, width, height, label) = CaptureScreenPng(fullScreen);
                if (pngBytes == null || pngBytes.Length == 0)
                {
                    sb.AppendLine("\n[SCREEN CAPTURE FAILED]\nCould not capture the screen or active window.");
                    return sb.ToString();
                }

                string shortLabel = label.Length > 60 ? label[..57] + "..." : label;
                string modeLabel = fullScreen ? "Full Screen" : "Active Window";
                capturedImages.Add(new AiImageAttachment(
                    "image/png",
                    Convert.ToBase64String(pngBytes),
                    $"{modeLabel}: {shortLabel} ({width}x{height})"));

                sb.AppendLine($"\n[SCREEN CAPTURE ATTACHED]");
                sb.AppendLine($"Captured {modeLabel}: \"{shortLabel}\" ({width}x{height}). The screenshot is attached in the next message; inspect it visually and answer the user's question.");
            }
            catch (Exception ex)
            {
                sb.AppendLine($"\n[SCREEN CAPTURE FAILED]\n{ex.Message}");
            }

            return sb.ToString();
        }

        public string FormatSlackUnansweredWithWaitingBadges(IReadOnlyList<SlackUnansweredItem> items)
        {
            var waitingList = _brainManager.GetActiveWaitingOn();
            return SlackService.FormatUnansweredSummary(
                items,
                waitingOnBadgeResolver: item =>
                {
                    var match = SlackWatcher.FindMatchingWaitingOn(item, waitingList);
                    return match != null ? $"Waiting-On #{match.Id}: {match.WhoOrProject}" : null;
                });
        }

        public async Task<string> GetFormattedSlackUnansweredAsync(int lookbackHours = 72)
        {
            var settings = LoadFullSettings();
            string? token = SlackService.ResolveToken(settings.SlackToken);
            if (string.IsNullOrWhiteSpace(token))
            {
                return "⚠️ Ingen Slack-token är inlagd ännu. Kör `/slack token` (eller högerklicka på Slime -> Settings -> Setup Wizard & All Settings... -> Integrations) och klistra in din `xoxp-...` (User Token) eller `xoxb-...` (Bot Token).";
            }

            _slackWatcher.SlackToken = settings.SlackToken;
            var auth = await _slackWatcher.Service.TestConnectionAsync(token);
            if (!auth.Ok)
            {
                return $"⚠️ Kunde inte ansluta till Slack API: {auth.Error}";
            }

            var items = await _slackWatcher.RefreshUnansweredAsync(lookbackHours, maxItems: 15);
            return FormatSlackUnansweredWithWaitingBadges(items);
        }

        public void PromptAndSaveSlackToken()
        {
            var currentSettings = LoadFullSettings();
            string token = SlimeInputDialog.Show(
                "Slack Configuration",
                "Enter your Slack User OAuth Token (xoxp-...) or Bot Token (xoxb-...):",
                currentSettings.SlackToken);

            if (!string.IsNullOrWhiteSpace(token) && token != "Enter your Key here!")
            {
                currentSettings.SlackToken = token.Trim();
                SaveFullSettings(currentSettings);
                _slackWatcher.Start(currentSettings.SlackToken);
                ShowTempMessage("Slack token saved! Watching @mentions & DMs 💬", "IDLE", 4);
                PlaySounds("Idle.wav");
            }
        }
    }
}
