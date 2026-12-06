namespace MeshCore.Windows.Core;

public sealed partial class HfLink
{
    public HfCommandParts.Transfer? TrackJs8Parts(Js8Received received, int dial, HfCommandParts.Packet packet)
    {
        string key = FormattableString.Invariant($"{received.From}\n{received.To}\n{dial}\n{packet.Id}");
        lock (_gate)
        {
            using var db = Open();
            using var transaction = db.BeginTransaction();
            var now = DateTimeOffset.UtcNow;
            using (var prune = db.CreateCommand())
            {
                prune.Transaction = transaction;
                prune.CommandText = """
                    DELETE FROM js8_command_parts WHERE julianday(json_extract(value, '$.Updated')) < julianday($old)
                        OR id IN (SELECT id FROM js8_command_parts WHERE id != $key
                            ORDER BY json_extract(value, '$.Updated') DESC LIMIT -1 OFFSET 63)
                    """;
                prune.Parameters.AddWithValue("$key", key);
                prune.Parameters.AddWithValue("$old", now.AddDays(-7).ToString("O"));
                prune.ExecuteNonQuery();
            }
            var transfer = Read<HfCommandParts.Transfer>(db, "js8_command_parts", key, transaction);
            if (transfer is not null && (transfer.Hash != packet.Hash || transfer.Parts.Length != packet.Count)) return null;
            if (packet.Kind == "PART")
            {
                transfer ??= new(packet.Hash, new string?[packet.Count], now);
                if (transfer.Parts[packet.Index] is { } previous && previous != packet.Text) return null;
                transfer.Parts[packet.Index] = packet.Text;
                if (transfer.Mask == (1 << packet.Count) - 1 && transfer.Complete is null)
                    Array.Clear(transfer.Parts);
                transfer = transfer with { Updated = now };
                Write(db, "js8_command_parts", key, transfer, transaction);
            }
            transaction.Commit();
            return transfer;
        }
    }
}
