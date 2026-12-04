# Paper-Doll Roadmap: Default (Blue), Green & Pink

Den här checklistan hjälper dig att steg för steg göra om **Default (Blue)** till riktiga Paper-Dolls – och sedan enkelt återanvända allt för **Green** och **Pink**.

> **Gyllene regeln för att spara ~80% tid:**
> Bygg och testa **enbart `Images/Default/`** först!
> Håll alla ansiktslager (`eyes-*`, `mouth-*`, `eyebrows`, effekter) **färgneutrala**. När `Default` är helt klar kopierar du hela mappen till `Images/Green/` och `Images/Pink/` och **färgar bara om `base.png`** (Hue/Saturation) i varje state!

---

## 1. Tekniska krav (exakt vad `PaperDollResolver.cs` letar efter)

- **Mappstruktur:** `Images/<Skin>/<STATE>/Layers/<filnamn>.png`
- **Canvas:** Alla PNG-lager i samma state måste ha **exakt samma pixelstorlek** och **transparent bakgrund** (t.ex. `512x512`), så lagren hamnar rätt ovanpå varandra utan offset.
- **Vad som triggar Paper-Doll-läge:** Så fort mappen `<STATE>/Layers/` innehåller **`base.png`** växlar Slime automatiskt från platt bild till Paper-Doll för det tillståndet.
- **Alla andra lager är helt valfria** – du behöver *inte* rita `hair-left`/`hair-mid`/`hair-right` eller `nose` för runda slimes!

### Lagertyper för en klassisk Slime-blob (underifrån och upp)

| Lagerfil | Obligatorisk? | Vad den gör i SlimeHelper |
| :--- | :--- | :--- |
| `base.png` | **Ja** | Själva slime-kroppen (blå i Default, grön i Green, rosa i Pink). |
| `eye-white.png` | Valfri | Vita ögonglober som ligger still under pupillerna (rekommenderas i `IDLE`!). |
| `eyes-open.png` *(el. `eyes.png`)* | Rekommenderas | Öppna ögon / pupiller – **följer muspekaren** automatiskt! |
| `eyes-blink.png` | Rekommenderas | Stängda ögon som visas vid slumpvis blinkning. |
| `eyes-closed.png` | Endast `SLEEP` | Stängda sov-ögon (används i `SLEEP` i stället för `eyes-open.png`). |
| `mouth-closed.png` | Rekommenderas | Stängd mun i vila. |
| `mouth-open.png` | Rekommenderas | Öppen mun som växlar när Slime pratar. |
| `mouth-smile.png` | Valfri | Extra glad mun (visas vid högt humör i t.ex. `IDLE`, `FUNNY`, `NOTES`). |
| `eyebrows.png` | Valfri | Ögonbryn / uttrycksstreck (perfekt för `ANNOYED`, `THINKING`, `UNSURE`, `SCARED`). |
| `<effekt>-1.png`, `<effekt>-2.png`, ... | Valfri | Animerad overlay-sekvens, t.ex. `heart-1..3`, `drops-1..5`, `warning-1..3`, `zzz-1..3`. |
| `slimemotion-1-1.png`, `slimemotion-1-2.png` | Valfri | Flera oberoende rörelsegrupper (t.ex. svävande Zzz/bubblor i `SLEEP`). |

*(Tips: Undvik backup-filer som `*.png~` i `Layers/`-mapparna.)*

---

## 2. Checklista för `Images/Default/` (18 states)

*(Obs: `BLINK/` behöver ingen egen `Layers/`-mapp – blinkningen sköts automatiskt via `eyes-blink.png` inne i respektive state!)*

### Steg 1 – Kärntillstånden (gör dessa först, de syns 80% av tiden!) ✅
- [x] **`IDLE/Layers/`** *(Standardläget)*
  - `base.png`, `eye-white.png`, `eyes.png`, `eyes-blink.png`, `mouth-closed.png`, `mouth-open.png`, `mouth-smile.png`, `eyebrows.png`
- [x] **`THINKING/Layers/`** *(När AI:n tänker / laddar svar)*
  - `base.png`, `eyes-open.png`, `eyes-blink.png`, `mouth-closed.png`, `mouth-open.png`, `eyebrows.png`
