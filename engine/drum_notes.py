"""Offline drum-stem analysis for the studio's fixed sixteenth-note grid."""
import math

import numpy as np
from scipy import ndimage, signal


_RATE = 22050
_FRAME = 1024
_HOP = 110
_DT = _HOP / _RATE
# Separate the kick fundamental, drum shells, snare wires and cymbal air.
_BANDS = ((30, 125), (125, 315), (315, 850), (850, 2700),
          (2700, 5600), (5600, 10500))


def _envelopes(wave, sample_rate):
    wave = np.asarray(wave, dtype=np.float32)
    if wave.ndim != 1 or sample_rate <= 0:
        raise ValueError("鼓谱分析需要单声道音频和有效采样率。")
    if not len(wave):
        return np.empty((0, len(_BANDS)), dtype=np.float32)
    if sample_rate != _RATE:
        factor = math.gcd(int(sample_rate), _RATE)
        wave = signal.resample_poly(wave, _RATE // factor, int(sample_rate) // factor)
    wave = np.pad(wave, (_FRAME // 2, _FRAME // 2))
    frames = np.lib.stride_tricks.sliding_window_view(wave, _FRAME)[::_HOP]
    window = signal.windows.hann(_FRAME, sym=False).astype(np.float32)
    freq = np.fft.rfftfreq(_FRAME, 1 / _RATE)
    bands = [slice(*np.searchsorted(freq, (low, high))) for low, high in _BANDS]
    result = np.empty((len(frames), len(bands)), dtype=np.float32)
    for start in range(0, len(frames), 512):
        block = frames[start:start + 512]
        powers = np.abs(np.fft.rfft(block * window, axis=1)) ** 2
        for i, band in enumerate(bands):
            result[start:start + len(block), i] = np.sqrt(powers[:, band].sum(axis=1)) / _FRAME
    return result


def _attacks(envelopes):
    """Bandwise attack strength relative to recent energy and band dynamics."""
    scale = np.maximum(np.percentile(envelopes, 98.5, axis=0), envelopes.max(axis=0) * .14)
    # Prevent isolated bands of low-level bleed becoming full-scale percussion.
    scale = np.maximum(scale, max(float(scale.max()) * .045, .00009))
    normalized = envelopes / scale
    lag = min(5, len(normalized))
    previous = np.concatenate((np.zeros_like(normalized[:lag]), normalized[:-lag]))
    return np.maximum(normalized - previous, 0)


def _peaks(curve, distance):
    if len(curve) < 3:
        return np.array([], dtype=int)
    # Pad to catch an attack on the very first audio sample.
    padded = np.pad(curve, (1, 1))
    peaks = signal.find_peaks(padded, distance=distance, height=.13, prominence=.095)[0] - 1
    return peaks


def _event_times(peaks):
    # The centre of the rising envelope slightly follows the physical attack.
    return np.maximum(0, peaks * _DT - .008)


def _shell_attacks(env, attacks, local):
    """Distinguish ringing shells from snare transients and pedal/hat bleed."""
    body = .35 * attacks[:, 1] + .30 * attacks[:, 2] + .35 * attacks[:, 3]
    for frame in _peaks(body, 9):
        low, shell, mid, wire, upper, air = local[frame]
        # Resolve a resonant shell against an ongoing crash or a simultaneous
        # hat. Only relax the cymbal gate when the body itself has a fresh peak.
        clear_body = (shell > 1.25 * low and mid > .25 * shell and wire > .14 * shell
                      and body[frame] > .25 and attacks[frame, 1] > .30)
        if shell < .86*air and wire < .46*air and upper < air:
            continue
        if low > 2.5*shell and upper+air > 1.7*shell and wire < .46*low:
            continue
        if wire + mid < .35 * low or (wire + mid < .62 * (upper + air) and not clear_body):
            continue
        if low > 2 * shell and wire < .18 * low:
            continue
        if mid > 3 * wire and shell < .2 * mid:
            continue
        tail = env[frame + 10:frame + 15, 1]
        # The next sixteenth can already be in this window at high tempi.
        # Measure the bottom of the decay before a new attack raises it.
        floor = np.mean(np.sort(tail)[:2]) if len(tail) else 0
        ringing = floor > .235 * shell and mid > .55 * wire
        # A coincident closed hat can mask snare wires at the transient.
        # Check whether noise persists after the pitched shell has died away.
        wires = env[frame+10:frame+15,3]
        short_snare = (len(tail) and floor<.23*shell and wire>.08*shell
                       and wires.mean()>.032*shell and mid>.20*shell)
        if short_snare and shell+wire>.65*air:
            yield frame, 4, body[frame]
        elif ringing and floor > .43*shell and shell>.68*air and shell>.9*low:
            yield frame, 3, body[frame]
        elif shell > max(.66 * low, 2 * wire, .7 * air) and (ringing or wire < .12 * shell):
            yield frame, 3, body[frame]
        elif wire > .12 * max(shell, air) and shell + wire > .65 * air and shell > .22 * upper:
            yield frame, 4, body[frame]


def first_bar(leading, bpm, origin, pulses, snares=()):
    """Only skip pre-roll if a clear entrance agrees with the recurring pulse."""
    width=_RATE//100
    head=np.asarray(leading[:width*110],dtype=np.float32)
    if len(head)<width*20:
        return origin
    rms=np.sqrt(np.mean(head[:len(head)//width*width].reshape(-1,width)**2,axis=1))
    peak=float(max(rms))
    if peak<.003:
        return origin
    onset=np.flatnonzero(rms>=peak*.08)
    if not len(onset) or not 6<=onset[0]<100:
        return origin
    start=int(onset[0])
    if max(rms[:start-2])>.035*peak:
        return origin
    step=15/bpm
    index=round((start*width/_RATE-origin)/step)
    anchor=origin+index*step
    if not .04<anchor<1 or abs(anchor-start*width/_RATE)>min(.037,.32*step):
        return origin
    # A pickup on a subdivision must not turn into the first downbeat.
    def pulse_hist(pulse):
        times,weights,total=pulse
        slots=np.rint((times-origin)/step).astype(int)
        return np.bincount(slots%8,weights=weights,minlength=8)/total
    if len(pulses[0][0])<12 or len(pulses[1][0])<12:
        return origin
    low,wire=map(pulse_hist,pulses[:2])
    beats=(low[:4]+low[4:]+wire[:4]+wire[4:])*.5
    # Dense kicks on the offbeats can outweigh the downbeat. A regular
    # snare four subdivisions after the entrance gives independent evidence.
    if len(snares)>=8:
        raw=(np.asarray(snares)-anchor)/step
        aligned=np.rint(raw).astype(int)
        valid=aligned[np.abs(raw-aligned)<.20]
        expected=max(1,int((max(raw)+4.25)//8))
        strikes=len(np.unique(valid[valid%8==4]))
        if strikes>=max(6,.70*expected,.42*len(raw)) and low[index%8]>.13 and low[index%8]>1.5*low[(index+4)%8]:
            return float(anchor)
    if beats[index%4]<.41 or beats[index%4]<max(beats):
        return origin
    backbeat=low+np.roll(wire,4)
    if backbeat[index%8] < 1.10*backbeat[(index+4)%8]:
        return origin
    return float(anchor)


def grid(wave, sample_rate, bpm_override=0, leading=None):
    """Return the tempo and grid origin. Optional leading audio is at 22.05 kHz."""
    manual = int(bpm_override or 0)
    if manual and not 40 <= manual <= 280:
        raise ValueError("速度应在 40 到 280 BPM 之间。")
    env = _envelopes(wave, sample_rate)
    if not len(env) or env.max() < .0001:
        return manual or 120, 0.0
    attacks = _attacks(env)
    # Separate backbeat from subdivisions to resolve half/double-time candidates.
    curves = [attacks[:, 0], attacks[:, 3], attacks[:, 5]]
    pulses = []
    for curve in curves:
        peaks = _peaks(curve, 9)
        if len(peaks) > 2500:
            strongest = np.argpartition(curve[peaks], -2500)[-2500:]
            peaks = peaks[strongest]
        weights = np.minimum(curve[peaks], 2)
        pulses.append((_event_times(peaks), weights, max(weights.sum(), 1e-9)))
    if sum(len(times) for times, _, _ in pulses) < 4:
        return manual or 120, 0.0
    # A recurring snare backbeat helps resolve half/double tempo ambiguities.
    local = ndimage.maximum_filter1d(env, 9, axis=0)
    snares = [frame for frame, row, power in _shell_attacks(env, attacks, local)
              if row == 4 and power >= .25]
    gaps = np.diff(snares) * _DT

    def strength(times, weights, total, period):
        return np.dot(weights, np.exp(2j * np.pi * times / period)) / total

    def measure(bpm):
        beat = 60 / bpm
        quarter = [strength(*pulse, beat) for pulse in pulses]
        eighth = [strength(*pulse, beat / 2) for pulse in pulses]
        half = [abs(strength(*pulse, beat * 2)) for pulse in pulses[:2]]
        accent = .50 * quarter[0] + .50 * quarter[1]
        subdivision = abs(.30 * eighth[0] + .25 * eighth[1] + .45 * eighth[2])
        # Backbeats on two and four are phase-locked at twice the beat period.
        score = .40 * abs(accent) + .27 * subdivision + .14 * sum(half)
        if len(gaps) >= 3:
            score += .18 * np.mean(np.exp(-((gaps / beat - 2) / .13) ** 2))
        score += .05 * math.exp(-2.8 * math.log(bpm / 123) ** 2)
        return score, accent

    bpm = manual or max(range(40, 281), key=lambda candidate: measure(candidate)[0])
    times=_event_times(np.asarray(snares))
    if not manual and len(times)>=10:
        # Reject a half/double tempo alias only if the alternative explains
        # both more attacks and more of the expected backbeats.
        def continuity(candidate):
            period=120/candidate
            expected=max(1,round((times[-1]-times[0])/period)+1)
            best=0
            for offset in times[:10]:
                positions=(times-offset)/period
                nearest=np.rint(positions)
                matched=np.unique(nearest[np.abs(positions-nearest)<.025])
                best=max(best,2*len(matched)/(expected+len(times)))
            return best
        rivals=[v for v in (bpm//2,bpm*2) if 40<=v<=280 and (v>bpm or v*2==bpm)]
        if rivals:
            alt=max(rivals,key=continuity)
            if continuity(alt)>=.60 and continuity(alt)>continuity(bpm)+.15:
                bpm=alt
    _, phase_vector = measure(bpm)
    # A syncopated pattern can place the centre of the quarter-note vector
    # between real notes even if all three bands agree on the finer grid.
    subdivisions = [strength(*pulse, 15/bpm) for pulse in pulses]
    fine = sum(subdivisions)/3
    if abs(fine)>=.26:
        phase = np.angle(fine)/(2*np.pi)*15/bpm
    elif abs(phase_vector) < .15:
        phase = np.angle(fine)/(2*np.pi)*15/bpm
    else:
        phase = np.angle(phase_vector) / (2 * np.pi) * 60 / bpm
    # Preserve pickup notes and leading silence. Never remove recorded audio.
    step = 15 / bpm
    phase %= step
    origin = 0.0 if min(phase, step - phase) < .014 else phase - step
    if leading is not None:
        origin=first_bar(leading,bpm,origin,pulses,times)
    return int(bpm), float(origin)



def _quick_pairs(wave, rate, spacing, origin, hits):
    """Look for a second, similar drum attack within each occupied grid slot."""
    if rate!=_RATE or spacing<.055 or len(hits)<8:
        return
    # Compare short high-passed transients with recurring attacks in this
    # recording. Low kick resonance alone can correlate several cycles later.
    width=round(min(.020, spacing*.30)*rate)
    radius=round(min(.012, spacing*.15)*rate)
    head=round(.003*rate)
    if width<2 or radius<1:
        return
    hp=signal.butter(2,420,fs=rate,btype='highpass',output='sos').astype('f')
    audio=signal.sosfilt(hp,np.asarray(wave,dtype='f'))
    def at(step):
        return round((origin+step*spacing)*rate)-head
    def valid(s):
        return at(s)>0 and at(s+.5)+width+radius<len(audio)
    def norm(x):
        return float(np.sqrt(x@x))
    bank=[]
    for row in (5,4):
        group=[s for s,r in hits if r==row and valid(s)]
        if len(group)<5:
            continue
        choices=sorted(group,key=lambda s:(sum((s,r) in hits for r in range(6)), -hits[s,row]["Velocity"]))
        clean=[s for s in choices if (s,9-row) not in hits and (s,3) not in hits]
        if len(clean)<3:
            continue
        templates=[]
        for s in clean[:32]:
            a=audio[at(s):at(s)+width]
            level=norm(a)
            if level<.001:
                continue
            templates.append((s,a/level,level))
        if len(templates)<3:
            continue
        typical=np.median([v for s,a,v in templates])
        for s in group:
            start=at(s+.5)-radius
            clip=audio[start:start+width+2*radius]
            sums=np.r_[0.,np.cumsum(clip*clip,dtype='d')]
            energy=np.sqrt(np.maximum(sums[width:]-sums[:-width],1e-12))
            if energy.max()<.2*typical:
                continue
            best=0
            for ref,t,level in templates:
                if abs(ref-s)<1:
                    continue
                corr=np.correlate(clip,t,'valid')/np.maximum(energy,.25*max(typical,level))
                peak=int(np.argmax(corr))
                if corr[peak]>best:
                    best=float(corr[peak])
                    rel=energy[peak]/level
                    offset=start+peak+head
                    # A ringing snare may resemble itself. Require fresh energy
                    # at the estimated start, not just a repeated pattern.
                    window=round(.010*rate)
                    # Tempo estimation and sample rounding shift the grid by
                    # a few milliseconds. Measure a fresh attack near the peak.
                    rise=max((norm(audio[p:p+window])/max(.00001,norm(audio[p-window:p]))
                             for p in (offset-44,offset,offset+44) if p>=window), default=0)
            if best>.33 and rise>(1.12 if best>.6 else 1.20):
                bank.append((s,row,best,rel))
    strong={(s,row) for s,row,confidence,ratio in bank if confidence>=.46}
    for s,row,confidence,ratio in bank:
        support=any((s+d,row) in strong for d in (-1,1))
        if confidence>=(.37 if support else .47) and ratio>.34:
            hits[s,row]["Second"]=int(np.clip(round(hits[s,row]["Velocity"]*np.sqrt(ratio)),12,100))
    return


def rhythm_hints(attacks, spacing, origin, steps):
    """Flag repeated triplets and tempo drift without moving audio or notes.
    Each item is [first step, exclusive end, local BPM or 0 for triplets].
    """
    beat = 4*spacing
    bpm = round(60/beat)
    hints, triples = [], set()
    curves = []
    for band in (0,3,5):
        curve = attacks[:,band]
        peaks = _peaks(curve,7)
        times = (_event_times(peaks)-origin)/beat
        weights = np.minimum(curve[peaks],1.5)
        curves.append((times,weights))
        # Require a full run within one band. A swung pair is not a triplet.
        strong = times[weights>=.24]
        for b in range(steps//4):
            lo,hi = np.searchsorted(strong,[b-.055,b+.945])
            if hi-lo==3 and np.max(abs(strong[lo:hi]-b-np.arange(3)/3))<.052:
                triples.add(b)
    for b in sorted(triples):
        if b-1 in triples:
            if hints and hints[-1][1]==b*4:
                hints[-1][1] += 4
        elif b+1 in triples:
            hints.append([b*4,(b+1)*4,0])

    # Compare local phase coherence at nearby tempi. Restrict the search
    # to retain the same beat unit, avoiding common half/double-time flips.
    rates = np.arange(max(40,round(bpm*.8)),min(280,round(bpm*1.2))+1)
    base = int(bpm-rates[0])
    drift = []
    for first in range(0,steps-47,32):
        end = min(first+64,steps)
        score = np.zeros(len(rates))
        weight = 0.
        for times,weights in curves:
            lo,hi = np.searchsorted(times,[first/4-.06,end/4-.06])
            t,w = times[lo:hi],weights[lo:hi]
            if len(t)<7 or t[-1]-t[0]<8 or w.sum()<2:
                continue
            phase = np.exp(2j*np.pi*np.outer(rates/bpm,t-t[0]))
            strength = lambda z: abs(np.sum(z*w,axis=1))/w.sum()
            score += np.sqrt(w.sum())*(.24*strength(phase)+.44*strength(phase**2)+.32*strength(phase**4))
            weight += np.sqrt(w.sum())
        if not weight:
            continue
        score /= weight
        peak = int(score.argmax())
        local = int(rates[peak])
        if (abs(local-bpm)<max(3,.025*bpm) or score[peak]<.46 or
                score[peak]-score[base]<.23 or peak in (0,len(rates)-1)):
            continue
        if drift and first<=drift[-1][1] and abs(local-drift[-1][2])<=2:
            drift[-1][1] = end
        else:
            drift.append([first,end,local])
    return sorted(hints+drift)


def extract(wave, sample_rate, step_seconds, origin_seconds, max_steps, rapid=True, hints=None):
    """Return quantized hits. Parallel candidates allow kick/hat/snare unisons."""
    if step_seconds <= 0:
        raise ValueError("无效的鼓谱网格。")
    env = _envelopes(wave, sample_rate)
    if not len(env) or max_steps <= 0 or env.max() < .0001:
        return []
    attacks = _attacks(env)
    if hints is not None:
        hints.extend(rhythm_hints(attacks,step_seconds,origin_seconds,max_steps))
    # Raw, local peak energy retains the spectral shape lost to normalization.
    local = ndimage.maximum_filter1d(env, 9, axis=0)
    hits = {}

    def position(frame):
        time = float(_event_times(frame))
        return int(math.floor((time - origin_seconds) / step_seconds + .5))

    def add(frame, row, strength):
        step = position(frame)
        if not 0 <= step < max_steps:
            return
        velocity = round(np.clip(26 + 60 * np.sqrt(strength), 12, 100))
        key = step, row
        if key not in hits or hits[key]["Velocity"] < velocity:
            hits[key] = dict(Track=2, Row=int(row), Step=step, Fret=0, Length=1, Velocity=int(velocity))

    kick = attacks[:, 0]
    for frame in _peaks(kick, 8):
        low, shell, mid, wire, upper, air = local[frame]
        # A second ripple on a decaying kick should not produce a second pedal hit.
        before = env[max(0, frame - 12):max(0, frame - 3), 0]
        if len(before) and before.mean() > .72 * low:
            continue
        if low > .8 * shell and low > .15 * (mid + wire + air):
            if low < 1.65*shell and air < .15*shell and mid > .32*shell:
                continue
            add(frame, 5, kick[frame])

    # A snare excites both the shell and the wires. Classify each attack once,
    # using the resonant body after the initial transient to identify toms.
    for frame, row, power in _shell_attacks(env, attacks, local):
        add(frame, row, power)
        if row==3:
            # A ringing floor tom often creates a delayed bass-band ripple.
            # Retain a sharp, independently supported double-pedal strike.
            for key in ((position(frame),5),(position(frame)+1,5)):
                if key in hits and hits[key]["Velocity"]<76 and local[frame,5]<.16*local[frame,1]:
                    hits.pop(key)

    cymbal = attacks[:, 5]
    # The swelling sound of a crash can create several flux peaks in one cell.
    distinct = {}
    crashes={}
    for frame in _peaks(attacks[:,2],10):
        low,shell,mid,wire,upper,air=local[frame]
        if (mid>.85*air and shell<.42*air and upper>air and low<.35*air
                and attacks[frame,2]>.40):
            crashes[position(frame)]=frame
    for frame in _peaks(cymbal, 8):
        if position(frame) in crashes:
            continue
        prior = env[max(0, frame - 8):max(0, frame - 4), 5]
        if len(prior) and prior.mean() > .70 * local[frame, 5]:
            # A rolling crash tail can fluctuate in the top octave without a
            # fresh broadband attack. Preserve a hat struck through that wash.
            if attacks[max(0,frame-2):frame+3,4:].max()<.35:
                low,shell,mid,wire,upper,air=local[frame]
                if not (air>.55*upper and shell<.3*air and mid<.8*air and cymbal[frame]>.14):
                    continue
        step = position(frame)
        if step not in distinct or cymbal[frame] > cymbal[distinct[step]]:
            distinct[step] = frame
    for step,frame in crashes.items():
        add(frame,0,max(attacks[frame,2],cymbal[frame]))
        for adjacent in (step-1,step+1):
            other=distinct.get(adjacent)
            if other is not None and abs(frame-other)*_DT<.088 and cymbal[other]<.3:
                del distinct[adjacent]
    peaks = list(distinct.values())
    for index, frame in enumerate(peaks):
        low, shell, mid, wire, upper, air = local[frame]
        if air < .14 * (wire + upper) or air < .20 * mid:
            continue
        # Measure the decay before the next strike rather than counting its tail.
        until = peaks[index + 1] if index + 1 < len(peaks) else len(env)
        tail = env[frame:min(until, frame + 90), 5]
        if low > 4 * air and len(tail) > 8 and tail[4:9].mean() < .22 * air:
            continue
        # Subtract a decaying cymbal floor so a closed hat over a crash remains short.
        prior = env[max(0, frame - 8):max(0, frame - 4), 5]
        floor = min(.8 * air, prior.mean()) if len(prior) else 0
        crest = int(tail[:8].argmax())
        below = np.flatnonzero(tail[crest:] < floor * .60 + .30 * air)
        decay = (crest + below[0] if len(below) else len(tail)) * _DT
        swell = len(tail) >= 20 and tail[10:20].mean() > .95 * air
        if (decay > .22 or swell) and upper > .40 * air and (swell or mid > .5 * air):
            row = 0
        elif decay > .095 or (floor>.55*air and len(tail)>14 and np.mean(tail[9:14])>.62*air):
            row = 1
        else:
            row = 2
        add(frame, row, cymbal[frame])
    if rapid:
        _quick_pairs(wave,sample_rate,step_seconds,origin_seconds,hits)
    return [hits[key] for key in sorted(hits)]


def verify_kit(notes,paths,seconds,origin,steps,original=None,supported=None):
    """Cross-check kit onsets with separated recordings on the same grid.

    Keep a shared drum staff. The cymbal stem contains hi-hats, ride and crash,
    so use the original time-domain classifier to distinguish those rows.
    """
    import soundfile as sf
    from pathlib import Path
    if len(paths)!=4 or not all(Path(f).is_file() for f in paths):
        return notes
    hits={(n["Step"],n["Row"]):n for n in notes}
    for i,row in enumerate((5,4,2,3)):
        with sf.SoundFile(paths[i]) as src:
            if src.channels not in (1,2) or src.samplerate!=44100 or len(src)>3073*44100:
                return notes
            wave=signal.resample_poly(src.read(dtype='float32',always_2d=True).mean(axis=1),1,2)
        if not len(wave) or np.max(np.abs(wave))<.002:
            continue
        env=_envelopes(wave,_RATE)
        flux=_attacks(env)
        if i==2:
            for n in extract(wave,_RATE,seconds,origin,steps,False):
                step=n["Step"]
                # Cymbal-only evidence can recover a crash under a simultaneous
                # kick/snare, but ringing tails should not add repeated hats.
                if n["Row"]!=0 or n["Velocity"]<65 or any((step,r) in hits for r in range(3)):
                    continue
                center=round((origin+step*seconds+.008)/_DT)
                peak=flux[max(0,center-5):center+6]
                if len(peak) and (peak[:,5].max()>.28 or peak[:,2].max()>.48):
                    hits[step,0]=n
            continue
        if i==0:
            curve=flux[:,0]
        elif i==1:
            curve=.6*flux[:,1]+.4*flux[:,2]
        else:
            curve=.5*flux[:,1]+.25*flux[:,2]+.25*flux[:,3]
        peaks={}
        for f in _peaks(curve,8):
            step=int(np.floor((_event_times(f)-origin)/seconds+.5))
            if not 0<=step<steps:
                continue
            peaks[step]=max(peaks.get(step,0),curve[f])
        own={s for s,r in hits if r==row}
        # Reject a globally weak or contradictory stem, e.g. residual snare
        # leaking into a tom bus during a song without fills.
        strong={k for k,v in peaks.items() if v>=(.22,.30,.32,.28)[i]}
        if not own or not strong or len(strong&own)<.25*min(len(strong),len(own)):
            continue
        if supported is not None:
            # Only protect independent transients from a corroborated close mic.
            supported.update((s,row) for s in strong if peaks[s]>=.38)
        for s in own:
            if s in peaks:
                continue
            # Only remove unsupported shell hits if the isolated recording is
            # nearly silent there or there is a stronger competing drum.
            center=round((origin+s*seconds+.008)/_DT)
            region=curve[max(0,center-5):center+6]
            if len(region) and region.max()<.085 and (row!=4 or (s,3) in hits or hits[s,row]["Velocity"]<65):
                hits.pop((s,row),None)
        for s in strong:
            if s in own:
                continue
            # Do not turn regular kick leakage into a long line of toms.
            # Extend a detected fill only near other toms. A possible snare
            # blending into a tom needs less support than an isolated attack.
            if row==3 and not any(s+d in own for d in (-3,-2,-1,1,2,3)):
                continue
            if row==4 and (s,3) not in hits and peaks[s]<.65:
                continue
            near=(s-1 in own and s-1 not in peaks or s+1 in own and s+1 not in peaks)
            if row==5 and near and peaks[s]<.4:
                continue
            vel=int(np.clip(round(26+60*np.sqrt(peaks[s])),12,100))
            hits[s,row]=dict(Track=2,Row=row,Step=s,Fret=0,Length=1,Velocity=vel)
    if original is not None:
        _quick_pairs(original,_RATE,seconds,origin,hits)
    return [hits[k] for k in sorted(hits)]
