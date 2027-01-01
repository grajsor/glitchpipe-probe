# PLAN.md

What GlitchPipe (GLPi) is and how it behaves: the decisions every change is
held to. The look is [DESIGNGUIDE.md](DESIGNGUIDE.md) (the design system) and
[SCREENS.md](SCREENS.md) (this app's screens), the tests that prove
each item are in [ACCEPTANCE.md](ACCEPTANCE.md), how it is built and tested is
[TOOLING.md](TOOLING.md), and ideas not planned yet are in
[FUTURE.md](FUTURE.md). PLAN.md has the behaviour and the words, SCREENS.md has
pixels, tokens and automation ids. Changing what the app does means changing
this file first. (`fkshh` is the name the patches and their exports still carry.)

## 1. Scope

GlitchPipe is a Windows SSH and RDP client: one session per tab, an SSH
session in a native terminal (the Windows Terminal control) and an RDP session
in Windows' own Remote Desktop control, with saved sessions, a deliberately
modern algorithm allow-list and nothing to install.

**In the app:** key (with or without an OpenSSH certificate), SSH agent,
password, keyboard-interactive and Kerberos authentication; saved sessions in
folders, with passwords in Windows Credential Manager; import from
`~/.ssh/config`, PuTTY, KiTTY, SecureCRT, WinSCP, `.rdp` files and an export file, and export; sessions
that connect at startup, and reopening last time's tabs; reconnect after a
lost connection; per-session keepalive, compression, environment variables,
commands after login, port forwarding, a proxy, a jump host, agent and X11
forwarding, Kerberos delegation, terminal type and font, a session log and
wake-on-LAN; RDP sessions, directly or through an SSH jump host; a file tab on
an SSH tab's own connection; local programs in tabs (3.15); input sent to
several tabs; the session drawer with its folders; `ssh://` links (3.17); the Settings dialog for the
defaults and the look.

**Not in the app:** host certificates
(`@cert-authority`), `Match` blocks. Adding anything is a change
to this file first.

## 2. Security

### 2.1 Host keys

- Verified against OpenSSH `known_hosts` before any authentication.
- An unknown key asks in the tab's terminal, as OpenSSH does: it names the key
  type and SHA256 fingerprint, then `Accept and save? (y/n): `. `y`/`yes` accepts,
  `n`/`no` declines, anything else asks again, and Escape or Ctrl+C declines.
  An RDP tab's jump host asks the same question in the tab's own RDP dialog,
  with **Cancel** as the default, and waits until the tab is shown.
- When PuTTY on this PC has a key of that type for the host and port
  (`HKCU\Software\SimonTatham\PuTTY\SshHostKeys`; `SSH_PUTTY_HOST_KEYS` replaces the key for
  tests), the unknown key's question says so on a line of its own: `PuTTY on this PC already trusts this key.`, or `PuTTY on this PC has a different
  ED25519 key for this host. This is expected only if the server's keys were changed on purpose.` It
  is still the user who answers; nothing is taken over from PuTTY and nothing is written there. A
  store that cannot be read, or an entry that makes no sense, says nothing.
- A changed key fails the connect: the tab ends `failed` with the reason on its
  status line (the form closes), then asks in the tab's question card, **Replace** or
  Cancel (the default). The card shows both fingerprints and says that a change is
  expected only when the server's keys were changed on purpose; otherwise someone may be
  in between. Cancel leaves the ended tab's `Reconnect` and `Edit Session`, and Reconnect asks
  again. Replace removes the host's stored key of that type, saves the new one
  and connects again. An RDP tab's jump host keeps the hard failure.
- A new type of key of a host that `known_hosts` has other types for is no unknown key but the same as a changed one: the types it has are asked for first (below),
  so a server that shows another has usually lost the old key, or someone is in between who offers what cannot be compared. It fails the connect and asks in the same card, `known_hosts has
  ECDSA for db, but the server sent a new ED25519 key SHA256:…`, with **Add** or Cancel (the default). Add saves the key beside the others and connects again. The card says as well what
  PuTTY has (above). An RDP tab's jump host asks in the tab's RDP dialog, as for an unknown key, and says it there.
- A new key of a server that had another one, accepted by Replace or as a new type, is held
  until the user has let something go to it, or the app ends: no password that is not
  typed then goes to it by itself (2.4), and the agent asks before it signs (3.10). It is held
  for the server and that key together, in every tab; a first contact is not.
- Key types `known_hosts` already holds for a host are asked for first. An RSA key in it that is too
  short (next point) does not count there: a server that has another key as well is asked for that one.
  When `known_hosts` has none, the types PuTTY has for it are, by the same rule, so that there is
  something to compare the key with; the key that is saved is then of that type.
- An RSA host key shorter than 1024 bits is refused before anything else, a jump host's too, as
  ssh does: `host key for <host> is RSA 768 bits, too short to be safe (at least 1024) · the
  server needs a new host key`. `known_hosts` is neither asked nor written, so an entry made for
  such a key does not help.
- `@revoked` (including patterns) always wins; `@cert-authority` is ignored.
- When a server renews the keys of an open connection, the host key it began with goes on
  without a question, also when its entry is gone or changed by then; another key, or one
  that is `@revoked` by then, ends the connection.
- `known_hosts` stays OpenSSH-compatible: lowercase host, `[host]:port` when
  not 22, plain appends, existing lines never reordered, and rewritten only
  when the user replaces or forgets a host's keys (2.1, 4.2; Add only appends): then a line for
  that host alone goes, a line that lists it among others loses its name, and a
  line that names it by a pattern gets it excluded, as OpenSSH reads it: `*.lan`
  becomes `*.lan,!db.lan` (`![db.lan]:2222` when not 22). The rest of such a line
  and every other line stay byte for byte, `@revoked` and `@cert-authority` lines
  always. Host names that would change a line's meaning are refused before
  connecting.
- A new line is appended once, under a per-file lock with a re-read and an
  exact duplicate check, and flushed to disk; two concurrent first connects
  write one line.
- When `known_hosts` is a link, what counts is the file it leads to: it is read again
  when that file changes, and written there, so the link stays. A link whose file is not
  there refuses the connect, `cannot read known_hosts: it is a link to <file>, which is not
  there`, and makes nothing: else a changed or revoked key would pass for an unknown one.
- A `known_hosts` in UTF-16 (Windows PowerShell's `>` makes one) is read but not written.
  The question for an unknown key says so and ends in `Accept? (y/n): ` (**Accept** in the RDP
  dialog): the key counts for that connection only, and the next one asks again. Replace, Add and
  Forget are refused with `it is UTF-16, which ssh cannot read · save it as UTF-8`.
- A file that another program has open is tried again for up to a second before a connect
  is refused, by every tab for itself. The window never waits for it: the form's row of
  known keys stays hidden then, and Replace, Add and Forget write in the background.

### 2.2 The allow-list

Anything not listed is never offered (`AllowList.cs`). Adding an algorithm is
a change to this table first.

| Kind | Allowed, in preference order |
|---|---|
| Key exchange | `mlkem768x25519-sha256`, `sntrup761x25519-sha512`, `sntrup761x25519-sha512@openssh.com`, `curve25519-sha256`, `curve25519-sha256@libssh.org`, `ecdh-sha2-nistp256/384/521` |
| Host key | `ssh-ed25519`, `ecdsa-sha2-nistp256/384/521`, `rsa-sha2-512`, `rsa-sha2-256` |
| Cipher | `aes256-gcm@openssh.com`, `aes128-gcm@openssh.com`, `chacha20-poly1305@openssh.com` on CPUs with AES instructions; ChaCha20 first otherwise |
| MAC | `hmac-sha2-512-etm@openssh.com`, `hmac-sha2-256-etm@openssh.com` (only for a non-AEAD cipher; none is allowed) |
| Compression | `none`; a connection that asks for compression (3.4): `zlib@openssh.com`, then `none` |
| User key | ed25519, ecdsa, rsa (signed with `rsa-sha2-*`), and their OpenSSH certificates (`ssh-ed25519-cert-v01@openssh.com`, `ecdsa-sha2-nistp256/384/521-cert-v01@openssh.com`, `rsa-sha2-512/256-cert-v01@openssh.com`) first. Never `ssh-rsa` or `ssh-rsa-cert-v01@openssh.com` (SHA-1), which SSH.NET would offer too |

**Older algorithms, for a session that allows them** (`allow older algorithms`, 3.4; off by default).
Old network devices often have nothing of the table. These are offered behind it, in this order:

| Kind | Also offered |
|---|---|
| Key exchange | `diffie-hellman-group16-sha512`, `diffie-hellman-group18-sha512`, `diffie-hellman-group-exchange-sha256`, `diffie-hellman-group14-sha256` |
| Cipher | `aes256-ctr`, `aes192-ctr`, `aes128-ctr` |
| MAC | `hmac-sha2-512`, `hmac-sha2-256`, for one of these ciphers |

- All of them are unbroken. Nothing with SHA-1, MD5 or CBC is ever offered, nor an `ssh-rsa` or DSA key: the
  lists for host keys and user keys are the same for every session.
- The client's order decides, for each kind by itself, so a server that has something of the first table gets that,
  and allowing the older ones weakens nothing there.
- In the group exchange the server chooses the group: one with fewer than 2048 or more than 8192 bits is refused
  before the client sends its value (`the server's key exchange group has 1024 bits, not the 2048 to 8192 asked for`).
- Somebody in between can strike names from the lists, which are sent in the clear, but the server signs both lists
  with its host key: he can stop a connect; to weaken it he would need that key.

### 2.3 Authentication

A new connection's form opens on `key` when one of the default key files (below) is there, else on
`password`. It never opens on `agent`, and the agent is not asked for it. The form's authentication
`method` is one of:

- **key:** a file picked from the list (never typed): `default`, the
  `~/.ssh/id_*` files, or one chosen with `Browse…`. An encrypted key the SSH
  agent already holds is signed with by the agent, as ssh(1) does, and its
  passphrase is never asked (the match is by public key: the `.pub` beside
  the file, else the key file's clear header; only that key is offered, not
  the agent's others; no agent costs no wait). Otherwise an encrypted key asks
  for its passphrase in the tab's terminal (`Enter passphrase for <name>: `,
  hidden; `Bad passphrase, try again for <name>: ` after a wrong one, at most
  three; Escape or Ctrl+C prints `^C` and ends the tab with Reconnect), where
  `<name>` is the `.pub` comment else the file name. In the connection dialog
  the password box takes it (`key is encrypted — enter passphrase`). A key file cut short ends
  the tab with `cannot read the key <file>: the file is damaged`; another one
  SSH.NET cannot read says why. A key path on a network share
  (`\\server\…`, `//server/…`) asks in the header bar first:
  `the key is on a network share (…) · open it?`, Cancel the default; a yes
  holds for that tab, so a reconnect at night does not wait for an answer. A
  device path (`\\?\`, `\\.\`, `\??\`, or a device's bare name, as
  this Windows has them: `COM1`, `NUL` in any folder) is refused with
  `key path not supported: …`. What counts is the file that would be opened,
  with `~` and `%…%` filled in, and the question names that one; the import's
  preview, the key list, Install Public Key and the agent's keys (3.10) go by
  the same. The user's own Windows profile is not asked about, also when it
  lies on a share. A certificate is found as OpenSSH finds it,
  `<key>-cert.pub` beside the key, and offered before the plain key; one that certifies another key says `… -cert.pub does not certify …`.
- **New Key… and Install Public Key…** `New Key…` is the key list's last
  entry, under a line, in the form and in the install box; it opens the
  `new key` box over its dialog: `name` (a file in `~/.ssh`; `id_ed25519`, or
  `id_ed25519_2`, `_3`… when that is taken), `passphrase` and `again` (both
  empty: no passphrase), `Cancel` and `Make Key`. Make Key writes an ed25519
  key in OpenSSH's own format (`openssh-key-v1`; with a passphrase,
  `aes256-ctr` under `bcrypt` with 16 rounds, as `ssh-keygen` does) and its
  `.pub` beside it, comment `<Windows user>@<computer>`, the key file readable
  by the Windows user alone; it never writes over a file (`<name> exists`),
  refuses a name with a path in it, one that ends in a dot and ssh's own `config`,
  `known_hosts` and `authorized_keys`, and two passphrases that differ say
  `the passphrases differ`. Cancel, Escape or × while the key is being made
  make no key (one already written is deleted; if it cannot be, the next
  `new key` box says so); a key that cannot be written says why in the box and
  leaves no partial file. Every Make Key empties both passphrase boxes,
  whatever it ends in (a refused name and `the passphrases differ` too).
  The new key
  is then picked in the list it came from; nothing else changes until the form
  is saved. The key is made in the app
  (BouncyCastle's Ed25519, SSH.NET's bcrypt), so no passphrase is ever on a
  command line. `Install Public Key…` in an SSH tab's menu opens the
  `install public key` box: `key` (the key list; the tab's own key file when
  it logs in with one, else the first `~/.ssh/id_*`), `Cancel` and `Install`.
  Install reads the key's `.pub` and adds its line to the server's
  `~/.ssh/authorized_keys` over the tab's own connection, as `ssh-copy-id`
  does: a command of its own (not typed into the shell) under `umask 077`
  makes `~/.ssh` and the file when they are missing, adds a line break first
  when the file does not end with one, and adds nothing when the line is
  already there. The comment sent is the `.pub`'s, kept to letters, digits and
  `@._-`. The box then says `added to <user>@<host>'s authorized_keys` or
  `already in <user>@<host>'s authorized_keys`, or
  `could not install: <the server's first error line>`; a key without a
  `.pub` says `no <file>.pub beside the key`. For a saved session that does not
  already log in with that key it also offers `Use Key for <name>`: the
  session's method becomes key and its key that file, saved at once, and a
  saved password no other password session uses is forgotten, as the form's Save
  does. The command needs a POSIX `sh` on the server; a Windows server's
  `administrators_authorized_keys` is not handled.
- **agent:** the keys an SSH agent holds; the agent signs and no key leaves
  it. The Windows OpenSSH agent's pipe `\\.\pipe\openssh-ssh-agent`, or the
  pipe `SSH_AUTH_SOCK` names (Pageant's, from `pageant --openssh-config`).
  RSA keys sign with `rsa-sha2-512/256` (the agent's SHA-2 flags), never
  `ssh-rsa`; certificates the agent holds go first. Messages: `no SSH agent
  at \\.\pipe\… · start the OpenSSH Authentication Agent, or set
  SSH_AUTH_SOCK`, `the SSH agent has no keys · add one with ssh-add`,
  `authentication failed: the server refused every key in the agent · add your public
  key to ~/.ssh/authorized_keys there, or set the session to password` (the password only
  when the server takes one; the login does not go on to it by itself), `the
  SSH agent did not sign · …`. The agent's pipe is only ever read off the UI
  thread, and it cannot block a connect forever: listing keys has a 5 s
  deadline and a signature 60 s (a Pageant confirmation may be waiting), after
  which the pipe is closed and the message is
  `the SSH agent did not answer within N s`. A signature of another kind than
  asked (`ssh-rsa` for `rsa-sha2-512`) is refused, a malformed
  answer is a message, and `SSH_AUTH_SOCK` must be `\\.\pipe\` and a plain
  name. The pipe must belong to this Windows user, to Windows (SYSTEM) or to
  the administrators, as PuTTY asks of its agent's: else nothing is sent, and
  the message is `the SSH agent's pipe belongs to <account> · it is not used`.
  The agent can see who asks, but never act as the user.
- **password:** the password is asked when the server asks for it, on the
  same connection and after the host-key check. A tab opened outside the
  connection dialog asks in its own terminal: `Please enter login information
  for <host>.`, then `Username: <user>` (printed) and `Password: ` (hidden).
  With no user known, `Username: ` (echoed) is asked before the connection
  opens, and the status line says `connecting to <host>[:port]` with no bare
  `@`; but first the host's port is tried with a plain TCP connect (5 s), and
  when it does not answer the tab ends at once with the connect's own message
  (`connection refused by …`, `timed out connecting to …`) and nothing is
  asked. Not through a jump host or a proxy. A saved password prints the three
  lines filled in (`Password: ` then a newline, nothing shown; after a key the reason instead, 2.4) and the login goes on without waiting. A refused
  password prints `Access denied` (a saved one its own words, 2.4) then `Password: ` again, up to three in
  total; then the tab ends
  `disconnected · login failed` with `Reconnect` and `Edit Session…`. A server that closes the
  connection before that, at its own limit, has its words shown instead (OpenSSH: `the server closed the
  connection: Too many authentication failures`). Escape
  or Ctrl+C at a question prints `^C` and ends the tab the same way. The
  asked password is never stored, and a reconnect asks again. A proxy password is
  asked in the terminal before the login lines
  (`Password for proxy <user>@<proxy>: `, hidden), or stays in the form when
  Connect was pressed there.
  - **Whose password it is** is said by the app, never only by a server. After anything
    a server has said in the login (its banner, an instruction, a question of its own)
    the lines `Please enter login information for <host>.` / `Username: <user>` are
    printed again above the next question for a password, the tab's own or a jump
    host's, in one piece with it. What a server says while a question is open is
    printed when that question has ended. A passphrase goes to no server and needs no
    such lines, and an RDP tab's page always names the jump host.
  - **The server's own questions (keyboard-interactive).** The first hidden prompt gets
    the password, unless it names a code, a token, a PIN or another factor, or has no
    words at all (`> `). Such a prompt is asked as the server words it, and the password
    goes to the next hidden prompt that names none. The words that count are those of
    the usual login modules and of the languages they are translated to (`code`,
    `passcode`, `token`, `OTP`, `PIN`, `one-time`, `verification`, `second factor`,
    `phone`, `challenge`; `kod`, `Einmal…`, `usage unique`, `код`, `验证码`, `인증번호` and
    the like). An account in the prompt (`Password for me@codehost:`) does not count, nor
    does the login's own user or host (`Password for push01:`). A notice above the
    question (`Approved users only.`) counts only with a word that means nothing else,
    such as `code` or `token`. SSSD's `First Factor`, a Cisco switch's `User Access
    Verification` and the Danish `adgangskode` are the password. No list is complete, so
    where the password is typed for such a prompt the question is the server's words, not the
    app's `Password: `. A server that takes the password only this way gives the same
    three tries, each of them the whole login again, its code too. Once the password
    method has used up its tries, keyboard-interactive is not started.
  - **How they are asked:** in the terminal, echoed ones showing what is typed and
    hidden ones nothing, with who asks in front, as ssh(1) does: `(user@host)
    Verification code: `, a jump host with its own user and host. A question of several
    lines (Duo's choices) is printed whole, its last line being the question; of a line
    longer than 200 characters, and of more than 40 lines, the end is kept. The server's
    instruction text is printed above them as plain text: direction marks are shown as
    `\uXXXX`, never obeyed. A connect from the connection dialog asks there too: the
    dialog steps aside and comes back after the question.
  - **Cancel and time:** Cancel or Escape ends the login there and asks nothing more
    (`authentication failed: keyboard-interactive was cancelled`); no answer
    within 120 s of printing it says `authentication failed: no answer within
    120 s`. The time a question is open does not count against the connection's
    own limit, and the server has 120 s to answer a password, a code or the request
    for one (a push to a phone, a slow directory); then the connect fails with `the
    server did not answer the login within 120 s`. A server that asks more than 50
    questions in one login is given up. Cancel closes the connection at once, and a
    question goes with its connection, the password's too, in a tab and in an RDP tab's
    dialog. One that is still open when the server lets the login in (a push approved
    meanwhile) or asks something else ends unanswered.
  - **A second step.** A server that wants one more step after it accepted the key or the
    password (AuthenticationMethods publickey,keyboard-interactive or
    password,keyboard-interactive) gets every prompt of that step asked in the
    terminal the same way, before any password fallback; the accepted password
    is never sent again unasked, but for one case: a server that took a password nobody
    typed by keyboard-interactive and then wants it by the password method too. A
    password it wants after the key (or the agent's) is
    asked in the terminal, from the connection dialog too. A refused key brings no
    second step, nor does a server that lists other methods after the password it took.
  - **What failed is said as it was:** `authentication failed: the server accepted the key
    and refused the next step`, or `… and also wants publickey`, in a tab as in the form.
    If a code was asked too, it is `… refused the password or the code`, since either may
    be wrong; another question of the server's is `the answer`. A key and then the
    password refused are both named. An RDP tab's dialog says the same at the next
    question. `the password has expired · the server wants a new one · change it there
    first` is not retried, and the password does not count as refused.
    When the server does not take the method at all, the message says so and
    names what it takes: `the server does not offer password authentication · it takes
    publickey`.
  - **The server's banner** (a notice, or why an account is refused) is printed in the
    terminal, cleaned like the instruction text, at most 40 lines; a jump host's too.
    Not in an RDP tab, which has no terminal.
- **kerberos:** `gssapi-with-mic` (RFC 4462 section 3) with the Kerberos V5
  mechanism, through Windows SSPI: the logged-on user's ticket for
  `host/<host as typed>`. No GSSAPI key exchange (it would replace the
  host-key check), no other mechanism; the ticket is delegated only when the
  session asks (3.12).

**`default` follows OpenSSH without `-i`.** Of `id_rsa`, `id_ecdsa` and
`id_ed25519` in the key folder (`%USERPROFILE%\.ssh`):

1. every one that loads without a passphrase is offered, in that order, in
   one connection; one that cannot be read is passed over, and named only when no
   key is left to offer, before the login goes on as in 3;
2. if none does, the agent signs with any of them it holds; else the first
   encrypted one asks for its passphrase;
3. if there are none, the login goes on to the password, by the password method or the
   server's own questions (the user): the tab asks in its terminal, and the
   form switches to password and says `no default key in ~/.ssh (id_rsa, id_ecdsa,
   id_ed25519) · enter the password`. If the server takes no password either, the
   message says both, and `to use your SSH agent's keys, set the session to agent`;
4. if the server refuses them all, the message names every key offered.

A refused key that the login does not go on from says what to do: `… · add your public
key to ~/.ssh/authorized_keys there`, and `, or set the session to password` when the
server takes one.

**A refused key falls back to the password,** like ssh(1), when the server
still lists `password` or `keyboard-interactive`. In the connection dialog the
form switches to password auth, says `authentication failed: the server refused
the key … · enter the password` and focuses the password box. A tab opened
outside the dialog asks in its terminal, on the same connection (a saved
password answers first and the terminal says so, 2.4), when the server lists `password`; with only
`keyboard-interactive` it asks nothing and ends with the refused key.

**Kerberos messages** say what to fix: `kerberos: the domain does not know
host/x · use the host's full name`, `kerberos: this Windows logon has no
Kerberos ticket · …`, `authentication failed: the server refused kerberos`,
`the server does not offer kerberos (gssapi-with-mic)`. There is no automatic
fallback to a password.

**SSH.NET has neither GSS-API nor agent forwarding** and keeps what they
would need internal. It is built from upstream's 2026.0.1 tag, fetched by
commit, with `external/sshnet/fkshh.patch`: Kerberos (`IGssapiContext`,
`GssapiWithMicAuthenticationMethod`, messages 60–66); agent and X11
forwarding (`SshClient.ForwardAgent` and `ForwardX11`, the
`auth-agent-req@openssh.com` request, and server-opened
`auth-agent@openssh.com` and `x11` channels bound to a stream); and the
channel, window, forward, bcrypt, password, keepalive and key exchange changes the app relies
on (the list of patch versions is in TOOLING.md). It ships as package
`SSH.NET 2026.0.1-fkshh.42`, the only source for SSH.NET (`nuget.config`). The
patch is written to be offered upstream; what upstream takes leaves it.

### 2.4 Secrets

- Passphrases and key material are never stored.
- A password may be saved: only in Windows Credential
  Manager, one generic credential per target named `ssh:user@host[:port]`,
  for this Windows user (DPAPI). A proxy's password likewise, as
  `ssh:proxy:user@host:port`, and an RDP session's as `ssh:rdp:user@host:port`,
  with ` via jump:port` after it behind a jump host and ` via gateway gw:port` behind an RD Gateway, whose
  own is `ssh:gateway:user@gw:port` (3.13). Never in `sessions.json`, `recent.json`, a
  log, a message, an accessible name or the clipboard.
- Every export (4.4) is encrypted whole under a passphrase; a profile export
  never carries known_hosts, key files or the agent's keys (the user).
- Password boxes are cleared after use. A typed password or passphrase is not
  kept for a reconnect (3.7). A hidden terminal question never echoes, logs,
  traces or puts its answer in the scrollback, and keys typed while one is
  open are not in the key trace.
- A password typed in a tab's terminal is offered for saving on its status
  line after the login: `save the password for user@host?` with **Save**,
  **Not Now** and **Never**. Save writes it to Credential Manager under the
  existing target (replacing an older saved one); Not Now leaves it unsaved;
  Never stores the target in `settings.json` (`neverOfferSave`, one entry,
  compared ignoring case) so that user@host is not offered again until the
  form's `Ask Again`. While the offer stands the tab's menu has `Save Password`,
  which does what **Save** does, as the terminal keeps the keyboard. The offer stays until the tab ends or
  reconnects, and it is never offered for a passphrase, a proxy password, a user with a `:` or
  a password that came from the form or was already saved.
- A password saved for `user@host[:port]` answers first, without a question and
  only after the host key, wherever an SSH tab would ask for it in its terminal:
  also after a refused key, after the user was asked, and for a target typed in
  the drawer or on the command line. When it answers after a key was tried, the terminal
  says why, so that nobody takes the key for the one that works: `the server refused the key
  ~/.ssh/id_ed25519 · using the saved password` (`the keys …, …` for several), and when the server accepted
  the key, or one of the agent's, and wants a password as well, `the server also wants a password ·
  using the saved one`. Unless it is the session's own, the user's
  case must match, a jump host's too, and a user with a `:` has none. A jump host's own login
  asks instead, after a refused key (3.9). A refused one prints
  `the server refused the saved password` and the terminal asks, and the tab asks
  from then on, so that nothing sends it again by itself: until a login with a
  saved password works, a password is saved or the session is opened anew. A connection lost right
  after the saved password was sent, twice in a row, counts as refused; a wrong code
  after an accepted password does not, by whichever method it was accepted, nor does Cancel at a question after it, nor
  a server that says goodbye because it has too many connections or is going down. The saved password of a jump host's own session
  goes by the same rules, each jump host for itself.
- Before a saved or kept password goes to a server whose key is held (2.1), the terminal says `The host key of <host>
  is new. The password is not sent by itself.` and asks `Send it? (y/n): `. `y` sends it, `n` asks for the
  password as if none were saved, anything else asks again, and Escape or Ctrl+C ends the login. For an RDP tab's jump
  host its password page opens instead and says it. `y`, or a password typed at its question, ends the hold.
- Credential Manager's names ignore case: a password saved or removed under a name
  replaces or removes the one in other capitals too.
- A paste is filtered like Windows Terminal: every C0/C1 control and DEL
  except tab, CR and LF is removed and LF becomes CR, so pasted text cannot
  carry an escape or a bracketed-paste marker.
- The terminal control is built from Microsoft's source at a pinned release
  with `external/terminal/fkshh.patch` and committed with its SHA-256 sums; a
  test checks on every run that the shipped files are exactly that build.
- Windows' own libraries that the app calls, Explorer and Notepad are taken from
  Windows' own folders, never from the app's or the current one, as a local
  program's bare name is (3.15); only a Notepad that is not in System32 (the
  Store's) is left to Windows to find by name. An editor, a viewer or a wake program named without a folder is looked for in
  Windows' folders, on the `PATH` and in Windows' list of installed programs (`App Paths`) first; only one that is in none of them is left to Windows.
  One that turns out to be a batch file (`code` is `code.cmd`) gets no file name in which `cmd.exe` would replace something (`%PATH%`, `%1`).

## 3. Connecting

### 3.1 The connection form is a dialog

No tab is made by opening the form. A tab appears only when **Connect** (or
**Save & Connect**) starts a session; with no tabs the window shows the empty
state: `no connections`, **New Connection…** and **Saved Sessions…**.

- **The dialog:** the one connection form shows in a modal dialog over the
  window (widths: SCREENS.md 7.3), titled like the form, centred and kept
  centred over the owner as it moves and resizes; it grows to the form up to the owner's
  height minus 48 and never past it, and its actions
  (`Connect`, `Save`, `Save & Connect`, `Cancel`) stay pinned. The main window
  takes no input while it is open. While a connection form is open (shown or
  stepped aside for a question), Settings and a second start's new connection or drawer do
  nothing (its drawer under any other dialog neither); the form is brought forward only when it is shown (a form stepped
  aside stays aside, and its question keeps the keyboard). Escape, Cancel or ×
  closes it; closing the owner closes it too and exits the app.
- **The form:** every option of the connection, in section cards (SCREENS.md
  7.3), one label column: `connection` (protocol, host with its port, user with `if empty` on the same row),
  `authentication` (method, password with `save password`, key with `Browse…`), `terminal` (type, font
  and size, terminal colours; an SSH session), `rdp` (its seven settings, 3.13; an RDP session),
  `saved session` (name, folder, colour, `connect at startup`, `open in its own window`, `log to file`); then
  `Show Advanced` (3.4, 3.5: `network` with the jump host, for an RDP session the gateway (3.13), and the wake rows;
  `forwarding`, the session's forwards as a list under `ports` with `Edit
  Forwards…`; `environment`; `after login`; `files`, the command that serves
  them; `saved commands`), `Connect`,
  `Save`, `Save & Connect`, and the message line. Rows that do not apply to
  the method are hidden.
- **The key field:** `default`, the `~/.ssh/id_*` files, every key a saved
  session uses and every file picked with `Browse…` or made with `New Key…`
  since the app started, A–Z, shared by every tab; nothing new is stored.
  `New Key…` is last, under a line (2.3).
- **Pending:** `+`, `Ctrl+Shift+T`, **New Connection…** and **Edit…** open the
  dialog for a pending session, which is not in the tab strip: Connect
  promotes it (the tab appears) and hides the dialog when it connects; a
  failed connect keeps the dialog and re-enables Connect. Cancel closes it and
  removes a tab that never connected; an ended tab keeps its terminal and its
  links. **Save** writes without making a tab and closes a pending dialog; in
  a connected tab's dialog it stays and says `saved`.
- **Open, startup and command-line tabs** are made directly and connect; they
  are not pending. The drawer's **Edit…** opens the dialog filled in without
  connecting; **New Connection…** empties it, in the folder of the row picked in
  the drawer (4.2). The host field also takes `user@host[:port]` and the recent
  targets (`recent.json`); leaving it, or connecting, splits that into host,
  user and port, dropping `ssh://` in front and the brackets of an IPv6
  address. A port that was not typed leaves the port field as it is (a recent
  target picked without one is port 22 in an ssh session). A password in it
  (`user:pw@host`) is refused with
  `a password cannot go in the host field · type it in the password box`, and the
  text stays as typed. The user field takes a `:`, which some jump servers have in
  their user names.
- **Enter** in the form does what `Connect` does, while that is enabled. A form
  opened with the drawer's `Edit…` does what `Save` does instead, until its
  `Connect` has been pressed (the user). An open list, a box of
  several lines and a focused button keep their own Enter.
- **From the command line:** up to 16 positional targets, one tab each. A
  saved session's name wins, ignoring case; otherwise
  `[ssh://]user@host[:port]` (the scheme in any case, IPv6 bracketed). Startup
  sessions are skipped when any target is given. A password in the target
  (`user:pw@host`) is refused with
  `a password cannot go on the command line · type it in the tab`. Each error ends its tab `failed` with
  the message on the status line, no dialog (as in 3.7). With an unknown option (`-x`, `--x`) nothing on the line is
  opened, no target, form or drawer: one such tab says `unknown option --x`, for `-p`
  `unknown option -p · the port goes behind the host: bob@host:2222`. A saved session's name that begins
  with one `-` is no option, and after `--` no word is. A typed target
  connects by `key` with `default` (2.3), with the form's host-key question, and has no
  saved-session name; a password saved for that target is used (2.4). `--size` and `--screenshot` work.
  After `--link` the rest of the line is one `ssh://` link (3.17), whatever it looks like.
- **Connect** uses the form as it stands; unsaved edits are a one-off. A tab
  connected to another host or port than its session's is titled as a typed
  target, without the session's colour, until it connects to the session's own
  again; while the edits are not saved it is also recorded (3.6) as a typed
  target. A
  saved password is used when the form still has the session's target and the
  password box is empty. A refused saved password says
  `authentication failed: the server refused the saved password` and waits for
  a typed one.
- **Save** writes the form as that session (renaming it if the name changed)
  or, after New Connection…, as a new one. Only what was changed in the form is
  written: every other field stays as the file has it now, since the drawer,
  Settings or another tab may have changed it after this form was filled. What
  the app itself put into the form (a user typed in the terminal, the method
  after a refused key, the tab's own forwards) is not a change, until the user
  sets that field by hand, to the same value too. What belongs
  together goes together: host and port, method and key, user and `ask`, proxy,
  jump host and gateway, agent forwarding and
  its keys, the RDP settings; and when the protocol was changed, here or in the
  file, the whole form is written. A rename is followed everywhere the
  session is used: the sessions and open tabs that have it as their jump host
  (3.9), its own window's place (7.2), the saved layouts (4.5), and its own open
  tabs, whose pills, forms and records take the new name. `save password`
  ticked with a typed password saves it, together with the host, port, user and
  method (for a remote desktop the jump host and the gateway too) the form shows, whoever put them there; taking the tick away forgets it (for
  every session with that target, as `Forget Saved Password` does); ticked and
  empty keeps it. A box that was not ticked when the form opened, and was left
  so, forgets nothing. The box and the state under it are looked up each time
  the form opens. A changed target moves a saved password, but never over one
  that is saved for the new target: that one stays. When a session with another method
  moves to another address, the password saved for the old one is forgotten, not taken
  along. No move forgets one that another saved session logs in with (4.1). Switching away
  from password auth forgets it (unless another password session uses that target); as soon as another
  method is picked in the form the state says `the saved password is forgotten on Save`, or `a password is
  saved for this address` when it stays, and nothing while the form's address is another one too. The
  password row's state says
  `saved · leave empty to use it` with `Forget Saved Password`, which deletes
  the stored password at once (not on Save); `never offered` with `Ask Again`
  clears a save-offer Never mark. Both show when the password is saved and the
  target is also marked never. A saved ssh session with another method shows
  `a password is saved for this address` with the same `Forget Saved Password` when one
  is, since a refused key goes on to it (2.4).
- The host row says which keys `known_hosts` holds for the host and port:
  `host keys known · ED25519, RSA` with `Forget Host Keys`, which removes every
  entry for that host at once (not on Save). A line with a pattern (`*.lan`) stays for
  the other hosts and excludes this one (2.1). No entries, no row. For a remote
  desktop with a jump host it is the certificate pinned for the two (3.13):
  `certificate known` with `Forget Certificate`.
- **Save & Connect** saves, closes the dialog at once, then connects with what
  was typed as the drawer's Open connects: progress and any question show in
  the tab, and a failure ends the tab like Open's.
- **On a connected tab:** the tab menu's `Edit Session…` opens the form again
  for the tab's own session (on an SSH or RDP tab; not on a tab that is still
  making its first connection; a local tab's opens the `local program` box,
  3.15). `Save` there saves and says ` · the font and colours change now, the rest at the
  next connect` (with another files command ` · the font, colours and the files command change now, the rest at the
  next connect`; a remote desktop has neither: ` · in use at the next connect`). With the protocol
  changed the tab stays what it is connected as until then, its menu and its end too; `Connect` or `Save & Connect` asks
  `reconnect <tab> with these settings?` (action `Reconnect`, Cancel the
  default) instead of dropping the live connection. Cancel keeps the form and
  the connection; Reconnect closes the form and connects again in the same tab
  as the status line's `Reconnect` does. The fields are checked before the
  question: one that is wrong is named in the form, and nothing is dropped; a
  reconnect that runs goes on. A
  form that is open when the tab's own reconnect succeeds stays open with what
  was typed, and keeps the keyboard. A user name asked for at that reconnect is
  the tab's, and does not go into the form. A changed host key at that reconnect closes
  it, and what was only typed there is dropped: **Replace** connects with what the
  tab had.
- **After a failure:** Connect's failures keep the dialog, and Cancel then puts back the form and the
  terminal's font and colours as they were before; a field that is
  waiting for an answer keeps the keyboard, otherwise `Connect` has it, so
  Enter tries again. A refused password is selected, so typing replaces it; a key
  picked after `key is encrypted` is the one used. Save & Connect's failure is the tab's: `failed`, the
  reason on the status line and in the terminal (`[reason · press r to retry]`, and `r`
  does), `Reconnect` and `Edit Session`; so is an
  unexpected RDP end or giving up a reconnect. A filled target box is not
  focused by a failure.
- **Cancel while connecting:** the dialog stays while a connect runs. Its
  fields, `Connect`, `Save` and `Save & Connect` are off (in a form opened while
  the tab reconnects by itself, only `Connect` and `Save & Connect`). Its
  `Cancel` cancels the attempt (TCP, SSH, agent, shell
  or jump), closes the dialog and removes a tab that never connected. A
  connected tab's dialog just closes. A host-key question already on screen is
  answered, not cancelled. Closing the tab or the window does the same; a
  connection that succeeds after the cancel is disposed before any UI uses it,
  and the background SSH connect is disposed again when it finishes (a late
  success cannot leave the socket open). A cancel while the TCP connect or the
  server's identification is under way closes the socket at once (SSH.NET's
  cancellable connect); key
  exchange and login are not cancellable inside SSH.NET, so a cancel there
  closes the socket when they end.
- **Closing does not wait:** a tab or the window detaches the terminal and
  the event handlers first, then the network teardown runs on the thread pool.
  A frozen socket cannot hold the UI for the channel-close timeout; the
  window exits without waiting for the last teardown.
- A connected tab is terminal and status line only. Tab and Shift+Tab go to
  the server (completion; HT and `ESC [ Z`), never to the window's focus
  navigation; Ctrl+I sends HT too. So do the arrow keys, Home, End, Page Up and Page Down, plain
  or with `Ctrl` and `Shift` (but Shift with a Page key scrolls the history on the normal
  screen, 6), dispatched to the terminal itself so its
  encoding is kept (`ESC O A` in application cursor mode), and WPF's own
  arrow-key focus navigation never runs. `exit` or logout keeps the terminal
  and scrollback and shows the ended tab's `Reconnect` and `Edit Session…`; ×
  on the tab closes it. The status line has no `Save` or `Disconnect`: the
  form, `exit` and × do those, and Tab stays the shell's.

### 3.2 The user

The user field's tooltip names the forms it takes: for SSH
`the user on the server: user or DOMAIN\user; empty: as "if empty" says`, for
RDP `user, DOMAIN\user or user@domain; empty: asked when connecting` (3.13).
It changes with the protocol.

Left empty, `if empty` decides, as PuTTY's "when username is not specified":

| `if empty` | Connect with an empty user |
|---|---|
| `Windows user (name)` (default, as ssh) | logs in as the Windows user name |
| `ask (login as)` | `login as: enter the user name` and the user field takes focus; Enter connects |

The user is saved as typed, so an empty one stays empty. A saved password
needs a user: saving one for an asking session without a user says
`a saved password needs a user`.

### 3.3 Terminal type, font and colours

The terminal is always the Windows Terminal control; the type is what the
server is told (`TERM`):

| Value | Use |
|---|---|
| `xterm-256color` (default) | every modern server |
| `xterm-direct` | programs that read 24-bit colour from terminfo; needs that entry on the server (`ncurses-term`) |
| `xterm` | old servers without `xterm-256color` |

`COLORTERM=truecolor` is sent for all three, because the control renders
24-bit colour whatever `TERM` says. Nothing else is accepted (no `vt100`,
`linux`, `screen`). The shell gets `IUTF8` and `ERASE=0x7F`. It hears of every
new size of the window, also of one the window got during the login.

**Font:** `default` (Settings', 5) or an installed monospace family,
and a size of 6–36 pt or empty (the default). A new default reaches every
connected tab without a font of its own at once. A connected tab can be
zoomed on top of that (6).

**Terminal colours:** `default (xterm)`, which follows Settings' scheme (5) and names
it, or a scheme of the session's own (6), which a change in Settings leaves alone. Each
entry of the list shows its scheme's background and six colours beside the name. The
words highlighted (6) and the command line of the session's file tab (7.1) have the
same scheme; a Duplicate takes the original's. Saved here or in the drawer, other colours
reach every open tab of the session at once; a tab whose form has others, not saved,
keeps those in the form. A local tab always has Settings'.

### 3.4 Advanced options

`Show Advanced` in the form opens these; a session that uses one opens with
them shown. Empty or `default` means Settings' value (5).

| Option | Values |
|---|---|
| keepalive | seconds between keepalives, 0 off, up to 3600; default 30; three unanswered are a loss (3.7) |
| compression | `default`, `zlib` (`zlib@openssh.com` after login, as `ssh -C`), `off`; default off |
| allow older algorithms | a box, the last row of `network`, off by default: the older algorithms of 2.2 for this session's own connection; under it, while it is ticked, `used only when the server has nothing newer` |
| environment | `NAME=value` per line, at most 32; names `[A-Za-z_][A-Za-z0-9_]*`, values without control characters. Sent as `env` requests after `COLORTERM`; the server's `AcceptEnv` decides. Once the server has given the terminal, they, agent and X11 forwarding and the shell are asked for together and the answers read afterwards, so on a slow line they cost one round trip in all |
| commands after login | up to 10 lines of 200 characters, typed into the shell in order, each with Enter, the first 200 ms after its first output (or after 2 s), the others 200 ms apart; again for every new shell of the session |
| files command | the command that serves the session's files (7.1) in place of the server's own SFTP, such as `sudo /usr/lib/openssh/sftp-server`; one line of up to 200 characters without control characters, run on the server by the account's shell and never typed into the terminal; it must not ask for a password, as nobody can answer it there. Empty is the server's own. The field's list has the usual places on Debian and Ubuntu, Red Hat and Fedora, and Arch. SSH sessions only |
| forwards | section 3.5 |
| proxy | section 3.8 |
| jump host | section 3.9 |
| wake MAC, wake wait | section 3.14 |
| forward agent | section 3.10 |
| X11 display | section 3.11 |
| delegate kerberos ticket | section 3.12 |

The status line shows `zlib` when it was negotiated and names refused
variables (`env not accepted: …`, in `Warn`). While the connection uses one of the older
algorithms of 2.2 the line warns with ` · older algorithms`, in `Warn`, and its tooltip names
them (`older: aes256-ctr, hmac-sha2-256`); with the box ticked and a server that knows better it says nothing.

### 3.5 Port forwarding

One forward per line, as OpenSSH writes them; IPv6 in brackets; at most 32:

| Line | Forward |
|---|---|
| `L [bind:]port:host:hostport` | local: this machine's port → `host:hostport` reached from the server |
| `R [bind:]port:host:hostport` | remote: the server's port → `host:hostport` reached from here |
| `D [bind:]port` | dynamic: a SOCKS4/4a/5 proxy on this machine (CONNECT only, as ssh(1)) |

- Every forward listens on 127.0.0.1 (this machine's for `L` and `D`, the
  server's for `R`) unless a bind address is typed; `*` is every IPv4
  address, as for ssh(1). A bind other than the
  default is kept in the display (`L 127.0.0.2:8080`, `L 0.0.0.0:8080`,
  `D [::]:1080`); one outside loopback (127.0.0.0/8, `::1`, `localhost`) is
  listed among the status line's warnings as
  `exposed beyond this machine: …` and turns it `Warn`, and the form shows
  `exposed beyond this machine: …` under the forwards list.
- **`localhost` is both loopbacks,** as for ssh(1). An `L` or `D` on it listens
  on 127.0.0.1 and `::1` here. When another program has the port on one of the
  two, the forward listens on the other, and its row says so (`listening on
  127.0.0.1 only · [::1]:8080 is in use`); a PC without IPv6 has only the one,
  and nothing is said. One that listens on all addresses (`0.0.0.0`, `[::]`) does
  not have the port in that sense: Windows gives the loopbacks to the forward, as
  it does for a plain `L 8080`. An `R` on it asks the server for `localhost` by
  that name. At a login those on `localhost` start last, so that another line with
  the same port on `127.0.0.1` or `[::1]` gets its own.
- **The target of an `R`** is looked up at each connection, and its addresses
  are tried until one answers: `localhost` reaches a program that listens on
  127.0.0.1 as well as one on `::1`. A name that is not found refuses that
  connection (`target refused`, below), not the forward.
- **In the form** the session's forwards are a list in the `forwarding` card's
  row under the label `ports`: one row per forward with its sentence in 13 px and
  its OpenSSH line in 11 px `Dim` under it, a 1 px rule between rows, the
  sentence reading as the table below; `none` when there are none. `Edit
  Forwards…` under the rows opens the editor, the one control below.
- Each line reads back in one sentence as the table below; `here` is this
  machine and the server is the host as typed in the session. A loopback target is
  reached on the server (`on <server>`, L) or here (`here`, R); another target
  adds `reached from <server>` / `reached from here`; a non-loopback bind says
  `open to your network` (L, D) or `open to its network` (R):

  | Line | Reads |
  |---|---|
  | `L 4096:127.0.0.1:4096` | `localhost:4096 here → 127.0.0.1:4096 on 192.0.2.12` |
  | `L 0.0.0.0:8080:intranet:80` | `port 8080 here, open to your network → intranet:80, reached from 192.0.2.12` |
  | `L 8080:localhost:80` | `localhost:8080 here → localhost:80 on 192.0.2.12` |
  | `R 4096:127.0.0.1:4096` | `localhost:4096 on 192.0.2.12 → 127.0.0.1:4096 here` |
  | `R 0.0.0.0:4096:127.0.0.1:4096` | `port 4096 on 192.0.2.12, open to its network → 127.0.0.1:4096 here` |
  | `R 9000:build.lan:22` | `localhost:9000 on 192.0.2.12 → build.lan:22, reached from here` |
  | `D 1080` | `SOCKS proxy at localhost:1080 here, out through 192.0.2.12` |
  | `D 0.0.0.0:1080` | `SOCKS proxy at port 1080 here, open to your network, out through 192.0.2.12` |
  | `L [::1]:8080:[::1]:80` | `localhost:8080 here → [::1]:80 on 192.0.2.12` |

- They start after login, off the UI thread, and again after a reconnect (the
  tab's current set; see the editor below). A reconnect or a close frees the old
  connection's ports all at once, before its shell is closed.
- One that cannot listen (port taken, server refuses) is named in the status
  line (`fwd failed: L 8080 (…)`, `Warn`) and the session stays; active ones
  show as `fwd L 8080, D 1080`. For an `R` the server gives no reason, so the
  line says `fwd failed: R 9000 (the server will not listen on 9000: in use
  there, or not allowed)`, and so does the editor when an `Add` is refused.
- **A refused `R` is asked for again** after a login or a reconnect, since the
  server can hold the old connection's port until it notices the loss: after 5,
  10, 20 and 40 s, then every 60 s, for 5 minutes in all. So is one that the
  server did not answer in time; an answer that comes later gives the port back,
  and until it has come no other request for that port is sent.
  Meanwhile its row says
  `… · trying again`; once it listens the warning goes by itself. After that it
  stays failed until the next reconnect, or until it is removed and added again.
- A connection through a forward whose target is down closes only that
  connection and names the forward once in the status line
  (`fwd L 8080: target refused`, `Warn`), however many connections fail. The
  full reason (`127.0.0.1:4096 refused on 192.0.2.12`, or SSH.NET's message)
  is in the tooltip and the editor. A later connection that succeeds clears it.
  The signal is SSH.NET's: `RequestReceived` comes before the channel opens, so
  it clears, and (patch `fkshh.5`) an open failure raises `Exception` with
  the server's reason, so it sets again at once. No timer. Behind a remote
  forward the server is told too (`connect failed`, never the address or the
  reason), so the program there does not wait; the same for a connection whose
  forward is not, or no longer, there. The program behind a `D` gets the SOCKS
  answer for a failure. A target that takes long to answer is waited for as long
  as the server tries, as with ssh(1).
- **A side that has finished sending still gets its answer.** When a program,
  here or there, ends its sending side (`nc -N`, a tool that streams up and
  waits for "ok"), the other side is told and everything it still sends comes
  through. The connection ends when both have finished, when the program is
  gone, or with the forward or the tab; one whose far side never finishes
  stays open, as with ssh(1).
- A server can have at most 1,024 connections open through a tab's remote
  forwards; one more is refused before anything is started for it.
- **A local program that stops reading** holds up its own connection only: at most 2 MiB waits for it here (OpenSSH's
  window for a forwarded connection), then the server waits, and the tab, its other forwards and its files go on. The
  same holds for a program behind a remote forward. When the far side has sent everything,
  the program is told so after its last byte, and what the server sent before it closed still arrives. Removing the
  forward or closing the tab ends the connection at once.
- **The Forwards editor** is one control with one look, live and saved: each
  row is its sentence and, under it, its OpenSSH line in 11 px, with `Remove` at the right and vertically centred on the pair,
  a 1 px rule between rows, and the list never scrolls sideways. Live rows add
  the state after ` · ` in its colour and `Open in Browser` for `L`
  (`http://localhost:<port>/`, or the bind address for a forward bound to one
  address). Its add grid has `direction` (`local → server`, `server → local`,
  `SOCKS proxy`), `port`, then ` to ` and the target (prefilled `127.0.0.1:<port>`, hidden for SOCKS), or `or a
  line`, a whole OpenSSH line (when not empty it wins), with one line under it
  naming the notation: `OpenSSH notation: L 8080:host:80 · R
  9000:localhost:22 · D 1080`; the line and its sentence show before `Add`,
  which is the default button. In the main window the card is as wide as the
  connection dialog.
- **Live** (tab menu `Forwards…`, connected SSH tabs only) it edits the tab's
  current set: Add and Remove act on the client at once and the status line
  follows. At most 32; a second forward on the same bind and port on the same
  side (L/D here, R on the server) is refused with
  `already forwarded: <display>`. While the tab is not connected the rows say
  `not connected` and Add and Remove are disabled. Switching tabs closes the
  card. The tab's set is what a reconnect restarts, including Duplicate Tab's
  copy. In a tab opened from a saved session, Add and Remove are saved in that
  session at once (the user): only that one forward is added to or
  taken out of its `forwards` in `sessions.json`, every other forward, field and
  session stays as on disk. While the tab's set still differs from the saved
  one (it could not be saved, or it was started from an edit in the form that
  was not saved) the card says `changes are for this tab only` and offers `Save to
  Session`, which writes the tab's whole set. A tab with no saved session says
  only the first, and closing it loses the changes. A copy that shared the
  first tab's connection starts no forwards when it reconnects while that tab is
  open: they stay the first tab's, as while both were connected. Its form keeps
  them. **When the first tab is closed,** the oldest copy that still shares a connection takes its forwards over, as they were then:
  they stop with the closed tab, which ends what runs through them, and start again in the copy. One that does not start stays in
  the card with its reason, as after a login. The copy's `Forwards…` works from then on, and the other copies name it instead of
  the closed tab. The closed tab opened again with `Reopen Closed` finds the ports taken, and says so. With no such copy, one that is connected
  by itself starts those it was duplicated with at its next reconnect. After a
  disconnect, Connect and Edit Session… show the tab's set: a manual Connect
  starts what the form shows (an edit there wins), and so does the form's
  `Reconnect`; an automatic retry restarts the tab's set. The form's Save writes
  the forwards only when they were edited in the form; on a connected tab the
  saved ones become the tab's set when the connection ends. Forwards being
  edited in an open form stay as they are when the connection ends meanwhile.
  Cancel drops them, and the form shows the tab's set again.
- **Saved** (`Edit Forwards…` in the connection dialog) it is a page of the
  dialog, titled `forwards · <form title>`, editing a working copy of the
  form's list: no state and no `Open in Browser`, no `Save to Session` and no
  unsaved note. `Add` applies the live rules with no connection (one forward
  per Add, a parse error in the editor, at most 32, the duplicate refusal).
  `Add` empties the fields it took the forward from. The line goes before the
  port and target, which then stay for the next Add, unless they name the same
  forward. `Done` first adds what is typed in them and not added yet, by the
  same rules; when that is refused the page stays open with the reason. Then it
  copies the working list into the form — the list and the exposure
  warning follow, and nothing is written until the form's `Save`; `Cancel` or
  Escape returns to the form with the list unchanged, and Escape on the page
  never closes the dialog. The keyboard starts on the port field and comes back
  on `Edit Forwards…`.

### 3.6 Connect at startup

`connect at startup` is a session field. When the app starts, each such
session opens in its own tab, in the order of Settings → Startup (its
`startupOrder`: 1, 2, 3 …), then sessions without a place in folder-and-name
order. Saving the session form keeps
a startup session's place; a newly ticked session joins the end (any startup
session without a place is numbered first, in its old order). Each tab is
selected
while its native terminal is prepared (a terminal created while its tab is in
the background never gets WPF's `Loaded`; an RDP tab makes no terminal and is only
laid out), then the tab of the session
marked active on Settings' Startup page is selected (`startupActive`, at
most one session), else the **right-most** one, and the connections start
together, so a slow host does not hold the others; only at one server they take
turns, eight at a time (below). A startup session with
`open in its own window` that no recorded window holds opens there (7.2): the
first one in the app's first window when nothing else opens in it, the others in
windows of their own; the connections still start together. The app raises .NET's thread-pool minimum to 64 worker threads at
start: an SSH connect blocks a pool thread, and with the default minimum (one
per core) ten startup sessions took 2.7 s to connect where one takes 0.4 s;
with it, 0.8 s (build VM, 8 cores). Connections start only after every
terminal is prepared and the layout is restored, so each shell opens at its
final size; starting each one as soon as its own terminal is ready was measured
and dropped (the first tab would gain about 1.1 s, the last nothing). The
active tab (the marked one, else the right-most) has the keyboard whether or
not it is asking; a tab on its left that is waiting for an answer has the `!`
on its pill until it is shown (7). Command-line targets are opened the same way,
but their first tab is selected. A background terminal created without that
preparation fails after 15 s with `terminal could not start`, and the tab keeps
its session: its name, its place in tabs.json and a `Reconnect` that tries the
terminal again. A Duplicate that gets no terminal is from then on a tab of its
own, with its own connection. A tab that needs the
user (no saved password, a passphrase, an unknown host key, `login as`, an RDP
login) asks in its terminal or its RDP dialog and waits; the others carry on, though eight
that wait like this at one server hold up the background tabs behind them (below).
An unknown SSH host key is asked in that tab's terminal; an RDP tab's jump
host asks in the tab's RDP dialog, which opens when that tab is shown. With
no startup session, the launcher drawer opens when saved
sessions exist or cannot be read (else the connection dialog over the empty state). **With
positional targets on the command line, the startup sessions are skipped**
(3.1), as with `--new` and `--drawer` (7) and a link (3.17).

**At most eight logins at a time at one server** (host and port; the user). OpenSSH drops connections at random
once ten have not logged in yet (`MaxStartups 10:30:100`), so with more tabs some ended as failed. It holds for every
SSH login the app makes: a connect, a reconnect, Reconnect All, a layout, the last tabs, startup sessions, and an RDP
tab's jump host; tabs that share a connection log in only once. The rest follow as each one ends (0.1 s later, as the server
counts it that much longer), a tab on the screen first, then in the order they were started; at a start, with Reconnect All and when the network is back (3.7) the tabs on the screen begin.
**A tab on the screen may be the ninth**, also one that already waits when it is shown, so that it does not wait behind eight
background tabs that stand at a question; a second one waits for its turn.
A login has its place from before the TCP connect until it has succeeded, failed or been cancelled, also while it waits for a
password or a host key's answer, as the server counts it then too, but for two minutes at most: after that OpenSSH has
closed it (`LoginGraceTime`). A key's passphrase and `Username:` are asked before that and take no place. On the way through jump
hosts each host's login takes its own place there and has given it back when the next one begins; a proxy is not a server
that logs in and has none. A tab that waits says `waiting · 8 other tabs are logging in to <host>` on its status line,
`Cancel` and Escape end it like a connect, and the 10 s for reaching the server begin when its turn comes.

**Reopen the last tabs:** `reopenTabs` (off by default) brings back every
recorded window and every terminal tab in its place. The app writes
`tabs.json` in the folder of this PC (4.7) whenever a tab connects, is linked to a
session, closes or moves (after the startup tabs have opened, however the app
started), and when a window or the app closes, with **version 3**:
`{ "version": 3, "tabs": [...], "layout": {...}, "keyboard": <index>,
"windows": [ { "left", "top", "width", "height", "maximized", "tabs": [...],
"layout": {...}, "keyboard": <index> }, ... ], "active": <index>, "exe": "<path>", "pc": "<name>" }`. Each
window has its placement in the units of `window.json` (5),
its tabs, layout and keyboard tab; `active` is the window activated last. The
top-level `tabs`/`layout`/`keyboard` are a copy of `windows[0]` for older
builds; a version 3 reader ignores them unless `windows` is missing or empty.
Each tab is `{ "session": "<name>" }` or, for a typed target,
`{ "target": "<user@host[:port]>", "protocol": "ssh" | "rdp" }`, with `auth`,
`keyPath`, `jump`, `proxy` and `rdp` as `sessions.json` writes them where they
are not the default (a clipboard turned off stays off); never a password. Or, for a
local program (3.15), `{ "protocol": "local" }`, which reopens started with
the current `localProgram` (there is nothing to ask); the same session may
appear more than once, and a **Duplicate**'s second shell is recorded where it
sits with `"duplicate": true` (it comes back sharing its original's
connection, or connecting anew when the server refuses another shell), a typed
target's as well, and one that still waits for its original as it was recorded; it
follows its original's reconnect rule, typed secret or not, and waits only for
its own original, never for another tab that is still asking. A typed tab is
recorded as it is connected, not as an open `Edit Session…` form says, and
Cancel there puts its fields back; a form that could not connect as it stands
(a proxy with a password in it, say) is not recorded. `@host` is a target
whose user is asked for: none was known, or a saved session could not have the
one typed (a `:` in it may be a password; for ssh, an `@`). A file tab is
still not recorded, and a group left with nothing to restore is dropped.
`layout` is the groups and their sizes (7), `keyboard` the tab that had the
keyboard. **Versions 1 and 2** read as one window with no placement of its
own; version 1 has one strip. A `null` tab entry reads as one that names
nothing and keeps its place; a `null` child in `layout` is skipped.
On start with the setting on, every window is restored in reading order:
the first record with an openable entry (window 0's, unless that one has none)
joins the first window at its placement, normal or maximised as recorded (a
connect-at-startup session that is
in the record opens in its recorded place and one that is not is added at the
end of the keyboard group). A session recorded in any window is not added
again. Each later window with at least one openable
entry opens as its own window at its recorded placement (clamped, else, its monitor gone too,
cascaded, maximised if it was) with its tabs, layout and keyboard tab; a later window left with no
tab closes, and the window recorded active is brought forward last. Each
window's build phase finishes before the next starts, and only then do all the
connections start, together (eight logins at a time at one server). A restored window shows no start notice of its
own. A Duplicate looks back across all restored windows in reading order for
the nearest earlier entry of its session, or of the same typed target; with none, but its original on its right in the same window, the two
change places, and otherwise it opens as a plain
tab on its own connection (a saved layout keeps today's rule: a saved session's lone
Duplicate there opens no tab). A typed target connects again the way it was
connected, and asks for what it needs; one that is not valid any more ends its
tab with the reason (`cannot reopen <target>: <reason>`). Only what the entry
holds comes back: forwards, after-login lines and the other advanced fields are
kept by saving the session. An entry that can no
longer open (a deleted session) leaves its place empty, and `Reopen` on a start's notice (When the app fails)
brings every window back as one strip each, without the layout.
With the setting off the file is still kept but only one window is opened,
beside the own windows of startup sessions (7.2).

**The tabs from last time, with the setting off,** are offered: the record is read once at the start, before the first tab is written into it,
and also after Escape on the crash notice (When the app fails). The empty window has a button for them, `Reopen 20 Tabs`, and
`Reopen Closed ▸` (7) a line, `20 tabs from last time`. Tabs that are open already are left out and not counted, and with none left but
local programs nothing is offered. The first recorded window's tabs come into the window that asks, which stays where it is; the
others open at their own places. When the app ends with no tab to record, that old record is
kept instead of an empty one, so that a look at the app loses nothing (a crash or a power cut then does); not at `Restart Now`, whose
next start would open them all.

**Each copy of the exe has its own record**, so that a test build beside the daily one neither opens nor overwrites its tabs:
`tabs-exe-<hash of the exe's path>.json` beside `tabs.json`. Every write puts the same text into both, the own one first; `exe` and
`pc` say who wrote it. A start reads the own record, and `tabs.json` instead when there is no own one yet or it cannot be read (so an exe with
another name, or one moved together with its `GlitchPipe` folder, begins with the tabs recorded last), or when `tabs.json` is newer and names this same exe
or none: an older version writes only that one. A test build of an older version is therefore the exception:
the tabs it recorded last are what the next start opens, instead of its own. Where this plan says `tabs.json` elsewhere, it means the record read and written like this.
At a start, an own record goes to the Recycle Bin when its exe is gone from a fixed drive of the PC that wrote it and it was not written
for 30 days; one of an exe on a stick or a share stays, since that may only be away.

**Nothing in the record is lost before it is opened.** A start with a target, `--new`, `--drawer` or a link skips the startup
sessions, not the last tabs: they come back too, to the right of the target's tab, which keeps the keyboard, or under
the form, the drawer or the link's card; a tab that the target opened already is left out, a target with a window of its own opens beside
theirs, and all tabs are there before the first one connects. Until the recorded tabs are
open (a notice is still up, the crash notice is not answered, or the saved sessions cannot be read) they stay in
`tabs.json` behind the windows that are open. When the saved sessions cannot be read at the start (4.1), no recorded
tab of a saved session can open: the drawer opens and says why (not over a target that connects), and after `Use Backup`, or once the drawer opens and can read them, the start goes on where it stopped, the drawer still open,
with the recorded tabs and, unless the start skips them, the startup sessions. `Reopen` on a crash notice then counts as
answered only once the tabs are open. A held `tabs.json` or `sessions.json` is waited for up to a second, once.

Every `ConnectionInfo` the app makes sets SSH.NET's `MaxSessions` to 100: its
default of 10 makes the 11th channel wait for ever, while the server's own
refusal should decide (7.1).

### 3.7 When the connection drops

- **A loss, not an ending:** the connection broke (killed, network gone,
  server gone) without the server closing the shell. `exit` and logout
  are endings, never retried on their own: the tab keeps its terminal, writes
  `[connection closed · press r to reconnect]` below the last output, the
  status line says `disconnected · connection closed · press r to reconnect`
  and it shows `Reconnect` and
  `Edit Session…`; `r` in that terminal reconnects, as after a loss. SSH.NET raises
  `ShellStream.Closed` only for the server's channel close, so a loss is "no
  channel close within 500 ms of the end". A shell that fails right after its start
  while the connection stays up ends nothing: the tab goes on without one (3.16), and
  from then on the end of its connection is a loss.
- **A silent server is a loss too.** When a server that has answered before leaves a
  request unanswered for three keepalive intervals (at least 15 s), the connection is
  given up: `no answer from the server for 90 s`. That is how a server that died
  behind a jump host or a proxy is noticed, whose own connection stays up. Not with
  keepalives off, not for a server that never answers them, and time the PC sleeps does
  not count. From 10 s on the status line (6) and the tab's mark (7) say that no answer comes.
- **The tab keeps its terminal and scrollback** and says how it will retry.
  With `reconnect automatically` on (Settings → Connections, the
  default) it writes
  `[connection lost: reason · reconnecting in 5 s · r retries now · Escape stops]` and
  connects again after the first delay; after each failed attempt the status
  line says `disconnected · why · attempt k · next in <delay>`. While it waits, the
  status line has `Reconnect`, `Edit Session…` and, where an attempt has its `Cancel`,
  `Stop`, which does what Escape does; in a tab too narrow for them, and for an open find
  bar, `Edit Session…` goes first, then `Reconnect` (the tab menu has both). The delays are
  `reconnectDelaysSeconds` — 5 s, 15 s, 30 s, then every 60 s by default, the
  last repeating — and success writes `[reconnected after N attempts]` below
  the old output.
- **After `reconnectGiveUpMinutes`** (10 by default; 0 never gives up) of
  failures: `[could not reconnect for 10 minutes: reason · press r to retry]`,
  and the tab waits with `Reconnect` and `Edit Session…`. The time is the
  waits and the attempts added up, an attempt counting at most a minute (and
  its `wakeWait`, when it wakes the server first), so
  time the PC sleeps does not count, nor does a wait behind an open form, when nothing is tried. The time and the delays start again only once a
  connection has lasted a minute: one that is lost right after each login goes on
  with them (`reconnecting in 15 s`) and is given up too, with
  `[connection lost: reason · given up after 10 minutes · press r to retry]`. `r` or Reconnect
  tries at once and starts the schedule and the give-up time again; Escape or `Stop`
  gives up to the same ended tab: `[reconnect stopped · press r to retry]`, the
  status line `disconnected · reconnect stopped · press r to reconnect`, and `r`
  still works. A terminal that says `press r` has the keyboard whenever its tab
  is selected, so `r` works after a tab switch, a closed drawer, a dismissed
  question or a cancelled `Edit Session…` too. A connection, first or after a loss, its
  questions and its end take the keyboard only when nobody types elsewhere: not from
  the find bar, nor from the drawer, a card, a menu, a sheet, a question or a dialog.
  Cancel or Escape (in the find bar it closes the bar) while an
  attempt is connecting ends the retrying: `[reconnect cancelled · press r to
  retry]`, the tab `connect cancelled`.
- **When the network is back, or the PC has woken,** an SSH tab that waits for its next attempt tries at once, as
  with `r`: the schedule and the give-up time start again. So does one that had given up after
  `reconnectGiveUpMinutes`; it writes `[the network is back · reconnecting]`, or
  `[the PC was asleep · reconnecting]`. The network is back when the PC has an address it did not have before (an
  adapter's that is up; not loopback, not one Windows gave itself, 169.254… or fe80…), looked at 2 s after
  Windows' last word about its addresses or the wake; after a wake any address will do, and with none yet it is done
  when one comes. All other ended tabs stay as they are (stopped, cancelled, refused, a typed secret, a declined
  question, `exit`), so does a tab that is connecting, and one with its form open goes on waiting. Nothing is done with
  `reconnect automatically` off, nor for remote desktops and local programs. The keyboard stays where somebody types.
- **Off:** a loss writes `[connection lost: reason · press r to reconnect]`,
  the status line `disconnected · reason · press r to reconnect`, the pill
  says `closed`, and nothing retries until `r` or Reconnect.
- **Reconnect** (a tab's menu, after `Duplicate Tab`; no key) works on a
  disconnected tab and on a connected one. Disconnected, it does what the status
  line's `Reconnect` does. Connected, the connection is dropped and then that runs,
  in the same tab: an RDP tab at once, since the remote desktop's programs keep
  running on the server (a desktop locked by its smart card unlocks this way); an
  SSH tab after `reconnect <tab>? what runs in it ends` (action `Reconnect`,
  Cancel the default). Other tabs on a shared connection keep theirs. Greyed while
  the tab connects, asks for its RDP login or shows its form; a local program's tab and a file tab do not
  have it.
- **Reconnect All** (the tab menu, from SecureCRT's File menu):
  every SSH and RDP tab in the window that shows `Reconnect` (ended, failed,
  or waiting between automatic attempts) does what its `Reconnect` does, at
  once (eight logins at a time at one server, 3.6): after a server was away, one click instead of one a tab. A
  local program's tab is left alone (its `Restart` starts a program, not a
  connection), and so are tabs connected, connecting or waiting with their RDP login.
  Greyed when no tab shows `Reconnect`.
- **When the values apply:** each loss reads them from the saved settings; a
  tab already retrying keeps the schedule it started with. The tests'
  `SSH_RECONNECT_INTERVAL` and `SSH_RECONNECT_GIVEUP` seconds replace every
  delay and the give-up time.
- **Only what can work later is retried:** an unreachable server, a timeout,
  a cut connection, also between the login and the shell, a server that says goodbye because it has too many
  connections or is going down. A login that failed is not repeated by itself when the server says why. When the
  line is only cut after it has refused a key, that may be why or not (of two keys the first may be refused at
  every login): the second time in a row at the same login, a jump host's too, ends the reconnect (a saved
  password sent after the key: 2.4). A refusal (auth, host key, algorithms) stops at once and
  ends the tab with the reason on the status line and `Reconnect`/`Edit
  Session…` (no dialog); a changed host key is never retried into. So does an
  attempt that never reached the server because a question was declined or a
  setting is wrong (Escape at `Username:`, a network key not opened, a jump
  host that is no longer saved, a field that is not valid): the tab keeps
  `Reconnect`, nothing is scheduled, and the status line says why.
- **A terminal or writer failure ends the tab:** if a `DataReceived` handler
  or the write loop throws, the tab ends `failed` with
  `terminal handler failed: …` or `cannot send to the server: …`, with the
  reason and the links (no dialog), in `Bad`. An exit or logout is `closed`, in
  `Dim`, whatever the server's words. A handler failure is not a network loss and
  is not retried automatically; a writer failure is retried only if the connection
  itself is gone.
- **Typed secrets are not kept:** a session that needed a typed password or
  passphrase ends in the tab with `Reconnect`; `r` or Reconnect asks again in
  that terminal (`Enter passphrase for …`, or the login lines), whatever the
  session was connected from. A typed jump-host password or passphrase counts
  the same way, and so does an attempt that lost its connection after it had asked
  something (a server ends a login nobody answers):
  `[could not reconnect: reason · press r to retry]`, and nothing is scheduled.
  A typed proxy password asks
  `Password for proxy …` there. Key, Kerberos and saved-password sessions
  retry on their own, also when the password was typed and saved in the same go
  (`save password`, or `Save` on the status line). A Duplicate follows its original's rule here: a
  saved-password original retries on its own, a typed-secret one asks again.

### 3.8 Proxy

`proxy` under `Show Advanced`, one value: `socks5://[user@]host:port`,
`socks4://[user@]host:port` or `http://[user@]host:port` (HTTP `CONNECT`,
Basic authentication); empty connects directly. The SSH connection, its host
key and its login are the target's, whatever carries them: the proxy only
moves bytes, and `known_hosts` gets the target's name.

- **A password never goes in the URL.** A proxy with a user needs one: typed
  in the `proxy password` box under it, else the saved one. Neither:
  `enter the password for proxy http host:3128`, and the box takes focus.
- **Saved** with the session (`Save`, `Save & Connect`) when typed, in
  Credential Manager as `ssh:proxy:user@host:port`, shared by every session
  through that proxy as that user; forgotten when no saved session uses it.
  When one is saved for the user and address in `proxy`, looked up as they are typed,
  the empty box says `saved · leave empty to use it`, until something is typed in it,
  and `Forget` beside it deletes the stored password at once (not on Save), for every
  session with that proxy.
  The box is cleared after use; a session that needed a typed proxy password
  does not reconnect on its own (3.7).
- **Messages name the proxy:** `proxy: connection refused by [host]:1080`
  (retried, like an unreachable server), `proxy http host:3128: HTTP: Status
  code 407, …`. Not retried: a proxy that refuses its user (401, 407, SOCKS5's login
  refused or hung up on) or does not allow the
  target (403, `Connection not allowed by ruleset`). Every other answer is retried. One
  that has not got through when the time is up gives the same `timed out connecting to
  <target>` as a server. Its user and password are sent as UTF-8.
- The status line shows `via socks5 host:1080`.

### 3.9 Jump host

`jump host` under `Show Advanced`: `none` or another saved ssh session. The jump
session is connected first, with its own host-key check and login (through
the proxy, if there is one); the target is then dialled through a local
forward on it and checked under its **own** name, so `known_hosts` gets the
target, never the tunnel's `127.0.0.1` port.

- The tunnel to the target listens on `127.0.0.1` and answers only connections
  from GlitchPipe's own process (the SSH client and the RDP control); another
  program or another user on this PC is refused before anything reaches the
  jump host (fkshh.15).
- **A chain.** The jump session's own jump host is followed: opening `far`
  (jump `mid`, whose jump is `near`) connects to `near`, through it to `mid`,
  through that to `far`. Each hop is its own saved session: its target, user
  and auth, its own host-key check under its own name and port, and its own
  questions, asked nearest first. A hop's proxy and advanced options are not
  used, but for `allow older algorithms`: it counts for the session it is set in, so an
  old jump host needs it in its own session, and neither that nor the target's changes
  what the other connections of the chain offer. The proxy setting applies to the first connection only. At most four
  jump hosts in a chain: a fifth is refused at open with `jump hosts: at
  most 4 in a chain (far → d → c → b → a → …)`. A loop is refused at open
  with `jump hosts loop: far → mid → near → far`. The status line names the
  chain, `via jump near → mid`. Every hop's connection is closed with the
  tab, the last one first; tabs that share a connection (Duplicate) keep the
  chain until the last of them closes. An RDP session through a jump host
  uses the same chain; its certificate pin stays keyed by the hop it names.
  From `~/.ssh/config`, `ProxyJump a,b` is imported as jump `b` when each
  name is a plain alias of the file and each one's own `ProxyJump` is the
  name before it; otherwise it stays a note.
- **The jump host's own login asks in the tab,** before the target's: its
  lines come first, with its own host, in the terminal for an SSH target (in
  the RDP dialog for an RDP target). A key without a passphrase, the agent,
  Kerberos or a saved password connects without asking. A typed password is
  asked as `Please enter login information for <jump host>.` / `Username:
  <jump user>` / `Password:`; a refused one says `Access denied` and asks
  again, and three end the tab as `disconnected · jump host hop: authentication
  failed: the server refused the password`. A passphrase
  is asked as `Enter passphrase for <comment>:`. Escape/Ctrl+C ends the tab as
  a cancelled login. The jump's password is never offered for saving (its
  session editor saves it). Unknown host keys ask one question per host, in
  the tab's terminal (an RDP tab's jump host asks in its RDP dialog). The jump
  host's own keyboard-interactive prompts are asked in the terminal too, for an RDP
  tab on the page of its dialog that asks the jump host's password: the server's
  instruction and its whole question stand above the box, the box's label is `answer`,
  a hidden answer shows dots, an echoed one what is typed, and Enter alone is an answer
  too. An instruction that comes with the password question stands there as well; the
  server's banner does not. There a refused key goes on to the password question too.
- **Messages name the hop:** `jump host hop: authentication failed: …` (not
  retried; the form keeps the target's method), `jump host hop could not reach db:22: …` with the jump host's own
  reason, `connect failed: Connection refused` (retried, like an
  unreachable server; not when it is `administratively prohibited`). One that needs older algorithms (3.16)
  says `jump host hop: the server needs older algorithms · allow them in its session · …`; the target's form then
  opens as usual, not at its own box, which would not help. In a chain the one
  that could not go on is named with the ones before it: `jump host near could not reach
  mid:22: …`. A target that was reached and hung up keeps its own message (3.16).
- **Cancel while it connects:** Cancel (and Escape in the tab) ends the
  attempt with `connect cancelled`, for an RDP target too.
- A session cannot be its own jump host; a jump host that is no longer saved
  says `jump host hop is not a saved session`. Renaming a jump host's session
  renames it in the sessions that use it; deleting it asks
  `delete hop? inner uses it as jump host` (or `N sessions use it`).
- The status line shows `via jump hop`, and ` · older algorithms to hop` in `Warn` while the jump host's own
  connection uses them (` · older algorithms, also to hop` when the target's does too), for a remote desktop as well. A lost jump connection loses the
  target too, and reconnect dials both again.

### 3.10 Agent forwarding

`forward agent` under `Show Advanced`, off by default. It lends the server
the local SSH agent (2.3) for the session, as `ssh -A`: programs there (an
`ssh` to the next host, `git`) ask the agent to sign. Keys never leave the
agent.

- **The agent's keys** (Settings → Connections, the `agent keys` card under
  `agent forwarding`): the agent (2.3's pipe) is named with how many keys it
  holds, and each key is a row: its type (`ed25519`, `rsa 3072`, `ecdsa 384`),
  its SHA256 fingerprint shortened, its comment, and `Remove`. `add` is the key
  list (the form's, `New Key…` last, a page of the Settings dialog) with `Add`:
  the key goes to the agent with its `.pub`'s comment (else the file name); an
  encrypted key first shows `passphrase` under it, and `Add` again sends it (a
  wrong one says `wrong passphrase`). The list holds the saved sessions' keys too,
  so for one on a network share the first `Add` says `the key is on a network
  share (…) · Add again to open it`, and a device path is refused (2.3). Enter in
  the key list or the passphrase is `Add`, not Settings' OK (it would close Settings and add nothing). Both act on
  the agent at once, not on Settings' OK, and the card says so; the Windows
  agent keeps its keys after a restart, and the card says that too. The list is
  read when the page is shown and after each change. No agent says `no SSH
  agent at <pipe> · start the OpenSSH Authentication Agent service (Windows'
  Services, as an administrator)` in `Warn`, and there is nothing to add to; an
  agent that refuses says `the agent refused …`. RSA, ECDSA and ed25519 keys
  are added; a certificate's key is added without its certificate.
- **Scoped by default:** the server sees only the public key that completed
  this session's authentication, and only while the local agent holds it.
  Password, keyboard-interactive and Kerberos sessions have no session key,
  so the forwarded agent is empty. `every key in the agent` (one box under the
  `forward agent` checkbox, greyed while it is off and keeping its value)
  lists and signs with all of them; root on the server can then sign with every key you
  hold while the session lasts, so it is a deliberate per-session choice. Nothing else is passed on in either
  mode: a server can add no key to the agent, remove none, and not lock it (an `ssh-add <key>` run on the server is refused).
- `ScopedAgentStream` parses the server's `auth-agent@openssh.com` channel:
  `REQUEST_IDENTITIES` is answered with only the allowed blob, a `SIGN_REQUEST`
  for it is forwarded and answered unchanged, and every other request — or
  another blob — gets `SSH_AGENT_FAILURE` without reaching the local agent.
  A frame over 256 KiB ends the channel; malformed or split frames never
  forward a request. A forwarded RSA key signs only with
  `rsa-sha2-256`/`rsa-sha2-512`: a request without those flags, or an answer
  of another kind, is refused, as the app's own login does (2.3).
- The `auth-agent-req@openssh.com` request goes before the shell; each
  `auth-agent@openssh.com` channel gets its own stream. A pipe that cannot be
  opened refuses that channel only. **At most 8 forwarded agent channels at
  once; a ninth ends at once**, and a released slot is reused. The first one
  refused on a connection is said on the status line for a few seconds, `agent: more than
  8 at once, one was refused`, in every tab on the connection; a tab that is not
  shown says it once it is. More than 64
  agent and X11 channels that a server holds open on one connection are refused
  before they get a thread. Answers the server does not take wait here up to
  512 KiB; then that channel ends. Each channel
  runs on a thread of its own, not on the thread pool, and a channel the server
  opens with packet size 0 is refused. A forwarded channel reads at most 32 KiB
  at a time, whatever the server's packet size, and ends when the server sends
  EOF rather than waiting for a close that may never come.
- The status line says `agent forwarded · 1 key` or `agent forwarded · no key`
  among its details, and `agent forwarded · every key` among its warnings; with
  forwarding asked for the line is in `Warn` either way. `agent forwarding
  refused` shows for `AllowAgentForwarding no`. OpenSSH says yes to the first shell of a
  connection that asks and no to every later one, though the agent works in them all: once one shell
  had its yes, the no to a Duplicate is not a refusal, and its line says `agent forwarded` too. A channel that arrives before
  the success reply is refused with `SSH_OPEN_ADMINISTRATIVELY_PROHIBITED` and
  never reaches the agent.
- **Counting:** a connected tab with forwarding on shows the signatures the
  server asked the agent for through it — agent message 13
  (`SSH2_AGENTC_SIGN_REQUEST`), refused or failed ones included — once the
  count is above zero and after the clauses above: ` · agent used 3×`. The
  count is the tab's own, starts at zero with each connection, and lasts while
  the tab is connected; a Duplicate, which shares the connection, shows the
  same count. Both modes count. The status line is rebuilt at most four times a second
  however fast the count rises, and the last value is always shown.
- **A global switch:** Settings' `allow agent forwarding`, off by default, is
  required before any session forwards. With it off the form hides `forward
  agent` and `every key in the agent` (they keep their saved values) and shows
  `agent forwarding is off in Settings`; a session whose own option is on
  says `agent forwarding off in settings` in `Warn` and never asks the server.
  The scope applies only when both the switch and the session option are on.
  Unticked, it holds for connected tabs too: their servers can open no new
  channel to the agent, one that is open ends at its next request or answer, no
  signature is made (`Allow` on a question still on screen counts as `Deny`), a
  Duplicate or a reconnect does not ask the server, and the status line says
  `agent forwarding off in settings`. Ticked again, it works again in the tabs
  whose connection had it; one that never asked its server says
  `agent forwarding after a reconnect`.
- **Ask before it signs:** Settings → Connections' `ask before each
  signature` (off by default), indented under `allow agent forwarding` and
  greyed while that is off. When on, each signature the server asks the
  forwarded agent for shows a question in the newest live tab on the connection:
  `<server> asks your agent to sign with <key>` (the key's comment when the agent
  lists it, else its fingerprint) with `Allow`, `Allow for This Connection` and
  `Deny` (Cancel). Deny, or no answer within 60 s, refuses that one signature —
  the server's program sees the agent fail; `Allow for This Connection` stops
  asking until the connection ends. The `agent used N×` count includes refused
  signatures. The question is asked off SSH.NET's receive thread, so the
  connection's other channels keep running while it waits. Each request goes to
  the agent through a connection of its own and has 60 s for its answer, in both modes. **One question at a
  time:** programs that ask together on one connection are shown one after the
  other, and the 60 s of each begin when its turn comes (they run on while
  another question or a dialog is in front). One whose program has gone meanwhile is not shown, or goes from
  the screen, none is shown for a connection that has ended, and `Allow for This
  Connection` answers those that wait too. The question is resolved
  against the newest live tab at each signature; with no live tab left, the
  sign is denied. A sign request the channel would refuse anyway — another key
  in the scoped mode, an RSA sign without the SHA-2 flags, a malformed one — is
  refused without asking; in the "every key" mode with the question on, an RSA
  key signs only with `rsa-sha2-256`/`rsa-sha2-512`, as in the scoped mode. With the question off as a channel opens,
  that channel signs with SHA-1 too: the `ssh` of an old server knows nothing else.
  For a server whose key is held (2.1) the question comes with the setting off too, and ends in ` · its host key is
  new`; `Allow for This Connection` ends the hold, and with no live tab left the sign is denied. Which RSA
  signatures the channel takes goes by the setting alone, or an old server's `ssh` would be refused without a question.
- `forwardAgent` and `forwardAllAgentKeys` in `sessions.json`; per session.
  The second is written only when true, so an old file loads scoped and
  round-trips unchanged. Imports map a source's forwarding to the session
  option and never set the global switch.

### 3.11 X11 forwarding

`X11 display` under `Show Advanced`: empty is off; `localhost:0` is the X
server on this PC (VcXsrv, X410), reached at TCP port 6000 + the number, as
`ssh -Y`: the server's programs can see and use every window of that X server.

- **A one-time cookie.** The `x11-req` request (before the shell) carries a
  fresh random `MIT-MAGIC-COOKIE-1`; sshd hands it to the server's programs
  through `xauth`. Each `x11` channel the server then opens must start with
  that cookie: only then is the local X server dialled, with the cookie
  stripped, so it sees an ordinary local client. Anything else closes the
  channel without reaching the X server. Every shell on one connection (a
  shared Duplicate) sends the same cookie. A channel that arrives before the
  success reply is refused administratively and never reaches the X server; the
  cookie alone is not the gate.
- **Off the connection's own thread.** The X server is dialled and written to
  off the connection's own thread: an X server that is not running, or slow,
  never holds up the terminal or the file tab. What it does not take waits here,
  some 3 MiB at most, and then the server's program waits, as with ssh(1).
- At most **16** open X11 channels per session. The 17th factory call gets a
  stream that ends at once, closing that channel without touching the
  display; a slot is released when the channel stream is disposed. This is the
  same `ForwardedChannelBudget` class as agent forwarding, with the same
  bounded reads and own-thread rule. The first refusal is said as there: `X11: more
  than 16 at once, one was refused`.
- The local X server must accept local clients without its own cookie
  (VcXsrv with access control off, X410 as installed).
- The status line says `X11 to localhost:0`, in `Warn`, or `X11 forwarding
  refused` (`X11Forwarding no`).
- `x11` in `sessions.json`; per session.

### 3.12 Kerberos delegation

`delegate kerberos ticket` under `Show Advanced`, off by default, for
`kerberos` auth: SSPI is asked to delegate (`ISC_REQ_DELEGATE`), so a
forwardable copy of the ticket goes to the server with the login, as `ssh -K`
(`GSSAPIDelegateCredentials`). The server can then reach other Kerberos
services as the user while the ticket lasts (`klist` there shows it); so can
anyone with root on it.

- The status line says `kerberos ticket delegated`, in `Warn`, while it is
  asked for.
- `delegateKerberos` in `sessions.json`; per session.

### 3.13 RDP sessions

#### 3.13.1 How it opens

A saved session can be `protocol: rdp`: it opens in a tab like an SSH session,
but in Windows' own Remote Desktop ActiveX control (`mstscax.dll`, the engine
of `mstsc`) hosted inside the tab. The remote desktop is fitted to the tab
instead of stretched: a resize sets the remote resolution. A saved RDP
session opened outside the form with no stored password asks in a centred
dialog over the window: the target, `User` (pre-filled when known), `Password`,
`save password` when the session is saved with a user, and Connect/Cancel. The
password is saved for that user only: while another one is typed (capitals and
spaces around it do not count; `DOMAIN\user`, `user@domain` and `user` are three users) the
tick is greyed and the message line says `saved only for <user>`; back at that
user the tick is as it was. It
opens when its tab is shown; a background RDP tab waits with the `Warn` `!` on
its pill. Cancel, Escape and × all end the tab as `login cancelled` with
Reconnect, which has the keyboard (Edit Session… opens the form); the password is written under the
`ssh:rdp:` credential target only after the RDP login succeeds. A Connect pressed
in the form keeps the form's password question. The real signal is the
control's `OnLoginComplete`: a ticked dialog password is saved then. The 3 s
assumed logon keeps the pending copy and decides nothing; from then on, until the
confirmation, the connected line ends with ` · password not saved yet: the server
has not confirmed the logon` (`Warn`), through every resize and reconnect. A
connection that ends without the confirmation saves nothing, nor does one whose
session was changed or deleted in another tab or window meanwhile (`password not
saved: the saved session was changed meanwhile`). xrdp never confirms, so it never
saves and keeps the warning while connected.

A jump host whose key is unknown asks in the same dialog, as the `rdp host
key` page: the SSH terminal's own words, `Accept and Save`/`Cancel` with
Cancel the default. It also waits until the tab is shown and opens when
another modal closes; closing the tab, or the end of its connect, declines it and
releases the connect thread. A declined key ends the tab as `host key for … was not trusted`.

A jump host whose password is not saved asks in the same dialog too, before
the RDP logon: title `rdp login`, the target line `jump host <name> ·
<user>@<host>[:port]`, the user fixed, the password focused, no `save
password`; Connect returns it to the tunnel, Cancel/Escape/× ends the tab as
`login cancelled`, and a refused one reopens with `the server refused the
password`. It waits like the host-key page. A jump host whose key is encrypted
asks its passphrase in the same dialog, `the key <name> is encrypted` and after
a wrong one `wrong passphrase for the key <name>`, before the RDP logon. The
jump host is connected and its tunnel opened first, and the tunnel is kept
while the target's login dialog waits (a refused target password asks again
without reconnecting the jump); cancelling the target's login closes it.

#### 3.13.2 The control, and its risks

- **Interop:** declared by hand, with no `COMReference`, `tlbimp` or `aximp`.
  Every interface ID, DISPID, vtable slot and enum value is read from the
  installed `mstscax.dll`'s type library (`LoadTypeLibEx`) and recorded, with
  its date, in the header comments of `RdpControl.cs` and `RdpEvents.cs`. A
  value that differs on another Windows is measured and recorded, not
  guessed (how to read it: TOOLING.md). The event sink is tested through
  real `IDispatch::Invoke` (`DispatchCall`), because calling the C# method
  directly would skip the marshalling where such bugs live (a `ref bool` that
  meant "stop").
- **Only the system control:** the ProgID is resolved through the merged
  `HKCR` view COM uses, and the CLSID's `InprocServer32` path, expanded and
  normalised, must equal `%SystemRoot%\System32\mstscax.dll`
  (case-insensitive). Anything else — a per-user `HKCU` hijack, a network path
  — fails the tab before the password is set:
  `the RDP control is not the system's (…) · not connecting`. The path says what
  COM should load. What it made is looked at as well, since a class can be sent
  on to another one (`TreatAs`): the code of the made control must be in that
  same file, or it is handed nothing, no server, user or password, and the tab
  ends `rdp could not start: ` and the same line. System32 is
  writable by administrators only; no runtime signature check is needed.
- **Risks on screen:** with clipboard sharing on, the status line says
  `clipboard shared`, and beside it `drives shared` when the session shares this
  PC's drives (the line only: no notice, no question). The first connection with
  the clipboard shared per window state shows in the header `clipboard shared
  with <host> · the remote desktop can read what you copy`, action `OK`,
  remembered as `rdpClipboardNoticed` in `window.json`.
  An RDP connection through an SSH tunnel whose certificate the app could not
  read (the server has no TLS, or the read failed) says `certificate not
  verified` in `Warn`: the control checks the certificate against
  `127.0.0.1`, not the remote name. A certificate the app read through the
  tunnel and trusts (below) is verified by the app instead, and the line says
  no such thing.

#### 3.13.3 Saved fields and the password

- **Saved fields:** name, folder, host, port (default 3389), user (`empty`
  always asks; `DOMAIN\user` and `user@domain` are typed as is), startup,
  `jump`, and `rdp`:
  `{clipboard, drives, printers, smartCards, audio: here|remote|off, keys:
  here|remote|fullScreen, leaveKeys, gateway, gatewayUser}`. The defaults follow `mstsc` (clipboard and
  printers on, drives and smart cards off, audio here, keys **remote**).
  `leaveKeys` (off; the form's `leave with Ctrl+Alt+arrows`) gives a key that leaves
  the remote desktop (Keyboard, below); it is in the file only when it is on.
  `keys` decides where Windows' key combinations (Alt+Tab, the Windows key)
  go while the remote desktop has the keyboard; `fullScreen` is kept because
  `mstsc` and SecureCRT use it and imported sessions keep it. With
  `fullScreen` the control connects with `KeyboardHookMode` 0 (`here`) and the
  app holds its own low-level keyboard hook while its tab is full screen,
  connected and has the keyboard: the Windows key alone or with any other key,
  Alt+Tab and Alt+Shift+Tab, Alt+Esc, Ctrl+Esc and Alt+Space are swallowed
  here and sent to the remote desktop with the control's `SendKeys`; otherwise
  they go here. Ctrl+Alt+Del and Win+L are never sent this way. Win+L locks
  this PC: the keys already sent to the remote desktop are released there
  (after a Ctrl press, so a released Windows key opens no Start menu), and
  the L and those keys are swallowed here until they are released. A key
  whose release the hook never saw does not stay held: those of Win+L are
  forgotten when nothing came from them for 2 s; the hook is off while
  another of Windows' desktops has the keyboard (the lock screen, Ctrl+Alt+Del,
  a UAC prompt) and starts afresh after it, with no key held; and when the app
  was busy for 300 ms or more, after which Windows no longer waits for a hook, the
  keys sent to the remote desktop are released there and it starts afresh too. The app's
  own keys (the `fullScreen` key and the full-screen strip's buttons) still
  act here, so full screen can always be left.
  Auth is a password only; key path, terminal, font and the SSH-only advanced
  options are refused for an RDP session, not silently cleared.
- **Password:** Windows Credential Manager, target `ssh:rdp:user@host:port` with
  the user exactly as typed, trimmed and with its domain:
  `ssh:rdp:CORP\bmr@dc.lan:3389`, so it never collides with the SSH password of
  the same target. Behind a jump host the target ends in ` via jump:port`, as the
  certificate's line does: the same private address behind two jump hosts is two
  computers. It goes along when the jump host's own address is changed, and when a jump host
  that was deleted comes back, by an import or `Use Backup` too: by its name, whatever address it has now, so the import's
  result says `your saved password is now used for <target>`. One saved
  under the shorter name before 2026-12-24 gets the longer one at the first start
  that can read the sessions (`JumpHostsNamed` in `window.json`), when every saved
  session with that user, host and port goes the same way; when they go several
  ways nobody can tell whose it is, and it is removed, unless one of them has no
  jump host and keeps it. Behind an RD Gateway it ends in ` via gateway gw:port` for the same reason. It is saved from the form's `save password` and carried by the
  export file's `secrets`. It is handed to the control in memory and cleared
  from the form after the connect. Only a linked saved session's password is
  used: an unsaved form asks for the password even when a credential exists
  under the typed target, and opening or saving a session links it, as for
  SSH (2.4).

#### 3.13.4 Size, and how a connection goes

- **Fit to the tab:** on a size change, debounced 300 ms, the surface's device
  pixels (rounded down to even, then to a multiple of 4 because xorgxrdp aligns
  its framebuffer to 4; clamped 200–8192) are set with
  `UpdateSessionDisplaySettings`, and the monitor's DPI in percent with the two
  scale factors. A server that cannot resize in place is reconnected at the new
  size (`Reconnect`), never stretched; while the control's first attempt is in
  flight the status line says `resizing to {W}×{H} by reconnecting`, then
  `resized by reconnecting` once it lands, and if the first attempt is still in
  flight after 30 s the tab ends with `could not reconnect at {W}×{H}`. A
  server whose control reports it cannot auto-reconnect is not forced: the live
  session keeps its size and the status line says ` · resize blocked by the
  server`, never a size the remote desktop does not have. Moving to a monitor
  with another scale counts as a resize.
  Resizes made before the desktop is connected (or reconnected) are not lost:
  the fit is checked again on connect, logon and auto-reconnect. Until the
  logon completes (`LoginComplete`, or 3 s after `connected` on a server that
  never reports it, such as xrdp) a resize that cannot be done in place waits
  for the logon; it is neither reported blocked nor reconnected. Windows
  connects about a second before its logon, and an in-place resize fails in
  between. An in-place resize accepted before the logon but not applied — the
  control still reports the old desktop size — is tried again when the logon
  completes; an unchanged fit is not treated as done while the control's
  desktop is still the old size.
- **Connection and events:** a tab is `connecting`, `connected`,
  `reconnecting` (with the control's attempt number: `reconnecting · attempt
  {n}`) or `resizing to {W}×{H} by reconnecting`, and then ends. The control's
  auto-reconnect question is answered `autoReconnectContinueAutomatic`, so its
  own retries continue, at most `MaxReconnectAttempts` = 3 times (a long drop
  gives up in about 70 s instead of the control's 2½ minutes; a short one
  came back on the first attempt in every Windows run). While it retries, the
  control's surface is hidden, and with it Windows' own "Reconnecting" box: the
  tab shows a card with the look of the ended one's (below) with one line,
  `reconnecting · attempt {n} of 3`, and a `Cancel` that
  ends the tab `closed` with `you stopped reconnecting`; `auto-reconnected` (or
  a second `connected` / `login-complete`) returns the tab to `connected · rdp
  · …`. A resize by reconnecting is worded as a resize while the control's
  first attempt runs, with no `Cancel`; only from the second attempt
  (`reconnecting · attempt {n} of 3`, the first attempt failed) does it show
  the button. A drop the control gives up on fires `disconnected` while
  reconnecting: the tab ends with a `failed` badge and the control's one-line
  description, and any tunnel port closes. A lost jump host ends a tunneled tab
  at once, `failed`, as `jump host {name}: {reason}` — the jump client's last
  error, or `connection lost` — even when the control noticed the dead tunnel
  first, and closes the tunnel port; a normal end keeps its own wording. A
  disconnect reason 1, 2 or 3 (the control's documented non-errors: a log-off
  or a controlled disconnect) ends the tab `closed`, in grey, worded from the
  extended reason (`you signed out of the remote session`, `the remote session
  was disconnected from inside it`, `another connection took over the remote
  session`, …), because Windows describes a log-off as "An internal error has
  occurred."; every other reason is `failed`. So is an end in which the server
  turned the user down, whatever its reason number is: the extended reasons 6 to 10
  (out of memory, connection denied, account not allowed, no password from an
  app accepted) and 256 to 267 (its licences), in Windows' words where it has any.
  Extended reason 4 is the server's time limit for a session, and `closed` like the
  idle one (3). A fatal error of the control (`OnFatalError`) ends the tab `failed` as
  `the remote desktop control failed (code {n})`: its codes are a list of their own,
  for which Windows has no words. An exception to all this is a resize
  reconnect in flight: that `disconnected` is the reconnect itself, the tab
  does not end, and the 30 s guard for the first attempt decides. When a
  disconnect ends the tab, it puts its own description on the status line and
  shows the ended tab with `Reconnect` and `Edit Session…`. An RDP tab also
  shows them in a card in the middle of its area. The card's `Reconnect` takes
  the keyboard only when its tab has it: a tab that ends in another group
  leaves the keyboard where it is, and gets it when its group does; so does one in
  another window (7.2). A direct
  RDP tab whose control has no connection to the port 2 s after the start
  checks the port then: a refusal, an unreachable network or an unknown host
  ends the tab at once as `failed`, with the card and status line the control's
  own end would show (Windows' text for a connection it could not make, reason
  516), because the control went on trying a refused port by itself for about
  17 s; a server that answers is never checked, and a check that times out
  leaves the end to the control. A direct RDP tab that fails to connect checks
  the port (5 s, as for SSH; with a gateway the gateway's, never the computer's): the card's first line is that check's result
  (`connection refused by …`, `timed out connecting to …`, `network unreachable
  for …`). Below it is Windows' text, cut after its numbered list, each item on
  a line of its own, with each number in white and its `)` in light blue. The app's own
  reasons (a jump host's, a certificate's) stand as they are.
  With the control's default, a wrong password opened Windows' own credential
  prompt, and the app did not answer while it was up; the app therefore sets
  `AllowPromptingForCredentials` false, so a wrong password or an unknown user
  ends the tab `failed` and the dialog asks again. That is reason 2055, for
  which Windows has no description: the app says `login failed`. It has none
  either for four other refused logons in Microsoft's list, and calls a fifth
  an internal error (mstscax 10.0.26100, 2026-12-26). The app says what to do:
  5639 (a policy of this PC forbids sending the password), 5895 (it allows
  that only to a server that proved its identity), 6151 (no domain controller
  reached), 7175 (wrong smart card PIN), and 8455 or extended reason 10 (the
  server takes no password from an app: Microsoft says a saved one, and the
  control calls every password it is handed that, a typed one too). The
  measurements are in [documentation/MEASUREMENTS.md](documentation/MEASUREMENTS.md#rdp-reconnect-resize-and-logon-reasons-against-windows-11-enterprise-a-vm-2026-11-26).

#### 3.13.5 Keyboard and diagnostics

- **Keyboard:** the control reads keys in its own input window
  (`IHWindowClass`), which runs on the control's own thread, not the app's.
  While it has the keyboard, Ctrl+Tab and the app's other shortcuts go to the
  remote desktop, and the app cannot see them. Clicking another tab's pill or the
  header, or moving the window, takes the keyboard back. Without a mouse the app gets it back
  only in a session with `leaveKeys`: Ctrl+Alt and an arrow then give it to the
  neighbouring group on that side, as from a terminal; without one, left and right
  go to the previous and next tab of the group (to its pill, while it has nothing yet that
  takes the keyboard), and where there is none (one tab,
  or up and down) the keyboard goes to the tab's own pill, where the app's
  keys work and Enter or Space goes back into the remote desktop (the status line says
  for a few seconds, while the pill has the keyboard, `the keyboard left the remote desktop · Enter goes back`). Full screen ends
  with it (a server that is resized only by reconnecting then takes the keyboard back
  once, as after any reconnect). The remote desktop then gets none of the four, with Shift held neither
  (nor with AltGr, which Windows takes for Ctrl+Alt): that is why it is off. The keys are the control's
  own, whatever `focusGroup` is set to: it raises `OnFocusReleased` (-1 left, 1 right,
  2 up, -2 down) when `AllowAxToContainerEvents` is set before the connect. Since Windows 11
  22H2 that is off by default, which is why the event never came on 2026-11-26
  (measured 2026-12-26 against xrdp with each `keys` and Windows 11 with `here` and
  `remote`; off, all four arrows reach the remote desktop). Switching to a
  connected RDP tab (a pill, Ctrl+Tab, Alt+1…9) gives the remote desktop the
  keyboard, so typing goes there without a click: once the tab is shown, the
  view focuses its host and then that input window (`SetFocus` works across
  the two threads, whose input Windows links for a child window). A desktop that
  connects, or is back after a reconnect, gets the keyboard the same way, but only in the active tab of the window in front, and not while a dialog, a question,
  the drawer, a card, a menu or a sheet has it: the control would take it from
  wherever the user is typing (`GrabFocusOnConnect`, off). It gets it when that
  closes, or when its window is in front again. For each reconnect the control makes a box of its own, which the app does not show, and
  gives it the keyboard. The app refuses that (`RdpView`, a hook on the window's thread), so that what has the keyboard keeps it without a
  break: a terminal, a field, a dialog, another remote desktop, another window or another program. When the desktop that reconnects
  had it itself, its tab holds the keyboard until the desktop is back: what was meant for the desktop goes nowhere, Enter and Escape too, which
  end the connection in that box. The app's own keys work meanwhile, and Tab goes to the card's `Cancel`, if there is one,
  once nothing else has been typed for a second. Whoever goes from a
  terminal to a tab whose desktop is connecting or reconnecting has the keyboard on that tab's pill until the desktop is there.
- **Checked by `WindowsRdpTests`** (`TestCategory=WindowsRdp`, opt-in with
  `SSH_WINRDP_HOST`, ACCEPTANCE.md): what a tab does at a logon, a resize, a drop
  and an end of a real Windows. What is dated 2026-12-26 was measured by hand.
- **Diagnostics:** setting `SSH_RDP_TRACE` to a file path appends timestamped
  lines for the control's events (`connected`, `login-complete`,
  `disconnected reason=n`, `extended-reason n`, `fatal-error code=n`,
  `auto-reconnecting reason=n attempt=k`, `auto-reconnected`,
  `can-auto-reconnect true|false`, `request-go-full-screen`,
  `request-leave-full-screen`, `enter-full-screen`, `leave-full-screen`,
  `focus-released direction=n`), the
  size a connect starts at (`connect {W}x{H} clipboard=on|off`), the control's
  network reports (`rdp-network …`), every fit with the control's reported
  desktop and the visual layout chain (`fit {W}x{H} … control={W}x{H} …`), size
  changes (`size-changed {W}x{H} …`), the logon wait (`logon assumed`) and the
  resize attempts (`resize in-place {W}x{H}`, `resize control-stale {W}x{H}`,
  `resize waits-for-logon {W}x{H}`, `resize reconnect-started {W}x{H}`, `resize
  reconnect-blocked {W}x{H}`), and for `keys = fullScreen` the app's key hook
  (`keys hook on`, `keys hook off <why>`, `keys sent <names>`). It is off
  unless set and never writes a password, user or target. The append is
  synchronous on the thread that raises the event: the one intentional
  exception to the no-blocking-I/O rule, for an opt-in diagnostic path only.
  `SSH_RDP_RESIZE=reconnect` is a test hook: it makes every resize take the
  reconnect path, as a server with no display-control channel would; it is not
  for normal use.

#### 3.13.6 Full screen

**Full screen:** entered from the tab menu's `Full Screen` on a connected RDP
tab or the `fullScreen` key (no default), which closes an open drawer first, as opening the menu does; the window covers the whole monitor
it is mostly on, taskbar included, without the header, the pills, the status
line or the resize grip; the remote size follows through the fit; not topmost.
The strip shows the tab's title, its status text, a pin (`Pin`, then `Unpin`)
and `Exit Full Screen`; it shows 3 s on entering, again after the pointer rests
300 ms on the middle third of the top edge, hides 1 s after it leaves, stays
while pinned (`rdpStripPinned` in `window.json`) and hides while the window is
not the active one. Full screen ends by itself when
the tab ends, another tab is selected, a question or a dialog needs the user,
or the window is minimised; it stays while the control reconnects. After
leaving, the window is where it was, maximised if it was, and inside the monitors there are by then. A minimised
one stays minimised, and is there when it comes back. With a notice up that has only an `OK`, and nothing waiting behind it, `Full Screen`
answers it and goes on; with any other question it only says `answer the question first` on the status line. When its monitor
goes away or changes its size, the window covers the one it is on now and the strip follows. Never remembered.
Ctrl+Alt+Break enters and leaves full screen while the remote desktop has the
keyboard, however full screen was entered (each press toggles the app's full
screen; the control's own idea of it is not used): the control is set to
`ContainerHandledFullScreen` (173) with no connection bar, so the key raises
`OnRequestGoFullScreen` (DISPID 8) and the app covers the monitor, and a second
press raises `OnRequestLeaveFullScreen` (9). The control itself is **not**
told: its `FullScreen` (104) stays off. Set, it shows its own connection bar
whatever `DisplayConnectionBar` says, and that bar's "connection information"
ends the process in this host (exception `c06d007f`, a delay-load failure
inside the control, with no crash report). Ctrl+Alt+Break brings that bar too
(measured on Windows 11), so the app also hides any `BBarWindowClass` window of
its own process the moment it is shown (`RdpConnectionBar`, a `SetWinEventHook`
for `EVENT_OBJECT_SHOW`). The strip is the only bar. The app has no state the
control calls full screen; for `keys = fullScreen` the app routes Windows'
combinations to the remote desktop itself while its tab is full screen (above).

#### 3.13.7 Which computer it is, and the ways to it

- **Identity:** `AuthenticationLevel` is 2, and 0 only for an RDP connection
  through a jump host whose certificate the app read itself through the tunnel
  and whose stored pin matches: the app does the check before the control
  connects (below). Everywhere else the control's certificate warning is still
  shown to the user and answered by the user, and the app never ticks "don't
  ask again".
- **Through an SSH session:** `jump` must name an `ssh` session (an SSH session
  cannot jump through an RDP one, and an RDP session tunnels only through an
  SSH one; validation says `jump host must be an ssh session`, and a save that turns
  a jump host into an RDP session names the session that needs it: `saved sessions
  could not be written · inner: jump host must be an ssh session`). The tab opens
  the jump session with the same rules as 3.9, forwards a local port to the
  RDP host, and the control dials `127.0.0.1:<port>`. The tunnel lives exactly
  as long as the tab's RDP connection: if the tunnel drops, the tab ends
  `failed` and the local port closes. The control has no separate
  certificate/NLA target name — `IMsRdpExtendedSettings` is only a generic
  property bag — so before the control connects, the tab reads the target's
  certificate through the tunnel: `RdpProbe` sends the X.224 connection
  request and reads the negotiation response, and on TLS, CredSSP or hybrid
  follows it with a TLS handshake (ten seconds at most, every certificate
  accepted and kept, `TargetHost` the session's host; no certificate is
  downloaded for it, whatever address the server's names). The probe's connection
  is closed before the control connects. The certificate is pinned in
  `rdp_known_hosts` beside `sessions.json` (`SSH_RDP_KNOWN_HOSTS` overrides it,
  as the SSH file's variable does), one line per target and jump host:
  `[host]:port via [jump]:port SHA256:… key-SHA256:…`, names as the sessions
  have them, with `,CredSSP` at the end of the key when the server chose CredSSP
  (below; an older version of the app reads past it); every other line, comments
  included, stays byte for byte, a replaced pin keeps its place, and a new one is
  appended. No stored pin asks
  in the tab's card `<tab>: first connection to host:port through jump ·
  certificate SHA256:… · trust it?` (`Trust`); a different one asks
  `<tab>: the certificate of host:port through jump changed · stored …, now …
  · replace the stored certificate?` (`Replace`), and the card's Cancel ends the tab
  `disconnected · certificate not trusted` or `disconnected · certificate
  changed · not connecting`. A different certificate with the pinned key is the
  same server, whose certificate was renewed: it takes the old one's place in the
  file without a question, and the tab connects. The tab's own Cancel takes the
  question away and ends the attempt with `connect cancelled`; a tunnel that goes
  meanwhile takes it away too. A pin file that exists but cannot be read, also after the
  wait for another program (4.6), asks nothing: the tab ends `failed` with `rdp_known_hosts could not be read: …`,
  as an unreadable `known_hosts` refuses an SSH connect. Trust and Replace
  save the pin, and only then does the control connect with
  `AuthenticationLevel` 0, so Windows shows no warning. A certificate the app
  could not read leaves level 2 and `certificate not verified`, unless the
  target is pinned: then the tab ends `failed` with `the certificate of
  host:port could not be read · it is pinned · not connecting`, or, when nothing
  came back at all, `host:port did not answer through jump`. A pinned server that
  has no TLS any more ends it with `host:port offers no TLS any more · the
  password could be read on the way · not connecting · Forget Certificate in Edit
  Session… lets it connect all the same` (3.1). An answer to a question holds for the pin
  it was about: when another tab changed it meanwhile, what then applies is asked. After the probe
  and any question the tunnel must still be the tab's and connected, or the tab
  ends without the control dialling the old port. The probe checks the
  certificate on its own connection, not on the control's: an active attacker
  between the jump host and the target who relays the probe and answers the
  control with another certificate is not caught by it. Against that the control
  is held to what the server chose for the probe: when that was CredSSP, which
  binds the login to the server's own key, the control takes nothing less
  (`allowed security protocols` = `CredSSP`), at the connect and at every
  reconnect of its own, and the password never goes out readable. A Windows
  before 11 24H2 does not know that setting and offers CredSSP first, no more.
  The server names its choice before any encryption, so the pin remembers
  CredSSP: a new pin, a Replace and a renewed certificate keep what the server
  chose for the probe, and a pin without the mark gets it, without a question, the
  first time its server chooses CredSSP. When a pin has the mark and the server
  chooses less, with the pinned certificate or a renewed one with its key, the
  card asks `<tab>: host:port through jump offers no protected login (CredSSP) any
  more · the password could be read on the way · connect without it?` (`Connect`):
  yes takes the mark away and connects, and the card's Cancel ends the tab
  `disconnected · the login is not protected any more · not connecting`. When its
  certificate has changed too there is one question, the changed certificate's,
  with `it offers no protected login (CredSSP) any more, the password could be
  read on the way` before `replace the stored certificate?`. What this does not
  cover: a first contact is asked about by its fingerprint alone, and what the
  server seems to offer then is what is remembered; a pin from before the mark
  holds the server to nothing until it has chosen CredSSP once; a server
  without CredSSP (xrdp) is never asked about it and gets the password inside TLS
  whoever answers the control; and with CredSSP whoever answers the control still gets
  the user name and an NTLM answer, from which a weak password can be guessed. A control
  that is held and is offered less ends the tab with `the server offered no protected
  login (CredSSP) this time · not connecting`. The control's own reconnects (an auto-reconnect, a
  resize by reconnecting) go through the same tunnel with no new probe: the
  probe before the connect is the check.
- **Through an RD Gateway:** `gateway` in the form, `host` or `host:port` (443 when it has none), with
  `gateway user` and `gateway password` under it once it is typed. A jump host and a gateway exclude each
  other (`a remote desktop goes through a jump host or a gateway, not both`): with a jump host chosen the row says
  `not with a jump host`, and what was typed there is not used.
  - **Always through it,** never "only when the computer is not reached without it": nothing here dials, pings or
    wakes the computer itself while a gateway is set. What a failed connect checks is the gateway's port.
  - **Its login:** `gateway user` is `user`, `DOMAIN\user` or `user@domain`. Empty: the gateway gets the
    computer's own login. With one it needs that user's password: typed in the form, else the saved one, else
    asked. In the form the box takes the keyboard (`enter the password for gateway gw.example.com`); in a tab the
    `rdp login` dialog asks for it first, `gateway gw.example.com · for pc-07.example.com`, then for the computer's.
  - **Its password** is saved as a proxy's is (3.8): by the form's `Save` when typed, as
    `ssh:gateway:user@gw:port`, shared by every session with that gateway and user, forgotten when no saved session
    uses it, with the same `saved · leave empty to use it` and `Forget`. One typed in the dialog with
    `save password` is saved once the gateway let the connection through with it; when it is not, the connected line ends
    with ` · gateway password not saved: …`, for one that the gateway refused `the gateway refused it`.
  - **Certificates:** Windows checks the gateway's, before any login goes to it. The control has no
    setting to accept one that this PC does not trust: the tab ends `failed` in Windows' words. The computer's own
    certificate is checked as without a gateway, under its real name, with `AuthenticationLevel` 2.
  - **A gateway that refuses the login:** the control then opens Windows' own login window, whatever
    `AllowPromptingForCredentials` says: that is about the computer only, and no other setting of the control
    or answer to its events stops it (measured). What is typed there is Windows', and not saved by the app. Its Cancel ends the
    tab `failed` with `the gateway refused the login`. The tab's next connect asks for the gateway's password
    anew instead of sending the saved one again, also when a login typed in that window let the connection through. With
    `gateway user` empty the refused login is the computer's: after the Cancel the next connect asks for that one, with
    `the gateway refused the login` in the dialog.
  - The status line says `connecting to pc-07.example.com via gateway gw.example.com` and, connected,
    ` · via gateway gw.example.com`.
- **A server that sends its users on** to another computer (a farm with a
  connection broker) gives the control that computer's address, and the control
  dials it from this PC: a jump host's tunnel leads to one computer only.

### 3.14 Wake a sleeping host

A saved session may carry a wake MAC — typed as `aa:bb:cc:dd:ee:ff` (`:` or
`-` separators, or twelve hex digits; saved lower-case with colons), or filled
by **Look Up** from Windows' ARP table while the host is awake — and a wake
wait (5–600 s, 60 when empty). Connecting a direct session (no jump host, gateway or
proxy) whose port does not answer wakes the host: the tab shows
`waking <host>…`, sends the magic packet, then counts down
`waking <host> · <n> s left`, once a second, while it waits for the port
(SSH and RDP tabs alike). With a wake program set in Settings (typed, or
picked with **Browse…**) it runs that program (it gets `-mac`, `-check-host`,
`-check-port` and `-skip-check`); without one a packet goes out on every
connected IPv4 network, from that network's own address to its broadcast
address, port 9; loopback and single-address networks are skipped; with no such
network it goes to `255.255.255.255:9`. The wake counts as sent when one packet
left. When the port answers the tab connects as usual; when it does not, the
tab ends `no answer from <host:port> after waking (<n> s)` (the RDP card shows
it). A wake program that is missing, fails or runs longer than 15 s ends the
same way with `wake program not found: <path>`, `wake program did not start:
<reason>`, `wake program failed (exit <n>)` or `wake program did not finish`; a
packet that cannot be sent with `wake packet not sent: <reason>`. Cancel stops
the wake as it stops a connect. Look Up leaves the field and says `not in the ARP table; connect once
while it is awake` when the host has no IPv4 ARP entry. The wake program is
given only a host that is a name or an address: letters, their marks and
digits of any script (with the joiners and the middle dot some need), `.`, `-`,
`_`, `:` and `%`, not starting with `-`, and for a `.cmd` or
`.bat` at most one `%`. With any other it is not started, and the tab ends
`wake program not started: the host has characters no host name has`.

### 3.15 Local programs

The drawer's launch card (4.2) opens a new tab that runs a program on this PC
in the app's own terminal, under a Windows pseudo console. It is not a saved
session and not a protocol: `sessions.json` has no `local`. Its settings are
the program, `settings.json`'s `localProgram` (5), and a font of its own
(`localFont`, `localFontSize`). The program is a command line as typed — the
program and its arguments (`pwsh.exe -NoLogo`, `wsl.exe -d Ubuntu`,
`"C:\Program Files\Git\bin\bash.exe" -l`); empty means `pwsh.exe` when
PowerShell 7 is on the path, else `powershell.exe`, else `cmd.exe`. `%VAR%` in
it is expanded, as Windows Terminal does; a program whose path gets a blank that
way (`%ProgramFiles%\Git\bin\bash.exe -l`) is put in quotes. The entry's **Edit…** and a local
tab's **Edit Session…** open the `local program` box (`program`, then `font`
with its `size`, as the connection form's font row; Save, Cancel). A running tab
keeps its program; a new one applies at the next start or restart. The font and
size apply to this window's open local tabs on Save. The program always starts
in the user's profile folder. Every start gets Windows' environment as it is then
(the machine's and the user's variables), so a program installed since the app
started is found, and on top what was set only for the app's own start; `PATH` is
Windows' of that moment plus the folders only the app's own has. When Windows does
not give it, the program gets the app's own. The choice between the shells for an
empty program goes by the app's own `PATH`. It has no environment variables, after-start
lines or saved commands of its own; Log to File in the tab menu works.

The control's own bundled `conpty.dll` (built from microsoft/terminal with the
control, unpacked beside it) is loaded by full path from the app's folder and
used first; Windows' own (kernel32) is the fallback when the bundled copy
cannot load or its `CreatePseudoConsole` fails — a policy that blocks
`OpenConsole.exe`, for example — and the tab works, saying which it uses. The
bundled copy passes a program's output through; Windows' own redraws on a
resize, reorders OSC 52 and mode changes, and drops the underline colour. A
program that asks for another window size (`CSI 8 ; rows ; columns t`, since
1.25.3551 also with one of the two left out) changes the pseudo console's size
only: the tab keeps its own, and the next resize of the tab sets both again.
Output and input are UTF-8.

ConPTY asks for win32-input-mode and the control honours it, so a program gets
full key events (PSReadLine's Ctrl+Space, Shift+Enter). Those bytes mean
nothing to an SSH server, so a local tab neither sends to nor receives from
Send Input to All Tabs and its menu has neither that item nor Leave This Tab
Out. Pastes are text, which ConPTY takes in either mode; paste and mouse
reporting (the wheel in a full-screen program) go to the program as in an SSH
tab.

The running tab's status line says `running · <program name>` (the file name
of the first token without its extension) and its tooltip adds
` · <command line> · in <folder> · <cols>×<rows> · bundled ConPTY` (or
` · Windows' ConPTY`), plus ` · logging to <path>` when logging. Its title is
the program name; closing it asks as a connected tab does.

When the program ends, the terminal keeps its text and shows
`[<name> exited with code <code> · press r to restart]` after the last output;
the status says `ended · <name> exited with code <code>` (`Dim` for 0, `Bad`
otherwise), the pill says `closed`, and the Reconnect button reads
**Restart**. `r` and Restart start the current `localProgram`; Escape leaves it
ended. A code above 65535 or below 0 (an NTSTATUS) is shown as `0x` and eight
upper-case hex digits.

Closing a tab or the window closes the pseudo console, as Windows Terminal
does: the program gets the console's close event and Windows ends it. There is
no job object, so programs it started on their own (`start notepad`) keep
running. A dispose gives up waiting after 5 s; nothing waits on the UI thread.
A failed start ends the tab as an exit does: the terminal shows
`[cannot start <program>: <Windows' message> · press r to restart]`, the pill
says `failed`, and Restart, `r` and Edit Session… (the program's box) are there.

### 3.16 Reaching the server, and an account without a shell

- **Every address of the name is tried:** when a name has several, the next one is
  started 250 ms after the one before, or at once when that one fails, and the first
  that answers is used; the 10 s are for all of them together. The host key and
  `known_hosts` go by the name, as always. A proxy resolves the name itself, except a
  SOCKS4 one, which takes only an IPv4 address: this PC looks the name up for it, and
  says `cannot resolve <host>` behind the proxy's name.
- **What went wrong is said in words,** never as a code of Windows' or .NET's:
  `cannot resolve <host>`, `cannot resolve <host>: the name server did not answer`,
  `connection refused by <host>`, `timed out connecting to <host>`,
  `network unreachable for <host>`, `no network`, `this PC did not let the app out to
  <host> · a firewall?`, `<host> closed the connection`; anything else is
  `network error for <host>: ` with Windows' own sentence. A port that is no SSH server:
  if it hangs up, `<host> closed the connection before it said it is an SSH server · is
  the port right?`; if it stays and says something else, `<host> did not say it is an SSH
  server · is the port right?`. Both add the first line it sent, cleaned, at most 120
  characters (`· it said: Exceeded MaxStartups`), or nothing when that is no text.
  A server that says goodbye with a reason: `the server closed the connection: <its
  words>`, at most 120 characters. When the server's list of algorithms has old ones
  (SHA-1, MD5, CBC, `ssh-rsa` and the like), the message ends in ` · too old for this app`.
- **A server that needs older algorithms** (2.2), when allowing them in the session would connect:
  `the server needs older algorithms · allow them in the session · it offers only
  diffie-hellman-group14-sha256`. `Edit Session…` then opens the form at `allow older algorithms`, which has the
  keyboard and is not ticked, with the message under the buttons; a Connect in an open form ends there too. When it
  would not help, the message names the kind that would still have nothing in common (`no common host key: server
  offers only ssh-rsa · too old for this app`) and leads nowhere.
- **An account without a shell** (one that may only transfer files): when the login
  went through and the server refuses the terminal or the shell, or closes their channel
  in place of an answer, the tab stays connected (the user). Its terminal
  says `[the server gives this account no shell · Files (SFTP) in the tab's menu may work]`,
  its status line `connected · no shell · …`, without agent or X11 forwarding, which need
  a shell, and what is typed goes nowhere. `Files (SFTP)` and the forwards work as in any
  connected tab; commands after login, the log and what is sent to all tabs are not for
  it, nor are saved commands, paste and `Install Public Key…`, whose command needs a
  shell. A Duplicate of it shares its connection as any does (3.6) and has no shell
  either. It ends with its connection, and Reconnect and the automatic reconnect make it
  anew. A server that opens no channel at all, or that ends the connection as it
  refuses, still ends the connect with its reason.
- **A shell that the server gives and ends at once** is no shell either (the user):
  OpenSSH's `ForceCommand internal-sftp` and a `nologin` account do that.
  It counts when the shell ends by itself within 5 s of its start, with an exit status
  other than 0 or by a signal, before anything was sent to it (what the terminal answers
  by itself is not sent by anyone), and the connection is still up half a second later.
  What it printed stays in the terminal, below it stands
  `[the server ended the shell at once · the tab's menu has Files (SFTP) and Reconnect]`
  (Reconnect for a login script that failed), and from there the tab is the one above; a
  log that had begun ends with it. A Duplicate whose own shell ends so becomes one too,
  whatever the first tab has. Commands after login are typed 200 ms after the first
  output (3.4), when such a shell has ended, and are not sent then. Anything else is an
  ending like `exit` (3.7): status 0, a later end, one after something was sent, a
  connection that ends with it. A line that is lost before the server has closed the
  shell is a loss, whatever status came before it.

### 3.17 `ssh://` links

A click on `ssh://alice@web-01.example.com:2222` in a browser or a wiki opens the app (the user). Off by
default: `open ssh:// links with GlitchPipe` in Settings, Connections. Any web page can offer such a link, so nothing in one is trusted.

- **What a link may hold:** a user, a host and a port, the user and the port may be missing. The user is at most 64 and the
  host at most 253 letters, digits, `.`, `_` and `-` (in the user `+` too), plain ASCII, neither beginning with `-`; or the
  host is an IPv6 address in brackets. Nothing is decoded, so a `%` is refused like any other character. A single `/`
  behind the host is allowed, as some programs put it there. Everything else opens nothing and says why in a card with `OK`:
  `the link holds a password · not opened`, or `the link holds more than user, host and port · not opened`. So a link
  never brings a password, a command, a key file or a setting.
- **The question:** `a link wants to connect to alice@web-01.example.com, port 2222` (22 is not named) in the question card, with `Connect` and
  `Cancel`, the default. Before `Connect` nothing of the link is looked up or connected. It is a question the app asks by itself,
  which typing does not answer (7), but it shows also over a drawer or card that has the keyboard; behind a modal dialog it
  waits. There is one at a time in the whole app: while a card about a link stands or waits, links that come are dropped, and the window with that card comes forward.
- **A saved session's link:** when exactly one saved SSH session has this user (its case too), host and port, `Connect` opens that session as its name
  on the command line does (3.1), with its key, colour and commands after login, and the card names it: `a link wants to open web-01 (alice@web-01.example.com)`.
  Two such sessions are none. A session's name is no link. If the session was changed while the card stood and
  is no longer that user, host and port, the link connects without it.
- **Without a user** the terminal asks for it (`Username:`), as for a session set to ask. Then all is as for a typed target (3.1): the host key's question, the login, a
  password saved for the target.
- **The command line** Windows starts is `"<exe>" --link "<link>"`. Everything after `--link` is the link's: a quote or a
  space that makes several words of it makes it a refused link, never a switch or a target, neither in this copy nor in the running one it is handed to (7).
  When a link starts the app, startup sessions, the drawer and the connection dialog stay away. The last tabs come back and connect as with `--new` (3.6),
  before the card is answered. `Cancel` leaves the window as it is then, empty without such tabs.
- **The registry:** this is all that the app itself writes there, for this user only, when the box was ticked and OK or Apply is pressed:
  the key `HKCU\Software\Classes\GlitchPipe.ssh` (name, `URL Protocol`, icon and the command), the key `HKCU\Software\GlitchPipe\Capabilities`
  (name, description, `UrlAssociations`: `ssh`) and the value `GlitchPipe` in `HKCU\Software\RegisteredApplications`; Windows is then told that associations changed.
  Unticked and OK, exactly these go, and `HKCU\Software\GlitchPipe` with them when nothing else is in it. `Classes\ssh` and Windows' record of the user's choice are never written.
  The registry is also the only place that knows: `settings.json` has no line for it and an export does not carry it. `Defaults` unticks the box.
  An exe in a folder with a `%` in its name is refused: `a folder with a % in its name cannot be used for links · move the app`.
- **Windows decides:** an app can only offer itself, and the user chooses it on Windows' page. The card says how it stands: `Windows does not open them here yet` with
  `Choose in Windows…`, which opens that page (`ms-settings:defaultapps?registeredAppUser=GlitchPipe`), `Windows opens them here`, or, when another copy of the app
  has them, `they open <its exe>` beside an empty box; ticking it moves them here. It is read again when the dialog comes back to the front.
  When OK closes Settings with the box newly ticked and Windows does not open the links here yet, the question card says so: `Windows does not open ssh:// links with GlitchPipe yet`,
  with `Choose in Windows…`, which opens the same page, and `Cancel`, the default. Not after Apply, where the button is in view.
  The card goes by itself once Windows opens the links here or the app is no longer offered: looked at when Settings closes, when a window comes to the front and when a link arrives.
  An update keeps the exe's path and changes nothing. An exe that was moved shows its old path there until the box is ticked again: nothing is written at a start.

## 4. Saved sessions

### 4.1 `sessions.json`

`sessions.json` in the settings folder (4.7), version 5. It holds what was typed, never a
secret. The file is parsed once and again only when its size or time changes;
every part of the app (drawer, each tab, the import and export sheets) shares
that result, and a save hands what it wrote to the others, so nothing reads the
file back after the app's own write. Each part keeps its own view all the same:
a save refuses a file that changed since that part read it (`sessions.json
changed outside this window · try again`); the drawer shows the file as it is
now before it says so, or says why it cannot be read by now. A tab refills its session
lists only when the file changed.

Before every save the file as it was is copied to `sessions.json.bak`, inside
the save's lock and only if that file loaded. A file that does not load offers
`Use Backup` in the drawer when the backup loads: the bad file is kept as
`sessions.json.bad` and the backup becomes the file, with no moment without one (one that may be moved but not read is moved); a file that can be read by then stays (`sessions.json can be read again`). A file that is gone while a backup with
sessions in it, or one of a version that is not read, is there counts as one that does not load (`sessions.json is gone · its backup is still there`): it is never taken for an empty
list, whose next two saves would replace the backup too. Nor is it while the backup itself is held. The same goes for a link whose file is away. Who wants to begin anew deletes `sessions.json.bak` as well (README). Without saved sessions to show, the drawer opens with the reason, not the
connection form; the form says it as well, since its `Save` is off. A layout is not opened, and closes nothing, while its sessions cannot be read. While the file does not
load, a save from the connection form, the drawer or Settings' Startup is
refused: the form and the drawer say `sessions.json could not be read · fix it
or use the backup`, and Settings names the load error (`sessions could not be
read: <error>`); Use Backup still works.

```json
{
  "version": 5,
  "folders": ["empty-one", "home", "work"],
  "sessions": [
    {
      "name": "nas", "folder": "home", "host": "nas.lan", "port": 22,
      "user": "bmr", "askUser": false, "auth": "key", "keyPath": "",
      "terminal": "xterm-256color", "font": "", "fontSize": 0,
      "startup": false, "keepAlive": null, "compression": null,
      "environment": "", "forwards": "L 8080:intranet:80",
      "protocol": "ssh"
    },
    {
      "name": "dc", "folder": "work", "host": "dc.lan", "port": 3389,
      "user": "CORP\\bmr", "auth": "password", "protocol": "rdp",
      "rdp": { "clipboard": true, "drives": false, "printers": true,
               "smartCards": false, "audio": "here", "keys": "remote" }
    }
  ]
}
```

| Field | Rule |
|---|---|
| `folders` | every folder, empty ones included, 1–40 characters each without control characters, unique ignoring case, first spelling kept; in the file's order (the drawer's order) |
| `name` | trimmed, 1–60 characters, no control characters, unique ignoring case; display only, never a path |
| `folder` | trimmed, 0–40 characters, no control characters; empty is no folder, else one of `folders` (compared ignoring case) |
| `host` | 1–253 characters, what `Session.ParseTarget` accepts; IPv6 without brackets |
| `port` | 1–65535, default 22 |
| `user` | for an SSH session 0–64 characters; no whitespace, `@`, `:` or control characters. For an RDP session 0–256: it may be `user@domain` (3.13) and have spaces in it, as a Windows account made with a full name has (`PC\John Smith`); no other whitespace, `:` or control characters. Empty: `askUser` decides (3.2) |
| `askUser` | false: the Windows user name; true: ask. False when missing |
| `auth` | `key`, `password`, `kerberos` or `agent`; any other value, an out-of-range number included, is refused |
| `keyPath` | for `key`: empty is `default`, else a path of at most 1024 characters as typed (`~` expanded at connect time). Empty for the others |
| `terminal` | a value of 3.3; missing is `xterm-256color` |
| `font`, `fontSize` | empty / 0 is Settings'; else a family name and 6–36 |
| `terminalColours` | a scheme's word as in `colorScheme` (5), for an SSH session; missing is Settings', written only when set. A word this version does not know (at most 40 characters) is shown as the default and stays in the file |
| `startup` | connect at startup (3.6); false when missing |
| `log` | log this SSH session's output to the log folder (5); false when missing, written as `null` when off |
| `startupOrder` | this session's place among the startup tabs, 1, 2, 3 …; 0 or missing is no place, and a bad or negative value reads as 0 while the rest of the file is kept (3.6, 5) |
| `startupActive` | the active tab after startup (3.6); at most one session, and only one with `startup`: a load or save keeps the mark on the first marked session in startup order and clears the rest; false when missing |
| `favorite` | in the taskbar menu's `Favourites` (7); false when missing, written only when true |
| `ownWindow` | opens in a window of its own (7.2); false when missing, written only when true |
| `keepAlive`, `compression` | null is Settings'; else 0–3600 / true or false |
| `olderAlgorithms` | allow the older algorithms (2.2, 3.4); false when missing, written only when true |
| `environment`, `forwards` | lines as in 3.4 and 3.5 |
| `loginCommands` | the `after login` lines as in 3.4, joined with `\n`; empty is none |
| `filesCommand` | the command that serves the files, as in 3.4; missing is the server's own SFTP, written only when there is one |
| `proxy` | as in 3.8; empty is none |
| `jump` | another saved session's name, as in 3.9; empty is none |
| `wakeMac` | the host's MAC for wake-on-LAN (3.14), canonical lower-case; empty is no wake |
| `wakeWait` | seconds to wait for the port after waking (3.14); null is 60, else 5–600 |
| `forwardAgent` | as in 3.10; false when missing |
| `forwardAllAgentKeys` | every key in the agent, not only the session's (3.10); only with `forwardAgent`; false when missing, written only when true |
| `x11` | an X11 display as in 3.11; empty is off |
| `delegateKerberos` | as in 3.12; false when missing |
| `protocol` | `ssh` (default when missing) or `rdp` (3.13); any other value, an out-of-range number included, is refused |
| `rdp` | for `rdp` only: the seven settings of 3.13 (`audio`: `here`, `remote` or `off`; `keys`: `here`, `remote` or `fullScreen`; any other value is refused; `leaveKeys`: true, or absent when off), and `gateway` and `gatewayUser`, absent when empty; absent for `ssh` |

**Session logs:** a session with `log`, or `Log to File` ticked in a connected
SSH tab's menu, writes one file per connection: `<folder>\<name>-<yyyyMMdd-HHmmss>.log`,
`<name>` being the saved session's name or the host for a typed tab, every
character Windows cannot use turned into `_`; a second file in the same second
gets `-2`, `-3` and so on, also when two tabs start theirs in the same moment. Its first line is
`== <user>@<host>:<port> · started <yyyy-MM-dd HH:mm:ss> ==` and, when it ends
(Log to File unticked, disconnect, a reconnect, tab close, app exit or logoff), its last
line is `== stopped <yyyy-MM-dd HH:mm:ss> ==`. While a log is still being
opened, a second Log to File does nothing. The text is the output as the user
reads it: escape sequences removed, with the line breaks and tabs inside a
title or a picture, which the terminal does not show either; C0 controls except tab and line feed removed,
CR removed, UTF-8 without a BOM; with `logTimestamps` each line starts with the
time its first character arrived. Text is in the file a second after it came
at the latest. At 100 MB a log ends with `== continued in <file> ==` and a new file
starts, named as a new log is, whose second line is `== continued from <file>
==` before the output. RDP and file tabs never log.

A log's own thread writes its files, so the window never waits for the folder. Up to 4 MiB of
text wait for it; then the output waits too, so a slow folder slows the output of its tab and
the log stays whole. A dead one (a file server that is gone) holds the
output up for 5 s, once: when it has taken nothing for that long, the log stops with what it has
and the status line says why (6). Log to File unticked, a disconnect and the tab's close let the
output go at once. Output that comes before the log is open (up to 2 million characters) is
written first; with more, the log stops too, since it would have a hole. When a log cannot be
opened, that text is dropped, and one turned on later starts there. Closing a tab does not wait
for its log: the thread goes on writing. The end of the app (exit, sign-out, an update's
restart) waits until every log has its last text and last line, 2 s at most for all together.

**Loading and saving:**

- A field this build does not know (a newer build's) is kept as it was and
  written back, on a session, in its `rdp` and at the top of the file; an edit in
  the form keeps it too. An export carries it. An import drops it: the preview
  could not name it.
- Version 4 files, the first release's, are read in the order they showed
  (sessions and folders sorted by name).
  Nothing is written on load; the first save copies the file to
  `sessions.v4.json`, once, then writes version 5 with
  the order it read. Versions 1 to 3, which only builds from before the first release
  wrote, are not read: `sessions.json is from a version before the first release · it is
  left as it is`. Such a file is never written over or renamed: saving stays off, `Use Backup` is not offered, and an undo
  is refused. A version 5 file keeps its own order: `sessions` and
  `folders` are the drawer's order.
- New sessions, folders, duplicates and imports go to the bottom of their
  folder (or of the folder list); an import keeps its source's order.
- An RDP session's SSH-only fields (terminal, key path, fonts, terminal colours, keepalive,
  compression, older algorithms, environment, login commands, forwards, proxy, X11, agent and
  Kerberos delegation) must be empty or default; the file is refused, not silently changed. A jump host must be an `ssh` session, for either protocol.
- A session's `folder` must be empty or listed in `folders`, and no folder may
  be listed twice; a file where either breaks is refused like a malformed one.
- A malformed file or an unknown version shows one `Bad` sentence and saving
  stays off until it is fixed; the file is never overwritten. One with a higher
  version than this build's, whatever else it holds, says `sessions.json was written by a newer GlitchPipe ·
  update this one`, and `Use Backup` is not offered for it.
- Writes are atomic (a unique temporary file in the target folder, a flush
  to disk, then replace), only on an explicit action. Windows refuses the
  replace while another program has the file open (a virus scanner, a sync or
  backup tool), so the replace is retried for up to a second before the save
  fails; a read-only file fails at once. A failed write leaves the old file
  intact and no temporary file behind. A file that is a symbolic link stays one: the
  file it stands for is written, and its changes are seen. A named mutex per file serializes two
  app instances; every write then checks that the file is unchanged since it
  was loaded, and the loser says `sessions.json changed outside this window ·
  try again`.
- A file larger than 8 MiB is refused before it is read
  (`sessions.json is too large (over 8 MB)`), and a save or an import that
  would make it larger is refused before the file or its backup is touched
  (`the sessions would be larger than sessions.json can be`), and so is one with half
  a character in a value this build does not know (`sessions.json holds a value that
  cannot be written again`). A `null` entry in
  `sessions` is refused with one line (`sessions.json: session N is not a
  session`); neither is a crash and neither allows a save over the file. A
  session that breaks a rule is named by its place in the file and its name:
  `sessions.json: session 12 (web-1): port must be 1–65535`; a file that is
  not JSON, or has a value of the wrong type, names the line:
  `sessions.json is not valid saved-session JSON · line 214`.
- At most 2,000 sessions. A folder stays when its last session leaves it.
  Each of these is one write: creating a folder, renaming a folder (merging
  into an existing one and rewriting its sessions), moving a session to a
  folder or to no folder, and deleting a folder. Deleting a folder moves its
  sessions to the top level; it never deletes a session or a saved password.

A session may also have `commands`: up to 20 lines of `name = text` (names up
to 40, text up to 400 characters, no control characters, names unique without
case), sent from its tab menu's `Send Command`. The same rule governs the
app's `commands` in `settings.json`.

A session may also have `colour`: `red`, `amber`, `green`, `blue` or `violet`,
shown as a thin vertical mark before the name on its tab pill and after the
name in its drawer row; absent when it has none. A top-level `folderColours` object gives a folder a
colour (`{ "prod": "red" }`), absent when no folder has one; a value that is
not one of the five, or a name that is not a folder, makes the file invalid
with `folder colour: <name> must be a folder with one of red, amber, green,
blue, violet`. A folder's colour follows a rename and goes with the folder.
A session shows its own colour, else its folder's: `ColourOf` is that one
call.

**Saved commands:** the app's live in `settings.json` as `commands`, edited on
Settings' own **Commands** page (after Keyboard) as one `name = text` a line.
The page says above its box what a line is and where it is sent, with two
examples (`disk = df -h`, `logs = journalctl -f`); the box's tooltip and the
form's own `commands` box carry an example too. A box of several lines (these
two, the form's environment and after-login commands, and the paste editor)
starts its text at the top. A tab's `Send Command` submenu lists the session's commands first, then the
app's whose names it has not listed, then `Edit Commands…`, which opens that
page with the keyboard in the box. An item sends its text and Enter as typed
input, so "Send Input to All Tabs" carries it. `send command` is a key with no
default; it opens the submenu on a connected terminal tab.

### 4.2 The drawer

The app's icon in the header's left corner is a button (`Saved sessions`); it
is About's mark, the glitched prompt on a navy tile, and the exe's, the
taskbar's and Alt+Tab's icon too. The version is in About. The window's title, which
the taskbar and Alt+Tab show, is the name of the tab in front (with groups, of the one with the keyboard) and `GLPi` (for GlitchPipe): `nas · GLPi`;
with no tab, or a new one that has no name yet, only `GLPi`. A title that a server set (5) is never in it. The button slides the saved sessions out over the content
area as a popup (a window of its own) so it can sit over the native terminal
and the remote desktop without resizing either. It slides in over 150 ms, ease-out, and slides
back out over 150 ms, ease-in, when it closes from inside the app (a click outside,
Escape, the corner, opening a session); it appears and goes at once with
Windows' animations off, and goes at once when the window moves, resizes,
minimizes or loses activation. While it slides out it is already closed and
takes no press. The slide-in starts once the popup has drawn three frames
off its edge, so it never starts on a late first frame. A reload that finds the
same rows (most openings) keeps the tree's list and its built rows instead of a
new list that WPF builds again row by row. Opening it focuses the filter. Its key toggles it
too: `Shift+Tab` unless the Keyboard page says otherwise (5), from a terminal
and the file tab included, so a shell never gets that key; in a sheet, a card
or the question card, and on a button of the file tab's rows (7.1), the key stays theirs (Shift+Tab moves back a field). The
drawer button's tooltip names the key; a double-click on the corner does not
maximize the window.

After a session or a folder is deleted the message line has `Undo`, which puts
back exactly what the delete removed (the session in its folder and place, or
the folder with its sessions). So it has after `Sort A–Z`, `Sort Z–A` and
`Sort Folders A–Z` (`work sorted A–Z`, `sorted A–Z` for the sessions without a
folder, `folders sorted A–Z`; Undo says `the order is back`) and after a rename
that merged a folder into another (`lab merged into work`; `lab is back`). A
sort that changes nothing writes nothing and offers nothing. The offer ends at
the next message, when the drawer closes, when the filter changes, and at any other change to the
sessions; the password saved for the deleted session's address is removed then, whatever
the session's method was, not at the delete (it stays while another saved session,
whatever its method, logs in to the same address), and `window.json` remembers the
pending removal as `ForgetAtStart` so a crash in between is cleaned up at the next start.
When Windows does not remove it, the window's question card says so, as the drawer has moved on or is closed by then:
`deleted nas · the saved password could not be removed · the next start tries again` with `OK`. `window.json` keeps the entry's
name and when it was written as `PasswordsLeft`, never the password. The next start removes it, but not one that was saved
again since or that a saved session uses; refused again, a card says `the saved password for root@nas could not be removed · the next start tries again`.
If the file changed since, Undo says `saved sessions changed · nothing to undo`. When Undo
cannot write the file it says `saved sessions could not be written · <reason>`;
either way a deleted session stays deleted, and its saved password goes by the rule above.
While the message line asks a question `Undo` is hidden; after a `Cancel` it is back.

It closes with the corner's button, Escape, a click outside it (the window, the
terminal or the remote desktop: a real click there closes it whichever thread
draws that window; the remote desktop's input runs on a thread of its own),
opening a session or starting an edit or New Connection…, a tab selection or a new
or closed tab, Settings, Import… or Export… opening, and the window moving,
resizing, minimizing or losing activation. None of these changes a session: no
SSH window-change, no RDP resize. A click in its own row or folder menu, or in
the Settings dialog's drop-downs, is not outside: those are popup windows of
their own.

The drawer, the card and the sheets are popups owned by the main window, not
topmost windows (WPF popups are topmost by default): a system dialog opened
from one (Save As, Open, Browse…) appears above it with the keyboard, and the
overlay is still there when the dialog closes.

A terminal click that was already under way when a drawer or card opened does
not close it, and neither does the synthetic double-click pick the app posts
itself (it is recognised by its origin, not by when it arrives); a press made
after it opened does, including a press in the window that WPF's input
provider would ignore because the real pointer is elsewhere — the overlay's
thread filter sees it too. Every close records why: `explicit`, `Escape`, a press in the window or the terminal (with
its message and handle), the window moving, resizing, minimizing or being
deactivated. The app puts the last reason on the `Saved sessions` button's
HelpText, where a test's timeout names it.

- **The launch card:** a fixed card at the top of the drawer, above the
  filter: it is not one of the sessions (3.15). It names what it launches:
  `Launch PowerShell (pwsh.exe)`, `Launch Windows PowerShell (powershell.exe)`,
  `Launch Command Prompt (cmd.exe)`, or `Launch <name>` for any other program.
  One click or Enter opens a new tab running the local program;
  its tooltip is `local · <program>` or `local · default shell`. Its ▾, a
  right-click or Alt+Down lists the shells Windows finds (`cmd.exe` always),
  the card's one ticked, then `Edit…` (the `local program` box); a picked
  shell becomes the local program (the font is kept) and opens a tab at
  once. The filter does not hide it. Up from the filter reaches it, Down
  from it returns to the filter, and Left and Right move between its two
  parts. It cannot be deleted, renamed, moved, duplicated or made a startup
  session.
- **The tree:** the saved sessions under folder headers, sessions without a
  folder first, then the folders in the file's order; a folder header has a
  chevron, its name and the sessions' count; `⚡` marks a session that connects
  at startup. `★`, before it, marks a favourite (7). The rows keep
  `sessions.json`'s order: nothing sorts them automatically. A folder header
  is a filled bar and the sessions shown under it
  are one bordered card, as are the sessions without a folder; a row's content
  is 28 px, `RowHover`, the selected row `RowSel`; collapse state lives only in
  this window. Empty: `no saved sessions yet ·
  New Connection… or Import…`.
- **The filter:** case-insensitive words, each matching name, folder, host or
  user. A folder without matches hides and a collapsed folder with
  one opens while filtering, and stays open; clearing the filter restores the collapse state.
  The first session of the result is kept selected. `Ctrl+F` focuses the filter.
  A `user@host[:port]` that is the whole address of one saved ssh session finds
  that session too, and it is the one selected: the same user it logs in with, the
  same host (ignoring case) and the same port, 22 when none is typed. When two or
  more have that address, none is found by it.
- **A session row:** a 2 × 14 mark after its name when the session has a
  colour on screen (its own or its folder's), so every name keeps its left
  edge; its tooltip is its whole name and, under it, its target; Enter or a double-click opens it. A session's menu has `Colour`
  after `Favourite`, and a folder's menu has it after `Rename…`: `none` and
  the five names, the row's own one ticked; choosing one writes at once. A
  session set to `none` shows its folder's colour, if that has one. A
  coloured folder row shows the same 2 × 14 mark at its right end, after its
  count. Right-click, the Menu key
  or `Shift+F10` give `Open`, `Open in New Tab`, `Edit…`, `Duplicate`,
  `Favourite`, `Colour`, `Move To`, `Sort A–Z`, `Sort Z–A`, `Delete`;
  `Favourite` is ticked on a favourite; choosing it writes at once. A duplicate
  is not a favourite. `F2` edits and `Delete` deletes.
  From the filter, Enter opens the session whose whole address is typed, else the first match; with no match, a
  `user@host[:port]` connects to it in a new tab, as a command-line target does,
  and the empty line says so (`no session matches · Enter connects to
  u@h:2222`, an IPv6 host in brackets); with neither, nothing opens. A refused
  target says why in the drawer's message line — `a password cannot be typed
  here · type it in the tab` for a typed password, the parser's own words for
  anything else — and Enter opens nothing. Down moves the keyboard into the
  tree.
  - **Open** connects with the session's own settings. A tab of that session, in
    any window, that shows `Reconnect` (one waiting between automatic attempts
    too, but not one that asks for a login or shows its form) is used again: its
    window comes to the front, the tab is selected, keeps
    its scrollback and connects with the session as it is saved now; the tab in
    front is taken before others. For a session with `open in its own window`, a tab
    that is open comes before a disconnected one (7.2). A tab that asks for its RDP
    login is brought forward, for any session, and nothing connects. When no tab is used or
    brought forward this way, a session with `open in its own window` goes to its
    window (7.2), and any other opens in a new tab, or in the
    place of the tab in front when that one has ended (it shows `Reconnect` and is
    not retrying on its own); that tab closes, with its scrollback. The taskbar
    menu, a second start and a saved name on the command line follow the same
    rules, except that they never take the place of another session's ended tab.
  - **Open in New Tab** always adds a tab and keeps the ended one.
  - **Edit…** opens the dialog filled in without adding a tab or connecting,
    and focuses the name field; the form's `Save` (3.1) writes every field it
    holds.
  - **Duplicate** saves `NAME (2)`, sharing the target's saved password, and
    selects it.
  - **Delete** asks in the drawer's message line: `delete nas?` over the whole width, with `Delete`
    and `Cancel` in a row under it, at the right, Cancel the default (Escape too). The session after it is
    selected then, or the one before when it was the last. A session another one uses
    as its jump host says `delete hop? inner uses it as jump host`
    (`N sessions use it` for more), and deleting it leaves those sessions'
    `jump` as it is (3.9).
- **A folder header:** a click (or Enter) toggles it; right-click gives
  `Rename…` (`F2` too), `Colour`, `Sort A–Z`, `Sort Z–A`, `Sort Folders A–Z` and
  `Delete Folder`. `Rename…` turns the name into a field
  in the row: Enter saves, Escape cancels; the folder keeps its place, open or
  closed as it was; a name that exists merges into that
  folder. `Delete Folder` moves its sessions to no folder and
  removes the folder, in one write, without a question; the message line says
  `work removed · 5 sessions moved to the top level` (`1 session` and
  `no sessions` for one and none).
- **New Folder…** adds a name field at the top of the tree: Enter creates the
  folder (empty, and it persists) and clears the filter, which would hide it; Escape cancels. A name that exists
  (ignoring case) selects that folder instead; a name that breaks the folder
  rules (1–40 characters, no control characters) says so in the message line
  and keeps the field.
- **Move To** in a session's row menu lists `no folder` and every folder by
  name, the session's own disabled; the move is one write.
- **Moving:** `Alt+Up`/`Alt+Down` on a selected row moves it one place within
  its group (a session never leaves its folder); at the top or bottom it
  stays. The row keeps the selection and the keyboard. While the filter has
  text, a move is refused with `clear the filter to move sessions`.
- **Sorting on demand:** a session's menu sorts its folder (or the top level)
  by name, ignoring case, numbers by their value (`web-2` before `web-10`) and
  accented letters beside their plain ones: `Sort A–Z` and `Sort Z–A`. A folder's menu sorts its
  sessions the same way, and `Sort Folders A–Z` sorts the folder list; the
  other rows keep their places.
- **Dragging:** a session row pressed and moved past Windows' drag distance
  follows the pointer as a ghost (the row's name in a `RowSel` box), and a
  `⤒ no folder` bar shows over the filter. What a drop means:
  - **A folder** is dragged by its header. Over another folder's header or
    rows: the upper half of that folder's shown rows = before it, the lower
    half = after it. Over a session without a folder: before the first
    folder. The folder keeps its sessions and stays open or closed as it was.
  - **A session over another session's row:** upper half = before it, lower
    half = after it, in that row's folder (or among the sessions without a
    folder).
  - **A session over another folder's header:** into it, at its bottom; the
    header lights up.
  - **The `no folder` bar** (session drags only): out of the folder, to the
    bottom of the sessions without one; the bar lights up.
  - **A drop that would change nothing** shows nothing and writes nothing. So
    do the empty space below the rows and anywhere outside the tree.
  - **While the filter has text,** hidden rows make "between" ambiguous: a
    session drag only changes the folder and shows no line; a folder drag
    does not start and says `clear the filter to move folders`.
  - **Every move into another folder lands at its bottom,** the menu's
    `Move To` included.
  Escape or losing the mouse puts everything back. Letting go after that, or
  after a refused folder drag, opens and closes nothing. Sessions show no hover
  or selection colour during a drag. Held within 40 px of the tree's top or
  bottom edge, the drag scrolls the tree a row at a time, faster the closer to
  the edge (a row every 150 ms at the zone's inner edge, every 40 ms at the
  edge). One write per move. A collapsed folder under a drag opens after 0.7 s.
  The gesture is the app's own (preview mouse events and mouse capture, as the
  tab strip's), not OLE drag and drop.
- **The keyboard:** Up/Down move through rows and headers, typing the start of a name goes to it, Left/Right collapse
  and expand a folder, F2 renames a folder, Shift+Tab from the filter reaches the actions.
- **Questions** are asked in the drawer's message line, never in the header bar
  (a click there would close the drawer). **Errors:** a `sessions.json` that
  cannot be read shows its one `Bad` sentence in the drawer and turns off
  everything that writes; `New Connection…` stays, as its form connects without
  the file and has only `Save` off.
- **New Connection…** opens the dialog with no session (no tab), closes the
  drawer and focuses the host field. The form's folder is that of the row, a
  session's or a folder's, that was picked with a click or the keys, or that was
  just made, moved, renamed or sorted; a row the drawer selected by itself (as it
  opens, while filtering, after a delete) leaves the folder empty.
- **The actions:** one row under the launch card, nothing at the bottom:
  `New Connection…` (the connection form, in the picked row's folder: one form
  connects or saves) and `⋯`, whose menu (also a right-click on it) holds `New Folder…`, `Import…`, `Export…`
  (off when there are no sessions), a line and `Settings…`. Each closes the
  drawer and opens its own popup. The empty filter says `filter, or user@host
  to connect`.
- **An unreadable store:** `Import…` and `Export…` stay reachable, and each
  sheet opens with `saved sessions could not be read · fix sessions.json
  first` and its action off. Nothing is written and no session is offered.

The drawer is the one place for saved sessions; there is no Sessions page. The Settings dialog
and the import/export sheets: 5, 4.3 and 4.4.

### 4.3 Import

`Import…` in the drawer closes it and opens a **sheet** over the content area
on the form's grid, its rows in one `import` section card: a `from` row
(`from` label, the source picker, `Browse…` when the source needs a file, then
the path, or `3 files in C:\rdp`, `3 files` from several folders), the preview table, the notes at the value edge, the `passwords` row
(its `passwords` label in the label column, the checkbox at the value edge and
the passphrase field) and the `folder` row; the message and the two actions are
under the card, `Cancel` last. A sheet is not light-dismissed: only `Cancel`, Alt+F4, Escape or the import closes
it, so a stray click never loses the preview. In a passphrase field with text
Escape empties the field first, and the next one closes the sheet. Enter presses
the import action when it is on, except in the file's passphrase field, where it
decrypts, and on another button, which it presses. An open drop-down takes both
keys for itself, and a key held down counts once. It follows the window when it
moves or resizes and hides while the window is minimized; one that ends
  meanwhile stays closed. After it closes, a
finished import shows its result as a message (the information icon, the
heading `imported N session(s)`, with ` · 1 replaced` when one took the file's
settings, and what else changed, one line each, with at most ten names and
`and N more` in a line, and `OK`); OK, Escape or × reloads the drawer and opens it. A cancelled one just
reopens the drawer.

Every source is only read, never written, and nothing in it is executed.
On the first start, when there is no sessions file and `window.json` does not
say `importOffered`, the app looks at `~/.ssh/config`, PuTTY, KiTTY, SecureCRT and WinSCP,
off the window's thread, and offers every source with a session that can be imported in the
question line, after the crash and settings notices, the one with the most first. A source that has not
answered within 3 s (a folder on a share that is gone) is left out, and an import made before the notice was answered takes it away:
`14 sessions found in ~/.ssh/config · import them?` (or `1 session found in PuTTY · import it?`),
with more than one source `80 sessions found in PuTTY · 2 in ~/.ssh/config · import them?`. There is
no total, as the programs import from each other. `Import…` opens this sheet on the
first of them. `Not Now` and Escape dismiss it; `importOffered` is written when it is shown, so it is offered
once; nothing is imported without the sheet's `Import N Sessions`. While that run of the app lasts, the
message after an import names what is left, `also found: 2 in ~/.ssh/config`, and `Import…` opens on
the first of those. A sessions file, even an empty or unreadable one, means no offer.

- **The preview** has a row for each session: a box, its name, folder, host,
  port, user, auth and key, and on a second line under them what there is to say
  about it. For a new one that is first what it does by itself or hands over
  (Notes, below), then the notes; for a refused one the reason comes first. An `already saved` one
  says what the session would do only while it is ticked. The notes follow the ticks.
  A source with nothing to offer says why where the rows would be, not only under the
  table. The table is never lower than four rows: the notes under it scroll before that.
- **Ticks:** the box in the table's header (`all sessions`) is about the new
  sessions only. It ticks them all, or unticks them all when all are ticked, and shows on, off or in
  between for them. A row that would put the file's settings over a saved
  session's is ticked by hand, with its box or Space, never by that one. Space on a
  row ticks or unticks all selected rows, as it does the one with the keyboard, or, when that one cannot be ticked, the first of them that can.
- **The action says what a click does:** `Import 3 Sessions`, or `Import 3
  Sessions · 1 replaced` when one of them is already saved and takes the file's settings
  (`Import Profile · 1 replaced` with a profile part). With no session
  ticked it brings the passwords the file has for sessions that are already
  saved and have none here: `Import 2 Passwords`. In a version 2 file
  they are only known after the passphrase: `Import Passwords`. The result then says
  `imported the passwords`, or `no password imported` when none was saved.
  It is off with nothing to import and when more than 2,000 sessions would be saved (4.1).
- **When the saved sessions changed** while the sheet was open, a click writes
  nothing. It plans the rows again next to the sessions there are now, off the UI thread as at first
  (`reading the saved sessions…`), with the ticks
  as they were (a row that has become new, already saved or refused starts as such a row does), and
  says `the saved sessions changed · look at the preview again`. What was
  decrypted, the folder and the passphrase stay, and the next click imports.
- **Clashes:** a name already saved with the same protocol, host, port and user
  is `already saved` and starts unchecked; so is a numbered copy of it from an
  earlier import (`already saved as 'db (2)'`, and `db (3)` is the copy of a
  `db (2)` in the file), so the same file again adds nothing, twins in it aside.
  A numbered name in a source that is no export file is also the saved one
  without the number. With several of them here, an identical one comes before
  one that differs. Any other clash, with a saved session or an earlier row, is
  imported as `name (2)` (`imported as 'db (2)'`), the first number that no
  saved session, no other one in the file and no jump host of either has, and a
  jump host in the same import follows the rename, also to its copy already
  saved (`already saved as 'bastion (2)'`).
- **Already saved, but different:** the row says in what: `already saved · the
  file's has another jump host, forwards`, `… another login, another key`, `… no
  jump host`, `… no proxy` (`the source's` for one that is no export file). A key path is compared as the file
  it names: `~/.ssh/id` is the same key as its full path. It cannot be ticked when nothing differs; else it can, starts
  unticked, and importing it puts the file's settings over the saved ones. The
  name, folder, colour, startup, favourite and own window here stay. An export file
  holds whole sessions, so what is empty in it counts; another source has only
  some of the settings, and what it does not say stays and does not differ.
- **Jump hosts** follow what is really imported: the notes are for the rows
  ticked at the moment, and the import does the same. A jump host whose row is
  not imported, or that is not in the file, is the saved session of that name,
  noted `jump host bastion not in this import · the saved one is used`; with no
  such session, `jump host bastion not in this import or saved here`. When one
  on the way is already saved, not ticked, and goes another way than the file's,
  the row says `jump host inner is the saved one here · it goes another way than
  the file's`. A way is the address and port of each jump host (2.4), then the
  session's own proxy without its user (a jump host's own is not used, 3.9), or its RD Gateway: another name for the same
  computer, or another user on it, is no other way. A source's own note names
  the jump host that is really used (`goes through jump host bastion (2)`). Layouts follow the same names. One that cannot work is noted in the words the
  connection would say (3.9): no user, a loop, more than 4 in a chain. A jump
  host that is an RDP session, saved or imported, is refused (`jump host must
  be an ssh session`), and so is an RDP session with a name that a session here
  has as its jump host (`x here uses this name as its jump host`). A new ssh session with such a name, which
  is none's here until now, says `becomes the jump host of prod here`.
- **Startup:** imported startup sessions open after the ones here, and the
  active tab after startup stays the one marked here.
- **Characters that do not show**, or that turn the direction of the text, in
  a name, folder, host, user, jump host, proxy or gateway make a refused row, which
  shows them: `host has characters that do not show or turn the text around:
  h\u202E.moc`. A joiner or one variation selector after a character beyond ASCII,
  or a joiner after that selector, is none of them, nor the selector of a keycap: emoji and some scripts are
  written with them.
- **Folder field:** the folder for sessions that come without one; a session
  that brings its folder keeps it.
- **Notes:** a key file that does not exist on this machine is noted (`key not
  found here`) and can still be imported. A network key path is never opened
  or checked by the preview: it is noted
  `key path is on a network share · not checked here`, and a device path is
  `key path not supported: …`. SecureCRT's own key lookup notes a device path
  as `SecureCRT key path not supported: …`, and a `~/.ssh/config` `Include`
  that is a network or device path is not followed and is noted `include not
  followed: …`. A mapped drive counts as local in all of these.
  What a session does by itself or hands over once saved is named too, before
  the other notes, since a file from someone else can set any of it: `connects
  at every start`, `forwards the agent` (`forwards every agent key`),
  `delegates the Kerberos ticket`, `runs commands after login`, `runs a
  command for its files`, `opens port forwards` (ones that listen on this PC, for this PC), `opens ports here for
  your network`, `opens ports on the server that lead back here`, `goes
  through proxy …`, `forwards X11`, `sets environment variables`, `allows older algorithms`, `logs to a
  file`, `wakes a host` and, for RDP, `goes through the gateway gw.example.com, which gets your login`
  (`… with a login of its own` when it has a user), `shares this PC's drives` and `shares
  smart cards` (the clipboard and printers are on by default and not named).
  Saved commands, which only the tab menu sends, are `brings 3 saved
  commands`. A session that wakes
  a host the wake program would not be given (3.14) is refused: `the host has
  characters no host name has`.

The sheet opens before it scans. Its message line says `reading ~/.ssh/config…`,
`reading PuTTY…` and so on for each source while the read and plan run off the
UI thread, and the import action stays off; Cancel or Escape drops the late
result. SecureCRT enumeration skips reparse points, stops at 16 levels, and
skips folders it cannot read and files over 1 MiB with one `some SecureCRT files
could not be read · skipped` note; a portable KiTTY's folder is read the same way (`some KiTTY files …`).
A file of these two or a PuTTY, KiTTY or WinSCP session in the registry that cannot
be read is a refused row, `could not read: …`, one from a file with that note too.

#### `~/.ssh/config`

`%USERPROFILE%\.ssh\config`:

- **Parsing follows `ssh_config(5)`:** `keyword value` or `keyword=value`,
  any case, quotes, comments, CRLF, BOM; `Host` patterns with `*`, `?` and
  `!`, compared with their case; a quoted value is one word; for each concrete
  alias every block applies in file order and the **first** value wins, as
  `ssh -G`. An `Include` inside a `Host` block counts only for the hosts of that
  block, one inside a `Match` block not at all; a name that stands only in such a
  file, under a block that is not for it, is not offered. Two names that differ
  only in case are two hosts to ssh and one name here: the later one gets a free
  name (`imported as 'gw (2)'`), and the jump hosts that are spelled like it follow; when
  it is the same session it is offered once.
- **Read:** `HostName`, `User`, `Port`, the first `IdentityFile` (a `~/` at its
  start is kept as typed, `${NAME}` becomes `%NAME%`, `none` names no key); tokens
  `%h`, `%%` (and `%d`, `%u`, `%r` in `IdentityFile`); `Include` with globs, in
  folder names too (there a folder that is a link is left out), in ssh's order
  (by the full path, capitals first) and without names that start with a dot
  unless the pattern does, relative to
  `~/.ssh`, 16 levels deep, missing files ignored; one that cannot be read is
  noted `could not read <path>`. When the config itself cannot be read the notes
  say why, and without a host in it `no hosts in ~/.ssh/config`.
- **Options imported:** `LocalForward`, `RemoteForward` and `DynamicForward`
  become the app's own lines (`L 127.0.0.1:8080:web:80`, `R …`, `D …`; every
  occurrence counts, an exact repeat once; a bind address `*` is `0.0.0.0`; a Unix
  socket or bad port is noted
  `forward not imported: <line>`); `ServerAliveInterval` (`90` or `1m30s`, clamped to the
  setting's maximum; `0` is keepalive off), `Compression` (without one, Settings'), `SetEnv` (the
  first line that applies, as ssh), `ForwardAgent`, and `ForwardX11` → `localhost:0` with its note;
  `Compression`, `ForwardAgent` and `ForwardX11` count as on for `yes`, `true`,
  `on` or `1`, case ignored.
- **Logging in:** ssh tries one method after the other, a session has one. It is `key` (2.3), which goes
  on to the password by itself, also for a host that names no key and wherever `publickey` stands in
  `PreferredAuthentications`. It is `password` when that list has `password` or `keyboard-interactive`
  without `publickey`, with `PubkeyAuthentication no` and with `IdentityFile none`.
  `kerberos` goes on to nothing: it is only for a host whose list
  names `gssapi-with-mic` and none of those three, with
  `GSSAPIAuthentication yes` and for a Windows user of a domain. The SSH agent is not asked and never
  chosen; on a PC without a default key one line under the table says so: `no default key in ~/.ssh: 3 hosts that name
  no key ask for the password · to use your SSH agent's keys, pick agent in the session`. A method other than `key` is noted with its reason: `PubkeyAuthentication no: password auth`,
  `PreferredAuthentications: kerberos auth`.
- **Not read:** `Match` blocks are skipped and reported once, so `Match exec`
  never runs. `ProxyJump` with one plain alias, or a chain as in 3.9, becomes the
  session's jump host (`goes through jump host bastion`), and so does
  `ProxyCommand ssh -W %h:%p bastion`; a jump host without a `Host` line of its own
  comes along as a session, noted `named only as a jump host`. `user@host:port`
  forms and other chains stay a note. Of `ProxyJump` and `ProxyCommand` the
  first counts, and `none` is neither. `StrictHostKeyChecking no`/`accept-new` is noted
  `host key checking is always on`; `UserKnownHostsFile` is
  `known_hosts location not imported`; `ProxyCommand` is
  `ProxyCommand is not run`; a `CertificateFile` is
  `certificate file not imported · a <key>-cert.pub beside the key is used`.
  Other settings that change a connection, such as `RemoteCommand`,
  `HostKeyAlias`, `BindAddress` or `Ciphers`, are named in one note, as they
  are written: `not imported: RemoteCommand, HostKeyAlias`; so is a
  `GSSAPIAuthentication yes` that did not become `kerberos`. A name that stands
  for every one of two or more hosts is said once, in the notes under the table:
  `not imported, for every host: Ciphers, SendEnv`.
  Values the app would refuse make a row unselectable with the reason.
- **Defaults:** no `User` is the Windows user name (left empty, which means the
  same, when that has a space), no `Port` 22, no `IdentityFile` `default`.
- **Folder:** the field starts as `ssh config`. The import is one write.

#### GlitchPipe export file

What `Export…` writes, picked with `Browse…`; sessions keep their folders
(the folder field starts empty).

- **Format:** `{"format":"shh-sessions","version":4,"exported":…,"sealed":{"kdf":"argon2id","memoryKib":65536,"iterations":3,"salt":…,"nonce":…,"tag":…,"data":…}}`.
  `sealed` is AES-256-GCM (AAD `shh-sessions/4`), key from Argon2id (RFC 9106, version 1.3, one lane, 32 bytes) of
  the passphrase, over the UTF-8 inner object
  `{"parts":["sessions","passwords","settings","keys","commands","layouts"],"sessions":[…],"folderColours":{…},"passwords":{…},"settings":{…},"layouts":[…]}`.
  `parts` lists in enum order the parts the file holds, written in lowercase
  (`sessions`, `passwords`, `settings`, `keys`, `commands`, `layouts`) and read
  ordinally, exact. There is one member per held part: `sessions` (the
  `sessions.json` objects, with `folderColours` for the folders those sessions
  are in, case ignored, optional inside sessions), `passwords` (credential
  target to password, only for ticked password sessions and their proxies and gateways;
  `passwords` without `sessions` is refused), `settings` (only the names of the
  ticked `settings`, `keys` and `commands` parts: `AppSettings.ProfileSettingNames`,
  `keys` and `commands`), and `layouts` (the `layouts` array of
  `layouts.json`, without the windows' places). Version 3 files (the same, AAD `shh-sessions/3`, the key from PBKDF2-SHA256) and version 2 files (passwords encrypted under `secrets`
  with PBKDF2-SHA256, or none) are still read; another format, a version 1 file or one above 4, a file over
  4 MiB or over 2,000 sessions, or an inner object that breaks a rule below is
  refused whole; an invalid session is a refused row, and one with a value this
  version cannot read says which: `session 12 (web-1): port is not a value this
  version reads`. The inner object is
  refused with `the export file's parts do not match what it holds` when
  `parts` is missing, empty, has an unknown or repeated name, a member has no
  part or a listed part has no member, `passwords` is listed or present without
  `sessions`, `settings` is not an object, or a name is repeated. More than 2,000
  sessions or folder colours are refused as `the export file has more than 2,000
  sessions` (`folder colours`); a `settings` object whose JSON text is over
  `settings.json`'s 256 KiB with `the export file's settings are larger
  than settings.json can be`; more than `SavedLayouts.MaxLayouts` (50) layouts with `the export file
  has more than 50 layouts`. Settings names outside the listed parts'
  `AppSettings.NamesOf`, a folder colour that is empty or not
  `SessionColours.IsValid`, a layout whose `SavedLayouts.NameError` is not
  null, a layout whose name repeats an earlier one (case ignored: the first is
  kept) and an empty or null password are silently dropped. A version above 4
  says `the export file is version {N}; this app reads versions 2 to 4`, version 1, which no release wrote,
  `the export file is from a version before the first release; this app reads versions 2 to 4`, and a
  bad `sealed` block says `the export file is damaged`.
- **Encryption:** every export is encrypted whole (the user). `sealed` has a
  16-byte salt, a 12-byte nonce, a 16-byte tag. One try of a passphrase costs 64 MiB of memory and three passes over it, about
  0.4 s: a graphics card has no room to try many at once, as it could with PBKDF2, and an export leaves the PC. A file's
  own numbers must be 19–128 MiB and 2–4 passes; in a version 2 or 3 file 100,000–1,000,000 iterations.
  A higher count is refused as damaged before any derivation: a future stronger
  format needs a new file `version`, never a silent higher count. The export
  and import key work runs off the UI thread; the sheet says `encrypting…`
  while it does. Only format, version and exported are in the clear.
- **Importing passwords:** a version 2 file with `secrets` shows `import
  saved passwords` (ticked) and a passphrase box. The passphrase is checked before
  anything is written: a wrong one (or a damaged file) imports nothing and
  asks again. Passwords go to Credential Manager only for imported password
  sessions, those of the file that are already saved, and their proxies and gateways, and
  never replace one already saved here (`kept your saved password for …`). When
  the file has one that fits none of its sessions, ticked or not, the result says so:
  `1 password in the file belongs to none of its sessions here` (one saved for the Windows user of another PC, for example).
  A session whose way here (Jump hosts, above) is another one than in the file takes none, new or already saved: the same
  address can be another computer there, and the login asks (2.4). When the file itself lacks a jump host on the way, only
  an already saved one that differs in its jump host or proxy takes none, and one behind such a jump host. The result says `1 password in the file left out ·
  its session here goes another way than the file's` (`2 passwords … · their sessions here go another way than the file's`).
- **Importing a version 3 or 4 file:** the sheet asks for the passphrase first;
  nothing is written before the passphrase opens the file. A wrong passphrase (or a
  damaged file) says `wrong passphrase (or the file is damaged) · nothing was
  imported` and asks again. Once decrypted, the file's parts are listed with
  ticks: `everything` starts ticked, a part the file holds is ticked, a part it
  does not hold is unticked and greyed whatever `everything` says, and
  `passwords` is unavailable while `sessions` is unticked. The notes say what
  changes: `SessionImport.SettingsNote` for settings names. `agentForwarding`,
  `askBeforeAgentSigns`, `serverSetsClipboard`, `checkForUpdates`,
  `updateInterval`, `editMultiLinePaste`, `pasteBlocksDirectly`, `rightClickPastes` and `logKeepDays`
  come first, are never cut and have their new value (`askBeforeAgentSigns off`,
  `logKeepDays 3: older logs go to the Recycle Bin`); then the lists that are
  replaced (`renames: your 3 are replaced by 5`, the highlight lines the same
  way); then at most six other names plus `and {k} more`. All names, of settings
  and of layouts, are in the note's tooltip, one a line. `keys: your 2 are replaced by 4`. `commands` are merged by name: yours
  stay, one of the same name gets the file's text and new ones are added, as
  many as fit in 20 lines (`commands: 1 replaced, 3 added · your other 2 stay`).
  Empty `commands`, `keys` and `renames` are not written into an export, and
  change nothing when an older file has them. The layouts are named as added,
  replaced or skipped at 50, more than three by the first two (`layouts: adds work,
  home and 48 more`), and with them the addresses typed into their tabs, which no row of the table
  has, what those share and the gateways they go through (`with tabs to root@10.0.0.1 · shares this PC's drives`). `Import Profile`
  applies only the ticked parts, at once as a Settings save does, in this
  order: sessions (`SavedSessionStore.Save`, merging exactly as a session
  import does, with the file's colour for each imported folder that has none
  here, in the same write; a failure here stops the import), passwords to Credential Manager (never replacing
  one saved here: `kept your saved password for …`), settings
  (`AppSettings.WithProfile` name by name through settings.json's own
  read-and-repair path, then `MainWindow.SettingsChanged`), and layouts
  (`SavedLayouts.Import`: a same-named layout replaced, but one that differs only in its windows' places kept as it is, a new one added up to
  50, over 50 skipped as `layouts: at most 50 · {n} not imported`, which the result says too, over
  256 KiB refused as `layouts: too large · yours kept`). Programs, local paths
  and `neverOfferSave` never travel. The result is `imported the profile` when
  sessions are not ticked (`the profile was not imported` when nothing of it went in and something failed or was
  left out), else `imported {n} session(s)`, followed by the
  changed pieces and what could not be saved.

#### PuTTY

`HKCU\Software\SimonTatham\PuTTY\Sessions` (`SSH_PUTTY_SESSIONS` replaces
the key for tests); folder field `putty`. Names are `%XX`-decoded; `Default
Settings` is skipped. The only password PuTTY keeps there is a proxy's; it is
not imported.

- **Mapped:** `HostName` as PuTTY reads it (a `user@` in it is the user, also
  when `UserName` has another; what follows a single colon is dropped with a
  note, since the port is `PortNumber`; an IPv6 address stays whole, without its
  brackets), `PortNumber`,
  `UserName` (empty: ask, as PuTTY's `login as:`, or the Windows user, not asked,
  with `UserNameFromEnvironment`), `PublicKeyFile` (key auth
  with that file; none: password auth), `TerminalType`, `PingInterval`
  (minutes) plus `PingIntervalSecs` (0 is the app's default), `Compression`,
  `AgentFwd`, `X11Forward` and `X11Display` (`:0` is `localhost:0`), `Environment`, `PortForwardings` (`L`/`R`/`D`, a `4`/`6`
  prefix dropped; before the port of an `L` or `D` only a numeric address counts,
  as in PuTTY, and `*` or a name is dropped; `localhost` in an `R` is `127.0.0.1`;
  with `LocalPortAcceptAll` an `L` or `D` without an address of its own listens on
  `*`, or `[::]` after a `6`, with `RemotePortAcceptAll` an `R` on `*`),
  `ProxyMethod` 1–3 with `ProxyHost`, `ProxyPort`, `ProxyUsername`.
- **Refused:** another `Protocol` (`telnet session, not ssh`), no host.
- **Noted:** a terminal type the app does not offer, a telnet, command or
  ssh proxy, a proxy without a host, a forward or environment it cannot read. What else changes who
  logs in, where or how is one note, `not imported: remote command, stored proxy
  password`, with those of these that are set: remote command, command before
  connecting, stored proxy password and hosts the proxy is not used for (with an
  imported proxy), login without authentication, authentication plugin,
  certificate file, Kerberos delegation, SSH-1 only, host keys set by hand, other
  name for the host key.

#### KiTTY

PuTTY's format with fields of its own: `HKCU\Software\9bis.com\KiTTY\Sessions`
(`SSH_KITTY_SESSIONS` replaces the key for tests), or a portable copy
(`savemode=dir`), whose folder `Browse…` picks: its `Sessions` folder has a file
for each session, `Name\value\` lines, names and values `%XX`-coded as PuTTY's names
are, and its folders are the sessions' folders; a file directly in `Sessions` has its folder
in its `Folder` line (`browsedirectory=no` keeps all files there). Folder field `kitty`. Without any it says `no KiTTY
sessions found · choose a portable copy's folder with Browse…`.

- **Read** as PuTTY's: the same settings, refusals and notes. A file without such a line
  is no session, and a file's ending `.ktx` is not part of the name. In the registry the
  folder is `Folder` too; `Default` is none.
- **Noted** besides, in the same note and never shown or taken over: stored password, automatic
  command, command before closing, logon script, text sent when idle, port knocking.
  A proxy chosen from KiTTY's own list goes before the session's and is noted
  `proxy X not imported`; with `- No proxy -` there is none.

#### SecureCRT

The Config folder: SecureCRT's `Config Path` (`HKCU\Software\VanDyke\SecureCRT`),
else `%APPDATA%\VanDyke\Config` (`SSH_SECURECRT_CONFIG` for tests);
`Browse…` picks another, such as a colleague's. Folder field `securecrt`.

- **Read:** `Sessions\**\*.ini`, except `__FolderData__.ini` and the root's
  `Default.ini` / `Default_*.ini`. The name is the file's, the folder its
  directory (`work/prod`; over 40 characters, the last part with a note).
  Stored passwords are not imported.
- **Mapped (SSH2):** `Hostname`, `[SSH2] Port` (hex), `Username` (empty: ask),
  `Forward X11` (`localhost:0`), `Enable Agent Forwarding`, `Idle NO-OP Check`
  with `Idle NO-OP Timeout` (keepalive), and `Firewall Name` `Session:<path>`: that
  session is the jump host.
- **One name in several folders:** the first, in the order of the paths, keeps
  the name; the next become `bastion (2)`, `bastion (3)` (a number no other file
  has), noted `named 'bastion' in SecureCRT`. A jump host is found by its whole
  path and is that row under its final name. When the path is not among the
  sessions that can be imported but another one has the name, the jump host is
  left out: `jump host 'a/bastion' not imported: not in this import`.
- **Mapped (RDP):** `Protocol Name=RDP` becomes an `rdp` session with a
  password. SecureCRT has no RDP port
  setting: the port is the `:port` in `Hostname`, else 3389.
  `RDP Redirect Clipboard/Drives/Printers`, `RDP Allow Smart Card
  Authentication`, `RDP Redirect Audio` (0 here, 1 remote, 2 off) and
  `RDP Redirect Keyboard Shortcuts` (0 here, 1 remote, 2 full screen) become
  the `rdp` block; `Firewall Name` is still the jump host. A `Credential
  Title` is a note (`uses SecureCRT credential X: enter user and password`),
  and `RDP Connect To Administrative Console` is noted as not imported.
- **Auth (SSH2):** the first of `SSH2 Authentications V2` (publickey → key,
  gssapi → kerberos, password or keyboard-interactive → password); without
  the list, key when the session has a key. The key is the session's
  `Identity Filename V2`, or `SSH2.ini`'s with `Use Global Public Key`;
  `${VDS_CONFIG_PATH}`, `${VDS_SSH_DATA_PATH}` (the folder above Config) and
  environment variables expand, a `::…` suffix and a `.pub` are dropped. A
  key file missing on this machine falls back to the default keys if there
  are any, else password auth, with a note: a session that cannot find its
  key cannot connect.
- **Refused:** a `Protocol Name` other than SSH2 or RDP (`SSH1 session, not
  ssh`), no host. **Noted:** other firewalls, port forward tables, unknown
  variables, and the RDP credential and admin-console settings above; for SSH2
  one note as PuTTY's, `not imported: remote command, …`, for a remote command,
  an automated logon, a logon script, a saved credential and, with Kerberos,
  its delegation. A folder with no session says `no SecureCRT sessions in …`, an
  `SSH2.ini` that cannot be read `could not read SSH2.ini`.

#### WinSCP

Where WinSCP itself looks: the ini file set in it (`IniFile` in `HKCU\Software\Martin
Prikryl\WinSCP 2 Override`), else `%APPDATA%\WinSCP.ini`, and without that file
`HKCU\Software\Martin Prikryl\WinSCP 2\Sessions` (`SSH_WINSCP_SESSIONS`, an ini file's path or a
key, replaces all three for tests). One beside WinSCP's own program, as a portable copy has it, is not
looked for: `Browse…` picks that or any other. Folder field `winscp`. Without any it says `no WinSCP sessions found · choose a WinSCP.ini
with Browse…`; an ini file over 4 MiB or with more than 2,000 sites is refused whole, as an export file is.

- **Read:** `[Sessions\…]` sections or keys. Names and texts are `%XX`-coded, with a byte-order mark before
  what is not ASCII. A name is a path: `work/db` is `db` in folder `work`. `Default Settings` is
  skipped, and so are the copies of sites in a workspace (`workspaces are not imported`).
- **Mapped:** SFTP and SCP sites (`FSProtocol` 0 to 2, or not there) become ssh sessions: `HostName` (a `user@` in it is
  the user), `PortNumber`, `UserName` (empty: ask), `PublicKeyFile` (key auth with that file; none:
  password auth), `Compression`, `AgentFwd`, `PingInterval` (minutes) plus `PingIntervalSecs` when `PingType` is
  on, `ProxyMethod` 1–3 as PuTTY's, and `SftpServer`, the site's own command for its SFTP server, as the session's files command (3.4), so the row says
  `runs a command for its files`; empty or `Default` is none. In an SCP site, where WinSCP does not run it, or over the field's limits it is not taken, only noted. What is not there has WinSCP's default: it writes only what differs.
- **One name in several folders** is numbered as SecureCRT's is, noted `named 'web' in WinSCP`.
- **Jump hosts:** a `Tunnel` becomes one. It is the site that logs in to `TunnelHostName` with the same port, user and key
  and has no tunnel itself; without such a site a session of its own comes along, named as the host and noted
  `named only as a jump host`, one for all sites that go through it. A tunnel without a host is
  noted `jump host not imported: no host name`.
- **Passwords** (WinSCP only scrambles them) are never decoded, taken, shown or logged.
- **Refused:** FTP, WebDAV and S3 sites (`FTP session, not ssh`), no host.
- **Noted,** in one note as PuTTY's: stored password, stored jump host password, stored proxy password, file encryption
  key (files WinSCP encrypted stay so here), an sftp server command that is not taken, shell, listing command, commands after login, login
  without authentication, certificate file, Kerberos delegation, other name for the host key.

#### `.rdp` files

What Windows' Remote Desktop saves and administrators hand out. `Browse…` takes one or
several; before that the sheet says `choose one or more files with Browse…`. Folder field
`rdp`. Each file is one `rdp` session with a password, named as the file. The files can come from
anyone: nothing in one is opened or started, and its signature is neither checked nor spoken of.

- **Read:** UTF-16 with or without a byte-order mark, UTF-8, else Windows' ANSI code page; any line
  ends; a line that is not `name:type:value` is skipped, and of a name that comes twice the first
  counts. A file over 1 MiB or one that cannot be read is a refused row, `could not read: …`.
- **Mapped:** `full address` (without it `alternate full address`; an IPv6 address with or without
  brackets), the port in it, else `server port`, else 3389; `username`, with `domain` before it
  (`CORP\anna`) when it has none of its own (empty: ask); `redirectclipboard`, `redirectprinters`,
  `redirectsmartcards`; `drivestoredirect` when it is `*`, every drive, as the app's switch is (in an
  old file without it `redirectdrives`); `audiomode` (0 here, 1 remote, 2 off) and `keyboardhook`
  (0 here, 1 remote, 2 full screen). What a file does not say has the app's default (3.13). Size and full
  screen are not taken: a remote desktop fits its tab. `gatewayhostname` when the file uses it
  (`gatewayusagemethod` 1 or 2). With 2, only when the computer is not reached without it, the row says
  `the file uses the gateway only when it is needed · here it is always used` (3.13).
- **The password** in a file (`password 51`) is never taken, shown or logged.
- **Noted,** in one note as PuTTY's, `not imported: stored password, load balance info, …`: a stored
  password, a domain without a user, an alternate address that is another one, a gateway that the file
  uses and that is no `host[:port]`, its login by smart card or web page (`gatewaycredentialssource` 1 or 5), load balance info, the administrative console, a RemoteApp
  (the session shows the whole desktop), a program to start, several monitors and the sharing of single drives, which
  stays off: the app's switch would share them all.
- **Refused:** no address (`no host name`), and load balance info that names a broker's
  collection (`tsv://…`), since the file's address is then the broker's and not the desktop's:
  `needs a connection broker · not supported`.

### 4.4 Export

`Export…` in the drawer closes it and opens a **sheet** like the import's;
Escape and Enter do what they do in the import sheet. It lists every saved
session with a checkbox, all ticked.
The box in the table's header ticks all, or unticks all when all are ticked, and
Space on a row does the selected rows, all as the one with the keyboard becomes.
A session's second line says, when it is ticked and its jump host is not,
`jump host bastion not exported`, and then `has saved password`, `has saved
proxy password` and `has saved gateway password`. A remote desktop's saved password is kept under a name with the
jump host's address in it (2.4); when it goes along, the line says so: `jump host
bastion not exported, but its address is`. `Export N Sessions…` opens a Save
dialog; the file is written through a temporary file, and the passphrase boxes
are cleared afterwards. An export over the 4 MiB that Import reads is not
written: the sheet stays and says `the export would be larger than an export
file can be · leave some parts out`. The sheet is never
light-dismissed, follows the window and hides with it minimized; a written
file shows its result as a message (the information icon, `exported N
session(s) …` or `exported the profile`, then the file's name and its parts,
with `Open Folder` and `OK`), and the drawer reloads and opens after it.

**What goes in.** `everything` starts ticked and every *available* part is
ticked and disabled; unticking it enables the available parts and keeps their
ticks; ticking it again ticks every available part. Ticking parts by hand never
ticks `everything`. The moment a session is unticked while `everything` is on,
`everything` goes off and with it `settings`, `keys`, `commands` and `layouts`:
a part of the sessions is for somebody else, who gets those sessions and their
passwords. Only at that moment: what is ticked afterwards stays, and ticking the
sessions again ticks nothing else. `everything` is about the parts, not the
sessions: ticked by hand while some are unticked, it ticks the parts and leaves
those sessions out. A part is unavailable (unticked and disabled, whatever
`everything` says) when: `sessions` and `passwords` with no saved session;
`passwords` while `sessions` is unticked; `settings`, `keys` and `commands`
while `AppSettings.LoadNotice` is not null; `layouts` when
`SavedLayouts.TryRead()` is null. `sessions` unticked or unavailable disables
the session table; an unreadable sessions.json still refuses the whole export.
A profile part ticked shows what a profile never holds: `never in a profile: known_hosts, rdp_known_hosts, key files, agent keys, the local program, editor, viewer, wake program and log folder, the save offer's never list, window, tabs, recent lists and update downloads`. The passphrase is
always required (at least 8 characters, typed twice); the action is enabled
when the file would hold something and the passphrase rule holds. The note always says `the file is encrypted with the passphrase · tell it to whoever gets the file some other way than the file itself`; while `sessions` is ticked and `passwords` is not it appends ` · no saved passwords in it: password sessions ask for theirs on the first connect`; when settings.json was not read whole it appends ` · settings.json was not read whole: settings, keys and commands are left out`; and when layouts.json could not be read it appends ` · layouts.json could not be read: layouts are left out`. The action reads `Export Profile…` while a
profile part is ticked, else `Export N Sessions…` / `Export 1 Session…`; the
Save dialog names a profile `glitchpipe-profile-YYYY-MM-DD.json`, else
`glitchpipe-sessions-YYYY-MM-DD.json`. The result's
heading is `exported the profile` or `exported N session(s)[ with P saved
password(s)]`; under it the file's name and, for a profile, its pieces, `keys` and
`commands` only when there are some.

**In the file.** The row under `include` says what the file will hold for the
ticks as they are, before the action is pressed: `4 sessions · 2 saved passwords
· environment and after-login lines of 1 session, as they are · 3 saved commands
· your settings and keys · 2 layouts (home, work)`. Saved passwords are the sessions' and their proxies' and gateways', each once.
Saved commands are the app's, with that part ticked, and the ticked sessions' own.
What the file has none of is not named: keys nobody changed, for example. With
nothing at all in it the row says `nothing`. At most three layouts are named, then
`and 4 more`, and fewer when the row would need a third line in the smallest
window; the tooltip then has all names. While some session is not in the file, the row also
counts the hosts its layouts still name and no session in it has: sessions left out,
addresses typed into a tab and their proxies and gateways: `2 layouts (home, work), naming 3 other hosts`. With every session in it
the file is for the user's own next PC, and that would say nothing new.
The sheet asks Credential Manager once, when it opens, which passwords there are,
and reads `layouts.json` then; a tick reads nothing. The action takes those and no
others: a password saved while the sheet is open does not go along.

#### What a profile holds

| Part | Holds | Why |
|---|---|---|
| sessions | the ticked sessions (`sessions.json` objects) and `folderColours` for the folders those sessions are in | empty folders do not travel; a folder travels with its sessions |
| passwords | Credential Manager passwords of the ticked password sessions and of their proxies and gateways (`SavedPasswords.CredentialTargetOf`, `WayTargetOf`) | needs `sessions`; a saved password stays in Credential Manager |
| settings | `AppSettings.ProfileSettingNames` (41 settings.json names) | behaviour and look choices |
| keys | the settings.json name `keys` | key bindings |
| commands | the settings.json name `commands` | saved commands; none are written when there are none, as with `keys` and `renames` |
| layouts | every layout in `layouts.json`, in its entries' shape but without its windows' places | a layout is the portable form of tabs; a place is about this PC's screens. A window without one opens at its session's own place when it has one (7.2), else beside the first |
| never | `known_hosts`, `rdp_known_hosts` | a host key is checked on the PC that connects (PLAN.md 2.1) |
| never | key files and the agent's keys | key material (PLAN.md 2.4) |
| never | `localProgram`, `editor`, `viewer`, `wakeProgram` | programs the app runs: paths on this PC, and a file from elsewhere must never choose what the app runs |
| never | `logFolder` | a folder on this PC |
| never | `neverOfferSave` | about this PC's Credential Manager |
| never | whether `ssh://` links open here | in this PC's registry (3.17) |
| never | `tabs.json`, `tabs-exe-….json`, `window.json`, `session-windows.json` | what was open, and where on this PC's screens; a layout is the portable form |
| never | `recent.json`, `recent-sessions.json` | history, not choices |
| never | `favourites.json` | folders of this PC and of servers, one place each |
| never | downloaded updates, logs, crash reports and `.bad` / `.bak` copies | machine state and history |

A new setting travels when it is a look or behaviour choice and goes in
`ProfileLeftOut` when it is a path, a program or per-PC state.

### 4.5 Saved layouts

A **layout** is a named copy of what `tabs.json` records at that moment (3.6),
of **every window** of the app, whichever one it is saved from: a session in its
own window (7.2) is part of it. Each window has its place, every terminal tab
(saved sessions, Duplicates marked, typed targets), the groups and their sizes,
and the keyboard tab; the window it is saved from is the one in front. File tabs
are left out, and so is a window with nothing else in it. A
layout opens through the restart's own restore, with its rules: a session
deleted since leaves its place empty (a renamed one keeps it), a Duplicate
shares its original's connection once that is connected, also one in an earlier window; with its original on its right
in the same window the two change places, and with it in a later window it opens as a plain tab on a connection of its own. A saved session's Duplicate
whose original is nowhere in the layout opens no tab, a typed target's opens on its own, and
a typed target connects again too. A renamed session's new name follows into a
typed tab's jump host as well.

**Saving.** The tab menu's `Save Layout…` (`TabMenuSaveLayout`) sits after
`Arrange Tabs…` and is greyed while no open tab of any window could be recorded (only file
tabs or an empty form). On `≡` it is there in every window, also one with no tab or with a file tab in front. It opens the drawer with a name field at the top of the
drawer's `layouts` section, filled with `layout <n>` — the lowest n ≥ 1 not
taken, case ignored — selected and focused, with `Save` and `Cancel` beside it
(`Rename` and `Cancel` while renaming). Enter or `Save` saves; `Cancel`, Escape
or leaving the field cancels. A name is 1 to 40 characters with no control characters, trimmed; a
bad name keeps the field open and shows the rule (`a layout name is 1 to 40
characters, no control characters`). Saving under an existing name asks
`replace the layout <name>?` with `Replace` and `Cancel` (Cancel, the default,
keeps the field). While the field is open for a save, clicking a layout's row
(or Enter on it) picks that layout to save over: its name goes into the field
and the replace question asks; it does not open it. While renaming, a row click
leaves the field as it is. Every layout question and message — the rule, these
questions, `saved <name>`, `could not save layouts.json: <reason>` — shows in
the layouts section's own line, right under the name field, a question's buttons in a row under its words, never at the
drawer's foot (there a second Enter cancelled the unseen replace question).

**Where they show.** A `layouts` section in the drawer, above the saved
sessions tree, in a list of its own (not part of the tree: no drag, no
folders). It shows only while at least one layout exists — and, while the
filter has text, only when a layout's name contains it — or while the name
field is open. Rows are in name order; each shows the name and, dimmed, its tab
count, with more than one window that too (`7 in 2 windows`), and its tooltip lists the tabs in reading order (`name`, a typed target
as typed, a Duplicate as `name (duplicate)`), each window on a line of its own. Clicking a row, Enter on it or its
menu's `Open` opens it. Enter in the filter still opens the first matching
session; it opens the first matching layout only when no session matches and
the text is not a typed target.

**Opening.** A layout replaces what is open, in every window (the user: opening one beside
the startup tabs "looks very strange"). The open tabs close first, and every window but the one it is opened in; when
any of them would ask before closing (a connected session, a running copy, a file open for editing) one
question asks for all of them, as the window's close does, with `Open`:
`1 session open · close it and open <name>?`, `<n> sessions open · close them
and open <name>?`, `1 copy running · stop it and open <name>?`, `<n> copies
running · stop them and open <name>?`, or `<sessions>, <copies> · close all and
open <name>?`. With files open for editing it names them as in 7.1 and ends `· close all and open <name>?`. With unsaved file edits it adds `1 edit not saved` (`<n> edits not
saved`), ends `· save and open <name>?` and its action is `Save and Open`.
With more than one window open the question counts them all and says so, as Exit's does (7.2):
`7 sessions open in 2 windows · close them and open <name>?`, and with no session
open `1 copy running, 2 windows open · stop it and open <name>?`. A window with nothing to ask about closes with the rest.
Cancel keeps everything, and so does an edit in any window that could not be saved. Then the layout's
windows open exactly as a restart's restore does: the first one that has a tab to open takes the window
the layout is opened in, which moves to its place, the others open at theirs (one
whose monitor is gone as in 3.6), and a window whose only tab is
a session with `open in its own window` is that session's own again. All windows are built
before the first tab connects, the window it was saved from comes to the front and its keyboard tab takes the
keyboard. A layout opened while a start or another restore is still building its windows waits for that,
and none opens while an update's restart keeps the windows from closing (7.2). A start's notice that stands unanswered in a window that closes goes with it, and the next start asks again, as after its ×. The drawer closes. Each tab connects as a restored tab does. A layout
none of whose tabs can open leaves the empty window and says `nothing in <name>
could open` in the drawer's message line. A layout opened while full screen
ends full screen first.

**A layout from before** layouts had windows, which holds one window's tabs and no place, opens as it always did:
it replaces the tabs of the window it is opened in, that window stays where it is, the question counts that window
only, and the other windows are left alone. Saving over it makes it one of every window.

**The row menu.** `Open`, `Rename…` (the name in the same inline field and under
the same rules as saving, refusing a name another layout has) and `Delete`
(asks `delete the layout <name>?` with `Delete`).

**Storage.** `layouts.json` beside `settings.json`:
`{ "version": 1, "layouts": [ { "name", "tabs", "layout", "keyboard", "windows", "active" } ] }`,
with all but the name in `tabs.json`'s shape (3.6): `windows` has each window's place, tabs, layout and keyboard tab, `active`
is the one in front, and the outer `tabs`/`layout`/`keyboard` are a copy of `windows[0]`, which is what an older version of the app opens. An entry without
`windows` is a layout from before. A renamed session is followed in every window. At most 50
layouts — a 51st save says `at most 50 layouts: delete one first` — and the
file is capped at 256 KB. An unreadable or over-size file reads as no layouts
and is kept as `layouts.json.bad` before the next save replaces it. While another program holds the file, the menu and the drawer
do not wait for it and show no layouts; a save still never replaces a layout of the same name without the question. A `null` layout is skipped, and its `tabs` and `layout` read as `tabs.json`'s
do. Writes go through `SafeFile`, as every other file does. Layouts change
nothing else: startup sessions, `reopenTabs`, the crash reopen, `tabs.json`,
the jump list and the command line are unaffected.

### 4.6 The app's own files

One class (`AppFile`) names every file the app keeps for itself and has the one way to read and write it. What stands in a file, and what a
damaged one means, is told where the file is described.

| Rule | |
|---|---|
| where | in one of two folders: that of the settings and that of this PC (4.7). A test's `SSH_…` variable moves a file |
| reading | a file that another program holds is waited for, up to a second (not again within ten seconds of a wait in vain), and is then an error; one that cannot be reached (a share that is away) is one at once. Neither is ever taken for an empty or a missing one, which a save would write over. A link that leads to nothing is an error too; for `sessions.json` it is a missing file (4.1) |
| changing | read, changed and written under one lock per file, so that two copies of the app do not lose each other's change (`sessions.json` refuses instead, 4.1) |
| writing | a new file beside the old one, then swapped: whole or not at all. Never larger than it can be read again |
| damaged | what the user made by hand or by choice (settings, sessions, layouts, favourites) and the list of unsent edits (7.1) are kept as `<name>.bad` before they are written over; the other lists the app makes itself begin anew |

### 4.7 The two folders

| Folder | Holds | Where |
|---|---|---|
| settings | settings, sessions (with their `.bak`, `.bad` and version 4 copies), layouts, favourite folders, recent targets and sessions, remote desktop certificates | `GlitchPipe` beside the exe, or `%APPDATA%\GlitchPipe`, which Windows can take along to other PCs. Never both for one copy of the app |
| this PC | updates, copies of server files and the list of unsent edits, crash reports and running marks, window places, last tabs | `GlitchPipe` beside the exe; where that cannot be used, `%LOCALAPPDATA%\GlitchPipe` |

**At a start** the settings are looked for before anything is read, and nothing is asked:

1. the folder beside the exe has `sessions.json` or `settings.json`: that one, so a stick on a PC with settings of its own neither asks nor mixes them.
   When Windows lets this user save nothing there (`Program Files`, a share to read only; a stick is not meant), 2 and 3 go before it: somebody else's few settings would hide the user's own;
   When it has `settings.json` but no sessions, and `%APPDATA%` has sessions, those go before it too (not on a stick): a copy of the app that did not see a move can save a setting there;
2. else `%APPDATA%\GlitchPipe` has them: that one;
3. else `%APPDATA%\ssh` has them, the folder up to 261227.1: it is taken over (below);
4. else one of the three, in the same order, that has other files of the settings only (a favourite folder, a certificate);
5. else a new user: beside the exe where that can be used, else `%APPDATA%\GlitchPipe`.

A `sessions.json.bak` alone counts as sessions: something took the file away (4.1). A place that is there but cannot be read now (a share or a drive that is
away, no right to it) is never taken for an empty one: the app stays with it, says that it could not be read, and puts no settings anywhere else. The same goes for `%APPDATA%` when Windows cannot say where it is.
The exe's folder is the one of the exe itself, also when it is started by a symbolic link.

**The folder beside the exe can be used** when a file can be made in it, tried at each start, and it and each file of the settings in it belong to this user or to Administrators: settings can name
a program to run, so another user's are not even read. A stick, and a drive that knows no owners, is not asked for one. The user's own are another user's after Windows was installed anew:
when there are settings in such a folder, or it cannot be read, the start says once `the settings beside the exe are not used · <why>`, with `Open Folder`. It is not used when the exe is in a folder for
temporary files (opened inside a zip file, say), which is emptied, or in `%APPDATA%` itself. When the app makes the folder on a fixed drive that knows rights, only this user, Windows itself and Administrators can open it, as in `%LOCALAPPDATA%`:
sessions, certificates and copies of server files are in it, and what is made in a folder like `C:\Tools` can be read and changed by every user of the PC. A folder that is there already, one on a stick and one on a server keep the rights they have. One that has settings but cannot be written to is still read while `%APPDATA%` has none (a list alone in it does not count): the Settings page says why nothing can be saved,
and the move from it copies the files to `%APPDATA%` and leaves them where they are.

**The move** from one place to the other (`AppFolders.MoveTo`, for the Settings page) copies every file, compares it, and only then takes the old one away. A note in the folder they go to
(`settings-move.json`) says how far it is. The app can end at any moment: the next start goes back while the note does not say that all are there, and finishes from then on.
Files that were to go get their names again when the folder they went to is gone, those in `%APPDATA%` only while there are no sessions or settings anywhere else.
When a file cannot be copied or taken away, all is as it was, and the message says why (`nothing was moved · <reason>`). It is refused while another copy of the app uses either place, or an older version runs (`close the other GlitchPipe first`):
each copy holds an event of Windows named after its settings folder, and an older version has its running mark. A second login on the same PC is seen; the exe run on another PC from the same share is not: a session that it saves after the move starts a new set beside the exe. A file that is a link to elsewhere is not moved; the message names it.
When the other place has settings already, either those or these stay in use, as the user says. The others go to `GlitchPipe before <yyyy-MM-dd>` beside their place (with a number when there is one): nothing that the user made is deleted.

**An older version's folders** (`OldFolders`, to be taken out in a later version). `%APPDATA%\ssh` is renamed to `%APPDATA%\GlitchPipe`, and a link (a junction) at the old name leads an older version to the same files;
both lock a file under its old name, so neither loses the other's change. A start makes a missing link again; the move to the exe's folder removes it. Where no link can be made (`%APPDATA%` on a server) or a file is held, nothing is renamed and the old folder
stays in use; a held one is tried again at the next start. With settings in both, the new folder counts and the old one stays as it is. Window places and last tabs were in it: the first start of each copy of the exe copies them to the folder of this PC, so that an older version keeps its own.
From `%LOCALAPPDATA%\ssh` come the unsent edits on its list, whose copies stay where they are (they are on both lists until the user was told, as an older version that comes back deletes old copies that are not on its own), this copy's own crash reports and marks and those that name none. What an older version that runs has open stays its own. Once none runs, the old downloads go, copies of server files
after a week, and the folder when it is empty. The same goes for reports and unsent edits in `%LOCALAPPDATA%\GlitchPipe` when the folder beside the exe is the one of this PC, but the downloads there stay.

With `SSH_SETTINGS` and `SSH_SESSIONS` set (every test) none of this is done and no folder is looked at; with one of them, the folders are looked for but nothing is taken over or moved.
`SSH_FOLDERS` puts a folder of a trial in the place of `%APPDATA%` and `%LOCALAPPDATA%`, and all of this happens there.

## 5. Settings

### 5.1 The dialog

`Settings…` in the drawer's `⋯` menu closes the drawer and opens the
**Settings dialog**: the same modal
window as the connection form (3.1), 164 wider than it — a 152 px category
list and a 12 px gap, then the form's 144 + 500 grid — with its styles; the
main window takes no input while it is open. The categories are **Appearance**
(interface font, terminal font and size, tab title, drawer, colours and their
swatches, tab font and width, cursor shape and blink), **Terminal** (`copy and paste`,
`scrollback`, `bell` — the bell, its tone's pitch and length, and `Play`,
which sounds the typed values without saving them — `highlight` and `logs`),
**Connections**
(`defaults`, `reconnect` — `reconnect automatically` and, under it, the retry
delays and the give-up time — `wake`, `ssh:// links` (3.17), `agent forwarding` — the master switch
and the option to ask before each forwarded signature — and `agent keys`
(3.10)), **Files** (the editor and the viewer), **Startup** (the sessions that
connect at startup, in their order; reopening the tabs; the update checks; the settings folder), **Keyboard** (every command's key) and
**Commands** (the saved commands); only the chosen page shows. Each section is
a card with its name on top (SCREENS.md 7.5). The first open in a run shows
Appearance; later opens show the page showing when Settings last closed (this
run only, never saved). Settings keeps its window and page after it closes,
hidden (only the first open builds them, about 400 ms); each open fills every
value from the saved settings again and clears any message left from before, so
a cancelled edit never shows. The dialog keeps one size, the tallest form
page's (or as tall as the window allows, if less), whichever page shows; a page
scrolls only when it is itself taller than that, so a short page never scrolls
through empty room, and a page is shown from its top; the Keyboard page is a
list as tall as that, which scrolls. `Ctrl+Tab` and `Ctrl+Shift+Tab` move to the
next and previous page, wrapping; a Save with a refused value selects that
value's page, focuses its field and shows the message.

### 5.2 Keyboard

**Keyboard:** every command that has a key, and the tab menu's commands that
have none by default, under `everywhere` (the window's
keys: they work in a terminal, the file tab and the drawer, and win over a
place's own key), `sessions drawer`, `file tab`, `find bar` and `paste box`:

<!-- keys: tools/print-keys.ps1 -->
| Place | Commands (setting name, default) |
|---|---|
| everywhere | sessions (`sessions`, Shift+Tab), search commands (`searchCommands`, Ctrl+Shift+P), go to tab (list) (`tabList`, Ctrl+Shift+A), new tab (`newTab`, Ctrl+Shift+T), new window (`newWindow`, Ctrl+Shift+N), close tab (`closeTab`, Ctrl+Shift+W), reopen closed (`reopenClosed`, Ctrl+Shift+Z), duplicate tab (`duplicateTab`, Ctrl+Shift+D), next tab (`nextTab`, Ctrl+Tab), previous tab (`previousTab`, Ctrl+Shift+Tab), go to tab 1–9 (`goToTab`, Alt with a digit), move tab left (`moveTabLeft`, Ctrl+Shift+PageUp), move tab right (`moveTabRight`, Ctrl+Shift+PageDown), focus group (arrows) (`focusGroup`, Ctrl+Alt with the arrows), move tab to group (arrows) (`moveTabToGroup`, Ctrl+Alt+Shift with the arrows), find (`find`, Ctrl+Shift+F), scroll page up (`scrollPageUp`, Shift+PageUp), scroll page down (`scrollPageDown`, Shift+PageDown), copy (`copy`, Ctrl+Shift+C), paste (`paste`, Ctrl+Shift+V), second paste (`pasteAlso`, Shift+Insert), zoom in (`zoomIn`, Ctrl+Plus), zoom in, numpad (`zoomInNumpad`, Ctrl+Add), zoom out (`zoomOut`, Ctrl+Minus), zoom out, numpad (`zoomOutNumpad`, Ctrl+Subtract), zoom back (`zoomReset`, Ctrl+0), select all (`selectAll`, no key), mark text (`markText`, Ctrl+Shift+M), forwards (`forwards`, no key), files (sftp) (`files`, no key), log to file (`logToFile`, no key), reset screen (`resetTerminal`, no key), edit session (`editSession`, no key), send to all tabs (`inputToAllTabs`, no key), join all tabs (`joinAllTabs`, no key), arrange tabs (`arrangeTabs`, no key), settings (`settings`, no key), full screen (`fullScreen`, no key), send command (`sendCommand`, no key) |
| sessions drawer | filter (`drawerFilter`, Ctrl+F), edit or rename (`drawerEdit`, F2), delete (`drawerDelete`, Delete) |
| file tab | rename (`fileRename`, F2), view (`fileView`, F3), edit (`fileEdit`, F4), copy (`fileCopy`, F5), move (`fileMove`, F6), new folder (`fileNewFolder`, F7), delete (`fileDelete`, F8), read again (`fileReload`, Ctrl+R), mark a row (`fileMark`, Insert), other pane (`fileOtherPane`, Tab), to the panes (`filePanes`, Ctrl+Up), to command line (`fileCommandLine`, Ctrl+Down), left pane's drives (`fileLeftSide`, Alt+F1), right pane's drives (`fileRightSide`, Alt+F2), swap the sides (`fileSwapSides`, Ctrl+U), same folder in both (`fileSameFolder`, Alt+I), folder back (`fileBack`, Alt+Left), folder forward (`fileForward`, Alt+Right), mark by pattern (`fileMarkPattern`, Add), unmark by pattern (`fileUnmarkPattern`, Subtract), turn the marks around (`fileInvertMarks`, Multiply), mark, count a folder (`fileFolderSize`, Space), copy name (`fileCopyName`, Alt+C), copy path (`fileCopyPath`, Alt+P), name to command line (`fileNameToLine`, Ctrl+Enter), new file (`fileNewFile`, Shift+F4), filter the list (`fileFilter`, Ctrl+S), favourite folders (`fileFavourites`, Ctrl+D), compare the panes (`fileCompare`, Shift+F2), permissions (`filePermissions`, Alt+Enter), search for files (`fileSearch`, Alt+F7), synchronise the panes (`fileSynchronise`, no key), open terminal here (`fileOpenTerminal`, Alt+T) |
| find bar | find next (`findNext`, Enter), find previous (`findPrevious`, Shift+Enter) |
| paste box | paste it (`pasteBoxPaste`, Ctrl+Enter) |
<!-- /keys -->

Shift may be added to `zoomIn`; with Ctrl+0 the number pad's 0 resets too;
Add, Subtract and Multiply are the number pad's `+`, `-` and `*`.

Each row is on the form grid: the label, then the key in a box across the
value column and, inside the box on a changed row, `↺` (tooltip
`back to <default>`), which puts the default back. A click or Tab into a box
waits for a key, saying `press the new key` in it: the next press with its
modifiers is the command's key; Tab, Escape and Enter alone keep their work,
and a modifier alone waits (so Shift+Tab and Ctrl+Tab are keys there, not a
move back or to the next page). Go to tab takes the modifiers of a press with a
digit (Alt+5 sets `Alt`), shown `Alt+1…9`; a press without a digit says
`go to tab 1–9: press its keys with a digit, as Alt+5`. Focus group and move
tab to group take the modifiers of a press with an arrow the same way
(Ctrl+Shift+Left sets `Ctrl+Shift`), shown `Ctrl+Shift+arrows`; another press
says `<label>: press its keys with an arrow, as Ctrl+Alt+Left`. Backspace alone sets
no key, shown `none` (`Dim` when it is the default); any command may have
none, go to tab too, and a command without a key is never the app's: its key
reaches the shell. A changed row has a 6 px `Acc` dot before its box and its
key in `Acc`. `Put Back Every Key`,
under the list, puts every default back; it and `↺` write nothing until Apply
or OK, and `Defaults` puts the keys back too. Navigation keys are not on the
page and keep their meaning: Escape, Enter in forms, the arrows, Backspace,
Delete in the panes (it deletes, as F8 does; a file-tab command given Delete wins),
Home/End, the Page keys in the panes, Tab in forms and the command line's Tab,
the Menu key and `Shift+F10` (a drawer row's menu), the letters of menus and dialogs (7), typing to jump to a name,
Ctrl and Shift selecting rows, Alt+Up/Down moving a drawer row; so are the
mouse's (Ctrl+wheel, Shift+wheel, right-click paste). The tab menu's commands act on the
active tab as its menu item does, and only when that item would be enabled;
outside a form, and once per press. Their key is the app's even when the item
would be greyed, so it never reaches the shell. Find's and Copy's keys do nothing in an RDP tab, which has
neither item, also when it was an SSH tab before and still has that terminal. The two scroll keys are the
terminal's own: they act there and in its find bar, and go to the program while it
has the alternate screen (6). In a pane and in a text field Shift with a Page key
still marks.

The rules, checked at each press, first broken rule shown under the page at
once in `Bad`, its row's key in `Bad`; Apply and OK refuse while one stands
and select the Keyboard page:

- **never:** Escape, Alt+F4, Alt+Space, Backspace alone, a modifier alone —
  `<label>: <key> is never a command's key`; `none` is always allowed and
  clashes with nothing;
- **typing:** an everywhere key may not be printable without Ctrl or Alt, nor a
  key without modifiers except an F key; any other place's key may not be
  printable without Ctrl or Alt; go to tab, focus group and move tab to group
  need Ctrl or Alt —
  `<label>: needs Ctrl or Alt, or it would take typing`;
- **AltGr:** Windows takes AltGr for Ctrl+Alt, so a press with Ctrl+Alt that types a
  character on the keyboard layout in use, a dead key's too, is not taken: the row
  keeps the key it had and the line says `<label>: Ctrl+Alt+2 types @ on this keyboard`
  (go to tab: any of its nine digits). Asked only at the press: a key that is saved
  already goes on working;
- **no clash:** two commands of one place may not share a key, and an
  everywhere key may not be any place's (go to tab's modifiers clash with any
  key of those modifiers and a digit, those of focus group and move tab to group
  with any of them and an arrow); the drawer and the file tab may share
  (F2) — `<label>: <key> is already <other label>`, with ` in the file tab`
  (or the other's place) when it is another place's.

Every place that names a key names the current one: the drawer button's and
`+`'s tooltips, the tab menu's shortcut texts, the drawer's row menus, the
file tab's key row (`<key> Copy`) and its row menu. A command with no key shows
nothing there: `saved sessions`, `Copy`, a menu item without shortcut text. A
key moved away from reaches the shell again.

### 5.3 Startup and the settings folder

**Startup:** `connect at startup` lists the startup sessions in the order their
tabs open (left to right; the active one has the keyboard, the last if none is
chosen), each as its name or `folder / name` with an `active` mark on the
chosen row (the last row in `Dim` when none is chosen), with `Up`, `Down`,
`Make Active` and `Remove` under it for the selected row and an `add` row
(`Add`) for a saved session not in the list, appended at the end. `Make Active`
marks the selected row, `Remove` on it clears the choice, and Up/Down move the
mark with its row. Apply or OK writes the list to `sessions.json` only when it
changed (`startupOrder` 1, 2, 3 … on the named sessions; `startupActive` on
the chosen one; every other session is off with no place, and the file's own
order is kept). `Cancel`, Escape and × write nothing, and `Defaults` leaves the
list alone. A sessions file that does not load says why in the list's place and
writes no sessions.

**The settings folder**, the last card of the Startup page, has one box, `settings follow me to other PCs (%APPDATA%)`.
Unticked, the settings are in the folder `GlitchPipe` beside the exe; ticked, in `%APPDATA%\GlitchPipe`, which a company may
copy from PC to PC. They are never in both for one copy of the app (what belongs to them, and where a start finds them: 4.6, 4.7).

- The line under the box says where they are: `now: <folder> · updates and other large files always stay there`, or
  `· … stay in <folder>` when they are in `%APPDATA%`. Where they cannot be saved beside the exe, the line says why instead, and the ticked box is greyed. `Defaults` leaves the box alone.
- Apply or OK with the box changed moves the settings first, once every value on the page is found good, and writes the
  page's changes after that, so they are in the settings that are then in use. A list or a forward that is still on its way into its
  file is written before the move. When the move is refused, nothing is moved and nothing on the page is saved: the
  message line says why, and the box stays as it was set, to try again.
- When the other folder holds settings already, Settings steps aside and the question card asks: `There are settings in
  both places · which ones do you want?`, with a row for each place: when they were changed last, how many sessions they
  hold (or `sessions cannot be read`), `nothing saved yet` for a place in use that has no file yet, the year in a change when it is not this one, and `newer` at the newer ones (at the ones in use when both are as old). `Use the Newer Ones` and `Use the Older
  Ones` go on with the Apply or OK; the others are kept in the folder `GlitchPipe before <date>` beside theirs. `Cancel`, the default, and Escape bring Settings back with the
  box as it was and the page's other changes still there. While it is asked, `Settings…` brings the card's window forward.
- When the other folder's settings are taken, they are in force at once in every window, as those of an imported profile are
  (4.3): theme, fonts, keys, sessions, layouts and favourites; open tabs stay. Only what was changed on the page goes over
  them; the startup list does not, as it was made of the sessions that are put away. What of them could not be read is said as at a start (below).

### 5.4 `settings.json`

The settings are written to `settings.json` in the settings folder (4.7):

| Setting | Default | Rule |
|---|---|---|
| `interfaceFont` | Cascadia Mono | one installed monospace family; Theme.xaml's fallbacks stay behind it |
| `terminalFont`, `terminalFontSize` | Cascadia Mono, 10 | a monospace family; 6–36 pt |
| `tabTitle` | `name` | what a tab pill says: `userAtHost`, `userAtName`, `name` (the saved session's name, as SecureCRT), `host` or `nameShellTitle` (combo `name, shell title`: the name, then the title the shell sets, `web-01 · ~/app`; 7, Tab pills); a tab with no saved session (a target typed into the form) shows the host in the name modes; a local tab always shows its program's name (3.15) |
| `drawerPlacement` | `group` | where a new tab's launcher drawer (`+`, `Ctrl+Shift+T`) opens relative to the keyboard tab group; every other opening, the drawer button's among them, is the full-height drawer, with no mark (the user): `group` (combo `in the tab group`) at the group's content rectangle, sliding in from the group's left edge; `plus` (combo `under the +`) under the keyboard group's `+`, sized to its list with its list scrolling inside so the launch card, filter and buttons stay in view, no slide; `window` (combo `full height, marked`): the full-height drawer, and while it is open the keyboard group's content rectangle is marked with the drop-landing look; in every mode the drawer is never past the content area's right edge (its left moves left to keep it on screen, over a neighbour group if it must); with one group `group` and `window` fill the content area (and `window` draws no mark) and `plus` still hangs under the `+`; measured from the keyboard group at the moment the launcher opens; an unknown value reads as `group` and the rest of the file is kept |
| `tabFont`, `tabFontWidth` | Segoe UI, `normal` (Windows Terminal's tab font) | the tab titles' font: any installed family, not only monospace, so a narrow one fits more of each title; width `normal`, `semiCondensed` or `condensed`, where the family has it: in Settings the width choice is greyed, keeping its value, with the note `this font has one width` when the chosen family has only one (most do; Bahnschrift has three), since WPF does not narrow a font that has no narrow face (the user). A font is a family name of at most 100 characters: `\`, `/`, `:` (so URI schemes too) and `,` are refused as `font must be a font family name` |
| `cursorShape` | `block` | the terminal cursor: `block`, `underline` or `bar`; an unknown value reads as `block` and the rest of the file is kept; a program's cursor reset (DECSCUSR 0, ESC [ 0 q or ESC [ q) or full reset (ESC c, as `reset` sends) brings back this cursor and its blink, not the terminal's built-in default |
| `cursorBlink` | true | whether the cursor blinks; Windows' animation effects off always means steady |
| `theme` | `dark` | the app's own colours: `dark`, `light` or `windows` (as Windows' app mode, `AppsUseLightTheme`, following it live), edited as the `theme` row on the Appearance page, shown as `dark`, `light`, `as Windows`; a change repaints every open window on Save, with no restart; while Windows' high contrast is on the app takes Windows' colours whatever this says (8), and the row and `dark shade` are greyed, keeping their values, with the note `high contrast is on in Windows: the app uses its colours`, all following a change while Settings is open; the terminal keeps its own colours (`colorScheme`) in every theme; an unknown value reads as `dark` and the rest of the file is kept |
| `windowColours` | `blueGrey` | the dark theme's background (`Bg`, `Panel`, `Line`, and the drawer's folder bars), edited as the `dark shade` row on the Appearance page: `grey`, `blueGrey` or `darkBlue`, shown as `grey`, `blue-grey` and `dark blue`; a change repaints every open window on Save, with no restart; greyed, keeping its value, while `theme` is `light`; the terminal keeps its own colours (`colorScheme`); an unknown value reads as `blueGrey` and the rest of the file is kept |
| `colorScheme` | xterm | the terminal's palette: `xterm`, `campbell`, `oneHalfDark`, `solarizedDark`, `tango` or `light` (black on white), shown as display names, each with its background and colours beside it (3.3), and a 16-colour strip under the `terminal colours` row; a session can have its own (3.3); a change repaints every other open terminal; an unknown value reads as `xterm` and the rest of the file is kept |
| `bell` | flash | what a bell from the remote does: `off`, `flash`, `beep` or `flashAndBeep`, shown as `off`, `flash`, `beep`, `flash and beep`; a BEL that ends a title, link or DCS string never rings; an unknown value reads as `flash` and the rest of the file is kept |
| `bellToneHertz` | 800 | the pitch of the bell's tone, 200–4000 Hz |
| `bellToneMilliseconds` | 120 | its length, 20–1000 ms; a bell rings at most once per 500 ms or once per tone, whichever is longer |
| `logFolder` | (empty) | where session logs are written; empty is `Documents\GlitchPipe logs`, made at the first log; a wrong-typed value reads as empty and the rest of the file is kept; `~` and `%VAR%` are filled in; a character Windows cannot use is refused on save, and so is a path that is then not whole: `log folder: give the whole path, such as D:\logs` |
| `logTimestamps` | false | whether each log line starts with the time its first character arrived |
| `logKeepDays` | 0 | 0–3650; logs older than this many days are moved to the Recycle Bin when the app starts and when a log starts; 0 keeps them all; only `.log` files whose first line (within its first 8 KiB) is the app's own log header, and only in a folder on a local fixed disk: elsewhere (a network share, a removable disk) there is no Recycle Bin, so nothing is removed |
| `reopenTabs` | false | reopen the tabs recorded in `tabs.json` after the startup sessions (3.6); the file is kept either way |
| `keys` | (empty) | the Keyboard page's changed keys only, setting name → key, e.g. `{ "closeTab": "Ctrl+Shift+Q" }`, so a default changed later still reaches everyone who did not change it; a key is written `Ctrl+Alt+Shift+Key` in that order (a digit as `1`, `Plus` and `Minus` for the main row's, `Enter`, `PageUp`/`PageDown`, `Backspace`, else WPF's key name; go to tab's, focus group's and move tab to group's are modifiers only, as `Alt`; `none` is no key); an unknown name or an unreadable key is dropped, a default that meets a changed key gives way: its command has no key until it is given one, so a new version's default never takes a key you chose; a changed key that breaks a rule by itself, or meets another changed key, goes back to its default (of two, the one higher on the page); the other changed keys stay, and the rest of the file loads; a refused key on save says `keys: <the page's message>` |
| `keepAliveSeconds` | 30 | 0–3600, 0 off |
| `compression` | false | |
| `reconnectAutomatically` | true | retry a lost SSH connection on its own (3.7); off leaves it waiting for `r` or `Reconnect` |
| `reconnectDelaysSeconds` | `[5, 15, 30, 60]` | the delays between the attempts, in seconds: 1 to 10 whole numbers of 1–3600, the last repeating; read with or without spaces; a bad list reads as the default and the rest of the file is kept |
| `reconnectGiveUpMinutes` | 10 | minutes before a lost connection stops retrying, 0–1440, 0 never; a bad value reads as 10 and the rest of the file is kept |
| `wakeProgram` | (empty) | a program that wakes a host (gowake); it gets `-mac`, `-check-host`, `-check-port` and `-skip-check`; empty sends the packet on this network |
| `localProgram` | (empty) | the local program (3.15), edited in the drawer's `local program` box: a command line, 0–1024 characters without control characters (`local program must be 0–1024 characters and contain no control characters`); empty is `pwsh.exe`, else `powershell.exe`, else `cmd.exe`; `%VAR%` is expanded |
| `localFont` | (empty) | a local tab's terminal font (3.15), edited in the `local program` box: one monospace family; empty is `terminalFont` |
| `localFontSize` | 0 | a local tab's font size in points, 6–36 (`font size must be 6–36`); 0 is `terminalFontSize` |
| `editor` | (empty) | the program a server file opens in with `F4 Edit`; empty opens it in Windows' app for its type, and in Notepad when there is none; a type Windows would run, a script for an interpreter (`.sh`, `.py`, `.jar`, `.ps1`, …) or one that connects or installs something (`.rdp`, `.msix`, …) is edited (its `edit` action, else Notepad), never run, and a web page, `.svg` or `.xml` that would open in a browser opens in Notepad (7.1) |
| `viewer` | (empty) | the program a file opens in with `F3 View`; empty shows it in the app's own viewer (7.1) |
| `wordDelimiters` | SecureCRT's: every printable ASCII character but letters, digits and `_` | at most 100 printable characters; whitespace always ends a word |
| `highlightKeywords` | false | colour the keywords in every terminal's output (6); the `highlight` card on the Terminal page |
| `highlightRed`, `highlightYellow`, `highlightGreen`, `highlightCyan` | `error failed fatal`, `warning timeout`, empty, empty | words per colour, split by spaces: whole words (case ignored) or `/…/` regexes; a regex .NET cannot parse is refused on save as `highlight <colour>: /<pattern>/ is not a valid regex (<message>)`, and one the terminal's own library (ICU) cannot, with highlighting on, as `highlight <colour>: /<pattern>/ is not a regex the terminal can read`; a bad line in the file reads as its default and the rest of the file is kept |
| `clickDriftPixels` | 5 | pixels the pointer may move between a press and its release, or a double-click's two presses, and still count as a click; 0–50 |
| `rightClickPastes` | true | a plain right-click pastes (`Shift`+right-click always does) when nothing is selected; off means only `Shift`+right-click does; a press on marked text clears the mark, and pastes only when something newer is on the clipboard (6.5) |
| `editMultiLinePaste` | true | a paste with a line break, of under 10,000 lines and at most 1 MiB, opens the paste box first (6) |
| `pasteBlocksDirectly` | false | with `editMultiLinePaste` on: no paste box where the program takes a paste as one block (6) |
| `serverSetsClipboard` | true | a program on the server may set the clipboard with OSC 52, as in Windows Terminal (how tmux and vim copy to this PC); off cancels the sequence and the status line says ` · clipboard write blocked` (6) |
| `scrollbackLines` | 10,000 | history lines for terminals created after saving; 1,000–32,000 (the control keeps 32,767 rows including the visible ones), open tabs keep theirs; a stored larger value loads as 32,000 |
| `scrollToBottomOnInput` | true | a typed key or a paste jumps to the bottom; applies to every tab at once |
| `agentForwarding`, `askBeforeAgentSigns` | false, false | the master switch for agent forwarding, and the question before each forwarded signature (3.10) |
| `checkForUpdates` | true | check for a newer signed release when the app starts (Updates) |
| `updateInterval` | `day` | how often to check while it runs: `hour`, `halfDay`, `day`, `week` or `never`; a file or a profile without it, from before it was a setting, reads as `never` when its `checkForUpdates` is false |
| `commands`, `renames` | (empty) | the saved commands (4.1) and what the rename window keeps (7.1) |
| `neverOfferSave` | (empty) | the targets whose password save offer got Never (2.4) |

A value in `settings.json` that cannot be read (a wrong type, half a character) or breaks its
rule (a number outside its range) is that setting's default, and the rest of
the file is kept (a `scrollbackLines` above the cap is the one exception: it
loads as the cap, and nothing is said). A file that is not a JSON object, is
over 256 KiB or cannot be opened means the defaults for every setting; a file
that cannot be opened (another program holds it at logon) is first waited for
(4.6). Either way the start shows one
notice with `Open Folder`, at every start until a save from Settings rewrites
the file (a file that could not be opened is never rewritten in that run), and
copies the file to `settings.json.bad` beside it (replacing an older one): `settings.json: terminalFontSize not read ·
its default is in use · the file is kept as settings.json.bad`; with several,
`settings.json: terminalFontSize, keepAliveSeconds not read · their defaults
are in use · …` (the unreadable ones first, in the file's order); for the whole
file, `settings.json could not be read · the defaults are in use · …`, and for
a file that could not be opened `settings.json could not be read · the defaults
are in use and the file is not overwritten this run · …`. When the copy fails,
the ` · the file is kept as …` clause is left out and the file is not
overwritten in that run either. An unknown word in a
choice setting reads as that setting's default and keeps the rest of the file,
as its row says, with no notice.

A save writes into the file as it is on disk: only the settings this save
changed, so two builds running side by side (7) keep each other's changes, and
names this build does not know stay (not when one holds half a character: then the
file is written whole, and the old one is in `.bad`). A setting missing in the file is added,
and one this build could not read at its start is written with the value in
use. A file that is not a settings object, or that gives a name twice, is
written whole, and the old one is in `.bad`; when it cannot be kept there, the save is refused. The open window keeps its own values until its next start.

A save that would make the file larger than its 256 KiB is refused, since the next start would read none of it:
`settings could not be saved: the settings would be larger than settings.json can be`. The file and the settings in use stay.

A save from Settings while the file could not be opened does not rewrite it:
the new settings apply in memory (`Current`, so the tabs follow them), the
Startup page's order is still written to `sessions.json`, and the Settings
message line says `settings.json is not overwritten this run · these settings
last until the app closes`; `Apply` stays open to show it and `OK` closes. The
save offer's Never is kept in memory the same way.

The window's normal bounds and maximized state live in
`window.json` in the folder of this PC (4.7), not in `settings.json`: they are state, not a
choice. Every kept place is in DIP at the system DPI and every kept size in DIP of the monitor the window is on, so with
monitors of different scaling it comes back on the same pixels, and as large as before when a scaling was changed meanwhile.
A maximised window that is minimised counts as maximised. They are written on close through `SafeFile` and read at start; a
rectangle mostly off every monitor falls back to the centred 1280 × 840
default on the primary work area, maximised if it was, and a size below 900 × 520 is raised to it.
A rectangle bigger than the work area of the monitor it is mostly on is shrunk
to fit it (not below 900 × 520) and kept inside it, and the default is shrunk
the same way on a smaller primary work area (a 1280 × 752 desktop, 1920 × 1200
at 150%, once opened the window past the screen's bottom). A missing or bad file means the default, and one that another program holds is not written over; a field that this version does not know stays in the file; `--size` still wins. The test seam is
`SSH_WINDOW`.

### 5.5 Opening it, and Apply

The Settings dialog's page, import sheet and export sheet are created on first
open; the drawer stays eager. A new tab's font field carries the default and the
current family only; the installed monospace list fills on the dropdown's
first open.

`Apply` validates, writes and applies at once: the interface font through the
dynamic `Mono` resource, the terminal default to every tab without its own,
the tab title and tab font to every tab (`TabFont`, `TabFontStretch`), copy and
paste to every tab, the keepalive and compression defaults to the
next connection. `Apply` stays open; `OK` does the same and closes the dialog.
`Defaults` fills the built-in values without writing them; Apply or OK then
saves them. The saved commands stay as they stand in their box: they are the user's own work. `Cancel`, Escape and the dialog's × close it without saving, as does
closing the main window; a click in the main window cannot, since the modal
disables it. The keyboard starts on the first field of the page that shows (on the
Keyboard page on the list itself, as a box there would take the next press) and
goes back to the active terminal when the dialog closes. A missing file means
the defaults; a bad one, as above.

## 6. Terminal

### 6.1 Colours and highlighting

- **Colours:** the session's `terminal colours` (3.3), else the `colorScheme` setting,
  pick the palette (`ColorSchemes`, never design tokens), **xterm by default**; a change
  repaints every open terminal it is for, the file tab's command line included. The padding around a
  terminal has the scheme's background, so no frame of another colour shows
  around it. The selection is `#264F78` in the dark schemes. xterm: background
  `#000000`, foreground `#E5E5E5`.

  | ANSI | normal | bright |
  |---|---|---|
  | black | `#000000` | `#7F7F7F` |
  | red | `#CD0000` | `#FF0000` |
  | green | `#00CD00` | `#00FF00` |
  | yellow | `#CDCD00` | `#FFFF00` |
  | blue | `#0000EE` | `#5C5CFF` |
  | magenta | `#CD00CD` | `#FF00FF` |
  | cyan | `#00CDCD` | `#00FFFF` |
  | white | `#E5E5E5` | `#FFFFFF` |

  Light, the one light scheme: background `#FFFFFF`, foreground `#14171C`, selection
  `#CFE0FC`; each of its colours is at least 4.6 : 1 against the background as text.

  | ANSI | normal | bright |
  |---|---|---|
  | black | `#000000` | `#55606C` |
  | red | `#DC2D39` | `#AE0E1E` |
  | green | `#138635` | `#086426` |
  | yellow | `#8F7000` | `#A86400` |
  | blue | `#0C6BE8` | `#054EC4` |
  | magenta | `#B53FC7` | `#8D22A2` |
  | cyan | `#078093` | `#025F72` |
  | white | `#6C757F` | `#0B0D11` |

  Colours 16–255 are the xterm cube and grey ramp; 24-bit colour passes
  through exactly. A program may change the colours (OSC 4, 10, 11, 12): they are
  the scheme's again when it resets them, when its connection ends, and after a
  change of scheme.
- **Keyword highlighting:** when `highlightKeywords` is on, the four lines
  (`highlightRed`, `highlightYellow`, `highlightGreen`, `highlightCyan`)
  colour their words, in the terminal's scheme's bright red, yellow, green and cyan (the normal ones in Solarized
  Dark, whose bright ones are mostly greys, and in Light, whose bright ones are its darker ones), in every SSH and local tab as output is drawn
  (`FkshhSetKeywords`): whole words, case ignored, or `/…/` ICU regexes,
  coloured within 100 ms while output streams. A regex that needs more than 64 ms
  for one look at the screen is left out until the keywords change, and a
  line under the four fields says `highlight <colour>: /…/ is too slow and is left out` for one
  that is slow on Settings' own sample text (a regex can be slow only on what a
  terminal shows, and is left out there without a word). Drawn by the control, so copy, Log to File and Find see the
  server's text unchanged; a plain hit wins over an overlapping regex hit. Off
  by default, with the starter words `error failed fatal` (red) and
  `warning timeout` (yellow).

### 6.2 Keys, Find and scrolling

- **Keys:** every key goes to the remote, `Esc` (which also takes the mark off
  marked text), `Ctrl+C` and `Alt+…` included, except the app's own, the Keyboard page's everywhere keys (5):
  copy and paste below, find (`Ctrl+Shift+F`), the tab keys (7), new window
  (`Ctrl+Shift+N`), zoom, scrolling by a page (`Shift+PageUp`, `Shift+PageDown`, below) and the drawer's key (`Shift+Tab` by default, 4.2), which opens and
  closes the drawer from a terminal too, so with the default Shift+Tab never
  reaches the remote as `CSI Z`. A default moved away from reaches the remote
  again.
- **Find:** `Ctrl+Shift+F` or the tab menu's `Find…` opens a bar in the
  active tab's status row: a field, `Aa`, `^$`, `↑`/`↓`, a count (`1 of 3` /
  `no match`) and `×`. Text that is marked in the terminal, on one line, is put in the
  field, without the blanks at its end; several lines leave the field as it was.
  Typing searches after 150 ms of quiet, highlighting
  every match and scrolling the current one into view. `Aa` matches case:
  off finds any case, on only the exact case; Alt+C toggles it while the bar
  has the keyboard, it searches again at once, and the choice stays for that
  tab. `^$` (Alt+R) does the same for searching with a pattern: the text is a regular expression
  (ICU's), `^` and `$` are a line's ends, blanks at a line's end do not count, and a match
  without a letter is none.
  A pattern that is not one (`50[24`) says `invalid`; one that is not through after half a second
  is given up, as output waits for it, and says `too slow`; both leave no highlight. `↑`
  goes to the next older match (`forward=false`), `↓` to the newer one, and Enter then goes on
  that way, Shift+Enter the other; the arrow of that direction looks switched on, and a tab
  begins with `↑`. A step past an end wraps, and the count is always from the newest. A step
  before the typed text was searched (within the 150 ms) searches it and stays on
  the match it finds. While the bar is open the matches follow the text: once
  nothing was printed for 100 ms, and about once a second while output does not
  pause, the terminal is searched again, so that new matches are coloured and
  counted; the view does not move and the current match stays the current one. The
  same after a resize or zoom, a reset, and when a program goes to the alternate
  screen or leaves it. When a very narrow terminal cuts rows at the top (below), the current match is
  counted from the newest, so it stays the same one. A search takes 6 to 30 ms with 10,000 lines of 80
  characters and 25 to 90 ms with 32,000, and output waits for it, so the next one
  comes at the soonest after twenty times as long. A tab that is not on screen searches when it is
  shown again. Escape or `×` calls `ClearFind` (no highlight, no
  selection) and gives the terminal the keyboard. Each row with a match has a mark on the
  terminal's scroll bar while the bar is open; the marks follow every search and a resize, and
  take no click. Alt+C, Alt+R and Escape work from any
  control in the bar; Enter and Space press a focused button, and Enter,
  Shift+Enter step the find from the field. The copy and paste keys act on the
  field while the bar has the keyboard, never on the terminal; in the paste box on
  its text. An empty field clears the
  highlights and the count. The highlights move with the text while a program
  prints, those that leave the history go; another width takes them away until the
  search that follows. A step goes on from the match shown last, whatever was printed since and
  whether text is marked or not; when that one has left the history, from the first
  that is left. Only a new word starts at the marked text. Each screen has its own
  matches: a full-screen program begins at its newest, and when it ends the match from
  before is the current one again. A click in the terminal closes the bar. The bar
  belongs to its tab: switching hides it and coming back shows its text. An
  RDP tab has no find.
- **A narrower terminal loses no history:** its lines wrap into more rows, and the
  history grows with them, past `scrollbackLines`, up to the control's 32,767 rows;
  only what does not fit there goes, the oldest first. So a tab put beside another, a
  divider dragged there and back or a few steps of zoom leave the text as it was. It
  goes back to the setting at a resize after which the text and the empty rows of the
  screen below it fit; until then it may be longer, and a full history gets longer by
  up to a screen each time the terminal goes there and back with output in between.
  The screen keeps its place at every resize: old text does not come back into it, and
  one that was cleared stays clear.
- **Scrolling by keys:** Shift+PageUp and Shift+PageDown (`Scroll Page Up` and
  `Scroll Page Down` in the tab menu's `Terminal ▸`; 5) move the view over the
  history by the terminal's height, repeating while held, also after the
  connection has ended. On the alternate screen (vim, less), which has no history,
  the keys go to the program and the two items are greyed.

### 6.3 Reset, and what a program left switched on

- **Reset Screen and Scrollback:** in the window's tab menu, for an SSH or local
  terminal. It shows `ESC c` (RIS) and `ESC [3J` (erase scrollback) through the
  same output path, under one show lock, so a reset never lands inside a chunk
  being shown. The history is empty, the character set and modes are back to
  their defaults, the cursor to the settings' one, the connection stays up, and
  nothing is sent to the server; the status line says `screen reset` for a few seconds, then what it said before. The shell
  redraws its prompt on its next output.
- **Nothing a program switched on outlives its connection.** When a connection or a
  local program ends, the terminal keeps its text, its history and the cursor's
  place, and everything else is as in a new one: the normal screen, the keys (the
  kitty keyboard protocol, application and Win32 modes), the mouse, paste and focus
  reports, insert mode, margins, origin mode, wrapping, a reversed screen, tab
  stops, character sets, macros, an open link, the scheme's colours and the
  settings' cursor. A sequence cut off in the middle swallows nothing of what
  follows, and the lines from the cursor's down are of single width and height.
  Done with escape sequences, so the app's own mode parser follows. A font a
  program has loaded into the terminal (DECDLD) stays until Reset Screen and
  Scrollback, as no sequence removes it.

### 6.4 Links, zoom and the wheel

- **Links:** `Ctrl`+click on an OSC 8 link or a plain-text URL opens it in the
  default browser; URL detection is on for every terminal. Only absolute
  `http`/`https` URIs open — `file:`, UNC, `javascript:`, `ms-*:`, `mailto:`
  and relative text do nothing. A program tracking the mouse gets every click
  except a `Ctrl`+click on a link, which opens the link; a plain click still
  starts a selection. The link under the pointer is underlined and the pointer
  becomes a hand; an OSC 8 link also shows
  `<address> · Ctrl+click to open` half a second after the pointer came onto it,
  moving or not, and the tip stays where it opened while the pointer is on that
  link in that row; on another of its rows it starts again. It never lies over
  the link's row, and none opens while a button is held. A link that cannot
  open (`file:`, `mailto:` and the rest above) is underlined but gets no hand
  and no tip. The address is the one that opens, its marks and foreign letters written
  as `%E2…`, a host's as `xn--…`; one of more than 300 characters is cut with `…`, and its host's end always stays. The underline and the tip go when the pointer leaves, a key other
  than a modifier is pressed, the view scrolls, or the tab changes. The
  detected links are found again only when the screen changed (new output, a
  scroll, also one that moves nothing, the other screen), so moving the pointer over a still screen costs
  nothing. A refused open says
  `cannot open the link` in the status line, `Bad`.
  Beside the grid (the strips below) there is no link: nothing is underlined
  and a `Ctrl`+click opens nothing, as in Windows Terminal since 1.25.3551.
  The cell under the pointer (for links, clicks and mouse reports) is the
  pointer's position divided by the renderer's own cell size in pixels, which
  the control's `TerminalCalculateResize` gives; the strip under the last row
  and right of the last column that holds no whole cell is not spread over the
  cells.
- **Zoom:** `Ctrl` with plus or minus (numpad or main row) or `Ctrl`+wheel
  makes the font a point bigger or smaller for each press or notch, within
  6–36; `Ctrl+0` goes back to the tab's size. As in Windows Terminal: per tab, never saved, kept over
  a reconnect, and a program that takes the mouse gets `Ctrl`+wheel instead. The keys
  work in a tab whose connection has ended too. A cursor shape and colours a program has set stay.
- **Wheel:** scrolls the history by Windows' setting: that many lines a notch,
  a page with `One screen at a time`, nothing at 0. In a program that has the
  whole screen and does not take the mouse (less, man, vim) it sends that program
  arrow keys, as Windows Terminal does: one for each notch, Left and Right for a
  wheel that goes sideways; a program can turn that off (`?1007l`).
  With `Shift` it goes five times as fast: in the history, in such a program, and
  in one that takes the mouse on the whole screen (tmux, WeeChat), which gets five
  turns for each. Where a program takes the mouse beside the history, `Shift` is
  what scrolls the history, at its own speed; during a selection it changes nothing.
  They go to that tab only, never to the others under Send Input to All Tabs.
  A touchpad and a fine wheel send a notch in many small steps: arrow keys, what a
  program that takes the mouse gets, and `Ctrl`+wheel's zoom come once for each whole
  notch. What is left counts towards the next one, a turn the other way starts
  over, and several notches at once count for each. Every tab counts for itself.

### 6.5 Copy, mark and paste

- **Copy,** as SecureCRT with copy on select: the control's own selection is
  used, with the app's `wordDelimiters` set on every new terminal and on every
  open one when the setting changes. A double-click (with or without Shift)
  leaves the word visually selected; a double-click drag extends it word by
  word; a third click selects the line. The second and third press count where the
  first was, so a pointer that moves within `clickDriftPixels` still selects. A
  single Shift+click sends the
  control two click pairs, and Shift counts for the whole gesture, also when it is let go first;
  one that a program saw begin stays the program's when Shift comes later. For
  every button, whoever got its press gets its release: a Shift+right-click
  pastes also when Shift is let go first, and a program that stops or starts
  taking the mouse in between gets no half of a click. A release that never came
  here is told to the program when the mouse goes to another window, or with the next
  move that has no button down.
  A drag marks from the letter it began on, to the left too, up to the cell edge nearest
  to the pointer, as in Windows Terminal: half a letter is enough. Dragged out and back, it
  is a click after all and the mark goes. It
  may leave the terminal: the mark follows to the edge, and letting go outside copies as inside. The release of a double-click or drag copies
  through `FkshhGetSelection`, which does **not** clear the selection, so it
  stays on screen; a press whose release drifted no more than
  `clickDriftPixels` (5 by default) is a click: it marks and copies nothing; a press
  that follows a drag is a new click even inside the double-click interval
  (only a press after a click can be a double-click's second); `Ctrl+Shift+C`
  does the same, also in a tab whose connection has ended. A right press while the
  marked text is still on screen reads it once more, puts it on the clipboard and
  then clears the marker (upstream's `TerminalGetSelection`): the marker's
  disappearance confirms the copy, and that press does not paste. The next right
  press pastes. When something else was copied since the marked text was, in another
  program, another tab or by the server, the clipboard keeps it: the press clears
  the marker and pastes, as with nothing marked. Text that was marked but never copied
  (Mark Text, Select All) is always copied. While another
  program holds the clipboard the app tries for a quarter of a second; then nothing
  is copied, the marker stays and the status line says `another program holds the
  clipboard · nothing was copied` in `Warn`. A plain double-click
  with mouse reporting on still goes to the program; Shift+double-click
  selects. The control's word rules, not the app's, decide what a delimiter
  run selects. A left press focuses the terminal itself (`FocusTerminal`), so a
  click always gives it the keyboard, posted or real.
- **Mark Text** (`Ctrl+Shift+M`, the tab menu; 5) marks with the keyboard, in the
  control's own mark mode, as Windows Terminal: the arrows move, by words with `Ctrl`;
  Home and End go to the ends of the row, with `Ctrl` to the ends of the text; Page Up and
  Page Down go a screen; with `Shift` they all mark, and `Ctrl+A` marks everything. It
  starts at the text that is marked, at find's current match (the find bar closes), at the
  top of a view that is scrolled back, or at the cursor; while nothing is marked its place
  is drawn as one marked letter. Enter copies as a drag does, takes the mark away and ends it
  (with nothing marked the line then says `no text was marked · nothing was copied`);
  while another program holds the clipboard it goes on. Escape or the command again ends it without a copy. Meanwhile
  nothing typed reaches the server, from an input method neither; the window's keys keep their
  work, except those the marking uses (Shift+PageUp and Shift+PageDown). The status line's place says `marking · Enter copies ·
  Escape ends · Shift+arrows mark`, and what the line said, or says by then, comes back after it.
  Output goes on and the view stays, as with any marked text. It works in a tab whose connection
  has ended, goes on when the connection ends or another tab is shown, and a program that takes the mouse changes nothing. A press of the mouse, a paste,
  opening the find bar, a new size or font, a program that goes to the alternate screen or
  leaves it, and output that pushes the marked text out of the history end it.
- **Paste:** a plain right-click and `Shift`+right-click
  (`rightClickPastes` turns the plain one off), `Ctrl+Shift+V` or `Shift+Insert`,
  with nothing selected
  (a right press on marked text clears the mark, as above), filtered (2.4) and
  bracketed when the program asked for it. When another program holds the clipboard
  the status line says `another program holds the clipboard · nothing was pasted`,
  as for a copy. Before it is sent, the app jumps
  to the bottom when `scrollToBottomOnInput` is on (the control's own snap
  covers typed keys); the seam `TerminalHost`'s `HelpText` says
  `terminal · scrolled back N` while the view is above the buffer end. A paste
  over 1 MiB or of 10,000 lines or more only asks, in the header (the paste box would take long to open with it):
  `paste 2.3 MB (41,000 lines) into <tab title>?`, action `Paste`, Cancel
  focused. One over 8 MiB, the most that can wait to be sent (below), is not asked
  about: the status line says `too big to paste · 8 MB at most`. Smaller text with a line break first opens the **paste box** (unless `editMultiLinePaste` is off, or
  `pasteBlocksDirectly` is on and the program asked for bracketed paste, so that no line runs by itself; while the tab sends to all tabs,
  every tab that receives must have asked. tmux always asks, also for a program in it that did not): a popup with the
  text to edit titled `paste N lines · Enter pastes · click the text to edit`,
  `Paste` pre-selected and `Cancel`; Enter pastes, Escape cancels, and in the
  text Enter adds a line and `Ctrl+Enter` pastes. Ctrl+Z takes back what was edited
  since the box opened, never what an earlier paste had in it. A click in the terminal,
  another tab or the window losing focus cancels it too. It is a popup, so it
  can sit over the native terminal. When the connection is gone by the time the box or
  the size question is answered, nothing is pasted and the status line says `not
  connected · nothing was pasted`; the box stays open with its text.

### 6.6 What a program may do

- **Macros and repeats have a limit:** a program may define macros and repeat
  a letter, as in Windows Terminal, but one read of the server's output prints
  at most 262,144 characters of macro text and 4 million repeated letters,
  copies, fills or changes at most 2 million rows, draws at most 400 million
  pixels of images and gets at most 262,144 characters of answers; what goes over
  is left out. One frame draws at most 32 characters of a cell, and 65,536 in all
  beyond the fourth of their cells; the text itself keeps them all. No program in use comes near it.
  So one read, whatever it holds, keeps the window waiting for about a second at
  most, on a very large page; only a page full of letters from many scripts, each
  with accents, takes longer to draw (1.4 s at 300 × 100, 4 s at 500 × 150).
- **The server may set the clipboard** (OSC 52), as in Windows Terminal: it
  is how tmux and vim copy to this PC. With Settings' `let the server set the
  clipboard` (`serverSetsClipboard`) off it may not: the app follows the
  server's output as the control's parser does (`ClipboardGuard`) and puts CAN
  in place of the `;` that makes a sequence an OSC 52, so the control cancels
  it; the rest of that sequence is dropped. A macro could carry an OSC 52 past
  this, so its definition (`DCS … ! z`) and its call (`CSI … * z`) are cancelled
  the same way, without the warning. C1 controls (U+0080 to U+009F) are left out:
  the control ignores them unless a program turned them on, and the app cannot
  tell. Every other character reaches the control as it came. After a cancelled
  OSC 52 the status line warns ` · clipboard write blocked` until the next
  connection or until the setting is turned on again. A new connection starts
  the guard over, so a connection that broke mid-sequence does not swallow the
  next one's first lines; it does so before the first output is read, from
  where on the terminal's answers and the keys go to the server.
  The window's own thread puts the text on the clipboard, after the read that
  held it, so a program that sets it never holds up the window. Once it is there the
  status line of that tab says `clipboard set by the server` in passing (below), each time:
  never for text that was refused or that another program kept off the clipboard, for the
  user's own copies, or in a local program's tab.

### 6.7 Drawing, input methods, the mouse and the status line

- **When drawing fails** (a graphics driver that is replaced or keeps
  resetting), the terminal starts again by itself, in software; if that fails too, when
  it is shown or gets the keyboard. The shell goes on meanwhile.
- **Input methods** and the emoji panel open at the cursor, also with a history.
- **Mouse** is reported to programs that ask (tmux, vim, htop), SGR or
  legacy encoding. A legacy report is one byte a value, as xterm sends it, so
  it reaches column and row 223; in a local tab 95, as ConPTY takes UTF-8 (as
  in Windows Terminal). A click past that is not reported.
- **Status line:** `connected · <host>`, or `<host>:<port>` when the port is
  not 22, then any warnings (`older algorithms`, `env not accepted`, `fwd failed`, agent/X11
  refused, an exposed forward, `clipboard write blocked`), then details (`zlib`, active forwards, the
  `via jump`/`via proxy` wording, `logging`). The `ToolTip` and UI Automation
  `HelpText` add the key exchange, cipher, host-key algorithm with the **full**
  fingerprint, terminal type and grid size, then the refusal reasons; the
  visible line stays one row. What a copy or a paste could not do (above) stands
  there for five seconds, in `Warn`, and so do `clipboard set by the server` (above), a refused agent or X11 connection (3.10), `screen reset`, in `Ok`, and
  `cannot open the link`, in `Bad`; a copy or a paste that works, or anything new the line has to
  say, ends it sooner, and the line says again what it said before. While the find bar
  is open it stands at the right of the row, over the bar in a narrow tab. While a log runs the visible line gains
  ` · logging` and the tooltip ` · logging to <path>`; a log that cannot be
  written stops and the warning is ` · log not written: <reason>`, or ` · log stopped ·
  the folder does not keep up` (5). `latency · <n> ms` at
  its right end for a connected tab. SSH: how long the server took to answer a
  `keepalive@openssh.com` request on the tab's own connection, asked every 5 s,
  so it covers the whole way (jump host and proxy included) and what a key
  press waits for too: queues, lost packets, a busy server. An answer that is
  late is seen growing; once it has been due for 10 s and nothing at all has come meanwhile, `no answer for 12 s` stands there
  in `Warn` (`no answer for 2 min` from a minute on) until the server's next byte. A big transfer that holds the answer up is
  no silence. Hidden until a first answer, and nothing is asked with
  keepalives off (Windows' own network round trips stayed low on a line that
  felt slow, so they are not used). RDP: a ping
  to the host every 5 s, `no answer` when one that did answer stops; through a
  jump host the SSH figure `to <jump>`, and its `no answer for …`; for a host that never answers, or
  through a proxy, what the control last reported (`OnNetworkStatusChanged`),
  with `measured HH:mm:ss` in the tooltip. Otherwise the tooltip has the lowest
  figure (`lowest <n> ms`). Hidden while it reconnects.
- **Scroll position:** `TerminalNative.ScrolledBack` reads the wrapper's own
  `ScrollBar` (`Maximum - Value`); `ScrollToBottom` calls
  `TerminalUserScroll(handle, int.MaxValue)` and then sets the bar to its
  maximum. A paste jumps when the bar says it is scrolled back; the
  `ScrollSeam` help text is refreshed from the bar's `ValueChanged`. No key,
  character or wheel heuristic is used.

### 6.8 How it is built

- **Our terminal build:** the app loads `external/terminal/bin`'s DLLs and
  calls the patch's `Fkshh…` exports through `TerminalNative`, with
  the terminal handle reached by reflection (`TerminalControl.termContainer`
  → `terminal`, then the `hwnd` for tests). A missing export or member throws
  `InvalidOperationException` rather than silently using the unpatched
  control. `TerminalScrolled` is subscribed through its non-public add/remove
  methods; `TerminalUserScroll` is the scroll-to P/Invoke. `MaxHistory` is
  32,000 lines: the control keeps at most 32,767 rows including the visible
  ones (`Terminal::Create`'s `ClampToShortMax`), and 32,000 leaves 767 for the
  window.
- **NUL:** it is left out of what the server sends, as a terminal ignores it, and
  the control would drop the rest of the read. Ctrl+Space, Ctrl+@ and Ctrl+2 send
  one, and Ctrl+Alt+Space an Escape and one.
- **Output path:** the session's reader thread feeds the control directly,
  which parses synchronously: that is the backpressure. No timer, queue or UI
  hop; what the tab shows of the output (new output, a bell, the shell's title)
  is raised once, until the window has taken it. A shell's channel window is 1 MiB and is reopened only as the terminal
  reads, so a slow terminal slows the server's output to that shell, holds at
  most 1 MiB unread, and leaves the connection's other channels (the file tab,
  forwards, other shells) running. A server that sends more than twice that all the
  same loses the connection: `the server sends more than it was allowed to`. stderr a server sends apart from the terminal
  output does not use up that window. Closing a tab that still prints holds up
  none of them either. The reader owns one
  32 KiB buffer and lends a `ReadOnlySpan<byte>` to the handler for the call;
  no handler keeps it. `TerminalBridge.Output` rents one `char[]`, decodes and
  builds exactly one string per chunk; it never copies the byte array.
- **Input path:** writes queue in memory with an 8 MiB budget. A write over it
  is refused, not queued, and the terminal says once
  `[input backlog full · some input was not sent]`; the message returns after
  the backlog drains below half. `TerminalBridge.Send` hands its already
  encoded array over without a second copy. The UI thread never waits. A
  resize is sent by the same writer as the keys, in order with them; the
  window never waits for the network to take it.
- **Mode parser bound:** the app tracks mouse and paste modes itself, as the control
  has them: one mouse mode at a time (switching 1000, 1002 or 1003 on or off ends the
  others), and `?1049` is the only alternate screen. A CSI
  that cannot be a DECSET/DECRST (no `?` at entry, or an intermediate) is
  skipped to its final byte without being buffered, and a private sequence's
  parameters are capped at `VtModes.MaxParameterLength` (1024 characters);
  an over-long sequence is ignored whole, never parsed as a prefix. A server
  cannot grow the parser's memory with an endless parameter run. The control keeps a
  sequence (a title, a link) until its end, so one of more than 16 million characters
  is cancelled with CAN.

## 7. Tabs and questions

### 7.0 Tabs

#### 7.0.1 Tab groups

- **Tab groups:** several tabs on screen at once. The window
  holds one or more groups; a group is a full tab strip with one tab in front.
  With one group the window looks and behaves as without groups. Groups nest
  freely: side by side (`Columns`) or stacked (`Rows`), any depth. Every tab
  surface stays a child of the one content panel — switching a tab changes
  visibility, a group's front tab is placed in the group's rectangle and the
  others are hidden, so no terminal or RDP window ever changes parent within a
  window; a move between windows (7.2) is the one exception, and the only
  re-parent of a live native window. The
  gap between groups is 6 DIP with a 1 px `Line` in it; a group is at least
  200 × 140 DIP including its strip, and a split that would go under it is not
  offered. Empty space stays `Bg`.
  - **The keyboard is one group's:** `IsActive` means *the keyboard group's
    front tab*, `IsShown` *a group's front tab*, visible but maybe not the
    keyboard's. A shown tab's pill looks like
    the active one in `Fg` text (no `Bright`, no accent) and its `ItemStatus`
    starts `shown`; a tab that is neither says `off`. `Ctrl+Alt` and an arrow
    (`focusGroup`) give the neighbouring group the keyboard, its front tab
    becoming active. A press in another group's tab (its terminal, remote
    desktop or file panes) gives that group the keyboard, without changing any
    group's front tab; a wheel or a hover does not. `Ctrl+Alt+Shift` and an
    arrow (`moveTabToGroup`) move the
    keyboard tab to the neighbouring group's strip end and keep the keyboard;
    with no neighbour it splits its group on that side when the result stays
    at the minimum. `joinAllTabs` (no key), the `⊟` button left of `≡` (`≡` never moves) and the
    tab menu's `Join All Tabs` put every tab back in one strip in reading
    order (left to right, top to bottom), the keyboard tab in front; all three
    are absent or greyed while there is one group (rule 11).
  - **New tabs** go to the end of the keyboard group (the drawer, `+`,
    `Ctrl+Shift+T`, the command line); a Duplicate opens right after its
    original in that group. `Ctrl+Tab`, `Ctrl+Shift+Tab`, `Alt+1…9` and
    `Ctrl+Shift+PageUp/PageDown` act within the keyboard group.
    `Send Input to All Tabs` still means every tab of every group. RDP full
    screen from a group covers the monitor as from one strip: the other
    groups' tabs are hidden (not resized) and their strips and dividers go
    until it ends.
  - **Closing** a tab removes it from the layout; the last tab of a group
    takes the group with it and its neighbour takes the space; a split left
    with one child is replaced by it. If the closed tab had the keyboard, the
    keyboard goes to its group's next front tab, else to the front tab of the
    group that took its place; a tab that did not have the keyboard, in this
    group or another, closes without moving it to another tab.
  - **Shown is watched:** a shown tab gets no new-output or bell mark, and
    becoming shown clears them (`IsShown` replaces `IsActive` in
    `ResetActivity`, the output and bell paths and `ShowsBellMark`). Gone
    behind another tab, it gets them again, whether it had the keyboard or
    not. A shown
    tab's RDP login, host-key and jump-host questions still wait for the
    keyboard (`IsActive`), with the `Warn` `!` on the pill.
  - **Dragging.** A pill dragged along its strip reorders. Once the
    pointer is more than the strip's height away, the drag becomes a group
    drop (also once it is that far past either end of its strip and over
    another group's strip, as the title bar's segments sit side by side; past
    an end over anything else it still reorders, the pill stopping at that end,
    so a drag past the first pill lands first): over any group's strip, the
    title bar's segments included, it is a drop into that group at the slot
    under the pointer, marked by a 2 px `Acc` bar in that strip at the slot
    (the middle of the gap between two pills, or the end of the last; kept
    inside the strip's visible part) and no group box, so it reads as joining
    the row, not as a split (the user); over a group, `TabLayout<TTab>.DropZone` names the target — the
    middle is a drop at the group's strip end, a side is half of the group when the
    layout's minimum allows it, and a side that would go under the minimum
    shows nothing. The landing place is drawn over the window in a `Popup` of
    its own (`Acc` at 0.2 with a 1 px `Acc` border, no radius); releasing moves
    or splits and the dragged tab keeps the keyboard; Escape or a lost capture
    puts it back. However it ends, the active tab has the keyboard after it, as after
    the strip's arrows, a switch in the `≡` menu and a cancelled form. The window
    keeps the mouse capture for the whole drag.
    Every divider drags (the 6 px gap is its hit area, `SizeWE` / `SizeNS`),
    the terminals re-fit live, an RDP tab's remote screen resizes once the
    drag ends (its own 300 ms resize debounce), and a double-click on a
    divider equalizes its two sides.
  - **The title bar holds the top row's tabs.** Its strip area is cut into one
    segment per group in the top row, each right over its group's columns,
    minus 4 px at its right, inside the bar's room (after the mark); a segment
    the fixed buttons would leave narrower than 260 (one pill at its narrowest with `‹ › +`) moves
    left to keep that width, without overlapping its neighbour. Only the pills
    take the pointer: the rest of the bar drags the window. The right-most segment ends before
    `≡` and the join button, which stay fixed at the bar's right end in that
    order. Every strip has its own `+` right after its pills (after its `‹ ›`
    while they overflow); a group's `+` gives that group the keyboard and then
    opens the launcher, so the new tab lands in that group. Where that launcher drawer (`+`, `Ctrl+Shift+T`) opens follows `drawerPlacement` (5). Each segment scrolls its own pills with its own `‹ ›` and
    sizes its own pill titles (`TabStripLayout.TitleWidth` per strip); a group
    lower down has a 32 px strip at the top of its rectangle, with the same
    look and its own `‹ ›`. A group's rectangle in the content area has no
    strip row while its strip is in the title bar. The first group's strip keeps
    `TabStrip` (the scroller itself), `TabScrollLeft` and `TabScrollRight`; the
    others are `GroupTabStrip` (`group 2 tabs`, … in reading order) with
    `GroupScrollLeft` and `GroupScrollRight`; dividers are `GroupDivider`. The
    tab menu's `Join All Tabs` is `TabMenuJoin`, the title bar's button
    `JoinTabsButton`. With one group the title bar has no segments.
  - **Arrange Tabs…** (`arrangeTabs`, no key; the tab menu's `Arrange Tabs…`)
    opens the layout picker: six buttons — one strip, two columns, three
    columns, two rows, 2 × 2, one big, two small — each with its tooltip and
    accessible name equal to its shape's. Escape, a click outside or a pick
    closes it. Picking arranges every open tab in reading order: the keyboard
    tab takes the first slot, the rest follow, extras go into the last slot as
    tabs, a slot with no tab is not made, and the picker closes. The keyboard
    stays with the same tab.

#### 7.0.2 Tab pills

- **Tab pills** show the tab title (5: the saved session's name by default),
  with a colour mark when its session has a colour on screen, active or not
  (a file tab shows its session's),
  and a state word (`connecting`, `retrying`, `closed`, `failed`; a tab that
  asks shows the `!` mark instead of a word); a
  tab linked to a saved session shows its name before it connects, and `new`
  is only for a truly empty tab. With `name, shell title` (5) a connected SSH
  tab shows its name, ` · ` and the window title the program on the server set
  last (OSC 0 or 2), as most shells do with every prompt: `web-01 · ~/app`.
  - A title that begins with the session's own `user@host` (the server by the
    session's name, its address or that address's first label) goes without it;
    every other one stands whole (`web-01 · root@db-01: /`). No title, or an
    empty one, leaves the name. A title set on the alternate screen goes with it:
    leaving vim or tmux brings back the one from before.
  - The title is the server's text: control, direction-changing and invisible
    characters go, blanks become one space, a letter keeps at most two accents,
    and only the first 200 characters are kept. The session's name always comes
    first, and only the pill, its tooltip, its accessible name and its row in Go to Tab… carry the
    title: questions, status lines, the file tab, tabs.json and logs keep the name.
  - A new title shows at once and the next one 200 ms later at the earliest,
    whatever a server sends (6, Output path).
  - When the connection ends the tab reads as without it, and a new connection
    starts with no title. An RDP or a local tab never shows one.

  `+` opens the launcher or the dialog; a tab is made only by Connect; the active tab's × (only the active pill
  shows one, which keeps the others narrow), middle-click or the pill menu's
  `Close Tab` closes one; the pill menu has
  `Close Tab` and `Duplicate Tab` (the same target, auth, key and terminal;
  the original's unlocked key and typed password are reused from memory, never
  written, so the copy does not ask, also not when its first connect failed for
  the network and it connects again; RDP asks again). A typed password or
  passphrase that a tab keeps for Duplicate and reconnect is held encrypted
  with Windows' `CryptProtectMemory` (this process only) and decrypted only
  for the moment it is used; the plain text is never kept in a string field.
  Readable copies can still be left in memory for a while: SSH.NET and WPF's
  password box take and give ordinary strings, which cannot be cleared, only
  let go of.
  The connection itself drops its plain copies of each hop's
  password, passphrase and proxy password (the login request's, and the login's
  own last copy of the password it sent) as soon as that login has finished,
  failed or not; SSH.NET's connection info keeps the proxy password for the
  connection's life, which the app cannot clear. The tab's encrypted copy is
  what Duplicate and reconnect use. An RDP password waiting for the server to confirm the logon
  before it is saved is held the same way, and the dialog's password goes
  straight to the connect. **On a connected SSH
  tab, Duplicate opens a second shell on the same connection** (no login, no
  jump host crossed again): its status says `shared with <first title>` and
  the first's `shared with N more`, and one left alone on the connection says
  neither; its `Forwards…` is disabled (`forwards
  belong to <first title>`); agent and X11 forwarding carry over: the copy asks
  the server for its own agent and X11 forwarding, and the connection answers
  every forwarded channel once, with the first shell's key and cookie; closing
  the first keeps the connection while any
  tab on it lives, and its forwards go to the oldest copy (3.5), a lost connection ends every tab on it, and a server that
  refuses another shell (`SSH_MAX_SHARED_SHELLS` forces it) makes the copy
  connect anew with `new connection: …`. An unconnected SSH tab and every RDP
  tab duplicate with a connection of their own, as above. **The tab menu** is one menu,
  not one per pill: `≡` at the title bar's right end opens it for the active tab,
  and a pill's right-click or menu key opens the same menu for that pill's tab
  (whether or not it is active). A right-click on the title bar's free space
  opens it as `≡` does, at the pointer, and so does one on the build-age
  badge; a double-click on the title bar outside a button maximizes the window;
  Windows' window menu opens from a right-click on the logo, under it
  (and with Alt+Space, unless another program has taken that key). The menu is in scope order (the user): this terminal, this
  connection, this tab, then four submenus one level deep, then the app. An
  SSH tab's menu lists Copy, Paste, Select All, Mark Text, Find…; Files (SFTP),
  Forwards…, Send Command ▸, Install Public Key… (2.3), Save Password (only while
  the offer to save it stands, 2.4); Duplicate Tab, Reconnect, Edit
  Session…, Close Tab; Terminal ▸ (Log to File, Scroll Page Up, Scroll Page Down,
  Reset Screen and Scrollback),
  All Tabs ▸ (Send Input to All Tabs, Leave This Tab Out, a line, Reconnect All
  (3.7), Join All Tabs, Arrange Tabs…), Layouts ▸ (Save Layout…, a line, then
  each saved layout, which opens it, or a greyed `no saved layouts`) and
  Sessions ▸ (Import…, Export…, as the drawer's); then Search Commands…, Go to Tab…, New Window, Reopen Closed ▸ (below), Settings…,
  About; a line; Exit. Each is greyed when
  it can't be used now: Reconnect while the tab connects, asks for its RDP login or
  shows its form; Reconnect All when no tab in the window shows
  `Reconnect`; Copy
  without a selection; Paste, Forwards…, Files, Install Public Key…, Log to
  File, Send Command and Send Input
  when the tab isn't connected, all of these but Forwards… and Files also when its
  account has no shell (3.16), but Paste can be used while the terminal asks for a login, whose answer it then is; Scroll Page Up and Down on the alternate screen (6);
  Leave This Tab Out while sending is off; Edit
  Session… during the first connect; Search Commands… and Go to Tab… while a question is on the card, Go to Tab… also with no other tab open. A greyed item's
  tooltip holds the reason, for a screen reader and for the list of commands (below). An RDP tab lists only the tab items
  (Full Screen after Edit Session…) and All Tabs ▸. A
  local program's tab lists neither Files (SFTP), Forwards…, Reconnect, Install Public
  Key…, Send Input to All
  Tabs nor Leave This Tab Out, it is never a source or a target of the relay,
  and its Edit Session… opens the `local program` box (3.15). Sessions ▸, Search Commands…, Go to Tab…, New
  Window, Reopen Closed ▸, Settings…, About and Exit are on `≡` (and the title bar) only, also on
  a file tab (there with All Tabs ▸ too, 7.1) and with no tab (then the menu reads Layouts ▸, Sessions ▸, Search
  Commands…, Go to Tab…, New Window, Reopen Closed ▸, Settings, About, Exit); a pill's own menu ends with Layouts ▸. `New Window`
  opens a second window of the app (7.2). About opens a box with the app's name, who made it, the
  version, the build's date and time, and facts about the exe. The box blocks
  nothing: the window keeps taking input while it shows, and the box stays over
  the window until Close, its × or Escape closes it (closing the window or
  going full screen closes it too). Items that never
  apply to the tab's kind are collapsed, and separators collapse with them.
  The items about what a tab shows (Copy, Paste, Select All, Mark Text, Find…, Forwards…,
  Files, Save Password, Log to File, Scroll Page Up and Down, Reset Screen and Scrollback, Reconnect, Edit Session…) make that tab
  active first; Duplicate Tab and Close Tab act on it without switching.
  `Log to File` is ticked while a log runs.
  `Send Input to All Tabs` is checkable, shows a checkmark while on, and turns relay on for the window:
  while it is on, what the user types or pastes into a connected SSH tab that
  is not left out also goes to every other connected SSH tab not left out —
  keys as that tab's terminal encoded them, a paste through each receiving
  tab's own filter. A Windows server's shell asks for its keys as Windows key
  records, which mean nothing to a shell that did not ask for them: such a tab gets
  only the pastes and saved commands from a tab that sends records, which itself receives as any other. A left-out tab is neither a source nor a receiver; the
  menu's tab toggles it with `Leave This Tab Out` (right under `Send Input to
  All Tabs`), which acts on that tab without switching to it. While sending is
  on, every tab that can take part shows the input mark on its pill: blue
  while it receives, dimmed while it is left out; a click on the mark leaves
  that tab out or takes it back, without selecting it (its tooltip says
  which). Every receiving tab's status line says ` · input to N tabs` in
  `Warn` (N counting itself). Mouse reports, focus reports and the terminal's own
  answers to a program are never relayed. Sending is off at start, and a tab
  that disconnects stops receiving. A tab that gets its shell while sending is on
  (a reconnect, a new tab, a Duplicate) or comes from another window starts left out: it
  would get the rest of a line, and may have missed the lines before. The mark's tooltip says so, and the
  status line of every left-out tab says ` · left out of the input to all tabs` in `Warn`. A
  click on the mark or the menu takes it in; switching sending off and on takes in all that the app left out,
  and none that the user did.
  **Reopen Closed ▸** lists what the user closed, the latest first: a tab by its title (` · rdp` behind a remote desktop's), a
  window as `window with 6 tabs · mail, nas, pi…`, each but the top one, which shows the key, with the time (the day too when it was not today), and last, behind a line, the tabs from last time
  (3.6). `Ctrl+Shift+Z` brings back the top one, and pressed again the next, but never the tabs from last time: one press too many would start
  all their logins. With nothing to bring back the item is greyed (`nothing was closed`).
  Counted are a tab the user closes and a window closed while another stays, but no tab or window that a saved layout closes, no tab that a session from the drawer replaces, none
  moved to another window and no file tab. The last ten are kept, in memory only, until the app ends, as the record of 3.6 has them: never a password.
  A tab comes back at the end of the strip that has the keyboard, in the window that asks, and logs in again; a Duplicate shares its original's
  connection while that tab is connected. A window comes back at its place with its tabs arranged as they were, and so does a tab
  that was the last of its window and closed it. What is used leaves the list. A line whose session is gone is not shown; while the saved sessions cannot be
  read it is, and opens the drawer, which says why.
  **Letters:** in an open menu a letter picks its item, and in a dialog, a sheet and the forwards card Alt and a
  letter press a button; the letter is underlined as Windows is set, else once Alt is pressed or when the
  menu was opened with the keyboard. No menu and no dialog uses one letter twice, and an item has the same letter
  everywhere (the letters: SCREENS.md 6). In a dialog a letter counts only with Alt and once per press. None has
  a letter: what the user named (a session, a folder, a layout, a command, a host), what stands in every row of a list,
  Go to Tab… and Reopen Closed ▸ (all their letters are taken), `OK` and `Cancel` (Enter and Escape), the rename window's codes (they can be typed), and a question that can come by itself (the question card, a remote desktop's login and host key), so that
  typing never answers it. Nor does any button in the window itself, the drawer, the find bar, the paste box and the update card:
  Alt and a letter there, in a terminal, on the command line and in a remote desktop go where they went. A menu opened with the
  mouse has the keys also when a terminal or the command line had the keyboard.
  **Search Commands…** (`≡`, or `Ctrl+Shift+P`) opens a list of every command over the active tab: a field at the
  top, the commands under it, each with its name, the submenu it stands in, its key and, when it cannot run now,
  greyed with the reason. What the menu ticks (Log to File, Send Input to All Tabs, Leave This Tab Out) says `on` there
  while it is, before the reason when it is greyed as well. Up, Down and the Page keys move the mark, Enter or a click runs the row; on a greyed row
  they do nothing. Escape, its key again or a click elsewhere closes it, and so does any other key of the window's
  that does something. Every typed word must occur in the name, the submenu, the key or, for the file tab's
  commands, the Keyboard page's label, in any order. What can run stands first, and among that the names in which
  the words start a word; else it is the menu's order. With nothing typed it lists what applies to the tab; with
  text also the commands of other kinds of tab, greyed with where they work (`in a terminal tab`, `in a file tab`).
  While a file tab shows the viewer, Copy and Find… are the viewer's, as their keys are.
  It is read from the menu, the menus of the file tab's pane in use and the keys table (5) each time it opens, and
  has no list of its own. The window's commands without a menu item are in it (New Tab, the next and previous tab,
  moving the tab, zoom, the drawer); a key that says itself which tab, group or row it means only shows that key.
  The saved commands (Send Command ▸) are always below the app's own, because Enter sends their text to the server
  at once; saved sessions are not in it, the drawer finds those. The keyboard is back in the tab before the command
  runs, and text selected in the terminal stays selected. It opens over no dialog, sheet or question, closes the drawer
  and leaves full screen; a remote desktop that has the keyboard gets the key itself, so there `≡` is the way in.
  **Go to Tab…** (`≡`, or `Ctrl+Shift+A`) opens the same kind of list with every open tab of every window, the one used last first, so the key and then Enter go back to
  the tab the user came from. The tab in front stands last, as `this tab`. A row has the pill's mark, the pill's title, the address, the window (with several open) and the group
  (in a window with several), and the pill's state in words: `asks`, `retrying`, `new output`, `bell`, … Every typed word must occur in one of these; titles in which the words start a
  word stand first. Enter or a click shows the tab, in its own window. The rest is as in Search Commands…, and in either list the other's key changes to the other.
  Escape closes either menu and gives the active terminal the keyboard; it
  closes the question card, the dialog, a card or the find bar, in that order
  of what is open. The tab keys are the Keyboard page's defaults (5):
  `Ctrl+Shift+T/W`, `Ctrl+Shift+Z` to bring back what was closed,
  `Ctrl+Shift+D` to duplicate the active tab (nothing on a file tab),
  `Ctrl+Tab`, `Ctrl+Shift+Tab`, `Ctrl+Shift+PageUp/PageDown` to move the
  active tab one place, and `Alt+1` … `Alt+9` for the tab at that
  place, as SecureCRT (always the app's, so the remote never sees Esc+digit
  from them). Closing the last tab leaves the empty state (`no connections`,
  New Connection…, Saved Sessions…, and `Reopen 20 Tabs` while the tabs from last time are offered, 3.6), asking first when it is connected; only the window's own
  close (×, Alt+F4, the taskbar) or `Exit` quits the app, never closing a tab, as in SecureCRT. A question
  remembers the keyboard's owner when it appears; Yes, Cancel and a notice's
  action give it back, unless the action itself focused a field. The drawer's
  questions return to the tree and the acted-on row, or the next row after a
  delete. A pill can be
  dragged along the strip to reorder the tabs: it follows the pointer and the
  others slide aside (150 ms, none with Windows' animations off); dropping it
  moves the tab, so `Ctrl+Tab`, `Alt+1…9` and closing go by the new order. A
  drag does not select the tab; a press that moves less than Windows' drag
  distance is a click; losing the mouse mid-drag, or a tab opening or closing
  meanwhile (`Ctrl+Shift+T/W`), puts everything back. The order is not saved.
  Pills shrink before the strip clips: a title is widest with `name, shell
  title` and shrinks evenly with the space available, to its smallest. Below
  that the strip scrolls sideways — the wheel over it, the `‹` `›` arrows, the
  selected tab's pill brought into view, no scroll bar drawn. The arrows show only while the tabs
  overflow, each dimmed (never disabled, so a double-click on it never reaches the title bar) at its end; they and `+` follow the pills in that order
  (while the pills fit, `+` sits right after the last one), so they stay
  reachable however many tabs are open; the `≡` tab menu is fixed at the
  bar's right end. An arrow takes the colour of the mark while a pill out of sight on its side has a bell (`Acc`), or asks, has no answer or has an edit that is
  not saved (`Warn`, which comes first); its tooltip names the tabs. New output alone does not colour it. A truncated title scrolls on hover: after 0.7 s it moves
  left at 60 px/s until its end shows, pauses 1 s, returns at 60 px/s and
  pauses again while the pointer stays; leaving the pill or pressing it stops
  the scroll at once and restores the `…`. A title that fits never moves. It
  scrolls whatever Windows' animation setting says (it is the user's own
  motion, running only while the pointer rests on a tab, and Remote Desktop
  sessions often turn animations off); the setting still stops everything that
  moves by itself (the drawer's slide, the pills sliding aside, the busy line,
  the cursor's blink). The pill has no tooltip (the scroll shows the name), but
  while it shows a shell's title: then one line has the name and the address,
  `web-01 · alice@web-01.example.com`, and the next the whole title.

#### 7.0.3 Activity, `+`, screen readers and the bars

- **Activity mark:** a connected SSH tab has a 10 px mark 4 px from the pill's
  left edge and 4 px before its title. Quiet is an `Ok` checkmark; a tab that is not active and has
  received remote output on its **normal screen** shows an `Acc` exclamation
  point. The checkmark and the exclamation point say the state without
  depending on hue. Output that only reaches the alternate screen (vim, less,
  htop, tmux) does not count, and neither does text the app writes itself
  (`[connection lost …]`). The active tab never lights, because you are looking
  at it; making a tab active clears its mark. A tab that is not active and rang
  shows a bell instead of the exclamation point (the same 10 px slot, `Acc`),
  and its `ItemStatus` says ` · bell` instead of ` · new output`; making it
  active clears it. While the server does not answer, from 10 s on as in the status line (6), the mark
  is a `Warn` question mark instead, in the active tab too, and `ItemStatus` says ` · no answer`; with the server's next byte
  the mark from before is back. A BEL that ends a title, an OSC 8 link or a DCS/SOS/PM/APC
  string does not ring. A new, connecting, closed or
  failed tab, and an RDP tab, have no mark (their state word is enough). A
  tab that **asks** (a login, host-key or jump-host question waiting for it,
  RDP included) shows a `Warn` exclamation point in that slot instead, over
  any other mark, and no `asks` badge; its `ItemStatus` still says ` · asks`.
  The
  pill's `ItemStatus` carries the state word and the mark: `on`, `off`,
  `off · new output`, `off · bell`, `on · no answer`, `off · asks`, `on · retrying`,
  `off · asks · new output`.
  The signal is raised once per transition by the terminal bridge's reader
  thread (6), so a flood in a background tab only queues one UI dispatch, and
  the active tab marks its output seen as it arrives, so a flood in the tab
  being watched raises nothing at all. Which programs take the alternate
  screen is theirs to decide: htop does, while procps `top` redraws the normal
  screen, so a background `top` lights the mark.
- **`+` is a launcher:** `+`, `Ctrl+Shift+T` or the app starting with no
  startup sessions opens the drawer (4.2) with its filter focused when
  `sessions.json` has at least one session, or cannot be read, which the drawer explains (its `New Connection…` still opens the form); typing narrows the tree
  (Enter opens the first match in a tab). With no saved sessions, `+` (or
  New Connection… on the empty state) opens the connection dialog instead; no
  tab is made until Connect. Open, Duplicate, startup and command-line tabs
  are made directly and do not open it.
- **Screen readers:** the status line and the header question are polite live
  regions (`AutomationProperties.LiveSetting`); one helper raises
  `LiveRegionChanged` when a tab enters `asks`, `failed`, `closed` or
  `retrying`, and when a question appears, only for a changed announcement.
  Never per output chunk; there is no setting to turn it off. In the file tab the lists and path fields are named by their side, and the end of a copy, a refusal, a failure and the loss of the connection are said once each, the copy dialog's refusal too.
- **The bars** are slim, and the window's bottom-right corner has a resize grip
  (none while maximized), so the window is easy to resize without hitting its
  thin edge; their sizes and look are in SCREENS.md, "Window".

#### 7.0.4 Questions, and the strip's layout

- **Questions are asked in the app:** closing a connected tab, closing the
  window with connected tabs, a huge paste, a key on a network share, a changed
  host key or certificate (2.1, 3.13) and the notices ask in a **question card** (deleting a saved session asks inside the
  drawer, on its own line): a small window of its own, never over the tab
  strip, holding the question, an action (`Close`, `Close
  All`, `Paste`, `OK`) and `Cancel`, the default (Escape too), except when closing a
  connected tab, a window (its `×`, Alt+F4, the taskbar) or the app (Exit): there the action (`Close`, `Close All`, `Close Window`, `Exit`, `Save and Close`, …) is the default, so Enter
  closes and Escape keeps all as it is. A notice has only its action and, where
  `Cancel` would stand when its action does more than close it, a second button
  that does what Escape does, the action staying the default: `OK` (`Open Folder`),
  `Not Now` (`Import…`), or `Cancel` (`Reopen 6 Tabs`); extra choices (`Only
  Startup Tabs`, when there are startup sessions, and `Open Folder`) stand between them. No app question has an
  answer field; a login prompt is asked in its tab's terminal. A tab's
  question belongs to that tab, in whichever strip it is, and names it (`close db-2?`,
  `paste 1.2 MB (34,000 lines) into db-2?`, `db-2: the key is on a network share (…) · open it?`), so every
  pill stays visible and a fast double click on the × hits no button: for the
  system double-click time after the card appears, it ignores mouse presses (its
  buttons see nothing).
  A question the app asks by itself (a copy that meets a file, a signature, a
  changed key) is not answered by what is being typed: for the first second it has
  the keyboard, and on until half a second passes without a key, it ignores every
  plain key but Escape. After a Tab or an arrow it ignored, the first Enter or Space
  is ignored too: it was meant for another button. With none, Enter or Space pressed
  again and again counts after three seconds. One that follows an answer (the next
  file of a copy) takes Tab and the arrows at once, and then Enter and Space, unless
  a key went elsewhere before it was there. One the user caused takes them all at once.
  Alt+F4 in the card, or any other close of its window, answers nothing: it closes the
  app's window, which asks its own question first when it has one, or asks it again. Held on,
  it does nothing further. A close that reaches the window of the paste box, the drawer, a
  card or the layout picker does what Escape does there.
  The window's own questions (`2 sessions open · close all?`; while other
  windows are open `2 sessions open in this window · close it?`, with `Close
  Window`, `Close All 2 Windows` and `Cancel` in the row under it; Exit's with
  more windows, `2 sessions open in 2 windows · exit?`) sit near the window's ×,
  so the answer is a short move away. The card stays until answered (a click elsewhere does not cancel it),
  except a connected tab's close question: a press anywhere else in the app (another
  tab, the terminal, another window of the app) or switching to another program
  cancels it, after the double-click time; a press on its own pill does not, so
  the pill can still be dragged with it open (the user). The card
  follows the window when it moves or resizes, and hides while the window is
  minimized; closing a minimized window from the taskbar brings it back first when there is something to ask. Questions are asked one at a time: a new one never replaces the one on
  screen. One the user just caused (a close, a paste) opens at once, in the place of the
  same one that still waits, and the one it covers waits first in line; the
  app's own questions wait at the back; while a question waits, its tab's pill shows
  a small `?`, and the pill whose question is on the card has its border
  marked. Behind a modal dialog (the connection form, Settings, an
  RDP tab's login or host-key page) the card hides and questions wait until it
  closes; for its own question Settings steps aside, and comes back unless the
  answer closes it. An app's question also waits while one of the app's own
  overlays (the drawer, the Forwards card, the update card, the command list, an
  import/export sheet) has the keyboard, but for one about a link (3.17); the
  card sits above those overlays, but never above another app in front of
  GlitchPipe. Not over the terminal: WPF cannot draw on the native window, but
  the card is a `Popup` window of its own; the terminal never resizes for a
  question.

The tab strip relayouts on add, remove, move, resize, a title change and a
tab-font setting, coalesced to one loaded-priority pass; it does not use
`LayoutUpdated`. `known_hosts` keeps one parsed snapshot per file for the
whole app, keyed by existence, length and last-write time, and `Append` drops
it. The drawer's filter waits 150 ms; Enter or Down applies it at once.

#### 7.0.5 One running copy, and the start

- **One instance and the taskbar jump list:** one running copy per exe file in a
  Windows session: two builds in different folders (a stable one and a test
  build) each run their own copy, side by side. The name is a hash of the
  exe's path, or `SSH_INSTANCE_NAME` when set (tests). A named mutex
  `Local\shh-<name>` decides the first copy, and a second start of the same
  exe sends its arguments over the pipe `shh-<session>-<name>` (current user
  only) and exits 0. A start whose handoff finds no listener, or an app whose last window has closed, opens its own
  window and takes over the lock and the pipe once the copy holding them ends.
  The running window opens them (a saved name or a target,
  `--new` for the connection dialog, `--drawer` for the drawer, `--link` for the question about a link, 3.17), selects the
  first tab it opened and comes to the front, except as 7.2 says; with no arguments it only comes
  to the front. The
  taskbar jump list (AppUserModelID `shh.ssh.<hash of the exe's path>`, so each
  exe file has its own list; `shh.ssh.test` with `SSH_INSTANCE_NAME`) holds `Saved Sessions…`
  (`--drawer`), `Quick Connect…` (`--new`), the favourites under `Favourites`, in
  the drawer's order (an RDP session as `name (rdp)`), and under `Recent` the
  five latest connected saved sessions that are not favourites, newest first.
  Each has its quoted name as the argument. The app adds every favourite;
  Windows shows as many entries as its own setting allows and leaves out the
  last. A session the user removes in Windows' menu stays out until it is
  connected again or marked as a favourite again, and a removed favourite loses
  its mark. Windows reports a removal only when the app next writes the list,
  so the mark goes then, or at a later write if the drawer is open. They are
  updated just after a connection starts, once the app is idle, never before
  the tab is ready. Any write of the saved sessions (a rename, a
  delete, an import, Undo, Use Backup) rebuilds the list once the app is idle,
  so a renamed or deleted session leaves it at once.
- **The window comes first:** at start the window is drawn before anything is
  put in it. The crash notice, the startup tabs (or the drawer or the
  connection dialog) and the jump list's refresh begin after its first
  drawing; what a second start hands over in that moment waits for the startup
  tabs. A crash notice holds all of it until it is answered: the answer may say
  which tabs open, and a tab that ends the app must not open at every start
  before the user can reach Settings. Any other notice holds only the drawer,
  the connection dialog and a session named on the command line, which come after
  it; the startup tabs, the last tabs and a second start's open beside it, and the open tabs are recorded for the next
  start meanwhile. A tab opened while the crash notice is unanswered is recorded
  too, before the last tabs, also when the notice's window is closed and another one stays.

### 7.1 The file tab

Older references say only 7.1.

#### 7.1.1 The panes

A connected SSH tab's menu has `Files (SFTP)`: it opens a tab named `files · <tab's
title>` beside it, on the same connection (no second login, jump host or 2FA);
choosing it again goes to the tab it already has (not to one that was left behind: its terminal is on another server by now, or
its session has another files command). The file tab's own menu has only
`Close Tab` (on `≡` the app's own entries stay, and All Tabs ▸ with Reconnect All, Join All Tabs and Arrange Tabs…, which
act on the window). The window is two panes, left and right, in the app's cards: each
begins as this PC (left) or the server (right) and the server's pane has the
keyboard. Each has a 31 px heading on the card's top line: a drop-down button
(`this PC ▾` or `<host> ▾`, on `Button.Bar` at 12 px, at most 160 wide, 4 px
before the path, not a tab stop, the name ellipsized while ` ▾` never clips)
and its path. A click opens the menu under it: this PC's drives,
each with its letter (`C:`), its name and its free space (`212 GB free`), then a
line and the host. The drive or host the pane shows is ticked, a drive's letter
picks it, and Escape closes the menu and gives the list the keyboard. Alt+F1 (`left pane's drives`) and Alt+F2 (`right
pane's drives`) open the left and the right pane's menu too, as in Total Commander, from the command line as well: the place
the pane shows is selected then, the arrows, Home and End go through the menu and Enter picks, so End and Enter go to the
server; the button's tooltip names the key. A network
drive's name is its share (`\\nas\media`); instead of the space a network drive
that does not answer says `not connected`, an empty disc drive `empty`, any other
`not ready`. The menu opens at once and each drive's words come when it answers,
asked off the window's thread, since a network drive that is gone takes many
seconds. Picking a drive shows this PC in that pane, in the folder the pane last
had open on that drive in this tab, else at its top; the ticked drive goes to its
top. If that folder does not open, the drive's top does, and the status says
`<folder>: <reason> · showing D:\`; if the drive does not open, the pane stays as
it was and the status says why.
Switching a pane lists the new side's folder first and only when that worked
changes its side, label, watcher, folder, columns and rows together, with
nothing selected; a failed listing leaves the pane as it was and says why. Each
pane remembers its last folder per side; the first time on a side it opens the
folder the other pane shows on that side, else home; a remembered folder that
is gone opens home and says so. Columns, name marks and delete questions follow
the pane's side, not its position; UI Automation ids stay `Local…` for the left
pane and `Remote…` for the right, whatever they show. A pane's list shows `name`, `size`
and `changed`. A server list also shows `permissions`, and in a wide
window `owner` and `group` between `size` and `changed`; `owner` and `group`
go first as the window narrows, then `permissions`. Folders come
first, then the column, ties by name. `..` is the first row except at the top;
a folder ends with `\` here (a drive is `C:\`) and `/` on the server, a link with ` →`; a name's
control characters, direction marks and five characters nobody sees (such as U+200B) are shown as `\xNN` and `\uXXXX`, never
obeyed, wherever a name or a server's message is shown (the lists, the progress
line and its tooltip, the status line, the command line); the path field keeps
the path as it is. Hidden names are dimmed (not on a selected row), and a folder's name is in `Acc`.
The pane in use has an `Acc` border, and a pane is the one in use only after a
key or a click. Enter
or a double-click opens a folder (or a link to one) and shows a file, or a link to one, as `F3` does (it never runs, edits or
changes anything; held down it does so once); a link that leads nowhere, or to what may not be read, says `<name>: <reason>` in `Bad`. Backspace
goes up and selects the folder it came from, at a drive's top the drive, Tab changes pane (from the right one over the buttons of the rows above the key row, below), Alt+F1 and Alt+F2 open
the left and the right pane's menu of drives (above), Ctrl+R reads
both again, Insert marks a row and moves down (also from a row the arrows or a click
selected; on a marked row it unmarks, and when that was the last mark the row it reaches is selected as an arrow does it; on `..` it only
moves down; marks survive the arrows, a click or
another folder clears them, a new folder starts fresh), the right mouse button marks as
Insert does (below) (these and the F keys are the Keyboard page's
defaults, 5), typing jumps to a name (searching as Windows does, a capital like a small letter; it
goes there as an arrow would: marks stay, rows picked with Ctrl or Shift do not), Ctrl and Shift select
as in Explorer, PgUp and PgDn go what the list shows, less a row, with files marked too, and a heading sorts the rows that are shown, also with the connection lost (again reverses). The heading the rows are sorted by has an arrow after its word: `↑` with the smallest, oldest or a first, `↓` the other way; a screen reader hears it as `sorted ascending` or `sorted descending`. The mouse's
back and forward buttons over a pane go back and forward in it (below). A name, owner or group that is cut shows whole in a tooltip. A
column that is made wider or narrower keeps that width while the tab is open (a double-click on its edge fits it to what the rows need), and `name` takes what
the others leave, at least 180 px, and has no edge of its own to drag; Ctrl+U takes the widths along. A path field's Enter goes
there. It takes what people paste: a file's path (or a link's to one) shows its folder with the file selected and
the keyboard on it; quotes around the whole path are left out; on this PC `%APPDATA%` and the like are filled in (not in a name that is there with its signs; the copy dialog fills in the folder and takes the name as it is typed), `C:` is that drive's top, `\sub` is on the
pane's own drive, `D:sub` is refused with `type the whole path`, and a separator at the end makes no difference (the same rules on the
command line, but for the quotes, which are its own). Escape puts the old path back; so does leaving the field without Enter (not for another
program or its own menu), and so does a key that acts on the rows: what stands over them is always their folder. A folder that cannot be opened says
`<folder>: <reason>` in `Bad` and the pane stays where it was; on this PC so does one whose name ends with a dot or a
space, and `F3` and `F4` on such a file: Windows drops that end, and would open the neighbour without it; a slow listing
overtaken by a newer one is given up. A folder that is not there after half a second, a typed path from its Enter on, says `opening <folder> …` until it is, and
opening it again meanwhile does nothing; Escape gives it up, before it stops a copy (an open filter closes first), and the pane stays where it was; so does anything else asked of the pane. `changed` shows the time for today, day and month within about six months, also over a new year, and else
the year; at midnight the rows shown are drawn anew.
The status is `connected · <host>`, with ` · older algorithms` after it in `Warn` while the connection uses them (3.4): this
tab can outlive its terminal. The line of an open file and that of an edit end with the same words. One selected file adds ` · <name>, <size>`, a folder its name alone until Space has counted it, a link
` · <name> → <where it points>` (a server is asked for that once the row has been selected for a moment; a local listing asks only on a reparse point);
more add ` · N selected, <size>`, with
`and 3 folders` after the size for folders nobody has counted (`4 selected, 12 KB and 3 folders`; only folders: `3 folders selected`). What does not fit is whole in the line's tooltip, and a
reason does not say the path a second time. While the connection is lost the line says so when that happens or changes, not over and over: what a
command says meanwhile stays until the next command, selection or change, as it does with a connection.

#### 7.1.2 Marking, and Total Commander's keys

**The right mouse button marks,** as in Total Commander. A right
click on a row marks it, or unmarks it when it was selected, and gives it the
keyboard without moving down. Dragging with the right button does to every row
from the pressed one to the pointer what the click would do to the first: all are
marked, or all unmarked; past the list's top or bottom edge it scrolls. The marks
are Insert's: they survive the arrows, and a left click clears them. A row that is
selected only because the arrows or a left click reached it is not a mark: a right
click on another row starts with that one alone. Rows selected with Ctrl or Shift
count as marks. `..` is never marked. Holding the button still on a row for half a
second opens the row menu, for the selected rows when the row is one of them, else
for that row alone; the menu key opens it too, and a right click below the last row
opens it at once, with nothing selected. After a right click that marked a row the status line ends with ` · hold the right
button for the menu`, until the keyboard or the selection moves on: three times after each start, and not once the menu was opened by holding.
The menu key's menu is for the marks, wherever the keyboard is, and with none for
the keyboard's row. When a menu is for more than one row, or for another one than the keyboard's, its first line says for what: `for 5 marked files`,
`for 2 marked folders`, `for 3 marked files and 2 folders`, `for notes.txt`. A pen's or finger's long press opens the
menu, as it did.
The two sides act on what was pressed last also while a terminal beside the tab has the keyboard.
**The rows above the key row** (a copy's, an edit's that was not saved, compare's) are reached with the keyboard too: while one is there
Tab goes from the right pane to its buttons, `Try Again`, `Open Folder`, `Show`, `Synchronise…` and `×`, from the top row down, and after the last to
the left pane. On such a button Enter and Space press it, Shift+Tab goes back, to the right pane from the first, and Escape gives the
pane in use the keyboard and stops no copy. The `×` that stops running work is not among them: Escape in a list does that, and a Tab and
an Enter typed on between a copy's questions must not. For the same reason the `×` of a copy that has ended is among them only while the names under `Show` are open. A row that has only its `×`, as after a copy that went well, is passed over. In a list Shift+Tab stays the drawer's (4.2); when the Keyboard page gives the drawer another key it goes
the other way round from there too. The path field is not on the way: `cd` and `lcd` do the same.
**More of Total Commander's keys**, each the Keyboard page's (5):
- **Mark by pattern:** `+` and `-` on the number pad open a small window over the
  pane in use: `mark by pattern` or `unmark by pattern`, a field with the last pattern used,
  else `*`, all of it selected, a `FieldNote` with how patterns are written, and
  under it the last five patterns used, newest first, in every file tab since the app started; Up and
  Down in the field step through them, a click puts one in the field. Enter or
  `Mark` (`Unmark`) marks, or unmarks, every row that fits, leaves the other marks as they
  are and closes the window; Escape, `Cancel` and `×` change nothing. The keyboard is back in
  the list after both. The patterns are read as the pane's filter is (below): a word without `*` or `?` fits anywhere in a name,
  so `log` marks `log`, `syslog` and `old.log`; one with them is for the whole name, several stand with `;` between, all ignoring
  case. Each fits files and folders (`*ive` has to mark `archive`), and one that ends in `/` or
  `\` folders alone, so `*` is everything and `-` with `*/` then leaves the files.
  When none fits the
  status says `nothing fits <pattern>` in `Warn`. `*` on the number pad turns the
  marks around: what was marked is not, everything else is, folders too. An empty
  pattern says `the pattern is empty` under the field, one that cannot be read says why, and
  the window stays. When the pane shows another folder by then nothing is marked and the status says
  so; in the list of drives all of these and
  Space say `a drive cannot be marked`.
- **Space** marks the keyboard's row, or unmarks a marked one, without moving
  down. A folder it marks is also counted: its `size` shows what has been found so
  far and then the whole, everything in it at every depth with links not
  followed, and the status's `N selected, <size>` counts it too. The count runs in the
  background, the server's on a channel of its own, one marked folder at a time (of what is in it on a
  server, six folders are read at once);
  unmarking the folder, opening another one or closing the tab stops it. Folders
  that cannot be read are left out and the status says `<name>: 2 folders could
  not be read` in `Warn`. The size stays, also over a re-read, until the pane opens
  another folder or the folder is counted again; the list's order does not change
  by it. While a name is being typed Space belongs to the name.
- These four keys act only while a list has the keyboard: in a path field and on
  the command line they type. So does Delete in a path field, whatever command it is set to for the rows. Of all the keys here, F2 to F8 too, only back and forward repeat
  while they are held.
- **Swap the sides:** Ctrl+U shows in each pane what the other showed: side,
  folder, rows, sorting, marks, the keyboard's row and the counted sizes. Nothing is
  listed again, and the keyboard stays where it was: left stays left. On the
  command line Ctrl+U takes away what is before the caret, as it did. A folder still opening in either
  pane is given up, a count goes on, and nothing happens while a mouse button
  holds a row.
- **Same folder in both panes:** Alt+I shows the pane in use's side and folder in the
  other pane; the keyboard stays.
- **Folder back and forward:** each pane remembers the last 50 folders it showed,
  with their side, and Alt+Left and Alt+Right go through them; the keyboard's row
  is the one it was on there. Opening a folder in any other way forgets the ones
  forward, and a swap counts as opening one. A folder that does not open any more says
  why, leaves the pane as it is and is forgotten, but a server's folder not while the
  connection is lost. Two fast presses go two folders. At the end the status says `no folder to go back to` or `no
  folder to go forward to`.
- **Copy name, copy path:** Alt+C and Alt+P, and `Copy Name` and `Copy Path` in the
  row menu, put the selected rows' names or whole paths on the clipboard as text, one
  a line, exactly as they are. With nothing selected copy path takes the pane's
  folder (in the list of drives it says `select a drive to copy its path`) and copy
  name says `select a file to copy its name`. The status says
  `copied the name of <name>` or `copied 3 names`, and the same with `path`; when
  another program keeps the clipboard, `another program holds the clipboard ·
  nothing was copied` in `Warn`.
- **Name to command line:** Ctrl+Enter puts the selected names at the command
  line's caret, each quoted as the line needs it, with a space after each. The keyboard
  stays where it was, so several can follow each other; Ctrl+Down goes to the
  line. Enter with Ctrl never opens a row. A name the line cannot quote is left out and the status says
  `<name>: cannot be typed on the command line`; with nothing selected it says
  `select a file to put its name on the command line`.
- **New file:** Shift+F4, or `New File…` in the row menu, asks for a name as F7 does
  (`new file in <folder>`), makes an empty file and opens it as F4 does. A file that is
  there already is never emptied: it opens as it is. Whoever has gone to another
  folder meanwhile gets the file but no editor. A copy still open in the editor from
  a file of that name that is gone stays watched, and a save of it asks first.

#### 7.1.3 The menu, the filter and favourite folders

**Filter, favourites, compare and permissions** (the keys are the Keyboard page's, 5).

**The `≡` menu** (a key nothing on the screen shows does not exist for the
user): at the right end of each pane's heading, `≡` opens a menu of what has a key and stands nowhere else, each
with its key as the Keyboard page has it (the number pad's signs as `Num +`): `Filter…`, `Search…`, `Compare With the Other Side`, `Synchronise…`; `Mark by Pattern…`, `Unmark by
Pattern…`, `Turn the Marks Around`; `Back`, `Forward`, `Same Folder on Both Sides`, `Swap the Sides`, `Read
Again`, `Open Terminal Here`. It acts on its own pane, which is then the one in use; what cannot be done now is grey (back and forward
at the end, marks, compare, search and synchronise in the list of drives, the terminal on this PC's side). `Name to Command Line` is in the row menu, after `Copy
Path`. A new command of the file tab gets a button or a place in one of the two menus, never only a key. While one of a pane's
menus is open the tab's keys do nothing, so Escape closes it and stops no copy. It opens with the keyboard on its pane's
row, from the command line too, and gives it back there.

**Open Terminal Here**: Alt+T, or the item in a server pane's `≡` menu, goes to the terminal tab the files belong to and types
`cd "<the pane's folder>"` there. Enter is left to the user: a line that was begun there, or a program that reads what is typed,
would get it too, and nobody but the user sees that. The text goes in as a paste of one line does, and to this tab alone, also while input goes to all tabs. Nobody knows which
shell reads it, so the line is one that sh, bash, zsh, fish, csh, PowerShell and cmd read alike: double quotes, and a folder with a character in its path that any of them acts on inside those
(`"`, the curly `“` `”` `„`, `$`, `` ` ``, `\`, `!`, `%`, a control character such as a line break), or that is not UTF-8, is refused: `<folder>: cannot be typed into a shell`. On a Windows server (`/C:/…`)
it is `pushd "C:/…"`, which changes the drive too in cmd, and `[` and `]`, which PowerShell takes for a pattern, are refused as well. While a full-screen program
has the terminal (vim, less, but tmux too) letters would be its commands: `a program fills the terminal · nothing was typed`. A tab without a shell, closed or on another server
says `the terminal is not connected · nothing was typed`, and this PC's pane `only a server's folder can be opened in the terminal`. All of these leave the user in the file tab.

**Filter:** Ctrl+S (Ctrl+F only means find) opens a strip at the bottom of the pane in use, `filter`, a
field, `3 of 14` and `×`, and the list shows only what fits as it is typed. Plain
text fits anywhere in a name; a word with `*` or `?` in it is a pattern for the whole
name, one that ends in `/` or `\` is for folders alone, and several stand with `;`
between, all ignoring case on both sides. Files and folders are both filtered, and `..` is not shown while anything is typed
(Backspace still goes up). Nothing fits: the list is empty and `0 of 14` is in `Warn`.
- Enter, Down or Tab in the field gives the list the keyboard, on the first row
  that fits unless the keyboard's row does; the filter stays on, and Ctrl+S goes
  back to the field with its text selected. `×`, or Escape in the field or in that
  list, shows everything again and closes the strip, and the keyboard's row stays;
  this comes before Escape's stopping of a copy. An empty field left by any key or
  click closes the strip.
- **What is not shown is never acted on.** A mark on a row the filter hides rests:
  it is not in the selection, the status or any command, and it is back, still a
  mark, when its row is.
  A plain click clears the marks shown, not those at rest.
- With no mark shown the keyboard's row, or the first that fits, is selected as an arrow does it. In the field
  the keys for files (F2 to F8, new file, copy name and path, name to the command line, permissions)
  do nothing: Enter first. One press does one thing: Enter or Escape held on from a field or a dialog neither
  opens the row, closes the filter, stops a copy nor runs the command line.
- A file made or renamed to a name that does not fit is not shown, and the status says `<name> is there ·
  the filter hides it` in `Warn`.
- A re-read keeps the filter and what fits it, a new file that fits appears; opening another
  folder in any way closes it. Swapping the panes takes the strip along with its
  rows. Marking by pattern, turning the marks around, compare's marks and copy name
  see the shown rows only.

**Favourite folders:** a star beside the pane's drop-down, `☆`, and `★` in `Warn` in
a folder that is one. A click on it, or Ctrl+D for the pane in use, opens a menu:
this PC's favourites under `this PC`, then those of the server connected under its
name, in the order they were added, the first nine with the keys `1` to `9`
through both; a line; and last `Add <folder>` (`A`), or `Remove <folder>` (`R`)
when the pane's folder is a favourite. Delete takes out the favourite the keyboard is on, also one whose folder is gone, and the menu
stays open with the keyboard on the next one; on `Add` or `Remove` it does nothing. A dim last line says so while there is a favourite:
`Del removes the line you are on`. A long path keeps its start and its end with
`…` between, the whole one in its tooltip. Picking one shows that side and folder
in that pane, with the keyboard; one that does not open says why and the pane stays as it was,
and the favourite stays too; a server's is listed without a connection as well. The list of drives cannot be one (the item is greyed: `Add this folder`).
They are kept in `favourites.json` beside `settings.json`: this PC's, and a server's by
`user@host:port`, so two sessions to the same place share them; paths only, never a
secret. The file is read each time the menu opens and written at once, through `SafeFile`,
so two windows or two builds see each other's; one that cannot be read is kept as
`favourites.json.bad`, the menu starts empty and the status says so. It is not in an export (4.4).

#### 7.1.4 Compare, and permissions

**Compare the panes:** Shift+F2 compares the two folders shown, by name, size and
changed time, without opening the folders in them. Both folders are read again first, `comparing…` in the status line meanwhile; when one cannot be read, another folder is opened, the panes are swapped or a row is held meanwhile, nothing is compared. In each list a sign stands before
the name: `+` in `Ok`, only on this side; `›` in `Warn`, newer than the other one; `≠`
in `Bad`, the same time and another size, on both sides. The older of two gets no sign; what is
the same is in `Dim`. Times within 2 s are the same (as `overwrite older` has it).
Names are matched ignoring case when one of the sides is this PC or a Windows server (`/C:/…`). Two links of one time are
the same only when both targets are known; else `≠`, as nothing says they are. A folder
on both sides is neither the same nor different and gets no sign; one on a single side gets
`+`. What has a sign is marked in its pane, in place of the marks there were, ready for F5. The files here are asked in the
background, so on a slow network drive the signs and marks can come a moment later; another folder or `×` stops it, and when
rows change meanwhile only those are asked anew. A half file (synchronise, below) gets no sign and no mark.
- A row over the key row, as a copy has, says `compared`, `+ 2 on one side only`, `›
  1 newer`, `≠ 1 differs, same time`, each left out when it is none, and `1 the
  same`; `compared · the files are the same` when nothing differs; and `×`.
- The signs follow: when either folder is read again (a copy has ended, a file was
  written) they are worked out anew, but no mark is set or taken. `×`, or another
  folder or side in either pane, takes the signs and the row away; swapping the
  panes keeps them. Shift+F2 again compares and marks afresh.
- Both panes in one folder say `both panes show the same folder` in `Warn`, the list
  of drives `the drives cannot be compared`, a folder still being read `a folder is still being
  read · nothing compared`, and without a connection `not connected to <host> · nothing compared`.
- While the panes are compared `Dim` means the same and nothing else: a hidden name that differs is
  not dim. What the filter hides is compared too, and is not marked.

**Permissions:** Alt+Enter, or `Permissions…` in the row menu, opens a dialog for the
selected names on the server; on this PC it says `only a server's files have
permissions to change` in `Warn`. Title `permissions of <name>`, or `permissions of 3 files
and 2 folders`. One row each for `owner · <name>`, `group · <name>` (the names left out when the
selected ones differ) and `everyone else`, with the boxes `read`, `write` and `run`;
then `as a number`, a field that follows the boxes and they it, and after it
`rwxr-xr-x · was rw-r--r--`.
- Several names that differ in a box show it as neither on nor off, and that bit is
  left as it is on each until the box is clicked; the number is then empty, and
  typing one sets all nine.
- The number is three octal digits, or four, whose first is the set-user, set-group and
  sticky bits; these are kept as they are on each name unless four are typed. Anything else is refused under the
  field and `Change` is off.
- With a folder among them a row `folders` has the box `also everything inside`, off.
  Inside, `read` and `write` go to files and folders as they are set, `run` to folders only:
  a file keeps its own, so that no text file becomes a program; a `FieldNote` under the box says
  so. A typed number goes inside as a whole (`600` has to mean that nobody else reads what is
  there, whatever the folder had), also when it is the folder's own; of the boxes only those that were
  changed: what was left alone there is left alone here. The first of four digits never goes inside. A link is never followed and never changed, at any depth; a selected one is left
  out and the status says `<name>: a link has no permissions of its own`.
- `Change` (Enter) closes the dialog and the work runs in the background on a channel of its own,
  the folder before what is in it when it gains `read` or `run` for its owner, after it when it loses them.
  The status says `changing permissions · 120 done` and at the end `permissions of
  <name> changed` or `permissions of 340 names changed`, with ` · 2 failed: <name>:
  <reason>` in `Bad` for the first (inside a folder with the folders before it); the pane then reads its folder again. A second Alt+Enter meanwhile
  says `permissions are still being changed`. Escape in a list stops it when no copy runs, which it would stop first, and the status says so meanwhile, `changing permissions · 120 done · Esc stops` (` · stopping` then, until the names under way are done), and
  after it `stopped · permissions of 120 names changed`; what is changed stays so. Closing the tab stops it too. In the dialog `Cancel` and Escape change nothing.

#### 7.1.5 Search

**Search**: Alt+F7, or `Search…` in the `≡` menu, opens the window `search`:
`in`, the folder of that side; `name`; `with this text`; the box `also in the folders inside`, on; a list of what was found
with `name`, `folder`, `size` and `changed`; a line `4 found · looked at 1,240 files`; and `Go There`, `F3 View`, `Close`. The
keyboard starts in `name`. Enter in a field, or `Search`, starts; the button is `Stop` meanwhile.
- `name` is written as the filter's: plain text fits anywhere, `*` and `?` make a pattern for the whole name, `;` stands between
  several, a `/` at the end is for folders alone; case is ignored; empty fits all. A note under the field says `any part of it, or *.log;*.bak`. `with this text` is found in a file's bytes as UTF-8, or as
  UTF-16 when the file starts with its mark, ignoring case, in files of any size; with a text no folder is found. Both empty say `type a name
  or a text`.
- What is found comes into the list at once, in the order it is found, while the search goes on in the background, the server's on a
  channel of its own, several folders at a time there, those nearest the top first; the window, the terminal and a copy go on: with a text no more is on the way than for a copy. A server that
  leaves a question on it without an answer for three minutes ends it, `stopped: the server did not answer`; from the fifth second on the line says how long it has been silent, ` · waiting for the server · 40 s`, until the next answer comes (a folder answers with its first names; it answers one after the other, so behind slow folders the others wait too). No link is followed, a link's own name can be found. A folder that cannot be read, or a file when there is a
  text, is counted: ` · 2 could not be read` in `Warn`. For a text only ordinary files are opened, on the server none in `/proc` and none the list gives 0 bytes (some of
  those never end; on this PC the list can be behind for a file that a program has open, so they are); a file that is only in the cloud is not fetched, it counts as not read. After 10,000 it stops and says `10,000 found, and there may be more`.
- `Go There`, Enter in the list or a double click closes the window and shows the folder in the pane it was opened for, on that
  file. `F3 View` (F3) shows a file in the viewer or the program Settings names; when the app's viewer closes, the window is back as it was.
- Closing the window (Escape, `Close`, `×`) stops a search and keeps what was found: opened again while that side is in the folder
  searched or one inside it, the window is as it was; elsewhere `in` is the new folder, the other fields stay and the list is empty. Nothing is kept when the tab closes.
  A lost connection says `stopped: connection lost`, and what was found stays.

#### 7.1.6 Rename many

**Rename many**: F2, `F2 Rename…` or the row menu's `Rename…`
with more than one marked opens a window `rename 4 files in <folder>` (`3 files and 2 folders`), on this PC and on the server. It has `new name`, `ending`,
`number [C]` (`start at` 1, `step` 1, `digits` 3), `search and replace`, `letters` and `saved`; a list with `old name`, `new name`,
`size` and `changed` in the pane's order; a line that counts; and `Undo`, `Rename`, `Close`. The keyboard starts in `new name`, all of it selected.
- **Codes,** Total Commander's: `[N]` the old name without its ending, `[N3]` its third character, `[N2-5]` the second to the fifth, `[N2-]` from the
  second on; `[E]` the same for the ending; `[C]` the number; `[Y]` the year (`[y]` two digits), `[M]`, `[D]`, `[h]`, `[m]`, `[s]` of the changed time here, two digits each,
  and any of them together, `[YMD]`, `[hms]`; `[[]` and `[]]` are the brackets themselves. Anything else in brackets says `[X] is not a code`. The buttons `[N] old name`,
  `[N1-3] part of it`, `[C] number`, `[YMD] date`, `[hms] time`, and `[E] old ending`, `[E1-3] part`, `[C] number`, put theirs where the caret was, with the
  numbers of a part selected. The ending is what follows the last dot; a folder, and a name whose only dot is its first character, has none, and a folder never gets one.
  An empty ending leaves the dot out.
- **In this order:** the codes, search and replace, the letters. `search for` is plain text, or with `regular expression` .NET's, where `$1` in `replace with` is
  the first group; `only the first`; `Aa match case`, off; `also in the ending`, on: the name with its ending is searched as one. An expression that is not one, or takes too long, is said beside it.
  `letters`: `unchanged`, `all small`, `ALL CAPITALS`, `First big`, `Every Word`; the last two make the ending small.
- **The list** changes while something is typed. What is new in a name is in the accent colour, a name that stays is in `Dim`, and what is wrong stands behind it in `Bad`: `is there already`
  (a name in the folder that is not itself being renamed to another), `two get this name`, or why the side cannot hold it. The line says `3 names will change · 1 stays`, or
  `1 name is taken` (`2 names cannot be used`) ` · nothing is renamed until it is put right`; `Rename` is off then, and when nothing would change.
- **Rename** (Enter in a field too) reads the folder again first and starts only when every name is still free and every old one there. Names that take each other's places, or move up one, work: what is in
  the way goes first, a circle by way of a name of its own that nothing has. It runs in the background, `renaming · 120 of 1,000`, and the button is `Stop`. A name that fails is said in its row,
  the others go on; nothing is ever replaced, and none is left with the name in between. Then the line says `4 renamed`, the window stays, the list has the new names as the old ones, and
  `Rename` stays off until something in the window is changed, so that a second press does not do it twice.
- **Undo** gives the names back that the last `Rename` changed, as far as they are still there and the old names free, and says what it could not; again for the one before, to the names
  the window opened with. After a lost connection the folder is read first, so that a name the server changed without its answer arriving is known by the name it has, when size and time are the ones the window shows; what was not reached stays for the next Undo. `Close`, Escape or `×` closes, a rename that runs is stopped after the name it is at. The panes are read again and the marks follow to the new names, unless the window was closed
  meanwhile. When the app closes, a renaming is stopped the same way, and waited for (as a copy is, below), 5 s at most. There is no undo once it is closed.
- **Saved:** `Save…` asks a name in the place of the list of saved ones: Enter keeps all the fields under it, one of the same name is replaced, Escape leaves it. Picking one fills the
  fields, `none` puts them back as at first, `Delete` takes the picked one away. They are in `settings.json` (`renames`), at most 50, and travel with the settings (4.4).
- A tab whose connection is lost meanwhile says `stopped: connection lost`, and what was renamed is listed so.

#### 7.1.7 Synchronise

**Synchronise**: `Synchronise…` in the `≡` menu, and in the row a compare shows, opens a window
for the two folders shown: `synchronise <folder> and <folder>`, a server's with its host before it; `which way`; the box `also the folders inside`, on; `skip`; one list of what differs, the left
pane's file, the arrow and the right pane's, each with size and time; a line that counts; `Start` and `Cancel`.
- **Which way:** `both ways, the newest wins` (at first), `only to <right>`, `only to <left>`, `make <right> exactly like <left>` and
  `make <left> exactly like <right>`; the names are the sides', or `the left side` and `the right side` when they are the same. Both ways: the
  newer replaces the older, and what is on one side goes to the other. Only to a side: the same, but nothing goes the other way, and what is newer
  there is left alone. Exactly like: whatever differs is replaced, also by an older one, and what the other does not have is deleted there.
- **What differs** is decided as compare does (2 s, sizes, names ignoring case when a side is this PC or a Windows server), by names in the same folder
  on both sides at every depth. A folder that only one side has is one line, `img\ · 12 files`, and goes with everything in it; it is read to the
  bottom all the same. A file here that has a partner is asked for its size and time itself: Windows' list of a folder is behind for a file a program
  still has open, or one changed through another hard link. Compare does the same. Names that differ only in case keep the spelling of the side that is written to. Links are left out and counted
  (`3 links left out`; one that WSL made on a Windows drive is a link too, and its sockets and pipes and the Store's stand-ins for programs are no files, though the panes show and move them all as
  empty ones), and a folder with a link in it is never deleted; a file on one side with the name of a folder on the other is shown and always left alone.
- **`skip`** takes names to leave out as the copy dialog's does (`.git/; node_modules/; *.log`, a `/` at the end for folders). What it names is left out on both sides before it is read, at every depth,
  and counted, `5 left out`, a folder as one; a folder with something left out in it is never deleted. A changed `skip` reads both sides again, when typing has stopped for a moment or at Enter, which
  does not start then; a pattern that is none is said as in the copy dialog, and `Start` is off. The field keeps its text for the tab's next synchronise.
- **Size and time** of both files stand in the line. Two short times that read the same are shown longer on both sides, `3 dec 14:05`, `2025-06-01`, and with the hour when that is the same too. A file that
  an older one is to replace has ` · newer` in `Warn` behind its time.
- **The arrow:** `→` in `Ok`, `←` in `Warn`, `?` in `Bad` (the same time and another size, so nothing says which is right), `–` in `Dim` for left alone, `×` in
  `Bad` on the side where it is deleted. A click on it, or Space on the line, goes to the next one that is possible there; Enter on a line does nothing. A line changed by hand stays so until
  `which way`, the box or `skip` changes. The line counts `→ 3 to web-01`, `← 1 to this PC`, `× 2 to delete on web-01`, `? 1 to choose` and `212 the same`, each left out when none; behind the files that go to a side stands in `Warn` how many go over a newer one, `, 1 older than what it replaces` (`2 older than what they replace`). Every number is of files, those in whole folders too; a folder with no file in it counts as one.
- Both folders are read in the background, `reading · 120 folders`; `Start` is off until then and when there is nothing to do. What is still `?` is left alone. A
  folder that could not be read is said, and nothing in it is copied or deleted, on either side.
- **Start** closes the window. With files to delete, or a newer file to be replaced by an older one, it asks first, in the window: the list shows only those lines, their arrows
  off like the fields above, and the line under it asks in `Warn` `copy 13, replace 1 newer file with an older one and delete 1 on web-01? it cannot be undone` (each part left out when there is none; on this PC
  `… move 2 to the Recycle Bin?`, and `it cannot be undone` only when something is replaced so or deleted on a server), with `Copy and Delete`, `Copy` or `Delete`, whichever it does, and `Back`, which has the
  keyboard. `Back` or Escape shows the whole list as it was, every arrow turned by hand too; `×` closes the window. Then it is a copy like any other: its row, its stopping, its list of failures. Copies come first; the deletes only when every copy is done
  and none has failed, was skipped or was stopped, and otherwise the status says `nothing deleted: not everything was copied`. A copy that only could not keep the old file's access rules (7.1) is done.
- **Nothing is replaced or deleted that is not as the list showed it:** a file whose size or time has changed since, on the side that is written to, is left alone and counted as a failure, `<name>: changed
  meanwhile`; so is a file that has come where the list had none, and a folder to delete in which anything is new or changed. This is looked at right before
  each file, in every direction. A copy keeps the changed time, so the same two folders synchronised again have nothing to do.
- A file on the server that a copy from this tab left half written (`incomplete on the server`, below) is newer than the whole one here. It is shown and always left alone,
  `a copy over it was cut: check it and copy it again`, until a copy has written it whole or both sides are the same. A folder that only the server has is left alone too when one is in it,
  `a cut copy left a file in it half: check it and copy it again`: copied, it would be here as a whole one, and it may be the only one there is.
- Both panes in one folder say `both panes show the same folder`, one inside the other `one folder is inside the other`, and a folder being
  read or a lost connection say what compare says.

#### 7.1.8 A folder read again

A re-read of the same folder keeps the selection (by name, on this PC too with its capitals: a folder there can tell
`Notes.txt` from `notes.txt`), the keyboard row and
the scroll; when the keyboard's row is gone (deleted, moved, or removed by another program) the next
row still there takes its place, or the nearest one above, and when everything selected is gone the
keyboard's row is selected; the rows are built in one go and the selection put back in one
change, so a folder of 20,000 entries with every row selected re-reads without
the window stalling. A re-read that finds the folder as it was (the same names,
sizes, times and kinds, the same sort) leaves the rows, selection and keyboard
as they are.
The panes notice changes on their own: this PC's folder is watched, and a
file another program writes, renames or deletes there shows within about a
second, read again at most every 500 ms, or every 2 s while this tab
copies into the folder (the copy shows its `.shh-part` growing); a change waits
while a folder is opening, a row is pressed or dragged, the row menu is open, the path or a name is
being typed, and while the tab is hidden (it is read when the tab is shown). What is read again for another reason (the tab is shown, a copy or a command has ended), on the server's side too,
also leaves the rows alone while one is pressed or its menu is open, and is read once more after that (not when a name waits to be selected, after F2 or F7). A double click opens a name only when both presses were on it. The
drives list and a folder Windows cannot watch are read again only by Ctrl+R and after a copy or a command. The
server's folder is read again each time the file tab is shown, while it is
connected.

#### 7.1.9 Copying: what is asked

**Copying:** F5, F6, their buttons, the row menu's `Copy…` and `Move…`, and
F5/F6 on the command line open the copy or move dialog; drags, drops from
Explorer and typed commands start at once. The dialog is a page in the app's
one modal dialog: title `copy <name>` for one item (else `copy 3 files and 2
folders`, `copy 3 files`, `copy 2 folders`; `move` for a move), a `to` field
for one item or `to folder` for several, `only` and `skip` filter fields for
several items or a folder, `if it exists` with `ask`, `overwrite`, `skip`,
`overwrite older` (`ask` at opening), an information line, and `Copy`/`Move`
and `Cancel` buttons. The path field has the keyboard; for one item its name
is selected (a file's without the extension, as F2 does), for several the
whole path. Enter copies; Escape, `Cancel` and `×` do nothing to any file. The
path is on the target pane's side: for one item its last part is the new name,
or, when the path ends with a separator or names a folder that is there and is
not the item's own name, the item goes into that folder under its own name;
for several it is the folder. A path that is not absolute starts at the target
pane's folder and `~` is home. The folder must exist, else `<folder>: there is
no such folder` is shown under the field and the dialog stays; a name Windows
cannot hold is refused in the dialog when the target is this PC. A copy or
move in the same folder under a new name works; under the same name, also in
another case, it is skipped `the same folder`. A file `x.shh-part` copied or
moved to `x`, on one side or between the two, is skipped `the copy itself uses that name`
(ignoring case) before anything is touched, whatever the folders: that is the part name the copy writes, and one folder can
have two names (F2 renames such a file). Any other file whose name on the target side would end in
`.shh-part` is skipped, marked by itself or inside a folder that is copied file by file: `a part of a copy that is not
whole`, or, when only the new name ends so, `a name that ends in .shh-part is the copy's own`. The copy of its neighbour
`x` writes and removes that name itself. Synchronise leaves such a file out (one inside a folder is counted as left out),
and F4 opens none: a cut copy would go on behind the edited bytes. On this PC a path such as `D:sub` or
`\sub` is refused with `type the whole path`, and `D:` is the drive's root.

Filters are lists separated by `;` with `*` and `?`, ignoring case on this PC
and the server (a leading dot is an ordinary character). Each is for the whole name, unlike a pane's filter: a word that fitted
anywhere would leave out files nobody meant. The fields' tooltips say so. `only`: a file must
match one pattern; folders are always entered. `skip`: a file that matches is
left out; a pattern ending in `/` or `\` is for folders, and a matching folder
is left out with everything in it. Both apply to the selected items and at
every depth. A folder with no matching file is still made; a move leaves the
left-out files where they are and so the folders that hold them. What a filter
leaves out is not a problem and is not listed one by one: the report says
` · 5 left out` after the skipped part and before the failed part, with
nothing else to say `nothing copied · 5 left out`; folders that were copied or moved with no file in them count as folders (`2 folders
copied`, `1 folder moved`; copied ones only when nothing was skipped and nothing failed), and only a copy that did nothing says `nothing copied`; a folder left out counts as
one (not its contents), and the progress count and total count only what
matches. `if it exists` holds for the whole batch: `overwrite` replaces the
files there with no question, `skip` leaves them with no question, and
`overwrite older` replaces only one more than 2 s older without asking, else
skips it `not newer`.

#### 7.1.10 The copy itself

**The copy itself:** when confirmed, F5 (or `F5 Copy…`) copies the pane in use's selection to the other
pane's folder in the background, one file at a time except small ones: files
of 1 MiB or less go six at a time on the copy channel, since their time is
round trips, not bytes (marked files on a server are deleted six at a time for the same reason, and what could
not be deleted is named in their order), while a link or a bigger file waits for them
and keeps its place. A folder copied between this PC and a server does not wait: its small files go beside the last ones of the folder before it. It does wait, as any other folder does (a move's,
Synchronise's, one copied within the server or this PC), while a file is still to be asked about, after one that failed in a way that needs a new file channel or had no answer, when a file of the same copy has its name there (`x` and `X` on the server are one name here), and in a download
on a line where what the small files asked for takes more than 15 s. A file of up to 64 MiB that is moved within the server is a rename and goes with them once the rename of one at least a quarter as big there took less than a second (some servers copy the file for it), but steps
aside when it turns out that it has to be copied. Together the files going up have no more sent and not yet confirmed than one big file has, so typing in
the terminal stays quick. How much that is follows the server's answers: less when they come more than 100 ms later than the fastest, and when it is
already the least and they stay slow for 2 s, the line has become slower and their time is the new normal. A new run, and one after a
reconnect, measures afresh. Reads from the server are 64 KiB each. From a server, a small file
starts beside others only while what they ask for comes within 15 s at the line's present speed: on a line of a few KB/s they go one or two at a time (more when they are tiny: 64 KiB in all may always be asked for), or each
would wait behind the others for longer than an answer is waited for. A bigger file has no more on the way either than comes within 15 s, but always one read; nor have a comparison, a copy between
two server folders through this PC, and the viewer with its find and the file fetched for a program of your own (the viewer always four reads of 32 KiB, a file of up to 1 MiB for a program all at once).
Below some 1 KB/s one read alone takes longer than that wait, and a file of more than some 60 KB fails; the viewer fails below some 2 KB/s,
and a file of 1 MiB for a program below some 17 KB/s. A small file
that meets one already there steps aside: when the small files in flight are
done, those are asked about one at a time, in the order of the files, and an
`… All` answer settles the rest; so a new small file after a question answered
`Cancel` may already be copied, also a few in the next folders. A copy, move or delete
shows in a row of its own between the panes and the keys: on the
left `<name> → <folder>`, on the right `61 % · 1.9 of 3.2 GB · 11.0 MB/s · 2 min
left`, along the bottom edge an `Acc` line as long as the share done, and a `×`
that stops it, as its tooltip says (Escape in a list also stops it). Where the tab is too narrow for
all of it the parts go in this order: the speed, the route, the sizes, the file
count, the folder, the time left; the name (cut with `…` at the end), the
percentage and the `×` always stay. After Stop the right says `stopping · 5 s` until the copy has ended. While it waits for a server that did not answer the last one, the right says only `waiting for the server · 12 s`. When done the row says
`CopyReport.Summary` after a `✓` in `Ok`, or after a `!` in `Bad` with the
row's border and the words in `Bad` when a file failed (no mark when it was
stopped or nothing was copied, moved or deleted); it stays until its `×`
or the next copy. The skipped, the failed and then the grown names are in its
tooltip, at most 20, and under the row after `Show` (`Hide` closes the list
again): one inside a copied, moved or deleted folder with the folders from the marked one on before it, as its
side writes them (`site/a/index.html`, `site\a\index.html`). After a copy or a move in which something failed,
`Try Again` stands before `Show`: it copies or moves only what failed, to the same place, with the same `only`, `skip` and `if it exists`. Files dropped
from a mail or a zip folder have none: what they were copied from is gone when the copy ends.
Of a folder that is what did not come from it, at every depth: its other files, and new ones, are left alone, and a moved
folder goes once nothing is left in it. What was not reached when the server was gone, a copy that waited behind it too, counts as failed; a copy whose question still stood open when it was
connected again is stopped, with those behind it. What was skipped, left out or stopped does not, nor
does a file that came without its old access rules; a delete is not tried again. Each file is looked at anew: `overwrite`
replaces without a question only the file that was there the first time, and asks about another one or one that has changed since; where nobody had looked yet it is as the first time. An answer given to a question, an
`… All` too, was for that time: it is asked again. The row then tells of these files only, and has `Try Again` again while some of
them fail. It is there as long as the row, also after a reconnect; while the server is away it says `not connected to <host> · nothing copied` (`nothing moved`) in the status and the
row stays.

#### 7.1.11 A copy the connection cut, replacing, moves and links

**A copy or a move that the connection cut goes on by itself** once the files are open again on a new connection: what `Try Again` would copy or move, in the
same way, with the batches that waited behind it, and a question where `Try Again` would ask. Until then the row says ` · goes on when <tab> is connected again` after its result, not in
`Bad` but for the `!`, and has no `Try Again`; its `×` means that it does not go on. Once it goes on, `went on after a lost connection` stands before the
percentage (the first part to go in a narrow tab) and at the end of the result, whose count is then of the rest only. It goes on by itself once more only when the time before brought a
file, or more of one that the next copy continues; else the row stays with `Try Again`. The row has `Try Again` too when the terminal tab is closed or
reaches another server. These do not go on by themselves: what was stopped, a copy whose question stood open, a delete, an edit's save, a copy after which the user has begun
another copy, move or delete, and one that ended because the server did not answer or closed only the file transfer.
While the share is known the tab's badge says it: `copying 61 %`. A
batch of files counts the whole batch: `<name> → <folder>`, `37 % · file 12 of
340 · 1.2 of 4 GB · 11.0 MB/s · 3 min left`. A batch with a folder in it walks
the whole tree alongside the copy (the copy starts at once) and, once the
listing ends, counts from then on as a batch of files; until then it says
`file 12 · 1.2 GB so far · 11.0 MB/s`, with no percentage and no line, rather
than inventing a total. A server file's edit (F4 and its saves) goes through the
same queue but is not a copy to the user: its progress shows only once it has
taken half a second, and its result is the edit's own line or row (below), never
this one. Only files are counted: a link, which the copy skips, is
not. A folder that cannot be listed is left out of the
count, as the copy will report it; the listing stops at 200,000 files and
leaves the so-far line. If the count is smaller than what is already copied,
the total is shown as what is already copied and no time left is shown. A
one-file copy keeps the line above. A new file is `<name>.shh-part` until it is
whole, then renamed into place; a replaced server file is written to the part
file too, which has the old file's permissions from the moment it is made (and
owner and group, where the server allows; the permissions are set again after
the upload, since an owner change and the writes clear setuid and setgid; when more than a second has passed since the old file was looked at they are asked for again first,
and what was taken away meanwhile stays away; with another owner or group by then, only what both sets allow), and
renamed over the old one, so a failed or stopped copy leaves the old file
whole. It is a new file: extra access rules (ACLs), which SFTP cannot tell, and other names of the same file (hard links) are not kept, and the file's group may then have more access than those rules gave it. On this PC the same: the part file has the old file's access rules before its
first byte, those a file brought along from another folder too, so a private file
stays private; for a link
they are those of the file it leads to, when its drive has such rules. Where they cannot be kept (the user may not
read them, or could not put a file with them in place) the copy is made and the result
says `the old file's access rules could not be kept · it has the folder's`. The part file is always made new, never opened when something of that
name is there, and what it gets (its content, permissions, owner and time) goes
through the one file that was opened, never by its name again: whoever may
write in that folder cannot point a copy at another file by putting a link in
its place. Only on a server that cannot do that for an open file is it done by name, once
the name has been seen to be a plain file still; and one that knows a new file
only when it is closed (a cloud storage behind it, never OpenSSH) gets the whole
rest by name. A server that is not OpenSSH may not know "only a new one": there,
and before a file is replaced, what has the part's name is removed first. A download takes the server file's size and time when it starts and
again when it ends, and reads no further than the size it started with. A file
that is larger at the end has grown (a log): the copy is kept, with what the
file held at the start, and the result line says `<name> grew during the copy`
(several: `<N> grew during the copy`; its tooltip, and a typed copy's list,
name each). Any other difference fails the copy as `it changed during the copy`
and its part file is removed. A copied file of
1 MiB or less, with no part file here, takes its start from the listing it was
chosen from, one request a file less (and an OpenSSH server is asked for its size and time at the end right behind the close, with no wait between them); when its end differs from that listing (an
old listing, or a change during the copy), its part is removed and it is copied
once more with the server's size and time taken at the start, and only that copy
can fail as `it changed during the copy`. A move to this PC is checked the same way
before the file has its name; then, right before the original goes, once more: a difference there
keeps both and reports `copied, but it changed meanwhile: the
original is kept` (so does a log that has grown; over an old file here, whose place only a whole one takes, it is
`it changed during the copy`). An original that is gone by then leaves the copy, when every byte came: it is the only one. A move to this PC, or between two drives here, writes the
copy to the disk before the original is removed; when that fails the item
fails with the reason and the original stays.
When a copy fails because the connection or the
server failed, its part file is kept. The next copy of the same file to the same
place continues from the part's length when the source's size and time are what
they were and the part's first and last 64 KiB are the source's own (files unpacked from one archive all have one
time); otherwise, also when the server does not let the part be read back, it starts again and replaces the part. Of a download's part 16 pieces of 64 KiB,
spread evenly from its start to its end, must be the source's own, and until the app ends it is known which server file it is of: another one, from another folder, account or server (by its host key), always starts again.
So does one whose part has the access rules of an old file here that is gone by now. For an upload the source's own change time, which
Windows keeps and no program puts back, must be the same too, the part must have the owner, length, changed and access time it was left with, and it goes on 1 MiB before the last byte the server confirmed (up to 4 MiB on a
line that lets so much be on the way; with less confirmed it starts again); over a file already there the part must
also have that file's owner, group and permissions as they are now, and the drive here must keep a change time. A move starts over, in both directions, as its original is deleted after it; so do an edit's save and a file reached through a
link on the server. A download of a file over 1 MiB that is stopped keeps its part in the same way, whatever stops it: `×`, Escape, `Cancel` in a question, a reconnect, its tab's
or the app's end. The result then says `stopped · the part is kept`. It is the file `<name>.shh-part` beside where the whole one goes, and stays until the file is copied to that place again (which goes on with it, or
begins anew and replaces it) or somebody deletes it like any file: nothing else removes it, however old, as only the user knows whether it is still wanted. A stopped upload, move, edit or smaller file, and a
failure on this PC's side (a full disk), still remove the part. The end of the app (the last window, Exit, `Restart Now`, a sign-out) stops
its copies and waits until that is done, 5 s at most for all of them and a renaming together, 3 s at a sign-out. A file here that is read-only is refused before its first byte comes, `it is read-only`. When another program holds the
new part, or the old file here, as the part is put in place or a file is moved over it on one drive, it is tried again for up to a second (once in vain, the rest of the copy no longer waits); then the item fails as `it is open in
another program`, or as `changed meanwhile` when that program has saved the old file by then, and a downloaded part of more than 1 MiB stays, complete, so that the next copy only puts it in place (not for a move). A
download's part is marked with the source's time when it is kept, so it
continues after a restart too; an upload's part is remembered by its file tab, so
it continues in the same run of the app, a reconnect included, when the part is
still its owner's and no shorter than it was left (a file of 1 MiB or less starts
over). A new folder on the server is made with its permissions. A new file costs
four requests (a check, the upload, its time, the
rename); on an OpenSSH server, which does what it is asked in the order it is asked, its time and its close go
right behind its last byte (of a file over 1 MiB the time once the bytes are confirmed), with no wait between them, and the rename only once all of it is confirmed; there, in a folder that this very copy has just made, a file of 1 MiB or less and a folder go without the check (not in a synchronise): nothing can be
there yet, and one that somebody else puts there meanwhile stays, the file skipped `already there` and the folder continued into; the rename itself refuses a name that appeared meanwhile; a stale part
file is deleted and the upload made once more. A link, a folder that cannot take
the part file, an owner the server will not
set, or a rename the server refuses is written in place instead (decided
before the upload, except the rename). A file that was no link is written in
place only when the file that was opened is the one that was seen (owner, size
and time; for a link, the file it led to), else the item fails as `it changed on
the server`. A longer file is cut to the new length first (when the server refuses that, the item fails and the old
file stays whole), and the new bytes go over the old ones: it is never emptied first, so a file that is the source
itself under another name (a hard link in another folder, reached through a network drive) keeps its content. A server may empty a file when it is opened for writing, or say yes
to a new length and keep the old end: the copy then writes on, or says
`incomplete on the server`, never that nothing happened. A failure there says `incomplete on
the server`, also when the connection is lost, and for a copy from one folder
of the server to another (a source that changed meanwhile: `incomplete on the
server · changed during the copy`). The file tab remembers such a file, by its
folder with every link resolved and its name in any case, until a copy has
written it whole or the tab has moved it away or deleted it; copied or moved on
the server it is half there too. `Overwrite Older` cannot go by its time: it
skips it, on either side, with `a copy over it was cut: check it and copy it
again`. A folder of
the server can also be open on this PC, as a network drive: before a move over
a file already there, and before one is written in place, a small file is made
in the folder here and looked for in the server's (`<random>.shh-part`, gone
again at once). When it is there and the names are the same ignoring case, the
two are one file and it is skipped `the same file`. A drive that is neither a Windows disk nor a Windows share
(rclone, SSHFS, WebDAV) can keep a new file back for a while: when the small file is not there, the file here gets
another name for a moment (`<name>.<random>.shh-part`), and when the server's is gone then, the two are one file. This is asked
once for two folders. When that cannot be told
(no file can be made here, the names differ in one folder, or the file here cannot be renamed) a move keeps the
original and says `copied, but the original is kept: it could be the same
file`, and before a write in place the two are read and compared as far as they
are alike: with the same content it is skipped `the same file`. A folder
moved into one that was there is removed only when the two are known to be two.
An existing file asks first, by the name it has there, on a server by the name it is asked by (F5, F6 and drags; typed copies
overwrite), with `Overwrite`, `Skip`, `Overwrite All`, `Skip All`,
`Overwrite Older` and `Cancel`. It gives the size and changed time of both, with seconds when the minute is the same, and ends the
new one's with `newer`, `older` or `same time` (within 2 s). `Overwrite Older` holds for the rest of the
copy: a file there is replaced only when the one being copied is more than 2 s
newer, else skipped as `not newer`; the file the question was about is decided
the same way; the same time with another size is skipped. Size and time of both
are asked for right then, for the question too: the pane's list may be old (on
the server, what is in a copied folder was listed just before, and is not asked again). An existing folder is
continued into. A name Windows cannot hold is skipped with its
reason, for a copy, a move and a delete alike; one that is refused because the part's ending makes it too long (more than 246 bytes on a server, 246 characters here; a folder 255) says so, `the name is too long: 246 bytes at most`, and one the server lists and then does not find, as it is not UTF-8,
`the server does not find it by the name shown, which may not be its real one`; a selected link is followed to a
file (a link to a folder is skipped `a link to a folder`), links inside a copied
folder are skipped `a link`, and a device or pipe is `not a file`. A plain copy to this PC of a file under `/proc` or `/sys` that states a size of 0, of 256 bytes or of one page takes what comes until its end, 16 MiB at most (else `it does not end`), and its time may change meanwhile, unless exactly the stated size came; F4, when what came is not of the size the server gives, says `the server gives no true size for it · F3 shows it`, a move, and a copy to another folder of the server, the same without the last part, and a drag out leaves those of 0 bytes out with these words. A link here at the place of the copy is replaced, and the
question and `Overwrite Older` go by the size and time of the file it leads to. A file the server does not answer for
within a minute fails, and so may those that go beside it on the same channel when nothing of them moves either; the next ones go on over a new channel (a big upload, which goes alone, waits as long as the server needs). A server that
leaves three in a row without an answer or a channel, while nothing moves and no other file is answered for in between, ends the copy: its row says `stopped`, and the last
failed name is the first one left, with its folder, `left, and all after it: the server does not answer` (and each that still waited for its question, `left: the server does not answer`). A connection that goes ends it the same way, with `connection lost`; when only the file channel went, the reason the server gave stays. The changed
time is kept (on a server within what it can hold, 1970 to 2106). A server that refuses to set it gets the file all the same, and the result says ` · the changed time could not be kept`. One that tells no time is copied from by size alone:
the copy here has the time it was made, `Overwrite Older` skips what it cannot compare, comparing and synchronising take the same size for the same file, and a change of the same length is not noticed. A download stamps it on the open file before closing it, one round
trip less a file on a slow share (a stamp by path cost 23 ms a file on Z: over
VPN). On the server, a copy goes from one folder to another of the same server:
when the server offers `copy-data` (OpenSSH 9.0 and newer) the server copies the
bytes itself in blocks of 16 MiB on the copy channel, so the progress moves and
Stop works between blocks, and after every block the part's size is checked
against the bytes asked for so far (OpenSSH can answer success when its last
write failed on a full disk); otherwise the bytes go through this PC without
being stored here. The progress row ends with ` · on the server` or
` · through this PC`. A new file's part is made
with `FileMode.CreateNew` and mode 600 before its bytes go in, then the file
takes the source's `rwx` bits and changed time, a new folder takes them after it
is filled (the setgid bit the server gave it stays), and a replaced file keeps
its permissions, owner and group. A file there that is a link to the source is
skipped `the same file`; a destination written in place is never truncated
first. A source that changes during the copy fails `it changed during the copy`
and its part is removed; a part an earlier copy left is deleted, never
continued. A move on the server is a rename (a folder in one step, a link as a
link): an existing folder is continued into child by child with links included,
then the source folder is removed if empty; an existing file asks as anywhere
else, and `Overwrite` replaces it with posix rename, keeping the moved file's
own permissions (where posix rename is not offered the move copies and deletes
instead). When nothing is there, a plain rename refused for permission checks
that the name is free and tries posix rename once; its refusal is the reason,
or the first refusal when posix rename is not offered. The server's general
failure (such as between two disks) copies the item and then deletes the
original with the move check `copied, but it changed meanwhile: the original is
kept`; links inside a folder copied this way are skipped `a link` and the folder
stays. A move that has to copy over a file already there first checks through a
part name that the two folders are not one folder under two names: it deletes a
left-over part in the target, looks for that name in the source, and if it is
not there makes the empty part in the target and looks again. When they are one
folder the part goes and the item is skipped `the same file`; when no part can
be made or the file there is a link, that cannot be told, the file is written
in place, the original is kept and the item fails `copied, but the original is
kept: it could be the same file`. Paths on the server are resolved first for
`OnServer` items: both folders equal skips `the same folder` only when the new
name equals the old one ignoring case; with another name a copy or move in the
same folder works. A target equal to the item's own path or under it (at `/`
boundaries) skips `into itself`; so does a folder copied or moved into itself between this PC and the server, when a folder of the server is open here as a network drive: a folder on the way to the target that has the
source's name, and here also the top of a network drive, is asked, before anything is made, whether it is that one (from the server to here only when the rest of the way is in the source folder too, or it is the target itself). When the server refuses to say it, the
copy goes on, but for a folder on a network drive; when it does not answer, the folder fails. The
move-over-existing part probe is for equal names, ignoring case; with another
name nothing can tell whether the two are one file (a Windows server's short
names), so where the server has no posix rename the file there is written in
place and the original kept with `copied, but the original is kept: it could be
the same file`. Server folder paths and destinations are compared with case,
except on a Windows server (`/C:/…`); the new name against the source's name
ignores case on both sides. A non-empty filter makes a
folder move to a folder that is not there also create the folder, move its
matching entries one by one (links included), and remove the source folder
if empty. Between two folders on this PC, a copy uses Windows' `CopyFileEx` to
write `<name>.shh-part` (attributes and extra streams stay with the file;
progress and Stop work), compares the source's size and time before and after,
then puts the part in place with `File.Move`. A move uses `MoveFileEx` without
copy-allowed: a same-drive move is one rename, and when the rename refuses
another drive (error 17) the item is copied child by child, the source checked
against the copy, and the original deleted; a read-only original on another
drive stays, with the copy kept and `copied, but the original could not be
removed: …`; a read-only mark on a folder, which Windows sets for those with an icon of their own, does not keep the empty folder. A non-empty filter makes a folder move on this PC walk matching
children in the same way instead of one rename; each child is moved on its
own so left-out files stay in place and keep their folders. Before a move that has to copy over a file already there, it opens
the original for reading and closes it, holds the file there open with
`FileShare.None`, then opens the original again: a sharing violation means they
are one file, skipped `the same file`; when one of the first two opens fails
that cannot be told, the file is copied and the original kept with `copied, but
the original is kept: it could be the same file`. Existing files and
folders, links and Windows names are treated as above. A part copied from a
read-only file is read-only, so its attribute is cleared before deleting the
part. In a download and in a copy on this PC alike, what else has the part's
name is removed first: a file, a link (never what it leads to) or an empty
folder. A folder with something in it stays, and the item fails. Both folders'
final paths (links, junctions and subst drives resolved by
`GetFinalPathNameByHandle`) are compared ignoring case; equal folders skip
`the same folder` only when the new name equals the old one ignoring case. A target equal to or under
the item's own path at a path boundary is `into itself`. Two items of one name in one copy never write one file: the first to
start has the name, the other is skipped `already there`, in every direction (on a server that tells `README` from `readme`, exactly
that name). Two tabs of the app that write to one place on one server (one user on one address with one host key, and one folder also when a link leads there), by an upload or a copy on the
server, do not either: the second fails with `another copy is writing it`, until the first has ended (on a server that does not answer, up to a
minute after it was stopped or its tab was closed). A file that a typed `mput` or `mget` names twice is copied once. Work between two PC folders needs no connection: its batches do not
ping, pace, open a server channel or treat an error as the connection gone; ping
and pace begin at the first batch that uses the server, once per run, and always
ask the current connection. When the connection goes only waiting batches that
use the server end stopped; the others run. On reconnect every server batch,
running or waiting, ends stopped (wait up to 5 s for the running one), the copy
channel is always dropped, and the queue swaps to the new connection while
PC-to-PC batches carry on untouched; no server batch starts between the stop and
the swap, and a batch's gone only stops others while its server is still the
current one. After each queue both panes reload; nothing is selected in the
receiving
pane. While something of a copy, move or delete has moved in the last two minutes the PC does not go to sleep by itself, on battery as Windows allows it; the screen may go dark, and the lid, the power button and Sleep do what they always do. While copying the pill says `copying`, closing the tab asks `stop the copy
and close <title>?`, and the window's close question counts running copies, files open for editing, unsent edits and
terminal tabs. The local pane works throughout. A copy's folder names from the server are
checked before they are joined to a path here, a refused write ends its copy, a
failure does not end the rest of its folder, `Stop` empties the queue, an F5
during a copy joins it, a copy added as the queue ends is not lost, one added
once its tab is closing is refused as `stopped` and writes nothing, a part is
removed on a late failure, and closing the tab closes the channel off the UI
thread. A selected link is resolved to its target's kind, size and time; a
planted part link is removed as a link. F5 in the drive list says `a drive
cannot be copied`.

#### 7.1.12 Editing

**Editing:** `F4 Edit` (or `Edit` in the row menu) on a server file copies it
to `<root>\<8 hex>\<name>` (`SSH_EDIT_DIR`, else `edit` in the folder of this PC, 4.7), one
folder per file, opens it in the editor from Settings (5, `editor`) — Windows'
app for the type when that is empty, Notepad when Windows has none; a type
Windows would run instead (a program, a script, a shortcut, an installer: the
types in `PATHEXT`, the ones Windows lists as dangerous to open, and those that
connect, install or set something: `.rdp`, `.searchconnector-ms`, `.diagcab`, app
packages, themes, …) is never opened that way, here or in the local pane: its `edit` action is used, or
Notepad when it has none. A name without an extension as Windows sees it (none,
or one with a space in it: `README`, `release 1.2 notes`) opens in Notepad, since
Windows would run a `README.cmd` beside it; so does a web page, a drawing or an `.xml` (`.html`, `.htm`, `.xhtml`, `.shtml`, `.mht`, `.mhtml`, `.svg`, `.xml`) that Windows would open in a browser — and says
`editing <name> · each save goes back to <host>`. Every save is uploaded back
through the tab's copy queue, with the safe replace above, half a second after the
copy goes quiet; one upload at a time, and a save during one starts one more, so
the last bytes win. The copy is read, in one go and while the program may have it open, as Excel leaves a workbook, and a program can save
again in any way while a save goes up: that save starts anew with the new bytes, up to five times, before it is a failure. While another copy of the tab
runs, F4 says `<name> opens when the running copy is done` and a save `<name> is saved when the running copy is done`; stopping the copy does not stop them, and stopping the save itself takes a Replace back. Before uploading, a server file that changed since it was
opened (as it was when it was fetched, not as an older list showed it) or last uploaded (size or changed time) asks `<name> changed on <host>
since it was opened here · replace it with your copy?`, and one that is gone
asks `<name> is no longer on <host> · put your copy there?`; it gets the permissions it had when the app last saw it, from before its first byte (a server that refuses them gets the file all the same, and the line says `saved, with the server's own permissions`). It is looked at once more right before it is
replaced: changed while the save was on its way, it asks then, but once a save: a file that changes again after the answer is a failure. What the app's own last save left there is no change of
somebody else's: when that was cut, or its answer never came, the next one asks nothing if the file is as that save
left it; if the app could not see how it left it, it asks `the last save of <name> to <host> stopped half way · replace it with your copy?`,
and Cancel there keeps the row below. Two files of one name open at once are called by their whole path in every line and question; of two copies of one file (fetched again since it had changed there) the earlier one also
says when it was opened, `/etc/app.conf (opened 14:02)`. Questions of one tab's saves come one after the other. One that is a
link now, or no file any more, is not written: the save fails as `it is a link
now` or `it is not a file any more`, and when its folder, with every link
followed, is another one than when it was opened, as `its folder leads
somewhere else now`; `F4` on that row then fetches the file that is there now, and
the old copy stays watched with its unsent text (F4 on a file that is open asks
the server for that, 2 s at most); Cancel uploads
nothing, the line says `<name> was not saved to <host> · the save was
cancelled`, and the next change to the copy (or a Save and Close) asks
again; the watcher does not ask again about the same bytes. After an upload the
line says `<name> saved to <host> · HH:mm:ss`; a failed one
shows in a row of its own between the panes and the keys (above a copy's, when
both are there), with a `Bad` border and a `!`: `<name> was not saved
to <host> · <reason>`, `Try Again`, `Open Folder` (Explorer on the copy) and `×`.
It stays until that file is saved or the `×`, whatever is selected and whatever
the connection does; `×` only hides it, the copy stays and closing the tab still
asks; `Try Again` says `Trying…` while it does (behind a running copy that can take a while). Several say `<N> edits were not saved to <host>` with `Show` (the names
and reasons under the row) in place of `Open Folder`. While the row is there the
tab's pill shows a `Bad` `!` (a question's `Warn` one goes first) and its
`ItemStatus` says ` · not saved`; when the window is not in front the taskbar
button flashes until it is, whatever the bell setting. The next save, or `Try
Again`, tries again; a copy the editor still holds is tried every 500 ms for up to 10 s, then
the line says `the file is in use`. F4 on a file already being edited opens the
same copy again and downloads nothing, unless the server's file has changed since (asked, 2 s at most in all; without an answer the copy opens). Then, with nothing unsent in the copy and no save of it under way or failed, the
file is fetched afresh into a folder of its own, and the old copy stays watched and asks before a save from it; with something unsent the copy opens and the line says `<name> changed on <host> meanwhile · this is your copy`. A copy that is no longer here is fetched again; F4 in this PC's pane opens that file
where it is, copying and watching nothing. A link to a file is edited as the
file it points to, under that file's name, so a save leaves the link a link; a
folder, a link to anything else or `..` says `only a file can be edited` in
`Warn`; a file of 64 MB or more says `<name>: 64 MB or
more · too big to edit here` in `Bad`; an editor that did not start says `the
editor did not start: <reason>` in `Bad`. An edit whose copy was written after
its last upload or download is not saved yet: closing the tab asks `<name> is
not saved to <host> yet · save it and close the tab?` (several: `<N> edits are
not saved to <host> yet · save them and close the tab?`) with `Save and Close`,
which stops a running copy first and then uploads each unsent edit (the conflict
question still applies). If an upload fails or a conflict question is answered
Cancel, the tab stays open and says `<name> was not saved to <host> ·
<reason>` (in the row above, a cancelled one in its line); closing again asks again. With a running copy the copy's question
comes first and the edit line follows it. A file tab in which files were opened with F4 asks before it closes even when all is
saved, since the app cannot know whether the editor still has them: `2 files are open for editing · what the editor saves later no longer
reaches <host> · close?` (`1 file is open …`), with `Close`, and `Cancel` the default. What else there is to ask takes the place of
`close?`, so it is one question. A file whose editor did not start, and that nothing was saved to, does not count. A tab the app closes by itself asks nothing. The window's close question and Open
Layout count unsent edits across file tabs (edits, not tabs): `1 edit not
saved`, or `<N> edits not saved`, joins the other parts with `, `, and so does `1 file open for editing`, or `<N> files open for
editing`, before it; ` · what the editor saves later no longer reaches the server` then comes before the question. With an unsent edit the
action is `Save and Close` (window; ` · save and close all?`) or `Save and Open`
(layout; ` · save and open <name>?`). That action runs each file tab's Save and
Close; if a tab stays open, the window stays open (or the layout is not opened)
and that tab is shown; a second `Save and Close` or `Save and Open` while one
runs does nothing. Once a save of an edit has failed or been cancelled in this
run (the watcher's or a Save and Close), every later close question that counts
that edit (the tab's, the window's, Open Layout's) also offers `Close Without
Saving` (Open Layout's: `Open Without Saving`): an edit that can never upload
(a file the user may not write, a connection that is gone) must not hold the tab
or the window open. It keeps the local copy, lists the edit in
`unsent-edits.json` as logoff does, and closes (the layout's opens the layout).
Before any failure only the save action and `Cancel` are offered. Logoff cannot
ask: the unsent edits stay, and their list (host, server path, local copy) is
written to `unsent-edits.json` beside the copies, after any the run already
listed (list and copies that moved together, on a stick with another letter now, find each other); the next start says `1 edit was not saved to the server: nginx.conf on web-1` (or `<N> edits
were not saved to the server: …`, three of them by name, then `and 4 more`) with `Open Folder`, and deletes the list once the notice was
on screen; from then each copy is kept for another week, however old it is. The same moment writes `not saved.txt` beside the copies, for the user to read: each edit's place on
its server and its copy here, earlier ones too while their copies are there. `Open Folder` shows that file, or the copy when there is only one. A crash
lists them the same way before the app ends. A save that failed or was cancelled is on the list from that moment until it is
saved, so that a power cut or Task Manager loses nothing; an edit that is listed by a copy of the app that still
runs is not told by the start of another one, and stays on the list. Edit copies older than a week are
deleted at start, except those on the list (none at a start that cannot read the list; when a damaged list is replaced, it is kept as `unsent-edits.json.bad`,
and every copy there is for another week; a start that finds one damaged says `the list of edits that were not saved to the server is damaged · their copies are kept for a week` with `Open Folder`, and does this),
and closing the tab deletes each copy that still matches the server's file. An
edit goes on after the tab reconnects: its next save goes to the new
connection. The edit's line gives way when a pane's selection changes, and when
the connection is lost or comes back.

#### 7.1.13 Viewing

**Viewing:** `F3 View` (or `View` in the row menu, or Enter or a double-click on it) shows a file, from either
pane; `F3` and `F4` take the row the keyboard is on, whatever is marked (while it is elsewhere, on the command line say, the one marked row, and with several `select a file to view`), and the row menu's `View` and `Edit` the one row the menu is for (grey for
several); a link to a file shows the file it points to; a folder, a link to
anything else or `..` says `only a file can be viewed` in `Warn`.
With `viewer` empty in Settings (5) the file opens in the app's own viewer,
which covers the panes and the command line, in a window of any size (a part of the tab
since 2026-12-23: WPF cuts a popup at 75 % of the screen, and in a maximised
window the viewer's keys were gone), and has the keyboard, also when it was opened from the
command line: `Esc`, `q` or F3 closes it and the panes are as they were; the arrows, PgUp/PgDn, Home/End and the wheel scroll,
left and right too when wrap is off; PgUp and PgDn move a screen less a row,
End puts the last line at the bottom, of the file as long as it is now: a log that grew shows its newest lines, and one that
was cut short ends where it ends now. What is asked for while a part is read is done after it, in the order it was asked:
rows add up, and Home, End, the scroll bar or a find take the place of what was asked before them. `F Find…` (`f`, Ctrl+F or the `find` key) opens the terminal's find bar in place
of the viewer's keys: a field, `Aa` (match case, Alt+C), `↑`, `↓`, the result
and `×`. Typing searches from the top row shown when the bar opened, Enter (the
`find next` key) goes to the next one down the file, Shift+Enter (`find
previous`) to the one before, both going round at the end; the text moves only when the find is not
on screen, and then puts it a third of the way down (turning wrap on or off keeps one that was on screen). Every find on screen is on `TextSel`,
the current one on `Acc` (in high contrast a box in the text's colour). The keyboard stays with the
field, or with the viewer's text, after a switch to another tab or program and back: the panes
behind the viewer take no key. The search reads the file that is open here; on a server, which can only
be asked by name, one that has become shorter since (a rotated log) says `find failed`. Escape stops a running search, else closes the bar;
the next one closes the viewer. The search reads the file on its own, in 1 MiB
pieces, and stops at the first find, so a huge log needs no full read: after
300 ms the result says `searching · 240 MB of 3.1 GB`. A file up to 64 MB is then
counted to its end in the background: the result goes from `found at 37 %` to
`2 of 6` (`more than 100,000` past that) and `Warn` ticks beside the scroll bar
show where the finds are; a bigger one keeps `found at 37 %` and has no ticks. Nothing
found says `no match` in `Bad`, a read that failed `find failed`, a stopped one
`stopped`. The search is over the file's text in the viewer's encoding, so
changing that searches again; capitals and small letters are the same, Å and å
too, unless `Aa` is on. A scroll bar at its right edge shows where in
the file the screen is and can be dragged or clicked. Dragging over the text
selects it, and past an edge the text scrolls along; Shift+click extends the selection, and `Select All` in the
right-click menu (Ctrl+A) takes the whole file; Ctrl+C, Ctrl+Insert, the
`copy` key or `Copy` in the right-click menu copies it as the file has it, tabs too (a NUL as a space), lines joined with
CR LF and a wrapped line as one line, and says `copied <size>`. A selection stays when the text scrolls or wraps
and goes when the encoding changes. What of it is not in the loaded part of the file (about 64 KiB either side of the
screen) is read for the copy, which says `copying <size> …` until then, from the file that is open, also when a log was rotated since; a newer
copy takes the place of one that is still reading; more than 10 MB is not copied and says
`too big to copy · 10 MB at most` in `Warn`. A copy that fails says `nothing was copied · <name>: <reason>` in `Bad`, and in `Warn`
`nothing was copied · there is no text there now` or `another program holds the clipboard · nothing was copied`. `w` turns wrap on and off (off at first
for `.nfo` and `.diz`, on otherwise); `e` goes round UTF-8, code page 437 and
Windows-1252. The encoding at open comes from the first 64 KiB: a byte-order
mark decides, else valid UTF-8 is UTF-8, else `.nfo` and `.diz` are 437 and
everything else Windows-1252. The status line reads
`<name> · <size> · 37 % · cp437 · wrap off`. Text is drawn in the terminal's
font, a new one at once, on a grid of whole device pixels; a wide character (Chinese, Japanese, Korean, emoji) takes two cells,
also for the wrap, and an accent that is a character of its own stands on its letter; the block and box-drawing characters
are drawn by the app so they reach their cell's edges and NFO art joins. With
`viewer` set, a file on this PC is handed to it where it is; a server file is
first copied to `<root>\<8 hex>\<name>` under `SSH_VIEW_DIR`, else
`view` in the folder of this PC (4.7; 64 MB or more says
`<name>: 64 MB or more · too big to view in a program` in `Bad`), then handed
over, and the line says `fetching <name> …` and then `viewing <name> in <program's file name>` (asked for again on the way, it is fetched once); nothing is
watched and nothing goes back. The file is always an argument to that program
and never opened through Windows. A program that did not start says
`the viewer did not start: <reason>` in `Bad`. Closing the file tab deletes the copies it made there, off the window's thread, except one
that a program still has open or that was changed here; one that came less than 10 s before waits that long, so that its program can
open it, and stays when the app ends first. What stays, and anything else that is in a copy's folder, goes a week later, at start. The viewer reads 64 KiB pieces around what is shown, a
server file over the tab's own connection, never the whole file; there is no
size limit; a file whose size is given as 0 (those under `/proc`) is read to its end when it is opened, 16 MB and 10 s at
most, and shown as it was then; when there was more, the status line's size is `first <size>`; a line longer than 4,096 characters is broken there, and a line with
no end in the 64 KiB before a position is taken to start there (End in a file
without line breaks reads only its last piece). A lost connection keeps what was
read and says `<name>: <reason>` in `Bad`, and so does a file that opens but cannot be read; the reason stays until a read succeeds. Nothing is run, written, uploaded or
kept.

#### 7.1.14 Renaming, moving and deleting

**Renaming, moving and deleting:** the key row is `F2 Rename…`, `F3 View`, `F4 Edit`,
`F5 Copy…`, `F6 Move…`, `F7 New Folder…`, `F8 Delete`, each naming its command's
current key. The buttons fill the tab's width and follow it, equally
wide while every text fits. F2 and F7 replace it with a name
field (`rename <name> to`, `new folder in <folder>`): Enter does it, Escape or
losing the keyboard cancels (not to the field's own menu, another program or a question of the app's: the name stays, and the keyboard comes back to it), and the pane reloads with the keyboard on the new name, which is selected;
with files marked the marks stay instead, so that F7 can make the folder they go to (a marked file that is renamed stays marked).
A refused name says `<name>: <reason>` in `Bad`, and a rename that failed for another reason `<old> to <new>: <reason>`; the field comes back
with what was typed, unless the keyboard, the folder or the row to rename is another one by then. An empty name says `the name is empty` and the field stays. The other pane goes along when it shows the renamed folder or one inside it, or is on its way there. With more than one marked, F2 opens the window of Rename many (above).
F6 moves (a copy, then the original goes, file by file) and F8, or Delete in a
list, asks first:
on the server `delete <name> from <host>? it cannot be undone` (with a files command `… from <host> as root?`; a folder:
`delete <name> and everything in it from <host>? it cannot be undone`), here
`move <name> to the Recycle Bin?`; the answer deletes only what was asked
about, and a changed selection says `the selection changed · nothing deleted`. F8 again asks anew, about what is selected now.
A folder of this PC can be renamed, moved and deleted while a pane of the app shows it or something in it.
What Windows refuses says why: `it is open in another program`, `Windows does not allow it`; a file that is gone already counts as deleted.
An upload that the server breaks off with a bare `Failure` after it took some of it says `the server could not write it, its disk may be full or your quota used up`.
A server file that is there but that the server answers with a bare `Failure`
(a Windows server does so for a locked file) says `<name>: the server could not
open it, it may be in use`.
A name that is a link by now is skipped `a link` by a move and removed as the
link by a delete, at any depth; its target stays.
A file already there that no answer lets be replaced is skipped `already there`. The
row menu (the right button held, or the menu key) has `View`, `Edit`, `Copy…`, `Move…`, `Rename…`, `Delete`,
`Copy Name`, `Copy Path`, `Name to Command Line`, `Permissions…`, `New Folder…` and `New File…`; dragging between the panes copies, with Shift
moves, and a drop from Explorer onto the server's pane copies. A drop on a folder's row goes into that folder, on `..` into the folder above, and the
row is lit as under the pointer while the drag is over it; anywhere else it goes into the folder shown. When the rows changed since the drag last looked, the drop is refused with `the list changed under the pointer · drop it again`. What is gone when it is read (7-Zip takes its files away as soon as they are dropped) is a
failure in the copy's row: `it is not there any more · 7-Zip, for one, takes a file away as soon as it is dropped`. While moving or
deleting the pill says `moving`/`deleting` and the close question says
`stop the move…`/`stop deleting…`. Deletes here go to the Recycle Bin up to
100 names in one call: Stop leaves the names after that call in place, and a
name still there after it is tried again on its own, with its own reason (and
its own question when the Recycle Bin cannot take it).

#### 7.1.15 Dropping what is nowhere on a disk

**Dropping what is nowhere on a disk**: attachments and whole mails dragged out of Outlook, and files and
folders dragged out of a zip folder in Explorer, can be dropped on the server's pane too, on a folder's row as well: all
that a program offers as Windows' virtual files. Where it offers real files as well, those are taken. The pointer shows
`copy` only where the drop works: not on this PC's pane, and not while the app still reads such a drop, as it takes one at a time.
They are first written to `<root>\<8 hex>` where F3's copies go (below), and copied from there like
any others, with a copy's questions, progress, Stop and errors. That folder goes when the copy has ended, however it did;
what a crash leaves goes with F3's copies, a week later at start. The program gives them only until the drop has
returned, so it waits that long; they are read on a thread of their own, and our window goes on working. Meanwhile the row says
`reading <name> · 12 MB`, the badge `copying`, and closing the tab asks as for a copy. When nothing came for 2 s the row
adds ` · nothing came for 12 s`: there is no limit, since a mail program may have to fetch an attachment first. Its × and Escape stop
it, also while the program does not answer, and then nothing is copied.
What the program says about them is not believed. A name is taken only when every part of it is one that Windows can
hold, with a zip's folders but never a way out of ours, and the place is looked at once more when it is written; the others are skipped with the reason.
The second file of one name becomes `<name> (2)`, since two mails can have one subject. A file that comes with another size than was said (in the list, or by
the file's own contents, as the list may be only roughly right), that the
program cannot give, or whose program ends fails by name in the copy's row, `it came with another size than its program said`,
`its program could not give it (0x80004005)` or `the program it was in has ended`, and the others are copied. Nothing at all is copied, and the status line
says so in `Bad`, when the list cannot be read (`what was dropped cannot be read: <reason> · nothing was copied`) or is empty (`there was no
file in what was dropped`), over 100,000 files (`too many to drop`), and when the disk would have less than 1 GB left,
or less than half of what was free: `not enough room on C: for what was dropped`.

#### 7.1.16 Files as root

**Files as root:** a session with a files command (3.4) has its files served by that command, for an account whose sudo asks for no
password. Everything that opens a channel for the files runs it: the panes, copies, searches, sizes, permissions, drags to Explorer, saves
from an editor, a Duplicate and the tab after a reconnect. The app reads from the command whose rights those are and does not ask the
server: sudo or doas is `root`, with `-u www-data` it is `www-data`, and anything else (a group without a user too) is a command of its own.
The server's pane says it in `Warn` beside the server's name, `as root`, `as www-data` or `own command`, with the command as the tooltip; the
tab is named `root files · <tab's title>`, the command line's prompt is `root@<host>:<folder>> ` (both nothing more than usual for a command of its own), and
the delete question says `… from <host> as root?`, Synchronise's `delete 3 on <host> as root?` in a window whose title has `root@<host>:<folder>`. A replaced file keeps its owner, as ever; a new one belongs to root.
- **The files are never opened as oneself instead.** When the command gives none, no tab opens and a card under the terminal's pill says
  why, with `Edit Session…` (the form, at the command's field) and `Cancel`, the default: `<title>: the files command ended · <the last line of its
  error output>` (without one ` ended with <exit status>`), `… printed text first · “<its first line>” · it must print nothing`, `… did not
  answer · does it ask for a password?`, and seldom `… was refused by the server`, `… answered with something else than SFTP`, `… speaks a version of SFTP this app does not`
  or `… did not give its folder · <reason>`. An open file tab that cannot open its files again after a reconnect says the same in its status and tries again.
- **Rights never change under way.** A file tab keeps the command it was opened with, for all it does, a copy that waits or was cut and a save
  from an editor included. A command saved in the tab's own form (`Edit Session…`) counts from the next Files (SFTP), which then opens a tab of its own; one saved
  with the drawer's `Edit` counts, like the rest, when the session is opened anew. The open file tab goes on as it is until its connection ends, and then says `connection lost · the session's files command has changed ·
  open Files (SFTP) again`.

#### 7.1.17 Dragging out

**Dragging out:** rows from either pane can be dragged to an Explorer window
or the desktop; it always copies, and nothing outside the app can move or delete
an original. With Shift held, Explorer refuses the drop: Shift means move, and
only a copy is offered. The server's files are Windows' virtual files: Explorer
is given their names and reads each one from us after the drop, with no
temporary copy, and a folder brings everything in it. Links follow the copy
rules, a name Windows cannot hold is skipped, and a folder that cannot be read
is skipped with its contents. While Explorer reads, the tab says `copying` and
closing it asks `stop the copy and close <title>?`; a drag that skipped names
shows them in the progress row when it ends. While it lists a dragged server
folder for Explorer, the progress row says `reading <folder>…`. A lost
connection gives Explorer an error, never a short file that looks whole. A drag
of more than 100,000 files copies nothing: the status line says `<name>: over
100,000 files · too many to drag out · nothing was copied` in `Bad`, also while
a copy runs.

#### 7.1.18 A lost connection, large folders and refusals

**A lost connection:** a 500 ms check says `connection lost · waiting for
<title> to reconnect`, and when the terminal is connected again the files open
again in the same folders; a refusal is tried again after 15 s, and at once
when the terminal has dropped and connected again since. When only the file
transfer's channel has ended (the server closed it, or sent an answer that
cannot be read) the tab opens a new one the same way, at most one every 15 s,
and says why meanwhile: `connection lost · <refusal>`, or `… · the server closed
the file transfer`. Copies, searches and commands have channels of their own and
go on while the connection is there, and why a folder could not be read stays on
the line. A server that allows no further channel for one of them is said as
`the server allows no more channels on this connection · close another file tab or wait for a copy`. Nothing that is asked of a server holds up the window, not even one
that takes nothing more. If the terminal
tab is closed or now reaches another server (another user, address or port; or, at the same address, another host key by
another way in: two customers' networks can both have a 10.0.0.5), the file tab says `connection lost
· open Files (SFTP) from a connected tab` and does not follow it. A file tab
closed while it reconnects disposes what it opened.

**A folder with too many names:** at most 2,000,000 names of a folder are read (a
name counts one more for each 64 letters): the pane says `<folder>: only the first
2,000,000 names are shown`, and a copy, a compare or a synchronise refuses it with
`too many names in one folder`; for a search, the size of a folder and a change of permissions it is a folder that could not be read. Another folder, `Stop` and the tab's close end a
list that is on its way. A stopped copy that the server holds up ends once nothing has moved for 5 s (at once, when that is so already), after 10 s at the latest:
its channel is closed, and what still waited there hears so at once (while a server copies a block of a file itself, silent until that is done, only the 10 s count).
A server that only paused does what it was asked later: for the rest of the minute that an answer has, the next copy, move, delete or save of that tab that writes on the server waits, and its row says
`waiting for the server · 12 s`; a download starts at once. A server that answers nothing at all, not on a new channel either, can hold a stopped upload up for some 10 s more:
it is still asked to delete the half files.

**Refusals:** `the connection is gone`, `the server does not offer file transfer
(SFTP)` (the subsystem was refused, its channel closed, or the home folder's
path not given), `the server's file
transfer (SFTP) did not answer · does a login script print text?` (its start
said nothing), `the server's file transfer (SFTP) sent something
else · does a login script print text?` (what came cannot be read as SFTP), `the
server's file transfer (SFTP) is a version this app does not speak` (a version
outside 0–3), or `the server allows
no more channels on this connection`; a refusal opens no tab and shows
`<title>: <refusal>` as a notice under the terminal's pill.

#### 7.1.19 The command line

**The command line:** under the panes and the progress row, in the app's terminal
control, black with a `Line` border on top, 12 px inside at the sides and 8 above and below: a row of `1*`, at
least 108 px. That border drags: the panes and the line share the
height as it is put, neither under its smallest (150 and 108 px), and a window
that grows or shrinks keeps the shares. A double-click puts it back to `3*` and
`1*`. The share is kept in `window.json` (`FilesLineShare`) when it is let go,
for the file tabs opened after that; the ones already open keep their own. The prompt is `<host>:<folder>> `, pale blue (in Light the scheme's blue), and follows the server's folder:
the pane in use's when it shows the server, else the server folder of the pane
that last showed it, else its remembered folder. `cd` and `lcd` move that side's
pane when one shows the side; when none does they check the folder can be
listed and change only the remembered folder. `get` is still server → PC and
`put` PC → server. The command stays above its output, a click puts the caret in the line, and
the keys typed ahead wait for the running command. The commands are `sftp`'s:
`ls`, `cd`, `pwd`, `get`, `put`, `mget`, `mput`,
`rm`, `rmdir`, `mkdir`, `rename`, `chmod`, `chown`, `chgrp`, `ln -s`, `lls`,
`lcd`, `lpwd`, `lmkdir`, `clear`, `help` (or `?`) and `exit` (or `quit`, `bye`; closes the tab), with `-l`
and `-a` for the listings and `-r` for `get`, `put`, `mget`, `mput` and `rm`.
Every typed path keeps its root and is made absolute without resolving a link;
options combine, an unknown one is refused, and a quoted word is never an
option; the listings are sorted, `-l` has aligned details, a link to a folder
lists the folder. Typed copies overwrite, join the tab's queue and print
`<line>: <summary>` when done, then up to 20 skipped, failed or grown names; `put`
over a file you may not write keeps its reason. `rm`, `rmdir`, `chmod`, `chown`
and `chgrp` record a failed name and go on, `stopped` is printed once, and only
the side a command changed is read again. A missing match is
`<word>: nothing matches`, a folder without `-r` is `<name>: a folder, use -r`,
an unknown word is `<word>: no such command · help lists them`. `rm` refuses
`/`, `.`, `..` and the server pane's folder or any folder above it, however it
is written: `<word>: you are in it`; a link is deleted, never followed, at any
depth. `chmod`, `chown` and `chgrp` resolve a link and change its target;
`rename` and `ln -s` act on the link itself. Three digits for `chmod` leave a folder's set-user and set-group bits as they are, as in
a shell on Linux; four set them. An unquoted `~` or `~/` at the start of what `ln -s` points to is the home folder; the rest stays as typed, a quoted `~/` too (Tab writes the home folder out there).
`get` and `mget` skip what is no file, folder or link, `not a file`, as the panes do. A name typed with its dot is listed (`ls .bashrc`);
`ls -l` shows the time of this year's files and the date with the year of older ones. A command that needs a name and has none says so, `rm: a name is needed`. Tab completes a command or a name
on the side the command uses for that word, quoting the whole path and keeping a folder's
quote open, keeping the typed folder and matching the server's case (right before a word's closing quote no second one is left: a folder keeps it behind the cursor; when text follows the word directly, no blank goes between them); several names give their common beginning or a list; at the first letter of a word it puts a name before it. The next key or Ctrl+C gives up a Tab that
still waits for the server; another Tab waits with it. A wide character (Chinese, Japanese, Korean, emoji) counts as the two cells it takes, so the caret is always in sight. A word runs to
the next blank, as in a shell (`"my dir"/*` is one name), and any quoted part
makes it literal: no wildcard, and a quoted `~` alone is a name, never home, before a `/` too (`"~"/x`). A file or folder that is
really named `~` is written `./~`, by Tab and by Ctrl+Enter, since `"~/` is home.
A line that would do something else than it says is refused before any of it is
done. A backslash is a letter, not the shell's way to write a blank: a name for
the server that ends in one right before a blank, unquoted, says
`quote a name with a blank: "old logs"` (a folder here, `C:\my\ `, may end so; but `put` and `mput` without `-r` take no
folder, so there a bare `my\ ` is refused too).
A line is one command: unquoted, `;`, `&&` or `||` anywhere, a word that begins or ends with `&`, `|`, `<` or `>` (`rm old.log> new.log`), and `#` as
a word of its own say `one command a line · quote a name with <what it was>` (`a&b` and `a>b` are names). A quote that opens
inside a word and is never closed (`rm key's`) says `quote a name with a ': "key's"`; blanks at the end
of a name whose quote is still open are not part of it. More names than the command takes
are refused, `get: one name and where to put it · mget copies several` (`put` and
`mput` alike), `cd: one folder · quote a name with a blank` (`lcd` too), `rename: two names ·
quote a name with a blank`, `ln: -s <target> <name> · quote a name with a blank`;
and an empty name is `"": nothing matches`, never the root or home folder (nor is one of blanks only, on this PC).
Completion quotes a name holding `*`, `?` or a blank, starting with `-`, ending
in `\`, or that would be refused as above. A command keeps the folders it started in, however the panes move
while it runs. Ctrl+Up goes
to the pane last used (the keyboard goes back to the part that had it), Ctrl+Down to the command line; the F-keys work from
either; Ctrl+C stops a running command at once, else drops the line, else stops
the copies; Ctrl+Shift+V and Shift+Insert paste (Ctrl+V does nothing, as in a
terminal tab), and a paste is filtered and never runs. Right-click copies a selection or
pastes, as in a terminal (6), and the status line says the same when another program holds the
clipboard, for five seconds; then, or after a copy or a paste that works, it says
again what it said before.

### 7.2 Windows

The app can show several windows in its one process. Each window is a
`MainWindow` with its own tabs, groups, layout, drawer, question bar and
title-bar segments; a tab lives in exactly one window at a time.

**Opening a window.** `New Window` in the tab menu `≡` (`TabMenuNewWindow`,
shown only on `≡`, right after the separator below `Sessions` and before
`Settings…`), or its key `newWindow` (`Ctrl+Shift+N` by default, an
`everywhere` key in 5), opens an empty window of the default size
(`WindowPlacement.DefaultWidth/Height`) whose top-left is 32 DIP right and
down from the opening window's normal bounds, fitted to the monitors' work
areas and never maximised. It opens its launcher exactly as the app does with
no tabs. A window whose last tab leaves (moved away or closed) closes itself,
except the last window, which stays with its launcher, and a window
still asking a question (a start notice), which stays empty so the notice is
not lost.

**A session's own window.** A saved session with `open in its own window`
(`ownWindow`) opens in a window of its own from the drawer's `Open`, the taskbar
menu, the command line and at startup; `Open in New Tab` still adds a tab to the
window it is chosen in. The form's `Connect` and `Save & Connect` with the box
ticked take the tab to its own window too: `Save & Connect` before it connects (on
a connected tab after the reconnect question), `Connect` once it has connected and
the form closes; a tab that is alone in its window stays there, and that window is
the session's from then on. `Save & Connect` from the drawer's Edit…, with the
session's own window already open, does what `Open` does. Is it
open already, in any window (connected, connecting, asking, or with its form
shown), that tab's window comes to the front with the tab selected and nothing
connects, and a full-screen remote desktop stays full screen; is its tab disconnected, it connects there (4.2). A
window with no tabs, no form and no question becomes the session's window
instead of staying beside it; otherwise a new window opens, without the launcher.
Its place (normal bounds and maximised, never full screen) is written to
`session-windows.json` in the folder of this PC (4.7) when the tab closes in that window
or the window closes, the app's exit included: `{ "version": 1, "windows": [ {
"session", "left", "top", "width", "height", "maximized" } ] }`, in the units of
`window.json`. The next opening uses it, clamped as `window.json`'s is (a place off every
screen opens centred); with none it opens as New Window does, or stays where the
empty window is. A tab dragged to another window leaves the place as it was. A
rename takes the place along; an entry whose session is gone is dropped at the
next write; an unreadable file reads as no places, but one that another program holds is not written over (a window that opens does not wait for it). The file stays on this PC: no
export or profile holds it. A restored window (3.6) whose only tab is such a
session counts as its own again; reopened tabs and layouts otherwise put the
session where they recorded it. The place of a session's own window is never the
app's: `window.json` gets the place of the first ordinary window, or keeps the
one it has, and an ordinary window that closes while only such windows stay open
writes its place then. A session's own window that stays open after that tab has closed
or gone to another window is an ordinary one again; until it is moved or resized, the
place it stands on still counts as the session's.

**Closing a window and the app.** Closing a window that still has tabs closes
them, with the app's usual close question (`CloseQuestions.ForWindow`)
when any is connected, has files open for editing or has unsent edits; the question counts that window's
tabs only, and Cancel leaves an open Settings and a half filled connection form as they were.
While other windows are open the question says which it means, and has a way to close them all: `6 sessions open in this
window · close it?` with `Close Window`, the default, `Close All 2 Windows` (the number is
that of all open windows) and `Cancel`. What else there is to ask about
stands in it as ever (`6 sessions open, 1 copy running in this window · close it?`; with unsent edits ` · save and close it?` and `Save and Close`).
`Close All 2 Windows` is `Exit`: it quits the app with every window on record, so that
`reopenTabs` brings them all back. It asks nothing more when the other windows have only
sessions open; with a copy running, a file open for editing or an unsent edit in any of
them, or an unsent edit in this one, `Exit`'s own question follows, since this one did not name those. A window with nothing to ask
about closes at once, as before, and has no such choice. With one window open the question is the usual one.
Closing the last window quits the app. `Exit` in the tab
menu `≡` (`TabMenuExit`, after a separator below `About`, on `≡` only, no key)
quits the app: with one window it is that window's close; with more it asks
once over every window's connected tabs, copies, files open for editing and unsent edits, and says how many windows it closes
(`1 session open in 2 windows · exit?` with `Exit`; `1 copy running, 2 windows open · stop it and exit?`;
with unsent edits ` · save and exit?` and `Save and Exit`), then saves every
window's file edits (a failure keeps the app) or keeps their unsent edits as
copies, records and closes every window. `Exit Without Saving` lists every
window's unsent edits and quits. Quitting by `Exit`, logoff or `Restart Now`
sets an app-wide quitting flag, records and saves the app's state once, then
closes every window without a question; a window closing during quit does not
record. Logoff also lists every window's unsent edits for the next start.

**Moving a tab between windows.** A pill dragged out of its strip behaves as
it does between groups: over another app window, that window's own strips and
groups are the targets and it draws the same strip bar, group box and split
halves (`StripDropPopup`, `DropHighlightBox`); an empty window takes the tab
anywhere as a drop into its one group; a window that is not enabled (a modal
dialog blocks it) takes nothing. Releasing moves the tab live: its
`view.Element` leaves one `TabHostsGrid` and joins the other's in one
dispatcher operation, with no reconnect and no `DisposeSession`; WPF re-parents
the native window. The target window is activated and the moved tab keeps the
keyboard; the window it left keeps its active tab, unless that is the one that
moved; Escape or a lost capture puts it back. A pill in a window with a
modal dialog cannot start a drag (the disabled window gives it no press).

**The keyboard stays in the window that is typed in.** Nothing in another window of
the app takes it by itself: a question's card there opens without it, an RDP tab's
login or host-key page waits, and an ended tab's `Reconnect`, a form that comes back
and a tab that connects wait too. They get it when their window is in front again,
a card also when the user left it for another window or program. A question the user
caused there (`Exit` in another window) brings its window forward.
Whatever waits there for an answer (a card with a Cancel, a tab that `asks`) makes
the taskbar button of its window flash until the window comes forward, also when
another program is in front, whatever the bell setting. A second start that names
nothing brings the window forward and leaves the keyboard where it was in it.

**Tear-off.** A pill dropped outside every app window opens a new window at
the drop point, with no launcher, holding that tab live. A point where another
program's window is in front of an app window counts as outside; the app's own
popups and dialogs do not hide the window under them. While it is held
outside every window, a 1 px `Acc` outline of the window's default size shows
where it will open (the drop highlight's look). The new window is the default
size, shrunk to the monitor's work area under the pointer when larger (never
below the minimum), and its top-left is at the drop point shifted only as far
as that work area needs (never centred). The tab keeps the keyboard; if the
move is refused the new window closes. The outline closes on the drop or a
cancelled drag.

**What moves with a tab.** Its session and connection, terminal and
scrollback, file pane and file-view link, port forwards, open questions,
find-bar state and pill marks. A question card does not stop a drag: a tab
with a question open moves, and the question moves with it and is answered in
the new window. A Duplicate and its original may be in different windows;
sharing the connection is unaffected. A file tab and its terminal may be in
different windows and stay linked: `Files (SFTP)` on the terminal again
selects the file tab where it is and brings that window forward, and closing
the terminal tells its file tabs in every window. The connection form stays
one per window: two windows can each show one. A window under a dialog takes
no tab.

**App-wide versus per window.** **App-wide (one owner):** settings
(`AppSettings.Current`; a Save in any window's Settings reaches every window's
tabs), the update check, card and pill, first-start notices (crash, unsent
edits, settings, import offer: shown once, in the first window), the jump
list, the single-instance handoff (a second `ssh` start, `--new`, `--drawer`
or a jump-list click goes to the window activated last), `tabs.json`, saved layouts (4.5), logoff,
and the update restart (`_updating` blocks every window's close). **Per
window:** its groups and layout, Send to All (its own tabs),
full screen, its drawer and overlays, its question bar and its title-bar
segments.

Settings is **one dialog for the app**; opening it from any window brings that
dialog to the window it is opened from, and its Save and `SessionsChanged`
reach every window's tabs and drawers. Its Save writes only what was changed in it, so a profile imported in
another window meanwhile stays. The update pill shows in every window (a
window opened later shows it on its first render); the card opens in the window
whose pill or About was used; `Later` hides it everywhere.

**Restore.** Every window is recorded with its placement, groups, tabs and
keyboard tab in `tabs.json` version 3, and `window.json` keeps only the
app-wide flags and the first ordinary window's placement (so an older build started
after this one still finds a placement); every write of either file is the
whole app's state, so closing one window leaves the record and `window.json`
alone, except as a session's own window says above. `reopenTabs`, a crash reopen, Restart Now and the layout
restore bring every window back as 3.6 says.

**RDP:** moves like any tab, live: the server's display follows it, the pointer
and the repaint work, and it has the keyboard in its new window.

## Updates

A release build (its version is `v<YYMMDD.N>`, see TOOLING.md) with a public
key built in (`UpdateKey.PublicKeys`, base64 SubjectPublicKeyInfo; one or more of them, any of which may have signed a
release, so that a lost or stolen key can be replaced by a spare that every installed copy knows already) checks
the releases (**Where it asks**, below) 30 s after the window is shown (the setting
`checkForUpdates`, default on), and while it runs every hour, every 12 hours,
every day (the default), every week or never (`updateInterval`), counted from the
app's start or the last of these checks. A changed interval counts at once. After one
of these that failed, or found the newest release not signed yet, the next comes within an hour, unless the interval is never or an update is ready.
A development build never checks, and an empty key means no network call at
all. Instead, a development build with a build time (`BuildTime`, set by
`build.ps1`) shows in every window, where the update pill would be, how long
ago it was built, to the minute: `built just now` under a minute, then
`built 53m ago`, `built 21h 53m ago`, `built 2d 21h 53m ago` (`AppVersion.Age`), in
`Dim` text in a `Line` outline of the pill's shape (`BuildAgeStyle`), not a
button; its tooltip is the version, the build time and `a dev build does not
update itself`. One app-wide timer at background priority ticks only when the
text next changes (`AppVersion.UntilAgeChanges`: just past each whole minute
of the age). A release build, and a test that sets
`SSH_UPDATE_VERSION`, show none. Only a release whose tag is `YYMMDD.N` and
newer than the running build (compared as date, then number) and that has both
`GlitchPipe-<tag>.exe` and `GlitchPipe-<tag>.exe.sig` is offered; without that pair, one with both
`Ssh.App-<tag>.exe` and `Ssh.App-<tag>.exe.sig`, the name before (never an exe of one name with the
signature of the other). A release without such a pair is never offered (`<tag> is not signed`). Releases since 261227.2 have the exe only as
`GlitchPipe-<tag>.exe`, with its `.sha256` and `.sig` (the user). A copy of 261226.2 or older looks for `Ssh.App-` only, and only
at the latest release: it says `(update <tag> not signed yet)` and needs one download by hand. Beside them stands `GlitchPipe-<tag>.build.txt`, for people: what the exe was built from (its commit, the
.NET SDK and runtimes, the packages, the SSH.NET patch and the terminal control's Microsoft commit). The app does not read it, and a release can be
without it. The exe is downloaded into
`updates\` in the folder of this PC (4.7), never one that Windows takes along to other PCs (a test's
`SSH_SETTINGS` folder holds its own `updates\`), as `Ssh.App-<tag>.exe` whatever its name in the release, so that copies
that share that folder share one download and clear up after each other, first as a `.part` file renamed
when complete, at most 512 MB (a larger answer is refused as it streams);
the release JSON and the .sig are read only up to 1 MiB each (a larger answer is
a failed check); a verified file is reused. Once a download is verified, the
other `Ssh.App-*.exe` and `.part` files in `updates\` are deleted, and when the
running build is up to date all of them but the latest release's are (another
build can share `updates\` and may be about to install it; a
file in use stays for the next check). Its signature is checked: ECDSA P-256 over
the SHA-256 of the exe's bytes (hashed as it is read, never loaded whole), DER
(`DSASignatureFormat.Rfc3279DerSequence`), base64, with the
built-in key. A signature that does not verify is not offered (`<tag> not
offered: its signature does not verify`) and the downloaded file is deleted.
The signature does not cover the tag, so the verified file's own product
version must equal the tag too, or it is not offered (`<tag> not offered: the
signed file is another version`): an old signed release served under a new tag
is refused (with `SSH_UPDATE_KEY`, a test key signing dev builds, this is skipped).

**Where it asks:** the latest release on GitHub (`api.github.com/repos/grajsor/glitchpipe`) first. Only when nothing comes of that, the one
on `scm.safehex.se`: GitHub cannot be reached, refuses (it takes 60 requests an hour from one address), does not answer within 30 s, has no
release, or has one that is not signed, whose download fails or stands still for 30 s, or whose signature does not verify. An answer from GitHub that this version is the latest, or a good newer
release, settles it, and the second is not asked. An unsigned or badly signed newer release there stays what is said when the second, behind it, calls this version the latest. With no good release from either, the app says what a site that answered said, GitHub's word before the
other's, else that the check failed. What is trusted is the signature, never the site: the same checks hold for both. The app names itself to both as `GlitchPipe`,
without its version; they see the address it asks from. Copies up to 261227.2 know only `scm.safehex.se`.
A release is made on `scm.safehex.se` and signed there; CI then copies it to GitHub as it is, where it is seen only once all its files are there, the signature among them.

A release's build time (About's `built`) is the time of its commit, so that every machine builds the same exe from it.

A copy with a test's instance name (`SSH_INSTANCE_NAME`) checks by itself only with an `SSH_UPDATE_URL`: a test never asks a site unasked.
The tests' switches cannot move a user's updates: `SSH_UPDATE_URL` counts only for a server on this PC (a loopback address)
or for one of the two built-in addresses, which is then the only one asked, `SSH_UPDATE_KEY` only with one on this PC, and `SSH_UPDATE_VERSION` with one on this PC or in a development build. A server on this PC is asked without
any proxy, which would send even that request to another machine. While a switch is set that says
whom the app trusts (`SSH_UPDATE_URL`, `SSH_UPDATE_KEY`, `SSH_UPDATE_VERSION`, `SSH_KNOWN_HOSTS`, `SSH_RDP_KNOWN_HOSTS`, `SSH_PUTTY_HOST_KEYS`, `SSH_FOLDERS`),
or any other variable that the app reads for its tests (`SSH_KEY_TRACE` writes down every key), About names it in a row of its own, `switches`, in `Warn`:
`SSH_KNOWN_HOSTS · set outside the app, meant for its tests`. `SSH_AUTH_SOCK` is not one of them (2.3).

A ready update shows a pill `update <tag>` in every window's title bar before
its menu button; the pill shows only while a newer signed release is ready.
Clicking a window's pill opens the update card in that window: title
`GlitchPipe <tag> is ready`, detail `downloaded and signature checked · you
have <current> · your tabs reconnect after the restart`, with file copies running in any window
also ` · 1 copy is running: the restart stops it` for one or ` · <n> copies are running: the restart stops them` for more (counted as the card opens), and `Restart Now`
(the default), `Later` and `What's New` (the release page in the browser).
Escape, a click outside or `Later` closes the card; `Later` hides the pill in
every window until the next start. An update once ready stays offered when a later
check fails or finds a release without a good signature; only the answer that this
version is the latest takes the pill and the card away. When the exe's folder is not writable (tried by
creating and deleting a file there when the card opens), the detail says
`can't replace <exe path>: no write access · download it from the releases
page`, and only `What's New` and `Later` show.

`Restart Now` (disabled while it runs) writes the tabs record as a close does.
Then, off the window's thread, it copies the downloaded exe to `<exe>.new`
(always a new file; one already there is deleted first),
hashing exactly the bytes it writes, and checks that hash against the
release's signature again. A copy that does not verify is deleted, and the
card shows `the update's signature does not verify` in `Bad`. Only then does
it delete an older `<exe>.old`, rename the running exe to `<exe>.old` and
`<exe>.new` to `<exe>`, start it with `--after-update` and the environment a local tab gets (3.15), and record and close
every window without the close question. Until the renames, `<exe>` is never touched. A
failed step puts the old exe back (trying for 5 s while another program, such as a virus scanner, holds one of the files), and the card shows the error in `Bad`. When it
cannot be put back the card says so, `the app is now <exe>.old: rename it back`, and the next `Restart Now` begins with putting it back.
While a copy of the app still runs from an older `<exe>.old` (another login's, say), the card says `<exe>.old is still in use · close every GlitchPipe and start it again`.
The windows close only once the new copy says that it runs: it says so (an event named after its process) as soon as it waits for the old
one to go. Until then the pill says `starting <tag>`, the card `starting <tag> · this copy closes once that one runs`. A new copy that ends before that is taken away again, the old exe is put back, and the
card, opened again if it was closed (without the keyboard, which may be in a terminal), says `<tag> ended as it started (code <n>) · the app is as it was`. One that has said nothing for 10 minutes and has no
window is ended, with `<tag> did not come up in 10 minutes`. The reason stays in every window's card until the next `Restart Now`.
Its windows closed and its lock released, the old copy waits, unseen, until the new one has drawn its first window (a second event). When the new
one ends before that, however it ends, or has no window after 2 minutes (it is then ended), the old exe is put back (trying for up to 2 minutes, as the user may have started the app meanwhile) and started again, with the tabs. A notice says so at once,
`<tag> ended before its window was up (code <n>) · this is the version you had` (or `<tag> had no window after 2 minutes · …`), and the update's card as well. At a logoff the new version stays. One that fails later than its first window is not taken back.
The new instance deletes `<exe>.old` (retrying for up to
5 s while the old process ends) and reopens the recorded tabs as a crash
reopen does, with the layout kept, whatever `reopenTabs` says. It never
hands itself to the closing window as a second start would: with
`--after-update` it waits up to 30 s for the old copy to exit and release the
single-instance lock, and only then carries on; after 30 s it opens its window
without handing itself over, and takes the lock and the handoff pipe once the
old copy exits.

Settings → Startup has both in a card of their own, `updates`.
Opening About runs a check at once, even with both off (a dev
build and a missing key still check nothing). With both off it only asks whether there is a newer
release and downloads nothing: the note says so and is a link, and the click downloads and verifies the exe as
any check does. The pill comes, and the note becomes `click to update`, once that is done; no card opens by itself. An update that
was ready before stays offered. About has no `updates` row; the
note after the version, right after it, is:

| State | Note after `v261214.2` | Tooltip |
|---|---|---|
| checking | `(checking…)` | none |
| up to date | `(up to date)` | none |
| a newer signed release is ready | `click to update` (the link) | none |
| a newer signed release is out, both settings are off | `click to download <tag>` (the link) | none |
| that click's download | `(downloading <tag>…)` | none |
| that download failed | `(download failed)` | the failure's message |
| the check failed (network, disk) | `(couldn't check for updates)` | the failure's message |
| the newest release has no `.sig` yet | `(update <tag> not signed yet)` | none |
| the `.sig` does not verify, or the signed file is another version | `(update <tag> refused: bad signature)` | the `not offered` reason above |
| dev build, no key built in, no `YYMMDD.N` release | nothing | |

The link closes About and opens the update card, the same as the pill, also
after Later hid the pill; `click to download` leaves About open.

About's row `contains` names the parts others made (`SSH.NET, Windows Terminal, BouncyCastle, .NET`) with the link `licences`, which shows their notices
in the same window (`THIRD-PARTY-NOTICES.txt`, built into the exe so that it goes along with every copy); Escape or `Back` goes back to About.

Releases are signed with the user's own key, which neither the release server
nor CI holds. The signing Pi signs a release as soon as it is published, but only the exe whose SHA-256 the CI box told it over a key of its own: what somebody else
puts on the release page gets no signature. The build itself is trusted: who can push a release tag, or controls the CI box or the build machine, can still get
one. Or the user signs by hand (TOOLING.md, "Signing a release":
`tools/release-signing/new-update-key.ps1` makes the key pair and prints the
public key for `src/Ssh.App/UpdateKey.cs`;
`tools/release-signing/sign-release.ps1 -Tag <YYMMDD.N> -Sha256 <hash>` signs and uploads). A
key's passphrase is asked and never stored, the token is never printed, and
every request checks the server's TLS certificate.

## 8. Look

DESIGNGUIDE.md is the design system, written for any app: sections 1–5 its
rules, colour, type, metrics and grid, section 6 its components, section 8
interaction and accessibility, section 9 do and don't, section 10 how it is
kept (the catalogue and layout tests are TOOLING.md's). SCREENS.md is this
app's side of it, numbered the same: its chrome, its own components and words,
and section 7 its screens. In short: dark by default, a light theme, and
Windows' high contrast followed live (DESIGNGUIDE 2), monospace throughout,
lowercase labels and Title Case actions, inline messages (no toasts), every
colour a named token with its values in `Palette.cs`. The window works from 900 × 520.

## 9. Tests

The items above that have a test are in [ACCEPTANCE.md](ACCEPTANCE.md), with the test. Each
of those is proven once, at the cheapest level that can prove it; UI tests
stay only for what only the window shows:

- **Unit** for pure logic: `known_hosts`, the allow-list, parsers (config,
  environment, forwards), the stores.
- **Live,** against the sshd fixture (`tests/sshd/up.sh`, in WSL or the
  fixture container; its instances and Kerberos realm are in TOOLING.md, "The
  fixture"). Kerberos live tests make their tokens with MIT GSS-API there
  (`tests/sshd/gss_client.sh`, `AuthRequest.KerberosContext`). On 2222, `sshtest2fa` is asked for the key and then keyboard-interactive
  (password and code), and `sshtest2step` for the password and then
  keyboard-interactive (the password again).
- **Acceptance,** the real exe driven through UI Automation and posted window
  messages, never OS input, never a changed system setting.
- **Windows host,** opt-in: `WindowsRdpTests` drive the RDP side against a
  real Windows RDP host, which the xrdp fixture cannot stand in for
  (ACCEPTANCE.md, "Against a real Windows host").
- **Internals:** the app gives `Ssh.Tests` its internals (`InternalsVisibleTo`),
  so a member only a test needs can stay `internal` (`BellSignal.Tone`); most
  tested types are public.
- **Running them** (commands, the fixture, switches, the machines):
  [TOOLING.md](TOOLING.md#tests).
- **Isolation:** tests point `SSH_KNOWN_HOSTS`, `SSH_SESSIONS`,
  `SSH_SETTINGS`, `SSH_CONFIG`, `SSH_KEY_DIR` and `SSH_CREDENTIAL_PREFIX` at
  their own folder, `SSH_PUTTY_HOST_KEYS` at no key and `SSH_AUTH_SOCK` at their own agent (`TestAgent`) or at
  none, restore `recent.json`, and never touch the user's
  `~/.ssh`. `SSH_RECONNECT_INTERVAL` and `SSH_RECONNECT_GIVEUP` (seconds)
  shorten reconnect.
- **Performance** changes are measured against Windows Terminal + `ssh.exe`
  (`documentation/BENCHMARKS.md`); GlitchPipe uses less CPU and must stay so.

**Old unpacked copies:** a single-file build unpacks itself into
`%TEMP%\.net\<the exe's name>\<hash>` on its first start (about 162 MB, TOOLING.md
"Publish"), and .NET never deletes the old ones. Each start of the app deletes
the copies of an exe of that name that no one has started for a day. By the same
rule it deletes those of `Ssh.App.exe`, the exe's former name, and those of
releases started under the name they are downloaded with, `GlitchPipe-<tag>.exe`
and `Ssh.App-<tag>.exe`. A folder goes once it is empty; one of any other name
stays (`GlitchPipe-look`).

## When the app fails

An unhandled UI or AppDomain exception writes
`crash-<UTC stamp>-exe-<hash of the exe's path>.txt` in the folder of this PC (4.7; `%LOCALAPPDATA%\GlitchPipe` when it fails before that is known, and the next start fetches it): app version, OS, UTC time, exception
type, message and stack (inner exceptions included), **nothing else** — no
session options, environment, command line or window text. One in the app's own
code for an event of the remote desktop control counts too: the control would
swallow it.
The unsent file edits are listed for the next start (7.1). The app
then exits with code 3, with no dialog because the UI may be broken. An
unobserved task writes `fault-<UTC stamp>.txt` in the same
folder and does not end the app; the next start's notice reads crash reports
only. While there are any, About has a row for them, `reports`: `2 fault reports ·
Open Folder` (`1 fault report`), which shows the newest in Explorer.

**An action's own fault ends the action, not the app.** When something the user started (a click, a key, a menu item) or a reconnect fails
in a way nobody foresaw, the other tabs and their connections go on, `fault-<UTC stamp>.txt` is written at once, and a card
says so under the tab: `db-2: opening the files did not work, because of a fault in the app · a report was written` with `Open Folder`.
A page or dialog with a message line says it there; a tab whose connect failed ends with it. Work nobody asked for (a look at the network, a folder's re-read) only writes the report, once for each kind
of error. At most 20 such reports are written in one run. The app still ends, as above, for a fault in the window's own code, and where going on
could lose something: the start, reopening tabs or a layout, closing, and an update. Out of memory always ends it.
Some of what a file tab does (switching a pane's side, say) and a remote desktop's login ends without a word, as before; the report then comes late or not at all.

Nothing a server sends ends the app. A message that cannot be read ends that
connection as any loss does (3.7), with the reason `the server sent a message
that cannot be read`; on the file transfer's channel only what was asked there
fails, and the connection stays. An answer there of more than 1 MiB counts as one
that cannot be read.

The next start shows once, in the header bar,
`the last session ended with an error · report in <path>` with action
`Open Folder`. **Each copy of the exe tells only of its own reports**, since only it has the tabs that were open (3.6), and of one
from an older version, which names no exe. The report name is remembered in `window.json`, for this copy in
`CrashesNoticed` and as the last of all in `CrashNoticed`, and only a later report is told of again. With `reopenTabs` off and tabs recorded in `tabs.json` (read
before the window records its own), the notice says
`the last session ended with an error · 6 tabs were open · report in <path>`
(`1 tab was open` for one) and offers `Reopen 6 Tabs` (`Reopen 1 Tab`, the default),
`Only Startup Tabs` when the start has sessions of its own to open, `Open Folder`, and `Cancel`.
Reopen opens those tabs as the setting would,
to the right of what the start opens itself, each once, and only tabs that can
open (a saved session that still exists, or a typed target) are counted.
`Only Startup Tabs` goes on as a start without the notice would. `Cancel` and Escape open nothing, no startup session either, as one of them
may be what ends the app; a session named on the command line still opens. After both the tabs from before stay offered (3.6).
Every notice whose button does more than close it, such as `Open Folder`, has `OK` beside it, which only closes it. `SSH_TEST_CRASH=ui|task|thread|action` is a test
seam that fails on purpose one second after the window appears. Crash and fault
reports older than 30 days, and marks as old whose program is gone, are moved to the Recycle Bin at start, after the
crash notice has read them; the report it tells of stays until the next start.

**An end without a report.** A crash inside the terminal or the remote desktop control, Task Manager or a power cut ends the app
before it can write anything. So `running-<instance>.txt` stands in the folder of this PC (4.7) while the app runs (its process, when it started, how
many runs in a row ended like this) and goes when it ends properly, a Windows logoff included. A start that finds one whose process is gone
says `the last session ended without closing · 6 tabs were open` with the same choices but `Open Folder`, or, with `reopenTabs` on, reopens them by itself and
says nothing. When that run ends without closing as well, the next start asks even with `reopenTabs` on (`the last 2 sessions ended without
closing · …`), so that a tab that ends the app does not do it at every start. An unanswered notice comes again. With no tab to reopen, or local ones only, nothing is said.

`Open Folder` leaves that notice up, so the tabs can still be reopened, and it counts as told only when it was answered, or, without tabs to reopen, shown.

A Windows logoff or restart closes every window as a confirmed close does: no
close question, every window's unsent edits are listed for the next start,
tabs are recorded, `window.json` is saved, and every tab is disposed, so a
running log gets its stop line. The session end is not cancelled. Windows first asks every program, and any of them can stop it: the app only says yes
then, and closes when Windows says that the session ends. It asks to be asked after ordinary programs
(`SetProcessShutdownParameters`), so that an editor's last save of a server file is still seen.

The `SSH_*` test variables (TOOLING.md, "Test isolation and switches")
are same-user test seams: the app trusts them like its own files, and
same-user code can already read or replace those files. There is no code gate.

## 10. Risks

| Risk | Answer |
|---|---|
| An older `sessions.json` is lost by the upgrade | nothing is written on load; the first save keeps a version 4 file as `sessions.v4.json`; an older one is not read and never written over |
| Two windows overwrite each other's edits | a named mutex serializes writes and the loser is refused if the file changed since it was loaded |
| The native terminal draws over a page (airspace) | whatever shows over a terminal is a window of its own (a popup or the modal dialog); the file viewer hides the command line under it |
| Several default keys trip the server's `MaxAuthTries` | at most three; the message names them |
| The config import disagrees with OpenSSH, or runs code | tests cross-check `ssh.exe -G`; the parser never starts a process |
| The patched SSH.NET drifts from upstream | built from a fixed commit; an upgrade rebases the patch and reruns the Kerberos tests |
| Microsoft has rewritten the terminal's WPF host, which our patch changes most (on its `main` branch, not in 1.26) | the app stays on the last line without it until a port is as good as today; at the first preview that has it, both ways are tried: our changes on the new host, and the old host kept as our own file. What we add until then goes into the core or a function of its own (TOOLING.md, "What the terminal patch changes in the WPF host") |
| A reconnect loop retries into a changed host key or a wrong password | refusals are never retried |
| A forward opens a port to the network by accident | 127.0.0.1 unless an address is typed; any other bind is shown in the status line and the form, and turns the status `Warn` |
| A proxy password leaks through the URL or the file | the URL takes no password; it is typed or in Credential Manager |
| A jump host's tunnel gets trusted in place of the target | the target's host key is checked under the target's own name |
| A web page opens a link nobody meant, or smuggles more than an address into one | links are off by default and hold only user, host and port; a card that typing cannot answer asks before anything is looked up; what follows `--link` is never a switch (3.17) |
| Another program on this PC uses a jump host's tunnel | the tunnel answers only this app's own process |
| An RDP tab keeps the app alive after close | the tunnel and control are disposed before the tab is removed, on tab and window close; only a disposal from inside an RDP event is deferred |
| A per-user registry entry substitutes a different RDP control | its InprocServer32 must be the system mstscax.dll; otherwise the tab refuses before the password |
| A forwarded agent signs for whoever is root on the server | off by default, per session only, and shown in `Warn` in the status line while on |
| Anyone on the server reaches the local X server through the forwarding | only connections with the session's one-time cookie get through; off by default and shown in `Warn` |
| A delegated Kerberos ticket is used by whoever is root on the server | off by default, per session, and shown in `Warn` |
| Kerberos through SSPI cannot be automated here | MIT GSS-API in WSL proves the protocol; SSPI against a domain host is on the manual list |
| The app hung once on close with an RDP and an SSH tab connected (Windows `AppHangB1`, no dump) | not reproduced in 40 rounds (20 with each tab active); no code fix was claimed; if it recurs, dump the hung process (`dotnet-dump collect -p <pid>`) before ending it |
| Closing the RDP control after a reconnect gave up froze the app | the control's display window is moved out of ours before the control is closed; `A_long_drop_ends_the_tab_failed` waits for the close |
| The display window left behind by a closed RDP tab crashed the app when the PC was locked | that window is closed after the control; the same test checks that it is gone |

## 11. Next

Nothing planned here. Ideas and open questions are in [FUTURE.md](FUTURE.md);
one becomes a change to this file when it is picked up.
