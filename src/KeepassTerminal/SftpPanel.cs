using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;
using Renci.SshNet;
using Renci.SshNet.Sftp;

namespace KeepassTerminal
{
    /// <summary>In-process drag payload: remote items dragged out of an SFTP panel.</summary>
    internal sealed class SftpDrag
    {
        public const string Format = "KeepassTerminal.SftpItems";
        public SftpDrag(SftpPanel source, IReadOnlyList<ISftpFile> files) { Source = source; Files = files; }
        public SftpPanel Source { get; }
        public IReadOnlyList<ISftpFile> Files { get; }
    }

    internal sealed class SftpPanel : UserControl
    {
        readonly TerminalForm _owner;
        readonly TextBox _path = new TextBox { Dock = DockStyle.Top, BorderStyle = BorderStyle.FixedSingle, BackColor = Theme.Back, ForeColor = Theme.Fore };
        readonly ListView _list = new ListView
        {
            Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HideSelection = false, LabelEdit = true,
            AllowDrop = true, BorderStyle = BorderStyle.None, OwnerDraw = true, BackColor = Theme.Panel, ForeColor = Theme.Fore,
        };
        readonly Label _banner = new Label { Dock = DockStyle.Top, Height = 24, TextAlign = ContentAlignment.MiddleLeft, Visible = false, BackColor = Theme.Back, AutoEllipsis = true };
        readonly Label _status = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true, ForeColor = Theme.Fore };
        readonly ProgressBar _progress = new ProgressBar { Dock = DockStyle.Bottom, Height = 8, Maximum = 1000, Visible = false };
        readonly Button _cancel = new Button { Dock = DockStyle.Right, Width = 86, Text = L.T("Cancel", "Скасувати"), Visible = false, FlatStyle = FlatStyle.Flat, ForeColor = Theme.Fore };
        readonly TransferQueue _queue;
        readonly Sorter _sorter = new Sorter();
        readonly string _tempDir = Path.Combine(Path.GetTempPath(), "KeepassTerminal", Guid.NewGuid().ToString("N"));
        readonly List<FileSystemWatcher> _watchers = new List<FileSystemWatcher>();
        SftpClient? _sftp;
        string _cwd = "/", _home = "/";
        ListViewItem? _dropTarget;
        bool _lost, _bannerClickReconnects;
        int _tempCounter;

        public event EventHandler? HideRequested, ShowRequested, ReconnectRequested;
        public int ActiveTransfers => _queue.Pending;
        public bool IsConnected => _sftp?.IsConnected == true;
        public string CurrentDir => _cwd;

        /// <summary>Queues a copy from another panel's server into dir (default: current folder) on this panel's server.</summary>
        public void CopyFrom(SftpPanel source, IReadOnlyList<ISftpFile> files, string? dir = null)
        {
            var src = source._sftp;
            if (_sftp == null || src == null || files.Count == 0) return;
            _queue.EnqueueCopy(src, files, dir ?? _cwd);
            _cancel.Visible = true;
        }

