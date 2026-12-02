# SlimeHelper – Utvecklingsroadmap

Den här filen sammanfattar nästa steg för att utveckla Slime till en ännu starkare, mer proaktiv och utbyggbar AI-assistent, inspirerad av moderna agentplattformar som OpenClaw och Squidler/Squid AI.

---

## Nuläge (vad Slime redan klarar)

- **Skrivbordskompis & UI:** WPF-applikation med animationer, skins/paperdoll, chattfönster (`ChatWindow.xaml.cs`) och CLI-brygga (`SlimeCli`).
- **Agentloop & verktyg:** Strömmande multi-turn-loop (`ProcessAiRequest` i `MainWindow.xaml.cs`, upp till 8 rundor) med 35 inbyggda verktyg i `SlimeToolManager.Native.cs` (minnesgraf, Obsidian, påminnelser, Waiting-On, Google Calendar, GitHub, Slack, webbsökning, kodläsning/-redigering och Git).
- **Proaktiva watchers:** `ActivityWatcher`, `CalendarWatcher`, `CodeWatcherService`, `GitHubWatcher`, `GlobalWordWatcher` och `SlackWatcher`.
- **Kontext & multimodalitet:** Kompakta kontextbyggare (`ContextManager.cs`), projektregler (`SLIME.md`/`AGENTS.md`), bildbilagor (`AiImageAttachment`) och filskydd (`SensitiveFilePatterns`, `NoWriteDirNames`).

---

## Fas 1 – Quick Wins (snabbast nytta på befintlig grund) ✅

### 1.1 Agentstyrda Crons & Morgonbriefing ✅
- **Mål:** Gå från enbart hårdkodade C#-watchers till schemalagda uppdrag som användaren kan definiera i vanlig text.
- **Implementerat:**
  - `SlimeScheduledTask` med persistens i `SlimeBrain/memory/scheduled_tasks.json` och stöd för naturliga scheman på svenska/engelska (`weekdays 08:30`, `daily 09:00`, `fridays 15:00`, `every 2h`, `varje vardag 08:30`) samt grundläggande 5-fälts cron (`30 8 * * 1-5`).
  - Nya verktyg: `schedule_task`, `list_scheduled_tasks`, `delete_scheduled_task`.
  - Bakgrundskörning i `MainWindow.CheckDueScheduledTasks()` som automatiskt kör uppdraget via agentloopen när Slime är ledig.

### 1.2 "Kolla min skärm"-verktyg (Skärmkontext på begäran) ✅
- **Mål:** Låta Slime (på begäran) ta en skärmdump av aktivt fönster eller skärm och analysera det visuellt via befintligt `AiImageAttachment`-stöd.
- **Implementerat:**
  - `ActivityWatcher.CaptureScreenPng(bool fullScreen = false)` för både aktivt fönster och helskärm.
  - Nytt verktyg: `capture_screen` (`active_window` / `full_screen`) som automatiskt skickar in skärmdumpen i nästa tur i agentloopen för både Gemini och Claude.

---

## Fas 2 – Säkerhet & Kraft (Human-in-the-Loop) ✅

### 2.1 Godkännandeflöde för känsliga åtgärder ✅
- **Mål:** Införa en enhetlig **Godkänn / Avbryt**-bekräftelse innan verktyg med sidoeffekter körs.
- **Implementerat:**
  - Trådsäker `SlimeToolManager.ConfirmRun` via `Dispatcher` + `ConfirmSensitiveAction` i `MainWindow.xaml.cs` och inställningen `RequireApprovalForSensitiveActions` (default `true`) i `SlimeSettings`.
  - Alla kalenderändringar (skapa/flytta/ta bort), lokala `git_commit`, externa Slack-meddelanden, GitHub PR-kommentarer och terminalkommandon kräver nu tydlig bekräftelse innan exekvering.

### 2.2 Tvåvägs-integrationer & kontrollerad Shell-exekvering ✅
- **Mål:** När godkännandeflödet finns på plats kan Slime gå från främst läsande till handlande assistent.
- **Implementerat:**
  - **Slack tvåvägs (`send_slack_message`):** `SlackService.PostMessageAsync` via `chat.postMessage` (kanal/DM + trådsvar), alltid skyddad av Human-in-the-Loop-bekräftelse.
  - **GitHub tvåvägs (`comment_github_pr`):** `GitHubService.CommentOnPullRequestAsync` för kommentarer på PRs, alltid skyddad av bekräftelse.
  - **Kontrollerad terminal (`run_command`):** Kör PowerShell-kommandon med 30s timeout, utdatabegränsning, hårda spärrar mot `git push` och destruktiva mönster (`IsForbiddenShellCommand`), samt obligatorisk bekräftelsedialog.

---

## Fas 3 – Utbyggbarhet & Smartare Minne ✅

