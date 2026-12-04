using System;
using System.IO;
using System.Linq;
using Xunit;

namespace KeepassTerminal.Tests
{
    public class SafePathTests
    {
        static readonly string Root = Path.Combine(Path.GetTempPath(), "kt-test");

        [Theory]
        [InlineData("../x")]
        [InlineData("a/b")]
        [InlineData("evil\\..\\..\\x")]
        [InlineData("CON")]
        [InlineData("NUL.txt")]
        [InlineData("C:x")]
        [InlineData("a\u0001b\u007f")]
        [InlineData("name. . ")]
        public void Sanitized_name_is_a_single_segment_inside_target(string remote)
        {
            string? name = SafePath.SanitizeName(remote);
            Assert.NotNull(name);
            string full = SafePath.CombineInside(Root, name!);
            Assert.Equal(Path.GetFullPath(Root), Path.GetDirectoryName(full));
        }

        [Theory]
        [InlineData("")]
        [InlineData(".")]
        [InlineData("..")]
        [InlineData("...")]
        [InlineData(" ")]
        public void Dot_and_empty_names_are_skipped(string remote) => Assert.Null(SafePath.SanitizeName(remote));

        [Theory]
        [InlineData("CON", "_CON")]
        [InlineData("nul.txt", "_nul.txt")]
        [InlineData("COM1.tar.gz", "_COM1.tar.gz")]
        [InlineData("C:x", "C_x")]
        [InlineData("a/b", "a_b")]
        [InlineData("report.pdf", "report.pdf")]
        [InlineData("CONSOLE", "CONSOLE")]
        public void Names_are_rewritten(string remote, string expected) => Assert.Equal(expected, SafePath.SanitizeName(remote));

        [Fact]
        public void Long_name_is_truncated_keeping_extension()
        {
            string name = SafePath.SanitizeName(new string('a', 300) + ".txt")!;
            Assert.Equal(SafePath.MaxNameLength, name.Length);
            Assert.EndsWith(".txt", name);
        }

        [Theory]
        [InlineData(@"..\c")]
        [InlineData(@"C:\other")]
        [InlineData(".")]
        public void CombineInside_rejects_escape(string name) =>
            Assert.Throws<InvalidOperationException>(() => SafePath.CombineInside(@"C:\a\b", name));

        [Theory]
        [InlineData("/", "x", "/x")]
        [InlineData("/home/u", "x", "/home/u/x")]
        [InlineData("/home/u/", "x", "/home/u/x")]
        public void RemoteJoin(string dir, string name, string expected) => Assert.Equal(expected, SafePath.RemoteJoin(dir, name));

        [Theory]
        [InlineData("/a/b", "/a/b", true)]
        [InlineData("/a/b/c/b", "/a/b", true)]
        [InlineData("/a/b/", "/a/b", true)]
        [InlineData("/a/bc", "/a/b", false)]
        [InlineData("/x/b", "/a/b", false)]
        public void IsSameOrInside(string path, string dir, bool expected) => Assert.Equal(expected, SafePath.IsSameOrInside(path, dir));

        [Theory]
        [InlineData("/home/u", "/home")]
        [InlineData("/home", "/")]
        [InlineData("/", "/")]
        [InlineData("/a/b/", "/a")]
        public void RemoteParent(string path, string expected) => Assert.Equal(expected, SafePath.RemoteParent(path));
    }

    public class LanguageTests
    {
        [Fact]
        public void English_outside_KeePass_and_Ukrainian_when_selected()
        {
            // No KeePass.exe in the test run: detection must fall back to English, not throw.
            Assert.False(L.Uk);
            Assert.Equal("2 KB", Util.FormatSize(2048));
            try
            {
                L.Uk = true;
                Assert.Equal("Термінал", L.T("Terminal", "Термінал"));
                Assert.Equal("2 КБ", Util.FormatSize(2048));
            }
            finally { L.Uk = false; }
        }
    }

