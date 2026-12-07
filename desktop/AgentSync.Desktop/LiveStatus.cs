using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace AgentSync.Desktop;

public partial class MainWindow
{
    private enum SignalTone { Neutral, Positive, Warning, Error }

    private readonly Dictionary<string, (TextBlock Icon, TextBlock Value)> indicators = [];
    private Action<DesktopChatAdapter.DesktopSignals>? updateTestStatus;
    private readonly DispatcherTimer statusTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    private bool refreshingControls;
    private bool refreshingConnections;
    private bool statusClosed;
    private Button startLocalServerButton = null!;
    private Button openChatGptButton = null!;

    private void InitializeLiveStatus()
    {
        LiveIndicators.Children.Add(Text("Live status", 18, Ink, true));
        AddStatusGroup("Connections", ("ChatGPT Desktop", "\uE770"), ("Local server", "\uE968"),
            ("MCP", "\uE774"), ("Chrome extension", "\uE756"));
        openChatGptButton = AddStatusAction(Action("Open ChatGPT", OpenChatGpt));
        startLocalServerButton = AddStatusAction(ServerAction("Start server", StartLocalServer));
        AddStatusGroup("ChatGPT detectors", ("Workspace switcher", "\uE8AB"), ("Workspace", "\uE8AB"), ("Chat", "\uE8BD"), ("Activity", "\uE768"), ("Prompt", "\uE724"),
            ("Last message", "\uE724"), ("Last response", "\uE8F2"), ("Composer", "\uE8A5"),
            ("Voice", "\uE720"), ("Send arrow", "\uE724"), ("Stop", "\uE73B"), ("Attachments", "\uE723"));

        StatusToggle.Click += (_, _) =>
        {
            var show = LiveStatusPanel.Visibility != Visibility.Visible;
            SetStatusPanelVisible(show);
            if (show) RefreshLiveStatus();
        };
        SetStatusPanelVisible(true);
        statusTimer.Tick += (_, _) => RefreshLiveStatus();
        Loaded += (_, _) =>
        {
            statusTimer.Start();
            RefreshLiveStatus();
        };
        Closed += (_, _) =>
        {
            statusClosed = true;
            statusTimer.Stop();
        };
    }

    private Button AddStatusAction(Button button)
    {
        button.Visibility = Visibility.Collapsed;
        button.Margin = new Thickness(0, 4, 0, 0);
        LiveIndicators.Children.Add(button);
        return button;
    }

    private async void OpenChatGpt()
    {
        openChatGptButton.IsEnabled = false;
        try
        {
            if (!await Task.Run(DesktopChatAdapter.LaunchIfClosed))
                return;

            Feedback.Text = "Opening ChatGPT Desktop…";
            for (var attempt = 0; attempt < 20 && !statusClosed; attempt++)
            {
                await Task.Delay(500);
                if (!await Task.Run(DesktopChatAdapter.HasWindow)) continue;
                Feedback.Text = "ChatGPT Desktop is open.";
                break;
            }
            if (Feedback.Text == "Opening ChatGPT Desktop…")
                Feedback.Text = "ChatGPT did not open a detectable window. Check that the Windows app is installed.";
        }
        catch (System.ComponentModel.Win32Exception error)
        {
            Feedback.Text = $"Could not open ChatGPT Desktop: {error.Message}";
        }
        finally
        {
            openChatGptButton.IsEnabled = true;
            if (!statusClosed) await RefreshDesktopSignals();
        }
    }

    private void SetStatusPanelVisible(bool visible)
    {
        LiveStatusPanel.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        var label = visible ? "Hide live status" : "Show live status";
        StatusToggle.Content = DashboardIcon("\uE9D9", visible ? DashboardAccent : Muted, 17);
        ((TextBlock)StatusToggle.Content).Margin = new Thickness(0);
        StatusToggle.ToolTip = label;
        System.Windows.Automation.AutomationProperties.SetName(StatusToggle, label);
        MinWidth = visible ? 900 : 670;

    }

