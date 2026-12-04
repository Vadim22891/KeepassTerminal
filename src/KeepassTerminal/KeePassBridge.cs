using KeePass.Util.Spr;
using KeePassLib;
using KeePassLib.Utility;

namespace KeepassTerminal
{
    /// <summary>All reads from KeePass databases. Call on the UI thread only.</summary>
    internal static class KeePassBridge
    {
        public static (PwEntry entry, PwDatabase db)? FindEntry(string uuidHex)
        {
            if (uuidHex.Length != 32) return null;
            byte[]? bytes = MemUtil.HexStringToByteArray(uuidHex);
            if (bytes == null || bytes.Length != 16) return null;
            var uuid = new PwUuid(bytes);
            foreach (var db in KeepassTerminalExt.Host.MainWindow.DocumentManager.GetOpenDatabases())
            {
                var e = db.RootGroup.FindEntry(uuid, true);
                if (e != null) return (e, db);
            }
            return null;
        }

        /// <summary>Field value with placeholders and {REF:...} resolved.</summary>
        public static string Field(PwEntry e, PwDatabase db, string field) =>
            SprEngine.Compile(e.Strings.ReadSafe(field), new SprContext(e, db, SprCompileFlags.All));

        /// <summary>Fills name/host/port/folder from the entry (title, URL, group). False if the entry is unavailable or its URL has no SSH address.</summary>
        public static bool TryResolve(SessionInfo s, out string error)
        {
            error = "";
            s.Resolved = false;
            var found = FindEntry(s.EntryUuid);
            if (found == null)
            {
                s.Name = L.T("(entry unavailable — database locked?)", "(запис недоступний — база заблокована?)");
                s.Host = "";
                s.Folder = "";
                error = L.T("KeePass entry not found, or the database is locked/closed.", "Запис KeePass не знайдено або база заблокована/закрита.");
                return false;
            }
            var (e, db) = found.Value;
            string title = e.Strings.ReadSafe(PwDefs.TitleField);
            var group = e.ParentGroup;
            s.Folder = group != null && group != db.RootGroup ? group.Name : "";
            if (!SshHelpers.TryParseUrl(Field(e, db, PwDefs.UrlField), out string host, out int port))
            {
                s.Name = title.Length > 0 ? title : L.T("(untitled)", "(без назви)");
                s.Host = "";
                error = L.T($"The URL field of entry \"{s.Name}\" has no SSH address. Enter e.g. 192.168.88.1 or ssh://host:2222.", $"У записі «{s.Name}» поле URL не містить SSH-адреси. Вкажіть, напр., 192.168.88.1 або ssh://host:2222.");
                return false;
            }
            s.Host = host;
            s.Port = port;
            s.Name = title.Length > 0 ? title : host;
            s.Resolved = true;
            return true;
        }

        public static bool TryGetCredentials(SessionInfo s, out string user, out string password, out string error)
        {
            user = password = "";
            if (!TryResolve(s, out error)) return false;
            var (e, db) = FindEntry(s.EntryUuid)!.Value;
            user = Field(e, db, PwDefs.UserNameField);
            password = Field(e, db, PwDefs.PasswordField);
            if (user.Length == 0)
            {
                error = L.T("The KeePass entry has an empty user name.", "У записі KeePass порожній логін.");
                return false;
            }
            return true;
        }
    }
}
