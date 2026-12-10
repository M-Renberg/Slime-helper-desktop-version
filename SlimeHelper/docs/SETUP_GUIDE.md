# SlimeHelper – Setup & Integrationsguide

Den här guiden visar steg för steg hur du sätter upp **SlimeHelper** och alla dess integrationer via **Setup Wizard & All Settings** (högerklicka på Slime → *Settings → Setup Wizard & All Settings...*, eller skriv `/settings` i chatten).

---

## 1. AI Brain (välj motor)

Du behöver minst en AI-provider konfigurerad i fliken **🧠 AI Brain**:

- **Gemini (rekommenderad för röst/Push-to-Talk & bilder):**
  1. Hämta en API-nyckel på https://aistudio.google.com/apikey
  2. Välj **Gemini** och klistra in nyckeln i **Gemini API Key**.
- **Claude:**
  1. Hämta en API-nyckel på https://console.anthropic.com/
  2. Välj **Claude** och klistra in nyckeln i **Claude API Key**.
- **OpenAI / OpenRouter / DeepSeek / Lokal Ollama:**
  1. Välj **OpenAI / Custom / Ollama**.
  2. Klicka på någon av snabbknapparna (*Preset: OpenAI*, *OpenRouter*, *DeepSeek* eller *Ollama (Local)*).
  3. Fyll i din API-nyckel *(för lokal Ollama på `http://localhost:11434/v1` kan API-nyckeln lämnas tom)*.

---

## 2. GitHub (CI-status, byggloggar & Pull Requests)

### Alternativ A – Enklast via `gh CLI` (ingen manuell token behövs)
1. Öppna PowerShell och installera GitHub CLI:
   ```powershell
   winget install GitHub.cli
   ```
2. Starta om PowerShell och logga in i webbläsaren:
   ```powershell
   gh auth login
   ```
3. Lämna **GitHub Token**-fältet **tomt** i Slime – hon hittar inloggningen automatiskt.

### Alternativ B – Fine-grained Personal Access Token (rekommenderad manuell nyckel)
1. Gå till https://github.com/settings/personal-access-tokens/new
2. Fyll i namn (t.ex. `Slime-Helper`), välj **Expiration** (t.ex. 90 dagar eller 1 år) och **Repository access → All repositories** (eller välj specifika repos).
3. Under **Permissions → Repository permissions**, sätt:
   - **Actions:** `Read-only` *(CI-status & fel-loggar)*
   - **Pull requests:** `Read and write` *(lista och skapa PRs)*
   - **Issues:** `Read and write` *(krävs för att posta kommentarer på PRs)*
   - **Contents:** `Read-only` *(Metadata slås på automatiskt)*
4. Klicka **Generate token**, kopiera nyckeln (`github_pat_...`) och klistra in i **GitHub Token** i Slime.

---

## 3. Discord Mobile Bridge (chatta med Slime från mobilen)

Med Discord-bryggan kan du prata med din lokala Slime från mobilen eller datorn. Säkerheten styrs av en strikt **allowlist** – bara ditt eget Discord User ID kan skicka kommandon till Slime.

### Steg 1: Skapa bot & hämta Bot Token
1. Gå till https://discord.com/developers/applications → **New Application** (döp den t.ex. till `Slime`).
   *(Om Discord frågar vad som fört dig dit: välj **Bygga en bot**.)*
2. Klicka på **Bot** i vänstermenyn *(inte "Allmän information")*.
3. Klicka på **Återställ token / Reset Token** → kopiera tokenen och klistra in i **Discord Bot Token** i Slime.
4. Skrolla ner på samma **Bot**-sida och slå **PÅ** **`Message Content Intent`** *(krävs för att Slime ska kunna läsa texten du skriver)* → klicka **Spara ändringar**.

### Steg 2: Bjud in botten till en privat server
1. Gå till **OAuth2 → URL Generator** i vänstermenyn.
2. Kryssa i **`bot`** under Scopes.
3. Under Bot Permissions, kryssa i:
   - **View Channels**
   - **Send Messages**
   - **Read Message History**
4. Öppna länken längst ner och lägg till botten i en egen privat Discord-server. När ni delar en server kan du även skicka **DM** direkt till botten.

### Steg 3: Lägg in ditt egna Discord User ID (Allowlist)
1. Öppna Discord → **Inställningar (kugghjulet) → Avancerat (Advanced) → slå på Developer Mode**.
2. Högerklicka på ditt eget användarnamn/profilbild → **Kopiera användar-ID (Copy User ID)**.
3. Klistra in siffran i **Allowed Discord User ID** i Slime, kryssa i **Enable Discord Bridge** och klicka **Save & Apply**.

*(Du kan även kolla status när som helst med `/discord status` i chatten.)*

---

## 4. Slack (valfri – kolla med jobbets policy först!)

> [!NOTE]
> Om du tänker koppla Slack till ett företags-workspace, stäm av med din admin/IT-policy innan du installerar en egen app.

1. Gå till https://api.slack.com/apps → **Create New App**.
2. Välj **From scratch → Pick features** (*Set up with scopes and events*) → **Continue**.
3. Döp appen (t.ex. `SlimeHelper`) och välj ditt workspace.
4. Gå till **OAuth & Permissions** i vänstermenyn.
5. Under **User Token Scopes**, lägg till:
   - `channels:read`, `channels:history`
   - `groups:read`, `groups:history`
   - `im:read`, `im:history`
   - `mpim:read`, `mpim:history`
   - `users:read`, `chat:write`
