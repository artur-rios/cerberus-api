using System.Text.Json;
using System.Text.Json.Serialization;
using ArturRios.Cerberus.Domain.Accounts;
using ArturRios.Cerberus.Domain.Collections;
using ArturRios.Cerberus.Domain.Protection;
namespace ArturRios.Cerberus.Query.Collections;

internal static class CollectionProjection
{
    private static readonly JsonSerializerOptions s_json = new(JsonSerializerDefaults.Web)
    { AllowDuplicateProperties = false, PropertyNameCaseInsensitive = false, NumberHandling = JsonNumberHandling.Strict };
    internal static bool TryRead(CollectionListRow? row, out CollectionListItem? item)
    {
        item = null;
        if (row is null || row.CollectionId == Guid.Empty || row.Revision is <= 0 or > ProtocolBinary.MaxInteger
            || row.ServerSequence is <= 0 or > ProtocolBinary.MaxInteger || row.EditedAt.Ticks < TimeSpan.TicksPerMicrosecond
            || row.EditedAt.Offset != TimeSpan.Zero || row.EditedAt.Ticks % TimeSpan.TicksPerMicrosecond != 0
            || row.Envelope is null)
        {
            return false;
        }

        EncryptedEnvelope? envelope;
        try
        { envelope = JsonSerializer.Deserialize<EncryptedEnvelope>(row.Envelope, s_json); }
        catch (JsonException) { return false; }
        if (envelope?.IsValid() != true || row.KeyEpoch != envelope.KeyEpoch)
        {
            return false;
        }

        item = new CollectionListItem(row.CollectionId, row.Revision, row.ServerSequence, row.EditedAt, envelope);
        return true;
    }
}
