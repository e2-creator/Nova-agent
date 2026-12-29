# Nova — C# (.NET 8) Workbench

A modular, compile-time-verified rebuild of Nova using **.NET 8**, **Avalonia UI 11**, **CommunityToolkit.Mvvm**, and **Microsoft.Extensions.DependencyInjection**.

## Solution Layout
- `src/Nova.Core` — Domain records, interfaces (`ITool`, `ILlmProvider`, `ISessionStore`, `IConfigStore`), `AgentOrchestrator` (Goal-First Planning, `<think>` extraction, local LLM continuation nudge, `ask_user` clarification, PowerShell Guard), `FastRouter`, and JSON persistence.
- `src/Nova.Providers` — Pluggable AI backends (`OpenAiCompatibleProvider`, `GeminiProvider`, `HybridRouterProvider`).
- `src/Nova.Tools` — Self-registering Windows automation tools (`KeyboardTools` via Win32 `SendInput`, `WindowTools`, `FileTools`, `SystemTools`, `ShellTool`, `AskUserTool`).
- `src/Nova.App` — Two-Pane Avalonia UI 11 MVVM desktop app (`Theme.axaml` centralized styling, Autopilot, Workspace, slide-over Activity drawer, Preferences, Command Palette `Ctrl+K`).
- `tests/Nova.Tests` — xUnit tests for `<think>` parsing, fast-path routing, tool discovery, orchestrator flows, and `sessions.json` persistence.

## Quick Start (Windows / .NET 8 SDK)
```bash
dotnet restore
dotnet test
dotnet run --project src/Nova.App
```

## Adding New Features Easily
- **New Tool:** Create a class implementing `ITool` in `src/Nova.Tools/Tools/` and register it in `ServiceCollectionExtensions.cs` (or add a single `.AddSingleton<ITool, MyTool>()` line). `ToolRegistry` and `ToolSelector` pick up its JSON schema automatically.
- **New LLM Provider:** Implement `ILlmProvider` in `src/Nova.Providers/` and register it in `ServiceCollectionExtensions.cs`.
- **Theme Tweaks:** Edit `src/Nova.App/Styles/Theme.axaml` — every color, font, and radius propagates app-wide.
