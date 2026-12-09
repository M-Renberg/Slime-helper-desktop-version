# SlimeHelper – Genomförda Faser & Historik (Fas 1–10)

Den här filen arkiverar allt som redan är byggt, verifierat och levererat i SlimeHelper (Fas 1–10, motsvarande **14 av 20** punkter från den stora konkurrentanalysen).  
För aktuella kvarvarande mål och planer, se [ROADMAP.md](ROADMAP.md).

---

## Översikt av avklarade roadmap-punkter (14 / 20)

| Prio | # | Funktion | Kategori | Fas | Nyckelklasser / Filer |
| :--- | :-: | :--- | :--- | :-: | :--- |
| **P0** | **#18** | ✅ Krypterad nyckelhantering (Windows DPAPI) + borttagning av `%TEMP%`-kopia | Säkerhet | Fas 8 | `SecureSettingsCrypto.cs`, `ContextManager.cs` |
| **P0** | **#14** | ✅ MCP 2.0: `Env`-variabler, Streamable HTTP/SSE, `resources` & `prompts` | Ekosystem | Fas 8 | `McpClientService.cs`, `SettingsWindow.xaml` |
| **P0** | **#20** | ✅ Modularisera agentloopen (`SlimeAgentRunner`) + automatiserad testsvit (`xUnit`) | Arkitektur | Fas 8 | `SlimeAgentRunner.cs`, `SlimeHelper.Tests/` |
| **P1** | **#15** | ✅ Parallella read-only-verktyg (`Task.WhenAll`) & bakgrundsagenter (`/bg`) | Agentkraft | Fas 8 | `ParallelToolExecutor.cs`, `BackgroundAgentQueue.cs` |
| **P1** | **#1** | ✅ Naturlig neural TTS (Kitten TTS 2 Tiny `Serena` → Edge Neural `Ava` → SAPI) + realtids-läppsynk | Röst | Fas 9 | `TtsService.cs`, `AudioEngine.cs`, `Scripts/kitten_tts_worker.py` |
| **P1** | **#2** | ✅ Provider-oberoende STT (Gemini / Groq / `whisper-cli`) + Adaptiv C# VAD | Röst | Fas 9 | `SttService.cs`, `AudioEngine.cs`, `VoiceService.cs` |
| **P1** | **#12** | ✅ Automatisk LLM-komprimering av trådar & bakgrundsextraktion till minne | Minne | Fas 9 | `ThreadCompactionService.cs`, `SlimeBrainManager.cs` |
| **P1** | **#13** | ✅ Hybrid modell-routing (Fast/Smart/Lokal) + token- & kostnadsspårning (`/usage`) | AI & Kostnad | Fas 9 | `ModelRouterService.cs`, `UsageTrackerService.cs` |
| **P1** | **#10** | ✅ Hybrid RAG i `SlimeMemory` & Obsidian (SQLite `winsqlite3.dll` `FTS5` + binära SIMD-vektorer + RRF) | Minne | Fas 9 | `SlimeDatabase.cs`, `HybridRagIndexService.cs`, `EmbeddingService.cs` |
| **P2** | **#8** | ✅ Visuella verktygskort & färgkodad kod-diff i chatten och godkännandedialogen | UX & Tillit | Fas 10 | `LineDiffEngine.cs`, `ApprovalDiffDialog.xaml`, `ChatWindow.xaml` |
| **P2** | **#9** | ✅ Fjärrgodkännande (Human-in-the-Loop) via Discord-knappar (`INTERACTION_CREATE`) | Mobil / Agent | Fas 10 | `DiscordBridgeService.cs`, `MainWindow.xaml.cs` |
| **P2** | **#17** | ✅ Händelsedrivna regler ("If This Then Slime") mellan Watchers & Skills | Proaktivitet | Fas 10 | `AutomationRuleEngine.cs`, `/rules`, `create_rule` |
| **P2** | **#11** | ✅ Opt-in lokal aktivitetstidslinje + `Windows.Media.Ocr` i delad SQLite (`slime.db`) | Kontext | Fas 10 | `SlimeDatabase.cs`, `ActivityTimelineService.cs`, `WindowsOcrService.cs` |
| **P2** | **#16** | ✅ E-postintegration (Gmail REST API v1: sök, läs & Human-in-the-Loop-utkast) | Integrationer | Fas 10 | `GmailService.cs`, `/gmail`, `search_emails`/`read_email`/`create_email_draft` |

---

