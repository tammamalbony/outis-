using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace AgentSync.Desktop;

public partial class MainWindow
{
    private enum SignalTone { Neutral, Positive, Warning, Error }

    private readonly Dictionary<string, (Ellipse Dot, TextBlock Value)> indicators = [];
    private readonly Dictionary<string, TextBlock> dashboardSignals = [];
    private readonly DispatcherTimer statusTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    private bool refreshingControls;
    private bool refreshingConnections;
    private bool statusClosed;
    private Button startLocalServerButton = null!;
    private Button openChatGptButton = null!;

    private void InitializeLiveStatus()
    {
        LiveIndicators.Children.Add(Text("Live status", 18, Ink, true));
        AddStatusGroup("ChatGPT Desktop",
            ("Window", "\uE770"), ("Composer", "\uE8A5"), ("Voice", "\uE720"),
            ("Send arrow", "\uE724"), ("Stop", "\uE73B"), ("Attachments", "\uE723"));
        openChatGptButton = AddStatusAction(Action("Open ChatGPT", OpenChatGpt));
        AddStatusGroup("AgentSync connections",
            ("Local server", "\uE968"), ("MCP", "\uE774"), ("Extension", "\uE756"));
        startLocalServerButton = AddStatusAction(ServerAction("Start server", StartLocalServer));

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
            if (!await Task.Run(DesktopChat.LaunchIfClosed))
                return;

            Feedback.Text = "Opening ChatGPT Desktop…";
            for (var attempt = 0; attempt < 20 && !statusClosed; attempt++)
            {
                await Task.Delay(500);
                if (!await Task.Run(DesktopChat.HasWindow)) continue;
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
        StatusToggle.Content = visible ? "Hide status" : "Show status";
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
            var dot = new Ellipse { Width = 7, Height = 7, Fill = Muted, Margin = new Thickness(7, 0, 0, 0) };
            DockPanel.SetDock(dot, Dock.Right);
            row.Children.Add(dot);

            var badge = Glyph(icon, 13);
            badge.Foreground = Muted;
            badge.Width = 21;
            DockPanel.SetDock(badge, Dock.Left);
            row.Children.Add(badge);

            var value = Text("Checking…", 11, Muted);
            row.Children.Add(Stack(Text(label, 12, Ink, true), value));
            indicators[label] = (dot, value);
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
        var (dot, value) = indicators[name];
        var color = tone switch
        {
            SignalTone.Positive => ColorBrush("#18CB75"),
            SignalTone.Warning => ColorBrush("#EDBA66"),
            SignalTone.Error => ColorBrush("#FF8A80"),
            _ => Muted
        };
        dot.Fill = color;
        value.Foreground = color;
        value.Text = state;
        if (dashboardSignals.TryGetValue(name, out var metric))
        {
            metric.Text = state;
            metric.Foreground = color;
        }
    }

    private Border LiveMetric(string title, string signal)
    {
        var observation = indicators[signal].Value;
        return Metric(title, observation.Text, observation.Foreground, 20, signal: signal);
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
            var snapshot = await Task.Run(DesktopChat.Observe);
            if (statusClosed) return;
            openChatGptButton.Visibility = snapshot.Window == "Not found" ? Visibility.Visible : Visibility.Collapsed;
            var found = snapshot.Window == "Detected";
            SetSignal("Window", snapshot.Window, found ? SignalTone.Positive : SignalTone.Warning);
            foreach (var name in new[] { "Composer", "Voice", "Send arrow", "Stop", "Attachments" })
            {
                var state = snapshot.Controls.GetValueOrDefault(name) ?? "Unavailable";
                SetSignal(name, state, state switch
                {
                    "Visible" => SignalTone.Positive,
                    "Disabled" or "Multiple matches" => SignalTone.Warning,
                    _ => SignalTone.Neutral
                });
            }
        }
        finally { refreshingControls = false; }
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

            var paired = snapshot.TryGetProperty("paired", out var flag) && flag.ValueKind == System.Text.Json.JsonValueKind.True;
            var extensionHeartbeat = paired && IsFresh(ReadText(snapshot, "extension_heartbeat_at"), 90);
            var recent = paired && IsFresh(ReadText(snapshot, "extension_last_seen"), 15);
            SetSignal("Extension", extensionHeartbeat ? "Heartbeat detected" : recent ? "Recent contact · awaiting heartbeat" :
                paired ? "Paired · no recent heartbeat" : "Not paired",
                extensionHeartbeat || recent ? SignalTone.Positive : SignalTone.Warning);
            try { await serverConnection.DesktopHeartbeat(endpoint); }
            catch (Exception error) when (IsConnectionError(error)) { /* Reachability is independent of heartbeat support. */ }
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
        startLocalServerButton.Visibility = status == "Offline" ? Visibility.Visible : Visibility.Collapsed;
        SetSignal("Local server", status, SignalTone.Error);
        SetSignal("MCP", "Unverified", SignalTone.Neutral);
        SetSignal("Extension", "Unverified", SignalTone.Neutral);
    }
}
