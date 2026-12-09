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

## Fas 7 – Naturlig AI-röst & Standard-MCP ✅

### 7.1 Slime pratar tillbaka med egen karaktärsröst ✅ *(Implementerad via #1 i Fas 9)*
- **Mål:** Uppgradera från grundläggande Windows SAPI-TTS till en naturlig, uttrycksfull AI-röst som passar Slimes personlighet och synkar med hennes prat-animationer.
- **Implementerat:** 100 % gratis 3-stegskedja i `TtsService.cs`, `AudioEngine.cs`, `VoiceService.cs` och `Scripts/kitten_tts_worker.py`: **Kitten TTS 2 Tiny** (`KittenML/kitten-tts-2-nano`, `Serena`, ~17 MB ONNX på CPU med 30 ms RMS-läppsynk) → **Microsoft Edge Neural TTS** (`en-US-AvaMultilingualNeural` / `sv-SE-SofieNeural` med `WordBoundary`-läppsynk) → **Windows SAPI** offline-fallback.

### 7.2 Standard-MCP-servrar "out of the box" ✅
- **Mål:** Skapa/paketera ett standardpaket med MCP-servrar som följer med Slime från start (eller kan slås på med 1 klick i `SettingsWindow`), t.ex. `context7` (dokumentation) och `playwright` (webbläsarautomation).
- **Implementerat:** Automatisk upplösning av `npx`/`npm`/`pnpm`/`yarn` → `*.cmd` på Windows i `McpClientService.cs` samt 1-klicks-presets (*Context7* & *Playwright*) i `SettingsWindow`.

### 7.3 Default-meddelande för påminnelser ✅
- **Mål:** Om användaren bara anger en tid (t.ex. *"set a reminder at 15:28"* eller `/remind 15:28`) utan meddelande ska påminnelsen ändå sättas direkt med ett default-meddelande (`"Reminder"`).
- **Implementerat:** `SlimeBrainManager.AddReminder`, `[REMIND_ME]` i `SlimeToolManager.cs` och valfri `message`-parameter på `set_reminder` i `SlimeToolManager.Native.cs`.

### 7.4 Lokal fil- & mappsökning på datorn ✅
- **Mål:** Ge Slime ett generellt, säkert sökverktyg (`find_on_pc`) som kan leta efter både **mappar och filer** utanför bundna repos.
- **Implementerat:** `find_on_pc` i `SlimeToolManager.Native.cs` + `SlimeToolManager.ExecuteFindOnPc` (söker i Repos, Obsidian, Documents, Desktop, Downloads eller angiven rot, hoppar över system-/hemlighetsmappar och känsliga filer, med djup-, antal- och tidsgräns).

---

## Prioriteringslista (20 punkter – Konkurrentanalys & Teknisk Plan)

Sorterad efter **högst nytta per nedlagd timme** och tekniska beroenden, baserad på jämförelse mot *OpenClaw, Raycast AI, Screenpipe, Highlight AI, Claude Desktop, Project AIRI, VPet* och *Desktop Mate*.

