"""
Persistent, lightweight Kitten TTS 2 Tiny worker for SlimeHelper.
Keeps the ~17 MB int8 ONNX model warm in memory and serves JSON-line requests over stdin/stdout:
  Request:  {"text": "Hello!", "voice": "Serena", "speed": 1.0}
  Response: {"ok": true, "wav_b64": "<base64-encoded 16-bit PCM WAV>"}

Runs 100% on ONNX Runtime CPU with zero PyTorch or transformers required.
"""

import base64
import io
import json
import os
import re
import sys
import wave


def install_lightweight_oov_fallback():
    """
    Replaces kittenml's torch/BART OOV fallback with a zero-PyTorch CMUdict + espeak fallback
    when torch is not installed, keeping Kitten TTS 2 Tiny 100% ONNX CPU-only.
    """
    try:
        import torch  # noqa: F401
        return
    except ImportError:
        pass

    from kittenml.kittentts2_tiny.frontend import english as en_mod

    orig_cls = en_mod.Fallback

    class CpuOnlyFallback(orig_cls):
        def __init__(self, model_dir: str, cmu_lexicon: str):
            with open(cmu_lexicon, encoding="utf-8") as f:
                self.cmu = json.load(f)
            self._pieces = re.compile(r"(\d+)|([A-Za-z'\-\.]+)|(.)", re.S)
            self._memo = {}
            self.used = []
            self.skipped = []
            self._espeak = None
            try:
                from kittenml.kittentts2_tiny.frontend.espeak import EspeakFallback
                self._espeak = EspeakFallback(british=False)
            except Exception:
                pass

        def _bart(self, word: str) -> str:
            if word not in self._memo:
                ph = ""
                if self._espeak is not None:
                    try:
                        class _Tok:
                            def __init__(self, t):
                                self.text = t
                        res, _ = self._espeak(_Tok(word))
                        if res:
                            ph = res.strip()
                    except Exception:
                        ph = ""
                self._memo[word] = ph
            return self._memo[word]

        def __call__(self, token):
            ps, rating = super().__call__(token)
            # Never return None for phonemes: misaki 0.7.4 concatenates t.phonemes + t.whitespace
            if ps is None:
                return "", self.RATING
            return ps, rating

    en_mod.Fallback = CpuOnlyFallback


def float_to_pcm16_wav_bytes(audio_array, sample_rate: int = 24000) -> bytes:
    import numpy as np

    arr = np.asarray(audio_array, dtype=np.float32).flatten()
    arr = np.clip(arr, -1.0, 1.0)
    pcm16 = (arr * 32767.0).astype(np.int16)

    buf = io.BytesIO()
    with wave.open(buf, "wb") as wf:
        wf.setnchannels(1)
        wf.setsampwidth(2)
        wf.setframerate(int(sample_rate))
        wf.writeframes(pcm16.tobytes())
    return buf.getvalue()


def main():
    # Keep protocol JSON strictly on original stdout; redirect any library logs/progress bars to stderr
    if hasattr(sys.stdin, "reconfigure"):
        sys.stdin.reconfigure(encoding="utf-8-sig", errors="replace")
    proto_out = sys.stdout
    sys.stdout = sys.stderr
    os.environ.setdefault("HF_HUB_DISABLE_PROGRESS_BARS", "1")
    os.environ.setdefault("HF_HUB_DISABLE_XET", "1")
    os.environ.setdefault("TOKENIZERS_PARALLELISM", "false")

    def send_json(obj):
        proto_out.write(json.dumps(obj) + "\n")
        proto_out.flush()

    model_id = sys.argv[1] if len(sys.argv) > 1 and sys.argv[1].strip() else "KittenML/kitten-tts-2-nano"
    try:
        install_lightweight_oov_fallback()
        from kittenml import KittenTTS2Tiny

        tts = KittenTTS2Tiny(model_id, backend="onnx")
        sample_rate = getattr(tts, "sample_rate", 24000)
        # Pre-warm spaCy/Misaki/ONNX frontend during startup so the first sentence never hits a synthesis timeout
        try:
            _ = tts.generate("Hi.", voice="Serena", speed=1.0)
        except Exception:
            pass
        send_json({"ready": True, "model": model_id, "sample_rate": sample_rate})
    except Exception as ex:
        send_json({"ready": False, "error": str(ex)})
        return

    for raw_line in sys.stdin:
        line = raw_line.lstrip("\ufeff").strip()
        if not line:
            continue
        try:
            req = json.loads(line)
            if req.get("cmd") == "quit":
                break
            text = (req.get("text") or "").strip()
            voice = (req.get("voice") or "Serena").strip()
            speed = float(req.get("speed") or 1.0)
            if not text:
                send_json({"ok": False, "error": "Empty text"})
                continue

            audio = tts.generate(text, voice=voice, speed=speed)
            wav_bytes = float_to_pcm16_wav_bytes(audio, sample_rate)
            b64 = base64.b64encode(wav_bytes).decode("ascii")
            send_json({"ok": True, "wav_b64": b64})
        except Exception as ex:
            send_json({"ok": False, "error": str(ex)})


if __name__ == "__main__":
    main()
