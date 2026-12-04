using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace KeepassTerminal
{
    /// <summary>
    /// Only EntryUuid is written to disk. Name, host, port and folder are read from the KeePass entry
    /// (title, URL, group), so sessions.json reveals nothing without the database.
    /// </summary>
    public sealed class SessionInfo
    {
        public string EntryUuid { get; set; } = "";

        [ScriptIgnore] public string Name { get; set; } = "";
        [ScriptIgnore] public string Host { get; set; } = "";
        [ScriptIgnore] public int Port { get; set; } = 22;
        [ScriptIgnore] public string Folder { get; set; } = "";
        [ScriptIgnore] public bool Resolved { get; set; }

        public string HostPort() => Host + ":" + Port;
    }

    public sealed class SessionStore
    {
        readonly string _path;
        public List<SessionInfo> Sessions { get; }
        public string? LoadError { get; }

        public SessionStore(string path)
        {
            _path = path;
            Sessions = JsonFile.Load<List<SessionInfo>>(path, out string? error) ?? new List<SessionInfo>();
            Sessions.RemoveAll(s => s == null);
            LoadError = error;
        }

        public void Save() => JsonFile.Save(_path, Sessions);
    }

    public sealed class KnownHosts
    {
        public enum Result { Unknown, Match, Mismatch }

        public sealed class Key
        {
            public string KeyType { get; set; } = "";
            public string Fingerprint { get; set; } = "";
        }

        readonly Dictionary<string, Key> _map;
        public string Path { get; }
        public string? LoadError { get; }

        public KnownHosts(string path)
        {
            Path = path;
            _map = JsonFile.Load<Dictionary<string, Key>>(path, out string? error) ?? new Dictionary<string, Key>();
            LoadError = error;
        }

        public Key? Get(string hostPort) => _map.TryGetValue(hostPort, out var k) ? k : null;

        public Result Check(string hostPort, string keyType, string fingerprint)
        {
            var k = Get(hostPort);
            if (k == null) return Result.Unknown;
            return k.KeyType == keyType && k.Fingerprint == fingerprint ? Result.Match : Result.Mismatch;
        }

        public void Trust(string hostPort, string keyType, string fingerprint)
        {
            _map[hostPort] = new Key { KeyType = keyType, Fingerprint = fingerprint };
            JsonFile.Save(Path, _map);
        }
    }

    internal static class JsonFile
    {
        /// <summary>Returns null when the file is missing. A corrupt file is moved aside (never overwritten) and reported in error.</summary>
        public static T? Load<T>(string path, out string? error) where T : class
        {
            error = null;
            if (!File.Exists(path)) return null;
            try
            {
                return new JavaScriptSerializer().Deserialize<T>(File.ReadAllText(path, Encoding.UTF8));
            }
            catch (Exception ex) when (ex is ArgumentException || ex is InvalidOperationException)
            {
                string bad = path + ".bad-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
                File.Move(path, bad);
                error = L.T($"File {path} is corrupt; it was saved as {bad}, starting empty.", $"Файл {path} пошкоджений; його збережено як {bad}, починаємо з порожнього.");
                return null;
            }
        }

        public static void Save(string path, object value)
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, new JavaScriptSerializer().Serialize(value), new UTF8Encoding(false));
            if (File.Exists(path)) File.Replace(tmp, path, null);
            else File.Move(tmp, path);
        }
    }
}
