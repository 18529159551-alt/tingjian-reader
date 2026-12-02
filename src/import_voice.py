"""Prepare a private mono 24 kHz copy, retaining pauses and source file."""
import sys, subprocess, json
from pathlib import Path
import numpy as np
import soundfile as sf
import imageio_ffmpeg
def prepare(source,dest):
    probe=subprocess.run([imageio_ffmpeg.get_ffmpeg_exe(),"-v","error","-nostdin","-i",source,"-map","0:a:0","-t","30.1","-ac","1","-ar","24000","-f","f32le","pipe:1"],capture_output=True,check=True)
    x=np.frombuffer(probe.stdout,dtype="<f4")
    if not 2*24000<=len(x)<=30*24000:raise ValueError("请选择 2 至 30 秒的单人语音片段。")
    if not np.isfinite(x).all() or np.max(abs(x))<.008:raise ValueError("音频接近静音。")
    voiced=np.flatnonzero(abs(x)>max(.003,np.max(abs(x))*.018))
    x=x[max(0,voiced[0]-3600):voiced[-1]+3601]
    if len(x)<24000:raise ValueError("有效语音过短。")
    sf.write(dest,x*.88/np.max(abs(x)),24000,subtype="PCM_16")
if __name__=="__main__":
    try:prepare(sys.argv[1],sys.argv[2])
    except Exception as e:print(str(e),file=sys.stderr);sys.exit(1)

