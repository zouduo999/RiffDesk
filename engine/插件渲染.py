"""Render user-selected VST3 instruments in a separate local process."""
import json
import sys
from pathlib import Path
import wave

sys.path.insert(0, str(Path(__file__).parent / '插件组件'))
import numpy as np
from pedalboard import load_plugin

def run(folder):
    job = json.loads((folder/'input.json').read_text('utf-8-sig'))
    plugin = load_plugin(job['Plugin'])
    if not plugin.is_instrument:
        raise ValueError('请选择乐器类 VST3。')
    preset = folder/'state.bin'
    if preset.exists():
        plugin.raw_state = preset.read_bytes()
    if job['Mode'] == 'edit':
        plugin.show_editor()
    if job['Mode'] != 'render':
        preset.write_bytes(plugin.raw_state)
        return
    events = sorted(job['Events'], key=lambda e: (e[0], e[2]))
    midi = [(bytes((144 if vel else 128, note, vel)), frame/22050) for frame,note,vel in events]
    audio = plugin(midi, duration=job['Frames']/22050, sample_rate=22050, num_channels=2)
    mono = np.nan_to_num(audio.mean(axis=0)).clip(-1,1)
    with wave.open(str(folder/'output.wav'),'wb') as out:
        out.setnchannels(1)
        out.setsampwidth(2)
        out.setframerate(22050)
        out.writeframes((mono*32767).astype('<i2').tobytes())

if __name__ == '__main__':
    folder = Path(sys.argv[1])
    try:
        run(folder)
    except Exception as exc:
        (folder/'error.txt').write_text(str(exc),encoding='utf-8')
        sys.exit(1)
