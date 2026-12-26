"""Local guitar transcription. Basic Pitch attacks + TabCNN-GuitarProFX string evidence.

The 120-tick sub-grid preserves performed pick times. Frets always come from
the chosen tuning, never by copying a classifier's standard-E fret number.
"""
from functools import lru_cache
import numpy as np
from scipy.fft import rfft
from scipy.sparse import csr_matrix
import pitch_notes
from scipy.signal import find_peaks
from itertools import groupby
d = pitch_notes.COMPONENTS
_H = pitch_notes.STRIDE / (pitch_notes.KEPT_FRAMES * pitch_notes.RATE)
_T = 512 / 22050
_STANDARD = pitch_notes.STANDARD[0]

@lru_cache(maxsize=1)
def _cqt():
    data=(d/'tabcnn-cqt.bin').read_bytes()
    header=np.frombuffer(data,'<i4',4)
    if tuple(header)!=(192,32768,16385,512):raise ValueError("CQT")
    lengths=np.frombuffer(data,'<f4',192,24)
    lo,hi=np.frombuffer(data,'<i4',384,792).reshape(2,-1)
    re,im=np.frombuffer(data,'<f4',offset=2328).reshape(2,-1)
    ptr=np.r_[0,np.cumsum(hi-lo)]
    ind=np.concatenate([np.arange(i,j) for i,j in zip(lo,hi)])
    matrix=csr_matrix((re+1j*im,ind,ptr),shape=(192,16385))
    return matrix,np.sqrt(lengths)
def cqt(audio):
    bank,scale=_cqt()
    frames=np.lib.stride_tricks.sliding_window_view(np.pad(audio,16384),32768)[::512]
    out=np.empty((len(frames),192),'f')
    for i in range(0,len(frames),64):
        block=rfft(frames[i:i+64],axis=1)
        out[i:i+len(block)]=np.abs((bank@np.ascontiguousarray(block.T)).T)/scale
    return out
@lru_cache(maxsize=1)
def _model():
    pitch_notes._session()
    import onnxruntime as ort
    opt=ort.SessionOptions()
    opt.intra_op_num_threads=3
    opt.inter_op_num_threads=1
    return ort.InferenceSession(str(d/"tabcnn-gpfx.onnx"),opt,providers=['CPUExecutionProvider'])
def probabilities(C,tuning=_STANDARD):
    # Transpose the CQT (2 bins per semitone) for uniformly detuned strings.
    # In drop tunings the sixth string is handled separately at assignment.
    shift = int(2*(tuning[0]-64))
    if shift:
        C = np.roll(C, -shift, axis=1)
        if shift < 0:
            C[:,:-shift] = 0
        else:
            C[:,-shift:] = 0
    feats=20*np.log10(np.maximum(C,1.e-5))
    feats=np.maximum(feats,feats.max()-80.)
    feats=(feats-feats.min())/(feats.max()-feats.min()+1.e-9)
    model=_model()
    frame=np.lib.stride_tricks.sliding_window_view(np.pad(feats,((4,4),(0,0))),9,axis=0)[:,:,:,None]
    out=np.empty((len(frame),6,21),'f')
    for i in range(0,len(frame),192):
        block=np.ascontiguousarray(frame[i:i+192],dtype='f')
        pred=model.run(None,{model.get_inputs()[0].name:block})[0]
        out[i:i+len(block)]=pred
    return np.exp(out)

def _evidence(probs, tuning):
    # Sum evidence for sounding pitches playable in multiple places. For a
    # dropped low string, class k still refers to the sounding pitch in E.
    heat = np.zeros((len(probs), 88), "f")
    for string, first in enumerate(reversed(_STANDARD)):
        k = first + tuning[0] - 64 - 21
        begin,end = max(0,k),min(88,k+20)
        if begin<end:
            heat[:,begin:end] += probs[:,string,1+begin-k:1+end-k]
    return np.minimum(heat,1.)


