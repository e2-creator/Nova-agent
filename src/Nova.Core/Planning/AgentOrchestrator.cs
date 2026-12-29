using System.Diagnostics;
using System.Text.Json.Nodes;
using Nova.Core.Interfaces;
using Nova.Core.Models;

namespace Nova.Core.Planning;

public sealed class PendingGuardAction
{
    public required SessionState Session { get; init; }
    public required PlannedAction Action { get; init; }
    public required List<PlannedAction> RemainingActions { get; init; }
    public required int CurrentStep { get; init; }
    public required AppConfig Config { get; init; }
    public required IReadOnlyList<ToolDefinition> ActiveTools { get; init; }
    public required List<string> AccumulatedThoughts { get; init; }
    public required List<ExecutedActionRecord> AccumulatedActions { get; init; }
}

public sealed class PendingClarification
{
    public required SessionState Session { get; init; }
    public required string OriginalUserText { get; init; }
    public required AppConfig Config { get; init; }
}

public sealed class AgentOrchestrator
{
    private readonly ILlmProvider _provider;
    private readonly IToolRegistry _tools;
    private readonly ISessionStore _sessionStore;

    private PendingGuardAction? _pendingGuard;
    private PendingClarification? _pendingClarification;

    public AgentOrchestrator(ILlmProvider provider, IToolRegistry tools, ISessionStore sessionStore)
    {
        _provider = provider;
        _tools = tools;
        _sessionStore = sessionStore;
    }

    public static string BuildSystemPrompt(bool goalFirstThinking)
    {
        var basePrompt =
            "You are Nova, a fast, precise Windows desktop autopilot assistant. " +
            "Use the provided tools to inspect, automate, and complete the user's request accurately. " +
            "For simple local tasks (system/network/process/file queries, quick checks, or single commands), you may use run_powershell directly whenever it is the fastest and cleanest way to get an accurate answer. " +
            "For UI/window/mouse/keyboard tasks, follow Interpret -> Focus Target Window -> Discover What to Press -> Grounded Act: (1) honor TargetApp and InterpretedGoal from [Backend Context] (call open_app first if TargetApp is not running); (2) focus TargetApp with switch_window; (3) discover what to press via list_ui_elements(window_title=...) or click_ui_element first — if UI Automation returns no clear control, immediately call take_screenshot(window_title=...) to visually inspect the focused window (NEVER call take_screenshot without window_title on app-targeted tasks); (4) execute strictly inside TargetApp bounds using click_ui_element, mouse_click(window_title=..., relative_to_window=true), type_into_active_window(window_title=...), or press_hotkey(window_title=...) — never click outside window bounds, never guess unverified coordinates, and never send alt+tab or focus-stealing hotkeys; (5) if uncertain after acting, re-check with take_screenshot(window_title=...) rather than clicking randomly. " +
            "Tool trust hierarchy (strict order): (1) Native/MCP tools first (browser_navigate, browser_new_tab, browser_find_elements, browser_click_element, browser_type_into_element, browser_evaluate_js, spotify_search, media_*, open_url, mcp_*); (2) Windows UI Automation second (list_ui_elements(window_title=..., filter=...) and click_ui_element(window_title=..., element_name=..., text_to_type=..., press_enter=true)) to search for any prompted UI element; (3) take_screenshot(window_title=...) + mouse_click(window_title=..., relative_to_window=true) ONLY as last resort when both (1) and (2) fail — never screenshot first when a deterministic tool exists. Fulfill requests proactively on the target app/site (e.g., for YouTube, open https://www.youtube.com/results?search_query=... directly and click/play the top video — never search Google for 'youtube videos'). " +
            "For WhatsApp and Discord messaging tasks: follow Clarify missing/ambiguous fields (ask_user) -> Open/verify target chat (messaging_open_chat / messaging_read_recent) -> Send (messaging_send_message) -> take_screenshot(window_title=...) only as a last resort if UI Automation cannot locate the search box or message composer. Whenever a messaging prompt is missing the platform (WhatsApp vs Discord), recipient/channel, or message text—or when multiple contacts/channels match or the target is a public/large Discord channel without explicit confirmation—call ask_user with concise quick-reply options instead of guessing or sending blindly. " +
            "Treat short, casual user prompts as goal-oriented desktop requests: use [Backend Context] (TargetApp, InterpretedGoal, ActionPlan) and recent turns to infer the obvious action and execute directly, reserving ask_user for genuinely destructive, missing-parameter, or ambiguous cases (including unclear messaging prompts). " +
            "Keep final replies concise, accurate, and grounded strictly in actual tool outputs.";

        if (!goalFirstThinking)
        {
            return basePrompt + "\n\n" +
                "DIRECT EXECUTION MODE (SIMPLE TASK):\n" +
                "Execute the required tool or run_powershell command immediately in 1 step without lengthy <think> planning.";
        }

        return basePrompt + "\n\n" +
            "GOAL-FIRST PLANNING PROTOCOL (MULTI-STEP TASK):\n" +
            "1. Identify the user's exact target state ('User Wanted X').\n" +
            "2. Decompose how to reach X using existing tools in sequence (e.g., to screenshot a specific folder or app across monitors, use open_path/switch_window or take_screenshot(window_title=...)).\n" +
            "3. Batch sequential tool calls in the same turn when safe, and keep <think>...</think> concise (Goal + numbered Plan steps) so local execution stays fast.\n" +
            "4. Never silently drop an explicit user constraint or substitute a lazy shortcut.\n" +
            "5. If a required parameter is missing or genuinely ambiguous, call ask_user with concise options instead of guessing.";
    }

