import sys
from engine import Engine, ROOT, CONFIG, configured_model
sys.path.insert(0,str(ROOT/"vendor"))

class StreamEngine(Engine):
    def __init__(self):
        import torch
        from faster_qwen3_tts import FasterQwen3TTS
        self.fast=FasterQwen3TTS.from_pretrained(configured_model(),device="cuda:0",dtype=torch.bfloat16,
                        attn_implementation="sdpa",max_seq_len=1536,local_files_only=True)
        self.model=self.fast.model if hasattr(self.fast,"model") else self.fast.base_model
        self.prompt_key=None
        self.prompt=None

    def prepare(self,profile):
        import torch
        from safetensors.torch import load_file
        name=profile.get("adapter") or None
        if name!=getattr(self,"active_adapter",None):
            talker=self.model.model.talker
            with torch.inference_mode():
                if not hasattr(self,"originals"):self.originals={}
                for layer,base in self.originals.items():
                    talker.get_submodule(layer).weight.copy_(base)
                self.active_adapter=None
                self.prompt_key=None
                if name:
                    path=(ROOT/name).resolve()
                    if not path.is_relative_to((ROOT/"state/voices").resolve()):raise ValueError("音色权重路径无效")
                    data=load_file(str(path))
                    weights={}
                    for key,a in data.items():
                        if not key.endswith((".q_proj.a",".v_proj.a")):continue
                        layer=key[:-2]
                        weight=talker.get_submodule(layer).weight
                        delta=data[layer+".b"].cuda()@a.cuda()
                        if delta.shape!=weight.shape:raise ValueError("适配器维度与模型不符")
                        if layer not in self.originals:self.originals[layer]=weight.detach().cpu().clone()
                        weights[layer]=(self.originals[layer].cuda().float()+delta).to(weight.dtype)
                    if not weights or "speaker" not in data:raise ValueError("适配器缺少权重")
                    for layer,value in weights.items():talker.get_submodule(layer).weight.copy_(value)
                    self.trained_speaker=data["speaker"].cuda()
                    self.active_adapter=name
        super().prepare(profile)
        if name:self.prompt[0].ref_spk_embedding=self.trained_speaker

    def chunks(self,text,profile,language="Auto",prompt=None,temperature=.9):
        self.prepare(profile)
        for samples,rate,_ in self.fast.generate_voice_clone_streaming(text=text,language=language,
                voice_clone_prompt=self.prompt if prompt is None else prompt,temperature=temperature,chunk_size=10,non_streaming_mode=True,
                max_new_tokens=min(1152,max(90,len(text)*12))):
            if len(samples):
                yield samples,rate




