"""Append-only numbered listening samples. Use the packaged Python interpreter."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import shutil
import tempfile
import wave

ROOT = Path(__file__).resolve().parents[1]
LIBRARY = ROOT / "试听留档"
EVAL = ROOT / "评测"

def digest(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream,"sha256").hexdigest()

def read(path):
    return json.loads(path.read_text(encoding="utf-8-sig"))

def store(path,title,feedback="",source=None,details=None):
    LIBRARY.mkdir(exist_ok=True)
    checksum=digest(path)
    for meta in LIBRARY.glob("S[0-9]*/记录.json"):
        record=read(meta)
        if record["sha256"]==checksum and record["title"]==title:
            if digest(meta.parent/"试听.wav")!=checksum:raise IOError("校验失败 "+str(meta))
            return meta.parent.name
    with tempfile.TemporaryDirectory(dir=LIBRARY) as stage:
        folder=Path(stage)/"record"
        folder.mkdir()
        shutil.copyfile(path,folder/"试听.wav")
        if digest(folder/"试听.wav")!=checksum:raise IOError("声音副本校验失败")
        with wave.open(str(path)) as audio:
            duration=audio.getnframes()/audio.getframerate()
        data=dict(title=title,feedback=feedback or "未单独评价",sha256=checksum,seconds=duration,source=source or path.name,details=details or {})
        while True:
            number=max((int(p.name[1:]) for p in LIBRARY.glob("S[0-9]*") if p.name[1:].isdigit()),default=0)+1
            key=f"S{number:04d}"
            (folder/"记录.json").write_text(json.dumps(dict(id=key,**data),ensure_ascii=False,indent=2),encoding="utf-8")
            try:folder.rename(LIBRARY/key);return key
            except FileExistsError:continue

def index():
    lines=["# 听笺试听目录","","编号对应一份固定的音频。新读法另存为新编号。","","| 编号 | 台词或文件 | 试听意见 |","|---|---|---|"]
    for p in sorted(LIBRARY.glob("S[0-9]*/记录.json")):
        r=read(p)
        reviews=sorted(p.parent.glob("评价-*.json"))
        feedback=read(reviews[-1])["feedback"] if reviews else r["feedback"]
        lines.append(f"| [{p.parent.name}]({p.parent.name}/试听.wav) | {r['title']} | {feedback} |")
    with tempfile.NamedTemporaryFile(dir=LIBRARY,delete=False,mode="w",encoding="utf-8") as f:
        f.write("\n".join(lines)+"\n")
    os.replace(f.name,LIBRARY/"试听目录.md")

def save_preview(preview,msg):
    import numpy as np
    import soundfile as sf
    profile=msg["profile"]
    assets={}
    for kind in ("audio","adapter"):
        if not profile.get(kind):continue
        source=ROOT/profile[kind]
        dest=LIBRARY/"配置快照"/"素材"/(digest(source)+source.suffix)
        dest.parent.mkdir(parents=True,exist_ok=True)
        if not dest.exists():
            with tempfile.NamedTemporaryFile(dir=dest.parent,delete=False) as tmp,source.open("rb") as original:
                shutil.copyfileobj(original,tmp)
            os.replace(tmp.name,dest)
        assets[kind]=dest.relative_to(LIBRARY).as_posix()
    with tempfile.TemporaryDirectory() as folder:
        path=Path(folder)/"试听.wav"
        sf.write(path,np.concatenate([x for x,_ in preview]),preview[0][1],subtype="PCM_16")
        key=store(path,profile["name"]+" · 桌面试听",details=dict(profile=profile,assets=assets,text=msg["text"],speed=msg["speed"]))
    index()
    return key

if __name__=="__main__":
    parser=argparse.ArgumentParser()
    parser.add_argument("wav",type=Path)
    parser.add_argument("title")
    parser.add_argument("--feedback",default="")
    args=parser.parse_args()
    print(store(args.wav,args.title,args.feedback))
    index()
