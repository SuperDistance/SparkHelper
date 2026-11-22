using System.Globalization;
using System.Text;
using System.Text.Json;

namespace SparkHelper.Core.NvApp;

/// <summary>
/// Firmware GPU-memory allocation as reported by the NVIDIA app's own NvCplDisplayPlugin
/// (schema "GpuMemoryAllocationInfo", values in MiB).
/// </summary>
public sealed record GpuAllocationInfo(
    DateTime LoggedAt, int CurrentMiB, int ActiveMiB, int MinMiB, int MaxMiB, int DefaultMiB, int StepMiB,
    bool RestoreAvailable, bool RestorePending, int TotalSystemMemoryGB,
    bool IntelligentCarveoutSupported, bool IntelligentCarveoutRequested, bool IntelligentCarveoutActive)
{
    /// <summary>A different allocation was saved to firmware and applies at the next restart.</summary>
    public bool RestartPending => CurrentMiB != ActiveMiB || RestorePending || IntelligentCarveoutRequested != IntelligentCarveoutActive;

    public IEnumerable<int> Options()
    {
        if (StepMiB <= 0 || MaxMiB < MinMiB) yield break;
        for (int v = MinMiB; v <= MaxMiB; v += StepMiB) yield return v;
    }
}

/// <summary>
/// Read-only path to the firmware allocation values. The plugin that owns them runs inside
/// NVIDIA App.exe and is not reachable from other processes (no MCP tool, DevTools disabled in
/// NVIDIA's CEF build). The app's UI logs the full info object to console.log whenever its
/// System &gt; Advanced &gt; GPU Memory Allocation section loads, so we parse the latest entry.
/// </summary>
public static class NvAppAllocationLog
{
    const string Marker = "GPU Memory Allocation info received";

    public static string ConsoleLogPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "NVIDIA Corporation", "NVIDIA App", "console.log");

    public static GpuAllocationInfo? TryRead() => TryRead(ConsoleLogPath);

    public static GpuAllocationInfo? TryRead(string path)
    {
        string text;
        try
        {
            // The app keeps the file open; share read/write so we never block it.
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var sr = new StreamReader(fs, Encoding.UTF8);
            text = sr.ReadToEnd();
        }
        catch { return null; }
        return Parse(text);
    }

    public static GpuAllocationInfo? Parse(string text)
    {
        int at = text.LastIndexOf(Marker, StringComparison.Ordinal);
        if (at < 0) return null;

        int lineStart = text.LastIndexOf('\n', at) + 1;
        DateTime.TryParseExact(text.Substring(lineStart, Math.Min(23, text.Length - lineStart)), "yyyy-MM-dd HH:mm:ss.fff",
            CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var loggedAt);

        int open = text.IndexOf('{', at);
        if (open < 0) return null;
        int depth = 0, end = -1; bool inStr = false, esc = false;
        for (int i = open; i < text.Length; i++)
        {
            char c = text[i];
            if (inStr) { if (esc) esc = false; else if (c == '\\') esc = true; else if (c == '"') inStr = false; continue; }
            if (c == '"') inStr = true;
            else if (c == '{') depth++;
            else if (c == '}' && --depth == 0) { end = i; break; }
        }
        if (end < 0) return null;

        try
        {
            using var doc = JsonDocument.Parse(text.AsSpan(open, end - open + 1).ToString());
            var r = doc.RootElement;
            if (r.TryGetProperty("gpuMemoryAllocationInfo", out var inner)) r = inner;   // tolerate the wrapped shape
            int I(string n) => r.TryGetProperty(n, out var v) && v.TryGetInt32(out int x) ? x : 0;
            bool B(string n) => r.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.True;
            if (!r.TryGetProperty("activeAllocation", out _)) return null;
            return new GpuAllocationInfo(loggedAt, I("currentAllocation"), I("activeAllocation"), I("minAllocation"), I("maxAllocation"),
                I("defaultAllocation"), I("stepAllocation"), B("restoreAvailable"), B("restorePending"), I("totalSystemMemoryGB"),
                B("intelligentCarveoutSupported"), B("currentIntelligentCarveoutEnabled"), B("activeIntelligentCarveoutEnabled"));
        }
        catch (JsonException) { return null; }
    }
}
