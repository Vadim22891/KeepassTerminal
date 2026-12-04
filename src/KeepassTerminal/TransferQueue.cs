using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Renci.SshNet;
using Renci.SshNet.Common;
using Renci.SshNet.Sftp;

namespace KeepassTerminal
{
    internal static class SftpUtil
    {
        public static bool IsDots(string name) => name == "." || name == "..";

        public static string Perms(ISftpFile f) =>
            (f.IsDirectory ? "d" : f.IsSymbolicLink ? "l" : "-")
            + Rwx(f.OwnerCanRead, f.OwnerCanWrite, f.OwnerCanExecute)
            + Rwx(f.GroupCanRead, f.GroupCanWrite, f.GroupCanExecute)
            + Rwx(f.OthersCanRead, f.OthersCanWrite, f.OthersCanExecute);

        public static short Mode(ISftpFile f) => (short)(
            (Bits(f.OwnerCanRead, f.OwnerCanWrite, f.OwnerCanExecute) << 6)
            | (Bits(f.GroupCanRead, f.GroupCanWrite, f.GroupCanExecute) << 3)
            | Bits(f.OthersCanRead, f.OthersCanWrite, f.OthersCanExecute));

        static string Rwx(bool r, bool w, bool x) => (r ? "r" : "-") + (w ? "w" : "-") + (x ? "x" : "-");
        static int Bits(bool r, bool w, bool x) => (r ? 4 : 0) | (w ? 2 : 0) | (x ? 1 : 0);

        public static ISftpFile? TryGet(SftpClient c, string path)
        {
            try { return c.Get(path); }
            catch (SftpPathNotFoundException) { return null; }
        }

        public static bool IsSftpError(Exception e) =>
            e is SshException || e is IOException || e is ObjectDisposedException || e is InvalidOperationException
            || e is System.Net.Sockets.SocketException || e is TimeoutException || e is UnauthorizedAccessException;
    }

    /// <summary>Counts bytes and aborts the transfer when cancelled.</summary>
    internal sealed class ProgressStream : Stream
    {
        readonly Stream _inner;
        readonly CancellationToken _ct;
        readonly Action<long> _onProgress;
        long _done;

        public ProgressStream(Stream inner, CancellationToken ct, Action<long> onProgress)
        {
            _inner = inner;
            _ct = ct;
            _onProgress = onProgress;
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            _ct.ThrowIfCancellationRequested();
            int n = _inner.Read(buffer, offset, count);
            _done += n;
            _onProgress(_done);
            return n;
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            _ct.ThrowIfCancellationRequested();
            _inner.Write(buffer, offset, count);
            _done += count;
            _onProgress(_done);
        }

        public override bool CanRead => _inner.CanRead;
        public override bool CanWrite => _inner.CanWrite;
        public override bool CanSeek => false;
        public override long Length => _inner.Length;
        public override long Position { get => _done; set => throw new NotSupportedException(); }
        public override void Flush() => _inner.Flush();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }

    /// <summary>One transfer at a time per tab. Jobs run on a worker thread; events are raised on the UI thread.</summary>
    internal sealed class TransferQueue
    {
        const string PartSuffix = ".ktpart";

        readonly TerminalForm _ui;
        readonly object _lock = new object();
        readonly Queue<Action<SftpClient, CancellationToken>> _jobs = new Queue<Action<SftpClient, CancellationToken>>();
        CancellationTokenSource _cts = new CancellationTokenSource();
        bool _running, _replaceAll;
        int _errors;

        public TransferQueue(TerminalForm ui) => _ui = ui;

        public SftpClient? Client { get; set; }
        public event Action<string>? Status;
        public event Action<string, long, long, double>? Progress;
        public event Action<string>? Finished;
        public event Action? Lost;

        public int Pending { get { lock (_lock) return _jobs.Count + (_running ? 1 : 0); } }

        public void EnqueueUpload(IReadOnlyList<string> localPaths, string remoteDir) => Enqueue((c, ct) =>
        {
            foreach (var p in localPaths)
            {
                ct.ThrowIfCancellationRequested();
                UploadPath(c, p, remoteDir, ct);
            }
        });

        public void EnqueueUploadFile(string local, string remotePath) =>
            Enqueue((c, ct) => RunFile(c, remotePath, ct, () => Upload(c, local, remotePath, true, ct)));

        public void EnqueueDownload(IReadOnlyList<ISftpFile> files, string localDir, Action<string>? onFileDone = null) => Enqueue((c, ct) =>
        {
            foreach (var f in files)
            {
                ct.ThrowIfCancellationRequested();
                DownloadPath(c, f, localDir, true, onFileDone, ct);
            }
        });

