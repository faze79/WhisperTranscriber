using System.Diagnostics;
using System.Text;

namespace WhisperTranscriber;

public partial class MainForm : Form
{
    private readonly string _baseDir;
    private readonly string _settingsPath;
    private readonly string _hfTokenPath;
    private readonly SetupManager _setup;
    private readonly StartupArgs _startupArgs;
    private AppSettings _settings = new();
    private GpuInfo _gpu = new("cpu", "int8", "non rilevata");
    private CancellationTokenSource? _cts;
    private readonly StringBuilder _fullText = new();
    private List<TranscriptionSegment> _lastSegments = new();
    private bool _suppressUiLangChange;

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
        grpTranscription.Text = L.T("group_transcription");
        grpOutput.Text = L.T("group_output");
        grpSystem.Text = L.T("group_system");
        lblModel.Text = L.T("lbl_model");
        lblLanguage.Text = L.T("lbl_language");
        lblUiLanguage.Text = L.T("lbl_ui_language");
        lblPrompt.Text = L.T("lbl_initial_prompt");
        chkDiarize.Text = L.T("chk_diarize");
        chkTimestamps.Text = L.T("chk_timestamps");
        btnTranscribe.Text = L.T("btn_transcribe");
        btnCancel.Text = L.T("btn_cancel");
        btnSave.Text = L.T("btn_save");
        btnOpen.Text = L.T("btn_open_folder");
        btnClear.Text = L.T("btn_clear");
        lblStatus.Text = L.T("status_ready");
        lblGpu.Text = $"{L.T("lbl_gpu")} {_gpu.Description}";
        txtPrompt.PlaceholderText = L.T("prompt_placeholder");
    }

    private void MainForm_Load(object? sender, EventArgs e)
    {
        _gpu = GpuDetector.Detect();
        lblGpu.Text = $"{L.T("lbl_gpu")} {_gpu.Description}";
        Logger.Info($"GPU rilevata: {_gpu.Description} (device={_gpu.Device}, compute={_gpu.ComputeType})");
        Logger.Info($"Args: audio='{_startupArgs.AudioPath}' model='{_startupArgs.Model}' lang='{_startupArgs.Language}' autostart={_startupArgs.AutoStart} prompt='{_startupArgs.InitialPrompt}' diarize={_startupArgs.Diarize}");

        ApplySettingsToUI();
        ApplyStartupArgsToUI();
    }

    private void ApplySettingsToUI()
    {
        if (cmbModel.Items.Contains(_settings.Model)) cmbModel.SelectedItem = _settings.Model;
        if (cmbLanguage.Items.Contains(_settings.Language)) cmbLanguage.SelectedItem = _settings.Language;
        txtPrompt.Text = _settings.InitialPrompt;
        chkDiarize.Checked = _settings.Diarize;
        chkTimestamps.Checked = _settings.IncludeTimestamps;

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
        if (!string.IsNullOrEmpty(_startupArgs.Model) && cmbModel.Items.Contains(_startupArgs.Model))
            cmbModel.SelectedItem = _startupArgs.Model;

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
    }

    private void MainForm_FormClosing(object? sender, FormClosingEventArgs e)
    {
        _settings.Model = cmbModel.SelectedItem?.ToString() ?? _settings.Model;
        _settings.Language = cmbLanguage.SelectedItem?.ToString() ?? _settings.Language;
        _settings.UiLanguage = (cmbUiLanguage.SelectedItem as UiLanguageItem)?.Code ?? _settings.UiLanguage;
        _settings.InitialPrompt = txtPrompt.Text;
        _settings.Diarize = chkDiarize.Checked;
        _settings.IncludeTimestamps = chkTimestamps.Checked;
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
        if (e.Data?.GetDataPresent(DataFormats.FileDrop) == true)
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

    private static readonly string[] _audioExtensions =
        { ".mp3", ".wav", ".aac", ".m4a", ".ogg", ".flac", ".wma", ".webm", ".mp4", ".opus", ".mpga" };

    private static bool IsAudioFile(string path) =>
        _audioExtensions.Contains(Path.GetExtension(path).ToLowerInvariant());

    private void BtnBrowse_Click(object? sender, EventArgs e)
    {
        using var dlg = new OpenFileDialog
        {
            Filter = $"{L.T("filter_audio")}|*.mp3;*.wav;*.aac;*.m4a;*.ogg;*.flac;*.wma;*.webm;*.mp4;*.opus|{L.T("filter_all")}|*.*",
            Title = L.T("dlg_title_open_audio")
        };
        if (dlg.ShowDialog(this) == DialogResult.OK)
            txtAudioPath.Text = dlg.FileName;
    }

    private async void BtnTranscribe_Click(object? sender, EventArgs e)
    {
        if (string.IsNullOrWhiteSpace(txtAudioPath.Text) || !File.Exists(txtAudioPath.Text))
        {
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
        _fullText.Clear();
        txtOutput.Clear();
        _cts = new CancellationTokenSource();

        try
        {
            Logger.Info($"Trascrizione richiesta: file='{txtAudioPath.Text}' model='{cmbModel.SelectedItem}' lang='{cmbLanguage.SelectedItem}' diarize={diarize} prompt='{txtPrompt.Text}'");
            await _setup.EnsureInstalledAsync(_gpu.Device == "cuda", diarize, _cts.Token);

            lblStatus.Text = L.T("status_starting");
            progressBar.Style = ProgressBarStyle.Marquee;
            progressBar.MarqueeAnimationSpeed = 30;

            var runner = new TranscriptionRunner(_setup.PythonExe);
            runner.Status += msg => { Logger.Info($"[runner] {msg}"); SafeUI(() => lblStatus.Text = msg); };
            runner.SegmentReceived += seg => SafeUI(() => AppendSegment(seg));
            runner.Log += msg => Logger.Info($"[python] {msg}");
            runner.GatedRepo += url => SafeUI(() => ShowGatedRepoDialog(url));

            var req = new TranscriptionRequest(
                AudioPath: txtAudioPath.Text,
                Model: cmbModel.SelectedItem?.ToString() ?? "large-v3-turbo",
                Language: cmbLanguage.SelectedItem?.ToString() ?? "auto",
                Device: _gpu.Device,
                ComputeType: _gpu.ComputeType,
                ModelsDir: _setup.ModelsDir,
                InitialPrompt: string.IsNullOrWhiteSpace(txtPrompt.Text) ? null : txtPrompt.Text,
                Diarize: diarize,
                HfToken: hfToken);

            var segments = await runner.RunAsync(req, _cts.Token);
            _lastSegments = segments;
            Logger.Info($"Trascrizione completata: {segments.Count} segmenti");
            lblStatus.Text = string.Format(L.T("status_completed"), segments.Count);
            btnSave.Enabled = segments.Count > 0;

            if (!string.IsNullOrEmpty(_startupArgs.OutputPath))
            {
                var outPath = _startupArgs.OutputPath;
                var isSrt = Path.GetExtension(outPath).Equals(".srt", StringComparison.OrdinalIgnoreCase);
                var content = isSrt ? BuildSrt(segments) : _fullText.ToString();
                await File.WriteAllTextAsync(outPath, content, Encoding.UTF8);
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
            var detail = $"{ex.Message}\n\nLog: {Logger.LogPath}";
            MessageBox.Show(this, detail, L.T("status_error"), MessageBoxButtons.OK, MessageBoxIcon.Error);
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

    private string? GetOrPromptHfToken()
    {
        if (File.Exists(_hfTokenPath))
        {
            var existing = File.ReadAllText(_hfTokenPath).Trim();
            if (!string.IsNullOrEmpty(existing)) return existing;
        }
        var token = TokenDialog.Prompt(this);
        if (!string.IsNullOrEmpty(token))
        {
            try { File.WriteAllText(_hfTokenPath, token); } catch { }
        }
        return token;
    }

    private void AppendSegment(TranscriptionSegment seg)
    {
        var speaker = string.IsNullOrEmpty(seg.Speaker) ? "" : $"{seg.Speaker}: ";
        var prefix = chkTimestamps.Checked ? $"[{FormatTime(seg.Start)} → {FormatTime(seg.End)}] " : "";
        var line = $"{prefix}{speaker}{seg.Text.Trim()}{Environment.NewLine}";
        _fullText.Append(line);
        txtOutput.AppendText(line);
    }

    private static string FormatTime(double seconds)
    {
        var t = TimeSpan.FromSeconds(seconds);
        return $"{(int)t.TotalMinutes:D2}:{t.Seconds:D2}.{t.Milliseconds:D3}";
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

    private void BtnCancel_Click(object? sender, EventArgs e) => _cts?.Cancel();

    private void BtnSave_Click(object? sender, EventArgs e)
    {
        using var dlg = new SaveFileDialog
        {
            Filter = $"{L.T("filter_txt")} (*.txt)|*.txt|{L.T("filter_srt")} (*.srt)|*.srt",
            Title = L.T("dlg_save_title"),
            FileName = Path.GetFileNameWithoutExtension(txtAudioPath.Text) + ".txt"
        };
        if (!string.IsNullOrEmpty(_settings.LastOutputDir) && Directory.Exists(_settings.LastOutputDir))
            dlg.InitialDirectory = _settings.LastOutputDir;
        if (dlg.ShowDialog(this) != DialogResult.OK) return;

        var isSrt = Path.GetExtension(dlg.FileName).Equals(".srt", StringComparison.OrdinalIgnoreCase);
        var content = isSrt ? BuildSrt(_lastSegments) : _fullText.ToString();
        File.WriteAllText(dlg.FileName, content, Encoding.UTF8);
        _settings.LastOutputDir = Path.GetDirectoryName(dlg.FileName) ?? "";

        lblStatus.Text = string.Format(L.T("status_saved"), dlg.FileName);
    }

    private void BtnOpen_Click(object? sender, EventArgs e)
    {
        Process.Start(new ProcessStartInfo { FileName = _baseDir, UseShellExecute = true });
    }

    private void BtnClear_Click(object? sender, EventArgs e)
    {
        txtAudioPath.Clear();
        txtOutput.Clear();
        _fullText.Clear();
        _lastSegments = new();
        btnSave.Enabled = false;
        progressBar.Value = 0;
        progressBar.Style = ProgressBarStyle.Blocks;
        lblStatus.Text = L.T("status_ready");
    }

    private void SetBusy(bool busy)
    {
        btnTranscribe.Enabled = !busy;
        btnBrowse.Enabled = !busy;
        cmbModel.Enabled = !busy;
        cmbLanguage.Enabled = !busy;
        cmbUiLanguage.Enabled = !busy;
        chkDiarize.Enabled = !busy;
        chkTimestamps.Enabled = !busy;
        txtPrompt.Enabled = !busy;
        btnClear.Enabled = !busy;
        btnCancel.Enabled = busy;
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
        if (IsDisposed) return;
        if (InvokeRequired) BeginInvoke(action);
        else action();
    }
}
