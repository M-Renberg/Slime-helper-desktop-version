# SlimeHelper – Utvecklingsroadmap (Aktiva & Kvarvarande Mål)

Den här filen fokuserar på **nästa steg** för SlimeHelper.  
Allt som redan är byggt och levererat (Fas 1–14, **24 av 25 punkter**) finns arkiverat i [COMPLETED_ROADMAP.md](COMPLETED_ROADMAP.md).

---

## Nuläge i korthet
- **Plattform & Data:** `.NET 10 / WPF`, single-instance `Mutex`, delad lokal SQLite (`slime.db` via Windows `winsqlite3.dll` i WAL-läge med `FTS5`), Windows DPAPI-krypterade nycklar och **139 automatiska xUnit-tester**.
- **Agent & Integrationer:** Parallell agentloop (`SlimeAgentRunner`, `ParallelToolExecutor`, `BackgroundAgentQueue`), Hybrid modell-routing (`Fast`/`Smart`), Hybrid RAG (`FTS5` + binära SIMD-vektorer), MCP 2.0 (`stdio` + Streamable HTTP), Skills, Event-regler (`/rules`), Aktivitetstidslinje + opt-in lokal OCR (`/timeline`), **full WSL + WSL-GitHub**, **Agent Control Tower (`/hooks` + `slime hook`)**, Google Calendar (samma-dag spontan koll), Gmail (sök/läs/utkast), GitHub, Slack och Discord-brygga med fjärrgodkännande-knappar.
- **Röst & UX:** 100 % gratis röststack (Kitten TTS 2 Tiny `Serena` med bakgrunds-pre-warm → Edge Neural `Ava` → SAPI) med realtids-läppsynk, adaptiv VAD + universell STT, Mouse 5 + `Win+Alt+V` Push-to-Talk, **Global Quick Command Bar (`Alt+Space`) + Context-on-Cursor**, dynamiska AI-reaktioner med Privacy Guard samt visuella verktygskort och färgkodad kod-diff.

---

## Kvarvarande Aktiva Mål

Alla **24 aktiva roadmap-punkter** (Fas 1–14) är klara och levererade!  
Se [COMPLETED_ROADMAP.md](COMPLETED_ROADMAP.md) för full historik.

---

## Nästa Fas – Kommande Idéer & Förbättringar (Planerade)

### #26 Media- & Spotify-medvetenhet (Windows SMTC) `[P3]`
- **Nuläge / Problem:** Slime känner till fönsterbyten, kod, CI och skärmdumpar men vet inte vilken musik eller media som spelas.
- **Teknisk lösning (.NET 10 / WPF):**
  - Läs Windows inbyggda `GlobalSystemMediaTransportControlsSessionManager` (SMTC) utan externa API-nycklar eller NuGet-paket — fungerar med Spotify, YouTube Music, webbläsare m.fl.
  - Valfritt opt-in: låt Slime kommentera musiksmaken ibland, visa subtil "vibing"-rörelse eller svara på frågor som *"vad är det här för låt?"*.

### #27 Offline-bundlade VRM/Live2D-bibliotek + `.vrma`-animationer `[P3]`
- **Nuläge / Problem:** `AvatarHost` hämtar idag `three`, `@pixiv/three-vrm`, `pixi.js` och `pixi-live2d-display` via CDN vid första laddningen, och VRM-modeller har bara procedurbaserad idle/blick/läppsynk.
- **Teknisk lösning:**
  - Bundla MIT-biblioteken lokalt under `AvatarHost/vendor/` så att även 3D VRM fungerar 100 % offline från första starten.
  - Lägg till stöd för `@pixiv/three-vrm-animation` och `.vrma`-klipp så VRM-avatarer kan spela upp hela gester/danser på t.ex. `HURRAY`, `STREAK` och `POKE`.

---

## Parkerade idéer (Backlog)

### #19 1-klicks-installer & auto-updater (Velopack + GitHub Releases) `[P3]`
- **Status:** Parkerad tills vidare inför framtida publik release.
- **Nuläge / Problem:** Kräver manuell byggning/kopiering; ingen automatisk uppdatering.
- **Rekommenderad teknisk lösning (.NET 10 / WPF):**
  - Integrera **Velopack** (`Velopack` NuGet + `vpk` CLI i GitHub Actions):
    - Anropa `VelopackApp.Build().Run()` först i `App.xaml.cs`.
    - Kör tyst bakgrundskoll mot GitHub Releases (`UpdateManager` med `GithubSource`) och visa en icke-störande knapp *"Ny version klar – starta om"* i menyn/chatten.
    - Velopack ger delta-uppdateringar, användarnivå-installation utan admin-UAC och full kompatibilitet med DPAPI-krypterade inställningar (#18).
  - Komplettera med ett GitHub Actions-workflow som vid `v*`-taggar kör `dotnet test`, `dotnet publish`, `vpk pack` och laddar upp till GitHub Releases.
- **Varför detta är bäst:** Velopack är branschstandard för moderna .NET/WPF-appar – snabbare, enklare och mindre strul än MSIX/ClickOnce.

### TTS-inställningar & röstmotor-diagnostik
- **Status:** Parkerad tills vidare (Kitten TTS 2 Tiny `Serena` fungerar nu direkt med bakgrunds-pre-warm).
- **Förbättringar att ta senare:**
  - Visa tydligt i `SettingsWindow` vilken TTS-motor som faktiskt spelades vid **🔊 Test Voice** (samt ev. felorsak i klartext om en motor faller tillbaka i `Auto`-läge).
  - Bättre `Auto`-prioritering / nollställning av `_unavailableUntil`-cooldown när användaren ändrar inställningar eller sparar i `SettingsWindow`.

### Telegram-brygga (Long Polling + fjärrgodkännande)
- **Status:** Parkerad tills vidare (Discord-bryggan + fjärrgodkännande täcker mobilbehovet idag).
- **Plan vid behov:** Lättviktig, beroendefri `TelegramBridgeService.cs` med `HttpClient` mot Bot API `getUpdates` (Long Polling, ingen webhook behövs), strikt allowlist på `chat_id`, DPAPI-krypterad token samt inline-knappar (`callback_query`) för Human-in-the-Loop.
