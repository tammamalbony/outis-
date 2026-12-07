using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace AgentSync.Desktop;

// Transport boundary for Agent 1's proposed v2 dispatcher. Legacy ServerConnection remains separate.
internal sealed class WorkflowV2Client : IDisposable
{
    internal static string DataRoot => Environment.GetEnvironmentVariable("AGENTSYNC_DATA_ROOT") is { Length: > 0 } root
        ? Path.GetFullPath(root) : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    private readonly Uri endpoint;
    private readonly string identityPath;
    private readonly HttpClient http = new(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false })
    {
        Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = 1024 * 1024
    };
    private sealed record Identity(string InstallationId, string? ClientId, string? Token);
    internal sealed record PendingControl(string WorkflowId, string Action, long ExpectedVersion, string IdempotencyKey);
    private Identity identity;
    internal string? ClientId => identity.ClientId;
    internal string JournalDirectory => Path.GetDirectoryName(identityPath)!;
    internal string ServerOrigin => endpoint.GetLeftPart(UriPartial.Authority);
    internal bool Registered => !string.IsNullOrEmpty(identity.ClientId) && !string.IsNullOrEmpty(identity.Token);

    internal WorkflowV2Client(Uri endpoint)
    {
        if (endpoint.Scheme != Uri.UriSchemeHttp || !endpoint.IsLoopback || endpoint.UserInfo.Length != 0 ||
            endpoint.AbsolutePath != "/" || endpoint.Query.Length != 0 || endpoint.Fragment.Length != 0)
            throw new ArgumentException("Enter a loopback HTTP server origin.");
        this.endpoint = endpoint;
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(endpoint.GetLeftPart(UriPartial.Authority))));
        var directory = Path.Combine(DataRoot,
            "AgentSync", "v2", key);
        Directory.CreateDirectory(directory);
        identityPath = Path.Combine(directory, "identity.dpapi");
        if (File.Exists(identityPath))
        {
            identity = JsonSerializer.Deserialize<Identity>(DesktopSecretFile.Read(identityPath))
                ?? throw new IOException("Invalid Desktop identity. Resolve it before registering again.");
        }
        else
        {
            identity = new(Guid.NewGuid().ToString("N"), null, null);
            DesktopSecretFile.Write(identityPath, JsonSerializer.SerializeToUtf8Bytes(identity), replace: false);
        }
    }

    internal async Task EnsureRegisteredAsync(CancellationToken cancellationToken)
    {
        if (Registered) return;
        var database = Path.Combine(DataRoot,
            "LocalMcpTest", "events.sqlite3");
        if (!File.Exists(database)) throw new IOException("Start the local AgentSync server first.");
        var script = Path.Combine(AppContext.BaseDirectory, "Server", "orchestrator.py");
        if (!File.Exists(script)) throw new IOException("The bundled workflow server file is missing.");

        // Save the credential before provisioning so a retry can recover the same client.
        if (identity.Token is null)
        {
            var pending = identity with { Token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)) };
            DesktopSecretFile.Write(identityPath, JsonSerializer.SerializeToUtf8Bytes(pending));
            identity = pending;
        }

        var start = new ProcessStartInfo("py")
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (var argument in new[] { "-3", script, "--db", database, "provision-desktop" })
            start.ArgumentList.Add(argument);
        start.Environment["PYTHONDONTWRITEBYTECODE"] = "1";
        using var process = Process.Start(start) ?? throw new IOException("Could not start local workflow setup.");
        var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var errors = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new
        {
            installationId = identity.InstallationId, token = identity.Token
        }));
        process.StandardInput.Close();
        await process.WaitForExitAsync(cancellationToken);
        await errors;
        var reply = await output;
        if (process.ExitCode != 0) throw new IOException("Local workflow setup failed.");
        using var document = JsonDocument.Parse(reply);
        var updated = identity with { ClientId = RequiredString(document.RootElement, "clientId") };
        DesktopSecretFile.Write(identityPath, JsonSerializer.SerializeToUtf8Bytes(updated));
        identity = updated;
    }

    internal Task<JsonElement> HeartbeatAsync(CancellationToken ct) => CallAsync("heartbeat", new { }, ct);
    internal Task<JsonElement> ReportDetectorsAsync(CommonChatObservation observation, CancellationToken ct) =>
        CallAsync("detector_status", new { observation.activity, observation.composer, observation.prompt, observation.detectors }, ct);
    internal Task<JsonElement> WorkflowsAsync(CancellationToken ct) => CallAsync("workflows", new { }, ct);
    internal Task<JsonElement> StatusAsync(string workflowId, CancellationToken ct) =>
        CallAsync("status", new { workflowId }, ct);
    internal Task<JsonElement> CommandsAsync(CancellationToken ct, bool includeAcknowledged = false) =>
        CallAsync("commands", new { limit = 10, includeAcknowledged }, ct);
    internal Task<JsonElement> ActiveTaskAsync(string workflowId, CancellationToken ct) =>
        CallAsync("active_task", new { workflowId }, ct);
    internal Task<JsonElement> SummaryAsync(string workflowId, CancellationToken ct) =>
        CallAsync("summary", new { workflowId }, ct);
    internal sealed record PendingServerTest(string idempotencyKey, string installationId, object todo,
        string repository, string baseBranch, string chromeProfile);
    private string ServerTestPath => Path.Combine(JournalDirectory, "server-test-pending.dpapi");
    private string LastServerTestPath => Path.Combine(JournalDirectory, "server-test-latest.dpapi");
    internal bool HasPendingServerTest => File.Exists(ServerTestPath);
    internal string? ReadLastServerTest() => File.Exists(LastServerTestPath)
        ? Encoding.UTF8.GetString(DesktopSecretFile.Read(LastServerTestPath)) : null;
    internal async Task<JsonElement> StartServerTestAsync(string installationId, string name, string content,
        string repository, string baseBranch, string chromeProfile, CancellationToken ct)
    {
        if (HasPendingServerTest) throw new InvalidOperationException("Resolve the previous server test request before starting another.");
        if (string.IsNullOrWhiteSpace(installationId) || installationId.Length > 200 ||
            string.IsNullOrWhiteSpace(name) || name.Length > 260 || string.IsNullOrWhiteSpace(content) || content.Length > 300000 ||
            string.IsNullOrWhiteSpace(repository) || repository.Length > 500 || string.IsNullOrWhiteSpace(baseBranch) || baseBranch.Length > 200 ||
            string.IsNullOrWhiteSpace(chromeProfile) || chromeProfile.Length > 120)
            throw new ArgumentException("Check the selected installation, profile, repository, branch and TODO.");
        var pending = new PendingServerTest(Guid.NewGuid().ToString("N"), installationId, new { name, content }, repository, baseBranch, chromeProfile);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(pending);
        if (bytes.Length > 300 * 1024) throw new ArgumentException("The encoded TODO request exceeds the server limit.");
        DesktopSecretFile.Write(ServerTestPath, bytes, replace: false);
        return await RetryServerTestAsync(ct);
    }
    internal async Task<JsonElement> RetryServerTestAsync(CancellationToken ct)
    {
        if (!HasPendingServerTest) throw new InvalidOperationException("No pending server test request.");
        using var request = JsonDocument.Parse(DesktopSecretFile.Read(ServerTestPath));
        var result = await CallAsync("start_server_test", request.RootElement, ct);
        var workflowId = RequiredString(result, "workflowId");
        DesktopSecretFile.Write(LastServerTestPath, Encoding.UTF8.GetBytes(workflowId));
        File.Delete(ServerTestPath);
        return result;
    }
    internal Task<JsonElement> ReadRecordAsync(string workflowId, string kind, string reference, int offset, CancellationToken ct) =>
        CallAsync("read_record", new { workflowId, kind, @ref = reference, offset, limit = 4096 }, ct);

    private string ControlPath(string workflowId) => Path.Combine(Path.GetDirectoryName(identityPath)!,
        "control-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(workflowId))) + ".dpapi");

    internal PendingControl? ReadPendingControl(string workflowId)
    {
        var path = ControlPath(workflowId);
        if (!File.Exists(path)) return null;
        var pending = JsonSerializer.Deserialize<PendingControl>(DesktopSecretFile.Read(path))
            ?? throw new IOException("Invalid pending control journal.");
        if (pending.WorkflowId != workflowId) throw new IOException("Pending control correlation mismatch.");
        return pending;
    }

    // Save the immutable request before network I/O. Only explicit reconciliation retries it,
    // using the original key and version, even after a process restart.
    internal async Task<JsonElement> ControlAsync(string workflowId, string action, long expectedVersion, CancellationToken ct)
    {
        if (action is not ("PAUSE" or "RESUME" or "STOP" or "RECOVER") || expectedVersion < 0)
            throw new ArgumentException("Invalid v2 control.");
        if (ReadPendingControl(workflowId) is not null)
            throw new InvalidOperationException("Reconcile the prior control before issuing another.");
        var pending = new PendingControl(workflowId, action, expectedVersion, Guid.NewGuid().ToString("N"));
        DesktopSecretFile.Write(ControlPath(workflowId), JsonSerializer.SerializeToUtf8Bytes(pending), replace: false);
        return await RetryControlAsync(workflowId, ct);
    }

    internal async Task<JsonElement> RetryControlAsync(string workflowId, CancellationToken ct)
    {
        var pending = ReadPendingControl(workflowId) ?? throw new InvalidOperationException("No pending control.");
        var result = await CallAsync("control", new { workflowId = pending.WorkflowId, action = pending.Action,
            expectedVersion = pending.ExpectedVersion, idempotencyKey = pending.IdempotencyKey }, ct);
        File.Delete(ControlPath(workflowId));
        return result;
    }

    internal async Task<JsonElement> CallAsync(string operation, object arguments, CancellationToken ct, bool authenticated = true)
    {
        if (!operation.All(c => char.IsAsciiLetterLower(c) || c == '_') || operation.Length == 0)
            throw new ArgumentException("Invalid operation.");
        if (authenticated && !Registered) throw new InvalidOperationException("Desktop workflow setup has not completed.");
        var body = JsonSerializer.SerializeToUtf8Bytes(arguments);
        if (body.Length > 300 * 1024) throw new InvalidOperationException("Request exceeds the proposed v2 limit.");
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(endpoint, "/api/v2/" + operation));
        request.Content = new ByteArrayContent(body);
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        if (authenticated) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", identity.Token);
        using var response = await http.SendAsync(request, ct);
        // Do not surface arbitrary remote error bodies, credentials or prompts in the dashboard.
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"v2 {operation}: HTTP {(int)response.StatusCode}. Refresh and reconcile before retrying a mutation.");
        using var doc = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));
        var value = doc.RootElement;
        if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty("ok", out var ok) || ok.ValueKind != JsonValueKind.True)
            throw new IOException($"v2 {operation}: response not accepted. Reconcile before retry.");
        return value.Clone();
    }

    internal static string RequiredString(JsonElement value, string field) =>
        value.TryGetProperty(field, out var v) && v.ValueKind == JsonValueKind.String &&
        !string.IsNullOrWhiteSpace(v.GetString()) ? v.GetString()! : throw new IOException($"Missing v2 field: {field}.");

    public void Dispose() => http.Dispose();
}

