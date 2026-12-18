# Whisper Transcriber

A self-contained Windows desktop app for offline audio transcription — of files, or live from a microphone and the PC audio —, powered by [faster-whisper](https://github.com/SYSTRAN/faster-whisper) (CTranslate2). Built with .NET 10 + Windows Forms.

It downloads, installs and manages Python and all its dependencies for you. No setup required beyond launching the .exe.

![Whisper Transcriber screenshot](docs/screenshot.png)

## Features

- **Zero-setup install** — first launch downloads embedded Python + faster-whisper + CUDA libraries automatically
- **Live transcription** — transcribe what a microphone hears, or what the PC is playing (Teams/Zoom calls, videos) through WASAPI loopback; a draft of the current sentence updates while people talk, and the sentence is committed after a pause
- **NVIDIA GPU acceleration** — picks the fastest `compute_type` the card supports (`int8_float16` on most cards, `float16` on RTX 50-series), resumes on the CPU if the GPU runs out of memory mid-file
- **Model catalog** — `large-v3-turbo` (default), `large-v3`, `large-v2`, `medium`, `small`, `base`, `tiny`, `distil-large-v3.5` (English only), plus any CTranslate2 Whisper model from HuggingFace; shows download size, VRAM need, whether it fits your GPU and whether it is already downloaded
- **Speaker diarization** — optional, via [pyannote.audio](https://github.com/pyannote/pyannote-audio); guides you through the HuggingFace token + gated-model acceptance flow with clickable links
- **Initial prompt** — pass a vocabulary hint (proper nouns, jargon) to dramatically improve accuracy
- **10-language UI** — Italian, English, Spanish, French, German, Portuguese, Russian, Chinese, Japanese, Arabic
- **Real-time output** — segments appear as they are produced, with a real progress bar and optional timestamps
- **Export** — save as `.txt` or `.srt` (SubRip subtitles)
- **Persisted settings** — remembers your last model, language, prompt and UI choices
- **Drag & drop** — drop an audio file onto the window
- **"Open with…"** — pass the audio path as the first CLI argument
- **Powerful CLI** — fully scriptable, including auto-start and auto-quit
- **Single-file portable .exe** — ~50 MB, no installer

## Requirements

- Windows 10/11 (x64)
- ~1 GB free disk for Python + faster-whisper, plus model size (75 MB – 3 GB)
- Optional: NVIDIA GPU with CUDA 12 support for hardware acceleration

## Installation

1. Download `WhisperTranscriber.exe` from the [latest release](../../releases/latest)
2. Place it anywhere and double-click

The first launch will download Python (~25 MB), faster-whisper, and CUDA libraries (~500 MB) into `%LOCALAPPDATA%\WhisperTranscriber\`. This takes a few minutes; subsequent launches are instant.

## Usage

### GUI

Launch the app, pick an audio file (browse or drag & drop), choose a model, then click **Transcribe**. Output appears live; save to `.txt` or `.srt` when done.

### Live transcription

Pick a source in the **Live** row and click **● Live**:

- 🎤 a microphone — what you say
- 🔊 *PC audio* — whatever the PC is playing on that output device (a call, a video, a webinar)
- 🎤+🔊 *microphone + PC audio* — both sides of a call. With **Separate voices** checked, each side is transcribed on its own and tagged `Me:` / `Others:` (no diarization needed); unchecked, the two are mixed into one transcript. A headset works best; with speakers the microphone also hears the call, and the echo filter removes from `Me` the sentences that match what the PC was playing

The grey line shows a draft of the sentence being spoken; each sentence is committed to the output after a short pause (or after 20 s of continuous speech). Click **■ Stop** to finish: the last sentence is transcribed before it stops. Use a fast model (`large-v3-turbo` on a GPU, `small` or `base` on the CPU) to keep up in real time.

### CLI

```
WhisperTranscriber.exe [audio-file] [options]

  -m, --model <name>      Model (large-v3-turbo, large-v3, medium, small, ...) or a HuggingFace CTranslate2 repo id
  -l, --language <code>   Audio language (it, en, fr, de, es, pt, ru, zh, ja, ar, auto)
  -p, --prompt <text>     Initial prompt (vocabulary hint)
  -d, --diarize           Identify speakers (requires HuggingFace token)
  -o, --output <path>     Save result to file (.txt or .srt)
      --no-timestamps     Output without timestamps (alias --plain)
      --timestamps        Force timestamp inclusion
  -s, --start             Start transcription automatically
  -q, --quit              Close app on completion (implies --start); exit code 1 on error, no dialogs
  -h, --help              Show help
```

Examples:

```bash
WhisperTranscriber.exe "interview.aac" -m large-v3-turbo -l it -s

WhisperTranscriber.exe "lecture.mp3" -m medium -l en -p "Riemann, eigenvalue, Hilbert" -o "lecture.txt" -q

WhisperTranscriber.exe "meeting.wav" -m large-v3 -d -o "meeting.srt" -q
```

### "Open with…" integration

Right-click an audio file in Explorer → **Open with → Choose another app** → browse to `WhisperTranscriber.exe`. The file is preselected when the app opens.

## Choosing a model

The line under the model list tells you the download size, the GPU memory the model needs and whether it fits your GPU (✓ = already downloaded).

| Model | Download | GPU memory (approx.) | When |
|---|---|---|---|
| `large-v3-turbo` | 1.6 GB | 1.3 GB | Default: near large-v3 accuracy, several times faster. Good for live too |
| `large-v3` / `large-v2` | 3.0 GB | 2.3 GB | Maximum accuracy, slow; needs more than 2 GB of VRAM |
| `medium` | 1.5 GB | 1.3 GB | Accurate, slower than turbo |
| `small` / `base` / `tiny` | 490 / 145 / 75 MB | < 0.6 GB | CPU-only PCs, quick drafts |
| `distil-large-v3.5` | 1.5 GB | 1.2 GB | English only, very fast |

**Other model (HuggingFace)…** accepts the id of any [CTranslate2 Whisper model](https://huggingface.co/models?other=ctranslate2&search=whisper) (e.g. a fine-tune for your language) or a local folder.

On the GPU the app uses the fastest compute type the card supports (`int8_float16` on most NVIDIA cards). If the GPU runs out of memory in the middle of a file, the transcription goes on on the CPU from where it stopped.

## Speaker diarization setup

When you enable **Identify speakers** for the first time:

1. The app asks for a free [HuggingFace token](https://huggingface.co/settings/tokens) (saved locally, encrypted for your Windows user, sent only to HuggingFace)
2. You must accept the user conditions on the pyannote model pages (`community-1` is used with pyannote 4, `3.1` + `segmentation-3.0` as fallback):
   - https://huggingface.co/pyannote/speaker-diarization-3.1
   - https://huggingface.co/pyannote/segmentation-3.0
   - https://huggingface.co/pyannote/speaker-diarization-community-1
3. If a model has not been accepted yet, the app will pop up a dialog with a clickable link straight to that model page

Once configured, every transcription with diarize on prefixes each segment with `SPEAKER_00:`, `SPEAKER_01:`, etc.

## Troubleshooting

All operations write to `%LOCALAPPDATA%\WhisperTranscriber\log.txt`. Open the data folder via the **Open folder** button to inspect logs, clear cached models, or do a full reset (delete the whole folder).

Common issues:

- **Stuck on first launch** → check `log.txt`; usually a network problem during pip install
- **`cublas64_12.dll` not found** → likely you have an NVIDIA GPU but old drivers; update or fall back to CPU
- **`Pipeline is None` during diarization** → token invalid or you haven't accepted all the gated models above
- **"GPU memory full: continuing on the CPU"** → the model is too big for your GPU; pick one marked *fits your GPU*
- **Live: the text lags behind** → the model is too slow for real time on your hardware; use `large-v3-turbo` on a GPU, `small` or `base` on the CPU
- **Live with speakers: your microphone repeats the call** → use a headset; with *Separate voices* the echo filter removes most of it (details in `log.txt`, lines `echo removed`)

See [CHANGELOG.md](CHANGELOG.md) for what changed in each version.

## Built with

- [.NET 10](https://dotnet.microsoft.com/) + Windows Forms
- [faster-whisper](https://github.com/SYSTRAN/faster-whisper) (CTranslate2 backend)
- [OpenAI Whisper](https://github.com/openai/whisper) (models)
- [pyannote.audio](https://github.com/pyannote/pyannote-audio) (diarization)
- [NAudio](https://github.com/naudio/NAudio) (WASAPI capture for live transcription)
- [Embedded Python](https://www.python.org/downloads/windows/) 3.11

## License

[MIT](LICENSE) © 2026 Davide Fasolo
