"""Offline Basic Pitch inference and quantization for the score editor."""
from functools import lru_cache
from itertools import groupby
from math import gcd
from pathlib import Path
from audio_runtime import MODELS

import sys

import numpy as np
from scipy.ndimage import binary_closing, maximum_filter1d, median_filter, uniform_filter1d
from scipy.signal import butter, find_peaks, resample_poly, sosfilt


COMPONENTS = MODELS
RATE = 22050
HOP = 256
WINDOW = 43844
EDGE = 15
STRIDE = WINDOW - 2 * EDGE * HOP
KEPT_FRAMES = 172 - 2 * EDGE
STANDARD = {0: (64, 59, 55, 50, 45, 40), 1: (43, 38, 33, 28)}


@lru_cache(maxsize=1)
def _session():
    try:
        import onnxruntime as ort
    except ModuleNotFoundError:
        if sys.version_info[:2] != (3, 12):
            raise RuntimeError("此 Python 缺少 ONNX Runtime，亦可使用本机的 64 位 Python 3.12。")
        sys.path.insert(0, str(COMPONENTS / "win64-cp312"))
        import onnxruntime as ort
    options = ort.SessionOptions()
    options.intra_op_num_threads = 3
    options.inter_op_num_threads = 1
    model = COMPONENTS / "basic-pitch-icassp2022.onnx"
    return ort.InferenceSession(str(model), options, providers=["CPUExecutionProvider"])


