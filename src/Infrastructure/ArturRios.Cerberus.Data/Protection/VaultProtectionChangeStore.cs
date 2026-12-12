using System.Data.Common;
using System.Text.Json;
using ArturRios.Cerberus.Data.Resources;
using ArturRios.Cerberus.Domain.Accounts;
using ArturRios.Cerberus.Domain.Profiles;
using ArturRios.Cerberus.Domain.Protection;
using ArturRios.Cerberus.Domain.Resources;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace ArturRios.Cerberus.Data.Protection;

public sealed class VaultProtectionChangeStore(IDbContextFactory<AppDbContext> factory) : IVaultProtectionChangeStore
{
    private static readonly JsonSerializerOptions s_json = new(JsonSerializerDefaults.Web)
    { PropertyNameCaseInsensitive = false, AllowDuplicateProperties = false };

    public async Task<VaultResult<ProtectionChangeDetails>> ChangeAsync(ProtectionChangeRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (request.Actor == Guid.Empty)
        {
            return new VaultResult<ProtectionChangeDetails>(Error: "authentication_required");
        }

        var input = request.Change;
        if (input?.IsValid() != true)
        {
            return new VaultResult<ProtectionChangeDetails>(Error: "validation_failed");
        }

        try
        {
            await using var db = await factory.CreateDbContextAsync(cancellationToken);
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM cerberus.account WHERE heimdall_public_id={request.Actor} FOR UPDATE", cancellationToken);
            var a = await db.Accounts.AsNoTracking().Where(x => x.HeimdallPublicId == request.Actor)
                .Select(x => new { x.Id, x.PublicId, x.Revision, x.State, x.PolicyRevision, x.RevocationGeneration, x.RenewalEnabled }).SingleOrDefaultAsync(cancellationToken);
            if (a is null || a.PublicId != input.AccountId || a.State != AccountState.Active
                || await db.TerminalErasures.AnyAsync(x => (x.ResourceKind == "account" && x.ResourceId == a.PublicId), cancellationToken))
            {
                return new VaultResult<ProtectionChangeDetails>(Error: "not_found");
            }

            var metadata = await db.VaultProtections.AsNoTracking().Where(x => x.AccountId == a.Id)
                .Select(x => new { x.Id, x.Revision, x.KeyEpoch, x.RecoveryGeneration }).SingleOrDefaultAsync(cancellationToken);
            if (metadata is null)
            {
                return new VaultResult<ProtectionChangeDetails>(Error: "not_found");
            }

            if (a.Revision != input.ExpectedAccountRevision || metadata.Revision != input.ExpectedProtectionRevision
                || a.Revision >= ProtocolBinary.MaxInteger || metadata.Revision >= ProtocolBinary.MaxInteger
                || metadata.KeyEpoch >= ProtocolBinary.MaxInteger || a.RevocationGeneration >= ProtocolBinary.MaxInteger)
            {
                return new VaultResult<ProtectionChangeDetails>(Error: "revision_conflict");
            }

            if (a.PolicyRevision <= 0 || a.RevocationGeneration <= 0)
            {
                return new VaultResult<ProtectionChangeDetails>(Error: "persistence_unavailable");
            }

            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM cerberus.vault_access_session WHERE account_id={a.Id} AND handle_verifier={request.AccessVerifier} FOR UPDATE", cancellationToken);
            var session = await db.VaultAccessSessions.AsNoTracking().SingleOrDefaultAsync(x => x.AccountId == a.Id && x.HandleVerifier == request.AccessVerifier, cancellationToken);
            var now = await Now(db, cancellationToken);
            bool Permitted(DateTimeOffset at) => session is not null && session.ProfileId is null && !session.Revoked
                && session.PolicyRevision == a.PolicyRevision && session.RevocationGeneration == a.RevocationGeneration
                && session.IssuedAt <= at && (a.RenewalEnabled ? session.ExpiresAt > at : session.ExpiresAt is null);
            if (!Permitted(now))
            {
                return new VaultResult<ProtectionChangeDetails>(Error: "vault_access_denied");
            }

            var protection = await db.VaultProtections.SingleAsync(x => x.Id == metadata.Id, cancellationToken);
            var current = JsonSerializer.Deserialize<ProtectionMaterial>(protection.Material, s_json);
            if (current?.IsValid() != true || current.PasswordWrapper.KeyEpoch != metadata.KeyEpoch
                || current.RecoveryWrapper.Generation != metadata.RecoveryGeneration)
            {
                return new VaultResult<ProtectionChangeDetails>(Error: "persistence_unavailable");
            }

            if (!input.IsValidTransition(current))
            {
                return new VaultResult<ProtectionChangeDetails>(Error: "validation_failed");
            }

            byte[]? replacement = null;
            var profileWrites = new List<(Profile Row, ContentReplacement Replacement)>();
            var resourceWrites = new List<(ContentReplacement Item, long PreviousSequence, Action<byte[], long> Apply)>();
            var grantWrites = new List<(CollectionGrant Row, CollectionGrantReplacement Item)>();
            if (input.Mode == "rotate-content")
            {
                var existing = await db.Accounts.Where(x => x.Id == a.Id).Select(x => x.DetailsEnvelope).SingleAsync(cancellationToken);
                var content = JsonSerializer.Deserialize<EncryptedEnvelope>(existing, s_json);
                if (content?.IsValid() != true)
                {
                    return new VaultResult<ProtectionChangeDetails>(Error: "persistence_unavailable");
                }

                if (content.KeyEpoch >= ProtocolBinary.MaxInteger)
                {
                    return new VaultResult<ProtectionChangeDetails>(Error: "revision_conflict");
                }

                var accountReplacement = input.ContentReplacements.Single(x => x.ResourceKind == "account");
                if (accountReplacement.Envelope.KeyEpoch != content.KeyEpoch + 1
                    || accountReplacement.Envelope.KeySalt == content.KeySalt || accountReplacement.Envelope.Nonce == content.Nonce)
                {
                    return new VaultResult<ProtectionChangeDetails>(Error: "validation_failed");
                }

                replacement = JsonSerializer.SerializeToUtf8Bytes(accountReplacement.Envelope, s_json);
                // Include trash: retained ciphertext must not escape a complete rotation.
                var profiles = await db.Profiles.Where(x => x.AccountId == a.Id).ToListAsync(cancellationToken);
                // Collections precede grants in the shared cross-owner lock order. The
                // account lock serializes creation/edits of the owned inventory.
                var records = await db.Records.Where(x => x.AccountId == a.Id && !db.TerminalErasures.Any(e => e.ResourceKind == "record" && e.ResourceId == x.PublicId)).ToListAsync(cancellationToken);
                var folders = await db.Folders.Where(x => x.AccountId == a.Id).ToListAsync(cancellationToken);
                var collections = await db.Collections.FromSqlInterpolated($"SELECT c.* FROM cerberus.collection c WHERE c.account_id={a.Id} ORDER BY c.public_id FOR UPDATE").ToListAsync(cancellationToken);
                if (input.ContentReplacements.Length != profiles.Count + records.Count + folders.Count + collections.Count + 1)
                {
                    return new VaultResult<ProtectionChangeDetails>(Error: "validation_failed");
                }

                var replacements = input.ContentReplacements.Where(x => x.ResourceKind == "profile").ToDictionary(x => x.ResourceId);
                foreach (var profile in profiles)
                {
                    if (!replacements.TryGetValue(profile.PublicId, out var item))
                    {
                        return new VaultResult<ProtectionChangeDetails>(Error: "validation_failed");
                    }

                    if (profile.Revision is <= 0 or > ProtocolBinary.MaxInteger || profile.ServerSequence is <= 0 or > ProtocolBinary.MaxInteger)
                    {
                        return new VaultResult<ProtectionChangeDetails>(Error: "persistence_unavailable");
                    }

                    if (profile.Revision != item.ExpectedRevision || profile.Revision >= ProtocolBinary.MaxInteger)
                    {
                        return new VaultResult<ProtectionChangeDetails>(Error: "revision_conflict");
                    }

                    var envelope = JsonSerializer.Deserialize<EncryptedEnvelope>(profile.Envelope, s_json);
                    var wrappers = JsonSerializer.Deserialize<ProfileKeyWrappers>(profile.KeyWrappers, s_json);
                    if (envelope?.IsValid() != true || wrappers?.IsValid() != true
                        || wrappers.MasterKeyWrapper.GrantRevision > profile.Revision
                        || !wrappers.IsBound(a.PublicId, profile.PublicId, envelope.KeyEpoch, wrappers.MasterKeyWrapper.GrantRevision, request.Actor, current))
                    {
                        return new VaultResult<ProtectionChangeDetails>(Error: "persistence_unavailable");
                    }

                    if (envelope.KeyEpoch >= ProtocolBinary.MaxInteger)
                    {
                        return new VaultResult<ProtectionChangeDetails>(Error: "revision_conflict");
                    }

                    if (item.Envelope.KeyEpoch != envelope.KeyEpoch + 1 || item.Envelope.KeySalt == envelope.KeySalt || item.Envelope.Nonce == envelope.Nonce
                        || item.KeyWrappers?.IsValidRotation(wrappers) != true
                        || !item.KeyWrappers.IsBound(a.PublicId, profile.PublicId, item.Envelope.KeyEpoch, profile.Revision + 1, request.Actor, current))
                    {
                        return new VaultResult<ProtectionChangeDetails>(Error: "validation_failed");
                    }

                    profileWrites.Add((profile, item));
                }
                string? ValidateResource(string kind, Guid id, long revision, long sequence, byte[] raw, Action<byte[], long> apply, long? epoch = null)
                {
                    var item = input.ContentReplacements.SingleOrDefault(x => x.ResourceKind == kind && x.ResourceId == id);
                    if (item is null)
                    {
                        return "validation_failed";
                    }

                    if (revision is <= 0 or > ProtocolBinary.MaxInteger || sequence is <= 0 or > ProtocolBinary.MaxInteger)
                    {
                        return "persistence_unavailable";
                    }

                    if (revision != item.ExpectedRevision || revision == ProtocolBinary.MaxInteger)
                    {
                        return "revision_conflict";
                    }

                    var envelope = JsonSerializer.Deserialize<EncryptedEnvelope>(raw, s_json);
                    if (envelope?.IsValid() != true || epoch is not null && epoch != envelope.KeyEpoch)
                    {
                        return "persistence_unavailable";
                    }

                    if (envelope.KeyEpoch == ProtocolBinary.MaxInteger)
                    {
                        return "revision_conflict";
                    }

                    if (item.Envelope.KeyEpoch != envelope.KeyEpoch + 1 || item.Envelope.KeySalt == envelope.KeySalt || item.Envelope.Nonce == envelope.Nonce)
                    {
                        return "validation_failed";
                    }

                    resourceWrites.Add((item, sequence, apply));
                    return null;
                }
                foreach (var record in records)
                {
                    var error = ValidateResource("record", record.PublicId, record.Revision, record.ServerSequence, record.Envelope,
                        (bytes, sequence) => { record.Envelope = bytes; record.Revision++; record.ServerSequence = sequence; });
                    if (error is not null)
                    {
                        return new VaultResult<ProtectionChangeDetails>(Error: error);
                    }
                }
                foreach (var folder in folders)
                {
                    var error = ValidateResource("folder", folder.PublicId, folder.Revision, folder.ServerSequence, folder.Envelope,
                        (bytes, sequence) => { folder.Envelope = bytes; folder.Revision++; folder.ServerSequence = sequence; });
                    if (error is not null)
                    {
                        return new VaultResult<ProtectionChangeDetails>(Error: error);
                    }
                }
                foreach (var collection in collections)
                {
                    var error = ValidateResource("collection", collection.PublicId, collection.Revision, collection.ServerSequence, collection.Envelope,
                        (bytes, sequence) => { collection.Envelope = bytes; collection.Revision++; collection.ServerSequence = sequence; collection.KeyEpoch++; }, collection.KeyEpoch);
                    if (error is not null)
                    {
                        return new VaultResult<ProtectionChangeDetails>(Error: error);
                    }
                }
                var collectionIds = collections.Select(x => x.Id).ToArray();
                var grants = await db.CollectionGrants.FromSqlInterpolated($"SELECT g.* FROM cerberus.collection_grant g WHERE g.collection_id=ANY({collectionIds}) AND g.state={CollectionGrantState.Active} ORDER BY g.public_id FOR UPDATE").ToListAsync(cancellationToken);
                if (grants.Count != input.GrantReplacements.Length)
                {
                    return new VaultResult<ProtectionChangeDetails>(Error: "validation_failed");
                }

                var recipients = grants.Select(x => x.RecipientAccountId).Distinct().ToArray();
                // Public pins are read without foreign account/profile locks.
                var identities = await db.Accounts.AsNoTracking().Where(x => recipients.Contains(x.Id)).ToDictionaryAsync(x => x.Id, cancellationToken);
                var pins = await db.VaultProtections.AsNoTracking().Where(x => recipients.Contains(x.AccountId)).ToDictionaryAsync(x => x.AccountId, cancellationToken);
                foreach (var grant in grants)
                {
                    var item = input.GrantReplacements.SingleOrDefault(x => x.GrantId == grant.PublicId);
                    if (item is null)
                    {
                        return new VaultResult<ProtectionChangeDetails>(Error: "validation_failed");
                    }

                    if (grant.Revision is <= 0 or > ProtocolBinary.MaxInteger || grant.Access is not (CollectionGrantAccess.ReadOnly or CollectionGrantAccess.ReadWrite))
                    {
                        return new VaultResult<ProtectionChangeDetails>(Error: "persistence_unavailable");
                    }

                    if (grant.Revision != item.ExpectedRevision || grant.Revision == ProtocolBinary.MaxInteger)
                    {
                        return new VaultResult<ProtectionChangeDetails>(Error: "revision_conflict");
                    }

                    var collection = collections.Single(x => x.Id == grant.CollectionId);
                    if (!identities.TryGetValue(grant.RecipientAccountId, out var identity)
                        || !CollectionGrantBinding.TryReadPins(pins.GetValueOrDefault(grant.RecipientAccountId), out var recipient)
                        || !CollectionGrantBinding.IsBound(grant, collection, a.PublicId, identity.HeimdallPublicId, current, recipient!))
                    {
                        return new VaultResult<ProtectionChangeDetails>(Error: "persistence_unavailable");
                    }

                    var old = JsonSerializer.Deserialize<RecipientEnvelope>(grant.RecipientKeyEnvelope, s_json)!;
                    if (!item.KeyEnvelope.Verify(a.PublicId, "collection", collection.PublicId, collection.KeyEpoch + 1, grant.PublicId, grant.Revision + 1,
                            identity.HeimdallPublicId, recipient!.RecipientKey, current.AuthorKey)
                        || item.KeyEnvelope.Enc == old.Enc || item.KeyEnvelope.Ciphertext == old.Ciphertext)
                    {
                        return new VaultResult<ProtectionChangeDetails>(Error: "validation_failed");
                    }

                    grantWrites.Add((grant, item));
                }

            }
            var row = await db.VaultUnlockChallenges.AsNoTracking().SingleOrDefaultAsync(x => x.AccountId == a.Id && x.PublicId == request.ChallengeId, cancellationToken);
            if (row is null || row.Consumed)
            {
                return new VaultResult<ProtectionChangeDetails>(Error: "vault_proof_rejected");
            }

            var challenge = JsonSerializer.Deserialize<VaultProofChallenge>(row.Challenge, s_json) ?? throw new JsonException();
            if (challenge.ChallengeId != row.PublicId || row.ExpiresAt != DateTimeOffset.FromUnixTimeSeconds(challenge.ExpiresAt))
            {
                return new VaultResult<ProtectionChangeDetails>(Error: "persistence_unavailable");
            }

            if (row.PolicyRevision != a.PolicyRevision || row.RevocationGeneration != a.RevocationGeneration
                || challenge.ProtectionRevision != metadata.Revision || challenge.KeyEpoch != metadata.KeyEpoch)
            {
                return new VaultResult<ProtectionChangeDetails>(Error: "revision_conflict");
            }

            now = await Now(db, cancellationToken);
            if (!Permitted(now))
            {
                return new VaultResult<ProtectionChangeDetails>(Error: "vault_access_denied");
            }

            var binding = new VaultProofBinding("change-protection", request.Actor, a.PublicId, "account", a.PublicId, metadata.KeyEpoch, metadata.Revision, null);
            if (!VaultProof.Verify(challenge, binding, request.RawBody, current.UnlockVerifier, request.Proof, now.ToUnixTimeSeconds())
                || !MatchesSignedBody(input, request.RawBody))
            {
                return new VaultResult<ProtectionChangeDetails>(Error: "vault_proof_rejected");
            }

            // This is the permission/proof linearization point, using current statement
            // time after both locks rather than transaction-start time.
            var consumed = await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE cerberus.vault_unlock_challenge SET consumed=TRUE
                WHERE id={row.Id} AND NOT consumed AND expires_at>statement_timestamp()
                AND EXISTS(SELECT 1 FROM cerberus.vault_access_session
                    WHERE account_id={a.Id} AND handle_verifier={request.AccessVerifier}
                    AND profile_id IS NULL AND NOT revoked AND policy_revision={a.PolicyRevision}
                    AND revocation_generation={a.RevocationGeneration} AND issued_at<=statement_timestamp()
                    AND (({a.RenewalEnabled} AND expires_at>statement_timestamp())
                        OR (NOT {a.RenewalEnabled} AND expires_at IS NULL)))
                """, cancellationToken);
            if (consumed != 1)
            {
                return new VaultResult<ProtectionChangeDetails>(Error: Permitted(await Now(db, cancellationToken)) ? "vault_proof_rejected" : "vault_access_denied");
            }

            protection.Material = JsonSerializer.SerializeToUtf8Bytes(input.Material, s_json);
            protection.Revision++;
            protection.KeyEpoch = input.Material.PasswordWrapper.KeyEpoch;
            var account = db.Accounts.Where(x => x.Id == a.Id && x.Revision == input.ExpectedAccountRevision);
            var changed = replacement is null
                ? await account.ExecuteUpdateAsync(set => set.SetProperty(x => x.RevocationGeneration, x => x.RevocationGeneration + 1), cancellationToken)
                : await account.ExecuteUpdateAsync(set => set.SetProperty(x => x.RevocationGeneration, x => x.RevocationGeneration + 1)
                    .SetProperty(x => x.DetailsEnvelope, replacement).SetProperty(x => x.Revision, x => x.Revision + 1), cancellationToken);
            if (changed != 1)
            {
                return new VaultResult<ProtectionChangeDetails>(Error: "revision_conflict");
            }

            foreach (var (profile, item) in profileWrites)
            {
                profile.Envelope = JsonSerializer.SerializeToUtf8Bytes(item.Envelope, s_json);
                profile.KeyWrappers = JsonSerializer.SerializeToUtf8Bytes(item.KeyWrappers, s_json);
                profile.Revision++;
                var sequence = await db.Database.SqlQuery<long>($"SELECT nextval('cerberus.server_sequence') AS \"Value\"").SingleAsync(cancellationToken);
                if (sequence <= profile.ServerSequence || sequence > ProtocolBinary.MaxInteger)
                {
                    return new VaultResult<ProtectionChangeDetails>(Error: "persistence_unavailable");
                }

                profile.ServerSequence = sequence;
            }
            foreach (var (item, previousSequence, apply) in resourceWrites)
            {
                var sequence = await db.Database.SqlQuery<long>($"SELECT nextval('cerberus.server_sequence') AS \"Value\"").SingleAsync(cancellationToken);
                if (sequence <= previousSequence || sequence > ProtocolBinary.MaxInteger)
                {
                    return new VaultResult<ProtectionChangeDetails>(Error: "persistence_unavailable");
                }

                apply(JsonSerializer.SerializeToUtf8Bytes(item.Envelope, s_json), sequence);
            }
            foreach (var (grant, item) in grantWrites)
            {
                grant.RecipientKeyEnvelope = JsonSerializer.SerializeToUtf8Bytes(item.KeyEnvelope, s_json);
                grant.Revision++;
            }
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return new VaultResult<ProtectionChangeDetails>(new ProtectionChangeDetails(a.PublicId, protection.Revision, protection.KeyEpoch, protection.RecoveryGeneration, a.Revision + (replacement is null ? 0 : 1)));
        }
        catch (PostgresException exception) when (exception.SqlState == "2200H") { return new VaultResult<ProtectionChangeDetails>(Error: "revision_conflict"); }
        catch (DbUpdateConcurrencyException) { return new VaultResult<ProtectionChangeDetails>(Error: "revision_conflict"); }
        catch (Exception exception) when (exception is DbException or DbUpdateException or TimeoutException or JsonException or ArgumentOutOfRangeException
            || exception is InvalidOperationException { InnerException: DbUpdateException or DbException or TimeoutException })
        { return new VaultResult<ProtectionChangeDetails>(Error: "persistence_unavailable"); }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { return new VaultResult<ProtectionChangeDetails>(Error: "persistence_unavailable"); }
    }
    private static bool MatchesSignedBody(ProtectionChange input, byte[] raw)
    {
        try
        {
            var signed = JsonSerializer.Deserialize<ProtectionChange>(raw, s_json);
            return signed is not null && signed.AccountId == input.AccountId
                && signed.ExpectedProtectionRevision == input.ExpectedProtectionRevision
                && signed.ExpectedAccountRevision == input.ExpectedAccountRevision && signed.Mode == input.Mode
                && signed.Material == input.Material && signed.ContentReplacements is not null
                && signed.ContentReplacements.SequenceEqual(input.ContentReplacements)
                && signed.GrantReplacements is not null && signed.GrantReplacements.SequenceEqual(input.GrantReplacements);
        }
        catch (JsonException) { return false; }
    }
    private static Task<DateTimeOffset> Now(AppDbContext db, CancellationToken ct) =>
        db.Database.SqlQuery<DateTimeOffset>($"SELECT statement_timestamp() AS \"Value\"").SingleAsync(ct);
}
