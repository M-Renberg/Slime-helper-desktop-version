# SlimeHelper – Utvecklingsroadmap (Aktiva & Kvarvarande Mål)

Den här filen fokuserar på **nästa steg** för SlimeHelper.  
Allt som redan är byggt och levererat (Fas 1–10, **14 av 20 punkter**) finns arkiverat i [COMPLETED_ROADMAP.md](COMPLETED_ROADMAP.md).

---

## Nuläge i korthet
- **Plattform & Data:** `.NET 10 / WPF`, delad lokal SQLite (`slime.db` via Windows `winsqlite3.dll` i WAL-läge med `FTS5`), Windows DPAPI-krypterade nycklar och **85 automatiska xUnit-tester**.
- **Agent & Integrationer:** Parallell agentloop (`SlimeAgentRunner`, `ParallelToolExecutor`, `BackgroundAgentQueue`), Hybrid modell-routing (`Fast`/`Smart`), Hybrid RAG (`FTS5` + binära SIMD-vektorer), MCP 2.0 (`stdio` + Streamable HTTP), Skills, Event-regler (`/rules`), Aktivitetstidslinje + opt-in lokal OCR (`/timeline`), Google Calendar, Gmail (sök/läs/utkast), GitHub, Slack och Discord-brygga med fjärrgodkännande-knappar.
- **Röst & UX:** 100 % gratis röststack (Kitten TTS 2 Tiny `Serena` → Edge Neural `Ava` → SAPI) med realtids-läppsynk, adaptiv VAD + universell STT, samt visuella verktygskort och färgkodad kod-diff.

---

## Kvarvarande Prioriteringslista (6 / 20 punkter – Fas 11 / P3)

| Prio | # | Funktion | Kategori | Effekt / Insats | Beroenden | Fas |
| :--- | :-: | :--- | :--- | :---: | :--- | :---: |
| **P3** | **#3** | Portabelt `.slimeskin`-paketformat (ZIP + `manifest.json` + drag-and-drop) | Avatar | Medel / Medel | Inga | Fas 11 |
| **P3** | **#5** | "Dev-Tamagotchi"-progression & upplåsbara accessoarer ovanpå Paper-Doll | Retention | Medel / Låg–Medel | #3 (gärna) | Fas 11 |
| **P3** | **#19** | 1-klicks-installer & auto-updater via Velopack + GitHub Releases | Distribution | Medel–Hög / Medel | #18, #20 ✅ | Fas 11 |
| **P3** | **#4** | Valfritt Live2D / VRM-stöd via transparent click-through WebView2 | Avatar | Medel / Hög | #3 | Fas 11 |
| **P3** | **#6** | Global Quick Command Bar (`Alt+Space`) i Raycast/Spotlight-stil | UX & Fart | Hög / Medel | Inga | Fas 11 |
| **P3** | **#7** | "Context-on-Cursor": läs markerad text & aktivt fönster automatiskt | UX & Fart | Hög / Låg | #6 | Fas 11 |
| **P2** | **#21** | ✅ WSL-integration (`\\wsl.localhost\` + `wsl.exe`) för filer, repos, Git & terminal i Linux | Utveckling / WSL | Hög / Medel | Inga | Fas 12 |
| **P2** | **#22** | Agent Control Tower: övervaka & godkänna Claude Code / Antigravity via officiella Hooks | Agent-orkestrering | Hög / Medel | Discord-brygga (valfri) | Fas 13 |

---

## Fas 11 – Ekosystem, Avatar-plattform, Distribution & Snabbkommandon (P3)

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
  - Rendera utrustade accessoarer (t.ex. kaffekopp, hörlurar, solglasögon, guld-krona) som ett extra fristående PNG-lager i `PaperDollResolver.cs` ovanpå `PdHeadGroup` (så de automatiskt följer med i 2.5D-parallax och huvudlutning).
- **Varför detta är bäst:** Utnyttjar den befintliga Paper-Doll-arkitekturen med minimal kod för stor personlighet och daglig motivation.

