# 听笺：本地语音合成划词朗读助手

在 Windows 的任意软件里选中一段文字，按 **Ctrl + Alt + J**，就用本机的 Qwen3-TTS 模型读出来。模型在本机显卡上运行，文字不上传。

> **状态（2026-12-02）**：可以日常使用。音色相似度和长文中途的音色稳定性还没调好，问题、原因分析和排查方向见 [docs/已知问题与排查方向.md](docs/已知问题与排查方向.md)。
> 这份代码还没有在其他电脑上验证过安装流程。

## 功能

- **划词朗读**：
  - 优先用 Windows 无障碍接口（UI Automation）读取选区；
  - 读不到时临时复制一次，读完恢复剪贴板（支持文本、HTML、RTF、图片等常见格式）；
  - 密码框不读。
- **流式播放**：边合成边播放。模型就绪后，从按快捷键到出声，实测 0.6–1.8 秒。
- **加速推理**：内置 faster-qwen3-tts（CUDA 图 + 流式解码）。0.6B 模型合成 300 字约 25 秒，原版约 121 秒。
- **播放控制**：
  - 暂停、继续、停止；
  - 0.75–1.40 倍变速，音高不变；
  - 快捷键可改；
  - 可以收进托盘常驻。
- **音色管理**：
  - 导入一段 2–30 秒的单人录音和台词，就能新增音色；
  - 支持用一个录音文件夹做小样本微调（说话人向量 + 注意力层低秩适配，权重约 5 MB）。
- **长文自检与中英混读**（实验功能，需要额外配置，见下文）：
  - 每段生成后先比对音色、音高和语速，偏离较大就重新生成；
  - 中英混读时，英文按完整句子分段。
- **隐私**：
  - 前端和后台通过私有管道通信，不开放网络端口；
  - 不记录键盘输入。

## 运行要求

- Windows 10/11 64 位，自带 .NET Framework 4.x（用来编译界面程序）。
- 带 CUDA 的 NVIDIA 显卡：
  - 0.6B 模型峰值显存约 2.6 GB；
  - 1.7B 模型约 4.6 GB。
- Python 3.12（64 位）。
- 磁盘空间约 15 GB（PyTorch 和模型）。

## 安装（未在其他电脑验证）

在仓库根目录打开 PowerShell，按下面五步操作。

**1. 建 Python 环境并安装依赖**

PyTorch 是 CUDA 12.8 版本，需要额外指定下载源：

```powershell
py -3.12 -m venv .venv
.venv\Scripts\python -m pip install -r requirements.lock --extra-index-url https://download.pytorch.org/whl/cu128
```

**2. 下载模型**

需要完整的模型目录。1.7B 是可选的，个人音色可以指定用它：

```powershell
.venv\Scripts\hf download Qwen/Qwen3-TTS-12Hz-0.6B-Base --local-dir models\Qwen3-TTS-12Hz-0.6B-Base
.venv\Scripts\hf download Qwen/Qwen3-TTS-12Hz-1.7B-Base --local-dir models\Qwen3-TTS-12Hz-1.7B-Base
```

**3. 组装独立运行目录**

这一步会生成 `runtime\python` 和 `runtime\Qwen3-TTS-*`，路径与 `runtime.json` 对应：

```powershell
.venv\Scripts\python src\assemble_runtime.py models\Qwen3-TTS-12Hz-0.6B-Base models\Qwen3-TTS-12Hz-1.7B-Base
```

只用 0.6B 时，去掉第二个路径参数即可。

**4. 编译桌面程序**

用的是 Windows 自带的 C# 编译器，会在根目录生成 `听笺.exe`：

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1
```

**5. 启动**

双击 `听笺.exe`，点「启动服务」，等状态显示「就绪」。然后在其他软件里选中文字，按 Ctrl + Alt + J。第一次启动要加载权重并预热 CUDA，可能需要几十秒。

## 自带音色

`voices/` 里有两个原创音色，都是用 Qwen3-TTS-12Hz-1.7B-VoiceDesign 按文字描述生成的，不对应任何真人：

| 名称 | 描述 |
|---|---|
| 清和（默认） | 成年女性，声音清亮温和 |
| 林川 | 成年男性，声音沉静温暖 |

**关于声音的使用**：在中国，自然人的声音受《民法典》第一千零二十三条保护。自行添加或微调音色时，请只使用你本人的录音，或者已取得复刻许可的录音；生成的声音不要冒充他人。

## 目录

| 路径 | 内容 |
|---|---|
| `src/App.cs`、`ReaderLayout.cs` | 桌面界面、托盘、快捷键、设置 |
| `src/Selection.cs`、`ClipboardSnapshot.cs` | 读取选区，剪贴板暂存与恢复 |
| `src/SampleLibrary.cs`、`TrainingFiles.cs` | 试听编号浏览、训练录音选择 |
| `src/service.py` | 常驻推理服务：管道通信、生成、播放 |
| `src/engine.py`、`stream_engine.py` | 模型加载、分句、流式生成、微调权重加载 |
| `src/long_read.py`、`bilingual_read.py`、`reading_plan.py`、`readback.py` | 长文自检、中英混读分句、语音识别回读核对 |
| `src/voice_pitch.py`、`tempo.py` | 降调（Praat）、变速（ffmpeg atempo） |
| `src/import_voice.py`、`train_voice.py` | 导入音色、小样本微调 |
| `src/archive_sample.py` | 「试听音色」生成结果的编号存档 |
| `src/assemble_runtime.py` | 组装独立运行目录 |
| `vendor/faster_qwen3_tts/` | faster-qwen3-tts 0.3.0（MIT 许可） |
| `voices/` | 两个原创音色的参考录音和台词 |
| `docs/` | 已知问题、原因分析与排查方向 |

## 实验功能的额外配置

长文自检和中英混读要对照一段「认可的朗读样本」，仓库里不附带。不配置时，程序按普通分句朗读，其他功能不受影响。

- **长文自检**：
  - 在 `state/voices/朗读参照/<音色参考录音文件名>.json` 写入三个字段：
    - `audio`：认可样本的 WAV；
    - `text`：样本台词；
    - `profileAudio`：该音色的参考录音路径。
  - 超过 40 字的文本会逐段比对。
- **中英混读**：
  - 在 `state/voices/双语参照/` 放同名 JSON。除上面三个字段外，再加两个字段：
    - `englishAudio`：英文参考录音；
    - `englishText`：英文台词。
  - 回读核对要用本地 SenseVoice 模型，放在 `runtime/SenseVoice/`，需要 `verified.onnx` 和 `tokens.txt` 两个文件。

## 没有放进仓库的内容

- 运行环境 `runtime/`：独立 Python 和模型权重，约 12 GB，按上面的步骤在本机生成。
- 个人音色、微调权重、设置和日志（`state/`）。
- 试听存档、评测录音和调音材料。这些都含有个人录音，只留在本机。

## 许可

- `vendor/faster_qwen3_tts/` 采用 MIT 许可，见 `vendor/faster_qwen3_tts-0.3.0.dist-info/licenses/LICENSE`。
- Qwen3-TTS 模型和 `qwen-tts` 包遵循其各自的许可，需要自行下载。
- 其余代码暂未选择开源许可。