        /// <summary>Server-to-server copy into remoteDir on this queue's client; data streams through this PC, no temp file.</summary>
        public void EnqueueCopy(SftpClient source, IReadOnlyList<ISftpFile> files, string remoteDir) => Enqueue((c, ct) =>
        {
            foreach (var f in files)
            {
                ct.ThrowIfCancellationRequested();
                CopyPath(source, c, f, remoteDir, true, ct);
            }
        });

        public void Cancel()
        {
            lock (_lock)
            {
                _jobs.Clear();
                _cts.Cancel();
            }
        }

        void Enqueue(Action<SftpClient, CancellationToken> job)
        {
            lock (_lock)
            {
                _jobs.Enqueue(job);
                if (_running) return;
                _running = true;
                _errors = 0;
            }
            Task.Run(Worker);
        }

        void Worker()
        {
            bool cancelled = false;
            while (true)
            {
                Action<SftpClient, CancellationToken> job;
                CancellationToken ct;
                lock (_lock)
                {
                    if (_jobs.Count == 0)
                    {
                        _running = false;
                        _replaceAll = false;
                        break;
                    }
                    if (_cts.IsCancellationRequested) _cts = new CancellationTokenSource();
                    job = _jobs.Dequeue();
                    ct = _cts.Token;
                }
                var c = Client;
                try
                {
                    if (c == null || !c.IsConnected) throw new SshConnectionException(L.T("SFTP is not connected.", "SFTP не підключено."));
                    job(c, ct);
                }
                catch (Exception) when (ct.IsCancellationRequested)
                {
                    cancelled = true;
                }
                catch (Exception ex)
                {
                    _errors++;
                    if (c == null || !c.IsConnected)
                    {
                        lock (_lock) _jobs.Clear();
                        Post(() => { Status?.Invoke(L.T("Connection lost: ", "З'єднання втрачено: ") + ex.Message); Lost?.Invoke(); });
                    }
                    else Post(() => Status?.Invoke(L.T("Error: ", "Помилка: ") + ex.Message));
                }
            }
            int errors = _errors;
            Post(() => Finished?.Invoke(cancelled ? L.T("Cancelled.", "Скасовано.") : errors == 0 ? L.T("Done.", "Готово.") : L.T($"Done, {errors} error(s) (see above).", $"Готово, помилок: {errors} (див. вище).")));
        }

        void Post(Action a) => _ui.BeginInvokeSafe(a);

        /// <summary>Runs one file transfer; a failure is reported and the batch goes on, unless cancelled or disconnected.</summary>
        bool RunFile(SftpClient c, string name, CancellationToken ct, Action transfer)
        {
            try
            {
                transfer();
                return true;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested && c.IsConnected)
            {
                _errors++;
                Post(() => Status?.Invoke(L.T($"Error \"{name}\": {ex.Message}", $"Помилка «{name}»: {ex.Message}")));
                return false;
            }
        }

        bool Confirm(string name)
        {
            if (_replaceAll) return true;
            var choice = (ConflictChoice)_ui.Invoke(new Func<ConflictChoice>(() => ConflictDialog.Ask(_ui, name)));
            switch (choice)
            {
                case ConflictChoice.Replace: return true;
                case ConflictChoice.ReplaceAll: _replaceAll = true; return true;
                case ConflictChoice.Skip: return false;
                default:
                    Cancel();
                    throw new OperationCanceledException();
            }
        }

        Action<long> Reporter(string name, long total)
        {
            var sw = Stopwatch.StartNew();
            long lastMs = -1000;
            return done =>
            {
                long ms = sw.ElapsedMilliseconds;
                if (ms - lastMs < 200 && done < total) return;
                lastMs = ms;
                double speed = done / Math.Max(0.001, sw.Elapsed.TotalSeconds);
                Post(() => Progress?.Invoke(name, done, total, speed));
            };
        }

        void Note(string text) => Post(() => Status?.Invoke(text));

        // ---------- upload ----------

        void UploadPath(SftpClient c, string local, string remoteDir, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            string name = Path.GetFileName(local.TrimEnd('\\'));
            if (name.Length == 0) { Note(L.T($"Skipped: {local}", $"Пропущено: {local}")); return; }
            string remote = SafePath.RemoteJoin(remoteDir, name);
            var attr = File.GetAttributes(local);
            if ((attr & FileAttributes.Directory) != 0)
            {
                if ((attr & FileAttributes.ReparsePoint) != 0) { Note(L.T($"Skipped link/junction: {local}", $"Пропущено посилання/junction: {local}")); return; }
                if (SftpUtil.TryGet(c, remote) == null) c.CreateDirectory(remote);
                foreach (var child in Directory.EnumerateFileSystemEntries(local))
                    UploadPath(c, child, remote, ct);
            }
            else RunFile(c, name, ct, () => Upload(c, local, remote, false, ct));
        }

