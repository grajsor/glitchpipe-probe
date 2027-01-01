# TOOLING.md

How to work on GlitchPipe: the machines, shells and toolchain, building and
publishing, running each kind of test, the diagnostics the app and the tests
offer, and the release checklist. This file is the workshop, not the product:
behaviour lives in [PLAN.md](PLAN.md), every behaviour's test in
[ACCEPTANCE.md](ACCEPTANCE.md), the look in [DESIGNGUIDE.md](DESIGNGUIDE.md)
(the design system) and [SCREENS.md](SCREENS.md) (the app's screens),
and [README.md](README.md) is for people using the app.

**Plans, designs and review notes** are not in this repository, nor in its
history; the owner keeps them. A comment that says `vetting G-7` means finding G-7 in the
review notes there (`docs/vetting/G.md`).

## Machines

- **The workstation** ("the WSL machine" or "the WSL box" in older notes and
  plans) is where the user works and where plans are written and vetted. It
  has WSL and the fixture too, for quick live checks, and LAN access to the
  Windows 11 VM and the Raspberry Pi below. UI acceptance runs take its focus,
  so rounds do not run there (they run on the build laptop).
  **While the user is away its desktop is a remote (terminal-server) session
  that is usually locked, and the user cannot unlock it from there.** Posted
  mouse input does not reach a locked desktop, so a plan written for this
  machine never depends on posted mouse gestures (drags, posted clicks, the
  wheel) or anything else that needs an unlocked desktop. Give such behaviour
  a menu, keyboard or UI Automation path the tests can drive, and put the
  gesture itself in ACCEPTANCE.md's "By hand" list (a run once retried its two
  drag tests over and over).
  The gate also needs the session to accept **window activation**. If every
  `HasKeyboardFocus` assertion and focus wait fails, `GetForegroundWindow`
  returns 0, and a freshly started app cannot activate either, the remote
  client has stopped delivering input: reconnect the RDP session (the
  unit/live suites still pass; `AttachThreadInput` plus
  `SetForegroundWindow` did not restore it).
