# SlimeHelper

**A local-first Windows desktop companion and proactive AI developer assistant built with .NET 10 and WPF.**

SlimeHelper combines an animated 2.5D Paper-Doll avatar with a full local developer workflow: portable `.slimeskin` packages, a 100% free CPU voice stack with real-time lip-sync, an `Alt+Space` Quick Command Bar with Context-on-Cursor, full WSL and GitHub integration, an Agent Control Tower for Claude Code and Antigravity hooks, MCP 2.0, local SQLite Hybrid RAG, and Human-in-the-Loop security.

| Stack | Runtime | Storage | Verification |
| :--- | :--- | :--- | :--- |
| `.NET 10` / `WPF` (Windows) | Native desktop (no Electron) | Local SQLite (`winsqlite3.dll`, WAL + `FTS5`) | `115` automated xUnit tests |

---

## Key Capabilities

### Avatar, Portable Skins & Personality
- **2.5D Paper-Doll Engine:** Proximity eye-tracking, automatic blinking, 60 FPS breathing, hair parallax, and real-time lip-sync driven by live audio RMS amplitude and word-boundary timestamps.
- **Portable `.slimeskin` Format & Skin Manager:** Drag-and-drop any `.slimeskin` (ZIP + `manifest.json`) directly onto Slime to install and activate it, or manage/export skins from **Settings -> Skin Manager**.
- **Self-Contained Custom IDLE Animations:** Skins can define independent mini-acts in `IDLE/Layers/Animations/<name>/` with `staticLayers`, `hideLayers`, and **14 declarative `animation.json` motion presets** (`none`, `bob`, `float`, `sway`, `toss`, `tilt`, `pulse`, `orbit`, `spin`, `shake`, `bounce`, `slide`, `wave`, `nod`) — see [SLIMESKIN_GUIDE.md](docs/SLIMESKIN_GUIDE.md).
- **Proactive Companion Behavior:** Dynamic startup greetings (day, time of day, absence duration), 3-tier focus hotstreak pep-talks, same-day-only spontaneous calendar alerts, full anti-repeat response pools, and optional dynamic AI reactions for window switches and hourly breaks (protected by Privacy Guard with instant local fallback).

### Speed & Ambient Desktop Context
- **Global Quick Command Bar (`Alt+Space`):** Frameless Raycast/Spotlight-style launcher with `<50 ms` open time, supporting `/note`, `/remind`, `/screen`, `/brief`, `/skill`, `/ask`, inline replies, and one-click **Continue in Chat**.
- **Context-on-Cursor:** Automatically captures the active window and selected text before the Quick Bar opens using Windows UI Automation (`TextPattern`), with a clipboard-preserving fallback that never sends `Ctrl+C` to terminal processes and never overwrites copied images or files.
- **Local Activity Timeline & Opt-In OCR (`/timeline`):** Tracks active desktop sessions in shared local SQLite (`slime.db`) with optional local `Windows.Media.Ocr`, 30-day retention, and built-in Privacy Guard exclusions.

### 100% Free Voice Stack (TTS, STT & VAD)
- **Primary TTS:** Local **Kitten TTS 2 Tiny** (`KittenML/kitten-tts-2-nano`, `Serena`, ~17 MB `int8` ONNX running on CPU with zero GPU/PyTorch required), silently pre-warmed at startup with live 30 ms RMS lip-sync.
- **Fallback 1:** **Microsoft Edge Neural TTS** (`en-US-AvaMultilingualNeural`, `sv-SE-SofieNeural`, etc., 0 MB disk, 0% local CPU) with `WordBoundary` lip-sync.
- **Fallback 2:** Built-in **Windows OneCore / SAPI** for guaranteed offline playback.
- **Global Push-to-Talk (`Mouse 5` Forward / `Win+Alt+V`):** In-memory Win32 `waveIn` recording, adaptive C# VAD (silence trimming, auto-stop, barge-in), and provider-independent STT (local `whisper-cli.exe`, Groq Whisper, or Gemini STT) unified under a single **System Language** setting.

