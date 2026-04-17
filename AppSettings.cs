using System.Text.Json;
using System.Text.Json.Serialization;

namespace WhisperTranscriber;

public class AppSettings
{
    public string Model { get; set; } = "large-v3-turbo";
    public string Language { get; set; } = "it";
    public string UiLanguage { get; set; } = "";
    public string InitialPrompt { get; set; } = "";
    public bool Diarize { get; set; }
    public bool IncludeTimestamps { get; set; } = true;
    public string LastOutputDir { get; set; } = "";

    private static readonly JsonSerializerOptions _opts = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never
    };

    public static AppSettings Load(string path)
    {
        try
        {
            if (!File.Exists(path)) return new AppSettings();
            var json = File.ReadAllText(path);
            return JsonSerializer.Deserialize<AppSettings>(json) ?? new AppSettings();
        }
        catch (Exception ex)
        {
            Logger.Warn($"Settings load failed: {ex.Message}");
            return new AppSettings();
        }
    }

    public void Save(string path)
    {
        try
        {
            var json = JsonSerializer.Serialize(this, _opts);
            File.WriteAllText(path, json);
        }
        catch (Exception ex)
        {
            Logger.Warn($"Settings save failed: {ex.Message}");
        }
    }
}