- **The fixture container** at `FIXTURE_HOST` is an unprivileged Ubuntu 26.04
  LXC dedicated to the tests. Its root key is `.fixture-host/id_ed25519`
  (gitignored), with `.fixture-host/known_hosts`; each machine makes its own
  key and the user installs the public half on the container from the Proxmox
  host. The scripts live at `/srv/shh/tests/sshd` and
  `shh-fixture.service` starts `up.sh` at boot. `SSH_FIXTURE_REMOTE` switches
  the gate to it; `build.ps1` syncs, stops the old daemons, starts `up.sh` and
  copies `out/` back. The fixture tree is read-only for group/other
  (`755`/`644`, `go-w`) and traversable (`out/` and `out/krb5` 711,
  `out/krb5/krb5.conf` 644) because sshd reads the Kerberos config as
  `sshtest` when storing a delegated ticket; the files themselves stay private.
  The container is also the CI's SSH gateway: the Forgejo runner runs there
  as the unprivileged user `runner` and only drives the build machine (see
  [CI](#ci)); it never touches `/srv/shh`.
- **The build laptop** (`BUILD_VM_HOST`, `BUILD_VM_USER` and `BUILD_VM_HOME` in
  infra.env, the `DEVBOX_WIN_*` machine; 24 threads, 64 GB) is the CI's build
  machine in place of the VM below. It also carries out the rounds' plans: it
  implements and runs the tests a plan names against its own WSL fixture. The plans
  and its reports are not in this repository. A round and a CI run on it at the same time get in
  each other's way, so while a round is on, `round.lock` in the user's folder says so, and every run stops there at once: `a round is running
  here: <branch>, since …` (`Assert-NoRound` in `ci\infra.ps1`; a file three hours old is ignored, which the run's first lines say). The
  round in turn waits while a run is going, and between two of its tasks for the nightly. It has the
  same three Interactive tasks, the real-input marker and the `SSH_WINRDP_*`
  user variables, under its own user and home folder; the runner on the CI box
  reaches it over the LAN. Its desktop logs on automatically. Needed there: no
  screensaver, sleep on AC Never, and Windows' "sign in again after you've
  been away" Never. Its screen may turn off when idle: a gate or focus run
  wakes it and keeps it and the PC awake while it runs (`Enable-Awake` in
  `ci\vm-run.ps1`). Defender stays on, with the
  repo, NuGet and `.net` temp folders and `dotnet.exe`, `testhost.exe` and
  `GlitchPipe.exe` excluded. The display runs at 150%; tests that measure pixels
  scale by the window's DPI. Clipboard watchers on it (clipboard history,
  password managers, screenshot and remote-desktop tools) can hold the
  clipboard open and fail a copy test now and then. The release tests took
  227 s there against 394 s on the VM (focus run 676). Every run uses the
  laptop unless its `machine` input (gate and focus workflows) says `vm`: then
  the runner drives the old VM below, through the ssh host `old-vm` that
  `install.sh` writes from the `OLD_BUILD_VM_*` lines in infra.env (its home
  folder `OLD_BUILD_VM_HOME`, else `C:\Users\test`). The nightly and tag
  pushes have no inputs, so they always use the laptop. The VM's `gate.ps1`,
  `focus.ps1` and `probe.ps1` are its own installed copies, with `infra.ps1`
  and `run.ps1` beside them: `.\ci\focus.ps1 -Install` puts these five there
  again after a change to `ci\vm-run.ps1`, `ci\vm-bootstrap.ps1`,
  `ci\vm-focus.ps1`, `ci\vm-probe.ps1` or `ci\infra.ps1` (on the laptop,
  `BUILD_VM_HOST`; the old VM's are copied by hand).
  The nightly's second session needs no installed copy: `ci\second-session`
  (`lane.ps1`, `worker.ps1`, `settings.ps1`, `second-lane.txt`) is read from the
  ref being gated, like `ci\vm-gate.ps1`. The laptop's
  `<home>\second-session.json` (`holdBack`: names of logon tasks to disable;
  `mustNotRun`: names of programs that must not run in the second session;
  every startup entry in the user's Run key is held back regardless) is set
  up there by hand; no such file means one lane. Its note, log and hand-over
  files live in `<home>\second-session`. The old VM has neither and runs one
  lane.
- **The old build VM `build-vm`** (kept to switch back; Windows 11 Enterprise,
  local user `test`, logged on automatically to an unlocked console) ran CI's
  gates until the laptop took over, and runs one now only when a run's
  `machine` input says `vm`. A UI test needs the console session, so on either
  machine the gate runs from the Interactive scheduled task `shh-gate`
  (`C:\Users\test\gate.ps1`, a copy of `ci\vm-bootstrap.ps1`), never from an
  SSH login. `shh-probe` (`C:\Users\test\probe.ps1`) is the same kind of task,
  for focused tests started by hand ([CI](#ci)). The VM is about twice as slow as the
  WSL box (see [Gate timings](#gate-timings)).

  **Virtualization-based security stays off on both Windows VMs** (this one
  and `wintest`). They are KVM guests; with VBS on, Windows runs as a guest
  of its own hypervisor inside them. Windows build 26300 turned it on, with
  memory integrity and Credential Guard, and every test got about 3.5 times
  slower: nightly run 57 ran out of time at 126 of 184, and
  `Connect_screen_saves_and_connects` took 51 s against 11 s with it off (focus
  runs 58 and 59). The boot log shows each boot's state: System log,
  `Microsoft-Windows-Kernel-Boot` event 153. A gate or focus run on a VM fails
  at once while VBS runs (`ci\assert-no-vbs.ps1`, which also has the three
  `reg add` commands that turn it off; reboot after).

  **Windows Security's reminders stay off on the test desktop.** With memory
  integrity off, Windows Security raises a warning on the console, and with it
  up four tests lost the keyboard: a dialog's default button had no focus, and
  posted chords never arrived (focus runs 62 and 63). On both VMs: choose
  **Dismiss** in the warning (Windows Security → Device security → Core
  isolation), and set
  `reg add "HKLM\SOFTWARE\Policies\Microsoft\Windows Defender Security Center\Notifications" /v DisableEnhancedNotifications /t REG_DWORD /d 1 /f`
  (elevated). Defender's protection is unchanged.

  **Real input is allowed on the build machines only** (the laptop and this
  VM). The marker file `%USERPROFILE%\real-input.enabled` says so (delete it to
  turn real input off); their console session is logged on and unlocked.
  Elsewhere `SSH_REAL_INPUT=1` allows it for one run, which then needs the
  desktop to itself.
  `tests/Ssh.Tests/RealInput.cs` is the only place that sends real input:
  its `Available` is true only with the marker (or `SSH_REAL_INPUT=1`), an
  unlocked desktop and the active console session; every method checks it and
  the expected foreground window, and releases its buttons and keys in a
  `finally`. The tests carry `TestCategory=RealInput` and are Inconclusive
  elsewhere with the reason. Run them on the build machine through the `focus`
  workflow with the filter `TestCategory=RealInput`.
- **The development machine** builds, runs the unit tests and drives LAN hosts,
  but cannot start the WSL fixture, so live and acceptance tests are skipped
  there (Inconclusive, not failed). Its firewall lets every program out, so a
  build or a test from any folder reaches the LAN hosts.
- **Test hosts on the LAN:** a Windows 11 Enterprise VM (`RDP_VM_HOST`,
  computer `wintest`, a local test account) for the
  [Windows host tests](#windows-host-tests), and a Raspberry Pi
  (key login) that reaches the VM and serves as an SSH jump host or an ad-hoc
  server. The Pi has a different address on each machine's network
  (`SIGNER_HOST` from the workstation); its host key is the same. Never run
  `tests/sshd/up.sh` on the Pi's own system (its test server runs in a
  container): it changes the PAM rules for sshd and turns off a packaged xrdp
  and Kerberos server.

## Infra

The setup's addresses, hosts, logins and private paths live outside the
repository, in `infra.env`: `C:\utils\signing-keys\infra.env` on the user's PC
and the WSL box (the keys folder syncs between them), a copy at the same path
on each build machine, and `/etc/glitchpipe/infra.env` on the CI box. The file is
`NAME=value` lines, `#` comments and blank lines; a value runs to the end of
the line, so spaces and backslashes stay. Its keys are `FIXTURE_HOST`,
`FIXTURE_USER` (the fixture container and its root login), `BUILD_VM_HOST`,
`BUILD_VM_USER`, `BUILD_VM_HOME` (the build machine: the laptop),
`BUILD_VM_HOSTKEY` (its `ssh-ed25519` host key), the same four as
`OLD_BUILD_VM_*` (the old build VM), `RDP_VM_HOST`, `RDP_VM_USER`,
`RDP_VM_PASSWORD`, `RDP_VM_DOMAIN_USER` (the Windows host tests' VM; a person
puts them into the `SSH_WINRDP_*` variables, the scripts only take the host's
address out of logs),
`SIGNER_HOST`, `SIGNER_TRIGGER_USER`, `SIGNER_HOSTKEY` (the signing Pi), and
`TOKEN_FILE` (the release token file). Never put a value in a tracked file, a
report or a log. A CI run's log and zip are public: `Hide-Private` in `ci/infra.ps1`
takes the fixture's and the Windows host's address, the computer's name and the user's
folder out of them (not out of dumps and pictures).

The loaders are `ci/infra.ps1` (dot-sourced; `Get-Infra [-Path]` and
`Get-InfraValue <name>`) and `ci/runner/infra.sh` (sourced by the runner
scripts; it reads the file and exports its values). Both take
`GLITCHPIPE_INFRA` as the file path, strip one trailing `\r` from a value, and
stop with a message naming the missing file. A changed value is copied by hand
to the build machines' copies and the CI box's `/etc/glitchpipe/infra.env`.

## Shells and tools

- **PowerShell 7 (`pwsh`)** for Windows work: `build.ps1`, `icacls`,
  UI Automation, processes. **Git Bash** for Unix-style work (`grep`, `sed`,
  `python`).
- The **.NET 11 SDK** (`11.0.101`; `global.json` takes the newest installed 11,
  never a preview, and `build.ps1` prints which one publishes), `git`, and network access the first time
  (SSH.NET is fetched and built with its patch). **WSL with Ubuntu**, or SSH
  to the fixture container, for the fixture.
- `dotnet-dump` for a hung or stuck app: see [Hangs](#hangs). It is a global
  tool (`%USERPROFILE%\.dotnet\tools`), not part of the SDK; install it on a
  machine that lacks it with `dotnet tool install -g dotnet-dump`.
- Every text file is LF (`.gitattributes`: `* text=auto eol=lf`; the
  fixture's `.sh` and `.conf` explicitly).
- Stage files by name, never `git add -A`.
- **`ci/cleanup-worktrees.ps1`** removes the checkout's linked worktrees whose
  branch is merged into `origin/master` and whose tree is clean, together with
  their merged local branches. Run it from the main checkout at the **start of
  a round, before creating or pulling that round's worktree**; merges happen
  elsewhere, so a branch only looks merged after a fetch: run `git fetch`
  first, the script does not. `-WhatIf` lists the plan first; dirty, unmerged,
  detached and locked worktrees, and those with nothing committed on their branch yet, are kept and the reason is printed. Exit 1
  means something could not be removed, including `partly removed … delete
  the folder by hand once that is closed` (a file in it was in use); a kept
  worktree is not an error.
- **Never pipe a script into `ssh … bash -s` from Windows.** PowerShell sends
  CR LF and the remote shell fails on `fi\r`. Pass the script as ssh's command
  argument, or base64-encode it and decode on the other side.
- In scripts and tests, stop only the processes you started (find them by
  parent process). Killing every `GlitchPipe.exe` or `ssh.exe` also ends the
  user's own sessions.

## Build

```powershell
.\build.ps1                    # build, the unit/live tests, then publish .\GlitchPipe.exe into this folder
.\build.ps1 -NoTest            # publish only
.\build.ps1 -NoUpdateCheck     # skip the dependency report at the end
.\build.ps1 -Acceptance        # then the release UI acceptance tests (opens windows)
.\build.ps1 -Acceptance -Full  # all of them, as the nightly's gate runs them
.\build.ps1 -Acceptance -Only "<filter>"  # only the tests the filter names, not a gate
```

`build.ps1`, in order: makes the patched SSH.NET package if it is missing
(`external/sshnet/build.ps1`), builds the solution (`dotnet build ssh.slnx -c
Release`), runs the unit/live tests when `-Acceptance` is not given (before
publishing, so a failing test stops the build before an exe is made),
publishes the single-file exe, checks the publish folder holds
exactly one `.exe`, copies it to the repository root as `GlitchPipe.exe`
(gitignored), sets it to Medium integrity and prints its size. When that
`GlitchPipe.exe` is running, it stays, and the new build is the one in
`artifacts\publish`, as the script says. The app makes a folder `GlitchPipe` beside the exe
that is started (PLAN.md 4.7): here `GlitchPipe\` in the repository root, or in `artifacts\publish`, both
gitignored. It has that copy's window places, last tabs and downloads, and its settings when it was
switched to them or there are none in `%APPDATA%`. `git clean -x` deletes it. With
`-Acceptance` it next starts the fixture (`up.sh`, which leaves alone what
already runs right), then runs `TerminalNativeTests` first and alone (their native
terminal windows disturbed the RDP size tests: with them in the background
the two tests failed `no stable rdp size`, with `TitleScrollerTests`' plain
window they never did), then the rest of the unit/live suite
(`TestCategory!=Acceptance&TestCategory!=WindowsRdp&FullyQualifiedName!~TerminalNativeTests`; the live
tests never stop the fixture) in the background while the acceptance suite
runs in the foreground. With `-Full`, the tests that stop and restart the
fixture (the five-tab and lost connection tests, and the two
reconnect-secret tests) then run in their own `dotnet test` process, so the
live tests never see the fixture down. The dependency report runs in the
background beside the tests (with `-NoTest`, once the exe is published) and is printed at the end. A table of
phase wall times is printed last, also when a phase fails (`SSH_TRX` writes
TRX files; see [Tests](#tests)). Every `dotnet test` it runs has a 10-minute
hang limit (`--blame-hang-timeout`): a test that runs that long (none does)
is ended with a mini dump of its test host and children under
`artifacts\test-results\<run>\`, and the run fails naming it, instead of
hanging the gate. `SSH_FIXTURE_UP`, its word to the acceptance tests that the
fixture is up, is cleared when it ends, and a test run trusts it only until
one of its tests stops the fixture. After the first run a plain `dotnet build
ssh.slnx -c Release` works too.

- **Settings that apply everywhere** are in `Directory.Build.props`: the target
  framework is named once (`SshTfm`, `net11.0-windows`), `TreatWarningsAsErrors`
  with `AnalysisMode` Recommended (so an analyzer finding fails the build; a
  suppression needs a one-line reason beside it), no Release symbols
  but the app's own (in `GlitchPipe.dll`, so that a crash report names the line), and the
  version (`Version`, shown in About; a tagged build takes the tag).
- **Packages:** `SSH.NET` comes only from `external/sshnet/packages`
  (`nuget.config` maps it there): upstream 2026.0.1, fetched by commit, with
  `external/sshnet/fkshh.patch` (Kerberos, agent and X11 forwarding, and
  more). Every change in it, with its files and tests, is in
  [The SSH.NET patch, change by change](#the-sshnet-patch-change-by-change).

  Changing the patch means a new package version in three places (the
  script's `$Version`, `version.json` in the patch, `Ssh.App.csproj`), because
  NuGet caches by id and version. When the script packs, it also writes
  `SSH.NET.<version>.patch.sha256` beside the nupkg: the patch's SHA-256 with
  LF endings. A later run with the same nupkg and a different patch throws
  rather than rebuild under the old version (NuGet's cache would keep it); a
  package without a stamp is deleted with its cache copy and rebuilt once. The
  cache is purged when the script packs, and in CI when it holds another
  checkout's build of the same version. Everything else comes from nuget.org at an
  exact version (MSTest), except the terminal control below.
- **The terminal control** (`external/terminal`) is not a package. Both DLLs,
  the managed `Microsoft.Terminal.Wpf.dll` and the native
  `Microsoft.Terminal.Control.dll`, are built from microsoft/terminal at a
  pinned stable release with `fkshh.patch` and **committed** in
  `external/terminal/bin` with `SHA256SUMS` and `BUILT-FROM` (the commit and the
  patch they were built from: `build.ps1` stops when either has changed since); `external/terminal/terminal.props`
  references them from `Ssh.App` and `Ssh.Tests`. The same build makes ConPTY's
  `conpty.dll` and `OpenConsole.exe` (the local tab's pseudo console; of the
  patch OpenConsole has the limits of one write, see
  [The terminal patch's limits](#the-terminal-patchs-limits), and compiles the
  keyword hook in the shared renderer and find's patterns in the text buffer, unused there), committed and shipped the same way: they
  unpack with the control, and `UnpackedCopies` cleans them with it. A normal
  build never builds them. To move to a new release (`check-updates.ps1`
  reports one), set `$Tag` and `$Commit` in `external/terminal/build.ps1`, run
  it, check that the patch still applies, run the whole suite, and commit
  `bin/`. The control is linked with Microsoft's PGO profile for the release
  branch (`$PgoDatabase`, passed to that one link by the patch's `FkshhPgd`
  property in `TerminalControl.vcxproj`; pinned by SHA-256; move it with `$Tag`
  to the newest `PGODatabase` for that branch), and the script fails if the
  linker used it for under 90 % of the functions. The script takes about three
  minutes from scratch and needs Visual Studio 2026 with the C++ desktop
  tools, **C++ Universal Windows Platform tools** (either the Visual Studio
  component `Microsoft.VisualStudio.ComponentGroup.UWP.VC` or the Build Tools
  one `Microsoft.VisualStudio.ComponentGroup.UWP.BuildTools`) and **Windows
  SDK 10.0.26100**, plus access to GitHub, Microsoft's package feed
  (`pkgs.dev.azure.com/shine-oss`) and nuget.org. What it works around: it
  restores with the terminal repo's own `NuGet.Config` only (this repository's
  `packageSourceMapping` would otherwise apply), adds nuget.org as a second
  source for the WPF wrapper's restore (the .NET 8 targeting packs are there,
  not in the terminal feed), builds the proxy project first (it generates
  `ITerminalHandoff.h`), and sets `_CL_=/WX-` because a newer compiler than
  Microsoft's warns on a few upstream lines.
  MSVC 14.52 has a code-generation bug: a function that inlines AVX2 code
  zeroes its own variables with AVX outside the check of the processor, which
  crashed the line feed on a processor without AVX (microsoft/terminal#21082).
  So the patch keeps `ROW::_init` out of line (`__declspec(noinline)` in
  `Row.cpp`), and the script disassembles the three native files and fails when
  AVX stands in a function not known to check for it. A function's jump table,
  which dumpbin shows as instructions too, does not count: addresses in a row of
  code further up in the same function. The check trusts those
  functions by name, so with a new compiler or terminal version look at them
  again. Once a Visual Studio update has the fix, take both out together; the
  check cannot tell you when: without the `noinline`, `_init`'s own guarded AVX
  stands in the line feed (`_DoLineFeed`) and is reported too. The bug is still
  there when the reported instruction comes before the `__isa_available`
  comparison.
- **COM interop** with the Remote Desktop control is declared by hand (no
  `COMReference`, `tlbimp` or `aximp`); its values are read from the type
  library, see [Reading the RDP control's type library](#reading-the-rdp-controls-type-library).
  In Windows PowerShell 5 the type-library snippet needs
  `using TA = System.Runtime.InteropServices.ComTypes.TYPEATTR;` and the same for
  `FUNCDESC`, because both names are ambiguous there.

### Publish

```powershell
dotnet publish src\Ssh.App\Ssh.App.csproj -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeAllContentForSelfExtract=true `
  -p:EnableCompressionInSingleFile=true `
  "-p:BuildTime=$([DateTime]::UtcNow.ToString('yyyy-MM-ddTHH:mm:ssZ'))" `
  -o artifacts\publish

icacls artifacts\publish\GlitchPipe.exe /setintegritylevel Medium
```

- What cleans up `artifacts`: `build.ps1` removes builds put aside there (`look`,
  `look-*`, `publish-*`) once they are a week old, but not one with settings in its `GlitchPipe` folder; the SSH.NET and terminal builds
  remove their source folders after a successful build (a failed one stays, to look
  into), and the terminal's symbols are kept in `artifacts\terminal-symbols`.
- `BuildTime` is the publish's UTC time, and with `-Version` the commit's; the About box shows it as local time
  (`AppVersion.BuildTime`).
- **A release's exe is the same, byte for byte, wherever it is built** from its commit with the same .NET SDK: `build.ps1 -Version` stamps the
  commit's time, and the SSH.NET package has no folder's name in its DLL and one fixed time in its zip (`external\sshnet\build.ps1`). The build prints the exe's
  SHA-256 (`sha256 of the exe: …`).
- **Not precompiled (ReadyToRun):** rejected. On the build VM's nightly gate a
  precompiled build reached `first-idle` 47–148 ms sooner a launch (12–37 s a
  night), but its publish took about 130 s longer on every gate, so the gate
  was slower, and the exe was 13.2 MiB bigger (91.7 against 78.6 MiB). Don't
  add it back without a VM nightly that shows a net gain.
- `IncludeAllContentForSelfExtract` is required on .NET 11 WPF single-file: the
  C++/CLI `DirectWriteForwarder.dll` does not load from inside the bundle
  (upstream [dotnet/wpf#11842](https://github.com/dotnet/wpf/issues/11842), open,
  Priority:1, not fixed as of 2026-11-25). It also carries the terminal's
  native `Microsoft.Terminal.Control.dll`. The whole bundle is extracted to
  `%TEMP%\.net\<the exe's name>\<hash>` (`GlitchPipe` for the exe built here) on the first start of a build, about 162 MB
  each, and .NET never deletes old ones. Each start of the app deletes the
  copies no one has started for a day (`UnpackedCopies`), there and in
  `Ssh.App`, `GlitchPipe-<tag>` and `Ssh.App-<tag>` beside it, on the build machine
  too. The SDK warns (`NETSDK1244`); that is expected. If the
  bug is fixed in a runtime pack update, drop the property and republish,
  keeping in mind that the cheap manifest fix would leave two or three DLLs
  beside the exe.
- The folder then holds exactly one file, `GlitchPipe.exe`: 78,387,209 bytes
  in release 261229.1, about 162 MiB without compression (worked out, not
  measured). Without `-Version` a republish differs by a few hundred
  bytes, because the `BuildTime` stamp is inside the assembly.
- **Single-file compression:** kept; it makes the exe 56.1 % smaller (measured
  2026-11-29: 187,035,010 bytes plain). The bundle then extracted 470
  files (175,511,563 bytes); without the 221 files of the other languages it is
  251 files, about 162 MB (worked out 2026-12-27 from an unpacked copy).
  Start to window visible: first start median 1,040.7 ms
  compressed against 720.7 ms plain (+320.0 ms, inside the 1.5 s allowance);
  warm start median 471.8 ms against 457.2 ms (+14.6 ms, 3.2 %, inside the
  50 ms allowance). A focused run (`build.ps1 -Acceptance -Only`) publishes
  without it, because compressing is the slowest part of a publish; gates and
  releases test and ship the compressed exe.
- **Medium integrity:** a checkout can carry a Low mandatory label (a
  sandboxed or downloaded workspace). A Low-integrity exe cannot create its
  single-file bundle folder in `%TEMP%` and exits before the window appears;
  copying the exe into another Low folder applies that folder's label again.
  See also [A Low integrity label](#a-low-integrity-label) for the tests.
- The exe is unsigned, so a fresh build can get SmartScreen's "Windows
  protected your PC"; "More info → Run anyway" is expected.
- **Release versions:** `.\build.ps1 -Version 261129.1` stamps a release tag
  `YYMMDD.N` (the build's date and its number that day). The tag is the
  Product version (`InformationalVersion`, without the SDK's `+<commit>`
  suffix). The file and assembly version is `YY.MMDD.N` (`26.1129.1`), because
  Windows version parts stop at 65535. A bad date or `N` outside 1–65535 fails
  before anything builds. Without `-Version` the build is `0.1.0` from
  `Directory.Build.props`, with the commit appended to the Product version.
- **Publishing:** `.\build.ps1 -Version <tag> -Release` (with whatever test
  switches the run needs) creates the Forgejo release for that tag after a
  green run, with the exe attached as `GlitchPipe-<tag>.exe` and its SHA-256
  as `GlitchPipe-<tag>.exe.sha256` (sha256sum's format), through
  `ci\publish-release.ps1`. It needs `FORGEJO_TOKEN`, a token that may write
  this repository's releases, and the tag's own commit checked out with
  nothing changed. The tag must already be pushed and carry the
  release's text ("To publish a release", [CI](#ci)), and an existing release
  is never overwritten. Normally a release is published from CI
  instead (see [CI](#ci)).
- **Signing a release:** releases are signed with the user's own key, which
  neither the release server nor CI holds: by hand, as here, or by the signing Pi
  (below). By hand the key is on the user's PC, in the keys folder ([Infra](#infra)):
  `tools\release-signing\new-update-key.ps1` makes `glitchpipe-update.key`
  (PKCS#8, encrypted with the passphrase, or plain when it is left empty) and
  `glitchpipe-update.pub` and prints the base64 public
  key to add to the list in `src\Ssh.App\UpdateKey.cs` (it never overwrites an existing
  key; `-Folder` puts the pair elsewhere);
  `tools\release-signing\sign-release.ps1 -Tag <YYMMDD.N> -Sha256 <hash>` downloads the
  published exe and its `.sha256`, refuses it unless it is the file with that hash, asks the passphrase
  (never for a plain key, so it can run unattended), signs the exe (ECDSA
  P-256 over its SHA-256; the name is not in it) and uploads the signature as `GlitchPipe-<tag>.exe.sig`
  (with `-NoUpload` it writes `<exe>.sig` beside the file instead; a release that has its `.sig` is refused). The hash is what the build said, never what the release's page says: the
  end of the release run's log has it (`sha256 of the exe: <hash>`), and `ci\publish-release.ps1`
  prints the whole command. The passphrase is asked and never
  stored, and the token is never printed. A release without a `.sig` is never
  offered by the app (PLAN.md Updates).
- **The build record, `GlitchPipe-<tag>.build.txt`:** `build.ps1 -Version` writes `artifacts\publish\build.txt` with `ci\build-record.ps1` right after the publish,
  from the publish's own list of parts (`obj\…\win-x64\GlitchPipe.deps.json`, which is in the exe) and the files that say what SSH.NET and the terminal control were built from. Both ways to
  publish attach it when it names the SHA-256 of the exe they publish. When it cannot be made or attached, the release goes on without it and the log has a warning. Releases are
  public: every value is checked for its form, so no machine's name, user's name or path gets in.
- **The old name, `Ssh.App-<tag>.exe`,** is on the pages up to 261227.1 (PLAN.md Updates). A release is whole when it has an exe and its
  `.sha256`: `check_whole` in `gate.sh`, `glitchpipe-signer.py` and `sign-release.ps1` go by that. The app still looks for the old name when the
  new one is not there (`UpdateCheck.Choose`).
- **Unattended signing:** the Pi at SIGNER_HOST signs new releases itself:
  `tools\release-signing\pi-signer\` (installed with its `install.sh` as root)
  puts `glitchpipe-signer.py` in `/opt/glitchpipe-signer/`, run as the system
  user `glsigner` the moment CI tells it of a release, and hourly, for an upload that
  failed. CI's publish step (`ci/runner/gate.sh`) runs
  `ssh signer '<tag> <sha256>'` with the runner's own `pi_trigger` key, which the Pi locks
  to `trigger.sh` (user `gltrigger`): it only drops an empty request file named after
  a `YYMMDD.N` tag and the exe's SHA-256 on the build machine, and `glitchpipe-signer.path` starts the signer on it. CI does so before it
  makes the release, so that the hourly check can sign one whose run was cut, and again when the files are up. The Pi's
  host key is pinned in the runner's `known_hosts` (from `SIGNER_HOSTKEY`
  in `infra.env`). It signs each `YYMMDD.N` release not older than
  `/var/lib/glitchpipe-signer/min-tag` that is whole and has
  no `.sig` yet, when its exe is the file CI told it of; a release CI has not told it of stays unsigned, whatever
  stands on its page. When CI could not reach it (six tries in two minutes), the run's log has a warning with the line to run on the CI box
  as `runner`. What it was told and what it signed is in `releases.json` beside the key: **a tag is signed for one
  exe only.** A signed release that must change gets a new number. It refuses a key
  whose public half is not in `UpdateKey.cs` (its own copy: `PUBLIC_KEYS`). The key (`glitchpipe-update.key`,
  no passphrase) and a Forgejo token (`token`) are in
  `/var/lib/glitchpipe-signer/` (0700, `glsigner` only), put there by the
  user. `journalctl -u glitchpipe-signer` shows what it signed; `--dry-run`
  says what it would sign. A damaged `releases.json` stops it: mend it (`{"told": {}, "signed": {"<tag>": "<sha256>"}}`; the journal has every tag it signed with its hash), then `systemctl reset-failed glitchpipe-signer.service` and
  `systemctl restart glitchpipe-signer.path`.
- **The spare key.** An installed app takes an update only from a key it already knows, so a key that
  is lost or stolen can be replaced only by one that was in `UpdateKey.cs` before. The user makes the spare with
  `new-update-key.ps1 -Folder <a USB stick's folder>` and a passphrase, and keeps it off every computer; only its public half is ever handed on.
  An app only ever looks at the latest release, so a copy that was not started for weeks skips the ones between, and takes that latest release only from a key it already
  knows: that is the spare.
  - *The signing key is lost:* the next release brings two new keys in `UpdateKey.cs`, one for the Pi and a new spare, beside the old spare; the lost one's line
    goes. Sign it, **and every release after it until few old copies can be left**, by hand with the old spare (`sign-release.ps1 -Folder <the stick's folder>`). Only then the Pi gets its
    new key: `PUBLIC_KEYS` in `glitchpipe-signer.py` has it, `install.sh` is run there again, and the user puts the key file in place. From that release on a copy that has taken none signed with
    the old spare needs a download by hand. The key in README's check is the old spare's until then, the Pi's new one after it.
  - *It is stolen:* first revoke the Forgejo tokens that lay beside it (on the Pi, and in the keys folder when it was taken from there), stop the Pi (`systemctl disable --now
    glitchpipe-signer.timer glitchpipe-signer.path`) and delete the key file on it (`install.sh` starts the signer again wherever one lies). Then the same, with a new token for the Pi. A copy that has not taken a release since
    still trusts the stolen key, so say so on the releases page too.
  - A copy from before the first release that carries the spare knows only the Pi's key. Neither case has a cure for it but a download by hand.

### Updates

`check-updates.ps1` reports what has moved since the pins were chosen: a newer
.NET SDK, a newer WindowsDesktop (WPF) runtime pack on nuget.org, outdated NuGet
packages, vulnerable ones (transitive included), a newer stable SSH.NET release
than the base in `external/sshnet/build.ps1`, a newer stable
microsoft/terminal release on the line `external/terminal/build.ps1` pins (1.25: fixes, security
ones too, to be taken soon) and, apart from it, one of a newer line (a move of its own), a
newer PGO profile for that release's branch, a
newer stable release of a package the app ships without naming it
(`BouncyCastle.Cryptography`, which SSH.NET brings along at the lowest version
it accepts), a newer Forgejo runner than `ci/runner/install.sh` pins (the
newest by version: an older line still gets releases), a newer release of a
workflow action within its pinned major (in `.forgejo/workflows` and `.github/workflows`), and the state of dotnet/wpf#11842.
A workflow action is pinned by its release's 40-digit commit, with `# v3.x.y`
behind it, never `@v3`: a tag can be moved to other code, and that code runs
as the user that holds the build machine's key. So its fixes come only when
the pin is changed, in every workflow file that has it; another major is a
note only, and a decision. The runner's own download is held to `SHA256` in
`ci/runner/install.sh`, which changes with `VERSION`. It reads `SshTfm` and
the installed SDK, restores into `obj/`, and changes nothing else. A
vulnerable package is an `[update]` line naming its version, advisory severity
and URL; a clean graph is `[ok] no vulnerable packages (transitive included)`.
A failed query is `[unknown] could not check vulnerable packages` (or `for package
updates`) rather than a false clean line. SSH.NET is left out of the package list on purpose: the
local `fkshh` build always sorts below upstream's plain `x.y.z`, so it would
look outdated on every run.

An `[update]` is information, not a failure. `.\build.ps1` runs the report
quietly at the end, printing the `[update]` lines or `dependencies: no
updates`; an offline build reports `not checked` after a five-second probe.
Run the script directly for the full detail; only then it also tries our changes on upstream's
newest code: the SSH.NET commits (below), and with `external/terminal/try.ps1` the terminal patch
on the newest preview of a newer line and on `main`. On 2026-12-28 all 32 files fitted 1.26's preview, and
8 conflicted on `main`, most of them in the rewritten WPF host. That the text fits does not say
that it compiles or works. A newer WindowsDesktop pack only
reaches the app after a rebuild and republish, since the exe is
self-contained.

### Changing SSH.NET

Our changes to SSH.NET are commits, one for each purpose, on the branch `fkshh`
of the repository `sshnet`, beside this one on the same server. The branch starts
at the release in `external/sshnet/build.ps1` (`$Commit`).
`external/sshnet/fkshh.patch` is written from it by `external/sshnet/patch.ps1`
and never edited by hand; the build needs only the patch.

**A change:** in a clone of `sshnet`, on `fkshh`:

1. Commit the change with `git commit --fixup=<the commit it belongs to>`, or
   as a commit of its own when it has a new purpose. Its message says what it
   does, what proves it, and when it can go.
2. Put the new number into `version.json`, a fixup of the last commit, whose
   message names it too. Then `git rebase -i --autosquash 2026.0.1`.
3. Here: the same number in `build.ps1` (`$Version`), `Ssh.App.csproj` and
   PLAN.md, and `external\sshnet\patch.ps1 -From <the clone>`.
4. When it is merged, tag the branch with the version (`2026.0.1-fkshh.43`) and
   push both. The branch is rewritten each time, so `git push
   --force-with-lease`; the tags keep what every version was made of.

**A new release of SSH.NET:** `external\sshnet\patch.ps1 -Try <tag>` says
beforehand which commits conflict, and `check-updates.ps1` says it at every full
run for upstream's development branch. Then, in the clone:

```
git config rerere.enabled true
git fetch https://github.com/sshnet/SSH.NET.git tag <new>
git rebase --onto <new> 2026.0.1 fkshh
```

It stops at each commit that conflicts, and git remembers the answers for the
next time (`rerere`). The commit says when it can be dropped. Then steps 2 to 4,
with the new tag's commit in `$Commit` and `<new>-fkshh.1` as the version, and
the whole suite. `build.ps1` stops when a sentence or name that the app relies on is gone
(`external/sshnet/relied-on.txt`); it looks when it packs, so an edit of the list alone is not checked. The app also reaches SSH.NET internals by reflection
(`Session.OpenShellWithEnvironment`), which no conflict shows:
`Shell_advertises_xterm_256color_and_truecolor` must pass.

**Tried on 2026-12-27** on upstream's development branch (`39551916`,
2026-12-19), not built or tested: 3 of the 13 commits conflict, in
`ShellStream.cs`, `Session.cs`, `ChannelForwardedTcpip.cs` and
`ProtocolVersionExchange.cs`, which upstream has moved into `Session.cs`.

### The SSH.NET patch, change by change

What each version up to fkshh.42 changed; from then on the commits say it. Files
are under `src/Renci.SshNet/`; **new** marks files that are ours alone. "No test"
means none was found that would fail without the change: check that one by hand.

| Version | What it does, and why | Files | Proven by | Drop it when |
|---|---|---|---|---|
| fkshh.1 | Kerberos login (`gssapi-with-mic`), with the tickets from the app's `IGssapiContext` | **new:** `GssapiWithMicAuthenticationMethod`, `IGssapiContext`, `Messages/Authentication/Gssapi*`, `RequestMessageGssapi`; `Session`, `SshMessageFactory` | `Kerberos_*` (LiveTests) | upstream has `gssapi-with-mic` |
| fkshh.1 | agent and X11 forwarding (`SshClient.ForwardAgent`, `ForwardX11`): a channel the server opens, bound to a stream | **new:** `Channels/ChannelStreamForwarding`, `AgentChannelOpenInfo`, `AgentForwardingRequestInfo`; `ChannelSession`, `ChannelTypes`, `ChannelOpenMessage`, `ISession`, `Session`, `SshClient` | `A_forwarded_agent_signs_for_the_server`, `X11_reaches_the_local_x_server_only_with_the_sessions_cookie` | upstream has both, with a stream per channel and fkshh.2's and .4's limits |
| fkshh.2 | such a channel is refused until the server has accepted the forwarding request | **new:** `ForwardingGate`, `ForwardingGates`; `ChannelSession`, `ChannelStreamForwarding`, `SshClient` | `Refused_channels_send_the_open_failure` (it reads the patch) | with fkshh.1's forwarding |
| fkshh.3 | a dynamic forward holds the server's first bytes until the SOCKS reply is sent | `ChannelDirectTcpip`, `IChannelDirectTcpip`, `ForwardedPortDynamic` | no test for the order; `Local_and_dynamic_forwards_reach_the_server_side` covers SOCKS | upstream keeps that order |
| fkshh.4 | forwarded channels read at most 32 KiB, whatever packet size the server names; packet size 0 is refused; agent and X11 channels run on their own threads | **new:** `ChannelLimits`; `ChannelDirectTcpip`, `ChannelForwardedTcpip`, `ChannelStreamForwarding`, `SshClient` | `Forwarded_reads_are_bounded`, `No_channel_reads_into_a_server_sized_buffer`, `Forwarded_agent_channels_are_bounded_and_off_the_pool` | upstream bounds the read buffer (the threads go with fkshh.1) |
| fkshh.5, .8 | a refused forward target raises the server's reason, with the reason code in words (`administratively prohibited: …`) | `ChannelDirectTcpip` | `A_refused_target_is_named_and_cleared_by_a_good_connection`, `An_rdp_tab_asks_its_jump_hosts_first` (part 3) | upstream's `Open` throws with the reason |
| fkshh.6, .21 | a password method that asks during the login, tries again on the same connection, and says whether the password was accepted (for a second factor) | **new:** `PromptedPasswordAuthenticationMethod` | `A_prompted_password_*`, `A_password_then_a_code_asks_the_code_in_the_terminal` | upstream's password method can ask |
| fkshh.7 | the time a user takes over a host-key question does not count against the key exchange's timeout | `Session` (`WaitForKeyExchange`) | `A_slow_host_key_answer_still_connects` | upstream's wait allows for it |
| fkshh.9 | an SFTP client on an open connection (`OpenSftpClient`), `ResolvePathAsync`, `SftpFileStream.MaxReadAhead` | `BaseClient`, `SshClient`, `SftpClient`, `Sftp/SftpFileReader`, `Sftp/SftpFileStream` | `An_sftp_client_borrows_the_connection` | upstream can share a session between clients |
| fkshh.10 | `SftpClient.LiteralPaths`: a path is sent as typed, so an action hits a link and not its target | `SftpClient` | `A_link_is_removed_not_its_target` | upstream stops resolving paths first |
| fkshh.11 | `SftpFileAttributes.LongName`: the `ls -l` line, which holds the owner's and group's names | `Sftp/SftpFileAttributes`, `Sftp/Responses/SftpNameResponse` | `The_server_side_lists_a_folder` | upstream exposes it |
| fkshh.14, .16 | a shell's receive window reopens as the terminal reads, so a slow terminal slows the server and not the connection; what stderr uses is given back at once; a read's window adjust never throws | `Channels/Channel`, `ShellStream` | `A_slow_terminal_leaves_the_connection_free` (.14); no test for .16 | upstream paces the window by the reader |
| fkshh.15 | `ForwardedPortLocal.AcceptFilter`: a jump tunnel answers only this app | `ForwardedPortLocal` | `A_tunnel_forwards_a_local_port_through_a_jump_host` | upstream has a filter |
| fkshh.17, .18 | a send waits for the server's window without a time limit (a program that stops reading no longer ends the tab after 10 s) and ends when the channel closes; an SFTP client on a connection opens with a time limit | `Channels/Channel`, `BaseClient`, `Session`, `SshClient` | `A_program_that_stops_reading_keeps_its_tab` | upstream's wait has no limit and sees the close |
| fkshh.19 | each forwarded connection is served on a thread of its own, so two arriving together do not wait for each other | `ForwardedPortDynamic`, `ForwardedPortLocal`, `ForwardedPortRemote` | `Local_and_dynamic_forwards_reach_the_server_side` (the bursts; not the remote forward) | upstream serves them apart |
| fkshh.20 | `BCrypt` is public, to encrypt a key from New Key… | `Security/Cryptography/Bcrypt` | `A_new_key_reads_back_with_its_pub_and_is_kept_to_its_owner` (the app does not compile without it) | upstream makes it public, or writes keys itself |
| fkshh.22 | `MeasureRoundTrip`, `RoundTrip`, `LowestRoundTrip`: times the reply to a keepalive request, for the latency figure (replaced .12 and .13, which asked Windows) | `BaseClient`, `Session` | `A_shared_shell_runs_on_the_same_connection` | upstream times one |
| fkshh.23 | `CopyDataAsync`, `SupportsCopyData`: the server copies a file itself (`copy-data`) | **new:** `Sftp/Requests/ExtendedRequests/CopyDataRequest`; `Sftp/ISftpSession`, `Sftp/SftpSession`, `SftpClient` | `A_server_copies_to_itself` | upstream has `copy-data` |
| fkshh.24 | what the server sends a forwarded connection waits in a queue bounded by a 2 MiB window, and a writer of its own passes it on, so a local program that stops reading holds up neither the connection nor its closing; what came before a close still reaches the program; a program behind a remote forward is told when the far side has finished; no channel sends data or a window adjust after its own close, for which OpenSSH ends the connection; 128 connections may arrive at once, not 5 | **new:** `Channels/ForwardedOutput`; `Channels/Channel`, `ChannelDirectTcpip`, `ChannelForwardedTcpip`, `ChannelStreamForwarding`, `ForwardedPortDynamic`, `ForwardedPortLocal` | `A_program_that_stops_reading_keeps_its_tab` (L); D and R tried by hand on 2026-12-23 | upstream does not write to the program on its receive thread |
| fkshh.25 | a message that cannot be read ends its connection as an `SshConnectionException` (`the server sent a message that cannot be read`), one on the file transfer's channel fails what waits there as an `SshException`, and the latency measurement never throws; an answer without what was asked (no name for a path, "ok" to an open or a stat, more of a file than was asked, a file handle that fills a packet) is an `SshException` too; an upload that ends as the last answers come in waits for every one of them; `SftpClient.OpenUploadAsync`: a file that stays open for writing, setting its attributes and closing | **new:** `Sftp/SftpUploadFile`; `Session`, `SubsystemSession`, `SftpClient`, `Sftp/ISftpSession`, `Sftp/SftpSession`, `Sftp/Requests/SftpReadRequest` | no test; tried by hand on 2026-12-24 against servers on this PC that answer wrongly | upstream wraps what its parsers throw, and has a file that uploads through one open handle |
| fkshh.26 | an open upload takes another file's bytes on the server (`SftpUploadFile.CopyFromAsync`, `copy-data` through the open file; `CopyDataAsync` shares its blocks), and a folder is made with its permissions (`SftpClient.CreateDirectoryAsync` with a mode) | `SftpClient`, `Sftp/SftpUploadFile`, `Sftp/ISftpSession`, `Sftp/SftpSession`, `Sftp/Requests/SftpMkDirRequest` | `A_server_copies_to_itself` | upstream has both |
| fkshh.27 | the end of a connection never waits for a send that the server holds: the socket is closed under it, the send ends with the reason, and what the receive thread tells the others comes after; a send that waited for a channel's window when the channel was disposed ends as one on a closed channel; an SFTP answer above 1 MiB is not read (`the server sent a message that cannot be read`); a folder's list that is cancelled closes the folder; a forwarded port whose stop throws keeps neither the others nor the connection open; `OpenUploadAsync` with `CreateNew` asks for an empty file too, as `UploadFileAsync` does, for a server that takes no notice of `CreateNew` | `Session`, `Channels/Channel`, `Sftp/SftpSession`, `SftpClient`, `SshClient` | `A_server_without_sftp_says_so` (the 1 MiB limit); the rest tried by hand on 2026-12-24 against servers on this PC | upstream closes a socket without waiting for its sender, and limits an answer |
| fkshh.28 | a login waits for people: the connection's timeout does not run while a keyboard-interactive question is open, and the server has 120 s for a password, an answer or the request for a question; a login with more than 50 questions ends; a cancelled connect closes its connection at once, in the key exchange and the login too | `Session` (`WaitForLogin`), `BaseClient`, `KeyboardInteractiveAuthenticationMethod`, `PromptedPasswordAuthenticationMethod` | no test; tried by hand on 2026-12-24 against a server on this PC | upstream does not count the time a question is open, and its connect can be cancelled in the login |
| fkshh.29 | a side of a forwarded connection that has finished sending still gets its answer: the server is told, and the connection ends when both have finished, when the program is gone, or with the forward or the tab; a channel the server opens gets exactly one answer, `connect failed` when its target is down or no forward takes it, `resource shortage` above 64 agent and X11 channels or 1,024 connections through remote forwards, refused before a thread is made; a remote forward takes a connection by its port, whatever way the server writes its address; a send that waits for the server's window ends when its local end is gone; lowering `MaxReadAhead` slows the file being read; all forwards of a connection stop side by side; closing a shell that prints does not hold up the connection's other channels; a password question is asked on a thread of its own and ends with its connection; a forward listens on `0.0.0.0`, `::` and `*` too, which the name lookup refuses; a lost connection lets go the programs behind remote forwards as well | `Session` (`OnChannelOpenReceived`), `SshClient`, `ForwardedPort`, `ForwardedPortLocal`, `ForwardedPortDynamic`, `ShellStream`, `ForwardedPortRemote`, `ChannelLimits`, `Abstractions/SocketAbstraction`, `Channels/Channel`, `ChannelDirectTcpip`, `ChannelForwardedTcpip`, `ChannelStreamForwarding`, `ForwardedOutput`, `Messages/Connection/ChannelOpen/ChannelOpenMessage`, `Sftp/SftpFileReader`, `PromptedPasswordAuthenticationMethod` | `Local_and_dynamic_forwards_reach_the_server_side`, `Forwarded_agent_channels_are_bounded_and_off_the_pool` and `A_password_then_a_code_asks_the_code_in_the_terminal` cover the ordinary ways; the rest tried by hand on 2026-12-24 against a server on this PC | upstream's forwards pass a half-close on, refuse what they do not take and bound what a server opens; its shell closes its channel outside its lock |
| fkshh.30 | a disconnect while a forward is being removed no longer fails half-way (the jump host's connection and the keys stayed); a forwarded connection's window is sent again when a key exchange took longer than the timeout; a program that connects as its forward stops is let go | `SshClient` (`OnDisconnected`), `Channels/Channel` (`Consumed`), `ForwardedPortLocal`, `ForwardedPortDynamic` | tried by hand on 2026-12-24 against a server on this PC | upstream copies its list of forwards, retries the window, and counts a connection with `TryAddCount` |
| fkshh.31 | every address of a name is tried, the next one 250 ms after the one before or at once when one fails (`HostSocket.ConnectAsync`, which the app's port check uses too); `ReceivedWhileWaiting` and `GiveUp`: whether an answer is due while nothing comes, and ending such a connection as a loss for all its users; a round-trip request that a long key exchange held back is asked again; what a port says instead of an SSH identification is kept (`SshConnectionException.ReceivedText`); a refused forward is reported before its program's connection closes; a proxy that is still trying when the time is up ends as a time-out, one that hangs up says so, one that answers without a reason phrase is understood, its user and password go as UTF-8, and an IPv6 target has its brackets in `CONNECT`; a request whose channel the server closes in place of an answer is refused at once, not after the timeout; what is sent on a connection that is over fails with the reason the server gave, which `EndedWith` tells too, a key that was taken as the connection ended counts as taken; a SOCKS5 login that is hung up on or answered with another version byte is judged by its second byte alone, a name SOCKS4 cannot be given is the target's, an HTTP proxy's lines are bounded (8 KiB), and the page it may send first is read away in pieces | **new:** `HostSocket`; `PrivateKeyAuthenticationMethod`, `Channels/ChannelSession`, `Connection/ConnectorBase`, `ProxyConnector`, `HttpConnector`, `Socks4Connector`, `Socks5Connector`, `ProtocolVersionExchange`, `Common/SshConnectionException`, `BaseClient`, `Session`, `ForwardedPortLocal` | `A_target_the_jump_host_cannot_reach_is_named_and_retryable` (the jump host's reason); the rest tried by hand on 2026-12-24 against servers on this PC | upstream tries addresses side by side, counts unanswered keepalives, and says what a port sent |
| fkshh.32 | a file channel that is closed here tells whoever still waits for an answer on it at once (`ObjectDisposedException`), not after the time limit; a read ahead that fails after its stream was closed leaves no fault that nobody looks at; a folder list whose client is closed meanwhile ends as any other request | `SubsystemSession` (`Disconnect`), `Sftp/SftpFileReader` (`Dispose`), `SftpClient` (`ListDirectoryAsync`) | tried by hand on 2026-12-25 against a server on this PC that hangs and cuts | upstream signals its waits when a session is disposed, and watches the reads it leaves behind |
| fkshh.34 | a remote forward's target may be a name: it is looked up at each connection and its addresses are tried until one answers (`HostSocket`), so a name that is not found fails that connection and not the forward, and connections that arrive during a lookup share it; the server is asked for `localhost` by that name; a reply to a global request goes to the request it answers, in the order they were sent, so that two remote forwards which start or stop together do not take each other's; `ForwardedPortRemote.IsRefused` tells the server's refusal from a time-out or a lost connection, and a start whose answer comes after the time limit gives the port back; a forward that did not start no longer reports the connection's end | `ForwardedPortRemote`, `ForwardedPort`, `HostSocket`, `Channels/ChannelForwardedTcpip`, `Channels/IChannelForwardedTcpip`, `Session`, `Messages/Connection/GlobalRequestMessage` | tried by hand on 2026-12-26 against a server on this PC and a real sshd | upstream looks the target up at each connection, and matches its replies to their requests |
| fkshh.36 | a dynamic forward answers a program whose target is refused with the SOCKS failure, knows SOCKS4a, refuses other commands than CONNECT, and gives on what a target said before the server closed the connection at once; a forwarded connection waits for its target as long as the server tries (a jump tunnel keeps the time limit), and one that is given up before the server has answered is closed when the answer comes; a shell whose server sends more than twice its window ends the connection; a refused session channel says the server's reason; a remote forward that was given up gives its port back after a long key exchange too | `ForwardedPortDynamic`, `ForwardedPortRemote` (`GiveBack`), `Channels/ChannelDirectTcpip`, `Channels/ClientChannel`, `Channels/ChannelSession`, `Channels/Channel`, `ShellStream` | tried by hand on 2026-12-26 against a server on this PC | upstream answers and waits so, and holds a shell to its window |
| fkshh.37 | a copy on the server that fails says so at once and with its own reason: the files are closed without waiting for the answer, except the target's after a copy that went through; an agent or X11 channel whose local end fails in any way is refused; a program that connects as its forward stops is told that, not of a disposed object; a forwarded connection is closed whatever a callback throws; a Kerberos login ends after 20 answers of the server; the files keep upstream's byte-order marks, so the patch no longer touches their first lines | `SftpClient` (`CopyDataAsync`), `Sftp/SftpUploadFile` (`CopyFromAsync`), `Channels/ChannelStreamForwarding`, `Channels/ChannelDirectTcpip`, `Channels/ForwardedOutput`, `GssapiWithMicAuthenticationMethod` | tried by hand on 2026-12-27 against a server on this PC | upstream has none of these parts without the patch, except the stopped forward |
| fkshh.38 | the environment variables, agent and X11 forwarding and the shell are asked for together (`ShellStream.RequestShell`), and the answers are taken in the order of the requests; a forwarding's gate opens on its own yes. A request is never sent after the channel's own close, for which OpenSSH ends the whole connection | `Channels/ChannelSession`, `Channels/Channel`, `ShellStream` |
| fkshh.39 | in the Diffie-Hellman group exchange a group of another size than asked for (2048 to 8192 bits) is refused before the client's value is sent; when the two sides have nothing in common the exception carries everything the server offered (`SshConnectionException.ServerOffer`); a command may serve the files in place of the `sftp` subsystem, and one that ends or prints text first says so with its own words (`SftpCommandException`) | `KeyExchangeDiffieHellmanGroupExchange`, `Session` (`OnKeyExchangeInitReceived`), `Common/SshConnectionException`, `SubsystemSession`, `SftpClient`, `SshClient`, `Common/SftpCommandException` |
| fkshh.40 | no change in the code: the package is the same on every machine that packs it | `external/sshnet/build.ps1` |
| fkshh.42 | fewer waits in a row on a slow line: an OpenSSH server is asked for a folder's names two requests at a time, and no server's close is waited for, so a small folder takes two waits there and not four; `SftpUploadFile.WriteAndCloseAsync` sends a small file's writes, its time and its close together and then takes the answers; a refused time is returned, a refused write or close is thrown | `SftpClient` (`ListDirectoryAsync`, `WriteStreamAsync`), `Sftp/SftpUploadFile` | no test; tried by hand on 2026-12-27 against made-up answers in memory | upstream asks ahead for a folder's names, and has an upload that does not wait before its close |

### The terminal patch's limits

The control holds its lock for the whole of one write (one `TerminalSendOutput`;
in OpenConsole one `WriteCharsVT`), and the window waits for that lock. So
`external/terminal/fkshh.patch` limits what one write can ask for (PLAN.md 6).
`OutputStateMachineEngine::BeginWrite`, called where a write comes in
(`Terminal::Write`, `WriteCharsVT`), gives each write full limits again; a macro
belongs to the write that calls it. What goes over is left out, without an error.

| Limit for one write | Where |
|---|---|
| 262,144 characters of macro text, whatever number of calls | `MacroBuffer::InvokeMacro`, `_macroTextLeft` |
| 4,000,000 letters repeated by REP | `OutputStateMachineEngine`, `_repeatedLeft` |
| 2,000,000 rows copied, filled or changed (a scroll of 100 rows between margins is 100), or other work that takes as long | `AdaptDispatch::_TakeRows` |
| 400,000,000 sixel pixels | `SixelParser::_takePixels` |
| 262,144 characters of answers (reports, colours, device attributes) | `AdaptDispatch::_Answer` |

One frame, which also needs the lock, draws at most 32 characters of a cell, and
at most 65,536 characters beyond the fourth of their cells
(`AtlasEngine::PaintBufferLine`). The text itself keeps them all.

A read of 32 KiB of ordinary output comes nowhere near them. The rest is speed
with the same result:

- `AdaptDispatch::_CopyRect` copies cells inside margins (scrolls, inserted and
  deleted characters and columns, DECCRA) by the row, where upstream goes cell
  by cell; a scroll of 300 x 100 cells takes some 20 µs. One difference: a wide character cut by the edge of
  the area becomes a space there, and no longer spills over the edge.
- `TextBuffer::ClearScrollback` takes rows back instead of blanking them, so an
  erase after a long history reads only the rows in use.
- The selective erases, DECCARA and DECRARA go by the run of cells with the same
  attributes, not by the cell.
- `TextBuffer::_PruneHyperlinks` looks for links that are gone once for many of
  them (half the length of the buffer, 1,000 to 16,000), not for every row that
  scrolls out with one. The link that is open, and that of the saved cursor, stay.
- A bell, a title and a note without a callback do nothing (upstream throws and
  catches).

`AdaptDispatch::_WriteToBuffer` is upstream's to the letter: a change there costs
its part of the PGO profile, and plain output some 5 %. A change anywhere can
also move the small functions of the output path by a few bytes and cost some
3 %, so measure after every change, in turns with the build before. The same
source gives the same code.

When moving to a new release, look at every new place that copies or fills
rows in `adaptDispatch.cpp`: it needs `_TakeRows` too.

### What the terminal patch changes in the WPF host

Windows Terminal's own control does most of the first ones; its WPF host at this
release does not. Most of the last ten are in the core or ours alone. Upstream's main branch (1.27) has a new
host (`HwndTerminal.cpp`), built on Windows Terminal's `ControlCore` and `ControlInteractivity`: when it reaches a release,
look at each of these first, and at the list below the table (it is not in 1.26's preview of 2026-12-22;
`external/terminal/try.ps1` says which files conflict). What is decided about it is in PLAN.md 10.

| Change | Where | On main |
|---|---|---|
| The wheel is arrow keys on the alternate screen (`?1007`), and `MK_SHIFT` in a message counts as Shift | `HwndTerminal::_CanSendVTMouseInput` | the wheel; Shift by the key only |
| The wheel scrolls by Windows' setting: -1 a page, 0 nothing, any number of lines, small steps add up | `TerminalControl.xaml.cs` | the wheel over the terminal |
| A left press captures the mouse; a mark ends at the view's edge | `HwndTerminalWndProc`, `_MoveSelection` | yes |
| A drag ends at the nearest edge of a cell, also where a program has the mouse (Windows Terminal does not then), and always takes the letter it began on along (Windows Terminal leaves it out in a drag down and to the left) | `_MoveSelection`, `Terminal::FkshhDragSelection` | as Windows Terminal |
| A click counts from the last press, by the message's time | `_StartSelection` | by the wall clock when it is handled |
| OSC 52: the window's thread copies, without the terminal's lock (`WM_FKSHH_COPY`; the app sees that message in `SessionView.TerminalMessageHook` and says it) | `Initialize`, `_fkshhCopyWaitingText` | by a callback |
| Drawing that failed starts again: in software, then when shown or focused (`WM_FKSHH_RENDER_FAILED`) | `_fkshhRenderFailed`, `_fkshhResumePainting` | in software only |
| Input methods get the cursor's place on the screen | `TsfDataProvider::GetCursorPosition` | yes |
| The write callback has a length, so a NUL gets through | `_WriteTextToConnection`, `TerminalContainer.OnWrite` | yes |
| A keyword regex has 384 of ICU's units for one scan (some 64 ms), then it is left out until the keywords are set again | `Terminal::FkshhRescanKeywordRegexes` | |
| A narrower terminal loses no history: the main buffer is made as high as can be (memory is only reserved), and after the text is in lowered to what the text and the screen below it need, at least screen and setting, at most 32,767 rows. There the oldest rows go and the screen keeps its place, as ConPTY goes on at its own row | `Terminal::UserResize`, `TextBuffer::LowerHeight`, the end of `TextBuffer::Reflow` | cut at screen and setting; no buffer stops at 32,767 rows any more, so "as high as can be" needs another number |
| The find highlights move with the text once the history is full, and go with a resize and an erased history; the move is made once a frame, not for every line. The main screen's wait while the other screen is up | `Terminal::NotifyBufferRotation`, `_fkshhMoveSearchHighlights`, `UseAlternateScreenBuffer`, `UseMainScreenBuffer` | not moved; Windows Terminal searches again when output pauses |
| A repeated search goes on from this screen's current match, also with marked text (`Search::Reset` starts at the mark), and can leave the view where it is (`FkshhSearch`'s `scroll`) | `FkshhSearch` | starts at the mark |
| Find with a pattern has a search of its own. The text is copied and a line ends where its text does (upstream's ends at the edge of the screen, so `$` finds nothing there), a match without a letter is none, a pattern that begins with `.*` is tried only where a line begins and where the last match ends, which finds the same, and after 500 ms, or when ICU's 4 MB for one match are full, it is given up (`ERROR_TIMEOUT`): the terminal is locked meanwhile. `FkshhSearch` answers `S_FALSE` for a pattern that is none. A search for plain text is upstream's to the letter. `FkshhGetSearchRows` names the rows the matches begin in, 0 the scroll bar's 0 | `TextBuffer::FkshhSearchPattern`, `Search::Reset`, `FkshhSearch`, `FkshhGetSearchRows` | `$` at the edge, matches without a letter, a limit for each match and not for the search |
| The font can change alone, without the scheme's colours and cursor, which take away what a program has set: for a zoom | `TerminalControl.SetFont`, `FkshhSetFont` (`TerminalSetTheme` uses it) | only with the theme |
| A new theme takes away the colours a program has set before it saves its own as the defaults, or a reset would bring the program's back | `TerminalSetTheme` | |
| Mark mode: the core has it, the host gives it no key. While it is on no key and no text of an input method is sent; its place is drawn as one marked cell; output that takes its selection away ends the mode too | `FkshhMarkText`, `FkshhMarkKey`, `Terminal::FkshhMarkKey`, `GetSelectionSpans`, `NotifyBufferRotation` | the core has it and its keys (`TryMarkModeKeybinding`), the host calls neither |
| Only the newest place of the scroll bar waits for the window's thread, not one for each line printed | `TerminalControl.xaml.cs` | yes |
| A key that ends an input method's word comes after the word (`FlushPendingComposition`, as Windows Terminal; not tried with such a keyboard) | `_SendKeyEvent` | yes |
| The links are looked for again after a scroll that moved nothing: it throws them away too | `_clearPatternTree`, `_fkshhUpdatePatternsUnderLock` | |

What the new host does otherwise, read on `main` of 2026-12-24 and not tried. No compiler reports any of it:

- `TerminalIsSelectionActive` and `TerminalGetSelection` answer through a pointer, and the second no longer clears the
  mark: `TerminalNative` calls both by name. A scroll event has four values, not three.
- Its C# half pastes on a right click and copies for OSC 52 itself, with callbacks the app would have to leave unconnected.
- A change of focus applies the theme again, so the cursor a program has set is lost.
- With marked text, Escape does not reach the program and Shift with an arrow changes the mark.
- The core plays the notes a server sends (DECPS) on the thread that writes the output, and waits for each.
- History size, word delimiters, scrolling on input and URL detection are settings, fixed to defaults in the host.
- `ControlCore::ContentVisibilityChanged` stops the drawing of a hidden terminal; the host does not call it.

## Tests

| Kind | Command | Needs |
|---|---|---|
| Unit and live | `dotnet test ssh.slnx -c Release` | live tests: the fixture, else Inconclusive |
| One class or test | `dotnet test ssh.slnx -c Release --no-build --filter "FullyQualifiedName~<Name>"` | |
| Acceptance (UI) | `.\build.ps1 -Acceptance [-Full]` | the fixture, a connected desktop (locked is fine: the posted-mouse tests skip) |
| One UI test | see below | the same |
| Windows host | see [Windows host tests](#windows-host-tests) | a Windows RDP host |
| Benchmarks | see [Benchmarks](#benchmarks) | the fixture |

One UI test, against the published exe:

```powershell
.\build.ps1 -NoTest -NoUpdateCheck
$env:SSH_ACCEPTANCE = '1'; $env:SSH_ACCEPTANCE_EXE = "$PWD\GlitchPipe.exe"
dotnet test tests\Ssh.Tests\Ssh.Tests.csproj -c Release --filter "Name=<Test>"
```

Against the container (`SSH_FIXTURE_REMOTE` set), any `dotnet test` by hand
takes the container's run lock first and releases it after, in the same shell
([The fixture](#the-fixture)); `build.ps1` does that itself:

```powershell
.\ci\fixture-lock.ps1 take
dotnet test tests\Ssh.Tests\Ssh.Tests.csproj -c Release --no-build --filter "Name=<Test>"
.\ci\fixture-lock.ps1 release
```

`AppDriver.WaitAsync` checks at once, then polls at 15, 25, 40, 60, 100, 150,
then 250 ms against one `Stopwatch` deadline. Both overloads share this loop, and
`Term.WaitForAsync` takes its delays from the same table. `ActiveTerminalAsync`
and `PostedMessagesTakenAsync` wait through it too, so their waits are `wait`
lines. `AppDriver.StartAsync` waits once
for the process's window that holds a tab strip with a pill. The window must be
a real one (`ControlType.Window` with a window handle): early in startup UI
Automation can list a pane inside it (the tab strip's scroller) as a top-level
element, and the driver once took that pane for the window.
`AppDriver.FilesTerminalAsync()` finds the file tab's command-line terminal
inside the `FilesConsole` element by its rectangle (the control's window is
not a UI Automation child of the console).
`SSH_ACCEPTANCE_UIA=1` counts UI Automation queries, `GetText` calls and text
characters; the run writes the totals to `SSH_ACCEPTANCE_UIA_FILE` at assembly
cleanup. `SSH_ACCEPTANCE_TIME=1` counts where the suite spends its time (app
start, `WaitAsync`, terminal waits, connects, posted-input delays) and writes
the totals to `SSH_ACCEPTANCE_TIME_FILE`; both are off unless set.
`Term.WaitForAsync` reads the visible rows each poll and the whole buffer every
fifth poll (and for its failure tail).

The UI tests drive the real exe through UI Automation and messages posted to
its own windows, never the keyboard or mouse; but their windows take focus,
so keep hands off while they run, and run them on a connected desktop that can
activate windows. A locked one can be fine (the posted-mouse tests skip,
ACCEPTANCE.md), but if no window can take the foreground, the focus
assertions fail; see [Machines](#machines). A disconnected one fails the
native-dialog tests. The app gives `Ssh.Tests` its internals
(`InternalsVisibleTo`), so a member only a test needs can stay `internal`.

An `AutomationId` goes on a control or a `TextBlock`, never on a layout panel
(`DockPanel`, `StackPanel`, `Grid`): a panel has no UI Automation peer, so the
id is never found. A plan that names a new id puts it on an element that has
one.

A posted hover only holds while the real pointer is off the app window: opening
the tip's popup makes Windows post a `WM_MOUSEMOVE` at the real pointer, which
lands on another cell and clears it. The hover tests therefore move the window
(never the pointer) with `MoveOffRealPointer`.

An acceptance test starts with the fixture's host keys trusted for ports
2222-2225 (`AcceptanceTests.StartAsync` writes them into the test's
`known_hosts` when the test has not written its own), so the host-key question
(and an RDP jump host's native box) does not slow every connect down. The tests
about the question pass `trustFixtureHost: false` or clear `known_hosts` first,
and drive the terminal question themselves
(`The_form_and_host_keys`,
`A_new_key_type_for_a_known_host_asks_in_the_card`,
`A_jump_host_is_another_saved_session`, `Five_tabs_and_a_server_going_away`).

File dialogs: `SaveAsAsync` and `PickKeyAsync` type the name into the box:
select all with `EM_SETSEL`, then one posted `WM_CHAR` per character to the
box's edit window (the edit a combo box hosts, when the box is one), 10 ms
apart (characters posted all at once were lost on the build VM: the box held
`C:\Users\` and the like), then a posted Delete that drops a completion the
autocomplete appended. They commit with **Enter in the name box**, which the
dialog's own message loop turns into its Save or Open button. Typing raises the
edit notifications that update the dialog's own copy of the name; setting the
value through UI Automation does not do that on the build VM's Windows 11
26300, which saved its own default name instead. Clicking Open or Save through
UI Automation takes the list's selected item instead of the typed name on build
26300 (Open picked the highlighted `id_ed25519.pub`), and a posted
`WM_COMMAND IDOK` is ignored by the build VM's 26300. Enter commits the box on
both builds. `SaveAsAsync` waits for the file; when it does not appear, the
timeout names any new or changed file in the target folder, the user's
Documents and the repo's `tests\sshd\out`, plus the folder the dialog was
showing when that could be read. `PickKeyAsync` fails unless the app shows the
picked path.

### The screen catalogue and the layout tests

They keep the screens of [SCREENS.md](SCREENS.md) fixed.

`Catalogue` (`TestCategory=Catalogue`) renders every screen and state of the
published exe to PNGs, each window captured by its handle so popups are in the
picture (made-up sessions; a form is shot at its top, `-a`, and scrolled to its
bottom, `-b`). It runs only with `SSH_ACCEPTANCE=1` and `SSH_CATALOGUE_OUT` set:

```powershell
$env:SSH_CATALOGUE_OUT = 'C:\path\to\shots'
.\build.ps1 -Acceptance -Only "TestCategory=Catalogue"
```

The PNGs are scratch: keep them out of git. On the build machine, run the `focus`
workflow with `catalogue` ticked.

Every UI change in a future round ships its catalogue, and the vet looks at it.
The current set: `01-new-form`, `02-new-advanced-a/b`, `03-ssh-edit-a/b`,
`05-rdp-edit-a/b`, `06-settings-appearance`, `06-settings-terminal`,
`06-settings-connections`, `06-settings-files`, `06-settings-startup`,
`07-drawer`, `08-tab-menu`,
`09-pill-menu`,
`10-import`, `11-export`, `12-smallest-window-a/b`, `13-empty-state`,
`14-ended-tab`, `15-form-forwards`, `16-forwards-editor`,
`17-terminal-question`, `18-rdp-login`, `18-viewer`, `19-new-key`, `06-settings-commands`,
`06-settings-highlight`, `06-settings-agent-keys`, `20-update-pill`,
`20-update-card`, `20-update-about`.

`tests/Ssh.Tests/LayoutTests.cs` checks, through UI Automation bounding
rectangles, what a user could lose: a button out of reach, a dialog that is
not one, a list that will not scroll. What each checks is in ACCEPTANCE.md:
`The_form_and_its_forwards_fit_and_edit` (900 × 520; the forwards and agent options too),
`The_form_is_a_dialog_over_the_window`,
`A_new_tab_opens_the_drawer_as_a_launcher`,
`Settings_is_a_dialog_over_the_window`,
`An_ended_tab_greys_its_menu_and_the_grip_resizes`,
`Many_tabs_scroll_with_fixed_arrows` (16 tabs),
`The_rdp_ended_card_fits`. The grid itself (value edges,
field widths, gaps, the header's sizes) is checked by eye at each look; no test
measures it (the user, 2026-12-10).

When a change moves a number, update the test with it in the same change; never
widen a tolerance to make a failure pass, and never skip or mark a test
inconclusive. A check that no machine can drive (posted input never reaches the
Import sheet's popup, so a column drag) is not kept as a test: it is removed by
a ruling recorded in that round's report, and the user checks it by hand at the
next look.

### Gate timings

`.\build.ps1 -Acceptance -Full` with 189 acceptance and 647 unit/live tests (the
suite then), hands off. Add a row when a machine or the fixture changes, so the
times compare like with like. The totals are `build.ps1`'s phase table. The
overlap column is the `tests (overlap)` phase where it was recorded, otherwise
the foreground acceptance run's own duration (the unit/live suite runs behind
it and finishes first). The build laptop's row is a nightly with the suite of
its day: 184 acceptance and 939 unit/live tests, and the Windows RDP tests
(162.2 s, in its total). It does not compare with the rows above it.

| Machine | Fixture | Commit | Terminal native | Overlap | Fixture tests | Total |
|---|---|---|---|---|---|---|
| WSL box (locked) | WSL | `69e4f25d` | 11.0 s | 360.4 s phase | 54.1 s | 428.5 s, 427.0 s |
| WSL box (locked) | container `FIXTURE_HOST` | `9101237d` | 11.7 s | acceptance 6 m 18 s (379.7 s phase); unit/live 57 s behind it | 54.9 s | 454.3 s |
| WSL box (reconnected) | WSL | `8e4dd92d` (test speed 2) | 16.4 s | acceptance 6 m 41 s (402.8 s phase); unit/live 1 m 03 s behind it | 53.3 s | 480.4 s |
| Build VM `build-vm` (CI run #17) | container `FIXTURE_HOST` | `4dbfdfad` (test speed 2) | 18.9 s | acceptance 12 m 21 s (743.8 s phase); unit/live 1 m 07 s behind it | 87.9 s | 883.2 s |
| Build laptop (CI run #1059, 2026-12-28) | container `FIXTURE_HOST` | `8dad6e8c` | 16.5 s | acceptance 19 m 46 s (1188.8 s phase); unit/live 3 m 25 s behind it | 91.0 s | 1490.2 s |

The build VM's overlap phase is about twice the WSL box's, spread across the
suite: the slowest acceptance test was 30.5 s, then 24.7, 24.5 and 22.8 s. The
`8e4dd92d` WSL row was measured across an input stall; it is no prediction for
the VM.

An in-place RDP resize accepted before the logon could be left unapplied while
the view marked the unchanged fit as done (a 32 px size difference in container
gates); the logon now retries it when the control still reports the old
desktop (`resize control-stale` in the trace).
`WaitForRdpSizeAsync` samples only the status line, waits for the same
`connected · rdp · W×H @N%` twice at least 300 ms apart, then probes
`rdp_size.sh` once; its callers assert the returned remote size instead of
probing again. On a mismatch it re-samples and probes once more, then names
both probes, the last statuses and the RDP trace. The development machine adds
a Gate timings row from CI; no local timing row is added here.

### The fixture

```powershell
wsl.exe -e bash tests/sshd/up.sh     # idempotent; the last line names the addresses
wsl.exe -e bash tests/sshd/down.sh   # stops only what up.sh started

$env:SSH_FIXTURE_REMOTE = 'root@<container>'
pwsh -File tests/sshd/sync.ps1       # sync the tree and unit
ssh root@<container> 'bash /srv/shh/tests/sshd/up.sh'
```

With `SSH_FIXTURE_REMOTE` set, `build.ps1` runs `up.sh` over `ssh`, copies
`out/` back to `tests/sshd/out` and sets `SSH_TEST_HOST` from the remote host. Without
it, everything stays on WSL.

**One run at a time on the container.** Every test run against the container
holds `/srv/shh/run.lock` (`ci/fixture-lock.ps1`):
- **Who takes it.** `build.ps1` with `SSH_FIXTURE_REMOTE` set, on every path
  that runs tests: `-Acceptance` (before the sync, until the last test ends),
  `-Acceptance -NoTest`, and the unit/live tests without `-Acceptance`. Also
  the probe (`ci/vm-probe.ps1`), and by hand `.\ci\fixture-lock.ps1 take` and
  `release` around a `dotnet test` ([Tests](#tests)). It is released on
  failure too (`finally`).
- **Taking it** is one ssh call, run under `flock` on the container: `mkdir -p
  /srv/shh`, then an atomic `mkdir run.lock` and the holder line in
  `run.lock/holder` (machine, PowerShell process id, start, ref). An
  unreachable container (ssh exit 255) or any other error (a read-only or full
  disk, a holder file that cannot be written) fails the run at once, with the
  reason.
- **A held lock** is waited for, 30 s at a time up to 20 minutes, printing the
  holder once; then the run fails with `the fixture is in use by <holder>`.
- **The heartbeat.** While a process holds the lock, a background job touches
  `run.lock/holder` every 60 s. A lock whose holder file is older than 10
  minutes by the container's clock (`find -mmin +10`) is stale: the next run
  moves it aside and makes its own in the same flock step, with a line naming
  the old holder.
- **A killed run.** The VM's watchdogs (`Start-Watchdog` in `ci/vm-run.ps1`),
  which force-kill a cancelled run's process and so skip `build.ps1`'s
  `finally`, release the lock first when its holder line names that process.
  Any other killed holder leaves a lock that is stale 10 minutes later.
- **A call that hangs.** Every ssh call that takes or releases the lock is
  stopped after 120 s. A lock that could not be released is only a warning and
  never fails a run whose tests passed: it goes stale.

The WSL fixture takes no lock (a run there is alone on it), and the lock is the
reason the restart and kill tests may stop sessions or the daemons: no other run
is using them. Kill scripts name their own connection (`ssh_kill.sh
<client-port>`) and tests use per-test `/tmp` names and tmux sockets, so even
within one run the checks stay apart. `up.sh` adopts a daemon already on a port
only when it runs this checkout's config (`out/<name>.conf`) as it is now; one
from before a change of it is started again. A daemon another
checkout's `up.sh` started (its config, `KRB5_CONFIG` or log is in some
`tests/sshd/out/`) is stopped, with its sessions, and this checkout's is
started: a finished or deleted worktree's fixture no longer blocks the next
one, nor holds files in that worktree. Any other process on a fixture port is
still an error. `down.sh` stops a pid only when it is a daemon started from
its own `out/`, since its pid files may be stale after a takeover; and
`ci\cleanup-worktrees.ps1` runs a worktree's `down.sh` before removing it.

The fixture runs in WSL or the container: four sshd instances (2222–2225), an
xrdp server (3390) and a Kerberos realm.

WSL needs its usual network mode (NAT). With `networkingMode=mirrored` in
`.wslconfig` a closed port on `127.0.0.1` hangs instead of refusing, and Windows
and WSL share one set of ports: the tests of refused connections and of forwards
on the same port number then fail.
It must also stay up by itself: with nothing using it WSL stops within a minute, and
the fixture with it. `instanceIdleTimeout=-1` under `[general]` and
`vmIdleTimeout=-1` under `[wsl2]` prevent that; `wsl --shutdown` applies a change.

| Instance | Port | Auth |
|---|---|---|
| modern | 2222 | key, certificate (it trusts the fixture's user CA) or password, allow-list algorithms only; X11 forwarding on; SFTP on (`Subsystem sftp internal-sftp`, for the file browser) |
| kbd | 2223 | key or keyboard-interactive password; `sshtest2fa` asks `Password:` and then `Verification code:` (two requests); no SFTP, on purpose (the refusal test); only `curve25519-sha256` and ChaCha20 |
| legacy | 2224 | legacy algorithms only, so the client must refuse at key exchange |
| kerberos | 2225 | Kerberos (`gssapi-with-mic`) or password; no keys; only `sntrup761x25519-sha512` and AES-128-GCM |
| xrdp | 3390 | RDP, user `sshtest`; reachable directly and through `modern` |

The Kerberos realm is `SSHTEST.TEST`, with its KDC on `127.0.0.1:8888`. Its
config, database and sshd's keytab are in `tests/sshd/out/krb5`; the distro's
`/etc/krb5.conf` is not used. Windows cannot use that realm without changing
system settings, so the Kerberos tests make their tokens with MIT GSS-API in
WSL or the container (`tests/sshd/gss_client.sh`).

Generated keys, the random password and the logs are in `tests/sshd/out/`
(gitignored). The password is in `out/password`; the encrypted key's
passphrase is `fixture-passphrase`. Trying the fixture by hand, point the key
field at the absolute path of `tests\sshd\out\client_ed25519` (or
`client_ecdsa384`, `client_rsa3072`, `client_ed25519_enc`); those keys are not
in the `~/.ssh/id_*` list. Helper scripts the tests call: `rdp_size.sh` (the
xrdp desktop's size), `rdp_end.sh` (ends sshtest's X session like a log-off),
`ssh_kill.sh <client-port>` (kills every sshd session process of the
connection with that client (peer) port; it refuses a port something listens
on).

### Test isolation and switches

Each test gets its own folder, and the app is pointed at it, so nothing of
yours is read or written: `SSH_KNOWN_HOSTS`, `SSH_SESSIONS`, `SSH_SETTINGS`,
`SSH_RECENT`, `SSH_RECENT_SESSIONS`, `SSH_FAVOURITES`, `SSH_CONFIG`, `SSH_KEY_DIR`, `SSH_WINDOW`,
`SSH_RDP_KNOWN_HOSTS`, `SSH_FILES_HOME`, `SSH_PUTTY_SESSIONS`, `SSH_PUTTY_HOST_KEYS`,
`SSH_KITTY_SESSIONS`, `SSH_SECURECRT_CONFIG`, `SSH_WINSCP_SESSIONS`, `SSH_LINK_REGISTRY`, `SSH_WINDOWS_THEME`, `SSH_CRASH_DIR`, `SSH_EDIT_DIR`, `SSH_VIEW_DIR`, `SSH_CREDENTIAL_PREFIX`
(Credential Manager entries are stored as `ssh-test-<folder>:` and deleted
when the test's app is disposed), and `SSH_AUTH_SOCK` (its own `TestAgent`
pipe, or none); `SSH_OPEN_URI` makes a link open append its URI to a file
instead of launching a browser.
With `SSH_SETTINGS` and `SSH_SESSIONS` both set, the app looks at none of the real folders, takes none over and
moves none (PLAN.md 4.7); `tabs.json`, `session-windows.json` and `updates\` are then beside the file of
`SSH_SETTINGS`. The unit test process never chooses a folder: the choice and the move are tried with made-up ones only
(`AppFolders.Choose(AppRoots)`; `SettingsMove.AtStep` stops them at any step).
The clipboard is snapshotted around the tests that use it. A copy test first
puts a sentinel on the clipboard and waits for text that is neither that
sentinel nor empty (`WaitCopiedAsync`): the app never copies empty text, so an
empty read is a write still in progress, not the copy.

Modifier chords (`Ctrl+Shift+T`, `Ctrl+Shift+V`, `Ctrl+Shift+PageUp/PageDown`)
are pressed by `AppDriver.ChordAsync` without OS input: one dedicated thread
attaches to the app UI thread with `AttachThreadInput`, sets its keyboard state,
posts the key-down and key-up to the window that has the focus (the terminal
when it has it), and keeps the modifiers set until the caller's `until`
condition says the app handled the key. Before the chord key it also posts the
modifier keys themselves to that window: the app's thread filter sees a chord
before WPF's input manager has refreshed its modifier state, and the posted
modifier messages make that state current. It then posts a marker message after
the chord key and every modifier key-up (a modifier alone included), waits for
the app's `chord-marker` trace line, and sends a synchronous `WM_NULL` to the
app window: every message the chord posted has been drained, key-ups included,
before the state is reset and the attachment is dropped. All of that stays on
that thread: an `await` between the attach and the post can resume on another
pool thread, where the keyboard state and the attachment do not exist.
`HoldModifiersAsync` takes the same shape for a synchronous gesture (the
Shift+double-click test uses `Term.DoubleClickNow`) and waits for its own
condition (the clipboard change). `ModifiersClear` proves the state was
released. `Ctrl+Shift+PageUp/PageDown` are deliberately left unhandled by the
terminal's navigation-key filter so WPF sees them. This works on the locked
desktop; no `SendInput` or `keybd_event` is used.

The app records why a drawer, card or sheet last closed (`explicit`, `Escape`,
`press in the window`, `press in the terminal (WM_LBUTTONDOWN hwnd 0x…)`, the
window moving, resizing, minimizing or being deactivated) on the `Saved
sessions` button's HelpText; `AppDriver.LastOverlayCloseReason` reads it, and
the drawer and settings-card waiters put it in their timeout message. A press
the app posted itself (`PostPick`'s synthetic double-click pick) never closes
an overlay; the app marks those and the overlay excludes them by origin, not by
their arrival time. A card also closes on a press the window's thread filter
sees but WPF's input provider ignores (a posted press while the real pointer is
elsewhere); the message is not consumed, so the click still acts.
`SSH_PRESS_TRACE=<file>` writes every mouse message the terminal's thread filter
sees (message, window class and parent chain, times, extra info, and whether
PostPick claimed it), each mouse-up's decision (`gesture mouse-up copy=… clicks=…
drift=… distance=…`), each completed copy (`gesture copy-done why=…`), and each
overlay's open and window-press decision, which is how a late press's producer
is named. `SSH_CLIPBOARD_TRACE=<file>` records every clipboard write with its
length and that same reason, never its text; the click-drift test reads both to
wait for the gesture instead of a fixed delay.

A chord that does nothing says what it saw: `AppDriver.LastChordDiagnostics`,
which every chord timeout in the acceptance tests appends, names the test and
app threads, whether `AttachThreadInput` and `SetKeyboardState` succeeded, the
key state read back on the attached thread, the target and focused window, the
marker, and whether the key reached the app.

`SSH_KEY_TRACE=<file>` is the app's main trace. It logs:
- every key-down (`WM_KEYDOWN`/`WM_SYSKEYDOWN`, its key and window) and the
  chord marker; each terminal key/char message's decision (`handled-…`,
  `pass`, `other-window`) with the control's `ScrolledBack` before and after;
  each WPF key handler decision; each paste's decision and payload length.
  Keys typed into a password box or at a hidden login question are left out; a
  password typed at a program's own prompt on the server (`sudo`) is in it.
- **The focus trace**, which says whether the question card's focus step was
  reached at all: `focus queue` (the card opened, before the step is queued),
  `focus question-callback` (the queued Input-priority step starting, with
  `waited=<ms>` since `focus queue`), `focus still-queued after=<ms>` (written
  a second later from a one-shot `DispatcherTimer` at `Normal` priority,
  created whenever this trace is on, writing its line only while the queued
  step has still not run), each `focus question-open` line (the card taking
  the keyboard as it opens, before the step is queued; `skipped=…` when this
  app is not in front and the queued second try decides) and `focus question`
  line (the queued second try; the Win32 focus, the message queue's input
  types, the active and foreground windows, the card's popup and the main
  window, whether `SetFocus` on the popup succeeded, and whether Cancel has
  the keyboard), its `focus question-idle` snapshot from the app's idle queue,
  and each `focus terminal` line (which caller is about to give the terminal
  the keyboard, whether that tab is active, and whether the question card is
  open). Every key and focus line also carries `input=0x…`, Win32
  `GetQueueStatus(QS_INPUT)` (`0x1C07`: keys, mouse, raw input, touch and
  pointer): the high word is the input types waiting in the thread's queue
  now, the low word those that arrived since the last check.
- **The stall trace:** `stall priority=… waited=… from=…`, one line for each
  operation the app queued at `Input` priority or lower that waited 200 ms or
  more before it started, with the `Ssh.App` frame that posted it
  (`MainWindow.ShowCurrentQuestion`, or `(framework)` when none is), so a slow
  run can say how much of its time goes to stalled UI work and where.
  `priority=` is the one it was recorded at (for a timer's operation, the
  raised one) and `waited=` counts from when the operation could first run:
  its post, or, for a `DispatcherTimer`'s operation, posted at `Inactive`, the
  raise that makes it due, so a timer's tick on time is no stall.
- One `ssh-connect <user>@<host>:<port>` line per new SSH connection, written
  before the connect starts (so an attempt that fails counts too), with the
  target's own host and port even when a jump host dials it through a tunnel:
  the acceptance tests count their app's own connections from these lines
  (`AppDriver.SshConnects(port)`) instead of counting lines in the fixture's
  shared sshd log, which other tests write to at the same time.
- **The launch's `startup` lines**, each phase at most once per process:
  `startup phase=on-startup ms=…` (the first statement of `App.OnStartup`),
  `before-window` (just before the main window is made), `xaml-done` (right
  after the window's `InitializeComponent`), `window-built` (just after `new
  MainWindow`), `show-called` (just before `window.Show()`), `loaded` (the
  window's first `Loaded`), `show-returned` (right after `window.Show()`;
  `loaded` can precede it, because `Show()` raises `Loaded`), `window-shown`
  (the window's first `ContentRendered`; the start's own work begins only here,
  so the window is drawn before its first tab is built), `crash-notice-done`
  (right after `ShowCrashNotice()` in that `ContentRendered`),
  `questions-waited` (once a crash notice is answered), `restore-built`
  (a restore's windows are all built), `restore-connects` (its first saved
  session's connect starts), `startup-tabs-done` (after `await
  OpenStartupTabsAsync()`), `first-terminal` (the first terminal control's own
  window, in `SessionView`), `jumplist-done` (right after
  `JumpListBuilder.Refresh()`, at `ApplicationIdle` once the startup tabs have
  begun) and `first-idle` (right after it, in the same idle operation).
  `ms` counts from the process's own start, so a test's first waits can be
  read against its app starting up. The ones after `window-shown` can come in
  another order, because the handler awaits. With `SSH_KEY_TRACE` unset not one
  is written and nothing is measured.
- **`ui-load`**, once a second while the trace is on:
  `ui-load uia-calls=<n> uia-ms=<ms> ui-ms=<ms> gen2=<n>` is the UI
  Automation calls answered on the UI thread in that second (how many and how
  long), the time spent in top-level dispatcher operations, and the process's
  gen 2 collections so far (a running total, for the read-size benchmark); raw
  window messages (input, paint) are not counted, and a second with nothing to
  report writes no line. The two times overlap (a remembered call can itself
  be a top-level operation, and a nested call's time is already inside its
  parent's), so they are never added to each other. An operation that runs a
  nested message loop (a file dialog, `ShowDialog`; a drag, `DoDragDrop`)
  counts as one top-level operation for its whole run, and its time is
  reported in the second that operation ends, so one line can show `ui-ms`
  above 1000.

`SSH_KEY_TRACE_DIR=<dir>` keeps each app's trace as `<test>-<n>.txt` there
instead of the test folder, `n` the first number with no file of that name yet
(every launch gets its own file), so a failed gate keeps it; the driver sets it
only when the test process has it. The same folder's `driver-waits.txt` carries
the driver's own waits, one line each: `<time> <test> <kind> <ms> <what>`, where
`kind` is `start` (the app launch), `wait` (`AppDriver.WaitAsync`, including
`ActiveTerminalAsync` and `PostedMessagesTakenAsync`), `connect`
(`PressConnectAsync`), `terminal` (`Term.WaitForAsync`), `chord`
(`WaitForChordMarker`, `what` = `marker <n>`), `pause` (a test's fixed pause or
the driver's own pause of 100 ms or more in `AppDriver.Input.cs` or
`AppDriver.Dialogs.cs`, through `AppDriver.PauseAsync`, `what` = the pause's
`file:line`, or `the drag's release` for the drag's own sleep) or `dispose` (the
whole of `AppDriver.DisposeAsync`: the close and the wait for the process), and
a timed-out `wait`, `terminal` or `chord` ends its line with ` (timed out)`.
The `start` line is written when the launch has finished, so it follows the
waits that launch made; `<test>` is the name the last launch in the process set
(cleared to `?` after a dispose), so a test that starts two apps has both its
apps' waits named by the later one. A test's own pauses are in it as `pause`
lines where they go through `AppDriver.PauseAsync` (the `AcceptanceTests` files);
`Task.Delay` calls in other test files are not, and the file is read against
them as the time a test has that no wait explains. The driver's own pauses of
100 ms or more in `AppDriver.Input.cs` and `AppDriver.Dialogs.cs` are `pause`
lines too. It is written only when the
variable is set, and a line that cannot be written is dropped, never a test
failure.

Posted drags: the driver posts to the app's topmost top-level window at the
press point (a drawer row's popup, not the main window under it), attaches the
test thread to the app UI thread and gives that window the mouse capture. WPF
treats a posted press with no capture and the real pointer elsewhere as
spurious, so without the capture no pill or row ever sees the press.
`SSH_DRAG_TRACE=<file>` logs every press, move, drag begin and lost capture with
the capture and `Mouse.LeftButton` state, so a drag that never starts says which
step it lost.

`SSH_TEST_CRASH=ui|task|thread|action` makes the app fail on purpose one second after
the window appears (the crash-report tests; `action` is a fault that ends only the action); only an app started with it may
crash without failing its test (`AppDriver.FailOnCrash`). The `SSH_*` variables are
same-user test seams: the app trusts them like its own files, and same-user
code can already read or replace those files.

| Variable | Effect |
|---|---|
| `SSH_LOGIN_PROMPT_SECONDS` | how long a keyboard-interactive prompt waits for an answer in the terminal, in seconds (default 120; the timeout test uses 3) |
| `SSH_ACCEPTANCE=1`, `SSH_ACCEPTANCE_EXE` | run the UI tests, against that exe |
| `SSH_ACCEPTANCE_UIA=1`, `SSH_ACCEPTANCE_UIA_FILE` | count UI Automation queries, `GetText` calls and characters; write the totals to that file at assembly cleanup |
| `SSH_ACCEPTANCE_TIME=1`, `SSH_ACCEPTANCE_TIME_FILE` | count app starts, waits, terminal waits, connects and posted-input delays; write the totals to that file at assembly cleanup |
| `SSH_WINDOWS_THEME=<file>` | test seam: a file holding `light`, `dark` or `highContrast`, what the app takes Windows' app mode and high contrast to be; read at start and again whenever it changes (polled every 250 ms); when set, nothing is read from Windows or followed. AppDriver points every app at `windows-theme.txt` in the test folder, `dark` unless the test writes another word |
| `SSH_NO_STABLE_CACHE=1` | the driver looks every element up each time instead of reusing the on-screen ones it keeps (`AppDriver.IsStable`) (a diagnostic for a suspected stale element) |
| `SSH_TEST_HOST` | replaces `127.0.0.1` for the fixture, if WSL's localhost forwarding is off; `build.ps1` sets it in remote mode |
| `SSH_FIXTURE_REMOTE=user@host` | run the fixture in the container over ssh instead of WSL |
| `SSH_TRX` | `1` (or a directory) makes `build.ps1` write TRX for each test phase under `artifacts\faster-suite\trx` (or that directory); the phase table is printed after every run |
| `SSH_RECONNECT_INTERVAL`, `SSH_RECONNECT_GIVEUP` | for tests, in seconds: replace every retry delay and the give-up time (the settings otherwise: 5, 15, 30, then every 60 s, for 10 minutes) |
| `SSH_FOLDERS=<dir>` | `<dir>\Roaming` stands for `%APPDATA%` and `<dir>\Local` for `%LOCALAPPDATA%` when the app chooses its two folders (PLAN.md 4.7), so the real exe can be tried with made-up ones: the take-over of the old folders, the choice and the move all happen there, and the exe may be in `%TEMP%`. The folder beside the exe is the real one: start a copy in a folder of its own. Leave `SSH_SETTINGS` and `SSH_SESSIONS` unset, and set the others that do not go by these folders (`SSH_KNOWN_HOSTS`, `SSH_AUTH_SOCK`, `SSH_CREDENTIAL_PREFIX`, …). About names it |
| `SSH_RECENT` | the path of `recent.json`, the connection dialog's recent targets (in the settings folder otherwise) |
| `SSH_RECENT_SESSIONS` | the path of `recent-sessions.json`; it holds the last 20 connected saved sessions, and the names removed in Windows' menu (in the settings folder otherwise) |
| `SSH_FAVOURITES` | the path of `favourites.json`, the file tab's favourite folders (in the settings folder otherwise) |
| `SSH_INSTANCE_NAME` | the single-instance name (otherwise a hash of the exe's path, so each exe file is its own instance): the mutex is `Local\shh-<name>` and the handoff pipe `shh-<session>-<name>`. Such a copy checks for updates by itself only with `SSH_UPDATE_URL` |
| `SSH_MAX_SHARED_SHELLS` | the most shells one connection may carry in the test seam (unlimited otherwise); `1` forces Duplicate's fallback |
| `SSH_FILES_HOME` | the local file pane's home folder (`%USERPROFILE%` otherwise); the acceptance tests point it at their own `files` folder |
| `SSH_PUTTY_SESSIONS`, `SSH_KITTY_SESSIONS`, `SSH_SECURECRT_CONFIG`, `SSH_WINSCP_SESSIONS` | where the PuTTY, KiTTY, SecureCRT and WinSCP imports read from: a key under `HKCU`, a folder for SecureCRT, a key or an ini file's full path for WinSCP |
| `SSH_PUTTY_HOST_KEYS` | the key under `HKCU` that the question about an unknown host key looks PuTTY's trusted keys up in (PLAN.md 2.1; PuTTY's own `SshHostKeys` otherwise) |
| `SSH_LINK_REGISTRY=<key>` | a key under `HKCU` that stands for `HKCU` itself for the `ssh://` links' three places (PLAN.md 3.17); Windows is then not told of a change, its page is not opened, and its choice is read under that key too |
| `SSH_FIXTURE_DIRECT=1` | a test host that cannot start WSL: the fixture is started beforehand, and only the scripts that report state work, over the fixture's SSH port; `rdp_end.sh` and `ssh_kill.sh` need real `wsl.exe` |
| `SSH_FIXTURE_UP=1` | build.ps1 sets it once it has checked the fixture, so the acceptance class does not run `up.sh` again |
| `SSH_FIXTURE_PROXY=<port>` | sends every fixture script to a localhost proxy that runs it in WSL; a harness workaround for the same problem |
| `SSH_PRESS_TRACE=<file>` | the terminal filter's mouse messages, mouse-up decisions, copies and overlay decisions (above) |
| `SSH_CLIPBOARD_TRACE=<file>` | every clipboard write's length and reason, never the text |
| `SSH_KEY_TRACE=<file>` | the key, chord, focus, stall, `ssh-connect`, `startup` and `ui-load` lines (above) |
| `SSH_KEY_TRACE_DIR=<dir>` | each app's key trace as `<dir>\<test>-<n>.txt`, and the driver's `driver-waits.txt` (above) |
| `SSH_BELL_TRACE=<file>` | appends one line per bell action (`bell <tab> · mark`, `· flash <ms> ms`, `· beep <hz> Hz <ms> ms`, `· taskbar`) per Settings `Play` (`bell settings · play …`) and per taskbar call for a failed save (`attention · taskbar`), and sounds nothing |
| `SSH_CREDENTIAL_TRACE=<file>` | appends one line per Credential Manager call, naming only the target and the result, never a secret |
| `SSH_EDIT_DIR=<dir>` | where F4's copies of server files go (`edit` in the folder of this PC otherwise) |
| `SSH_VIEW_DIR=<dir>` | where F3's copies of server files go for an outside viewer, and files dropped from a mail or a zip folder until they are copied (`view` in the folder of this PC otherwise) |
| `SSH_UPDATE_URL=<url>` | the server the update check asks instead of GitHub and then Forgejo; a build without a release tag checks too. Counts only for a server on this PC (a loopback address) or for one of the two built-in addresses |
| `SSH_UPDATE_KEY=<key>` | the public key a release is verified with instead of the built-in ones, only with a server on this PC; the signed exe's own version is then not compared with the tag |
| `SSH_UPDATE_VERSION=<tag>` | the version the update check and its card take as the running one, with an `SSH_UPDATE_URL` on this PC, or on a built-in one in a development build; alone it only hides a dev build's age |
| `SSH_UPDATE_DELAY_MS=<ms>` | the wait before the first update check (30 s otherwise); only with `SSH_UPDATE_URL` |
| `SSH_HOVER_TRACE=<file>` | appends one line per `WM_SETCURSOR` decision over the terminal (the link hover tests) |
| `SSH_OPEN_EDITOR=<file>` | F4 writes the editor and the path to the file instead of starting an editor; with no editor set the first word is `(default)`, or `(edit)` / `(notepad)` for a type Windows would run |
| `SSH_OPEN_FOLDER=<file>` | `Open Folder` appends the path to the file instead of opening Explorer |
| `SSH_RDP_KNOWN_HOSTS=<file>` | the pinned RDP certificates' file (`rdp_known_hosts` in the settings folder otherwise) |
| `SSH_WAKE_BROADCAST=<host:port>` | where the wake packet goes (otherwise each connected network's broadcast address, or `255.255.255.255:9` when there is none); not used with a wake program set |
| `SSH_DRAG_TRACE=<file>` | every posted drag's press, moves, begin and lost capture, with the mouse capture and `Mouse.LeftButton` state |

A run that is killed skips that cleanup. The next test run on the machine,
however it is started, removes what is left once nothing has written to it for a
day (`tests/Ssh.Tests/Leftovers.cs`): the `ssh-test-` passwords, the tests' own
folders in `%TEMP%` (`ssh-bench` with its copied files too), and the empty folder
every `dotnet build` and `dotnet test` leaves there (SDK 11.0.101; `dotnet msbuild`
does not).

### A Low integrity label

If the tests cannot start WSL (`Wsl/E_ACCESSDENIED`), cannot write `%TEMP%`
or `%APPDATA%`, or fail on native dialogs' default buttons, check the
checkout's integrity label. A workspace once used by a sandbox can carry a
Low mandatory label, which `testhost.exe` and every build output inherit, so
they run at Low integrity. Reset it, and the plain commands work with no
workaround:

```powershell
icacls <checkout> /setintegritylevel "(OI)(CI)Medium" /T /C
```

A sandbox that writes to the workspace again applies the Low label again.

### Windows host tests

`WindowsRdpTests` (`TestCategory=WindowsRdp`) check what only a real Windows
RDP host shows; ACCEPTANCE.md lists them. They are skipped unless the host is
named. The host's session is logged off and reconnected over and over: use a
test account nobody works in. A `TcpRelay` in front of the host makes the
network drops, so both `GlitchPipe.exe` and `testhost.exe` must reach the host.

```powershell
.\build.ps1 -NoTest -NoUpdateCheck
$env:SSH_ACCEPTANCE_EXE = "$PWD\GlitchPipe.exe"
$env:SSH_WINRDP_HOST = '<host>'; $env:SSH_WINRDP_USER = '<user>'; $env:SSH_WINRDP_PASSWORD = '<password>'
$env:SSH_WINRDP_DOMAIN_USER = '<DOMAIN or COMPUTERNAME>\<user>'   # optional
$env:SSH_WINRDP_JUMP = '<user>@<ssh host>'                        # optional, with:
$env:SSH_WINRDP_JUMP_HOSTKEY = 'ssh-ed25519 AAAA…'                 #   its host key
$env:SSH_WINRDP_JUMP_KEY = "$HOME\.ssh\id_ed25519"                 #   a key it accepts
$env:SSH_WINRDP_AGENT = '\\.\pipe\openssh-ssh-agent'               #   for an encrypted key
$env:SSH_WINRDP_OUT = '<folder>'                                   # optional: logs and traces
dotnet test tests\Ssh.Tests\Ssh.Tests.csproj -c Release --no-build --filter TestCategory=WindowsRdp
```

The whole set takes about 5 minutes (4 m 35 s with the 14 tests of 2026-12-01;
there are 17 now); the long direct drop takes most of it (1 m 23 s), and the
jump-host drop ends within 15 s. A session closed before its logon is
aborted on the host, which then signs that account out for about a minute;
a connection made in that window is accepted and signed out before its
logon, so every test that logs on waits for its logon before it ends (the
account test included; the wrong-credential rows never log on).
Run only the tests a change touches while working, the whole set before
a release. Each test writes `test.log` (every status change) and
`rdp-trace.txt` under `SSH_WINRDP_OUT`.

**Nightly only,** but for [the build on GitHub](#the-build-on-github), which is its own host.
These tests are slow, and the fixture's xrdp tests on
`FIXTURE_HOST` already cover RDP fast (the user), so only the nightly runs
them, or a run told to explicitly: `build.ps1 -WindowsRdp`, or the focus
workflow's `windows_rdp` input. Without that, `build.ps1` forgets
`SSH_WINRDP_HOST` for its run, so no filter (however broad) reaches them; they
skip. The scheduled gate resolves to mode `nightly` (`ci/runner/gate.sh`),
which `ci/vm-gate.ps1` turns into `build.ps1 -Acceptance -Full -WindowsRdp`; a
gate run by hand with mode `nightly` does the same. A tag gate or a by-hand
gate with mode `full` leaves them out. To run them on purpose elsewhere:
`-WindowsRdp` with the host named, or the `dotnet test` command above.

**In the nightly.** `build.ps1 -Acceptance -Full -WindowsRdp` runs the set as
its own phase, `windows rdp`, after `tests (overlap)` and before `second lane`
and the fixture tests, when `SSH_WINRDP_HOST` is set; the unit/live run
always leaves the category out, so
these windows never overlap the acceptance tests. The build machines have the
values as user environment variables (`SSH_WINRDP_HOST`,
`_USER`, `_PASSWORD`, `_DOMAIN_USER`), kept out of this public repository, and
trust the Windows VM's certificate for `RDP_VM_HOST` (its `CertHash` under
`HKCU\Software\Microsoft\Terminal Server Client\Servers`). Their jump host is
the fixture container (`SSH_WINRDP_JUMP=root@FIXTURE_HOST`, `_JUMP_HOSTKEY` its
ed25519 host key, `_JUMP_KEY` the fixture key the VM already holds in the
checkout's `.fixture-host`), so all 17 run there; if the container's host key
is regenerated, `_JUMP_HOSTKEY` must be set again or the jump-host test fails
at the host-key check. The gate's step is "Windows host tests"; where the host
isn't named, it says the phase did not run.

**Where the RDP host is, through a jump.** The RDP host is always
`SSH_WINRDP_HOST`: on this LAN the Windows 11 VM, `RDP_VM_HOST:3389`. The
jump host (the Pi, `SIGNER_HOST` from the WSL machine) is only ever an SSH
server on port 22; it runs no RDP server and no port forward. The port in a
status line's `via <jump> (:<port>)` is the app's own tunnel listener on
`127.0.0.1` of the machine running the app, a random free port that lives only
as long as the tab: never pair it with the jump host's address (an agent once
waited hours on `SIGNER_HOST:60043`, which does not exist). The fixture's
RDP-through-jump tests use the fixture's own sshd as the jump and its xrdp as
the target; `127.0.0.1` is resolved on the fixture side, including when the
fixture is the container.

### Benchmarks

```powershell
$env:SSH_BENCH = '1'; $env:SSH_ACCEPTANCE_EXE = "$PWD\GlitchPipe.exe"
$env:SSH_BENCH_PUTTY = "C:\path\to\putty.exe"   # optional: portable PuTTY
dotnet test tests/Ssh.Tests -c Release --filter TestCategory=Benchmark --logger "console;verbosity=detailed"
```

`SSH_BENCH_MOBA_FILES` picks the files for the MobaXterm comparison;
`TerminalNativeTests.History_memory_profile` needs `SSH_HISTORY_SIZE`
(10000, 32767 or 100000). Results,
method and explanation are in
[documentation/BENCHMARKS.md](documentation/BENCHMARKS.md).

**The README's pictures.** The hero (`hero.png`) is taken straight on the build
machine, no test, while no run is going: real programs in three arranged tabs
(`vim`, `btop`, this project's history), with made-up names and no address.
`tools/readme-shot/scene.sh` sets the scene on the fixture, as root (it unpacks
`btop` into `sshtest`'s home and clones this repository there); then copy
`shot.ps1` to a new folder on the build machine and run it there as an
Interactive scheduled task (the desktop session). It makes the app's files in
that folder, passes the tabs on to the fixture, starts the checkout's exe and
saves its window as `hero.png` after half a minute, then `done.txt`. Afterwards
run `scene.sh --remove`, and delete the folder and the task.
The others: `Screenshots.Readme_screenshots` (`TestCategory=Screenshots`)
starts the exe with made-up saved sessions, three of them connecting to the
fixture at startup, and takes `send-to-all.png`, `drawer.png`, `settings.png`
(Terminal, at keyword highlighting), `dialog.png`, `forwards.png`, `files.png`,
`highlight.png` (a made-up log in four colours), `local.png` (a PowerShell tab),
`windows.png` (a second window over the first, whole, on a transparent ground)
and `update.png` (a second start that says it is an older release, so it is
offered the real latest one; it needs `scm.safehex.se`), plus a `hero.png` the
README does not use. Its window is 1280×760 at 100% and the same layout at any
scale. On the build machine, the `focus` workflow with the filter
`FullyQualifiedName~Readme_screenshots` and `catalogue` on returns them in the
artifact's `catalogue\` (with the screen catalogue); copy the ones the README
uses to `documentation/images/`. On a machine with the fixture,
`SSH_SCREENSHOTS=1` writes them straight there. The banner
(`banner.svg`: About's mark and the name in Cascadia Mono Bold as outlines) is
drawn by hand. The speed chart (`speed.svg`) is drawn by
`python documentation/speed-chart.py '<rows>' documentation/images/speed.svg`
from the numbers in BENCHMARKS.md; redraw it when they change.

**Learned from failed runs.**

- A direct `dotnet test` (not via `build.ps1`) needs `SSH_FIXTURE_UP=1` and the
  fixture's `out/`; otherwise every acceptance test is Inconclusive.
- CA1861 is an error here: repeated array literals passed to
  `CollectionAssert.AreEqual` in one method. Use `string.Join` or a static
  readonly array.
- Pixel tests must wait for the **target**, not a weak predicate. A stale
  `PrintWindow` frame satisfied "the cell has two colours" in
  `The_cursor_follows_its_setting` on the build VM; the wait now requires two
  agreeing captures of the prompt row *and* the cursor shape itself. Check the
  content you assert, not just "something painted".
- `dotnet test --list-tests` counts with `^\s{4}\S`; the README/ACCEPTANCE
  counts drift, so measure before updating them.

## Diagnostics

| Variable or switch | What it does |
|---|---|
| `SSH_RDP_TRACE=<file>` | appends a timestamped line for each RDP control event, resize attempt and `keys = fullScreen` hook action (`keys hook on`, `keys hook off <why>`, `keys sent <names>`) (PLAN.md 3.13); never a password, user or target |
| `SSH_RDP_KEYS_SEAM=<file>` | test seam: the app watches the file and feeds each `<key> down|up` line through the `keys = fullScreen` hook's path as if typed while the hook is on; read only when set |
| `SSH_RDP_RESIZE=reconnect` | test hook: every RDP resize takes the reconnect path, as a server without in-place resize would |
| `SSH_RDP_RECONNECT_ATTEMPTS` | test seam: `1` or `2` lost-connection attempts instead of 3; the long-drop test uses 1, about 20 s each |
| `SSH_ECHO_TRACE=<file>` | appends the time from sending a key to the terminal having parsed its echo, in ms |
| `SSH_READ_KIB=64` | measuring only: terminal reads of 64 KiB instead of the 32 KiB default, for the read-size comparison |
| `SSH_BENCH_READ_AB=1` | with `SSH_BENCH=1`, `Benchmarks.Terminal_this_app` starts the exe twice (64 and 32 KiB reads) and alternates four runs of each file; it prints medians, every run's CPU and peak memory, and gen 2 collections. This one benchmark also runs against the fixture container (`SSH_FIXTURE_REMOTE`) |
| `SSH_BENCH_GRID=<columns>x<rows>` | with `SSH_BENCH=1`, the side-by-side comparison (`Terminal_windows_terminal_with_openssh`) asks both clients for this grid instead of 169x33; an invalid value fails the test naming `SSH_BENCH_GRID` |
| `SSH_TRACE_BINDINGS=<file>` | WPF data-binding warnings |
| `GlitchPipe.exe --screenshot <png> [--size WxH]` | renders the window to a PNG and exits |
| `SSH_CATALOGUE_OUT=<folder>` with `SSH_ACCEPTANCE=1` | renders the screen catalogue to `<n>-<state>.png` (see [The screen catalogue](#the-screen-catalogue-and-the-layout-tests)); every UI change is looked at through it |

### Profiling the app

Where the UI thread spends its time, per action, on the build VM. Kept for a
screen that feels slow, a gate that grows, or a heavy screen before it merges.
Numbers compare only with another run made the same way on the VM.

1. On a throwaway branch, copy `tools/profile/AcceptanceTests.ProfileProbe.cs`
   into `tests/Ssh.Tests/`; add or change the actions it traces (each
   `TracedAsync(name, seconds, action)` is one trace of 20 rounds; `seconds`
   must outlast the rounds, the test fails if they outrun it). Push it, and
   delete the branch afterwards; the probe never merges.
2. Dispatch the `focus` workflow with that ref and the filter
   `Name=Probe_profile_actions`. The VM attaches `dotnet-trace` (installed for
   the `test` account) to the running app; the run's zip holds
   `traces\<name>.nettrace` and the test output a median per action.
3. On this machine (`dotnet tool install -g dotnet-trace`, Python 3):

```powershell
dotnet-trace convert <name>.nettrace --format Speedscope -o <name>.speedscope
python -I tools\profile\uithread.py <name>.speedscope.speedscope.json 60
python -I tools\profile\uifocus.py <name>.speedscope.speedscope.json "MainWindow.OpenSettings" "Window.Show("
```

`uithread.py` lists the UI thread's busy time (time not in `GetMessage`) by
method, total and own; `uifocus.py` shows one method's callers and what it
spends its time in. `dotnet-trace report <file> topN` mixes all threads, and
most of them only wait, so it hides the UI thread.

The acceptance tests set `SSH_KEY_TRACE`, which also turns on the dispatcher
stall trace: their writes show up in a test run's profile, never in a user's.

### Hangs

An unhandled exception writes the app's own report,
`crash-<UTC stamp>-exe-<hash of the exe's path>.txt` in the folder of this PC (PLAN.md 4.7; `SSH_CRASH_DIR` moves it, "When the app fails"), and is also in Windows' Application log (`.NET Runtime`,
event 1026). An unobserved task writes `fault-<UTC stamp>.txt` in the same
folder; the next start's notice reads that copy's `crash-*.txt` only, and the start moves
both kinds to the Recycle Bin after 30 days. `running-<instance>.txt` there stands while the app runs (process, its start,
how many runs before it ended without closing); one left behind means an end without a report, and it goes after 30 days as well. A hang writes nothing of the app's: one that Windows ended is
`Application Hang` 1002 and `AppHangB1`, without detail. To see where a hung
app waits, dump it **before** ending it:

```powershell
dotnet-dump collect -p <pid>
dotnet-dump analyze <dump>    # then: clrstack -all
```

### Reading the RDP control's type library

Interface IDs, DISPIDs, vtable slots and enum values for `mstscax.dll` come
from its type library, not from memory, and are recorded with their date in
the header comments of `RdpControl.cs` and `RdpEvents.cs`. A vtable slot is
`FUNCDESC.oVft / IntPtr.Size`. From PowerShell:

```powershell
Add-Type -Language CSharp -TypeDefinition @'
using System; using System.Runtime.InteropServices; using System.Runtime.InteropServices.ComTypes; using System.Text;
public static class Tlb {
  [DllImport("oleaut32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
  static extern void LoadTypeLibEx(string file, int kind, out ITypeLib lib);
  public static string Find(string member) {
    ITypeLib lib; LoadTypeLibEx(@"C:\Windows\System32\mstscax.dll", 2, out lib);
    var sb = new StringBuilder();
    for (int i = 0; i < lib.GetTypeInfoCount(); i++) {
      ITypeInfo ti; lib.GetTypeInfo(i, out ti);
      string type, d, h; int c; ti.GetDocumentation(-1, out type, out d, out c, out h);
      IntPtr pa; ti.GetTypeAttr(out pa); var ta = Marshal.PtrToStructure<TYPEATTR>(pa);
      for (int f = 0; f < ta.cFuncs; f++) {
        IntPtr pf; ti.GetFuncDesc(f, out pf); var fd = Marshal.PtrToStructure<FUNCDESC>(pf);
        string name, d2, h2; int c2; ti.GetDocumentation(fd.memid, out name, out d2, out c2, out h2);
        if (name.IndexOf(member, StringComparison.OrdinalIgnoreCase) >= 0)
          sb.AppendLine(type + " " + ta.guid + " " + name + " " + fd.invkind + " memid=" + fd.memid + " slot=" + fd.oVft / IntPtr.Size);
        ti.ReleaseFuncDesc(pf);
      }
      ti.ReleaseTypeAttr(pa);
    }
    return sb.ToString();
  }
}
'@
[Tlb]::Find('Reconnect')
```

The control's extended settings (`IMsRdpExtendedSettings`) are looked up by
name and are not in the type library; their names are strings in the DLL.
Measure what a setting does on a real host before relying on its name:
`DisableAutoReconnectComponent`, for one, switches reconnecting off
altogether, not just its dialog.

### Working with the remote desktop from a test

- **Window captures** without the foreground: `PrintWindow(hwnd, hdc, 2)`
  (`PW_RENDERFULLCONTENT`) renders the app, the remote desktop included.
- **The control's windows:** its input window (`IHWindowClass`) and its
  output windows run on the control's own threads, not the app's UI thread.
  The app's message loop never sees their keys.
- **Keys into the remote session:** post `WM_KEYDOWN`/`WM_KEYUP` with scan
  codes to `IHWindowClass` (`WindowsRdpTests.RunInRemote`: Win+R, a command,
  Enter). Posted keys do not trigger the control's own hotkeys, and the
  user's pointer over the remote desktop can swallow them.

**Learned from failed runs.**

- A trace line **inside** the step being investigated cannot say whether that
  step ran. Put one line where the step is queued and one at its entry
  (`focus queue`, `focus question-callback`).
- A queued `Dispatcher.BeginInvoke` is not guaranteed: WPF's UI thread can be
  inside UI Automation callouts for the whole wait, so an Input-priority
  operation is queued and never dispatched (nightly 249's build-VM failure).
  When a keyboard/activation step matters, take it where the state is set, or
  re-assert it from a hook, and do not rely on the queue alone.

## CI

**"The build VM" and "the VM" in this section**, in the scripts and in their
messages mean the build machine: the build laptop, unless a run's `machine`
input says `vm`, which is the old VM (`old-vm` in the runner's scripts; [Machines](#machines)).
`<home>` is that machine's home folder (`BUILD_VM_HOME` or
`OLD_BUILD_VM_HOME`, else `C:\Users\test`).

Forgejo Actions runs the gate there: every acceptance test (`.\build.ps1
-Acceptance -Full`) on the nightly and on a by-hand run of `master`, and the
release set (`.\build.ps1 -Acceptance`, a little under 5 minutes on the build
laptop) on a release. Branches and fix rounds run focused tests by hand.

**The release set.** A test that a release must run has
`[TestCategory("Release")]`. Every other
acceptance test is nightly-only, so **a new test never makes a release slower
unless someone decides it should**: write it without the label, and add the
label only when the plan says so. The unit, live and terminal-native tests run
in both.

The release set is a quick check that a release is stable, not the full gate:
one test or two per main path (each kind of login, the drawer and the form,
copy and paste, the file tab and saving an edit from it, forwards, startup and
the command line, the tabs kept for the next start, RDP, the updater, split
view, local tabs, Send to All, crash recovery, import). Its tests take a
little under 5 minutes and must stay under 5 (the user), so a test added to it
takes another's time out. What belongs in it is found by breaking the app on
purpose, one fault at a time, and seeing what a release misses. Left to the
nightly: the file keys, the drawer's edit, row menu and filter, the in-place
passphrase, the session drag, `Ctrl+Shift+PageUp/Down`, the smallest-window
form, where a tab's question hangs and coloured keywords.

**The nightly's two lanes.** Only the nightly (the scheduled one, or a by-hand
run in mode `nightly`, and only when the ref has `ci\second-session\lane.ps1`)
runs its window tests in two Windows sessions at once. `ci\vm-gate.ps1` starts
`lane.ps1 open`, a second session of the same user, beside `build.ps1
-SecondLane`: opening takes two minutes, most of them watching, so the app is
built meanwhile, and `lane.ps1 start` waits for its end before the tests.
`lane.ps1 close` in `finally`, never while `open` still runs, and at the start
of every run works off a leftover. A release, a `full` run, `build-only`, a
focused run and a ref without `ci\second-session` run one lane as before. One
lane, with a warning, also whenever `open` fails or says so — no
`<home>\second-session.json`, child sessions off, an earlier run that cannot be
worked off, `Host.exe` missing, `settings.ps1` failing, no login within 30 s,
the Host or session ending while it watches, or a `mustNotRun` program starting
while `open` watches or `start` looks once more — and when `start` fails (no
open session, or the tests not starting in 30 s). The warning carries the
reason.

The list in `ci\second-session\second-lane.txt`, one name a line, sorted, is the
tests that go to the second session; every other acceptance test, new ones too,
stays in the normal session. To move a test, add or remove its name there (any
acceptance test except those that always run after both lanes: the four that
stop and restart the fixture and, with `-SecondLane`, the three that read the
taskbar's jump list, which Windows keeps per user and an app in the other lane
writes over): a name not in `--list-tests` is a warning and that test stays in
the normal session. `-LaneTry <folder>` replaces the two lists with
`console.txt` and `second.txt` there, for trying a split; it leaves out the
terminal-native, unit/live, Windows host and fixture tests. In `tests (overlap)`
the second lane is started with its own argument file, and its filter's names
are left out of the normal session; `second lane` then waits for it and prints
its log as one block. A non-zero `done.txt` exit fails the run, naming the
failed tests. If `wait` says the lane broke off (Host, session or worker gone,
or the time up), it closes the lane, deletes its TRX and reruns the whole
second-lane list in the normal session as `second-lane-again`, with a warning. A
failure in the first two phases is kept while the second lane finishes, and
thrown after it. At the end of a normal `-SecondLane` run every acceptance test
must appear exactly once in the TRX files of `acceptance`, `second-lane`,
`second-lane-again` and `fixture-tests`; a missing or doubled name, or a skipped
second-lane test, fails and is named (`-LaneTry` compares only against its
`console.txt` and `second.txt` and leaves the fixture tests out). Warnings from
`vm-gate.ps1` and `build.ps1` go to `artifacts\second-lane-warnings.txt`; after
the summary is written each is appended to `gate-summary.txt` as
`::warning::<text>`.

Windows runs a process with no window in front on the processor's economy cores,
in either session: a calculation took 1.6 s on the build laptop instead of 0.33
s, and an app of the second session 3.1 s to its window instead of 0.55 s
(nightly run 1193). The test host lifts that for itself and for every app it
starts (`FullSpeed`); builds are still slowed.

**Triggers** (`.forgejo/workflows/gate.yml`):

| Trigger | Runs | Publishes |
|---|---|---|
| nightly, 01:00 UTC | every test on `master` (`-Acceptance -Full -WindowsRdp`, plus `-SecondLane` when the ref has `ci\second-session`); skipped when `master` is the commit the last green nightly gated | never |
| a pushed tag `YYMMDD.N` (`261201.2`) | that tag, stamped with its version: the **release set only** | **yes, when green**: the same run creates the release |
| by hand: Actions → gate → Run workflow | the `ref` given (branch, tag or commit), `mode` `full` (every test; the release set on a `YYMMDD.N` tag), `nightly` (what the nightly runs: every test plus the Windows RDP tests; when it is green on `master`, the scheduled nightly skips that commit) or `build-only` (`.\build.ps1 -NoTest`, under a minute, for checking the pipeline) | only with **publish** ticked and a `YYMMDD.N` tag as the ref; with `mode` `build-only` it is an **untested release** |

There is no `pull_request` trigger, and there must never be one: the
repository is public, and the runner reaches the VM and the fixture. A pull
request from a fork can bring a workflow file of its own, which Forgejo runs only
after somebody with write access approves it: **never approve one**.

**To publish a release:** write its text, make the tag with it, push the tag.
The text sums up **every change since the last release**: it is the release
page, which the app's `What's New` opens, so it is written for someone who uses
the app. In Git Bash, on `master`:
1. `sh ci/runner/release-notes.sh draft > artifacts/release-261201.2.md` lists
   every change: each merge into `master` and each commit made there, with its
   commit in square brackets, under advice on how to write it (delete that).
2. Rewrite each `- ? ` line as what a user notices, by the rules and in the
   steps of [ci/runner/release-text.md](ci/runner/release-text.md): Sonnet writes, a stronger model checks
   that it is true, a fresh reader asks why anybody should care. One line may take several
   changes (`[92a5c471, e4fa181e]`), and a merge that did several things gets
   several lines. What needs an action or can surprise (changed default keys, a
   crash that is fixed) comes first. Changes nobody sees in the app (tests,
   plans, build scripts) share one last line. The brackets stay: the check goes
   by them, and the page leaves them out.
3. `sh ci/runner/release-notes.sh tag 261201.2 artifacts/release-261201.2.md`
   refuses a text that leaves out a change, a commit that is not built on the
   last release and a number that is not higher than its, then makes the tag.
   It also names lines that are long or have words a user may not know: a hint,
   not a refusal. After a change to the text, `git tag -d` and make it again.
4. The user reads the text and the list of what was left out. Then `git push origin 261201.2`.

A plain `git tag` has no text: its run fails in its first step, before anything
is built. A wrong text on a tag that is not released yet: `git tag -d`, make it
again, and push it with `--force` (which starts a new run). The run that was going for the old tag publishes nothing: it ends
with `tag <tag> moved since this run started`, or cancel it.

The pushed tag's one run gates the tag and, if green, creates the release with
the text and the exe attached. To retry a release whose run failed (a flaky
test), Run workflow with the tag as `ref` and **publish** ticked: it gates the
tag again and publishes if green. An existing release is never overwritten. One
whose upload failed stands there without its exe or `.sha256`, and the retry says
so in its first step: delete that release (not the tag) in Forgejo, then retry. The
nightly and a by-hand run without **publish** never publish.

**An untested release** (your call, when the code was already seen green
elsewhere):
1. Make the tag with its text (above) and push it. It starts the release gate (the release tests, about 6
   minutes with the build), which holds the `gate` concurrency slot for that long.
2. Cancel that run: Cancel in Forgejo, or `POST
   /api/v1/repos/bmr/glitchpipe/actions/runs/<id>/cancel` with the release
   token (`<id>` is the run's `id` in `GET …/actions/runs`, not the number on the web page). Its VM task stops itself within about 30 seconds.
3. Run workflow with the tag as `ref`, `mode` `build-only` and **publish**
   ticked. It builds the stamped exe and publishes it in a few minutes, and
   the release's text says `Untested: …`.

A gate of a tag whose release already exists says so at publish and stays
green, so it can also be run afterwards as the tag's test check. That gate is
the release set only; the release's own text ends with
`This version passed the release tests before it was published.`
`.\build.ps1 -Version <tag> -Acceptance -Full -Release` publishes from any machine,
with the tag's text but without that line. The signer signs only what CI tells it of, so sign that release by hand
with the command it prints ([Publish](#publish)).

**How a run works.** The runner `CI` (repo-scoped, label `build-vm`, one job
at a time) is on the container `FIXTURE_HOST`. Each step calls its installed
`/usr/local/lib/shh-ci/gate.sh` (from `ci/runner/gate.sh`):

1. `resolve` works out the ref, version, mode and whether to publish, and asks the server for the ref's id, which the rest of the run
   keeps to. A malformed tag, a name that is neither a branch nor a tag (nor a commit's number), a publish of a non-tag or a release without its text
   (`ci/runner/release-notes.sh`) fails here. A `YYMMDD.N` is always the tag, whatever branch has the same name.
2. `start` fails at once when the VM is unreachable. When `shh-gate`,
   `shh-focus` or `shh-probe` is already running (a run started by hand on the
   VM), it waits for it to finish, for at most 20 minutes. Runs started through Forgejo never meet
   each other there: the runner takes one job at a time and queues the rest,
   from any machine. Then it writes `<home>\gate-request.json` and
   starts `shh-gate`.

   **No job hangs.** The longest a job can take is the 20-minute busy wait,
   1 minute to start, the 80-minute gate wait (up to 20 minutes of it waiting
   for the fixture lock), collecting, and the copy to GitHub. The workflow's
   `timeout-minutes: 140` ends anything longer, and the runner's own limit
   (145 minutes, `ci/runner/config.yml`) sits above it. A run still queued
   because the runner is offline is Forgejo's to time out (its abandoned-job
   timeout, 24 hours by default).
3. On the VM, `gate.ps1` (`ci\vm-bootstrap.ps1`):
   - removes the last run's log, summary and results before it says that it started;
   - checks the ref out at the id the run started with, detached (a release tag that has moved since ends the run), and cleans the tree except `.fixture-host`
     and the SSH.NET package (the same commit keeps its build, below);
   - runs that ref's `ci\vm-gate.ps1`, which runs `build.ps1` and writes
     `artifacts\gate-summary.txt` and `artifacts\gate-<id>.zip`.

   Every line of `artifacts\gate.status` starts with the run's id; the last
   is `<id> gate done <time> green|failed: <why>`. `vm-gate.ps1` sets
   `SSH_PHASE_STATUS`/`SSH_PHASE_ID`, so `build.ps1` adds a line as each
   phase starts and ends (`<id> phase start <name>`, `<id> phase done|failed
   <seconds> <name>`), and `SSH_TEST_VERBOSE=1`, so every test run prints
   one line per test with the clock time it finished and its own time
   (`13:02:11 [015/075]: Passed <name> [12 s]`). The `[12 s]` is the test
   method alone; the gap between two clock times also holds setup and
   cleanup.
4. **One step per phase:** `stage <phase>` (Build and publish, Fixture,
   Terminal-native tests, Acceptance and unit/live tests, Windows host tests,
   Second session's tests, Fixture-restart tests) prints the VM's `gate.log` every few seconds as it grows,
   ends when its phase's line comes. When the phase fails, the step fails
   once the run has ended, so that the results are there for `collect`.
   - So Forgejo shows each phase as a step with its own time, and a red step
     where it broke.
   - `wait` (Finish) prints the rest until the verdict.
   - The whole run has at most 80 minutes (a nightly took about 37 on the old
     VM and 26 on the laptop; `build.ps1` may first wait up to 20 for the
     fixture lock), counted from the first step that follows it; then the runner
     sends no more heartbeats, and the run is stopped like a cancelled one (below).
   - A ref whose `build.ps1` writes no phase lines prints its whole log in the
     first step.
   - The shared code is `ci/runner/follow.sh`: it holds the machine's choice and
     login, and each look at the VM is one login for the task's state, the status
     lines and the new log lines, and so is the start.
   - **A cancelled job stops its run on the VM.** Forgejo's cancel stops only
     the runner's step, never the VM task. So once `start` has started the
     run, every call the job makes to the VM (`vmps`) also writes
     `<home>\<gate|focus>-heartbeat.txt` (not while it only waits for
     the VM to be free), and a run the runner started (its request says
     `heartbeat`) has a watchdog. After 30 seconds without a heartbeat, it
     writes `… done … failed: cancelled`, stops the run's own processes (the
     task's descendants, no other `testhost`, `GlitchPipe` or `dotnet`),
     runs `ci\second-session\lane.ps1 close` from the checkout when the ref
     has it (for 45 seconds at most), releases the fixture lock when its
     holder is that run, and ends the task. The second session's processes are
     not descendants of the task, so the tree stop alone does not end it:
     `lane.ps1 close` logs the second session off and restores the held-back
     startup programs; if close is cut short, the safety-net logon task
     restores them three minutes after the next sign-in. Runs started by
     `ci\focus.ps1` ask for no heartbeat.
5. `collect` prints `ci\run-summary.ps1`'s summary, in folded sections:
   - results per suite;
   - each failed test with its message, and each skipped one with its reason
     (not folded; the benchmarks, which always skip, are left out);
   - the phases beside the last green full gate's (kept on the VM in
     `<home>\gate-last-green.json`, written only by a green full gate);
   - the 25 slowest tests and the time per test class.

   It fails the run unless the verdict is `green`. The zip (log, summary,
   `test-timings.csv` with every test's time, TRX files, the unit/live
   console log, key traces, screenshots) is the run's artifact; when Forgejo
   cannot store it, a gate goes on without it.
6. `publish` (only when asked) copies the exe back, checks it against its SHA-256 on the VM and that the tag has not moved, creates the release with
   the exe, its `.sha256` and its build record, using the repository secret `RELEASE_TOKEN`, and
   tells the signer the tag and that SHA-256. The token stays on the
   container and never reaches the VM. The fixture's scripts run on the same
   container as root, though, so whoever may have a branch run there is trusted with it.
7. `github` copies the release to GitHub (next paragraph).

**The copy on GitHub.** `master` and the tags get to `github.com/grajsor/glitchpipe` by Forgejo's push mirror; a release does not, so `ci/runner/github-release.sh <tag>` copies it:
- After a release, `gate.sh github` tries for up to 5 minutes until the signature is there. The script itself waits up to 2 for the tag, which must be the same on both sides. Then it makes a draft with the release's text, sends every file, compares
  GitHub's SHA-256 of each with its own, and only then publishes. So a release there is never without its signature. The newest `YYMMDD.N` is GitHub's latest.
- A build record that names another commit than the tag's stays out (261227.2 and before: the history was rewritten since).
- **It never makes a run red:** what fails is a warning in the run's log, and the release on Forgejo stands. Until it is copied, the app hears from GitHub that the version before is the
  latest, and does not ask further.
- **Copying again is by hand:** Run workflow, `copy to github`, with the tag. It is red when it fails; twice does no harm.
- **A nightly publishes nothing.** Its last step (`gate.sh github-check`, without the token) only warns when the newest release is not on GitHub or `master` differs on the two sides.
- **To take a release back,** delete it on both sides.

**Changing it.**
- `ci/runner/*` → on the development machine: `scp ci/runner/*
  root@FIXTURE_HOST:/root/shh-ci/`, then `ssh root@FIXTURE_HOST sh
  /root/shh-ci/install.sh` (idempotent; it restarts the runner only when that is
  needed, and says so when a job is in the way). Copy the files, not the folder:
  `scp -r ci/runner …:/root/shh-ci` lands in `/root/shh-ci/runner/` once the
  folder exists, and install.sh then installs the old copy. The workflows' steps call only the
  installed copy; what a workflow file itself says is run as it stands, so pushing
  one, or approving a run, is a matter of trust.
- `ci/vm-bootstrap.ps1` → `<home>\gate.ps1` on the VM, `ci/vm-run.ps1` →
  `<home>\run.ps1` beside it, `ci/infra.ps1` → `<home>\infra.ps1` (it reads
  that one, not the checkout's, which is still the last run's):
  `.\ci\focus.ps1 -Install`. `run.ps1` goes with `gate.ps1` and `focus.ps1`;
  without it neither starts, and on the old VM it is copied by hand like them.
  `gate.sh` and `gate.ps1` go together: `publish` stops when the VM does not
  name the id it built.
- **When several of them change, in this order:** the VM (`.\ci\focus.ps1 -Install`), the CI box, then the signing Pi.
- `ci/vm-gate.ps1`, `ci/run-summary.ps1` and `build.ps1` are read from the
  ref being gated; nothing to install.
- `ci/second-session/*` (`lane.ps1`, `worker.ps1`, `settings.ps1`,
  `second-lane.txt`) is read from the ref being gated too; nothing to install.
  Only the laptop has `<home>\second-session.json`, set up by hand; a ref on
  the old VM, or without `ci\second-session`, runs one lane.
- **A forgotten install:** a release stops in its first seconds when an installed script, on the CI box or the
  laptop, is not the tag's own, before anything is built. Install what it names and run the job again; the tag stays. The
  nightly compares them with `master`'s and only warns, and so does a release that is built on the old VM about that machine's copies. A release that is
  out already is not looked at. By hand, on the CI box as `runner`: `/usr/local/lib/shh-ci/gate.sh installed master`.
- The workflow file a run uses is `master`'s for the nightly, the tag's own for a
  pushed tag, and for a run by hand that of the branch chosen in Run workflow
  (`master` unless changed), whatever its `ref` input says. Its steps must exist in the installed `gate.sh`, so keep old
  subcommands (`wait`) working when adding new ones.

**Identities.**
- The runner's identity is `/etc/forgejo-runner/uuid` plus
  `/etc/forgejo-runner/token` (root only; systemd passes it as a credential).
  To replace it, create a new runner in the repo's Settings → Actions →
  Runners, put its UUID and token there, rerun `install.sh`, and delete the
  old runner.
- The runner logs in to the VM as `BUILD_VM_USER` with its own key,
  `/var/lib/forgejo-runner/.ssh/id_ed25519` (comment `shh-ci-runner`), listed
  in the VM's `C:\ProgramData\ssh\administrators_authorized_keys`. The VM's
  host key is pinned: `install.sh` writes it to the runner's `known_hosts`
  from `BUILD_VM_HOSTKEY`. If the machine is replaced or reinstalled, change
  that value on the CI box and rerun `install.sh`.
- `RELEASE_TOKEN` is a Forgejo access token that may write this repository's
  releases. To rotate it, make a new token and replace the secret under
  Settings → Actions → Secrets.
- `PUBLIC_RELEASE_TOKEN`, a secret in the same place, is a fine-grained GitHub token for `glitchpipe` alone with
  **Contents: read and write**. It has an end date: from then on each release's run warns that GitHub does not take it.

**Focused tests on the VM** (the lean check for a branch, between full
gates): `ci/vm-probe.ps1`, installed as `<home>\probe.ps1` and run by
the Interactive task `shh-probe`. Write `<home>\probe-request.json`,
`{ "runs": [ { "ref": "<branch>", "filter": "<dotnet test --filter>" } ] }`
(several runs in turn, such as a sabotage branch and then the fix), then
`Start-ScheduledTask shh-probe`. Read `artifacts\probe.log` until it says
`probe done`. It has the build and result lines and each failure's message,
and `artifacts\probe-<n>.txt` has each run's whole output. It builds SSH.NET,
the solution and the exe for each ref, and copies the fixture's `out/` from
the container, which must be up, and holds the container's run lock around
each run's tests (where that ref has `ci\fixture-lock.ps1`). A CI run that
arrives meanwhile waits for it.
After changing the script: `.\ci\focus.ps1 -Install`.

**Reading a failed run.**
- The red step names the phase.
- Its log has that phase's output, with each test's line.
- The Results step has the failed tests and their messages.
- For more, download the artifact: `gate.log` is the whole `build.ps1` output.
- Without a browser: `GET /api/v1/repos/bmr/glitchpipe/actions/runs/<id>/artifacts`, then the artifact's `archive_download_url`, with the release token. Forgejo's own e-mail on a failed scheduled run is not
verified yet: check the run list after a red nightly until it is.

**What is in front.** Right before the window tests, not before the build, one
line names the process whose window is in front (`foreground before the UI tests: …`, with
`pinned on top` when it is), never the window's title. Another program's
window there keeps the app's windows from the front and fails every focus
test (nightly 786 lost ten tests to a Windows Terminal left open on the
laptop). The nightly (`vm-gate.ps1` in mode `nightly`, so also a nightly started
by hand) passes `build.ps1 -ClearForeground`, which minimizes that window,
never closes it, and leaves explorer alone. Every other run only logs it,
because a person may be at that desktop: the one exception to "a run never
changes the desktop", and only where nobody is.
It leaves `Host` (the second session's window) alone as well: minimizing it
stops Windows drawing that session, so when `Host` is in front the desktop is
brought forward instead.
In the second session itself `worker.ps1` closes the message boxes of Windows'
own shell before the tests: one comes at every login there, for a Store
program that may not start in such a session. It also parks that session's own
mouse pointer on the taskbar: it starts in the middle of the screen, over the app.

### Focused runs on the build VM

A focused run is a few named tests (and, if asked, the screen catalogue) on
the build VM's console session against the fixture container. It is how a
branch's changed UI tests run when this machine cannot run the fixture. It
is never the full gate; that is CI's, at milestones on `master`.

```powershell
.\ci\focus.ps1 -Install          # once, and after changing ci\vm-run.ps1, ci\vm-focus.ps1, ci\vm-bootstrap.ps1, ci\vm-probe.ps1 or ci\infra.ps1
.\ci\focus.ps1 -Ref ui-redo -Filter "FullyQualifiedName~Ssh.Tests.LayoutTests." -Catalogue
```

**A commit is built once on the VM.** `build.ps1` writes the commit it built
and published to `artifacts\built.txt`. When the next run (focused or a full
gate) asks for the same commit, the VM keeps that build: it clears only the
last run's output (logs, TRX files, traces, zips) instead of wiping the
checkout, and `build.ps1 -ReuseBuild` reports its `ssh.net`, `build` and
`publish` phases in no time, about 65 s saved. A different commit is wiped
and built as before, except that the SSH.NET package
(`external/sshnet/packages`) survives the wipe, about 20 s: its own
`build.ps1` checks it against the patch. A gate does not reuse a focused run's
build: that exe is not compressed (`artifacts\publish\uncompressed.txt` marks
it), so the gate builds its own. A release (a version tag) never
reuses anything. To force a clean build of the same commit, delete
`<home>\repos\shh\artifacts\built.txt` on the VM.

**No build helpers are left behind in CI.** `dotnet` keeps MSBuild nodes and the
C# compiler server alive for about 15 minutes after a build, and on the build
laptop a run that reused the last run's was slow: build and publish 59 + 16 s
against 15 + 5 s after a pause (focus runs 836 and 837, 2026-12-20; why is not
known). `build.ps1` therefore sets `MSBUILDDISABLENODEREUSE=1` and
`UseSharedCompilation=false` when CI runs it (`SSH_PHASE_STATUS`); both are
needed, one alone was still slow. Elsewhere reuse stays on: on the workstation
a full build takes 7-14 s with it and 24 s without.
Runs go through Forgejo, so that each leaves its log. `ci\focus.ps1` directly is
quicker, but only when no Forgejo run is using the machine.

**Through Forgejo:** Actions → **focus** → Run workflow, with `ref`, `filter`,
`catalogue`, `windows_rdp` and `machine`. It runs the same `shh-focus` task as `ci\focus.ps1`, but
the run, its log and its timings stay in Forgejo's run list, with the zip
(log, TRX files, catalogue PNGs) as the run's artifact.
- **The steps** are the runner's installed `ci/runner/focus.sh`:
  - `resolve` checks the inputs: by hand only, a filter is required, and
    the filter may hold only letters, digits, spaces and `_ . ~ = ! & | ( ) , -`, 2000 characters at most;
  - `start` waits up to 20 minutes while a gate, probe or focus run is on
    the VM;
  - `stage publish`, `stage fixture`, `stage only` and `wait` (the steps
    Build and publish, Fixture, Tests, Finish) print the log as it grows,
    one step per phase, as the gate's do; the run has at most 70 minutes
    (20 of them for the fixture lock);
  - `collect` prints the run's `focus-summary.txt` (`ci\run-summary.ps1`,
    folded: results, failures, phases, slowest tests, time per class), and
    fails the run unless the verdict is `green`, and then unless its TRX
    files hold at least one test result. The zip adds
    `test-timings.csv`.
- **It never publishes and never runs `-Full`.**
- **Example:** the release set (what `.\build.ps1 -Acceptance` runs) is the
  filter `TestCategory=Acceptance&TestCategory=Release`.
- **Changing it:** `ci/runner/focus.sh` installs with `ci/runner/install.sh`,
  as `gate.sh` does. The workflow file must be on `master` to show in
  Actions; its `ref` input picks the branch to test.

- **What it runs.** `ci\focus.ps1` (development machine) reaches the VM the
  way the runner does, through `ci\vm.ps1`: root on the container with
  `.fixture-host`'s key, then the runner user's key to `BUILD_VM_HOST`. It has
  no `machine` choice: always the laptop.
- **Refuses while busy.** It refuses to start while `shh-gate` or
  `shh-focus` runs, and ends at once while a round is on.
- **Starting the run.** It writes `<home>\focus-request.json` and
  starts the Interactive scheduled task `shh-focus`. That task is set up like
  `shh-gate` (90 minutes at most) and runs `<home>\focus.ps1`,
  a copy of `ci\vm-focus.ps1`.
- **On the VM.** The task checks the pushed ref out and runs
  `.\build.ps1 -Acceptance -Only <filter>`: build, publish, the fixture
  phase, then only those tests. `-Catalogue` adds the catalogue
  (`SSH_CATALOGUE_OUT`).
- **The verdict.** `ci\focus.ps1` polls `artifacts\focus.status` every
  30 s, for at most 50 minutes (the run may first wait up to 20 for the
  fixture lock). It unpacks `focus-<id>.zip` (`focus.log`,
  TRX files, `catalogue\*.png`) into `artifacts\focus-<id>` and prints the
  result lines and the verdict. Only the newest ten of these folders stay.
- **`ci\vm.ps1 '<PowerShell>'`** runs one command there. Example: check
  `(Get-ScheduledTask -TaskName shh-gate).State` before starting anything by
  hand.

### The build on GitHub

Each push to `master` that changes more than documents is built and tested on GitHub's free Windows machines too, in 10 to 12
minutes: every unit, terminal, SSH and window test, and the real-Windows RDP tests. **It only informs.** Nothing waits for it, and the nightly and a release's own run
keep the final say. Not there: the benchmarks and the pictures.

**How it runs** (`.github/workflows`, `ci/github`). `tests.yml` has eight places, and `machine.yml` is one of them: `setup.ps1` builds the app
while `linux.ps1` starts Ubuntu with the test server in WSL, then `tests.ps1` runs one part of the tests after another. Parts 1 to 6 are
the window tests, dealt out by the time they take; part 8 is the real-Windows RDP tests; part 7 is the rest. The last job, `count` (`report.ps1`), is red unless every test that
`--list-tests` names has run and passed. A skipped test counts as failed. The places build without the code analyzers, which take a third of
the build; the job `code checks` builds once with them, so a warning still makes the run red.

- **The processor comes first.** Starting WSL 2 can freeze a machine with an AMD EPYC 9V45 for good
  ([runner-images#14938](https://github.com/actions/runner-images/issues/14938)). Such a machine stops before that, green, and a new one
  takes its place, up to three times. Never put a step that calls `wsl.exe` before that check. When GitHub has
  fixed it, the check and the tries 2 to 4 can go.
- **Who takes which part** is read from GitHub's own record of the run, so the workflow needs no right to write: the first machine to end
  its `Setup` takes part 1, and every later end of a `Setup` or a `Share` the next one (`next-part.ps1`). The names of these steps and jobs are
  part of that. With only three usable places it took 18 minutes, before there was a part 8.
- **The deal** of the window tests is by `ci/github/test-times.txt`, seconds and name, so that the parts take about the same time. A test that is not in it
  counts as an average one, so the file needs no care at every new test. To measure anew: put the `machine-…` artifacts of a run, or of several, unpacked in one folder and run
  `ci\github\report.ps1 -Folder <folder> -TimesFile ci\github\test-times.txt`.
- **Before the window tests** the exe gets High rights, as Explorer has them there and Windows lets no program drop files onto one with more; the
  screen becomes 1920 x 1080; GitHub's own windows are minimized; and the real pointer is parked on the taskbar. Without these, tests
  for dragging, focus and saved layouts fail there.
- **The real-Windows RDP tests** have the machine itself as their host, a Windows Server 2025 (`remote-desktop.ps1`): Remote Desktop is on there
  already, and a user with a password made up on the spot logs on beside the desktop. The address is Windows' own on WSL's network, as the jump
  host, the test server, has to reach it too. The Windows 11 host of the nightly keeps the final say.
- **The cache** holds our SSH.NET build, NuGet's packages and a ready-made Ubuntu, each under a key made from the files it comes from. The
  first run after a change to `tests/sshd/up.sh`, `ci/github/ubuntu.sh` or `linux.ps1` makes a new Ubuntu and takes about two minutes longer. A broken one is
  replaced by itself. To throw it all away: Actions, Caches, on GitHub.

**Reading a red run.** The run's page names the first ten problems and can be read without a login; `count`'s summary has all of them, the slowest tests and the time per test class; each
machine's logs are its artifact `machine-<place>-<try>` for 14 days.
- "no result" means that the test never ran to its end: its machine was lost or hung, or nobody took its part. A test that hangs is named first, as the one
  that was running then.
- **Grey instead of red** is a machine that reached its 40 minutes, most likely frozen. A share that hangs ends after 25 and is red.
- A lost machine makes the run red or grey even when `count` is green.
- **Only "Re-run all jobs" helps.** "Re-run failed jobs" counts the same results again.

**What it prints and keeps can be read by everybody:** no private address or name in a workflow or a test's output. No secret, token or key of
ours goes there, and the workflow never gets a `pull_request` trigger or a right to write.

**To switch it off:** Settings, Actions, on GitHub. Nothing else depends on it. Forgejo takes its workflows from `.forgejo/workflows` and does
not look at `.github/workflows` while that folder is there.

## How the app works inside

**The terminal is the Windows Terminal control.** Microsoft.Terminal.Wpf, the
WPF control from the Windows Terminal codebase, with its native VT parser and
renderer, built from microsoft/terminal at the stable release `v1.25.3551.0`
with a small patch (`external/terminal/fkshh.patch`). Its four files (the managed
wrapper, the native control, and `conpty.dll` and `OpenConsole.exe` for local
tabs) are committed in `external/terminal/bin` with
their SHA-256 sums, so a normal build needs no C++ tools and no package;
`TerminalBridgeTests.Terminal_binaries_are_our_own_build` checks the shipped
files against the sums and that the patch's exports are there, and
`check-updates.ps1` says when Microsoft releases a newer version. It is
Windows Terminal's own parser and renderer in one process
([documentation/BENCHMARKS.md](documentation/BENCHMARKS.md)).

**What the control does not do, and the app does** (`TerminalBridge.cs`,
`SessionView.FilterTerminalMessage`):
- **Modes:** the app tracks the program's terminal modes from the output
  stream (mouse tracking and encoding, bracketed paste, the alternate screen,
  a cursor reset) and sees every mouse message for the terminal window before
  the control does.
- **Mouse reporting:** programs that enabled it get the events.
- **Paste:** right-click and `Ctrl+Shift+V` paste through the app, with
  bracketed-paste markers when the program asked for them. The clipboard is
  filtered like Windows Terminal (C0/C1 controls and DEL except tab/CR/LF, LF
  folded to CR), so pasted text cannot carry an escape or a marker.
- **Copy gestures:** the control selects words itself, at the delimiters the app
  gives it (`TerminalNative.SetWordDelimiters`, our patch). It counts its own
  clicks on button-down, so the app hands it Windows' double-click as one.
- **Shift with mouse reporting on:** Shift bypasses reporting, so the control
  selects. The physical key counts and so does `MK_SHIFT` in the message (our
  patch); the app sets that for the whole gesture, so posted messages can test it.
- **The wheel:** the control makes arrow keys of it in a program that has the
  whole screen (`ShouldSendAlternateScroll`). The app dispatches the message
  itself inside `TerminalBridge.NotTyped`, so they are not relayed as typed text.
  The control makes one arrow key of a message, however far it turns, and none with
  Shift: the app dispatches a message for each notch, and for Shift's faster wheel all
  of them several times with Shift hidden. It also drops what is over a notch at each
  key and sideways report, so for those the app collects the small steps, as for its
  own mouse reports and the zoom (`SessionView.WheelNotches`); the history gets them
  as they come.

**Output path.** The session's reader thread drains SSH.NET's `ShellStream`
and hands the text straight to the control, which parses it synchronously on
that thread: that is the backpressure. A shell's channel window is 1 MiB and
is reopened only as the terminal reads (the SSH.NET patch), so a slow terminal
slows only its own shell and leaves the connection's other channels running
(PLAN.md 6). Endless output (`yes`) holds memory flat, and `Ctrl+C` reaches
the prompt in about 110 ms.

**Cipher order.** Only the order of the allow-list follows the CPU. With AES
instructions AES-256-GCM goes first: SSH.NET needs 0.69 s of CPU instead of 1.06 s for
96 MB (documentation/BENCHMARKS.md), and the server saves too. Without them ChaCha20 goes first.

**Terminal colours are not design tokens.** The interface uses the palette in
`Palette.cs`. The terminal uses its session's colour scheme, else the setting's (`xterm` by
default), set in `SessionView.MakeTheme`; the acceptance tests check all 16
colours, the 256 cube and grey ramp and 24-bit colours pixel by pixel.

**Memory with tabs.** Each tab owns one native terminal. Inactive tabs are
hidden, not destroyed, so their scrollback and programs survive. Five
connected tabs running `top` use about 264 MB, all in one process.

**SSH.NET with a patch.** SSH.NET has neither GSS-API nor agent or X11
forwarding, and keeps what they would need internal.
`external/sshnet/build.ps1` fetches upstream's 2026.0.1 tag by commit, applies
`external/sshnet/fkshh.patch` and packs `SSH.NET 2026.0.1-fkshh.42` into
`external/sshnet/packages` (gitignored), which `nuget.config` makes the only
source for SSH.NET. The patch's parts are listed under
[The SSH.NET patch, change by change](#the-sshnet-patch-change-by-change), and
[Changing SSH.NET](#changing-sshnet) says how it is made. A change needs a new
version, because NuGet caches packages by version. On Windows the Kerberos tokens come from
SSPI through `NegotiateAuthentication` (`Kerberos.cs`).

**A head start for the settings.** .NET prepares each JSON type at its first use, which takes far longer than reading
the small files. `App`'s static constructor therefore has a pool thread parse two tiny made-up texts with the real
options (`AppSettings.Warm`, `SavedSessionStore.Warm`) while WPF starts; it reads no file and keeps nothing, and the real
reads stay where they are. Medians of 14 starts on a workstation with 24 processors, 2026-12-27, without and with it: window
shown after 758 and 674 ms, startup tabs done after 1,076 and 956 ms. With one processor there was no gain. A
second start that only hands over spends about 110 ms of processor time on it. Generated JSON code
(`JsonSerializerContext`) was tried too and gained nothing.

**Environment variables need SSH.NET's internals.** SSH.NET has no public
`env` request, and an OpenSSH server only accepts `env` before the shell
request. `Session.OpenShellWithEnvironment` therefore drives the library's own
channel through `ShellStream`'s non-public constructor: open, pty, and then
the patch's `ShellStream.RequestShell`, which sends `env`
(`COLORTERM=truecolor`, then the session's variables), agent and X11
forwarding and the shell request together and reads the answers in their
order. If those internals move, it falls back to the public `CreateShellStream`: the shell
still opens, but without the variables, without agent and X11 forwarding, and
without the paced window that lets a slow terminal slow the server.

**Telling an exit from a loss.** SSH.NET raises `ShellStream.Closed` only for
the server's channel close, never for a broken connection, so that is the
signal. After an `exit` OpenSSH drops TCP at once and SSH.NET raises `Closed`
on another thread, so `Session` waits up to 500 ms for it before calling the
end a loss. Before the close comes the shell's exit status, which `Session` reads
from the shell's channel (`OnShellRequest`): a shell that failed within 5 s of its
start, with nothing sent to it, on a connection that is still up 500 ms later is an
account without a shell, not an exit (PLAN.md 3.16).

**Reconnect keeps the scrollback in place.** The reset after a disconnect
(`SessionView.ResetTerminalModes`) always leaves the alternate screen, as the
terminal can be on it without `VtModes` knowing (8-bit controls, a macro). That
restores a saved cursor even on the normal screen, so the cursor is saved right
before. The margins go with DECSTR (`ESC [!p`), which leaves the cursor where it
is; `ESC [r` would home it. Making the lines from the cursor's down single width
moves it, so it is saved and restored around that.

**tmux TrueColor.** tmux 3.6's stock `terminal-features` for `xterm*` does not
include the `RGB` flag (`tmux info | grep -i RGB` prints `RGB: [missing]`). To
have tmux advertise it, add this on the remote side (not in this client):

```
set -as terminal-features 'xterm*:RGB'
```

## Release checklist

1. `dotnet build ssh.slnx -c Release`: 0 warnings, 0 errors.
2. `dotnet test ssh.slnx -c Release`: no failures.
3. `pwsh -NoProfile -File tools/print-keys.ps1`; `git diff` must be empty.
4. The release's text: every change since the last release, in the `YYMMDD.N`
   tag ([CI](#ci), "To publish a release"). Push the tag last, after step 8:
   its CI run gates it (the release set; the nightly runs the rest) and
   publishes when green.
5. When the RDP code changed: the Windows host tests against a real host.
6. By hand: all of [At every release](ACCEPTANCE.md#at-every-release) in
   ACCEPTANCE.md, whose last item waits until the release is signed, and the
   parts of [When that part changes](ACCEPTANCE.md#when-that-part-changes) that
   changed since the last release.
7. Update the exe size under [Publish](#publish). The version comes from
   the tag; `Directory.Build.props` keeps `0.1.0` for untagged builds.
8. Stage files by name; commit; push. Rebuild after committing.

### Taking a release back

A release that must not reach anyone else:

1. On its page: `Edit`, tick **Mark as pre-release**, save. The app, and the
   README's link, ask for the latest release, which a pre-release never is. The release before
   is the latest again, and copies that have not updated are offered nothing newer than that.
2. Leave its files and the `.sig` alone. The signer signs every release from its first tag on that
   has no `.sig`, a pre-release too, so a removed `.sig` is back within the hour.
3. Release again under a higher tag, with the fault fixed or with the commit from before it.
   A copy that has updated never goes back by itself: only a newer release reaches it.

A copy that has downloaded the update but not restarted into it drops it at its next check, when the
release it runs is the latest again; `Restart Now` before that still installs it.
