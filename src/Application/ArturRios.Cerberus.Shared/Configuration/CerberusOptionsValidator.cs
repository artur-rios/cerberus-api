using System.Globalization;
using ArturRios.Cerberus.Domain.Offline;
using Microsoft.Extensions.Options;

namespace ArturRios.Cerberus.Shared.Configuration;

public sealed class CerberusOptionsValidator(bool production = true) : IValidateOptions<CerberusOptions>
{
    public ValidateOptionsResult Validate(string? name, CerberusOptions options)
    {
        var errors = new List<string>();
        void Require(bool valid, string setting)
        {
            if (!valid)
            {
                errors.Add($"Invalid or missing {setting}.");
            }
        }

        Require(!string.IsNullOrWhiteSpace(options.ConnectionString), "CERBERUS_DATA_CONNECTIONSTRING");
        Require(options.DatabaseType == "PostgreSql", "CERBERUS_DATA_DATABASETYPE");
        Require(Uri.TryCreate(options.HeimdallBaseUrl, UriKind.Absolute, out var endpoint)
                && (endpoint.Scheme == Uri.UriSchemeHttps || (!production && endpoint.IsLoopback && endpoint.Scheme == Uri.UriSchemeHttp))
                && string.IsNullOrEmpty(endpoint.UserInfo), "CERBERUS_HEIMDALL_BASE_URL");
        // The key set holds public keys only and the platform's internal address has no TLS, so http is accepted in
        // every environment, as the sibling APIs accept it for theirs.
        Require(Uri.TryCreate(options.HeimdallJwksUrl, UriKind.Absolute, out var keySet)
                && (keySet.Scheme == Uri.UriSchemeHttps || keySet.Scheme == Uri.UriSchemeHttp)
                && string.IsNullOrEmpty(keySet.UserInfo), "CERBERUS_HEIMDALL_JWKS_URL");
        Require(options.HeimdallScopeId != Guid.Empty, "CERBERUS_HEIMDALL_SCOPE_ID");
        Require(!string.IsNullOrWhiteSpace(options.HeimdallServiceCredential), "CERBERUS_HEIMDALL_SERVICE_CREDENTIAL");
        Require(!string.IsNullOrWhiteSpace(options.AuthIssuer), "CERBERUS_AUTH_ISSUER");
        Require(!string.IsNullOrWhiteSpace(options.AuthAudience), "CERBERUS_AUTH_AUDIENCE");
        Require(!string.IsNullOrWhiteSpace(options.AuthApplicationAudience) && options.AuthApplicationAudience != options.AuthAudience,
            "CERBERUS_AUTH_APPLICATION_AUDIENCE");
        // Both HS256 secrets are optional: they serve only the overlap with a Heimdall that still signs with them, and
        // are removed by unsetting them. The previous one extends the current one, so alone it is a leftover.
        Require(options.AuthValidationSecretPrevious is null || options.AuthValidationSecret is not null
            && options.AuthValidationSecretPrevious is { Length: >= 32 } previous
            && previous.All(c => c is >= '!' and <= '~'), "CERBERUS_AUTH_VALIDATION_SECRET_PREVIOUS");
        Require(options.AuthValidationSecret is null || options.AuthValidationSecret is { Length: >= 32 } secret
            && secret.All(c => c is >= '!' and <= '~'), "CERBERUS_AUTH_VALIDATION_SECRET");
        Require(options.RegistrationFingerprintKey is { Length: >= 32 } registrationKey
                && registrationKey.All(c => c is >= '!' and <= '~') && registrationKey != options.AuthValidationSecret && registrationKey != options.AuthValidationSecretPrevious,
            "CERBERUS_REGISTRATION_FINGERPRINT_KEY");
        if (options.OfflineLeaseIssuer is not null || options.OfflineLeasePrivateKeyPem is not null)
        {
            Require(OfflineLease.ValidIssuer(options.OfflineLeaseIssuer), "CERBERUS_OFFLINE_LEASE_ISSUER");
            Require(OfflineLease.TrySigningPublicKey(options.OfflineLeasePrivateKeyPem, out _), "CERBERUS_OFFLINE_LEASE_PRIVATE_KEY_PEM");
        }
        foreach (var (value, key) in new[]
        {
            (options.BackupRetention, "CERBERUS_BACKUP_RETENTION"),
            (options.LogRetention, "CERBERUS_LOG_RETENTION"),
            (options.SyncRetention, "CERBERUS_SYNC_RETENTION"),
            (options.RetentionInterval, "CERBERUS_RETENTION_INTERVAL")
        })
        {
            Require(TimeSpan.TryParseExact(value, "c", CultureInfo.InvariantCulture, out var interval) && interval > TimeSpan.Zero
                && (key != "CERBERUS_RETENTION_INTERVAL" || (interval >= TimeSpan.FromMilliseconds(1)
                    && interval <= TimeSpan.FromMilliseconds(uint.MaxValue - 1))),
                key);
        }

        Require(options.BackupPath is not null && Path.IsPathFullyQualified(options.BackupPath), "CERBERUS_BACKUP_PATH");
        Require(options.ErasureLedgerPath is not null && Path.IsPathFullyQualified(options.ErasureLedgerPath)
                && !IsWithin(options.ErasureLedgerPath!, options.BackupPath), "CERBERUS_ERASURE_LEDGER_PATH");
        Require(options.MaxRequestBytes > 0, "CERBERUS_MAX_REQUEST_BYTES");
        Require(options.MaxPageSize > 0, "CERBERUS_MAX_PAGE_SIZE");
        Require(Operations.OperationalGrants.TryParse(options.OperationalPersonIds, out _), "CERBERUS_OPERATIONAL_PERSON_IDS");
        Require(Operations.OperationalGrants.TryParse(options.OperationalApplicationIds, out _), "CERBERUS_OPERATIONAL_APPLICATION_IDS");
        Require(options.RestoreRequired.HasValue, "CERBERUS_RESTORE_REQUIRED");
        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }

    private static bool IsWithin(string path, string? parent)
    {
        if (parent is null || !Path.IsPathFullyQualified(parent))
        {
            return false;
        }

        var fullParent = Path.GetFullPath(parent).TrimEnd(Path.DirectorySeparatorChar);
        var fullPath = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar);
        return fullPath == fullParent || fullPath.StartsWith(fullParent + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }
}
