using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace WhisperTranscriber;

public partial class MainForm : Form
{
    private readonly string _baseDir;
    private readonly string _settingsPath;
    private readonly string _hfTokenPath;
    private readonly SetupManager _setup;
    private readonly StartupArgs _startupArgs;
    private readonly bool _firstRun;
    private AppSettings _settings = new();
    private GpuInfo _gpu = new("cpu", "int8", "");
    private CancellationTokenSource? _cts;
    /// <summary>The transcription shown in the output box; the text and the .srt are both built from it.</summary>
    private List<TranscriptionSegment> _segments = new();
    private bool _suppressUiLangChange;
    private bool _suppressModelChange;
    private int _lastModelIndex;

    // Live transcription state: _liveStop asks for a graceful stop, _live.Abort() kills it.
    private LiveTranscriber? _live;
    private CancellationTokenSource? _liveStop;

    public MainForm() : this(new StartupArgs(null, null, null, false, null, false, null, false, null)) { }

    public MainForm(StartupArgs startupArgs)
    {
        _startupArgs = startupArgs;
        _baseDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "WhisperTranscriber");
        Directory.CreateDirectory(_baseDir);
        _settingsPath = Path.Combine(_baseDir, "settings.json");
        _hfTokenPath = Path.Combine(_baseDir, "hf_token.txt");
        _firstRun = !File.Exists(_settingsPath);

        Logger.Init(_baseDir);
        _settings = AppSettings.Load(_settingsPath);
        L.SetCulture(_settings.UiLanguage);

        _setup = new SetupManager(_baseDir);
        _setup.Progress += OnSetupProgress;

