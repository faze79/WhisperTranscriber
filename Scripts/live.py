# Live transcription of one or more raw PCM streams on stdin, with a single shared model.
#
# stdin: first line = JSON config, then frames: 1 byte stream index + 4 bytes little-endian length + raw PCM.
# config['streams'] = [{'label', 'rate', 'channels', 'format'}, ...]
# config['mode']    = 'separate' (each stream transcribed on its own, segments tagged with its label)
#                   | 'mix'      (streams summed into one, no label)
#
# A Silero VAD cuts each stream into utterances: an utterance is committed ('segment') after a pause,
# or when it gets too long; while someone is still talking, a fast draft ('partial') is shown.
import os
import difflib
import queue
import re
import struct
import sys
import threading
import time

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from wt_common import (SAMPLE_RATE, emit, is_oom, language_arg, load_model, log, read_config,
                       run_main, setup_cuda_dlls, status, to_cpu)

import numpy as np

SR = SAMPLE_RATE


class Converter:
    """Raw interleaved PCM at any rate/channel count -> mono float32 at 16 kHz (stateful, streaming)."""

    def __init__(self, rate, channels, fmt):
        self.rate, self.channels = int(rate), int(channels)
        self.dtype = {'flt': np.float32, 's16': np.int16, 's32': np.int32}[fmt]
        self.frame_bytes = np.dtype(self.dtype).itemsize * self.channels
        self.rest = b''
        self.resampler = None
        if self.rate != SR:
            import av
            self.av = av
            self.resampler = av.AudioResampler(format='flt', layout='mono', rate=SR)

    def feed(self, data):
        data = self.rest + data
        usable = len(data) - len(data) % self.frame_bytes
        self.rest = data[usable:]
        if not usable:
            return np.zeros(0, np.float32)
        x = np.frombuffer(data[:usable], dtype=self.dtype).reshape(-1, self.channels)
        if self.dtype is np.int16:
            x = x.astype(np.float32) / 32768.0
        elif self.dtype is np.int32:
            x = x.astype(np.float32) / 2147483648.0
        mono = np.ascontiguousarray(x.mean(axis=1, dtype=np.float32))
        if self.resampler is None:
            return mono
        frame = self.av.AudioFrame.from_ndarray(mono.reshape(1, -1), format='flt', layout='mono')
        frame.sample_rate = self.rate
        out = self.resampler.resample(frame)
        return np.concatenate([f.to_ndarray().reshape(-1) for f in out]) if out else np.zeros(0, np.float32)


