"""Screen long-form synthesis against an approved short reading before playback."""
import json
from pathlib import Path
import re
import time

import numpy as np
import soundfile as sf
from engine import ROOT, phrases


class LongRead:
    def __init__(self, engine, config):
        self.engine = engine
        audio, self.rate = sf.read(ROOT / config["audio"], dtype="float32")
        self.target = self.embedding(audio)
        self.target_pitch = self.pitch(audio)
        self.target_speed = self.chinese_count(config["text"]) / (len(audio) / self.rate)
        windows = self.windows(audio)
        reference_scores = [float(self.embedding(w) @ self.target) for w in windows]
        self.floor = float(np.quantile(reference_scores, .1)) - .006

    @staticmethod
    def for_text(engine, text, profile):
        if len(text.strip()) <= 40 or not profile.get("audio"):
            return None
        path = ROOT / "state/voices/朗读参照" / (Path(profile["audio"]).stem + ".json")
        if not path.is_file():
            return None
        key = (path, path.stat().st_mtime_ns)
        if getattr(engine, "_reading_key", None) != key:
            config = json.loads(path.read_text(encoding="utf-8-sig"))
            if config.get("profileAudio") != profile["audio"]:
                return None
            engine._reading = LongRead(engine, config)
            engine._reading_key = key
        return engine._reading

    def embedding(self, audio):
        import torch
        with torch.inference_mode():
            tensor = self.engine.model.model.extract_speaker_embedding(audio=audio, sr=self.rate)
        vector = tensor.float().cpu().numpy().ravel()
        return vector / max(np.linalg.norm(vector), 1e-8)

    def pitch(self, audio):
        import parselmouth
        frequency = parselmouth.Sound(audio, self.rate).to_pitch(
            pitch_floor=100, pitch_ceiling=530).selected_array["frequency"]
        voiced = frequency[frequency > 0]
        return float(np.median(voiced)) if len(voiced) else None

    @staticmethod
    def chinese_count(text):
        return len(re.findall(r"[\u3400-\u9fff]", text))

    def windows(self, audio):
        size = 2 * self.rate
        if len(audio) <= size:
            return [audio]
        starts = list(range(0, len(audio) - size + 1, self.rate))
        if starts[-1] != len(audio) - size:
            starts.append(len(audio) - size)
        return [audio[i:i + size] for i in starts]

    def loss(self, audio, text):
        windows = [w for w in self.windows(audio) if np.std(w) > .004]
        if not windows:
            return float("inf")
        similarities = [float(self.embedding(w) @ self.target) for w in windows]
        loss = max(0., self.floor - min(similarities))
        local_pitch = [self.pitch(w) for w in windows]
        if self.target_pitch:
            deviations = [abs(12 * np.log2(p / self.target_pitch)) for p in local_pitch if p]
            loss += .004 * max(0., max(deviations, default=0.) - 2.5)
        count = self.chinese_count(text)
        if count >= 8 and count >= .75 * sum(ch.isalnum() for ch in text):
            speed = count / (len(audio) / self.rate)
            loss += .025 * max(0., abs(np.log(speed / self.target_speed)) - np.log(1.23))
        return loss

    def chunks(self, part, profile, active, headroom):
        best, best_loss = None, float("inf")
        for _ in range(3):
            started = time.monotonic()
            blocks = []
            for audio, rate in self.engine.chunks(part, profile):
                if not active():
                    return
                blocks.append(audio)
            if not blocks or not active():
                return
            candidate = np.concatenate(blocks)
            if rate != self.rate:
                raise ValueError("朗读参照和模型采样率不一致")
            if len(candidate) < self.rate * .5:
                yield candidate, rate
                return
            loss = self.loss(candidate, part)
            if best is None or loss < best_loss:
                best, best_loss = candidate, loss
            if best_loss <= .001 or headroom() < (time.monotonic() - started) * 1.2 + .35:
                break
        for i in range(0, len(best), self.rate // 2):
            if not active():
                return
            yield best[i:i + self.rate // 2], self.rate


def reading_parts(engine, text, profile, active, speed=1.):
    from bilingual_read import BilingualRead
    bilingual = BilingualRead.for_profile(engine, profile)
    if bilingual is not None:
        yield from bilingual.parts(text, profile, active)
        return
    guard = LongRead.for_text(engine, text, profile)
    if guard is None:
        for part in phrases(text):
            if not active():
                return
            yield engine.chunks(part, profile)
        return
    play_until = 0.
    def headroom():
        return play_until - time.monotonic()

    def track(stream):
        nonlocal play_until
        for audio, rate in stream:
            if not active():
                return
            play_until = max(play_until, time.monotonic()) + len(audio) / (rate * speed)
            yield audio, rate

    def planned_parts():
        for part in phrases(text, continuation_limit=30):
            if profile.get("pitchSemitones") and headroom() < 2 and len(part) > 20:
                # Pitch processing buffers a phrase. Use its first natural pause
                # while the audio device has little material queued.
                pause = re.search(r"(?<=.{6})[，,：:]", part)
                if pause and len(part) - pause.end() >= 7:
                    yield part[:pause.end()]
                    yield part[pause.end():]
                    continue
            yield part

    for part in planned_parts():
        if not active():
            return
        if headroom() > .45 + .115 * len(part):
            yield track(guard.chunks(part, profile, active, headroom))
        else:
            yield track(engine.chunks(part, profile))


def buffer_opening(chunks, seconds, active):
    """Keep existing PCM intact while building a small lead for phrase-based pitch processing."""
    from itertools import chain
    pending = []
    duration = 0.
    for block, rate in chunks:
        if not active():
            return
        pending.append((block, rate))
        duration += len(block) / rate
        if duration >= seconds:
            break
    for block, rate in chain(pending, chunks):
        if not active():
            return
        yield block, rate
