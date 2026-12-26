"""Track two anonymous voices within one song. All embeddings stay in memory."""
from functools import lru_cache
from hashlib import sha256
from pathlib import Path
from audio_runtime import MODELS

import sys

import numpy as np
from scipy.fft import rfft
from scipy.signal import resample_poly


_COMPONENTS = MODELS
_HASH = "53cab20ba8f2eb2f6e2d89ecc18e88ef3222169b61b4419cbc13666744a4574b"
_RATE, _FRAME = 16000, 320  # 20 ms routing grid, independent of input sample rate


@lru_cache(maxsize=1)
def _session():
    try:
        import onnxruntime as ort
    except ModuleNotFoundError:
        if sys.version_info[:2] != (3, 12):
            raise
        sys.path.insert(0, str(_COMPONENTS / "win64-cp312"))
        import onnxruntime as ort
    model = _COMPONENTS / "identity" / "campplus.onnx"
    if sha256(model.read_bytes()).hexdigest() != _HASH:
        raise ValueError("音色匹配模型文件校验失败。")
    options = ort.SessionOptions()
    options.intra_op_num_threads = 3
    options.inter_op_num_threads = 1
    return ort.InferenceSession(str(model), options, providers=["CPUExecutionProvider"])


@lru_cache(maxsize=1)
def _mel():
    # Kaldi's 80 log-Mel channels use triangular weights in Mel space.
    hz = np.linspace(0, _RATE / 2, 257)
    scale = np.log1p(hz / 700)
    edges = np.linspace(np.log1p(20 / 700), scale[-1], 82)
    ramp = (scale[:, None] - edges[1:-1]) / (edges[1] - edges[0])
    return np.maximum(0, 1 - np.abs(ramp)).astype('f')


def _unit(x):
    return x / np.maximum(np.linalg.norm(x, axis=-1, keepdims=True), 1e-8)