    public class SshHelpersTests
    {
        [Theory]
        [InlineData("ssh://example.com:2222", "example.com", 2222)]
        [InlineData("ssh://example.com", "example.com", 22)]
        [InlineData("  SSH://10.0.0.5:2200/  ", "10.0.0.5", 2200)]
        [InlineData("ssh://[::1]:22", "::1", 22)]
        [InlineData("192.168.88.1", "192.168.88.1", 22)]
        [InlineData(" 192.168.88.1:2222 ", "192.168.88.1", 2222)]
        [InlineData("router.lan", "router.lan", 22)]
        [InlineData("admin@192.168.88.1", "192.168.88.1", 22)]
        [InlineData("[::1]:2200", "::1", 2200)]
        public void Parses_ssh_urls(string url, string host, int port)
        {
            Assert.True(SshHelpers.TryParseUrl(url, out string h, out int p));
            Assert.Equal(host, h);
            Assert.Equal(port, p);
        }

        [Theory]
        [InlineData("https://example.com")]
        [InlineData("rdp://example.com")]
        [InlineData("192.168.88.1:abc")]
        [InlineData("")]
        [InlineData(null)]
        public void Rejects_non_ssh_urls(string? url) => Assert.False(SshHelpers.TryParseUrl(url, out _, out _));

        [Theory]
        [InlineData("Password: ", true)]
        [InlineData("user@host's password:", true)]
        [InlineData("Пароль:", true)]
        [InlineData("Verification code:", false)]
        public void Detects_password_prompts(string prompt, bool expected) => Assert.Equal(expected, SshHelpers.IsPasswordPrompt(prompt));
    }

    public class StorageTests
    {
        static string TempFile() => Path.Combine(Path.GetTempPath(), "kt-test-" + Guid.NewGuid().ToString("N"), "data.json");

        [Fact]
        public void KnownHosts_trust_survives_reload_and_detects_changes()
        {
            string path = TempFile();
            var k = new KnownHosts(path);
            Assert.Equal(KnownHosts.Result.Unknown, k.Check("h:22", "ssh-ed25519", "AAA"));
            k.Trust("h:22", "ssh-ed25519", "AAA");

            var k2 = new KnownHosts(path);
            Assert.Equal(KnownHosts.Result.Match, k2.Check("h:22", "ssh-ed25519", "AAA"));
            Assert.Equal(KnownHosts.Result.Mismatch, k2.Check("h:22", "ssh-ed25519", "BBB"));
            Assert.Equal(KnownHosts.Result.Mismatch, k2.Check("h:22", "ssh-rsa", "AAA"));
            Assert.Equal(KnownHosts.Result.Unknown, k2.Check("h:2222", "ssh-ed25519", "AAA"));
        }

        [Fact]
        public void Sessions_round_trip()
        {
            string path = TempFile();
            var s = new SessionStore(path);
            s.Sessions.Add(new SessionInfo { Name = "srv", Host = "example.com", Port = 2222, Folder = "prod", EntryUuid = new string('a', 32) });
            s.Save();
            s.Save(); // second save goes through File.Replace

            var loaded = new SessionStore(path).Sessions.Single();
            Assert.Equal(new string('a', 32), loaded.EntryUuid);
        }

        [Fact]
        public void Sessions_file_contains_only_entry_uuids()
        {
            string path = TempFile();
            var s = new SessionStore(path);
            s.Sessions.Add(new SessionInfo { Name = "srv", Host = "example.com", Port = 2222, Folder = "prod", EntryUuid = new string('a', 32), Resolved = true });
            s.Save();

            Assert.Equal("[{\"EntryUuid\":\"" + new string('a', 32) + "\"}]", File.ReadAllText(path));
        }

        [Fact]
        public void Old_files_with_names_and_hosts_load_and_are_scrubbed_on_save()
        {
            string path = TempFile();
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "[{\"Name\":\"srv\",\"Host\":\"example.com\",\"Port\":2222,\"Folder\":\"prod\",\"EntryUuid\":\"" + new string('b', 32) + "\"}]");

            var s = new SessionStore(path);
            Assert.Equal(new string('b', 32), s.Sessions.Single().EntryUuid);
            s.Save();
            Assert.DoesNotContain("example.com", File.ReadAllText(path));
        }

        [Fact]
        public void Corrupt_file_is_moved_aside_not_overwritten()
        {
            string path = TempFile();
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "{ not json");

            var s = new SessionStore(path);
            Assert.Empty(s.Sessions);
            Assert.NotNull(s.LoadError);
            Assert.False(File.Exists(path));
            string bad = Directory.GetFiles(Path.GetDirectoryName(path)!, "data.json.bad-*").Single();
            Assert.Equal("{ not json", File.ReadAllText(bad));
        }
    }
}
