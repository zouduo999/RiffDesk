"""Transcribe existing WAVs on the project timebase, preserving all other tracks."""
from pathlib import Path
import json
import numpy as np
import soundfile as sf
from scipy.signal import resample_poly
import drum_notes
import pitch_notes
import guitar_score
import guitar_parts
import vocal_notes


def read_mono(filename):
    with sf.SoundFile(filename) as src:
        if src.channels not in (1,2) or src.samplerate not in (22050,44100):
            raise ValueError("分轨需要 22.05 或 44.1 kHz 的 WAV 文件。")
        if len(src)>src.samplerate*3073:
            raise ValueError("分轨超出工程长度上限。")
        mono=src.read(dtype='float32',always_2d=True).mean(axis=1)
        if not np.isfinite(mono).all():
            raise ValueError("录音含有无效采样。")
        return resample_poly(mono,1,2) if src.samplerate==44100 else mono



def routed_mono(score, track):
    """Rebuild the selected take before extracting notes, preserving original files."""
    files=score['StemFiles']
    source=read_mono(files[track])
    maps=score.get('StemMap')
    if not maps or not maps[track]:
        return source
    route=np.asarray(maps[track],dtype=int)
    ids=set(route.tolist())
    if len(route)>8192 or any(i<0 or i>=len(files) or score['Kinds'][track]!=score['Kinds'][i]
                              or not files[i] for i in ids):
        raise ValueError('声部选段引用的分轨无效。')
    step=15/(score.get('ReferenceBpm') or score['Bpm'])
    origin=score.get('ReferenceOrigin',0.)
    result=source.copy()
    # Use the same five-millisecond transitions as the stereo playback bus.
    fade=55
    for other in ids-{track}:
        alt=read_mono(files[other])
        if len(alt)!=len(source):
            raise ValueError('交换声部需要两条时长相同的分轨。')
        changes=np.diff(np.r_[0,(route==other).astype(np.int8),0])
        for a,b in zip(np.flatnonzero(changes>0),np.flatnonzero(changes<0)):
            left=round((origin+a*step)*22050)
            right=round((origin+b*step)*22050)
            begin=max(0,left-fade)
            end=min(len(source),right+fade)
            if begin>=end:
                continue
            lo=max(begin,min(end,left+fade))
            hi=max(lo,min(end,right-fade))
            result[lo:hi]=alt[lo:hi]
            for start,stop in ((begin,lo),(hi,end)):
                if stop<=start:
                    continue
                part=slice(start,stop)
                p=np.arange(start,stop)
                ramp=(fade+np.minimum(p-left,right-p))/(2*fade)
                result[part]+=ramp*(alt[part]-source[part])
        del alt
    return result


