using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.Json;

namespace WhisperTranscriber;

/// <summary>
/// Runs one of the embedded Scripts/*.py with the app's Python.
/// The config goes as the first line of stdin (secrets never appear on the command line);
/// the script answers with one JSON object per line on stdout.
/// </summary>
public sealed class PythonProcess : IDisposable
{
    private readonly Process _proc;
    private readonly string _scriptDir;
    private readonly TaskCompletionSource _stdoutClosed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>kind, whole message. Raised on a thread-pool thread, in order.</summary>
    public event Action<string, JsonElement>? Message;
    public event Action<string>? Log;

    public Stream Stdin => _proc.StandardInput.BaseStream;
    public int ExitCode => _proc.ExitCode;
    public bool HasExited => _proc.HasExited;

    /// <summary>Prepares the process; subscribe to the events, then call Start.</summary>
    public PythonProcess(string pythonExe, string script, IReadOnlyDictionary<string, string>? env = null)
    {
        _scriptDir = Path.Combine(Path.GetTempPath(), "WhisperTranscriber", Guid.NewGuid().ToString("N"));
        var psi = new ProcessStartInfo
        {
            FileName = pythonExe,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        psi.ArgumentList.Add("-u");
        psi.ArgumentList.Add(Path.Combine(_scriptDir, script));
        var cudaPath = BuildCudaPath(pythonExe);
        if (cudaPath.Length > 0)
            psi.EnvironmentVariables["PATH"] = $"{cudaPath};{Environment.GetEnvironmentVariable("PATH")}";
        psi.EnvironmentVariables["PYTHONIOENCODING"] = "utf-8";
        if (env is not null)
            foreach (var (k, v) in env) psi.EnvironmentVariables[k] = v;

        _proc = new Process { StartInfo = psi };
        _proc.OutputDataReceived += (_, e) =>
        {
            if (e.Data is null) { _stdoutClosed.TrySetResult(); return; }
            HandleLine(e.Data);
        };
        _proc.ErrorDataReceived += (_, e) => { if (e.Data is not null) Log?.Invoke(e.Data); };
    }

    public void Start(object config)
    {
        WriteScripts(_scriptDir);
        _proc.Start();
        _proc.BeginOutputReadLine();
        _proc.BeginErrorReadLine();
        var line = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(config) + "\n");
        _proc.StandardInput.BaseStream.Write(line);
        _proc.StandardInput.BaseStream.Flush();
    }

    public void CloseStdin()
    {
        try { _proc.StandardInput.Close(); } catch { }
    }

    /// <summary>Waits for the process to exit and for its last stdout line to be handled.</summary>
    public async Task WaitForExitAsync(CancellationToken ct = default)
    {
        await _proc.WaitForExitAsync(ct);
        await _stdoutClosed.Task.WaitAsync(TimeSpan.FromSeconds(5), ct).ContinueWith(_ => { });
    }

    public void Kill()
    {
        try { if (!_proc.HasExited) _proc.Kill(true); } catch { }
    }

    public void Dispose()
    {
        Kill();
        _proc.Dispose();
        try { Directory.Delete(_scriptDir, true); } catch { }
    }

    private void HandleLine(string line)
    {
        string? kind;
        JsonElement root;
        try
        {
            using var doc = JsonDocument.Parse(line);
            root = doc.RootElement.Clone();
            kind = root.TryGetProperty("kind", out var k) ? k.GetString() : null;
        }
        catch (JsonException)
        {
            Log?.Invoke(line);
            return;
        }
        if (kind == "log")
            Log?.Invoke(root.GetProperty("msg").GetString() ?? "");
        else if (kind is not null)
            Message?.Invoke(kind, root);
    }

    private static void WriteScripts(string dir)
    {
        Directory.CreateDirectory(dir);
        var asm = Assembly.GetExecutingAssembly();
        foreach (var name in asm.GetManifestResourceNames().Where(n => n.StartsWith("Scripts.")))
        {
            using var src = asm.GetManifestResourceStream(name)!;
            using var dst = File.Create(Path.Combine(dir, name["Scripts.".Length..]));
            src.CopyTo(dst);
        }
    }

    private static string BuildCudaPath(string pythonExe)
    {
        var nvidiaDir = Path.Combine(Path.GetDirectoryName(pythonExe)!, "Lib", "site-packages", "nvidia");
        if (!Directory.Exists(nvidiaDir)) return "";
        var dirs = new List<string>();
        foreach (var sub in new[] { "cublas", "cudnn", "cuda_nvrtc", "cuda_runtime" })
            foreach (var leaf in new[] { "bin", "lib" })
            {
                var p = Path.Combine(nvidiaDir, sub, leaf);
                if (Directory.Exists(p)) dirs.Add(p);
            }
        return string.Join(';', dirs);
    }

    /// <summary>Reads a string/number property from a status "args" object.</summary>
    public static string Arg(JsonElement args, string name) =>
        args.ValueKind == JsonValueKind.Object && args.TryGetProperty(name, out var v)
            ? (v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : v.ToString())
            : "";
}