def _embed(x):
    if len(x) < _RATE // 2:
        x = np.pad(x, (0, _RATE // 2 - len(x)), mode="wrap")
    frames = np.lib.stride_tricks.sliding_window_view(x, 400)[::160].copy()
    frames -= frames.mean(axis=1, keepdims=True)
    frames[:, 1:] -= .97 * frames[:, :-1]
    frames[:, 0] *= .03
    frames *= np.hanning(400) ** .85
    power = np.abs(rfft(frames, 512)) ** 2
    features = np.log(np.maximum(power @ _mel(), np.finfo('f').eps))
    features -= features.mean(axis=0)
    return _unit(_session().run(None, {"x": features[None].astype('f')})[0][0])


def _phrases(x):
    """Use independent energy, suppressing copies made by crossfading estimates."""
    from scipy.ndimage import median_filter, uniform_filter1d
    x = x[:,:x.shape[1]//_FRAME*_FRAME].reshape(2,-1,_FRAME)
    power = (x*x).mean(axis=2)
    rms = np.sqrt(np.maximum(0,uniform_filter1d(power,9,axis=1)))
    corr = uniform_filter1d((x[0]*x[1]).mean(axis=1),9)/np.maximum(1e-10,rms[0]*rms[1])
    floor = max(1e-5,float(np.quantile(rms.max(axis=0),.94))*.035)
    active = rms > np.maximum(floor,.15*rms.max(axis=0))
    state = active[0].astype(int)+2*active[1]
    state[(state==3)&(np.abs(corr)>.55)] = 0
    state = median_filter(state,size=19,mode="nearest")
    # Collapse short-lived model flutter. Keep the source order anchored to
    # the same output through quiet syllables and breath gaps.
    edges = np.r_[0, 1+np.where(np.diff(state)!=0)[0], len(state)]
    groups = []
    for first,end in zip(edges[:-1],edges[1:]):
        kind=state[first]
        if not kind or end-first<15:
            continue
        if groups and groups[-1][2]==kind and first-groups[-1][1]<120:
            groups[-1][1] = end
        else:
            groups.append([first,end,kind])
    while len(groups)>1:
        i=min(range(len(groups)),key=lambda j:groups[j][1]-groups[j][0])
        a,b,k=groups[i]
        if b-a>=72:break
        j=i+1 if i==0 or (i+1<len(groups) and groups[i+1][0]-b<a-groups[i-1][1]) else i-1
        if j<i:groups[j][1]=b
        else:groups[j][0]=a
        groups.pop(i)
        for q in range(len(groups)-2,-1,-1):
            if groups[q][2]==groups[q+1][2] and groups[q+1][0]-groups[q][1]<120:
                groups[q][1]=groups.pop(q+1)[1]
    for a,b,k in groups:
        boundaries=np.linspace(a,b,1+int(np.ceil((b-a)/400)),dtype=int)
        for start,end in zip(boundaries[:-1],boundaries[1:]):
            yield start,end,k


def _cluster(vectors, weights, coupled):
    """Two spherical centroids. Co-active sources are constrained to differ."""
    vectors = np.stack(vectors)
    weights = np.asarray(weights)
    if coupled:
        i,j = max(coupled,key=lambda ab:weights[ab[0]]*(1-vectors[ab[0]]@vectors[ab[1]]))
    else:
        mean = _unit(weights@vectors)
        i = int(np.argmin(vectors@mean))
        j = int(np.argmin(vectors@vectors[i]))
    centers = vectors[[i,j]]
    for _ in range(12):
        margin = vectors@(centers[0]-centers[1])
        ids = (margin < 0).astype(int)
        for first, second in coupled:
            ids[first] = int(margin[first]<margin[second])
            ids[second] = 1-ids[first]
        if len(set(ids)) < 2:
            return ids,0,0
        new = _unit(np.stack([(weights*(ids==k))@vectors for k in (0,1)]))
        if np.max(np.abs(new-centers)) < .0001:
            break
        centers = new
    contrast = float(1-centers[0]@centers[1])
    support = min(weights[ids==0].sum(),weights[ids==1].sum())
    return ids,contrast,support


def assign(mono, pair, sample_rate=44100, force=False):
    """Route anonymous estimates; pool by voice, never by absolute singing pitch."""
    from scipy.ndimage import gaussian_filter1d
    missing = (None,dict(two=False,confidence=0.,method="combined"))
    if len(mono)<sample_rate:
        return missing
    if pair is None:
        pair = np.stack((mono,np.zeros_like(mono)))
    x = resample_poly(pair,_RATE,sample_rate,axis=1)
    length = x.shape[1]//_FRAME
    power = np.mean(x[:,:length*_FRAME].reshape(2,length,_FRAME)**2,axis=2)
    frames=x[:,:length*_FRAME].reshape(2,length,_FRAME)
    cross=(frames[0]*frames[1]).mean(axis=1)
    local_corr=np.abs(cross)/np.sqrt(np.maximum(power.prod(axis=0),1e-20))
    independent=(power.min(axis=0)>.018*power.max(axis=0)) & (local_corr<.6)
    vectors, weights, coupled, intervals = [], [], [], []
    for a,b,k in _phrases(x):
        energy = power[:,a:b].mean(axis=1)
        dominant = int(energy.argmax())
        overlap = energy.min()>.022*energy.max() and independent[a:b].mean()>.22
        lanes = [dominant,1-dominant] if overlap else [dominant]
        idx = len(vectors)
        for lane in lanes:
            excerpt = x[lane,a*_FRAME:b*_FRAME] if overlap else x[:,a*_FRAME:b*_FRAME].sum(axis=0)
            vectors.append(_embed(excerpt))
            weights.append(min(4.,(b-a)/50))
        if overlap and vectors[idx]@vectors[idx+1] < .80:
            coupled.append((idx,idx+1))
        intervals.append((a,b,dominant,idx,overlap))
    if len(vectors)<2:
        return missing
    ids,contrast,support = _cluster(vectors, weights, coupled)
    strong_overlap = sum(weights[i] for i,j in coupled)>1.5
    # Timbral drift within one unaccompanied performance is common. Require
    # stronger evidence if no independent simultaneous source was measured.
    repeated = min(int((ids==i).sum()) for i in [0,1])>=2
    threshold = (.13 if strong_overlap else (.29 if repeated else .42)) if not force else (.03 if coupled else .08)
    if contrast < threshold or support < (.6 if force else 1.5):
        return missing
    if ids[0]:
        ids=1-ids
    route = np.zeros(length, 'f')
    start = 0
    for i,(a,b,lane,idx,overlap) in enumerate(intervals):
        end = length if i+1==len(intervals) else (b+intervals[i+1][0])//2
        route[start:end] = int(ids[idx])^lane
        start=end
    route = gaussian_filter1d(route,.75,mode="nearest")
    # Crossfade every change while preserving the sum, including breath tails.
    # A solo passage with a spurious second estimate belongs wholly to its
    # singer. Only apply this to activity without an independent second voice.
    solo = np.zeros(length,'f')
    solo_a = np.zeros(length,'f')
    for a,b,lane,idx,overlap in intervals:
        if not overlap:
            solo[a:b]=1
            solo_a[a:b]=1-ids[idx]
    if strong_overlap:
        preserve=np.clip(gaussian_filter1d(independent.astype('f'),4)*4,0,1)
        solo*=1-preserve
        solo_a*=1-preserve
    solo=gaussian_filter1d(solo,2)
    solo_a=gaussian_filter1d(solo_a,2)
    first = np.empty_like(mono)
    for start in range(0,len(mono),sample_rate*12):
        end = min(len(mono),start+sample_rate*12)
        gain = np.interp(np.arange(start,end)*50/sample_rate-.5,np.arange(length),route).astype('f')
        t = np.arange(start,end)*50/sample_rate-.5
        mask = np.interp(t,np.arange(length),solo).astype('f')
        vocal = np.interp(t,np.arange(length),solo_a).astype('f')
        first[start:end]=(pair[0,start:end]*(1-gain)+pair[1,start:end]*gain)*(1-mask)+vocal*mono[start:end]
    return np.stack((first,mono-first)),dict(two=True,confidence=contrast,method="embedding")
