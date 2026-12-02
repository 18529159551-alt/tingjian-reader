"""Fit low-rank attention updates to paired Chinese transcripts and codec tokens."""
import argparse,json,math,random,shutil
from pathlib import Path
import torch
from torch import nn
import torch.nn.functional as F
import soundfile as sf
from scipy.signal import resample_poly
from safetensors.torch import save_file
from engine import Engine

class LowRank(nn.Module):
    def __init__(self,linear,rank=8):
        super().__init__()
        self.linear=linear
        self.a=nn.Parameter(torch.empty(rank,linear.in_features,device="cuda"))
        self.b=nn.Parameter(torch.zeros(linear.out_features,rank,device="cuda"))
        nn.init.kaiming_uniform_(self.a,a=math.sqrt(5))
    def forward(self,x):
        return self.linear(x)+F.linear(F.linear(x,self.a.to(x.dtype)),self.b.to(x.dtype))

def fit(manifest,output,epochs,reference,transcript,keep=False):
    torch.manual_seed(123);rng=random.Random(123)
    q=Engine().model
    m=q.model;t=m.talker;cfg=m.config;c=cfg.talker_config
    m.requires_grad_(False)
    rows=json.loads(manifest.read_text(encoding="utf-8-sig"))
    if not rows or not all(any(r.get("split")==kind for r in rows) for kind in ("train","validation")):
        raise ValueError("训练清单需要互相独立的 train 和 validation 录音。")
    distinct={}
    for r in rows:
        key=Path(r["audio"]).resolve()
        if key in distinct and distinct[key]!=r["split"]:raise ValueError("同一录音出现在不同划分中。")
        distinct[key]=r["split"]
        if r["split"] not in ("train","validation","test") or not str(r["text"]).strip():raise ValueError("请检查台词和 split 字段。")
    samples=[];embs=[]
    for r in rows:
        if r["split"]=="test":continue
        y,sr=sf.read(r["audio"],dtype="float32")
        if y.ndim==2:y=y.mean(axis=1)
        y=resample_poly(y,24000,sr)
        with torch.no_grad():
            codes=m.speech_tokenizer.encode(y,sr=24000).audio_codes[0].long().to("cuda")
            ids=q._tokenize_texts([q._build_assistant_text(r["text"])])[0][0,:-5]
            samples.append((r["split"],ids,codes))
            if r["split"]=="train":embs.append(m.extract_speaker_embedding(audio=y,sr=24000).reshape(-1).float())
    ref=torch.stack(embs).mean(0).detach().to("cuda")
    speaker=nn.Parameter(ref.clone())
    layers={}
    for name,layer in list(t.named_modules()):
        if name.endswith((".q_proj",".v_proj")) and isinstance(layer,nn.Linear):
            parent,key=name.rsplit(".",1);block=LowRank(layer)
            setattr(t.get_submodule(parent),key,block);layers[name]=block
    if reference:
        signal,rate=sf.read(reference,dtype="float32")
        ref_codes=m.speech_tokenizer.encode(signal,sr=rate).audio_codes[0].long().to("cuda")
        ref_ids=q._tokenize_texts([q._build_ref_text(transcript)])[0][:,3:-2]
    params=[speaker]+[p for b in layers.values() for p in (b.a,b.b)]
    opt=torch.optim.AdamW(params,lr=0.000025,weight_decay=.001)
    def ids_cuda(v):return torch.tensor(v,device="cuda",dtype=torch.long)
    def text(x):return t.text_projection(t.get_text_embeddings()(x))
    codec=t.get_input_embeddings()
    code_prefix=codec(ids_cuda([c.codec_nothink_id,c.codec_think_bos_id,c.codec_think_eos_id]))
    pad,bos,eos=text(ids_cuda([cfg.tts_pad_token_id,cfg.tts_bos_token_id,cfg.tts_eos_token_id]))
    def loss_fn(item):
        _,ids,codes=item
        frames=codec(codes[:,0])
        for i,embed in enumerate(t.code_predictor.get_input_embeddings(),1):
            frames=frames+embed(codes[:,i])
        prompt=torch.cat((text(ids[:3]),code_prefix+pad,speaker.reshape(1,-1).to(pad.dtype)+pad,
                      bos[None]+codec(ids_cuda([c.codec_pad_id])),
                      torch.cat((text(ids[3:]),eos[None]))+codec(ids_cuda([c.codec_pad_id])),
                      pad[None]+codec(ids_cuda([c.codec_bos_id]))))
        if reference:
            context,_=m.generate_icl_prompt(ids[None,3:],ref_ids,ref_codes,pad.view(1,1,-1),eos.view(1,1,-1),True)
            prompt=torch.cat((prompt[:8],context[0]))
        seq=torch.cat((prompt,frames+pad))[None]
        states=t.model(inputs_embeds=seq,use_cache=False).last_hidden_state[0,len(prompt)-1:]
        labels=torch.cat((codes[:,0],ids_cuda([c.codec_eos_token_id])))
        loss=F.cross_entropy(t.codec_head(states).float(),labels)
        _,sub=t.forward_sub_talker_finetune(codes,states[:-1])
        return loss+.3*sub
    train=[s for s in samples if s[0]=="train"];val=[s for s in samples if s[0]=="validation"]
    def evaluate():
        t.eval()
        with torch.no_grad():return sum(loss_fn(s).item() for s in val)/len(val)
    metrics=[];best=evaluate();initial=best
    print("train",len(train),"validation",len(val),"trainable",sum(p.numel() for p in params),"initial",initial,flush=True)
    for epoch in range(1,epochs+1):
        rng.shuffle(train);t.train();total=0
        for i,row in enumerate(train):
            loss=loss_fn(row);total+=loss.item()
            size=min(3,len(train)-(i//3)*3)
            (loss/size).backward()
            if (i+1)%3==0 or i==len(train)-1:
                nn.utils.clip_grad_norm_(params,1);opt.step();opt.zero_grad(set_to_none=True)
        score=evaluate();metrics.append(dict(epoch=epoch,train=total/len(train),validation=score));print(metrics[-1],flush=True)
        if score<best:
            best=score
            tensors={"speaker":speaker.detach().cpu()}
            for name,b in layers.items():
                tensors[name+".a"]=b.a.detach().cpu();tensors[name+".b"]=b.b.detach().cpu()
            tmp=output.with_suffix(".tmp");save_file(tensors,str(tmp));tmp.replace(output)
            if keep:shutil.copy2(output,output.with_suffix(f".epoch-{epoch}.safetensors"))
        output.with_suffix(".metrics.json").write_text(json.dumps(dict(initial=initial,epochs=metrics,best=best,trainable_parameters=sum(p.numel() for p in params)),indent=2))
    if not output.exists():raise RuntimeError("验证集损失没有改善，未发布适配器")
if __name__=="__main__":
    p=argparse.ArgumentParser();p.add_argument("manifest",type=Path);p.add_argument("output",type=Path);p.add_argument("--epochs",type=int,default=8)
    p.add_argument("--keep",action="store_true");p.add_argument("--reference",type=Path);p.add_argument("--transcript",default="")
    a=p.parse_args();fit(a.manifest,a.output,a.epochs,a.reference,a.transcript,a.keep)




