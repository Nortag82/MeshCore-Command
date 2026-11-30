namespace MeshCore.Windows.Preview;

internal static class HfLinkTheme
{
    private static readonly Color Background = Color.FromArgb(11, 18, 24);
    private static readonly Color Surface = Color.FromArgb(20, 35, 46);
    private static readonly Color Border = Color.FromArgb(42, 58, 70);
    private static readonly Color Alternate = Color.FromArgb(16, 25, 33);
    private static readonly Color Foreground = Color.FromArgb(232, 242, 250);
    private static readonly Color Muted = Color.FromArgb(152, 170, 184);
    private static readonly Color Selection = Color.FromArgb(26, 75, 63);
    private static readonly Color Accent = Color.FromArgb(56, 225, 141);

    internal static void Apply(Control control)
    {
        if (SystemInformation.HighContrast) return;
        control.BackColor = Background;
        control.ForeColor = Foreground;
        switch (control)
        {
            case Button button:
                button.FlatStyle = FlatStyle.Flat;
                button.UseVisualStyleBackColor = false;
                bool primary = button is ActionButton { Primary: true };
                button.BackColor = primary ? Selection : Surface;
                button.ForeColor = primary ? Accent : Foreground;
                button.Padding = new Padding(9, 2, 9, 2);
                button.FlatAppearance.BorderColor = primary ? Accent : Border;
                button.FlatAppearance.MouseOverBackColor = primary ? Color.FromArgb(28, 90, 72) : Selection;
                break;
            case TextBoxBase text:
                text.BackColor = Surface;
                text.BorderStyle = BorderStyle.FixedSingle;
                break;
            case NumericUpDown number:
                number.BackColor = Surface;
                number.BorderStyle = BorderStyle.FixedSingle;
                break;
            case ComboBox:
                control.BackColor = Surface;
                break;
            case DataGridView grid:
                grid.BackgroundColor = Background;
                grid.GridColor = Border;
                grid.BorderStyle = BorderStyle.None;
                grid.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
                grid.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.Single;
                grid.EnableHeadersVisualStyles = false;
                grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
                grid.ColumnHeadersHeight = Math.Max(grid.ColumnHeadersHeight, grid.Font.Height + 12);
                grid.RowTemplate.Height = Math.Max(grid.RowTemplate.Height, grid.Font.Height + 9);
                grid.ColumnHeadersDefaultCellStyle.Padding = new Padding(6, 0, 0, 0);
                grid.DefaultCellStyle.Padding = new Padding(6, 0, 0, 0);
                grid.AlternatingRowsDefaultCellStyle.BackColor = Alternate;
                grid.ColumnHeadersDefaultCellStyle.BackColor = Surface;
                grid.ColumnHeadersDefaultCellStyle.ForeColor = Foreground;
                grid.DefaultCellStyle.BackColor = Background;
                grid.DefaultCellStyle.ForeColor = Foreground;
                grid.DefaultCellStyle.SelectionBackColor = Selection;
                grid.DefaultCellStyle.SelectionForeColor = Foreground;
                break;
            case TabPage page:
                page.UseVisualStyleBackColor = false;
                break;
        }
        foreach (Control child in control.Controls) Apply(child);
    }

    internal sealed class Tabs : TabControl
    {
        internal Tabs()
        {
            Padding = new Point(15, 6);
            if (SystemInformation.HighContrast) return;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            SelectedIndexChanged += (_, _) => Invalidate();
        }

        protected override void OnPaint(PaintEventArgs args)
        {
            base.OnPaint(args);
            if (SystemInformation.HighContrast) return;
            using var activeFill = new SolidBrush(Selection);
            using var idleFill = new SolidBrush(Surface);
            using var line = new Pen(Border);
            using var indicator = new SolidBrush(Accent);
            args.Graphics.Clear(Background);
            int separator = DisplayRectangle.Top - 2;
            args.Graphics.DrawLine(line, 0, separator, Width, separator);
            for (int index = 0; index < TabCount; index++)
            {
                var bounds = GetTabRect(index);
                bool active = index == SelectedIndex;
                bounds.Inflate(-1, -1);
                args.Graphics.FillRectangle(active ? activeFill : idleFill, bounds);
                TextRenderer.DrawText(args.Graphics, TabPages[index].Text, Font, bounds, active ? Accent : Muted,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                if (active)
                {
                    args.Graphics.FillRectangle(indicator, bounds.Left, bounds.Bottom - 2, bounds.Width, 2);
                    if (Focused && ShowFocusCues)
                        ControlPaint.DrawFocusRectangle(args.Graphics, Rectangle.Inflate(bounds, -3, -3), Accent, Selection);
                }
            }
        }
    }

    internal sealed class ActionButton : Button
    {
        internal bool Primary;

        protected override void OnPaint(PaintEventArgs args)
        {
            base.OnPaint(args);
            if (Enabled || SystemInformation.HighContrast) return;
            using var fill = new SolidBrush(BackColor);
            args.Graphics.FillRectangle(fill, Rectangle.Inflate(ClientRectangle, -1, -1));
            TextRenderer.DrawText(args.Graphics, Text, Font, ClientRectangle, Muted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        }
    }
}
