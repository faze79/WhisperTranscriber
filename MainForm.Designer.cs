namespace WhisperTranscriber;

partial class MainForm
{
    private System.ComponentModel.IContainer components = null!;

    protected override void Dispose(bool disposing)
    {
        if (disposing && components is not null) components.Dispose();
        base.Dispose(disposing);
    }

    private GroupBox grpFile = null!;
    private TextBox txtAudioPath = null!;
    private Button btnBrowse = null!;
    private Label lblLive = null!;
    private ComboBox cmbSource = null!;
    private Button btnLive = null!;

    private GroupBox grpTranscription = null!;
    private Label lblModel = null!;
    private ComboBox cmbModel = null!;
    private Label lblModelInfo = null!;
    private Label lblLanguage = null!;
    private ComboBox cmbLanguage = null!;
    private Label lblPrompt = null!;
    private TextBox txtPrompt = null!;

    private GroupBox grpOutput = null!;
    private CheckBox chkTimestamps = null!;
    private CheckBox chkDiarize = null!;
    private CheckBox chkSeparate = null!;

    private GroupBox grpSystem = null!;
    private Label lblGpu = null!;
    private Label lblUiLanguage = null!;
    private ComboBox cmbUiLanguage = null!;

    private Button btnTranscribe = null!;
    private Button btnCancel = null!;
    private ProgressBar progressBar = null!;
    private Label lblStatus = null!;
    private Label lblDraft = null!;
    private TextBox txtOutput = null!;
    private Button btnSave = null!;
    private Button btnOpen = null!;
    private Button btnClear = null!;

