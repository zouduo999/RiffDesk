"""Reversible, stereo-linked bleed reduction on already aligned recordings."""
from contextlib import ExitStack
from pathlib import Path
import json

import numpy as np
import soundfile as sf
from scipy import fft, ndimage, signal

WIDTH = 4096
HOP = WIDTH//4
WINDOW = np.sqrt(signal.windows.hann(WIDTH,sym=False)).astype("f")


def _transform(x):
    # Frames, channels, frequencies. The two channels always use the same
    # gain, preserving their phase and spatial direction.
    frames = np.lib.stride_tricks.sliding_window_view(x, WIDTH, axis=0)[::HOP]
    return fft.rfft(frames*WINDOW,axis=-1)


def _smooth(x):
    return ndimage.uniform_filter(x,size=(3,3),mode='nearest')


def _voice_guard(spec, voice, amount):
    """Suppress only sustained, correlated vocal leakage, not the whole band."""
    # Coherence over ~350 ms distinguishes a persistent filtered replica of
    # the singer from instruments that merely occupy the same frequency bin.
    def avg(x):
        return ndimage.uniform_filter1d(x,15,axis=0,mode="nearest")
    power = avg(np.square(abs(spec)).sum(axis=1))
    reference = avg(np.square(abs(voice)).sum(axis=1))
    cross = (spec * voice.conj()).sum(axis=1)
    cov = avg(cross.real) + 1j*avg(cross.imag)
    coherence = np.clip(abs(cov)**2/(power*reference+1.e-12),0,1)
    confidence = np.clip((coherence-.37)/.48,0,1)
    # Do not follow a guitar leaking into the vocal reference.
    confidence *= np.clip(1-1.8*power/(reference+1.e-10),0,1)
    confidence *= np.clip((np.arange(power.shape[1],dtype='f')-8)/10,0,1)
    estimate = voice * (cov/(reference+1.e-10)*confidence)[:,None,:]
    # Bound subtraction by current energy. The input can be silent before
    # the first pick or after a sudden mute.
    limit = np.sqrt((abs(spec)**2).sum(axis=1)/((abs(estimate)**2).sum(axis=1)+1.e-12))
    return spec - estimate*(amount*np.minimum(1.,limit))[:,None,:]


def _isolate(spec, total, mixture, strength, length):
    power = np.square(abs(spec)).sum(axis=1)
    # Use both the bin itself and its immediate time-frequency neighborhood.
    # This avoids gating each partial independently on the tails of notes.
    share = power / (total+1.e-13)
    local = _smooth(power)/(_smooth(total)+1.e-12)
    ratio = np.clip(.65*share+.35*local,0,1)
    # Soft knee. Where independent tracks compete, keep the dominant voice.
    keep = ratio**1.65
    mask = keep/(keep+.33*(1-ratio)**1.65+1.e-9)
    mask = .65*mask+.35*_smooth(mask)
    # A softer, unrelated source can share a frequency with a loud note.
    # Only attenuate strongly when its stereo phase follows the competitor.
    other = mixture-spec
    cross = (spec.real*other.real+spec.imag*other.imag).sum(axis=1)
    norm = np.sqrt(np.maximum(_smooth(power)*_smooth(np.square(abs(other)).sum(axis=1)),0))
    aligned = np.clip(_smooth(cross)/(norm+1.e-12),0,1)
    # Preserve bass fundamentals and the body of simultaneous drum hits.
    protection = np.clip((np.arange(mask.shape[1],dtype='f')*44100/WIDTH-80)/200,0,1)
    # Hard-panned material already has spatial isolation. A small technical
    # residual in the opposite channel must not pull down a clean part.
    energy = ndimage.uniform_filter1d(np.square(abs(spec)).sum(axis=2),7,axis=0)
    spread = np.minimum(energy[:,0],energy[:,1])/(energy.max(axis=1)+1.e-8)
    spatial = .15+.85*np.clip(spread[:,None]*5,0,1)
    gain = 1-strength*spatial*(1-mask)*(.12+.88*aligned)*(.06+.94*protection)
    frames = fft.irfft(spec*gain[:,None,:],axis=-1)*WINDOW*(2*HOP/WIDTH)
    output = np.zeros((length,2),dtype="f")
    for i,frame in enumerate(frames):
        output[i*HOP:i*HOP+WIDTH] += frame.T
    return output