### 3.1 MCP-klientstöd (Model Context Protocol) ✅
- **Mål:** Kunna koppla in externa verktyg (Notion, Linear, Jira, databaser, webbläsarautomation m.m.) utan att hårdkoda varje integration i C#.
- **Implementerat:**
  - `McpServerConfig` och `McpServers`-lista i `SlimeSettings` (`ContextManager.cs`).
  - Lättviktig stdio JSON-RPC 2.0-klient (`McpClientService.cs`) med `initialize`, `tools/list` och `tools/call` som automatiskt exponerar externa MCP-verktyg som `mcp__<server>__<tool>` i både Gemini och Claude, och städar upp processer vid avslut.

### 3.2 Markdown-baserade Skills (On-Demand) ✅
- **Mål:** Minska promptstorlek och öka precisionen genom att bara ladda specialinstruktioner när uppgiften kräver det.
- **Implementerat:**
  - `SlimeBrain/skills/` med YAML-frontmatterstöd (`ListSkills`, `LoadSkill`, `SaveSkill`, `BuildSkillsCatalogSummary` i `SlimeBrainManager.cs`).
  - Endast en lättviktig katalog skickas i systemprompten; fulla instruktioner laddas först vid behov via verktygen `list_skills`, `load_skill` och `save_skill`.

### 3.3 Automatisk tråd-komprimering & smartare minnessökning ✅
- **Mål:** Förhindra att Slime tappar kontext efter `MaxHistoryMessagesPerThread = 24` och förbättra sökning i minnesgrafen.
- **Implementerat:**
  - **Förbättrad auto-compaction:** `AppendToThreadSummary` i `SlimeBrainManager.cs` kapar nu hela äldre punktrader (upp till 1 800 tecken) i stället för att klippa mitt i meningar, plus `SetThreadSummary` för framtida AI-komprimering.
  - **Semantisk/fuzzy minnessökning:** `SlimeMemory.SearchNodes` rankar nu med IDF-viktade tokens, lätt ordstamsmatchning (svenska/engelska böjningar) och tecken-trigram-likhet (Dice) tillsammans med 1-hopp grafgrannar.

---

## Fas 4 – Närvaro Överallt ✅

### 4.1 Mobilkanal (Discord-brygga) ✅
- **Mål:** Kunna chatta med sin lokala Slime från Discord (mobil eller desktop) när man är borta från datorn.
- **Implementerat:**
  - `DiscordBridgeService.cs`: Beroendefri Discord Gateway v10 (`ClientWebSocket` + REST) med heartbeat, automatisk återanslutning, delning av långa svar (>1 900 tecken) och strikt allowlist på eget användar-ID (`DiscordAllowedUserId`).
  - Stöder både DM och `@mention` i servrar, kopplat direkt till `MainWindow.ProcessAiRequest`.
  - Inställningar i `SlimeSettings`: `DiscordBridgeEnabled`, `DiscordBotToken` (eller `DISCORD_BOT_TOKEN` env var), `DiscordAllowedUserId`.

### 4.2 Röststöd (Push-to-Talk & TTS) ✅
- **Mål:** Utnyttja Slimes unika styrka som levande skrivbordskompis.
- **Implementerat:**
  - `VoiceService.cs`: Beroendefri mikrofoninspelning via Win32 `winmm.dll` (WAV) + inbyggd Windows SAPI Text-to-Speech (`SAPI.SpVoice`, styrs via `VoiceTtsEnabled` i `SlimeSettings`).
  - Ny **🎙️ Push-to-Talk**-knapp i `ChatWindow.xaml` som spelar in och skickar röstmeddelandet direkt till Slime.

---

## Fas 5 – Sista milen (UX, Slash-kommandon & Startpaket) ✅

### 5.1 Slash-kommandon & inställningsmeny ✅
- **Mål:** Kunna konfigurera och styra alla nya funktioner direkt från chatten eller högerklicksmenyn utan att redigera `slime_settings.json` manuellt.
- **Implementerat:**
  - Slash-kommandon i `ChatWindow`: `/discord`, `/tts`, `/cron`, `/skills`, `/mcp`, `/approval` + uppdaterad `/help`.
  - Högerklicksmeny i `MainWindow.xaml`: *Discord Bridge* (Enable/Disable, Set Token, Set Allowed User ID), *Voice TTS* och *Require Approval for Sensitive Actions*.

### 5.2 Startpaket för Skills ✅
- **Mål:** Ge användaren 2 färdiga exempel-skills (`morning-briefing.md`, `pr-review.md`) i `SlimeBrain/skills/` när mappen initieras tom.
- **Implementerat:** `SeedDefaultSkillsIfEmpty()` i `SlimeBrainManager.cs`.

### 5.3 Global Push-to-Talk-snabbknapp (`Ctrl+Alt+V`) ✅
- **Mål:** Kunna starta/stoppa röstinspelning till Slime från vilket fönster som helst på datorn.
- **Implementerat:** `GlobalWordWatcher.OnPushToTalkHotkey` (`Ctrl+Alt+V` med debounce) kopplat till `MainWindow.ToggleGlobalPushToTalk()`.

---

