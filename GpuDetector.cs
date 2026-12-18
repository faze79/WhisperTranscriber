using System.Diagnostics;
using System.Text.RegularExpressions;

namespace WhisperTranscriber;

/// <param name="ComputeType">"auto" lets Python pick the fastest type the GPU supports (int8_float16 on most cards).</param>
public record GpuInfo(string Device, string ComputeType, string Description, int VramMb = 0);

public static class GpuDetector
{
    public static GpuInfo Detect()
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "nvidia-smi",
                Arguments = "--query-gpu=name,memory.total --format=csv,noheader,nounits",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            using var proc = Process.Start(psi);
            if (proc is null) return CpuFallback();

            var output = proc.StandardOutput.ReadToEnd();
            if (!proc.WaitForExit(3000) || proc.ExitCode != 0 || string.IsNullOrWhiteSpace(output))
                return CpuFallback();

            var firstLine = output.Split('\n').FirstOrDefault()?.Trim();
            if (string.IsNullOrEmpty(firstLine)) return CpuFallback();

            var parts = firstLine.Split(',');
            var name = parts[0].Trim();
            var vram = parts.Length > 1 && int.TryParse(parts[1].Trim(), out var mb) ? mb : 0;

            // Blackwell (RTX 50xx) had no int8 CUDA kernels in older CTranslate2 builds: stay on float16 there.
            var computeType = IsBlackwell(name) ? "float16" : "auto";
            return new GpuInfo("cuda", computeType, $"{name} ({(vram > 0 ? $"{vram} MB" : "?")})", vram);
        }
        catch
        {
            return CpuFallback();
        }
    }

    private static GpuInfo CpuFallback() => new("cpu", "int8", L.T("gpu_none"));

    private static bool IsBlackwell(string gpuName)
    {
        var match = Regex.Match(gpuName, @"RTX\s*(?:PRO\s*)?(\d{4})", RegexOptions.IgnoreCase);
        return match.Success && int.TryParse(match.Groups[1].Value, out var model) && model >= 5000 && model < 6000;
    }
}