// Windows current-user DPAPI. No plaintext credential or journal file; no token in prompts or logs.
internal static class DesktopSecretFile
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Blob { internal int Size; internal IntPtr Data; }
    [DllImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptProtectData(ref Blob input, string? description, IntPtr entropy,
        IntPtr reserved, IntPtr prompt, int flags, out Blob output);
    [DllImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptUnprotectData(ref Blob input, IntPtr description, IntPtr entropy,
        IntPtr reserved, IntPtr prompt, int flags, out Blob output);
    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);

    private static byte[] Transform(byte[] source, bool protect)
    {
        var input = new Blob { Size = source.Length, Data = Marshal.AllocHGlobal(source.Length) };
        Blob output = default;
        try
        {
            Marshal.Copy(source, 0, input.Data, source.Length);
            var ok = protect
                ? CryptProtectData(ref input, null, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 1, out output)
                : CryptUnprotectData(ref input, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 1, out output);
            if (!ok) throw new CryptographicException("Windows could not access the Desktop identity or journal.");
            var result = new byte[output.Size];
            Marshal.Copy(output.Data, result, 0, output.Size);
            return result;
        }
        finally
        {
            for (var i = 0; i < input.Size; i++) Marshal.WriteByte(input.Data, i, 0);
            Marshal.FreeHGlobal(input.Data);
            if (output.Data != IntPtr.Zero)
            {
                for (var i = 0; i < output.Size; i++) Marshal.WriteByte(output.Data, i, 0);
                LocalFree(output.Data);
            }
        }
    }

    internal static byte[] Read(string path) => Transform(File.ReadAllBytes(path), false);
    internal static void Write(string path, byte[] bytes, bool replace = true)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                file.Write(Transform(bytes, true));
                file.Flush(flushToDisk: true);
            }
            File.Move(temp, path, overwrite: replace);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
