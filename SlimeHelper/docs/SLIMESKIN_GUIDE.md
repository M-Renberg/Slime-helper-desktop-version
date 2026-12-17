# 🎨 Creating Custom Slime Skins (`.slimeskin` Guide)

This walkthrough explains step by step how **anyone** can create, test, package, and share a custom skin for **SlimeHelper** — with zero coding or recompiling required!

> **In short:** A `.slimeskin` file is simply a standard **`.zip`** archive containing PNG images, a small `manifest.json` file, and (optionally) custom `.wav` sound effects.  
> Drag and drop it directly onto Slime on your desktop to install and activate it in under a second.

---

## 1. 3-Minute Quick Start (Your First Skin)

Want to get started right away? All you strictly need are **two files**: one image and a `manifest.json`.

### Step 1: Create a folder
Create a folder on your desktop, e.g. `my-skin`, with this layout:

```text
my-skin/
├── manifest.json
└── IDLE/
    └── 01.png
```

- **`IDLE/01.png`** is your character's default sprite (a PNG with a transparent background, e.g. `512×512` or `600×900` px).
- Any other emotion state (`ERROR`, `HURRAY`, `SLEEP`, etc.) that you leave out automatically falls back to `IDLE` — and the Slime engine still adds 60 FPS breathing, bounce, sway, and particles automatically!

### Step 2: Create `manifest.json`
Create a text file named `manifest.json` inside `my-skin/` and paste:

```json
{
  "id": "cyber-slime",
  "name": "Cyber Slime",
  "author": "Your Name",
  "version": "1.0.0",
  "description": "A neon cyberpunk skin for late-night coding sessions.",
  "greeting": "Neon systems online! Ready to ship some code?",
  "personaPrompt": "Occasionally speak with a light, playful cyberpunk flair."
}
```

### Step 3: Package as `.slimeskin`
1. Select `manifest.json` and the `IDLE` folder inside `my-skin/`.
2. Right-click → **Compress to → ZIP file** (on Windows).
3. Rename the file from `my-skin.zip` to **`cyber-slime.slimeskin`**.
   *(Tip: You can also zip the `my-skin/` folder itself — SlimeHelper automatically detects and strips a single wrapper folder inside the archive!)*

### Step 4: Install in 1 Second
Use any of these three methods:
- **Easiest:** Drag and drop `cyber-slime.slimeskin` **directly onto Slime** on your desktop!
- **Context menu:** Right-click Slime → **🎨 Skins → 📦 Import `.slimeskin`...**
- **Settings UI:** Open **Settings** → scroll to **Skin Manager** → click **📦 Import `.slimeskin`**.

User-installed skins are stored locally in:
```text
%LOCALAPPDATA%\SlimeHelper\Skins\<id>\
```

---

## 2. All Emotion States

The more state folders you include, the more expressive your skin becomes. Folder names are case-insensitive (e.g. `IDLE` or `idle`).

| Folder Name | When is it shown? | Priority |
| :--- | :--- | :---: |
| **`IDLE`** | Default state while hanging out on your desktop | **Required** |
| **`THINKING`** | While the AI is thinking, searching, or running tools | Recommended |
| **`HURRAY`** | Green builds, completed tasks, long-absence welcome back | Recommended |
| **`ERROR`** | Red builds, CI failures, compiler errors | Recommended |
| **`WARNING`** | Warnings, calendar alerts, approval prompts | Recommended |
| **`SLEEP`** | When you're AFK and Slime falls asleep (`Zzz...`) | Recommended |
| **`POKE`** | When you click/poke Slime | Recommended |
| **`STREAK`** | Focus hotstreaks, pep-talks, new test files | Nice to have |
| **`BREAK`** | Hourly break / stretch reminders | Nice to have |
| **`NOTES`** | Notes, calendar, GitHub, coding window reactions | Nice to have |
| **`CUTE`** | Startup greetings, music, meetings, friendly replies | Nice to have |
| **`FUNNY`** | Jokes, fun word triggers, distraction catches | Nice to have |
| **`ANNOYED`** | Swear triggers, poke spam, deleted files | Nice to have |
| **`SCARED`** | Window shaking or 5+ rapid pokes | Nice to have |
| **`TIRED`** | Late-night hours, high CPU, `TODO` triggers | Nice to have |
| **`DIRTY`** | Uncommitted Git changes, newly created files | Nice to have |
| **`PUSH`** | Local commits waiting to be pushed | Nice to have |
| **`BLINK`** | Simple blink frame (for flat 1-PNG skins) | Optional |

