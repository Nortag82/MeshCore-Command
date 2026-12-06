using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace MeshCore.Windows.Core;

public static class HfCommandParts
{
    public const int PartLength = 16;
    public const int MaxParts = 6;
    public const int MaxTextLength = PartLength * MaxParts;
    private const string RequestPrefix = "F2C101", ReplyPrefix = "F2C102";

    public static string ProbeId() => RequestPrefix + Convert.ToHexString(RandomNumberGenerator.GetBytes(3));
    public static bool Requested(string id) => id.StartsWith(RequestPrefix, StringComparison.Ordinal);
    public static string Confirm(string id) => ReplyPrefix + id[RequestPrefix.Length..];
    public static string Checksum(string text) => Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(text)).AsSpan(0, 4));
    public static string[] Split(string text) => Enumerable.Range(0, (text.Length + PartLength - 1) / PartLength)
        .Select(index => text.Substring(index * PartLength, Math.Min(PartLength, text.Length - index * PartLength))).ToArray();

    public sealed record Packet(string Kind, string Id, string Hash, int Count, int Index = 0, string Text = "", int Mask = 0);
    public sealed record Transfer(string Hash, string?[] Parts, DateTimeOffset Updated)
    {
        public int Mask => Parts.Select((part, index) => part is null ? 0 : 1 << index).Sum();
        public string? Complete => Parts.All(part => part is not null) && Checksum(string.Concat(Parts)) == Hash
            ? string.Concat(Parts) : null;
    }

    public static string Compose(string to, Packet packet)
    {
        string fields = packet.Kind switch
        {
            "PART" => FormattableString.Invariant($"P{packet.Id}{packet.Count}{packet.Index}{packet.Hash}({packet.Text})"),
            "ASK" => FormattableString.Invariant($"A{packet.Id}{packet.Count}{packet.Hash}"),
            "HAVE" => FormattableString.Invariant($"H{packet.Id}{packet.Count}{packet.Hash}{packet.Mask:X2}"),
            _ => throw new ArgumentException("Unknown Command transfer packet.")
        };
        return Js8CallClient.Compose(to, "HFLC2 " + fields, publicMessage: false);
    }

    public static Packet? Parse(Js8Received received)
    {
        if (received.Command != "MSG") return null;
        var match = Regex.Match(received.Text,
            @"\AHFLC2 ([PAH])([0-9A-F]{12})([2-6])([0-5])?([0-9A-F]{8})(?:\(([A-Z0-9 .,?!/@+()\-']{1,16})\)|([0-9A-F]{2}))?\z");
        if (!match.Success) return null;
        string kind = match.Groups[1].Value, id = match.Groups[2].Value, hash = match.Groups[5].Value;
        int count = match.Groups[3].Value[0] - '0';
        bool indexed = match.Groups[4].Success;
        string text = match.Groups[6].Value;
        string mask = match.Groups[7].Value;
        return kind switch
        {
            "P" when indexed && text.Length > 0 && match.Groups[4].Value[0] - '0' < count &&
                (match.Groups[4].Value[0] - '0' == count - 1 || text.Length == PartLength) =>
                new("PART", id, hash, count, match.Groups[4].Value[0] - '0', text),
            "A" when !indexed && text.Length == 0 && mask.Length == 0 => new("ASK", id, hash, count),
            "H" when !indexed && text.Length == 0 && mask.Length == 2 &&
                int.TryParse(mask, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int value) && value < 1 << count =>
                new("HAVE", id, hash, count, Mask: value),
            _ => null
        };
    }
}
