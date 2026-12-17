# #5 Dev-Tamagotchi – Nedbrytning & Designplan

Det här dokumentet bryter ner **#5 ("Dev-Tamagotchi"-progression & upplåsbara accessoarer)** i **6 tydliga delar** så att vi kan diskutera och bestämma detaljerna en i taget innan vi börjar koda.

---

## Del 1: XP, Levels & Titlar ✅ *(Beslutad)*
**Grundidé:** Universell progression som funkar lika bra för kontorsarbete, gaming, vardag och programmering (med dev-händelser som extra bonus, aldrig krav).

- **XP-kurva:** Lvl 1 → 2: `100 XP`, därefter `+50 XP` per nivå (`150`, `200`, `250`, …).
- **Universella XP-källor (alla användare):**
  | Händelse | XP | Cooldown / skydd |
  | :--- | :---: | :--- |
  | Daglig första start (incheckning) | `+20 XP` | 1 gång / dag |
  | Aktiv session / flow (valfri app, jobb eller spel) | `+15 XP` | Per 15 min |
  | Avklarad todo, anteckning (`/note`) eller påminnelse | `+10 XP` | Per punkt |
  | Timpaus / hydrera | `+10 XP` | 1 gång / timme |
  | Möte / kalenderhändelse eller mejlutkast (`/gmail`) | `+10 XP` | Per händelse |
  | Prata med Slime (chatt, `Alt+Space` eller röst) | `+5 XP` | Max 1 gång / 5 min |
  | Daglig klapp / poke | `+5 XP` | 1 gång / dag |
- **Extra Dev-bonus (för programmerare):**
  | Händelse | XP | Cooldown / skydd |
  | :--- | :---: | :--- |
  | Grönt CI-bygge (`GitHubWatcher`) | `+25 XP` | Per workflow-run |
  | Git commit / skapad testfil | `+15 XP` | Max 3 / timme |
  | Extern AI-agent klar (`/hooks`) | `+10 XP` | Per `stop`-event |
- **Universella Titlar (engelska):**
  - Lvl 1: *Pocket Slime*
  - Lvl 3: *Desk Buddy*
  - Lvl 5: *Focus Companion*
  - Lvl 8: *Flow Master*
  - Lvl 12: *Sidekick Legend*
  - Lvl 16: *Grand Companion*
  - Lvl 20: *Mythic Slime*

---

## Del 2: Daily Streak & Förlåtande Regler (Weekend Grace) ✅ *(Beslutad)*
**Grundidé:** Hålla igång en daglig vana utan att stressa eller straffa lediga dagar.

- **Hur en dag räknas:** Det räcker att **starta Slime** för dagen (daglig incheckning) för att hålla `DailyStreak` vid liv.
- **Weekend Grace:** Lördag och söndag bryter **aldrig** streaken om man är ledig — men startar man Slime på helgen (t.ex. vid gaming) räknas den ändå upp!
- **Streak Freeze:** Börjar med **1 gratis Streak Freeze** och tjänar 1 ny var 7:e streak-dag (max 3 sparade). Missar man en vardag används en freeze automatiskt så streaken överlever.

---

## Del 3: Achievements (Milstolpar) ✅ *(Beslutad)*
**Grundidé:** Universella milstolpar för alla användare (kontor, gaming, vardag) plus några extra dev-milstolpar som bonus.

- **Universella:**
  - *First Hello* — Första samtalet med Slime (`+25 XP`)
  - *Week Warrior* — 5 dagars streak i rad (`+75 XP`)
  - *Unstoppable* — 14 dagars streak i rad (`+150 XP`)
  - *In the Zone* — 60 min oavbruten aktiv session (`+60 XP`)
  - *Hydration Hero* — Tagit 5 timpauser (`+40 XP`)
  - *Night Owl* — Använt Slime efter kl 23:00 (`+40 XP`)
  - *Best Friend* — 10 dagliga klappar / pokes (`+50 XP`)
  - *Organized Mind* — 5 sparade anteckningar, todos eller påminnelser (`+50 XP`)
- **Bonus Dev:**
  - *All Green* — Första gröna CI-bygget (`+50 XP`)
  - *Test Believer* — Skapat 5 testfiler (`+50 XP`)
  - *Agent Commander* — 10 klara externa agent-jobb via `/hooks` (`+75 XP`)

