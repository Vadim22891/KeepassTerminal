using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace KeepassTerminal
{
    internal enum TabState { Connecting, Connected, Disconnected }

    internal static class WebEnv
    {
        static Task<CoreWebView2Environment>? _env;

        public static Task<CoreWebView2Environment> GetAsync()
        {
            if (_env != null) return _env;
            string arch = RuntimeInformation.ProcessArchitecture switch
            {
                Architecture.Arm64 => "win-arm64",
                Architecture.X86 => "win-x86",
                _ => "win-x64",
            };
            // WebView2Loader.dll is next to the plugin, not next to KeePass.exe where WebView2 looks by default.
            string loader = Path.Combine(KeepassTerminalExt.PluginDir, "runtimes", arch, "native");
            if (Directory.Exists(loader)) CoreWebView2Environment.SetLoaderDllFolderPath(loader);
            return _env = CoreWebView2Environment.CreateAsync(null, Path.Combine(KeepassTerminalExt.DataDir, "WebView2"));
        }
    }

    internal sealed class TerminalTab : TabPage
    {
        const string WebHost = "keepass-terminal.local";

        readonly TerminalForm _owner;
        readonly SplitContainer _split;
        readonly WebView2 _web = new WebView2 { Dock = DockStyle.Fill, AllowExternalDrop = false, DefaultBackgroundColor = Color.Black };
        readonly Panel _banner = new Panel { Dock = DockStyle.Top, Height = 28, Visible = false, BackColor = Theme.Panel };
        readonly Label _bannerText = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, ForeColor = Theme.Fore, AutoEllipsis = true, Padding = new Padding(6, 0, 0, 0) };
        readonly LinkLabel _reconnect = new LinkLabel { Dock = DockStyle.Right, Width = 130, Text = L.T("Reconnect", "Перепідключити"), TextAlign = ContentAlignment.MiddleCenter, LinkColor = Theme.Link, Visible = false };
        readonly List<string> _pendingOutput = new List<string>();
        bool _webReady, _closing, _hostKeyRejected;
        SshClient? _ssh;
        ShellStream? _shell;
        uint _cols = 80, _rows = 24;

        public SessionInfo Session { get; }
        public SftpPanel Sftp { get; }
        public TabState State { get; private set; } = TabState.Disconnected;
        public DateTime ConnectedAt { get; private set; }

        public TerminalTab(TerminalForm owner, SessionInfo session)
        {
            _owner = owner;
            Session = session;
            Text = session.Name;
            BackColor = Theme.Back;

            Sftp = new SftpPanel(owner) { Dock = DockStyle.Fill };
            Sftp.HideRequested += (s, e) => _split!.Panel1Collapsed = true;
            Sftp.ShowRequested += (s, e) => _split!.Panel1Collapsed = false;
            Sftp.ReconnectRequested += (s, e) => ReconnectSftp();

            _reconnect.LinkClicked += (s, e) => _ = ConnectAsync();
            _banner.Controls.Add(_bannerText);
            _banner.Controls.Add(_reconnect);

            // Sized before docking so SplitterDistance is valid; FixedPanel keeps the SFTP width on resize.
            _split = new SplitContainer { Size = new Size(1600, 900), FixedPanel = FixedPanel.Panel1, BackColor = Theme.Border, Panel1Collapsed = true };
            _split.SplitterDistance = owner.SftpWidth;
            _split.Dock = DockStyle.Fill;
            _split.SplitterMoved += (s, e) => { if (!_split.Panel1Collapsed) owner.SftpWidth = _split.SplitterDistance; };
            _split.Panel1.Controls.Add(Sftp);
            _split.Panel2.Controls.Add(_web);
            _split.Panel2.Controls.Add(_banner);
            Controls.Add(_split);

            _ = InitWebAsync();
        }

        public void ToggleSftp() => _split.Panel1Collapsed = !_split.Panel1Collapsed;

        public void FocusTerminal()
        {
            _web.Focus();
            if (_webReady) _ = _web.ExecuteScriptAsync("term.focus()");
        }

        // ---------- web view ----------

        async Task InitWebAsync()
        {
            try
            {
                var env = await WebEnv.GetAsync();
                await _web.EnsureCoreWebView2Async(env);
                var core = _web.CoreWebView2;
                var st = core.Settings;
                st.AreDefaultContextMenusEnabled = false;
                st.AreDevToolsEnabled = false;
                st.IsStatusBarEnabled = false;
                st.AreBrowserAcceleratorKeysEnabled = false; // no F5/Ctrl+R reload that would wipe the terminal
                st.IsZoomControlEnabled = false;
                core.SetVirtualHostNameToFolderMapping(WebHost, Path.Combine(KeepassTerminalExt.PluginDir, "web"),
                    CoreWebView2HostResourceAccessKind.Deny);
                core.NavigationStarting += (s, e) => { if (!e.Uri.StartsWith($"https://{WebHost}/", StringComparison.OrdinalIgnoreCase)) e.Cancel = true; };
                core.NewWindowRequested += (s, e) => e.Handled = true;
                core.WebMessageReceived += OnWebMessage;
                core.Navigate($"https://{WebHost}/index.html");
            }
            catch (Exception ex)
            {
                SetState(State, L.T("Could not start WebView2 (Microsoft Edge WebView2 Runtime is required): ", "Не вдалося запустити WebView2 (потрібен Microsoft Edge WebView2 Runtime): ") + ex.Message);
                _banner.Visible = true;
            }
        }

        void OnWebMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            string m;
            try { m = e.TryGetWebMessageAsString(); }
            catch (ArgumentException) { return; }
            if (m.Length == 0) return;
            string arg = m.Substring(1);
            switch (m[0])
            {
                case 'R': // page ready
                    _webReady = true;
                    foreach (var p in _pendingOutput) _web.CoreWebView2.PostWebMessageAsString(p);
                    _pendingOutput.Clear();
                    break;
                case 'i': // keyboard input
                    SendToShell(arg);
                    break;
                case 'c': // copy selection
                    if (arg.Length > 0) Util.TryDo(() => Clipboard.SetText(arg));
                    break;
                case 'p': // paste
                    string text = "";
                    Util.TryDo(() => text = Clipboard.ContainsText() ? Clipboard.GetText() : "");
                    if (text.Length > 0) SendToShell(text.Replace("\r\n", "\r").Replace('\n', '\r'));
                    break;
                case 's': // size "cols,rows"
                    var parts = arg.Split(',');
                    if (parts.Length == 2 && uint.TryParse(parts[0], out uint c) && uint.TryParse(parts[1], out uint r) && c > 0 && r > 0)
                    {
                        _cols = c;
                        _rows = r;
                        var sh = _shell;
                        if (sh != null) Util.TryDo(() => sh.ChangeWindowSize(c, r, 0, 0));
                    }
                    break;
            }
        }

        void PostOutput(string base64)
        {
            if (IsDisposed) return;
            if (_webReady) _web.CoreWebView2.PostWebMessageAsString(base64);
            else _pendingOutput.Add(base64);
        }

        void WriteInfo(string text) =>
            PostOutput(Convert.ToBase64String(Encoding.UTF8.GetBytes("\r\n\x1b[33m" + text + "\x1b[0m\r\n")));

        // ---------- SSH ----------

        ConnectionInfo CreateConnectionInfo(string user, string password)
        {
            var kbd = new KeyboardInteractiveAuthenticationMethod(user);
            kbd.AuthenticationPrompt += (s, e) =>
            {
                foreach (var p in e.Prompts)
                    p.Response = SshHelpers.IsPasswordPrompt(p.Request)
                        ? password
                        : _owner.AskFromWorker($"{Session.Name}: {p.Request}") ?? "";
            };
            return new ConnectionInfo(Session.Host, Session.Port, user, new PasswordAuthenticationMethod(user, password), kbd)
            {
                Timeout = TimeSpan.FromSeconds(15),
            };
        }

        public async Task ConnectAsync()
        {
            if (State == TabState.Connecting) return;
            DropConnection();
            if (!KeePassBridge.TryGetCredentials(Session, out string user, out string password, out string error))
            {
                SetState(TabState.Disconnected, error);
                WriteInfo(error);
                return;
            }
            var ciShell = CreateConnectionInfo(user, password);
            var ciSftp = CreateConnectionInfo(user, password);

            SetState(TabState.Connecting, L.T($"Connecting to {Session.HostPort()}…", $"Підключення до {Session.HostPort()}…"));
            _hostKeyRejected = false;
            uint cols = _cols, rows = _rows;
            try
            {
                var (ssh, shell) = await Task.Run(() =>
                {
                    var c = new SshClient(ciShell) { KeepAliveInterval = TimeSpan.FromSeconds(30) };
                    c.HostKeyReceived += (s, e) =>
                    {
                        e.CanTrust = _owner.VerifyHostKey(Session, e.HostKeyName, e.FingerPrintSHA256);
                        if (!e.CanTrust) _hostKeyRejected = true;
                    };
                    try
                    {
                        c.Connect();
                        return (c, c.CreateShellStream("xterm-256color", cols, rows, 0, 0, 65536));
                    }
                    catch
                    {
                        c.Dispose();
                        throw;
                    }
                });
                if (_closing || IsDisposed)
                {
                    Util.TryDo(shell.Dispose);
                    Util.TryDo(ssh.Dispose);
                    return;
                }
                _ssh = ssh;
                _shell = shell;
                ssh.ErrorOccurred += (s, e) => _owner.BeginInvokeSafe(() => { if (_ssh == ssh) OnDisconnected(e.Exception.Message); });
                StartReader(shell);
                ConnectedAt = DateTime.Now;
                SetState(TabState.Connected, null);
                FocusTerminal();
                _ = Sftp.ConnectAsync(ciSftp, Session);
            }
            catch (Exception ex)
            {
                string msg = L.T("Connection error: ", "Помилка підключення: ") + Describe(ex);
                SetState(TabState.Disconnected, msg);
                WriteInfo(msg);
            }
        }

        void ReconnectSftp()
        {
            if (!KeePassBridge.TryGetCredentials(Session, out string user, out string password, out string error))
            {
                Sftp.ShowError(error);
                return;
            }
            _ = Sftp.ConnectAsync(CreateConnectionInfo(user, password), Session);
        }

        string Describe(Exception ex) => ex switch
        {
            _ when _hostKeyRejected => L.T("host key rejected.", "ключ хоста відхилено."),
            SshAuthenticationException _ => L.T("wrong login or password.", "невірний логін або пароль."),
            SshOperationTimeoutException _ => L.T("connection timed out.", "тайм-аут підключення."),
            SocketException se => se.Message,
            _ => ex.Message,
        };

        void StartReader(ShellStream shell)
        {
            var t = new Thread(() =>
            {
                var buf = new byte[16384];
                try
                {
                    int n;
                    while ((n = shell.Read(buf, 0, buf.Length)) > 0)
                    {
                        string chunk = Convert.ToBase64String(buf, 0, n);
                        _owner.BeginInvokeSafe(() => PostOutput(chunk));
                    }
                }
                catch (Exception) { /* stream closed or connection dropped: reported below */ }
                _owner.BeginInvokeSafe(() => { if (_shell == shell) OnDisconnected(L.T("session ended.", "сеанс завершено.")); });
            })
            { IsBackground = true, Name = "KeepassTerminal shell reader" };
            t.Start();
        }

        void SendToShell(string text)
        {
            var sh = _shell;
            if (sh == null || State != TabState.Connected) return;
            try
            {
                byte[] b = Encoding.UTF8.GetBytes(text);
                sh.Write(b, 0, b.Length);
                sh.Flush();
            }
            catch (Exception ex) when (ex is ObjectDisposedException || ex is SshException || ex is IOException || ex is SocketException)
            {
                OnDisconnected(ex.Message);
            }
        }

        void OnDisconnected(string reason)
        {
            if (IsDisposed || State == TabState.Disconnected) return;
            DropConnection();
            SetState(TabState.Disconnected, L.T("Disconnected: ", "Розірвано: ") + reason);
            WriteInfo(L.T("Disconnected: ", "Розірвано: ") + reason);
        }

        void DropConnection()
        {
            var sh = _shell;
            var ss = _ssh;
            _shell = null;
            _ssh = null;
            if (sh == null && ss == null) return;
            Task.Run(() =>
            {
                if (sh != null) Util.TryDo(sh.Dispose);
                if (ss != null) Util.TryDo(ss.Dispose);
            });
        }

        void SetState(TabState state, string? message)
        {
            if (IsDisposed) return;
            State = state;
            _banner.Visible = state != TabState.Connected;
            _bannerText.Text = message ?? "";
            _reconnect.Visible = state == TabState.Disconnected;
            _owner.InvalidateTabs();
            _owner.RefreshStatus();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _closing = true;
                DropConnection();
            }
            base.Dispose(disposing);
        }
    }
}