def process(paths, output, strength, report, kinds=None, guard=0):
    if not 2<=len(paths)<=64 or not 0<strength<=1:
        raise ValueError("净听需要至少两条同步分轨。")
    with ExitStack() as stack:
        sources = [stack.enter_context(sf.SoundFile(p)) for p in paths]
        rate = sources[0].samplerate
        n = len(sources[0])
        if (rate!=44100 or not 0<n<=rate*3073 or
                any(f.samplerate!=rate or f.channels!=2 or len(f)!=n for f in sources)):
            raise ValueError("净听需要时长相同的 44.1 kHz 立体声分轨。")
        writers = [stack.enter_context(sf.SoundFile(p,'w',rate,2,subtype='PCM_16')) for p in output]
        # All blocks use a common frame origin. Padding covers the overlap-add
        # and smoothing context, including both ends of the song.
        chunk = 192*HOP
        border = 4*WIDTH if guard else 2*WIDTH
        for start in range(0,n,chunk):
            count = min(chunk,n-start)
            first = max(start-border,0)
            last = min(n,start+count+border)
            def load(source):
                source.seek(first)
                buf = source.read(last-first,dtype="float32",always_2d=True)
                if not np.isfinite(buf).all():
                    raise ValueError("分轨含有无效采样。")
                return np.pad(buf,((first-start+border,start+count+border-last),(0,0)))
            total,mixture = 0,0
            cache = []
            voice = None
            for idx,source in enumerate(sources):
                spec = _transform(load(source))
                total = total + np.square(abs(spec)).sum(axis=1)
                mixture = mixture + spec
                if guard and kinds[idx]==4:
                    voice = spec if voice is None else voice+spec
                if len(sources)<=12:
                    cache.append(spec)
            for i,(source,writer) in enumerate(zip(sources,writers)):
                spec = cache[i] if cache else _transform(load(source))
                amount = strength*(.24 if kinds is not None and kinds[i]==1 else 1.)
                if voice is not None and kinds[i] in (0,3):
                    reduced = _voice_guard(spec,voice,guard)
                    updated = total + (np.square(abs(reduced))-np.square(abs(spec))).sum(axis=1)
                    y = _isolate(reduced,np.maximum(updated,0),mixture-spec+reduced,amount*.78,count+2*border)
                else:
                    y = _isolate(spec,total,mixture,amount,count+2*border)
                writer.write(y[border:border+count])
            report("净听 · %d 条分轨   %d%%"%(len(paths),round((start+count)*100/n)))


def refine(work,job,report):
    score = job["Project"]
    paths = score["StemFiles"]
    ids = [i for i,p in enumerate(paths) if p]
    out = work/"audio"
    out.mkdir(exist_ok=True)
    names = [Path(paths[i]).name for i in ids]
    if len(set(s.casefold() for s in names))!=len(names):
        names = [("%02d · "%(i+1))+Path(paths[i]).name for i in ids]
    strength = .89
    kinds = [score["Kinds"][i] for i in ids]
    guard = .85 if 4 in kinds and any(k in (0,3) for k in kinds) else 0
    if guard:
        report("对照人声，检查吉他和伴奏中的重复成分")
    process([paths[i] for i in ids],[out/name for name in names],strength,report,kinds,guard)
    for i,name in zip(ids,names):
        paths[i]=name
    (work/"result.riff").write_text(json.dumps(score,separators=(",",":")),encoding="utf8")