| Prio | # | Funktion | Kategori | Effekt / Insats | Beroenden | Fas |
| :--- | :-: | :--- | :--- | :---: | :--- | :---: |
| **P0** | **#18** | ✅ Krypterad nyckelhantering (Windows DPAPI) + ta bort `%TEMP%`-kopia | Säkerhet | Hög / Låg | Inga | Fas 8 |
| **P0** | **#14** | ✅ MCP 2.0: `Env`-variabler, Streamable HTTP/SSE, `resources` & `prompts` | Ekosystem | Hög / Låg–Medel | #18 (för tokens) | Fas 8 |
| **P0** | **#20** | ✅ Modularisera agentloopen (`SlimeAgentRunner`) + `SlimeHelper.Tests` | Arkitektur | Hög / Medel | Inga | Fas 8 |
| **P1** | **#15** | ✅ Parallella read-only-verktyg (`Task.WhenAll`) & bakgrundsagenter | Agentkraft | Hög / Medel | #20 | Fas 8 |
| **P1** | **#1** | ✅ Naturlig neural TTS (Kitten TTS 2 Tiny `Serena` + Edge Neural `Ava` + SAPI) + realtids-läppsynk | Röst | Hög / Medel | Inga | Fas 9 |
| **P1** | **#2** | ✅ Provider-oberoende STT (Gemini / Groq / `whisper-cli`) + Adaptiv C# VAD | Röst | Hög / Medel | Inga | Fas 9 |
| **P1** | **#12** | ✅ Automatisk LLM-komprimering av trådar & bakgrundsextraktion till minne | Minne | Hög / Låg–Medel | #13 (gärna) | Fas 9 |
| **P1** | **#13** | ✅ Hybrid modell-routing (Fast/Smart/Lokal) + token- & kostnadsspårning | AI & Kostnad | Hög / Medel | #20 | Fas 9 |
| **P1** | **#10** | ✅ Hybrid RAG i `SlimeMemory` & Obsidian (SQLite `winsqlite3.dll` `FTS5` + binära SIMD-vektorer + RRF) | Minne | Hög / Medel–Hög | Inga | Fas 9 |
| **P2** | **#8** | ✅ Visuella verktygskort & färgkodad kod-diff (`LineDiffEngine` + `ApprovalDiffDialog`) i chatten | UX & Tillit | Medel–Hög / Medel | #20 | Fas 10 |
| **P2** | **#9** | ✅ Fjärrgodkännande (Human-in-the-Loop) via Discord-knappar | Mobil / Agent | Medel–Hög / Låg–Medel | Inga | Fas 10 |
| **P2** | **#17** | ✅ Händelsedrivna regler ("If This Then Slime") mellan Watchers & Skills | Proaktivitet | Hög / Medel | #15, #20 | Fas 10 |
| **P2** | **#11** | ✅ Opt-in lokal aktivitetstidslinje + `Windows.Media.Ocr` i delad SQLite (`slime.db` via `winsqlite3.dll` + `FTS5`) | Kontext | Hög / Medel–Hög | #10 (delar SQLite) | Fas 10 |
| **P2** | **#16** | ✅ E-postintegration (Gmail REST API v1: `search_emails`, `read_email`, `create_email_draft`) *(Telegram flyttad till Backlog)* | Integrationer | Medel–Hög / Medel | #18 | Fas 10 |
| **P3** | **#3** | Portabelt `.slimeskin`-paketformat (ZIP + `manifest.json` + drag-and-drop) | Avatar | Medel / Medel | Inga | Fas 11 |
| **P3** | **#5** | "Dev-Tamagotchi"-progression & upplåsbara accessoarer ovanpå Paper-Doll | Retention | Medel / Låg–Medel | #3 (gärna) | Fas 11 |
| **P3** | **#19** | 1-klicks-installer & auto-updater via Velopack + GitHub Releases | Distribution | Medel–Hög / Medel | #18, #20 | Fas 11 |
| **P3** | **#4** | Valfritt Live2D / VRM-stöd via transparent click-through WebView2 | Avatar | Medel / Hög | #3 | Fas 11 |
| **P3** | **#6** | Global Quick Command Bar (`Alt+Space`) i Raycast/Spotlight-stil | UX & Fart | Hög / Medel | Inga | Fas 11 |
| **P3** | **#7** | "Context-on-Cursor": läs markerad text & aktivt fönster automatiskt | UX & Fart | Hög / Låg | #6 | Fas 11 |

---

## Fas 8 – Säkerhet, MCP 2.0, Arkitektur & Quick Bar (P0 + P1)

### #18 Krypterad nyckelhantering (Windows DPAPI) & borttagning av `%TEMP%`-kopia `[P0]` ✅
- **Nuläge / Problem:** `ContextManager.cs` sparar alla API-nycklar och tokens i klartext i `%LOCALAPPDATA%\SlimeHelper\slime_settings.json` **och** skriver en extra kopia till `%TEMP%\slime_settings.json` vid varje `Save()`.
- **Rekommenderad teknisk lösning (.NET 10 / WPF):**
  - Lägg till NuGet `System.Security.Cryptography.ProtectedData` (officiellt .NET-paket, ingen extern nyckelhantering behövs).
  - Skapa `SecureSettingsCrypto.cs` som krypterar känsliga fält (`GeminiKey`, `ClaudeKey`, `OpenAiCompatibleApiKey`, `GitHubToken`, `SlackToken`, `DiscordBotToken`, framtida MCP-`Env`-hemligheter) med `ProtectedData.Protect(bytes, entropy, DataProtectionScope.CurrentUser)` och lagrar med prefixet `dpapi:<base64>`.
  - Vid `Load()`: stöd sömlös migrering – om ett värde saknar `dpapi:`-prefix läses det som klartext och krypteras automatiskt vid nästa `Save()`.
  - Sluta skriva till `%TEMP%\slime_settings.json` i `Save()` (behåll endast engångs-migrering vid `Load()` och radera sedan temp-filen).
- **Varför detta är bäst:** Noll användarfriktion (nyckeln är bunden till Windows-inloggningen och överlever app-uppdateringar), eliminerar omedelbart klartextläckage på disk/temp.

