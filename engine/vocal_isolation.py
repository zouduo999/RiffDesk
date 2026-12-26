"""Local 44.1 kHz BS-RoFormer vocals pass with an opt-in CPU path."""
from contextlib import nullcontext
from pathlib import Path
import os
import warnings
from audio_runtime import MODELS

import numpy as np


_MODELS = Path(os.environ.get("RIFFDESK_VOCAL_MODELS") or MODELS)
_MODEL = "model_bs_roformer_ep_317_sdr_12.9755"


def load(allow_cpu=False, notify=None):
    """Automatic mode retains the fast Demucs path on machines without CUDA."""
    weights = _MODELS / (_MODEL + ".ckpt")
    config = _MODELS / (_MODEL + ".yaml")
    if not (weights.is_file() and config.is_file()):
        return None
    try:
        import torch
        cuda = torch.cuda.is_available()
        if not (cuda or allow_cpu):
            return None
        import yaml
        from audio_separator.separator.uvr_lib_v5.roformer.bs_roformer import BSRoformer

        # The official configuration has two tuple fields. Keep safe_load.
        doc = yaml.safe_load(config.read_text(encoding="utf-8").replace("!!python/tuple", ""))
        options = doc["model"]
        for key in ("freqs_per_bands", "multi_stft_resolutions_window_sizes"):
            options[key] = tuple(options[key])
        chunk = doc["audio"]["chunk_size"]
        if doc["audio"]["sample_rate"] != 44100 or chunk != 352800:
            return None
        model = BSRoformer(**options)
        model.load_state_dict(torch.load(weights, map_location="cpu", weights_only=True))
        model.eval()
        device = "cpu"
        if cuda:
            try:
                model.to("cuda")
                device = "cuda"
            except RuntimeError:
                if not allow_cpu:
                    raise
                model.to("cpu")
                torch.cuda.empty_cache()
                if notify:
                    notify("人声模型无法使用显卡，正在改用 CPU")
    except Exception as exc:
        warnings.warn("BS-RoFormer 人声模型不可用，改用 Demucs。%s" % exc)
        return None

    # Keep one window on the accelerator. Process each CPU window in
    # float32. The overlap-add and sample count are identical on both paths.
    window = np.hamming(chunk).astype(np.float32)[:, None]
    hop = chunk // 2

    def infer(block, count, backend):
        samples = torch.from_numpy(np.ascontiguousarray(block.T)).unsqueeze(0).to(backend)
        context = torch.autocast("cuda", dtype=torch.float16) if backend == "cuda" else nullcontext()
        with context:
            y = model(samples)[0, :, :count].float().cpu().numpy().T
        if y.shape != (count, 2) or not np.isfinite(y).all():
            raise RuntimeError("人声分离结果异常。")
        return y

    @torch.inference_mode()
    def process(stereo, progress=None):
        samples = np.asarray(stereo, dtype=np.float32)
        if samples.ndim != 2 or samples.shape[1] != 2:
            raise ValueError("人声分离需要双声道音频。")
        size = len(samples)
        if size == 0 or not np.any(samples):
            return np.zeros_like(samples)
        starts = list(range(0, size - chunk, hop))
        starts.append(max(0, size - chunk))
        total = np.zeros_like(samples)
        weight = np.zeros((size, 1), dtype=np.float32)
        for index, start in enumerate(starts):
            end = min(size, start + chunk)
            block = samples[start:end]
            count = len(block)
            if count < chunk:
                block = np.pad(block, ((0, chunk-count), (0, 0)))
            if progress is not None and process.device == "cpu":
                progress(index+1, len(starts))
            try:
                prediction = infer(block, count, process.device)
            except RuntimeError:
                if not allow_cpu or process.device != "cuda":
                    raise
                if notify:
                    notify("显卡未能完成专用人声分离，改用 CPU 重试本段")
                model.to("cpu")
                process.device = "cpu"
                torch.cuda.empty_cache()
                prediction = infer(block, count, process.device)
            total[start:end] += prediction * window[:count]
            weight[start:end] += window[:count]
        return total / weight
    process.device = device
    return process
