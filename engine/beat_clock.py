"""Offline beat / downbeat detection on the original mix at 22,050 Hz."""
from functools import lru_cache
from pathlib import Path
from audio_runtime import MODELS

import numpy as np
from scipy import fft, signal, sparse, ndimage

MODEL = MODELS/'beat-this-small.onnx'
FPS = 50


@lru_cache(maxsize=1)
def _frontend():
    # Slaney spacing, unnormalized triangles. The reference uses the modulus
    # of a 1024 point FFT, a periodic Hann window and frame-length scaling.
    mul = np.log(6.4)/27.
    hi = 15 + np.log(11.)/mul
    line = np.linspace(.45, hi, 130)
    centers = np.where(line<15, line*200/3, 1000*np.exp((line-15)*mul))
    freq = np.linspace(0, 11025, 513)[:, None]
    rising = (freq-centers[:-2])/(centers[1:-1]-centers[:-2])
    falling = (centers[2:]-freq)/(centers[2:]-centers[1:-1])
    bands = sparse.csr_matrix(np.maximum(0, np.minimum(rising,falling)).T.astype('f'))
    return np.hanning(1025)[:-1].astype('f'), bands


def features(y):
    length = len(y)//441 + 1
    window, bank = _frontend()
    data = np.empty((length,128), 'f')
    for a in range(0,length,1500):
        b = min(a+1500,length)
        start,end = a*441-512, (b-1)*441+512
        left=max(0,start-2)
        piece = np.asarray(y[left:min(len(y),end)], dtype='f')
        if start<0 or end>len(y):
            piece = np.pad(piece,(max(0,-start),max(0,end-len(y))),mode='reflect')
        piece=piece[max(0,start)-left:]
        frames = np.lib.stride_tricks.sliding_window_view(piece,1024)[::441]
        energy = np.abs(fft.rfft(frames*window,axis=1))
        data[a:b] = np.log1p((1000./32.)*(bank@energy.T).T)
    return data


@lru_cache(maxsize=1)
def _session():
    import sys
    try:
        import onnxruntime as ort
    except ModuleNotFoundError:
        if sys.version_info[:2]!=(3,12):
            raise
        sys.path.insert(0,str(MODEL.parent/'win64-cp312'))
        import onnxruntime as ort
    options=ort.SessionOptions()
    options.intra_op_num_threads=3
    options.inter_op_num_threads=1
    options.add_session_config_entry('session.intra_op.allow_spinning','0')
    return ort.InferenceSession(str(MODEL),options,providers=['CPUExecutionProvider'])


def predict(y):
    # Keep six frames of context on either side. Shift the last window
    # backwards to avoid making a separate prediction on a tiny tail.
    net=_session()
    padded=np.pad(features(y),((6,6),(0,0)))
    size=len(padded)-12
    activation=np.empty((size,2),'f')
    for i in range(0,size,1488):
        start=min(i,max(0,size-1488))
        block=padded[start:start+1500]
        a,b=net.run(None,{'mel':block[None]})
        result=np.stack((a[0],b[0]),axis=-1)
        activation[i:i+1488]=result[6+i-start:-6]
    if not np.all(np.isfinite(activation)):
        raise ValueError('无有效的节拍分析结果。')
    return activation


def peaks(series,floor=0.):
    maxima=ndimage.maximum_filter1d(series,15,mode='constant',cval=-1e5)
    indices=np.flatnonzero((series==maxima) & (series>floor))
    if len(indices)<2:
        return indices/FPS
    cut=np.flatnonzero(np.diff(indices)>1)+1
    starts=np.r_[0,cut];ends=np.r_[cut,len(indices)]
    return np.add.reduceat(indices,starts)/(ends-starts)/FPS

def _pulse_profile(series, tempos, period):
    times=peaks(series)
    if len(times)<3:
        return times,np.zeros(len(tempos),complex),np.zeros(len(tempos)),0.
    weights=series[np.rint(times*FPS).astype(int)].clip(0,6)+1
    # Bound the amount of work in very long files. Sample the full timeline.
    take=np.arange(len(times)) if len(times)<=1000 else np.linspace(0,len(times)-1,1000,dtype=int)
    harmonic=np.exp((2j*np.pi/period)*tempos[:,None]*times[take])
    phase=(harmonic*weights[take]).sum(axis=1)/weights[take].sum()
    gap=np.diff(times)
    if len(gap)>2000:
        gap=gap[np.linspace(0,len(gap)-1,2000,dtype=int)]
    spread=np.clip(.075*period/tempos,.03,.11)
    support=np.mean(np.exp(-.5*((gap-period/tempos[:,None])/spread[:,None])**2),axis=1)
    return times,phase,support,float(np.mean(weights))


def _cycle(value,period):
    return (value+period/2)%period-period/2


