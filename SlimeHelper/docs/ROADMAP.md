# SlimeHelper – Utvecklingsroadmap (Aktiva & Kvarvarande Mål)

Den här filen fokuserar på **nästa steg** för SlimeHelper.  
Allt som redan är byggt och levererat (Fas 1–13, **18 av 22 punkter**) finns arkiverat i [COMPLETED_ROADMAP.md](COMPLETED_ROADMAP.md).

---

## Nuläge i korthet
- **Plattform & Data:** `.NET 10 / WPF`, single-instance `Mutex`, delad lokal SQLite (`slime.db` via Windows `winsqlite3.dll` i WAL-läge med `FTS5`), Windows DPAPI-krypterade nycklar och **108 automatiska xUnit-tester**.
- **Agent & Integrationer:** Parallell agentloop (`SlimeAgentRunner`, `ParallelToolExecutor`, `BackgroundAgentQueue`), Hybrid modell-routing (`Fast`/`Smart`), Hybrid RAG (`FTS5` + binära SIMD-vektorer), MCP 2.0 (`stdio` + Streamable HTTP), Skills, Event-regler (`/rules`), Aktivitetstidslinje + opt-in lokal OCR (`/timeline`), **full WSL + WSL-GitHub**, **Agent Control Tower (`/hooks` + `slime hook`)**, Google Calendar (samma-dag spontan koll), Gmail (sök/läs/utkast), GitHub, Slack och Discord-brygga med fjärrgodkännande-knappar.
- **Röst & UX:** 100 % gratis röststack (Kitten TTS 2 Tiny `Serena` med bakgrunds-pre-warm → Edge Neural `Ava` → SAPI) med realtids-läppsynk, adaptiv VAD + universell STT, Mouse 5 + `Win+Alt+V` Push-to-Talk, **Global Quick Command Bar (`Alt+Space`) + Context-on-Cursor**, dynamiska AI-reaktioner med Privacy Guard samt visuella verktygskort och färgkodad kod-diff.

---

## Kvarvarande Prioriteringslista (4 / 22 punkter – Fas 11 / P3)

| Prio | # | Funktion | Kategori | Effekt / Insats | Beroenden | Fas |
| :--- | :-: | :--- | :--- | :---: | :--- | :---: |
| **P3** | **#3** | Portabelt `.slimeskin`-paketformat (ZIP + `manifest.json` + drag-and-drop) | Avatar | Medel / Medel | Inga | Fas 11 |
| **P3** | **#5** | "Dev-Tamagotchi"-progression & upplåsbara accessoarer ovanpå Paper-Doll | Retention | Medel / Låg–Medel | #3 (gärna) | Fas 11 |
| **P3** | **#19** | 1-klicks-installer & auto-updater via Velopack + GitHub Releases | Distribution | Medel–Hög / Medel | #18, #20 ✅ | Fas 11 |
| **P3** | **#4** | Valfritt Live2D / VRM-stöd via transparent click-through WebView2 | Avatar | Medel / Hög | #3 | Fas 11 |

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