def _propose(frames, onsets, heat, tuning):
    candidates = []
    lo,hi=max(0,min(tuning)-21),min(87,max(tuning)+3)
    for j in range(lo,hi+1):
        y = frames[:,j]
        h = heat[:,j]
        if y.max() < .125 and h.max() < .31:
            continue
        p = onsets[:,j]
        # Include edge samples; scipy's default peak finder skips t=0.
        peaks = find_peaks(np.pad(p,1), height=.28, prominence=.045, distance=4)[0]-1
        active = np.flatnonzero(np.diff(np.r_[0,(y>.23).astype('i1')])>0)
        fresh = np.flatnonzero(np.diff(np.r_[0,(h>.35).astype('i1')])>0)
        proposals = {int(i) for i in peaks if y[max(0,i-2):i+8].max()>.11 or
                     h[max(0,int(i*_H/_T)-1):int(i*_H/_T)+4].max(initial=0)>.24}
        for t in sorted(list(active+2)+list(np.rint(fresh*_T/_H).astype(int))):
            if t>=len(p) or any(i in proposals for i in range(t-4,t+5)):
                continue
            a,b=max(0,t-3),min(len(p),t+4)
            i=a+p[a:b].argmax()
            if p[i]<.24:
                i=t
            if not any(q in proposals for q in range(i-3,i+4)):
                proposals.add(int(i))
        candidates.extend((i,j) for i in proposals)
    return np.array(sorted(candidates),dtype=int).reshape(-1,2)


def _features(frames,onsets,heat,C,picks):
    """Evidence local to an attack. No song, tempo, or absolute time features."""
    pos, j = picks.T
    def sample(a,index,span,columns=j):
        return a[np.clip(index[:,None]+np.array(span),0,len(a)-1),columns[:,None]]
    idx=np.rint(pos*_H/_T).astype(int)
    before = sample(frames,pos,range(-9,-1))
    after = sample(frames,pos,range(-2,17))
    hit = sample(onsets,pos,range(-4,7))
    tab = sample(heat,idx,range(-3,10))
    feats = [onsets[pos,j],hit.max(1),hit[:,2:7].mean(1),
             hit[:,4]-np.minimum(hit[:,:4].min(1),hit[:,5:].min(1)),
             frames[pos,j],before[:,:5].mean(1),before[:,-3:].mean(1),
             after[:,2:6].mean(1),after[:,6:10].mean(1),after[:,10:].mean(1),
             after[:,:10].max(1),np.mean(after>.27,axis=1),
             after[:,2:8].mean(1)-before[:,:5].mean(1),
             tab[:,:2].mean(1),tab[:,3:6].mean(1),tab[:,5:10].mean(1),
             tab[:,3:9].max(1),tab[:,7:].mean(1),tab[:,3:8].mean(1)-tab[:,:2].mean(1)]
    active = frames[pos]
    attack = onsets[pos]
    support = heat[idx.clip(0,len(heat)-1)]
    feats.extend([active.max(1),attack.max(1),support.max(1),
                  frames[pos,j]-active.max(1),onsets[pos,j]-attack.max(1),
                  np.sum(active>.28,axis=1),np.sum(attack>.38,axis=1)])
    # Octaves, twelfths and major thirds are common false detections on
    # distorted guitars. Neighbouring semitones help with slides and bends.
    for offsets in ([-12],[-19,-24,-28,-31],[-1,1],[12,19,24],[7,-7,5,-5]):
        columns=np.array(offsets)+j[:,None]
        valid=(columns>=0)&(columns<88)
        columns=columns.clip(0,87)
        for a in (active,attack,support):
            feats.append((np.take_along_axis(a,columns,1)*valid).max(1))
    bins=2*(j-3)
    c=np.asarray(C,dtype='f')
    norm=np.maximum(1e-6,c.max(axis=1)[idx.clip(0,len(c)-1)])
    for offset in (0,24,38):
        # Fundamental and two upper partials: use relative spectral energy.
        b=(bins+offset).clip(0,191)
        v=sample(c,idx,range(-3,6),b)
        amp=v[:,3:].mean(1)
        feats.extend([amp/norm,amp/(amp+v[:,:2].mean(1)+1e-6)])
    return np.asarray(feats,dtype='f').T


