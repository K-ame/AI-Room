# Verify the exact push, even if a later push has moved the branch.
# Read-only. Requires git and an authenticated GitHub CLI.
param(
    [string] $Commit = "HEAD",
    [string] $Branch,
    [string] $Repo,
    [ValidateRange(1, 120)] [int] $TimeoutMinutes = 15
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$sha = git -C $root rev-parse --verify --end-of-options "$Commit^{commit}"
if ($LASTEXITCODE -ne 0 -or !$sha) { throw "Unknown commit: $Commit" }
if (!$Branch) { $Branch = git -C $root branch --show-current }
if (!$Branch) { throw "Pass -Branch for a detached checkout." }
if (!$Repo) {
    $origin = git -C $root remote get-url origin
    if ($origin -notmatch 'github\.com[:/]([^/]+/[^/]+?)(?:\.git)?$') {
        throw "Pass -Repo owner/name to select a GitHub repository."
    }
    $Repo = $Matches[1]
}
$deadline = (Get-Date).AddMinutes($TimeoutMinutes)
$required = @("build-test (ubuntu-latest)", "build-test (windows-latest)")
$runId = $null
$last = ""
do {
    if (!$runId) {
        $query = "repos/$Repo/actions/workflows/ci.yml/runs"
        $runId = gh api --method GET $query -f "head_sha=$sha" -f "branch=$Branch" -f event=push --jq '.workflow_runs[0].id // empty'
        if ($LASTEXITCODE -ne 0) { $runId = $null }
    }
    if ($runId) {
        $json = gh run view $runId --repo $Repo --json headSha,headBranch,status,conclusion,jobs,url
        if ($LASTEXITCODE -eq 0 -and $json) {
            $run = $json | ConvertFrom-Json
            if ($run.headSha -cne $sha -or $run.headBranch -cne $Branch) { throw "Unexpected CI run: $($run.url)" }
            $status = ($run.jobs | ForEach-Object { "$($_.name) $($_.status) $($_.conclusion)" }) -join " | "
            if ($status -ne $last) { Write-Host "$($run.url) $status"; $last = $status }
            if ($run.status -eq "completed") {
                $passed = @($run.jobs | Where-Object { $_.conclusion -eq "success" } | ForEach-Object { $_.name })
                $missing = @($required | Where-Object { $_ -notin $passed })
                if ($run.conclusion -ne "success" -or $missing.Count) {
                    gh run view $runId --repo $Repo --log-failed |
                        Select-String -Pattern ' FAIL  |##\[error|: error ' -Context 0,1 |
                        Select-Object -First 10 | Out-Host
                    throw "CI failed or incomplete for $sha at $($run.url)"
                }
                Write-Host "CI passed for $sha on Ubuntu and Windows."
                return
            }
        }
    }
    Start-Sleep -Seconds 8
} while ((Get-Date) -lt $deadline)
throw "Timed out waiting for push CI on $Repo $Branch $sha."
