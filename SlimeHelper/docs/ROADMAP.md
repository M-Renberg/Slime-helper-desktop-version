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

## Fas 3 – Utbyggbarhet & Smartare Minne

### 3.1 MCP-klientstöd (Model Context Protocol)
- **Mål:** Kunna koppla in externa verktyg (Notion, Linear, Jira, databaser, webbläsarautomation m.m.) utan att hårdkoda varje integration i C#.
- **Funktioner:**
  - Konfiguration för MCP-servrar i `SlimeSettings`.
  - Dynamisk inläsning av externa verktygsdefinitioner in i `IAiProvider`.

### 3.2 Markdown-baserade Skills (On-Demand)
- **Mål:** Minska promptstorlek och öka precisionen genom att bara ladda specialinstruktioner när uppgiften kräver det.
- **Funktioner:**
  - En `skills/`-mapp i `SlimeBrain` där varje skill har en kort beskrivning och detaljerade instruktioner som läses in först vid behov.

### 3.3 Automatisk tråd-komprimering & semantiskt minne (RAG)
- **Mål:** Förhindra att Slime tappar kontext efter `MaxHistoryMessagesPerThread = 24` och förbättra sökning i Obsidian/minnesgrafen.
- **Funktioner:**
  - **Auto-compaction:** Sammanfatta äldre meddelanden till `_threadSummaries` automatiskt innan de klipps bort.
  - **Semantisk sökning:** Lättviktigt lokalt vektorindex (t.ex. SQLite + embeddings) för `search_notes` och `recall_memory`.

---

## Fas 4 – Närvaro Överallt

### 4.1 Mobilkanal (Telegram- eller Discord-brygga)
- **Mål:** Kunna chatta med sin lokala Slime från mobilen när man är borta från datorn.
- **Funktioner:**
  - Lättviktig bot-adapter kopplad till samma `ProcessAiRequest`-motor och säkerhetsregler (allowlist på eget användar-ID).

### 4.2 Röststöd (Push-to-Talk & TTS)
- **Mål:** Utnyttja Slimes unika styrka som levande skrivbordskompis.
- **Funktioner:**
  - Global Push-to-Talk-snabbknapp för tal-till-text.
  - Valfri text-till-tal (TTS) synkad med Slimes prat-animationer.

---

## Parkerade idéer (Backlog)

### Lokal LLM-integration (t.ex. Qwen 3.5 4B via Ollama)
- **Status:** Parkerad tills vidare.
- **Sammanfattning av hårdvaru- och systemanalys (2026-11-30):**
  - **Testad dator:** ASUS Vivobook (`M1502YA_D1502YA`), AMD Ryzen 7 5825U (8C/16T), 15,4 GB RAM, integrerad AMD Radeon Graphics (ingen separat dGPU), ~70 GB ledig disk.
  - **Prestandabedömning:** `Qwen 3.5 4B` i `Q4_K_M` tar ~4–5,5 GB RAM inklusive KV-cache (8k–16k kontext) och ger ca 8–15 tokens/s på CPU, men prefill tar 3–10+ s vid stora prompter.
  - **Systembegränsningar:** Att skicka alla 35 verktyg + stora filutdrag (`MaxReadChars = 20000`) + bildbilagor passar dåligt för en 4B-modell.
  - **Rekommenderad väg om idén tas upp igen:** Hybridlösning med ny `LocalLlmProvider : IAiProvider` (mot Ollama `localhost:11434/v1/chat/completions`), tom API-nyckel tillåten i `AiService.cs`, bantad verktygslista för enkel chatt/minne/anteckningar, samt automatisk routing till Gemini/Claude för kodredigering och bilder.