def transcribe(work,job,report):
    score=job['Project']
    tracks=job['Tracks']
    kinds=score["Kinds"]
    files=score["StemFiles"]
    if not tracks or any(i<0 or i>=len(kinds) or not files[i] for i in tracks):
        raise ValueError("请选择带分轨录音的轨道。")
    seconds=15/(score.get("ReferenceBpm") or score["Bpm"])
    origin=score.get("ReferenceOrigin",0.)
    steps=score["Bars"]*16
    # Projects created in separation-only mode have no time offset. Recover
    # the grid once, before any notation exists. Never move earlier edits.
    suggested=score.get("BeatOriginHint")
    if not score.get("StemMap") and not score["Notes"] and not origin and suggested is not None:
        import math
        count=math.ceil((score["SourceDuration"]-suggested)/(16*seconds)-1e-7)
        if 0<count<=job.get("MaxBars",512) and -16*seconds<=suggested<=1:
            score["Bars"]=max(count,score["Bars"])
            steps=score["Bars"]*16
            origin=score["ReferenceOrigin"]=suggested
            score["BeatSummary"]="已应用分轨时核对的起拍 · %d BPM"%score["ReferenceBpm"]
            report("已应用分轨时核对的起拍")
        score.pop("BeatOriginHint",None)
    elif not score.get("StemMap") and not score["Notes"] and not origin and score.get("ReferenceBpm") and 2 in kinds and not job.get("LockedGrid"):
        drum=kinds.index(2)
        if files[drum] and all(Path(f).is_file() for f in files if f):
            report("用底鼓、军鼓和开头的录音核对起拍")
            leading=np.zeros(24255,dtype=np.float32)
            for f in files:
                if not f:
                    continue
                with sf.SoundFile(f) as src:
                    head=src.read(round(src.samplerate*1.1),dtype='float32',always_2d=True)
                    if src.samplerate==44100:
                        head=head[::2]
                    n=min(len(head),len(leading))
                    leading[:n]=np.maximum(leading[:n],np.max(np.abs(head[:n]),axis=1))
            _,adjusted=drum_notes.grid(read_mono(files[drum]),22050,score["ReferenceBpm"],leading)
            if adjusted>0:
                origin=score["ReferenceOrigin"]=adjusted
                report("起拍已对齐至 %.3f 秒"%adjusted)
    guitar=score.get("GuitarTuning") or pitch_notes.STANDARD[0]
    bass=score.get("BassTuning") or pitch_notes.STANDARD[1]
    new={}
    # Only the explicitly linked spatial pair shares a bleed check. A pair
    # manually added to the project might really double the same material.
    spatial=[i for i,k in enumerate(kinds) if k==0 and files[i] and
             Path(files[i]).stem in ("吉他 1 · 左","吉他 2 · 右")]
    if len(spatial)==2 and any(t in tracks for t in spatial) and all(Path(files[t]).is_file() for t in spatial):
        report("交叉核对左右吉他的串音和八度")
        audio_pair=[routed_mono(score,t) for t in spatial]
        parts=[pitch_notes.extract(x,22050,0,seconds,origin,steps,guitar) for x in audio_pair]
        new.update(zip(spatial,guitar_parts._remove_bleed(parts,guitar,audio_pair,22050,seconds,origin)))
        del audio_pair
    changed=set()
    smart_vocal=bool(job.get("SmartVocal", not score.get("ClassicVocal", False)))
    vocal_details=[]
    for idx,t in enumerate(tracks):
        label=score["Names"][t]
        report("生成谱面  %d / %d  ·  %s"%(idx+1,len(tracks),label))
        if not Path(files[t]).is_file():
            raise ValueError("找不到「"+label+"」的分轨 WAV，请恢复文件后重试。")
        signal=routed_mono(score,t)
        k=kinds[t]
        if k==2:
            kit=score.get("DrumKit")
            hints=[]
            supported=set()
            notes=drum_notes.extract(signal,22050,seconds,origin,steps,not kit or kit["Track"]!=t,hints)
            if notes:
                score["RhythmHints"]=hints
                score["RhythmTrack"]=t
            if kit and kit['Track']==t:
                report("根据四路录音复核鼓谱")
                notes=drum_notes.verify_kit(notes,kit['Files'],seconds,origin,steps,signal,supported)
            import drum_ai
            original=score.get("ReferenceFile") if score.get("MixedRecording") else None
            notes,info=drum_ai.review(files[t],notes,signal,seconds,origin,steps,report,supported,original)
            if notes:
                score["DrumAnalysis"]=info
        elif k==4:
            notes=vocal_notes.extract(signal,22050,seconds,origin,steps,
                                      smart_vocal,report,vocal_details)
        else:
            notes=new.get(t)
            if notes is None:
                tuning=guitar if k==0 else bass if k==1 else None
                notes=pitch_notes.extract(signal,22050,k,seconds,origin,steps,tuning)
            if k==0:
                notes=guitar_score.verify(signal,notes,guitar,seconds,origin,steps)
        if notes:
            changed.add(t)
            new[t]=[dict(n,Track=t) for n in notes]
            score['UseStem'][t]=True
    if any(kinds[t]==4 for t in changed):
        score["ClassicVocal"]=not smart_vocal
        score["VocalAnalysis"]=" · ".join(vocal_details)
    score["PlaybackRevision"]=1
    if not changed:
        raise ValueError("没有找到可靠的音符，原来的谱面和分轨已保留。")
    score["Notes"]=[n for n in score["Notes"] if n["Track"] not in changed]
    for t in sorted(changed):
        score["Notes"].extend(new[t])
    (work/"result.riff").write_text(json.dumps(score,separators=(",",":")),encoding="utf8")
    (work/"changed.txt").write_text(",".join(map(str,sorted(changed))),encoding="ascii")