        public SftpPanel(TerminalForm owner)
        {
            _owner = owner;
            BackColor = Theme.Panel;
            _queue = new TransferQueue(owner);

            var tools = Theme.Strip(new ToolStrip());
            ToolStripButton Btn(string text, string tip, Action click)
            {
                var b = new ToolStripButton(text) { ToolTipText = tip };
                b.Click += (s, e) => click();
                tools.Items.Add(b);
                return b;
            }
            Btn("↑", L.T("Up (Backspace)", "Вгору (Backspace)"), () => _ = NavigateAsync(SafePath.RemoteParent(_cwd)));
            Btn("⌂", L.T("Home", "Додому"), () => _ = NavigateAsync(_home));
            Btn("⟳", L.T("Refresh (F5)", "Оновити (F5)"), () => _ = NavigateAsync(_cwd));
            Btn("+📁", L.T("New folder", "Нова папка"), NewFolder);
            Btn("⇧", L.T("Upload here", "Завантажити сюди (upload)"), UploadDialog);
            Btn("⇩", L.T("Save to PC (download)", "Зберегти на ПК (download)"), DownloadSelected);
            var hide = Btn("✕", L.T("Hide panel", "Сховати панель"), () => HideRequested?.Invoke(this, EventArgs.Empty));
            hide.Alignment = ToolStripItemAlignment.Right;

            _path.KeyDown += (s, e) =>
            {
                if (e.KeyCode != Keys.Enter) return;
                e.SuppressKeyPress = true;
                _ = NavigateAsync(_path.Text.Trim());
            };

            _list.SmallImageList = Theme.FileIcons();
            _list.Columns.Add(L.T("Name", "Ім'я"), 170);
            _list.Columns.Add(L.T("Size", "Розмір"), 70, HorizontalAlignment.Right);
            _list.Columns.Add(L.T("Modified", "Змінено"), 110);
            _list.Columns.Add(L.T("Permissions", "Права"), 80);
            _list.ListViewItemSorter = _sorter;
            _list.ColumnClick += (s, e) =>
            {
                _sorter.Desc = _sorter.Column == e.Column && !_sorter.Desc;
                _sorter.Column = e.Column;
                _list.Sort();
            };
            _list.DrawColumnHeader += (s, e) =>
            {
                using (var b = new SolidBrush(Theme.Back)) e.Graphics.FillRectangle(b, e.Bounds);
                TextRenderer.DrawText(e.Graphics, e.Header?.Text, _list.Font, Rectangle.Inflate(e.Bounds, -4, 0), Theme.Fore,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
            };
            _list.DrawItem += (s, e) => e.DrawDefault = true;
            _list.DrawSubItem += (s, e) => e.DrawDefault = true;
            _list.ItemActivate += (s, e) => OpenSelected();
            _list.KeyDown += ListKeyDown;
            _list.BeforeLabelEdit += (s, e) => { if (_sftp == null) e.CancelEdit = true; };
            _list.AfterLabelEdit += AfterRename;
            _list.DragEnter += OnDragOver;
            _list.DragOver += OnDragOver;
            _list.DragLeave += (s, e) => SetDropTarget(null);
            _list.DragDrop += OnDragDrop;
            _list.ItemDrag += (s, e) =>
            {
                var files = SelectedFiles();
                if (_sftp == null || files.Count == 0) return;
                _list.DoDragDrop(new DataObject(SftpDrag.Format, new SftpDrag(this, files)), DragDropEffects.Copy);
            };
            _list.ContextMenuStrip = BuildContextMenu();

            _banner.Click += (s, e) => { if (_bannerClickReconnects) ReconnectRequested?.Invoke(this, EventArgs.Empty); };
            _cancel.Click += (s, e) => _queue.Cancel();

            _queue.Status += text => _status.Text = text;
            _queue.Progress += (name, done, total, speed) =>
            {
                _progress.Visible = _cancel.Visible = true;
                _progress.Value = total > 0 ? (int)Math.Min(1000, done * 1000 / total) : 1000;
                int pct = total > 0 ? (int)(done * 100 / total) : 100;
                _status.Text = $"{name} — {pct}% — {Util.FormatSize((long)speed)}{L.T("/s", "/с")}";
            };
            _queue.Finished += text =>
            {
                _progress.Visible = _cancel.Visible = false;
                _status.Text = text;
                _ = NavigateAsync(_cwd);
            };
            _queue.Lost += OnLost;

            var bottom = new Panel { Dock = DockStyle.Bottom, Height = 34, BackColor = Theme.Back, Padding = new Padding(4, 2, 2, 2) };
            bottom.Controls.Add(_status);
            bottom.Controls.Add(_progress);
            bottom.Controls.Add(_cancel);

            Controls.Add(_list);
            Controls.Add(bottom);
            Controls.Add(_banner);
            Controls.Add(_path);
            Controls.Add(tools);
        }

        // ---------- connection ----------

        public async Task ConnectAsync(ConnectionInfo ci, SessionInfo session)
        {
            Disconnect();
            ShowBanner(L.T("Connecting SFTP…", "Підключення SFTP…"), Theme.Warn, false);
            try
            {
                var c = await Task.Run(() =>
                {
                    var x = new SftpClient(ci) { KeepAliveInterval = TimeSpan.FromSeconds(30), OperationTimeout = TimeSpan.FromSeconds(60) };
                    x.HostKeyReceived += (s, e) => e.CanTrust = _owner.VerifyHostKey(session, e.HostKeyName, e.FingerPrintSHA256);
                    try { x.Connect(); }
                    catch
                    {
                        x.Dispose();
                        throw;
                    }
                    return x;
                });
                if (IsDisposed)
                {
                    Util.TryDo(c.Dispose);
                    return;
                }
                c.ErrorOccurred += (s, e) => _owner.BeginInvokeSafe(() => { if (_sftp == c) OnLost(); });
                _sftp = c;
                _queue.Client = c;
                _lost = false;
                _home = _cwd = c.WorkingDirectory;
                _banner.Visible = false;
                ShowRequested?.Invoke(this, EventArgs.Empty);
                await NavigateAsync(_home);
            }
            catch (Exception ex)
            {
                ShowBanner("SFTP: " + ex.Message + L.T(" — click to retry", " — натисніть, щоб повторити"), Theme.Error, true);
            }
        }

        public void ShowError(string message) => ShowBanner("SFTP: " + message, Theme.Error, true);

        void ShowBanner(string text, Color color, bool clickToReconnect)
        {
            if (IsDisposed) return;
            _banner.Text = text;
            _banner.ForeColor = color;
            _banner.Cursor = clickToReconnect ? Cursors.Hand : Cursors.Default;
            _bannerClickReconnects = clickToReconnect;
            _banner.Visible = true;
        }

        void OnLost()
        {
            if (_lost || IsDisposed) return;
            _lost = true;
            ShowBanner(L.T("SFTP: connection lost — click to reconnect", "SFTP: з'єднання розірвано — натисніть, щоб перепідключити"), Theme.Error, true);
        }

        void Disconnect()
        {
            var c = _sftp;
            _sftp = null;
            _queue.Client = null;
            if (c != null) Task.Run(() => Util.TryDo(c.Dispose));
        }

        // ---------- listing ----------

        async Task NavigateAsync(string path)
        {
            var c = _sftp;
            if (c == null || path.Length == 0) return;
            try
            {
                var (dir, items) = await Task.Run(() =>
                {
                    var d = c.Get(path);
                    if (!d.IsDirectory) throw new InvalidOperationException(L.T($"\"{path}\" is not a folder.", $"«{path}» — не папка."));
                    return (d.FullName, c.ListDirectory(d.FullName).Where(f => !SftpUtil.IsDots(f.Name)).ToList());
                });
                if (IsDisposed || c != _sftp) return;
                _cwd = dir;
                _path.Text = dir;
                _dropTarget = null;
                _list.BeginUpdate();
                _list.Items.Clear();
                foreach (var f in items) _list.Items.Add(MakeItem(f));
                _list.Sort();
                _list.EndUpdate();
            }
            catch (Exception ex) when (SftpUtil.IsSftpError(ex))
            {
                if (IsDisposed) return;
                _path.Text = _cwd;
                _status.Text = L.T("Error: ", "Помилка: ") + ex.Message;
                if (!c.IsConnected) OnLost();
            }
        }

        static ListViewItem MakeItem(ISftpFile f)
        {
            var it = new ListViewItem(f.Name, f.IsDirectory ? 0 : f.IsSymbolicLink ? 2 : 1) { Tag = f };
            it.SubItems.Add(f.IsDirectory ? "" : Util.FormatSize(f.Length));
            it.SubItems.Add(f.LastWriteTime.ToString("yyyy-MM-dd HH:mm"));
            it.SubItems.Add(SftpUtil.Perms(f));
            return it;
        }

        List<ISftpFile> SelectedFiles() =>
            _list.SelectedItems.Cast<ListViewItem>().Select(i => i.Tag).OfType<ISftpFile>().ToList();

        sealed class Sorter : IComparer
        {
            public int Column;
            public bool Desc;

            public int Compare(object? x, object? y)
            {
                if (!(x is ListViewItem { Tag: ISftpFile a }) || !(y is ListViewItem { Tag: ISftpFile b })) return 0;
                if (a.IsDirectory != b.IsDirectory) return a.IsDirectory ? -1 : 1;
                int r = Column switch
                {
                    1 => a.Length.CompareTo(b.Length),
                    2 => a.LastWriteTime.CompareTo(b.LastWriteTime),
                    3 => string.CompareOrdinal(SftpUtil.Perms(a), SftpUtil.Perms(b)),
                    _ => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase),
                };
                return Desc ? -r : r;
            }
        }