## Fas 6 – Delbarhet & Flexibilitet (Setup Wizard & BYO LLM) ✅

### 6.1 Generell `OpenAiCompatibleProvider` ✅
- **Mål:** Med en enda provider låsa upp OpenAI, OpenRouter, DeepSeek, Groq och lokal Ollama/LM Studio (BYO Endpoint + Modell + API-nyckel).
- **Implementerat:** `OpenAiCompatibleProvider.cs` med SSE-streaming, native tool calling, bildbilagor och tillåten tom API-nyckel mot `localhost`/`127.0.0.1`.

### 6.2 Samlat `SettingsWindow` / Setup Wizard ✅
- **Mål:** Ett snyggt mörkt inställningsfönster i samma stil som `ChatWindow` med flikar för **AI Brain**, **Integrations (Obsidian, Repos, GitHub, Slack, Discord)**, **Voice & Safety** och **MCP & Skills**, samt `/settings`-kommando och enkel onboarding för nya användare.
- **Implementerat:** `SettingsWindow.xaml` + `SettingsWindow.xaml.cs` med 1-klickspresets (OpenAI, OpenRouter, DeepSeek, Ollama), öppnas via *Settings -> Setup Wizard & All Settings...* eller `/settings` (`/setup`).

---

## Fas 7 – Naturlig AI-röst & Standard-MCP (Framtida)

### 7.1 Slime pratar tillbaka med egen karaktärsröst
- **Mål:** Uppgradera från grundläggande Windows SAPI-TTS till en naturlig, uttrycksfull AI-röst som passar Slimes personlighet och synkar med hennes prat-animationer.
- **Tänkbara motorer:** Gemini TTS / ElevenLabs / OpenAI TTS eller snabb lokal neural TTS (t.ex. Kokoro / Piper) med röstval och hastighet/tonhöjd i `SettingsWindow`.

### 7.2 Standard-MCP-servrar "out of the box" (To-Do)
- **Mål:** Skapa/paketera ett standardpaket med MCP-servrar som följer med Slime från start (eller kan slås på med 1 klick i `SettingsWindow`), t.ex. `context7` (dokumentation), `playwright` (webbläsarautomation) och/eller en egen lättviktig Slime-MCP-server.
- **Detalj att inkludera:** Automatisk upplösning av `npx` → `npx.cmd` på Windows i `McpClientService.cs` samt 1-klicks-presets i `SettingsWindow`.

### 7.3 Default-meddelande för påminnelser (To-Do)
- **Mål:** Om användaren bara anger en tid (t.ex. *"set a reminder at 15:28"* eller `/remind 15:28`) utan meddelande ska påminnelsen ändå sättas direkt med ett default-meddelande (t.ex. `"Reminder"` / `"Timer"`), i stället för att kräva ett extra svar.
- **Berörda delar:** `SlimeBrainManager.AddReminder`, `SlimeToolManager.cs` (`[REMIND_ME]`), `SlimeToolManager.Native.cs` (`set_reminder` med valfri `message`-parameter).

### 7.4 Lokal fil- & mappsökning på datorn (To-Do)
- **Mål:** Ge Slime ett generellt, säkert sökverktyg (`find_on_pc` / `search_computer`) som kan leta efter både **mappar och filer** utanför bundna repos (t.ex. i `ReposRootPath`, `Documents`, `Desktop`, `Downloads` eller valfri angiven rotmapp).
- **Säkerhet & prestanda:** Hoppa över känsliga system-/hemlighetsmappar (`.ssh`, `.aws`, `.gnupg`, `Windows`, `AppData\Local\Temp`), maxdjup + max antal träffar, och valfri 1-klicksöppning i Utforskaren.

---

## Parkerade idéer (Backlog)

### Lokal LLM-integration (t.ex. Qwen 3.5 4B via Ollama)
- **Status:** Parkerad tills vidare.
- **Sammanfattning av hårdvaru- och systemanalys (2026-11-30):**
  - **Testad dator:** ASUS Vivobook (`M1502YA_D1502YA`), AMD Ryzen 7 5825U (8C/16T), 15,4 GB RAM, integrerad AMD Radeon Graphics (ingen separat dGPU), ~70 GB ledig disk.
  - **Prestandabedömning:** `Qwen 3.5 4B` i `Q4_K_M` tar ~4–5,5 GB RAM inklusive KV-cache (8k–16k kontext) och ger ca 8–15 tokens/s på CPU, men prefill tar 3–10+ s vid stora prompter.
  - **Systembegränsningar:** Att skicka alla 35 verktyg + stora filutdrag (`MaxReadChars = 20000`) + bildbilagor passar dåligt för en 4B-modell.
  - **Rekommenderad väg om idén tas upp igen:** Hybridlösning med ny `LocalLlmProvider : IAiProvider` (mot Ollama `localhost:11434/v1/chat/completions`), tom API-nyckel tillåten i `AiService.cs`, bantad verktygslista för enkel chatt/minne/anteckningar, samt automatisk routing till Gemini/Claude för kodredigering och bilder.
