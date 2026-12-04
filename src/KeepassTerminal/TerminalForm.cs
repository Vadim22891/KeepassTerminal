using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using KeePassLib;

namespace KeepassTerminal
{
    internal sealed class TerminalForm : Form
    {
        const string SftpWidthKey = "KeepassTerminal.SftpWidth";

        readonly SessionStore _store = new SessionStore(Path.Combine(KeepassTerminalExt.DataDir, "sessions.json"));
        readonly KnownHosts _knownHosts = new KnownHosts(Path.Combine(KeepassTerminalExt.DataDir, "known_hosts.json"));
        readonly TreeView _tree = new TreeView
        {
            Dock = DockStyle.Fill, BackColor = Theme.Panel, ForeColor = Theme.Fore, BorderStyle = BorderStyle.None,
            HideSelection = false, ShowNodeToolTips = true, FullRowSelect = true, ItemHeight = 22,
        };
        // Split screen: two tab panes side by side; the right one is collapsed until the user splits.
        readonly TabControl _left = NewTabs();
        readonly TabControl _right = NewTabs();
        readonly SplitContainer _panes;
        readonly ToolStripButton _splitButton;
        TabControl _active;
        readonly ToolStripStatusLabel _stHost = new ToolStripStatusLabel();
        readonly ToolStripStatusLabel _stTime = new ToolStripStatusLabel();
        readonly ToolStripStatusLabel _stState = new ToolStripStatusLabel();
        readonly ToolStripStatusLabel _stTransfers = new ToolStripStatusLabel { Spring = true, TextAlign = ContentAlignment.MiddleRight };
        readonly System.Windows.Forms.Timer _timer = new System.Windows.Forms.Timer { Interval = 1000 };
        bool _forceClose;

        public int SftpWidth
        {
            get => (int)Math.Max(150, Math.Min(1200, KeepassTerminalExt.Host.CustomConfig.GetLong(SftpWidthKey, 320)));
            set => KeepassTerminalExt.Host.CustomConfig.SetLong(SftpWidthKey, value);
        }

        public TerminalForm()
        {
            Text = "KeepassTerminal";
            Size = new Size(1280, 800);
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Theme.Back;
            ForeColor = Theme.Fore;
            Icon = KeepassTerminalExt.Host.MainWindow.Icon;

            var sideTools = Theme.Strip(new ToolStrip());
            sideTools.Items.Add(new ToolStripButton(L.T("Add", "Додати"), null, (s, e) => AddSelectedEntry())
                { ToolTipText = L.T("Add the entry selected in the KeePass main window.\nName, address and folder come from the entry (title, URL, group).", "Додати запис, виділений у головному вікні KeePass.\nНазва, адреса й папка беруться із запису (назва, URL, група).") });
            sideTools.Items.Add(new ToolStripButton(L.T("Remove", "Прибрати"), null, (s, e) => DeleteSession()) { ToolTipText = L.T("Remove the session from the list (the KeePass entry is not changed)", "Прибрати сесію зі списку (запис у KeePass не змінюється)") });
            sideTools.Items.Add(new ToolStripSeparator());
            sideTools.Items.Add(new ToolStripButton("SFTP", null, (s, e) => ActiveTab?.ToggleSftp())
                { ToolTipText = L.T("Show/hide the SFTP panel of the current tab", "Показати/сховати SFTP-панель поточної вкладки") });
            _splitButton = new ToolStripButton(L.T("Split", "Розділити"), null, (s, e) => ToggleSplit())
                { ToolTipText = L.T("Split screen: two tab panes side by side.\nRight-click a tab header to move it to the other pane.", "Розділений екран: дві панелі вкладок поруч.\nВкладку можна перенести правою кнопкою по її заголовку.") };
            sideTools.Items.Add(_splitButton);

            _tree.NodeMouseDoubleClick += (s, e) => { if (e.Node.Tag is SessionInfo si) Connect(si); };
            _tree.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Enter && _tree.SelectedNode?.Tag is SessionInfo si) { Connect(si); e.Handled = true; }
                else if (e.KeyCode == Keys.Delete) { DeleteSession(); e.Handled = true; }
            };

