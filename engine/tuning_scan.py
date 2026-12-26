"""Estimate a playable lower bound before limiting the pitch detector."""
import numpy as np
from scipy import fft, signal

# First four indices are part of the original import job format.
PRESETS = (
    ("标准 E", 40, False), ("Drop D", 38, True), ("Drop C", 36, True),
    ("Drop B", 35, True), ("标准 E♭", 39, False), ("Drop C♯", 37, True),
    ("Drop B♭", 34, True), ("Drop A", 33, True), ("标准 D", 38, False),
    ("标准 C♯", 37, False), ("标准 C", 36, False), ("标准 B", 35, False),
)


def strings(index, kind):
    _, low, drop = PRESETS[index]
    standard = (64, 59, 55, 50, 45, 40) if not kind else (43, 38, 33, 28)
    return [v + low - 40 + (2 if drop and v != standard[-1] else 0) for v in standard]


def evidence(audio, kind):
    """Vote by sustained harmonic peaks, including odd partials to disfavor octave errors."""
    rate = 4410
    width = 1104 if kind else 816
    votes = np.zeros(8)
    if len(audio) < width*5:
        return votes
    x = signal.resample_poly(audio, 1, 5)
    hop = 220
    # Sample adjacent windows in groups so a single transient cannot vote.
    starts = np.arange(0, len(x)-width-hop+1, hop*2)
    if not len(starts):
        return votes
    starts = starts[np.linspace(0,len(starts)-1,min(2400,len(starts)),dtype=int)]
    frames = np.lib.stride_tricks.sliding_window_view(x,width)
    window = np.hanning(width).astype('f')
    fundamental = 440 * 2**((np.arange(33,60)-kind*12-69)/12)
    centers = fundamental[:,None]*np.arange(1,9)
    bins = np.rint(centers * 4096/rate).astype(int)
    # Compare each harmonic to the local noise floor on either side.
    flank = np.rint(np.maximum(2.1*rate/width, centers*.045)*4096/rate).astype(int)
    levels, winners, subbass = [], [], []
    for start in range(0,len(starts),64):
        pos = (starts[start:start+64,None]+[0,hop]).ravel()
        spec = abs(fft.rfft(frames[pos]*window,n=4096))
        peak = spec[:,20:1050].max(axis=1)
        power = spec[:,bins]
        floor = (spec[:,bins-flank]+spec[:,bins+flank])*.5
        contrast = np.maximum(0, power-floor) / (peak[:,None,None]+1e-8)
        strong = contrast > .075
        score = np.sqrt(contrast) @ (1/np.sqrt(np.arange(1,9)))
        valid = (strong.sum(2)>=3) & strong[:,:,::2].any(2) & strong[:,:,:2].any(2)
        if kind:
            # Suppress octave aliases when prominent interleaved harmonics
            # indicate a fundamental below the four-string range.
            half = np.rint(fundamental[:,None]*np.arange(1.5,6,1)*4096/rate).astype(int)
            interleaved = spec[:,half]/(peak[:,None,None]+1e-8)
            octave = (interleaved>.18).sum(2)>=2
            subbass.extend(((score[:,:8]>1.15) & valid[:,:8] & octave[:,:8]).any(1))
            valid &= ~octave
        score *= valid
        winner = score.argmax(1)
        winner[score.max(1)<1.05] = -1
        winners.extend(winner)
        levels.extend(peak)
    pair = np.array(winners).reshape(-1,2)
    level = np.asarray(levels).reshape(-1,2).min(1)
    stable = (pair[:,0]==pair[:,1]) & (pair[:,0]>=0) & (pair[:,0]<8)
    reference = max(1e-4,np.percentile(level,90))
    valid = stable & (level>.055*reference)
    if kind:
        # A recording with substantial notes below A0 cannot be mapped
        # reliably by the available four-string presets.
        subs = np.asarray(subbass).reshape(-1,2).all(1) & (level>.055*reference)
        if subs.sum()>max(3,valid.sum()*.7):
            return votes
    return np.bincount(pair[valid,0], weights=np.minimum(level[valid]/reference,1)**.5,minlength=8)


def estimate(audio, kind):
    votes = evidence(audio, kind)
    # Short incidental dips, kick transients and sparse low-frequency bleed
    # must not set the tuning for an entire project.
    min_support = min(10., max(2.35, len(audio)/22050*.08))
    good = np.flatnonzero(votes >= max(min_support, .23*votes.max(), .08*votes.sum()))
    if not len(good):
        return 0, "低音证据不足，沿用标准 E"
    low = int(good[0]+33)
    index = next(i for i,(_,root,_) in enumerate(PRESETS) if low==root)
    name = ("A","B♭","B","C","C♯","D","E♭","E")[low-33]+str((low-12*kind)//12-1)
    return index, "检测到低音 %s，暂按 %s 排谱" % (name, PRESETS[index][0])


def choose(stems, selected, index, decisions):
    if not -1 <= index < len(PRESETS):
        raise ValueError("未知的调弦方案。")
    result = []
    for kind, label in enumerate(("吉他","贝斯")):
        pick = max(0,index)
        if kind in selected and kind in stems:
            if index == -1:
                pick, msg = estimate(stems[kind],kind)
                decisions.append(label+" · "+msg)
            else:
                decisions.append(label+" · 手动指定 "+PRESETS[index][0])
        result.append(strings(pick,kind))
    return result
