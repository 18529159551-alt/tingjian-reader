"""Change a phrase's pitch contour without stretching its timing."""
import numpy as np
import parselmouth
from parselmouth.praat import call


def shift_phrase(chunks, semitones, active):
    if not -12 <= semitones <= 12:
        raise ValueError("音色的音高配置超出范围")
    blocks = []
    for samples, rate in chunks:
        if not active():
            return
        blocks.append(samples)
    if not blocks or not active():
        return
    audio = np.concatenate(blocks)
    if len(audio) < rate * .05 or not audio.any():
        yield audio, rate
        return
    sound = parselmouth.Sound(audio, rate)
    manipulation = call(sound, "To Manipulation", .0075, 110, 520)
    tier = call(manipulation, "Extract pitch tier")
    if call(tier, "Get number of points") == 0:
        yield audio, rate
        return
    call(tier, "Multiply frequencies", 0, sound.duration, 2 ** (semitones / 12))
    call([tier, manipulation], "Replace pitch tier")
    shifted = call(manipulation, "Get resynthesis (overlap-add)").values[0]
    energy = np.linalg.norm(shifted)
    if energy:
        shifted *= min(np.linalg.norm(audio) / energy, 1 / np.max(np.abs(shifted)))
    if active():
        yield shifted.astype(np.float32), rate