### #14 MCP 2.0: `Env`-variabler, Streamable HTTP/SSE, `resources` & `prompts` `[P0]` ✅
- **Nuläge / Problem:** `McpClientService.cs` stöder bara lokal `stdio` och enbart `tools/list` + `tools/call`. `McpServerConfig` saknar `Env` för API-nycklar och stöd för fjärr-MCP.
- **Rekommenderad teknisk lösning (.NET 10 / WPF):**
  - Utöka `McpServerConfig` i `ContextManager.cs` med `Transport` (`"stdio"` | `"http"`), `Url`, `Headers` (`Dictionary<string, string>`) och `Env` (`Dictionary<string, string>`, DPAPI-krypterad via #18).
  - För `stdio`: injicera `Config.Env` i `ProcessStartInfo.Environment` före `Process.Start`.
  - För fjärr-MCP: implementera **MCP Streamable HTTP** (2025-specen, som ersätter legacy SSE) direkt i `McpClientService.cs` med `HttpClient`: en enda endpoint som tar emot `POST` JSON-RPC 2.0 med `Accept: application/json, text/event-stream`, hanterar `Mcp-Session-Id`-headern och parsar både vanlig JSON och SSE-svar. *(Behåller Slimes lätta, beroendefria klient; vid behov kan senare migrering till officiella `ModelContextProtocol`-SDK:t övervägas.)*
  - Lägg till stöd för `resources/list` + `resources/read` (exponera som ett inbyggt `mcp_read_resource`-verktyg) samt `prompts/list` + `prompts/get` (koppla till `/mcp prompt` i chatten).
- **Varför detta är bäst:** Låser upp hela det moderna MCP-ekosystemet (Linear, Notion, Figma, Jira, GitHub Remote MCP m.fl.) utan att bygga tunga specialintegrationer i C#.

### #20 Modularisering av monoliter (`SlimeAgentRunner`) & automatiserad testsvit `[P0]` ✅
- **Nuläge / Problem:** `MainWindow.xaml.cs` äger både UI, Paper-Doll-rendering, watchers och agentloop; `ChatWindow.xaml.cs` är ~2 000 rader; inga automatiska enhetstester finns.
- **Rekommenderad teknisk lösning (.NET 10 / WPF):**
  - Extrahera ren C#-affärslogik ur `MainWindow.xaml.cs` till en UI-fri klass **`SlimeAgentRunner`** (agentloop, verktygsdispatch, events för streaming/status/approval) och **`SlimeServiceHost`** (livscykel för watchers, crons, MCP, Discord).
  - Skapa separat testprojekt `SlimeHelper.Tests` (`xUnit`, `net10.0-windows`) i `SlimeHelper.slnx`.
  - Börja med hög-värde-tester: `IsForbiddenShellCommand` (säkerhetsspärrar), `SlimeMemory.SearchNodes`, cron-parsern (`SlimeScheduledTask`), `SecureSettingsCrypto` och `SlimeAgentRunner` med mockad `IAiProvider`.
- **Varför detta är bäst:** Gör parallella verktyg (#15), modell-routing (#13) och UI-ombyggnader (#6, #8) säkra att bygga utan regressioner.

### #6 Global Quick Command Bar (`Alt+Space`) i Raycast/Spotlight-stil `[P1]`
- **Nuläge / Problem:** Att öppna fullstora `ChatWindow` bryter fokus under kodning.
- **Rekommenderad teknisk lösning (.NET 10 / WPF):**
  - Skapa ett lättviktigt, kantlöst WPF-fönster `QuickBarWindow.xaml` (`WindowStyle="None"`, `AllowsTransparency="True"`, `Topmost="True"`, `ShowInTaskbar="False"`, centrerat i övre tredjedelen av aktiv skärm).
  - Registrera global hotkey (`Alt+Space` eller konfigurerbar) via Win32 `RegisterHotKey` (eller utöka befintliga `GlobalWordWatcher` så inga krockar uppstår, alt. `NHotkey.Wpf`).
  - Stöd snabbkommandon direkt i fältet (`/ask`, `/note`, `/remind`, `/screen`, `/skill`) + direkt strömmande minisvar i samma popup med knapp *"Fortsätt i chatten"* som flyttar tråden till `ChatWindow`. Stäng med `Esc` eller blur.
- **Varför detta är bäst:** <50 ms uppstart i ren WPF (redan i minnet, bara `Show()`/`Hide()`), förvandlar Slime till ett vardagsverktyg man når utan att släppa tangentbordet.

### #7 "Context-on-Cursor" – reagera på markerad text & aktivt fönster `[P1]`
- **Nuläge / Problem:** Manuell kopiera–växla–klistra in krävs för att ge Slime kontext om ett felmeddelande eller kodstycke.
- **Rekommenderad teknisk lösning (.NET 10 / WPF):**
  - Kombinera två metoder i en ny `DesktopContextCapture.cs`:
    1. **Primärt (icke-invasivt):** Windows UI Automation (`System.Windows.Automation` / `FlaUI.UIA3`) för att läsa `TextPattern.GetSelection()` från fokuserat element + `ActivityWatcher.LastExternalWindowTitle`/`ProcessName`.
    2. **Fallback (universellt för Electron/VS Code/webbläsare):** Spara nuvarande urklipp, skicka `Ctrl+C` via Win32 `SendInput` (inte `SendKeys`), vänta ~50 ms, läs markerad text och återställ föregående urklipp asynkront.
  - Visa en kompakt kontext-chip i `QuickBarWindow` (t.ex. `📎 14 rader från WindowsTerminal.exe`) som automatiskt skickas med frågan.
- **Varför detta är bäst:** Fungerar i praktiskt taget alla Windows-program utan att skriva över användarens urklipp permanent.

### #15 Parallella verktygsanrop & bakgrundsagenter `[P1]` ✅
- **Nuläge / Problem:** Agentloopen kör verktyg sekventiellt och blockerar aktiv chatt under långa jobb (t.ex. morgonbriefing eller PR-review).
- **Rekommenderad teknisk lösning (.NET 10 / WPF):**
  - Klassificera varje verktyg i `SlimeToolManager` med `bool IsReadOnly` (t.ex. `read_file`, `search_memory`, `get_calendar`, `list_github_prs`, `search_web` = `true`; skriv-/shell-/send-verktyg = `false`).
  - När LLM:en returnerar flera verktygsanrop i samma tur: kör alla `IsReadOnly`-anrop parallellt med `Task.WhenAll` (begränsat via `SemaphoreSlim(4)`), och kör skrivande verktyg sekventiellt efteråt med Human-in-the-Loop.
  - Lägg till en bakgrundskö (`BackgroundAgentQueue`) i `SlimeAgentRunner` med egen `CancellationTokenSource` och egen tråd-kontext så crons och tunga `/bg`-uppdrag körs utan att låsa `ChatWindow`, och levererar en toast/Slime-bubbla när de är klara.
- **Varför detta är bäst:** 3–4× snabbare morgonbriefingar/kodundersökningar och noll UI-låsning.

---

## Fas 9 – Naturlig Röst, Smartare Minne & Hybrid-Routing (P1)

### #1 Naturlig neural TTS (Kitten TTS 2 Tiny `Serena` + Edge Neural `Ava` + SAPI fallback) `[P1]` ✅
- **Nuläge / Problem:** `VoiceService.cs` använde tidigare Windows SAPI (`SAPI.SpVoice`), robotaktigt och utan verklig synk mot munrörelser (`_talkingUntil` var hårdkodad till max 2,2 s).
- **Implementerad teknisk lösning (.NET 10 / WPF – 100 % gratis, 0 nya NuGet-paket):**
  - 3-stegs TTS-kedja med menings-chunking, prefetch och omedelbar *barge-in* (`StopSpeaking()`):
    1. **Huvudröst – Kitten TTS 2 Tiny (`KittenTtsProvider` + `Scripts/kitten_tts_worker.py`):** Varmhållen lokal ONNX-process (~17 MB `KittenML/kitten-tts-2-nano`, röst `Serena`, 3× realtid på CPU utan GPU/PyTorch) som spelas via Win32 `waveOut` (`AudioEngine.cs`) med live 30 ms RMS-amplitud kopplad direkt till Paper-Doll `PdMouthImage`/`PdMouthScale.ScaleY`.
    2. **Fallback 1 – Microsoft Edge Neural TTS (`EdgeTtsProvider` via inbyggd `ClientWebSocket` + `Sec-MS-GEC`):** 0 MB, 0 % lokal CPU, default `en-US-AvaMultilingualNeural` (samt `Auto`, `sv-SE-SofieNeural`, `en-US-AnaNeural` m.fl.) med **`WordBoundary`-synkad läppsynk** och Rate/Pitch.
    3. **Fallback 2 – Windows OneCore / SAPI:** Alltid tillgänglig offline-fallback om varken Kitten TTS eller nätverk finns tillgängligt.
  - Full konfiguration + **🔊 Test Voice**- och **⏹️ Stop**-knappar direkt i `SettingsWindow` → *🛡️ Voice & Safety*.
- **Varför detta är bäst:** Ger en varm, personlig lokal huvudröst (`Serena`, bara 17 MB) med äkta realtids-läppsynk, 0 kr kostnad och automatisk 0 %-CPU-fallback (`Ava` → SAPI).

### #2 Provider-oberoende STT (Gemini / Groq / valfri lokal `whisper-cli`) + Adaptiv C# VAD `[P1]` ✅
- **Nuläge / Problem:** Push-to-Talk via `winmm.dll` MCI skriver temp-filer, saknar tystnadsdetektering och fungerar bara när Gemini är vald chatt-provider.
- **Rekommenderad teknisk lösning (.NET 10 / WPF – 0 % lokal CPU som default, 100 % gratis):**
  - Byt inspelning i `VoiceService.cs` från MCI till Win32 **`winmm.dll` `waveInOpen`** (16 kHz, 16-bit mono PCM direkt i minnet, inga temp-filer på disk).
  - Lägg till en lättviktig **adaptiv energi + ZCR VAD i ren C#** (<0,05 ms/frame, 0 MB): trimmar tystnad i början/slutet, stöder valfritt **auto-stopp efter tystnad** (t.ex. 1,3 s) och triggar direkt *barge-in* som tystar pågående TTS när du trycker PTT.
  - Inför `ISpeechToTextProvider` med tre gratis alternativ:
    1. **Gemini Multimodal STT** (gratis tier via befintlig `GeminiKey` → transkriberar WAV till text så du kan prata med **Claude, Ollama, DeepSeek, OpenAI och Gemini**).
    2. **Groq Whisper (`whisper-large-v3-turbo`)** (gratis API-tier, ~200 ms, toppklass på svenska).
    3. **Valfri lokal `whisper-cli.exe`** (`whisper.cpp`) om du vill köra 100 % offline.
- **Varför detta är bäst:** Gör Push-to-Talk (`Ctrl+Alt+V`) universellt oavsett chatt-LLM utan att lasta laptopens CPU/RAM.

### #12 Automatisk LLM-komprimering av trådar & minnesextraktion `[P1]` ✅
- **Nuläge / Problem:** `AppendToThreadSummary` klipper bara äldre textrader; viktiga beslut i chatten måste sparas manuellt till minnet.
- **Rekommenderad teknisk lösning (.NET 10 / WPF):**
  - Koppla in den befintliga kroken `SetThreadSummary` i `SlimeBrainManager.cs`: när en tråd passerar `MaxHistoryMessagesPerThread`, kör ett tyst bakgrundsanrop med Fast-modellen (#13) som sammanfattar äldre meddelanden strukturerat (mål, beslut, öppna frågor, refererade filer).
  - Efter längre sessioner (eller vid AFK-övergång): kör en lättviktig **Memory Extractor**-prompt som föreslår 0–3 nya `MemoryNode`-poster (fakta, preferenser, arkitekturbeslut) med dubblettkontroll mot `SlimeMemory`.
- **Varför detta är bäst:** Håller promptarna kompakta och billiga samtidigt som Slime blir smartare och mer personlig för varje vecka.

### #13 Hybrid modell-routing (Fast / Smart / Lokal) + token- & kostnadsspårning `[P1]` ✅
- **Nuläge / Problem:** Samma (ofta dyra/långsamma) modell används för allt; ingen insyn i token- eller kostnadsförbrukning.
- **Rekommenderad teknisk lösning (.NET 10 / WPF):**
  - Inför **modellprofiler** i `SlimeSettings`:
    - `FastModel` (t.ex. Gemini Flash, GPT-4o-mini, Haiku eller lokal Ollama 4B–8B) – används för tråd-komprimering, minnesextraktion, enkel idle-chatt, enkla crons och routing.
    - `SmartModel` (t.ex. Claude Sonnet, Gemini Pro) – används för kodredigering, komplex felsökning, bildanalys och multi-step-planering.
  - Låt `SlimeAgentRunner` automatiskt välja profil baserat på uppgiftstyp (bildbilaga / kodverktyg / lång prompt → `SmartModel`; enkel fråga / sammanfattning → `FastModel`), med manuell override via `/fast` och `/smart`.
  - Logga `PromptTokens`, `CompletionTokens`, `Model` och beräknad kostnad per anrop i lokal SQLite/JSONL och visa diskret månads-/dagsräknare i `ChatWindow` + `/usage`.
- **Varför detta är bäst:** Minskar API-kostnaden kraftigt, gör bakgrundsjobb blixtsnabba och löser problemet från backloggen (att en lokal 4B-modell inte klarar 35 verktyg + stora filer – den kan nu hantera lätta uppgifter medan molnet tar de tunga).

### #10 Hybrid RAG i `SlimeMemory` & Obsidian (SQLite `FTS5` + `sqlite-vec` + ONNX) `[P1]` ✅
- **Nuläge / Problem:** `SlimeMemory.SearchNodes` är rent lexikal (IDF + ordstammar + trigram) och Obsidian-sökning är enkel fil-/textmatchning.
- **Rekommenderad teknisk lösning (.NET 10 / WPF):**
  - Introducera en enda lokal SQLite-databas (`SlimeBrain/slime_index.db`) via `Microsoft.Data.Sqlite` med:
    - **`FTS5`** (inbyggt i SQLite) för snabb BM25-nyckelordssökning.
    - **`sqlite-vec`** (`vec0` virtual table) för lokal vektorsökning i samma `.db`-fil (ingen extern vektordatabas/Docker behövs).
  - Generera embeddings lokalt i processen via `Microsoft.ML.OnnxRuntime` med en lättviktig flerspråkig modell (t.ex. `multilingual-e5-small` eller `bge-small`, ~120 MB) – alternativt Ollama `/api/embeddings` om användaren redan kör Ollama.
  - Indexera `SlimeMemory.Nodes` + Obsidian Markdown-filer (inkrementellt via `FileSystemWatcher` + filhash) och kombinera `FTS5` + `sqlite-vec` med **Reciprocal Rank Fusion (RRF)** + befintliga 1-hopp grafrelationer.
- **Varför detta är bäst:** 100 % lokal, zero-server, hittar semantiska samband på både svenska och engelska även när exakta ord inte matchar.

---

## Fas 10 – Proaktiv Tidslinje, Fjärrgodkännande & Automation (P2)

### #8 Visuella verktygskort & färgkodad kod-diff (`LineDiffEngine` + `ApprovalDiffDialog`) i chatten `[P2]` ✅
- **Nuläge / Problem:** Verktygsanrop och kodändringar presenteras som platt text utan visuell diff.
- **Rekommenderad teknisk lösning (.NET 10 / WPF):**
  - Lägg till NuGet **`DiffPlex`** (lättviktig ren C#-diffmotor) för att beräkna inline- och side-by-side-diffar före filskrivning (`edit_file`/`write_file`).
  - Utöka `ChatUiMessage` med strukturerade block (`ToolCallBlock`: namn, argument, status-ikon, kollapsbar utdata, samt `DiffBlock` med gröna/röda rader).
  - Uppgradera godkännandedialogen (`ConfirmSensitiveAction`) till en snygg mörk WPF-modal som visar färgkodad diff för kodändringar och markerat kommando för `run_command`.
- **Varför detta är bäst:** Dramatiskt högre förtroende och snabbare granskning när Slime föreslår kodändringar.

### #9 Fjärrgodkännande (Human-in-the-Loop) via Discord-knappar `[P2]` ✅
- **Nuläge / Problem:** Godkännandedialogen är enbart lokal i WPF, vilket blockerar känsliga verktyg när man chattar via mobilen i Discord.
- **Rekommenderad teknisk lösning (.NET 10 / WPF):**
  - Utöka befintliga beroendefria `DiscordBridgeService.cs` (Gateway v10 + REST):
    - Skicka godkännandefrågan som ett meddelande med **Discord Message Components** (Action Row med `Godkänn` [grön] och `Avbryt` [röd] med unikt `custom_id` = `approve:<requestId>`).
    - Lyssna på Gateway-eventet `INTERACTION_CREATE` (verifiera alltid att `user.id == DiscordAllowedUserId`!), svara via Interaction Callback REST-endpoint och lös en `TaskCompletionSource<bool>` med 120 s timeout (default = avbryt).
  - Koppla in i `SlimeToolManager.ConfirmRun` när förfrågan har ursprung `Discord`.
- **Varför detta är bäst:** Bevarar strikt säkerhet utan nya tunga Discord-bibliotek, och gör Slime till en riktig fjärrassistent i fickan.

### #17 Händelsedrivna regler ("If This Then Slime") `[P2]` ✅
- **Nuläge / Problem:** Watchers har hårdkodade reaktioner; Crons är bara tidsstyrda.
- **Rekommenderad teknisk lösning (.NET 10 / WPF):**
  - Inför en lättviktig intern event-buss (`SlimeEventBus`) där befintliga watchers (`GitHubWatcher`, `CodeWatcherService`, `SlackWatcher`, `CalendarWatcher`, `ActivityWatcher`) publicerar typade händelser (`ci_failed`, `pr_opened`, `meeting_soon`, `slack_mention`, `git_dirty_long`).
  - Lagra användardefinierade regler i `SlimeBrain/memory/rules.json` (eller YAML i `SlimeBrain/rules/`): `{ trigger, filter, cooldownMinutes, skillOrPrompt, autoRun }`.
  - Låt användaren skapa regler via chatten (`create_rule` / `/rules`) t.ex. *"När CI failar i SlimeHelper → kör `ci-triage`-skillen och summera felet"*.
- **Varför detta är bäst:** Kopplar ihop allt Slime redan byggt (Watchers + Skills + Agentloop) till äkta proaktiv automation utan ny hårdkodning.

### #11 Opt-in lokal aktivitetstidslinje + `Windows.Media.Ocr` i SQLite `[P2]` ✅
- **Nuläge / Problem:** `ActivityWatcher` har inget historiskt minne över vad du jobbade med tidigare under dagen/veckan.
- **Rekommenderad teknisk lösning (.NET 10 / WPF):**
  - Spara fönsterbyten (`timestamp`, `process_name`, `window_title`, `active_repo`, `duration_sec`) i en `activity_log`-tabell i samma SQLite-databas som #10.
  - **Valfri (opt-in) OCR:** Använd Windows helt inbyggda, lokala **`Windows.Media.Ocr.OcrEngine`** (via `TargetFramework` `net10.0-windows10.0.19041.0`) för att endast vid tydligt innehållsbyte (och max t.ex. var 60:e sekund) indexera skärmtext till `FTS5` – med hård **exkluderingslista** för inkognito-flikar, 1Password/Bitwarden, bank-appar och valfria egna filter.
  - Exponera verktyget `query_activity_timeline(from, to, query)` för standup-sammanfattningar, tidsloggning och *"var hittade jag den där artikeln igår?"*.
- **Varför detta är bäst:** Noll molnuppladdning, noll externa OCR-beroenden (Windows inbyggda OCR är extremt snabb och resurssnål) och stenhård integritetskontroll.

### #16 E-postintegration (Gmail API) `[P2]` ✅
- **Nuläge / Problem:** Ingen e-poståtkomst från Slime.
- **Implementerad teknisk lösning (.NET 10 / WPF – 0 nya NuGet-paket):**
  - Återanvänder befintlig `Google.Apis.Auth` och `credentials.json` med separat lokal token (`gmail_token.json`) och minimala scopes (`gmail.readonly` + `gmail.compose` — enbart utkast).
  - `GmailService.cs` mot Gmail REST API v1 + verktygen `search_emails` (read-only), `read_email` (read-only) och `create_email_draft` (alltid Human-in-the-Loop-bekräftelse), `/gmail`-kommandon samt reglage i `SettingsWindow`.
  - *(Telegram-bryggan flyttades till Backlog nedan för eventuell senare implementation.)*

---

## Fas 11 – Ekosystem, Avatar-plattform & Distribution (P3)

### #3 Portabelt `.slimeskin`-paketformat & Skin Manager `[P3]`
- **Nuläge / Problem:** Skins ligger som lösa mappar och är statiskt listade i `SlimeHelper.csproj`.
- **Rekommenderad teknisk lösning (.NET 10 / WPF):**
  - Definiera ett `.slimeskin`-format (vanlig `.zip` med `manifest.json` innehållande namn, författare, skala, ögonskala/centrum, ankarpunkter, egna ljud och valfri personlighetsprompt + `STATES/Layers/*.png`).
  - Ladda användarinstallerade skins från `%LOCALAPPDATA%\SlimeHelper\Skins\` utöver inbyggda `Images/`, med drag-and-drop-import direkt på Slime eller i `SettingsWindow`.
  - Rensa bort manuella `<None Update="Images\...">`-rader (och `*.PNG~`-filer) ur `SlimeHelper.csproj` till förmån för rena wildcards.
- **Varför detta är bäst:** Gör Slime utbyggbar för communityn och superenkel att anpassa utan utvecklingsmiljö.

### #5 "Dev-Tamagotchi"-progression & upplåsbara accessoarer `[P3]`
- **Nuläge / Problem:** `Mood` och `Energy` i `SlimeMemory.cs` har idag liten långsiktig effekt.
- **Rekommenderad teknisk lösning (.NET 10 / WPF):**
  - Lägg till ett lättviktigt `SlimeProgression`-objekt i `SlimeMemory.cs` (XP, Level, `DailyFocusStreak`, upplåsta accessoarer).
  - Ge XP för riktiga goda vanor (avslutade fokuspass, gröna byggen, avklarade todos, paus-påminnelser som följs).
  - Rendera utrustade accessoarer (t.ex. kaffekopp, hörlurar, solglasögon, guld-krona) som ett extra fristående PNG-lager i `PaperDollResolver.cs` ovanpå `PdHeadGroup` (så de automatiskt följer med i 2.5D-parallax och huvudlutning!).
- **Varför detta är bäst:** Utnyttjar den befintliga Paper-Doll-arkitekturen med minimal kod för stor personlighet och daglig motivation.

### #19 1-klicks-installer & auto-updater (Velopack + GitHub Releases) `[P3]`
- **Nuläge / Problem:** Kräver manuell byggning/kopiering; ingen automatisk uppdatering.
- **Rekommenderad teknisk lösning (.NET 10 / WPF):**
  - Integrera **Velopack** (`Velopack` NuGet + `vpk` CLI i GitHub Actions):
    - Anropa `VelopackApp.Build().Run()` först i `App.xaml.cs`.
    - Kör tyst bakgrundskoll mot GitHub Releases (`UpdateManager` med `GithubSource`) och visa en icke-störande knapp *"Ny version klar – starta om"* i menyn/chatten.
    - Velopack ger delta-uppdateringar (små nedladdningar), användarnivå-installation utan admin-UAC och full kompatibilitet med DPAPI-krypterade inställningar (#18).
  - Komplettera med ett GitHub Actions-workflow som vid `v*`-taggar kör `dotnet test`, `dotnet publish`, `vpk pack` och laddar upp till GitHub Releases (och valfritt genererar Winget-manifest).
- **Varför detta är bäst:** Velopack är idag branschstandard för moderna .NET/WPF-appar – snabbare, enklare och mindre strul än MSIX/ClickOnce.

### #4 Valfritt Live2D / VRM-stöd via transparent WebView2-renderer `[P3]`
- **Nuläge / Problem:** Paper-Doll-systemet är fantastiskt lättviktigt men stöder inte färdiga Live2D- eller 3D VRM-modeller.
- **Rekommenderad teknisk lösning (.NET 10 / WPF):**
  - Introducera ett `IAvatarRenderer`-gränssnitt där nuvarande `PaperDollRenderer` är default (0 MB extra RAM).
  - Skapa en valfri `WebView2AvatarRenderer` med `Microsoft.Web.WebView2.Wpf`:
    - Sätt `DefaultBackgroundColor = Color.Transparent` och hosta en lokal minimal HTML/JS-canvas (via `SetVirtualHostNameToFolderMapping`, ingen lokal HTTP-port behövs) med `three-vrm` (för `.vrm`-filer) och `@pixi/live2d-display` (för Cubism-modeller).
    - **Dynamisk click-through:** JS kör pixel-alpha / hit-test vid musrörelse och skickar `window.chrome.webview.postMessage({ clickThrough })` till C#, som dynamiskt växlar Win32 `WS_EX_TRANSPARENT` på WPF-fönstret så klick går rakt igenom transparenta ytor men fångas på avataren.
    - Synka känslotillstånd (`IDLE`, `THINKING`, `HURRAY` m.fl.) och RMS-läppsynk (#1) via `PostWebMessageAsJson`.
- **Varför detta är bäst:** Ger full VRM/Live2D-kompatibilitet (som *Desktop Mate* / *AIRI*) utan att tynga ner användare som föredrar den snabba inbyggda Paper-Dollen.

---

## Parkerade idéer (Backlog)

### Telegram-brygga (Long Polling + fjärrgodkännande)
- **Status:** Parkerad tills vidare (Discord-bryggan + fjärrgodkännande täcker mobilbehovet idag).
- **Plan vid behov:** Lättviktig, beroendefri `TelegramBridgeService.cs` med `HttpClient` mot Bot API `getUpdates` (Long Polling, ingen webhook behövs), strikt allowlist på `chat_id`, DPAPI-krypterad token samt inline-knappar (`callback_query`) för Human-in-the-Loop.

### Lokal LLM-integration (t.ex. Qwen 3.5 4B via Ollama)
- **Status:** Uppdaterad – se **#13 Hybrid modell-routing** i Fas 9.
- **Sammanfattning av hårdvaru- och systemanalys (2026-11-30):**
  - **Testad dator:** ASUS Vivobook (`M1502YA_D1502YA`), AMD Ryzen 7 5825U (8C/16T), 15,4 GB RAM, integrerad AMD Radeon Graphics (ingen separat dGPU), ~70 GB ledig disk.
  - **Prestandabedömning:** `Qwen 3.5 4B` i `Q4_K_M` tar ~4–5,5 GB RAM inklusive KV-cache (8k–16k kontext) och ger ca 8–15 tokens/s på CPU, men prefill tar 3–10+ s vid stora prompter.
  - **Systembegränsningar:** Att skicka alla 35 verktyg + stora filutdrag (`MaxReadChars = 20000`) + bildbilagor passar dåligt för en 4B-modell.
  - **Rekommenderad väg:** Använd befintliga `OpenAiCompatibleProvider` mot lokal Ollama som **`FastModel`** i #13 (med bantad verktygslista för enkel chatt, tråd-komprimering och minnesextraktion), medan tunga kod-/bildanrop automatiskt routas till Gemini/Claude (`SmartModel`).
