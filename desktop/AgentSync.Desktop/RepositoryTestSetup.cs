using System.IO;
using System.Text.Json;

namespace AgentSync.Desktop;

public partial class MainWindow
{
    private async Task RunRepositoryTestSetup(Uri endpoint, string batch, string title, string instructions, Action<string> report)
    {
        const string acknowledgment = "AGENTSYNC READY A0";
        var initialization = $"This is the AgentSync repository integration test. Name this conversation exactly: {title}. " +
            $"Your agent ID is A0. Reply with only {acknowledgment}, then wait for instructions.";
        var cancellation = workflowShutdown.Token;
        var intentDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "AgentSync", "repository-test", DesktopPromptJournal.Fingerprint(endpoint + "\n" + batch));
        Directory.CreateDirectory(intentDirectory);
        var initialIntent = Path.Combine(intentDirectory, "initialize.intent");
        var registered = Path.Combine(intentDirectory, "registered");
        var instructionIntent = Path.Combine(intentDirectory, "instructions.intent");

        async Task RequireCheck(Func<(bool Ready, string Result)> check, int seconds, string message)
        {
            report(message);
            var checkedState = await DesktopChatService.Check(check, TimeSpan.FromSeconds(seconds),
                TimeSpan.FromMilliseconds(750), null, cancellation);
            cancellation.ThrowIfCancellationRequested();
            if (checkedState is not { Ready: true }) throw new IOException(checkedState?.Result ?? message);
        }

        bool HasInitialization(DesktopChatAdapter.DesktopSignals snapshot) =>
            DesktopChatAdapter.DraftMatches(snapshot.Conversation?.LastMessage, initialization) &&
            DesktopChatAdapter.DraftMatches(snapshot.Conversation?.LastResponse, acknowledgment);

        if (endpoint != ServerEndpoint()) throw new IOException("The server address changed. Refresh the queue.");
        var pending = await serverConnection.PendingDesktopChats(endpoint);
        var isPending = pending.GetProperty("commands").EnumerateArray().Any(command =>
            ReadText(command, "batch_id") == batch && ReadText(command, "agent_id") == "A0" && ReadText(command, "name") == title);
        if (!isPending && !File.Exists(registered))
            throw new IOException("This A0 chat is no longer pending. Refresh the queue.");

        var snapshot = await Task.Run(DesktopChatAdapter.Observe, cancellation);
        if (!isPending && snapshot.Conversation?.Title == title &&
            DesktopChatAdapter.DraftMatches(snapshot.Conversation.LastMessage, instructions))
        {
            report("A0 initialization and instruction delivery are already confirmed.");
            return;
        }

        if (!DesktopChatAdapter.DraftMatches(snapshot.Conversation?.LastMessage, initialization))
        {
            if (!isPending || File.Exists(initialIntent))
                throw new IOException("Initialization was already attempted. Reopen the chat containing this run's prompt before retrying.");
            if (snapshot.Conversation?.Title == title && !snapshot.Conversation.IsNew)
                throw new IOException("The named chat has a different transcript. Inspect it or use the manual queue controls.");

            var composer = await Task.Run(DesktopChatAdapter.ReadCurrentComposer, cancellation);
            if (snapshot.Window != "Detected" || snapshot.Controls.GetValueOrDefault("Stop") != "Not detected" ||
                !composer.Supported || (composer.Detail != "" && !DesktopChatAdapter.DraftMatches(composer.Detail, initialization)))
                throw new IOException("ChatGPT is busy or the composer contains a different draft. Return to an idle chat and retry.");

            if (!DesktopChatService.IsFreshConversation(snapshot.Conversation))
            {
                if (composer.Detail != "")
                    throw new IOException("The active chat contains a draft. Open a fresh chat before retrying.");
                report("Opening a fresh chat for this repository test.");
                var opened = await Task.Run(DesktopChatAdapter.OpenNewChat, cancellation);
                if (!opened.StartsWith("New Chat requested", StringComparison.Ordinal)) throw new IOException(opened);
            }
            if (!DesktopChatAdapter.DraftMatches(composer.Detail, initialization))
                await RequireCheck(() => DesktopChatService.CheckNewView(requireKnownWorkspace: false), 10,
                    "Verifying the new chat and empty composer.");
            await SendRepositoryTestPrompt(initialization, initialIntent, current =>
                DesktopChatService.IsFreshConversation(current.Conversation), report, cancellation);
        }

        await RequireCheck(() =>
        {
            var current = DesktopChatAdapter.Observe();
            if (current.Controls.GetValueOrDefault("Stop") != "Not detected" || !HasInitialization(current))
                return (false, $"Waiting for the exact initialization prompt and reply {acknowledgment}.");
            return current.Conversation?.Title == title ? (true, "A0 chat verified.") :
                (false, $"The A0 reply is verified. Rename this chat exactly to {title}, then retry Auto-run A0 setup.");
        }, 60, "Waiting for the A0 reply and exact chat title.");

        if (endpoint != ServerEndpoint() || cancellation.IsCancellationRequested)
            throw new IOException("The Desktop connection changed. Refresh the queue.");
        if (isPending)
        {
            var registration = await serverConnection.ConfirmDesktopChat(endpoint, batch, "A0", title);
            if (!registration.TryGetProperty("recorded", out var recorded) || recorded.ValueKind != JsonValueKind.True)
                throw new IOException("The server did not record A0 initialization.");
            using (File.Open(registered, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None)) { }
        }

        if (!File.Exists(instructionIntent))
            await SendRepositoryTestPrompt(instructions, instructionIntent,
                current => current.Conversation?.Title == title && HasInitialization(current), report, cancellation);
        await RequireCheck(() =>
        {
            var current = DesktopChatAdapter.ReadCurrentConversation();
            return (current?.Title == title && DesktopChatAdapter.DraftMatches(current.LastMessage, instructions),
                "Could not confirm delivery of the A0 test instructions. Check the active A0 chat before sending anything again.");
        }, 10, "Verifying that ChatGPT received the A0 test instructions.");
        report("A0 initialization recorded and test instructions submitted. The extension is tracking the run.");
    }

    private static async Task SendRepositoryTestPrompt(string prompt, string intent, Func<DesktopChatAdapter.DesktopSignals, bool> matches,
        Action<string> report, CancellationToken cancellation)
    {
        report("Entering and verifying the exact A0 prompt.");
        await Task.Run(() =>
        {
            bool CheckTarget()
            {
                var current = DesktopChatAdapter.Observe();
                return current.Window == "Detected" && current.Controls.GetValueOrDefault("Stop") == "Not detected" && matches(current);
            }

            cancellation.ThrowIfCancellationRequested();
            if (!CheckTarget()) throw new IOException("The verified chat is no longer active and idle.");
            if (!DesktopChatAdapter.EditDraft(prompt, clear: false).Supported)
                throw new IOException("The exact A0 draft could not be entered and verified.");
            var draft = DesktopChatAdapter.ReadCurrentComposer();
            if (!CheckTarget() || !draft.Supported || !DesktopChatAdapter.DraftMatches(draft.Detail, prompt))
                throw new IOException("The chat or draft changed before Send.");
            cancellation.ThrowIfCancellationRequested();
            using (File.Open(intent, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
            var sent = DesktopChatAdapter.SendDraft(prompt);
            if (!sent.Supported)
                throw new IOException("Send was attempted and is uncertain. Inspect the A0 chat before resuming.");
        }, cancellation);
    }
}