def _strength(feats):
    x=feats.T
    # A plausible onset from either model still needs independent sustain.
    peak=x[10]
    level=.58*x[7]+.42*x[8]
    conf=.43*x[0]+.21*level+.14*peak+.18*np.sqrt(x[16])+.04*x[18]
    conf-=.063*np.maximum(x[26],x[29])*(1-x[16])
    return conf

@lru_cache(maxsize=2)
def _trees(filename):
    with np.load(d/filename,allow_pickle=False) as file:
        return [file[key] for key in ("feature","threshold","value","left","right","initial")]


def _predict(X, filename="guitar-picks.npz"):
    ids,threshold,values,left,right,initial = _trees(filename)
    scores = np.full(len(X),initial[0],dtype=np.float64)
    # HistGradientBoosting trees, with zero children denoting a leaf. Walk
    # all trees in parallel; use bounded memory even on very long songs.
    rows=np.arange(len(ids))[None,:]
    for start in range(0,len(X),512):
        data=X[start:start+512]
        n=np.zeros((len(data),len(ids)),dtype=np.int16)
        which=np.arange(len(data))[:,None]
        for depth in range(ids.shape[1]):
            l=left[rows,n]
            if not np.any(l):
                break
            r=right[rows,n]
            a=data[which,ids[rows,n]]<=threshold[rows,n]
            n=np.where(l==0,n,np.where(a,l,r))
        scores[start:start+len(data)]+=values[rows,n].sum(axis=1)
    return 1/(1+np.exp(-scores))



def _power_shapes(groups,frames,onsets,heat,tuning,seconds,origin):
    """Re-check repeated low fifths before assigning strings.

    The octave of a distorted root can beat the fundamental in loudness.
    Require both a recurring shape and independent low-string evidence.
    An octave with a separate attack or sustained support stays in the TAB.
    """
    from bisect import bisect_left,bisect_right
    candidates=[]
    for (step,pitch),note in groups.items():
        root=pitch-7
        if not min(tuning)<=root<=min(tuning)+15 or note[0]<.60:
            continue
        when=origin+(step+note[2]/120)*seconds
        i=max(0,round(when/_H))
        j=root-21
        if i>=len(frames):
            continue
        lo=max(0,i-2)
        hi=i+max(5,min(12,int(seconds/_H)+2))
        low=float(frames[lo:hi,j].max())
        fifth=float(frames[lo:hi,j+7].max())
        if fifth<.48 or low<.125:
            continue
        a=max(0,round(when/_T))
        has_tab=float(heat[max(0,a-1):a+6,j].max(initial=0))
        has_attack=float(onsets[lo:hi,j].max())
        if has_tab<.57 and low<.45:
            continue
        if has_attack<.23 and low<.50:
            continue
        candidates.append((step,root,note,low,fifth,has_tab,has_attack))
    if len(candidates)<4:
        return
    candidates.sort(key=lambda item:item[0])
    left=right=0
    original=set(groups)
    steps=sorted({step for step,_ in groups})
    for step,root,fifth,low,upper,tab,attack in candidates:
        while candidates[left][0]<step-24:
            left+=1
        while right<len(candidates) and candidates[right][0]<=step+24:
            right+=1
        close=candidates[left:right]
        if len(close)<4:
            continue
        density=len(close)/max(1,bisect_right(steps,step+24)-bisect_left(steps,step-24))
        if density<.53:
            continue
        # Confirm the shape on multiple strong roots. Never add notes just
        # because they share a common chord pattern.
        seen=sum(g[3]>.43 and g[5]>.64 for g in close)
        if seen<max(2,.24*len(close)):
            continue
        k=step,root
        if k not in groups and tab>.73 and (attack>.30 or low>.39):
            if any((s,root) in groups for s in (step-1,step+1)):
                continue
            groups[k]=(.47,step,fifth[2],root,fifth[4],max(1,fifth[5]-5),fifth[6],fifth[7])
        if k not in groups:
            continue
        base=groups[k]
        delta=base[2]-fifth[2]
        if attack<.52 and 0<delta*seconds/120<.065:
            groups[k]=(base[0],step,fifth[2],*base[3:])
        octkey=step,root+12
        octave=groups.get(octkey)
        if octave is None or abs(octave[2]-fifth[2])*seconds/120>.032:
            continue
        start=max(0,round((origin+step*seconds)/_H))
        band=frames[max(0,start-1):start+max(6,int(seconds/_H)+2),root+12-21]
        if not len(band):
            continue
        # A separately picked octave or one forming a consistent three-note
        # voicing must not be folded into the lower note.
        repeats=sum((item[0],item[1]+12) in original for item in close)
        if (repeats<.85*len(close) and float(band.max())<min(.68,upper*.91) and octave[0]<.83 and
                octave[4]<=fifth[4]+1 and tab>.76):
            del groups[octkey]


