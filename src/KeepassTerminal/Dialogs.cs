using System.Drawing;
using System.Windows.Forms;

namespace KeepassTerminal
{
    internal enum ConflictChoice { Replace, Skip, ReplaceAll, Cancel }

    internal static class ConflictDialog
    {
        public static ConflictChoice Ask(IWin32Window owner, string name)
        {
            var result = ConflictChoice.Cancel;
            using var f = new Form
            {
                Text = L.T("File already exists", "Файл уже існує"),
                FormBorderStyle = FormBorderStyle.FixedDialog,
                StartPosition = FormStartPosition.CenterParent,
                ClientSize = new Size(520, 130),
                MinimizeBox = false,
                MaximizeBox = false,
                ShowInTaskbar = false,
            };
            var label = new Label { Text = L.T($"\"{name}\" already exists. Replace it?", $"«{name}» уже існує. Замінити?"), Dock = DockStyle.Fill, Padding = new Padding(10), AutoEllipsis = true };
            var flow = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 44, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(6) };
            void Add(string text, ConflictChoice choice)
            {
                var b = new Button { Text = text, AutoSize = true };
                b.Click += (s, e) => { result = choice; f.Close(); };
                flow.Controls.Add(b);
            }
            Add(L.T("Cancel", "Скасувати"), ConflictChoice.Cancel);
            Add(L.T("Replace all", "Замінити все"), ConflictChoice.ReplaceAll);
            Add(L.T("Skip", "Пропустити"), ConflictChoice.Skip);
            Add(L.T("Replace", "Замінити"), ConflictChoice.Replace);
            f.Controls.Add(label);
            f.Controls.Add(flow);
            f.ShowDialog(owner);
            return result;
        }
    }
}