        void Upload(SftpClient c, string local, string remote, bool overwrite, CancellationToken ct) =>
            PutStream(c, () => new FileStream(local, FileMode.Open, FileAccess.Read, FileShare.ReadWrite),
                new FileInfo(local).Length, Path.GetFileName(local), remote, overwrite, ct);

        /// <summary>Writes to remote.ktpart, then renames over the target so a failed transfer never destroys the original.</summary>
        void PutStream(SftpClient c, Func<Stream> open, long length, string displayName, string remote, bool overwrite, CancellationToken ct)
        {
            var existing = SftpUtil.TryGet(c, remote);
            if (existing != null && !overwrite && !Confirm(remote)) return;
            string part = remote + PartSuffix;
            bool originalDeleted = false;
            try
            {
                using (var src = open())
                using (var ps = new ProgressStream(src, ct, Reporter(displayName, length)))
                    c.UploadFile(ps, part, true);
                try
                {
                    c.RenameFile(part, remote, true); // posix-rename atomically replaces the target
                }
                catch (Exception ex) when (ex is NotSupportedException || ex is SshException)
                {
                    if (existing != null)
                    {
                        c.DeleteFile(remote);
                        originalDeleted = true;
                    }
                    c.RenameFile(part, remote);
                }
                if (existing != null && !existing.IsDirectory) c.ChangePermissions(remote, SftpUtil.Mode(existing));
            }
            catch
            {
                // Once the original is gone the .ktpart is the only copy: keep it.
                if (!originalDeleted) Util.TryDo(() => c.DeleteFile(part));
                throw;
            }
        }

        // ---------- server to server ----------

        void CopyPath(SftpClient src, SftpClient dst, ISftpFile f, string remoteDir, bool topLevel, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (!src.IsConnected) throw new SshConnectionException(L.T("The source SFTP is disconnected.", "SFTP-джерело відключено."));
            if (SftpUtil.IsDots(f.Name)) return;
            string target = SafePath.RemoteJoin(remoteDir, f.Name);
            if (f.IsSymbolicLink && !topLevel) { Note(L.T($"Skipped symbolic link: {f.FullName}", $"Пропущено символьне посилання: {f.FullName}")); return; }
            if (f.IsDirectory)
            {
                bool sameServer = src.ConnectionInfo.Host == dst.ConnectionInfo.Host && src.ConnectionInfo.Port == dst.ConnectionInfo.Port;
                if (sameServer && SafePath.IsSameOrInside(target, f.FullName))
                    throw new InvalidOperationException(L.T($"Cannot copy folder \"{f.FullName}\" into itself.", $"Не можна копіювати папку «{f.FullName}» саму в себе."));
                if (SftpUtil.TryGet(dst, target) == null) dst.CreateDirectory(target);
                foreach (var child in src.ListDirectory(f.FullName))
                    CopyPath(src, dst, child, target, false, ct);
            }
            else RunFile(dst, f.Name, ct, () => PutStream(dst, () => src.OpenRead(f.FullName), f.Length, f.Name, target, false, ct));
        }

        // ---------- download ----------

        void DownloadPath(SftpClient c, ISftpFile f, string localDir, bool topLevel, Action<string>? onFileDone, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            string? name = SafePath.SanitizeName(f.Name);
            if (name == null) { Note(L.T($"Skipped name \"{f.Name}\"", $"Пропущено ім'я «{f.Name}»")); return; }
            string local = SafePath.CombineInside(localDir, name);
            if (f.IsSymbolicLink && !topLevel) { Note(L.T($"Skipped symbolic link: {f.FullName}", $"Пропущено символьне посилання: {f.FullName}")); return; }
            if (f.IsDirectory)
            {
                Directory.CreateDirectory(local);
                foreach (var child in c.ListDirectory(f.FullName))
                    if (!SftpUtil.IsDots(child.Name)) DownloadPath(c, child, local, false, null, ct);
            }
            else if (RunFile(c, f.Name, ct, () => Download(c, f, local, ct)) && onFileDone != null)
                Post(() => onFileDone(local));
        }

        /// <summary>Downloads to local.ktpart, then moves it over the target.</summary>
        void Download(SftpClient c, ISftpFile f, string local, CancellationToken ct)
        {
            if (File.Exists(local) && !Confirm(local)) return;
            string part = local + PartSuffix;
            try
            {
                using (var fs = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None))
                using (var ps = new ProgressStream(fs, ct, Reporter(f.Name, f.Length)))
                    c.DownloadFile(f.FullName, ps);
                if (File.Exists(local)) File.Delete(local);
                File.Move(part, local);
            }
            catch
            {
                Util.TryDo(() => File.Delete(part));
                throw;
            }
        }
    }
}
