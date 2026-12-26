"""Offline sung-note boundaries and pitch from OpenVPI GAME small, plus a local f0 check."""
from functools import lru_cache
from pathlib import Path
from audio_runtime import MODELS

import json
import math
import sys

import numpy as np
from scipy import signal

_COMPONENTS = MODELS
_FOLDER = _COMPONENTS / "GAME"
_RATE = 44100
_STEP = .01
# A two-frame lead compensates for the model tending to mark the vowel
# after the audible syllable starts. Only the note grid is adjusted.
_ATTACK = 2 * _STEP


@lru_cache(maxsize=1)
def _sessions():
    cfg = json.loads((_FOLDER / "config.json").read_text("utf8"))
    if cfg["samplerate"] != _RATE or cfg["timestep"] != _STEP or cfg["embedding_dim"] != 128:
        raise ValueError("人声旋律模型配置不匹配。")
    try:
        import onnxruntime as ort
    except ImportError:
        path = str(_COMPONENTS / "win64-cp312")
        if path not in sys.path:
            sys.path.insert(0, path)
        import onnxruntime as ort
    settings = ort.SessionOptions()
    settings.intra_op_num_threads = 3
    settings.inter_op_num_threads = 1
    settings.add_session_config_entry("session.intra_op.allow_spinning", "0")
    return tuple(ort.InferenceSession(str(_FOLDER / (part + ".onnx")),
                  sess_options=settings, providers=["CPUExecutionProvider"])
                 for part in ("encoder", "segmenter", "bd2dur", "estimator"))


def _infer(wave, sessions):
    encoder, segmenter, durations, estimator = sessions
    features, pitches, mask = encoder.run(None, {
        "waveform": np.ascontiguousarray(wave[None], dtype=np.float32),
        "duration": np.array([len(wave) / _RATE], dtype=np.float32)})
    empty = np.zeros_like(mask, dtype=bool)
    threshold = np.array(.2, dtype=np.float32)
    # Universal language, unknown boundaries, one deterministic prediction.
    marks, = segmenter.run(None, {
        "x_seg": features, "language": np.zeros(1, dtype=np.int64),
        "known_boundaries": empty, "prev_boundaries": empty,
        "t": np.zeros(1, dtype=np.float32), "maskT": mask,
        "threshold": threshold, "radius": np.array(2, dtype=np.int64)})
    lengths, active = durations.run(None, {"boundaries": marks, "maskT": mask})
    present, midi = estimator.run(None, {
        "x_est": pitches, "boundaries": marks, "maskT": mask,
        "maskN": active, "threshold": threshold})
    if lengths.shape != midi.shape or not np.isfinite(lengths).all() or not np.isfinite(midi).all():
        raise ValueError("人声旋律模型输出异常。")
    edges = np.r_[0., np.cumsum(lengths[0], dtype=np.float64)]
    result = []
    for i in np.flatnonzero(active[0] & present[0]):
        a, b = float(edges[i]), float(edges[i+1])
        if b-a >= .035:
            result.append((a, b, float(midi[0, i])))
    return result


def _cores(wave, rate):
    """Make short cores, cutting at nearby breaths where possible."""
    first = 0
    while len(wave) - first > 16*rate:
        target = first+14*rate
        hop = rate//50
        left = target-50*hop
        frames = wave[left:left+100*hop].reshape(100, hop)
        power = np.mean(frames*frames, axis=1)
        power = np.convolve(np.pad(power, (2, 2), mode="edge"), np.ones(5)/5, mode="valid")
        bias = (np.arange(len(power))-50)**2 * max(1e-12, float(np.mean(power))) * .00001
        cut = left+int(np.argmin(power+bias))*hop
        yield first, cut
        first = cut
    yield first, len(wave)


