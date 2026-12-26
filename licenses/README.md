# 依赖与许可

RiffDesk 自身源码按根目录的 MIT 许可证发布。第三方库、模型和插件保留各自的许可。这里的源码许可不延伸到用户导入的录音、采样、歌词或模型文件。

## 随附的运行库

[NAudio 2.2.1](https://github.com/naudio/NAudio/tree/v2.2.1) 的两个 netstandard2.0 文件取自 NuGet，见 [NAudio.txt](NAudio.txt)。

| 文件 | SHA-256 |
| --- | --- |
| NAudio.Core.dll | `fcf493fc47a2f478a65303886b975fbdbf714cbb1f2d79f7fce97e4bb16b01a8` |
| NAudio.WinMM.dll | `749a01ebbb5edd8b1a03c5263b04de6acadecf52e4cc84d7412bc6e93f180958` |

## 按需下载的音频组件

- [Demucs](https://github.com/adefossez/demucs) 和 [HTDemucs 发布目录](https://github.com/facebookresearch/demucs/tree/main/demucs/remote)。参阅 [原项目 MIT 许可](Demucs-LICENSE.txt)。
- [Spotify Basic Pitch](https://github.com/spotify/basic-pitch) 的 ICASSP 2022 ONNX 文件，取自 [Basic Pitch 0.4.0](https://pypi.org/project/basic-pitch/0.4.0/)。参阅 [Apache 2.0 许可](BasicPitch-LICENSE.txt)。
- Python 包由安装器从发行渠道安装，版本见 `scripts/requirements.txt` 和 `scripts/install-audio.ps1`。包括 [PyTorch](https://pytorch.org/)、[ONNX Runtime](https://onnxruntime.ai/)、NumPy、SciPy 和 SoundFile。[Pedalboard](https://github.com/spotify/pedalboard) 是可选的独立插件桥接依赖。
- 其他可选模型及插件未随源码和便携包发布。请自行核对所用版本的来源、授权和用途限制。