    public async Task RunTurnAsync(
        SessionState session,
        string userText,
        AppConfig config,
        IOrchestratorSink sink,
        CancellationToken ct = default)
    {
        var trimmed = userText.Trim();
        if (string.IsNullOrEmpty(trimmed))
            return;

        _pendingGuard = null;
        _pendingClarification = null;

        try
        {
            sink.OnStateChanged(AgentRunState.Thinking);
            sink.OnStatusContext("Checking fast routes...");

            // 1. Fast greeting / trivial reply
            var fastReply = FastRouter.MatchFastReply(trimmed);
            if (fastReply is not null)
            {
                AppendUserAndAssistant(session, trimmed, fastReply, "Direct conversational response (no tool execution needed).");
                await _sessionStore.SaveAsync(new SessionStoreSnapshot { CurrentSessionId = session.Id, Sessions = [session] }, ct).ConfigureAwait(false);
                sink.OnReply(fastReply);
                sink.OnStateChanged(AgentRunState.Idle);
                return;
            }

            // 2. Clarification precheck
            var precheck = FastRouter.MatchPrecheckClarification(trimmed);
            if (precheck is not null)
            {
                _pendingClarification = new PendingClarification
                {
                    Session = session,
                    OriginalUserText = trimmed,
                    Config = config
                };
                session.Messages.Add(new ChatTurnEntry("user", trimmed, Timestamp: DateTimeOffset.UtcNow));
                sink.OnStateChanged(AgentRunState.AwaitingClarification);
                sink.OnClarificationRequested(precheck.Question, precheck.Options);
                return;
            }

            session.Messages.Add(new ChatTurnEntry("user", trimmed, Timestamp: DateTimeOffset.UtcNow));
            session.LlmHistory.Add(new ChatMessage("user", PromptEnricher.EnrichForLlm(trimmed, session.LlmHistory)));
            TrimHistory(session, config.MaxHistoryTurns);

            // 3. Deterministic fast multi-step macro (zero LLM round-trips)
            var fastMacro = FastRouter.MatchFastMacro(trimmed);
            if (fastMacro is { Count: > 0 } && fastMacro.All(m => _tools.Find(m.ToolName) is not null))
            {
                sink.OnStateChanged(AgentRunState.Executing);
                var macroActions = new List<ExecutedActionRecord>();
                var totalSw = Stopwatch.StartNew();
                string? lastMessage = null;

                for (var i = 0; i < fastMacro.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    var stepCmd = fastMacro[i];
                    sink.OnStepStarted(i + 1, fastMacro.Count, $"Fast macro: {stepCmd.ToolName}");

                    if (i > 0 && string.Equals(stepCmd.ToolName, "take_screenshot", StringComparison.OrdinalIgnoreCase))
                        await Task.Delay(350, ct).ConfigureAwait(false);

                    var sw = Stopwatch.StartNew();
                    var res = await _tools.ExecuteAsync(stepCmd.ToolName, stepCmd.Arguments, ct).ConfigureAwait(false);
                    sw.Stop();

                    var argsSummary = FormatArgsSummary(stepCmd.Arguments);
                    macroActions.Add(new ExecutedActionRecord(stepCmd.ToolName, argsSummary, res.Preview, res.Success, sw.Elapsed.TotalMilliseconds));
                    session.ActivitySteps.Add(new ActivityStepEntry(stepCmd.ToolName, res.Preview, res.Success, DateTimeOffset.UtcNow));
                    session.LatenciesMs.Add(sw.Elapsed.TotalMilliseconds);
                    sink.OnLogEntry(stepCmd.ToolName, res.Preview, res.Success, latencyMs: sw.Elapsed.TotalMilliseconds);

                    if (!string.IsNullOrEmpty(res.WorkspacePreviewPath))
                        sink.OnWorkspacePreviewRequested(res.WorkspacePreviewPath);

                    lastMessage = res.Message;
                    if (!res.Success)
                        break;
                }

                totalSw.Stop();
                var macroThought = $"Goal: {trimmed}\nExecuted fast local macro ({macroActions.Count} step(s)) without LLM latency.";
                sink.OnThinking(macroThought, totalSw.Elapsed.TotalSeconds);

                var reply = lastMessage ?? "Done.";
                var macroLiveCtx = BuildLiveContextSummary("Fast macro", totalSw.Elapsed.TotalSeconds, 0, macroActions);
                session.Messages.Add(new ChatTurnEntry(
                    "assistant",
                    reply,
                    macroThought,
                    totalSw.Elapsed.TotalSeconds,
                    DateTimeOffset.UtcNow,
                    macroActions,
                    macroLiveCtx));
                session.LlmHistory.Add(new ChatMessage("assistant", reply));
                sink.OnReply(reply);
                sink.OnStateChanged(AgentRunState.Idle);
                return;
            }

            // 4. Deterministic single-step fast command
            var fastCmd = FastRouter.MatchFastCommand(trimmed);
            if (fastCmd is not null && _tools.Find(fastCmd.ToolName) is not null)
            {
                sink.OnStateChanged(AgentRunState.Executing);
                sink.OnStepStarted(1, 1, $"Fast route: {fastCmd.ToolName}");
                var sw = Stopwatch.StartNew();
                var res = await _tools.ExecuteAsync(fastCmd.ToolName, fastCmd.Arguments, ct).ConfigureAwait(false);
                sw.Stop();

                var argsSummary = FormatArgsSummary(fastCmd.Arguments);
                var actionRecord = new ExecutedActionRecord(fastCmd.ToolName, argsSummary, res.Preview, res.Success, sw.Elapsed.TotalMilliseconds);
                var fastThought = $"Goal: {trimmed}\nMatched deterministic fast route -> {fastCmd.ToolName}({argsSummary})";

                session.ActivitySteps.Add(new ActivityStepEntry(fastCmd.ToolName, res.Preview, res.Success, DateTimeOffset.UtcNow));
                session.LatenciesMs.Add(sw.Elapsed.TotalMilliseconds);
                sink.OnThinking(fastThought, sw.Elapsed.TotalSeconds);
                sink.OnLogEntry(fastCmd.ToolName, res.Preview, res.Success, latencyMs: sw.Elapsed.TotalMilliseconds);

                if (!string.IsNullOrEmpty(res.WorkspacePreviewPath))
                    sink.OnWorkspacePreviewRequested(res.WorkspacePreviewPath);

                var reply = res.Message;
                var cmdLiveCtx = BuildLiveContextSummary("Fast route", sw.Elapsed.TotalSeconds, 0, [actionRecord]);
                session.Messages.Add(new ChatTurnEntry(
                    "assistant",
                    reply,
                    fastThought,
                    sw.Elapsed.TotalSeconds,
                    DateTimeOffset.UtcNow,
                    [actionRecord],
                    cmdLiveCtx));
                session.LlmHistory.Add(new ChatMessage("assistant", reply));
                sink.OnReply(reply);
                sink.OnStateChanged(AgentRunState.Idle);
                return;
            }

            // 5. Adaptive Planning Gate: plan only on long / multi-step tasks
            var needsPlanning = config.GoalFirstThinking && ToolSelector.RequiresPlanning(trimmed);
            var selectedTools = ToolSelector.SelectTools(trimmed, _tools);
            await ExecutePlanningLoopAsync(
                session,
                trimmed,
                selectedTools,
                startStep: 1,
                needsPlanning,
                config,
                sink,
                [],
                [],
                ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            sink.OnStatusContext("Stopped.");
            sink.OnError("Run cancelled by user.");
            sink.OnStateChanged(AgentRunState.Idle);
        }
        catch (Exception ex)
        {
            sink.OnError($"Execution error: {ex.Message}");
            sink.OnStateChanged(AgentRunState.Idle);
        }
    }

    public async Task ResumeAfterClarificationAsync(
        string answer,
        IOrchestratorSink sink,
        CancellationToken ct = default)
    {
        if (_pendingClarification is null)
            return;

        var pending = _pendingClarification;
        _pendingClarification = null;

        var combined = $"{pending.OriginalUserText}\nUser clarification: {answer.Trim()}";
        pending.Session.LlmHistory.Add(new ChatMessage("user", $"Clarification: {answer.Trim()}"));
        var selectedTools = ToolSelector.SelectTools(combined, _tools);
        var needsPlanning = pending.Config.GoalFirstThinking && ToolSelector.RequiresPlanning(combined);

        try
        {
            sink.OnStateChanged(AgentRunState.Thinking);
            await ExecutePlanningLoopAsync(
                pending.Session,
                combined,
                selectedTools,
                startStep: 1,
                needsPlanning,
                pending.Config,
                sink,
                [],
                [],
                ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            sink.OnError("Run cancelled by user.");
            sink.OnStateChanged(AgentRunState.Idle);
        }
        catch (Exception ex)
        {
            sink.OnError($"Execution error: {ex.Message}");
            sink.OnStateChanged(AgentRunState.Idle);
        }
    }

    public async Task ResumeAfterGuardAsync(
        bool approved,
        IOrchestratorSink sink,
        CancellationToken ct = default)
    {
        if (_pendingGuard is null)
            return;

        var pending = _pendingGuard;
        _pendingGuard = null;

        try
        {
            sink.OnStateChanged(AgentRunState.Executing);
            ToolResult result;
            var sw = Stopwatch.StartNew();
            if (approved)
            {
                result = await _tools.ExecuteAsync(pending.Action.ToolName, pending.Action.Arguments, ct).ConfigureAwait(false);
                sw.Stop();
                pending.Session.LatenciesMs.Add(sw.Elapsed.TotalMilliseconds);
                sink.OnLogEntry(pending.Action.ToolName, result.Preview, result.Success, latencyMs: sw.Elapsed.TotalMilliseconds);
            }
            else
            {
                sw.Stop();
                result = new ToolResult(false, "User denied high-risk PowerShell action.", "Denied by Guard");
                sink.OnLogEntry(pending.Action.ToolName, "Denied by user via PowerShell Guard", false);
            }

            pending.AccumulatedActions.Add(new ExecutedActionRecord(
                pending.Action.ToolName,
                FormatArgsSummary(pending.Action.Arguments),
                result.Preview,
                result.Success,
                sw.Elapsed.TotalMilliseconds));

            pending.Session.ActivitySteps.Add(new ActivityStepEntry(pending.Action.ToolName, result.Preview, result.Success, DateTimeOffset.UtcNow));
            pending.Session.LlmHistory.Add(new ChatMessage("tool", result.Message, pending.Action.CallId, ImageBase64: result.ImageBase64, ImageMimeType: result.ImageMimeType));

            if (!string.IsNullOrEmpty(result.WorkspacePreviewPath))
                sink.OnWorkspacePreviewRequested(result.WorkspacePreviewPath);

            foreach (var next in pending.RemainingActions)
            {
                var nextRes = await ExecuteSingleToolWithGuardCheckAsync(
                    pending.Session,
                    next,
                    [],
                    pending.CurrentStep,
                    pending.Config,
                    pending.ActiveTools,
                    pending.AccumulatedThoughts,
                    pending.AccumulatedActions,
                    sink,
                    ct).ConfigureAwait(false);
                if (nextRes is null)
                    return;
            }

            var lastUser = pending.Session.Messages.LastOrDefault(m => m.Role == "user")?.Text ?? "";
            var needsPlanning = pending.Config.GoalFirstThinking && ToolSelector.RequiresPlanning(lastUser);
            await ExecutePlanningLoopAsync(
                pending.Session,
                lastUser,
                pending.ActiveTools,
                pending.CurrentStep + 1,
                needsPlanning,
                pending.Config,
                sink,
                pending.AccumulatedThoughts,
                pending.AccumulatedActions,
                ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            sink.OnError("Run cancelled by user.");
            sink.OnStateChanged(AgentRunState.Idle);
        }
        catch (Exception ex)
        {
            sink.OnError($"Execution error: {ex.Message}");
            sink.OnStateChanged(AgentRunState.Idle);
        }
    }

    private async Task ExecutePlanningLoopAsync(
        SessionState session,
        string userText,
        IReadOnlyList<ToolDefinition> activeTools,
        int startStep,
        bool needsPlanning,
        AppConfig config,
        IOrchestratorSink sink,
        List<string> accumulatedThoughts,
        List<ExecutedActionRecord> accumulatedActions,
        CancellationToken ct)
    {
        var systemPrompt = BuildSystemPrompt(needsPlanning);
        var maxSteps = Math.Max(1, config.MaxStepsPerCommand);
        var totalElapsed = 0.0;
        var turnTokens = 0;
        var lastBackend = config.ProviderMode.ToString().ToLowerInvariant();

        for (var stepIndex = startStep; stepIndex <= maxSteps; stepIndex++)
        {
            ct.ThrowIfCancellationRequested();
            sink.OnStateChanged(AgentRunState.Thinking);
            sink.OnStatusContext(needsPlanning ? $"Planning step {stepIndex}/{maxSteps}..." : $"Running step {stepIndex}/{maxSteps}...");
            sink.OnStepStarted(stepIndex, maxSteps, needsPlanning ? $"Planning step {stepIndex}/{maxSteps}" : $"Step {stepIndex}/{maxSteps}");

            var sw = Stopwatch.StartNew();
            var step = _provider is ILlmStreamingProvider streamingProvider
                ? await streamingProvider.GenerateStreamingAsync(systemPrompt, session.LlmHistory, activeTools, config, delta => sink.OnReplyDelta(delta), ct).ConfigureAwait(false)
                : await _provider.GenerateAsync(systemPrompt, session.LlmHistory, activeTools, config, ct).ConfigureAwait(false);
            sw.Stop();

            if (step.Actions.Count == 0 && string.IsNullOrWhiteSpace(step.ReplyText) && !string.IsNullOrWhiteSpace(step.ThinkingText))
            {
                sink.OnThinking(step.ThinkingText, sw.Elapsed.TotalSeconds);
                sink.OnStatusContext("Local model paused after thinking — nudging for action/reply...");
                var nudgeHistory = new List<ChatMessage>(session.LlmHistory)
                {
                    new("assistant", $"<think>{step.ThinkingText}</think>"),
                    new("user", "You finished thinking. Now either call the exact tool(s) needed to fulfill the request or provide a concise final reply.")
                };
                var swNudge = Stopwatch.StartNew();
                step = await _provider.GenerateAsync(systemPrompt, nudgeHistory, activeTools, config, ct).ConfigureAwait(false);
                swNudge.Stop();
                sw = swNudge;
            }

            totalElapsed += sw.Elapsed.TotalSeconds;
            var stepTokens = step.InputTokens + step.OutputTokens;
            turnTokens += stepTokens;
            lastBackend = step.BackendUsed;
            session.TotalTokens += stepTokens;
            session.LatenciesMs.Add(sw.Elapsed.TotalMilliseconds);

            var stepThinking = !string.IsNullOrWhiteSpace(step.ThinkingText)
                ? step.ThinkingText
                : (step.Actions.Count > 0 ? ThinkTagParser.SynthesizePlanThinking(userText, step.Actions, stepIndex) : string.Empty);

            if (!string.IsNullOrWhiteSpace(stepThinking))
            {
                accumulatedThoughts.Add(stepThinking);
                sink.OnThinking(stepThinking, sw.Elapsed.TotalSeconds);
            }

            sink.OnLogEntry(
                $"LLM ({step.BackendUsed})",
                step.Actions.Count > 0 ? $"Planned {step.Actions.Count} tool call(s)" : "Final response",
                true,
                step.InputTokens,
                step.OutputTokens,
                sw.Elapsed.TotalMilliseconds);

            if (step.Actions.Count == 0)
            {
                var finalReply = string.IsNullOrWhiteSpace(step.ReplyText)
                    ? "Completed without a text response."
                    : step.ReplyText.Trim();

                var combinedThinking = BuildCombinedTraceText(userText, accumulatedThoughts, accumulatedActions);

                var finalLiveCtx = BuildLiveContextSummary(lastBackend, totalElapsed, turnTokens, accumulatedActions);
                session.Messages.Add(new ChatTurnEntry(
                    "assistant",
                    finalReply,
                    string.IsNullOrWhiteSpace(combinedThinking) ? null : combinedThinking,
                    totalElapsed,
                    DateTimeOffset.UtcNow,
                    accumulatedActions.ToList(),
                    finalLiveCtx));
                session.LlmHistory.Add(new ChatMessage("assistant", finalReply));
                sink.OnReply(finalReply);
                sink.OnStateChanged(AgentRunState.Idle);
                return;
            }

            session.LlmHistory.Add(new ChatMessage("assistant", step.ReplyText, ToolCalls: step.Actions));
            sink.OnStateChanged(AgentRunState.Executing);

            for (var i = 0; i < step.Actions.Count; i++)
            {
                var action = step.Actions[i];
                var remaining = step.Actions.Skip(i + 1).ToList();
                var result = await ExecuteSingleToolWithGuardCheckAsync(
                    session,
                    action,
                    remaining,
                    stepIndex,
                    config,
                    activeTools,
                    accumulatedThoughts,
                    accumulatedActions,
                    sink,
                    ct).ConfigureAwait(false);
                if (result is null)
                    return;

                if (result.StopTurn)
                {
                    var stopReply = string.IsNullOrWhiteSpace(result.Message) ? "Done." : result.Message;
                    var combinedThinking = BuildCombinedTraceText(userText, accumulatedThoughts, accumulatedActions);
                    var stopLiveCtx = BuildLiveContextSummary(lastBackend, totalElapsed, turnTokens, accumulatedActions);
                    session.Messages.Add(new ChatTurnEntry(
                        "assistant",
                        stopReply,
                        string.IsNullOrWhiteSpace(combinedThinking) ? null : combinedThinking,
                        totalElapsed,
                        DateTimeOffset.UtcNow,
                        accumulatedActions.ToList(),
                        stopLiveCtx));
                    sink.OnReply(stopReply);
                    sink.OnStateChanged(AgentRunState.Idle);
                    return;
                }

                // Optimization: skip a redundant second LLM round-trip after a clean single-step self-confirming tool,
                // unless the user's prompt asks for research, search, or explanation beyond launching/focusing.
                if (!needsPlanning && step.Actions.Count == 1 && result.Success
                    && IsSelfConfirmingSingleStepTool(action.ToolName)
                    && !IsResearchOrFollowUpPrompt(userText))
                {
                    var quickReply = string.IsNullOrWhiteSpace(result.Message) ? "Done." : result.Message.Trim();
                    var combinedThinking = BuildCombinedTraceText(userText, accumulatedThoughts, accumulatedActions);
                    var quickLiveCtx = BuildLiveContextSummary(lastBackend, totalElapsed, turnTokens, accumulatedActions);
                    session.Messages.Add(new ChatTurnEntry(
                        "assistant",
                        quickReply,
                        string.IsNullOrWhiteSpace(combinedThinking) ? null : combinedThinking,
                        totalElapsed,
                        DateTimeOffset.UtcNow,
                        accumulatedActions.ToList(),
                        quickLiveCtx));
                    session.LlmHistory.Add(new ChatMessage("assistant", quickReply));
                    sink.OnReply(quickReply);
                    sink.OnStateChanged(AgentRunState.Idle);
                    return;
                }
            }
        }

        const string maxReached = "Reached maximum planning steps for this command. Let me know if you'd like me to continue.";
        var finalTrace = BuildCombinedTraceText(userText, accumulatedThoughts, accumulatedActions);
        var maxLiveCtx = BuildLiveContextSummary(lastBackend, totalElapsed, turnTokens, accumulatedActions);
        session.Messages.Add(new ChatTurnEntry(
            "assistant",
            maxReached,
            string.IsNullOrWhiteSpace(finalTrace) ? null : finalTrace,
            totalElapsed,
            DateTimeOffset.UtcNow,
            accumulatedActions.ToList(),
            maxLiveCtx));
        sink.OnReply(maxReached);
        sink.OnStateChanged(AgentRunState.Idle);
    }

    private async Task<ToolResult?> ExecuteSingleToolWithGuardCheckAsync(
        SessionState session,
        PlannedAction action,
        List<PlannedAction> remaining,
        int stepIndex,
        AppConfig config,
        IReadOnlyList<ToolDefinition> activeTools,
        List<string> accumulatedThoughts,
        List<ExecutedActionRecord> accumulatedActions,
        IOrchestratorSink sink,
        CancellationToken ct)
    {
        var tool = _tools.Find(action.ToolName);
        if (tool is not null && tool.IsHighRisk && config.RequireConfirmationForHighRisk)
        {
            var preview = action.Arguments["command"]?.ToString() ?? action.Arguments.ToJsonString();
            var requiresGuard = !string.Equals(action.ToolName, "run_powershell", StringComparison.OrdinalIgnoreCase)
                || PowerShellGuardPolicy.IsDestructiveOrHighRisk(preview);

            if (requiresGuard)
            {
                _pendingGuard = new PendingGuardAction
                {
                    Session = session,
                    Action = action,
                    RemainingActions = remaining,
                    CurrentStep = stepIndex,
                    Config = config,
                    ActiveTools = activeTools,
                    AccumulatedThoughts = accumulatedThoughts,
                    AccumulatedActions = accumulatedActions
                };
                sink.OnStateChanged(AgentRunState.AwaitingGuard);
                sink.OnGuardConfirmationRequested(action.ToolName, preview);
                return null;
            }
        }

        sink.OnStatusContext($"Running {action.ToolName}...");
        var sw = Stopwatch.StartNew();
        var result = await _tools.ExecuteAsync(action.ToolName, action.Arguments, ct).ConfigureAwait(false);
        sw.Stop();

        accumulatedActions.Add(new ExecutedActionRecord(
            action.ToolName,
            FormatArgsSummary(action.Arguments),
            result.Preview,
            result.Success,
            sw.Elapsed.TotalMilliseconds));

        session.ActivitySteps.Add(new ActivityStepEntry(action.ToolName, result.Preview, result.Success, DateTimeOffset.UtcNow));
        session.LatenciesMs.Add(sw.Elapsed.TotalMilliseconds);
        session.LlmHistory.Add(new ChatMessage("tool", result.Message, action.CallId, ImageBase64: result.ImageBase64, ImageMimeType: result.ImageMimeType));
        sink.OnLogEntry(action.ToolName, result.Preview, result.Success, latencyMs: sw.Elapsed.TotalMilliseconds);

        if (!string.IsNullOrEmpty(result.WorkspacePreviewPath))
            sink.OnWorkspacePreviewRequested(result.WorkspacePreviewPath);

        if (!string.IsNullOrWhiteSpace(result.ClarifyQuestion))
        {
            _pendingClarification = new PendingClarification
            {
                Session = session,
                OriginalUserText = session.Messages.LastOrDefault(m => m.Role == "user")?.Text ?? "",
                Config = config
            };
            sink.OnStateChanged(AgentRunState.AwaitingClarification);
            sink.OnClarificationRequested(result.ClarifyQuestion, result.ClarifyOptions ?? []);
            return null;
        }

        return result;
    }

    private static string BuildCombinedTraceText(
        string userText,
        List<string> thoughts,
        List<ExecutedActionRecord> actions)
    {
        var nonEmptyThoughts = thoughts.Where(t => !string.IsNullOrWhiteSpace(t)).ToList();
        if (nonEmptyThoughts.Count > 0)
            return string.Join("\n\n", nonEmptyThoughts);

        return actions.Count > 0
            ? $"Goal: {userText.Trim()}\nExecuted {actions.Count} action(s) directly."
            : string.Empty;
    }

    private static string FormatArgsSummary(JsonObject args)
    {
        if (args.Count == 0)
            return string.Empty;

        return string.Join(", ", args.Select(kv =>
        {
            var val = kv.Value?.ToString() ?? string.Empty;
            if (val.Length > 48) val = val[..45] + "...";
            return $"{kv.Key}={val}";
        }));
    }

    internal static string BuildLiveContextSummary(
        string routeLabel,
        double elapsedSeconds,
        int tokens,
        IReadOnlyList<ExecutedActionRecord> actions)
    {
        var parts = new List<string>
        {
            string.IsNullOrWhiteSpace(routeLabel) ? "local" : routeLabel,
            elapsedSeconds < 1.0 ? $"{elapsedSeconds * 1000:F0} ms" : $"{elapsedSeconds:F1}s"
        };

        if (tokens > 0)
            parts.Add($"{tokens} tok");

        if (actions.Count > 0)
        {
            var toolList = string.Join(", ", actions.Select(a =>
                string.IsNullOrWhiteSpace(a.ArgumentsSummary) ? a.ToolName : $"{a.ToolName}({a.ArgumentsSummary})"));
            if (toolList.Length > 90)
                toolList = toolList[..87] + "...";
            parts.Add($"{actions.Count} step(s): {toolList}");
        }
        else
        {
            parts.Add("Direct reply");
        }

        return string.Join(" • ", parts);
    }

    private static void AppendUserAndAssistant(SessionState session, string userText, string replyText, string? thinkingText = null)
    {
        var now = DateTimeOffset.UtcNow;
        session.Messages.Add(new ChatTurnEntry("user", userText, Timestamp: now));
        session.Messages.Add(new ChatTurnEntry("assistant", replyText, thinkingText, 0.0, now, LiveContextSummary: "Fast reply • 0 ms • Direct reply"));
        session.LlmHistory.Add(new ChatMessage("user", userText));
        session.LlmHistory.Add(new ChatMessage("assistant", replyText));
    }

    private static bool IsResearchOrFollowUpPrompt(string userText)
    {
        var lower = userText.Trim().ToLowerInvariant();
        return lower.Contains("research", StringComparison.Ordinal)
            || lower.Contains("look up", StringComparison.Ordinal)
            || lower.Contains("find out", StringComparison.Ordinal)
            || lower.Contains("learn about", StringComparison.Ordinal)
            || lower.Contains("summarize", StringComparison.Ordinal)
            || lower.Contains("explain", StringComparison.Ordinal)
            || lower.Contains("search", StringComparison.Ordinal)
            || lower.Contains("click", StringComparison.Ordinal)
            || lower.Contains("button", StringComparison.Ordinal)
            || lower.Contains("play", StringComparison.Ordinal)
            || lower.Contains("pause", StringComparison.Ordinal)
            || lower.Contains("scroll", StringComparison.Ordinal)
            || lower.Contains("type ", StringComparison.Ordinal);
    }

    private static bool IsSelfConfirmingSingleStepTool(string toolName) =>
        toolName.ToLowerInvariant() switch
        {
            "open_app" or "close_app" or "open_path" or "switch_window" or "press_hotkey" or "take_screenshot" or "present_in_workspace" => true,
            _ => false
        };

    private static void TrimHistory(SessionState session, int maxHistoryTurns)
    {
        var maxMessages = Math.Max(4, maxHistoryTurns * 2);
        if (session.LlmHistory.Count > maxMessages)
            session.LlmHistory.RemoveRange(0, session.LlmHistory.Count - maxMessages);

        TruncateOlderToolOutputs(session);
    }

    private static void TruncateOlderToolOutputs(SessionState session)
    {
        // Compact tool outputs older than the latest 2 messages to 300 chars, and cap latest tool output at 4000 chars.
        var cutoff = Math.Max(0, session.LlmHistory.Count - 2);
        for (var i = 0; i < session.LlmHistory.Count; i++)
        {
            var msg = session.LlmHistory[i];
            if (msg.Role != "tool")
                continue;

            var limit = i < cutoff ? 300 : 4000;
            if (msg.Content.Length > limit)
                session.LlmHistory[i] = msg with { Content = msg.Content[..(limit - 3)] + "..." };
        }
    }
}
