using System.Text.Json;
using System.Text.Json.Serialization;
using ArturRios.Cerberus.Domain.Accounts;
using ArturRios.Cerberus.Domain.Profiles;
using ArturRios.Cerberus.Domain.Protection;
namespace ArturRios.Cerberus.Query.Profiles;

internal static class ProfileProjection
{
    private static readonly JsonSerializerOptions s_json = new(JsonSerializerDefaults.Web)
    { AllowDuplicateProperties = false, PropertyNameCaseInsensitive = false, NumberHandling = JsonNumberHandling.Strict };
    internal static bool TryRead(ProfileListRow? row, Guid actor, out ProfileListItem? item)
    {
        item = null;
        if (row is null || row.ProfileId == Guid.Empty || row.Revision is <= 0 or > ProtocolBinary.MaxInteger
            || row.ServerSequence is <= 0 or > ProtocolBinary.MaxInteger || row.EditedAt == default
            || row.EditedAt.Offset != TimeSpan.Zero || row.EditedAt.Ticks % TimeSpan.TicksPerMicrosecond != 0
            || row.Envelope is null || row.KeyWrappers is null
            || !ProfileAssociationInput.ValidIds(row.RecordIds) || !ProfileAssociationInput.ValidIds(row.FolderIds)
            || !ProfileAssociationInput.ValidIds(row.CollectionIds))
        {
            return false;
        }

        EncryptedEnvelope? envelope;
        ProfileKeyWrappers? wrappers;
        try
        {
            envelope = JsonSerializer.Deserialize<EncryptedEnvelope>(row.Envelope, s_json);
            wrappers = JsonSerializer.Deserialize<ProfileKeyWrappers>(row.KeyWrappers, s_json);
        }
        catch (JsonException) { return false; }
        if (envelope?.IsValid() != true || wrappers?.IsValid() != true || wrappers.MasterKeyWrapper.GrantId != row.ProfileId
            || wrappers.MasterKeyWrapper.RecipientIdentityId != actor || wrappers.MasterKeyWrapper.GrantRevision > row.Revision
            || wrappers.MasterKeyWrapper.KeyEpoch != envelope.KeyEpoch)
        {
            return false;
        }

        item = new ProfileListItem(row.ProfileId, row.Revision, row.ServerSequence, row.EditedAt, envelope, wrappers)
        { RecordIds = row.RecordIds, FolderIds = row.FolderIds, CollectionIds = row.CollectionIds };
        return true;
    }
}
