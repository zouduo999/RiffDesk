"""Offline second opinion for drum onsets. See 扒谱组件/ADTOF-来源.txt."""
from functools import lru_cache
from pathlib import Path
from audio_runtime import MODELS

import numpy as np
from scipy import fft, signal, ndimage
import soundfile as sf

MODEL = MODELS / "adtof-frame.onnx"


@lru_cache(maxsize=1)
def session():
    import sys
    try:
        import onnxruntime as ort
    except ModuleNotFoundError:
        if sys.version_info[:2] != (3,12):
            raise
        sys.path.insert(0,str(MODEL.parent/"win64-cp312"))
        import onnxruntime as ort
    opts = ort.SessionOptions()
    opts.intra_op_num_threads = 3
    opts.inter_op_num_threads = 1
    return ort.InferenceSession(str(MODEL),opts,providers=["CPUExecutionProvider"])


def bands():
    # 12 bands per octave. Coincident FFT bins at low frequencies collapse.
    edges = np.unique(np.rint(20*2**(np.arange(120)/12)*2048/44100)).astype(int)
    left,mid,right = edges[:-2],edges[1:-1],edges[2:]
    freq = np.arange(1024)[:,None]
    triangles = np.maximum(0,np.minimum((freq-left)/(mid-left),(right-freq)/(right-mid)))
    return (triangles/triangles.sum(0)).astype('f')


