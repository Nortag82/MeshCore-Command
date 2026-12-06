using System.Globalization;
using System.Text.RegularExpressions;

namespace MeshCore.Windows.Core;

public sealed record Js8ContactHistory(int? HeardSnr, int? ReportedSnr, DateTimeOffset? ReportTime,
    DateTimeOffset? LastTwoWay, int? LastReceiptSpeed);

public sealed partial class HfLink
{
    public Js8ContactHistory Js8LinkHistory(string local, string peer)
    {
        local = HfStation.Call(local);
        peer = HfStation.Call(peer);
        var messages = Messages(-1, [HfMessageFormat.Js8Direct], filterLegacyReports: true, local: local, peer: peer);
        var lastReceipt = messages.Where(item => !item.Incoming && item.Delivered.HasValue).MaxBy(item => item.Delivered);
        DateTimeOffset? lastTwoWay = lastReceipt?.Delivered;

        lock (_gate)
        {
            using var db = Open();
            using var query = db.CreateCommand();
            query.CommandText = """
                SELECT time_ms, json_extract(value, '$.Snr'), json_extract(value, '$.Text'),
                       CASE WHEN json_extract(value, '$.Directed') = 1 OR (json_extract(value, '$.Bits') & 3) = 3 THEN 1 ELSE 0 END
                  FROM js8_band
                  WHERE json_extract(value, '$.Text') LIKE $from
                  ORDER BY time_ms DESC, rowid DESC
                """;
            query.Parameters.AddWithValue("$from", $"{peer}:%");
            var report = new Regex($@"\A{Regex.Escape(peer)}:\s*{Regex.Escape(local)}\s+(?:HEARTBEAT\s+|HB\s+)?SNR ([+-][0-9]{{2}})(?:\s+MSG\s+ID\s+\d+)?\s*[♢♦]?\s*\z",
                RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
            int? heardSnr = null, reportedSnr = null;
            DateTimeOffset? reportTime = null;
            using var rows = query.ExecuteReader();
            while (rows.Read())
            {
                if (heardSnr is null && !rows.IsDBNull(1)) heardSnr = rows.GetInt32(1);
                if (reportedSnr is null && rows.GetBoolean(3) && report.Match(rows.GetString(2)) is { Success: true } match &&
                    int.TryParse(match.Groups[1].Value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int snr))
                {
                    reportedSnr = snr;
                    reportTime = DateTimeOffset.FromUnixTimeMilliseconds(rows.GetInt64(0));
                    if (lastTwoWay is null || reportTime > lastTwoWay) lastTwoWay = reportTime;
                }
                if (heardSnr is not null && reportedSnr is not null) break;
            }
            return new(heardSnr, reportedSnr, reportTime, lastTwoWay, lastReceipt?.Js8ReceiptSpeed);
        }
    }
}
