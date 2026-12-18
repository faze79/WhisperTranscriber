# Changelog

## 1.1.0

### New

- **Live transcription** of a microphone, of the PC audio (WASAPI loopback: calls, videos, webinars), or of both at once.
  A grey draft line follows the sentence being spoken; each sentence is committed after a short pause.
- **Microphone + PC audio**: with *Separate voices* each side is transcribed on its own and tagged `Me:` / `Others:`
  (one shared model, no diarization needed); otherwise the two are mixed into one transcript.
  An echo filter removes from `Me` what the microphone picked up from the speakers.
- **Model catalog**: each model shows download size, VRAM need, whether it fits your GPU and whether it is already
  downloaded; `distil-large-v3.5` (English only) added; any CTranslate2 Whisper model from HuggingFace can be added.
  `turbo` (an alias of `large-v3-turbo`) is no longer listed twice. On a first run the default model is chosen for your GPU.
- Real progress bar during file transcription; resizable window; video files (`.mkv`, `.mov`, `.avi`, ...) accepted.

### Fixed

- Segments are now really streamed while a file is transcribed (before, they all appeared at the end).
- GPU out-of-memory errors: the fastest compute type the GPU supports is used (`int8_float16` on most cards, which
  needs less memory than `int8`), and if the GPU still runs out of memory mid-file the transcription resumes on the CPU
  from the last segment instead of failing.
- Diarization with pyannote 4: uses `speaker-diarization-community-1` (falls back to 3.1), passes the decoded audio
  (no FFmpeg/torchcodec DLL issues), and opens the right model page when HuggingFace answers 403.
- Cancel also stops a running pip install; closing the window stops Python and frees the GPU.
- With `--quit`, errors (or a missing audio file) no longer leave the app waiting for a click: it exits with code 1.
- CUDA libraries are installed also when the GPU appears after the first setup; Python packages are pinned to
  compatible version ranges.
- Toggling timestamps re-renders the text already transcribed.
- Python status messages are localized in all 10 UI languages.

### Security

- The HuggingFace token is stored encrypted for the current Windows user (DPAPI) and is passed to Python through the
  environment instead of the command line.

### Internal

- Python code moved from C# strings to `Scripts/*.py`, embedded in the executable.

## 1.0.0

First public release.