---

## Del 4: Universella Upplåsningar & Styling ✅ *(Beslutad)*
**Grundidé:** 100 % skin-oberoende, icke-distraherande belöningar som fungerar likadant på alla inbyggda och nedladdade `.slimeskin`-paket (inga kroppsspecifika hatt-PNG:er).

1. **Unified App Themes** (styr **Pratbubblan + `ChatWindow` + `QuickBarWindow` + `SettingsWindow`** samtidigt):
   - Lvl 1: *Classic Midnight* (standard)
   - Lvl 2: *Cozy Sakura*
   - Lvl 4: *Cyber Neon*
   - Lvl 6: *Terminal Matrix*
   - Lvl 10: *Golden Legend*
2. **Poke-effekter & Händelse-firanden (Click & Milestone Bursts):**
   - Används vid Poke/klick samt kort (1–2 s) firande vid grönt CI, avklarad todo och Level-Up:
   - Lvl 1: *Classic Drops* → Lvl 3: *Pixel Stars* → Lvl 5: *Neon Sparks* → Lvl 7: *Sakura Petals* → Lvl 10: *Gold Confetti*
3. **Subtil statisk Aura (valfri av/på):**
   - Mjukt, tyst glöd (`DropShadowEffect`) bakom Slime utan distraherande flygande partiklar:
   - Lvl 1: *None* → Lvl 3: *Soft Cyan* → Lvl 5: *Sakura Glow* → Lvl 8: *Emerald Pulse* → Lvl 12: *Golden Aura*
4. **Tonlägen / Personlighetspaket (Tone Packs):**
   - Påverkar Slimes ton i chatten och spontana kommentarer:
   - Lvl 1: *Classic Witty* → Lvl 3: *Cozy & Chill* → Lvl 5: *Hype Coach* → Lvl 8: *Playful Snark* → Lvl 12: *Zen Minimalist*
5. **Profil-badge i chatt-headern:**
   - Diskret liten pill i `ChatWindow` som visar t.ex. `Lvl 5 · Focus Companion · 6d streak`.

---

## Del 5: UI, Kommandon & Feedback (Noll-stress-principen) ✅ *(Beslutad)*
**Grundidé:** Tyst och lugnt medan du jobbar/spelar, men direkt synligt när du vill kika in.

- **Hover XP-bar på Slime:** När du hovrar muspekaren över Slime visas en diskret liten mini-pill längst ner med `Lvl X · Title`, XP-mätare (`60 / 100 XP`) och `DailyStreak` — och försvinner så fort musen lämnar henne.
- **Tysta XP-poäng, firande vid milstolpar:** Vanliga XP-poäng sker helt tyst i bakgrunden. Endast **Level-Up** och nya **Achievements** visar en kort `HURRAY`-bubbla + din valda burst-effekt + valfri kort röstgratulation.
- **Chatt & Profil-badge:** `/stats` (alias `/xp`) visar full översikt (Level, titel, XP-bar, streak, freezes, achievements och upplåsta stilar) + en diskret profil-badge i `ChatWindow`-headern.
- **Settings-UI:** Samlad **Progression & Style**-sektion i `SettingsWindow` med 1-klicksväljare för upplåsta **App Theme**, **Poke/Milestone Burst**, **Subtle Aura** och **Tone Pack**.

---

## Del 6: Lagring, Integritet & Teknisk arkitektur ✅ *(Beslutad)*
- **Lagring:** Ett nytt `SlimeProgression`-objekt sparas atomiskt i `SlimeMemory.cs` (samma lokala JSON som `Mood`/`Energy`/`LastSeenAtUtc` — inga nya databaser eller NuGet-paket).
- **Testbarhet:** All XP-logik, level-kurva, Weekend Grace, Streak Freeze, achievement-villkor, teman och tonlägen läggs i en ren, UI-fri tjänst (`SlimeProgressionService.cs` + `SlimeThemePalette.cs`) med fulla xUnit-tester.
- **Unified Styling:** `SlimeThemePalette` appliceras enhetligt på `SpeechBubble`, `ChatWindow`, `QuickBarWindow` och `SettingsWindow`.

---

## Status
Alla 6 delar är beslutade och klara för implementation!