    private void InitializeComponent()
    {
        components = new System.ComponentModel.Container();
        SuspendLayout();
        const AnchorStyles TopWide = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        const AnchorStyles TopRight = AnchorStyles.Top | AnchorStyles.Right;

        // ----- Source group: audio file, or live audio source -----
        grpFile = new GroupBox { Name = "grpFile", Location = new Point(12, 12), Size = new Size(760, 92), Anchor = TopWide };
        txtAudioPath = new TextBox { Name = "txtAudioPath", Location = new Point(12, 25), Size = new Size(640, 23), ReadOnly = true, Anchor = TopWide };
        btnBrowse = new Button { Name = "btnBrowse", Location = new Point(660, 24), Size = new Size(90, 25), Anchor = TopRight };
        btnBrowse.Click += BtnBrowse_Click;
        lblLive = new Label { Name = "lblLive", Location = new Point(12, 61), AutoSize = true };
        cmbSource = new ComboBox { Name = "cmbSource", Location = new Point(80, 57), Size = new Size(572, 23), DropDownStyle = ComboBoxStyle.DropDownList, Anchor = TopWide };
        cmbSource.DropDown += CmbSource_DropDown;
        cmbSource.SelectedIndexChanged += (_, _) => chkSeparate.Enabled = cmbSource.Enabled && cmbSource.SelectedItem is AudioSource { IsCombo: true };
        btnLive = new Button { Name = "btnLive", Location = new Point(660, 56), Size = new Size(90, 25), Anchor = TopRight, Font = new Font("Segoe UI", 9F, FontStyle.Bold) };
        btnLive.Click += BtnLive_Click;
        grpFile.Controls.AddRange(new Control[] { txtAudioPath, btnBrowse, lblLive, cmbSource, btnLive });

        // ----- Transcription group (model, audio language, initial prompt) -----
        grpTranscription = new GroupBox { Name = "grpTranscription", Location = new Point(12, 112), Size = new Size(760, 156), Anchor = TopWide };

        lblModel = new Label { Name = "lblModel", Location = new Point(12, 25), AutoSize = true };
        cmbModel = new ComboBox { Name = "cmbModel", Location = new Point(12, 45), Size = new Size(470, 23), DropDownStyle = ComboBoxStyle.DropDownList, Anchor = TopWide, FormattingEnabled = true };
        cmbModel.Format += CmbModel_Format;
        cmbModel.SelectedIndexChanged += CmbModel_SelectedIndexChanged;
        lblModelInfo = new Label { Name = "lblModelInfo", Location = new Point(12, 72), Size = new Size(735, 18), AutoEllipsis = true, ForeColor = SystemColors.GrayText, Anchor = TopWide };

        lblLanguage = new Label { Name = "lblLanguage", Location = new Point(500, 25), AutoSize = true, Anchor = TopRight };
        cmbLanguage = new ComboBox { Name = "cmbLanguage", Location = new Point(500, 45), Size = new Size(247, 23), DropDownStyle = ComboBoxStyle.DropDownList, Anchor = TopRight };
        cmbLanguage.Items.AddRange(new object[] { "auto", "it", "en", "fr", "de", "es", "pt", "ru", "zh", "ja", "ar" });
        cmbLanguage.SelectedItem = "it";

        lblPrompt = new Label { Name = "lblPrompt", Location = new Point(12, 94), AutoSize = true };
        txtPrompt = new TextBox { Name = "txtPrompt",
            Location = new Point(12, 113),
            Size = new Size(735, 32),
            Multiline = true,
            ScrollBars = ScrollBars.Vertical,
            Anchor = TopWide
        };

        grpTranscription.Controls.AddRange(new Control[] {
            lblModel, cmbModel, lblModelInfo, lblLanguage, cmbLanguage, lblPrompt, txtPrompt
        });

        // ----- Output group (formatting) -----
        grpOutput = new GroupBox { Name = "grpOutput", Location = new Point(12, 276), Size = new Size(372, 105) };
        chkTimestamps = new CheckBox { Name = "chkTimestamps", Location = new Point(12, 25), Size = new Size(345, 22), Checked = true };
        chkTimestamps.CheckedChanged += (_, _) => RenderOutput();
        chkDiarize = new CheckBox { Name = "chkDiarize", Location = new Point(12, 50), Size = new Size(345, 22) };
        // Only for "microphone + PC audio" sources: transcribe them apart, as Me / Others, or mixed.
        chkSeparate = new CheckBox { Name = "chkSeparate", Location = new Point(12, 75), Size = new Size(355, 22), Checked = true, Enabled = false };
        grpOutput.Controls.AddRange(new Control[] { chkTimestamps, chkDiarize, chkSeparate });

        // ----- System group (GPU info + UI language) -----
        grpSystem = new GroupBox { Name = "grpSystem", Location = new Point(400, 276), Size = new Size(372, 105), Anchor = TopWide };
        lblGpu = new Label { Name = "lblGpu", Location = new Point(12, 25), Size = new Size(345, 18), AutoEllipsis = true, Anchor = TopWide };
        lblUiLanguage = new Label { Name = "lblUiLanguage", Location = new Point(12, 50), AutoSize = true };
        cmbUiLanguage = new ComboBox { Name = "cmbUiLanguage", Location = new Point(115, 48), Size = new Size(240, 23), DropDownStyle = ComboBoxStyle.DropDownList };
        foreach (var (code, name) in L.AvailableLanguages)
            cmbUiLanguage.Items.Add(new UiLanguageItem(code, name));
        cmbUiLanguage.SelectedIndexChanged += CmbUiLanguage_SelectedIndexChanged;
        grpSystem.Controls.AddRange(new Control[] { lblGpu, lblUiLanguage, cmbUiLanguage });

        // ----- Action buttons -----
        btnTranscribe = new Button { Name = "btnTranscribe", Location = new Point(12, 393), Size = new Size(120, 32), Font = new Font("Segoe UI", 10F, FontStyle.Bold) };
        btnTranscribe.Click += BtnTranscribe_Click;
        btnCancel = new Button { Name = "btnCancel", Location = new Point(140, 393), Size = new Size(90, 32), Enabled = false };
        btnCancel.Click += BtnCancel_Click;

        progressBar = new ProgressBar { Name = "progressBar", Location = new Point(12, 433), Size = new Size(760, 18), Anchor = TopWide };
        lblStatus = new Label { Name = "lblStatus", Location = new Point(12, 457), Size = new Size(760, 20), AutoEllipsis = true, Anchor = TopWide };
        // Draft of the sentence being spoken during live transcription.
        lblDraft = new Label { Name = "lblDraft",
            Location = new Point(12, 479),
            Size = new Size(760, 20),
            AutoEllipsis = true,
            Anchor = TopWide,
            ForeColor = SystemColors.GrayText,
            Font = new Font("Segoe UI", 9F, FontStyle.Italic)
        };

        txtOutput = new TextBox { Name = "txtOutput",
            Location = new Point(12, 503),
            Size = new Size(760, 250),
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Vertical,
            Font = new Font("Cascadia Mono, Consolas", 9F),
            WordWrap = true,
            Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right
        };

        const AnchorStyles BottomLeft = AnchorStyles.Bottom | AnchorStyles.Left;
        btnSave = new Button { Name = "btnSave", Location = new Point(12, 763), Size = new Size(100, 28), Enabled = false, Anchor = BottomLeft };
        btnSave.Click += BtnSave_Click;
        btnOpen = new Button { Name = "btnOpen", Location = new Point(120, 763), Size = new Size(140, 28), Anchor = BottomLeft };
        btnOpen.Click += BtnOpen_Click;
        btnClear = new Button { Name = "btnClear", Location = new Point(672, 763), Size = new Size(100, 28), Anchor = AnchorStyles.Bottom | AnchorStyles.Right };
        btnClear.Click += BtnClear_Click;

        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(784, 803);
        Controls.AddRange(new Control[] {
            grpFile, grpTranscription, grpOutput, grpSystem,
            btnTranscribe, btnCancel,
            progressBar, lblStatus, lblDraft,
            txtOutput, btnSave, btnOpen, btnClear
        });
        FormBorderStyle = FormBorderStyle.Sizable;
        MinimumSize = new Size(760, 620);
        StartPosition = FormStartPosition.CenterScreen;
        ResumeLayout(false);
    }
}

public record UiLanguageItem(string Code, string Name)
{
    public override string ToString() => Name;
}
