# SlimeHelper – Utvecklingsroadmap (Aktiva & Kvarvarande Mål)

Den här filen fokuserar på **nästa steg** för SlimeHelper.  
Allt som redan är byggt och levererat (Fas 1–13, **20 av 25 punkter**) finns arkiverat i [COMPLETED_ROADMAP.md](COMPLETED_ROADMAP.md).

---

## Nuläge i korthet
- **Plattform & Data:** `.NET 10 / WPF`, single-instance `Mutex`, delad lokal SQLite (`slime.db` via Windows `winsqlite3.dll` i WAL-läge med `FTS5`), Windows DPAPI-krypterade nycklar och **119 automatiska xUnit-tester**.
- **Agent & Integrationer:** Parallell agentloop (`SlimeAgentRunner`, `ParallelToolExecutor`, `BackgroundAgentQueue`), Hybrid modell-routing (`Fast`/`Smart`), Hybrid RAG (`FTS5` + binära SIMD-vektorer), MCP 2.0 (`stdio` + Streamable HTTP), Skills, Event-regler (`/rules`), Aktivitetstidslinje + opt-in lokal OCR (`/timeline`), **full WSL + WSL-GitHub**, **Agent Control Tower (`/hooks` + `slime hook`)**, Google Calendar (samma-dag spontan koll), Gmail (sök/läs/utkast), GitHub, Slack och Discord-brygga med fjärrgodkännande-knappar.
- **Röst & UX:** 100 % gratis röststack (Kitten TTS 2 Tiny `Serena` med bakgrunds-pre-warm → Edge Neural `Ava` → SAPI) med realtids-läppsynk, adaptiv VAD + universell STT, Mouse 5 + `Win+Alt+V` Push-to-Talk, **Global Quick Command Bar (`Alt+Space`) + Context-on-Cursor**, dynamiska AI-reaktioner med Privacy Guard samt visuella verktygskort och färgkodad kod-diff.

---

## Kvarvarande Prioriteringslista (5 / 25 punkter – Fas 11 & Fas 14)

| Prio | # | Funktion | Kategori | Effekt / Insats | Beroenden | Fas |
| :--- | :-: | :--- | :--- | :---: | :--- | :---: |
| **P2** | **#23** | 1-knapps Voice + Screen ("Game & Focus Mode") utan Alt-Tab *(Altless-effekten)* | Gaming & UX | Hög / Låg | #1, #2 ✅ | Fas 14 |
| **P2** | **#24** | Visuell "Living Memory Inspector" i Settings & `/memory` *(Kyndred-effekten)* | Minne & Tillit | Hög / Låg–Medel | #10, #12 ✅ | Fas 14 |
| **P3** | **#25** | Valfritt Hands-Free Röstsamtalsläge (Continuous Voice + Barge-In) | Röst | Medel–Hög / Medel | #1, #2 ✅ | Fas 14 |
| **P3** | **#19** | 1-klicks-installer & auto-updater via Velopack + GitHub Releases | Distribution | Medel–Hög / Medel | #18, #20 ✅ | Fas 11 |
| **P3** | **#4** | Valfritt Live2D / VRM-stöd via transparent click-through WebView2 | Avatar | Medel / Hög | #3 ✅ | Fas 11 |

---

## Fas 11 – Distribution & Valfri 3D/Live2D-renderer (P3)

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

---

## Fas 14 – Gaming, Living Memory & Hands-Free Voice (Konkurrenslyft mot Altless & Kyndred)

### #23 1-knapps Voice + Screen ("Game & Focus Mode") utan Alt-Tab `[P2]`
- **Nuläge / Problem:** Idag krävs `/screen` i chatten eller Quick Bar för att skicka med skärmbilden — i fullskärmsspel eller under kodning vill man kunna fråga med rösten i **ett enda knapptryck** utan att Alt-Tabba (precis som `altless.app`).
- **Rekommenderad teknisk lösning (.NET 10 / WPF – 0 nya NuGet-paket):**
  - Lägg till en opt-in-inställning **"Screen-Aware Voice PTT (Game & Focus Mode)"** i `SettingsWindow` (samt snabb-toggle i högerklicksmenyn / separat mus- eller snabbknapp).
  - När läget är aktivt och användaren trycker `Mouse 5` / `Win+Alt+V`, fångar Slime automatiskt en skärmdump av det aktiva fönstret (`CaptureScreenPng`, strikt skyddad av **Privacy Guard**), bifogar bilden med den transkriberade röstfrågan och instruerar modellen att ge ett **kort, rakt röstsvar** direkt i hörlurarna utan att stjäla fönsterfokus.
