using System;
using System.IO;
using System.Reflection;
using System.Windows.Forms;
using KeePass.Plugins;

namespace KeepassTerminal
{
    public sealed class KeepassTerminalExt : Plugin
    {
        internal static IPluginHost Host { get; private set; } = null!;
        internal static string PluginDir { get; } = Path.GetDirectoryName(typeof(KeepassTerminalExt).Assembly.Location)!;
        internal static string DataDir { get; } = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "KeePass", "KeepassTerminal");

        TerminalForm? _form;

        public override bool Initialize(IPluginHost host)
        {
            if (host == null) return false;
            Host = host;
            AppDomain.CurrentDomain.AssemblyResolve += ResolveDependency;
            return true;
        }

        public override void Terminate()
        {
            if (_form != null && !_form.IsDisposed) _form.CloseWithoutPrompt();
            _form = null;
            AppDomain.CurrentDomain.AssemblyResolve -= ResolveDependency;
        }

        public override ToolStripMenuItem? GetMenuItem(PluginMenuType t)
        {
            switch (t)
            {
                case PluginMenuType.Main:
                    var main = new ToolStripMenuItem(L.T("Terminal", "Термінал"));
                    main.Click += (s, e) => ShowForm();
                    return main;
                case PluginMenuType.Entry:
                    var entry = new ToolStripMenuItem(L.T("Connect via SSH", "Підключитися по SSH"));
                    entry.Click += (s, e) => ConnectSelectedEntry();
                    return entry;
                default:
                    return null;
            }
        }

        TerminalForm ShowForm()
        {
            if (_form == null || _form.IsDisposed)
            {
                _form = new TerminalForm();
                _form.Show(Host.MainWindow);
            }
            if (_form.WindowState == FormWindowState.Minimized) _form.WindowState = FormWindowState.Normal;
            _form.Activate();
            return _form;
        }

        void ConnectSelectedEntry()
        {
            var entry = Host.MainWindow.GetSelectedEntry(true);
            if (entry == null) return;
            ShowForm().ConnectEntry(entry);
        }

        static Assembly? ResolveDependency(object? sender, ResolveEventArgs e)
        {
            // KeePass.exe.config has no binding redirects for our dependencies: load them from the plugin folder by simple name.
            string path = Path.Combine(PluginDir, new AssemblyName(e.Name).Name + ".dll");
            return File.Exists(path) ? Assembly.LoadFrom(path) : null;
        }
    }
}
