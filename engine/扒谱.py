"""Local mixed-audio transcription worker for RiffDesk."""
import json
import math
import os
import sys
from pathlib import Path
from audio_runtime import MODELS

os.environ["OPENBLAS_NUM_THREADS"] = "2"
os.environ["OMP_NUM_THREADS"] = "4"
BASE = Path(__file__).resolve().parent
COMPONENTS = MODELS
RATE = 44100
STEMS = ("guitar", "bass", "drums", "piano", "vocals", "other")
NAMES = ("电吉他", "电贝斯", "鼓组", "钢琴", "人声", "其他伴奏")


def report(message):
    print(message, flush=True)


def peak_strip(path, duration, bins):
    """Compact per-track waveform for the editor. Read a bounded window at a time."""
    import numpy as np
    import soundfile as sf
    peaks = np.zeros(bins, dtype=np.float32)
    with sf.SoundFile(path) as audio:
        for start in range(0, len(audio), 65536):
            block = audio.read(65536, dtype="float32", always_2d=True)
            indices = ((start + np.arange(len(block))) * bins / (duration * audio.samplerate)).astype(int)
            np.maximum.at(peaks, np.minimum(bins-1, indices), np.abs(block).max(axis=1))
    return np.rint(np.sqrt(peaks/max(float(peaks.max()), 1e-5))*100).astype(int).tolist()


