using System.Drawing.Drawing2D;

namespace Soundflower.UI
{
    internal sealed class DeviceMenuRenderer : ToolStripProfessionalRenderer
    {
        public static readonly object HeaderTag = new();

        // Single process-wide shared GDI+ brushes & pens (avoids creating/disposing on every menu item repaint)
        private static readonly SolidBrush BgBrush = new(Color.FromArgb(24, 27, 34));
        private static readonly Pen BorderPen = new(Theme.BorderSubtle, 1f);
        private static readonly SolidBrush HeaderBrush = new(Theme.HeaderBg);
        private static readonly SolidBrush HoverBrush = new(Theme.SurfaceHoverBg);
        private static readonly SolidBrush DotGlowBrush = new(Color.FromArgb(65, Theme.AccentTeal));
        private static readonly SolidBrush DotBrush = new(Theme.AccentTeal);
        private static readonly Pen DividerPen = new(Theme.Divider, 1f);

        public DeviceMenuRenderer() : base(new DarkMenuColorTable())
        {
            RoundedEdges = true;
        }

        private static bool IsHeaderItem(ToolStripItem item) => ReferenceEquals(item.Tag, HeaderTag);

        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
        {
            e.Graphics.FillRectangle(BgBrush, e.AffectedBounds);
        }

        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            e.Graphics.DrawRectangle(BorderPen, 0, 0, e.AffectedBounds.Width - 1, e.AffectedBounds.Height - 1);
        }

        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            if (IsHeaderItem(e.Item))
            {
                e.Graphics.FillRectangle(HeaderBrush, 1, 0, Math.Max(0, e.Item.Width - 2), e.Item.Height);
                return;
            }

            var rect = new RectangleF(4, 2, e.Item.Width - 8, e.Item.Height - 4);
            if (e.Item.Selected && e.Item.Enabled)
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using var path = Theme.CreateRoundedRect(rect, 5f);
                e.Graphics.FillPath(HoverBrush, path);
            }
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            if (IsHeaderItem(e.Item))
            {
                var headerRect = new Rectangle(12, 0, Math.Max(0, e.Item.Width - 24), e.Item.Height);
                TextRenderer.DrawText(
                    e.Graphics,
                    e.Text?.ToUpperInvariant(),
                    e.TextFont,
                    headerRect,
                    Theme.AccentTeal,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
                return;
            }

            bool isChecked = e.Item is ToolStripMenuItem mi && mi.Checked;
            e.TextColor = !e.Item.Enabled
                ? Theme.TextMuted
                : isChecked ? Theme.TextPrimary : Color.FromArgb(196, 204, 218);

            base.OnRenderItemText(e);
        }

        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            float cx = e.ImageRectangle.X + e.ImageRectangle.Width * 0.5f;
            float cy = e.ImageRectangle.Y + e.ImageRectangle.Height * 0.5f;
            float r = 3.5f;

            e.Graphics.FillEllipse(DotGlowBrush, cx - r - 2.5f, cy - r - 2.5f, (r + 2.5f) * 2f, (r + 2.5f) * 2f);
            e.Graphics.FillEllipse(DotBrush, cx - r, cy - r, r * 2f, r * 2f);
        }

        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            int y = e.Item.Height / 2;
            e.Graphics.DrawLine(DividerPen, 10, y, e.Item.Width - 10, y);
        }

        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
        {
            if (e.Item != null)
            {
                e.ArrowColor = !e.Item.Enabled
                    ? Theme.TextMuted
                    : e.Item.Selected ? Theme.AccentTeal : Color.FromArgb(168, 178, 196);
            }
            base.OnRenderArrow(e);
        }

        private sealed class DarkMenuColorTable : ProfessionalColorTable
        {
            public override Color ToolStripDropDownBackground => Color.FromArgb(24, 27, 34);
            public override Color ImageMarginGradientBegin => Color.FromArgb(24, 27, 34);
            public override Color ImageMarginGradientMiddle => Color.FromArgb(24, 27, 34);
            public override Color ImageMarginGradientEnd => Color.FromArgb(24, 27, 34);
            public override Color MenuBorder => Theme.BorderSubtle;
            public override Color MenuItemBorder => Color.Transparent;
            public override Color MenuItemSelected => Theme.SurfaceHoverBg;
        }
    }
}