        InitializeComponent();
        ApplyTranslations();
        EnableDragDrop();
        Load += MainForm_Load;
        Shown += MainForm_Shown;
        FormClosing += MainForm_FormClosing;
    }

    private void ApplyTranslations()
    {
        Text = L.T("window_title");
        grpFile.Text = L.T("group_file");
        btnBrowse.Text = L.T("btn_browse");
        lblLive.Text = L.T("lbl_live");
        btnLive.Text = L.T(_liveStop is null ? "btn_live_start" : "btn_live_stop");
        grpTranscription.Text = L.T("group_transcription");
        grpOutput.Text = L.T("group_output");
        grpSystem.Text = L.T("group_system");
        lblModel.Text = L.T("lbl_model");
        lblLanguage.Text = L.T("lbl_language");
        lblUiLanguage.Text = L.T("lbl_ui_language");
        lblPrompt.Text = L.T("lbl_initial_prompt");
        chkDiarize.Text = L.T("chk_diarize");
        chkTimestamps.Text = L.T("chk_timestamps");
        chkSeparate.Text = L.T("chk_separate");
        btnTranscribe.Text = L.T("btn_transcribe");
        btnCancel.Text = L.T("btn_cancel");
        btnSave.Text = L.T("btn_save");
        btnOpen.Text = L.T("btn_open_folder");
        btnClear.Text = L.T("btn_clear");
        lblStatus.Text = L.T("status_ready");
        txtPrompt.PlaceholderText = L.T("prompt_placeholder");
        UpdateGpuLabel();
        if (cmbModel.Items.Count > 0) PopulateModels(SelectedModelId());
        if (cmbSource.Items.Count > 0) PopulateSources();
    }

    private void UpdateGpuLabel()
    {
        var desc = _gpu.Device == "cuda" ? _gpu.Description : L.T("gpu_none");
        lblGpu.Text = $"{L.T("lbl_gpu")} {desc}";
    }

    private void MainForm_Load(object? sender, EventArgs e)
    {
        _gpu = GpuDetector.Detect();
        UpdateGpuLabel();
        Logger.Info($"GPU rilevata: {_gpu.Description} (device={_gpu.Device}, compute={_gpu.ComputeType}, vram={_gpu.VramMb} MB)");
        Logger.Info($"Args: audio='{_startupArgs.AudioPath}' model='{_startupArgs.Model}' lang='{_startupArgs.Language}' autostart={_startupArgs.AutoStart} prompt='{_startupArgs.InitialPrompt}' diarize={_startupArgs.Diarize}");

        ApplySettingsToUI();
        ApplyStartupArgsToUI();
        PopulateSources();
    }

    private void ApplySettingsToUI()
    {
        var model = _firstRun ? ModelCatalog.Recommended(_gpu) : ModelCatalog.Normalize(_settings.Model);
        PopulateModels(model);
        if (cmbLanguage.Items.Contains(_settings.Language)) cmbLanguage.SelectedItem = _settings.Language;
        txtPrompt.Text = _settings.InitialPrompt;
        chkDiarize.Checked = _settings.Diarize;
        chkTimestamps.Checked = _settings.IncludeTimestamps;
        chkSeparate.Checked = _settings.LiveSeparate;

        _suppressUiLangChange = true;
        var targetCode = string.IsNullOrEmpty(_settings.UiLanguage) ? L.Current : _settings.UiLanguage;
        for (int i = 0; i < cmbUiLanguage.Items.Count; i++)
        {
            if (cmbUiLanguage.Items[i] is UiLanguageItem item && item.Code == targetCode)
            {
                cmbUiLanguage.SelectedIndex = i;
                break;
            }
        }
        _suppressUiLangChange = false;
    }

    private void ApplyStartupArgsToUI()
    {
        if (!string.IsNullOrEmpty(_startupArgs.Model))
            PopulateModels(ModelCatalog.Normalize(_startupArgs.Model));

        if (!string.IsNullOrEmpty(_startupArgs.Language) && cmbLanguage.Items.Contains(_startupArgs.Language))
            cmbLanguage.SelectedItem = _startupArgs.Language;

        if (_startupArgs.InitialPrompt is not null)
            txtPrompt.Text = _startupArgs.InitialPrompt;

        if (_startupArgs.Diarize)
            chkDiarize.Checked = true;

        if (_startupArgs.IncludeTimestamps is bool ts)
            chkTimestamps.Checked = ts;

        if (!string.IsNullOrEmpty(_startupArgs.AudioPath) && File.Exists(_startupArgs.AudioPath))
            txtAudioPath.Text = _startupArgs.AudioPath;
    }

    // ---------------- Models ----------------

    /// <summary>Fills the model list (built-in + user-added) and selects <paramref name="selectId"/>.</summary>
    private void PopulateModels(string selectId)
    {
        _suppressModelChange = true;
        cmbModel.BeginUpdate();
        cmbModel.Items.Clear();
        foreach (var m in ModelCatalog.Builtin) cmbModel.Items.Add(m);
        var custom = _settings.CustomModels.ToList();
        if (ModelCatalog.Builtin.All(m => m.Id != selectId) && !custom.Contains(selectId)) custom.Add(selectId);
        foreach (var id in custom) cmbModel.Items.Add(ModelCatalog.Custom(id));
        cmbModel.Items.Add(ModelCatalog.AddNew);
        var index = cmbModel.Items.Cast<ModelInfo>().ToList().FindIndex(m => m.Id == selectId);
        cmbModel.SelectedIndex = index >= 0 ? index : 0;
        cmbModel.EndUpdate();
        _lastModelIndex = cmbModel.SelectedIndex;
        _suppressModelChange = false;
        UpdateModelInfo();
    }

    private string SelectedModelId() =>
        cmbModel.SelectedItem is ModelInfo { IsAddNew: false } m ? m.Id : ModelCatalog.Default;

    private void CmbModel_Format(object? sender, ListControlConvertEventArgs e)
    {
        if (e.ListItem is ModelInfo m) e.Value = m.Display(_setup.ModelsDir);
    }

    private void CmbModel_SelectedIndexChanged(object? sender, EventArgs e)
    {
        if (_suppressModelChange) return;
        if (cmbModel.SelectedItem is ModelInfo { IsAddNew: true })
        {
            var id = PromptText(L.T("custom_title"), L.T("custom_text"));
            if (string.IsNullOrWhiteSpace(id))
            {
                _suppressModelChange = true;
                cmbModel.SelectedIndex = _lastModelIndex;
                _suppressModelChange = false;
                return;
            }
            id = id.Trim();
            if (ModelCatalog.Builtin.All(m => m.Id != id) && !_settings.CustomModels.Contains(id))
                _settings.CustomModels.Add(id);
            PopulateModels(id);
            return;
        }
        _lastModelIndex = cmbModel.SelectedIndex;
        UpdateModelInfo();
    }

    private void UpdateModelInfo()
    {
        lblModelInfo.Text = cmbModel.SelectedItem is ModelInfo m ? m.Details(_gpu, _setup.ModelsDir) : "";
    }

    private string? PromptText(string title, string text)
    {
        using var form = new Form
        {
            Text = title,
            ClientSize = new Size(560, 130),
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterParent,
            MinimizeBox = false,
            MaximizeBox = false
        };
        var lbl = new Label { Text = text, Location = new Point(12, 10), Size = new Size(536, 40) };
        var txt = new TextBox { Location = new Point(12, 55), Size = new Size(536, 23) };
        var ok = new Button { Text = "OK", Location = new Point(378, 92), Size = new Size(80, 28), DialogResult = DialogResult.OK };
        var cancel = new Button { Text = L.T("btn_cancel"), Location = new Point(468, 92), Size = new Size(80, 28), DialogResult = DialogResult.Cancel };
        form.Controls.AddRange(new Control[] { lbl, txt, ok, cancel });
        form.AcceptButton = ok;
        form.CancelButton = cancel;
        return form.ShowDialog(this) == DialogResult.OK ? txt.Text : null;
    }

    // ---------------- Live audio sources ----------------

    private void PopulateSources()
    {
        var keep = (cmbSource.SelectedItem as AudioSource)?.DeviceId ?? _settings.LiveSourceId;
        List<AudioSource> sources;
        try { sources = AudioSource.List(); }
        catch (Exception ex)
        {
            Logger.Warn($"Audio device enumeration failed: {ex.Message}");
            sources = new();
        }
        cmbSource.BeginUpdate();
        cmbSource.Items.Clear();
        foreach (var s in sources) cmbSource.Items.Add(s);
        var index = sources.FindIndex(s => s.DeviceId == keep);
        if (cmbSource.Items.Count > 0) cmbSource.SelectedIndex = Math.Max(0, index);
        cmbSource.EndUpdate();
    }

    // Devices come and go (headsets, docks): refresh the list every time it is opened.
    private void CmbSource_DropDown(object? sender, EventArgs e) => PopulateSources();

    private async void BtnLive_Click(object? sender, EventArgs e)
    {
        if (_liveStop is not null)
        {
            btnLive.Enabled = false;
            _liveStop.Cancel();
            return;
        }
        if (cmbSource.SelectedItem is not AudioSource source)
        {
            MessageBox.Show(this, L.T("err_no_source"), L.T("window_title"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        _settings.LiveSourceId = source.DeviceId;

        _liveStop = new CancellationTokenSource();
        _cts = new CancellationTokenSource();
        SetBusy(true, live: true);
        ClearOutput();
        try
        {
            Logger.Info($"Live richiesto: source='{source.Name}' model='{SelectedModelId()}' lang='{cmbLanguage.SelectedItem}'");
            await _setup.EnsureInstalledAsync(_gpu.Device == "cuda", false, _cts.Token);
            progressBar.Style = ProgressBarStyle.Marquee;

            var live = _live = new LiveTranscriber(_setup.PythonExe);
            live.Status += (code, args) => SafeUI(() => lblStatus.Text = L.Status(code, args));
            live.Log += msg => Logger.Info($"[python] {msg}");
            live.SegmentReceived += seg => SafeUI(() => AddSegment(seg));
            var drafts = new Dictionary<string, string>();
            live.Partial += (label, text) => SafeUI(() =>
            {
                drafts[label] = text;
                lblDraft.Text = string.Join("   |   ", drafts.Where(d => d.Value.Length > 0)
                    .Select(d => d.Key.Length > 0 ? $"{d.Key}: … {d.Value}" : $"… {d.Value}"));
            });
            var req = new LiveRequest(SelectedModelId(), cmbLanguage.SelectedItem?.ToString() ?? "auto",
                _gpu.Device, _gpu.ComputeType, _setup.ModelsDir,
                string.IsNullOrWhiteSpace(txtPrompt.Text) ? null : txtPrompt.Text);
            await live.RunAsync(req, source, mix: source.IsCombo && !chkSeparate.Checked, _liveStop.Token);
            // With separate voices a sentence can be committed after a later one from the other side.
            _segments = _segments.OrderBy(s => s.Start).ToList();
            RenderOutput();
            lblStatus.Text = string.Format(L.T("status_live_stopped"), _segments.Count);
            Logger.Info($"Live terminato: {_segments.Count} segmenti");
        }
        catch (OperationCanceledException)
        {
            lblStatus.Text = L.T("status_canceled");
        }
        catch (Exception ex)
        {
            Logger.Error("Live fallito", ex);
            lblStatus.Text = L.T("status_error");
            MessageBox.Show(this, $"{ex.Message}\n\nLog: {Logger.LogPath}", L.T("status_error"),
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            _live = null;
            _liveStop.Dispose();
            _liveStop = null;
            _cts?.Dispose();
            _cts = null;
            lblDraft.Text = "";
            progressBar.Style = ProgressBarStyle.Blocks;
            progressBar.Value = 0;
            SetBusy(false);
        }
    }

    // ---------------- Window events ----------------

    private void CmbUiLanguage_SelectedIndexChanged(object? sender, EventArgs e)
    {
        if (_suppressUiLangChange) return;
        if (cmbUiLanguage.SelectedItem is not UiLanguageItem item) return;
        L.SetCulture(item.Code);
        ApplyTranslations();
    }

    private async void MainForm_Shown(object? sender, EventArgs e)
    {
        if (_startupArgs.AutoStart && !string.IsNullOrEmpty(txtAudioPath.Text))
        {
            await Task.Yield();
            BtnTranscribe_Click(this, EventArgs.Empty);
        }
        else if (_startupArgs.QuitOnComplete)
        {
            // Scripted run without a readable audio file: fail instead of waiting for a user who is not there.
            ExitWithError($"audio file not found: '{_startupArgs.AudioPath}'");
        }
    }

    private void MainForm_FormClosing(object? sender, FormClosingEventArgs e)
    {
        // Do not leave Python running (and a model in GPU memory) after the window is gone.
        _cts?.Cancel();
        _live?.Abort();

        _settings.Model = SelectedModelId();
        _settings.Language = cmbLanguage.SelectedItem?.ToString() ?? _settings.Language;
        _settings.UiLanguage = (cmbUiLanguage.SelectedItem as UiLanguageItem)?.Code ?? _settings.UiLanguage;
        _settings.InitialPrompt = txtPrompt.Text;
        _settings.Diarize = chkDiarize.Checked;
        _settings.IncludeTimestamps = chkTimestamps.Checked;
        _settings.LiveSeparate = chkSeparate.Checked;
        _settings.Save(_settingsPath);
    }

    private void EnableDragDrop()
    {
        AllowDrop = true;
        DragEnter += MainForm_DragEnter;
        DragDrop += MainForm_DragDrop;
        txtOutput.AllowDrop = true;
        txtOutput.DragEnter += MainForm_DragEnter;
        txtOutput.DragDrop += MainForm_DragDrop;
    }

    private void MainForm_DragEnter(object? sender, DragEventArgs e)
    {
        if (btnBrowse.Enabled && e.Data?.GetDataPresent(DataFormats.FileDrop) == true)
        {
            var files = (string[]?)e.Data.GetData(DataFormats.FileDrop);
            if (files is { Length: > 0 } && IsAudioFile(files[0]))
            {
                e.Effect = DragDropEffects.Copy;
                return;
            }
        }
        e.Effect = DragDropEffects.None;
    }

    private void MainForm_DragDrop(object? sender, DragEventArgs e)
    {
        if (e.Data?.GetData(DataFormats.FileDrop) is not string[] files || files.Length == 0) return;
        var first = files[0];
        if (!IsAudioFile(first)) return;
        txtAudioPath.Text = first;
    }

    // PyAV (FFmpeg) decodes the audio track of video files too.
    private static readonly string[] _audioExtensions =
    {
        ".mp3", ".wav", ".aac", ".m4a", ".ogg", ".flac", ".wma", ".webm", ".mp4", ".opus", ".mpga",
        ".mkv", ".mov", ".avi", ".amr", ".3gp"
    };

    private static bool IsAudioFile(string path) =>
        _audioExtensions.Contains(Path.GetExtension(path).ToLowerInvariant());

    private void BtnBrowse_Click(object? sender, EventArgs e)
    {
        var patterns = string.Join(";", _audioExtensions.Select(x => "*" + x));
        using var dlg = new OpenFileDialog
        {
            Filter = $"{L.T("filter_audio")}|{patterns}|{L.T("filter_all")}|*.*",
            Title = L.T("dlg_title_open_audio")
        };
        if (dlg.ShowDialog(this) == DialogResult.OK)
            txtAudioPath.Text = dlg.FileName;
    }

    // ---------------- File transcription ----------------

    private async void BtnTranscribe_Click(object? sender, EventArgs e)
    {
        if (string.IsNullOrWhiteSpace(txtAudioPath.Text) || !File.Exists(txtAudioPath.Text))
        {
            if (_startupArgs.QuitOnComplete) { ExitWithError("invalid audio file"); return; }
            MessageBox.Show(this, L.T("err_invalid_file"), L.T("window_title"),
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        var diarize = chkDiarize.Checked;
        string? hfToken = null;
        if (diarize)
        {
            hfToken = GetOrPromptHfToken();
            if (string.IsNullOrEmpty(hfToken))
            {
                lblStatus.Text = L.T("status_canceled");
                return;
            }
        }

        SetBusy(true);
        ClearOutput();
        _cts = new CancellationTokenSource();

        try
        {
            Logger.Info($"Trascrizione richiesta: file='{txtAudioPath.Text}' model='{SelectedModelId()}' lang='{cmbLanguage.SelectedItem}' diarize={diarize} prompt='{txtPrompt.Text}'");
            await _setup.EnsureInstalledAsync(_gpu.Device == "cuda", diarize, _cts.Token);

            lblStatus.Text = L.T("status_starting");
            progressBar.Style = ProgressBarStyle.Marquee;
            progressBar.MarqueeAnimationSpeed = 30;

            var runner = new TranscriptionRunner(_setup.PythonExe);
            runner.Status += (code, args) =>
            {
                Logger.Info($"[runner] {code} {args}");
                SafeUI(() => lblStatus.Text = L.Status(code, args));
            };
            runner.SegmentReceived += seg => SafeUI(() => AddSegment(seg));
            runner.Progress += pct => SafeUI(() =>
            {
                progressBar.Style = ProgressBarStyle.Blocks;
                progressBar.Value = (int)Math.Clamp(pct, 0, 100);
            });
            runner.Info += (lang, duration) => SafeUI(() =>
                lblStatus.Text = string.Format(L.T("st_info"), lang, FormatDuration(duration)));
            runner.Log += msg => Logger.Info($"[python] {msg}");
            runner.GatedRepo += url => SafeUI(() => ShowGatedRepoDialog(url));

            var req = new TranscriptionRequest(
                AudioPath: txtAudioPath.Text,
                Model: SelectedModelId(),
                Language: cmbLanguage.SelectedItem?.ToString() ?? "auto",
                Device: _gpu.Device,
                ComputeType: _gpu.ComputeType,
                ModelsDir: _setup.ModelsDir,
                InitialPrompt: string.IsNullOrWhiteSpace(txtPrompt.Text) ? null : txtPrompt.Text,
                Diarize: diarize,
                HfToken: hfToken);

            var segments = await runner.RunAsync(req, _cts.Token);
            _segments = segments; // now with speakers, if diarization ran
            RenderOutput();
            Logger.Info($"Trascrizione completata: {segments.Count} segmenti");
            lblStatus.Text = string.Format(L.T("status_completed"), segments.Count);

            if (!string.IsNullOrEmpty(_startupArgs.OutputPath))
            {
                var outPath = _startupArgs.OutputPath;
                await File.WriteAllTextAsync(outPath, BuildContent(outPath), Encoding.UTF8);
                Logger.Info($"Risultato salvato: {outPath}");
                lblStatus.Text = string.Format(L.T("status_saved"), outPath);
            }

            if (_startupArgs.QuitOnComplete)
            {
                Logger.Info("Uscita automatica (--quit)");
                BeginInvoke(() => Close());
            }
        }
        catch (OperationCanceledException)
        {
            Logger.Warn("Trascrizione annullata dall'utente");
            lblStatus.Text = L.T("status_canceled");
        }
        catch (Exception ex)
        {
            Logger.Error("Trascrizione fallita", ex);
            lblStatus.Text = L.T("status_error");
            if (_startupArgs.QuitOnComplete)
                ExitWithError(ex.Message); // scripted run: no dialog that would wait for a click forever
            else
                MessageBox.Show(this, $"{ex.Message}\n\nLog: {Logger.LogPath}", L.T("status_error"),
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            progressBar.Style = ProgressBarStyle.Blocks;
            progressBar.Value = 0;
            SetBusy(false);
            _cts?.Dispose();
            _cts = null;
        }
    }

    private void ExitWithError(string message)
    {
        Logger.Error($"Uscita con errore (--quit): {message}");
        Environment.ExitCode = 1;
        BeginInvoke(() => Close());
    }

    private void ShowGatedRepoDialog(string url)
    {
        Logger.Warn($"Gated repo: {url}");
        lblStatus.Text = $"Gated: {url}";

        using var form = new Form
        {
            Text = L.T("gated_repo_title"),
            Size = new Size(620, 260),
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterParent,
            MinimizeBox = false,
            MaximizeBox = false
        };

        var text = string.Format(L.T("gated_repo_text"), url);
        var lbl = new LinkLabel
        {
            Text = text,
            Location = new Point(12, 12),
            Size = new Size(590, 160),
            LinkBehavior = LinkBehavior.HoverUnderline
        };
        var idx = text.IndexOf(url, StringComparison.Ordinal);
        if (idx >= 0) lbl.Links.Add(idx, url.Length, url);
        lbl.LinkClicked += (_, e) =>
        {
            if (e.Link?.LinkData is string u)
            {
                try { Process.Start(new ProcessStartInfo { FileName = u, UseShellExecute = true }); }
                catch (Exception ex) { Logger.Warn($"Open URL failed: {ex.Message}"); }
            }
        };

        var ok = new Button { Text = "OK", Location = new Point(515, 185), Size = new Size(85, 28), DialogResult = DialogResult.OK };
        form.Controls.AddRange(new Control[] { lbl, ok });
        form.AcceptButton = ok;
        form.ShowDialog(this);
    }

    // The token is stored encrypted for the current Windows user (DPAPI); older plain-text files are migrated.
    private string? GetOrPromptHfToken()
    {
        if (File.Exists(_hfTokenPath))
        {
            var existing = ReadToken();
            if (!string.IsNullOrEmpty(existing)) return existing;
        }
        var token = TokenDialog.Prompt(this);
        if (!string.IsNullOrEmpty(token)) SaveToken(token);
        return token;
    }

    private string? ReadToken()
    {
        try
        {
            var raw = File.ReadAllText(_hfTokenPath).Trim();
            if (raw.StartsWith("dpapi:"))
            {
                var bytes = ProtectedData.Unprotect(Convert.FromBase64String(raw[6..]), null, DataProtectionScope.CurrentUser);
                return Encoding.UTF8.GetString(bytes);
            }
            if (raw.Length > 0) SaveToken(raw);
            return raw;
        }
        catch (Exception ex)
        {
            Logger.Warn($"HF token read failed: {ex.Message}");
            return null;
        }
    }

    private void SaveToken(string token)
    {
        try
        {
            var enc = ProtectedData.Protect(Encoding.UTF8.GetBytes(token), null, DataProtectionScope.CurrentUser);
            File.WriteAllText(_hfTokenPath, "dpapi:" + Convert.ToBase64String(enc));
        }
        catch (Exception ex) { Logger.Warn($"HF token save failed: {ex.Message}"); }
    }

    // ---------------- Output ----------------

    private void ClearOutput()
    {
        _segments = new();
        txtOutput.Clear();
        lblDraft.Text = "";
        btnSave.Enabled = false;
    }

    private void AddSegment(TranscriptionSegment seg)
    {
        _segments.Add(seg);
        txtOutput.AppendText(FormatLine(seg));
    }

    /// <summary>Rebuilds the output box from the segments (after diarization, or when timestamps are toggled).</summary>
    private void RenderOutput()
    {
        txtOutput.Text = BuildText();
        txtOutput.SelectionStart = txtOutput.TextLength;
        txtOutput.ScrollToCaret();
    }

    private string FormatLine(TranscriptionSegment seg)
    {
        var speaker = string.IsNullOrEmpty(seg.Speaker) ? "" : $"{seg.Speaker}: ";
        var prefix = chkTimestamps.Checked ? $"[{FormatTime(seg.Start)} → {FormatTime(seg.End)}] " : "";
        return $"{prefix}{speaker}{seg.Text.Trim()}{Environment.NewLine}";
    }

    private string BuildText() => string.Concat(_segments.Select(FormatLine));

    private string BuildContent(string path) =>
        Path.GetExtension(path).Equals(".srt", StringComparison.OrdinalIgnoreCase) ? BuildSrt(_segments) : BuildText();

    private static string FormatTime(double seconds)
    {
        var t = TimeSpan.FromSeconds(seconds);
        return $"{(int)t.TotalMinutes:D2}:{t.Seconds:D2}.{t.Milliseconds:D3}";
    }

    private static string FormatDuration(double seconds)
    {
        var t = TimeSpan.FromSeconds(seconds);
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:D2}:{t.Seconds:D2}" : $"{t.Minutes}:{t.Seconds:D2}";
    }

    private static string BuildSrt(IList<TranscriptionSegment> segments)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < segments.Count; i++)
        {
            var s = segments[i];
            var prefix = string.IsNullOrEmpty(s.Speaker) ? "" : $"{s.Speaker}: ";
            sb.Append(i + 1).Append('\n');
            sb.Append(FormatSrtTime(s.Start)).Append(" --> ").Append(FormatSrtTime(s.End)).Append('\n');
            sb.Append(prefix).Append(s.Text.Trim()).Append("\n\n");
        }
        return sb.ToString();
    }

    private static string FormatSrtTime(double seconds)
    {
        var t = TimeSpan.FromSeconds(seconds);
        return $"{(int)t.TotalHours:D2}:{t.Minutes:D2}:{t.Seconds:D2},{t.Milliseconds:D3}";
    }

    private void BtnCancel_Click(object? sender, EventArgs e)
    {
        _cts?.Cancel();
        _live?.Abort();
    }

    private void BtnSave_Click(object? sender, EventArgs e)
    {
        var baseName = string.IsNullOrEmpty(txtAudioPath.Text)
            ? $"live-{DateTime.Now:yyyyMMdd-HHmm}"
            : Path.GetFileNameWithoutExtension(txtAudioPath.Text);
        using var dlg = new SaveFileDialog
        {
            Filter = $"{L.T("filter_txt")} (*.txt)|*.txt|{L.T("filter_srt")} (*.srt)|*.srt",
            Title = L.T("dlg_save_title"),
            FileName = baseName + ".txt"
        };
        if (!string.IsNullOrEmpty(_settings.LastOutputDir) && Directory.Exists(_settings.LastOutputDir))
            dlg.InitialDirectory = _settings.LastOutputDir;
        if (dlg.ShowDialog(this) != DialogResult.OK) return;

        try
        {
            File.WriteAllText(dlg.FileName, BuildContent(dlg.FileName), Encoding.UTF8);
            _settings.LastOutputDir = Path.GetDirectoryName(dlg.FileName) ?? "";
            lblStatus.Text = string.Format(L.T("status_saved"), dlg.FileName);
        }
        catch (Exception ex)
        {
            Logger.Error("Salvataggio fallito", ex);
            MessageBox.Show(this, ex.Message, L.T("status_error"), MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void BtnOpen_Click(object? sender, EventArgs e)
    {
        Process.Start(new ProcessStartInfo { FileName = _baseDir, UseShellExecute = true });
    }

    private void BtnClear_Click(object? sender, EventArgs e)
    {
        txtAudioPath.Clear();
        ClearOutput();
        progressBar.Value = 0;
        progressBar.Style = ProgressBarStyle.Blocks;
        lblStatus.Text = L.T("status_ready");
    }

    private void SetBusy(bool busy, bool live = false)
    {
        btnTranscribe.Enabled = !busy;
        btnBrowse.Enabled = !busy;
        cmbSource.Enabled = !busy;
        chkSeparate.Enabled = !busy && cmbSource.SelectedItem is AudioSource { IsCombo: true };
        btnLive.Enabled = !busy || live;
        btnLive.Text = L.T(busy && live ? "btn_live_stop" : "btn_live_start");
        cmbModel.Enabled = !busy;
        cmbLanguage.Enabled = !busy;
        cmbUiLanguage.Enabled = !busy;
        chkDiarize.Enabled = !busy;
        txtPrompt.Enabled = !busy;
        btnClear.Enabled = !busy;
        btnCancel.Enabled = busy;
        btnSave.Enabled = !busy && _segments.Count > 0;
        if (!busy) PopulateModels(SelectedModelId()); // refresh the "downloaded" marks
    }

    private void OnSetupProgress(string message, int percent)
    {
        SafeUI(() =>
        {
            lblStatus.Text = message;
            if (percent >= 0)
            {
                progressBar.Style = ProgressBarStyle.Blocks;
                progressBar.Value = Math.Clamp(percent, 0, 100);
            }
            else
            {
                progressBar.Style = ProgressBarStyle.Marquee;
                progressBar.MarqueeAnimationSpeed = 30;
            }
        });
    }

    private void SafeUI(Action action)
    {
        if (IsDisposed || Disposing) return;
        if (InvokeRequired)
        {
            try { BeginInvoke(action); } catch (InvalidOperationException) { } // window closing
        }
        else action();
    }
}
