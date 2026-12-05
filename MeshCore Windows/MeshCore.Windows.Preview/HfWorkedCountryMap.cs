using System.Drawing.Drawing2D;

namespace MeshCore.Windows.Preview;

internal sealed class HfWorkedCountryMap : Control
{
    private HashSet<string> _worked = new(StringComparer.Ordinal);
    private Bitmap? _map;
    private string? _selection;
    private (string Country, PointF Point)[] _markers = [];
    internal event Action<string>? CountrySelected;

    internal HfWorkedCountryMap()
    {
        Name = "hfStatsCountryMap";
        AccessibleName = "Select a highlighted country to show its two-way contacts";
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

    internal void SetSelection(string? country)
    {
        if (_selection == country) return;
        _selection = country;
        ResetMap();
        Invalidate();
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        if (e.Button == MouseButtons.Left) SelectAt(e.Location);
    }

    internal void SelectAt(Point point)
    {
        var (scale, x, y) = Projection();
        if (scale <= 0) return;

        // The rendered dots also give small countries a larger target.
        _map ??= RenderMap();
        string country = HfCountryLookup.CountryAt((y - point.Y) / scale, (point.X - x) / scale);
        if (!_worked.Contains(country))
        {
            var marker = _markers.Select(item => (item.Country,
                Distance: (item.Point.X - point.X) * (item.Point.X - point.X) +
                          (item.Point.Y - point.Y) * (item.Point.Y - point.Y)))
                .Where(item => item.Distance <= 36).DefaultIfEmpty().MinBy(item => item.Distance);
            country = marker.Country ?? "";
        }
        if (_worked.Contains(country)) CountrySelected?.Invoke(country);
    }

    private (float Scale, float X, float Y) Projection()
    {
        float scale = Math.Min((ClientSize.Width - 8) / 360f, (ClientSize.Height - 8) / 165f);
        return (scale, ClientSize.Width / 2f, ClientSize.Height / 2f + 7.5f * scale);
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
        using var selected = new SolidBrush(highContrast ? SystemColors.HotTrack : Color.FromArgb(255, 210, 108));
        var (scale, x, y) = Projection();
        if (scale <= 0) return map;
        var markers = new List<(string Country, PointF Point)>();
        PointF Project(PointF point) => new(x + point.X * scale, y - point.Y * scale);

        var areas = HfCountryLookup.WorldAreas;
        foreach (var area in areas)
        {
            using var outline = new GraphicsPath();
            foreach (var ring in area.Rings)
                if (ring.Length >= 3) outline.AddPolygon(ring.Select(Project).ToArray());
            canvas.FillPath(area.Name == _selection ? selected : _worked.Contains(area.Name) ? worked : land, outline);
        }
        foreach (var country in areas.Where(area => _worked.Contains(area.Name)).GroupBy(area => area.Name))
        {
            var largest = country.MaxBy(area => (area.East - area.West) * (area.North - area.South))!;
            var location = Project(new PointF((largest.West + largest.East) / 2, (largest.South + largest.North) / 2));
            var dot = new RectangleF(location.X - 3, location.Y - 3, 6, 6);
            markers.Add((country.Key, location));
            canvas.FillEllipse(country.Key == _selection ? selected : worked, dot);
            canvas.DrawEllipse(markerOutline, dot);
        }
        _markers = markers.ToArray();
        return map;
    }

    private void ResetMap()
    {
        _map?.Dispose();
        _map = null;
        _markers = [];
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) ResetMap();
        base.Dispose(disposing);
    }
}
