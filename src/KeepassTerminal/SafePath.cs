using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace KeepassTerminal
{
    /// <summary>Remote names are untrusted: turn them into safe local names and keep every path inside its target folder.</summary>
    public static class SafePath
    {
        public const int MaxNameLength = 200;

        static readonly HashSet<string> Reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "CON", "PRN", "AUX", "NUL",
            "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
            "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
        };

        /// <summary>Safe single-segment local file name, or null when the name must be skipped ("", ".", "..").</summary>
        public static string? SanitizeName(string? remoteName)
        {
            if (string.IsNullOrEmpty(remoteName)) return null;
            var sb = new StringBuilder(remoteName!.Length);
            foreach (char c in remoteName)
                sb.Append(c < 32 || c == 127 || "<>:\"/\\|?*".IndexOf(c) >= 0 ? '_' : c);

            string name = sb.ToString().TrimEnd('.', ' ');
            if (name.Length == 0) return null;

            if (Reserved.Contains(name.Split('.')[0].TrimEnd(' '))) name = "_" + name;

            if (name.Length > MaxNameLength)
            {
                string ext = Path.GetExtension(name);
                if (ext.Length > 20) ext = "";
                name = name.Substring(0, MaxNameLength - ext.Length) + ext;
            }
            return name;
        }

        /// <summary>baseDir\name as a full path; throws if the result would leave baseDir.</summary>
        public static string CombineInside(string baseDir, string name)
        {
            string root = Path.GetFullPath(baseDir).TrimEnd('\\') + "\\";
            string full = Path.GetFullPath(Path.Combine(root, name));
            if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase) || full.Length == root.Length)
                throw new InvalidOperationException(L.T("Path leaves the target folder: ", "Шлях виходить за межі цільової теки: ") + name);
            return full;
        }

        public static string RemoteJoin(string dir, string name) => dir.EndsWith("/") ? dir + name : dir + "/" + name;

        /// <summary>True when remote path equals dir or lies below it.</summary>
        public static bool IsSameOrInside(string path, string dir)
        {
            string p = path.TrimEnd('/'), d = dir.TrimEnd('/');
            return p == d || p.StartsWith(d + "/", StringComparison.Ordinal);
        }

        public static string RemoteParent(string path)
        {
            string p = path.TrimEnd('/');
            int i = p.LastIndexOf('/');
            return i <= 0 ? "/" : p.Substring(0, i);
        }
    }

    public static class SshHelpers
    {
        /// <summary>Parses ssh://host[:port] or a bare host[:port] (ssh:// is implied). Port defaults to 22; other schemes are rejected.</summary>
        public static bool TryParseUrl(string? url, out string host, out int port)
        {
            host = "";
            port = 22;
            if (string.IsNullOrWhiteSpace(url)) return false;
            string s = url!.Trim();
            if (s.IndexOf("://", StringComparison.Ordinal) < 0) s = "ssh://" + s;
            if (!Uri.TryCreate(s, UriKind.Absolute, out var u)
                || !string.Equals(u.Scheme, "ssh", StringComparison.OrdinalIgnoreCase)
                || u.DnsSafeHost.Length == 0)
                return false;
            host = u.DnsSafeHost;
            if (u.Port > 0) port = u.Port;
            return true;
        }

        public static bool IsPasswordPrompt(string? request) =>
            request != null
            && (request.IndexOf("password", StringComparison.OrdinalIgnoreCase) >= 0
                || request.IndexOf("пароль", StringComparison.OrdinalIgnoreCase) >= 0);
    }
}
