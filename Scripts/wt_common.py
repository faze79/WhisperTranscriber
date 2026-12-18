# Shared helpers for the Python side of Whisper Transcriber.
# Protocol: one JSON object per line on stdout, {"kind": ..., ...}.
import gc
import json
import os
import sys

os.environ.setdefault('HF_HUB_DISABLE_SYMLINKS_WARNING', '1')

SAMPLE_RATE = 16000

# Models stay referenced until os._exit: destroying a CUDA model on Windows can crash the process (0xC0000409).
_KEEP_ALIVE = []


def emit(kind, **kw):
    print(json.dumps({'kind': kind, **kw}, ensure_ascii=False), flush=True)


def log(msg):
    emit('log', msg=str(msg))


def status(code, **args):
    """Status messages carry a code + arguments; the UI localizes them."""
    emit('status', code=code, args=args)


def read_config():
    # Config arrives as the first line of stdin, so secrets never appear on the command line.
    line = sys.stdin.buffer.readline()
    return json.loads(line.decode('utf-8'))


def setup_cuda_dlls():
    """Expose the CUDA DLLs shipped by the pip nvidia-* packages (Windows: bin/)."""
    try:
        import nvidia
        root = os.path.dirname(nvidia.__file__) if getattr(nvidia, '__file__', None) else nvidia.__path__[0]
        found = []
        for sub in ('cublas', 'cudnn', 'cuda_nvrtc', 'cuda_runtime'):
            for leaf in ('bin', 'lib'):
                p = os.path.join(root, sub, leaf)
                if os.path.isdir(p):
                    os.add_dll_directory(p)
                    found.append(p)
        # CTranslate2 loads cuBLAS/cuDNN lazily with LoadLibrary, which only searches PATH.
        os.environ['PATH'] = os.pathsep.join(found + [os.environ.get('PATH', '')])
        log(f'CUDA dirs: {found}' if found else 'no nvidia CUDA dirs found')
    except Exception as e:
        log(f'no cuda libs: {e!r}')


def pick_compute_type(device, requested):
    if requested and requested != 'auto':
        return requested
    try:
        import ctranslate2
        supported = ctranslate2.get_supported_compute_types(device)
    except Exception as e:
        log(f'get_supported_compute_types failed: {e!r}')
        return 'int8'
    order = ('int8_float16', 'int8', 'float16', 'float32') if device == 'cuda' else ('int8', 'float32')
    for ct in order:
        if ct in supported:
            return ct
    return 'default'


def is_oom(e):
    s = str(e).lower()
    return 'out of memory' in s or 'mkl_malloc' in s or 'cudamalloc' in s or 'cublas_status_alloc' in s


def _is_cached(model, models_dir):
    try:
        from faster_whisper.utils import download_model
        download_model(model, local_files_only=True, cache_dir=models_dir)
        return True
    except Exception:
        return os.path.isdir(model)  # local folder path


def load_model(model, device, compute_type, models_dir):
    """Returns (WhisperModel, device actually used). Falls back to CPU if the GPU cannot load it."""
    from faster_whisper import WhisperModel
    if not _is_cached(model, models_dir):
        status('downloading', model=model)
    ct = pick_compute_type(device, compute_type)
    status('loading', model=model, device=device, compute=ct)
    try:
        m = WhisperModel(model, device=device, compute_type=ct, download_root=models_dir)
        _KEEP_ALIVE.append(m)
        return m, device
    except Exception as e:
        if device == 'cpu':
            raise
        log(f'load failed on {device}/{ct}: {e!r}')
        status('cpu_fallback', reason=str(e))
        gc.collect()
        m = WhisperModel(model, device='cpu', compute_type='int8', download_root=models_dir)
        _KEEP_ALIVE.append(m)
        return m, 'cpu'


def to_cpu(model, cfg):
    """Reload on the CPU a model whose GPU ran out of memory (the GPU one is kept alive, see _KEEP_ALIVE)."""
    m, _ = load_model(cfg['model'], 'cpu', 'int8', cfg['models_dir'])
    return m


def language_arg(cfg):
    lang = cfg.get('language')
    return None if lang in (None, '', 'auto') else lang


def run_main(main):
    import traceback
    try:
        main()
        emit('done')
        sys.stdout.flush()
        sys.stderr.flush()
        os._exit(0)  # bypass CUDA teardown crash on Windows (0xC0000409)
    except Exception as e:
        for line in traceback.format_exc().splitlines():
            log(line)
        emit('fatal', msg=str(e))
        sys.stdout.flush()
        os._exit(1)
