"""Stream tempo-adjusted mono speech at its original sample rate."""
import subprocess
import threading

import imageio_ffmpeg
import numpy as np


def stream_audio(chunks, speed, emit, active):
    if not .75 <= speed <= 1.4:
        raise ValueError("播放倍率超出范围")
    if speed == 1:
        for audio, rate in chunks:
            if not emit(audio, rate):
                break
        return

    first = next(chunks, None)
    if first is None or not active():
        return
    samples, rate = first
    command = [
        imageio_ffmpeg.get_ffmpeg_exe(), "-hide_banner", "-loglevel", "error",
        "-probesize", "32", "-analyzeduration", "0", "-f", "f32le",
        "-ar", str(rate), "-ac", "1", "-i", "pipe:0", "-af", f"atempo={speed}",
        "-flush_packets", "1", "-f", "f32le", "pipe:1",
    ]
    with subprocess.Popen(command, stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                          stderr=subprocess.DEVNULL, creationflags=subprocess.CREATE_NO_WINDOW) as process:
        errors = []

        def receive():
            try:
                while True:
                    block = process.stdout.read(4096)
                    if not block:
                        return
                    if active():
                        emit(np.frombuffer(block, dtype="<f4"), rate)
            except Exception as exc:
                errors.append(exc)
                process.kill()

        reader = threading.Thread(target=receive, daemon=True)
        reader.start()
        try:
            import itertools
            for audio, sample_rate in itertools.chain([(samples, rate)], chunks):
                if not active():
                    break
                if sample_rate != rate:
                    raise ValueError("连续朗读的采样率不一致")
                process.stdin.write(np.ascontiguousarray(audio, dtype="<f4").tobytes())
                process.stdin.flush()
        finally:
            if not active():
                process.kill()
            try:
                process.stdin.close()
            except BrokenPipeError:
                pass
            reader.join()
        if errors:
            raise errors[0]
        if process.wait() and active():
            raise RuntimeError("变速音频处理失败")
