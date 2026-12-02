"""Run with the existing working Qwen Python. No package installs or changes to the source environment."""
import json,os,shutil,sys
from importlib import metadata
from pathlib import Path
from packaging.requirements import Requirement
from packaging.utils import canonicalize_name
root=Path(__file__).resolve().parents[1]
runtime=root/"runtime"
dest=runtime/"python"
if len(sys.argv) not in (2,3):raise SystemExit("Usage: working-python assemble_runtime.py LOCAL_0.6B_BASE [LOCAL_1.7B_BASE]")
model=Path(sys.argv[1]).resolve()
def copy(src,target):
    if target.exists():return
    target.parent.mkdir(parents=True,exist_ok=True)
    if src.stat().st_size>1024*1024 and src.suffix.lower() in (".dll",".pyd",".safetensors",".lib"):
        try:os.link(src,target);return
        except OSError:pass
    shutil.copy2(src,target)
def tree(src,dst,skip_packages=False):
    for folder,dirs,files in os.walk(src):
        dirs[:]=[d for d in dirs if d not in ("__pycache__", ".git") and not (skip_packages and d=="site-packages")]
        for name in files:
            if name.endswith(".pyc"):continue
            p=Path(folder)/name
            copy(p,dst/p.relative_to(src))
tree(Path(sys.base_prefix),dest,True)
queue=["qwen-tts","torch","torchaudio","sounddevice","soundfile","imageio-ffmpeg"]
if len(sys.argv)==3:
    queue.append("praat-parselmouth")
done=set()
sp=dest/"Lib/site-packages"
while queue:
    name=canonicalize_name(queue.pop())
    if name in done:continue
    d=metadata.distribution(name);done.add(name)
    for r in d.requires or []:
        req=Requirement(r)
        if not req.marker or req.marker.evaluate():queue.append(req.name)
    for rel in d.files or []:
        if ".." in rel.parts or "__pycache__" in rel.parts or rel.suffix==".pyc":continue
        src=Path(d.locate_file(rel))
        if src.is_file():copy(src,sp/rel)
tree(model,runtime/"Qwen3-TTS-0.6B-Base")
if len(sys.argv)==3:
    larger=Path(sys.argv[2]).resolve()
    cfg=json.loads((larger/"config.json").read_text(encoding="utf-8-sig"))
    if cfg.get("tts_model_type")!="base" or cfg["talker_config"]["hidden_size"]!=2048:
        raise ValueError("请选择 Qwen3-TTS-12Hz-1.7B-Base 模型目录")
    tree(larger,runtime/"Qwen3-TTS-1.7B-Base")
(root/"requirements.lock").write_text("\n".join(n+"=="+metadata.version(n) for n in sorted(done))+"\n",encoding="utf-8")
print("Prepared",len(done),"installed distributions for standalone execution")

