# ACCEPTANCE.md

The behaviours in [PLAN.md](PLAN.md) that have a test, and the test that proves each.
The two lists at the end need a person. Not every behaviour is here: a small one
gets no test, by decision (what is in neither place is untested).

The acceptance tests start the real `GlitchPipe.exe` against the sshd fixture
(WSL, or the container with `SSH_FIXTURE_REMOTE`) and work through UI
Automation (the WPF controls, the native dialogs,
the terminal's text), window messages posted to the app's own terminal window
(typing and clicks) and captures of that window (exact colours). Except the RealInput tests (below), they send no
OS keystrokes or mouse input; none changes a system setting; but every test window takes focus, so
don't type while they run.

## Run

```powershell
wsl.exe -e bash tests/sshd/up.sh      # the fixture: idempotent
.\build.ps1 -Acceptance               # build, publish, then the release acceptance tests
.\build.ps1 -Acceptance -Full         # all of them, as the nightly's gate runs them

# Against the fixture container:
$env:SSH_FIXTURE_REMOTE = 'root@<container>'
.\build.ps1 -Acceptance -Full
```

The tests that post mouse drags (among them `Tab_pills_reorder_by_dragging`,
`Drawer_drags_sessions_between_folders`,
`A_live_terminal_tab_moves_to_a_second_window`) give the app's window the mouse
capture a posted press needs and post to the popup the element is in. A drag
that never starts fails, but on a locked desktop, which does not pass posted
mouse input, it is Inconclusive with that reason; once it starts, it is checked
in full. The drags are on the "By hand" list either way.

An app that crashes fails its test with the crash report's text, also when it
was only closing or the test had made its last check: after every test the
exit code of an app that ended by itself (0 is the right one) and its new
`crash-*.txt` files are looked at. A `fault-*.txt` is printed only.

No document says how many tests there are, as the number would soon be wrong: `--list-tests`
(below) names them, and every run says how many it ran.

Without `SSH_ACCEPTANCE=1` they are skipped, so a plain `dotnet test` never
opens a window. Each test gets its own `known_hosts`, `sessions.json`,
`settings.json`, recent-target list, `~/.ssh/config`, key folder, Credential
Manager prefix and SSH agent pipe (none, or a `TestAgent`), never yours; the
clipboard is snapshotted and put back in full around the copy and paste tests.
Three tests stop and restart the fixture (`down.sh` / `up.sh`).
`[TestCategory("Release")]` marks the release set; every other acceptance
test is nightly-only (the nightly runs them all). The release set is listed by
`dotnet test tests\Ssh.Tests\Ssh.Tests.csproj --list-tests --filter "TestCategory=Acceptance&TestCategory=Release"`,
and everything else by the same command with `TestCategory!=Release`.
A new test is nightly-only unless the plan says otherwise
([TOOLING.md](TOOLING.md#ci)).

**RealInput** tests (`TestCategory=RealInput`) send the real mouse and
keyboard on the build VM only, through `RealInput`; everywhere else they are
Inconclusive with the reason (no marker, a locked desktop, or not the active
console). Run them through the `focus` workflow with
`TestCategory=RealInput`.

Running one test, the switches, and what to check when the tests cannot start
WSL or write `%TEMP%` (a Low integrity label): [TOOLING.md](TOOLING.md#tests).

## Security

| Item | Test |
|---|---|
| ed25519, ecdsa and rsa keys reach a shell; the status line shows `mlkem768x25519-sha256 · <cipher> · ssh-ed25519 SHA256:… · cols×rows` | `The_form_and_host_keys` |
| The first connection asks in the terminal: `The authenticity of host '[fixture]:2222' can't be established.`, `ED25519 key fingerprint is SHA256:`, `Accept and save? (y/n):`; empty and `maybe` ask again; `n` → `host key for [fixture]:2222 was not trusted`, nothing appended; `yes` accepts, later connections and new tabs don't ask, one `[fixture]:2222` line | same |
| A changed key fails with both fingerprints in the status line and asks `the host key of [fixture]:2222 changed · stored SHA256:…, now ED25519 SHA256:… · expected only if the server's keys were changed on purpose, else someone may be in between · replace the stored key?`, Cancel the default; Cancel leaves an ended tab, Replace keeps only the new key and connects again, where a saved password waits for `Send it? (y/n):` and `n` asks `Password:`; the form's `host keys known · ED25519` can be forgotten at once | `The_form_and_host_keys` |
| A legacy-only server fails before auth: `no common key exchange: server offers only … · too old for this app` | same |
| A new key type for a known host fails the connect and asks in the card `known_hosts has ECDSA for [fixture]:2222, but the server sent a new ED25519 key SHA256:… · … · trust the new key too?`, nothing in the terminal; Cancel (the default) appends nothing, Add keeps both lines and connects | `A_new_key_type_for_a_known_host_asks_in_the_card` |
| Key types known_hosts holds are negotiated first; `@revoked` wins (also tab-separated); hashed and wildcard lines match; two parallel first connects write one line; Replace takes the host out of a line whose pattern names it, and the pattern's other hosts keep their key; an open connection ends when its server renews the keys with another host key, or with one revoked by now | `LiveTests` (`A_tab_separated_revoked_key_fails_hard`, `Changed_host_key_fails_without_a_prompt`), `KnownHostsTests` (`A_line_appended_elsewhere_is_seen_by_the_next_check`, `Parallel_appends_write_one_line`) |
| PuTTY's stored host key counts as the server's only when it is the same key | `KnownHostsTests.Only_the_key_putty_wrote_down_is_the_same` |
| Only allow-listed algorithms are offered; compression only when asked; user keys never sign with SHA-1 | `AllowListTests`, `LiveTests.Each_client_key_logs_in_and_echoes`, `A_certificate_for_another_principal_is_refused` |
| The terminal binaries the app ships are exactly the committed build of microsoft/terminal (`external/terminal/bin/SHA256SUMS`), and the patch's exports are there | `TerminalBridgeTests.Terminal_binaries_are_our_own_build` |
| No password, passphrase or key material in `sessions.json` | `SavedSessionStoreTests.Serialized_file_has_no_secret_fields`, `Opening_a_session_connects_with_its_settings` |
| A forwarded channel never reads into a buffer the server sized (32 KiB at most); at most 8 agent channels at once, the ninth ends at once and a freed slot is reused; no forwarded channel holds a pool thread | `SshNetPatchTests.Forwarded_reads_are_bounded`, `No_channel_reads_into_a_server_sized_buffer`, `Refused_channels_send_the_open_failure`, `ForwardedChannelBudgetTests`, `LiveTests.Forwarded_agent_channels_are_bounded_and_off_the_pool` |

## Authentication

| Item | Test |
|---|---|
| An encrypted key asks for its passphrase in place; wrong → `wrong passphrase for the key`; right → connected | `An_unlocked_key_is_reused_and_asked_in_place` |
| An encrypted key opened outside the form asks `Enter passphrase for ssh-fixture:` in its terminal; the passphrase is not in the scrollback and never offered for saving | `An_encrypted_key_asks_its_passphrase_in_the_terminal` |
| A saved password session without a stored password asks in its terminal, not the form: `Please enter login information…`, `Username:`, `Password:`; the terminal has the keyboard; a typed password is not in the scrollback or key trace; no user asks `Username:` first and the status line says `connecting to <host>:<port>` with no bare `@`; Escape prints `^C` and ends the tab with Reconnect; a form Connect still asks in the form | `A_saved_password_is_asked_or_used`, `A_typed_password_is_not_traced_or_shown`, `A_refused_password_or_no_user_asks_in_the_terminal`, `A_closed_port_asks_no_password` |
| A password typed in the terminal is offered for saving after the login (`save the password for user@host?`), right of the status text inside the bar, terminal keeping the keyboard; Save writes it, Not Now saves nothing, Never writes the target to `settings.json` and saves nothing (a reconnect is not offered again); a passphrase is never offered | `The_save_offer_saves_only_after_a_login`, `Never_stops_the_save_offer_for_that_user_and_host`, `A_saved_password_is_asked_or_used`, `An_encrypted_key_asks_its_passphrase_in_the_terminal` |
| The never list is case-insensitive and one entry per target; port 22 and :2222 differ; a missing, null or wrong-typed `neverOfferSave` reads empty and the rest of the settings file still loads | `AppSettingsTests.The_never_list_reads_writes_and_ignores_case`, `AppSettingsTests.Each_setting_is_written_by_its_name_and_a_bad_value_leaves_the_rest` |
| `Forget Saved Password` deletes the stored password at once (before Save), clears `save password` and the saved state of every session with that target the button sits in the value column below the password field | `The_editor_forgets_a_saved_password_at_once` |
| A never-offered target's editor shows `never offered` and `Ask Again` (also for a saved key session whose password fallback marked it); Ask Again removes the target from `settings.json` and the next login offers Save again | `Never_stops_the_save_offer_for_that_user_and_host` |
| A failed `settings.json` write from Never reports `settings could not be saved`, keeps the app and the offer, and stores nothing | `A_settings_write_failure_keeps_the_offer_and_the_app` |
| A lost typed-password session asks for the password to reconnect in its terminal and keeps its old output | `Five_tabs_and_a_server_going_away` |
| A closed port fails before any question: no `Password:` before the server answers, the ended tab offers Reconnect, a later form Connect says `password is empty` with no login attempt | `A_closed_port_asks_no_password` |
| A saved session with a wake MAC whose host does not answer sends the magic packet , waits for the port, then connects: no SSH connection before the port answers | `A_sleeping_host_is_woken_then_connected` |
| The wake program is given only a host name or an address; an import notes `wakes a host` and refuses a session whose host the program would not get | `WakeTests.The_magic_packet_and_the_wake_arguments`, `SessionImportTests.Refused_and_invalid_rows_cannot_be_ticked` |
| Without a wake program the packet goes to each connected IPv4 network's own broadcast address, from that adapter's address, once per network; loopback and single-address networks are skipped | `WakeTests.The_packet_goes_to_every_networks_broadcast_address` |
| Password on 2222 and keyboard-interactive on 2223; a wrong one → `authentication failed: the server refused the password`, pill `failed` | `The_form_and_host_keys` |
| The password answers the first hidden prompt once; the second is asked in the terminal (`Verification code:`), not in the scrollback, no card; Escape fails with the exact cancelled text, a reconnect asks again, no answer ends the tab with the seam's seconds in `no answer within … s` | `A_second_hidden_prompt_is_asked_in_the_terminal`, `A_2fa_prompt_waits_and_times_out_in_the_terminal`, `LiveTests.Two_hidden_prompts_send_the_password_once_and_ask_the_code`, `LiveTests.A_cancelled_second_prompt_fails_the_login`, `KeyboardInteractiveTests` |
| A key or password the server accepts, then keyboard-interactive (sshd AuthenticationMethods): the second step's prompts are asked in the terminal before any password fallback; a refused key asks nothing and says the server refused it | `LiveTests.A_key_then_a_code_logs_in_and_a_refused_key_asks_nothing`, `LiveTests.A_password_then_a_code_asks_the_code_in_the_terminal` |
| `default` offers the unencrypted `id_*` keys together, asks for the first encrypted one, names every refused key, and says when there are none | `LiveTests` (`Default_key_…`, `Empty_default_key_folder_fails_inline`, `Refused_default_keys_are_all_named`) |
| A certificate beside the key logs in a key not in authorized_keys (ed25519, and RSA with `rsa-sha2-512-cert-v01`); one for another principal is refused; one for another key is named | `LiveTests` (`A_certificate_next_to_the_key_logs_in`, `A_certificate_for_another_principal_is_refused`, `A_certificate_for_another_key_is_named`) |
| Agent keys log in: ed25519, RSA with `rsa-sha2-512`, a certificate the agent holds; no agent, an empty agent and refused keys each say so; a pipe that never answers says `the SSH agent did not answer within N s` | `LiveTests` (`Agent_keys_log_in_and_sign_with_sha2`, `No_agent_an_empty_one_and_refused_keys_say_so`), `AgentTimeoutTests.A_pipe_that_never_answers_times_out`, with `TestAgent` |
| A network key path asks `the key is on a network share (…) · open it?`, Cancel the default, before anything opens it; a device key path is refused; any mix of `\` and `/` in the leading separators counts, and so does a share that `~` or `%…%` leads to; a device's bare name (`COM1`, `NUL`) is a device path | `A_network_key_path_asks_before_opening`, `PathKindTests`; a share behind `~` or `%…%`: `SessionImportTests.A_network_key_path_is_not_probed` |
| A font must be a family name: a path or URI is refused in settings and saved sessions; an imported network key path, as it would be opened, is noted, never probed: `~/.ssh/config` (keys and `Include`), PuTTY and SecureCRT | `AppSettingsTests`, `SessionValidationTests`, `SessionImportTests.A_network_key_path_is_not_probed`, `A_securecrt_network_key_path_is_planned_once`, `SecureCrtImportTests.A_network_key_path_is_never_probed`, `A_device_key_path_is_never_probed`, `SshConfigTests.A_network_or_device_include_is_not_followed` |
| An agent is held to what was asked: a SHA-1 signature for a SHA-2 request is refused, a malformed answer is a message (never a crash), and `SSH_AUTH_SOCK` must be a plain pipe name | `LiveTests.An_agent_is_held_to_what_was_asked` |
| The agent's pipe is used only when it belongs to this user, SYSTEM or the administrators; Everyone, NETWORK SERVICE, another user and an owner that cannot be read are refused | `AgentPipeTests.Only_our_own_or_windows_pipes_are_trusted`, with `TestAgent` |
| A forwarded agent signs for the server: `ssh-add -l` there lists the agent's key, and an `ssh` there logs in with it (`rsa-sha2-512`); switched off while connected, the server gets neither the key list nor a signature, and both again once it is on; `ask before each signature` switched on while connected, a program that has the agent open already gets no signature without a question | `LiveTests.A_forwarded_agent_signs_for_the_server` |
| Without forwarding the server has no agent; a server that refuses it is reported; nothing reaches the agent; a channel the server opens before it accepted the forwarding is refused | `LiveTests.Without_forwarding_the_server_has_no_agent_and_a_refusal_is_reported`, `SshNetPatchTests.Refused_channels_send_the_open_failure` |
| `agent` in the form needs neither key nor password, connects with the agent's key and is saved; `forward agent` shows `agent forwarded` and the server sees the key | `The_agent_logs_in_without_a_key_file_or_password` |
| Settings' agent keys card lists the agent's keys (type, comment), adds an encrypted key after asking its passphrase (a wrong one refused) with its .pub's comment, and removes it, each at once | `The_agent_logs_in_without_a_key_file_or_password` |
| The agent add message is byte for byte the private section ssh-keygen wrote (ed25519, RSA, ECDSA); the row's type and fingerprint are ssh-keygen -l's; no agent is said at once; a wrong passphrase, a refused removal and a removed key | `AgentKeyringTests` |
| A connected, forwarding tab shows ` · agent used N×` once the server has asked the agent to sign, scoped or "every key" (a refused request counts); a Duplicate shows the same count; rebuilt at most 4 times a second; a Tab and an Enter typed while the sign question comes do not allow it | `The_agent_logs_in_without_a_key_file_or_password`, `LiveTests.A_forwarded_agent_signs_for_the_server` |
| X11: `xdpyinfo` on the server reaches the local X server with its cookie stripped; a wrong cookie never reaches it; a server with `X11Forwarding no` is reported | `LiveTests.X11_reaches_the_local_x_server_only_with_the_sessions_cookie`, with `FakeXServer` |
| X11 displays parse; the gate passes only the session's cookie, in either byte order, and strips it | `X11Tests` |
| A refused key switches to password and asks, like ssh(1) | `A_refused_key_falls_back_to_the_password` |
| A saved password connects without asking; a refused one says `the server refused the saved password` and waits | `A_saved_password_is_asked_or_used` |
| A saved password or key refused on an opened (drawer) session asks in the terminal (`the server refused the saved password` or, for a typed one, `Access denied`, then `Password:`), the `!` on its pill, no dialog; the third refusal ends `disconnected · login failed` with Reconnect, the right password connects, and its offer replaces the refused saved password on Save | `A_refused_password_or_no_user_asks_in_the_terminal` |
| A refused key on open falls back to the login lines in the terminal on the same connection; the typed password connects | `A_refused_key_falls_back_to_the_password` |
| Three wrong passwords after a refused key end `disconnected · login failed` with Reconnect | `A_refused_key_falls_back_to_the_password` |
| A Shift+right-click paste at `Password:` takes the whole line, a trailing newline submits it, and nothing is echoed | `A_refused_password_or_no_user_asks_in_the_terminal` |
| Edit in the drawer fills the form; an RDP session keeps its `rdp` block and moves its saved password to the new `ssh:rdp:` target with its host; an SSH session moves its password with its port; key auth forgets it | `Rdp_settings_and_credentials_follow_the_form` |
| Kerberos logs in with `gssapi-with-mic`, sshd checks the MIC; a principal not allowed for the user is refused; a context error reaches the message; a server without Kerberos says so | `LiveTests.Kerberos_…` (MIT GSS-API in WSL or the container) |
| The form offers `kerberos`, with neither key nor password; against the fixture SSPI's own failure reaches the message line; `delegate kerberos ticket` is saved | `The_form_connects_refuses_and_asks` |
| A delegated ticket reaches the server (`klist` there shows sshtest's `krbtgt`); without delegation the server has none | `LiveTests.Kerberos_delegation_gives_the_server_a_ticket_only_when_asked` (MIT GSS-API in WSL or the container) |

## Connecting

| Item | Test |
|---|---|
| The form fills from a session, New empties it, `user@host:port` splits; Save and Save & Connect with a saved password; rename, key and startup in one Save | `Connect_screen_saves_and_connects` |
| The dialog's Cancel while connecting removes the tab it added; an opened RDP tab's status-line Cancel during its jump host's connect says `connect cancelled`; a black-hole `Session.ConnectAsync` is cancelled; closing a connecting tab leaves no connection | `The_form_advanced_proxy_and_cancel`, `LiveTests.A_connect_to_a_black_hole_can_be_cancelled` |
| `~/.ssh/config` forwards become the app's `L/R/D` lines, every occurrence; keepalive (`0` is off), compression, agent, X11 (yes-words, any case) and SetEnv are imported; an inexpressible forward and the un-imitated keywords are noted | `SshConfigTests.Forwards_are_imported_as_the_apps_lines`, `Keepalive_compression_agent_x11_and_setenv_are_imported`, `What_the_app_will_not_imitate_is_noted`, `SessionImportTests.Ssh_config_options_reach_the_session` |
| A saved session named on the command line opens one tab and connects; startup sessions are skipped | `A_saved_session_named_on_the_command_line_connects`, `CommandLineTests` |
| One window per user: a second start with a saved name opens it in the running window and exits 0; `--new` opens the dialog; `--drawer` the drawer; no arguments only brings it forward | `A_second_start_opens_its_session_in_the_running_window`, `A_second_start_goes_to_the_last_window_or_the_form` |
| A start deletes an unpacked copy of the app in `%TEMP%\.net\GlitchPipe` that no one has started for a day | `A_start_deletes_an_old_unpacked_copy_of_the_app` |
| The jump list: `Saved Sessions…`, `Quick Connect…`, the favourites under `Favourites` first in the drawer's order (an RDP favourite as `name (rdp)`), and under `Recent` the five latest non-favourite saved sessions, newest first, names quoted; a renamed session leaves it | `JumpListTests`, `The_taskbar_jump_list_lists_recent_sessions_and_opens_one`, `A_renamed_session_leaves_the_jump_list`, `A_favorite_is_starred_listed_and_kept_by_an_edit` |
| `ssh://user@host:port` on the command line opens an unnamed tab that connects like the form; a password in the target is refused in the message line; unknown options and bare hosts are refused | `A_target_on_the_command_line_connects_unnamed`, `Command_line_errors_end_their_tabs_without_dialogs`, `CommandLineTests` |
| After a refused connect the `Connect` action has the keyboard and retries; an asking field keeps the focus | `The_form_connects_refuses_and_asks` |
| Closing tabs on frozen sockets stays responsive (each close under 1 s), the window exits within 3 s; `DisposeAsync` yields before the network teardown | `Closing_tabs_on_dead_connections_stays_responsive`, `LiveTests.Disposing_a_session_on_a_dead_socket_returns_at_once` |
| Closing a tab while the server floods it keeps the app up, twice over | `Connected_tab_paste_box_scrolling_and_cursor` |
| The drawer lists folders and their counts, sessions without a folder first, `⚡` for a startup session; Open connects with the session's terminal type | `Drawer_lists_folders_and_opens_with_terminal` |
| The row menu: Open, Open in New Tab (always a tab), Edit… (dialog filled in, no tab, no connect), Duplicate (`NAME (2)`, selected), Favourite (writes at once; a duplicate is not a favourite), Delete asked in the drawer's message line, Cancel the default, Escape keeping it | `Drawer_row_menu_keyboard_names_and_filter`, `A_favorite_is_starred_listed_and_kept_by_an_edit` |
| Edit…, Delete, Duplicate Tab and Close Tab name `F2`, `Delete`, `Ctrl+Shift+D` and `Ctrl+Shift+W`; the `dark shade` setting is saved and a menu opened after Apply has the new shade | `Context_menus_use_the_theme_and_name_their_shortcuts` |
| Every brush and gradient in the theme takes its colour from the palette's table, Theme.xaml holds no colour literal, and every theme has every token | `ThemeTests.Every_colour_comes_from_the_palette` |
| High contrast maps every token to one of Windows' five system colours | `ThemeTests.High_contrast_maps_every_token_to_a_system_colour` |
| A press anywhere on a closed list opens it, not only on the chevron; an editable list keeps its text for typing and opens from the chevron | `ThemeTests.A_press_anywhere_on_a_closed_list_opens_it` |
| The window's one `≡` tab menu acts on the active tab: Duplicate duplicates it, Close closes it, and Enter/Escape work the keyboard | `The_tab_menu_acts_on_the_active_tab` |
| The tab menu shows only what applies: Paste and Forwards… on a connected SSH tab, Copy with a selection, Select All, Mark Text and Reset Screen and Scrollback on a terminal, the tab items and About on an RDP tab, no tab items with no tab (Layouts, Sessions, Search Commands…, Go to Tab…, New Window, Reopen Closed, Settings…, About, Exit); 5 separators on a connected tab; About opens a box (maker, version, build's local date and time, exe, runtime, running time), Escape closes it | `The_tab_menu_shows_only_what_applies` |
| A pill's menu key opens the tab menu's part for that tab (Copy to Layouts, 3 separators; Sessions, Search Commands…, Go to Tab…, New Window, Reopen Closed, Settings…, About and Exit are in ≡ only); Duplicate Tab acts on the pill's tab without switching to it, Forwards… makes it active and shows its forwards | `The_pill_menu_is_the_tab_menu_and_selects_all` |
| The Forwards card closes when the keyboard switches tabs (Ctrl+Tab), so it never acts on a tab the user is not looking at | `Forwards_warn_refuse_and_the_card_follows_the_tab` |
| The Forwards card updates a row in place: with that row's Remove focused, the row turning `target refused` keeps the keyboard on the same Remove. Remove disables itself while its removal runs (code only: UI Automation cannot order two clicks against it) | `Forwards_warn_refuse_and_the_card_follows_the_tab` |
| A saved session whose `forwards` holds a line twice shows two rows in the card (one `listening`, one `failed: …`), and the card still adds and closes after a refresh carrying the pair | `Saved_forwards_are_listed_and_saved_exactly` |
| Select All in the tab menu selects the whole buffer, history and prompt, and Ctrl+Shift+C copies it from the first line to the last | `The_pill_menu_is_the_tab_menu_and_selects_all` |
| `Ctrl`+click opens only absolute http(s) links (OSC 8 or plain text), never file/UNC/javascript/ms-*; a plain click selects; a mouse-tracking program gets a `Ctrl`+click off a link, and one on a link opens it even there | `LinkOpenerTests`, `Ctrl_click_opens_a_link_and_nothing_else` |
| Find (`Ctrl+Shift+F` or the tab menu) shows a focused field, searches after the debounce, counts and steps matches with Enter, closes on Escape with no selection and gives the terminal the keyboard | `Find_highlights_steps_and_gives_the_keyboard_back`, `The_pill_menu_is_the_tab_menu_and_selects_all` |
| Find's keys work from any control in its bar: Tab to `Aa`, Space and Enter press it, Escape closes the bar and gives the terminal the keyboard | `Find_keys_work_from_any_control_in_the_bar` |
| Reset Screen and Scrollback empties the history, resets the character set and cursor mode, keeps the connection, says `screen reset`; Up reaches the shell normally | `The_pill_menu_is_the_tab_menu_and_selects_all`, `TerminalNativeTests.Ris_and_erase_scrollback_empty_the_history`, `TerminalBridgeTests.A_reset_is_never_inside_a_shown_chunk` |
| Field and combo edges are `FieldLine` (`#626B7D` dark, `#7A8494` light; 3.53:1 on `Input`, 3.12:1 on `Panel` — the grey shade's; light 3.78:1 / 3.28:1) unfocused and keep the focus colour when focused | `ThemeTests.FieldLine_meets_3_to_1` |
| Light's text pairs pass AA (4.5:1; 3:1 for field edges and the scroll bar's thumb) | `ThemeTests.Light_text_pairs_pass_AA` |
| `theme` reads and writes as a word, an unknown one is dark, and resolves against Windows' light/dark, and high contrast wins | `AppSettingsTests.Each_setting_is_written_by_its_name_and_a_bad_value_leaves_the_rest`, `ThemeTests.The_theme_setting_resolves_against_Windows` |
| `theme` `light`, and `as Windows` with Windows light, paint the header, a menu and the Settings dialog light; `as Windows` follows Windows going dark with no restart; the `theme` row shows the saved value, greys `dark shade` in light, Apply of `dark` repaints the open dialog | `The_light_theme_paints_the_window_menus_and_settings` |
| With Windows in high contrast the header, a menu and the Settings dialog take Windows' colours whatever `theme` says, the theme rows are greyed with a note, and all follows high contrast going off and on while Settings is open | `High_contrast_paints_the_app_in_windows_colours` |
| Focus comes back after Yes, Cancel, a notice's action and a drawer answer, without stealing it from a field the action focused | `Focus_returns_after_a_question_or_a_notice` |
| Copy and Paste in the tab menu use the active terminal's selection and clipboard | `The_pill_menu_is_the_tab_menu_and_selects_all` |
| Save by typing a name into the form does not connect; a new session goes to the bottom of its folder | `A_new_session_goes_to_the_bottom` |
| A connected tab is all terminal: Tab reaches the shell (bash completes `ech`); arrows, Home, End, Page Up and Page Down reach it (`ESC [ A` …, `ESC O A` in application cursor mode, Up recalls the last command); focus stays in the terminal; the window's close question sits at the header's right end by the caption buttons; a duplicated tab reuses the typed password from memory and connects without asking | `Connected_tab_programs_paste_and_close` |
| A duplicated key tab shares the connection and does not ask for the passphrase (one `Connection from`, `shared with`) | `An_unlocked_key_is_reused_and_asked_in_place` |
| Duplicate on a connected SSH tab opens a second shell on the same connection: no login, one `Connection from`, `shared with`, and closing the first keeps it | `Duplicate_opens_a_second_shell_on_the_same_connection` |
| A shared tab's `Forwards…` is disabled with `forwards belong to <first title>` | `Duplicate_opens_a_second_shell_on_the_same_connection` |
| A refused extra shell falls back to a new connection with `new connection: …` (two `Connection from`) | `Duplicate_falls_back_and_keeps_the_note` |
| An ended SSH tab keeps its terminal and scrollback and shows Reconnect and Edit Session…; Reconnect reconnects, Edit Session… opens the dialog for that tab, and an ended background tab opens no dialog | `An_ended_tab_keeps_its_terminal_and_offers_reconnect`, `Minimum_window_fits_the_connect_row_and_status_line` (Edit Session…), `A_background_tab_ending_opens_no_dialog` |
| Closing the last connected tab leaves the empty state (`no connections`, New Connection…, Saved Sessions…) and the app does not quit | `Closing_the_last_tab_leaves_the_empty_state` |
| Dragging a pill reorders the tabs and the window's own order (closing picks the new neighbour); past the end it lands first or last; a drag does not select; a press on × that moves reorders nothing; click then hover along the strip drags nothing; a tab closed while a pill is held ends the drag, app up | `Tab_pills_reorder_by_dragging` |
| Many tabs: pill titles shrink evenly down to 40 DIP, then the strip scrolls keeping the active pill in view; `+` stays inside the window, left of the caption buttons, at 13 tabs, 1278 × 800 and 900 × 520 | `Many_tabs_keep_the_new_tab_button_reachable` |
| A tab's question hangs in a card under that pill and names the tab; every pill stays visible, the card is below the header and inside the window, the clicked × is not inside it, it follows a window move; the window's own question hangs at the right under the caption buttons | `A_tab_question_hangs_under_its_pill_and_names_it` |
| Double-click a pill's × fast (build VM only, RealInput): the question opens, the tab stays, the window does not maximize; a moment later Cancel and Close work | `A_real_fast_double_click_on_a_pills_close_only_asks` |
| Double-click the header's empty part (build VM only, RealInput): the window maximizes, then restores | `A_real_double_click_on_the_caption_maximizes_and_restores` |
| Two questions wait their turn: the first stays on the card, its pill says `question open`; the second opens at once, the first shows `question waiting` and a `?` mark; the same question twice does not queue; answering the second brings the first back; cancelling both leaves the tabs and no mark | `Questions_wait_their_turn` |
| A question card hides while Settings' modal disables the window and comes back, with the same question, when Settings closes; no question shows behind the dialog | `A_question_waits_behind_a_modal_dialog` |
| A background SSH tab that prints on its normal screen marks its pill `off · new output` with a blue exclamation point; a quiet connected tab shows a green checkmark; the active tab stays `on`, `off` when not the marked one; activating the marked tab clears it; alternate-screen redraws do not mark it; a bell shows the bell mark on a background pill, and in the active tab a flash that covers the whole terminal and is gone within a second | `A_background_tab_shows_new_output` |
| The drawer opens from the app's icon in the header's corner over the running session (left edge, below the header, 300 DIP wide, content-area tall), closes with Escape and the corner, terminal gets the keyboard back; `+` opens the connection dialog, no tab; the session keeps its size, the server sees no WINCH | `Drawer_opens_over_a_session_without_resizing_it` |
| A real click on `+` opens the connection dialog (build VM only) | `Real_input_clicks_a_button` |
| An empty user with `ask` says `login as` and waits in the user field; with `Windows user` it is saved empty | `The_form_connects_refuses_and_asks` |
| `kerberos`, `askUser`, fonts and the advanced options round-trip; the empty user resolves like PuTTY | `SavedSessionStoreTests` |
| Startup sessions open in their own tabs, titled by their names before they connect; the right-most tab is active with the keyboard; Make Active picks the active tab after the next start; one without a saved password waits with the `asks` state word and takes the keyboard when shown (a right-most asking tab has it at `Password:`) | `Startup_makes_the_right_most_tab_active`, `Startup_sessions_connect_in_their_own_tabs` |
| A held startup host does not block the next startup tab connecting | `Startup_does_not_wait_for_an_unreachable_host` |
| A startup tab that fails ends `failed` on its own status line with no dialog, and the other startup tabs carry on | `A_failed_startup_tab_opens_no_dialog` |
| The tab title follows the setting (name by default, user@name, host, user@host) on an open tab when saved; a typed connection shows user@host; a condensed tab font narrows the title | `Tab_titles_and_the_tab_font_follow_the_settings`, `TabTitlesTests` |
| Every terminal type reaches `$TERM`; `COLORTERM=truecolor` is advertised | `LiveTests` |
| A new default terminal size reaches a connected tab at once; a session's own size wins; the interface font is applied in place; a size of 99 is refused; `Ctrl`+wheel zooms | `Fonts_follow_the_settings_the_session_and_ctrl_wheel` |
| The cursor's shape and blink are settings (seen as bar and as underline, with blink off); Apply changes a connected tab at once: a bar is a thin line at the cell's left, an underline at its bottom, steady with blink off; the two rows sit inside the card on the value column; a server cursor reset (ESC [ 0 q) brings back the setting's cursor | `Connected_tab_paste_box_scrolling_and_cursor`, `TerminalBridgeTests.A_cursor_reset_brings_back_the_settings_cursor` |
| Keyword highlighting: the four lines parse (plain words, `/…/` with spaces, an unclosed `/` as a word) into the control's list in the scheme's bright red/yellow/green/cyan (Solarized Dark and Light: the normal ones); whole words, case ignored, regex, a plain hit winning an overlap; nothing sent when off; a regex .NET cannot parse is refused with `highlight red: /…/ is not a valid regex (…)` | `KeywordHighlightTests` |
| Keyword highlighting colours a whole word in the output red in a Campbell tab and not its substring `errors`, and turning Settings' `highlight` switch off removes the colour at once | `Keywords_are_coloured_in_the_output` |
| A session marked `log`, or `Log to File` ticked on a connected SSH tab, writes one plain-text file per connection in the log folder, with the login header and the stop line; escape sequences and controls are gone, a second log is a second file, an unmarked session writes none | `A_session_logs_its_output_to_a_file`, `LogTextTests.Logs_are_plain_text_with_optional_timestamps` |
| A log that reaches its size ends with `== continued in <file> ==` and continues in a new file whose header is followed by `== continued from <file> ==`; output lines whole and in order; the last file ends with the stop line | `SessionLogTests.A_full_log_continues_in_a_new_file` |
| Only the app's own `.log` files older than `logKeepDays` are old enough to go, never another program's file, a non-`.log`, a subfolder's, or anything on a UNC path; 0 keeps them all | `SessionLogTests.Only_this_apps_old_logs_are_removed` |
| At start an old app log in the configured log folder is moved to the Recycle Bin, and a file the app did not write stays | `Old_logs_are_removed_at_start` |
| With `reopenTabs` on, the tabs left at close come back after the startup sessions in their order, each session once (a duplicate's second shell is not a tab), the right-most active, all connecting; with it off only the startup tabs open | `The_last_tabs_reopen_when_asked` |
| With `Send Input to All Tabs` on, typing in one connected SSH tab reaches every other not left out (pastes through each tab's own filter), a left-out tab gets nothing, mouse/focus reports and the terminal's own answers stay home, pills show the input mark and the status ` · input to N tabs`; leaving out and turning sending off stop it; a tab that connects while it is on gets nothing until its mark is clicked; a password typed at a login question reaches no other tab | `Typed_input_goes_to_every_tab_not_left_out`, `TerminalBridgeTests.Only_typed_input_is_user_input` |
| The connected SSH status line leads with the host (and port when not 22) and keeps warnings and details; its HelpText carries the kex, cipher, full fingerprint, terminal type and grid, trimmed with `…` at the smallest window | `The_form_and_host_keys`, `Minimum_window_fits_the_connect_row_and_status_line` |
| `Show Advanced`: a bad environment line is refused; zlib, keepalive, a local forward and X11 reach the server; the status line shows `zlib`, the forward, X11 and the refused variable; Move To then Edit… keeps all of it in the form | `The_form_advanced_proxy_and_cancel` |
| A forward bound beyond the default is shown with its bind; the form warns `exposed beyond this machine` for a non-loopback bind, and the status lists it; a loopback alias is shown without the warning | `Forwards_warn_refuse_and_the_card_follows_the_tab`, `PortForwardTests` |
| The session form is on one grid: every value, checkbox and note starts at the value edge, except the inline `if empty` (right of the user field, on its row); fields are one of three widths (number 72, choice 200, name 336); the value column is 500, and host with port, font with size, key with `Browse…` and the forwards list end there; no field runs under the scroll bar at 1100 × 900 and 900 × 520; no label is clipped, also with Courier New; a 60-character jump host keeps its width; the form fits 900 × 520 without sideways scrolling, Connect in view | `The_form_and_its_forwards_fit_and_edit`; the grid itself by eye |
| The connection form is a modal dialog over the window: as wide as the form grid, scroll bar gutter and padding (about 695), centred, titled like the form, Connect/Save/Save & Connect/Cancel pinned; the main window takes no input; it follows the window's move and resize and closes with Escape, Cancel or × | `LayoutTests.The_form_is_a_dialog_over_the_window`, `The_form_is_a_dialog_over_the_window` |
| The dialog centres over the owner's real window rectangle, including a maximized owner, and the title is shown once (the form's own heading is hidden in the dialog) | `LayoutTests.The_form_is_a_dialog_over_the_window` |
| A maximized window stops at the taskbar: its bottom is the work area plus the resize border, the close button keeps its gap to the work area's edge, and the window cannot be smaller than 900 × 520 | `The_maximized_window_stops_at_the_taskbar` |
| Settings is a modal dialog over the window, the connection dialog's width, centred, titled `settings`, the main window taking no input; Escape closes it without saving; a posted click in the main window leaves it open | `Settings_is_a_dialog_over_the_window` |
| The Settings form is on the same grid: every value starts at the value edge, the name/choice/number widths hold, number fields, tab width and `Default` end at the value edge, the two copy checkboxes are a checkbox row apart and the clipboard checkbox a row below, no label clipped; the Keyboard page keeps the dialog's size, its list scrolls, `Put Back Every Key` is at the value edge, and at its top, middle and bottom every label starts in the label column, whole, and every key box runs the value column | by eye |
| The drawer's filter is a form field's height; its actions are one row under the launch card on the card's edges (`New Connection…` filling the width, then `⋯`), one height; `⋯` opens New Folder…, Import…, Export… and Settings… | by eye |
| Import and Export are on the form's grid: source (name) and folder (choice) start at the sheet's value edge, so do the export's `include`, `in the file` and `passphrase` rows and the notes; the two passphrase boxes are choice-wide from that edge; the table header has no bright pixel (no white resize handle) | by eye |
| On an ended SSH tab the tab menu keeps every item in order, greys what needs a connection (`Send Command` included) and opens below the header, not over the tabs; the resize grip sizes the window from its bottom-right corner, the status line left of it is the window's own, and it is gone when maximized. Header sizes (40 high, 32 px tabs, `+` and `≡`) by eye | `An_ended_tab_greys_its_menu_and_the_grip_resizes` |
| More tabs than fit: `‹` `›` appear between the pills and `+`, left of `≡`; the arrows walk the strip to either end, dimmed there but still enabled (a disabled arrow passed a double-click to the header, which maximized the window); none of the four buttons moves | `Many_tabs_scroll_with_fixed_arrows` |
| A background startup tab prepares its terminal while selected, then connects while the right-most tab is active | `Startup_sessions_connect_in_their_own_tabs` |
| An opened session whose jump names a missing session ends `failed` with `jump host … is not a saved session` on the status line and no dialog | `A_jump_chain_is_made_of_saved_sessions` |
| The dialog's Cancel on a reconnect closes it and keeps the ended tab (links and terminal output); a late login is disposed when it completes and never reconnects | `Cancel_stops_a_reconnect_from_edit_session` |
| `r` after `exit` reconnects in the same tab; `r` for a typed password after exit asks in the terminal, no dialog | `An_ended_tab_keeps_its_terminal_and_offers_reconnect`, `A_refused_key_falls_back_to_the_password` |
| The drawer's launch card names its program (`Launch Command Prompt (cmd.exe)`); its `Edit…` sets it in the `local program` box, its ▾ lists the shells with the card's ticked and `Edit…`, one click runs it in a new tab, a paste reaches it, the tab's Edit Session… shows the box; the tab is named after the program, shows `running · cmd` with ` · bundled ConPTY` in the tooltip, offers no Forwards… or Files, reports `ended · cmd exited with code 3` with **Restart**, `r` restarts it; `ö€` echoes back and Ctrl+C stops a `ping -t`; the font row refuses 99 (`font size must be 6–36`), saves 20 and the tab redraws with fewer columns | `A_local_tab_runs_a_program_and_restarts_after_it_exits` |
| A tab is made by Connect, not by +: Connect adds the tab and closes the dialog; a failed Connect keeps it; Cancel removes a tab that never connected and keeps one with history; with no tabs the empty state shows | `The_form_and_host_keys`, `A_failed_connect_keeps_the_dialog_and_cancel_removes_the_tab`, `A_new_tab_opens_the_drawer_as_a_launcher`, `Cancel_stops_a_reconnect_from_edit_session` |
| With agent forwarding off in Settings the form shows only `agent forwarding is off in Settings`; allowing it shows `forward agent` at once, and `every key in the agent` one box in under it, greyed until `forward agent` is on | `The_form_and_its_forwards_fit_and_edit` |
| The rdp options are on the same grid, one form row apart, and switching ssh → rdp → ssh keeps every value at the value edge (the shared user row excepted) with no rows overlapping | by eye |
| Every forward is a row in the form under `ports`, with its sentence and OpenSSH line (nine shapes: L/R/D, loopback and exposed bind, loopback and reached target, IPv6); none says `none`; an invalid line is refused by the editor with the parse error, no row added, Cancel keeps the form | `The_form_and_its_forwards_fit_and_edit`, `PortForwardTests.Describe_reads_each_forward_in_plain_words` |
| `Edit Forwards…` opens the one editor as a page of the dialog on a working copy: title `forwards · <session>`, one dialog only, rows without Open in Browser, Cancel and Escape keep the form's list, Done copies it back, a second forward on the same listen endpoint is refused, Save writes the three lines | `The_form_and_its_forwards_fit_and_edit` |
| The editor's rows keep every Remove inside the list, the list never scrolls sideways, each add label fits its column, and the target and the whole line end at the same right edge | by eye |
| The editor keeps its buttons reachable at the smallest window: six forwards make the card taller than the dialog, so the card scrolls, `Done` comes into view and applies all six | `The_form_and_its_forwards_fit_and_edit` |
| A connection through a forward whose target refuses says `fwd L <port>: target refused` once in the status line however many fail, reason in the tooltip; a later good connection clears it | `Forwards_warn_refuse_and_the_card_follows_the_tab`, `LiveTests.A_refused_target_is_named_and_cleared_by_a_good_connection`, `LiveTests.Many_refused_connections_name_the_forward_once` |
| The Forwards card adds a local forward from the direction, port and target fields, shows its line and sentence before Add and `listening` after, carries traffic, opens `http://localhost:<port>/` through the link opener, removes it (row and listener go, status line follows), and disables Add when the session ends | `The_forwards_card_adds_removes_and_opens` |
| A forward added in the card of a saved session's tab is in that session's `forwards` in `sessions.json` at once; an `environment` edited on disk meanwhile and every other session stay, and the card shows no Save and no unsaved note. With the file held the forward works, the card says `changes are for this tab only` and `Save to Session` writes the tab's set | `Saved_forwards_are_listed_and_saved_exactly` |
| A duplicated tab with its own connection starts with the original's live set, and when a change of it could not be saved says `changes are for this tab only` against what the saved session holds on disk, and offers Save | `Duplicate_falls_back_and_keeps_the_note` |
| A form-typed tab offers no Save to Session after a change but says `changes are for this tab only` | `The_forwards_card_adds_removes_and_opens` |
| A reconnect restarts the tab's live set (a removed forward stays gone), starts with no refusal, and the new forward carries traffic; the form shows that set after a disconnect, and an edit there before Connect wins; a forward saved in a connected tab's form is still saved after the shell ended and another field was saved | `A_reconnect_restarts_the_tabs_set`, `LiveTests.A_local_forward_added_while_connected_carries_traffic_and_removing_closes_it`, `LiveTests.A_local_and_a_remote_forward_may_use_the_same_port_number`, `LiveTests.Adding_a_taken_port_is_refused_and_changes_nothing` |
| A local and a remote forward may use the same port number: L listens here, R on the server, so neither refuses the other | `LiveTests.A_local_and_a_remote_forward_may_use_the_same_port_number` |
| An oversized SecureCRT file is skipped with one note | `SecureCRT_skips_an_oversized_file` |
| A fault in an action writes a fault report and a card says so, and the app goes on; a fatal crash writes one report and exits 3; the next start shows the notice once; no password is in the report; a settings file with a bad value shows the settings notice at the start, is kept as `settings.json.bad`, and the rest of it is used | `A_crash_writes_a_report_and_the_next_start_says_so`, `CrashReportTests` |
| A session or folder delete offers `Undo` in the message line; Undo restores the session in its folder and place, or the folder with its sessions; the saved password stays until the offer ends (then removed), hiding the drawer ends it; a file changed since says `saved sessions changed · nothing to undo`; a failed Undo removes the saved password | `A_deleted_session_can_be_brought_back`, `SavedPasswordsTests.A_failed_undo_forgets_the_deleted_sessions_password` |
| The control's full-screen requests (DISPID 8/9) raise their events once and DISPIDs 5/6/8/9 write `enter-full-screen`/`leave-full-screen`/`request-go-full-screen`/`request-leave-full-screen` | `RdpEventsTests.Full_screen_requests_are_delivered` |
| With `viewer` set to `C:\Tools\look.exe`, F3 on a server file copies `note.txt` to a folder under `SSH_VIEW_DIR` and starts the program with that copy as its one argument (the seam line), reads `view-me`, says `viewing note.txt in look.exe`, no internal viewer; F3 on this PC's `run.bat` passes its own path, never runs it | `The_viewer_setting_opens_a_program` |
| F3 on a server file opens it in the same viewer over the tab's own SFTP channel: the 17 B cp437 art shows as `██▓▒░ ──`/`scene`, E cycles 1252/utf-8/cp437, Escape leaves the row selected, a 300-line file's End shows `line-300` and 100 %, Home returns, Q closes; a 40 MB file with no line break opens at once and reaches 100 % with End | `F3_views_a_file_in_the_file_tab` |
| F3 on a file in this PC's pane opens the viewer over the panes and command line, inside the window, following a resize and move; the cp437 art is `██▓▒░ ──`/`scene`, the status names the file, 17 B, 100 %, cp437, wrap off; Esc restores panes, selection and the pane's keyboard; `local-ok` shows, Q closes; a folder says `only a file can be viewed`; the row menu's View opens it, F3 closes it | `The_viewer_covers_the_panes_and_follows_the_window` |
| The viewer's encoding comes from the first 64 KiB (BOM, valid UTF-8, `.nfo`/`.diz` 437, else 1252); every cp437 byte has its character; wrap defaults off for `.nfo`/`.diz`; `e` cycles UTF-8 → cp437 → 1252; the status names file, size, per cent, encoding and wrap | `ViewerTextTests.Code_page_437_has_a_character_for_every_byte`, `ViewerTextTests.The_encoding_is_read_from_the_first_bytes` |
| Lines end at CR, LF or CRLF (tabs expand, 0x1A in cp437 is `→`), wrap at the column count or break at 4,096 characters, an unfinished line is not shown, and a line start is looked for in the last 64 KiB | `ViewerTextTests.Lines_break_and_wrap_at_an_offset` |
| Block and box-drawing glyphs reach their cell's edges at 100 %, 125 % and 150 % with whole-pixel shapes, shades carry 0.25/0.5/0.75 opacity, every U+2500–256C/U+2580–2593 shape stays inside its cell | `BlockGlyphsTests.Blocks_and_lines_reach_their_cells_edges` |
| A sessions file that does not load offers `Use Backup` when the backup loads; the bad file is kept as `sessions.json.bad`, the backup becomes the file, the message says so | `A_bad_sessions_file_offers_its_backup` |
| Every save keeps the file before it as `sessions.json.bak`, and a file that did not load is never kept as the backup | `SavedSessionStoreTests.Every_save_keeps_the_file_before_it`, `SavedSessionStoreTests.A_backup_replaces_a_file_that_does_not_load` |
| Switching the settings folder loses nothing: there and back, with settings in both places and either answer, with a failure at each step, with a place that is away; an older version's folder is taken over; a stray `settings.json` beside the exe hides no sessions | `AppFoldersTests.A_switch_of_the_settings_folder_loses_nothing` |
| What another build wrote stays: a settings save writes only what it changed, and a sessions save keeps the fields it does not know, at the top, on a session and in its `rdp` | `AppSettingsTests.Settings_round_trip_and_a_bad_value_keeps_the_rest`, `SavedSessionStoreTests.Every_field_round_trips_and_unknown_ones_stay` |
| `sessions.json` is parsed once per path and again only when its size or time changes; every reader that only reads shares the result, while a write through any store is seen at the next read | `SavedSessionStoreTests.Every_field_round_trips_and_unknown_ones_stay` |
| `auth`, `protocol` and RDP `audio`/`keys` outside their values (a number included) refuse the session; `startupActive` stays on one startup session, the first in startup order | `SessionValidationTests.Enum_values_must_be_named_values`, `SavedSessionStoreTests.Startup_active_is_one_startup_session` |
| Full Screen on a connected RDP tab covers the monitor (window, remote surface, remote size rounded to 4), hides the header and status line, shows the 520 × 28 strip with title/status/pin/exit, exits to the same bounds and remote size, survives a maximised round trip, is absent for an SSH tab; closing in full screen saves the normal bounds and `Maximized`/`RdpStripPinned` | `Rdp_full_screen_covers_the_monitor_and_the_strip_leaves_it` |
| Full screen leaves on minimise (the window stays minimised and comes back to the same bounds) and on the remote session ending (the ended card and its Reconnect, no strip) | `Rdp_full_screen_ends_with_the_tab` |
| Full Screen on the Windows host resizes the remote desktop in place to the monitor (rounded to 4) and back, no reconnect; with `keys = fullScreen`, full screen starts `keys hook on`, the seam's Win+R sends `keys sent LWin R` and opens the remote Run dialog (pixel check), Escape closes it, leaving says `keys hook off left full screen` and later seam keys send nothing | `Full_screen_resizes_the_remote_desktop_to_the_monitor` |
| Ctrl+Alt+Break into the remote desktop enters the monitor-sized full screen, and a second press leaves it; the trace has both requests | `The_full_screen_hotkey_asks_the_app` |
| The first start offers what the import sources have, once (`ImportOffered`), and `Import…` opens on the source with the most (the tests have one source each); Escape imports nothing | `Import_from_putty`, `Import_from_securecrt` |
| A session's colour is a 2 × 14 mark before the name on its pill and after it in its drawer row; set in the form and from the row's menu, a folder's from its menu; a folder's colour reaches its sessions and an open tab, a session's own wins | `Edit_from_the_drawer_saves_through_the_form` |
| A saved command is sent from the tab menu with Enter, merges the session's then the app's, follows Send Input to All Tabs, is disabled when the tab is not connected; Edit Commands opens its own Settings page | `Saved_commands_are_sent_from_the_tab_menu` |
| A jump host may have its own jump host: the status line names the chain, one connection per hop and the target, the server's key trusted once, a loop refused at open with nothing connected; a `ProxyJump` chain is imported only when each hop names the one before it; four is the most | `A_jump_chain_is_made_of_saved_sessions`, `SshConfigTests.Only_a_single_alias_proxy_jump_is_imported`, `SavedSessionStoreTests.Field_limits_and_rules_are_enforced` |
| With `reopenTabs` off and tabs in `tabs.json`, the crash notice says `N tabs were open` (`1 tab was open`) with `Reopen N Tabs` (`Reopen 1 Tab`) and `Open Folder`, no Cancel; Reopen opens each recorded tab once, right of the start's own, no empty form, and notes the report as told, so it is offered once | `A_crash_offers_to_reopen_its_tabs` |
| An export with more than 1,000,000 PBKDF2 iterations is refused before deriving; exactly 1,000,000 still decrypts | `Changing_the_iteration_count_is_refused_or_detected`, `The_ceiling_itself_still_decrypts` |
| Scrollback defaults to 10,000, refuses 999 and 32,001 with the exact message, accepts 1,000/32,000, a stored 50,000 or 100,000 loads as 32,000 with other settings kept; a new tab keeps only its 2,000-line tail, an old tab 10,000 | `Scrollback_defaults_to_ten_thousand_and_has_bounds`, `Each_setting_is_written_by_its_name_and_a_bad_value_leaves_the_rest`, `Connected_tab_paste_box_scrolling_and_cursor` |
| A double-click selects at the app's delimiters and stays selected after copy; a double-click drag snaps word by word; a click drifting no more than the click drift setting (5 px by default) leaves the clipboard alone, a larger drift copies; a Shift+drag stays selected; delimiter changes reach open tabs | `Connected_tab_colours_double_clicks_and_paste_size`, `The_click_drift_setting_decides_when_a_move_is_a_drag`; wide characters manual |
| Pasting from the keyboard or Shift+Insert jumps to the bottom; the position comes from the wrapper's scrollbar; setting it off keeps the view | `Connected_tab_paste_box_scrolling_and_cursor` |
| A paste in the alternate screen is harmless | `Connected_tab_paste_box_scrolling_and_cursor` |
| Agent forwarding needs the global switch: off hides the boxes, warns and forwards no agent; on forwards one scoped key | `Agent_forwarding_needs_the_global_switch`, `The_form_and_its_forwards_fit_and_edit`, `The_agent_logs_in_without_a_key_file_or_password` |
| Compression negotiates `zlib@openssh.com` and 200 000 lines arrive intact; off unless asked | `LiveTests.Compression_negotiates_zlib_and_output_survives` |
| Environment variables are sent after `COLORTERM`; refused names are reported | `LiveTests.Environment_is_sent_and_refusals_are_named` |
| Local and SOCKS5 forwards reach the server side; a remote forward brings a connection back; a taken port is named and the session stays | `LiveTests` (`Local_and_dynamic_…`, `A_remote_forward_…`, `A_forward_that_cannot_listen_…`) |
| Forward lines parse as OpenSSH writes them; bad ones are refused | `PortForwardTests` |
| SOCKS5 and SOCKS4 proxies carry the connection, known_hosts gets the target's name; an HTTP proxy with Basic auth carries it, a wrong password is named, not retried; an unreachable proxy is named and retryable; with a jump host (one hop or a chain) the proxy and password carry the nearest hop | `LiveTests` (`A_socks_proxy_carries_the_connection`, `An_http_proxy_with_a_password_…`, `An_unreachable_proxy_is_named_and_retryable`, `A_proxy_with_a_password_carries_the_nearest_jump_host`) |
| Proxy lines parse; a password is never accepted in the URL | `ProxySettingTests` |
| A proxy with a user asks for its password; Save & Connect goes through it, keeps the password only in Credential Manager, and the next connect uses it | `The_form_advanced_proxy_and_cancel` |
| A jump host carries the connection; both host keys are asked for, each under its own name, and known_hosts gets the target, not the tunnel | `LiveTests.A_jump_host_carries_the_connection_and_both_host_keys_are_checked` |
| A target the jump host cannot reach is named and retried; a refused jump login is named, not retried; a `JumpHost` with no passphrase asker says it cannot ask (the tab sets one, so an SSH tab asks) | `LiveTests` (`A_target_the_jump_host_cannot_reach_…`, `A_refused_jump_host_login_…`, `An_encrypted_jump_key_…`) |
| A jump host is another saved session: a key, Kerberos or a saved password connects without asking; a password jump without one is usable and the tab asks; a jump with no user is refused; never itself | `SavedPasswordsTests.A_jump_host_is_a_session_that_connects_without_asking` |
| The form lists every other saved ssh session as a jump host; connecting asks once per host key and shows `via jump hop`; `jump` is saved | `A_jump_host_is_another_saved_session` |
| A password jump host without a saved password asks in the tab's terminal first, with its own header and `Password:`; the typed password is not in the scrollback, never offered for saving; the tab connects `via jump hop` | `A_jump_host_asks_its_login_in_the_terminal` |
| In a jump chain every hop asks its own login in the terminal, nearest first; the tab connects `via jump outer → mid` | `A_jump_chain_is_made_of_saved_sessions` |
| A wrong jump password says `Access denied` and asks again; three end the tab `disconnected · jump host hop: authentication failed: the server refused the password` with Reconnect, and the target is never contacted | `A_jump_host_asks_its_login_in_the_terminal` |
| Escape at the jump host's question prints `^C` and ends the tab `disconnected · login cancelled` with Reconnect; only the jump asked | `A_jump_host_asks_its_login_in_the_terminal` |
| Duplicate reuses the jump host's typed password; the copy connects without asking for it | `A_jump_host_asks_its_login_in_the_terminal` |
| `ProxyJump` with one alias is imported as the jump host, a chain only when each hop's own `ProxyJump` names the one before it; `user@host:port` and `none` are not | `SshConfigTests.Only_a_single_alias_proxy_jump_is_imported` |
| A proxy password stays while a session uses that proxy and is forgotten after | `SavedPasswordsTests.A_proxy_password_stays_while_a_session_uses_that_proxy` |
| A cut connection keeps the scrollback and reconnects on the saved schedule (5 s, 15 s, 30 s, then every 60 s; the test sets 1 s and 3 s): the status line counts the attempt and next delay, a connection lost again within a minute goes on with the count, the pill says `retrying`, after the give-up time `[could not reconnect for …]` with Reconnect / Edit Session…; with `reconnect automatically` off a loss says `press r to reconnect` and nothing retries until `r`; `exit` keeps the terminal and shows the same links; Escape and `Stop` each end the wait for the next try, `disconnected · reconnect stopped · press r to reconnect`, nothing is tried after that and `r` still works | `A_lost_connection_retries_then_waits_for_r` |
| A cut connection is a loss and `exit` is not; a terminal handler failure ends the tab and is not retried; an unreachable server is retryable and a refused password is not | `LiveTests` (`Closed_says_whether_…`, `A_terminal_handler_failure_ends_the_session`, `A_refused_port_is_retryable_…`) |
| A password session waits for `r`, which asks for the password in the terminal; the others stay closed | `Five_tabs_and_a_server_going_away` |
| Reconnect All in the tab menu reconnects every tab that shows Reconnect (two typed-password tabs ask again from one click) and is greyed when none does; an ended SSH tab's menu lists it | `Five_tabs_and_a_server_going_away`, `An_ended_tab_greys_its_menu_and_the_grip_resizes` |
| A lost session with a typed passphrase asks for the passphrase in its terminal; a typed proxy password asks `Password for proxy …` there | `The_form_connects_refuses_and_asks`, `Reconnect_asks_for_the_proxy_password` |
| An RDP session opened outside the form with no stored password asks in a centred dialog: the target, `User` pre-filled, `Password` focused, `save password`, Connect/Cancel bottom right on one row inside the dialog; an empty Connect says `enter the password` and keeps the dialog; the assumed logon keeps the save pending (`password not saved yet…`), xrdp never confirms and stores nothing even after the tab closes, a Windows host stores it only after `OnLoginComplete` | `An_rdp_session_asks_its_password_in_a_dialog`, `WindowsRdpTests.A_dialog_password_is_saved_after_the_logon_completes` (Windows VM) |
| Cancel in the RDP dialog ends the tab with `login cancelled` and Reconnect asks again; Escape ends it the same way, and Edit Session… opens the form | `A_background_rdp_tab_waits_until_shown`, `Duplicate_tab_of_an_rdp_tab` |
| RDP from the form: the protocol shows the RDP settings and hides the SSH fields, port 22 becomes 3389 only while it is the default, an empty user asks `login as`, the password is asked and saved under `ssh:rdp:user@host:port`, never the SSH target; an unsaved form never uses the stored credential and asks | `Rdp_settings_and_credentials_follow_the_form` |
| An RDP connection to a closed port shows the control's description with a `failed` pill, keeps the dialog and re-enables Connect | `The_form_connects_refuses_and_asks` |
| RDP clipboard/printers/audio/keys round-trip through the form | `Rdp_settings_and_credentials_follow_the_form` |
| An RDP tab fits the tab: the status size is even, at least 200 and matches the remote display; a resize changes both; no activity mark; closing it, the only tab, asks and leaves the empty state, app up | `Rdp_opens_a_saved_session_and_fits_the_tab` |
| A window resized while an RDP tab is still connecting (the certificate question is up) is fitted once the desktop connects, in place, and the remote display matches | `Rdp_a_resize_while_connecting_is_fitted_once_connected` |
| An RDP tab through an SSH jump: the jump's host key is checked first (asked in the tab's RDP host-key page if unknown), then the server's certificate is read through the tunnel and the first one asks `… · trust it?` in the header (pinned in `rdp_known_hosts`; one with another key asks `Replace`, Cancel ends `certificate changed · not connecting`; a pinned server whose certificate cannot be read is not connected to); the status ends `via modern (:port)` without `certificate not verified`; closing the tab closes the tunnel | `Rdp_through_an_ssh_session` |
| An RDP tab's unknown jump-host key is asked in its own dialog: the authenticity line, Cancel default and focused, `Accept and Save`/`Cancel` on one row bottom right; declining writes nothing and ends `host key for … was not trusted`, a changed key ends the tab with no Replace and stays as it is stored, Reconnect asks again, accepting writes one `known_hosts` line | `An_rdp_tab_asks_an_unknown_jump_host_in_its_dialog` |
| A background RDP tab whose jump host asks waits with the `!` on its pill and opens the key page only when it is shown | `A_background_rdp_tab_waits_with_its_jump_host_key` |
| An RDP tab connected from its own form through a jump host gets the jump host's key and password pages over the form (the form steps aside for each) and connects | `An_rdp_tab_asks_an_unknown_jump_host_in_its_dialog` |
| A jump host that logs in but refuses the tunnel to the RDP target: the tab says what the jump host said, not the control's `can't connect` | `An_rdp_tab_asks_its_jump_hosts_first` |
| An RDP tab's jump host with no saved password asks in its dialog first: the target line names the jump, user fixed, password focused, no save box; Connect connects through the tunnel; Cancel ends the tab `login cancelled` | `An_rdp_tab_asks_its_jump_hosts_first` |
| An RDP tab through a jump chain asks each hop's password in its dialog, nearest first, then the target; one SSH connection per hop | `An_rdp_tab_asks_every_hop_of_its_jump_chain` |
| A key used in one session is offered in every session's list, and a picked file too, the chosen key staying | `A_key_used_in_one_session_is_offered_in_another`, `KeyChoicesTests.The_list_has_every_key_in_use_once` |
| An RDP tab's jump host with an encrypted key asks its passphrase in the RDP dialog; a wrong one asks again; Cancel ends the tab | `An_rdp_tab_asks_its_jump_hosts_first` |
| An RDP tab's tunnel from the jump login is kept for the target's dialog, reused only for the same computer and jump login, and ends when it is cancelled | `An_rdp_tab_asks_its_jump_hosts_first`, `A_jump_host_asks_its_login_in_the_terminal`, `RdpTunnelForTests` |
| An RDP session is not offered as a jump host; a password jump asks in the dialog | `An_rdp_tab_asks_its_jump_hosts_first` |
| A connected SSH tab's `Files (SFTP)` opens `files · <title>` beside it on the same connection (one `Connection from`); the server's folder opens by path, Enter/Backspace work, `Files (SFTP)` again selects the one file tab, closing the terminal keeps the server's pane working, the file tab closes without a question | `Files_opens_beside_the_terminal` |
| A server without SFTP opens no file tab and shows `<title>: the server does not offer file transfer (SFTP)` as a notice with one action | `The_file_tab_keys_arrows_and_sftp_refusal` |
| At 900 × 520 the panes are equally wide, 8 apart, every list, path field, key button and name field inside the window, no list scrolls sideways, a 60-character name does not push the columns out; the server's headings are `name`, `size`, `permissions`, `owner`, `group`, `changed` at 1280 wide, `owner` and `group` gone at 900 | `The_file_panes_line_up` |
| 20,000 files: a re-read while the folder is opening still shows it; a re-read with all 20,000 selected keeps them selected, shows a new file unselected, every window answer under 1 s; while `ls big` runs, every answer under 1 s; closing the tab stops a running `rm` (no question, the terminal still answers `echo`) | `A_big_folder_stays_usable` |
| A file tab whose terminal drops says `connection lost · waiting for <title> to reconnect` and returns connected in the same folder; F4 with no editor set opens a server `.txt` as Windows has it and a server `.bat` with its edit action or Notepad, never running it | `A_file_tab_waits_for_its_terminal` |
| With no editor set, a type Windows would run is edited (its `edit` action, else Notepad), a name without an extension (none, or one with a space in it) opens in Notepad, and every other type opens as Windows has it; `.bat`, `.cmd`, `.exe`, `.js`, `.vbs`, `.lnk`, `.msi`, `.sh`, `.py`, `.jar`, `.rdp`, `.searchconnector-ms`, `.diagcab` and `.msix` count as runnable on this PC, `.txt`, `.log`, `.conf` and `.json` do not; a batch viewer gets a server's file name quoted, and never one with `%` | `EditorLauncherTests` |
| F5 opens the copy dialog and is answered with Enter; it copies the selected file both ways (`1 copied`, the bytes, the receiving list shows it); a file another program makes in this PC's folder shows without Ctrl+R, one the shell makes on the server shows when the file tab is shown again; a copy that would replace a file asks with `Overwrite`, `Skip`, `Overwrite All`, `Skip All`, `Overwrite Older` and `Cancel` on one row under the text; Skip says `1 skipped (already there)`, Overwrite copies the server's current bytes; Overwrite Older copies a folder's newer file and skips the older as `1 copied · 1 skipped (not newer)`; six files answered with Tab, Tab, Enter (Skip) quicker than the questions come are all left as they were | `F5_copies_both_ways` |
| `Overwrite Older` replaces a file there only when the one copied is more than 2 s newer; 2 s, the same time, an older file and the same instant in local time are not newer, and the summary counts them as `not newer` | `FileRulesTests.Overwrite_older_replaces_only_a_newer_file` |
| F7 makes a folder and F2 renames it; an existing name says `old: already there`; F8 asks (`delete old and everything in it from <host>? it cannot be undone`) under the file tab's pill; a changed selection says `the selection changed · nothing deleted`; Delete says `1 deleted`; F6 opens the move dialog, answered with Enter, and moves (`1 moved`); the right-click menu's New Folder… opens the name field; a cancelled Save and Close keeps the file tab open and the next close question also offers `Close Without Saving`, which closes and lists the edit for the next start; logoff leaves `<N> edits were not saved to the server` with `Open Folder` for the next start, which keeps those copies however old they are, for a week from then; the window's close question asks about an unsent edit, its Save and Close uploads it | `The_file_keys_work` |
| A file deleted here is in the Recycle Bin (`System.Recycle.DeletedFrom`), not gone | `A_deleted_file_is_in_the_recycle_bin` |
| A move leaves a skipped file and a changed original (counted as copied, not moved), deletes folders and links without following them; a link that replaced a folder is skipped by a move and removed by a delete; a name Windows cannot hold is skipped for copy, move and delete | `Moving_and_deleting` |
| Synchronise replaces and deletes only what its list showed: a file that changed or came since is left and said as `changed meanwhile`, a folder with something new at any depth is not deleted, and when a copy failed nothing is deleted; the older of two files is never picked, nor a folder deleted that holds a link or could not be read | `FolderSyncTests` (this PC), `Moving_and_deleting` (the server) |
| Renaming many files never replaces one: a name that is there is refused and the others go on; names that swap, go round or move up come out right, and when one of a round cannot be renamed all keep their old names | `ManyRenamesTests` |
| A copy on the server goes through the server's `copy-data` when offered and through this PC when not (each route in every progress row); the bytes, `755`/`600` modes, changed time, no part, a replaced file keeps `640`, a link to the source is skipped `the same file` with the source whole, and a stopped copy leaves the old file whole with no part | `A_server_copies_to_itself` |
| A move on the server renames a folder (same inode) and moves its link as a link; an existing folder is continued into with `already there` left in place; into itself and into an alias to the same folder are skipped `into itself` and `the same folder`; a move to another file system copies and deletes the original | `A_server_moves_within_itself` |
| Dragging two server rows here copies both; Shift moves; a FileDrop from another window with Shift still copies; Ctrl+click adds a row, Shift+click takes the range (`a`, Ctrl+`c` → exactly `a` and `c`; Shift+`e` → exactly `c`, `d`, `e`); dragging rows out to Explorer copies the server's files (a folder too) and this PC's, originals kept, its replace question leaves shh usable, while an 800 MB file is read the tab says `copying` and closing asks (Cancel keeps it) | `Files_drag_between_the_panes` (RealInput: build VM only) |
| The server's files as Windows' virtual files: before the drop only the dragged rows, after it everything inside the folders (links skipped, Windows names refused, case duplicates skipped, an unreadable folder skipped with its contents); the bytes are the server's; a file cut short or a dropped connection fails the read | `Dragging_out_gives_the_files` |
| F5 opens the copy dialog and Enter starts the copy; a running copy puts `copying` on the pill, the terminal still echoes while it runs, Ctrl+Shift+W asks `stop the copy and close files · <title>?` (Cancel keeps it), and × ends it `stopped · the part is kept` with only the part in the local folder | `Closing_during_a_copy_asks` |
| A typed copy from the command line puts `copying` on the pill too, and Ctrl+Shift+W asks `stop the copy and close …?`; Cancel keeps it | `Closing_during_a_copy_asks` |
| The file browser's rules: folders first, Windows names, sizes, time left, the copy pace, what a file tab does next, the window's close question | `FileRulesTests` |
| A copied folder's bytes and changed times both ways, its 60 small files several at once, each whole; a small file takes its start from its listing, copied again when that listing is old; skipped: existing, Windows names, links, pipes; a planted `.shh-part` link is not followed, nor is a file that became a link while it was edited saved through it; a cut copy, a stopped upload and a stopped small file leave nothing; a cut copy goes on with its own part and never with another file's; what somebody else saves while an edit's save goes up asks and is not overwritten; the median typed answer stays under 600 ms; a copy of unknown size reports at most once per 200 ms plus two | `A_folder_copies_both_ways`, `Copying_skips_what_it_must`, `A_planted_part_file_is_not_followed`, `A_cut_copy_leaves_no_whole_file`, `A_cut_upload_continues_where_it_stopped`, `A_stopped_copy_leaves_nothing`, `Typing_stays_quick_during_a_copy`, `A_small_download_takes_its_start_from_the_listing` |
| A batch with a folder counts its whole tree beside the copy and, once the listing ends, shows `30 % · file 37 of 412 · 1.2 of 4 GB · 20.0 MB/s · 2 min left`; the total never shows below what is copied (then no time left), the number never passes the count, the total arrives mid-copy both ways | `FileRulesTests.The_copy_line_counts_the_whole_batch`, `A_folder_copies_both_ways` |
| Terminal reads are 32 KiB, so each read's string stays under the large-object threshold; against 64 KiB with alternating runs, throughput and client CPU are the same within the runs' spread and gen 2 collections fall from 73 to 1 (WSL machine) and 117 to 4 (build VM), for 10 to 35 MB more peak memory | `Benchmarks.Terminal_this_app` (`SSH_BENCH=1` and `SSH_BENCH_READ_AB=1`; measured, not part of the suite) |
| SFTP on the tab's own connection: one `Connection from`, the borrowed client leaves it open, the server's folder lists with kinds and sizes, files outlive the terminal, a server without SFTP and a full connection are refused, a junction is a link, the top is the drives | `An_sftp_client_borrows_the_connection`, `The_server_side_lists_a_folder`, `Files_outlive_the_terminal`, `A_server_without_sftp_says_so`, `A_full_connection_refuses_files`, `LocalFilesTests` |
| The command line and the panes agree: `cd` moves the server's pane and prompt, the pane's folder moves the prompt, `lcd` moves this PC, a typed `put` copies and its row appears, Up+Enter copies again, `rm` removes the row, `exit` closes the tab | `The_command_line_and_the_panes_agree` |
| The command line's keys: Tab completes `cd sub/`, F5 opens the copy dialog from it and Enter confirms, Ctrl+Up goes to the pane last used and Ctrl+Down back, Ctrl+C drops the typed line | `The_file_tab_keys_arrows_and_sftp_refusal` |
| The command line's row: inside the window, at least 108 high, below the keys, above the status, 6 px wider than the panes on each side | `The_file_panes_line_up` |
| A pane is the one in use only after a key or click; Insert marks and moves down, also from a row the arrows selected; a re-read keeps the row and the arrows go on from it; Shift+Down/Up extend and shrink the selection, Down then leaves one row; the window's close question counts terminal tabs | `The_file_tab_keys_arrows_and_sftp_refusal`, `Closing_during_a_copy_asks` |
| Between two folders of this PC a copy or a move replaces nothing unasked and takes no original, one with the name of the copy's own part file neither | `Copying_skips_what_it_must` |
| The queue: Stop empties it, a later Add still runs, batches have their own reports, a typed copy overwrites (the server keeps its mode, a private file on this PC its access rules), CloseAsync cleans up and refuses what is added from then on, a folder name cannot leave its target, a refused write ends its copy, one failure does not end the folder, and Try Again asks about a file that came there meanwhile | `A_stopped_queue_is_empty`, `Two_batches_have_their_own_reports`, `A_typed_copy_replaces`, `Closing_a_queue_cleans_up`, `A_folder_cannot_leave_its_target`, `A_full_disk_ends_the_copy`, `One_failure_does_not_end_the_folder` |
| The commands: listings and moving, safe names, get/put both ways, `rm` never follows a link and refuses the folder you are in, names and rights, a new file never empties one that is there, Tab completion | `Commands_list_and_move`, `Names_cannot_move_the_cursor`, `Get_and_put`, `Rm_never_follows_a_link`, `Rm_refuses_the_folder_you_are_in`, `Changing_names_and_rights`, `Tab_completes` |
| The command line's words and wildcards, a folder's name that no shell can run, the editor's keys, history, paste and one-row drawing, and a refused upload write | `FileWordsTests`, `LineEditorTests`, `PacedStreamTests` |
| Every typed path keeps its root (`/shh-root-*` stays at the root, `C:\Win*` on C:); `rm` refuses the folder you are in through a link; `get *.log` copies every match; local names ignore case; a slash target must be a folder; the drives are refused | `A_path_keeps_its_root`, `Rm_refuses_the_folder_you_are_in`, `Get_and_put` |
| Options combine and an unknown one is refused; the listings are sorted with aligned details; a link to a folder lists the folder; `rm` goes on after a failure and says `stopped` once; completion keeps the typed folder | `Commands_list_and_move`, `Rm_goes_on_after_a_failure`, `A_stopped_rm_says_so_once`, `Tab_completes` |
| A copy added as the queue ends arrives; a locked file leaves no part; a `put` that may not write keeps its reason | `Copies_added_one_after_another_all_arrive`, `A_locked_file_leaves_no_part` |
| The keyboard is in the server's pane when Files opens and in the command line after Ctrl+Tab there and back; a new folder starts fresh; the arrows keep the marks | `The_file_tab_keys_arrows_and_sftp_refusal` |
| The editor keeps the command above its output, a print keeps the line, Ctrl+C while busy, two commands typed ahead, nothing printed is obeyed, unknown keys do nothing | `LineEditorTests` |
| A key's action on the command line (V, Tab, the arrows, Enter, F5, with modifiers), and a file command's changed key (copy on F9 leaves F5 to nothing) | `ConsoleKeysTests` |
| A lost connection is said once, not per file | `A_lost_connection_is_said_once` |
| A dropped RDP connection either comes back at `connected · rdp · …` or ends `failed` within the control's budget; it never stays on `reconnecting`, and the app stays up | `Rdp_a_dropped_connection_never_hangs_on_reconnecting` |
| Reconnect on a failed RDP tab makes one attempt: no timed retries and no `reconnecting` wording, and the ended card's cause check connects once and sends nothing | `Rdp_reconnect_tries_once` |
| A remote log-off ends the RDP tab `closed`, not `failed`, with Reconnect / Edit Session… | `Rdp_a_remote_log_off_closes_the_tab_quietly` |
| A dropped SSH tunnel ends its RDP tab `failed` within 20 s as `jump host modern: …` (the jump client's last error), at most one `disconnected reason=` in the trace after the kill, and closes the local port | `Rdp_a_dropped_tunnel_ends_the_tab_and_closes_its_port` |
| An ended RDP tab shows why in a card in the middle of its area, with Reconnect and Edit Session…; at the smallest window the card, reason and both buttons stay inside the tab area, buttons not overlapping; Escape leaves only the card (status-line buttons stay); reopening the session shows its own card; an SSH tab has none | `The_rdp_ended_card_fits`, `Rdp_a_dropped_tunnel_ends_the_tab_and_closes_its_port`, `A_refused_password_or_no_user_asks_in_the_terminal` |
| A `DOMAIN\user` RDP session finds its saved password (`ssh:rdp:DOMAIN\user@host:port`) and connects without asking | `An_rdp_domain_startup_session_connects_without_asking`, from the drawer `WindowsRdpTests.A_domain_user_finds_its_saved_password` |
| A `DOMAIN\user` RDP startup session connects without asking | `An_rdp_domain_startup_session_connects_without_asking` |
| Closing an RDP tab while its jump tunnel opens makes one connection to the jump host, leaves no tunnel or SSH connection, and the app stays up | `Closing_while_an_rdp_tunnel_opens_leaves_nothing_behind` |
| Closing the app while an RDP tunnel opens exits cleanly and leaves no connection | `Closing_while_an_rdp_tunnel_opens_leaves_nothing_behind` |
| A server that cannot resize in place reconnects at the new size or says ` · resize blocked by the server`; the status never shows a size the remote desktop does not have, and the tab is not ended | `Rdp_a_server_that_cannot_resize_in_place_reconnects_or_says_so` |
| A local forward through a jump host carries the target's banner and closes with the session; a normal close never raises `TunnelLost` | `LiveTests.A_tunnel_forwards_a_local_port_through_a_jump_host` |
| A tunnel's jump connection dropping raises `TunnelLost` exactly once with a non-empty one-line reason, and the tunnel's local port closes after disposal | `LiveTests.A_dropped_jump_connection_reports_the_tunnel_lost` |

## Saved sessions and the drawer

| Item | Test |
|---|---|
| Version 5 store: every field rule, the folders list (empty ones persist, unlisted/duplicate folders refused), v1–v4 migration with one backup each (a v4 file keeps its order), an RDP round trip, SSH-only fields refused on RDP, create/move/delete folder and rename in one write each, outside-change refusal, the 2,000 limit; an 8 MiB+ file and a `null` session are one-line errors; two stores saving at once leave one winner | `SavedSessionStoreTests`, `SessionValidationTests` |
| A failed write leaves the old file and no temporary; two parallel writers leave one complete file; a lock held by another window gives up after its timeout with `another window is saving …`; a lock whose owner ended is taken over | `SafeFileTests` |
| The drawer's rows and filter come from the model: sessions without a folder first, then the folders in the file's order with their counts; the filter (name, folder, host, user) opens collapsed folders that match; drop targets | `SessionTreeTests` |
| An RDP startup session connects in its own tab | `An_rdp_domain_startup_session_connects_without_asking` |
| Duplicating an RDP tab asks for the password in the dialog, which takes the keyboard; Escape ends its login like Cancel; Edit Session… shows the copied settings | `Duplicate_tab_of_an_rdp_tab` |
| The xrdp fixture listens on 3390 | `LiveTests.The_xrdp_fixture_listens` |
| Save a password and a key session, restart, edit one, delete the other (Cancel, then Delete) | `Saved_sessions_round_trip_edit_and_delete` |
| The drawer over a connected RDP tab opens and closes without the status size changing and never `resizing` | `Rdp_opens_a_saved_session_and_fits_the_tab` |
| A version 4 file lists in the drawer; one from before the first release is named as that and left as it is; an unreadable file shows its sentence, hides New Folder… but not New Connection…, and Import… and Export… open with their own sentence and action off; the empty state says what to do | `Drawer_lists_the_sessions_or_says_why_it_cannot` |
| Edit… fills the form and Save writes it (folder kept); a bad port is refused and nothing is written; New Connection… takes the picked row's folder; an empty host and a taken name say so | `Edit_from_the_drawer_saves_through_the_form` |
| Alt+Up/Alt+Down move a session within its group and keep it selected; the order is written to the file; at the edge it stays; a filter refuses with `clear the filter to move sessions`; on a folder the same keys move it among the folders, and the file keeps their order | `Alt_up_and_down_move_a_session_and_keep_it`, `A_folder_sorts_its_sessions_on_demand` |
| A folder's menu sorts its sessions A–Z and Z–A, ignoring case; other rows keep their places | `A_folder_sorts_its_sessions_on_demand` |
| A new session goes to the bottom of its folder | `A_new_session_goes_to_the_bottom` |
| The form's key field lists `default`, the `id_*` files (not `.pub`) and `New Key…` last; New Key… offers the first free name, refuses passphrases that differ and picks the made key; a picked key is saved; password auth forgets it | `Connect_form_key_field_lists_default_and_keys` |
| Settings closed with its × over the new key box: `New Key…` opens it again on the next open | `New_key_opens_again_after_settings_closed_over_it` |
| A new ed25519 key reads back, with and without a passphrase, in SSH.NET and in OpenSSH's `ssh-keygen` as the key its `.pub` names; nothing is written over; the key file is the Windows user's alone; a wrong passphrase on an AES-GCM key asks again, and a damaged key says so | `KeyMakerTests.A_new_key_reads_back_with_its_pub_and_is_kept_to_its_owner` |
| Install Public Key… over a live connection: the `.pub` line is cleaned and added once, a file without a final line break keeps its last line, a missing `~/.ssh` is made 700 with the file 600, and the key then logs in | `LiveTests.An_installed_public_key_logs_in` |
| From a password session's tab menu, a key made in the install box is installed, Use key switches the saved session to it and forgets its unused password, and the session then logs in with the key | `Install_public_key_switches_a_password_session_to_its_key` |
| Duplicate at 2,000 sessions says `2,000 saved sessions is the limit` in the drawer's message line | `Drawer_row_menu_keyboard_names_and_filter` |
| With 2,000 saved sessions in 40 folders the drawer opens within 5 s, keeps at most 300 rows on screen, filters to `s1999` as one session row, refuses a duplicate with `2,000 saved sessions is the limit` without writing, deletes one (1,999), then duplicates again (2,000) | `Two_thousand_saved_sessions_open_and_filter` |
| A click in the drawer's row menu or in the Settings drop-down keeps the drawer or dialog open (popup windows of their own) | `Clicks_in_the_drawers_menus_and_the_cards_drop_downs_keep_them_open` |
| The Forwards card stays open whether it is opened right after a terminal double-click or once its copy is done (the app's own pick is ignored by origin); a later press in the terminal closes it, and the last close reason is readable; a click in the main window outside the card closes it with `press in the window`, including a posted press WPF's input provider would ignore | `Connected_tab_colours_double_clicks_and_paste_size` |
| A drag let go anywhere but a row or the no-folder bar (empty space below the rows, the footer, the terminal) moves nothing; a session without a folder is a place in the order; the bar takes a session out of its folder | `SessionTreeTests.Letting_go_outside_the_tree_moves_nothing`, `SessionTreeTests.The_no_folder_bar_takes_a_session_out_of_its_folder`, `Drawer_drags_sessions_between_folders` |
| A session dragged between rows lands there; the line is 2 px `Acc` on the edge it means (10 px inside a top-level row, 8 at the right); onto a folder's header it lands at the folder's bottom | `Drawer_drags_land_where_they_are_dropped` |
| While the filter has text a session drag only changes the folder and shows no line | `Drawer_drags_follow_the_filter_and_outside_changes` |
| A held drag opens a closed folder after 0.7 s and goes on | `Drawer_drags_land_where_they_are_dropped` |
| A drag held near the list's edge scrolls it and lands where the list has scrolled to | `Drawer_drags_land_where_they_are_dropped` |
| A drop after another program changed sessions.json says why and writes nothing | `Drawer_drags_follow_the_filter_and_outside_changes` |
| A folder dragged by its header lands before or after another folder by the half of that folder's shown rows; a drag opens and closes nothing; a click still closes | `Drawer_drags_land_where_they_are_dropped` |
| While the filter has text a folder drag does not start and says `clear the filter to move folders` | `Drawer_drags_follow_the_filter_and_outside_changes` |
| Escape ends a drag and letting go clicks nothing | `Drawer_drags_land_where_they_are_dropped` |
| The drop line stays in the list when its edge is out of view: at the list's bottom, not below it | `Drawer_drags_land_where_they_are_dropped`, `SessionRowDragTests.The_drop_line_stays_in_the_list` |
| A press on a folder's arrow starts no drag | `Drawer_drags_land_where_they_are_dropped` |
| A drag held within 40 DIP of the list's top or bottom edge scrolls it a row at a time, faster deeper in (150 ms to 40 ms a row); not between the zones or off the list | `SessionRowDragTests` |
| A row dragged onto a header moves it; released where it started or below the rows, nothing moves; onto the no-folder bar (shown only during a drag) it leaves its folder. The posted drag captures the drawer's popup; one that never starts fails, but is skipped on a locked desktop | `Drawer_drags_sessions_between_folders` |
| Open uses the session's key, terminal and tab rules; it replaces an ended tab of another session in front (which closes with its scrollback) and adds a tab beside a connected one; Open in New Tab always adds; a password is still asked; reconnect keeps the terminal type | `Opening_a_session_connects_with_its_settings` |
| A saved session with `open in its own window` opens in its own window and connects; opening it again while connected brings its window forward without a new tab or connection; after `exit` it reconnects in the same tab and keeps its scrollback; after closing its window a start for it alone reopens at the remembered place without an empty window, and the app's own place is kept in `window.json` | `A_session_with_its_own_window_opens_there_and_comes_back_to_its_place` |
| The filter matches words over name, folder, host and user; a folder without matches hides, a collapsed one with a match opens, clearing restores the collapse state; `no session matches “zzz”` | `Drawer_row_menu_keyboard_names_and_filter` |
| `+` is a launcher: with saved sessions it opens the drawer with the filter focused (typed Enter opens the first match in a new tab; Enter on no match does nothing, unless the filter is a target that is not the address of just one saved session: then the empty line says `Enter connects to …` and Enter connects); New Connection… opens the dialog; with none, `+` opens the dialog and no drawer | `A_new_tab_opens_the_drawer_as_a_launcher` |
| Folders: an empty one is created and is in the file; an existing name selects that folder; a 41-character name is refused; Move To moves a session; rename (F2 and the menu, typed and Enter) and merge; Delete Folder ungroups without a question and loses no session or saved password; a collapsed folder stays collapsed when the drawer closes and opens | `Drawer_folders_create_move_rename_and_ungroup` |
| Every control in the drawer, the Settings dialog and both sheets has an accessible name; Down/Left/Right/Enter/F2/Delete work in the tree; the drawer fits at 900 × 520 | `Drawer_row_menu_keyboard_names_and_filter` |
| A focused checked checkbox shows an `Acc` ring outside its well; a checked one without focus has none | `ThemeTests.A_focused_checked_box_looks_different_from_a_checked_one`; the look by hand |
| The status line, the header question and every message line (connection, drawer, settings, import, export) and the forwards card's error are polite live regions, announced once per changed text; a clear or a routine message lets the same message be announced again; a form error reaches the connection message line | `AccessibilityTests.Message_lines_are_polite_live_regions`, `AccessibilityTests.A_routine_message_lets_the_same_message_be_announced_again`, `A_closed_port_asks_no_password`; manual NVDA item |
| Settings, import and export open on first use from a fresh start (lazy overlays) | `Settings_is_a_dialog_over_the_window`, `Import_from_ssh_config` and `Export_and_import_a_file_with_its_passwords` |
| The Settings dialog at 900 × 520 scrolls its fields and keeps Apply, Cancel and the message row on screen; the last row comes into view at the bottom | `Settings_keeps_its_actions_and_is_one_dialog` |
| Settings: `OK` saves and closes; `Apply` saves and stays; `Cancel` closes without saving; `Defaults` fills the built-in values without writing; a refused value keeps the card open with its message and the field; Escape closes | `Settings_ok_apply_cancel_and_defaults` |
| `~/.ssh/config` is parsed like OpenSSH (agrees with `ssh -G`); `Match exec` never runs | `SshConfigTests` |
| The import preview: notes, refusals, duplicates, one write, the config untouched | `Import_from_ssh_config` |
| An import clash: same connection is `already saved` (also as its `name (2)` copy), another is renamed `name (2)`, jump hosts follow; a jump host outside the import is noted, an RDP one refused | `SessionImportTests`, `SessionImportTests.A_jump_host_outside_the_import_is_noted`, `Import_from_ssh_config` |
| Import a profile: a sealed file asks for its passphrase first and a wrong one writes nothing; the parts are listed with ticks, a part the file lacks unticked and greyed; only ticked parts change (sessions, commands and layouts each left out once); this PC's programs stay; a saved password and a folder colour here win; the running app takes the settings; the result is a message, closed with OK | `Import_a_whole_profile` |
| Export a profile: everything starts ticked and greyed, sessions off takes the passwords and the table, everything ticks them again; every export needs the passphrase and nothing of it is in the clear; a subset holds only its parts; this PC's programs stay here; the result is a message with the file's name, its parts and OK | `Export_a_whole_profile` |
| The export file: sealed under a passphrase (version 4, Argon2id), nothing reads without it; a version 3 file (PBKDF2) still opens; every field and part round-trips; a subset holds only its parts; left-out settings never travel; version 2 files (plain or with passwords) still read; a wrong passphrase, tampering, a newer version, parts that do not match or over-size parts are refused | `SessionExchangeTests`, `AppSettingsTests`, `Export_and_import_a_file_with_its_passwords` |
| An encrypted key the agent holds signs through the agent, without its passphrase, as ssh(1); only that key, and no agent costs no wait | `AgentKeyMatchTests`, `An_encrypted_key_in_the_agent_connects_without_its_passphrase` |
| PuTTY sessions: every setting mapped, defaults, `user@host`, other protocols refused, notes, escaped names and lists, the registry read | `PuttyImportTests`, `Import_from_putty` |
| SecureCRT sessions: every setting, folders, the global key, `.pub` and `${…}` paths, a missing key's fallback, auth order, session firewall as jump host, RDP sessions with their settings/port/notes, refusals and notes | `SecureCrtImportTests`, `Import_from_securecrt` |
| Export and import through the dialogs: jump note, passphrase rules (always asked), a wrong passphrase writes nothing, passwords land in Credential Manager, a second import is all `already saved`; version 2 files, with passwords or plain, still import; the import passwords label sits in the label column; a Save As or Browse dialog opened from a sheet is above it | `Export_and_import_a_file_with_its_passwords` |
| The import's 2,000 limit (the method keeps its old name) | `Import_limit_refuses_over_100` |
| `settings.json` round-trips; a bad value is its default and the rest is kept, a file that is not JSON means the defaults, and either way `LoadNotice` names what was not read and the file is copied to `settings.json.bad`; font, size and keepalive limits; only monospace families; the tab title, tab font and width default, round-trip as words, and an unknown one means the defaults; `keys` round-trips and a default gives way to a changed key, and of two changed keys that clash one goes back to its default; `localProgram` defaults to empty, round-trips, and refuses control characters | `AppSettingsTests` |
| Every command's default key (74 commands, unique names; 13 have none, such as Settings, Full Screen and Select All); `keys` read with unknown names and unreadable keys dropped and a clash costing one key, never the rest; each rule's message (never, typing, a clash, another place's, a swap allowed, go to tab's modifiers, Backspace alone never); `Plus` and `Backspace` written and read; `none` read in any case and written, allowed for every command, clashing with nothing, never matching (a cleared Shift+Tab is not everywhere any more, a digit never goes to a tab) and shown as nothing | `KeyMapTests` |
| The settings message after Save is on its own row, above the action row, not over the form | `Settings_keeps_its_actions_and_is_one_dialog` |

## Terminal

| Item | Test |
|---|---|
| The 16 ANSI colours are exact; the 256 cube and grey ramp; a 24-bit gradient without banding | `Connected_tab_colours_double_clicks_and_paste_size` (every cell compared from a window capture) |
| vim gets `Esc`; less on 200 000 lines; htop and tmux; `Ctrl+C` interrupts; a multi-line paste (paste box) is bracketed; the server's OSC 52 sets the clipboard by default, and with `let the server set the clipboard` off it leaves the clipboard alone and nothing on the screen, and the status line says `clipboard write blocked`; emoji and CJK take two cells; resize reaches `stty size`; `exit` leaves the scrollback readable | `Connected_tab_programs_paste_and_close` |
| A key's echo is parsed within 10 ms (median of 30); 50 MB comes in 20 s and stays responsive; nothing is dropped; endless output grows memory by less than 30 MB in 4 s and `Ctrl+C` is through within 1 s | `A_flood_stays_bounded_and_ctrl_c_is_prompt` |
| A local program under the bundled ConPTY, with Windows' own as the fallback: the default is pwsh, then powershell, then cmd; the program's name and exit code (decimal, or `0x` and eight hex digits); the environment and start folder reach it; a resize reaches it; the last output arrives before the exit; nothing is written to an ended program; a missing program or start folder says why | `Names_the_program_and_its_exit_code`, `Runs_a_program_through_a_pseudo_console` |
| Input is bounded at 8 MiB: a server that stops reading returns promptly, refuses new writes, raises the full message once, and private bytes grow by under 32 MiB | `LiveTests.A_server_that_stops_reading_bounds_the_input`, `InputBacklogTests` |
| Five tabs with `top`; a hidden tab keeps receiving output; vim survives switching; the server going away closes every tab readably; closing the window asks once with the count | `Five_tabs_and_a_server_going_away` |
| Double-click copies the word; a program that takes the mouse gets SGR reports, a plain double-click included, while Shift+double-click selects `gamma` without a report and the held Shift is released | `Connected_tab_clicks_and_double_clicks` |
| Copy and paste as SecureCRT: `Shift`+click, `Shift`+double-click and `Shift`+drag copy at once, split at the default delimiters (a quick double-click, its release already queued, does not swallow the next drag's release); a right press on the marked text copies it and clears the marker without pasting, or pastes at once when something newer is on the clipboard; a plain right-click pastes by default and not with the setting off; `Shift`+right-click always pastes once nothing is selected; a multi-line paste opens the paste box, edited text is sent bracketed, Cancel sends nothing; the three settings are saved and apply at once (a space-only delimiter, plain right-click paste after the selection is cleared, multi-line sent straight) | `Connected_tab_programs_paste_and_close` |
| `Ctrl+Shift+V` with two lines opens the paste box with the keyboard: its window has the focus, `Paste` is pre-selected, Enter pastes once, and in the text Enter adds a line while `Ctrl+Enter` pastes the edited text | `Connected_tab_paste_box_scrolling_and_cursor` |
| Escape closes the paste box, sends nothing, and the terminal has the keyboard again | `Connected_tab_paste_box_scrolling_and_cursor` |
| The link under the pointer is underlined across the whole link and the pointer becomes a hand; moving off restores every cell; an OSC 8 link behaves the same | `Hovering_a_link_underlines_it_and_shows_the_hand` |
| The underline survives Ctrl but goes on `WM_MOUSELEAVE`, on a key, and when the view scrolls | `Hovering_a_link_underlines_it_and_shows_the_hand` |
| An OSC 8 link shows its address after half a second, inside the terminal and not over the link; a detected URL shows no tip, nor a link that cannot open (`file:`), which gets no hand either; moving off, leaving or a tab change hides it | `An_osc8_link_says_where_it_goes` |
| The server's OSC 52 gets CAN in place of its `;` and the rest is dropped (BEL, ST, CAN or another escape ends it; a leading zero or stray character in the number is still 52); other text and sequences pass unchanged; a sequence split anywhere is cut the same; `Reset` goes back to ground; the bridge lets the sequence through by default (the setting's default), cancels it with the setting off and says so, and a new connection starts the guard over | `ClipboardGuardTests.An_osc_52_is_cancelled_and_the_rest_passes` |
| With `let the server set the clipboard` off, a macro's definition and call are cancelled and a C1 control never hides an OSC 52; sequences that look alike pass | `ClipboardGuardTests.A_macro_cannot_hide_an_osc_52` |
| One read of output prints at most 262,144 characters of macro text | `TerminalNativeTests.Select_all_selects_the_history_too` |
| A full history survives a narrower window, and the cursor keeps its row in a lower one that gets higher again | the same test |
| `Ctrl`+wheel zooms the font (a plain wheel does not) and the server gets the new grid | `Fonts_follow_the_settings_the_session_and_ctrl_wheel` |
| The cursor blinks only when Windows animation effects are on (read, never changed) | `Connected_tab_colours_double_clicks_and_paste_size` |
| The window's minimum is 900 × 520 and the form and status line fit; warnings come first, the visible line carries no fingerprint, and the full line with the full fingerprint is in `HelpText` | `Minimum_window_fits_the_connect_row_and_status_line` |
| The window opens at its saved `window.json` bounds, writes a resize on close, and the second start uses it; an off-screen or tiny rectangle falls back/clamps; a rectangle bigger than its monitor's work area, and the default on a small one, are fitted into it | `The_window_comes_back_where_it_was`, `WindowPlacementTests` |
| A window that starts maximized keeps its edges on screen (Close button and left edge inside the monitor's work area) and offers Restore | `A_window_that_starts_maximized_keeps_its_edges_on_screen` |
| Closing the window with a connected RDP tab exits within 3 s | `Closing_the_window_with_an_rdp_tab_exits_promptly` |
| The RDP control is only the system `%SystemRoot%\System32\mstscax.dll`; a foreign, network or normalised-away path is refused | `RdpControlTests` |
| An RDP session names `clipboard shared`, warns once in the header, and neither a direct one nor a tunneled one with a pinned certificate says `certificate not verified`; the notice has one action and Escape dismisses it | `An_rdp_session_says_the_clipboard_is_shared_and_warns_once`, `An_rdp_domain_startup_session_connects_without_asking`, `Closing_the_only_window_saves_its_place_and_tabs` (it stays answered after a run without rdp), `Rdp_through_an_ssh_session` |
| A question asked while another app is in front stays behind that app | `A_question_stays_behind_another_app_in_front` |
| The crash notice and the settings notice have no Cancel and Escape dismisses them | `A_crash_writes_a_report_and_the_next_start_says_so` |
| A forwarded channel above the limit (16 for X11) ends at once, and a freed slot is reused | `ForwardedChannelBudgetTests` |
| A full 9,001- and 32,000-line history scrolls to its exact oldest line (`w{L+2-(H+R)}` ± 2) and back to its exact newest row; a 40,000-line request keeps 32,767 rows (± 2) | `The_top_of_a_full_history_scrolls_and_selects`, `The_controls_buffer_stops_at_32767_rows` |
| Clicking a tab shows that tab's terminal and hides the other's | `Connected_tab_clicks_and_double_clicks`, `Connected_tab_paste_box_scrolling_and_cursor` |
| A terminal `ESC[6n` report leaves a scrolled-back view where it was, while a posted typed key snaps | `Connected_tab_paste_box_scrolling_and_cursor` |
| A paste over 1 MiB or of 10,000 lines or more needs confirmation; the size and lines are reported, Cancel sends nothing, and Paste delivers all 2 MiB to the shell's `wc -c` | `Connected_tab_colours_double_clicks_and_paste_size`, `PasteFilterTests` |
| The driver presses modifier chords without OS input, targeting the focused terminal; `Ctrl+Shift+PageDown/PageUp` moves the active tab from the terminal; a chord that does nothing names its attach/state/focus/key evidence; `Shift+Tab` opens and closes the drawer from the window and from a connected terminal. On Settings → Keyboard: a field takes `Ctrl+Shift+Q` for close tab and marks the row with its `↺`; a clash is named at once and OK refuses it, showing the Keyboard page; `↺` puts a key back; OK saves only the changed key in `keys`, and from the terminal Ctrl+Shift+W no longer asks while Ctrl+Shift+Q does; Cancel saves nothing and the next open shows the saved keys; `Put Back Every Key` and OK save no key and Ctrl+Shift+W asks again; Backspace in the sessions box sets `none` (marked), settings takes Ctrl+Shift+S, OK saves exactly those two in `keys`; from the terminal Shift+Tab no longer opens the drawer, Ctrl+Shift+S opens Settings, and the tab menu's Settings… names Ctrl+Shift+S | `A_chord_reaches_the_app_without_os_input`, `Tabs_move_with_ctrl_shift_page_keys` |
| Agent forwarding is scoped to the session key by default; `every key in the agent` needs forwarding and is saved; the server sees one key or none; a slow agent never holds up the connection (the proxy answers off SSH.NET's receive thread) | `The_form_and_its_forwards_fit_and_edit`, `LiveTests.A_scoped_agent_offers_only_the_sessions_key`, `A_key_file_login_scoped_offers_nothing_the_agent_lacks`, `ScopedAgentTests` |
| Mode tracking (mouse, SGR, bracketed paste, alternate screen), mouse encodings, UTF-8 split across reads, the paste filter; a bounded parameter buffer and a colour fast path | `TerminalBridgeTests` (`A_long_parameter_run_is_bounded`, `A_colour_sequence_is_not_buffered`, `A_long_DECSET_is_dropped_whole`) |
| Activity is signalled once per transition, for text printed on the normal screen only: a flood raises one event; alternate-screen redraws and the app's own text raise none; a chunk that switches screens counts only its normal-screen text; a tab being watched raises nothing until it is left | `TerminalBridgeTests` (`Normal_screen_output_signals_activity_once`, `A_tab_being_watched_raises_nothing_until_it_is_left`, `Alternate_screen_output_is_not_activity`, `A_chunk_that_switches_screens_counts_only_text_on_the_normal_one`, `The_apps_own_text_is_not_activity`) |
| A truncated title's scroll (Windows' animation effects on or off), in a real window laid out like the pill: it survives its own layout change, lays the title out at its full drawn width, travels exactly the hidden part (Display text), and stops when the slot width changes | `TitleScrollerTests` |
| Delivered output is not retained | `LiveTests.Delivered_output_is_not_retained_by_the_session` |

### Tab groups (PLAN.md 7)

| Item | Test |
|---|---|
| The layout's rules: splits and groups, reading order, a split left with one child, `Remove` of a last tab, the ready-made shapes, the rectangles and the 6 px gap, dividers stopping at the minimum, neighbours, drop zones, and the record's round trip (JSON, camelCase) with a missing index falling back to one strip, and a `null` child skipped | `TabLayoutTests.Groups_split_join_and_take_presets`, `Rectangles_neighbours_and_drop_zones`, `The_layout_round_trips_through_its_record`, `A_null_child_in_a_recorded_layout_is_skipped` |
| `tabs.json`/`layouts.json` with `null` entries: a null layout is skipped, a null tab keeps its place as an entry that names nothing, nothing crashes | `SavedLayoutsTests.Null_layouts_and_null_tabs_are_skipped_or_kept_in_place`, `TabLayoutTests.A_null_child_in_a_recorded_layout_is_skipped` |
| Keys make a group: the keyboard tab moves to a group of its own, both groups' front terminals are on screen and do not overlap, `Ctrl+Alt` with an arrow gives the other group the keyboard, the shown tab takes no new-output mark, sending to all tabs reaches every group, closing a group's last tab leaves no empty group and gives the keyboard to the next, `Join All Tabs` puts them back in reading order, and a split on group 1's left keeps each strip's own tabs; each group's `+` follows its last pill and opens the new tab in that group, and the empty title bar beyond it drags the window (HTCAPTION); the drawer opens inside the keyboard group's content rectangle by default, under that group's `+`, or full height with the group marked | `Tabs_split_into_groups_and_join_again`, `DrawerPlacingTests.The_drawer_goes_where_its_setting_says` |
| A shown tab is watched: output that lands while it is the group's front, without the keyboard, raises no mark, and the output is there when it takes the keyboard | `A_background_tab_shows_new_output` |
| A shown RDP tab keeps its login question waiting (`shown · asks`) and opens nothing; the question opens when it has the keyboard | `A_background_rdp_tab_waits_until_shown` |
| An RDP tab that ends in a group without the keyboard leaves the keyboard in the other group; its Reconnect gets it when its group does | `A_background_rdp_tab_waits_until_shown` |
| At 900 × 520 with three groups, the top row's strips are title-bar segments and each strip brings its last pill into view with its own `‹ ›`; `+` and `≡` stay inside the window, left of the caption buttons | `Many_tabs_scroll_with_fixed_arrows` |
| **Arrange Tabs…** arranges four open tabs into a 2 × 2 (four strips, the keyboard tab alone in the top-left) and back into one strip with the keyboard tab on | `Tabs_split_into_groups_and_join_again` |
| RDP full screen from a split window still covers the monitor, and the other group's terminal is hidden | `Rdp_full_screen_covers_the_monitor_and_the_strip_leaves_it` |
| The restart brings every terminal tab back: a Duplicate where it sat (`b\|a\|a\|c`, the second marked), `c` in its own group, the recorded keyboard tab, and the duplicate sharing `a`'s connection | `The_last_tabs_reopen_when_asked` |

### Windows (PLAN.md 7.2)

| Item | Test |
|---|---|
| `New Window` (≡, Ctrl+Shift+N) opens an empty window on its launcher; a pill dragged onto another window lands there live: same terminal window, scrollback, connection, forward, the keyboard and the window in front; its Duplicate left behind still works | `A_live_terminal_tab_moves_to_a_second_window` |
| An RDP tab dragged onto another window moves live: the server's display follows it, a posted move reaches the remote pointer, the remote screen repaints, it has the keyboard, and closing it does not freeze | `A_live_rdp_tab_moves_to_a_second_window` |
| Settings is one dialog for every window: opening it in a second window brings the one dialog there (the first window takes input again, the second is under it), Apply saves, Escape closes, and the Save reaches both windows' tab titles; shown in one window, `Edit Commands…` from the other brings it there on the Commands page | `Settings_keeps_its_actions_and_is_one_dialog` |
| A second start (a saved name, and `--new`) goes to the window activated last, opens no new window, and the dialog is owned by that window; a tab connecting in the window behind does not take the front | `A_second_start_goes_to_the_last_window_or_the_form` |
| The update pill shows in every window, including one opened after the update was found | `A_signed_update_is_offered_and_restarts_into_it` |
| Closing a window that still has tabs asks about that window's own tabs, says `in this window` and offers `Close All 2 Windows`, closes them with it and leaves the other window open; a window whose last tab closes or moves away closes while another is open; `Exit` is the tab menu's last item, asks once counting every window's tabs, and closes every window and the app | `Closing_a_window_closes_its_tabs_and_exit_asks_once`, `A_live_terminal_tab_moves_to_a_second_window`, `A_live_rdp_tab_moves_to_a_second_window` |
| Closing the only window saves its place in `window.json` and its tabs in `tabs.json`, leaves no crash report and exits | `Closing_the_only_window_saves_its_place_and_tabs` |
| A moved tab's Edit Session form is owned by its new window | `A_live_terminal_tab_moves_to_a_second_window` |
| A question card moves with its tab: after the move the new window asks `close a?` and the old window no longer asks it; Cancel there leaves that window in front with the keyboard on the moved tab; Yes in the new window closes the tab and its emptied window | `A_question_moves_with_its_tab` |
| A window under a modal dialog takes no tab: the drag over it drops with the trace `tab drop window=2 target=modal` and the tab returns to its place | `A_window_under_a_dialog_takes_no_tab` |
| A file tab dragged to another window keeps its folder, loads in its new window (its `files loaded` trace twice), `Files (SFTP)` again brings the file tab's window forward without a second tab, and closing its terminal, by its × or by its window's ×, tells the file tab across windows (its `files terminal closed` trace) while the file tab keeps working | `A_file_tab_in_another_window_follows_its_terminal` |
| A pill dropped on another program's window in front of an app window opens a new window holding the tab; the window behind takes nothing | `A_pill_dropped_on_another_program_over_a_window_opens_a_window` |
| A window still showing a start notice stays, empty, when its last tab closes while another window is open, and the notice is still there to answer | `A_window_with_a_notice_stays_when_its_last_tab_closes` |
| A pill dropped outside every app window shows the tear-off outline while held, opens a window there holding the live tab with the keyboard, inside the drop point's work area with its left/top at the pointer shifted only as far as needed; the outline goes with the drop; dragging the tab back closes the torn-off window and lands it where dropped | `A_pill_dropped_outside_every_window_opens_a_window_there` |
| `tabs.json` version 3 keeps every window (tabs, layout, keyboard, placement) and the last-active index, with the first window copied into the version 2 fields; version 2 reads as one window with no placement; an active index past the windows is the first; a tab with no saved session comes back through its jump host and with its clipboard switch, and a password typed with the user or a proxy is not written | `LastTabsTests.Version_3_keeps_every_window_and_the_version_2_fields` |
| Every recorded window comes back at the next start at its recorded placement with its tabs; a cross-window Duplicate after its original shares that original's connection across windows (two connections for three tabs); Exit records every window once; the crash notice counts every window's tabs and Reopen brings every window back as one strip without its own notice; closing a non-last window records only the other and leaves `window.json` and its flags alone; logoff with two windows records both; every window is built before the first connect starts (`restore-built` before `restore-connects`) | `Every_window_comes_back_at_the_next_start` |
| A record whose first window has no tab that can open restores its next window into the first window at that record's place, normal over a stale maximised `window.json`, and opens no other window | `An_unused_first_window_in_the_record_is_not_restored` |

### Saved layouts (PLAN.md 4.5)

| Item | Test |
|---|---|
| A layout saved from the tab menu (its row, tab count and tooltip) opens into an empty window in its places; opened with tabs open it asks once (`2 sessions open · close them and open pair?`) and replaces them; a lower group's close question hangs under its pill; saving over it, renaming it and deleting it show their questions, and deleting the last one hides the drawer's `layouts` section | `A_saved_layout_opens_its_sessions_in_their_places` |
| A layout saved with a session in its own window has both windows (`2 in 2 windows`); after `Close All 2 Windows` and a new start it brings both back, the own window at its place, the window it was saved from in front; opened again it asks once for both windows and replaces both | `A_layout_brings_every_window_back` |

### Updates (PLAN.md Updates)

| Item | Test |
|---|---|
| `new-update-key.ps1` makes an encrypted key pair and refuses an existing key; `sign-release.ps1 -NoUpload` signs a file and the signature verifies with the public key; a changed byte and an empty key do not verify | `UpdateTests.A_release_signed_by_the_scripts_verifies_and_a_changed_byte_does_not` |
| Only a newer `YYMMDD.N` release with both the exe (here under the old name, `Ssh.App-<tag>.exe`) and its `.sig` is offered, compared date then number (10 newer than 9); the same or an older tag is `up to date`; an unsigned release says `<tag> is not signed` and keeps its tag; an exe whose own version is not the tag is refused; a non-tag name and `{}` are `no release` with no release kind; the version note says `(checking…)`, `click to update` (a link), `(up to date)`, `(update 261299.1 not signed yet)`, `(update 261299.1 refused: bad signature)` with `261299.1 not offered: its signature does not verify` as its tooltip, `(couldn't check for updates)` with the failure as its tooltip, and nothing for a dev build | `UpdateTests.Only_a_newer_signed_release_is_offered` |
| A signed newer release shows the title-bar pill `update 261299.1`; About's `click to update` link closes About and opens the update card titled `GlitchPipe 261299.1 is ready`, and Escape closes it; Restart Now exits the old process, leaves then loses `<exe>.old`, and a process runs from the copy's path; a bad signature shows no pill, About's version row reads `(update 261299.1 refused: bad signature)`, without the `click to update` link | `A_signed_update_is_offered_and_restarts_into_it` |

## Against a real Windows host

`WindowsRdpTests` (`TestCategory=WindowsRdp`) check what only a real Windows
RDP host shows. Nightly only (slow; the fixture's xrdp tests cover RDP): the
nightly gate runs them with `build.ps1 -WindowsRdp`, and the build on GitHub
against its own machine; they are skipped unless a host is named. How to run
them: [TOOLING.md](TOOLING.md#windows-host-tests).
Last run: 2026-12-01, Windows 11 Enterprise (`wintest`), through a Raspberry Pi
as the jump host.

| Behaviour | Test |
|---|---|
| Connects, Windows reports the logon (`login-complete`), resizes in place | `Connects_logs_on_and_resizes_in_place` |
| A window resized under the certificate question is fitted after the logon, never reported blocked | `A_resize_while_connecting_waits_for_the_logon` |
| A short drop shows the tab's own `reconnecting · attempt N of 3` line with a cancel (not Windows' box), the control reconnects (`auto-reconnected`), and resizing works again | `A_short_drop_reconnects_and_resizes_again` |
| A long drop: the control retries at most 3 times (the test lets it try once), never disconnects between attempts, and the tab ends `failed` with its message on the status line and `Reconnect` | `A_long_drop_ends_the_tab_failed` |
| Cancel on the reconnecting line ends the tab `closed` with `you stopped reconnecting` on the status line and `Reconnect` | `Cancelling_a_reconnect_closes_the_tab` |
| A wrong password or an unknown user, saved or typed, puts `login failed` on the status line and asks again in the app's dialog; Windows' credential prompt stays closed | `Wrong_credentials_say_login_failed_with_no_prompt` |
| A refused target password asks for that password again in the dialog, never for the jump host's, and the confirmed logon completes through the kept tunnel | `A_refused_password_does_not_ask_the_jump_host_again` |
| Switching to a connected RDP tab gives the remote desktop the keyboard (its input window has the focus), twice in a row, the second tab being a saved session's | `Switching_to_an_rdp_tab_gives_the_remote_desktop_the_keyboard` |
| A `DOMAIN\user` session finds its saved password | `A_domain_user_finds_its_saved_password` |
| `logoff` and `tsdiscon` inside the session end the tab `closed`, worded by the app on the status line, with `Reconnect` | `Ending_the_session_from_inside_closes_the_tab` |
| Resizing by reconnecting (forced with `SSH_RDP_RESIZE=reconnect`) shows `resizing to {W}×{H} by reconnecting`, never starts with `reconnecting`, and lands at the new size | `A_resize_by_reconnecting_lands_at_the_new_size` |
| Through a jump host, cutting the SSH connection ends the tab `failed` within 15 s as `jump host jump: …` on the status line, with `Reconnect`, even after the control started reconnecting, and closes the tunnel port within 10 s | `Through_a_jump_host_a_dropped_tunnel_ends_the_tab_and_closes_its_port` |

## By hand

What a test proves in full is not here. Go through the first list before every
release and through the parts of the second that the release changed.

These need real OS input (modifier keys, a physical Shift, the file dialog), a
different display or network setup, or your own servers. With the fixture up,
its password is in `tests/sshd/out/password` and its keys are absolute paths
under `tests\sshd\out\` (not in the `~/.ssh/id_*` list). To keep your own
`known_hosts` untouched, start the exe with
`$env:SSH_KNOWN_HOSTS = "$env:TEMP\ssh-manual-known_hosts"`.

### At every release

What can lose work, keys or access where no test covers it in full. The last
one waits until the release is signed.

- [ ] **A real host of yours,** not the tests' server, with a key and with a
      password: the first connection asks with its fingerprint and appends one
      line; a host known under another key type gets the card of a changed key, with Add.
- [ ] **Kerberos through Windows** (left out where there is no domain; the tests'
      tickets are not Windows') on a domain-joined logon against a domain
      host: `kerberos` connects without typing; a short name the domain does
      not know says to use the full name; `klist` on Windows shows a
      `host/<host>` ticket afterwards, and none was forwarded (`klist` on the
      server is empty). With `delegate kerberos ticket`, `klist` on the
      server shows your `krbtgt`.
- [ ] **A reopened typed tab** (`reopenTabs` on, a typed user@host tab open at close): it connects again the way it was connected (login method, key file, jump host, proxy) and asks in its tab for what it needs, a password for one; the other tabs keep the keyboard.
- [ ] **Reconnect for real:** pull the network (or sleep the laptop) on a
      connected key session; the tab says `connection lost`, retries
      after 5, 15 and 30 s and then every 60 s, and reconnects a few seconds after the network
      is back or the PC has woken, also when it had given up (`[the network is back · reconnecting]`).
- [ ] **An end without a report:** end the app in Task Manager with two tabs open;
      the next start says `the last session ended without closing · 2 tabs were open`
      with `Reopen 2 Tabs`, which brings them back. With `reopenTabs` on they come back
      by themselves and nothing is said.
- [ ] **A save that fails:** F4 on a server file, then take its write right and its folder's away (`chmod a-w` on both; with only the folder's gone the file is written where it is), save in the editor: the file tab gets the red `not saved` row, its pill a red `!`, the taskbar button flashes while the editor is in front; `Try Again` after `chmod u+w` on both saves it and both go.
- [ ] **F4 with a real editor:** with `editor` empty a server `.txt` opens in Windows' app for the type, a type with no app, a `.bat` and an `.exe` in Notepad, and nothing runs; with `editor` set (Notepad, or vim) it opens there. Each time the save goes back to the server, `saved to <host>` appears, and a file changed on the server meanwhile asks before the copy replaces it.
- [ ] **Deleting on a USB stick:** F8 says `move <name> to the Recycle Bin?`; Windows warns that the item will be deleted for good, and Cancel leaves it.
- [ ] **Dragging a folder out to the desktop:** it arrives whole; Cancel in Explorer's progress window stops it and leaves no half file.
- [ ] **The update reaches an installed copy** (after the release is signed): a copy of the release before offers the new one (opening About checks at once), `Restart Now` starts into it and the tabs come back. (`A_signed_update_is_offered_and_restarts_into_it` does it with a key and a server of its own, not with the release's.)

### When that part changes

#### Connecting, forwards and import

- [ ] **Wake MAC Look Up on the same LAN:** an awake host on this LAN: `Look Up` fills the wake MAC from Windows' ARP table; another subnet or asleep leaves the field and says `not in the ARP table; connect once while it is awake`.
- [ ] **A PC with a VPN or Hyper-V adapter wakes a host on the LAN:** the magic packet leaves on every connected IPv4 network, whichever adapter Windows would have picked.
- [ ] **A forward to the outside:** `L 0.0.0.0:8080:…` listens on the LAN
      (Windows Firewall asks), `L 8080:…` does not.
- [ ] **X11 for real:** with VcXsrv (access control off) or X410 running,
      `X11 display` `localhost:0` and `xeyes` on the server opens a window here.
- [ ] **`ssh://` links with Windows itself** (PLAN.md 3.17; the tests do not touch the registry): tick `open ssh:// links with GlitchPipe`, Apply, `Choose in Windows…` opens Windows' page at GlitchPipe; choose it there, and back in Settings the line says `Windows opens them here`. A click on an `ssh://` link in a browser asks in the card, with the app running and with it closed; a link with a password is refused. Unticked and OK, a click no longer opens the app.
- [ ] **Browse…** for a key opens Windows' file dialog in the key folder (that the chosen file lands in the key list is tested).
- [ ] **An `R` forward after a broken connection:** with the network cut for a minute, the reconnected tab's `R` row says `trying again` while the server still holds the port, and listens again within five minutes by itself.
- [ ] **Many tabs at one server:** twelve saved sessions of one server opened together all connect, eight at a time, none with `connection closed`.
- [ ] **A real `.rdp` file** that an administrator handed out: `Browse…` in the import shows its host, user and gateway as `mstsc` does, and what is not taken over is named.
- [ ] **A real `~/.ssh/config`:** copy yours, point `SSH_CONFIG` at the copy
      and import; the preview matches `ssh -G`.

#### Tabs, groups and windows

- [ ] **Drag a tab to another group (PLAN.md 7):** onto the other group's strip (a title-bar segment too): a 2 px `Acc` bar marks the slot (between pills or after the last), no group box shows, the tab lands there; onto a group's middle it lands at the strip's end; onto a side that half is highlighted and the group splits; onto a side too small for the minimum nothing shows and the tab goes back. Escape during the drag puts the tab back where it was, and no group changes.
- [ ] **Drag a tab to another window (PLAN.md 7.2):** onto the other window's strip (a 2 px `Acc` bar at the slot), its group box (lands at the end) or a side (half highlighted, group splits); an empty window takes it anywhere; Escape or a lost capture puts it back.
- [ ] **A pill under a dialog does not drag:** with a modal dialog open over a window, its pills start no drag.
- [ ] **A session's colour changed in one window's drawer recolours its tab in the other window.**
- [ ] **What goes along with a moved tab:** a file tab's open viewer follows to the new window and hides with it; an open find bar stays open with its text; the tab's colour mark and badges move with its pill.
- [ ] **Reopen Closed (PLAN.md 7):** a closed tab, a closed window and `Ctrl+Shift+Z` twice; with `reopen the tabs from last time` off, exit with tabs open and start again: `Reopen N Tabs` in the empty window brings them back, and a start closed unused leaves them for the next.
- [ ] **Go to Tab… and the arrows (PLAN.md 7):** with two windows, `Ctrl+Shift+A` and Enter go back and forth between two tabs, also across the windows; with more tabs than fit, a bell in one out of sight turns the arrow on its side blue, a password question yellow.
- [ ] **New Window's cascade:** `New Window` opens 32 DIP right and down from the opening window's normal bounds, inside that monitor's work area (also near the bottom-right corner), never maximised.
- [ ] **Dividers:** dragged with an RDP tab beside it, the surfaces re-fit live and the remote screen resizes once, on release; a double-click makes both sides equal, and the tab in each keeps its own size.
- [ ] **A double-click on `‹` or `›` at its end** (a small window, many tabs): the window does not maximize. Posted clicks do not reach WPF's buttons; the test checks the arrow stays enabled.
- [ ] **A layout opened while full screen** (PLAN.md 4.5): full screen ends first and the layout opens in the window, never a blank surface; with tabs open it asks once and replaces them.
- [ ] **A bell, or a copy's question, while the app is behind another window:** its taskbar button flashes until the window comes forward, and not while the window is in front.
- [ ] **A wheel over the tab strip:** with more tabs than fit (titles at 40 DIP), the wheel scrolls the strip sideways, no scroll bar drawn; selecting a tab (click, `Ctrl+Tab`, `Alt+1`) scrolls its pill into view; a drag still reorders while scrolled and does not scroll by itself.
- [ ] **The mouse on tabs:** middle-click a pill closes it (a connected tab asks first), and its
      right-click opens the tab menu. A drag reorders the tabs:
      the pill follows the pointer and the others slide aside; with Windows'
      animation effects off they jump instead; `Alt+Tab` mid-drag puts every
      pill back; after a drop `Alt+1` picks the new first tab. A 3 px move is
      a click (the tab is selected and the order unchanged), and a press on
      the pill's × that moves closes nothing.
- [ ] **A truncated tab title's hover scroll:** after 0.7 s it runs left at 60 px/s to the end, pauses 1 s, runs back, pauses, repeats while the pointer stays; leaving, pressing or dragging the pill stops it at once and restores the `…`; a title that fits never moves; it still scrolls after the tab is dragged to a new place and with animation effects off (as in a Remote Desktop session); the pill has no tooltip, except with `name, shell title` while it shows a shell's title.
- [ ] **Window chrome:** snap (`Win+Left/Right`), the system menu
      (`Alt+Space`), `Alt+F4` with connected tabs asks.

#### Monitors and scaling

- [ ] **A tear-off on a second monitor with another scaling:** the 1 px `Acc` outline at the pointer is as large as the window that then opens, and that window has the right size and place.
- [ ] **150 % DPI** and moving between monitors with different scaling: text
      and 1 px borders stay crisp, fonts from the Settings dialog included.
- [ ] **Window placement:** at 150 % DPI and on a second monitor, move and
      maximize the window, close and restart; it comes back there. Unplug the
      monitor while it is away and restart: the window is visible on the
      remaining screen. With two monitors of different scaling: also New Window, a tab
      dragged out, and Exit with both windows open.
- [ ] **Maximizing on a second monitor:** the window stops at that monitor's taskbar, the close button keeps its place, and restoring then shrinking stops at 900 × 520.
- [ ] **Full screen on a second monitor with another scale:** the remote desktop covers that monitor, taskbar included, and the strip is centred at its top edge.
- [ ] **RDP 125 % and 150 % monitors,** including moving the window between
      them: the size and scale in the status line follow.

#### The drawer and the taskbar menu

- [ ] **+ twice fast** (about 0.2 s apart) with saved sessions: the drawer stays open against the window's left edge, never halfway across. A posted press does not reproduce the fault (a reopen during the slide-out).
- [ ] **The drawer's placement** (PLAN.md 7, `drawerPlacement`): two groups stacked: the lower `+` opens it inside the lower group; also under the `+` and full height with the mark (Appearance's `sessions drawer` row); the look of all three.
- [ ] **The drawer's `layouts` section** (SCREENS.md 7.6): the heading, the dimmed tab count (`7 in 2 windows` with a long name beside it: the name is cut, the count is not) and the tooltip read right, five rows fit and the sixth scrolls, and the separator sits between the list and the sessions tree.
- [ ] **The drawer's drag by hand:** exactly one target lights up (the 2 px line between rows, a folder's header or the no-folder bar), and no row shows a hover colour; a real drag is smooth, and Escape or losing the mouse mid-drag puts everything back.
- [ ] **The drawer's motion and light dismiss:** a click outside it (terminal, form, tab pill) closes it and the click still acts; moving, resizing, minimizing or Alt+Tab away closes it at once; the slide is smooth, instant with animation effects off; renaming a folder from its menu is one slim field where the name was, Enter saves; `Shift+Tab` from a connected terminal opens and closes it; a click on it while it slides out does nothing; a double-click on the app's icon does not maximize the window.
- [ ] **The taskbar jump list:** right-click the taskbar icon: the two tasks and the recent saved sessions; each opens in the running window; with the app closed, it starts and opens it. Favourites is above Recent; mark an SSH and an RDP session as `Favourite`: both are above `Recent` and open; `Remove from this list` on a favourite, then, with the drawer closed, connect another saved session: the removed one's `★` is gone and it is in neither list; the same on a `Recent` entry: it stays out until connected again.

#### Remote desktop

- [ ] **RDP keyboard focus:** click into the remote desktop, then click another
      tab pill → the app switches and the keyboard is the app's. Switch back to
      the RDP tab with its pill or `Ctrl+Tab` from another tab and type at once:
      the keys reach the remote desktop without a click. With `leave with
      Ctrl+Alt+arrows` ticked, `Ctrl+Alt` and each arrow on a real keyboard leave it
      (PLAN.md 3.13), `AltGr` and an arrow too; unticked, they reach the remote desktop.
      In a tab moved to another window too: typing and clicking reach the remote
      desktop, the window keeps the keyboard, and closing the tab does not freeze the app.
      *The switch giving the remote desktop the keyboard is also tested
      (`Switching_to_an_rdp_tab_gives_the_remote_desktop_the_keyboard`).*
- [ ] **An RDP session's `keys`:** Alt+Tab and the Windows key act on this PC with `here` and on the remote with `on the remote` (both seen on Windows 11 on 2026-11-26). With `full screen only`, in full screen they act on the remote, out of it on this PC; the full-screen key still leaves full screen; Win+L locks this PC once, the remote shows no Start menu and no typed `l` after unlocking, and the first Windows key and first `l` after unlocking reach the remote.
- [ ] **RDP through SSH against a real host:** the first connection asks in
      the tab's card to trust the certificate the app read through the tunnel,
      and Windows shows no warning after `Trust`; a certificate with another
      key asks to replace it, a renewed one with the same key does not; the tunnel closes with the tab (`netstat -ano | findstr`).
- [ ] **An RDP jump host's unknown key up while another tab asks:** the question opens after the dialog is answered.
- [ ] **A session's own window:** an RDP session with `open in its own window` from the taskbar menu: its window alone comes up; close it on another monitor and open it again: it is back there; with that monitor off it opens centred on the main screen; minimised and closed from the taskbar, it comes back at its old place; in full screen, its taskbar entry brings it forward still full screen; `Reconnect` in its tab's menu while connected logs in again in the same tab

#### The terminal

- [ ] **Shift inside a program that takes the mouse:** in
      `tmux -f /dev/null new \; set -g mouse on`, `Shift`+drag,
      `Shift`+click and `Shift`+double-click copy instead of going to tmux.
      The first `Shift`+right-click with the marker still on screen clears
      it (the text is already copied) and sends nothing; the next pastes.
- [ ] **Mark Text:** `Ctrl+Shift+M`, then the arrows, `Shift`+arrows and `Enter` on a
      real keyboard copy the marked text; one marked letter shows the place before
      anything is marked, the status line says `marking · …`, and no letter typed
      meanwhile reaches the shell.
- [ ] **The mouse in a terminal:** a drag let go over the tab strip or another
      window copies up to the edge, and a plain click after it copies nothing;
      in `less` and `man` the wheel moves the text, with `Shift` five lines a
      notch, and with Send Input to All Tabs on nothing reaches the other tabs.
- [ ] **Link hover with a real pointer:** resting on a plain URL or an OSC 8
      link underlines the whole link and shows a hand; an OSC 8 link shows its
      address tip after half a second, which stays while the pointer moves along
      the link; in the strip right of the last column nothing is underlined;
      moving the pointer off the terminal
      (onto the tab strip or out of the window), a non-modifier key or a
      scroll takes both away.
- [ ] **Zoom keys while the terminal has focus:** `Ctrl` with numpad `+`/`-`
      and with the main-row plus/minus grow and shrink the font a point at a
      time (the shell sees nothing); `Ctrl+0` goes back to the tab's size.
- [ ] **A colour scheme change:** Settings → `terminal colours` + OK repaints a connected terminal tab and a file tab's command line at once, without reconnecting; the 16-swatch strip shows the palette before Save. A session with `terminal colours` of its own keeps them, and Save in its form repaints all its open tabs.
- [ ] **`beep` (or `flash and beep`) in Settings:** a bell sounds a short generated tone, not a Windows sound; `off` does neither flash nor tone; the tone follows `tone` and `length`, and `Play` sounds them before saving.

#### Local tabs

- [ ] **A local tab running vim and htop in `wsl.exe`** (the drawer's launch
      card, ▾, `Edit…`, program `wsl.exe`): the terminal's colours, mouse reporting,
      alternate screen and a window resize behave as they do over SSH, and
      leaving vim restores the scrollback.
- [ ] **A local tab with the program empty (pwsh):** PSReadLine's colours and
      `Ctrl+R` (history search) work, and a `Ctrl+Space` chord reaches the
      prompt.
- [ ] **Local tabs that still run:** closing one with a running `ping -t` closes it at
      once, the window stays responsive, and the `ping` ends. Quitting the app with two
      of them running: the close question counts them like connected tabs, both programs
      end, and the app exits within a few seconds.

#### The file tab and copies

- [ ] **The file tab's look:** two equal cards, each with a side drop-down (`this PC ▾` or the server's host ` ▾`) and a star at the top left and a `≡` menu at the top right, the side's menu listing this PC's drives (letter, name, free space) and the host, the drive or host shown ticked, a path between the star and the `≡`, `name`/`size`/`changed` headings (the server's also `permissions`, `owner` and `group` where there is room), 24-high rows (folders first, `..` on top), the active card's `Acc` border, the `F2 Rename…`/`F3 View`/`F4 Edit`/`F5 Copy…`/`F6 Move…`/`F7 New Folder…`/`F8 Delete` row, the name row, the row menu, the `copying`/`moving`/`deleting` badge, the `!` on the pill while a question waits, the progress line with its ×.
- [ ] **The copy dialog's look, light and dark:** F5 on one file shows `copy <name>`, the `to` path with the file's stem selected, no filter row, `if it exists` at `ask`, the information line `1 file, <size> · on <side>`, and right-aligned Copy/Cancel; F6 says `move <name>` and Move. On two files and a folder the title counts them, the label is `to folder`, the `only` and `skip` fields share the row with their tooltips, the information line counts matching files and says folders are filtered as they copy (or move), a filter problem or no match shows there and turns the start button off, and a missing target folder shows the warning under the path with the dialog still open. Enter starts; Escape, Cancel and × leave every file alone.
- [ ] **The right mouse button in a file list:** a right click marks a row and a second one unmarks it; a right drag marks every row it passes and scrolls past the bottom edge; held still for half a second it opens the menu, and letting go then neither picks an item nor closes it; a quick double right click opens nothing.
- [ ] **Selecting, copying and pasting with the mouse in the command line:** a drag marks text, a right press copies it, and the next right press pastes; the paste stays on one line.
- [ ] **A network drive that is gone** in the drive menu (`this PC ▾`): the menu opens at once, the drive says `not connected` when Windows gives up, and picking it leaves the pane as it was with the reason in the status; the window answers all the while.
- [ ] **A drag of a deep server folder to Explorer:** while it lists the tree the progress row says `reading …` until Explorer starts copying, and the line goes once the listing is done.
- [ ] **Dropping what is nowhere on a disk:** an attachment and a whole mail out of Outlook, and a file out of a zip folder in Explorer, onto a server's pane and onto this PC's: each arrives whole under its own name.
- [ ] **The PC stays awake for a copy:** with Windows' sleep at 1 minute, a copy of several minutes goes on to its end while nobody touches the PC, and the PC sleeps some minutes after it.
- [ ] **A copy over a slow link:** the progress line's percent, speed and time left track it, and typing in the terminal stays quick.

#### The viewer

- [ ] **Find in the viewer:** F3 on a log, `f`, a word: the finds are marked, Enter and Shift+Enter walk them, the ticks sit where the finds are; `q` typed in the field is a letter; after Alt+Tab away and back typing goes on in the field; Escape closes the bar, then the viewer. In a file of some gigabytes on a server the text still scrolls while it searches, and Escape stops the search.
- [ ] **The viewer and Alt+Tab:** with a file viewed, Alt+Tab to another app: the viewer is not above it, it still covers the panes where the window shows, and is in front again with the window.
- [ ] **A scene `.nfo` in the viewer:** block art shows with no gaps at 100 %, 125 % and 150 %, block and box characters reaching their cells' edges (tests cover the geometry).

#### Keyboard and screen readers

- [ ] **Tab keys while the terminal has focus:** `Ctrl+Tab` /
      `Ctrl+Shift+Tab` cycle tabs and `Alt+1` … `Alt+9` pick one (vim
      must not see them; `Alt+` a number past the last tab does nothing),
      `Ctrl+Shift+T` opens one, `Ctrl+Shift+W` on a connected tab asks in the
      question card, `Ctrl+Shift+D` duplicates the tab, once however long it
      is held, `Ctrl+Shift+C` / `Ctrl+Shift+V` copy and paste. With `sessions` set to `none` on the Keyboard page, `Shift+Tab`
      reaches the server as `ESC [ Z` (in bash, `cat -v` then `Shift+Tab` shows
      `^[[Z`) and the focus stays in the terminal. `Ctrl`, `Shift` and
      `Alt` with the arrows reach the server (in bash, `cat -v` shows
      `^[[1;5A`, `^[[1;2A`, `^[[1;3A`) and the focus stays in the terminal.
- [ ] **Keyboard only:** Tab order through the form and the drawer (filter,
      tree, footer buttons), the Settings dialog and both sheets, Enter
      connects, focus goes into the terminal and back to the host field after
      `exit`; `Ctrl+F` in the drawer focuses its filter, `Shift+Tab` opens
      it from a terminal, and a real keystroke typed into the open drawer
      reaches it rather than the shell.
- [ ] **A screen reader (NVDA):** it reads the folder, row and field names; an asking
      tab, a lost connection, the question card and every message line are each
      announced once; a flood in the terminal and routine drawer status do not
      announce per chunk. (The managed UI Automation client throws for
      `LiveSetting` itself; the XAML sets `Polite`, and the WPF peer test covers the mapping.)

#### The look and the themes

- [ ] **The look** against DESIGNGUIDE.md and SCREENS.md: header, pills and
      badges, the connection dialog, the empty state, the drawer, the Settings dialog and the sheets, the busy line.
- [ ] **The light look:** every screen once in light: drawer, Settings' pages, connection form, file tab and viewer selection, forwards card, question card, a dev build's build-age label, an RDP and a local tab; the update pill (release builds only; a dev build shows `built … ago`) at the next release.
- [ ] **Follow Windows live:** Settings → Personalization → Colors → app mode (Light/Dark) with `theme` `as Windows`: the app follows within a second; with `theme` `dark` or `light` it keeps the setting.
- [ ] **High contrast live:** Left Alt + Left Shift + Print Screen on and off, and Aquatic ↔ Desert: the app follows each time; the active pill has a 1 px `Acc` outline; a highlighted menu item with a check, `New Key…`, a selected file row, a drawer row and folder, a focused launch card part, a drag over a folder and the no-folder bar, and a viewer selection all read (the launch card's `▶` may not: decoration).
- [ ] **Settings in section cards** (SCREENS.md 7.5): the category list is one card with a line down its right; every section is a card with its name in a bar; no field runs into a card's padding; Tab from the list goes to the page's first field; another `theme` or `dark shade` repaints the cards on Apply. On Connections, `reconnect`: `reconnect automatically` ticked by default; `retry after` reads `5, 15, 30, 60` then `seconds; the last repeats`; `give up after` reads `10` then `minutes, 0 for never`; both greyed while the switch is off; the page is no taller than the dialog.
- [ ] **The connection form in section cards** (SCREENS.md 7.3, 7.4): ssh and rdp sections are cards with their name in a bar (rdp shows `rdp` for `terminal`, and `network` only with the jump host and wake rows); Show Advanced sits between cards; the user row's `if empty` choice ends inside its card; `save password` is not cut; the Forwards editor's `add` card, in the dialog and on a live tab.
- [ ] **The highlight card's look:** four 10×10 swatches (the scheme's bright red, yellow, green, cyan; in Solarized Dark and Light the normal ones) at the label column, the four rows greyed while the switch is off, a three-line preview in the scheme's colours and terminal font; changing the Appearance colour scheme recolours both before Save.
- [ ] **A checked checkbox's focus:** Tab through Settings and the session form with some boxes checked: only the focused checked box has a thin accent ring outside its well, not clipped at a card or scroll edge; an unchecked focused box keeps its accent border.
- [ ] **The activity mark's look at 100 % and 150 %:** 10 px, an `Ok` checkmark while quiet, an `Acc` exclamation point for new output, 4 px from the pill's left edge and 4 px before the title; both legible on a quiet and the active pill.
- [ ] **The Cylon busy line's look:** while connecting, the 2 px `Acc` sweep runs along the card's top edge, stops when the tab connects or fails and is smooth at 100 % and 150 % DPI. Flip Windows' animation effects and reconnect: with them off the line does not sweep and the cursor stays steady, with them on both move.
