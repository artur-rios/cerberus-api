using System.Text.Json;
using System.Text.Json.Serialization;
using ArturRios.Cerberus.Domain.Accounts;
using ArturRios.Cerberus.Domain.Protection;
using ArturRios.Cerberus.Domain.Resources;
namespace ArturRios.Cerberus.Data.Resources;

internal static class CollectionGrantBinding
{
    private static readonly JsonSerializerOptions s_json = new(JsonSerializerDefaults.Web) { PropertyNameCaseInsensitive = false, AllowDuplicateProperties = false, NumberHandling = JsonNumberHandling.Strict };
    internal static bool TryReadPins(VaultProtection? row, out ProtectionMaterial? pins)
    {
        pins = null;
        try
        {
            if (row is null || row.Revision is <= 0 or > ProtocolBinary.MaxInteger)
            {
                return false;
            }

            pins = JsonSerializer.Deserialize<ProtectionMaterial>(row.Material, s_json);
            return pins?.IsValid() == true && row.KeyEpoch == pins.PasswordWrapper.KeyEpoch && row.RecoveryGeneration == pins.RecoveryWrapper.Generation;
        }
        catch (JsonException) { return false; }
    }
    internal static bool IsBound(CollectionGrant grant, VaultCollection collection, Guid owner, Guid identity, ProtectionMaterial ownerPins, ProtectionMaterial recipientPins)
    {
        try
        {
            var envelope = JsonSerializer.Deserialize<EncryptedEnvelope>(collection.Envelope, s_json);
            var key = JsonSerializer.Deserialize<RecipientEnvelope>(grant.RecipientKeyEnvelope, s_json);
            return envelope?.IsValid() == true && envelope.KeyEpoch == collection.KeyEpoch
                && grant.Revision is > 0 and <= ProtocolBinary.MaxInteger
                && key?.Verify(owner, "collection", collection.PublicId, collection.KeyEpoch, grant.PublicId, grant.Revision,
                    identity, recipientPins.RecipientKey, ownerPins.AuthorKey) == true;
        }
        catch (JsonException) { return false; }
    }
}