def analyze(path,gain=1.0):
    # Keep 1.5 s of recurrent context on each side of an interior slice.
    bank = bands()
    net = session()
    window = np.hanning(2048).astype('f')
    with sf.SoundFile(path) as source:
        if not 8000<=source.samplerate<=192000 or not 0<len(source)<=source.samplerate*3073:
            raise ValueError("鼓组采样率或长度不支持模型复核。")
        import math
        divisor=math.gcd(44100,source.samplerate)
        up,down=44100//divisor,source.samplerate//divisor
        total=(len(source)*up+down//2)//down
        size = total//441+1
        output = np.zeros((size,5),'f')
        for base in range(0,size,1200):
            end = min(size,base+1200)
            a,b = max(base-150,0),min(size,end+150)
            first,last = a*441-1024,(b-1)*441+1024
            # An older project may contain 22.05 kHz stems. Include filter
            # context so the sample-rate conversion never resets at a seam.
            # Use a source index that also lies on a whole destination
            # sample. This keeps fractional resampling aligned across blocks.
            extra = 32*max(1,(down+up-1)//up) if up!=down else 0
            left = max(0,(first*down//up-extra)//down*down)
            right = min(len(source),(last*down+up-1)//up+extra)
            source.seek(left)
            data = source.read(right-left,dtype='float32',always_2d=True).mean(axis=1)
            if up!=down:
                data = signal.resample_poly(data,up,down)
            offset=left*up//down
            data = data[max(0,first)-offset:min(last,total)-offset]
            data = np.pad(data,(max(0,-first),max(0,last-total)))
            if gain!=1.0:
                data *= gain
            frames = np.lib.stride_tricks.sliding_window_view(data,2048)[::441]
            power = np.abs(fft.rfft(frames*window))[:,:1024]
            features = np.log10(1+power@bank)
            pred = net.run(None,{'logbands':features[None]})[0][0]
            output[base:end] = pred[base-a:end-a]
    if not np.isfinite(output).all():
        raise ValueError("鼓点模型输出异常。")
    return output


def candidates(p,dt,origin,n):
    """Return peak confidence at grid locations and at potential second strokes."""
    scores = np.zeros((n,5),'f')
    doubles = np.zeros((n,2),'f')
    for c in range(5):
        onsets = signal.find_peaks(np.pad(p[:,c],1),height=.09,
                                   distance=3 if c<2 else 4,prominence=.045)[0]-1
        for idx in onsets:
            where = (idx*.01+.004-origin)/dt
            step = int(np.floor(where+.5))
            if not 0<=step<n:
                continue
            value = p[idx,c]
            if c<2 and abs(step-where)>.30:
                prev = int(np.floor(where))
                if 0<=prev<n:
                    doubles[prev,c] = max(value,doubles[prev,c])
            scores[step,c] = max(scores[step,c],value)
    return scores,doubles


def features(x,dt,origin,n):
    import drum_notes as dn
    env = dn._envelopes(x,22050)
    flux = dn._attacks(env)
    idx = np.rint((np.arange(n)*dt+origin+.008)/dn._DT).astype(int)
    attack = ndimage.maximum_filter1d(flux,2*max(1,round(.40*dt/dn._DT))+1,axis=0)
    start = idx.clip(0,len(env)-1)
    attack = attack[start]
    decay = flux.copy()
    scale = np.maximum(np.percentile(env,98.5,axis=0),np.max(env,axis=0)*.14)
    decay[:] = env/np.maximum(scale,max(float(scale.max())*.045,.00009))
    tail = ndimage.uniform_filter1d(decay,5,axis=0)[(start+7).clip(0,len(env)-1)]
    code = np.hstack([attack,tail*.6])
    code /= np.maximum(.001,np.linalg.norm(code,axis=1,keepdims=True))
    return attack,code


def verify_pairs(x,dt,org,table):
    """Reject a ringing single hit assigned to both halves of a cell."""
    paired = [(k,h) for k,h in table.items() if h.get('Second')]
    if not paired:
        return
    # A high-pass onset envelope sampled at ~1 ms is short enough to see
    # real double kicks even when low-frequency resonance spans both beats.
    hp = signal.butter(2,420,fs=22050,btype="highpass",output="sos").astype('f')
    peaks = []
    block = 22050*24
    for start in range(0,len(x),block):
        origin = max(start-2205,0)
        z = signal.sosfilt(hp,x[origin:start+block+2205])
        env = np.sqrt(np.maximum(ndimage.uniform_filter1d(z*z,80)[::22],0))
        rise = env-np.pad(env,(5,0))[:len(env)]
        idx = signal.find_peaks(rise,distance=max(1,int(dt*265)),height=.00002)[0]
        for j in idx:
            sample = origin+22*j
            if start<=sample<start+block:
                peaks.append((sample/22050,rise[j]))
    times = np.array([t for t,_ in peaks])
    levels = np.array([v for _,v in peaks])
    for (s,row),hit in paired:
        start = org+s*dt+.004
        i,j = np.searchsorted(times,[start-.23*dt,start+.73*dt])
        strength = levels[i:j]
        offsets = (times[i:j]-start)/dt
        limit = .16*strength.max() if len(strength) else 0
        if not any(a<.25 and .31<=b-a<=.69 and b>=.25 and min(u,v)>=limit
                   for a,u in zip(offsets,strength) for b,v in zip(offsets,strength)):
            hit.pop('Second',None)


def fuse(notes,x,p,dt,org,n,supported=None,descriptors=None):
    """Reconcile independent evidence, retaining open/closed hats and double hits."""
    import drum_notes as dn
    if not len(x) or len(p)<10 or max(float(np.max(x)),-float(np.min(x)))<.0001:
        return notes
    a,double = candidates(p,dt,org,n)
    if np.sum(a>.42)<3:
        return notes
    attack,code = descriptors if descriptors is not None else features(x,dt,org,n)
    table = {(h['Step'],h['Row']):dict(h) for h in notes}
    base = np.zeros((n,5),bool)
    for step,row in table:
        base[step,(4,3,3,2,1,0)[row]] = True
    # Find clean snare examples in this recording. If a similar attack
    # repeatedly comes from a kick + hat combination, require stronger proof.
    anchors = np.flatnonzero(base[:,1] & (a[:,1]>.53) & (a[:,0]<.25) & (a[:,2]<.3))
    snare_match = np.ones(n)
    typical = np.zeros(6)
    if len(anchors)>=4:
        choices=anchors[np.linspace(0,len(anchors)-1,min(48,len(anchors)),dtype=int)]
        snare_match=(code@code[choices].T).max(axis=1)
        typical = np.median(attack[choices],axis=0)
    # A model can be unreliable for a single instrument (e.g. an unusual hat).
    # Retain the time-domain detector in that case.
    count = (a>.42).sum(0)
    primary = (count>=4) & (count>=base.sum(0)*.38)
    reliable = np.sum(a>.65)>max(4,.18*len(notes))
    dense_toms = count[2]>max(12,3*base[:,2].sum()) and not reliable
    metal = np.maximum(a[:,3],a[:,4])
    cymbals = base[:,3] | base[:,4]
    trust_metal = np.sum(metal>.45)>=max(5,.50*np.sum(cymbals))
    regular_hats = np.sum(a[:,3]>.5)>=max(5,.20*np.sum(cymbals))
    regular_cymbals = np.sum(a[:,4]>.62)>max(8,.30*np.sum(cymbals))
    clean_kick = np.flatnonzero((a[:,0]>.5) & (a[:,1]<.25))
    kick_level = np.median(attack[clean_kick,0]) if len(clean_kick)>=4 else 0
    # In a fill with a clearly recognized tom or snare, the bass-band
    # resonance is often not a second, simultaneous kick.
    confident = np.sum(a>.5)>=max(3,.3*len(notes))
    for step in range(n):
        if not base[step].any():
            if a[step].max()<.18:
                continue
            # A short recurrent context can give non-zero predictions in a
            # silent pre-roll, in breaks or beyond the last audible attack.
            center=org+step*dt
            region=x[max(0,int((center-.5*dt)*22050)):max(0,int((center+.5*dt+.015)*22050))]
            if not len(region) or np.max(np.abs(region))<.0001:
                continue
        kick,snare,tom,hat,crash = a[step]
        low,body,mid,wire,high,air = attack[step]
        def add(row,dynamic):
            key=(step,row)
            if key not in table:
                vel=int(np.clip(round(26+60*np.sqrt(max(dynamic,.04))),12,100))
                table[key]=dict(Track=2,Row=row,Step=step,Fret=0,Length=1,Velocity=vel)
        def remove(row):
            if supported and (step,row) in supported:
                return
            hit = table.get((step,row))
            if not hit:
                return
            if hit.get("Second") and row in (4,5):
                c = 5-row
                if a[step,c]>=.07 or double[step,c]>=.10:
                    return
            del table[step,row]
        if kick>=.43 or kick>=.24 and low>max(.17,.24*kick_level) and kick>tom:
            add(5,low)
        elif (kick<.095 and confident and
              (low<.58 and (kick_level>.36 or len(notes)<60 and count[2]>1) or
               max(tom,snare)>.40 and (low<.75*body or tom>.5 or kick_level>0 and low<.52*kick_level))):
            remove(5)
        elif (base[step,0] and kick<.15 and
              (primary[0] and low<.46 and (reliable or max(snare,tom,hat,crash)>.46)
               or kick_level>1.5 and low<.50*kick_level)):
            remove(5)
        # Independently struck shells may coincide with cymbals or kicks.
        drum_energy = .5*body+.3*mid+.2*wire
        compound = max(kick,hat,crash)>.39
        familiar = (body>=.60*typical[1] and mid>=.50*typical[2] and snare_match[step]>.73)
        rolling = (snare>.54 and tom<.18 and
                   np.sum(a[max(0,step-2):step+3,1]>.50)>=3 and
                   body>.33*typical[1] and wire<1.15*body)
        clear_shell = mid>.6*typical[2] and body>.5*typical[1]
        stacked = body>.7 and mid>.7 and min(tom,snare)>.28
        distinct = (snare>.39 and snare>tom+.18 and max(kick,hat,crash)<.55 and confident
                    and not supported)
        if stacked or distinct or (snare>.33 and snare>tom and (familiar or rolling or not compound and snare>.7 and clear_shell)
                and (not compound or snare>.62 or snare_match[step]>.93 and drum_energy>.42)):
            add(4,drum_energy)
            if tom<.16:
                remove(3)
        elif base[step,1] and snare<.12 and reliable and max(kick,tom,hat,crash)>.48:
            remove(4)
        if (tom>.66 or tom>.5 and not compound and not dense_toms) and tom>snare and max(body,mid)>.17:
            add(3,.6*body+.4*mid)
            if snare<.14:
                remove(4)
        elif base[step,2] and reliable and not stacked and (tom<.13 or snare>tom+.28):
            remove(3)
        if metal[step]>=.29:
            if crash>hat and (crash>.58 or regular_cymbals and crash>.34) and (trust_metal or not cymbals[step]):
                if not cymbals[step] and kick>.56 and air<.32 and not regular_cymbals and crash<.77:
                    continue
                if hat<.29:
                    remove(1);remove(2)
                add(0,max(high,air))
            elif hat>=.31 and (not cymbals[step] or crash<.2) and (hat>.41 or snare<.34):
                if crash<.2 and hat>.53:
                    remove(0)
                if (step,1) not in table and (step,0) not in table:
                    add(2,air)
            elif not cymbals[step] and max(air,high)>.22 and max(snare,kick)<.35:
                add(0 if crash>hat else 2,air)
        elif metal[step]<.14 and ((trust_metal and (regular_hats or regular_cymbals or max(kick,snare,tom)>.55)) or
                (kick>.55 and air<.36 and low>air*1.6 and count[4]>10)):
            remove(0);remove(1);remove(2)
    dn._quick_pairs(x,22050,dt,org,table)
    verify_pairs(x,dt,org,table)
    return [table[key] for key in sorted(table)]


def assign_timing(hits,p,dt,org,n):
    """Record performance offsets at 480 ppqn, without moving grid cells."""
    peaks = []
    for c in range(5):
        idx = signal.find_peaks(np.pad(p[:,c],1),height=.17,distance=3,prominence=.06)[0]-1
        peaks.append((idx*.01+.004-org)/dt)
    for h in hits:
        c=(4,3,3,2,1,0)[h["Row"]]
        stroke = peaks[c]
        step = h["Step"]
        pair = bool(h.get("Second"))
        for field,pos in (("Pulse",step),("SecondPulse",step+.5)):
            if field=="SecondPulse" and not pair:
                continue
            j = np.searchsorted(stroke,pos)
            near = stroke[max(0,j-1):j+1]
            if not len(near):
                continue
            shift = min(near-pos,key=abs)
            # Half-open quantization cells ensure one peak can belong to only
            # one note. Split cells keep both attacks in their own halves.
            if abs(shift)>=(.25 if pair else .5):
                continue
            delta = int(np.clip(round(120*shift),-29 if pair else -59,29 if pair else 59))
            if delta and (step>0 or pos>0 or delta>0):
                h[field] = delta


def model_gain(wave):
    """Compensate low-level recordings without altering samples or pumping between hits."""
    peak=max(float(np.max(wave)),-float(np.min(wave))) if len(wave) else 0
    if .0005<=peak<.12:
        return min(24., .38/peak)
    return 1.


def reference_view(filename,p):
    """Use the mix only when its duration and content make it a second source."""
    if not filename or not Path(filename).is_file():
        return None
    info=sf.info(filename)
    if abs(info.duration*100-len(p))>2.01:
        return None
    r=analyze(filename)
    if abs(len(p)-len(r))>1:
        return None
    if len(r)<len(p):
        r=np.pad(r,((0,1),(0,0)))
    r=r[:len(p)]
    if np.abs(p-r).mean() < .16*max(.0001,float(p.mean())):
        return None
    return r


def consensus(notes,p,r,dt,org,n,attack,supported=None,wave=None):
    """Recheck mixed material against the same instants in the complete recording."""
    a,_=candidates(p,dt,org,n)
    b,_=candidates(r,dt,org,n)
    blended=.65*p+.35*r
    vote,_=candidates(blended,dt,org,n)
    table={(h['Step'],h['Row']):h for h in notes}
    rows=(5,4,3,2,0)
    lane=(4,3,3,2,1,0)
    known=np.zeros((n,5),bool)
    for s,row in table:
        known[s,lane[row]]=True
    both=(a>.26)&(b>.16)
    shared=both.sum(axis=0)
    strong=(a>.46).sum(axis=0)
    if shared.sum()<max(8,.24*len(table)) or strong.sum()<.25*len(table):
        return notes,p
    # Only promote a view to an authority for a particular drum if it
    # already recovers a useful number of hits in that recording.
    high=(vote>.43).sum(axis=0)
    thresholds=np.array([.30,.17,.52,.36,.42])
    wanted=vote>=thresholds
    present=known.sum(axis=0)
    reliable=(strong>=3)&(shared>=2)&(high>=.28*present)
    # Avoid doubling a steady kick or hi-hat line as an extra snare.
    snare_bias=wanted[:,1].sum()>max(6,1.65*present[1]) and np.sum(wanted[:,1]&~known[:,1]&wanted[:,[0,3,4]].any(axis=1))>.55*present[1]
    for s,row in list(table):
        c=lane[row]
        if table[s,row].get("Second"):
            continue
        if wanted[s,c] or a[s,c]>=thresholds[c]*.83:
            continue
        # A close microphone may capture a very soft shell hit. It may
        # also contain a trace of another, much stronger drum.
        protected=supported and (s,row) in supported
        if c==0 and (not reliable[c] or protected and a[s,c]>.10):
            continue
        if c==1 and (not reliable[c] or protected and a[s,c]>.055):
            continue
        if c==2 and max(vote[s,0],vote[s,1])<.27 and protected:
            continue
        if c in (3,4) and strong[3]+strong[4]<.16*(present[3]+present[4]):
            continue
        if vote[s,c]<thresholds[c]*.74 and b[s,c]<max(.21,thresholds[c]):
            del table[s,row]
    for s,c in zip(*np.nonzero(wanted)):
        s,c=int(s),int(c)
        row=rows[c]
        if (s,row) in table or c==3 and (s,1) in table:continue
        if c==1 and snare_bias and (vote[s,1]<.46 or max(vote[s,0],vote[s,3],vote[s,4])>.3):
            continue
        if a[s,c]<.08 or c==0 and a[s,c]<.14 or c==2 and a[s,c]<.28:
            continue
        if c==1 and a[s,c]<.16 and b[s,c]<.12:continue
        if c==3 and a[s,c]<.32:continue
        low,body,mid,wire,high,air=attack[s]
        if max(attack[s])<.055:continue
        if wave is not None:
            start=max(0,int((org+(s-.5)*dt)*22050))
            end=max(0,int((org+(s+.5)*dt+.015)*22050))
            block=wave[start:end]
            if not len(block) or np.max(np.abs(block))<.0001:
                continue
        strength=(low,.45*body+.35*mid+.2*wire,.65*body+.35*mid,air,max(high,air))[c]
        velocity=int(np.clip(round(26+60*np.sqrt(max(strength,.04))),12,100))
        table[s,row]=dict(Track=2,Row=row,Step=s,Fret=0,Length=1,Velocity=velocity)
    if not table:
        return notes,p
    return [table[key] for key in sorted(table)],blended


def review(path,notes,wave,dt,origin,steps,report,supported=None,reference=None):
    """An optional model may fail without invalidating a working extraction."""
    if not MODEL.is_file():
        return notes,"未安装鼓点模型，使用原声检测"
    try:
        report("ADTOF · 交叉核对鼓点与击打时间")
        p=analyze(path,model_gain(wave))
        other=None
        if reference and len(wave)>=22050*2:
            try:
                other=reference_view(reference,p)
            except Exception as exc:
                import sys
                print("原曲不可用于交叉核对：%s"%exc,file=sys.stderr)
        descriptors=features(wave,dt,origin,steps) if other is not None else None
        result=fuse(notes,wave,p,dt,origin,steps,supported,descriptors)
        compared=False
        if other is not None and result:
            report("用原曲复核分轨中的鼓点")
            result,combined=consensus(result,p,other,dt,origin,steps,descriptors[0],supported,wave)
            compared=combined is not p
            p=combined
        if not result:
            return notes,"鼓点证据不足，保留原声检测"
        result=[dict(h) for h in result]
        assign_timing(result,p,dt,origin,steps)
        original={(h["Step"],h["Row"]):h for h in notes}
        changes=0
        for h in result:
            base=original.get((h["Step"],h["Row"]))
            if base is None or bool(base.get("Second"))!=bool(h.get("Second")):
                h["DrumCheck"]=1
                changes+=1
        text="ADTOF 鼓点与落点已复核"+(" · 含原曲对照" if compared else "")
        report(text+" · %d 处可复听"%changes)
        return result,text
    except Exception as exc:
        import sys
        print("鼓点复核失败：%s"%exc,file=sys.stderr)
        msg="鼓点模型不可用，已保留原声检测"
        report(msg)
        return notes,msg
