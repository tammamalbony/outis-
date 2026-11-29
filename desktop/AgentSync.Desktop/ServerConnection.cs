using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;

namespace AgentSync.Desktop;

internal sealed class ServerConnection
{
    public const string Name = "AgentSync Desktop MCP";
    private readonly HttpClient http = new(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false })
    {
        Timeout = Timeout.InfiniteTimeSpan,
        MaxResponseContentBufferSize = 65536
    };
    private Process? owned;

    public bool OwnsServer => owned is { HasExited: false };
    public string? LastError { get; private set; }

    public void Start(Uri endpoint)
    {
        if (OwnsServer) return;
        owned?.Dispose();
        owned = null;
        LastError = null;
        var directory = Path.Combine(AppContext.BaseDirectory, "Server");
        var script = Path.Combine(directory, "dashboard.py");
        if (!File.Exists(script)) throw new IOException("The bundled server files are missing.");
        var info = new ProcessStartInfo("py")
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = directory,
            RedirectStandardError = true
        };
        info.ArgumentList.Add("-3");
        info.ArgumentList.Add(script);
        info.Environment["LOCAL_MCP_DASHBOARD_PORT"] = endpoint.Port.ToString();
        if (Environment.GetEnvironmentVariable("AGENTSYNC_DATA_ROOT") is { Length: > 0 } dataRoot)
            info.Environment["LOCALAPPDATA"] = Path.GetFullPath(dataRoot);
        // Prevent bytecode files in the distributed application directory.
        info.Environment["PYTHONDONTWRITEBYTECODE"] = "1";
        owned = new Process { StartInfo = info };
        owned.ErrorDataReceived += (_, args) =>
        {
            if (!string.IsNullOrWhiteSpace(args.Data)) LastError = args.Data;
        };
        if (!owned.Start()) throw new IOException("Python could not start the server.");
        owned.BeginErrorReadLine();
    }

    public async Task Stop(Uri endpoint)
    {
        if (!OwnsServer)
        {
            var nonce = Guid.NewGuid().ToString("N");
            var status = await Status(endpoint, nonce);
            if (!status.TryGetProperty("name", out var name) || name.GetString() != Name ||
                !status.TryGetProperty("nonce", out var reply) || reply.GetString() != nonce)
                throw new IOException("The endpoint did not identify itself as AgentSync Desktop MCP.");
            await Request(endpoint, "/api/server/stop", new { });
            await Task.Delay(700);
            return;
        }
        var process = owned!;
        try
        {
            process.Kill(entireProcessTree: true);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(4));
            await process.WaitForExitAsync(deadline.Token);
        }
        catch (InvalidOperationException) when (process.HasExited) { }
    }

    public Task<JsonElement> Status(Uri endpoint, string nonce) =>
        Request(endpoint, $"/api/diagnostics/status?nonce={nonce}");

    public Task<JsonElement> DesktopHeartbeat(Uri endpoint) =>
        Request(endpoint, "/api/diagnostics/desktop", new { });

    public Task<JsonElement> Probe(Uri endpoint, string nonce) =>
        Request(endpoint, "/api/diagnostics/probe", new { nonce });

    public Task<JsonElement> CheckMcpPlugin(Uri endpoint) =>
        Request(endpoint, "/api/diagnostics/mcp", new { }, timeoutSeconds: 6);

    public Task<JsonElement> ExtensionRegistrations(Uri endpoint) =>
        Request(endpoint, "/api/extension-registrations");

    public Task<JsonElement> RemoveExtensionRegistration(Uri endpoint, string? installation, string pairedAt) =>
        Request(endpoint, "/api/extension-registrations/remove", new { installation_id = installation, paired_at = pairedAt });

    public Task<JsonElement> ResetAllData(Uri endpoint) => Request(endpoint, "/api/data/reset-all", new { }, timeoutSeconds: 20);

    public Task<JsonElement> PairingCode(Uri endpoint) => Request(endpoint, "/api/bridge/pairing-code");
    public Task<JsonElement> RotateCode(Uri endpoint) => Request(endpoint, "/api/bridge/pairing-code", new { });

    public Task<JsonElement> RepositoryTest(Uri endpoint, string action, string run) =>
        Request(endpoint, "/api/workflow/desktop/repository-test", new { action, run }, timeoutSeconds: 45);

    public Task<JsonElement> PendingDesktopChats(Uri endpoint) =>
        Request(endpoint, "/api/workflow/desktop/chats");

    public Task<JsonElement> ConfirmDesktopChat(Uri endpoint, string batch, string agent, string name) =>
        Request(endpoint, "/api/workflow/desktop/chats", new
        {
            batch_id = batch, agent_id = agent, name, initialization_confirmed = true
        });

    private async Task<JsonElement> Request(Uri endpoint, string path, object? payload = null, int timeoutSeconds = 3)
    {
        using var request = new HttpRequestMessage(payload is null ? HttpMethod.Get : HttpMethod.Post, new Uri(endpoint, path));
        if (payload is not null) request.Content = new StringContent(JsonSerializer.Serialize(payload), System.Text.Encoding.UTF8, "application/json");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSeconds));
        using var response = await http.SendAsync(request, deadline.Token);
        if (!response.IsSuccessStatusCode)
        {
            if (path == "/api/workflow/desktop/repository-test")
            {
                try
                {
                    var error = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: deadline.Token);
                    if (error.TryGetProperty("error", out var message) && message.ValueKind == JsonValueKind.String)
                        throw new HttpRequestException(message.GetString(), null, response.StatusCode);
                }
                catch (JsonException) { }
            }
            var hint = (int)response.StatusCode switch
            {
                404 => "The service may be an older AgentSync server or another application.",
                409 => "Pair the extension and retry.",
                _ => response.ReasonPhrase
            };
            throw new HttpRequestException($"HTTP {(int)response.StatusCode} at {path.Split('?')[0]}. {hint}", null, response.StatusCode);
        }
        try { return await response.Content.ReadFromJsonAsync<JsonElement>(); }
        catch (JsonException error) { throw new IOException("The endpoint returned invalid diagnostics JSON.", error); }
    }
}