def _activations(audio):
    """Only keep the central predictions in each overlapping two-second window."""
    frame_count = int(np.ceil(audio.size * KEPT_FRAMES / STRIDE))
    padded = np.pad(audio, (EDGE * HOP, WINDOW))
    notes = np.zeros((frame_count, 88), dtype=np.float32)
    onsets = np.zeros_like(notes)
    session = _session()
    outputs = ["StatefulPartitionedCall:1", "StatefulPartitionedCall:2"]
    for index in range(0, frame_count, KEPT_FRAMES):
        start = (index // KEPT_FRAMES) * STRIDE
        window = padded[start:start + WINDOW]
        if np.max(np.abs(window)) < 0.0001:
            continue
        frame, onset = session.run(outputs, {"serving_default_input_2:0": window[None, :, None]})
        count = min(KEPT_FRAMES, frame_count - index)
        notes[index:index + count] = frame[0, EDGE:EDGE + count]
        onsets[index:index + count] = onset[0, EDGE:EDGE + count]
    return notes, onsets


def _events(frames, onsets, low, high, track):
    """Decode sustained activations and split repeated pitches at resolved attacks."""
    # Half a window's output near each end was discarded when stitching.
    seconds = STRIDE / (RATE * KEPT_FRAMES)
    events = []
    for midi in range(max(21, low), min(108, high) + 1):
        energy = frames[:, midi - 21]
        onset = onsets[:, midi - 21]
        if energy.max() < 0.32:
            continue
        active = energy >= (0.21 if track == 1 else 0.24)
        active = binary_closing(np.pad(active, 2), structure=np.ones(3))[2:-2]
        edges = np.diff(np.r_[0, active.astype(np.int8), 0])
        attacks, _ = find_peaks(onset, height=0.42, prominence=0.16, distance=5)
        for start, end in zip(np.flatnonzero(edges == 1), np.flatnonzero(edges == -1)):
            cuts = attacks[(attacks >= start + 5) & (attacks <= end - 4)]
            breaks = [start, *cuts, end]
            for first, last in zip(breaks, breaks[1:]):
                if last - first < 4:
                    continue
                level = float(np.mean(energy[first:last]))
                attack = float(onset[max(0, first - 2):min(len(onset), first + 5)].max())
                if level < 0.38 and attack < 0.40:
                    continue
                # Repeated weak peaks within a sustain often come from the
                # distorted tail. Require an independent pick attack to split.
                if (track == 0 and last - first < 15 and attack < .51 and level < .48
                        and (first > start or last < end or level < .3)):
                    continue
                score = (level * 0.8 + attack * 0.2)
                events.append((first * seconds, last * seconds, midi, score))
    return events


def _bass_events(audio, frames, onsets, low, high, step_seconds, origin_seconds):
    """Track the strongest periodic voice, with neural evidence for weak attacks."""
    rate, hop, width = RATE // 5, 44, 624
    filtered = sosfilt(butter(3, (18, 900), fs=rate, btype="bandpass", output="sos"),
                       resample_poly(audio, 1, 5))
    envelope = np.sqrt(np.maximum(0, uniform_filter1d(filtered ** 2, 4 * hop)[::hop]))
    level = max(float(np.percentile(envelope, 97)), .08 * float(envelope.max()), 1e-5)
    windows = np.lib.stride_tricks.sliding_window_view(np.pad(filtered, width // 2), width)[::hop]
    times = np.arange(len(envelope)) * hop / rate
    indices = np.minimum((times * RATE * KEPT_FRAMES / STRIDE).astype(int), len(frames) - 1)
    prediction = frames[indices, low - 21:high - 20]
    pitch = prediction.argmax(axis=1) + low
    confidence = prediction.max(axis=1)
    periodic = np.zeros(len(envelope), dtype=bool)

    # Normalized autocorrelation at possible bass periods. Strong upper partials
    # can hide the fundamental. Include the lower octave to resolve subharmonics.
    first = int(rate / (440 * 2 ** ((high - 69) / 12)))
    last = round(2.08 * rate / (440 * 2 ** ((low - 69) / 12)))
    lags = np.arange(first, last + 1)
    for start in range(0, len(envelope), 256):
        block = windows[start:start + 256]
        energy = np.cumsum(block * block, axis=1)
        spectrum = np.abs(np.fft.rfft(block, 2048, axis=1))
        correlation = np.fft.irfft(spectrum ** 2, axis=1)[:, lags]
        norm = energy[:, width - lags - 1] + energy[:, -1:] - energy[:, lags - 1]
        similarity = 2 * correlation / (norm + 1e-10)
        peaks = similarity == maximum_filter1d(similarity, 5, axis=1)
        peaks &= similarity >= np.maximum(.44, .86 * similarity.max(axis=1, keepdims=True))
        row = np.arange(len(block))
        index = peaks.argmax(axis=1)
        voiced = peaks.any(axis=1)
        # Refine the period between samples for higher frets.
        middle = similarity[row, index]
        before = similarity[row, np.maximum(index - 1, 0)]
        after = similarity[row, np.minimum(index + 1, len(lags)-1)]
        period = lags[index] + .5 * (after - before) / np.maximum(1e-8, 2 * middle - after - before)
        midi = np.rint(69 + 12 * np.log2(rate / np.maximum(1, period) / 440)).astype(int)
        # Accept a doubled candidate only when audio supports that partial.
        harmonic = np.rint(4096 / np.maximum(1, period)).astype(int).clip(0, 1024)
        midi[(midi < low) & (spectrum[row, harmonic] > .12 * spectrum.max(axis=1))] += 12
        use = voiced & (midi >= low) & (midi <= high)
        periodic[start + row[use]] = True
        pitch[start + row[use]] = midi[use]
        confidence[start + row[use]] = middle[use]

    pitch = median_filter(pitch, 5)
    # Locate new notes at quiet gaps, persistent pitch changes, or re-plucks
    # supported by both a neural onset and a rising bass envelope.
    active = binary_closing(np.pad(envelope > .11 * level, 1), np.ones(3))[1:-1]
    edges = np.diff(np.r_[0, active.astype(int), 0])
    attacks = onsets[indices, pitch - 21]
    change = max(4, min(7, round(step_seconds * rate / hop * .68)))
    events = []
    for left, right in zip(np.flatnonzero(edges == 1), np.flatnonzero(edges == -1)):
        cursor = left
        while cursor + 4 <= right:
            midi = int(np.median(pitch[cursor:min(cursor + change, right)]))
            stop = right
            for k in range(cursor + change, right - 3):
                if pitch[k] != midi and np.all(pitch[k:k+4] == pitch[k]):
                    stop = k
                    break
                if (attacks[k] > .57 and envelope[k] > 1.6 * envelope[k-3]
                        and envelope[k] > .28 * level):
                    stop = k
                    break
            # Robust to short pitch glitches on the leading edge of a pluck.
            midi = int(np.bincount(pitch[cursor:stop]).argmax())
            strength = np.median(confidence[cursor:stop])
            if strength >= .41 and (np.any(periodic[cursor:stop]) or strength >= .58):
                velocity = .6 * strength + .4 * min(1, envelope[cursor:stop].max() / level)
                onset = times[cursor]
                # Unvoiced frames in the middle of a continuous transition
                # can shift the detected attack late by nearly a full step.
                if events and events[-1][1] >= times[left] and 0 < onset - events[-1][1] < .12:
                    onset = (onset + events[-1][1]) / 2
                events.append((onset, stop * hop / rate, midi, float(velocity)))
            cursor = stop
    # When windows straddle two sustained tones, a brief intermediate pitch
    # can appear with little onset evidence. Split the transition at its centre.
    for i in range(len(events) - 2, 0, -1):
        before, current, after = events[i-1:i+2]
        start, end, midi, strength = current
        if (end - start >= min(.091, .9 * step_seconds) or before[1] != start
                or end != after[0] or strength + .08 > min(before[3], after[3])):
            continue
        middle = (start + end) / 2
        events[i-1:i+2] = [(before[0], middle, before[2], before[3]),
                           (middle, after[1], after[2], after[3])]

    # A soft attack can move isolated notes across a grid boundary. Correct
    # only a small, consistent latency measured across the bass performance.
    if len(events) >= 8:
        offsets = np.array([start - origin_seconds for start, *_ in events])
        phase = np.mean(np.exp(2j * np.pi * offsets / step_seconds))
        latency = np.angle(phase) * step_seconds / (2 * np.pi)
        if abs(phase) > .42 and 0 < latency < .35 * step_seconds:
            delay = min(.03, latency)
            events = [(start - delay, end - delay, midi, strength)
                      for start, end, midi, strength in events]
    return events


def _assign_chord(notes, tuning, occupied, anchor, step):
    # Dynamic programming keeps the best fingering for each subset of occupied
    # strings. Dropping a pitch is permitted when two notes need the same string.
    states = {0: (0.0, [])}
    for pitch, length, confidence in notes:
        next_states = dict(states)
        for mask, (value, chosen) in states.items():
            for row, open_pitch in enumerate(tuning):
                fret = pitch - open_pitch
                if fret < 0 or fret > 24 or mask & (1 << row):
                    continue
                interrupt = max(0, occupied[row] - step)
                cost = 0.017 * abs(fret - anchor) + 0.008 * fret + 0.08 * min(4, interrupt)
                score = value + 1.1 * confidence + 0.75 - cost
                key = mask | (1 << row)
                if key not in next_states or score > next_states[key][0]:
                    next_states[key] = score, chosen + [(row, fret, length, confidence)]
        states = next_states
    return max(states.values(), key=lambda state: state[0])[1]


def _align_power_chords(events, spacing):
    """Anchor a sustained root, fifth and octave to their median attack."""
    # Limit grouping to under half a grid unit. Require all three pitches
    # and overlapping sustains so separate palm mutes remain separate.
    ordered = sorted(events)
    result = list(ordered)
    used = set()
    radius = min(.048, .48*spacing)
    for i,(start,end,root,confidence) in enumerate(ordered):
        if i in used or end-start<1.5*spacing or confidence<.40:
            continue
        lo = i
        while lo and ordered[lo-1][0]>=start-radius:
            lo -= 1
        group = {root:i}
        for j in range(lo,len(ordered)):
            onset,stop,pitch,level = ordered[j]
            if onset>start+radius:
                break
            if (j not in used and pitch in (root+7,root+12) and level>=.40
                    and min(end,stop)-max(onset,start)>=1.5*spacing):
                group[pitch] = j
        if len(group)!=3:
            continue
        early,center,late = sorted(ordered[j][0] for j in group.values())
        if late-early>radius:
            continue
        for j in group.values():
            result[j] = (center,*ordered[j][1:])
            used.add(j)
    return result


def _to_score(events, track, tuning, step_seconds, origin_seconds, max_steps):
    candidates = {}
    if track == 0:
        events = _align_power_chords(events, step_seconds)
    for start, end, pitch, confidence in events:
        if end <= origin_seconds:
            continue
        step = max(0, int(np.floor((start - origin_seconds) / step_seconds + 0.5)))
        if step >= max_steps:
            continue
        end_step = int(np.floor((end - origin_seconds) / step_seconds + 0.5))
        length = max(1, min(16, end_step - step, max_steps - step))
        key = (step, pitch)
        if key not in candidates or candidates[key][1] < confidence:
            candidates[key] = (length, confidence)

    notes = []
    rows = len(tuning) if tuning else 1
    previous = [None] * rows
    occupied = [0] * rows
    anchor = 3.0
    for step, group in groupby(sorted(candidates), key=lambda item: item[0]):
        chord = [(pitch, *candidates[(step, pitch)]) for _, pitch in group]
        if track == 0:
            # Distorted chords often produce a short, weak octave above a
            # sustained string. Keep strong octaves and independent attacks.
            def is_overtone(note):
                pitch, length, confidence = note
                lower = candidates.get((step, pitch - 12))
                if lower is None or confidence >= .49:
                    return False
                duration, fundamental = lower
                return (confidence < fundamental * .86 and length <= duration
                        or length <= 2 and confidence < .41 and duration >= length)
            chord = [note for note in chord if not is_overtone(note)]
        if track == 1:
            # Prefer the fundamental if harmonics have similar confidence.
            chord = [max(chord, key=lambda n: n[2] - 0.005 * (n[0] - tuning[-1]))]
        if tuning:
            fingering = _assign_chord(chord, tuning, occupied, anchor, step)
        else:
            pitch, length, confidence = max(chord, key=lambda n: n[2])
            fingering = [(0, pitch - 36, length, confidence)]
        played_frets = []
        for row, fret, length, confidence in fingering:
            if track == 1 and notes:
                last = notes[-1]
                last["Length"] = min(last["Length"], step - last["Step"])
            if previous[row] is not None:
                last = previous[row]
                last["Length"] = min(last["Length"], step - last["Step"])
            hit = dict(Track=track, Step=step, Row=row, Fret=fret, Length=length,
                       Velocity=int(np.clip(round(24 + confidence * 76), 1, 100)))
            notes.append(hit)
            previous[row] = hit
            occupied[row] = step + length
            if fret:
                played_frets.append(fret)
        if played_frets:
            anchor = 0.5 * anchor + 0.5 * np.median(played_frets)
    return notes


def extract(wave, sample_rate, track, step_seconds, origin_seconds, max_steps, strings=None):
    """Transcribe a mono instrument stem into playable, editable editor notes.

    origin_seconds is the audio time of the grid's first step. Pitches outside
    the selected instrument's range are omitted. Synth lanes hold one pitch.
    """
    if track not in (0, 1, 3) or sample_rate <= 0 or step_seconds <= 0 or max_steps <= 0:
        raise ValueError("乐器、采样率或谱面时间范围无效。")
    tuning = tuple(STANDARD[track] if strings is None else strings) if track in STANDARD else ()
    audio = np.asarray(wave, dtype=np.float32)
    if audio.ndim != 1:
        raise ValueError("音高识别需要单声道乐器音频。")
    if audio.size < 4 or np.max(np.abs(audio)) < 0.0001:
        return []
    if sample_rate != RATE:
        divisor = gcd(int(sample_rate), RATE)
        audio = resample_poly(audio, RATE // divisor, int(sample_rate) // divisor)
    frames, onsets = _activations(audio)
    low, high = (min(tuning), max(tuning) + 24) if tuning else (36, 96)
    if track == 0 and len(tuning)==6:
        import guitar_tab
        if guitar_tab.available():
            return guitar_tab.transcribe(audio,frames,onsets,tuning,step_seconds,origin_seconds,max_steps)
    if track == 1:
        events = _bass_events(audio, frames, onsets, low, high, step_seconds, origin_seconds)
    else:
        events = _events(frames, onsets, low, high, track)
    return _to_score(events, track, tuning, step_seconds, origin_seconds, max_steps)
