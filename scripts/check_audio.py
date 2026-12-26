"""A real, offline inference smoke test. Never opens a user's recordings."""
from pathlib import Path
import os
import sys
import tempfile


def check(home):
    os.environ["RIFFDESK_MODELS"] = str(home / "扒谱组件")
    sys.path.insert(0, str(home))
    import numpy as np
    import soundfile as sf
    import torch
    import pitch_notes
    import onnxruntime
    import scipy
    worker = __import__("扒谱")
    print("PyTorch", torch.__version__, "ONNX Runtime", onnxruntime.__version__, "SciPy", scipy.__version__)
    pitch_notes._session()
    with tempfile.TemporaryDirectory() as tmp:
        directory = Path(tmp)
        t = np.arange(44100 * 2) / 44100
        mix = np.sin(2 * np.pi * 110 * t) * 0.14 + np.sin(2 * np.pi * 220 * t) * 0.08
        mix += np.sin(2 * np.pi * 68 * t) * 0.25 * np.exp(-18 * (t % 0.5))
        source = directory / "test.wav"
        sf.write(source, mix, 44100)
        result = worker.split_audio(str(source), [1, 2], directory, 8, 120)
        for k in [1, 2]:
            wav = directory / "audio" / (worker.NAMES[k]+".wav")
            signal, rate = sf.read(wav)
            assert rate == 44100 and signal.shape == (len(t), 2)
            assert np.isfinite(signal).all() and np.max(np.abs(signal)) > 0
        del result
    print("Verified offline inference and stereo WAV output.")


if __name__ == "__main__":
    check(Path(sys.argv[1]).resolve())
