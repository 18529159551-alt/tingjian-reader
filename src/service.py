"""Private JSON-lines pipe; audio and selected text stay in this process."""
import json, queue, threading, sys, time, os
from pathlib import Path
from engine import ROOT, phrases

wire=sys.stdout
sys.stdout=sys.stderr
def event(kind, job=0, **fields):
    with output_lock:
        print(json.dumps(dict(kind=kind,job=job,**fields),ensure_ascii=True),file=wire,flush=True)
output_lock=threading.Lock()

class Reader:
    def __init__(self):
        self.current=0
        self.paused=False
        self.requests=queue.Queue()
        self.audio=queue.Queue(maxsize=16)
        self.change=threading.Condition()

    def command(self,msg):
        action=msg["action"]
        with self.change:
            if action=="pause": self.paused=True
            elif action=="resume": self.paused=False
            elif action in ("read","stop"):
                self.current=msg["job"]
                self.paused=False
                if action=="read":self.requests.put(msg)
            self.change.notify_all()

    def offer(self,job,item):
        while self.current==job:
            try:
                self.audio.put((job,item),timeout=.05)
                return True
            except queue.Full:pass
        return False

    def load(self):
        try:
            from stream_engine import StreamEngine
            event("stage",message="正在加载本地模型权重")
            engine=StreamEngine()
            initial=os.environ.get("TINGJIAN_START_VOICE")
            profile=json.loads(initial) if initial else json.loads((ROOT/"voices/qing.json").read_text(encoding="utf-8"))
            # A real warm-up captures GPU graphs and exercises reference processing.
            event("stage",message="正在预热 CUDA 和参考音色")
            for _ in engine.chunks("你好。",profile):pass
            return engine
        except Exception as exc:
            event("fatal",message=str(exc))
            return None

    def generate(self,engine):
        from tempo import stream_audio
        while True:
            msg=self.requests.get()
            job=msg["job"]
            if self.current!=job:continue
            try:
                def chunks():
                    from long_read import reading_parts
                    for speech in reading_parts(engine,msg["text"],msg["profile"],lambda:self.current==job,float(msg["speed"])):
                        shift=msg["profile"].get("pitchSemitones",0)
                        if shift:
                            from voice_pitch import shift_phrase
                            for audio,rate in shift_phrase(speech,shift,lambda:self.current==job):
                                for offset in range(0,len(audio),rate//2):
                                    if self.current!=job:return
                                    yield audio[offset:offset+rate//2],rate
                        else:
                            yield from speech
                preview=[] if msg.get("archivePreview") else None
                def deliver(a,sr):
                    if preview is not None:preview.append((a,sr))
                    return self.offer(job,(a,sr))
                speed=float(msg["speed"])
                active=lambda:self.current==job
                audio_chunks=chunks()
                if msg["profile"].get("pitchSemitones") and len(msg["text"])>80:
                    from long_read import LongRead, buffer_opening
                    if LongRead.for_text(engine,msg["text"],msg["profile"]):
                        audio_chunks=buffer_opening(audio_chunks,3.2*speed,active)
                stream_audio(audio_chunks,speed,deliver,active)
                if preview and self.current==job:
                    from archive_sample import save_preview
                    event("archived",job,sample=save_preview(preview,msg))
                self.offer(job,None)
            except Exception as exc:
                if self.current==job:
                    self.command({"action":"stop","job":-job})
                    event("error",job,message=str(exc))

    def play(self):
        import sounddevice as sd
        import numpy as np
        stream=None
        playing=None
        while True:
            try:job,item=self.audio.get(timeout=.04)
            except queue.Empty:
                if stream and playing!=self.current:
                    stream.abort();stream.close();stream=None
                continue
            if job!=self.current:continue
            try:
                if item is None:
                    if stream:
                        stream.stop();stream.close();stream=None
                    event("done",job)
                    continue
                a,sr=item
                if playing!=job or stream is None:
                    if stream:stream.abort();stream.close()
                    stream=sd.RawOutputStream(samplerate=sr,channels=1,dtype="float32",latency="low")
                    stream.start()
                    playing=job
                    first=True
                else:first=False
                for offset in range(0,len(a),480):
                    with self.change:
                        self.change.wait_for(lambda:not self.paused or job!=self.current)
                    if job!=self.current:break
                    stream.write(np.ascontiguousarray(a[offset:offset+480],dtype="float32").tobytes())
                    if first:
                        event("playing",job);first=False
            except Exception as exc:
                self.command({"action":"stop","job":-job})
                if stream:
                    try:stream.abort();stream.close()
                    except Exception:pass
                stream=None
                event("error",job,message=str(exc))

def controls(reader):
    for line in sys.stdin:
        try:reader.command(json.loads(line))
        except Exception as e:event("error",message=str(e))
    os._exit(0)

if __name__=="__main__":
    import faulthandler
    diagnostic=(ROOT/"state"/"startup-stack.log").open("w", encoding="utf-8")
    faulthandler.dump_traceback_later(35,file=diagnostic)
    event("stage", message="正在初始化 PyTorch 和音频设备")
    import torch
    import numpy
    import sounddevice
    reader=Reader()
    engine=reader.load()
    faulthandler.cancel_dump_traceback_later()
    diagnostic.close()
    if engine is None:sys.exit(1)
    event("ready",hidden_size=engine.model.model.config.talker_config.hidden_size)
    threading.Thread(target=controls,args=(reader,),daemon=True).start()
    threading.Thread(target=reader.play,daemon=True).start()
    reader.generate(engine)