def _sections(wave, rate):
    # Keep long rests out of the transformer's attention. In particular,
    # identical phrases separated by silence should see the same context.
    hop = max(1, int(round(rate*.01)))
    size = len(wave)//hop
    active = []
    if size:
        blocks = wave[:size*hop].reshape(size,hop)
        rms = np.sqrt(np.einsum("ij,ij->i",blocks,blocks)/hop)
        quiet = rms < max(.00002, float(np.max(rms))*.002)
        runs = np.diff(np.r_[False, quiet, False].astype(np.int8))
        gaps = zip(np.flatnonzero(runs==1),np.flatnonzero(runs==-1))
        start = 0
        for a,b in gaps:
            if b-a<80:
                continue
            if a*hop > start:
                active.append((start, int(a+20)*hop))
            start = int(b-20)*hop
        if start < len(wave):
            active.append((start, len(wave)))
    else:
        active = [(0,len(wave))]
    for lo,hi in active:
        for a,b in _cores(wave[lo:hi],rate):
            first,last = lo+a,lo+b
            yield first, last, max(lo,first-2*rate), min(hi,last+2*rate)


def detect(audio, rate, contour, contour_dt, report=None):
    """Return global (start, stop, MIDI, velocity, review) before quantization."""
    sessions = _sessions()
    rate = int(rate)
    divisor = math.gcd(rate, _RATE)
    peak = float(np.max(np.abs(audio)))
    parts = list(_sections(audio, rate))
    events = []
    for index, (first, last, left, right) in enumerate(parts):
        if report and len(parts)>1:
            report("人声旋律 · GAME · 第 %d/%d 段" % (index+1, len(parts)))
        if np.max(np.abs(audio[first:last])) < max(.0001, peak*.001):
            continue
        wave = audio[left:right]
        if rate != _RATE:
            wave = signal.resample_poly(wave, _RATE//divisor, rate//divisor)
        if len(wave) < _RATE//2:
            wave = np.pad(wave, (0, _RATE//2-len(wave)))
        wave = wave * (.65 / max(.001, peak*.08, float(np.max(np.abs(wave)))))
        predictions = _infer(wave, sessions)
        if not predictions:
            continue
        envelope, pitch, confidence = contour(signal.resample_poly(wave, 1, 4))
        level = max(.0001, float(np.percentile(envelope, 97)), .12*float(envelope.max()))
        for onset, release, predicted in predictions:
            a = left/rate + onset
            b = min(right/rate, left/rate+release)
            if a >= last/rate or b <= first/rate or b-a < .035:
                continue
            i = max(0, round((onset+.17*(release-onset))/contour_dt))
            j = max(i+1, round((release-.09*(release-onset))/contour_dt))
            freq = pitch[i:j]
            strength = envelope[i:j]
            if len(strength)==0 or np.max(strength) < max(.00004, .004*level):
                continue
            stable = ((np.abs(freq-predicted)<1.25) & (confidence[i:j]>.68)
                      & (strength>level*.012))
            check = 0
            adjusted = predicted
            if np.sum(stable) >= max(2, .24*len(freq)):
                estimate = float(np.median(freq[stable]))
                adjusted = .5*(predicted+estimate)
                if abs(predicted-estimate)>.56 or abs(adjusted-round(adjusted))>.425:
                    check |= 2
            else:
                check |= 1
            note = int(round(adjusted))
            if not 36 <= note <= 96:
                continue
            velocity = int(round(25+70*math.sqrt(min(1, float(np.percentile(strength,80))/level))))
            # The two windows share context. A vowel crossing their seam is
            # continued, never re-triggered merely because the block changed.
            if a < first/rate:
                if events and note == events[-1][2] and events[-1][1] >= first/rate-.06:
                    events[-1][1] = max(events[-1][1], b-_ATTACK)
                    continue
                if a < first/rate-.065:
                    continue
            start = max(0., a-_ATTACK)
            end = min(len(audio)/rate, max(start+.03, b-_ATTACK))
            if events and start-events[-1][0] < .035 and note == events[-1][2]:
                events[-1][1] = max(events[-1][1], end)
                continue
            events.append([start, end, note, velocity, check])
    return events
