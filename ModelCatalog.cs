namespace WhisperTranscriber;

/// <summary>
/// A model for faster-whisper: a built-in name (downloaded from HuggingFace on first use)
/// or the id of any CTranslate2 Whisper repo on HuggingFace / a local folder.
/// </summary>
public record ModelInfo(string Id, string Repo, int DownloadMb, int VramMb, string DescKey, bool EnglishOnly = false)
{
    public bool IsCustom => DescKey == "md_custom";
    public bool IsAddNew => DescKey == "md_add";

    public bool IsDownloaded(string modelsDir) =>
        Directory.Exists(Path.Combine(modelsDir, "models--" + Repo.Replace("/", "--"), "snapshots")) ||
        Directory.Exists(Repo);

    /// <summary>Text of the drop-down entry.</summary>
    public string Display(string modelsDir)
    {
        if (IsAddNew) return L.T("md_add");
        var mark = IsDownloaded(modelsDir) ? "  ✓" : "";
        return $"{Id} — {L.T(DescKey)}{mark}";
    }

    /// <summary>One line about size and whether it fits the GPU.</summary>
    public string Details(GpuInfo gpu, string modelsDir)
    {
        if (IsAddNew) return "";
        var parts = new List<string>();
        if (DownloadMb > 0)
            parts.Add(IsDownloaded(modelsDir) ? L.T("mi_downloaded") : string.Format(L.T("mi_download"), Size(DownloadMb)));
        if (VramMb > 0) parts.Add(string.Format(L.T("mi_vram"), Size(VramMb)));
        if (EnglishOnly) parts.Add(L.T("mi_english_only"));
        if (gpu.Device != "cuda") parts.Add(L.T("mi_cpu"));
        else if (VramMb > 0 && gpu.VramMb > 0)
            parts.Add(VramMb <= gpu.VramMb * 0.85
                ? L.T("mi_fits")
                : string.Format(L.T("mi_too_big"), gpu.VramMb));
        return string.Join(" · ", parts);
    }

    private static string Size(int mb) => mb >= 1000 ? $"{mb / 1024.0:0.0} GB" : $"{mb} MB";
}

public static class ModelCatalog
{
    // Sizes: download = CTranslate2 float16 weights; VRAM = rough need with int8_float16 (weights + work buffers).
    public static readonly ModelInfo[] Builtin =
    {
        new("large-v3-turbo", "mobiuslabsgmbh/faster-whisper-large-v3-turbo", 1620, 1300, "md_turbo"),
        new("large-v3", "Systran/faster-whisper-large-v3", 3090, 2300, "md_large_v3"),
        new("large-v2", "Systran/faster-whisper-large-v2", 3090, 2300, "md_large_v2"),
        new("medium", "Systran/faster-whisper-medium", 1530, 1300, "md_medium"),
        new("small", "Systran/faster-whisper-small", 490, 600, "md_small"),
        new("base", "Systran/faster-whisper-base", 145, 350, "md_base"),
        new("tiny", "Systran/faster-whisper-tiny", 75, 250, "md_tiny"),
        new("distil-large-v3.5", "distil-whisper/distil-large-v3.5-ct2", 1510, 1200, "md_distil", EnglishOnly: true),
    };

    public static readonly ModelInfo AddNew = new("", "", 0, 0, "md_add");

    public const string Default = "large-v3-turbo";

    /// <summary>"turbo" is an alias of large-v3-turbo in faster-whisper: keep a single entry.</summary>
    public static string Normalize(string? id) =>
        string.IsNullOrWhiteSpace(id) ? Default : id.Trim() == "turbo" ? "large-v3-turbo" : id.Trim();

    public static ModelInfo Find(string id) =>
        Builtin.FirstOrDefault(m => m.Id == id) ?? Custom(id);

    public static ModelInfo Custom(string id) => new(id, id, 0, 0, "md_custom");

    /// <summary>The best model that fits the GPU (or the CPU).</summary>
    public static string Recommended(GpuInfo gpu) =>
        gpu.Device == "cuda" && gpu.VramMb > 0 && gpu.VramMb < 1600 ? "small" : Default;
}