            var side = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Panel };
            side.Controls.Add(_tree);
            side.Controls.Add(sideTools);

            _active = _left;
            foreach (var tabs in new[] { _left, _right })
            {
                tabs.DrawItem += DrawTab;
                tabs.MouseDown += TabsMouseDown;
                tabs.Enter += (s, e) => SetActive(tabs);
                tabs.SelectedIndexChanged += (s, e) =>
                {
                    SetActive(tabs);
                    (tabs.SelectedTab as TerminalTab)?.FocusTerminal();
                };
            }

            _panes = new SplitContainer { Size = new Size(1000, 760), BackColor = Theme.Border, Panel2Collapsed = true };
            _panes.SplitterDistance = 500;
            _panes.Dock = DockStyle.Fill;
            _panes.Panel1.Controls.Add(_left);
            _panes.Panel2.Controls.Add(_right);
            _panes.Resize += (s, e) => { if (!_panes.Panel2Collapsed) CenterSplitter(); };

            // Sized before docking so SplitterDistance is valid; FixedPanel keeps the sidebar width on resize.
            var main = new SplitContainer { Size = new Size(1280, 760), FixedPanel = FixedPanel.Panel1, BackColor = Theme.Border };
            main.SplitterDistance = 260;
            main.Dock = DockStyle.Fill;
            main.Panel1.Controls.Add(side);
            main.Panel2.Controls.Add(_panes);

            var status = Theme.Strip(new StatusStrip { SizingGrip = true });
            status.Items.AddRange(new ToolStripItem[] { _stHost, _stTime, _stState, _stTransfers });

            Controls.Add(main);
            Controls.Add(status);

            _timer.Tick += (s, e) => RefreshStatus();
            _timer.Start();
            FormClosed += (s, e) => _timer.Dispose();

            string? loadErrors = string.Join("\n\n", new[] { _store.LoadError, _knownHosts.LoadError }.Where(x => x != null));
            if (loadErrors.Length > 0) Shown += (s, e) => MessageBox.Show(this, loadErrors, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            // Rewrites files from older versions that also stored names and addresses.
            else if (_store.Sessions.Count > 0) SaveSessions();

            // Entries may change or the database may be unlocked while the window is open.
            Activated += (s, e) => RefreshTree();
            RefreshTree();
            RefreshStatus();
        }

        // ---------- sessions ----------

        void RefreshTree()
        {
            foreach (var s in _store.Sessions) KeePassBridge.TryResolve(s, out _);
            string? selected = SelectedSession?.EntryUuid;
            _tree.BeginUpdate();
            _tree.Nodes.Clear();
            var groups = _store.Sessions
                .OrderBy(s => s.Folder.Trim(), StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase)
                .GroupBy(s => s.Folder.Trim());
            foreach (var g in groups)
            {
                var nodes = g.Key.Length == 0 ? _tree.Nodes : _tree.Nodes.Add(g.Key).Nodes;
                foreach (var s in g)
                {
                    var node = new TreeNode(s.Resolved ? $"{s.Name}  —  {s.HostPort()}" : s.Name)
                    {
                        Tag = s,
                        ToolTipText = s.Resolved ? s.HostPort() : L.T("Open/unlock the database, or put an address in the entry's URL field", "Відкрийте/розблокуйте базу або вкажіть адресу в полі URL запису"),
                        ForeColor = s.Resolved ? Theme.Fore : Color.Gray,
                    };
                    nodes.Add(node);
                    if (s.EntryUuid == selected) _tree.SelectedNode = node;
                }
            }
            _tree.ExpandAll();
            _tree.EndUpdate();
        }

        bool SaveSessions()
        {
            try { _store.Save(); return true; }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                MessageBox.Show(this, L.T("Could not save sessions: ", "Не вдалося зберегти сесії: ") + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }
        }

        SessionInfo? SelectedSession => _tree.SelectedNode?.Tag as SessionInfo;

        void AddSelectedEntry()
        {
            var entry = KeepassTerminalExt.Host.MainWindow.GetSelectedEntry(true);
            if (entry == null)
            {
                MessageBox.Show(this, L.T("Select an entry in the KeePass main window.", "Виділіть запис у головному вікні KeePass."), Text);
                return;
            }
            var s = AddEntry(entry);
            if (s != null) _tree.SelectedNode = FindNode(_tree.Nodes, s);
        }

        /// <summary>Returns the session for the entry, adding it if needed; null (after telling the user) if it has no SSH address.</summary>
        SessionInfo? AddEntry(PwEntry entry)
        {
            string uuid = entry.Uuid.ToHexString();
            var existing = _store.Sessions.FirstOrDefault(s => s.EntryUuid == uuid);
            if (existing != null) return existing;

            var session = new SessionInfo { EntryUuid = uuid };
            if (!KeePassBridge.TryResolve(session, out string error))
            {
                MessageBox.Show(this, error, Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return null;
            }
            _store.Sessions.Add(session);
            SaveSessions();
            RefreshTree();
            return session;
        }

        static TreeNode? FindNode(TreeNodeCollection nodes, SessionInfo s)
        {
            foreach (TreeNode n in nodes)
            {
                if (n.Tag == s) return n;
                var child = FindNode(n.Nodes, s);
                if (child != null) return child;
            }
            return null;
        }

        void DeleteSession()
        {
            var s = SelectedSession;
            if (s == null) return;
            if (MessageBox.Show(this, L.T($"Remove session \"{s.Name}\" from the list?\n(The KeePass entry is not changed.)", $"Прибрати сесію «{s.Name}» зі списку?\n(Запис у KeePass не змінюється.)"), Text,
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            _store.Sessions.Remove(s);
            SaveSessions();
            RefreshTree();
        }

        /// <summary>Entry context menu: reuse the session bound to this entry, or add one.</summary>
        public void ConnectEntry(PwEntry entry)
        {
            var s = AddEntry(entry);
            if (s != null) Connect(s);
        }

        void Connect(SessionInfo s)
        {
            if (!KeePassBridge.TryResolve(s, out string error))
            {
                MessageBox.Show(this, error, Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            var tab = new TerminalTab(this, s);
            _active.TabPages.Add(tab);
            _active.SelectedTab = tab;
            _ = tab.ConnectAsync();
        }

        // ---------- tabs and split screen ----------

        static TabControl NewTabs() =>
            new TabControl { Dock = DockStyle.Fill, DrawMode = TabDrawMode.OwnerDrawFixed, Padding = new Point(24, 5) };

        IEnumerable<TerminalTab> AllTabs => _left.TabPages.OfType<TerminalTab>().Concat(_right.TabPages.OfType<TerminalTab>());

        TerminalTab? ActiveTab => _active.SelectedTab as TerminalTab;

        bool IsSplit => !_panes.Panel2Collapsed;

        void SetActive(TabControl tabs)
        {
            if (_active == tabs) return;
            _active = tabs;
            InvalidateTabs();
            RefreshStatus();
        }

        void CenterSplitter() => Util.TryDo(() => _panes.SplitterDistance = _panes.Width / 2);

        void ToggleSplit()
        {
            if (IsSplit)
            {
                foreach (var t in _right.TabPages.OfType<TerminalTab>().ToList()) MoveTab(t, _left);
                SetSplit(false);
                return;
            }
            SetSplit(true);
            // With two or more tabs, the current one goes right so both are visible at once.
            if (_left.TabCount > 1 && _left.SelectedTab is TerminalTab cur) MoveTab(cur, _right);
        }

        void SetSplit(bool split)
        {
            _panes.Panel2Collapsed = !split;
            _splitButton.Checked = split;
            if (split) CenterSplitter();
            else SetActive(_left);
        }

        void MoveTab(TerminalTab t, TabControl to)
        {
            if (t.Parent == to) return;
            if (to == _right && !IsSplit) SetSplit(true);
            (t.Parent as TabControl)?.TabPages.Remove(t);
            to.TabPages.Add(t);
            to.SelectedTab = t;
            SetActive(to);
            if (_right.TabCount == 0 && IsSplit) SetSplit(false);
        }

        /// <summary>Other tabs whose SFTP is connected: targets for "Копіювати в…".</summary>
        public IEnumerable<(string title, SftpPanel panel)> SftpTargets(SftpPanel except) =>
            AllTabs.Where(t => t.Sftp != except && t.Sftp.IsConnected).Select(t => (t.Text, t.Sftp));

        static Rectangle CloseRect(Rectangle tab) => new Rectangle(tab.Right - 20, tab.Top + (tab.Height - 16) / 2, 16, 16);

        void DrawTab(object? sender, DrawItemEventArgs e)
        {
            if (!(sender is TabControl tabs) || e.Index < 0 || e.Index >= tabs.TabCount) return;
            var page = tabs.TabPages[e.Index];
            var r = tabs.GetTabRect(e.Index);
            bool selected = e.Index == tabs.SelectedIndex;
            // In split mode the active pane's tab is highlighted brighter so it's clear where new sessions open.
            var back = !selected ? Theme.Panel : !IsSplit || tabs == _active ? Theme.Accent : Theme.Border;
            using (var b = new SolidBrush(back))
                e.Graphics.FillRectangle(b, r);
            var dot = page is TerminalTab t
                ? t.State switch { TabState.Connected => Theme.Ok, TabState.Connecting => Theme.Warn, _ => Theme.Error }
                : Theme.Fore;
            const TextFormatFlags left = TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis;
            TextRenderer.DrawText(e.Graphics, "●", Font, new Rectangle(r.X + 4, r.Y, 14, r.Height), dot, left);
            TextRenderer.DrawText(e.Graphics, page.Text, Font, new Rectangle(r.X + 18, r.Y, r.Width - 40, r.Height), Theme.Fore, left);
            TextRenderer.DrawText(e.Graphics, "✕", Font, CloseRect(r), Theme.Fore,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }

        void TabsMouseDown(object? sender, MouseEventArgs e)
        {
            if (!(sender is TabControl tabs)) return;
            SetActive(tabs);
            for (int i = 0; i < tabs.TabCount; i++)
            {
                var r = tabs.GetTabRect(i);
                if (!r.Contains(e.Location) || !(tabs.TabPages[i] is TerminalTab t)) continue;
                if ((e.Button == MouseButtons.Left && CloseRect(r).Contains(e.Location)) || e.Button == MouseButtons.Middle)
                    CloseTab(t);
                else if (e.Button == MouseButtons.Right)
                    ShowTabMenu(t, tabs, e.Location);
                return;
            }
        }

        void ShowTabMenu(TerminalTab t, TabControl tabs, Point at)
        {
            var other = tabs == _left ? _right : _left;
            var m = new ContextMenuStrip();
            m.Items.Add(other == _right ? L.T("Move to right pane", "Перемістити в праву панель") : L.T("Move to left pane", "Перемістити в ліву панель"), null, (s, e) => MoveTab(t, other));
            m.Items.Add(L.T("Close", "Закрити"), null, (s, e) => CloseTab(t));
            m.Closed += (s, e) => BeginInvokeSafe(m.Dispose);
            m.Show(tabs, at);
        }

        void CloseTab(TerminalTab t)
        {
            if (t.Sftp.ActiveTransfers > 0
                && MessageBox.Show(this, L.T($"File transfers are running in tab \"{t.Text}\". Abort them and close?", $"У вкладці «{t.Text}» йдуть передачі файлів. Перервати й закрити?"), Text,
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                return;
            (t.Parent as TabControl)?.TabPages.Remove(t);
            t.Dispose();
            if (IsSplit && _right.TabCount == 0) SetSplit(false);
            else if (IsSplit && _left.TabCount == 0) MoveTab((TerminalTab)_right.TabPages[0], _left);
            RefreshStatus();
        }

        public void InvalidateTabs()
        {
            _left.Invalidate();
            _right.Invalidate();
        }

        public void RefreshStatus()
        {
            var t = ActiveTab;
            _stHost.Text = t != null ? t.Session.HostPort() : L.T("No active session", "Немає активної сесії");
            _stTime.Text = t != null && t.State == TabState.Connected ? (DateTime.Now - t.ConnectedAt).ToString(@"hh\:mm\:ss") : "";
            _stState.Text = t?.State switch
            {
                TabState.Connected => L.T("connected", "підключено"),
                TabState.Connecting => L.T("connecting…", "підключення…"),
                TabState.Disconnected => L.T("disconnected", "розірвано"),
                _ => "",
            };
            int transfers = AllTabs.Sum(x => x.Sftp.ActiveTransfers);
            _stTransfers.Text = transfers > 0 ? L.T($"Transfers: {transfers}", $"Передачі: {transfers}") : "";
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!_forceClose && AllTabs.Any(t => t.Sftp.ActiveTransfers > 0)
                && MessageBox.Show(this, L.T("File transfers are running. Abort them and close the window?", "Йдуть передачі файлів. Перервати й закрити вікно?"), Text,
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                e.Cancel = true;
            base.OnFormClosing(e);
        }

        public void CloseWithoutPrompt()
        {
            _forceClose = true;
            Close();
        }

        // ---------- calls from worker threads ----------

        public void BeginInvokeSafe(Action a)
        {
            if (IsDisposed || !IsHandleCreated) return;
            try { BeginInvoke(a); }
            catch (InvalidOperationException) { /* form is closing */ }
        }

        /// <summary>Host key check, called from the SSH connect thread. Blocks until the user answers.</summary>
        public bool VerifyHostKey(SessionInfo s, string keyType, string fingerprint) =>
            (bool)Invoke(new Func<bool>(() =>
            {
                string hp = s.HostPort();
                switch (_knownHosts.Check(hp, keyType, fingerprint))
                {
                    case KnownHosts.Result.Match:
                        return true;
                    case KnownHosts.Result.Mismatch:
                        var known = _knownHosts.Get(hp)!;
                        MessageBox.Show(this,
                            L.T(
                                $"WARNING! The host key of {hp} has changed.\n\n" +
                                $"Stored:   {known.KeyType} SHA256:{known.Fingerprint}\n" +
                                $"Received: {keyType} SHA256:{fingerprint}\n\n" +
                                "This may be a man-in-the-middle attack. The connection is blocked.\n\n" +
                                $"If the key change is legitimate, delete the \"{hp}\" record in\n{_knownHosts.Path}",
                                $"УВАГА! Ключ хоста {hp} змінився.\n\n" +
                                $"Збережено: {known.KeyType} SHA256:{known.Fingerprint}\n" +
                                $"Отримано:  {keyType} SHA256:{fingerprint}\n\n" +
                                "Це може бути атака «людина посередині». З'єднання заблоковано.\n\n" +
                                $"Якщо зміна ключа легітимна, видаліть запис «{hp}» у файлі\n{_knownHosts.Path}"),
                            Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
                        return false;
                    default:
                        if (MessageBox.Show(this,
                                L.T(
                                    $"Unknown host {hp}.\n\nKey: {keyType}\nSHA256:{fingerprint}\n\n" +
                                    "Check the fingerprint with the server administrator.\nTrust this key and save it?",
                                    $"Невідомий хост {hp}.\n\nКлюч: {keyType}\nSHA256:{fingerprint}\n\n" +
                                    "Звірте відбиток з адміністратором сервера.\nДовіряти цьому ключу і зберегти його?"),
                                Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                            return false;
                        try { _knownHosts.Trust(hp, keyType, fingerprint); }
                        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                        {
                            MessageBox.Show(this, L.T("Key accepted for this connection only: ", "Ключ прийнято лише для цього підключення: ") + ex.Message, Text);
                        }
                        return true;
                }
            }));

        /// <summary>Asks the user for a keyboard-interactive answer (e.g. an OTP code) from the SSH connect thread.</summary>
        public string? AskFromWorker(string prompt) =>
            (string?)Invoke(new Func<string?>(() => Util.Ask(this, Text, prompt)));
    }
}
