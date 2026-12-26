"""Align overlapping two-singer estimates and render full-bandwidth stereo stems."""
import numpy as np
import soundfile as sf
from scipy import fft
from scipy.signal import windows

RATE = 44100


def infer(mono, model, report):
    # Each independent network call may return a different permutation.
    size = 6 * RATE
    hop = size // 2
    output = np.zeros((2, len(mono)), 'f')
    weight = np.zeros(len(mono), 'f')
    fade = np.sin(np.linspace(0, np.pi, size, dtype='f')) ** 2
    for start in range(0, len(mono), hop):
        end = min(len(mono), start + size)
        x = mono[start:end]
        if np.max(np.abs(x)) < 1e-5:
            if end == len(mono):
                break
            continue
        padded = np.pad(x, (0, size-len(x))) if len(x)<size else x
        pair = np.asarray(model(padded), dtype='f')[:, :len(x)]
        if pair.shape != (2, len(x)) or not np.isfinite(pair).all():
            raise RuntimeError("双人声模型输出无效。")
        if start:
            previous = output[0, start:start+hop] - output[1, start:start+hop]
            if np.dot(previous, pair[0, :hop]-pair[1, :hop]) < 0:
                pair = pair[::-1]
        w = fade[:len(x)].copy()
        if not start:
            w[:hop] = 1
        if end == len(mono):
            w[hop:] = 1
        output[:, start:end] += pair*w
        weight[start:end] += w
        report("分离重叠歌声  %d%%" % round(100*end/len(mono)))
        if end == len(mono):
            break
    output /= np.maximum(1e-5, weight)
    return output


def project(stereo, pair):
    """Distribute the residual to preserve the stereo image and the original sum."""
    size, hop = 2048, 512
    win = np.sqrt(windows.hann(size, sym=False)).astype('f')
    out = np.zeros((len(stereo)+size, 2), 'f')
    padded = np.pad(pair, ((0,0),(size//2,size//2)))
    parts = np.lib.stride_tricks.sliding_window_view(padded, size, axis=1)[:, ::hop]
    for c in range(stereo.shape[1]):
        channel = np.pad(stereo[:,c], size//2)
        frames = np.lib.stride_tricks.sliding_window_view(channel, size)[::hop]
        for start in range(0, len(frames), 128):
            x = fft.rfft(frames[start:start+128]*win)
            a,b = fft.rfft(parts[:, start:start+128]*win)
            left, right = np.abs(a)**2, np.abs(b)**2
            # Use local energy for frequencies above the model's cutoff.
            mask = (left+left.mean(axis=1,keepdims=True)*.0001+1e-12) / (
                left+right+(left+right).mean(axis=1,keepdims=True)*.0001+2e-12)
            block = fft.irfft(a+(x-a-b)*mask)*win*(2*hop/size)
            for i, frame in enumerate(block,start):
                out[i*hop:i*hop+size,c] += frame
    one = out[size//2:size//2+len(stereo)]
    if stereo.shape[1] == 1:
        one[:,1] = one[:,0]
    return one


def independent(pair, limit=.85):
    a, b = pair[:, ::4]
    ea, eb = np.dot(a,a), np.dot(b,b)
    return min(ea,eb) > .001*max(ea,eb) and abs(np.dot(a,b)) < limit*np.sqrt(ea*eb)


def split_singers(path, mode, report):
    import vocal_space
    if mode not in ('auto','duet','trio'):
        raise ValueError("未知的人声分轨方式。")
    stereo, rate = sf.read(path, dtype="float32", always_2d=True)
    if rate != RATE:
        raise ValueError("人声分轨需要 44.1 kHz 音频。")
    mono = stereo.mean(axis=1)
    if len(mono) < RATE:
        report("人声太短，保留合并轨")
        return None
    report("检查声像和音色变化")
    pans=vocal_space.positions(stereo,rate)
    if pans is not None and len(pans)==3 and mode!='duet':
        names=vocal_space.write_pair_or_trio(path,stereo,pan=pans)
        report("已按三个稳定声像分轨，歌手位置变化时请核对")
        return names
    if pans is not None and len(pans)==2 and mode!='trio':
        from guitar_parts import _spatial_pair
        if independent(np.stack(_spatial_pair(stereo,mono,pans)),.18):
            names=vocal_space.write_pair_or_trio(path,stereo,pan=pans)
            report("按左右声像分离两路人声")
            return names
    import duet_model
    import singer_identity
    model = duet_model.load()
    pair = infer(mono,model,report)
    if mode in ('auto','trio'):
        import vocal_ensemble
        report("按乐句匹配音色，核对三人轮唱和合唱")
        match=vocal_ensemble.match(pair,explicit=mode=='trio')
        if match is not None:
            aligned,triples=vocal_ensemble.refine(pair,match,model,report)
            if all(independent(aligned[[i,j]]) for i,j in ((0,1),(1,2),(0,2))):
                names=vocal_space.write_pair_or_trio(path,stereo,estimates=aligned)
                report("已按音色匹配三路人声"+("，检测到三人重叠片段，请核对" if triples else "，请核对换唱位置"))
                return names
    del model
    report("匹配全曲歌手音色，核对轮唱与合唱")
    aligned, info = singer_identity.assign(mono, pair, sample_rate=RATE, force=mode=='duet')
    if not info['two'] or aligned is None or not independent(aligned):
        report("无法可靠区分多位歌手，保留合并人声")
        return None
    names=vocal_space.write_pair_or_trio(path,stereo,estimates=aligned)
    report("已按音色匹配两路人声" if mode!='trio' else "无法确认第三路人声，保留两路")
    return names