def _decode(frames, onsets, C, probs, tuning, seconds, origin, steps, cutoff=.38):
    """Return notes grouped by display step while retaining actual onset ticks."""
    heat=_evidence(probs,tuning)
    proposed=_propose(frames,onsets,heat,tuning)
    if not len(proposed):
        return []
    confidence=_predict(_features(frames,onsets,heat,C,proposed))
    selected={}
    for index in np.argsort(-confidence):
        strength=float(confidence[index])
        if strength<cutoff:
            break
        i,j=map(int,proposed[index])
        if any((k,j) in selected for k in range(i-5,i+6)):
            continue
        selected[i,j]=strength
    # A stable string activation supports the tail if Basic Pitch fades.
    # A new pick at the same pitch always terminates the preceding note.
    by_pitch={}
    groups={}
    for (i,j),strength in sorted(selected.items(),reverse=True):
        start=i*_H+.005
        stop=min(len(frames),by_pitch.get(j,len(frames)),i+int(16*seconds/_H)+1)
        by_pitch[j]=i
        a=min(len(heat)-1,round(start/_T))
        trace=frames[i:stop,j]
        timestamps=np.minimum(len(heat)-1,np.rint(np.arange(i,stop)*_H/_T).astype(int))
        sound=(trace>.205)|(heat[timestamps,j]>.40)
        off=np.flatnonzero(~sound[3:-2]&~sound[4:-1]&~sound[5:])
        end=i+(int(off[0])+3 if len(off) else len(trace))
        if end*_H<=origin:
            continue
        at=max(0.,(start-origin)/seconds)
        step=int(np.floor(at+.5))
        if step>=steps:
            continue
        pulse=max(-59,min(59,round((at-step)*120)))
        length=max(1,min(16,steps-step,round((end*_H-start)/seconds)))
        peak=float(np.max(trace[:10],initial=0))
        vel=int(np.clip(round(20+56*peak+22*strength),1,100))
        pitch=j+21
        # A given string can sound only one pitch at a time. Deduplicate
        # the same attack on either side of a grid boundary before voicing.
        key=step,pitch
        stop_tab=min(len(probs),a+10,max(a+2,round(end*_H/_T)))
        if key not in groups or groups[key][0]<strength:
            groups[key]=(strength,step,pulse,pitch,length,vel,a,stop_tab)
    _power_shapes(groups,frames,onsets,heat,tuning,seconds,origin)
    return [v for _,v in sorted(groups.items())]


def _positions(event, probs, tuning):
    strength,step,pulse,pitch,length,vel,a,b=event
    window=probs[a:b]
    places=[]
    for row,opened in enumerate(tuning):
        fret=pitch-opened
        if fret<0 or fret>24:
            continue
        index=pitch-_STANDARD[row]-tuning[0]+64+1
        if 0<index<=20:
            likelihood=window[:,5-row,index]
            support=.70*float(likelihood.mean())+.30*float(likelihood.max())
        else:
            support=.035
        value=1.10*np.log(.06+support)-.044*fret
        places.append((row,fret,float(value)))
    return places