### #19 1-klicks-installer & auto-updater (Velopack + GitHub Releases) `[P3]`
- **Nuläge / Problem:** Kräver manuell byggning/kopiering; ingen automatisk uppdatering.
- **Rekommenderad teknisk lösning (.NET 10 / WPF):**
  - Integrera **Velopack** (`Velopack` NuGet + `vpk` CLI i GitHub Actions):
    - Anropa `VelopackApp.Build().Run()` först i `App.xaml.cs`.
    - Kör tyst bakgrundskoll mot GitHub Releases (`UpdateManager` med `GithubSource`) och visa en icke-störande knapp *"Ny version klar – starta om"* i menyn/chatten.
    - Velopack ger delta-uppdateringar, användarnivå-installation utan admin-UAC och full kompatibilitet med DPAPI-krypterade inställningar (#18).
  - Komplettera med ett GitHub Actions-workflow som vid `v*`-taggar kör `dotnet test`, `dotnet publish`, `vpk pack` och laddar upp till GitHub Releases.
- **Varför detta är bäst:** Velopack är branschstandard för moderna .NET/WPF-appar – snabbare, enklare och mindre strul än MSIX/ClickOnce.

### #4 Valfritt Live2D / VRM-stöd via transparent WebView2-renderer `[P3]`
- **Nuläge / Problem:** Paper-Doll-systemet är extremt lättviktigt men stöder inte färdiga Live2D- eller 3D VRM-modeller.
- **Rekommenderad teknisk lösning (.NET 10 / WPF):**
  - Introducera ett `IAvatarRenderer`-gränssnitt där nuvarande `PaperDollRenderer` är default (0 MB extra RAM).
  - Skapa en valfri `WebView2AvatarRenderer` med `Microsoft.Web.WebView2.Wpf`:
    - Sätt `DefaultBackgroundColor = Color.Transparent` och hosta en lokal minimal HTML/JS-canvas (via `SetVirtualHostNameToFolderMapping`) med `three-vrm` (`.vrm`) och `@pixi/live2d-display` (Cubism).
    - **Dynamisk click-through:** JS kör pixel-alpha / hit-test vid musrörelse och skickar `postMessage({ clickThrough })` till C#, som dynamiskt växlar Win32 `WS_EX_TRANSPARENT` så klick går rakt igenom transparenta ytor.
    - Synka känslotillstånd (`IDLE`, `THINKING`, `HURRAY` m.fl.) och RMS-läppsynk (#1) via `PostWebMessageAsJson`.
- **Varför detta är bäst:** Ger full VRM/Live2D-kompatibilitet utan att tynga ner användare som föredrar den snabba inbyggda Paper-Dollen.

### #6 Global Quick Command Bar (`Alt+Space`) i Raycast/Spotlight-stil `[P3]`
- **Nuläge / Problem:** Att öppna fullstora `ChatWindow` bryter fokus under kodning.
- **Rekommenderad teknisk lösning (.NET 10 / WPF):**
  - Skapa ett lättviktigt, kantlöst WPF-fönster `QuickBarWindow.xaml` (`WindowStyle="None"`, `AllowsTransparency="True"`, `Topmost="True"`, `ShowInTaskbar="False"`, centrerat i övre tredjedelen av aktiv skärm).
  - Registrera global hotkey (`Alt+Space` eller konfigurerbar) via Win32 `RegisterHotKey` / befintliga `GlobalWordWatcher`.
  - Stöd snabbkommandon direkt i fältet (`/ask`, `/note`, `/remind`, `/screen`, `/skill`) + direkt strömmande minisvar med knapp *"Fortsätt i chatten"* som flyttar tråden till `ChatWindow`. Stäng med `Esc` eller blur.
- **Varför detta är bäst:** <50 ms uppstart i ren WPF (redan i minnet, bara `Show()`/`Hide()`), nås utan att släppa tangentbordet.

### #7 "Context-on-Cursor" – reagera på markerad text & aktivt fönster `[P3]`
- **Nuläge / Problem:** Manuell kopiera–växla–klistra in krävs för att ge Slime kontext om ett felmeddelande eller kodstycke.
- **Rekommenderad teknisk lösning (.NET 10 / WPF):**
  - Kombinera två metoder i `DesktopContextCapture.cs`:
    1. **Primärt (icke-invasivt):** Windows UI Automation (`TextPattern.GetSelection()`) + `ActivityWatcher.LastExternalWindowTitle`/`ProcessName`.
    2. **Fallback (universellt för Electron/VS Code/webbläsare):** Spara nuvarande urklipp, skicka `Ctrl+C` via Win32 `SendInput`, vänta ~50 ms, läs markerad text och återställ föregående urklipp asynkront.
  - Visa en kompakt kontext-chip i `QuickBarWindow` (t.ex. `📎 14 rader från WindowsTerminal.exe`) som automatiskt skickas med frågan.
- **Varför detta är bäst:** Fungerar i praktiskt taget alla Windows-program utan att skriva över användarens urklipp permanent.

---

## Fas 12 – WSL-integration (Linux-filer, Repos & Terminal)

### #21 Full WSL-integration (`\\wsl.localhost\` + `wsl.exe`) `[P2]` ✅
- **Nuläge / Problem:** Slimes fil-, repo- och terminalkommandon (`find_on_pc`, `read_file`, `edit_file`, `git_*`, `run_command`, `CodeWatcherService`) letar bara på Windows-sidan och kommer inte åt projekt som ligger inne i WSL (t.ex. `brandaboutme`).
- **Rekommenderad teknisk lösning (.NET 10 / WPF – 0 nya NuGet-paket):**
  - **Auto-upptäckt av WSL-distros (`WslBridgeService.cs`):** Kör `wsl.exe -l -q` för att hitta installerade distros (t.ex. `Ubuntu`) och konvertera sömlöst mellan Linux-sökvägar (`/home/<user>/...`) och Windows UNC-sökvägar (`\\wsl.localhost\<distro>\home\<user>\...`).
  - **Filsökning & kodverktyg:** Utöka `find_on_pc`, `read_file`, `edit_file`, `write_file`, `search_files` och `ReposRootPath` / extra `WslReposRootPath` i `SlimeSettings` + `SettingsWindow` så Slime kan söka och redigera filer direkt i `\\wsl.localhost\<distro>\...` (med samma `SensitiveFilePatterns`- och `NoWriteDirNames`-skydd).
  - **Git & Terminal inne i WSL:** När mål-repot eller arbetskatalogen ligger under `\\wsl.localhost\<distro>\...`, kör `git`-kommandon och `run_command` via `wsl.exe -d <distro> --cd <linuxPath> -- ...` (snabbare än Windows `git.exe` över 9P-bryggan och bevarar Linux-radbrytningar/rättigheter), med exakt samma Human-in-the-Loop-godkännande och `IsForbiddenShellCommand`-spärrar.
- **Varför detta är bäst:** Låser upp hela ditt Linux/WSL-arbetsflöde (som `brandaboutme`) direkt från Slime på Windows utan extra synk eller speglade mappar.

---

## Fas 13 – Agent Control Tower (Övervakning & Godkännande av Externa AI-agenter)

### #22 Övervaka & godkänna Claude Code och Antigravity/Gemini via officiella Hooks `[P2]`
- **Nuläge / Problem:** När man kör flera AI-kodningsagenter parallellt i VS Code (Claude Code, Antigravity/Gemini) är det lätt att missa när en agent blivit klar eller står och väntar på ett godkännande.
- **Rekommenderad teknisk lösning (.NET 10 / WPF – 0 nya NuGet-paket, inga sköra UI-klick):**
  - **Lokal Hook-mottagare i Slime (`AgentHookHubService.cs` + `SlimeCli`):** Lättviktig lokal brygga (`slime hook --agent <claude|antigravity> --event <stop|notification|permission>`) som tar emot JSON-events från agenternas officiella hook-system (t.ex. Claude Codes `~/.claude/settings.json` med `Stop`, `Notification`, `PermissionRequest`).
  - **Proaktiv status & TTS:** Slime meddelar direkt med bubbla + röst (och valfritt via Discord) när en agent är klar eller väntar på dig (t.ex. *"Claude är klar i brandaboutme!"* eller *"Claude väntar på godkännande för `npm run build`"*).
  - **Säker Gatekeeper / Fjärrgodkännande (HITL):**
    - Stöd för en strikt, konfigurerbar **whitelist** för ofarliga dev-kommandon i egna repon (aldrig destruktiva kommandon som `rm -rf`, `git push --force` eller filer utanför workspace).
    - För övriga `PermissionRequest`-frågor visar Slime en snabb **Approve / Deny**-dialog (samt knappar i Discord om du är ifrån datorn) och skickar tillbaka det strukturerade svaret till agentens hook.
- **Varför detta är bäst:** Ger en central, säker kontrollpanel för alla dina kodningsagenter utan att kringgå säkerhetsgränser eller förlita sig på bräcklig UI-automation i VS Code-webviews.

---

## Parkerade idéer (Backlog)

### GitHub-integration för WSL-repos (`get_open_prs`, CI-loggar & PR-kommentarer) ✅
- **Status:** Implementerad i `GitHubService.cs` (`ResolveRepoInfo`, `wsl.exe -- git config --get remote.origin.url` & `wsl.exe -- gh auth token`-fallback) samt valfri `repo`-parameter på `get_open_prs`, `get_github_failure_logs` och `comment_github_pr`.

### TTS-inställningar & röstmotor-diagnostik
- **Status:** Parkerad tills vidare (Kitten TTS 2 Tiny `Serena` fungerar nu direkt när den väljs i Settings).
- **Förbättringar att ta senare:**
  - Visa tydligt i `SettingsWindow` vilken TTS-motor som faktiskt spelades vid **🔊 Test Voice** (samt ev. felorsak i klartext om en motor faller tillbaka i `Auto`-läge).
  - Bättre `Auto`-prioritering / nollställning av `_unavailableUntil`-cooldown när användaren ändrar inställningar eller sparar i `SettingsWindow` (så ett tillfälligt fel inte låser bort Kitten TTS i 5 minuter).

### Push-to-Talk via musens sidoknappar (`Mouse 5` / `Mouse 4`) ✅
- **Status:** Implementerad via `GlobalMousePttWatcher.cs` (`WH_MOUSE_LL`, `XBUTTON2` = Framåt / `Mouse 5` som default, sväljer framåt/bakåt-navigering i webbläsare och IDE, konfigurerbar i `SettingsWindow`).

### Telegram-brygga (Long Polling + fjärrgodkännande)
- **Status:** Parkerad tills vidare (Discord-bryggan + fjärrgodkännande täcker mobilbehovet idag).
- **Plan vid behov:** Lättviktig, beroendefri `TelegramBridgeService.cs` med `HttpClient` mot Bot API `getUpdates` (Long Polling, ingen webhook behövs), strikt allowlist på `chat_id`, DPAPI-krypterad token samt inline-knappar (`callback_query`) för Human-in-the-Loop.
