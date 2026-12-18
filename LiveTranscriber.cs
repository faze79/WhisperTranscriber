using System.Buffers.Binary;
using System.Diagnostics;
using System.Threading.Channels;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace WhisperTranscriber;

/// <summary>
/// A microphone, the audio played by an output device (WASAPI loopback),
/// or a combination of the two (<see cref="Parts"/>: microphone first, then PC audio).
/// </summary>
public record AudioSource(string DeviceId, string Name, bool Loopback, AudioSource[]? Parts = null)
{
    public bool IsCombo => Parts is { Length: > 1 };

    public override string ToString() => Name;

    public static List<AudioSource> List()
    {
        using var en = new MMDeviceEnumerator();
        List<AudioSource> Devices(DataFlow flow, bool loopback)
        {
            string? defaultId = null;
            try { defaultId = en.GetDefaultAudioEndpoint(flow, Role.Multimedia).ID; } catch { }
            var result = new List<AudioSource>();
            foreach (var d in en.EnumerateAudioEndPoints(flow, DeviceState.Active).OrderByDescending(d => d.ID == defaultId))
            {
                var name = loopback ? $"🔊 {L.T("src_loopback")}: {d.FriendlyName}" : $"🎤 {d.FriendlyName}";
                result.Add(new AudioSource(d.ID, name, loopback));
                d.Dispose();
            }
            return result;
        }
        var mics = Devices(DataFlow.Capture, false);
        var outputs = Devices(DataFlow.Render, true);
        var list = new List<AudioSource>(mics);
        list.AddRange(outputs);
        // Microphone + what you hear (e.g. in the headset): both sides of a call.
        foreach (var mic in mics)
            foreach (var output in outputs)
                list.Add(new AudioSource($"{mic.DeviceId}|{output.DeviceId}",
                    $"🎤+🔊 {mic.Name[2..].Trim()} + {output.Name[2..].Trim()}", false, new[] { mic, output }));
        return list;
    }
}

public record LiveRequest(string Model, string Language, string Device, string ComputeType, string ModelsDir,
    string? InitialPrompt);

/// <summary>
/// Captures one or more audio sources with WASAPI and streams their raw PCM to Scripts/live.py
/// (frames: 1 byte source index + 4 bytes length + data), which answers with drafts and final segments.
/// With several sources, <c>mix</c> sums them into one transcript; otherwise each one is transcribed
/// on its own and its segments carry its label as speaker ("Me" / "Others").
/// </summary>
public sealed class LiveTranscriber : RunnerBase
{
    private readonly string _pythonExe;
    private PythonProcess? _py;
    private volatile bool _aborted;

    /// <summary>Label of the source (empty if unlabeled), draft of the sentence being spoken (empty once committed).</summary>
    public event Action<string, string>? Partial;

    public LiveTranscriber(string pythonExe) => _pythonExe = pythonExe;

    /// <summary>
    /// Runs until <paramref name="stop"/> is cancelled, then lets Python finish the last sentences.
    /// Call <see cref="Abort"/> to kill it without waiting.
    /// </summary>
    public async Task RunAsync(LiveRequest req, AudioSource source, bool mix, CancellationToken stop)
    {
        var parts = source.Parts ?? new[] { source };
        var labeled = parts.Length > 1 && !mix;

        using var en = new MMDeviceEnumerator();
        var inputs = new List<Input>();
        try
        {
            foreach (var part in parts)
            {
                var label = !labeled ? "" : L.T(part.Loopback ? "lbl_others" : "lbl_me");
                inputs.Add(new Input(en, part, label));
                var wf = inputs[^1].Format;
                RaiseLog($"live source '{part.Name}': {wf.SampleRate} Hz, {wf.Channels} ch, {wf.BitsPerSample} bit, {SampleFormat(wf)}");
            }
            await RunInputsAsync(req, inputs, mix, stop);
        }
        finally
        {
            foreach (var input in inputs) input.Dispose();
        }
    }