        // ---------- commands ----------

        ContextMenuStrip BuildContextMenu()
        {
            var m = new ContextMenuStrip();
            var download = m.Items.Add(L.T("Save to PC…", "Зберегти на ПК…"), null, (s, e) => DownloadSelected());
            var open = m.Items.Add(L.T("Open / edit", "Відкрити / редагувати"), null, (s, e) => OpenSelected());
            var rename = m.Items.Add(L.T("Rename\tF2", "Перейменувати\tF2"), null, (s, e) => _list.SelectedItems.Cast<ListViewItem>().FirstOrDefault()?.BeginEdit());
            var delete = m.Items.Add(L.T("Delete\tDel", "Видалити\tDel"), null, (s, e) => DeleteSelected());
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add(L.T("New folder…", "Нова папка…"), null, (s, e) => NewFolder());
            m.Items.Add(L.T("Copy path", "Копіювати шлях"), null, (s, e) =>
            {
                string p = SelectedFiles().FirstOrDefault()?.FullName ?? _cwd;
                Util.TryDo(() => Clipboard.SetText(p));
            });
            var chmod = m.Items.Add(L.T("Change permissions…", "Змінити права…"), null, (s, e) => ChangeMode());
            var copyTo = new ToolStripMenuItem(L.T("Copy to…", "Копіювати в…"));
            m.Items.Insert(1, copyTo);
            m.Opening += (s, e) =>
            {
                var sel = SelectedFiles();
                bool any = sel.Count > 0 && _sftp != null;
                download.Enabled = delete.Enabled = any;
                copyTo.DropDownItems.Clear();
                foreach (var (title, panel) in _owner.SftpTargets(this))
                    copyTo.DropDownItems.Add($"{title}  →  {panel.CurrentDir}", null, (o, a) => panel.CopyFrom(this, sel));
                copyTo.Enabled = any && copyTo.DropDownItems.Count > 0;
                copyTo.ToolTipText = copyTo.DropDownItems.Count > 0 ? "" : L.T("No other tabs with a connected SFTP", "Немає інших вкладок з підключеним SFTP");
                rename.Enabled = chmod.Enabled = sel.Count == 1 && _sftp != null;
                open.Enabled = sel.Count == 1 && _sftp != null && !sel[0].IsDirectory;
            };
            return m;
        }

