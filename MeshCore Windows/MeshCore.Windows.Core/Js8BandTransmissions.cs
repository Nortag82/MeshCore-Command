using System.Text;

namespace MeshCore.Windows.Core;

public static class Js8BandTransmissions
{
    private const int First = 1, Last = 2, OffsetTolerance = 8;

    public static IReadOnlyList<Js8BandDecode> Assemble(IEnumerable<Js8BandDecode> decodes)
    {
        var groups = new List<Transmission>();
        var active = new List<Transmission>();
        var standalone = new List<Js8BandDecode>();
        foreach (var decode in decodes.OrderBy(item => item.Time))
        {
            if (decode.Bits is not int bits || decode.Speed is not int speed)
            {
                standalone.Add(decode);
                continue;
            }
            active.RemoveAll(group => decode.Time - group.End > group.MaximumGap);
            var candidates = (bits & First) == 0
                ? active.Where(group => group.Start.Dial == decode.Dial && group.Start.Speed == speed &&
                    Math.Abs((long)group.Start.Offset - decode.Offset) <= OffsetTolerance && decode.Time - group.End >= group.MinimumGap)
                    .Take(2).ToArray()
                : [];
            Transmission current;
            if (candidates.Length == 1) current = candidates[0];
            else
            {
                if ((bits & First) != 0)
                    active.RemoveAll(group => group.Start.Dial == decode.Dial && group.Start.Speed == speed &&
                        Math.Abs((long)group.Start.Offset - decode.Offset) <= OffsetTolerance);
                current = new(decode);
                active.Add(current);
                groups.Add(current);
            }
            current.Append(decode, bits);
            if (current.Complete) active.Remove(current);
        }

        foreach (var decode in standalone)
        {
            var from = decode.Text.IndexOf(':');
            if (decode.Directed && from > 0 && groups.LastOrDefault(group =>
                group.Start.Dial == decode.Dial && Math.Abs((long)group.Start.Offset - decode.Offset) <= OffsetTolerance &&
                decode.Time >= group.Start.Time && decode.Time <= group.End &&
                group.Start.Text.StartsWith(decode.Text[..(from + 1)], StringComparison.OrdinalIgnoreCase)) is { } matched)
            {
                if (decode.Text.TrimEnd().EndsWith('♢') || decode.Text.TrimEnd().EndsWith('♦'))
                    matched.Assembled = decode.Text.Trim();
                continue;
            }
            groups.Add(new(decode) { Assembled = decode.Text });
        }
        return groups.OrderByDescending(group => group.End).ThenByDescending(group => group.Start.Time)
            .Select(group => group.ToRow()).ToArray();
    }

    private sealed class Transmission(Js8BandDecode start)
    {
        private readonly StringBuilder _text = new();
        private readonly int _period = start.Speed switch { 0 => 15, 1 => 10, 2 => 6, 4 => 30, 8 => 4, _ => 15 };
        public Js8BandDecode Start { get; } = start;
        public DateTimeOffset End { get; private set; } = start.Time;
        public bool Complete { get; private set; }
        public string? Assembled { get; set; }
        public TimeSpan MinimumGap => TimeSpan.FromSeconds(_period * 0.45);
        public TimeSpan MaximumGap => TimeSpan.FromSeconds(_period * 2.6);

        public void Append(Js8BandDecode decode, int bits)
        {
            if (_text.Length == 0 && (bits & First) == 0) _text.Append("… ");
            if (decode.Time - End > TimeSpan.FromSeconds(_period * 1.6)) _text.Append(" … ");
            _text.Append(decode.Text);
            End = decode.Time;
            Complete = (bits & Last) != 0;
        }

        public Js8BandDecode ToRow() => Start with
        {
            Text = Assembled ?? (_text.ToString().Trim() + (Complete ? "" : " …"))
        };
    }
}
