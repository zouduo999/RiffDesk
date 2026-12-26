"""Local DrumSep inference. Only the existing drum recording is processed."""
from contextlib import ExitStack
from pathlib import Path
from audio_runtime import MODELS

import hashlib
import importlib.util
import json
import os
import sys

import numpy as np
import soundfile as sf
from scipy.ndimage import uniform_filter1d
from scipy.signal import resample_poly

ROOT = MODELS / 'DrumSep'
HASH = 'f7342f15c33ee35a711c8a22f4e81275ba814e4e3355920ca62bc89ae0507a96'
NAMES = ('底鼓', '军鼓', '镲片', '通鼓')
RATE = 44100


def load_model():
    import torch
    if importlib.util.find_spec('demucs') is None:
        pkg = importlib.util.find_spec('audio_separator')
        if not pkg:
            raise ImportError("缺少本地 Demucs 组件。")
        sys.path.insert(0, str(Path(pkg.origin).parent / 'separator' / 'uvr_lib_v5'))
    from demucs.hdemucs import HDemucs
    torch.set_num_threads(min(os.cpu_count() or 1, 6))
    checkpoint = ROOT / 'drumsep.npz'
    with checkpoint.open('rb') as handle:
        if hashlib.file_digest(handle, 'sha256').hexdigest() != HASH:
            raise ValueError('鼓组分离权重校验失败，请恢复 DrumSep 组件。')
    opts = json.loads((ROOT/'model.json').read_text(encoding='utf-8'))
    if opts['sources'] != ['bombo','redoblante','platillos','toms']:
        raise ValueError('鼓件模型配置不匹配。')
    model = HDemucs(**opts)
    with np.load(checkpoint, allow_pickle=False) as archive:
        model.load_state_dict({k: torch.from_numpy(archive[k]) for k in archive}, strict=True)
    device = 'cuda' if torch.cuda.is_available() else 'cpu'
    return model.eval().to(device), device


def infer(net, device, samples):
    import torch
    # Keep both channels. Reflection padding protects the first and last attack.
    signal = torch.from_numpy(samples.T.copy())
    level = float(signal.std(unbiased=False))
    if level < 1e-6:
        return np.zeros((4, len(samples), 2), dtype=np.float32)
    pad = min(len(samples)-1, RATE//2)
    with torch.inference_mode():
        center = signal.mean()
        signal = (signal-center)/level
        if pad:
            signal = torch.nn.functional.pad(signal[None], (pad, pad), mode='reflect')[0]
        if signal.shape[-1] < RATE:
            signal = torch.nn.functional.pad(signal, (0, RATE-signal.shape[-1]))
        pred = net(signal[None].to(device))[0, :, :, pad:pad+len(samples)].cpu()*level
        return pred.permute(0, 2, 1).contiguous().numpy()


def project(parts, original):
    # Share the residual by local stereo energy so quiet channels stay quiet.
    power = uniform_filter1d(np.sum(parts*parts, axis=2), size=881, axis=1, mode='nearest')
    power = np.maximum(power, 0) + 1e-13
    weights = power / power.sum(axis=0, keepdims=True)
    parts = parts + weights[:,:,None]*(original-parts.sum(axis=0))
    if not np.isfinite(parts).all():
        raise ValueError('鼓组分离结果无效，保留原始录音。')
    # Quantize as a group. Even for clipped peaks, all four PCM16 signals
    # combined must reproduce the input exactly, not once per output track.
    pcm = np.rint(parts*32768).clip(-32768, 32767).astype(np.int32)
    target = np.rint(original*32768).clip(-32768, 32767).astype(np.int32)
    residual = target - pcm.sum(axis=0, dtype=np.int32)
    col = np.arange(len(original))
    strongest = np.argmax(power, axis=0)
    for i in range(4):
        at = (strongest+i)%4
        old = pcm[at, col]
        adjusted = np.clip(old+residual,-32768,32767)
        pcm[at, col] = adjusted
        residual -= adjusted-old
        if not np.any(residual):
            break
    if np.any(residual):
        raise ValueError("鼓组分轨校验失败，保留原始录音。")
    return pcm.astype(np.int16)


def separate(path, destination, track, report):
    import torch
    with sf.SoundFile(path) as source:
        if source.samplerate not in (22050,44100) or source.channels not in (1,2):
            raise ValueError("需要 22.05 或 44.1 kHz 的鼓组 WAV。")
        if len(source) < source.samplerate//12 or len(source) > source.samplerate*3073:
            raise ValueError("鼓组录音长度超出可处理范围。")
        report("加载 DrumSep · 本机分离底鼓、军鼓、镲片与通鼓")
        model, device = load_model()
        factor = RATE//source.samplerate
        total = len(source)*factor
        size, fade = RATE*12, RATE*2
        paths = [destination/('鼓组 · '+n+'.wav') for n in NAMES]
        energy = np.zeros(4, dtype=np.float64)
        original_energy = 0.
        last = None
        written = 0
        with ExitStack() as stack:
            outputs = [stack.enter_context(sf.SoundFile(f, 'w', RATE, channels=2, subtype="PCM_16"))
                       for f in paths]
            while written < total:
                left = written
                source.seek(left//factor)
                x = source.read(size//factor, dtype='float32', always_2d=True)
                if not np.isfinite(x).all() or not len(x):
                    raise ValueError("读取鼓组录音失败。")
                if factor==2:
                    x = resample_poly(x, 2, 1, axis=0)
                if x.shape[1]==1:
                    x = np.repeat(x, 2, axis=1)
                try:
                    parts = infer(model,device,x)
                except torch.cuda.OutOfMemoryError:
                    device = 'cpu'
                    model.cpu()
                    torch.cuda.empty_cache()
                    report("显存不足 · 改用 CPU 继续拆鼓")
                    parts = infer(model,device,x)
                if last is not None:
                    n = min(len(x),last.shape[1])
                    fade_in = np.sin(np.linspace(0, np.pi/2, n, dtype='f'))**2
                    parts[:,:n] = last[:,:n]*(1-fade_in[:,None])+parts[:,:n]*fade_in[:,None]
                final = left+len(x)>=total
                count = len(x) if final else len(x)-fade
                last = None if final else parts[:,count:].copy()
                pcm = project(parts[:,:count],x[:count])
                for i,file in enumerate(outputs):
                    file.write(pcm[i])
                    energy[i]+=np.sum(np.square(pcm[i],dtype='f'),dtype='d')
                original_energy+=np.sum(np.square(x[:count]*32768),dtype='d')
                written+=count
                report("分离鼓件 · %s   %d%%"%(device.upper(),round(100*written/total)))
        if written!=total or original_energy<total:
            raise ValueError("未检测到足够清晰的鼓组，已保留原轨。")
    levels = np.rint(10*np.log10(np.maximum(energy/original_energy,1.e-10))).astype(int)
    return dict(Track=track,Files=[p.name for p in paths],Levels=levels.tolist(),
                GainDb=[0]*4,Mute=[False]*4,Solo=[False]*4)


def refine(work, job, report):
    score=job["Project"]
    t=job["Tracks"][0]
    if t<0 or t>=len(score["Kinds"]) or score["Kinds"][t]!=2 or not score["StemFiles"][t]:
        raise ValueError("请选择带录音的鼓组轨。")
    dest=work/"audio"
    dest.mkdir(exist_ok=True)
    score["DrumKit"]=separate(score["StemFiles"][t],dest,t,report)
    score["UseStem"][t]=True
    (work/"result.riff").write_text(json.dumps(score,separators=(",",":")),encoding="utf8")
    (work/"changed.txt").write_text(str(t),encoding="ascii")
