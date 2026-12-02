"""Rank English and Mandarin TTS candidates with a local SenseVoice CPU pass."""
import ctypes
import itertools
import math
import os
from pathlib import Path
import re
import unicodedata

import numpy as np
import onnxruntime as ort
from scipy.fft import rfft
from scipy.signal import resample_poly


ASSETS = Path(__file__).resolve().parents[1] / "runtime/SenseVoice"
LANGUAGES = {"english": "en", "en": "en", "chinese": "zh", "zh": "zh"}


def english_words(text, acronyms):
    text = unicodedata.normalize("NFKC", text).casefold().replace("’", "'")
    for acronym in acronyms:
        # Match the written abbreviation, spelled letters, or a dotted initialism.
        pattern = r"\b" + r"[.\s]*".join(acronym) + r"\b"
        text = re.sub(pattern, acronym, text)
    for contraction, expanded in (("can't", "cannot"), ("won't", "will not"), ("shan't", "shall not")):
        text = re.sub(r"\b" + contraction + r"\b", expanded, text)
    text = re.sub(r"\bcannot\b", "can not", text)
    text = re.sub(r"(?<=\w)n't\b", " not", text)
    text = re.sub(r"\b(he|she|it|that|there|here|what|where|who|how)'s\b", r"\1 is", text)
    text = re.sub(r"\blet's\b", "let us", text)
    suffixes = {"m": "am", "re": "are", "ve": "have", "ll": "will", "d": "would"}
    text = re.sub(r"(?<=\w)'(m|re|ve|ll|d)\b", lambda m: " " + suffixes[m[1]], text)
    text = re.sub(r"(?<=\w)'(?=\w)", "", text)
    return re.findall(r"[a-z0-9]+|[^\W_a-z0-9]", text)


def chinese_chars(text):
    text = unicodedata.normalize("NFKC", text).casefold()
    if text and os.name == "nt":
        convert = ctypes.windll.kernel32.LCMapStringEx
        size = convert("zh-CN", 0x02000000, text, -1, None, 0, None, None, 0)
        buf = ctypes.create_unicode_buffer(size)
        if not size or not convert("zh-CN", 0x02000000, text, -1, buf, size, None, None, 0):
            raise OSError("Windows 简繁转换失败")
        text = buf.value
    return [c for c in text if c.isalnum()]


def text_error(expected, heard, code):
    if code == "en":
        abbreviation = r"\b(?:[A-Z]\.){2,}|\b[A-Z]{2,}\b|\b[A-Z](?: [A-Z]){1,}\b"
        acronyms = sorted({re.sub("[ .]", "", s).lower() for s in re.findall(abbreviation, expected)},
                          key=len, reverse=True)
        ref, hyp = english_words(expected, acronyms), english_words(heard, acronyms)
    else:
        ref, hyp = chinese_chars(expected), chinese_chars(heard)
    previous = list(range(len(hyp) + 1))
    for i, token in enumerate(ref, 1):
        current = [i]
        for j, other in enumerate(hyp, 1):
            current.append(min(previous[j] + 1, current[-1] + 1, previous[j-1] + (token != other)))
        previous = current
    return min(1.0, previous[-1] / max(1, len(ref)))


class Readback:
    def __init__(self):
        for name in ("verified.onnx", "tokens.txt"):
            if not (ASSETS / name).is_file():
                raise FileNotFoundError(f"缺少本地朗读核对模型，请从安装包恢复 {ASSETS / name}")
        opts = ort.SessionOptions()
        opts.intra_op_num_threads = 2
        opts.inter_op_num_threads = 1
        opts.add_session_config_entry("session.intra_op.allow_spinning", "0")
        self.session = ort.InferenceSession(str(ASSETS / "verified.onnx"), opts,
                                            providers=["CPUExecutionProvider"])
        meta = self.session.get_modelmeta().custom_metadata_map
        if (meta.get("model_type"), meta.get("lfr_window_size"), meta.get("lfr_window_shift")) != ("sense_voice_ctc", "7", "6"):
            raise ValueError("本地朗读核对模型格式不符，请恢复安装包中的 runtime/SenseVoice")
        self.lang = {k: int(meta["lang_" + k]) for k in ("en", "zh")}
        self.norm = int(meta["without_itn"])
        self.mean = np.fromstring(meta["neg_mean"], dtype=np.float32, sep=",")
        self.scale = np.fromstring(meta["inv_stddev"], dtype=np.float32, sep=",")
        lines = (ASSETS / "tokens.txt").read_text(encoding="utf-8").splitlines()
        self.tokens = {int(i): t for t, i in (r.rsplit(" ", 1) for r in lines)}
        # Kaldi 80-bin log mel filters, 20–8000 Hz, 512-point FFT.
        edges = np.linspace(np.log1p(20 / 700), np.log1p(8000 / 700), 82)
        hz = np.log1p(np.arange(257) * 16000 / 512 / 700)
        rising = (hz - edges[:-2, None]) / (edges[1] - edges[0])
        falling = (edges[2:, None] - hz) / (edges[1] - edges[0])
        self.mel = np.maximum(0, np.minimum(rising, falling)).astype(np.float32)
        self.window = np.hamming(400).astype(np.float32)

    def _decode(self, wave, code):
        # 25 ms Hamming frames, 10 ms shift, DC removal and Kaldi pre-emphasis.
        frames = np.lib.stride_tricks.sliding_window_view(wave, 400)[::160] * 32768
        frames -= frames.mean(axis=1, keepdims=True)
        frames[:, 1:] -= .97 * frames[:, :-1]
        frames[:, 0] *= .03
        power = np.abs(rfft(frames * self.window, n=512, workers=1)) ** 2
        mel = np.einsum("tf,mf->tm", power, self.mel, optimize=False)
        feats = np.log(np.maximum(mel, np.finfo(np.float32).eps))
        index = np.arange(0, len(feats), 6)[:, None] + np.arange(-3, 4)
        stacked = feats[np.clip(index, 0, len(feats) - 1)].reshape(-1, 560)
        values = {"x": ((stacked + self.mean) * self.scale)[None],
                  "x_length": np.array([len(stacked)], dtype=np.int32),
                  "language": np.array([self.lang[code]], dtype=np.int32),
                  "text_norm": np.array([self.norm], dtype=np.int32)}
        ids = self.session.run(None, values)[0][0].argmax(axis=-1)
        heard = "".join(self.tokens[i] for i, _ in itertools.groupby(ids) if i)
        return re.sub(r"<\|.*?\|>", "", heard).replace("▁", " ").strip()

    def error(self, audio, rate, text, language):
        code = LANGUAGES.get(str(language).casefold())
        if not code:
            return 0.0
        wave = np.asarray(audio, dtype=np.float32)
        if rate <= 0 or wave.ndim != 1 or len(wave) < .025 * rate or not np.isfinite(wave).all():
            return text_error(text, "", code)
        factor = math.gcd(int(rate), 16000)
        wave = resample_poly(wave, 16000 // factor, int(rate) // factor)
        chunks = []
        while len(wave) > 18 * 16000:
            cuts = range(12 * 16000, 17 * 16000, 320)
            end = min(cuts, key=lambda i: np.mean(wave[i:i+640] ** 2)) + 320
            chunks.append(self._decode(wave[:end], code))
            wave = wave[end:]
        chunks.append(self._decode(wave, code))
        return text_error(text, (" " if code == "en" else "").join(chunks), code)
