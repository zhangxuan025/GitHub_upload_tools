using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace PortableGitHub
{
    internal static class DesktopDrawing
    {
        internal static GraphicsPath Rounded(Rectangle bounds, int radius)
        {
            var path = new GraphicsPath();
            int diameter = Math.Min(radius * 2, Math.Min(bounds.Width, bounds.Height));
            if (diameter < 2) { path.AddRectangle(bounds); return path; }
            path.AddArc(bounds.Left, bounds.Top, diameter, diameter, 180, 90);
            path.AddArc(bounds.Right - diameter, bounds.Top, diameter, diameter, 270, 90);
            path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
            path.AddArc(bounds.Left, bounds.Bottom - diameter, diameter, diameter, 90, 90);
            path.CloseFigure();
            return path;
        }

        internal static void Surface(Graphics graphics, Rectangle bounds, int radius, Color fill, Color stroke)
        {
            if (bounds.Width < 2 || bounds.Height < 2) return;
            SmoothingMode previous = graphics.SmoothingMode;
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var path = Rounded(bounds, radius))
            using (var brush = new SolidBrush(fill))
            using (var pen = new Pen(stroke))
            {
                graphics.FillPath(brush, path);
                if (!stroke.IsEmpty) graphics.DrawPath(pen, path);
            }
            graphics.SmoothingMode = previous;
        }
    }

    internal sealed class WorkspaceButton : Button
    {
        public Color FocusColor { get; set; }
        public Color DisabledText { get; set; }
        public bool Emphasized { get; set; }
        private bool over, down;

        public WorkspaceButton()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Parent == null ? SystemColors.Control : Parent.BackColor);
            Color fill = BackColor;
            if (!Enabled) fill = Color.FromArgb(244, 242, 247);
            else if (down) fill = FlatAppearance.MouseDownBackColor;
            else if (over) fill = FlatAppearance.MouseOverBackColor;
            Color edge = Enabled ? FlatAppearance.BorderColor : Color.FromArgb(226, 220, 233);
            if (Focused) edge = FocusColor;
            DesktopDrawing.Surface(e.Graphics, new Rectangle(1, 1, Width - 3, Height - 3), 9, fill, edge);
            if (Focused && Width > 12 && Height > 12)
            {
                using (var outline = DesktopDrawing.Rounded(new Rectangle(4, 4, Width - 9, Height - 9), 6))
                using (var pen = new Pen(Emphasized ? ForeColor : FocusColor)) e.Graphics.DrawPath(pen, outline);
            }
            var area = new Rectangle(Padding.Left + 3, 0, Math.Max(1, Width - Padding.Horizontal - 6), Height);
            var align = TextAlign == ContentAlignment.MiddleLeft ? TextFormatFlags.Left : TextFormatFlags.HorizontalCenter;
            TextRenderer.DrawText(e.Graphics, Text, Font, area, Enabled ? ForeColor : DisabledText,
                TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | align);
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); over = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); over = false; down = false; Invalidate(); }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); down = e.Button == MouseButtons.Left; Invalidate(); }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); down = false; Invalidate(); }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
    }

    internal sealed class WorkspaceCard : TableLayoutPanel
    {
        public Color Outline { get; set; }

        public WorkspaceCard() { SetStyle(ControlStyles.ResizeRedraw | ControlStyles.OptimizedDoubleBuffer, true); }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            e.Graphics.Clear(Parent == null ? SystemColors.Control : Parent.BackColor);
            DesktopDrawing.Surface(e.Graphics, new Rectangle(0, 0, Width - 1, Height - 1), 15, BackColor, Outline);
        }
    }

    internal sealed class InputFrame : Panel
    {
        private readonly TextBox input;
        private readonly Color border, focus, inactive;

        public InputFrame(TextBox input, Color border, Color focus, Color inactive)
        {
            this.input = input;
            this.border = border;
            this.focus = focus;
            this.inactive = inactive;
            Height = input.Multiline ? input.Height + 16 : 38;
            Padding = new Padding(12, input.Multiline ? 8 : 9, 12, 5);
            input.BorderStyle = BorderStyle.None;
            input.Dock = DockStyle.Fill;
            input.Margin = Padding.Empty;
            input.GotFocus += delegate { Invalidate(); };
            input.LostFocus += delegate { Invalidate(); };
            input.EnabledChanged += delegate { RefreshFill(); };
            Controls.Add(input);
            RefreshFill();
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        private void RefreshFill()
        {
            input.BackColor = input.Enabled && !input.ReadOnly ? Color.White : inactive;
            Invalidate();
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            e.Graphics.Clear(Parent == null ? Color.White : Parent.BackColor);
            DesktopDrawing.Surface(e.Graphics, new Rectangle(0, 0, Width - 1, Height - 1), 8,
                input.BackColor, input.Focused ? focus : border);
        }

        protected override void OnClick(EventArgs e) { base.OnClick(e); input.Focus(); }
    }
}
