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

    private GroupBox grpTranscription = null!;
    private Label lblModel = null!;
    private ComboBox cmbModel = null!;
    private Label lblLanguage = null!;
    private ComboBox cmbLanguage = null!;
    private Label lblPrompt = null!;
    private TextBox txtPrompt = null!;

    private GroupBox grpOutput = null!;
    private CheckBox chkTimestamps = null!;
    private CheckBox chkDiarize = null!;

    private GroupBox grpSystem = null!;
    private Label lblGpu = null!;
    private Label lblUiLanguage = null!;
    private ComboBox cmbUiLanguage = null!;

    private Button btnTranscribe = null!;
    private Button btnCancel = null!;
    private ProgressBar progressBar = null!;
    private Label lblStatus = null!;
    private TextBox txtOutput = null!;
    private Button btnSave = null!;
    private Button btnOpen = null!;
    private Button btnClear = null!;

    private void InitializeComponent()
    {
        components = new System.ComponentModel.Container();
        SuspendLayout();

        // ----- File group -----
        grpFile = new GroupBox { Location = new Point(12, 12), Size = new Size(760, 60) };
        txtAudioPath = new TextBox { Location = new Point(12, 25), Size = new Size(640, 23), ReadOnly = true };
        btnBrowse = new Button { Location = new Point(660, 24), Size = new Size(90, 25) };
        btnBrowse.Click += BtnBrowse_Click;
        grpFile.Controls.AddRange(new Control[] { txtAudioPath, btnBrowse });

        // ----- Transcription group (model, audio language, initial prompt) -----
        grpTranscription = new GroupBox { Location = new Point(12, 80), Size = new Size(760, 138) };

        lblModel = new Label { Location = new Point(12, 25), AutoSize = true };
        cmbModel = new ComboBox { Location = new Point(12, 45), Size = new Size(180, 23), DropDownStyle = ComboBoxStyle.DropDownList };
        cmbModel.Items.AddRange(new object[] { "tiny", "base", "small", "medium", "large-v2", "large-v3", "large-v3-turbo", "turbo" });
        cmbModel.SelectedItem = "large-v3-turbo";

        lblLanguage = new Label { Location = new Point(210, 25), AutoSize = true };
        cmbLanguage = new ComboBox { Location = new Point(210, 45), Size = new Size(160, 23), DropDownStyle = ComboBoxStyle.DropDownList };
        cmbLanguage.Items.AddRange(new object[] { "auto", "it", "en", "fr", "de", "es", "pt", "ru", "zh", "ja", "ar" });
        cmbLanguage.SelectedItem = "it";

        lblPrompt = new Label { Location = new Point(12, 75), AutoSize = true };
        txtPrompt = new TextBox
        {
            Location = new Point(12, 95),
            Size = new Size(735, 32),
            Multiline = true,
            ScrollBars = ScrollBars.Vertical
        };

        grpTranscription.Controls.AddRange(new Control[] {
            lblModel, cmbModel, lblLanguage, cmbLanguage, lblPrompt, txtPrompt
        });

        // ----- Output group (formatting) -----
        grpOutput = new GroupBox { Location = new Point(12, 226), Size = new Size(372, 80) };
        chkTimestamps = new CheckBox { Location = new Point(12, 25), Size = new Size(345, 22), Checked = true };
        chkDiarize = new CheckBox { Location = new Point(12, 50), Size = new Size(345, 22) };
        grpOutput.Controls.AddRange(new Control[] { chkTimestamps, chkDiarize });

        // ----- System group (GPU info + UI language) -----
        grpSystem = new GroupBox { Location = new Point(400, 226), Size = new Size(372, 80) };
        lblGpu = new Label { Location = new Point(12, 25), Size = new Size(345, 18), AutoEllipsis = true };
        lblUiLanguage = new Label { Location = new Point(12, 50), AutoSize = true };
        cmbUiLanguage = new ComboBox { Location = new Point(115, 48), Size = new Size(240, 23), DropDownStyle = ComboBoxStyle.DropDownList };
        foreach (var (code, name) in L.AvailableLanguages)
            cmbUiLanguage.Items.Add(new UiLanguageItem(code, name));
        cmbUiLanguage.SelectedIndexChanged += CmbUiLanguage_SelectedIndexChanged;
        grpSystem.Controls.AddRange(new Control[] { lblGpu, lblUiLanguage, cmbUiLanguage });

        // ----- Action buttons -----
        btnTranscribe = new Button { Location = new Point(12, 318), Size = new Size(120, 32), Font = new Font("Segoe UI", 10F, FontStyle.Bold) };
        btnTranscribe.Click += BtnTranscribe_Click;
        btnCancel = new Button { Location = new Point(140, 318), Size = new Size(90, 32), Enabled = false };
        btnCancel.Click += BtnCancel_Click;

        progressBar = new ProgressBar { Location = new Point(12, 358), Size = new Size(760, 18) };
        lblStatus = new Label { Location = new Point(12, 382), Size = new Size(760, 20), AutoEllipsis = true };

        txtOutput = new TextBox
        {
            Location = new Point(12, 408),
            Size = new Size(760, 280),
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Vertical,
            Font = new Font("Cascadia Mono, Consolas", 9F),
            WordWrap = true
        };

        btnSave = new Button { Location = new Point(12, 698), Size = new Size(100, 28), Enabled = false };
        btnSave.Click += BtnSave_Click;
        btnOpen = new Button { Location = new Point(120, 698), Size = new Size(140, 28) };
        btnOpen.Click += BtnOpen_Click;
        btnClear = new Button { Location = new Point(672, 698), Size = new Size(100, 28) };
        btnClear.Click += BtnClear_Click;

        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(784, 740);
        Controls.AddRange(new Control[] {
            grpFile, grpTranscription, grpOutput, grpSystem,
            btnTranscribe, btnCancel,
            progressBar, lblStatus,
            txtOutput, btnSave, btnOpen, btnClear
        });
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        ResumeLayout(false);
    }
}

public record UiLanguageItem(string Code, string Name)
{
    public override string ToString() => Name;
}