6. Skrolla upp och klicka **Install to Workspace**.
7. Kopiera **User OAuth Token** (`xoxp-...`) och klistra in i **Slack Token** i Slime.

---

## 5. Obsidian, Repos, MCP & Skills

- **Obsidian Vault Path:** Sökvägen till ditt Obsidian-valv. Slime skapar/flyttar då `SlimeBrain` in i valvet så du kan bläddra i minnen, anteckningar och skills direkt i Obsidian.
- **Repositories Root Path:** Rotmappen där du har dina git-repos (t.ex. `C:\Users\<du>\repos`).
- **On-Demand Skills (`SlimeBrain/skills/`):** Öppna mappen via `/skills open` eller knappen i **🧩 MCP & Skills**. Två start-skills (`morning-briefing.md` och `pr-review.md`) skapas automatiskt.
- **MCP-servrar:** Lägg till externa stdio MCP-servrar (t.ex. `Name: filesystem`, `Command: npx`, `Arguments: -y @modelcontextprotocol/server-filesystem .`) under **🧩 MCP & Skills** eller via `/mcp add`.

---

## 6. Röststöd (Kitten TTS 2 Tiny, Edge Neural, STT & VAD), Crons & Snabbkommandon

### A. Text-to-Speech (TTS – 100 % gratis 3-stegskedja med realtids-läppsynk)
Slime använder en automatisk 3-stegskedja (konfigureras i **🛡️ Voice & Safety** i `/settings`):
1. **Huvudröst – Kitten TTS 2 Tiny (`KittenML/kitten-tts-2-nano`, `Serena`, ~17 MB, 100 % offline på CPU):**
   - Körs lokalt i ONNX Runtime utan GPU och driver Slimes Paper-Doll-läppsynk i realtid via 30 ms RMS-amplitud.
   - Engångsinstallation i PowerShell (lättvikts-CPU, **utan PyTorch**):
     ```powershell
     pip install --no-deps kittenml
     pip install onnxruntime huggingface_hub phonemizer soundfile espeakng_loader
     ```
   - Första gången du klickar **🔊 Test Voice** laddas `KittenML/kitten-tts-2-nano` (~17 MB) ner automatiskt och hålls därefter varm i minnet (`Scripts/kitten_tts_worker.py`).
2. **Fallback 1 – Microsoft Edge Neural TTS (`en-US-AvaMultilingualNeural` / `sv-SE-SofieNeural`, 0 MB, 0 % CPU):**
   - Tar automatiskt över om Kitten TTS inte är installerat (eller för svenska svar när engelska `nano` används) – med `WordBoundary`-synkad läppsynk samt inställbar **Rate** och **Pitch**.
3. **Fallback 2 – Windows OneCore / SAPI:**
   - Alltid tillgänglig sista offline-fallback om internet saknas.

Slå på röstsvar i **🛡️ Voice & Safety** eller med `/tts on`, och provlyssna direkt med **🔊 Test Voice**!

- **Pratbubbla & chatt:**
  - **Med TTS på:** Pratbubblan visas **inte** när du pratar med Slime (hon läser upp svaret med läppsynk medan all text fortfarande syns i chattfönstret).
  - **Med TTS av:** Pratbubblan visas på **alla** svar, även när chattfönstret är öppet.
- **Event-baserad TTS:** När TTS är aktiverat läser Slime även upp händelsebaserade notiser (t.ex. kommande kalenderhändelser, GitHub CI-resultat, Slack-notiser, påminnelser, fokus-timer, bakgrundsjobb och kod/git-watchers) — men aldrig *Slime thoughts* (slumpmässigt idle-småprat) och aldrig så att pågående inspelning, AI-svar eller tal avbryts.

### B. Push-to-Talk (STT) & Adaptiv VAD – fungerar med alla chatt-providers
- **Global Push-to-Talk:** Tryck **`Ctrl+Alt+V`** i vilket fönster som helst (eller klicka **🎙️** i chatten) för att spela in direkt i minnet (inga temp-filer).
- **Adaptiv VAD & Barge-in:** Börjar du prata medan Slime pratar tystnar hon direkt (*barge-in*). Tystnad i början/slutet trimmas automatiskt, och med **Auto-stop** aktiverat skickas inspelningen automatiskt när du tystnar (~1,4 s).
- **Provider-oberoende STT** *(välj i **🛡️ Voice & Safety**)*:
  - **Auto** *(Lokal `whisper-cli.exe` → Groq Whisper gratis-tier → Gemini STT)* – transkriberar talet till text så du kan prata med **Claude, Ollama, DeepSeek, OpenAI och Gemini**.

### C. Crons, Bakgrundsjobb, Hybrid RAG & Säkerhet
- **Schemalagda jobb (Crons):**
  - Exempel: `/cron add weekdays 08:30 | Morning Briefing | Kolla min kalender, öppna PRs och dagens daily note`
  - Lista/ta bort: `/cron list` och `/cron del <id>`
- **Bakgrundsagenter:** `/bg <prompt>`, `/bg list`, `/bg show <id>`, `/bg cancel <id>`
- **Hybrid RAG & Modell-routing:** `/rag status`, `/rag reindex`, `/rag search <query>`, `/fast <prompt>`, `/smart <prompt>`, `/usage`
- **Säkerhet:** Alla API-nycklar och tokens krypteras automatiskt med **Windows DPAPI** (ingen kopia i `%TEMP%`). Lokala `git commit`, Slack-svar, PR-kommentarer och terminalkommandon (`run_command`) frågar alltid om ditt godkännande innan de körs.