### Multi-Frame Animations (for Flat PNG Skins)
If you place multiple numbered PNGs inside a state folder — e.g. `IDLE/01.png`, `IDLE/02.png`, `IDLE/03.png` — SlimeHelper plays them in natural numeric order! In `IDLE`, frames automatically play in **ping-pong** order (`01 → 02 → 03 → 02 → 01`) for a smooth breathing loop.

---

## 3. Advanced: 2.5D Paper-Doll Skin (Eye-Tracking, Lip-Sync & Hair Sway)

Want **real-time lip-sync**, **mouse-tracking eyes**, **automatic blinking**, and **2.5D hair sway** (like the built-in `Girl` skin)?

Add a **`Layers/`** subfolder inside any state folder (you don't need duplicate flat PNGs in the state root when using `Layers/`):

```text
my-paperdoll-skin/
├── manifest.json
├── IDLE/
│   └── Layers/
│       ├── base.png          ← Required body/base layer
│       ├── eye-white.png     ← Sclera (rendered behind pupils)
│       ├── eyes.png          ← Pupils/iris (tracks cursor in IDLE!)
│       ├── eyes-blink.png    ← Closed eyes (blinks automatically)
│       ├── nose.png          ← Nose (optional)
│       ├── mouth-closed.png  ← Closed mouth (default)
│       ├── mouth-open.png    ← Open mouth (used for live TTS lip-sync!)
│       ├── mouth-smile.png   ← Smiling mouth (shown at high mood)
│       ├── eyebrows.png      ← Eyebrows
│       ├── hair-left.png     ← Left hair lock (sways softly)
│       ├── hair-mid.png      ← Bangs / center hair
│       ├── hair-right.png    ← Right hair lock (sways softly)
│       └── backhair.png      ← Back hair (rendered behind body)
└── Sounds/
    ├── Idle.wav
    ├── Poke.wav
    └── Warning.wav
```

### Key Art Rules for Paper-Doll Skins
1. **Use the exact same canvas size for every layer!**  
   If `base.png` is `1000×1500` px, then `eyes.png`, `mouth-open.png`, `hair-left.png`, etc. must also be `1000×1500` px with transparent backgrounds, exported from the same master file (Photoshop, Clip Studio, Krita, Procreate). That guarantees pixel-perfect alignment automatically!
2. **Only `base.png` is required inside `Layers/`** — every other layer is optional. For example, adding just `base.png`, `mouth-closed.png`, and `mouth-open.png` already gives you live lip-sync!
3. **Animated overlay effects:** Want looping sparkles, sweat drops, or glowing aura frames on top? Add numbered files like `sparkle_1.png`, `sparkle_2.png`, `sparkle_3.png` inside `Layers/` — the engine automatically discovers and animates the sequence.

### Complete List of Supported `Layers/` Filenames
You may also prefix names with `01_` (e.g. `01_base.png`):

- **Body & head:** `base`, `base-body`, `backhair` (`back-hair`), `base-legs` (`legs`), `base-chest` (`chest`), `head`
- **Arms:** `arm-left`, `arm-left-phone`, `arm-right`, `arm-right-throw-background`, `arm-right-throw`, `hand-right-throw`, `slime-right-throw`
- **Face:** `eye-white` (`sclera`), `eyes` (`eyes-open`, `pupils`), `eyes-blink` (`blink`), `nose`, `eyebrows`
- **Mouth (lip-sync):** `mouth-closed` (`mouth`), `mouth-open`, `mouth-smile`
- **Hair:** `hair-left`, `hair-mid`, `hair-right`
- **Effects:** `overlay`, any numbered sequence (`effect_1.png`, `effect_2.png`, …), or `slimemotion-1-1.png`

### Custom IDLE Animations (`IDLE/Layers/Animations/<name>/`)
Every skin can define its own self-contained IDLE mini-acts (sipping coffee, waving, tossing a ball, checking a phone, wagging a tail, etc.) with **zero C# code**!

Place each animation in its own subfolder inside `IDLE/Layers/Animations/` (singular `Animation/` is also supported):

```text
IDLE/
└── Layers/
    ├── base.png
    ├── eyes.png
    └── Animations/
        ├── coffee/
        │   ├── animation.json   ← optional declarative motion script
        │   ├── 01.png
        │   ├── 02.png
        │   └── 03.png
        └── toss-ball/
            ├── animation.json
            └── 01.png
```

While idle, Slime automatically rotates between your skin's animation folders every 8–15 seconds without repeating the same one back-to-back, and pauses smoothly whenever you interact or talk.

#### Optional Declarative Motion Script (`animation.json`)
To keep community skins 100% safe (no arbitrary executable scripts), each animation folder can include a declarative `animation.json`:

```json
{
  "fps": 6,
  "pingPong": true,
  "durationSec": 6,
  "hideLayers": ["arm-right"],
  "motion": {
    "type": "toss",
    "amplitudeX": 4,
    "amplitudeY": 28,
    "rotationDeg": 18,
    "speed": 1.6
  }
}
```

| Field | Default | Description |
| :--- | :---: | :--- |
| `fps` | `6` | Playback frame rate for numbered PNGs (`1`–`30`). |
| `pingPong` | `true` | Plays frames forward then backward (`01 → 02 → 03 → 02 → 01`). |
| `durationSec` | `6` | How long the mini-act runs (`1.5`–`30` seconds). |
| `hideLayers` | `[]` | Base layers to hide while this act plays (e.g. `["arm-left"]` or `["arm-right"]`). |
| `staticLayers` | `[]` | PNGs inside the animation folder that stay anchored in place behind the animated prop (e.g. an arm holding or tossing an object). |
| `motion.type` | `"none"` | One of **14** built-in 60 FPS motion presets (see table below). |
| `motion.amplitudeX` / `amplitudeY` | `0` / `12` | Horizontal and vertical travel in pixels. |
| `motion.rotationDeg` | `8` | Rotation angle in degrees (negative reverses `"spin"`). |
| `motion.scaleAmount` | `0.05` | Scale amplitude for `"pulse"` and `"bounce"` (`0.0`–`0.25`). |
| `motion.speed` | `1.5` | Speed multiplier (`0.1`–`10.0`). |

#### Available `motion.type` Presets (14)

| Preset | Motion Effect | Great For |
| :--- | :--- | :--- |
| `"none"` | No extra transform (frame-by-frame PNG playback only) | Hand-drawn sprite animations |
| `"bob"` | Smooth vertical bounce up and down | Floating pets, bobbing props |
| `"float"` | Gentle zero-gravity figure-8 drift | Halo, fairy, floating orb, ghost |
| `"sway"` | Pendulum rotation back and forth | Tail wag, plant leaf, sipping cup |
| `"toss"` | Parabolic throw arc with rotation | Tossing a slime ball, coin, or toy |
| `"tilt"` | Calm tilt with subtle vertical drift | Checking a phone or reading a book |
| `"pulse"` | Smooth breathing scale in and out | Magic aura, glowing core, heart |
| `"orbit"` | Circular / elliptical orbit (`amplitudeX` × `amplitudeY`) | Orbiting stars, drones, mini-slimes |
| `"spin"` | Continuous 360° rotation (`rotationDeg < 0` for counter-clockwise) | Spinning gear, pinwheel, magic rune |
| `"shake"` | Fast energetic jitter/vibration | Coffee jitters, shivering, excited prop |
| `"bounce"` | Elastic rubber-ball hop with subtle squash & stretch | Bouncing pet, energetic jump |
| `"slide"` | Smooth horizontal glide left and right | Sliding visor, hovering skateboard |
| `"wave"` | Friendly double-wave with brief resting beat | Waving hand, greeting gesture |
| `"nod"` | Rhythmic beat-nod (quick dip, smooth return) | Listening to music / headphones |

> **Note:** The built-in `Girl` skin's legacy layers (`arm-left-phone.png`, `arm-right-throw.png` + `slime-right-throw.png`, `slimemotion-1-1.png`) are completely opt-in and only activate if those exact files exist in your skin.

---

## 4. `manifest.json` Reference

Every field except `name` is optional — if `manifest.json` is omitted entirely, SlimeHelper automatically generates a default manifest from the archive filename.

```json
{
  "id": "cyber-slime",
  "name": "Cyber Slime",
  "author": "Mikko",
  "version": "1.0.0",
  "description": "Neon cyberpunk slime with custom sounds.",
  "scale": 1.0,
  "eyeScale": 1.0,
  "eyeOffsetX": 0.0,
  "eyeOffsetY": 0.0,
  "greeting": "Neon systems online! What are we building today?",
  "personaPrompt": "You are a playful cyberpunk slime who loves neon, synthwave, and clean code.",
  "sounds": {
    "Idle.wav": "Sounds/custom_idle.wav",
    "Poke.wav": "Sounds/custom_poke.wav",
    "Warning.wav": "Sounds/custom_warn.wav"
  }
}
```

| Field | Type | Description |
| :--- | :--- | :--- |
| `id` | `string` | Unique folder ID (`a-z`, `0-9`, `-`, `_` only). Auto-generated from `name` if omitted. |
| `name` | `string` | Display name shown in the **Skins** menu and **Skin Manager**. |
| `author` | `string` | Creator name or handle (defaults to `"Community"`). |
| `version` | `string` | Version string, e.g. `"1.0.0"`. |
| `description` | `string` | Short description of the skin. |
| `greeting` | `string?` | Optional custom greeting spoken/shown when switching to this skin. |
| `personaPrompt` | `string?` | Optional extra personality instruction automatically appended to the AI system prompt while this skin is active! |
| `sounds` | `object?` | Optional map from sound names (`Idle.wav`, `Poke.wav`, `Warning.wav`) to relative paths inside the skin folder. |
| `scale` / `eyeScale` / `eyeOffsetX` / `eyeOffsetY` | `number` | Optional scale and eye-anchor metadata (defaults to `1.0` / `0.0`). |

---

## 5. Custom Sound Effects (Optional)

SlimeHelper uses three core sound cues:
- **`Idle.wav`** — happy/calm chime (green builds, completed replies)
- **`Poke.wav`** — soft pop/poke sound (clicks, breaks, notifications)
- **`Warning.wav`** — alert sound (CI failures, approval prompts, window shake)

Simply place your own `.wav` files in a `Sounds/` folder inside the skin (`Sounds/Idle.wav`, `Sounds/Poke.wav`, `Sounds/Warning.wav`) — or map custom filenames under `"sounds"` in `manifest.json`. Any sound you omit automatically falls back to SlimeHelper's built-in sound!

---

## 6. Exporting & Sharing an Existing Skin as a Template

Want to start from a built-in skin (`Default`, `Green`, `Pink`, or `Girl`) as a template?
1. Open **Settings** → **Skin Manager**.
2. Select the skin from the dropdown.
3. Click **📤 Export Selected** and save the `.slimeskin` file.
4. Rename the copy to `.zip`, unzip it, swap in your own art/sounds, update `id` and `name` in `manifest.json`, zip it back up, and rename it to `.slimeskin`!

---

## 7. Security Rules & Troubleshooting

To keep downloading community skins safe, the importer enforces strict checks:
- **Size limits:** Max 300 MB (compressed and uncompressed) and max 1,000 files per archive (enough for full high-res multi-state Paper-Doll skins).
- **Allowed file types:** Only `.png`, `.jpg`, `.jpeg`, `.wav`, `.json`, `.txt`, `.md`. Executable or script files (`.exe`, `.dll`, `.ps1`, `.bat`, etc.) are silently ignored.
- **Zip-Slip protection:** Archives attempting path traversal outside the skin folder (`../`) are rejected immediately.

### Common Issues
- ***"Archive did not contain any valid state PNGs"***  
  Make sure your archive has at least one state folder containing PNGs, such as `IDLE/01.png` or `IDLE/Layers/base.png` (not loose PNGs in the archive root).
- ***"Eyes or mouth are misaligned in Paper-Doll mode"***  
  Ensure every PNG in `Layers/` is exported at the exact same pixel dimensions with *"Trim transparent pixels"* turned **off**.
- ***"My manual edits to an installed custom skin aren't showing up"***  
  Open **Settings → Skin Manager → 📁 Open Skins Folder** to edit files directly, then click **Apply Skin** to reload images and sounds.
