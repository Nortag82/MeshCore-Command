using System.Drawing.Drawing2D;

namespace MeshCore.Windows.Preview;

internal sealed class HfWorkedCountryMap : Control
{
    private HashSet<string> _worked = new(StringComparer.Ordinal);
    private Bitmap? _map;

    internal HfWorkedCountryMap()
    {
        Name = "hfStatsCountryMap";
        AccessibleName = "World map of countries with two-way contacts";
        Dock = DockStyle.Fill;
        Margin = Padding.Empty;
        DoubleBuffered = true;
        ResizeRedraw = true;
    }

    internal void SetCountries(IEnumerable<string> names)
    {
        var worked = names.ToHashSet(StringComparer.Ordinal);
        if (_worked.SetEquals(worked)) return;
        _worked = worked;
        ResetMap();
        Invalidate();
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        ResetMap();
        base.OnSizeChanged(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (ClientSize.Width < 2 || ClientSize.Height < 2) return;
        _map ??= RenderMap();
        e.Graphics.DrawImageUnscaled(_map, 0, 0);
    }

    private Bitmap RenderMap()
    {
        var map = new Bitmap(ClientSize.Width, ClientSize.Height);
        using var canvas = Graphics.FromImage(map);
        canvas.SmoothingMode = SmoothingMode.AntiAlias;
        bool highContrast = SystemInformation.HighContrast;
        canvas.Clear(highContrast ? SystemColors.Window : Color.FromArgb(12, 24, 38));
        using var land = new SolidBrush(highContrast ? SystemColors.ControlDark : Color.FromArgb(49, 72, 85));
        using var worked = new SolidBrush(highContrast ? SystemColors.Highlight : Color.FromArgb(56, 225, 141));
        using var markerOutline = new Pen(highContrast ? SystemColors.WindowText : Color.FromArgb(12, 24, 38), 1.2f);
        float scale = Math.Min((map.Width - 8) / 360f, (map.Height - 8) / 165f);
        if (scale <= 0) return map;
        float x = map.Width / 2f, y = map.Height / 2f + 7.5f * scale;
        PointF Project(PointF point) => new(x + point.X * scale, y - point.Y * scale);

        var areas = HfCountryLookup.WorldAreas;
        foreach (var area in areas)
        {
            using var outline = new GraphicsPath();
            foreach (var ring in area.Rings)
                if (ring.Length >= 3) outline.AddPolygon(ring.Select(Project).ToArray());
            canvas.FillPath(_worked.Contains(area.Name) ? worked : land, outline);
        }
        foreach (var country in areas.Where(area => _worked.Contains(area.Name)).GroupBy(area => area.Name))
        {
            var largest = country.MaxBy(area => (area.East - area.West) * (area.North - area.South))!;
            var location = Project(new PointF((largest.West + largest.East) / 2, (largest.South + largest.North) / 2));
            var dot = new RectangleF(location.X - 3, location.Y - 3, 6, 6);
            canvas.FillEllipse(worked, dot);
            canvas.DrawEllipse(markerOutline, dot);
        }
        return map;
    }

    private void ResetMap()
    {
        _map?.Dispose();
        _map = null;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) ResetMap();
        base.Dispose(disposing);
    }
}
