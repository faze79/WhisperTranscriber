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

/// <summary>Events shared by file and live transcription. All are raised on a background thread.</summary>
public abstract class RunnerBase
{
    /// <summary>Localizable status: code + arguments (see L.Status).</summary>
    public event Action<string, JsonElement>? Status;
    public event Action<TranscriptionSegment>? SegmentReceived;
    public event Action<string>? Log;

    protected string? FatalMessage;
    protected bool Done;

    protected void RaiseSegment(TranscriptionSegment s) => SegmentReceived?.Invoke(s);
    protected void RaiseLog(string msg) => Log?.Invoke(msg);
    protected void RaiseStatus(string code, JsonElement args = default) => Status?.Invoke(code, args);

    protected static TranscriptionSegment ReadSegment(JsonElement m) => new(
        m.GetProperty("start").GetDouble(),
        m.GetProperty("end").GetDouble(),
        (m.GetProperty("text").GetString() ?? "").Trim());

    /// <summary>Handles the messages common to every script; returns false for script-specific ones.</summary>
    protected bool HandleCommon(string kind, JsonElement m)
    {
        switch (kind)
        {
            case "status":
                RaiseStatus(m.GetProperty("code").GetString() ?? "", m.TryGetProperty("args", out var a) ? a : default);
                return true;
            case "fatal":
                FatalMessage = m.GetProperty("msg").GetString();
                return true;
            case "done":
                Done = true;
                return true;
            default:
                return false;
        }
    }

    protected Exception Failure(int exitCode) =>
        new InvalidOperationException(FatalMessage is { Length: > 0 }
            ? FatalMessage
            : string.Format(L.T("err_python_exit"), exitCode));
}

public class TranscriptionRunner : RunnerBase
{
    private readonly string _pythonExe;

    /// <summary>Index of the segment, speaker label (sent after diarization).</summary>
    public event Action<int, string>? SpeakerAssigned;
    public event Action<double>? Progress;
    public event Action<string, double>? Info;
    public event Action<string>? GatedRepo;

    public TranscriptionRunner(string pythonExe) => _pythonExe = pythonExe;

    public async Task<List<TranscriptionSegment>> RunAsync(TranscriptionRequest req, CancellationToken ct)
    {
        var config = new
        {
            audio = req.AudioPath,
            model = req.Model,
            language = req.Language,
            device = req.Device,
            compute_type = req.ComputeType,
            models_dir = req.ModelsDir,
            initial_prompt = req.InitialPrompt ?? "",
            diarize = req.Diarize
        };
        var env = new Dictionary<string, string>();
        if (!string.IsNullOrEmpty(req.HfToken)) env["WT_HF_TOKEN"] = req.HfToken;

        var segments = new List<TranscriptionSegment>();
        using var py = new PythonProcess(_pythonExe, "transcribe.py", env);
        py.Log += RaiseLog;
        py.Message += (kind, m) =>
        {
            if (HandleCommon(kind, m)) return;
            switch (kind)
            {
                case "segment":
                    var seg = ReadSegment(m);
                    lock (segments) segments.Add(seg);
                    RaiseSegment(seg);
                    break;
                case "speaker":
                    var i = m.GetProperty("i").GetInt32();
                    var spk = m.GetProperty("speaker").GetString() ?? "";
                    lock (segments) if (i < segments.Count) segments[i] = segments[i] with { Speaker = spk };
                    SpeakerAssigned?.Invoke(i, spk);
                    break;
                case "progress":
                    Progress?.Invoke(m.GetProperty("pct").GetDouble());
                    break;
                case "info":
                    Info?.Invoke(m.GetProperty("language").GetString() ?? "", m.GetProperty("duration").GetDouble());
                    break;
                case "gated_repo":
                    GatedRepo?.Invoke(m.GetProperty("url").GetString() ?? "");
                    break;
            }
        };
        py.Start(config);
        py.CloseStdin();

        using var reg = ct.Register(py.Kill);
        await py.WaitForExitAsync(ct);
        ct.ThrowIfCancellationRequested();
        if (!Done) throw Failure(py.ExitCode);
        lock (segments) return segments.ToList();
    }
}
