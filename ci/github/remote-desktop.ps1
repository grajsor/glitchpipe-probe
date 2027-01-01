#!/usr/bin/env pwsh
# remote-desktop.ps1 - makes one of GitHub's machines its own Windows host for
# the real-Windows RDP tests, and names it in the SSH_WINRDP_* variables of the
# process that calls it (TOOLING.md, "Windows host tests"). After setup.ps1: the
# jump host is the test server in WSL.
$logName = 'tests.txt'
. (Join-Path $PSScriptRoot 'common.ps1')
if ($env:GITHUB_ACTIONS -ne 'true') { throw "only for GitHub's machines, which are thrown away: it makes a user and changes how Windows logs on" }

function Invoke-Checked([string]$What, [scriptblock]$Work) {
    $global:LASTEXITCODE = 0
    & $Work | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "$What ($LASTEXITCODE)" }
}

function Wait-Port([string]$Address, [int]$Port) {
    foreach ($try in 1..20) {
        $client = [Net.Sockets.TcpClient]::new()
        try { if ($client.ConnectAsync($Address, $Port).Wait(2000)) { return } }
        catch { $null = $_ } # refused: not there yet
        finally { $client.Dispose() }
        Start-Sleep 1
    }
    throw "nothing answers at ${Address}:$Port"
}

# An ordinary user. 14 characters: net.exe asks a question above that.
$user = 'rdptest'
$letters = 'abcdefghijkmnpqrstuvwxyzABCDEFGHJKLMNPQRSTUVWXYZ23456789'
$password = 'Rd7' + -join (1..11 | ForEach-Object { $letters[[Security.Cryptography.RandomNumberGenerator]::GetInt32($letters.Length)] })
Write-Host "::add-mask::$password"
Invoke-Checked 'the user could not be made' { net.exe user $user $password /add }
Invoke-Checked 'the user may not log on remotely' { net.exe localgroup 'Remote Desktop Users' $user /add }
# The tests' wrong passwords come close to the ten that lock an account.
Invoke-Checked 'the lock-out could not be switched off' { net.exe accounts /lockoutthreshold:0 }
# Windows' questions at a first logon would stand in front of what the tests type.
Invoke-Checked 'the privacy question could not be switched off' { reg.exe add 'HKLM\SOFTWARE\Policies\Microsoft\Windows\OOBE' /v DisablePrivacyExperience /t REG_DWORD /d 1 /f }
Invoke-Checked 'the welcome could not be switched off' { reg.exe add 'HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System' /v EnableFirstLogonAnimation /t REG_DWORD /d 0 /f }
# The user's folders are made here, so that no test waits for them.
$login = [pscredential]::new("$env:COMPUTERNAME\$user", (ConvertTo-SecureString $password -AsPlainText -Force))
$first = Start-Process cmd.exe -ArgumentList '/c exit 0' -Credential $login -LoadUserProfile -WorkingDirectory "$env:SystemRoot\System32" -PassThru
if (-not $first.WaitForExit(90000)) { throw 'the first use of the account did not end in 90 s' }

# Windows' own address on WSL's network, which Windows and the jump host both
# reach. 127.0.0.1 would be the jump host itself.
$route = (wsl.exe -e ip -4 route show default | Out-String).Trim()
if ($route -notmatch 'via (\d+\.\d+\.\d+\.\d+)') { throw "WSL has no way out: '$route'" }
$address = $Matches[1]
Wait-Port $address 3389

# The tests reach their jump host on port 22, and the test server has 2222.
Invoke-Checked 'port 22 could not be passed on' { netsh.exe interface portproxy add v4tov4 listenaddress=127.0.0.2 listenport=22 connectaddress=127.0.0.1 connectport=2222 }
Wait-Port '127.0.0.2' 22

$server = Join-Path $repo 'tests\sshd\out'
$env:SSH_WINRDP_HOST = $address
$env:SSH_WINRDP_USER = $user
$env:SSH_WINRDP_PASSWORD = $password
$env:SSH_WINRDP_DOMAIN_USER = "$env:COMPUTERNAME\$user"
$env:SSH_WINRDP_JUMP = 'sshtest@127.0.0.2'
$env:SSH_WINRDP_JUMP_HOSTKEY = ((Get-Content -Raw "$server\host_ed25519.pub").Trim() -split ' ')[0..1] -join ' '
$env:SSH_WINRDP_JUMP_KEY = "$server\client_ed25519"
$env:SSH_WINRDP_OUT = Join-Path $out 'rdp'
Say "this machine is its own Windows host, at $address"