    private void AddStatusGroup(string name, params (string Label, string Icon)[] signals)
    {
        var title = Text(name, 12, Muted, true);
        title.Margin = new Thickness(0, 13, 0, 5);
        LiveIndicators.Children.Add(title);
        foreach (var (label, icon) in signals)
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 2) };

            var badge = Glyph(icon, 19);
            badge.Foreground = Muted;
            badge.Width = 30;
            DockPanel.SetDock(badge, Dock.Left);
            row.Children.Add(badge);

            var value = Text("Checking…", 11, Muted);
            row.Children.Add(Stack(Text(label, 12, Ink, true), value));
            indicators[label] = (badge, value);
            LiveIndicators.Children.Add(new Border
            {
                Background = ColorBrush("#202020"),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(6, 3, 7, 3),
                Margin = new Thickness(0, 0, 0, 3),
                Child = row
            });
        }
    }

    private void SetSignal(string name, string state, SignalTone tone)
    {
        var (icon, value) = indicators[name];
        var color = tone switch
        {
            SignalTone.Positive => ColorBrush("#18CB75"),
            SignalTone.Warning => ColorBrush("#EDBA66"),
            SignalTone.Error => ColorBrush("#FF8A80"),
            _ => Muted
        };
        icon.Foreground = color;
        value.Foreground = color;
        value.Text = state;
    }

    private async void RefreshLiveStatus()
    {
        if (statusClosed) return;
        await Task.WhenAll(RefreshDesktopSignals(), RefreshConnectionSignals());
    }

    private async Task RefreshDesktopSignals()
    {
        if (refreshingControls) return;
        refreshingControls = true;
        try
        {
            var snapshot = await Task.Run(DesktopChatAdapter.Observe);
            if (statusClosed) return;
            openChatGptButton.Visibility = (snapshot.Window == "Not found" || snapshot.Window.StartsWith("Codex detected", StringComparison.Ordinal)) ? Visibility.Visible : Visibility.Collapsed;
            var found = snapshot.Window == "Detected";
            SetSignal("ChatGPT Desktop", snapshot.Window, found ? SignalTone.Positive : SignalTone.Warning);
            SetSignal("Workspace switcher", snapshot.Controls.GetValueOrDefault("Workspace switcher", "Unavailable"),
                snapshot.Controls.GetValueOrDefault("Workspace switcher") == "Visible" ? SignalTone.Positive : SignalTone.Warning);
            SetSignal("Workspace", snapshot.Workspace, snapshot.Workspace == "Unknown" ? SignalTone.Warning : SignalTone.Positive);
            var conversation = snapshot.Conversation;
            var common = DesktopChatObservation.FromSignals(snapshot, await Task.Run(DesktopChatAdapter.ReadCurrentComposer));
            var chatState = conversation is null ? "Unavailable" : conversation.IsNew ? "New chat" :
                conversation.HasTurnMarkers || conversation.NewChatEvidence == "Saved chat actions are visible" ? "Existing chat" : "Unknown";
            SetSignal("Chat", chatState, chatState is "New chat" or "Existing chat" ? SignalTone.Positive : SignalTone.Warning);
            SetSignal("Activity", common.activity, common.activity == "UNKNOWN" ? SignalTone.Warning : SignalTone.Positive);
            SetSignal("Prompt", common.prompt, common.prompt == "UNKNOWN" ? SignalTone.Neutral : SignalTone.Positive);
            SetSignal("Composer", common.composer, common.composer == "UNKNOWN" ? SignalTone.Warning : SignalTone.Positive);
            SetSignal("Last message", TurnPreview(common.lastMessage, common.chat == "NEW"),
                !string.IsNullOrWhiteSpace(common.lastMessage) ? SignalTone.Positive : SignalTone.Neutral);
            SetSignal("Last response", TurnPreview(common.lastResponse, common.chat == "NEW"),
                !string.IsNullOrWhiteSpace(common.lastResponse) ? SignalTone.Positive : SignalTone.Neutral);
            foreach (var name in new[] { "Voice", "Send arrow", "Stop", "Attachments" })
            {
                var detail = snapshot.Controls.GetValueOrDefault(name) ?? "Unavailable";
                SetSignal(name, detail, detail == "Visible" ? SignalTone.Positive :
                    detail is "Disabled" or "Multiple matches" ? SignalTone.Warning : SignalTone.Neutral);
            }
            updateTestOptions?.Invoke(snapshot);
            updateTestStatus?.Invoke(snapshot);
        }
        finally { refreshingControls = false; }
    }

    private static string TurnPreview(string? value, bool newChat)
    {
        if (string.IsNullOrWhiteSpace(value)) return newChat ? "None yet" : "Not detected";
        var text = string.Join(" ", value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return text.Length <= 100 ? text : text[..100] + "…";
    }

    private async Task RefreshConnectionSignals()
    {
        if (refreshingConnections) return;
        refreshingConnections = true;
        string endpointText = serverEndpoint;
        try
        {
            var nonce = Guid.NewGuid().ToString("N");
            var endpoint = ServerEndpoint();
            var snapshot = await serverConnection.Status(endpoint, nonce);
            if (statusClosed || endpointText != serverEndpoint) return;
            if (ReadText(snapshot, "name") != ServerConnection.Name || ReadText(snapshot, "nonce") != nonce)
            {
                SetUnavailableConnections("Identity unverified");
                return;
            }

            startLocalServerButton.Visibility = Visibility.Collapsed;
            SetSignal("Local server", "Reachable", SignalTone.Positive);
            var heartbeat = IsFresh(ReadText(snapshot, "mcp_last_seen"), 15);
            SetSignal("MCP", heartbeat ? "Heartbeat detected" : "No recent heartbeat", heartbeat ? SignalTone.Positive : SignalTone.Warning);

            try { await serverConnection.DesktopHeartbeat(endpoint); }
            catch (Exception error) when (IsConnectionError(error)) { /* Reachability is independent of heartbeat support. */ }
            if (!await RefreshExtensionRegistrations(endpoint) && !statusClosed && endpointText == serverEndpoint)
            {
                var paired = snapshot.TryGetProperty("paired", out var flag) && flag.ValueKind == System.Text.Json.JsonValueKind.True;
                var extensionHeartbeat = paired && IsFresh(ReadText(snapshot, "extension_heartbeat_at"), 90);
                var recent = paired && IsFresh(ReadText(snapshot, "extension_last_seen"), 15);
                SetSignal("Chrome extension", extensionHeartbeat ? "Heartbeat detected" : recent ? "Recent contact · awaiting heartbeat" :
                    paired ? "Paired · no recent heartbeat" : "Not paired",
                    extensionHeartbeat || recent ? SignalTone.Positive : SignalTone.Warning);
            }
        }
        catch (Exception error) when (IsConnectionError(error))
        {
            if (statusClosed || endpointText != serverEndpoint) return;
            var detail = error switch
            {
                HttpRequestException { InnerException: System.Net.Sockets.SocketException { SocketErrorCode: System.Net.Sockets.SocketError.ConnectionRefused } } => "Offline",
                HttpRequestException { StatusCode: System.Net.HttpStatusCode.NotFound } => "Diagnostics unavailable",
                TaskCanceledException => "Timed out",
                _ => "Unavailable"
            };
            SetUnavailableConnections(detail);
        }
        finally { refreshingConnections = false; }
    }

    private void SetUnavailableConnections(string status)
    {
        if (current == "Server" && extensionConnections is { } view)
            view.Content = Text("Extension connections unavailable.", 13, Muted);
        startLocalServerButton.Visibility = status == "Offline" ? Visibility.Visible : Visibility.Collapsed;
        SetSignal("Local server", status, SignalTone.Error);
        SetSignal("MCP", "Unverified", SignalTone.Neutral);
        SetSignal("Chrome extension", "Unverified", SignalTone.Neutral);
    }
}
