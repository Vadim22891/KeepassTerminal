using System;
using System.Drawing;
using System.Windows.Forms;

namespace KeepassTerminal
{
    internal static class Theme
    {
        public static readonly Color Back = Color.FromArgb(30, 30, 30);
        public static readonly Color Panel = Color.FromArgb(37, 37, 38);
        public static readonly Color Border = Color.FromArgb(60, 60, 60);
        public static readonly Color Fore = Color.FromArgb(212, 212, 212);
        public static readonly Color Accent = Color.FromArgb(9, 71, 113);
        public static readonly Color Link = Color.FromArgb(78, 201, 176);
        public static readonly Color Ok = Color.FromArgb(78, 201, 100);
        public static readonly Color Warn = Color.FromArgb(220, 180, 60);
        public static readonly Color Error = Color.FromArgb(230, 80, 80);

        public static T Strip<T>(T strip) where T : ToolStrip
        {
            strip.Renderer = new DarkRenderer();
            strip.BackColor = Panel;
            strip.ForeColor = Fore;
            strip.GripStyle = ToolStripGripStyle.Hidden;
            return strip;
        }

        /// <summary>0 = folder, 1 = file, 2 = link.</summary>
        public static ImageList FileIcons()
        {
            var il = new ImageList { ImageSize = new Size(16, 16), ColorDepth = ColorDepth.Depth32Bit };
            il.Images.Add(Icon(g => { g.FillRectangle(Brushes.Goldenrod, 1, 2, 6, 3); g.FillRectangle(Brushes.Goldenrod, 1, 4, 14, 10); }));
            il.Images.Add(Icon(g => { g.FillRectangle(Brushes.Gainsboro, 3, 1, 10, 14); g.DrawRectangle(Pens.DimGray, 3, 1, 10, 14); }));
            il.Images.Add(Icon(g => { g.FillRectangle(Brushes.MediumTurquoise, 3, 1, 10, 14); g.DrawLine(Pens.Black, 5, 11, 11, 5); }));
            return il;
        }

        static Bitmap Icon(Action<Graphics> paint)
        {
            var b = new Bitmap(16, 16);
            using (var g = Graphics.FromImage(b)) paint(g);
            return b;
        }
    }

    internal sealed class DarkRenderer : ToolStripProfessionalRenderer
    {
        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
        {
            using var b = new SolidBrush(Theme.Panel);
            e.Graphics.FillRectangle(b, e.AffectedBounds);
        }

        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e) { }

        protected override void OnRenderButtonBackground(ToolStripItemRenderEventArgs e)
        {
            if (!e.Item.Selected && !e.Item.Pressed && !(e.Item is ToolStripButton { Checked: true })) return;
            using var b = new SolidBrush(Theme.Accent);
            e.Graphics.FillRectangle(b, new Rectangle(Point.Empty, e.Item.Size));
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = Theme.Fore;
            base.OnRenderItemText(e);
        }
    }

    internal static class Util
    {
        public static void TryDo(Action a)
        {
            try { a(); }
            catch (Exception) { /* best-effort cleanup */ }
        }

        public static string FormatSize(long bytes)
        {
            string[] units = { L.T("B", "Б"), L.T("KB", "КБ"), L.T("MB", "МБ"), L.T("GB", "ГБ"), L.T("TB", "ТБ") };
            double v = bytes;
            int u = 0;
            while (v >= 1024 && u < units.Length - 1) { v /= 1024; u++; }
            return u == 0 ? $"{bytes} {units[0]}" : $"{v:0.#} {units[u]}";
        }

        public static string? Ask(IWin32Window owner, string title, string prompt, string value = "")
        {
            string s = Microsoft.VisualBasic.Interaction.InputBox(prompt, title, value);
            return s.Length == 0 ? null : s;
        }
    }
}
