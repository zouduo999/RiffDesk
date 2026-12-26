"""Verify guitar note candidates against the recorded attack and periodicity."""
from collections import defaultdict
import numpy as np
from scipy.signal import resample_poly
from scipy.fft import rfft, rfftfreq
import pitch_notes
from vocal_notes import _contour, _DT


def _finger(notes, tuning):
    """Keep a chord within reach. Open strings don't widen a fretting hand."""
    groups=defaultdict(list)
    for n in notes:
        groups[n["Step"]].append(n)
    anchor=4.
    until=[0]*len(tuning)
    last={}
    for step,group in sorted(groups.items()):
        pitches=[tuning[n["Row"]]+n["Fret"] for n in group]
        positive=[n["Fret"] for n in group if n["Fret"]>0]
        if positive and (max(positive)-min(positive)>4 or len(group)>1):
            best=None
            for lo in range(1,25):
                options=[[(row,p-opened) for row,opened in enumerate(tuning)
                          if p==opened or lo<=p-opened<=min(24,lo+4)] for p in pitches]
                if not all(options):
                    continue
                from itertools import product
                for chord in product(*options):
                    if len(set(row for row,f in chord))!=len(group):
                        continue
                    frets=[f for row,f in chord if f]
                    spread=max(frets)-min(frets) if frets else 0
                    cost=sum((abs(anchor-f)+.35*f if f else .8)+
                             4*max(0,until[row]-step) for row,f in chord)
                    cost+=1.2*spread+1.3*(max(row for row,f in chord)-min(row for row,f in chord))
                    if best is None or cost<best[0]:
                        best=(cost,chord)
            if best:
                for n,(row,fret) in zip(group,best[1]):
                    n["Row"],n["Fret"]=row,fret
        for n in group:
            r=n["Row"]
            if r in last and until[r]>step:
                last[r]["Length"]=step-last[r]["Step"]
            last[r]=n
            until[r]=step+n["Length"]
        fretted=[n["Fret"] for n in group if n["Fret"]]
        if fretted:
            anchor=.45*anchor+.55*np.median(fretted)
    return notes


def verify(x,notes,tuning,seconds,origin,max_steps):
    if not notes or len(x)<2205:
        return notes
    # The multi-model decoder already resolves octaves, holds, attacks and
    # hand positions. Rebuilding those notes from sixteenths loses the picks.
    if all("Pulse" in n for n in notes):
        return review(x,notes,tuning,seconds,origin)
    env,midi,periodicity=_contour(resample_poly(x,1,2))
    active=env>max(.00005,.14*np.percentile(env,95))
    if not active.any():
        return notes
    freqs=rfftfreq(4096,1/22050)
    melody=np.median(periodicity[active])>.85
    candidates=defaultdict(dict)
    for n in notes:
        p=tuning[n["Row"]]+n["Fret"]
        candidates[n["Step"]][p]=[n["Length"],(n["Velocity"]-24)/76]
    result=[]
    last=None
    for step in sorted(candidates):
        when=origin+step*seconds
        chord=candidates[step].copy()
        sl=slice(max(0,round((when+.017)/_DT)),max(1,round((when+min(.12,seconds*.95))/_DT)))
        if len(periodicity[sl])<2:
            continue
        stable=periodicity[sl]>.59
        root=int(np.rint(np.median(midi[sl][stable]))) if stable.any() else -1
        start=max(0,round(when*22050))
        chunk=x[start:start+round(min(seconds,.135)*22050)]
        if not len(chunk):
            continue
        spectrum=np.abs(rfft(chunk*np.hanning(len(chunk)),4096))
        main=freqs[1+np.argmax(spectrum[1:])]
        top=int(round(69+12*np.log2(main/440)))
        # A sustained lead may yield its upper harmonic, a sub-octave and
        # the same attack twice. Require local pitch evidence before merging.
        if melody and top in chord and root>0 and ((top-root)%12==0 or
                np.count_nonzero(abs(midi[sl]-top)<.8)>=2) and np.median(periodicity[sl])>.72:
            length,conf=chord[top]
            if all(p==top or (p-top)%12==0 or item[1]<conf*.8 for p,item in chord.items()):
                chord={top:[length,conf]}
        # Power chords have a strong second harmonic, often louder than the
        # fundamental. Look for the root and fifth in adjacent attacks too.
        if not melody:
            possible=[p-12 for p in chord if p-5 in chord and min(tuning)<=p-12<=59
                      and np.count_nonzero(abs(midi[sl]-(p-12))<.65)>=2]
            if possible:
                root=min(possible)
        if min(tuning)<=root<=59 and root+7 in chord and root+12 in chord:
            corroborated=any(root in candidates.get(other,{}) and root+7 in candidates[other]
                             for other in range(step-8,step+9) if other!=step)
            if corroborated and chord[root+12][1]<.55:
                duration,conf=chord.pop(root+12)
                if root not in chord:
                    chord[root]=[max(duration,chord[root+7][0]),conf]
        before=env[max(0,round((when-.06)/_DT)):max(0,round((when-.005)/_DT))]
        prior=float(before.mean()) if len(before) else 0
        rise=np.mean(env[sl])/max(1e-7,prior)
        if last and len(chord)==1:
            prev_step,prev=last
            p=next(iter(chord))
            if (chord[p][1]<.4 and rise<1.22 and p not in prev and
                    any(prev_step+item[0]>step and (q==top or q==root) for q,item in prev.items())
                    and (melody or p==root+12)):
                continue
        if last and len(chord)==1:
            p=next(iter(chord))
            prev_step,prev=last
            if p in prev and prev_step+prev[p][0]>=step and rise<1.28:
                head=max(0,round((when-.044)/_DT))
                tail=max(head+1,round((when+.038)/_DT))
                if np.min(env[head:tail])>.55*prior and (melody or len(prev)>1):
                    prev[p][0]=max(prev[p][0],step-prev_step+chord[p][0])
                    continue
        result.append((step,chord))
        last=step,chord
    events=[(origin+step*seconds,origin+(step+length)*seconds,p,confidence)
            for step,chord in result for p,(length,confidence) in chord.items()]
    if not events:
        return notes
    result=_finger(pitch_notes._to_score(events,0,tuple(tuning),seconds,origin,max_steps),tuning)
    return review(x,result,tuning,seconds,origin,(env,midi,periodicity))