### Developer Workflow, WSL & Agent Control Tower
- **BYO LLM & Hybrid Model Routing:** Supports Gemini, Claude, OpenAI, OpenRouter, DeepSeek, Groq, and local Ollama/LM Studio, with automatic Fast/Smart routing (`/fast`, `/smart`) and token/cost tracking (`/usage`).
- **Full WSL Integration (`/wsl`):** Auto-discovers installed WSL distros (`\\wsl.localhost\<distro>\home\*`), supports file search and edits across Windows and Linux, executes Git and terminal commands natively inside WSL via `wsl.exe`, and resolves GitHub repos and `gh auth token` directly from WSL.
- **Agent Control Tower (`/hooks` & `slime hook`):** Local Windows Named Pipe bridge (`SlimeHelper_AgentHookHub`) for official **Claude Code** and **Antigravity/Gemini** hooks. Announces agent completion and notifications via speech bubble and TTS, and gates `PermissionRequest` hooks through a strict destructive/chaining denylist, optional safe-command whitelist, and Human-in-the-Loop approval.
- **Ecosystem & Automation:** **MCP 2.0** (`stdio` with DPAPI-protected `Env` + Streamable HTTP/SSE, `resources`, and `prompts`), Markdown Skills, event-driven automation rules (`/rules`), parallel read-only tool execution, background agent jobs (`/bg`), Google Calendar, **Gmail REST v1 (`/gmail`)**, GitHub Actions/PR diagnostics, Slack, Obsidian, and a **Discord mobile bridge** with interactive remote Approve/Decline buttons.
- **Memory & Hybrid RAG (`/rag`, `/compact`):** Shared local SQLite (`slime.db`) combining `FTS5` BM25, binary `float32` SIMD cosine similarity (`Vector<float>`), and Reciprocal Rank Fusion across `SlimeMemory` and Obsidian, paired with automatic background thread compaction.
- **Security & Trust:** All API keys and tokens are encrypted at rest with **Windows DPAPI**, single-instance `Mutex` prevents conflicting instances, visual tool cards and color-coded line diffs (`ApprovalDiffDialog`) precede every file write or sensitive command, and Privacy Guard blocks banking/incognito/password-manager windows while redacting secrets.

---

## Quick Start

### 1. Build & Test
```powershell
dotnet build SlimeHelper.csproj
dotnet test SlimeHelper.Tests\SlimeHelper.Tests.csproj
```

### 2. Optional: Enable Local Kitten TTS 2 Tiny (CPU-Only, ~17 MB)
Requires Python 3.10+ (no PyTorch or GPU required):
```powershell
pip install --no-deps kittenml misaki num2words
pip install onnxruntime huggingface_hub phonemizer soundfile espeakng_loader spacy regex docopt
python -m spacy download en_core_web_sm
```
Open `/settings` -> **Voice & Safety**, check **Enable Voice TTS**, and click **Test Voice**.  
If Kitten TTS is not installed, SlimeHelper automatically falls back to **Microsoft Edge Neural** and then **Windows SAPI**.

### 3. Optional: Connect Claude Code Hooks (Agent Control Tower)
Run `/hooks` in SlimeHelper chat to view live status and copy the ready-to-paste `~/.claude/settings.json` snippet using `slime hook --agent claude`.

---

## Common Slash Commands

| Command | Description |
| :--- | :--- |
| `/settings` | Open the Settings & Setup Wizard (AI Brain, Integrations, Voice & Safety, Skin Manager, MCP & Skills) |
| `/brief` | Generate a daily briefing (calendar, reminders, priorities) |
| `/hooks` | View Agent Control Tower status, recent external agent events, and Claude Code hook setup |
| `/wsl` | Inspect detected WSL distros and search Linux repositories |
| `/rules` | List or manage event-driven automation rules ("If This Then Slime") |
| `/timeline` | Query local activity timeline sessions and optional OCR history |
| `/gmail` | Search, read, or draft emails via Gmail REST API v1 |
| `/rag`, `/compact` | Inspect Hybrid RAG index or manually compact conversation history |
| `/fast`, `/smart`, `/usage` | Override model routing tier or view token/cost usage |
| `/bg` | Run or inspect asynchronous background agent jobs |

---

## Documentation

- **[SlimeSkin Creation Guide](docs/SLIMESKIN_GUIDE.md)** — Complete walkthrough for creating, animating (`Layers/Animations` + 14 motion presets), packaging, and sharing `.slimeskin` packages.
- **[Setup & Integrations Guide](docs/SETUP_GUIDE.md)** — Configuring AI providers, GitHub, Discord Mobile Bridge, Slack, Obsidian, MCP 2.0, and voice.
- **[Roadmap](docs/ROADMAP.md)** & **[Completed Phases (Phases 1–13)](docs/COMPLETED_ROADMAP.md)** — Remaining goals and full history of shipped features.
- **[Paper-Doll Guide](docs/PAPERDOLL_GUIDE.md)** — Detailed 2.5D layer structure reference.
