using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

namespace AgentSync.Desktop;

public partial class MainWindow
{
    private readonly ServerConnection serverConnection = new();
    private readonly List<string[]> serverReport = [];
    private string serverTab = "Overview";
    private string desktopLink = "Not checked";
    private string serverLink = "Not checked";
    private string extensionLink = "Not checked";
    private string serverPairing = "";
    private string? currentPairingCode;
    private string mcpStatus = "MCP heartbeat not checked";
    private DateTimeOffset? serverChecked;
    private bool serverBusy;
    private IReadOnlyList<ChromeProfile> chromeProfiles = [];
    private bool chromeProfilesScanned;
    private ContentControl? extensionConnections;

    private void ServerPage()
    {
        extensionConnections = null;
        var tabs = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0) };
        foreach (var name in new[] { "Overview", "Connections", "Workflow test", "Reports" })
        {
            var tab = Action(name, () => { serverTab = name; Show("Server"); }, name == serverTab);
            tab.Margin = new Thickness(0, 0, 8, 0);
            tabs.Children.Add(tab);
        }
        Page.Children.Add(tabs);
        switch (serverTab)
        {
            case "Overview":
                var diagram = new System.Windows.Controls.Primitives.UniformGrid { Columns = 5 };
                diagram.Children.Add(LinkNode("AgentSync Desktop", desktopLink));
                diagram.Children.Add(LinkArrow());
                diagram.Children.Add(LinkNode("AgentSync Server", serverLink));
                diagram.Children.Add(LinkArrow());
                diagram.Children.Add(LinkNode("AgentSync Extension", extensionLink));
                var checkedLabel = serverChecked is { } time ? $"Last checked {time.ToLocalTime():g}" : "Select Check readiness in Connections to test the components.";
                Section(ServerConnection.Name, Stack(diagram, Text(mcpStatus, 13, Muted), Text(checkedLabel, 13, Muted)),
                    ServerAction("Refresh status", async () => await CheckServer(false)));
                var info = Text($"{serverEndpoint}\n{(serverConnection.OwnsServer ? "Started from this window" : "No server process owned by this window")}", 14, Muted);
                var stopServer = ServerAction("Stop server", async () =>
                {
                    await serverConnection.Stop(ServerEndpoint());
                    await CheckServer(false);
                });
                stopServer.IsEnabled = !serverBusy && (serverConnection.OwnsServer || serverLink == "Reachable");
                Section("Server control", info,
                    ServerAction("Start server", StartLocalServer, true), stopServer);
                break;
            case "Connections":
                extensionConnections = new ContentControl
                {
                    Content = Text("Checking extension connections…", 13, Muted),
                    HorizontalContentAlignment = HorizontalAlignment.Stretch
                };
                Section("Extension connections", extensionConnections);
                Section("One-click readiness",
                    Text("Keep Chrome open with AgentSync paired. This checks the local server, the Chrome extension, the Desktop connection, and the bundled MCP plugin. See Reports for the result of each check.", 14, Muted),
                    ServerAction("Check readiness", () => CheckServer(true), true));
                var copyCode = Action("Copy code", () => Copy(currentPairingCode!, "Pairing code copied."));
                copyCode.IsEnabled = currentPairingCode is not null;
                Section("Pair the extension", Text(string.IsNullOrEmpty(serverPairing)
                    ? "Get a one-time code, then paste it into the AgentSync extension’s Local MCP panel."
                    : serverPairing, 14, Ink),
                    ServerAction("Get pairing code", () => GetPairing(rotate: false)),
                    ServerAction("New code", () => GetPairing(rotate: true)), copyCode);
                var profileSummary = !chromeProfilesScanned
                    ? "Scan Chrome’s local profiles to find every profile with AgentSync installed."
                    : chromeProfiles.Count == 0
                        ? "No Chrome profiles were found in the standard Chrome user-data folder."
                        : $"Found {chromeProfiles.Count(profile => profile.HasAgentSync)} profile(s) with AgentSync across {chromeProfiles.Count} Chrome profile(s).";
                Section("Chrome profiles", Stack(Text(profileSummary, 14, Muted),
                    Text("Profile discovery checks Chrome’s standard local profile folders.", 12, Muted),
                    chromeProfiles.Count == 0 ? Text(chromeProfilesScanned ? "No profiles detected." : "Profiles have not been scanned yet.", 13, Muted)
                    : Table(["Profile", "Folder", "AgentSync", "Extension ID"], chromeProfiles.Select(profile =>
                        new[] { profile.Name, profile.Directory, profile.HasAgentSync ? "Installed" : "Not found", profile.ExtensionId ?? "—" }))),
                    ServerAction("Scan Chrome profiles", async () =>
                    {
                        chromeProfiles = await Task.Run(ChromeProfileDiscovery.FindProfiles);
                        chromeProfilesScanned = true;
                        Feedback.Text = $"Chrome profile scan complete · {chromeProfiles.Count(profile => profile.HasAgentSync)} AgentSync profile(s) found.";
                    }));
                break;
            case "Workflow test":
                ShowServerWorkflowTest();
                ShowWorkflowDashboard();
                break;
            case "Reports":
                Section("Connection report", serverReport.Count == 0
                    ? Text("Check readiness or refresh the status to generate a report.", 14, Muted)
                    : Table(["Step", "Result", "Details"], serverReport),
                    Action("Copy report", () => Copy(
                        $"{ServerConnection.Name} · {serverEndpoint}\n" +
                        string.Join(Environment.NewLine, serverReport.Select(row => string.Join(" | ", row))),
                        "Connection report copied.")));
                break;
        }
    }

    private static StackPanel LinkNode(string title, string status)
    {
        var color = status is "Connected" or "Reachable" ? ColorBrush("#00C566")
            : status is "Offline" or "No acknowledgement" ? ColorBrush("#FF8A80") : Muted;
        var node = Stack(Text(title, 14, Ink, true), Text(status, 13, color));
        node.Margin = new Thickness(0, 7, 0, 10);
        return node;
    }

    private static TextBlock LinkArrow() => new()
    {
        Text = "↔", FontSize = 20, Foreground = Accent,
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
    };

    private async Task StartLocalServer()
    {
        var endpoint = ServerEndpoint();
        try
        {
            await serverConnection.Status(endpoint, Guid.NewGuid().ToString("N"));
        }
        catch (HttpRequestException error) when (error.StatusCode is null && error.InnerException is System.Net.Sockets.SocketException)
        {
            serverConnection.Start(endpoint);
            for (var attempt = 0; attempt < 12 && serverConnection.OwnsServer; attempt++)
            {
                await Task.Delay(250);
                try
                {
                    await serverConnection.Status(endpoint, Guid.NewGuid().ToString("N"));
                    break;
                }
                catch (HttpRequestException startup) when (startup.InnerException is System.Net.Sockets.SocketException) { }
            }
        }
        await CheckServer(false);
    }

    private Button ServerAction(string caption, Func<Task> action, bool primary = false)
    {
        var button = Action(caption, async () =>
        {
            if (serverBusy) return;
            serverBusy = true;
            startLocalServerButton.IsEnabled = false;
            RenderServer();
            try { await action(); }
            catch (Exception error) when (IsConnectionError(error))
            {
                Feedback.Text = DescribeError(error);
                AddServerStep(caption, "Failed", Feedback.Text);
            }
            finally
            {
                serverBusy = false;
                startLocalServerButton.IsEnabled = true;
                await RefreshConnectionSignals();
                RenderServer();
            }
        }, primary);
        button.IsEnabled = !serverBusy;
        return button;
    }

    private Uri ServerEndpoint()
    {
        if (!Uri.TryCreate(serverEndpoint, UriKind.Absolute, out var endpoint) || endpoint.Scheme != "http" ||
            (endpoint.Host != "127.0.0.1" && endpoint.Host != "localhost") || endpoint.UserInfo.Length != 0)
            throw new IOException("Set a local HTTP endpoint such as http://127.0.0.1:8765 in Settings.");
        return endpoint;
    }

    private async Task CheckServer(bool activeProbe)
    {
        serverReport.Clear();
        desktopLink = serverLink = "Checking";
        extensionLink = "Not checked";
        mcpStatus = "Checking MCP heartbeat";
        serverChecked = DateTimeOffset.Now;
        AddServerStep("1 · Send desktop request", "Started", serverEndpoint);
        Feedback.Text = "Checking the AgentSync server…";
        RenderServer();

        var nonce = Guid.NewGuid().ToString("N");
        var endpoint = ServerEndpoint();
        JsonElement status;
        try
        {
            status = await serverConnection.Status(endpoint, nonce);
            if (ReadText(status, "name") != ServerConnection.Name || ReadText(status, "nonce") != nonce)
                throw new IOException("The endpoint did not return the expected AgentSync server identity and request ID.");
        }
        catch (Exception error) when (IsConnectionError(error))
        {
            desktopLink = "Offline";
            serverLink = "Unverified";
            mcpStatus = "MCP heartbeat unavailable";
            var details = DescribeError(error);
            AddServerStep("2 · Verify server reply", "Failed", details);
            AddServerStep("3 · Check MCP heartbeat", "Skipped", "Resolve the desktop connection first.");
            AddServerStep("4 · Verify extension", "Skipped", "Resolve the desktop connection first.");
            Feedback.Text = details;
            if (activeProbe) serverTab = "Reports";
            return;
        }

        desktopLink = "Connected";
        serverLink = "Reachable";
        AddServerStep("2 · Verify server reply", "Passed", "Server name and unique request ID matched.");
        if (activeProbe)
        {
            try
            {
                var plugin = await serverConnection.CheckMcpPlugin(endpoint);
                var passed = plugin.TryGetProperty("passed", out var verified) && verified.ValueKind == JsonValueKind.True;
                mcpStatus = passed ? "MCP tool call passed" : "MCP tool call failed";
                AddServerStep("3 · Call bundled MCP plugin", passed ? "Passed" : "Failed",
                    ReadText(plugin, "detail") ?? "MCP response did not include probe details.");
            }
            catch (Exception error) when (IsConnectionError(error))
            {
                mcpStatus = "MCP tool call failed";
                AddServerStep("3 · Call bundled MCP plugin", "Failed", DescribeError(error));
            }
            var window = await Task.Run(DesktopChatAdapter.Observe);
            AddServerStep("Desktop · Detect ChatGPT window", window.Window == "Detected" ? "Passed" : "Failed",
                window.Window == "Detected" ? $"Desktop detected ChatGPT. Workspace: {window.Workspace}." :
                    $"ChatGPT window: {window.Window}. Open one ChatGPT Desktop window.");
        }
        else
        {
            var lastMcp = ReadText(status, "mcp_last_seen");
            mcpStatus = IsFresh(lastMcp, 15) ? "MCP heartbeat detected" : "MCP heartbeat unavailable";
            AddServerStep("3 · Read MCP heartbeat", "Observed", lastMcp ?? "No MCP heartbeat recorded.");
        }

        var lastExtension = ReadText(status, "extension_last_seen");
        if (!status.TryGetProperty("paired", out var paired) || paired.ValueKind != JsonValueKind.True)
        {
            extensionLink = "Not paired";
            AddServerStep("4 · Verify extension pairing", "Failed",
                "Get a pairing code in Connections and enter it in the AgentSync extension’s Local MCP panel.");
        }
        else if (!activeProbe)
        {
            extensionLink = IsFresh(lastExtension, 15) ? "Recently seen" : "Awaiting activity";
            AddServerStep("4 · Read extension activity", "Observed",
                lastExtension is null ? "Paired. No authenticated contact recorded." : $"Paired. Last contact {lastExtension}. Select Check readiness for a fresh acknowledgement.");
        }
        else
        {
            AddServerStep("4 · Verify extension pairing", "Passed", $"The server has an active pairing. Last contact {lastExtension ?? "unknown"}.");
            try
            {
                await serverConnection.Probe(endpoint, nonce);
                AddServerStep("5 · Queue diagnostic request", "Passed", "Request placed in the paired extension’s outbox.");
                extensionLink = "Waiting for reply";
                Feedback.Text = "Waiting up to 75 seconds for the paired Chrome extension…";
                RenderServer();
                var deadline = DateTimeOffset.UtcNow.AddSeconds(75);
                while (DateTimeOffset.UtcNow < deadline)
                {
                    await Task.Delay(500);
                    status = await serverConnection.Status(endpoint, nonce);
                    if (ReadText(status, "name") != ServerConnection.Name || ReadText(status, "nonce") != nonce)
                        throw new IOException("Readiness reply did not match the server identity and request ID.");
                    if (ReadText(status, "probe") != "acknowledged") continue;
                    extensionLink = "Connected";
                    break;
                }
                if (extensionLink == "Connected")
                    AddServerStep("6 · Verify acknowledgement", "Passed", "The paired extension acknowledged this exact diagnostic request.");
                else
                {
                    extensionLink = "No acknowledgement";
                    AddServerStep("6 · Verify acknowledgement", "Failed",
                        "No reply within 75 seconds. Check that Chrome is open, the extension is updated, and pairing is active.");
                }
            }
            catch (Exception error) when (IsConnectionError(error))
            {
                extensionLink = "Unverified";
                AddServerStep("Extension probe", "Failed", DescribeError(error));
            }
        }
        serverChecked = DateTimeOffset.Now;
        Feedback.Text = $"Desktop {desktopLink.ToLowerInvariant()} · Extension {extensionLink.ToLowerInvariant()}.";
        if (activeProbe)
        {
            var failed = serverReport.Count(step => step[1] == "Failed");
            Feedback.Text = failed == 0
                ? "Readiness passed: Desktop, server, extension, and bundled MCP replied."
                : $"Readiness did not pass. Review {failed} failed check(s) in Reports.";
            serverTab = "Reports";
        }
    }

    private async Task GetPairing(bool rotate)
    {
        var endpoint = ServerEndpoint();
        var health = await serverConnection.Status(endpoint, Guid.NewGuid().ToString("N"));
        if (ReadText(health, "name") != ServerConnection.Name)
            throw new IOException("The endpoint is not the expected AgentSync server.");
        var result = rotate ? await serverConnection.RotateCode(endpoint) : await serverConnection.PairingCode(endpoint);
        var code = ReadText(result, "code");
        currentPairingCode = code;
        serverPairing = string.IsNullOrEmpty(code)
            ? "There is no active pairing code. Select New code to generate one."
            : $"Pairing code  {code}";
        Feedback.Text = "Pairing status updated.";
    }

    private async Task<bool> RefreshExtensionRegistrations(Uri endpoint)
    {
        var view = current == "Server" ? extensionConnections : null;
        try
        {
            var result = await serverConnection.ExtensionRegistrations(endpoint);
            if (statusClosed || endpoint != ServerEndpoint()) return true;

            var registrations = result.GetProperty("extensions").EnumerateArray().ToArray();
            var paired = registrations.Where(row => row.GetProperty("active").GetBoolean()).ToArray();
            var connectedCount = paired.Count(IsExtensionConnected);
            SetSignal("Chrome extension", paired.Length == 0 ? "Not paired" :
                $"{connectedCount} of {paired.Length} connected",
                connectedCount > 0 ? SignalTone.Positive : SignalTone.Warning);

            if (view is null || current != "Server" || extensionConnections != view) return true;
            var buttons = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
            foreach (var row in paired)
            {
                var installation = ReadText(row, "installation_id");
                var pairedAt = ReadText(row, "paired_at");
                if (pairedAt is null) continue;
                var label = installation is null ? "legacy installation" : installation[..Math.Min(8, installation.Length)];
                var remove = Action($"Remove {label}", async () =>
                {
                    if (MessageBox.Show(this, $"Remove pairing for {installation ?? label}?", "Remove extension pairing",
                        MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
                    if (endpoint != ServerEndpoint()) return;
                    try
                    {
                        await serverConnection.RemoveExtensionRegistration(endpoint, installation, pairedAt);
                        Feedback.Text = $"Removed extension pairing for {label}.";
                    }
                    catch (Exception error) when (IsConnectionError(error))
                    {
                        Feedback.Text = $"Could not remove the pairing. {error.Message}";
                    }
                    await RefreshExtensionRegistrations(endpoint);
                });
                remove.Margin = new Thickness(0, 0, 6, 6);
                buttons.Children.Add(remove);
            }
            var rows = registrations.Select(row =>
                {
                    var lastSeen = ReadText(row, "last_seen");
                    var connected = IsExtensionConnected(row);
                    return new[]
                    {
                        ReadText(row, "installation_id") ?? "Legacy installation",
                        ReadText(row, "extension_id") ?? "—",
                        ReadText(row, "version") ?? "—",
                        !row.GetProperty("active").GetBoolean() ? "Unpaired" :
                            connected ? "Connected" : "Paired · no recent contact",
                        DateTimeOffset.TryParse(lastSeen, out var time) ? time.ToLocalTime().ToString("g") : "—"
                    };
                }).ToArray();
            view.Content = rows.Length == 0 ? Text("No extensions registered.", 13, Muted) :
                Stack(Table(["Installation", "Extension ID", "Version", "Status", "Last contact"], rows), buttons);
            return true;
        }
        catch (Exception error) when (IsConnectionError(error) || error is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            if (view is not null && current == "Server" && extensionConnections == view)
                view.Content = Text("Extension connections unavailable.", 13, Muted);
            return false;
        }
    }

    private static bool IsExtensionConnected(JsonElement row) =>
        IsFresh(ReadText(row, "heartbeat_at"), 90) || IsFresh(ReadText(row, "last_seen"), 15);

    private void RenderServer()
    {
        if (current == "Server") Show("Server", false);
    }

    private void AddServerStep(string name, string result, string detail) =>
        serverReport.Add([$"{DateTimeOffset.Now:HH:mm:ss} · {name}", result, detail]);

    private static bool IsFresh(string? value, int seconds) =>
        DateTimeOffset.TryParse(value, out var time) && (DateTimeOffset.UtcNow - time).TotalSeconds is >= 0 &&
        (DateTimeOffset.UtcNow - time).TotalSeconds < seconds;

    private static string? ReadText(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool IsConnectionError(Exception error) =>
        error is IOException or HttpRequestException or TaskCanceledException or System.ComponentModel.Win32Exception;

    private string DescribeError(Exception error) =>
        !serverConnection.OwnsServer && serverConnection.LastError is { } startup ? $"Server startup failed. {startup}" :
        error switch
        {
            TaskCanceledException => "The local server did not respond in time.",
            System.ComponentModel.Win32Exception => "The server could not start. Install Python 3 with the Windows Python launcher and retry.",
            HttpRequestException { InnerException: System.Net.Sockets.SocketException } =>
                $"Could not reach {serverEndpoint}. Start the server from Overview and check the endpoint in Settings.",
            _ => error.Message
        };
}