    private async Task RunInputsAsync(LiveRequest req, List<Input> inputs, bool mix, CancellationToken stop)
    {
        var config = new
        {
            model = req.Model,
            language = req.Language,
            device = req.Device,
            compute_type = req.ComputeType,
            models_dir = req.ModelsDir,
            initial_prompt = req.InitialPrompt ?? "",
            mode = mix ? "mix" : "separate",
            streams = inputs.Select(i => new
            {
                label = i.Label,
                kind = i.Kind,
                rate = i.Format.SampleRate,
                channels = i.Format.Channels,
                format = SampleFormat(i.Format)
            }).ToArray()
        };

        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var py = _py = new PythonProcess(_pythonExe, "live.py");
        py.Log += RaiseLog;
        py.Message += (kind, m) =>
        {
            if (HandleCommon(kind, m))
            {
                if (kind == "fatal") ready.TrySetException(Failure(1));
                return;
            }
            switch (kind)
            {
                case "ready":
                    ready.TrySetResult();
                    break;
                case "partial":
                    var stream = m.TryGetProperty("stream", out var s) ? s.GetString() ?? "" : "";
                    Partial?.Invoke(stream, m.GetProperty("text").GetString() ?? "");
                    break;
                case "segment":
                    var seg = ReadSegment(m);
                    if (m.TryGetProperty("speaker", out var spk) && spk.GetString() is { Length: > 0 } label)
                        seg = seg with { Speaker = label };
                    RaiseSegment(seg);
                    break;
            }
        };
        py.Start(config);

        // Model loading can take a while (and a download the first time): wait for 'ready' or for the user to stop.
        var exited = py.WaitForExitAsync();
        var first = await Task.WhenAny(ready.Task, exited, Task.Delay(Timeout.Infinite, stop));
        if (first != ready.Task)
        {
            if (first == exited && !_aborted) throw Failure(py.ExitCode);
            py.Kill();
            return;
        }
        await ready.Task; // propagates a 'fatal' that raced with 'ready'

        var queue = Channel.CreateUnbounded<byte[]>(new UnboundedChannelOptions { SingleReader = true });
        for (var i = 0; i < inputs.Count; i++) inputs[i].Connect((byte)i, queue.Writer);

        var writer = Task.Run(async () =>
        {
            try
            {
                // Write everything queued, then one flush: frames arrive every ~10 ms per source.
                while (await queue.Reader.WaitToReadAsync())
                {
                    while (queue.Reader.TryRead(out var frame))
                        await py.Stdin.WriteAsync(frame);
                    await py.Stdin.FlushAsync();
                }
            }
            catch (IOException) { } // Python has exited
            catch (ObjectDisposedException) { }
        });

        foreach (var input in inputs) input.Start();
        await Task.WhenAny(exited, Task.Delay(Timeout.Infinite, stop)).ContinueWith(_ => { });

        foreach (var input in inputs) input.Stop();
        queue.Writer.TryComplete();
        await writer;
        py.CloseStdin();

        if (!py.HasExited)
        {
            RaiseStatus("live_stopping");
            // Let Python transcribe what is left in its buffers.
            if (await Task.WhenAny(exited, Task.Delay(TimeSpan.FromSeconds(60))) != exited)
            {
                py.Kill();
                await exited;
            }
        }
        _py = null;
        if (!Done && !_aborted) throw Failure(py.ExitCode);
    }

    public void Abort()
    {
        _aborted = true;
        _py?.Kill();
    }

    private static string SampleFormat(WaveFormat wf)
    {
        var isFloat = wf.Encoding == WaveFormatEncoding.IeeeFloat ||
                      (wf is WaveFormatExtensible ext && ext.SubFormat == AudioMediaSubtypes.MEDIASUBTYPE_IEEE_FLOAT);
        return (wf.BitsPerSample, isFloat) switch
        {
            (32, true) => "flt",
            (16, false) => "s16",
            (32, false) => "s32",
            _ => throw new NotSupportedException($"Audio format not supported: {wf}")
        };
    }

    /// <summary>One WASAPI capture, framing its data for the Python stream.</summary>
    private sealed class Input : IDisposable
    {
        private readonly MMDevice _device;
#pragma warning disable CS0618 // see the constructor
        private readonly WasapiCapture _capture;
#pragma warning restore CS0618
        private readonly bool _loopback;
        private readonly object _gate = new();
        private System.Threading.Timer? _filler;
        private Stopwatch? _clock;
        private long _received;
        private byte _index;
        private ChannelWriter<byte[]>? _out;

        public string Label { get; }
        public string Kind => _loopback ? "loopback" : "mic";
        public WaveFormat Format => _capture.WaveFormat;

        public Input(MMDeviceEnumerator en, AudioSource source, string label)
        {
            Label = label;
            _loopback = source.Loopback;
            _device = en.GetDevice(source.DeviceId);
            // Classic NAudio capture API: obsolete in NAudio 3 (WasapiRecorderBuilder) but stable and enough here.
#pragma warning disable CS0618
            _capture = source.Loopback ? new WasapiLoopbackCapture(_device) : new WasapiCapture(_device, true, 50);
#pragma warning restore CS0618
        }

        public void Connect(byte index, ChannelWriter<byte[]> output)
        {
            _index = index;
            _out = output;
            _capture.DataAvailable += (_, e) =>
            {
                if (e.BytesRecorded == 0) return;
                lock (_gate) _received += e.BytesRecorded;
                Send(e.Buffer.AsSpan(0, e.BytesRecorded));
            };
        }

        private void Send(ReadOnlySpan<byte> data)
        {
            var frame = new byte[5 + data.Length];
            frame[0] = _index;
            BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(1), (uint)data.Length);
            data.CopyTo(frame.AsSpan(5));
            _out!.TryWrite(frame);
        }

        public void Start()
        {
            _clock = Stopwatch.StartNew();
            _capture.StartRecording();
            // WASAPI loopback delivers nothing while nothing is playing: fill those gaps with silence,
            // so that the timeline stays right and the last sentence gets committed when the audio stops.
            if (_loopback)
                _filler = new System.Threading.Timer(_ => FillSilence(), null, 100, 100);
        }

        private void FillSilence()
        {
            var wf = Format;
            long missing;
            lock (_gate)
            {
                var expected = (long)(_clock!.Elapsed.TotalSeconds * wf.AverageBytesPerSecond);
                missing = expected - _received - wf.AverageBytesPerSecond / 10;
                if (missing < wf.AverageBytesPerSecond * 3 / 10) return;
                missing -= missing % wf.BlockAlign;
                _received += missing;
            }
            Send(new byte[missing]);
        }

        public void Stop()
        {
            _filler?.Change(Timeout.Infinite, Timeout.Infinite);
            try { _capture.StopRecording(); } catch { }
        }

        public void Dispose()
        {
            _filler?.Dispose();
            _capture.Dispose();
            _device.Dispose();
        }
    }
}
