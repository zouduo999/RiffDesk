"""Offline UNMIXX two-singer inference for one mono 44.1 kHz vocal excerpt.

Model provenance, configuration and limitations are in 扒谱组件/duet/README.md.
The two output slots are permutation-invariant, not persistent singer IDs.
"""
from __future__ import annotations

import hashlib
import io
from pathlib import Path
from audio_runtime import MODELS

import numpy as np
import torch
from scipy.ndimage import uniform_filter1d
from scipy.signal import resample_poly
from torch import nn
from torch.nn import functional as F


MODEL_PATH = MODELS / "duet" / "unmixx.ckpt"
SHA256 = "edd8bd0782f85ebb8a6b26bec47808b3130d15c2ccd49c741d2ff5983cb6c359"
# Checkpoint-specific layout: 481 nonnegative FFT bins in 70 learned bands.
_BANDS = (1,) * 40 + (4,) * 10 + (10,) * 8 + (20,) * 8 + (40,) * 3 + (41,)
_FFT, _HOP = 960, 240


class _Conv(nn.Module):
    def __init__(self, kernel=1, *, stride=1, grouped=True, bias=False, project=False):
        super().__init__()
        self.conv = nn.Conv1d(
            128 if project else 256, 256, kernel, stride=stride,
            padding=kernel // 2, groups=256 if grouped else 1, bias=bias,
        )
        self.norm = nn.GroupNorm(1, 256, eps=1e-8)
        self.act = nn.PReLU() if project else nn.Identity()

    def forward(self, x):
        return self.act(self.norm(self.conv(x)))


class _Gate(nn.Module):
    def __init__(self, kernel):
        super().__init__()
        self.local_embedding = _Conv(kernel)
        self.global_act = _Conv(kernel)
        self.global_embedding = _Conv(kernel)

    def forward(self, local, context):
        length = local.shape[-1]
        gate = F.interpolate(self.global_act(context).sigmoid(), size=length)
        bias = F.interpolate(self.global_embedding(context), size=length)
        return gate * self.local_embedding(local) + bias


class _Context(nn.Module):
    def __init__(self):
        super().__init__()
        self.fc1 = _Conv(grouped=False)
        self.dwconv = nn.Conv1d(256, 256, 5, padding=2, groups=256)
        self.fc2 = _Conv(grouped=False)

    def forward(self, pooled):
        return self.fc2(self.dwconv(self.fc1(pooled)).relu())


class _Pyramid(nn.Module):
    def __init__(self):
        super().__init__()
        self.proj_1x1 = _Conv(project=True, grouped=False, bias=True)
        self.spp_dw = nn.ModuleList(_Conv(5, stride=s, bias=True) for s in (1, 2, 2, 2, 2))
        self.globalatt = _Context()
        self.loc_glo_fus = nn.ModuleList(_Gate(1) for _ in range(5))
        self.last_layer = nn.ModuleList(_Gate(5) for _ in range(4))
        self.res_conv = nn.Conv1d(256, 128, 1)

    def forward(self, x):
        z = self.proj_1x1(x)
        levels = []
        for layer in self.spp_dw:
            z = layer(z)
            levels.append(z)
        context = self.globalatt(sum(F.adaptive_avg_pool1d(t, z.shape[-1]) for t in levels))
        # This checkpoint seeds the decoder at scale 2. Scale 4 contributes
        # to context only; its unused fusion weights still load strictly.
        fused = [self.loc_glo_fus[i](levels[i], context) for i in range(4)]
        decoded = fused[2]
        for i in reversed(range(4)):
            decoded = self.last_layer[i](fused[i], decoded)
        return x + self.res_conv(decoded)


class _Channels(nn.Module):
    def __init__(self, size):
        super().__init__()
        self.gamma = nn.Parameter(torch.ones(1, size, 1, 1))
        self.beta = nn.Parameter(torch.zeros(1, size, 1, 1))

    def forward(self, x):
        last = x.movedim(1, -1)
        result = F.layer_norm(last, (last.shape[-1],), self.gamma.flatten(), self.beta.flatten())
        return result.movedim(-1, 1)


class _Projection(nn.Module):
    def __init__(self, width):
        super().__init__()
        self.conv = nn.Conv2d(128, width, 1)
        self.act = nn.PReLU()
        self.norm = _Channels(width)

    def forward(self, x):
        return self.norm(self.act(self.conv(x)))


class _Attention(nn.Module):
    def __init__(self):
        super().__init__()
        self.Queries = nn.ModuleList(_Projection(4) for _ in range(4))
        self.Queries_noise = nn.ModuleList(_Projection(4) for _ in range(4))
        self.Keys = nn.ModuleList(_Projection(4) for _ in range(4))
        self.Values = nn.ModuleList(_Projection(32) for _ in range(4))
        self.attn_concat_proj = _Projection(128)

    @staticmethod
    def _heads(layers, x):
        # Batch size one: (heads, sequence, channels-per-head * other axis).
        return torch.cat([p(x) for p in layers], 0).transpose(1, 2).flatten(2)

    def forward(self, x):
        key = self._heads(self.Keys, x).transpose(1, 2)
        query = self._heads(self.Queries, x)
        reject = self._heads(self.Queries_noise, x.roll(64, dims=1))
        scale = query.shape[-1] ** -0.5
        focus = ((query @ key) * scale).softmax(-1)
        suppress = ((reject @ key) * -scale).softmax(-1)
        attended = ((focus + suppress) * 0.5) @ self._heads(self.Values, x)
        heads = attended.reshape(4, x.shape[2], 32, x.shape[3])
        return x + self.attn_concat_proj(heads.transpose(1, 2).reshape_as(x))


