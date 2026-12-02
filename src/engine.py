"""Offline Qwen inference. Resident once per worker process."""
import os
from pathlib import Path
import json
import re

ROOT = Path(__file__).resolve().parents[1]
CONFIG = json.loads((ROOT / "runtime.json").read_text(encoding="utf-8-sig"))
CONFIG["model"]=str((ROOT/CONFIG["model"]).resolve())
for name in ("HF_HUB_OFFLINE", "TRANSFORMERS_OFFLINE", "HF_HUB_DISABLE_TELEMETRY"):
    os.environ[name] = "1"
os.environ.setdefault("NUMBA_CACHE_DIR", str(ROOT / "state" / "numba"))
os.environ.setdefault("HF_HOME", str(ROOT / "state" / "hf"))

def configured_model():
    size = os.environ.get("TINGJIAN_MODEL_SIZE", "0.6B")
    if size == "0.6B":
        return CONFIG["model"]
    if size != "1.7B" or not CONFIG.get("model17"):
        raise ValueError("当前音色需要的基础模型未配置。")
    path = (ROOT / CONFIG["model17"]).resolve()
    if not (path / "model.safetensors").is_file():
        raise FileNotFoundError("找不到本地 1.7B 模型文件。")
    return str(path)

def phrases(text, continuation_limit=56):
    # A short opening clause reduces time to first audio. Keep following clauses together.
    limit = 16
    buf = ""
    for word in re.findall(r"[a-zA-Z0-9]+(?:['’.\-][a-zA-Z0-9]+)*|.", text, re.S):
        if word in "\r\n":
            if buf.strip():
                yield buf.strip()
                limit = continuation_limit
            buf = ""
            continue
        buf += word
        if word in "。！？!?；;" or (len(buf) >= limit and word in "，,：:、 ") or len(buf) >= limit + 16:
            if buf.strip():
                yield buf.strip()
                limit = continuation_limit
            buf = ""
    if buf.strip():
        yield buf.strip()

class Engine:
    def __init__(self, model_path=None):
        import torch
        from qwen_tts import Qwen3TTSModel
        if not torch.cuda.is_available():
            raise RuntimeError("CUDA 不可用，请检查显卡驱动和运行环境")
        self.model = Qwen3TTSModel.from_pretrained(model_path or configured_model(), device_map="cuda:0",
                 dtype=torch.bfloat16, attn_implementation="sdpa", local_files_only=True)
        self.prompt_key = None
        self.prompt = None

    def prepare(self, profile):
        import torch
        from qwen_tts.inference.qwen3_tts_model import VoiceClonePromptItem
        key = (profile.get("audio"), profile.get("transcript"), profile.get("seed"))
        if key == self.prompt_key:
            return
        if profile.get("audio"):
            import soundfile as sf
            audio, sr = sf.read(ROOT / profile["audio"], dtype="float32")
            transcript = profile.get("transcript","").strip()
            self.prompt = self.model.create_voice_clone_prompt(ref_audio=(audio,sr),
                       ref_text=transcript or None, x_vector_only_mode=not transcript)
        else:
            # Procedural speaker for reference-free hardware benchmarking.
            vector = torch.randn(1024, generator=torch.Generator().manual_seed(profile["seed"]))
            self.prompt = [VoiceClonePromptItem(None,vector/torch.linalg.vector_norm(vector),True,False)]
        self.prompt_key = key

    def say(self, text, profile, **kwargs):
        self.prepare(profile)
        wavs, rate = self.model.generate_voice_clone(text=text, language="Auto",
                    voice_clone_prompt=self.prompt, max_new_tokens=min(2048,max(96,len(text)*12)), **kwargs)
        return wavs[0],rate