- **Varför detta är bäst:** Återanvänder 90 % av befintlig kod (`Mouse 5 PTT` + `CaptureScreenPng` + `Kitten TTS`), men ger Slime en riktig Altless-dödare för både gaming och felsökning — helt gratis och lokalt.

### #24 Visuell "Living Memory Inspector" i Settings & `/memory` `[P2]`
- **Nuläge / Problem:** Slime har redan ett avancerat lokalt minnesnätverk (`SlimeMemory` + SQLite Hybrid RAG), men användaren kan idag inte enkelt bläddra, redigera eller rensa minnen visuellt i UI:t (en av `getkyndred.com`:s mest uppskattade funktioner).
- **Rekommenderad teknisk lösning (.NET 10 / WPF):**
  - Lägg till en ren **Memory Inspector**-vy i `SettingsWindow` (samt `/memory`-kommando i `ChatWindow`) som visar sparade `Facts` och `MemoryNodes` med sökfilter, kategori, taggar och viktighetsgrad.
  - Stöd 1-klicks **Lägg till**, **Redigera** och **Radera** (som automatiskt uppdaterar `SlimeMemory` och triggar inkrementell omindexering i `HybridRagIndexService`).
- **Varför detta är bäst:** Ger full transparens och kontroll över vad Slime kommer ihåg, helt lokalt utan molnkonton eller \$19.99/mån-prenumeration.

### #25 Valfritt Hands-Free Röstsamtalsläge (Continuous Voice + Barge-In) `[P3]`
- **Nuläge / Problem:** Push-to-Talk (`Mouse 5` / `Win+Alt+V`) är tryggt på kontor och i möten, men när man sitter ensam och kodar eller spelar vill vissa användare kunna prata helt hands-free och avbryta Slime mitt i en mening (som i Kyndred och Project AIRI).
- **Rekommenderad teknisk lösning (.NET 10 / WPF):**
  - Bygg ett valfritt **Voice Call Mode** ovanpå befintlig Win32 `waveIn` + adaptiv C# VAD + STT + Kitten TTS:
    - Lyssnar kontinuerligt på tal-start via VAD utan knapptryck (med eko-/TTS-dämpning eller hörlurs-rekommendation).
    - **Live Barge-In:** Om användaren börjar prata medan `VoiceService.IsSpeaking == true` avbryts uppläsningen direkt (`StopSpeaking()`) och Slime lyssnar in den nya frågan.
- **Varför detta är bäst:** Sluter det sista röstgapet mot Kyndred och Open-LLM-VTuber med 0 kr i löpande kostnad.

---

## Parkerade idéer (Backlog)

### TTS-inställningar & röstmotor-diagnostik
- **Status:** Parkerad tills vidare (Kitten TTS 2 Tiny `Serena` fungerar nu direkt med bakgrunds-pre-warm).
- **Förbättringar att ta senare:**
  - Visa tydligt i `SettingsWindow` vilken TTS-motor som faktiskt spelades vid **🔊 Test Voice** (samt ev. felorsak i klartext om en motor faller tillbaka i `Auto`-läge).
  - Bättre `Auto`-prioritering / nollställning av `_unavailableUntil`-cooldown när användaren ändrar inställningar eller sparar i `SettingsWindow`.

### Telegram-brygga (Long Polling + fjärrgodkännande)
- **Status:** Parkerad tills vidare (Discord-bryggan + fjärrgodkännande täcker mobilbehovet idag).
- **Plan vid behov:** Lättviktig, beroendefri `TelegramBridgeService.cs` med `HttpClient` mot Bot API `getUpdates` (Long Polling, ingen webhook behövs), strikt allowlist på `chat_id`, DPAPI-krypterad token samt inline-knappar (`callback_query`) för Human-in-the-Loop.
