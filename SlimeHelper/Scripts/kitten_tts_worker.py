"""
Persistent, lightweight Kitten TTS 2 Tiny worker for SlimeHelper.
Keeps the ~17 MB int8 ONNX model warm in memory and serves JSON-line requests over stdin/stdout:
  Request:  {"text": "Hello!", "voice": "Serena", "speed": 1.0}
  Response: {"ok": true, "wav_b64": "<base64-encoded 16-bit PCM WAV>"}

Install minimal CPU-only dependencies (no PyTorch required):
  pip install --no-deps kittenml onnxruntime espeakng_loader phonemizer soundfile numpy huggingface_hub
"""

import base64
import io
import json
import sys
import wave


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
    model_id = sys.argv[1] if len(sys.argv) > 1 and sys.argv[1].strip() else "KittenML/kitten-tts-2-nano"
    try:
        from kittenml import KittenTTS
        tts = KittenTTS(model_id)
        sample_rate = getattr(tts, "sample_rate", 24000)
        sys.stdout.write(json.dumps({"ready": True, "model": model_id, "sample_rate": sample_rate}) + "\n")
        sys.stdout.flush()
    except Exception as ex:
        sys.stdout.write(json.dumps({"ready": False, "error": str(ex)}) + "\n")
        sys.stdout.flush()
        return

    for raw_line in sys.stdin:
        line = raw_line.strip()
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
                sys.stdout.write(json.dumps({"ok": False, "error": "Empty text"}) + "\n")
                sys.stdout.flush()
                continue

            audio = tts.generate(text, voice=voice, speed=speed)
            wav_bytes = float_to_pcm16_wav_bytes(audio, sample_rate)
            b64 = base64.b64encode(wav_bytes).decode("ascii")
            sys.stdout.write(json.dumps({"ok": True, "wav_b64": b64}) + "\n")
            sys.stdout.flush()
        except Exception as ex:
            sys.stdout.write(json.dumps({"ok": False, "error": str(ex)}) + "\n")
            sys.stdout.flush()


if __name__ == "__main__":
    main()
