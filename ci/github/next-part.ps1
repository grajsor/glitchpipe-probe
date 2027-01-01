#!/usr/bin/env pwsh
# next-part.ps1 - which part of the tests this machine takes next, on GitHub.
#
# GitHub's record of the run is the queue, so nothing has to be written: every
# successful end of Setup or of a share is one place in it, in order of time.
# The place of this machine's step -After is the part's number. Prints the
# number, or nothing when no part is left.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$After,
    [int]$Place = $env:PLACE,
    [int]$Try = $env:TRY,
    [int]$Parts = 8,
    # The record can lag behind; a step that ended before ours must be in it.
    [int]$Wait = 20,
    # A saved answer in place of GitHub's, to try the rule out.
    [string]$JobsFile
)

$ErrorActionPreference = 'Stop'
$me = "place $Place / try $Try" # this job's name in the record (machine.yml)

function Get-Jobs {
    if ($JobsFile) { return (Get-Content -Raw $JobsFile | ConvertFrom-Json).jobs }
    $uri = "$env:GITHUB_API_URL/repos/$env:GITHUB_REPOSITORY/actions/runs/$env:GITHUB_RUN_ID/attempts/$env:GITHUB_RUN_ATTEMPT/jobs?per_page=100"
    (Invoke-RestMethod $uri -Headers @{ Authorization = "Bearer $env:JOBS_TOKEN" } -MaximumRetryCount 5 -RetryIntervalSec 2).jobs
}

function Get-Queue {
    @(foreach ($job in Get-Jobs) {
        foreach ($step in $job.steps) {
            # Share 4 is a machine's last, so its end asks for nothing.
            if ($step.name -cnotmatch '^(Setup|Share [1-3])$' -or $step.conclusion -ne 'success') { continue }
            [pscustomobject]@{ Job = $job.name; Id = [long]$job.id; Step = $step.name; Ended = ([DateTime]$step.completed_at).ToUniversalTime() }
        }
    }) | Sort-Object Ended, Id, Step
}

function Find-Place($Queue) {
    for ($i = 0; $i -lt $Queue.Count; $i++) {
        if ($Queue[$i].Job -eq $me -and $Queue[$i].Step -eq $After) { return $i + 1 }
    }
    0
}

$asked = [Diagnostics.Stopwatch]::StartNew()
while ($true) {
    $queue = @(Get-Queue)
    $number = Find-Place $queue
    if ($number) { break }
    if ($JobsFile -or $asked.Elapsed.TotalSeconds -gt 120) { throw "GitHub's record has no successful end of '$After' in $me" }
    Start-Sleep 2
}
if (-not $JobsFile) {
    $since = ([DateTime]::UtcNow - $queue[$number - 1].Ended).TotalSeconds
    $line = '{0}: in the record {1:0} s after its end' -f $After, $since
    # What the record still lacks can only move this place back, so behind the last part there is nothing to wait for.
    if ($number -le $Parts) {
        if ($since -lt $Wait) { Start-Sleep ([Math]::Ceiling($Wait - $since)) }
        $queue = @(Get-Queue)
        $number = Find-Place $queue
        if (-not $number) { throw "'$After' in $me has gone from GitHub's record" }
    }
    $line += "; place $number of $($queue.Count)"
    Write-Host "::notice title=${me}::$line" # a notice can be read without a login
    Add-Content (Join-Path $PSScriptRoot '../../artifacts/github/queue.txt') $line
}
if ($number -le $Parts) { $number }
exit 0