- [x] **`NOTES/Layers/`** *(Påminnelser, briefing, anteckningar)*
  - `base.png`, `eyes-open.png`, `eyes-blink.png`, `mouth-closed.png`, `mouth-open.png`, `mouth-smile.png`, `eyebrows.png`
  - *Valfri effekt:* `sparkle-1.png` .. `sparkle-3.png` (eller `screen-flicker-1..3.png`)
- [x] **`SLEEP/Layers/`** *(AFK / natt / vila)*
  - `base.png`, `eyes-closed.png`, `mouth-closed.png`, `eyebrows.png`
  - *Valfri effekt:* `zzz-1.png`, `zzz-2.png`, `zzz-3.png` (eller `slimemotion-1-1.png` .. `slimemotion-3-2.png`)

### Steg 2 – Reaktioner & humör ✅
- [x] **`CUTE/Layers/`** *(Positiv bekräftelse / sparade inställningar)*
  - `base.png`, `eyes-open.png`, `eyes-blink.png`, `mouth-closed.png`, `mouth-open.png`, `eyebrows.png`
- [x] **`HURRAY/Layers/`** *(Lyckat bygge / CI-grönt / klara todos)*
  - `base.png`, `eyes-open.png`, `mouth-closed.png`, `mouth-open.png`, `eyebrows.png`
  - *Valfri effekt:* `heart-1.png`, `heart-2.png` (eller `confetti-1..3.png`)
- [x] **`FUNNY/Layers/`** *(Skämt / kul kommentar)*
  - `base.png`, `eyes-open.png`, `mouth-closed.png`, `mouth-open.png`, `mouth-smile.png`, `eyebrows.png`
- [x] **`POKE/Layers/`** *(När man petar på Slime)*
  - `base.png`, `eyes-open.png`, `mouth-closed.png`, `mouth-open.png`, `eyebrows.png`
  - *Valfri effekt:* `drops-1.png`, `drops-2.png`
- [x] **`ANNOYED/Layers/`** *(Svordomar / spam-poke)*
  - `base.png`, `eyes-open.png`, `mouth-closed.png`, `mouth-open.png`, `eyebrows.png`
- [x] **`UNSURE/Layers/`** *(Okänt kommando / frågande)*
  - `base.png`, `eyes-open.png`, `mouth-closed.png`, `mouth-open.png`, `eyebrows.png`
- [x] **`SCARED/Layers/`** *(Varning / skrämd reaktion)*
  - `base.png`, `eyes-open.png`, `mouth-closed.png`, `mouth-open.png`, `eyebrows.png`

### Steg 3 – Utvecklar- & systemtillstånd ✅
- [x] **`ERROR/Layers/`** *(Byggfel / API-fel / CI-rött)*
  - `base.png`, `eyes-open.png`, `eyes-blink.png`, `mouth-closed.png`, `mouth-open.png`, `eyebrows.png`
  - *Valfri effekt:* `drops-1.png` .. `drops-5.png`
- [x] **`WARNING/Layers/`** *(Varningar / hög CPU / ocommittat)*
  - `base.png`, `eyes-open.png`, `eyes-blink.png`, `mouth-closed.png`, `mouth-open.png`, `eyebrows.png`
  - *Valfri effekt:* `warning-1.png`, `warning-2.png`, `warning-3.png`
- [x] **`DIRTY/Layers/`** *(Ocommittade ändringar i Git)*
  - `base.png`, `eyes-open.png`, `eyes-blink.png`, `mouth-closed.png`, `mouth-open.png`, `eyebrows.png`
- [x] **`PUSH/Layers/`** *(Opushade commits)*
  - `base.png`, `eyes-open.png`, `mouth-closed.png`, `mouth-open.png`, `eyebrows.png`
- [x] **`BREAK/Layers/`** *(Pauspåminnelse)*
  - `base.png`, `eyes-open.png`, `eyes-blink.png`, `mouth-closed.png`, `mouth-open.png`
  - *Valfri effekt:* `heart-1.png`, `heart-2.png`, `heart-3.png`
- [x] **`STREAK/Layers/`** *(Kod-streak / fokus)*
  - `base.png`, `eyes-open.png`, `eyes-blink.png`, `mouth-closed.png`, `mouth-open.png`
