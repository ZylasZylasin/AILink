using System;
using System.Drawing;
using System.Windows.Forms;

namespace AILink
{
    public static class Theme
    {
        public static readonly Color Bg = Color.FromArgb(20, 22, 26);
        public static readonly Color PanelBg = Color.FromArgb(28, 31, 36);
        public static readonly Color Card = Color.FromArgb(34, 38, 45);
        public static readonly Color Input = Color.FromArgb(42, 47, 56);
        public static readonly Color Accent = Color.FromArgb(76, 141, 255);
        public static readonly Color Text = Color.FromArgb(230, 232, 235);
        public static readonly Color Muted = Color.FromArgb(139, 147, 161);
        public static readonly Color Good = Color.FromArgb(61, 220, 132);
        public static readonly Color Warn = Color.FromArgb(255, 176, 32);
        public static readonly Color Bad = Color.FromArgb(255, 92, 92);
        public static readonly Font F = new Font("Microsoft YaHei UI", 9f);
        public static readonly Font FB = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold);
        public static readonly Font FTitle = new Font("Microsoft YaHei UI", 13f, FontStyle.Bold);
        public static readonly Font FSmall = new Font("Microsoft YaHei UI", 8.5f);

        public static Label L(string text, Color? color = null, Font font = null)
        {
            return new Label { Text = text, ForeColor = color ?? Text, Font = font ?? F, AutoSize = true, BackColor = Color.Transparent };
        }

        public static Button B(string text, EventHandler onClick, Color? bg = null, Color? fg = null, int w = 0)
        {
            var b = new Button
            {
                Text = text, FlatStyle = FlatStyle.Flat, BackColor = bg ?? Card, ForeColor = fg ?? Text,
                Font = F, Cursor = Cursors.Hand, AutoSize = w == 0, Padding = new Padding(8, 3, 8, 3),
                TabStop = false
            };
            b.FlatAppearance.BorderSize = 1;
            b.FlatAppearance.BorderColor = Color.FromArgb(60, 66, 78);
            if (w > 0) { b.Width = w; b.AutoSize = false; b.Height = 30; }
            if (onClick != null) b.Click += onClick;
            return b;
        }

        public static TextBox T(string value = "", int w = 320)
        {
            return new TextBox { Text = value ?? "", Width = w, BackColor = Input, ForeColor = Text, BorderStyle = BorderStyle.FixedSingle, Font = F };
        }

        public static ComboBox C(string[] items, string selected = null, int w = 180)
        {
            var c = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = w, BackColor = Input, ForeColor = Text, Font = F, FlatStyle = FlatStyle.Flat };
            c.Items.AddRange(items);
            if (selected != null)
            {
                int i = c.Items.IndexOf(selected);
                if (i >= 0) c.SelectedIndex = i; else if (c.Items.Count > 0) c.SelectedIndex = 0;
            }
            else if (c.Items.Count > 0) c.SelectedIndex = 0;
            return c;
        }

        public static CheckBox Chk(string text, bool value)
        {
            var c = new ThemeCheckBox { Text = text, Checked = value };
            c.FitText();
            return c;
        }

        public static DataGridView G(params string[] cols)
        {
            var g = new DataGridView
            {
                Dock = DockStyle.Fill, BackgroundColor = PanelBg, BorderStyle = BorderStyle.None,
                EnableHeadersVisualStyles = false, RowHeadersVisible = false, AllowUserToAddRows = false,
                AllowUserToDeleteRows = false, ReadOnly = true, SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                MultiSelect = false, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing,
                ColumnHeadersHeight = 32, RowTemplate = { Height = 28 }, Font = F, GridColor = Color.FromArgb(48, 53, 62)
            };
            g.ColumnHeadersDefaultCellStyle.BackColor = Card;
            g.ColumnHeadersDefaultCellStyle.ForeColor = Muted;
            g.ColumnHeadersDefaultCellStyle.Font = FB;
            g.ColumnHeadersDefaultCellStyle.SelectionBackColor = Card;
            g.DefaultCellStyle.BackColor = PanelBg;
            g.DefaultCellStyle.ForeColor = Text;
            g.DefaultCellStyle.SelectionBackColor = Color.FromArgb(45, 72, 128);
            g.DefaultCellStyle.SelectionForeColor = Text;
            g.EnableHeadersVisualStyles = false;
            foreach (var c in cols) g.Columns.Add(c, c);
            return g;
        }

        public static Panel CardPanel(int w, int h)
        {
            return new Panel { Width = w, Height = h, BackColor = Card, Padding = new Padding(12) };
        }
    }
}