## Fas 1 – Quick Wins ✅
- **1.1 Agentstyrda Crons & Morgonbriefing:** `SlimeScheduledTask` med persistens i `SlimeBrain/memory/scheduled_tasks.json`, naturliga scheman på svenska/engelska + 5-fälts cron, samt verktygen `schedule_task`, `list_scheduled_tasks`, `delete_scheduled_task`.
- **1.2 "Kolla min skärm"-verktyg (`capture_screen`):** `ActivityWatcher.CaptureScreenPng(bool fullScreen)` kopplat till `AiImageAttachment` för aktivt fönster eller helskärm.

## Fas 2 – Säkerhet & Kraft (Human-in-the-Loop) ✅
- **2.1 Godkännandeflöde:** Trådsäker `SlimeToolManager.ConfirmRun` för alla skrivande/externa åtgärder (kalenderändringar, `git_commit`, Slack, GitHub PR-kommentarer, terminalkommandon, Gmail-utkast).
- **2.2 Tvåvägs-integrationer & kontrollerad terminal:** `send_slack_message`, `comment_github_pr` och `run_command` (30 s timeout + hårda spärrar mot `git push` och destruktiva mönster i `IsForbiddenShellCommand`).

## Fas 3 – Utbyggbarhet & Smartare Minne ✅
- **3.1 MCP-klientstöd:** Lättviktig JSON-RPC 2.0-klient (`McpClientService.cs`) som exponerar externa MCP-verktyg som `mcp__<server>__<tool>`.
- **3.2 Markdown-baserade Skills (On-Demand):** `SlimeBrain/skills/` med YAML-frontmatter och verktygen `list_skills`, `load_skill`, `save_skill`.
- **3.3 Förbättrad tråd-sammanfattning & fuzzy minnessökning:** Radkapande `AppendToThreadSummary` + IDF/ordstams-/trigram-rankning i `SlimeMemory.SearchNodes`.

## Fas 4 – Närvaro Överallt ✅
- **4.1 Mobilkanal (Discord-brygga):** Beroendefri Discord Gateway v10 + REST (`DiscordBridgeService.cs`) med strikt `DiscordAllowedUserId`-allowlist och meddelandedelning.
- **4.2 Grundläggande röststöd:** Push-to-Talk + TTS (senare kraftigt uppgraderat i Fas 9).

## Fas 5 – Sista milen (UX, Slash-kommandon & Startpaket) ✅
- **5.1 Slash-kommandon & meny:** `/discord`, `/tts`, `/cron`, `/skills`, `/mcp`, `/approval`, `/help` samt högerklicksmeny i `MainWindow`.
- **5.2 Startpaket för Skills:** `SeedDefaultSkillsIfEmpty()` skapar `morning-briefing.md` och `pr-review.md`.
- **5.3 Global Push-to-Talk-snabbknapp (`Ctrl+Alt+V`):** `GlobalWordWatcher.OnPushToTalkHotkey`.

## Fas 6 – Delbarhet & Flexibilitet ✅
- **6.1 `OpenAiCompatibleProvider`:** En enda provider med SSE-streaming, native tool calling och bildbilagor för OpenAI, OpenRouter, DeepSeek, Groq och lokal Ollama/LM Studio.
- **6.2 Samlat `SettingsWindow` / Setup Wizard:** Mörkt inställningsfönster med flikar (*AI Brain*, *Integrations*, *Voice & Safety*, *MCP & Skills*) och 1-klickspresets.

## Fas 7 – Naturlig AI-röst, Standard-MCP & Verktyg ✅
- **7.1 Karaktärsröst:** Implementerad fullt ut via #1 i Fas 9.
- **7.2 Standard-MCP-presets:** Automatisk `npx` → `npx.cmd`-upplösning på Windows + 1-klickspresets för *Context7* och *Playwright*.
- **7.3 Default-meddelande för påminnelser:** Valfri `message`-parameter på `set_reminder` / `/remind`.
- **7.4 Lokal fil- & mappsökning (`find_on_pc`):** Säkert sökverktyg utanför bundna repos med djup-, antal-, tids- och hemlighetsspärrar.

## Fas 8 – Säkerhet, MCP 2.0, Arkitektur & Parallellism (P0 + P1) ✅
- **#18 Windows DPAPI (`SecureSettingsCrypto.cs`):** Beroendefri Win32 `crypt32.dll` DPAPI-kryptering av alla API-nycklar och tokens, automatisk klartextmigrering, och borttagen `%TEMP%\slime_settings.json`-kopia.
- **#14 MCP 2.0 (`McpClientService.cs`):** Stöd för `stdio` `Env`-variabler (DPAPI-skyddade), fjärr-MCP via **Streamable HTTP/SSE** (`Mcp-Session-Id` + 404-återhämtning), `resources/list` + `mcp_read_resource`, samt `prompts/list` + `/mcp prompt`.
- **#20 Modularisering & testsvit:** Extraherad UI-fri `SlimeAgentRunner` + `SlimeHelper.Tests` (`xUnit`, `net10.0-windows` — nu **85 automatiska tester**).
- **#15 Parallella verktyg & bakgrundsagenter:** `ParallelToolExecutor` (upp till 4 samtidiga read-only-verktyg via `Task.WhenAll`) + `BackgroundAgentQueue` (`/bg` + bakgrundskörda crons utan UI-låsning).

