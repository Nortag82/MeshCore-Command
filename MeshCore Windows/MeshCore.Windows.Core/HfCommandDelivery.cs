using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace MeshCore.Windows.Core;

public static class HfCommandDelivery
{
    public const int MaxTextLength = 32;
    private const string Prefix = "HFLC1 ";
    public static string NewId() => Convert.ToHexString(RandomNumberGenerator.GetBytes(6));
    public static bool ValidId(string value) => Regex.IsMatch(value, @"\A[0-9A-F]{12}\z");

    public static string Compose(string destination, string kind, string id, string text = "") =>
        Js8CallClient.Compose(destination, $"{Prefix}{kind} {id}{(text.Length == 0 ? "" : $" {text}")}", publicMessage: false);

    public static (string Kind, string Id, string Text)? Parse(Js8Received message)
    {
        if (message.Command != "MSG" || !message.Text.StartsWith(Prefix, StringComparison.Ordinal)) return null;
        var parts = message.Text[Prefix.Length..].Split(' ', 3);
        if (parts.Length < 2 || !ValidId(parts[1])) return null;
        if (parts[0] == "MSG" && parts.Length == 3 && parts[2].Length is > 0 and <= MaxTextLength)
            return (parts[0], parts[1], parts[2]);
        return parts.Length == 2 && parts[0] is "CHECK" or "READY" or "RECEIVED"
            ? (parts[0], parts[1], "") : null;
    }
}
