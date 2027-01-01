#!/usr/bin/env pwsh
# tests.ps1 - one of the eight parts of the tests, on GitHub's machines. Parts
# 1 to 6 are the window tests, dealt out by the time they take; part 8 is the
# real-Windows RDP tests, with the machine as its own host; part 7 is all the
# others.
# Failed tests don't make it fail: report.ps1 judges them all together. A
# result file that is missing does.
[CmdletBinding()]
param([Parameter(Mandatory)][ValidateRange(1, 8)][int]$Part)

$logName = 'tests.txt'
. (Join-Path $PSScriptRoot 'common.ps1')
. (Join-Path $PSScriptRoot '..\test-lines.ps1')
Set-Location $repo
$project = 'tests\Ssh.Tests\Ssh.Tests.csproj'
$windowParts = 6
$trouble = @()

function Get-Tests([string]$Filter) {
    $lines = @(dotnet test $project -c Release --no-build --list-tests --filter $Filter)
    if ($LASTEXITCODE -ne 0) { throw "the tests could not be listed ($LASTEXITCODE)" }
    $lines | Where-Object { $_ -match '^    \S' } | ForEach-Object Trim
}

function Invoke-Tests([string]$Label, [string]$Filter) {
    $total = @(Get-Tests $Filter).Count
    # The real pointer over the app would send it mouse moves between a test's own.
    if (-not [GitHubDesktop]::ParkPointer()) { Say 'the pointer could not be parked' }
    # Another program's window there keeps the app's windows from the front and fails the focus tests.
    $front = Get-Process -Id ([GitHubDesktop]::InFront()) -ErrorAction Ignore
    Say "${Label}: in front before the tests: $(if ($front -and $front.Id) { $front.ProcessName } else { 'nothing' })"
    $results = Join-Path $out 'results'
    $watch = [Diagnostics.Stopwatch]::StartNew()
    dotnet test $project -c Release --no-build --filter $Filter --results-directory $results `
        --blame-hang-timeout 5m --blame-hang-dump-type none `
        --logger "trx;LogFileName=$Label.trx" --logger 'console;verbosity=normal' `
        -- RunConfiguration.TreatNoTestsAsError=true 2>&1 | Tee-Object -FilePath (Join-Path $out "$Label.txt") | Format-TestLine -Total $total
    Say ('{0}: exit code {1} after {2:0} s' -f $Label, $LASTEXITCODE, $watch.Elapsed.TotalSeconds)
    if (-not (Test-Path (Join-Path $results "$Label.trx"))) { $script:trouble += $Label }
}

# The window tests of one part. Every machine works out the same deal: the
# longest test first, each to the part with the least to do so far.
function Get-Share([string[]]$Tests, [string[]]$Together, [int]$Part) {
    $seconds = @{}
    foreach ($line in Get-Content (Join-Path $PSScriptRoot 'test-times.txt')) {
        if ($line -match '^(\d+) (\w+)$') { $seconds[$Matches[2]] = [int]$Matches[1] }
    }
    $known = @($seconds.Values | Sort-Object)
    $usual = $known[[int]($known.Count / 2)] # for a test nobody has timed yet
    $load = [double[]]::new($windowParts)
    $mine = [Collections.Generic.List[string]]::new()
    $give = {
        param([string]$Test, [int]$To)
        $load[$To] += if ($seconds.ContainsKey($Test)) { $seconds[$Test] } else { $usual }
        if ($To -eq $Part - 1) { $mine.Add($Test) }
    }
    foreach ($test in $Tests | Where-Object { $_ -in $Together }) { & $give $test 0 }
    $load[0] += 20 # their own test run, and the server's start after it
    foreach ($test in $Tests | Where-Object { $_ -notin $Together } | Sort-Object -Stable -Descending { if ($seconds.ContainsKey($_)) { $seconds[$_] } else { $usual } }) {
        & $give $test ([Array]::IndexOf($load, ($load | Measure-Object -Minimum).Minimum))
    }
    Say ('the parts, in seconds: {0}' -f (($load | ForEach-Object { [int]$_ }) -join ', '))
    $mine
}

# What must have a result in the end, whichever machine runs it. The left out
# ones measure or take pictures.
$counted = 'TestCategory!=Benchmark&TestCategory!=Catalogue&TestCategory!=Screenshots'
$expected = Join-Path $out 'expected.txt'
if (-not (Test-Path $expected)) { [IO.File]::WriteAllLines($expected, [string[]]@(Get-Tests $counted)) }

$env:SSH_FIXTURE_UP = '1' # setup.ps1 started the server
try {
    if ($Part -le $windowParts) {
        $env:SSH_ACCEPTANCE = '1'
        $env:SSH_ACCEPTANCE_EXE = Join-Path $repo 'GlitchPipe.exe'
        $env:SSH_REAL_INPUT = '1' # nobody sits at this machine
        $env:SSH_KEY_TRACE_DIR = Join-Path $out 'key-traces'
        New-Item -ItemType Directory -Force $env:SSH_KEY_TRACE_DIR | Out-Null
        [string[]]$all = @(Get-Tests "TestCategory=Acceptance&$counted" | ForEach-Object { ($_ -split '[ (]')[0] } | Select-Object -Unique)
        [Array]::Sort($all, [StringComparer]::Ordinal)
        # These stop the test server and start it again: all in one part, and last there, as in the nightly.
        $restart = 'Five_tabs_and_a_server_going_away', 'A_lost_connection_retries_then_waits_for_r',
            'The_form_connects_refuses_and_asks', 'Reconnect_asks_for_the_proxy_password'
        $mine = @(Get-Share $all $restart $Part)
        Say "part ${Part}: $($mine.Count) of $($all.Count) window tests"
        $first = @($mine | Where-Object { $_ -notin $restart })
        $last = @($mine | Where-Object { $_ -in $restart })
        if ($first) { Invoke-Tests "part$Part" "TestCategory=Acceptance&(Name=$($first -join '|Name='))" }
        if ($last) {
            Invoke-Tests "part$Part-restart" "TestCategory=Acceptance&(Name=$($last -join '|Name='))"
            # One that failed can leave the server down for this machine's next part.
            try { Invoke-Timed 'up-again' { wsl.exe -e bash tests/sshd/up.sh } } catch { Say 'the test server did not come back' }
        }
    }
    elseif ($Part -eq 8) {
        Say "part ${Part}: the real-Windows RDP tests"
        $env:SSH_ACCEPTANCE_EXE = Join-Path $repo 'GlitchPipe.exe'
        & (Join-Path $PSScriptRoot 'remote-desktop.ps1')
        Invoke-Tests "part$Part" 'TestCategory=WindowsRdp'
    }
    else {
        Say "part ${Part}: the SSH, unit and terminal tests"
        Invoke-Tests "part$Part-ssh" "$counted&(FullyQualifiedName~LiveTests|FullyQualifiedName~AgentKeyringTests)"
        Invoke-Tests "part$Part-unit" "$counted&TestCategory!=Acceptance&TestCategory!=WindowsRdp&FullyQualifiedName!~LiveTests&FullyQualifiedName!~AgentKeyringTests&FullyQualifiedName!~TerminalNativeTests"
        Invoke-Tests "part$Part-terminal" "$counted&FullyQualifiedName~TerminalNativeTests"
    }
}
finally {
    Copy-ServerLogs
    # The pictures some tests take when they fail.
    Copy-Item (Join-Path $env:TEMP 'ssh-screen-*.png') $out -ErrorAction SilentlyContinue
}
if ($trouble) { throw "no result file: $($trouble -join ', ')" }
exit 0