def choose(activation,bpm,origin,forced=0):
    """Estimate a steady 4/4 pulse. Weak, inconsistent predictions abstain."""
    candidates=np.arange(40.,281.) if not forced else np.array([float(forced)])
    beats,bp,bs,level=_pulse_profile(activation[:,0],candidates,60.)
    bars,db,ds,dlevel=_pulse_profile(activation[:,1],candidates,240.)
    if len(activation)<7*FPS or len(beats)<9 or level<1.85:
        return None
    duration=len(activation)/FPS
    gate=np.clip((len(bars)-1)/4,0,1)*np.clip((dlevel-1.)/2.,0,1)
    # A clear bar pulse can resolve half/double-time ambiguity, especially
    # with fast kicks and a snare playing in half time.
    effective=.34*abs(bp)+.34*bs+gate*(.22*abs(db)+.19*ds)
    prior=(.07*np.exp(-2.*np.log(candidates/121.)**2)+.085*(candidates==bpm))
    k=np.argmax(effective+prior)
    rate=int(candidates[k])
    if (effective[k]<.46 or
            abs(bp[k])<.44 and (gate*abs(db[k])<.68 or ds[k]<.38) or
            len(beats)<.27*duration*rate/60):
        return None
    multiple=max(rate,bpm)/min(rate,bpm)
    if (not forced and rate!=bpm and effective[k]<.78 and
            min(abs(multiple-v) for v in (1.,1.5,2.,3.,4.))>.035):
        return None
    interval=60./rate
    # Use the beat pulse for timing, and the downbeat estimate to choose
    # which of the four beats opens the measure.
    phase=np.angle(bp[k])/(2*np.pi)*interval
    down=np.angle(db[k])/(2*np.pi)*interval*4
    bar_ok=gate*abs(db[k])>.44 and abs(_cycle(down-phase,interval))<min(.09,interval*.22)
    if bar_ok:
        phase += np.rint((down-phase)/interval)*interval
    elif origin>0 and abs(_cycle(origin-phase,interval))<.085:
        phase += np.rint((origin-phase)/interval)*interval
    return rate,float(phase),bool(bar_ok),float(effective[k])

def align(y,previous,prediction):
    """Keep the first audible pickup, never trimming an early attack."""
    rate,phase,have_bar,quality=prediction
    old,start=previous
    if start>0 and old==rate and (abs(_cycle(start-phase,240./rate))<.13 or not have_bar):
        return start
    beat=60./rate
    period=beat*(4 if have_bar else 1)
    phase=_cycle(phase,period)
    # When the learned beat agrees with the measured onset position to a
    # fraction of a sixteenth, prefer the higher time resolution of the onset.
    division=min(15/rate,15/old)
    delta=_cycle(start-phase,division)
    if abs(delta)<min(.029,division*.34) and max(rate,old)%min(rate,old)==0:
        phase=_cycle(phase+delta,period)
    if abs(phase)<.039:
        return 0.
    # Avoid skipping a pickup when a song opens before the first complete bar.
    forward=phase%period
    head=np.asarray(y[:22050*2])
    count=len(head)//110
    if count:
        rms=np.sqrt(np.mean(head[:count*110].reshape(-1,110)**2,axis=1))
        audible=np.flatnonzero(rms>=max(.0001,.032*float(rms.max())))
        if len(audible):
            opening=audible[0]*110/22050.
            if .075<opening<1. and abs(_cycle(opening-phase,beat))<.035 and (not have_bar or quality<.69):
                return float(opening)
            if 0.<forward<1. and opening>=forward-.046 and forward>opening-.08:
                return float(min(forward,opening))
    if abs(phase)<.060:
        return 0.
    return float(forward-period)

def meter_check(activation,first,drums,tempo,origin,manual):
    """Resolve conflicting beat and bar rates using a second acoustic view."""
    rate,phase,bar,quality=first
    if drums is None or manual or (bar and quality>=.72):
        return first,False
    # The regular beat and the downbeat may be heard at different levels
    # of the meter. Recheck an apparent fast pulse only when consecutive
    # beats on the mix are more often twice that far apart.
    rates=np.array([rate/2,rate])
    t,_,intervals,_=_pulse_profile(activation[:,0],rates,60.)
    slower=(rate>=160 and rate%2==0 and intervals[0]>.6 and intervals[0]>intervals[1]+.25)
    if not slower and bar:
        return first,False
    view=predict(drums)
    other=choose(view,tempo,origin)
    if other is None:
        return first,False
    p1=peaks(activation[:,1])
    p2=peaks(view[:,1])
    if min(len(p1),len(p2))<3:
        return first,False
    # An early downbeat repeated across both signals is an anchor even
    # when later syncopation moves the emphasis onto the offbeats.
    anchor=next((a for a in p1[:5] if a<240./rate and np.min(abs(p2[:6]-a))<.055),None)
    if slower and other[0]*2==rate:
        _,_,dist,_=_pulse_profile(view[:,0],rates,60.)
        if dist[0]>.70 and dist[0]>dist[1]+.35 and anchor is not None:
            cadence=120./rate
            start=t[(t>=anchor-.05)&(t<anchor+5*cadence-.05)]
            if len(start)>=4 and np.sum(np.abs(_cycle(start-anchor,cadence))<.055)>=4:
                phase=_cycle(anchor,4*cadence)
                return (other[0],phase,True,min(quality,other[3])),True
    # A confident pattern of alternating strong beats can resolve which
    # quarter note opens the bar without changing the original beat rate.
    if not bar and other[2] and other[3]>.8 and other[0] in (rate,2*rate) and anchor is not None:
        beat=60./rate
        if (abs(_cycle(anchor-phase,beat))<.055 and
                abs(_cycle(anchor-other[1],240./other[0]))<.065):
            aligned=phase+round((anchor-phase)/beat)*beat
            return (rate,_cycle(aligned,4*beat),True,quality),True
    return first,False