## Fas 9 – Naturlig Röst, Smartare Minne & Hybrid-Routing (P1) ✅
- **#1 100 % gratis 3-stegs neural TTS + läppsynk:**
  1. **Kitten TTS 2 Tiny** (`KittenML/kitten-tts-2-nano`, röst `Serena`, ~17 MB ONNX på CPU, varmhållen worker i `Scripts/kitten_tts_worker.py`) med live 30 ms RMS-läppsynk via Win32 `waveOut`.
  2. **Microsoft Edge Neural TTS** (`en-US-AvaMultilingualNeural`, 0 MB, 0 % lokal CPU) med `WordBoundary`-synkad läppsynk.
  3. **Windows SAPI** som offline-fallback.
- **#2 Provider-oberoende STT + Adaptiv C# VAD:** Win32 `waveIn` direkt i minnet, adaptiv energi/ZCR VAD med auto-stopp och *barge-in*, samt `ISpeechToTextProvider` (lokal `whisper-cli.exe` / gratis Groq Whisper / Gemini Multimodal STT).
- **#12 Automatisk LLM-trådkomprimering & minnesextraktion:** `ThreadCompactionService.cs` komprimerar utputtade meddelanden i bakgrunden och extraherar nya `MemoryNode`-poster med dubblettkontroll.
- **#13 Hybrid modell-routing & kostnadsspårning:** `ModelRouterService.cs` (automatisk Fast/Smart-routing + `/fast` och `/smart`) samt `UsageTrackerService.cs` (`/usage` med dags-/månadsstatistik).
- **#10 Hybrid RAG (`SlimeDatabase.cs` + `HybridRagIndexService.cs`):** Beroendefri SQLite via Windows inbyggda `winsqlite3.dll` (WAL-läge) i delad `slime.db` med **`FTS5` BM25** + binära `float32` `BLOB`-vektorer + `Vector<float>` SIMD cosine similarity sammanslaget via RRF + inkrementell SHA-256-indexering av `SlimeMemory` och Obsidian.

## Fas 10 – Visuella Diffar, Fjärrgodkännande, Automation, Tidslinje & Gmail (P2) ✅
- **#8 Visuella verktygskort & färgkodad kod-diff:** `LineDiffEngine.cs` (ren C# LCS-diff), mörk WPF-modal `ApprovalDiffDialog.xaml` och kollapsbara verktygskort i `ChatWindow`.
- **#9 Fjärrgodkännande via Discord-knappar:** Discord Message Components (`Approve`/`Decline`) i `DiscordBridgeService.cs` med `INTERACTION_CREATE`, strikt allowlist och 120 s auto-decline timeout.
- **#17 Händelsedrivna regler ("If This Then Slime"):** `AutomationRuleEngine.cs` med atomisk `rules.json`, 9 watcher-triggers (`ci_failed`, `ci_succeeded`, `slack_mention`, `meeting_soon`, `git_dirty`, `git_unpushed`, `high_cpu`, `break_due`, `code_streak`), filter, `{{placeholder}}`/`skill:`-mallar, per-regel cooldown, globalt timtak, `/rules` och `create_rule`/`list_rules`/`delete_rule`.
- **#11 Lokal aktivitetstidslinje + opt-in `Windows.Media.Ocr`:** `ActivityTimelineService.cs` + `WindowsOcrService.cs` i delad `slime.db` (`winsqlite3.dll` WAL + `FTS5`), automatisk sessionssammanslagning, hård Privacy Guard (blockerar lösenordshanterare, inkognito, banker och redakterar API-nycklar), 30-dagars retention, `query_activity_timeline`, `/timeline` och inställningar i `SettingsWindow`.
- **#16 E-postintegration (Gmail API):** Beroendefri `GmailService.cs` (0 nya NuGet-paket, återanvänder `Google.Apis.Auth` + `credentials.json` med separat `gmail_token.json`), `search_emails` + `read_email` (read-only), `create_email_draft` (alltid Human-in-the-Loop-bekräftelse, RFC 2822 UTF-8 MIME), `/gmail` och opt-in-reglage i `SettingsWindow`.
