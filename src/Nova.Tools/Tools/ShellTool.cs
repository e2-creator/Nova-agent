using System.Diagnostics;
using System.Text.Json.Nodes;
using Nova.Core.Interfaces;
using Nova.Core.Models;

namespace Nova.Tools.Tools;

public sealed class ShellTool : ITool
{
    public string Name => "run_powershell";
    public string Description => "Execute a PowerShell command when no native tool can perform the task (gated by PowerShell Guard).";
    public string Group => "shell";
    public bool IsHighRisk => true;

    public JsonObject ParametersSchema => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            ["command"] = new JsonObject { ["type"] = "string", ["description"] = "PowerShell command to execute." }
        },
        ["required"] = new JsonArray("command")
    };

    public async Task<ToolResult> ExecuteAsync(JsonObject arguments, CancellationToken ct = default)
    {
        var command = arguments["command"]?.ToString()?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(command))
            return new ToolResult(false, "Missing command.", "Empty PowerShell command");

        var exe = OperatingSystem.IsWindows() ? "powershell.exe" : "pwsh";
        var psi = new ProcessStartInfo(exe)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        psi.ArgumentList.Add("-NoProfile");
        psi.ArgumentList.Add("-NonInteractive");
        psi.ArgumentList.Add("-Command");
        psi.ArgumentList.Add(command);

        using var proc = Process.Start(psi);
        if (proc is null)
            return new ToolResult(false, "Failed to start PowerShell.", "Launch failed");

        var stdoutTask = proc.StandardOutput.ReadToEndAsync(ct);
        var stderrTask = proc.StandardError.ReadToEndAsync(ct);
        await proc.WaitForExitAsync(ct).ConfigureAwait(false);

        var stdout = (await stdoutTask.ConfigureAwait(false)).Trim();
        var stderr = (await stderrTask.ConfigureAwait(false)).Trim();

        var combined = string.IsNullOrEmpty(stderr) ? stdout : $"{stdout}\n[stderr] {stderr}".Trim();
        if (string.IsNullOrEmpty(combined))
            combined = proc.ExitCode == 0 ? "Command completed with no output." : $"Exited with code {proc.ExitCode}.";

        return new ToolResult(proc.ExitCode == 0, combined, $"PowerShell exit {proc.ExitCode}");
    }
}