def estimate(y,bpm,origin,manual,limit,report,drums=None):
    """A confident meter can correct the tempo, but never an explicit BPM."""
    base=(int(bpm),float(origin))
    duration=len(y)/22050
    if duration<7. or not MODEL.is_file():
        return (*base, "" if duration<7. else "未安装节拍模型，使用原声测速")
    try:
        report("Beat This! · 核对原曲速度和小节线")
        activation=predict(y)
        result=choose(activation,bpm,origin,manual)
        if result is None:
            return (*base, "节拍不稳定，保留原声测速")
        consulted=False
        if drums is not None:
            try:
                result,consulted=meter_check(activation,result,drums,bpm,origin,manual)
            except Exception as exc:
                import sys
                print("保留原曲节拍结果：%s"%exc,file=sys.stderr)
        chosen,_,meter,_=result
        offset=align(y,base,result)
        if (duration-min(0,offset))*chosen > limit*240+.00001:
            return (*base, "校拍后超出工程长度，保留原声测速")
        description=("已校准小节线" if meter else "已校准拍点") + " · %d BPM"%chosen
        if consulted:
            description += " · 鼓轨复核"
        if chosen!=bpm:
            description += "（初估 %d）"%bpm
        if offset<-.5*60/chosen:
            description += " · 保留弱起"
        report(description)
        return int(chosen),float(offset),description
    except Exception as exc:
        import sys
        print("节拍复核不可用：%s"%exc,file=sys.stderr)
        return (*base, "节拍复核不可用，使用原声测速")

def _read_reference(path,duration):
    import soundfile as sf
    import math
    if not path or not Path(path).is_file():
        return None
    with sf.SoundFile(path) as f:
        if (not 8000<=f.samplerate<=192000 or f.channels>2 or f.channels<1 or
            abs(len(f)/f.samplerate-duration)>.07):
            return None
        count=round(duration*22050)
        y=np.zeros(count,'f')
        common=math.gcd(f.samplerate,22050)
        for left in range(0,len(f),f.samplerate*30):
            offset=left*22050//f.samplerate
            block=f.read(f.samplerate*30,dtype='float32',always_2d=True).mean(1)
            if not np.isfinite(block).all():
                return None
            if f.samplerate!=22050:
                block=signal.resample_poly(block,22050//common,f.samplerate//common)
            n=min(count-offset,len(block))
            if n>0:
                y[offset:offset+n]=block[:n]
    return y


def probe(work,job,report):
    """Return a suggestion for the editor. Do not relabel audio or change notes."""
    import json, drum_notes
    from stem_score import read_mono
    score=job['Project']
    available=[(i,p) for i,p in enumerate(score.get('StemFiles') or []) if p and Path(p).is_file()]
    if not available:
        raise ValueError("没有找到可用的分轨录音。")
    report("从现有录音分析速度和第一拍")
    idx,drum=next(((i,p) for i,p in available if score['Kinds'][i]==2),available[0])
    wave=read_mono(drum)
    duration=len(wave)/22050
    try:
        full=_read_reference(score.get("ReferenceFile"),duration)
    except (RuntimeError,ValueError,OSError):
        full=None
    if full is None:
        full=wave.copy()
        for t,p in available:
            if t==idx:
                continue
            op=read_mono(p)
            if len(op)==len(full):
                full+=op
        full/=max(1.,float(np.max(np.abs(full))))
    def rms(y):
        return np.sqrt(np.mean(y[::8]**2))
    level=rms(full)
    if max(level,rms(wave))<.00002:
        raise ValueError("录音太安静，无法估计速度。")
    use=wave if score['Kinds'][idx]==2 and rms(wave)>.04*level else full
    bpm,start=drum_notes.grid(use,22050,0,full)
    rate,offset,description=estimate(full,bpm,start,0,job.get("MaxBars",512),report,
                                    use if use is not full and score.get("MixedRecording") else None)
    output=dict(Tempo=rate,Offset=offset,Description=description or "根据原声起音估计")
    (work/'clock.json').write_text(json.dumps(output),'utf-8')
