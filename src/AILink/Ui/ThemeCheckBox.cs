using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace AILink
{
    /// <summary>High-contrast checkbox for the dark theme: bright accent fill + white tick when checked.</summary>
    public class ThemeCheckBox : CheckBox
    {
        public ThemeCheckBox()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor | ControlStyles.ResizeRedraw, true);
            BackColor = Color.Transparent;
            ForeColor = Theme.Text;
            Font = Theme.F;
            Cursor = Cursors.Hand;
            AutoSize = false;
            Size = new Size(200, 24);
            TabStop = false;
        }

        public void FitText()
        {
            var font = Font ?? Theme.F;
            var sz = TextRenderer.MeasureText(Text ?? "", font, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
            int h = Math.Max(24, font.Height + 8);
            Size = new Size(Math.Max(28, sz.Width + 36), h);
        }

        protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); FitText(); Invalidate(); }
        protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); FitText(); Invalidate(); }
        protected override void OnCheckedChanged(EventArgs e) { base.OnCheckedChanged(e); Invalidate(); }
        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Color bg = Parent != null ? Parent.BackColor : Theme.Bg;
            if (BackColor.A > 0) bg = BackColor;
            using (var b = new SolidBrush(bg)) g.FillRectangle(b, ClientRectangle);
            int box = 18;
            int top = (Height - box) / 2;
            var rect = new Rectangle(1, top, box, box);
            if (Checked)
            {
                using (var fill = new SolidBrush(Enabled ? Theme.Accent : Color.FromArgb(80, 95, 120))) g.FillRectangle(fill, rect);
                using (var pen = new Pen(Color.White, 2.4f))
                {
                    pen.StartCap = LineCap.Round; pen.EndCap = LineCap.Round; pen.LineJoin = LineJoin.Round;
                    g.DrawLines(pen, new[] { new PointF(rect.Left + 4f, rect.Top + 9f), new PointF(rect.Left + 7.5f, rect.Top + 12.5f), new PointF(rect.Left + 13.5f, rect.Top + 5.5f) });
                }
                using (var border = new Pen(Theme.Accent)) g.DrawRectangle(border, rect);
            }
            else
            {
                using (var fill = new SolidBrush(Theme.Input)) g.FillRectangle(fill, rect);
                using (var border = new Pen(Enabled ? Color.FromArgb(150, 160, 175) : Color.FromArgb(85, 95, 110), 1.4f)) g.DrawRectangle(border, rect);
            }
            if (Focused) ControlPaint.DrawFocusRectangle(g, new Rectangle(rect.Left - 2, rect.Top - 2, rect.Width + 4, rect.Height + 4), ForeColor, bg);
            var textRect = new Rectangle(rect.Right + 8, 0, Math.Max(0, Width - rect.Right - 8), Height);
            TextRenderer.DrawText(g, Text ?? "", Font ?? Theme.F, textRect, Enabled ? ForeColor : Theme.Muted, TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        }

        /// <summary>Owner-draw a CheckedListBox with the same high-contrast state marks.</summary>
        public static void StyleList(CheckedListBox clb)
        {
            clb.DrawMode = DrawMode.OwnerDrawFixed;
            clb.ItemHeight = 26;
            clb.IntegralHeight = false;
            clb.BackColor = Theme.Input;
            clb.ForeColor = Theme.Text;
            clb.DrawItem += DrawListItem;
        }

        private static void DrawListItem(object sender, DrawItemEventArgs e)
        {
            var clb = sender as CheckedListBox;
            if (clb == null || e.Index < 0) return;
            var g = e.Graphics;
            bool selected = (e.State & DrawItemState.Selected) == DrawItemState.Selected;
            Color bg = selected ? Color.FromArgb(45, 72, 128) : Theme.Input;
            using (var b = new SolidBrush(bg)) g.FillRectangle(b, e.Bounds);
            int box = 16;
            int top = e.Bounds.Top + (e.Bounds.Height - box) / 2;
            var rect = new Rectangle(e.Bounds.Left + 4, top, box, box);
            bool chk = clb.GetItemChecked(e.Index);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (chk)
            {
                using (var fill = new SolidBrush(Theme.Accent)) g.FillRectangle(fill, rect);
                using (var pen = new Pen(Color.White, 2.2f))
                {
                    pen.StartCap = LineCap.Round; pen.EndCap = LineCap.Round; pen.LineJoin = LineJoin.Round;
                    g.DrawLines(pen, new[] { new PointF(rect.Left + 3f, rect.Top + 8f), new PointF(rect.Left + 6.5f, rect.Top + 11.5f), new PointF(rect.Left + 12f, rect.Top + 5f) });
                }
            }
            else
            {
                using (var fill = new SolidBrush(Theme.Input)) g.FillRectangle(fill, rect);
                using (var border = new Pen(Color.FromArgb(150, 160, 175), 1.4f)) g.DrawRectangle(border, rect);
            }
            var textRect = new Rectangle(rect.Right + 10, e.Bounds.Top, Math.Max(0, e.Bounds.Right - rect.Right - 12), e.Bounds.Height);
            TextRenderer.DrawText(g, clb.GetItemText(clb.Items[e.Index]), Theme.F, textRect, selected ? Color.White : Theme.Text, TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            if ((e.State & DrawItemState.Focus) == DrawItemState.Focus) e.DrawFocusRectangle();
        }
    }
}
