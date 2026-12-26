"""Numerical invariants without downloads, GPU, or third-party recordings."""
from pathlib import Path
import sys
import tempfile
import unittest
import numpy as np

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "engine"))
worker = __import__("扒谱")


class SeparationTests(unittest.TestCase):
    def test_auto_uses_vocal_model_for_instruments(self):
        for selected in ([0], [1, 2], [2], [4], [0, 1, 2, 4]):
            self.assertTrue(worker.want_vocal_pass(selected, True, True, True, "auto"))
            self.assertFalse(worker.want_vocal_pass(selected, True, True, True, "light"))
            self.assertFalse(worker.want_vocal_pass(selected, False, True, True, "auto"))
        self.assertFalse(worker.want_vocal_pass([2], True, False, True, "auto"))
        self.assertFalse(worker.want_vocal_pass([1], True, True, False, "auto"))

    def test_overlap_alignment_and_mix(self):
        rng = np.random.default_rng(42)
        ramp = ((1 - np.cos(np.linspace(0, np.pi, 128))) / 2)[:, None].astype("f")
        mix = rng.normal(size=(512, 2)).astype("f")
        a = rng.normal(size=mix.shape).astype("f")
        b = mix - a
        old = rng.normal(size=(128, 2)).astype("f")
        original = a.copy()
        tail = worker.join_predictions(a, 72, 287, old, ramp)
        worker.join_predictions(b, 72, 287, mix[72:200] - old, ramp)
        np.testing.assert_allclose(a + b, mix, atol=1e-6)
        np.testing.assert_array_equal(tail, original[359:487])
        np.testing.assert_array_equal(a[72], old[0])
        np.testing.assert_allclose(a[199:], original[199:], atol=1e-6)
        self.assertFalse(np.shares_memory(a, tail))

    def test_short_final_block(self):
        data = np.zeros((31, 2), "f")
        tail = worker.join_predictions(data, 28, 3, np.ones((9, 2), "f"), np.zeros((9, 1), "f"))
        self.assertEqual(len(tail), 0)
        self.assertEqual(data[:28].sum(), 0)
        self.assertEqual(data[28:].sum(), 6)

    def test_drum_fallback_is_conditional(self):
        a = np.random.default_rng(12).normal(size=(65536, 2)).astype("f")
        silence = np.zeros_like(a)
        self.assertIs(worker.protect_drums(a, silence, lambda: self.fail("unneeded pass")), a)
        clean = worker.protect_drums(silence, a * 4, lambda: a)
        np.testing.assert_allclose(clean, a * .8, atol=1e-6)
        same = worker.protect_drums(a, a * 5, lambda: a * 1.5)
        np.testing.assert_allclose(same, a, atol=1e-6)

    def test_bass_dropout_and_silent_estimates(self):
        a = np.random.default_rng(8).normal(size=(48001, 2)).astype("f")
        z = np.zeros_like(a)
        for bass in (True, False):
            np.testing.assert_array_equal(worker.merge_expert(z, z, bass), z)
            np.testing.assert_array_equal(worker.merge_expert(a, a, bass), a)
        np.testing.assert_allclose(worker.merge_expert(a, z, True), a, atol=1e-6)

    def test_isolated_input_never_runs_demucs(self):
        import soundfile as sf
        with tempfile.TemporaryDirectory() as tmp:
            folder = Path(tmp)
            x = np.arange(48000, dtype="f") / 48000
            wav = folder / "single.wav"
            sf.write(wav, .25 * np.cos(2 * np.pi * 69 * x), 48000)
            stems, clock, duration, guitar = worker.split_audio(
                str(wav), [0], folder, 8, 120, isolated=True)
            self.assertEqual(set(stems), {0})
            self.assertEqual(duration, 1)
            self.assertEqual(len(clock), 22050)
            self.assertEqual(guitar.shape, (22050, 2))
            self.assertEqual(sf.info(folder / "audio" / (worker.NAMES[0] + ".wav")).frames, 44100)


if __name__ == "__main__":
    unittest.main()
