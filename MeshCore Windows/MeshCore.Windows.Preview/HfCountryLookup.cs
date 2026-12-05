using System.Text.Json;
using MeshCore.Windows.Core;

namespace MeshCore.Windows.Preview;

internal static class HfCountryLookup
{
    internal sealed record Area(string Name, PointF[][] Rings, float West, float East, float South, float North);
    private static readonly Lazy<Area[]> Areas = new(LoadAreas);

    internal static IReadOnlyList<Area> WorldAreas => Areas.Value;

    internal static string ForGrid(string grid)
    {
        if (Maidenhead.Center(grid) is not { } center) return "";
        string atCenter = CountryAt(center.Latitude, center.Longitude);
        if (atCenter.Length > 0) return atCenter;

        // Coastal grids can have their centre offshore. Only use the rest of the
        // square if sampled land points agree on a single country or territory.
        double height = grid.Length switch { 4 => 1, 6 => 1d / 24, _ => 1d / 240 };
        string found = "";
        for (int row = -2; row <= 2; row++)
        for (int column = -2; column <= 2; column++)
        {
            if (row == 0 && column == 0) continue;
            string country = CountryAt(center.Latitude + row * height / 5, center.Longitude + column * 2 * height / 5);
            if (country.Length == 0) continue;
            if (found.Length > 0 && country != found) return "";
            found = country;
        }
        return found;
    }

    internal static string CountryAt(double lat, double lng) =>
        Areas.Value.FirstOrDefault(area =>
            lng >= area.West && lng <= area.East && lat >= area.South && lat <= area.North &&
            Contains(area.Rings[0], lat, lng) && !area.Rings.Skip(1).Any(hole => Contains(hole, lat, lng)))?.Name ?? "";

    private static Area[] LoadAreas()
    {
        using var stream = typeof(HfCountryLookup).Assembly.GetManifestResourceStream("HFLink.WorldCountries.json")!;
        using var data = JsonDocument.Parse(stream);
        var areas = new List<Area>();
        foreach (var feature in data.RootElement.GetProperty("features").EnumerateArray())
        {
            string name = feature.GetProperty("properties").GetProperty("name").GetString()!;
            var geometry = feature.GetProperty("geometry");
            var coordinates = geometry.GetProperty("coordinates");
            if (geometry.GetProperty("type").GetString() == "Polygon") AddPolygon(coordinates);
            else foreach (var polygon in coordinates.EnumerateArray()) AddPolygon(polygon);

            void AddPolygon(JsonElement polygon)
            {
                var rings = polygon.EnumerateArray().Select(ring => ring.EnumerateArray()
                    .Select(position => new PointF(position[0].GetSingle(), position[1].GetSingle())).ToArray()).ToArray();
                var outer = rings[0];
                areas.Add(new(name, rings, outer.Min(point => point.X), outer.Max(point => point.X),
                    outer.Min(point => point.Y), outer.Max(point => point.Y)));
            }
        }
        return areas.ToArray();
    }

    private static bool Contains(PointF[] ring, double lat, double lng)
    {
        bool inside = false;
        for (int index = 0, previous = ring.Length - 1; index < ring.Length; previous = index++)
        {
            var point = ring[index];
            var other = ring[previous];
            if ((point.Y > lat) != (other.Y > lat) &&
                lng < point.X + (other.X - point.X) * (lat - point.Y) / (other.Y - point.Y))
                inside = !inside;
        }
        return inside;
    }
}
