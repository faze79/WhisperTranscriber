using System.Diagnostics;
using System.Text.RegularExpressions;

namespace WhisperTranscriber;

public record GpuInfo(string Device, string ComputeType, string Description);

public static class GpuDetector
{
    public static GpuInfo Detect()
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "nvidia-smi",
                Arguments = "--query-gpu=name,memory.total --format=csv,noheader",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            using var proc = Process.Start(psi);
            if (proc is null) return CpuFallback();

            var output = proc.StandardOutput.ReadToEnd();
            proc.WaitForExit(3000);

            if (proc.ExitCode != 0 || string.IsNullOrWhiteSpace(output))
                return CpuFallback();

            var firstLine = output.Split('\n').FirstOrDefault()?.Trim();
            if (string.IsNullOrEmpty(firstLine)) return CpuFallback();

            var parts = firstLine.Split(',');
            var name = parts[0].Trim();
            var vram = parts.Length > 1 ? parts[1].Trim() : "?";

            var computeType = IsBlackwell(name) ? "float16" : "int8";
            return new GpuInfo("cuda", computeType, $"{name} ({vram}) - compute_type={computeType}");
        }
        catch
        {
            return CpuFallback();
        }
    }

    private static GpuInfo CpuFallback() =>
        new("cpu", "int8", "Nessuna GPU NVIDIA - uso CPU (int8)");

    private static bool IsBlackwell(string gpuName)
    {
        var match = Regex.Match(gpuName, @"RTX\s*(\d{4})", RegexOptions.IgnoreCase);
        if (!match.Success) return false;
        return int.TryParse(match.Groups[1].Value, out var model) && model >= 5000 && model < 6000;
    }
}