def _expression(trace,pitch):
    """Conservative suggestions for a single continuous, pitched note.
    Return a technique id only. Never change the user's fret or technique."""
    if len(trace)<16:
        return 0
    from scipy import ndimage,signal
    curve=ndimage.median_filter(trace,3,mode='nearest')-pitch
    if np.max(np.abs(np.diff(curve)))>.75 or np.max(abs(curve))>2.6:
        return 0
    length=len(curve)
    before=np.median(curve[:max(3,length//7)])
    after=np.median(curve[-max(4,length//5):])
    rise=after-before
    if abs(before)<.32 and (.72<rise<1.28 or 1.66<rise<2.30):
        # Reject two discrete, separately picked pitches.
        middle=np.count_nonzero((curve>before+.19*rise)&(curve<after-.19*rise))
        if middle>=4 and np.corrcoef(np.arange(length),curve)[0,1]>.79:
            return 4 if rise<1.5 else 5
    if length<35 or abs(np.median(curve))>.28 or np.max(abs(curve))>.85:
        return 0
    centered=signal.detrend(curve)
    if np.std(centered)<.105:
        return 0
    spectrum=np.abs(np.fft.rfft(centered*np.hanning(length),512))**2
    freqs=np.fft.rfftfreq(512,_DT)
    dominant=freqs[np.argmax(spectrum)]
    if (3.8<dominant<8.2 and length*_DT*dominant>=2.2 and
            spectrum[(freqs>3)&(freqs<9)].sum()>.68*spectrum.sum()):
        return 6
    return 0



def _joined_bends(groups,tuning,seconds,origin,env,midi,period,level):
    # A pitch tracker may write each intermediate semitone of one bend
    # as a separate fret. Leave them intact until the player accepts a merge.
    steps=sorted(groups)
    blocked=-1
    def pitch(n):
        return tuning[n["Row"]]+n["Fret"]
    for i,start in enumerate(steps):
        chord=groups[start]
        held=start<blocked
        blocked=max(blocked,max(start+n["Length"] for n in chord))
        if held or len(chord)!=1 or not chord[0]["Fret"] or chord[0].get("Technique"):
            continue
        first=chord[0]
        base=pitch(first)
        end=blocked
        last=base
        joins=[]
        for next_step in steps[i+1:i+3]:
            group=groups[next_step]
            if next_step!=end or len(group)!=1 or group[0].get("Technique"):
                break
            n=group[0]
            if not last<pitch(n)<=base+2:
                break
            last=pitch(n)
            joins.append(round((origin+next_step*seconds)/_DT))
            end=next_step+n['Length']
            if end-start>16:
                break
            a=max(0,round((origin+start*seconds+.047)/_DT))
            b=min(len(env),round((origin+end*seconds-.025)/_DT))
            if b-a<18:
                continue
            mask=(period[a:b]>.82)&(env[a:b]>.06*level)
            if np.mean(mask)<.92:
                continue
            # Reject fresh picks, silent gaps and abrupt pitch steps at joins.
            valid=True
            for c in joins:
                local=env[max(a,c-4):min(b,c+5)]
                if len(local)<5 or min(local)<.39*max(local) or np.min(period[max(a,c-2):min(b,c+3)])<.72:
                    valid=False
            if not valid:
                continue
            trace=np.interp(np.arange(len(mask)),np.flatnonzero(mask),midi[a:b][mask])
            if np.max(np.abs(np.diff(trace)))>.30:
                continue
            art=_expression(trace,base)
            if art==3+last-base:
                first['Suggestion']=art
                first['SuggestLength']=end-start
        if first.get('SuggestLength'):
            blocked=start+first['SuggestLength']


def review(audio,notes,tuning,seconds,origin,contour=None):
    """Add independent review reasons; no destructive pitch or fingering edits."""
    if not notes or len(audio)<2205:
        return notes
    env,midi,period=contour if contour is not None else _contour(resample_poly(audio,1,2))
    level=max(.0001,float(np.percentile(env,95)))
    groups=defaultdict(list)
    for n in notes:
        groups[n['Step']].append(n)
        n['Review']=n.get('Review',0)&48
        n.pop('Suggestion',None)
        n.pop('SuggestLength',None)
    previous=None
    until={}
    for step,chord in sorted(groups.items()):
        frets=[h['Fret'] for h in chord if h['Fret']]
        wide=len(frets)>1 and max(frets)-min(frets)>4
        for n in chord:
            row=n['Row']
            pitch=tuning[row]+n['Fret']
            reason=n['Review'] | (4 if wide else 0)
            if (previous and n['Fret'] and previous['Fret'] and step-previous['Step']<=2 and
                    abs(n['Fret']-previous['Fret'])>=7 and len(chord)==1):
                reason|=8
            onset=origin+(step+n.get('Pulse',0)/120)*seconds
            a=max(0,round((onset+.018)/_DT))
            b=min(len(env),round((onset+n['Length']*seconds-.012)/_DT))
            end=min(b,a+max(5,round(min(.15,seconds)/_DT)))
            if end<=a or np.max(env[a:end])<.038*level:
                reason|=1
            elif len(chord)==1 and not any(s>step for r,s in until.items() if r!=row):
                sl=slice(a,b)
                mask=(period[sl]>.79)&(env[sl]>.05*level)
                if len(mask)>=4 and np.mean(mask)>=.78:
                    y=midi[sl][mask]
                    # A continuous, stable competing pitch is worth hearing.
                    # Do not attach the pitch of a chord's loudest string to all strings.
                    if np.std(y)<.30 and abs(np.median(y)-pitch)>1.65:
                        reason|=2
                    if not n.get('Technique') and np.mean(mask)>.88:
                        art=_expression(np.interp(np.arange(len(mask)),np.flatnonzero(mask),y),pitch)
                        if art:
                            n['Suggestion']=art
            if reason:
                n['Review']=reason
            else:
                n.pop('Review',None)
            until[row]=step+n['Length']
        previous=chord[0] if len(chord)==1 else None
    _joined_bends(groups,tuning,seconds,origin,env,midi,period,level)
    return notes


def scan_project(work,job,report):
    import json
    from stem_score import routed_mono
    s=job['Project']
    changed=[]
    for track in job['Tracks']:
        if not 0<=track<len(s['Kinds']) or s['Kinds'][track]!=0 or not s['StemFiles'][track]:
            raise ValueError('请选择带录音的电吉他轨。')
        report('复核吉他音高、指法和奏法 · '+s['Names'][track])
        notes=[n for n in s['Notes'] if n['Track']==track]
        review(routed_mono(s,track),notes,s.get('GuitarTuning') or pitch_notes.STANDARD[0],
               15/(s.get('ReferenceBpm') or s['Bpm']),s.get('ReferenceOrigin',0.))
        changed.append(str(track))
    (work/'result.riff').write_text(json.dumps(s,separators=(',',':')),encoding='utf8')
    (work/'changed.txt').write_text(','.join(changed),encoding='ascii')
