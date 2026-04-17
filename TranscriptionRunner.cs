using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace WhisperTranscriber;

public record TranscriptionSegment(double Start, double End, string Text, string? Speaker = null);

public record TranscriptionRequest(
    string AudioPath,
    string Model,
    string Language,
    string Device,
    string ComputeType,
    string ModelsDir,
    string? InitialPrompt = null,
    bool Diarize = false,
    string? HfToken = null);

public class TranscriptionRunner
{
    private readonly string _pythonExe;
    private readonly string _sitePackagesDir;
    public event Action<string>? Status;
    public event Action<TranscriptionSegment>? SegmentReceived;
    public event Action<string>? Log;
    public event Action<string>? GatedRepo;

    public TranscriptionRunner(string pythonExe)
    {
        _pythonExe = pythonExe;
        _sitePackagesDir = Path.Combine(Path.GetDirectoryName(pythonExe)!, "Lib", "site-packages");
    }

    private string BuildCudaPath()
    {
        var nvidiaDir = Path.Combine(_sitePackagesDir, "nvidia");
        if (!Directory.Exists(nvidiaDir)) return "";
        var dirs = new List<string>();
        foreach (var sub in new[] { "cublas", "cudnn", "cuda_nvrtc", "cuda_runtime" })
        {
            foreach (var leaf in new[] { "bin", "lib" })
            {
                var p = Path.Combine(nvidiaDir, sub, leaf);
                if (Directory.Exists(p)) dirs.Add(p);
            }
        }
        return string.Join(';', dirs);
    }

    private const string PythonScript = """
import sys, os, json
os.environ.setdefault('HF_HUB_DISABLE_SYMLINKS_WARNING', '1')

# Add CUDA libs from pip-installed nvidia packages to PATH (Windows: DLLs in bin/, Linux: lib/)
try:
    import nvidia
    nvidia_root = os.path.dirname(nvidia.__file__) if getattr(nvidia, '__file__', None) else nvidia.__path__[0]
    candidates = []
    for sub in ('cublas', 'cudnn', 'cuda_nvrtc', 'cuda_runtime'):
        for leaf in ('bin', 'lib'):
            p = os.path.join(nvidia_root, sub, leaf)
            if os.path.isdir(p):
                candidates.append(p)
    for p in candidates:
        os.add_dll_directory(p)
        print(json.dumps({'kind': 'log', 'msg': f'CUDA dir: {p}'}), flush=True)
    if not candidates:
        print(json.dumps({'kind': 'log', 'msg': 'no nvidia CUDA dirs found'}), flush=True)
except Exception as e:
    print(json.dumps({'kind': 'log', 'msg': f'no cuda libs: {e!r}'}), flush=True)

import traceback
try:
    cfg = json.loads(sys.argv[1])
    audio = cfg['audio']
    model_size = cfg['model']
    language = cfg['language']
    device = cfg['device']
    compute_type = cfg['compute_type']
    download_root = cfg['models_dir']

    print(json.dumps({'kind': 'log', 'msg': f'python={sys.version.split()[0]} cwd={os.getcwd()}'}), flush=True)
    print(json.dumps({'kind': 'status', 'msg': f'Caricamento modello {model_size} ({device}/{compute_type})...'}), flush=True)
    from faster_whisper import WhisperModel

    try:
        model = WhisperModel(model_size, device=device, compute_type=compute_type, download_root=download_root)
    except Exception as e:
        print(json.dumps({'kind': 'log', 'msg': f'load failed on {device}/{compute_type}: {e!r}'}), flush=True)
        print(json.dumps({'kind': 'status', 'msg': f'Fallback su CPU (motivo: {e})'}), flush=True)
        model = WhisperModel(model_size, device='cpu', compute_type='int8', download_root=download_root)

    print(json.dumps({'kind': 'status', 'msg': 'Avvio trascrizione...'}), flush=True)

    lang_arg = None if language in (None, '', 'auto') else language
    initial_prompt = cfg.get('initial_prompt') or None
    diarize = bool(cfg.get('diarize'))
    hf_token = cfg.get('hf_token') or None

    segments, info = model.transcribe(
        audio, language=lang_arg, beam_size=5, vad_filter=True,
        initial_prompt=initial_prompt)

    print(json.dumps({'kind': 'info', 'language': info.language, 'duration': info.duration}), flush=True)

    seg_list = list(segments)

    if diarize:
        print(json.dumps({'kind': 'status', 'msg': 'Diarizzazione in corso...'}), flush=True)
        try:
            from pyannote.audio import Pipeline
            try:
                pipe = Pipeline.from_pretrained('pyannote/speaker-diarization-3.1', token=hf_token)
            except TypeError:
                # older pyannote versions
                pipe = Pipeline.from_pretrained('pyannote/speaker-diarization-3.1', use_auth_token=hf_token)
            if pipe is None:
                raise RuntimeError('Pipeline e\' None: token HF non valido o condizioni del modello non accettate su huggingface.co/pyannote/speaker-diarization-3.1')
            diar = pipe(audio)
            spk_turns = [(turn.start, turn.end, label) for turn, _, label in diar.itertracks(yield_label=True)]

            def assign_speaker(start, end):
                best, best_overlap = None, 0.0
                for s, e, lbl in spk_turns:
                    overlap = max(0.0, min(end, e) - max(start, s))
                    if overlap > best_overlap:
                        best_overlap, best = overlap, lbl
                return best
            for s in seg_list:
                spk = assign_speaker(s.start, s.end) or 'SPEAKER_??'
                print(json.dumps({'kind': 'segment', 'start': s.start, 'end': s.end, 'text': s.text, 'speaker': spk}, ensure_ascii=False), flush=True)
        except Exception as de:
            import re
            msg = str(de)
            print(json.dumps({'kind': 'log', 'msg': f'diarization failed: {de!r}'}), flush=True)
            # Parse URL from GatedRepoError to guide the user
            url_match = re.search(r'https://huggingface\.co/[A-Za-z0-9\-_/\.]+', msg)
            gated_url = url_match.group(0) if url_match else None
            # Strip trailing path components like /resolve/main/... to keep just the model page
            if gated_url:
                gated_url = re.sub(r'/resolve/.*$', '', gated_url)
            if gated_url and ('403' in msg or 'gated' in msg.lower() or 'restricted' in msg.lower()):
                print(json.dumps({'kind': 'gated_repo', 'url': gated_url}), flush=True)
            else:
                print(json.dumps({'kind': 'status', 'msg': f'Diarizzazione fallita: {de}. Output senza speaker.'}), flush=True)
            for s in seg_list:
                print(json.dumps({'kind': 'segment', 'start': s.start, 'end': s.end, 'text': s.text}, ensure_ascii=False), flush=True)
    else:
        for s in seg_list:
            print(json.dumps({'kind': 'segment', 'start': s.start, 'end': s.end, 'text': s.text}, ensure_ascii=False), flush=True)

    print(json.dumps({'kind': 'done'}), flush=True)
    sys.stdout.flush()
    sys.stderr.flush()
    os._exit(0)  # bypass CUDA cleanup crash on Windows (0xC0000409)
except Exception as e:
    tb = traceback.format_exc()
    for line in tb.splitlines():
        print(json.dumps({'kind': 'log', 'msg': line}), flush=True)
    print(json.dumps({'kind': 'log', 'msg': f'FATAL: {e!r}'}), flush=True)
    sys.exit(1)
""";