def _shapes(chord,probs,tuning):
    """Bounded search for playable chord voicings, including open strings."""
    options=[(0.,0,0,0,())]
    for n in sorted(chord,key=lambda x:x[3]):
        choices=_positions(n,probs,tuning)
        expanded=list(options)
        for row,fret,v in choices:
            bit=1<<row
            for score,mask,low,high,chosen in options:
                if mask & bit:
                    continue
                floor=low if not fret else min(low or fret,fret)
                top=max(high,fret)
                if top-floor>5:
                    continue
                penalty=.085*((top-floor)**2-(high-low)**2)
                if chosen:
                    # Ascending pitches normally use successively thinner strings.
                    prev=chosen[-1][0]
                    penalty+=.12*max(0,abs(row-prev)-1)+.65*(row>prev)
                total=score+v+3.25+3.45*n[0]-penalty
                expanded.append((total,mask|bit,floor,top,chosen+((row,fret,n),)))
        options=sorted(expanded,reverse=True)[:50]
    shapes=[]
    for value,mask,lo,hi,played in options[:16]:
        if not played:
            continue
        frets=[f for row,f,n in played if f]
        center=sum(frets)/len(frets) if frets else 0.
        shapes.append((value,center,played))
    return shapes


def _review_hint(event,row,probs,tuning):
    """Mark conflicts for listening, without implying a ground-truth string."""
    strength,_,_,pitch,_,_,a,b=event
    reason=32 if strength<.45 else 0
    if b<=a:
        return reason
    options=[]
    for r,base in enumerate(tuning):
        fret=pitch-base
        c=pitch-_STANDARD[r]-tuning[0]+65
        if 0<=fret<=24 and 1<=c<=20:
            options.append((r,float(probs[a:b,5-r,c].mean())))
    if len(options)>=2:
        chosen=next((s for r,s in options if r==row),0.)
        other=max(s for r,s in options if r!=row)
        if other>=.21 and chosen<=other*1.45:
            reason|=16
    return reason


def _arrange(events,probs,tuning):
    """Find one continuous hand path; keep ringing notes on free strings."""
    # (score, position, occupied-until, previous notes, back-pointer)
    beam=[(0.,0.,(0,)*6,(),None)]
    last=-100
    for step,group in groupby(events,key=lambda n:n[1]):
        shapes=_shapes(list(group),probs,tuning)
        if not shapes:
            continue
        paths=[]
        for value,center,played in shapes:
            best=None
            for base,anchor,held,previous,link in beam:
                penalty=0.
                if center and anchor:
                    diff=abs(center-anchor)
                    penalty+=min(1.,3./(step-last))*(.19*diff+.30*max(0.,diff-3))
                for row,fret,event in played:
                    if held[row]>step:
                        penalty+=min(1.45,.59*(held[row]-step))
                    if step-last<=3:
                        for r,f,n in previous:
                            if n[3]==event[3] and r!=row:
                                penalty+=.82
                score=base+value-penalty
                if best is None or score>best[0]:
                    occupied=list(held)
                    for row,fret,event in played:
                        occupied[row]=step+event[4]
                    best=(score,center or anchor,tuple(occupied),played,link)
            paths.append(best)
        beam=[(v,c,h,p,(p,link)) for v,c,h,p,link in sorted(paths,key=lambda x:-x[0])[:10]]
        last=step
    notes=[]
    following={}
    link=beam[0][-1]
    while link:
        played,link=link
        for row,fret,event in played:
            strength,step,pulse,pitch,length,vel,_,_=event
            if row in following:
                length=min(length,following[row]-step)
            following[row]=step
            note=dict(Track=0,Step=step,Pulse=pulse,Length=length,Row=row,Fret=fret,Velocity=vel)
            reason=_review_hint(event,row,probs,tuning)
            if reason:
                note["Review"]=reason
            notes.append(note)
    return list(reversed(notes))


def available():
    return all((d/name).is_file() for name in ("tabcnn-gpfx.onnx","tabcnn-cqt.bin","guitar-picks.npz"))


def transcribe(audio,frames,onsets,tuning,seconds,origin,steps):
    C=cqt(audio)
    probs=probabilities(C,tuning)
    events=_decode(frames,onsets,C,probs,tuning,seconds,origin,steps)
    return _arrange(events,probs,tuning)