def merge_expert(regular, specialist, bass=False):
    """Blend two aligned stereo estimates using one slowly changing weight."""
    import numpy as np
    # Both buffers are time x channels. Look across 1.2 s rather than changing
    # gain on each individual transient. The same weight preserves stereo phase.
    count = len(regular)
    hop = RATE//100
    starts = np.arange(0,count,hop)
    pos = np.arange(len(starts))
    left = np.maximum(pos-60,0)
    right = np.minimum(pos+61,len(starts))

    def envelope(x):
        blocks = np.add.reduceat(x.sum(axis=1,dtype=np.float64),starts)
        curve = np.r_[0.,blocks.cumsum()]
        return curve[right]-curve[left]

    p = envelope(regular*regular)
    q = envelope(specialist*specialist)
    cross = envelope(regular*specialist)
    ratio = np.sqrt((q+1e-9)/(p+1e-9))
    agreement = np.clip(cross/np.sqrt((p+1e-9)*(q+1e-9)),0,1)
    if bass:
        # A bass specialist can drop unfamiliar synth timbres completely.
        risk = np.clip((.82-ratio)/.47,0,1)*np.clip((.90-agreement)/.52,0,1)
    else:
        # An unexpectedly loud, unrelated layer can swamp a drum performance.
        risk = np.clip((ratio-1.03)/.31,0,1)*np.clip((.95-agreement)/.17,0,1)
    # Give the bass specialist more say only when the two estimates agree.
    # Keep the regular model dominant if the specialist loses a synth bass.
    confidence = np.clip((agreement-.30)/.45,0,1)*np.clip((ratio-.65)/.20,0,1)
    weight = (.5 + .16*confidence if bass else .5)*(1-risk)
    blend = np.interp(np.arange(count),starts+hop//2,weight).astype("f")
    return regular+blend[:,None]*(specialist-regular)


def protect_drums(drums, voice, predict_direct):
    """Recheck weak drums against the original mix in vocal-dominant passages.

    A vocal pass occasionally removes real hits. Use the unfiltered specialist
    only where the first pass has less energy *and* a different waveform.
    The time-varying blend is shared by both stereo channels.
    """
    import numpy as np
    hop = RATE // 100
    ticks = np.arange(0, len(voice), hop)
    positions = np.arange(len(ticks))

    def energy(values):
        blocks = np.add.reduceat(values.sum(axis=1, dtype=np.float64), ticks)
        curve = np.r_[0., blocks.cumsum()]
        return curve[np.minimum(positions + 101, len(ticks))] - curve[np.maximum(0, positions - 100)]

    a = energy(drums * drums)
    vocal = energy(voice * voice)
    strength = np.sqrt(vocal / (a + 1e-8))
    if not np.any(strength > 1.2):
        return drums
    direct = predict_direct()
    if direct.shape != drums.shape or not np.isfinite(direct).all():
        return drums
    b = energy(direct * direct)
    ratio = np.sqrt(a / (b + 1e-8))
    agreement = energy(drums * direct) / np.sqrt((a + 1e-8) * (b + 1e-8))
    risk = (np.clip((strength - 1.2) / 2, 0, 1) *
            np.clip((1 - ratio) / .12, 0, 1) * np.clip((1 - agreement) / .075, 0, 1))
    weight = np.interp(np.arange(len(voice)), ticks + hop // 2, risk * .8).astype("f")
    return drums + (direct - drums) * weight[:, None]


def join_predictions(stereo, begin, count, previous, ramp):
    """Blend the right context of the previous prediction into this one.

    Adjacent blocks include two seconds of the same input. Their estimates
    need not agree at the seam. Use complementary gains shared across channels
    and stems so a reconstructed mix keeps its level, timing and stereo image.
    """
    if previous is not None:
        n = min(len(previous), count, len(ramp))
        if n:
            new = stereo[begin:begin+n]
            new[:] = previous[:n] + ramp[:n] * (new - previous[:n])
    return stereo[begin+count:begin+count+len(ramp)].copy()


def want_vocal_pass(selected, focus, precision, multi_model, engine):
    if engine == "light":
        return False
    # Instrument-only requests should have the same isolation quality as a
    # complete band export. No vocal file is emitted unless it was selected.
    return focus and (4 in selected or precision and multi_model and
                      any(part in selected for part in (0, 1, 2)))


def split_audio(source, selected, work, max_bars, manual_bpm, isolated=False, vocal_focus=False, precision=False, details=None, multi_model=True, vocal_engine='auto'):
    import importlib.util
    import numpy as np
    import soundfile as sf
    from scipy.signal import resample_poly

    output = work / "audio"
    output.mkdir(exist_ok=True)
    if isolated:
        if len(selected) != 1:
            raise ValueError("单乐器录音需要选中一个声部。")
        report("读取独立声部")
        with sf.SoundFile(source) as audio:
            duration = len(audio) / audio.samplerate
            if not .05 < duration <= max_bars * 240 / (manual_bpm or 40):
                raise ValueError("录音过短或超出了工程的小节上限。")
            rate = audio.samplerate
            original = audio.read(dtype="float32", always_2d=True)[:, :2]
            mono = original.mean(axis=1)
            if not np.isfinite(mono).all():
                raise ValueError("录音含有无效的采样值。")
            gcd = math.gcd(rate, 22050)
            mono = resample_poly(mono, 22050 // gcd, rate // gcd)
            guitar = None
            if selected[0] == 0:
                guitar = resample_poly(original, 22050 // gcd, rate // gcd, axis=0)
                if guitar.shape[1] == 1:
                    guitar = np.repeat(guitar, 2, axis=1)
            scale = math.gcd(rate, RATE)
            stereo = resample_poly(original, RATE // scale, rate // scale, axis=0)
            sf.write(output / (NAMES[selected[0]] + ".wav"), stereo, RATE, subtype="PCM_16")
            return {selected[0]: mono}, mono, duration, guitar
    import torch
    if importlib.util.find_spec("demucs") is None:
        package = importlib.util.find_spec("audio_separator")
        if package is None:
            raise RuntimeError("当前 Python 环境缺少 Demucs 分轨组件。")
        sys.path.insert(0, str(Path(package.origin).parent / "separator" / "uvr_lib_v5"))
    from demucs.pretrained import get_model
    from demucs.apply import apply_model
    device = "cuda" if torch.cuda.is_available() else "cpu"
    torch.set_num_threads(min(6, os.cpu_count() or 1))
    singer = None
    if want_vocal_pass(selected, vocal_focus, precision, multi_model, vocal_engine):
        if vocal_engine not in ("auto","studio","light"):
            raise ValueError("未知的人声提取模式。")
        if vocal_engine != "light":
            report("准备专用人声模型" if 4 in selected else "先抑制人声串音，再分离乐器")
            import vocal_isolation
            singer = vocal_isolation.load(allow_cpu=vocal_engine=="studio", notify=report)
        if singer is not None:
            report("人声提取 · BS-RoFormer · "+("显卡" if singer.device=="cuda" else "CPU，耗时较长"))
        elif vocal_engine=="studio":
            report("专用人声组件不可用，改用 Demucs")
        else:
            report("人声提取 · Demucs")
    only_voice = singer is not None and selected == [4]
    if not only_voice:
        report("加载六声部模型 · " + ("显卡" if device == "cuda" else "CPU"))
    if not only_voice and not (COMPONENTS / "5c90dfd2-34c22ccb.th").is_file():
        raise RuntimeError("缺少分轨模型，请先运行 RiffDesk 目录下的 Install-Audio.cmd。")
    model = None if only_voice else get_model(name="htdemucs_6s", repo=COMPONENTS).eval().to(device)
    dedicated = {}
    used_ft = set()
    if precision and multi_model:
        for part,fn in ((2,"f7e0c4bc-ba3fe64a.th"),(1,"d12395a8-e57c48e6.th")):
            if part not in selected or not (COMPONENTS / fn).is_file():
                continue
            try:
                dedicated[part] = get_model(name=fn.split("-")[0], repo=COMPONENTS).eval().to(device)
                report("精细分离 · 载入 HTDemucs FT " + NAMES[part] + "模型")
            except Exception as exc:
                print(NAMES[part] + "模型未加载 · %s" % exc, file=sys.stderr)
                report(NAMES[part] + "专用模型不可用，保留六声部精细分离")
    from contextlib import ExitStack
    with sf.SoundFile(str(source)) as audio, ExitStack() as files:
        rate = audio.samplerate
        duration = len(audio) / rate
        if duration <= .05:
            raise ValueError("这段音频太短，请选择包含乐句的文件。")
        if duration > max_bars * 240 / (manual_bpm or 40):
            raise ValueError("音频超出当前工程的小节上限，请截取需要的段落。")
        frames = math.ceil(len(audio) * 22050 / rate)
        # Mono stems are written progressively so full-song six-stem stereo buffers
        # never occupy RAM or GPU memory. Keep only a short prediction tail.
        stems = {i: np.memmap(work / ("stem%d.bin" % i), "float32", "w+", shape=(frames,))
                 for i in set(selected) | {2}}
        guitar = (np.memmap(work / "guitar_lr.bin", "float32", "w+", shape=(frames, 2))
                  if 0 in selected else None)
        writers = {i: files.enter_context(sf.SoundFile(output / (NAMES[i] + ".wav"),
                     "w", RATE, channels=2, subtype="PCM_16")) for i in selected}
        baseline = np.memmap(work / "pulse.bin", "float32", "w+", shape=(frames,))
        gcd = math.gcd(rate, RATE)
        tails = {}
        phase = np.linspace(0.0, math.pi, RATE//4, dtype=np.float32)
        ramp = ((1.0-np.cos(phase))*.5)[:, None]
        for start in range(0, len(audio), 24 * rate):
            end = min(len(audio), start + 24 * rate)
            left, right = max(0, start - 2 * rate), min(len(audio), end + 2 * rate)
            audio.seek(left)
            samples = audio.read(right - left, dtype="float32", always_2d=True)
            if not np.isfinite(samples).all():
                raise ValueError("录音含有无效的采样值。")
            samples = samples[:, :2]
            if rate != RATE:
                samples = resample_poly(samples, RATE // gcd, rate // gcd, axis=0)
            if samples.shape[1] == 1:
                samples = np.repeat(samples, 2, axis=1)
            mix = torch.from_numpy(np.ascontiguousarray(samples.T))
            reference = mix.mean(0)
            if reference.std() < .05 * mix.std():
                reference = mix[0]
            mean, scale = reference.mean(), float(reference.std())
            begin = round((start-left) * RATE / rate)
            begin_out = round(start * 22050 / rate)
            stop_out = frames if end == len(audio) else round(end * 22050 / rate)
            sl = slice(begin_out, stop_out)
            def store(target, signal):
                # The anti-alias filter sees context on both sides of each block.
                down = resample_poly(signal, 1, 2, axis=0)
                clip = down[begin//2:begin//2 + stop_out - begin_out]
                target[begin_out:begin_out+len(clip)] = clip
            block_length = round((end - start) * RATE / rate)
            if scale > 1e-6:
                def voice_progress(index,count):
                    report("专用人声 · CPU · 第 %d/%d 段 · 窗口 %d/%d" %
                           (start//(24*rate)+1, math.ceil(len(audio)/(24*rate)),index,count))
                voice = singer(samples,voice_progress) if singer is not None else None
                if not only_voice:
                    instrumental = mix if voice is None else mix - torch.from_numpy(voice.T)
                    with torch.inference_mode():
                        normal = (instrumental-mean)/scale
                        def predict(buf, net=model):
                            return apply_model(net,buf[None],device=device,
                                               shifts=0,split=True,overlap=.25)[0].cpu()
                        parts = predict(normal)
                        if precision and normal.shape[-1]>2048:
                            # Offsets decorrelate chunk boundary and stride errors.
                            # Align every pass exactly before combining waveforms.
                            refined = {}
                            passes = 1
                            for shift,mirror in ((11027,True),(24769,False)):
                                offset = min(shift,normal.shape[-1]-1)
                                x = normal.flip(0) if mirror else normal
                                x = torch.nn.functional.pad(x,(offset,0),mode="reflect")
                                other = predict(x)[:,:,offset:]
                                parts += other.flip(1) if mirror else other
                                passes += 1
                                if not mirror:
                                    continue
                                for part,expert in list(dedicated.items()):
                                    try:
                                        # FT is trained for one specific source. Its other
                                        # outputs must not replace the six-stem estimates.
                                        fi = expert.sources.index(STEMS[part])
                                        a = predict(normal,expert)[fi].clone()
                                        b = predict(x,expert)[fi,:,offset:].flip(0)
                                        refined[part] = (a+b)*.5
                                        del a,b
                                        used_ft.add(part)
                                    except (RuntimeError, ValueError, MemoryError) as exc:
                                        print(NAMES[part]+"精细分离回退 · %s" % exc, file=sys.stderr)
                                        del dedicated[part]
                                        report(NAMES[part]+"专用分析未完成，回到六声部精细分离")
                            parts /= passes
                            for part,estimate in refined.items():
                                idx = model.sources.index(STEMS[part])
                                merged = merge_expert(parts[idx].numpy().T, estimate.numpy().T, part == 1)
                                if part == 2 and voice is not None:
                                    def direct_drums():
                                        report("鼓组复核 · 用原始混音检查被人声遮住的鼓点")
                                        net = dedicated[2]
                                        ch = net.sources.index("drums")
                                        full = (mix - mean) / scale
                                        shift = min(11027, full.shape[-1]-1)
                                        flipped = torch.nn.functional.pad(full.flip(0), (shift, 0), mode="reflect")
                                        one = predict(full, net)[ch].clone()
                                        two = predict(flipped, net)[ch, :, shift:].flip(0)
                                        return ((one + two) * .5).numpy().T

                                    try:
                                        merged = protect_drums(merged, voice / scale, direct_drums)
                                    except (MemoryError, RuntimeError, ValueError) as exc:
                                        print("鼓组复核回退 · %s" % exc, file=sys.stderr)
                                        report("保留已完成的双模型鼓组分离")
                                parts[idx] = torch.from_numpy(merged.T)
                    parts = parts.numpy().transpose(0, 2, 1) * scale
                    if voice is not None:
                        parts[model.sources.index("vocals")] = voice
                    # Preserve omitted ambience and ensure one copy of each vocal
                    # in the reconstructed mix.
                    parts[model.sources.index("other")] += samples - parts.sum(axis=0)
                for i, target in stems.items():
                    if only_voice:
                        stereo = voice.copy() if i == 4 else samples - voice
                    else:
                        stereo = parts[model.sources.index(STEMS[i])]
                    if precision:
                        tails[i] = join_predictions(stereo, begin, block_length, tails.get(i), ramp)
                    if i in writers:
                        writers[i].write(stereo[begin:begin+block_length])
                    if i == 0:
                        store(guitar, stereo)
                    store(target, stereo.mean(axis=1))
                store(baseline, reference.numpy())
            else:
                tails.clear()
                for writer in writers.values():
                    writer.write(np.zeros((block_length, 2), dtype="float32"))
                if guitar is not None:
                    guitar[sl] = 0
                baseline[sl] = 0
                for target in stems.values():
                    target[sl] = 0
            phase = ("双模型 · " + " / ".join(NAMES[i] for i in dedicated) if dedicated else
                     "精细分离 · 三次分析" if precision and not only_voice else "分离乐器与人声")
            report("%s  %d%%" % (phase, round(100 * end / len(audio))))
    # Retry once, only for a complete near-empty, vocals-only request.
    # A quiet bridge in the middle of a song must never trigger a model switch.
    if only_voice and vocal_engine=="auto" and duration >= .5:
        def level(buf):
            sample=buf[::8]
            return float(np.sqrt(np.mean(sample*sample)))
        mix_rms, voice_rms = level(baseline), level(stems[4])
        if mix_rms > .0005 and voice_rms < .02 * mix_rms:
            report("专用人声很弱，正在用 Demucs 复核")
            retry = work / "voice-check"
            retry.mkdir(exist_ok=True)
            try:
                candidate = split_audio(source, [4], retry, max_bars, manual_bpm,
                                        vocal_focus=True, multi_model=False, vocal_engine="light")
                recovered = level(candidate[0][4])
                if recovered >= max(.12 * mix_rms, 8 * voice_rms):
                    filename = NAMES[4] + ".wav"
                    os.replace(retry / "audio" / filename, output / filename)
                    message = "专用人声很弱，改用 Demucs 候选，请按 F9 复听"
                    report(message)
                    if details is not None:
                        details.append(message)
                    return candidate
            except (ImportError, RuntimeError, OSError, MemoryError, ValueError) as exc:
                print("人声复核未完成 · %s" % exc,file=sys.stderr)
    if details is not None and 4 in selected:
        if singer:
            details.append("人声 · BS-RoFormer · "+("显卡" if singer.device=="cuda" else "CPU"))
        elif vocal_engine=="studio" and vocal_focus:
            details.append("专用人声组件不可用，已改用 Demucs")
        else:
            details.append("人声 · Demucs")
    if details is not None and singer and 4 not in selected:
        details.append("乐器分离前先抑制人声串音 · BS-RoFormer")
    if details is not None and used_ft:
        details.append("双模型分离 " + "、".join(NAMES[i] for i in sorted(used_ft)) +
                       ("（部分片段回退）" if used_ft.difference(dedicated) else ""))
    return stems, baseline, duration, guitar


def transcribe(work):
    import numpy as np
    import drum_notes
    import pitch_notes
    import vocal_notes
    import guitar_parts
    import soundfile as sf
    job = json.loads((work / "input.json").read_text(encoding="utf-8-sig"))
    if job.get("Project") is not None:
        if job.get("ProbeBeat"):
            from beat_clock import probe
            return probe(work,job,report)
        if job.get("Clarity"):
            import stem_clarity
            return stem_clarity.refine(work,job,report)
        if job.get("ReviewTab"):
            from guitar_score import scan_project
            return scan_project(work,job,report)
        if job.get("SplitKit"):
            import drum_parts
            return drum_parts.refine(work, job, report)
        from stem_score import transcribe as from_stems
        return from_stems(work, job, report)
    selected = sorted(set(job["Tracks"]))
    audio_only = job.get("StemOnly", False)
    if not selected or any(i not in range(6) for i in selected):
        raise ValueError("请至少选择一项需要识别的乐器。")
    limit, manual = job["MaxBars"], job["Bpm"]
    decisions = []
    smart_vocal = bool(job.get("SmartVocal", True))
    vocal_details = []
    stems, mix, duration, stereo_guitar = split_audio(job["File"], selected, work, limit, manual,
                                                     job.get("Isolated", False), job.get("VocalFocus", True), job.get("Precision",False), decisions,
                                                     job.get("MultiModel", True),job.get("VocalEngine") or "auto")
    report("估计速度并对齐十六分音符网格")
    def rms(buf):
        sampled = buf[::8]
        return float(np.sqrt(np.mean(sampled * sampled)))
    level = rms(mix)
    if level < .00002:
        raise ValueError("录音中没有检测到可识别的声音。")
    clock = stems[2] if 2 in stems and rms(stems[2]) > .04 * level else mix
    # Analyse pre-roll the same way whether the notation is requested
    # now or after listening to the stems. Separation itself starts at zero.
    leading = mix if 2 in stems and clock is stems[2] else None
    bpm, origin = drum_notes.grid(clock, 22050, manual, leading)
    beat_info=""
    if job.get("SmartGrid",True):
        import beat_clock
        bpm,origin,beat_info = beat_clock.estimate(mix,bpm,origin,manual,limit,report,
                            clock if clock is not mix and not job.get("Isolated",False) else None)
    suggested=origin
    if audio_only:
        origin = 0.0  # Never omit the opening attack or move the final decay past the end.
    seconds = 15 / bpm
    source_bars = max(1, math.ceil((duration-.5/RATE) / (seconds * 16) - 1e-7))
    bars = max(source_bars, math.ceil((duration-origin) / (seconds * 16) - 1e-7))
    if bars > limit:
        raise ValueError("按 %d BPM 估算需要 %d 小节，当前工程上限为 %d。请分段导入。" % (bpm, bars, limit))
    notes = []
    if origin > 0:
        decisions.insert(0, "起拍 %.3f 秒" % origin)
    if beat_info and audio_only:
        beat_info += " · 生成谱面时应用起拍"
    rhythm_hints = []
    import tuning_scan
    if job.get("Tuning",0)==-1 and (0 in selected or 1 in selected):
        report("根据持续低音分别估计吉他和贝斯调弦")
    guitar, bass = tuning_scan.choose(stems, selected, job.get("Tuning",0), decisions)
    names, kinds = list(NAMES[:5]), list(range(5))
    tones, files, use_stem = [4, 3, 2, 5, 0], [None] * 5, [False] * 5
    audio = work / "audio"
    def append_track(label, kind, tone):
        names.append(label)
        kinds.append(kind)
        tones.append(tone)
        files.append(None)
        use_stem.append(False)
        return len(names) - 1

    for source in selected:
        report("整理" + NAMES[source] + "分轨" if audio_only else "识别" + NAMES[source] + "音符")
        wave = stems[source]
        filename = NAMES[source] + ".wav"
        strength = rms(wave)
        if source == 0:
            strength = max(strength, rms(stereo_guitar[:, 0]), rms(stereo_guitar[:, 1]))
        # Do not amplify near-silence into notes from a different instrument.
        if strength < max(.00002, .008 * level):
            if source == 4:
                decisions.insert(0, "人声接近静音，可单选人声用自动模式复核" if len(selected)>1
                                 else "未检测到足够清晰的人声")
            (audio / filename).unlink(missing_ok=True)
            continue
        if source == 0:
            mode = job.get("GuitarMode") or "auto"
            if mode == "single" and audio_only:
                parts = [("电吉他",wave,[])]
            else:
                if mode in ("auto","stereo"):
                    report("检查吉他声像与两侧独立演奏")
                if not audio_only:
                    import guitar_tab
                    if guitar_tab.available():
                        report("按弦核对拨弦、音高与把位")
                        decisions.append("吉他 TAB · 逐弦核对与原始拨弦时间")
                parts = guitar_parts.separate(stereo_guitar, 22050, guitar, seconds, origin, bars * 16, mode, audio_only, decisions)
            if len(parts) == 2:
                report("分离两条吉他 · " + " / ".join(part[0] for part in parts))
                guitar_parts.write_stems(audio / filename, stereo_guitar, parts)
            for index, (label, signal, part) in enumerate(parts):
                track = 0 if index == 0 else append_track(label, 0, 4)
                names[track] = label
                if len(parts) == 2:
                    files[track] = label + ".wav"
                else:
                    files[track] = filename
                if not audio_only:
                    import guitar_score
                    part = guitar_score.verify(signal, part, guitar, seconds, origin, bars*16)
                    notes.extend(dict(note, Track=track) for note in part)
                use_stem[track] = True
            continue
        if source == 4:
            if not job.get("Isolated", False) and strength < .02 * level:
                decisions.insert(0, "人声信号很弱，可能夹有伴奏，请按 F9 复听")
            mode = job.get("SingerMode", "auto")
            singers = None
            if mode != "combined":
                from duet_audio import split_singers
                def notify(text):
                    report(text)
                    if text.startswith(("已按", "无法", "仅按", "人声太短", "按左右")):
                        decisions.append(text)
                try:
                    singers = split_singers(audio / filename, mode, notify)
                except (FileNotFoundError, ImportError) as exc:
                    notify("无法加载多人声组件，保留合并人声")
                    print(str(exc), file=sys.stderr)
            else:
                decisions.append("已按设置合并人声")
            if singers:
                for index, name in enumerate(singers):
                    label=Path(name).stem
                    track = 4 if index == 0 else append_track(label, 4, 0)
                    names[track] = label
                    files[track], use_stem[track] = name, True
                    if not audio_only:
                        signal, rate = sf.read(audio / name, dtype="float32", always_2d=True)
                        melody = vocal_notes.extract(signal.mean(axis=1), rate, seconds, origin, bars*16,
                                                     smart_vocal, report, vocal_details)
                        notes.extend(dict(note, Track=track) for note in melody)
                continue
        track = append_track(NAMES[source], 3, 2) if source == 5 else source
        files[track] = filename
        if audio_only:
            part = []
        elif source == 2:
            drum_mix = wave
            part = drum_notes.extract(wave, 22050, seconds, origin, bars * 16, not job.get("SplitKit"), rhythm_hints)
        elif source == 4:
            part = vocal_notes.extract(wave, 22050, seconds, origin, bars * 16,
                                       smart_vocal, report, vocal_details)
        else:
            part = pitch_notes.extract(wave, 22050, min(3, source), seconds, origin,
                                       bars*16, bass if source == 1 else None)
        notes.extend(dict(note, Track=track) for note in part)
        # Playback follows the recorded stem independently of notation.
        use_stem[track] = True
    if not any(files):
        if selected == [4] and not job.get("Isolated", False):
            mode = job.get("VocalEngine") or "auto"
            if mode == "studio":
                raise ValueError("人声接近静音。可以改用「轻量 · Demucs」再试，或换一段有演唱的录音。")
            if mode == "light":
                raise ValueError("Demucs 没有提取出清晰人声。可尝试「专用 · 允许 CPU」或换一段录音。")
            raise ValueError("未找到足够清晰的人声。请检查录音是否有演唱，或用单独的人声录音重新识别。")
        raise ValueError("所选声部没有检测到可用的声音。请换一段录音或选择其他声部。")
    # A pickup can push the final few samples into a new measure. Keep
    # that measure even when only the decay of the last note is audible.
    order = [i for k in (4, 0, 1, 2, 3) for i, kind in enumerate(kinds) if kind == k and files[i]]
    index = {original: new for new, original in enumerate(order)}
    for note in notes:
        note["Track"] = index[note["Track"]]
    names, kinds, tones, files, use_stem = [[values[i] for i in order]
                                            for values in (names, kinds, tones, files, use_stem)]
    count = len(kinds)
    peaks = [peak_strip(audio / name, duration, min(8192, max(512, bars * 32)))
             if name else None for name in files]
    if vocal_details:
        checks = sum(1 for event in notes if event.get("VocalCheck"))
        decisions.extend(vocal_details)
        if checks:
            decisions.append("人声 %d 处待复听 · Ctrl + Shift + V" % checks)
    score = dict(Version=4, ClassicVocal=not smart_vocal,
                 VocalAnalysis=" · ".join(vocal_details), SeparationInfo=" · ".join(decisions), Bpm=bpm, Bars=bars, Tone=tones, Mute=[False] * count,
                 Kinds=kinds, Names=names, StemFiles=files, UseStem=use_stem, PlaybackRevision=1,
                 StemPeaks=peaks, SourceDuration=duration, MixedRecording=not job.get("Isolated",False),
                 Plugins=[None] * count, PluginStates=[None] * count,
                 GuitarTuning=guitar, BassTuning=bass, Samples=[None] * (6 * count),
                 ReferenceFile=str(Path(job["File"]).resolve()), ReferenceOrigin=origin, ReferenceBpm=bpm,
                 Roots=[60]*(6 * count), Notes=notes)
    if beat_info:
        score["BeatSummary"]=beat_info
        decisions.insert(0,beat_info)
    if audio_only and beat_info:
        score["BeatOriginHint"]=suggested
    if not audio_only and 2 in kinds:
        score["RhythmTrack"] = kinds.index(2)
        score["RhythmHints"] = [[a,min(b,bars*16),c] for a,b,c in rhythm_hints if a<bars*16]
    supported = set()
    if job.get("SplitKit") and 2 in kinds:
        import drum_parts
        drum = kinds.index(2)
        try:
            score["DrumKit"] = drum_parts.separate(audio / files[drum],audio,drum,report)
            if not audio_only:
                report("根据四路录音复核鼓谱")
                checked=drum_notes.verify_kit([n for n in notes if n["Track"]==drum],
                    [audio/f for f in score["DrumKit"]["Files"]],seconds,origin,bars*16,drum_mix,supported)
                if checked:
                    score["Notes"]=[n for n in notes if n["Track"]!=drum]+[dict(n,Track=drum) for n in checked]
        except (ImportError, ValueError, OSError, RuntimeError) as error:
            report("鼓件分离未完成，已保留鼓组原声")
            print(str(error),file=sys.stderr)
            decisions.append("鼓件未拆分，可按 F2 重试")
            score["SeparationInfo"]=" · ".join(decisions)
    if not audio_only and 2 in kinds:
        import drum_ai
        drum = kinds.index(2)
        current=score["Notes"]
        verified,info = drum_ai.review(audio/files[drum],[h for h in current if h["Track"]==drum],
                                      drum_mix,seconds,origin,bars*16,report,supported,
                                      job["File"] if score["MixedRecording"] else None)
        score["Notes"] = [h for h in current if h["Track"]!=drum]+[dict(h,Track=drum) for h in verified]
        score["DrumAnalysis"] = info
        decisions.append(info+" · %d 处可复听"%sum(h.get("DrumCheck",0) for h in verified))
    summary = ["RiffDesk · 分轨清单", "", "当前工程使用的录音"] + files
    if decisions:
        summary.extend(["", *decisions])
    if score.get("DrumKit"):
        summary.extend(["", "鼓件子轨 · 调整后替代整组录音，不重复叠加", *score["DrumKit"]["Files"]])
    if kinds.count(4)>1:
        summary.append("人声.wav 是合并对照，不要和各路人声一起混入成品。")
    if kinds.count(0)>1:
        summary.append("电吉他.wav 是合并对照，不要和两路吉他一起混入成品。")
    (audio / "分轨清单.txt").write_text("\n".join(summary)+"\n",encoding="utf-8-sig")
    (work / "result.riff").write_text(json.dumps(score, separators=(",", ":")), encoding="utf-8")


def waveform_preview(source):
    """Read bounded blocks for the native import window, including long files."""
    import numpy as np
    import soundfile as sf
    with sf.SoundFile(source) as audio:
        peaks = []
        count = 360
        for i in range(count):
            start = i * len(audio) // count
            end = (i+1) * len(audio) // count
            if audio.tell() != start:
                audio.seek(start)
            data = audio.read(min(end-start, 8192), dtype="float32", always_2d=True)
            peaks.append(float(np.max(np.abs(data), initial=0)))
        values = np.sqrt(np.clip(np.asarray(peaks)/max(max(peaks), 1e-5), 0, 1))
        report(json.dumps(dict(Seconds=len(audio)/audio.samplerate, Rate=audio.samplerate,
                               Channels=audio.channels, Peaks=np.rint(values*100).astype(int).tolist())))


def reference_clip(work):
    import numpy as np
    import soundfile as sf
    req = json.loads((work / "input.json").read_text(encoding="utf-8-sig"))
    with sf.SoundFile(req["File"]) as audio:
        start = round(req["Start"] * audio.samplerate)
        size = round(req["Seconds"] * audio.samplerate)
        audio.seek(max(0, min(start, len(audio))))
        remaining = max(0, size + min(start, 0))
        if audio.tell() >= len(audio) or not remaining:
            raise ValueError("这一小节已超出原音频的长度。")
        channels = min(2, audio.channels)
        with sf.SoundFile(work / "clip.wav", "w", audio.samplerate, channels, subtype="PCM_16") as out:
            if start < 0:
                out.write(np.zeros((-start, channels), dtype=np.float32))
            while remaining:
                data = audio.read(min(remaining, 65536), dtype="float32", always_2d=True)
                if not len(data):
                    break
                out.write(data[:, :channels])
                remaining -= len(data)


if __name__ == "__main__":
    if sys.argv[1] == "--preview":
        waveform_preview(sys.argv[2])
        sys.exit(0)
    folder = Path(sys.argv[-1])
    try:
        if sys.argv[1] == "--listen":
            reference_clip(folder)
        else:
            transcribe(folder)
    except Exception as exc:
        (folder / "error.txt").write_text(str(exc), encoding="utf-8")
        if isinstance(exc, (ImportError, RuntimeError, MemoryError)):
            sys.exit(2)
        raise
