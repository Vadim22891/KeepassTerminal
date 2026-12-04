# KeepassTerminal

**English** · [Українська](README.uk.md)

A KeePass 2.62 plugin that opens a MobaXterm-style window. It has SSH terminals in tabs, an SFTP file panel, a session sidebar and a split screen. Logins, passwords and addresses come from your KeePass entries.

The plugin's user interface is in Ukrainian. This README gives each Ukrainian label once, with its English meaning in brackets, and then uses the English meaning.

## Requirements

- Windows 10 1809+ or Windows 11.
- KeePass 2.62 (.NET Framework 4.8).
- Microsoft Edge WebView2 Runtime. Windows 11 already has it; for Windows 10 download it from Microsoft.
- To build: .NET SDK 8 or later (`winget install Microsoft.DotNet.SDK.8`).

## Build

```
build.cmd
```

The script runs the tests, builds Release and puts the plugin into `dist\KeepassTerminal\`.
It looks for `KeePass.exe` in `C:\Program Files\KeePass Password Safe 2` by default. To use another folder:

```
build.cmd -p:KeePassDir="D:\Apps\KeePass"
```

## Install

1. Close KeePass, including its tray icon.
2. Copy the whole `dist\KeepassTerminal` folder into `KeePass\Plugins\`, so that you get `KeePass\Plugins\KeepassTerminal\KeepassTerminal.dll`.
   - Copy the folder, not just the `.dll`: the plugin needs `web`, `runtimes` and the libraries next to it.
   - Writing to `Program Files` needs administrator rights.
3. If the folder came from a downloaded archive, unblock it:
   ```powershell
   Get-ChildItem "C:\Program Files\KeePass Password Safe 2\Plugins\KeepassTerminal" -Recurse | Unblock-File
   ```
4. Start KeePass. The plugin appears under `Tools → Plugins`.

A detailed guide in Ukrainian is in [INSTALL.md](INSTALL.md).

## Usage

- **`Tools → Термінал` (Terminal)** opens the plugin window.
- **Entry context menu → «Підключитися по SSH» (Connect via SSH)** connects to the host in the entry's URL field and adds the session to the sidebar.
  - Accepted: `ssh://host:port`, a bare `host` or `host:port` (e.g. `192.168.88.1`), and `user@host`. The port defaults to 22.
  - An entry with another scheme (`https://`…) or no address is refused, and the plugin asks you to fix the URL.
  - See [Non-standard SSH port](#non-standard-ssh-port) for examples.
- **Sidebar:** «Додати» (Add) adds the entry selected in KeePass, «Прибрати» (Remove) removes a session. Double-click or Enter connects. Everything about a session comes from its entry:
  - **name** — the entry title;
  - **host and port** — the URL field;
  - **sidebar folder** — the entry's group.

  To change a session, edit the entry in KeePass. While the database is locked, sessions are shown grey and without names.
- **Terminal:**
  - copy — select with the mouse, or Ctrl+Shift+C;
  - paste — right-click, or Ctrl+Shift+V;
  - Ctrl+C sends an interrupt to the server.
- **SFTP panel** opens after login. The «SFTP» button on the sidebar shows or hides it.
  - **Navigation:** «↑» up, «⌂» home, «⟳» refresh; also Backspace and F5.
  - **Upload:** the «⇧» button, or drag files and folders from Explorer. Drop onto a folder row to upload into that folder.
  - **Download:** the «⇩» button, or «Зберегти на ПК…» (Save to PC…) in the context menu.
  - **Context menu:** rename (F2), delete (Del), new folder, copy path, chmod.
  - **«Відкрити / редагувати» (Open / edit):** opens the file in its associated program. When you save it, the plugin offers to upload it back.
  - **Transfers:** a queue, one transfer at a time. Progress and «Скасувати» (Cancel) are at the bottom of the panel.
  - **Between servers:** «Копіювати в…» (Copy to…) in the context menu lists the other tabs with a connected SFTP. Files and folders go into that tab's current folder. Dragging from one SFTP panel to another does the same (drop onto a folder row to copy into it). Data streams through your PC, with no temporary files on disk.
- **Split screen:** «Розділити» (Split) on the sidebar shows two tab panes side by side and moves the current tab to the right.
  - Right-click a tab header to move it to the other pane.
  - New sessions open in the active pane, whose tab is highlighted brighter.
  - Press «Розділити» again to go back to one pane.

## Non-standard SSH port

Put the port in the entry's **URL** field, after the address and a colon. Without a port, 22 is used.

| URL field | Connects to |
|---|---|
| `192.168.88.1` | 192.168.88.1, port 22 |
| `192.168.88.1:2222` | 192.168.88.1, port 2222 |
| `ssh://192.168.88.1:2222` | the same |
| `admin@192.168.88.1:2222` | the same; the name before `@` is ignored, the login comes from the entry's User name field |
| `[fe80::1]:2222` | an IPv6 address, port 2222 (put the address in square brackets) |

- **Changing the port of an existing session.** The plugin does not store the address or port; it reads them from the entry every time. Edit the URL in the entry and save the database. The sidebar shows the new port as soon as you return to the plugin window.
- **Host keys** are remembered separately for each `address:port` pair. So the first connection on a new port shows the fingerprint and asks for confirmation again. That is expected, not an attack warning.

## What is stored where

| File | Contents |
|---|---|
| `%APPDATA%\KeePass\KeepassTerminal\sessions.json` | **KeePass entry UUIDs only.** No names, addresses, logins or passwords |
| `%APPDATA%\KeePass\KeepassTerminal\known_hosts.json` | `host:port` and its key fingerprint (SHA256). Host key checking needs it |
| `%APPDATA%\KeePass\KeepassTerminal\WebView2\` | WebView2 working data |
| `%TEMP%\KeepassTerminal\` | files opened for editing; deleted when the tab closes |

The SFTP panel width is stored in the KeePass configuration.

## Security

- **The host key is always checked.**
  - New host: a dialog shows the fingerprint.
  - Changed key: the connection is blocked. If the change is legitimate, delete the host's line in `known_hosts.json`.
- **The password is read from the entry when you connect.** `{REF:...}` references and placeholders are resolved.
- **Keyboard-interactive auth:** password prompts get the password; other prompts (e.g. an OTP code) are asked of you.
- **Downloads:** file names from the server are sanitized (`..`, `\`, `:`, `CON`, `NUL`…). Files are only written inside the chosen folder. Symbolic links inside folders are not followed.
- **Transfers write to a temporary `*.ktpart` file and rename it at the end.** An interrupted transfer never damages the existing file. On the server, the replaced file keeps its permissions.
- **What leaves KeePass.**
  - The login and password go only to the session's SSH server, over the encrypted channel, after the host key check. In fact they go twice, because the terminal and SFTP are separate connections.
  - The plugin makes no other network requests: xterm.js is local, and the page cannot navigate anywhere else.
  - Only entry UUIDs (`sessions.json`) and host addresses with fingerprints (`known_hosts.json`) are written to disk.
  - Text selected in the terminal is copied to the clipboard automatically.

## Limitations

- **Drag-and-drop does not work when KeePass runs as administrator.** Windows (UIPI) blocks drags from Explorer into an elevated process, and code cannot get around it.
- **Virtual files are not accepted.** These are Outlook attachments and files inside a ZIP opened in Explorer. Save them to disk first.
- **You cannot drag from the SFTP panel into Explorer.** Use «Зберегти на ПК» (Save to PC) instead.
- **The terminal and SFTP are two separate SSH connections.** Servers with `MaxSessions=1` or one-time passwords (OTP/2FA) may let only one of them in.
- **The password stays in memory while connected.** .NET cannot reliably wipe a password string, so it stays in the KeePass process while the connection is open. The plugin never writes it to disk or to a log.
- **Locking the KeePass database does not close open connections.** New connections are refused until the database is unlocked.

## Not in this version

- public key authentication from an entry attachment;
- dragging from SFTP into Explorer, and accepting virtual files;
- syncing the SFTP folder with the terminal's current folder;
- X11 forwarding;
- local shells (cmd/PowerShell via ConPTY);
- macros.

## Manual test checklist

- [ ] The plugin is listed in `Tools → Plugins`, and «Термінал» (Terminal) opens the window.
- [ ] New host: the fingerprint dialog appears; after «Так» (Yes), reconnecting shows no dialog.
- [ ] Wrong password: a "wrong login or password" message and a «Перепідключити» (Reconnect) button.
- [ ] `mc`, `htop` and `vim` draw correctly; resizing the window resizes the terminal.
- [ ] Drop a file and a folder on the SFTP list: they upload into the current folder.
- [ ] Drop onto a folder row: they upload into that folder.
- [ ] Drop a file on the terminal: nothing happens, the tab does not change.
- [ ] Drag something that is not a file (text, a link): the cursor shows "not allowed".
- [ ] Large file: progress and speed are shown; Cancel removes the `*.ktpart` file.
- [ ] Open / edit: change the file, save, accept the upload; the file on the server is updated and keeps its permissions.
- [ ] Lock the database and press Reconnect: a message says the entry was not found.
- [ ] Lock the database and switch to the plugin window: sessions are grey, without names. Unlock: the names come back.
- [ ] Change an entry's URL in KeePass: the sidebar shows the new address after you return to the plugin window.
- [ ] `sessions.json` contains only `EntryUuid`.
- [ ] Split: two tabs side by side, both terminals live and accepting input; moving a tab between panes keeps its session.
- [ ] Drag a file and a folder from one tab's SFTP panel to another's: they are copied, with progress shown in the target panel.
- [ ] Copy a folder into its own subfolder on the same server: refused ("cannot copy a folder into itself").

## Project layout

```
src/KeepassTerminal/
  KeepassTerminalExt.cs   plugin entry point, menus, dependency loading
  KeePassBridge.cs        reading KeePass entries
  TerminalForm.cs         window: sidebar, tab panes, split screen, status bar, host key checks
  TerminalTab.cs          tab: WebView2 + xterm.js, SSH session
  SftpPanel.cs            file browser, drag-and-drop, editing
  TransferQueue.cs        upload/download/server-to-server queue, progress, cancel, conflicts
  SafePath.cs             safe paths, ssh:// URL parsing
  Storage.cs              sessions.json, known_hosts.json
  Dialogs.cs, Theme.cs
  web/                    index.html + xterm.js 5.5 (MIT, see xterm-LICENSE.txt)
tests/KeepassTerminal.Tests/   xUnit: SafePath, SshHelpers, KnownHosts, SessionStore
```

## License

MIT, see [LICENSE](LICENSE). Third-party components have their own licenses:
- xterm.js — MIT, `src/KeepassTerminal/web/xterm-LICENSE.txt`;
- SSH.NET — MIT;
- Microsoft WebView2 SDK — Microsoft license, delivered via NuGet.