- [x] **`TIRED/Layers/`** *(Sent på kvällen / låg energi)*
  - `base.png`, `eyes-open.png`, `eyes-blink.png`, `mouth-closed.png`, `mouth-open.png`, `eyebrows.png`

---

## 3. Steg 4 – `Green` & `Pink` klara! ✅

- [x] **Skapat rena `base.png`** från `Images/Green/IDLE/01.png` (smältande form) och `Images/Pink/IDLE/01.png` (med bubbelantenner).
- [x] **Skalat & positionerat alla 18 statens ansiktslager** exakt efter varje skins form (`Green`: skala `0.82`, centrum `(348.5, 333.5)`; `Pink`: skala `0.94`, centrum `(351.5, 348.5)`).
- [x] **Uppdaterat `SlimeHelper.csproj`** med wildcard `<None Update="Images\**\*.png">` så alla lager kopieras automatiskt vid bygge & publish.
- [ ] **Testa alla tre skins** i Slime via `/skin Default`, `/skin Green` och `/skin Pink`!

---

## 4. Paper-Doll v2.0: Göra `Girl` (och alla Paper-Dolls) mer levande – utan Live2D ✅

### A. Kodbaserade lyft (gäller både `Girl` och `Default`/`Green`/`Pink`) ✅
- [x] **Närhetszon för eye-tracking (ca 320 px radie):**
  - Följer bara muspekaren när den är nära Slime (i stället för globalt över hela skärmen).
  - När musen är långt borta glider blicken mjukt tillbaka till neutralt läge så hon inte stirrar stelt åt sidan medan du jobbar.
- [x] **2.5D-Parallax på ansikte & hår (Live2D-känsla i ren WPF):**
  - Olika djupfaktor när musen är i närhetszonen: `head`/ansikte (mjuk lutning & förskjutning), `eye-white`/`nose`/`mouth`, `eyes` (störst djup), `eyebrows`, samt `hair-left/mid/right` och `backhair` med fördröjd pendelrörelse.
- [x] **Spontana mikro-rörelser (Saccades & dubbelblinkning) i `IDLE`:**
  - När musen inte är nära: kastar ibland en snabb nyfiken blick åt sidan/uppåt, slumpvis dubbelblinkning, samt ögonbryn som reagerar på humör (`Happy` / `Grumpy`) och prat.
- [x] **Organisk läppsynk:**
  - Oregelbunden stavelserytm + mjuk `ScaleY`-variation på `mouth-open` i stället för jämn 8 Hz on/off.
- [x] **Squish-övergång mellan states:**
  - Kort ~140 ms *squash-and-stretch*-studs vid byte mellan t.ex. `IDLE` → `THINKING` → `HURRAY`.

### B. Utökad modulär `Girl`-rigg (`Images/Girl/IDLE/Layers/`) ✅
- [ ] **Animerade `IDLE`-effekter *(valfritt framöver)*:** 2–3 frames av små glittrande slimbubblor/droppar (`sparkle-1..3.png` eller `slimemotion-*`, som `PaperDollResolver.cs` redan stöder).
- [x] **Utökad `Girl`-rigg (implementerad & kopplad!):**
  - `backhair.PNG` (bakom kroppen, fördröjd pendel)
  - `arm-left.PNG` & `arm-left-phone.PNG` — **Idle-mobilpose!** Hon plockar upp mobilen och tittar lätt ner; lägger undan den direkt när musen närmar sig eller du pratar/skriver.
  - `base-body.PNG`, `base-legs.PNG` & `base-chest.PNG` — **Separat andningslager!** `base-chest` andas mjukt utan att benen/fötterna rör sig.
  - `arm-right.PNG` (standard högerarm med diskret gungning)
  - `slime-right-throw.PNG`, `arm-right-throw.PNG` & `hand-right-throw.PNG` — **Idle-slimekast!** Hon kastar upp en liten slime i luften med tyngdkraftsparabel + squash vid landning i handen, medan ögonen och huvudet följer slimen upp och ner!
  - `head.PNG` + ansikts-/hårlager i en gemensam `PdHeadGroup` för nyfiken huvudlutning (`±4°`).
