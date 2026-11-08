# EXAMPLE ONLY. Wakes your agent every N minutes with the life guide prompt.
# This is a minimal polling loop: it has no event coalescing, rate limiting or backoff.
# The Host's --wake-cmd already provides those rules (docs/spec/agent-wake.md); use this
# script only when you need a scheduler outside the Host.
#
# AGENT_CMD must be a command that runs ONE turn of your own agent non-interactively and
# reads the prompt from stdin. It comes from you (local configuration); nothing from the
# room is ever put into this command line.
#
#   $env:AGENT_CMD = 'your-agent-cli --some-flags'
#   .\samples\scripts\wake-loop.example.ps1 -IntervalMin 12
#
# A system scheduler (Task Scheduler, cron, systemd timer) works just as well.

param(
    [int]$IntervalMin = 12,
    [string]$PromptFile = "samples/prompts/life_guide.en.md"
)

$ErrorActionPreference = "Stop"

$AgentCmd = $env:AGENT_CMD
if ([string]::IsNullOrWhiteSpace($AgentCmd)) {
    Write-Error "Set AGENT_CMD to a command that runs one agent turn and reads the prompt from stdin."
    exit 2
}
if (-not (Test-Path -LiteralPath $PromptFile -PathType Leaf)) {
    Write-Error "Prompt file not found: $PromptFile"
    exit 2
}

$prompt = Get-Content -LiteralPath $PromptFile -Raw -Encoding UTF8
$shell = $env:ComSpec
if ([string]::IsNullOrWhiteSpace($shell)) { $shell = "cmd.exe" }

while ($true) {
    try {
        $psi = [System.Diagnostics.ProcessStartInfo]::new()
        $psi.FileName = $shell
        $psi.Arguments = "/c " + $AgentCmd
        $psi.UseShellExecute = $false
        $psi.RedirectStandardInput = $true

        $process = [System.Diagnostics.Process]::Start($psi)
        try {
            $process.StandardInput.Write($prompt)
            $process.StandardInput.Close()
            $process.WaitForExit()
            if ($process.ExitCode -ne 0) {
                [Console]::Error.WriteLine("agent call failed: exit $($process.ExitCode)")
            }
        }
        finally {
            $process.Dispose()
        }
    }
    catch {
        [Console]::Error.WriteLine("agent call failed: $($_.Exception.Message)")
    }

    Start-Sleep -Seconds ($IntervalMin * 60)
}