    public async Task<List<TranscriptionSegment>> RunAsync(TranscriptionRequest req, CancellationToken ct)
    {
        var scriptPath = Path.Combine(Path.GetTempPath(), $"wt_run_{Guid.NewGuid():N}.py");
        await File.WriteAllTextAsync(scriptPath, PythonScript, ct);

        var configJson = JsonSerializer.Serialize(new
        {
            audio = req.AudioPath,
            model = req.Model,
            language = req.Language,
            device = req.Device,
            compute_type = req.ComputeType,
            models_dir = req.ModelsDir,
            initial_prompt = req.InitialPrompt ?? "",
            diarize = req.Diarize,
            hf_token = req.HfToken ?? ""
        });

        var psi = new ProcessStartInfo
        {
            FileName = _pythonExe,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        psi.ArgumentList.Add(scriptPath);
        psi.ArgumentList.Add(configJson);

        var cudaPath = BuildCudaPath();
        if (!string.IsNullOrEmpty(cudaPath))
        {
            var existing = Environment.GetEnvironmentVariable("PATH") ?? "";
            psi.EnvironmentVariables["PATH"] = $"{cudaPath};{existing}";
            Log?.Invoke($"PATH prepended with: {cudaPath}");
        }
        psi.EnvironmentVariables["PYTHONIOENCODING"] = "utf-8";

        var segments = new List<TranscriptionSegment>();
        var doneFlag = new[] { false };
        using var proc = new Process { StartInfo = psi };

        proc.OutputDataReceived += (_, e) =>
        {
            if (e.Data is null) return;
            HandleLine(e.Data, segments, doneFlag);
        };
        proc.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is null) return;
            Log?.Invoke(e.Data);
        };

        proc.Start();
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();

        using var reg = ct.Register(() => { try { if (!proc.HasExited) proc.Kill(true); } catch { } });

        try
        {
            await proc.WaitForExitAsync(ct);
        }
        finally
        {
            try { File.Delete(scriptPath); } catch { }
        }

        if (proc.ExitCode != 0 && !ct.IsCancellationRequested && !doneFlag[0])
            throw new InvalidOperationException($"Trascrizione fallita (exit code {proc.ExitCode})");

        return segments;
    }

    private void HandleLine(string line, List<TranscriptionSegment> segments, bool[] doneFlag)
    {
        try
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            var kind = root.GetProperty("kind").GetString();
            switch (kind)
            {
                case "status":
                    Status?.Invoke(root.GetProperty("msg").GetString() ?? "");
                    break;
                case "segment":
                    var spk = root.TryGetProperty("speaker", out var sp) ? sp.GetString() : null;
                    var seg = new TranscriptionSegment(
                        root.GetProperty("start").GetDouble(),
                        root.GetProperty("end").GetDouble(),
                        root.GetProperty("text").GetString() ?? "",
                        spk);
                    segments.Add(seg);
                    SegmentReceived?.Invoke(seg);
                    break;
                case "info":
                    Status?.Invoke($"Lingua: {root.GetProperty("language").GetString()}, durata: {root.GetProperty("duration").GetDouble():F1}s");
                    break;
                case "done":
                    doneFlag[0] = true;
                    Status?.Invoke("Trascrizione completata");
                    break;
                case "log":
                    Log?.Invoke(root.GetProperty("msg").GetString() ?? "");
                    break;
                case "gated_repo":
                    GatedRepo?.Invoke(root.GetProperty("url").GetString() ?? "");
                    break;
            }
        }
        catch (JsonException)
        {
            Log?.Invoke(line);
        }
    }
}
