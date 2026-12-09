# SlimeHelper

**SlimeHelper** är en lokal Windows-skrivbordskompis och proaktiv AI-utvecklarassistent byggd i **.NET 10 / WPF** – med 2.5D Paper-Doll-animationer, röststöd med realtids-läppsynk, MCP 2.0, Hybrid RAG, parallella verktyg och stark lokal säkerhet.

---

## Funktioner i korthet

- **2.5D Paper-Doll-karaktär:** Eye-tracking i närhetszon, hårparallax, andningslager, idle-animationer och **realtids-läppsynk** styrd av ljudamplitud och ord-tidstämplar ([SLIME_PAPERDOLL_ROADMAP.md](docs/SLIME_PAPERDOLL_ROADMAP.md)).
- **100 % gratis röst-stack (TTS + STT + VAD):**
  - **Huvudröst:** Lokal **Kitten TTS 2 Tiny** (`KittenML/kitten-tts-2-nano`, `Serena`, ~17 MB `int8` ONNX, 3× realtid på CPU utan GPU) med live 30 ms RMS-läppsynk.
  - **Fallback 1:** **Microsoft Edge Neural TTS** (`en-US-AvaMultilingualNeural`, `sv-SE-SofieNeural` m.fl., 0 MB, 0 % CPU) med `WordBoundary`-läppsynk.
  - **Fallback 2:** Inbyggd **Windows OneCore / SAPI** (alltid offline-säker).
  - **Universell Push-to-Talk (`Ctrl+Alt+V` / 🎙️):** Win32 `waveIn` direkt i minnet + adaptiv C# VAD (tystnadstrimning, valfritt auto-stopp och *barge-in*) + provider-oberoende STT (Lokal `whisper-cli.exe`, gratis Groq Whisper eller Gemini STT) – fungerar med **alla** chatt-LLM:er.
- **BYO LLM & Hybrid Modell-routing:** Stöder Gemini, Claude, OpenAI, OpenRouter, DeepSeek och lokal Ollama, med automatisk Fast/Smart-routing (`/fast`, `/smart`) och token-/kostnadsspårning (`/usage`).
- **Agentkraft & Ekosystem:** 35+ inbyggda verktyg (Git, kodredigering, Google Calendar, GitHub, Slack, Obsidian, webbsökning), **MCP 2.0** (`stdio` med `Env` + fjärr-**Streamable HTTP/SSE**, `resources` och `prompts`), on-demand Skills, **parallella read-only-verktyg** och **bakgrundsagenter** (`/bg`, schemalagda Crons).
- **Smart minne:** **Hybrid RAG** (BM25 + SIMD `Vector<float>` + RRF över `SlimeMemory` och Obsidian) samt automatisk LLM-komprimering av trådar och minnesextraktion (`/compact`, `/rag`).
- **Säkerhet & Integritet:** Alla API-nycklar och tokens krypteras lokalt med **Windows DPAPI**, och alla känsliga åtgärder (`git commit`, terminal, Slack, GitHub PR-kommentarer, kalender, externa MCP-verktyg) skyddas av Human-in-the-Loop-bekräftelse.

---

## Snabbstart

### 1. Bygg & testa
```powershell
dotnet build SlimeHelper.csproj
dotnet test SlimeHelper.Tests\SlimeHelper.Tests.csproj
```

### 2. Aktivera lokal Kitten TTS 2 Tiny (`Serena`, ~17 MB, CPU-only)
För att köra den lokala huvudrösten utan PyTorch (kräver Python 3.10+):
```powershell
pip install --no-deps kittenml
pip install onnxruntime huggingface_hub phonemizer soundfile espeakng_loader
```
Öppna sedan `/settings` → **🛡️ Voice & Safety** i Slime, kryssa i **Enable Voice TTS** och klicka **🔊 Test Voice**.  
*(Om Kitten TTS inte är installerat faller Slime automatiskt och sömlöst över till **Microsoft Edge Neural (`Ava Multilingual`)** och därefter **Windows SAPI**.)*

---

## Dokumentation

- **[Setup & Integrationsguide](docs/SETUP_GUIDE.md)** – AI Brain, GitHub, Discord Mobile Bridge, Slack, Obsidian, MCP 2.0 och full röst-setup.
- **[Utvecklingsroadmap & Prioriteringslista](docs/ROADMAP.md)** – Faser, arkitekturval och kommande funktioner.
- **[Paper-Doll Guide](docs/PAPERDOLL_GUIDE.md)** & **[Paper-Doll Roadmap](docs/SLIME_PAPERDOLL_ROADMAP.md)** – Lagerstruktur och skins.
