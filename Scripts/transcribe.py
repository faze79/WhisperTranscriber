# File transcription: streams segments as they are produced, optional speaker diarization.
import os
import re
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))  # embedded Python ignores the script dir
from wt_common import (SAMPLE_RATE, emit, is_oom, language_arg, load_model, log, read_config,
                       run_main, setup_cuda_dlls, status, to_cpu)

DIARIZATION_PIPELINES = ('pyannote/speaker-diarization-community-1', 'pyannote/speaker-diarization-3.1')


def transcribe(cfg, audio):
    model, device = load_model(cfg['model'], cfg['device'], cfg['compute_type'], cfg['models_dir'])
    duration = len(audio) / SAMPLE_RATE
    opts = dict(language=language_arg(cfg), beam_size=5, vad_filter=True,
                initial_prompt=cfg.get('initial_prompt') or None)
    status('transcribing')
    segments, offset, info_sent = [], 0.0, False
    while True:
        try:
            segs, info = model.transcribe(audio[int(offset * SAMPLE_RATE):], **opts)
            if not info_sent:
                emit('info', language=info.language, duration=duration)
                info_sent = True
            for s in segs:
                seg = {'i': len(segments), 'start': s.start + offset, 'end': s.end + offset, 'text': s.text}
                segments.append(seg)
                emit('segment', **seg)
                if duration > 0:
                    emit('progress', pct=min(100.0, seg['end'] * 100.0 / duration))
            return segments
        except Exception as e:
            if device == 'cpu' or not is_oom(e):
                raise
            # GPU ran out of memory mid-way: keep what we have, resume on the CPU from the last segment.
            log(f'OOM on GPU: {e!r}')
            status('oom_cpu')
            model, device = to_cpu(model, cfg), 'cpu'
            offset = segments[-1]['end'] if segments else 0.0


def load_pipeline(token):
    from pyannote.audio import Pipeline
    gated, last_err = None, None
    for repo in DIARIZATION_PIPELINES:
        try:
            try:
                pipe = Pipeline.from_pretrained(repo, token=token)
            except TypeError:  # pyannote < 3.3
                pipe = Pipeline.from_pretrained(repo, use_auth_token=token)
            if pipe is not None:
                log(f'diarization pipeline: {repo}')
                return pipe, None
            last_err = RuntimeError(f'{repo}: Pipeline is None (token or model conditions)')
        except Exception as e:
            last_err = e
            log(f'pipeline {repo} failed: {e!r}')
            msg = str(e)
            if gated is None and ('403' in msg or 'gated' in msg.lower() or 'restricted' in msg.lower()):
                m = re.search(r'https://huggingface\.co/[A-Za-z0-9\-_/\.]+', msg)
                gated = re.sub(r'/resolve/.*$', '', m.group(0)) if m else f'https://huggingface.co/{repo}'
    return None, (gated, last_err)


def diarize(cfg, audio, segments):
    status('diarizing')
    import torch
    pipe, failure = load_pipeline(os.environ.get('WT_HF_TOKEN') or None)
    if pipe is None:
        gated, err = failure
        if gated:
            emit('gated_repo', url=gated)
        else:
            status('diarize_failed', reason=str(err))
        return
    if torch.cuda.is_available():
        pipe.to(torch.device('cuda'))
    # Pass the waveform already decoded by PyAV: avoids torchcodec/FFmpeg DLL problems on Windows.
    out = pipe({'waveform': torch.from_numpy(audio).unsqueeze(0), 'sample_rate': SAMPLE_RATE})
    # pyannote 4 returns DiarizeOutput (exclusive = one speaker at a time, ideal for transcripts); 3.x an Annotation.
    ann = getattr(out, 'exclusive_speaker_diarization', None) or getattr(out, 'speaker_diarization', out)
    turns = [(t.start, t.end, lbl) for t, _, lbl in ann.itertracks(yield_label=True)]
    for seg in segments:
        best, best_overlap = None, 0.0
        for s, e, lbl in turns:
            ov = min(seg['end'], e) - max(seg['start'], s)
            if ov > best_overlap:
                best, best_overlap = lbl, ov
        emit('speaker', i=seg['i'], speaker=best or 'SPEAKER_??')


def main():
    cfg = read_config()
    setup_cuda_dlls()
    from faster_whisper.audio import decode_audio
    audio = decode_audio(cfg['audio'], sampling_rate=SAMPLE_RATE)
    segments = transcribe(cfg, audio)
    if cfg.get('diarize') and segments:
        try:
            diarize(cfg, audio, segments)
        except Exception as e:
            log(f'diarization failed: {e!r}')
            status('diarize_failed', reason=str(e))


run_main(main)
