"""Render the two optional bilingual profiles one checked breath group at a time."""
from dataclasses import replace
from pathlib import Path
import json

import numpy as np
import soundfile as sf

from engine import ROOT
from long_read import LongRead
from reading_plan import plan


class BilingualRead(LongRead):
    @classmethod
    def for_profile(cls, engine, profile):
        stem = Path(profile.get("audio") or "").stem
        path = ROOT / "state/voices/双语参照" / (stem + ".json")
        if not path.is_file():
            return None
        key = (path, path.stat().st_mtime_ns)
        if getattr(engine, "_bilingual_key", None) != key:
            config = json.loads(path.read_text(encoding="utf-8-sig"))
            if config["profileAudio"] != profile.get("audio"):
                return None
            engine._bilingual = cls(engine, config)
            engine._bilingual_key = key
        return engine._bilingual

    def __init__(self, engine, config):
        super().__init__(engine, config)
        import torch
        from readback import Readback
        if not hasattr(engine, "_readback"):
            engine._readback = Readback()
        self.readback = engine._readback
        wave, rate = sf.read(ROOT / config["englishAudio"], dtype="float32")
        with torch.inference_mode():
            self.english_prompt = engine.model.create_voice_clone_prompt(
                ref_audio=(wave, rate), ref_text=config["englishText"], x_vector_only_mode=False)

    def score(self, audio, text, language):
        import parselmouth
        if len(audio) < self.rate * .12 or not np.isfinite(audio).all() or np.std(audio) < .001:
            return float("inf"), False
        contour = parselmouth.Sound(audio, self.rate).to_pitch(
            time_step=.01, pitch_floor=60, pitch_ceiling=550).selected_array["frequency"]
        voiced = contour[contour > 0]
        if not len(voiced):
            return float("inf"), False
        sims = [float(self.embedding(w) @ self.target) for w in self.windows(audio) if np.std(w) > .003]
        if not sims:
            return float("inf"), False
        err = self.readback.error(audio, self.rate, text, language)
        steps = 12 * np.log2(voiced / self.target_pitch)
        offset = abs(float(np.median(steps)))
        extreme = float(np.mean((steps < -6) | (steps > 7)))
        # A low stretch in the middle must still count even in a mostly good sentence.
        low = ((contour > 0) & (contour < self.target_pitch * .67)).astype(np.float32)
        sustained_low = len(low) >= 35 and np.convolve(low, np.ones(35), mode="valid").max() >= 27
        worst = min(sims)
        loss = (1 - worst) + .0018 * offset + .055 * extreme + .065 * min(err, 1.) + .06 * sustained_low
        limit = .973 if language == "English" else .981
        # Short titles have fewer phonemes from which to estimate the speaker.
        if len(audio) < self.rate * 1.75:
            limit -= .012
        clean = worst >= limit and err <= .035 and offset < 2 and extreme < .035 and not sustained_low
        return loss, clean

    def chunks(self, text, profile, language, pause, active):
        engine = self.engine
        engine.prepare(profile)
        best = None
        best_loss = float("inf")
        for attempt in range(3):
            if not active():
                return
            prompt = engine.prompt
            if language == "English" and attempt == 1:
                prompt = [replace(self.english_prompt[0], ref_spk_embedding=prompt[0].ref_spk_embedding)]
            blocks = []
            for wave, rate in engine.chunks(text, profile, language=language, prompt=prompt,
                                            temperature=(.8, .76, .85)[attempt]):
                if not active():
                    return
                if rate != self.rate:
                    raise ValueError("双语朗读参照与输出的采样率不同")
                blocks.append(wave)
            if not blocks or not active():
                return
            candidate = np.concatenate(blocks)
            loss, clean = self.score(candidate, text, language)
            if clean or loss < best_loss:
                best, best_loss = candidate, loss
            if clean:
                break
        if best is None:
            raise RuntimeError("没有合成可辨识的语音，请重新朗读这一段。")
        # Keep the generated release at the end of the word. Add only the silence
        # still needed for the sentence/heading boundary at normal playback speed.
        if pause:
            audible = np.flatnonzero(np.abs(best) > .003)
            tail = len(best) - int(audible[-1]) - 1 if len(audible) else 0
            missing = max(0, round(pause * self.rate) - tail)
            if missing:
                best = np.pad(best, (0, missing))
        for i in range(0, len(best), self.rate // 2):
            if not active():
                return
            yield best[i:i + self.rate // 2], self.rate

    def parts(self, text, profile, active):
        for part, language, pause in plan(text):
            if not active():
                return
            if any(ch.isalnum() for ch in part):
                yield self.chunks(part, profile, language, pause, active)