        void ListKeyDown(object? sender, KeyEventArgs e)
        {
            switch (e.KeyCode)
            {
                case Keys.F2: _list.SelectedItems.Cast<ListViewItem>().FirstOrDefault()?.BeginEdit(); break;
                case Keys.Delete: DeleteSelected(); break;
                case Keys.F5: _ = NavigateAsync(_cwd); break;
                case Keys.Back: _ = NavigateAsync(SafePath.RemoteParent(_cwd)); break;
                default: return;
            }
            e.Handled = true;
        }

        async Task RunAsync(string status, Action<SftpClient> action)
        {
            var c = _sftp;
            if (c == null) return;
            _status.Text = status;
            try
            {
                await Task.Run(() => action(c));
                _status.Text = L.T("Done.", "Готово.");
            }
            catch (Exception ex) when (SftpUtil.IsSftpError(ex))
            {
                _status.Text = L.T("Error: ", "Помилка: ") + ex.Message;
                if (!c.IsConnected) OnLost();
            }
            await NavigateAsync(_cwd);
        }

        void OpenSelected()
        {
            var f = SelectedFiles().FirstOrDefault();
            if (f == null || _sftp == null) return;
            if (f.IsDirectory || f.IsSymbolicLink)
            {
                _ = NavigateAsync(f.FullName);
                return;
            }
            string dir = Path.Combine(_tempDir, (++_tempCounter).ToString());
            Directory.CreateDirectory(dir);
            string remote = f.FullName;
            _queue.EnqueueDownload(new[] { f }, dir, local =>
            {
                try
                {
                    Process.Start(new ProcessStartInfo(local) { UseShellExecute = true });
                    WatchForUpload(local, remote);
                }
                catch (Win32Exception ex)
                {
                    _status.Text = L.T("Could not open: ", "Не вдалося відкрити: ") + ex.Message;
                }
            });
            _cancel.Visible = true;
        }

