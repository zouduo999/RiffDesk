"""Split a guitar stem using stereo placement or two independent note lines."""
import numpy as np
from scipy import fft
from scipy.ndimage import gaussian_filter1d
from scipy.signal import windows

import pitch_notes


def _pan_limits(stereo, rate):
    """Prefer two coherent pan peaks over the outer deciles of mix energy."""
    width = 4096 if len(stereo)>=8192 else 2048
    if len(stereo) < width:
        return None
    taper = windows.hann(width, sym=False).astype("f")
    positions = np.linspace(0,len(stereo)-width,min(1600,1+len(stereo)//512),dtype=int)
    histogram = np.zeros(201)
    coherent = np.zeros(201)
    support = np.zeros(201)
    band = slice(round(70*width/rate),round(5500*width/rate))
    for start in range(0,len(positions),96):
        block = np.stack([stereo[k:k+width] for k in positions[start:start+96]])
        z = fft.rfft(block*taper[None,:,None],axis=1)[:,band]
        left,right = abs(z[:,:,0]),abs(z[:,:,1])
        pan = (right-left)/(right+left+1e-9)
        bins = np.rint((pan+1)*100).astype(int).clip(0,200)
        energy = left*left+right*right
        histogram += np.bincount(bins.ravel(),weights=energy.ravel(),minlength=201)
        # A panned take has the same phase on both sides. Use magnitude
        # rather than energy here so a quiet, independent lead can vote.
        cross = z[:,:,0]*z[:,:,1].conj()
        phase = (abs(cross.imag)+np.maximum(0,-cross.real))/(energy+1e-12)
        weight = np.sqrt(energy)*np.exp(-((phase/.045)**2))
        weight[energy<energy.max(axis=1,keepdims=True)*1e-4] = 0
        rows = bins+np.arange(len(z))[:,None]*201
        votes = np.bincount(rows.ravel(),weights=weight.ravel(),minlength=201*len(z)).reshape(-1,201)
        coherent += votes.sum(axis=0)
        support += (votes>votes.sum(axis=1,keepdims=True)*.01).sum(axis=0)
    if not histogram.sum():
        return None
    smooth = gaussian_filter1d(coherent,1.6)
    peaks = []
    for i in np.argsort(-smooth):
        if smooth[i] <= .0035*smooth.max():
            break
        if peaks and abs(i-peaks[0])<32:
            continue
        near = slice(max(0,i-4),i+5)
        if coherent[near].sum()<.006*coherent.sum() or support[near].sum()<max(3,len(positions)*.08):
            continue
        # Reject shoulders of the dominant peak and broad diffuse noise.
        if max(smooth[max(0,i-12):i+13])>smooth[i]:
            continue
        if smooth[i]<1.45*np.mean(smooth[max(0,i-15):i+16]):
            continue
        peaks.append(i)
        if len(peaks)==2:
            def center(idx):
                near = slice(max(0,idx-3),idx+4)
                if idx in (0,200) and coherent[idx]>.55*coherent[near].sum():
                    return idx/100-1
                return float(np.average(np.arange(201)[near],weights=coherent[near])/100-1)
            low,high = sorted(map(center,peaks))
            if high-low>=.32:
                return low,high
            break
    # Broad panning after effects or source separation can erase narrow peaks.
    cdf = np.cumsum(histogram)/histogram.sum()
    low,high = np.searchsorted(cdf,[.10,.90])/100-1
    if high-low<.32:
        return None
    return (-1 if low<-.82 else low), (1 if high>.82 else high)

def _linked_pair(stereo,rate):
    # A fixed delay or stereo EQ can produce widely different pan values
    # yet still be a single take. Check phase coherence across time, too.
    width=8192
    if len(stereo)<width*3:
        return False
    positions=np.linspace(0,len(stereo)-width,min(240,1+len(stereo)//(width//2)),dtype=int)
    taper=windows.hann(width,sym=False).astype("f")
    band=slice(round(80*width/rate),round(5500*width/rate))
    power=np.zeros((band.stop-band.start,2))
    cross=np.zeros(power.shape[0],dtype=np.complex128)
    for start in range(0,len(positions),24):
        x=np.stack([stereo[j:j+width] for j in positions[start:start+24]])
        z=fft.rfft(x*taper[None,:,None],axis=1)[:,band]
        power+=np.sum(abs(z)**2,axis=0)
        cross+=np.sum(z[:,:,0]*np.conj(z[:,:,1]),axis=0)
    shared=np.sqrt(power[:,0]*power[:,1])
    if not shared.sum():
        return False
    coherence=abs(cross)/np.maximum(shared,1e-14)
    strength=np.sqrt(power.sum(axis=1))
    score=np.average(coherence**2,weights=strength)
    return score>.91


def _spatial_pair(stereo, mono, pans):
    # Solve side = low * guitar1 + high * guitar2, mid = guitar1 + guitar2.
    # Complex phase, unison notes, and both pick attacks survive this inversion.
    low, high = pans
    side = (stereo[:, 1]-stereo[:, 0]) * .5
    second = ((side-low*mono)/(high-low)).astype("f")
    return mono-second, second


def _pitch(note, strings):
    return strings[note["Row"]] + note["Fret"]


def _matched_picks(parts,strings,audio,rate,step,origin):
    """Suppress only weaker time-aligned copies sharing a waveform.
    Independently picked unisons survive even at very different gains."""
    other={(n["Step"],_pitch(n,strings)):n for n in parts[1]}
    remove=set()
    width=2048 if rate<32000 else 4096
    window=windows.hann(width,sym=False).astype("f")
    for n in parts[0]:
        pitch=_pitch(n,strings)
        t=(n["Step"]+n.get("Pulse",0)/120)*step
        closest=None
        for pos in (n["Step"],n["Step"]-1,n["Step"]+1):
            o=other.get((pos,pitch))
            if o is None:
                continue
            delta=abs(t-(pos+o.get("Pulse",0)/120)*step)
            if delta<.024 and (closest is None or delta<closest[0]):
                closest=delta,o
        if closest is None:
            continue
        _,o=closest
        start=max(0,round((origin+t-.015)*rate))
        if min(map(len,audio))<start+width:
            continue
        f0=440*2**((pitch-69)/12)
        bins=np.rint(np.arange(1,7)*f0*width/rate).astype('i')
        bins=(bins[:,None]+np.arange(-2,3)).ravel()
        bins=bins[(bins>0)&(bins<width//2)]
        a,b=fft.rfft(np.stack([s[start:start+width] for s in audio])*window)[:,bins]
        x=float(np.vdot(a,a).real)
        y=float(np.vdot(b,b).real)
        if min(x,y)>.19*max(x,y) or max(x,y)<1.e-12:
            continue
        coherence=abs(float(np.vdot(a,b).real))/max(np.sqrt(x*y),1.e-14)
        if coherence>.86 or (coherence>.69 and min(x,y)<.026*max(x,y)):
            remove.add(id(n if x<y else o))
    return [[n for n in side if id(n) not in remove] for side in parts]


def _remove_bleed(parts, strings, audio=None, rate=22050, step=.125, origin=0.):
    """Use consistent pitch evidence on the two sides to reject faint leaks."""
    if audio is not None:
        return _matched_picks(parts,strings,audio,rate,step,origin)
    strength = np.zeros((2, 128))
    for side, notes in enumerate(parts):
        for n in notes:
            strength[side, _pitch(n, strings)] += max(1, n["Velocity"]-48)**2
    strength = gaussian_filter1d(strength, 2, axis=1)
    keep = {}
    doubled = set()
    for side, notes in enumerate(parts):
        for n in notes:
            key = n["Step"], _pitch(n, strings)
            own, other = strength[side, key[1]], strength[1-side, key[1]]
            if other > 8 * (own+1) and n["Velocity"] < 65:
                continue
            score = n["Velocity"] + 8*own/(own+other+1)
            if key in keep:
                earlier=keep[key][2]
                # Two sustained, similarly strong picks around the same pitch
                # can represent doubled guitars, especially in metal choruses.
                if (min(n["Velocity"],earlier["Velocity"])>=63 and
                        abs(n["Velocity"]-earlier["Velocity"])<=10 and
                        min(own,other)>.18*max(own,other)):
                    doubled.add(key)
            if key not in keep or keep[key][0] < score:
                keep[key] = score, side, n
    def belongs(note,side):
        k=note["Step"],_pitch(note,strings)
        return k in doubled or (k in keep and keep[k][1]==side)
    return [[n for n in group if belongs(n,side)] for side,group in enumerate(parts)]


def _voices(notes, strings, explicit):
    """Find a stable register gap supported by simultaneous, independent parts."""
    if len(notes) < 4:
        return None
    pitches = np.array([_pitch(n, strings) for n in notes])
    starts = np.array([n["Step"] for n in notes])
    ends = starts + [n["Length"] for n in notes]
    levels = np.array([n["Velocity"] for n in notes])
    grid = int(ends.max()) + 1
    best, chosen = -1, None
    unique = np.unique(pitches)
    for lo, hi in zip(unique, unique[1:]):
        upper = pitches >= hi
        if min(upper.sum(), (~upper).sum()) < (2 if explicit else 4):
            continue
        gap = np.median(pitches[upper])-np.median(pitches[~upper])
        if gap < (6 if explicit else 10):
            continue
        onsets, active = [], []
        for group in (~upper, upper):
            attacks = np.bincount(starts[group], minlength=grid) > 0
            release = np.bincount(ends[group], minlength=grid)
            held = np.cumsum(np.bincount(starts[group], minlength=grid)-release) > 0
            onsets.append(attacks)
            active.append(held)
        common = active[0] & active[1]
        overlap = common.sum() / min(a.sum() for a in active)
        separate = (onsets[0] ^ onsets[1]) & common
        # Synchronous power chords and octave doubling belong in one TAB.
        if overlap < (.1 if explicit else .25):
            continue
        if not explicit:
            if separate.sum() < max(3, .12 * (onsets[0] | onsets[1]).sum()):
                continue
            if len(np.unique(pitches[upper])) < 3 or np.median(levels[upper]) < 54:
                continue
        elif not separate.any() and hi-lo < 8:
            continue
        support = min(a.sum() for a in onsets) / max(a.sum() for a in onsets)
        rank = .5*overlap + .3*support + min(hi-lo, 10)/10 + min(gap, 24)/30
        if rank > best:
            best, chosen = rank, upper
    if chosen is None:
        return None
    return [[n for n, high in zip(notes, chosen) if high == part] for part in (False, True)]


def _voice_audio(mono, parts, strings, rate, step, origin):
    """Apply complementary, score-guided harmonic masks in bounded blocks."""
    width, hop = 2048, 512
    freq = fft.rfftfreq(width, 1/rate)
    taper = np.sqrt(windows.hann(width, sym=False)).astype("f")
    templates = {}
    blocks = {}
    for lane, notes in enumerate(parts):
        for n in notes:
            midi = _pitch(n, strings)
            if midi not in templates:
                fundamental = 440 * 2**((midi-69)/12)
                harmonic = np.maximum(1, np.rint(freq/fundamental))
                sigma = np.maximum(1.15*rate/width, .013*freq)
                distance = (freq-harmonic*fundamental)/sigma
                templates[midi] = (np.exp(-.5*distance**2) / harmonic**.65).astype("f")
            start = origin + n["Step"]*step
            end = start + n["Length"]*step
            first = max(0, int((start-.05)*rate/hop))
            last = int((end+.09)*rate/hop)+1
            for block in range(first//256, (last-1)//256 + 1):
                blocks.setdefault(block, []).append((lane, midi, start, end, first, last))
    source = np.pad(mono, width//2)
    frames = np.lib.stride_tricks.sliding_window_view(source, width)[::hop]
    lead = np.zeros_like(source)
    for start in range(0, len(frames), 256):
        block = frames[start:start+256]
        weight = np.zeros((2, len(block), len(freq)), "f")
        for lane, midi, attack, end, first, last in blocks.get(start//256, ()):
            i, j = max(first, start), min(last, start+len(block))
            if j <= i:
                continue
            time = np.arange(i, j)*hop/rate
            envelope = np.clip(np.minimum((time-attack+.05)/.05, (end-time+.09)/.09), 0, 1)
            weight[lane, i-start:j-start] += envelope[:, None]*templates[midi]
        mask = weight[1] / (.012 + weight.sum(axis=0))
        wave = fft.irfft(fft.rfft(block*taper)*mask)*taper * (2*hop/width)
        for k, samples in enumerate(wave, start):
            lead[k*hop:k*hop+width] += samples
    lead = lead[width//2:width//2+len(mono)]
    return mono-lead, lead


class _Guitars(list):
    def __init__(self, parts, plan=None):
        super().__init__(parts)
        self.plan = plan


def _confirmed_voices(parts, strings, seconds):
    """One guitar can play arpeggios across six strings. Demand sustained
    independent movement and overlapping lines before auto-splitting mono."""
    if not parts or min(map(len,parts)) < 8:
        return False
    length=max(n['Step']+n['Length'] for group in parts for n in group)
    attack=np.zeros((2,length),bool)
    active=np.zeros((2,length),bool)
    pitches=[]
    for i,group in enumerate(parts):
        pitches.append([_pitch(n,strings) for n in group])
        for n in group:
            a=n["Step"]
            attack[i,a]=True
            active[i,a:a+n["Length"]]=True
    if np.median(pitches[1])-np.median(pitches[0])<15:
        return False
    overlap=active[0]&active[1]
    if overlap.sum()<max(6,.45*min(active.sum(1)),1.35/seconds):
        return False
    for i in range(2):
        solo=attack[i]&overlap&~attack[1-i]
        if solo.sum()<max(4,.23*attack[i].sum()):
            return False
    return True


def separate(stereo, sample_rate, strings, step_seconds, origin_seconds, max_steps, mode,
             audio_only=False, decisions=None):
    """Return one or two guitar parts and carry the exact pan plan into export."""
    import guitar_space
    stereo = np.asarray(stereo, dtype="f")
    mono = stereo.mean(axis=1)
    if mode not in ("auto", "single", "stereo", "voices"):
        raise ValueError("未知的吉他分轨模式。")
    if decisions is None:
        decisions=[]

    def transcribe(audio):
        return pitch_notes.extract(audio, sample_rate, 0, step_seconds, origin_seconds,
                                   max_steps, strings)

    if mode in ("auto", "stereo"):
        plan = guitar_space.analyse(stereo,sample_rate,mode=="stereo")
        if plan is None and mode=="stereo":
            # An explicit left/right request on a wide but diffuse recording
            # can still give useful channel stems. Never duplicate true mono.
            l,r=stereo[::4].T
            joint=np.sqrt(np.sum(l*l)*np.sum(r*r))
            if joint>0 and abs(np.sum(l*r))<.994*joint:
                plan=guitar_space.Plan(-1.,1.)
        if plan is not None:
            audio = guitar_space.traces(stereo,sample_rate,plan)
            levels = [float(np.mean(a*a)) for a in audio]
            if min(levels)>max(1.e-11,max(levels)*.0004):
                notes = [[],[]] if audio_only else _remove_bleed(
                    [transcribe(a) for a in audio], strings,audio,sample_rate,step_seconds,origin_seconds)
                # An absent TAB is not proof of an absent instrument. Never
                # discard an independently located guitar just for few notes.
                decisions.append(plan.caption())
                return _Guitars([("吉他 1 · 左",audio[0],notes[0]),
                                 ("吉他 2 · 右",audio[1],notes[1])],plan)
        if mode=="stereo":
            decisions.append("左右声道接近相同，保留吉他合轨")
    notes = [] if audio_only and mode in ("single","stereo") else transcribe(mono)
    if mode in ("auto", "voices"):
        parts = _voices(notes, strings, mode=="voices")
        if parts and (mode=="voices" or _confirmed_voices(parts,strings,step_seconds)):
            audio = _voice_audio(mono, parts, strings, sample_rate, step_seconds, origin_seconds)
            decisions.append("按音区估计节奏与主音 · 请试听确认")
            return _Guitars([("节奏吉他",audio[0],parts[0]),("主音吉他",audio[1],parts[1])])
        decisions.append("双吉他证据不足，保留合轨")
    return _Guitars([("电吉他",mono,notes)])


def write_stems(path, stereo_guitar, parts):
    """Keep the full-bandwidth mix and the original pans in the exported WAVs."""
    import soundfile as sf
    from scipy.signal import resample_poly
    from duet_audio import project
    import guitar_space
    plan=getattr(parts,"plan",None)
    options = dict(mode="w", samplerate=44100,channels=2,subtype="PCM_16")
    with sf.SoundFile(path) as source, sf.SoundFile(path.with_name(parts[0][0]+".wav"), **options) as first, sf.SoundFile(path.with_name(parts[1][0]+".wav"), **options) as second:
        for start in range(0,len(source),44100*12):
            end = min(len(source),start+44100*12)
            lo,hi = max(0,start-8192),min(len(source),end+8192)
            source.seek(lo)
            stereo = source.read(hi-lo,dtype="float32",always_2d=True)
            if stereo.shape[1]==1:
                stereo = np.repeat(stereo,2,axis=1)
            if plan is not None:
                a=guitar_space.render(stereo,44100,plan,lo)
            else:
                pair = np.stack([p[1][lo//2:(hi+1)//2] for p in parts])
                a = project(stereo,resample_poly(pair,2,1,axis=1)[:,:len(stereo)])
            crop = slice(start-lo,end-lo)
            total = np.rint(stereo[crop]*32768).astype(np.int32)
            one = np.clip(np.rint(a[crop]*32768), np.maximum(-32768,total-32767),
                          np.minimum(32767,total+32768)).astype(np.int32)
            first.write(one.astype(np.int16))
            second.write((total-one).astype(np.int16))