class _Separator(nn.Module):
    def __init__(self):
        super().__init__()
        self.freq_path = nn.ModuleList([_Pyramid(), _Attention(), _Channels(128)])
        self.frame_path = nn.ModuleList([_Pyramid(), _Attention(), _Channels(128)])
        self.concat_block = nn.Sequential(nn.Conv2d(128, 128, 1, groups=128), nn.PReLU())

    @staticmethod
    def _axis(x, layers):
        # (1, channels, sequence, other) -> (other, channels, sequence)
        pyramid, attention, normalize = layers
        features = pyramid(x[0].permute(2, 0, 1).contiguous())
        features = features.permute(1, 2, 0).unsqueeze(0).contiguous()
        return x + normalize(attention(features))

    def forward(self, encoded):
        x = encoded
        for iteration in range(8):
            if iteration:
                x = self.concat_block(x + encoded)
            x = self._axis(x, self.freq_path)
            x = self._axis(x.transpose(-1, -2), self.frame_path).transpose(-1, -2)
        return x


class _UNMIXX(nn.Module):
    def __init__(self):
        super().__init__()
        self.register_buffer("window", torch.hann_window(_FFT), persistent=False)
        self.BN = nn.ModuleList(
            nn.Sequential(nn.GroupNorm(1, 2 * w, eps=torch.finfo(torch.float32).eps),
                          nn.Conv1d(2 * w, 128, 1)) for w in _BANDS
        )
        self.separator = _Separator()
        self.mask = nn.ModuleList(
            nn.Sequential(nn.PReLU(), nn.Conv1d(128, 8 * w, 1, groups=2)) for w in _BANDS
        )

    def forward(self, signal):
        spectrum = torch.stft(signal, _FFT, _HOP, window=self.window, return_complex=True)
        features = [encode(torch.cat((band.real, band.imag)).unsqueeze(0))
                    for band, encode in zip(spectrum.split(_BANDS), self.BN)]
        hidden = self.separator(torch.stack(features, dim=2))
        masks = []
        for i, decode in enumerate(self.mask):
            # Two complex source masks, with independent learned sigmoid gates.
            value, gate = decode(hidden[:, :, i]).reshape(2, 2, 2, _BANDS[i], -1)
            real, imag = value * gate.sigmoid()
            masks.append(torch.complex(real, imag))
        mask = torch.cat(masks, dim=1)
        mask += (1 - mask.sum(0)) * 0.5
        return torch.istft(mask * spectrum, _FFT, _HOP, window=self.window, length=signal.numel())


def load(device=None):
    """Load local verified weights once. Call the result on short mono excerpts."""
    payload = MODEL_PATH.read_bytes()
    if hashlib.sha256(payload).hexdigest() != SHA256:
        raise ValueError("UNMIXX 双人声模型文件损坏，校验失败。")
    state = torch.load(io.BytesIO(payload), map_location="cpu", weights_only=True)["state_dict"]
    model = _UNMIXX()
    model.load_state_dict({k.removeprefix("audio_model."): v for k, v in state.items()}, strict=True)
    device = torch.device(device or ("cuda" if torch.cuda.is_available() else "cpu"))
    model.to(device).eval()

    @torch.inference_mode()
    def separate(samples):
        mono = np.asarray(samples, dtype=np.float32)
        if mono.ndim != 1 or not np.isfinite(mono).all():
            raise ValueError("双人声模型需要有限数值组成的单声道音频。")
        if not mono.any():
            return np.zeros((2, mono.size), dtype=np.float32)
        down = resample_poly(mono, 80, 147)
        # STFT reflection padding requires > 480 samples even for a final tail.
        signal = torch.from_numpy(down).to(device)
        if signal.numel() <= _FFT // 2:
            signal = F.pad(signal, (0, _FFT - signal.numel()))
        pair = model(signal).cpu().numpy()[:, :down.size]
        out = resample_poly(pair, 147, 80, axis=-1)[:, :mono.size].copy()
        # The model never sees content above 12 kHz. Distribute the missing
        # detail by local energy, preserving the input sum without peak scaling.
        power = uniform_filter1d(out * out, size=1323, axis=-1, mode="nearest")
        np.maximum(power, 0, out=power)
        power += 1e-16
        weight = power[0] / power.sum(axis=0)
        out[0] += weight * (mono - out.sum(axis=0))
        out[1] = mono - out[0]
        if not np.isfinite(out).all():
            raise FloatingPointError("UNMIXX 双人声推理结果异常。")
        return out

    return separate