        void WatchForUpload(string local, string remote)
        {
            var w = new FileSystemWatcher(Path.GetDirectoryName(local)!, Path.GetFileName(local))
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName,
                SynchronizingObject = this,
            };
            DateTime handled = File.GetLastWriteTimeUtc(local);
            bool asking = false;
            void Changed(object s, FileSystemEventArgs e)
            {
                if (asking || !File.Exists(local)) return;
                var t = File.GetLastWriteTimeUtc(local);
                if (t == handled) return;
                asking = true;
                try
                {
                    if (_sftp != null && MessageBox.Show(_owner, L.T($"File \"{Path.GetFileName(local)}\" has changed.\nUpload it to the server ({remote})?", $"Файл «{Path.GetFileName(local)}» змінено.\nЗавантажити його на сервер ({remote})?"),
                            "KeepassTerminal", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                    {
                        _queue.EnqueueUploadFile(local, remote);
                        _cancel.Visible = true;
                    }
                }
                finally
                {
                    handled = File.GetLastWriteTimeUtc(local);
                    asking = false;
                }
            }
            w.Changed += Changed;
            w.Created += Changed;
            w.Renamed += Changed;
            w.EnableRaisingEvents = true;
            _watchers.Add(w);
        }

        void UploadDialog()
        {
            if (_sftp == null) return;
            using var dlg = new OpenFileDialog { Multiselect = true, Title = L.T($"Upload to {_cwd}", $"Завантажити в {_cwd}") };
            if (dlg.ShowDialog(_owner) != DialogResult.OK) return;
            _queue.EnqueueUpload(dlg.FileNames, _cwd);
            _cancel.Visible = true;
        }

        void DownloadSelected()
        {
            var files = SelectedFiles();
            if (files.Count == 0 || _sftp == null) return;
            using var dlg = new FolderBrowserDialog { Description = L.T("Where to save the files", "Куди зберегти файли") };
            if (dlg.ShowDialog(_owner) != DialogResult.OK) return;
            _queue.EnqueueDownload(files, dlg.SelectedPath);
            _cancel.Visible = true;
        }

        void NewFolder()
        {
            if (_sftp == null) return;
            string? name = Util.Ask(_owner, L.T("New folder", "Нова папка"), L.T($"Name of the new folder in {_cwd}:", $"Назва нової папки в {_cwd}:"));
            if (name == null) return;
            if (name.Contains("/") || SftpUtil.IsDots(name)) { _status.Text = L.T("Invalid name.", "Недопустима назва."); return; }
            _ = RunAsync(L.T("Creating folder…", "Створення папки…"), c => c.CreateDirectory(SafePath.RemoteJoin(_cwd, name)));
        }

        void AfterRename(object? sender, LabelEditEventArgs e)
        {
            e.CancelEdit = true; // the list is reloaded from the server after the rename
            if (e.Label == null || !(_list.Items[e.Item].Tag is ISftpFile f)) return;
            string name = e.Label.Trim();
            if (name.Length == 0 || name == f.Name) return;
            if (name.Contains("/") || SftpUtil.IsDots(name)) { _status.Text = L.T("Invalid name.", "Недопустима назва."); return; }
            string target = SafePath.RemoteJoin(SafePath.RemoteParent(f.FullName), name);
            _ = RunAsync(L.T("Renaming…", "Перейменування…"), c => c.RenameFile(f.FullName, target));
        }

        void DeleteSelected()
        {
            var files = SelectedFiles();
            if (files.Count == 0 || _sftp == null) return;
            string msg = files.Count == 1 ? L.T($"Delete \"{files[0].Name}\"?", $"Видалити «{files[0].Name}»?") : L.T($"Delete {files.Count} selected items?", $"Видалити вибрані об'єкти ({files.Count})?");
            if (files.Any(f => f.IsDirectory)) msg += L.T("\n\nFolders will be deleted WITH ALL THEIR CONTENTS. This cannot be undone.", "\n\nПапки буде видалено РАЗОМ З УСІМ ВМІСТОМ. Відновити їх неможливо.");
            if (MessageBox.Show(_owner, msg, "KeepassTerminal", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                return;
            _ = RunAsync(L.T("Deleting…", "Видалення…"), c => { foreach (var f in files) DeleteRecursive(c, f); });
        }

        static void DeleteRecursive(SftpClient c, ISftpFile f)
        {
            if (f.IsDirectory && !f.IsSymbolicLink)
            {
                foreach (var child in c.ListDirectory(f.FullName))
                    if (!SftpUtil.IsDots(child.Name)) DeleteRecursive(c, child);
                c.DeleteDirectory(f.FullName);
            }
            else c.DeleteFile(f.FullName);
        }

        void ChangeMode()
        {
            var f = SelectedFiles().FirstOrDefault();
            if (f == null || _sftp == null) return;
            string current = Convert.ToString(SftpUtil.Mode(f), 8).PadLeft(3, '0');
            string? input = Util.Ask(_owner, L.T("Permissions", "Права доступу"), L.T($"Permissions for \"{f.Name}\" (octal, e.g. 644 or 755):", $"Права для «{f.Name}» (вісімкове число, напр. 644 або 755):"), current);
            if (input == null) return;
            if (!Regex.IsMatch(input.Trim(), "^[0-7]{3,4}$")) { _status.Text = L.T("Permissions must be an octal number, e.g. 644.", "Права мають бути вісімковим числом, напр. 644."); return; }
            short mode = Convert.ToInt16(input.Trim(), 8);
            _ = RunAsync(L.T("Changing permissions…", "Зміна прав…"), c => c.ChangePermissions(f.FullName, mode));
        }

        // ---------- drag and drop from Explorer ----------

        static SftpDrag? RemoteDrag(DragEventArgs e) =>
            e.Data != null && e.Data.GetDataPresent(SftpDrag.Format) ? e.Data.GetData(SftpDrag.Format) as SftpDrag : null;

        void OnDragOver(object? sender, DragEventArgs e)
        {
            var remote = RemoteDrag(e);
            bool ok = _sftp != null && e.Data != null
                      && (e.Data.GetDataPresent(DataFormats.FileDrop) || (remote != null && remote.Source != this && remote.Source.IsConnected));
            e.Effect = ok ? DragDropEffects.Copy : DragDropEffects.None;
            if (!ok)
            {
                SetDropTarget(null);
                return;
            }
            var hit = _list.GetItemAt(_list.PointToClient(new Point(e.X, e.Y)).X, _list.PointToClient(new Point(e.X, e.Y)).Y);
            SetDropTarget(hit?.Tag is ISftpFile { IsDirectory: true } ? hit : null);
        }

        void OnDragDrop(object? sender, DragEventArgs e)
        {
            var target = _dropTarget;
            SetDropTarget(null);
            if (_sftp == null) return;
            string dir = target?.Tag is ISftpFile d ? d.FullName : _cwd;
            // Only queue here: no file I/O in the drop handler, so neither KeePass nor Explorer blocks.
            var remote = RemoteDrag(e);
            if (remote != null)
            {
                if (remote.Source != this) CopyFrom(remote.Source, remote.Files, dir);
                return;
            }
            if (!(e.Data?.GetData(DataFormats.FileDrop) is string[] files) || files.Length == 0) return;
            _queue.EnqueueUpload(files, dir);
            _cancel.Visible = true;
        }

        void SetDropTarget(ListViewItem? item)
        {
            if (item == _dropTarget) return;
            if (_dropTarget != null && _dropTarget.ListView != null) _dropTarget.BackColor = _list.BackColor;
            _dropTarget = item;
            if (item != null) item.BackColor = Theme.Accent;
        }

        // ---------- cleanup ----------

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _queue.Cancel();
                foreach (var w in _watchers) w.Dispose();
                _watchers.Clear();
                Disconnect();
                // Files still open in an editor stay behind; everything else goes.
                Util.TryDo(() => Directory.Delete(_tempDir, true));
            }
            base.Dispose(disposing);
        }
    }
}
