using System.Diagnostics;

namespace AgentSync.Desktop;

internal static class DesktopChatService
{
    internal static bool IsCodexWorkspace(DesktopChatAdapter.DesktopSignals snapshot) =>
        snapshot.Window == "Detected" && snapshot.Workspace == "Codex";

    internal static bool IsChatWorkspace(DesktopChatAdapter.DesktopSignals snapshot) =>
        snapshot.Window == "Detected" &&
        (snapshot.Workspace == "ChatGPT" || snapshot.Workspace == "Unknown" && snapshot.Mode is ("Chat" or "Work"));

    internal static bool IsUsableWindow(DesktopChatAdapter.DesktopSignals snapshot, bool requireKnownWorkspace) =>
        requireKnownWorkspace ? IsChatWorkspace(snapshot) : snapshot.Window == "Detected";

    internal static (bool Ready, string Result) CheckNewView(bool requireKnownWorkspace = true)
    {
        var snapshot = DesktopChatAdapter.Observe();
        var check = CheckBlankComposer(snapshot.Conversation, DesktopChatAdapter.ReadComposerStatus());
        return EvaluateNewView(snapshot, check, requireKnownWorkspace);
    }

    internal static (bool Ready, string Result) EvaluateNewView(
        DesktopChatAdapter.DesktopSignals snapshot, (bool Ready, string Result) detailedCheck, bool requireKnownWorkspace = true)
    {
        var stop = snapshot.Controls.GetValueOrDefault("Stop") ?? "Unknown";
        var workspaceReady = IsUsableWindow(snapshot, requireKnownWorkspace);
        var ready = detailedCheck.Ready && workspaceReady && stop == "Not detected";
        return (ready, $"{detailedCheck.Result} Window: {snapshot.Window}. Workspace: {snapshot.Workspace}. Mode: {snapshot.Mode}. Stop: {stop}.");
    }

    internal static bool IsFreshConversation(DesktopChatAdapter.ConversationSnapshot? chat) =>
        chat is { IsNew: true, HasTurnMarkers: false, LastMessage: null, LastResponse: null };

    internal static (bool Ready, string Result) CheckBlankComposer(
        DesktopChatAdapter.ConversationSnapshot? snapshot, (bool Supported, string Detail) composer)
    {
        if (snapshot is null) return (false, "ChatGPT Desktop could not be read.");
        var messages = $"Last message: {(snapshot.LastMessage is null ? "none" : "present")}; " +
            $"last response: {(snapshot.LastResponse is null ? "none" : "present")}.";
        var details = $"View: {snapshot.NewChatEvidence}. {messages} Composer: {composer.Detail}";
        return (IsFreshConversation(snapshot) && composer.Supported, details);
    }

    internal static async Task Advance(
        Func<bool> hasRunnableStep, Func<CancellationToken, Task<bool>> runStep, CancellationToken cancellation)
    {
        while (!cancellation.IsCancellationRequested && hasRunnableStep())
            if (!await runStep(cancellation)) break;
    }

    internal static async Task<(bool Ready, string Result)?> Check(
        Func<(bool Ready, string Result)> check, TimeSpan budget, TimeSpan interval,
        Action<string>? waiting, CancellationToken cancellation)
    {
        var started = Stopwatch.StartNew();
        (bool Ready, string Result)? last = null;
        while (!cancellation.IsCancellationRequested)
        {
            var result = await Task.Run(check);
            last = result;
            if (result.Ready || started.Elapsed >= budget || cancellation.IsCancellationRequested)
                return result;

            waiting?.Invoke(result.Result);
            var remaining = budget - started.Elapsed;
            if (remaining <= TimeSpan.Zero) break;
            try { await Task.Delay(remaining < interval ? remaining : interval, cancellation); }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { break; }
        }
        // Keep the last completed observation in the report even if Stop interrupted a wait.
        return last;
    }
}
