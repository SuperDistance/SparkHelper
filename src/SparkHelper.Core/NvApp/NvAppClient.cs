using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace SparkHelper.Core.NvApp;

/// <summary>
/// Client for the NVIDIA app's built-in MCP server (Streamable HTTP on 127.0.0.1).
/// The endpoint is advertised in %LOCALAPPDATA%\NVIDIA Corporation\NVIDIA App\McpServer\server.json.
/// It exposes a fixed tool set (overlay, games, driver, Battery Boost / Whisper Mode) - no memory or fan tools.
/// </summary>
public sealed class NvAppClient : IDisposable
{
    readonly HttpClient _http = new(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false })
    {
        Timeout = TimeSpan.FromSeconds(10)
    };
    string? _url, _session;
    string _protocol = "2025-11-25";
    int _id;

    public static string ServerJsonPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "NVIDIA Corporation", "NVIDIA App", "McpServer", "server.json");

    public static string? DiscoverUrl()
    {
        try
        {
            if (!File.Exists(ServerJsonPath)) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(ServerJsonPath));
            return doc.RootElement.TryGetProperty("http", out var h) ? LocalEndpoint(h.GetString()) : null;
        }
        catch { return null; }
    }

    internal static string? LocalEndpoint(string? address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" && uri.IsLoopback
            ? uri.AbsoluteUri : null;

    async Task<JsonElement?> PostAsync(object body)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, _url)
        {
            Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"),
        };
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        if (_session != null)
        {
            req.Headers.Add("Mcp-Session-Id", _session);
            req.Headers.Add("MCP-Protocol-Version", _protocol);
        }
        using var resp = await _http.SendAsync(req);
        resp.EnsureSuccessStatusCode();
        if (resp.Headers.TryGetValues("Mcp-Session-Id", out var sid)) _session = sid.First();
        var text = (await resp.Content.ReadAsStringAsync()).Trim();
        if (text.Length == 0) return null;
        if (text.StartsWith("event:") || text.StartsWith("data:"))   // SSE framing
            text = text.Split('\n').Where(l => l.StartsWith("data:")).Select(l => l[5..].Trim()).LastOrDefault() ?? "";
        if (text.Length == 0) return null;
        using var doc = JsonDocument.Parse(text);
        return doc.RootElement.Clone();
    }

    public async Task<bool> ConnectAsync()
    {
        _url = DiscoverUrl();
        if (_url is null) return false;
        var r = await PostAsync(new
        {
            jsonrpc = "2.0", id = ++_id, method = "initialize",
            @params = new { protocolVersion = "2025-06-18", capabilities = new { }, clientInfo = new { name = "SparkHelper", version = "0.1.0" } },
        });
        if (r?.TryGetProperty("result", out var res) == true && res.TryGetProperty("protocolVersion", out var pv))
            _protocol = pv.GetString() ?? _protocol;
        await PostAsync(new { jsonrpc = "2.0", method = "notifications/initialized" });
        return true;
    }

    public async Task<List<(string Name, string Description)>> ListToolsAsync()
    {
        var r = await PostAsync(new { jsonrpc = "2.0", id = ++_id, method = "tools/list", @params = new { } });
        var list = new List<(string, string)>();
        if (r?.TryGetProperty("result", out var res) == true && res.TryGetProperty("tools", out var tools))
            foreach (var t in tools.EnumerateArray())
                list.Add((t.GetProperty("name").GetString() ?? "", t.TryGetProperty("description", out var d) ? d.GetString() ?? "" : ""));
        return list;
    }

    /// <summary>Calls a tool; returns (isError, text, structuredContent).</summary>
    public async Task<(bool IsError, string Text, JsonElement? Structured)> CallToolAsync(string name, object args)
    {
        var r = await PostAsync(new { jsonrpc = "2.0", id = ++_id, method = "tools/call", @params = new { name, arguments = args } });
        if (r is null || !r.Value.TryGetProperty("result", out var res))
            return (true, r?.ToString() ?? "no response", null);
        bool isError = res.TryGetProperty("isError", out var e) && e.GetBoolean();
        string text = res.TryGetProperty("content", out var c) && c.GetArrayLength() > 0 && c[0].TryGetProperty("text", out var tx) ? tx.GetString() ?? "" : "";
        JsonElement? sc = res.TryGetProperty("structuredContent", out var s) ? s : null;
        return (isError, text, sc);
    }

    public async Task<(bool Supported, bool Enabled)?> GetBatteryBoostAsync()
    {
        var (err, _, sc) = await CallToolAsync("nvapp_client_get_laptop_features", new { });
        if (err || sc is null || !sc.Value.TryGetProperty("batteryBoost", out var bb)) return null;
        return (bb.TryGetProperty("supported", out var s) && s.GetBoolean(), bb.TryGetProperty("enabled", out var en) && en.GetBoolean());
    }

    public async Task<string> SetBatteryBoostAsync(bool enabled) => (await SetBatteryBoostWithResultAsync(enabled)).Message;

    internal async Task<(bool Succeeded, string Message)> SetBatteryBoostWithResultAsync(bool enabled)
    {
        var (err, text, _) = await CallToolAsync("nvapp_client_set_laptop_feature", new { batteryBoost = enabled });
        return (!err, err ? $"error: {text}" : (string.IsNullOrWhiteSpace(text) ? "OK" : text));
    }

    public void Dispose() => _http.Dispose();
}
