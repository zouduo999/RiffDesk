"""Transcribe the dominant sung melody on an isolated vocal stem."""
import math

import numpy as np
from scipy import ndimage, signal


_RATE = 11025
_HOP = 110
_DT = _HOP / _RATE
_WINDOW = 608
_PITCHES = np.arange(36, 97)


def _contour(audio):
    """Estimate F0 from the first strong peak of normalized autocorrelation."""
    filtered = signal.sosfilt(signal.butter(3, (52, 3350), fs=_RATE, btype="bandpass",
                                          output="sos"), audio)
    energy = ndimage.uniform_filter1d(filtered * filtered, 2 * _HOP)
    envelope = np.sqrt(np.maximum(0, energy[::_HOP]))
    windows = np.lib.stride_tricks.sliding_window_view(
        np.pad(filtered, _WINDOW // 2), _WINDOW)[::_HOP]
    midi = np.zeros(len(envelope))
    strength = np.zeros_like(midi)
    # A few neighbouring lags on each side allow interpolation near C2 and C7.
    lags = np.arange(4, 178)
    for start in range(0, len(envelope), 256):
        stop = min(len(envelope), start + 256)
        block = windows[start:stop]
        cumulative = np.cumsum(block * block, axis=1)
        power = np.abs(np.fft.rfft(block, 1024, axis=1)) ** 2
        corr = np.fft.irfft(power, axis=1)[:, lags]
        norm = cumulative[:, -1:] + cumulative[:, _WINDOW-lags-1] - cumulative[:, lags-1]
        similarity = 2 * corr / (norm + 1e-10)
        middle = similarity[:, 1:-1]
        peaks = (middle > similarity[:, :-2]) & (middle >= similarity[:, 2:])
        maxima = np.where(peaks, middle, 0)
        index = np.argmax(maxima >= .91 * maxima.max(axis=1, keepdims=True), axis=1) + 1
        rows = np.arange(len(block))
        peak = similarity[rows, index]
        left, right = similarity[rows, index-1], similarity[rows, index+1]
        fraction = .5 * (right - left) / np.maximum(1e-10, 2 * peak - left - right)
        period = lags[index] + np.clip(fraction, -.5, .5)
        midi[start:stop] = 69 + 12 * np.log2(_RATE / (440 * period))
        strength[start:stop] = maxima[rows, index-1]
    return envelope, midi, strength


def _melody(pitch, confidence):
    """Fit stable semitones while allowing pitch variation within sung vowels."""
    pitch = ndimage.median_filter(pitch, 5, mode="nearest")
    cost = np.zeros(len(_PITCHES))
    back = np.empty((len(pitch), len(_PITCHES)), dtype=np.int16)
    states = np.arange(len(_PITCHES))
    for frame, value in enumerate(pitch):
        best = cost.argmin()
        # Switching pitch must explain several frames better than vibrato.
        change = cost[best] + 3.3
        back[frame] = np.where(cost > change, best, states)
        error = np.minimum((_PITCHES - value) ** 2, 4)
        cost = np.minimum(cost, change) + confidence[frame] * error
    result = np.empty(len(pitch), dtype=int)
    state = cost.argmin()
    for frame in range(len(pitch)-1, -1, -1):
        result[frame] = _PITCHES[state]
        state = back[frame, state]
    return result


def _phrases(envelope, pitch, confidence, level):
    voiced = ((confidence >= .53) & (envelope > max(.00004, level * .055))
              & (pitch >= 35.5) & (pitch < 96.5))
    # Bridge brief noisy consonants, keeping longer breaths and rests silent.
    active = ndimage.binary_closing(np.pad(voiced, 3), np.ones(4))[3:-3]
    edges = np.diff(np.r_[0, active.astype(int), 0])
    for start, stop in zip(np.flatnonzero(edges == 1), np.flatnonzero(edges == -1)):
        valid = np.flatnonzero(voiced[start:stop]) + start
        if len(valid) < 4:
            continue
        contour = np.interp(np.arange(start, stop), valid, pitch[valid])
        line = _melody(contour, confidence[start:stop])
        energy = envelope[start:stop]
        cuts = list(np.flatnonzero(np.diff(line)) + 1)
        # A clearly articulated second syllable may have the same pitch.
        valleys = signal.find_peaks(-energy, distance=6)[0]
        for i in valleys:
            before = energy[max(0, i-7):i].max()
            after = energy[i+1:i+8].max()
            if energy[i] < .38 * min(before, after) and min(before, after) > .12 * level:
                if not any(abs(i-cut) < 4 for cut in cuts):
                    cuts.append(i)
        boundaries = [0, *sorted(cuts), stop-start]
        for a, b in zip(boundaries, boundaries[1:]):
            if b-a < 4:
                continue
            quality = float(np.median(confidence[start+a:start+b]))
            if quality < .58:
                continue
            loudness = np.sqrt(min(1, np.percentile(energy[a:b], 80) / level))
            yield start+a, start+b, int(line[a]), int(round(25 + 70 * loudness))


def _classic(audio, rate):
    if rate != _RATE:
        divisor = math.gcd(int(rate), _RATE)
        audio = signal.resample_poly(audio, _RATE // divisor, int(rate) // divisor)
    envelope, pitch, confidence = _contour(audio)
    level = max(float(np.percentile(envelope, 97)), .12*float(envelope.max()), .0001)
    return [(a*_DT, b*_DT, note, vel, 0)
            for a,b,note,vel in _phrases(envelope, pitch, confidence, level)]


def _to_grid(events, seconds, origin, steps):
    """Retain the sung attack while keeping a monophonic, editable grid."""
    cells = {}
    for first, last, midi, velocity, check in events:
        position = (first-origin)/seconds
        start = max(0, int(math.floor(position+.5)))
        if start >= steps or last <= origin:
            continue
        end = min(steps, max(start+1, int(math.floor((last-origin)/seconds+.5))))
        pulse = max(0 if start==0 else -59, min(59, round((position-start)*120)))
        weight = velocity * (last-first)
        if start in cells:
            # One pitch per voice and cell. Flag the surviving note for review.
            if cells[start][0] >= weight:
                cells[start][-1] |= 4
                continue
            check |= 4
        cells[start] = [weight, end, midi, velocity, pulse, check]

    notes = []
    starts = sorted(cells)
    for start, next_start in zip(starts, starts[1:]+[steps]):
        _, end, midi, velocity, pulse, check = cells[start]
        end = min(end, next_start)
        for cursor in range(start, end, 16):
            hit = dict(Track=4, Row=0, Fret=int(midi)-36, Step=cursor,
                       Length=min(16,end-cursor), Velocity=int(velocity))
            if cursor==start:
                if pulse:
                    hit["Pulse"] = int(pulse)
                if check:
                    hit["VocalCheck"] = int(check)
            notes.append(hit)
    return notes


def extract(wave, sample_rate, step_seconds, origin_seconds, max_steps,
            enhanced=True, report=None, details=None):
    """Separate the monophonic melody of one singer from its audio. No lyrics inferred."""
    audio = np.asarray(wave, dtype=np.float32)
    if (audio.ndim != 1 or not np.isfinite(audio).all() or sample_rate <= 0 or
            step_seconds <= 0 or not np.isfinite(step_seconds+origin_seconds)):
        raise ValueError("人声旋律需要单声道音频、有效采样率和谱面网格。")
    if max_steps <= 0 or len(audio) < sample_rate*.04 or np.max(np.abs(audio)) < .0001:
        return []
    events = None
    engine = "经典音高检测"
    if enhanced:
        try:
            import sung_melody
            if report:
                report("人声旋律 · GAME · 核对起音和音高")
            events = sung_melody.detect(audio, sample_rate, _contour, _DT, report)
            engine = "GAME 与基频复核"
        except Exception as exc:
            import sys
            print("GAME 人声旋律回退 · %s" % exc,file=sys.stderr)
            engine = "智能模型不可用，改用经典音高检测"
            if report:
                report(engine)
    if events is None:
        events = _classic(audio, sample_rate)
    notes = _to_grid(events,step_seconds,origin_seconds,max_steps)
    if details is not None:
        desc = "人声旋律 · " + engine
        if desc not in details:
            details.append(desc)
    return notes