class Mixer:
    """Sums several 16 kHz streams sample by sample; a stream that falls >1 s behind is padded with silence."""

    def __init__(self, n):
        self.pending = [np.zeros(0, np.float32) for _ in range(n)]

    def feed(self, i, x):
        self.pending[i] = np.concatenate([self.pending[i], x])
        longest = max(len(p) for p in self.pending)
        for j, p in enumerate(self.pending):
            if longest - len(p) > SR:  # stalled stream (e.g. device without data): do not hold the others
                self.pending[j] = np.concatenate([p, np.zeros(longest - len(p) - SR // 2, np.float32)])
        n = min(len(p) for p in self.pending)
        if n == 0:
            return np.zeros(0, np.float32)
        out = sum(p[:n] for p in self.pending)
        self.pending = [p[n:] for p in self.pending]
        return np.clip(out, -1.0, 1.0)


def read_exact(f, n):
    data = b''
    while len(data) < n:
        chunk = f.read(n - len(data))
        if not chunk:
            return None
        data += chunk
    return data


def reader(converters, mixer, q):
    """stdin frames -> (stream index, 16 kHz mono samples) on the queue; None at EOF."""
    stdin = sys.stdin.buffer
    while True:
        head = read_exact(stdin, 5)
        if head is None:
            q.put(None)
            return
        sid, length = head[0], struct.unpack('<I', head[1:])[0]
        payload = read_exact(stdin, length)
        if payload is None:
            q.put(None)
            return
        x = converters[sid].feed(payload)
        if mixer is not None:
            x, sid = mixer.feed(sid, x), 0
        if len(x):
            q.put((sid, x))


def words(text):
    return re.findall(r'\w+', text.lower())


def echo_blocks(mine, theirs):
    """Runs of >= 2 identical consecutive words: a single shared word ('the', 'to') is not an echo."""
    sm = difflib.SequenceMatcher(None, mine, theirs, autojunk=False)
    return [b for b in sm.get_matching_blocks() if b.size >= 2]


def overlap(mine, theirs):
    """Share of the words of mine that also appear, in order, in 	heirs (0..1)."""
    if not mine:
        return 0.0
    return sum(b.size for b in echo_blocks(mine, theirs)) / len(mine)


def remove_echo(text, theirs, min_run=3):
    """Removes from 	ext the word runs that also appear in 	heirs; keeps the rest when it is
    at least min_run consecutive words (shorter leftovers are usually transcription differences)."""
    tokens = list(re.finditer(r'\w+', text))
    mine = [t.group(0).lower() for t in tokens]
    matched = set()
    for b in echo_blocks(mine, theirs):
        matched.update(range(b.a, b.a + b.size))
    runs, run = [], []
    for i in range(len(tokens)):
        if i in matched:
            if run: runs.append(run)
            run = []
        else:
            run.append(i)
    if run: runs.append(run)
    parts = []
    for r in runs:
        if len(r) >= min_run:
            end = tokens[r[-1] + 1].start() if r[-1] + 1 < len(tokens) else len(text)
            parts.append(text[tokens[r[0]].start():end].strip())
    return ' '.join(parts)


ECHO_OVERLAP = 0.6   # a microphone draft this similar to what the PC is playing is echo


class Stream:
    """Buffer + VAD state of one audio stream."""

    def __init__(self, label, kind=''):
        self.label = label
        self.kind = kind     # 'mic' / 'loopback' (echo filter), '' when mixed
        self.draft = ''
        self.buf = np.zeros(0, np.float32)
        self.t0 = 0.0        # stream time of buf[0], seconds
        self.checked = 0     # buf length at the last VAD check
        self.drafted = 0     # buf length at the last draft

    def drop(self, n):
        self.buf, self.t0 = self.buf[n:], self.t0 + n / SR
        self.checked = self.drafted = 0


class Live:
    def __init__(self, cfg, labels):
        self.cfg = cfg
        self.model, self.device = load_model(cfg['model'], cfg['device'], cfg['compute_type'], cfg['models_dir'])
        from faster_whisper.vad import VadOptions, get_speech_timestamps
        self.vad = get_speech_timestamps
        self.vad_opts = VadOptions(threshold=0.5, min_silence_duration_ms=300, speech_pad_ms=100)
        self.silence = float(cfg.get('commit_silence', 0.7))   # pause (s) that closes an utterance
        self.max_len = float(cfg.get('max_utterance', 20.0))   # utterances longer than this are split
        self.draft_every = float(cfg.get('draft_interval', 1.0))
        self.user_prompt = (cfg.get('initial_prompt') or '').strip()
        self.context = ''    # recent text of all streams: the conversation is one
        self.lang = language_arg(cfg)
        self.streams = [Stream(label, kind) for label, kind in labels]
        # Echo filter: with speakers instead of a headset the microphone also hears the PC audio.
        # Microphone sentences are held until the PC-audio streams have committed the same time span,
        # then dropped if their words match what the PC played.
        self.echo = (cfg.get('echo_filter', True) and any(s.kind == 'mic' for s in self.streams)
                     and any(s.kind == 'loopback' for s in self.streams))
        self.played = []     # (start, end, words) of recent PC-audio segments
        self.held = []       # microphone segments waiting for the echo check

    def _prompt(self):
        p = (self.user_prompt + ' ' + self.context[-200:]).strip()
        return p or None

    def _transcribe(self, audio, final):
        while True:
            try:
                segs, _ = self.model.transcribe(
                    audio, language=self.lang, beam_size=5 if final else 1, vad_filter=False,
                    condition_on_previous_text=False, initial_prompt=self._prompt(),
                    without_timestamps=not final)
                return [s for s in segs
                        if not (s.no_speech_prob > 0.6 and s.avg_logprob < -1.0) and s.text.strip()]
            except Exception as e:
                if self.device == 'cpu' or not is_oom(e):
                    raise
                log(f'OOM on GPU: {e!r}')
                status('oom_cpu')
                self.model, self.device = to_cpu(self.model, self.cfg), 'cpu'

    def _emit_segment(self, seg):
        emit('segment', **seg)
        self.context = (self.context + ' ' + seg['text'])[-400:]

    def _commit(self, st, audio, t0):
        for s in self._transcribe(audio, final=True):
            text = s.text.strip()
            seg = dict(start=t0 + s.start, end=t0 + min(s.end, len(audio) / SR), text=text)
            if st.label:
                seg['speaker'] = st.label
            if self.echo and st.kind == 'mic':
                self.held.append(seg)
                continue
            if self.echo and st.kind == 'loopback':
                self.played.append((seg['start'], seg['end'], words(text)))
                self.played = [p for p in self.played if p[1] > seg['end'] - 120]
            self._emit_segment(seg)
        st.draft = ''
        emit('partial', stream=st.label, text='')

    def _release_held(self, eof):
        """Emits or drops the held microphone segments whose time span the PC audio has already committed."""
        done_until = min(s.t0 for s in self.streams if s.kind == 'loopback')
        keep = []
        for seg in self.held:
            if not eof and done_until < seg['end'] + 0.5:
                keep.append(seg)
                continue
            theirs = [w for s, e, ws in self.played if e > seg['start'] - 2 and s < seg['end'] + 2 for w in ws]
            if overlap(words(seg['text']), theirs) < 0.2:
                log(f'echo check kept {seg["start"]:.1f}-{seg["end"]:.1f}s {seg["text"]!r}; pc: '
                    + str([(round(s, 1), round(e, 1)) for s, e, _ in self.played][-4:]))
                self._emit_segment(seg)
                continue
            rest = remove_echo(seg['text'], theirs)
            log(f'echo removed: {seg["text"]!r} -> {rest!r}')
            if rest:
                self._emit_segment(dict(seg, text=rest))
        self.held = keep

    def _is_echo_draft(self, st, text):
        if not (self.echo and st.kind == 'mic'):
            return False
        theirs = [w for s in self.streams if s.kind == 'loopback' for w in words(s.draft)]
        theirs += [w for s, e, ws in self.played if e > st.t0 - 2 for w in ws]
        return overlap(words(text), theirs) >= ECHO_OVERLAP

    def _step(self, st, eof, backlog):
        """Runs VAD on one stream; commits or drafts. Returns False when the stream is finished."""
        if not eof and len(st.buf) - st.checked < 0.25 * SR:
            return True
        st.checked = len(st.buf)
        speech = self.vad(st.buf, self.vad_opts) if len(st.buf) else []
        if not speech:
            if eof:
                st.drop(len(st.buf))
                return False
            if len(st.buf) > 2 * SR:  # only silence: keep the last second (speech may be starting)
                st.drop(len(st.buf) - SR)
            return True

        start = max(0, speech[0]['start'] - int(0.2 * SR))
        last_end = speech[-1]['end']
        trailing = (len(st.buf) - last_end) / SR
        too_long = (len(st.buf) - start) / SR >= self.max_len
        if eof or trailing >= self.silence or too_long:
            if eof or trailing >= self.silence:
                cut = min(len(st.buf), last_end + int(0.2 * SR))
            else:  # still talking: split at the last pause inside the buffer, if there is one
                gaps = [(speech[i]['end'] + speech[i + 1]['start']) // 2 for i in range(len(speech) - 1)]
                gaps = [g for g in gaps if (g - start) / SR >= 3.0]
                cut = gaps[-1] if gaps else len(st.buf)
            if cut - start >= int(0.3 * SR):
                self._commit(st, st.buf[start:cut], st.t0 + start / SR)
            st.drop(cut)
        elif backlog < 20 and len(st.buf) - st.drafted >= self.draft_every * SR:
            # skipped when we are behind (audio piling up in the queue)
            text = ' '.join(s.text.strip() for s in self._transcribe(st.buf[start:], final=False))
            st.draft = text
            emit('partial', stream=st.label, text='' if self._is_echo_draft(st, text) else text)
            st.drafted = len(st.buf)
        return not eof or len(st.buf) > 0

    def run(self, q):
        eof = False
        emit('ready', device=self.device)
        status('listening')
        while True:
            items = []
            try:
                items.append(q.get(timeout=0.1))
                while True:
                    items.append(q.get_nowait())
            except queue.Empty:
                pass
            if any(it is None for it in items):
                eof = True
            pending = {}
            for it in items:
                if it is not None:
                    pending.setdefault(it[0], []).append(it[1])
            for sid, chunks in pending.items():
                st = self.streams[sid]
                st.buf = np.concatenate([st.buf] + chunks)
            alive = [self._step(st, eof, q.qsize()) for st in self.streams]
            if self.held:
                self._release_held(eof and not any(alive))
            if eof and not any(alive) and not self.held:
                break


def main():
    cfg = read_config()
    setup_cuda_dlls()
    streams = cfg['streams']
    converters = [Converter(s['rate'], s['channels'], s['format']) for s in streams]
    mix = cfg.get('mode') == 'mix' and len(streams) > 1
    labels = [('', '')] if mix else [(s.get('label') or '', s.get('kind') or '') for s in streams]
    live = Live(cfg, labels)
    q = queue.Queue()
    threading.Thread(target=reader, args=(converters, Mixer(len(streams)) if mix else None, q), daemon=True).start()
    t = time.time()
    live.run(q)
    log(f'live session ended after {time.time() - t:.1f}s')


run_main(main)
