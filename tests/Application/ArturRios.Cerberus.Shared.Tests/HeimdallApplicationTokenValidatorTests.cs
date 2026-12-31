using System.Text.Json;
using ArturRios.Cerberus.Shared.Configuration;
using ArturRios.Cerberus.Shared.Identity;
using ArturRios.Cerberus.TestSupport;

namespace ArturRios.Cerberus.Shared.Tests;

public class HeimdallApplicationTokenValidatorTests
{
    [UnitFact]
    public async Task GivenEs256ApplicationTokenAndNoSharedSecret_WhenValidating_ThenVerifyThroughTheKeySetAndBindApplicationScopeAndCredential()
    {
        var o = ApplicationAuthFixture.Options();
        Assert.Null(o.AuthValidationSecret);
        var p = ApplicationAuthFixture.Payload(o);
        var endpoint = new JwksEndpoint(HeimdallKeys.Current);
        var validator = HeimdallKeys.ApplicationTokens(o, endpoint);
        var principal = await validator.ValidateAsync(ApplicationAuthFixture.Token(o, p));
        Assert.NotNull(principal);
        Assert.Equal(p["id"], principal.FindFirst("id")!.Value);
        Assert.Equal(p["credentialId"], principal.FindFirst("credentialId")!.Value);
        Assert.Null(principal.FindFirst("roleId"));
        Assert.NotNull(await validator.ValidateAsync(ApplicationAuthFixture.Token(o, ApplicationAuthFixture.Payload(o))));
        Assert.Equal(1, endpoint.Fetches);
    }
    [UnitFact]
    public async Task GivenApplicationTokenMadeTheWayHeimdallMakesIt_WhenValidating_ThenAccept()
    {
        var o = ApplicationAuthFixture.Options();
        var token = HeimdallKeys.Token(60, o.AuthIssuer!, o.AuthApplicationAudience!, new Dictionary<string, string>
        {
            ["id"] = Guid.NewGuid().ToString(),
            ["scopeId"] = o.HeimdallScopeId.ToString(),
            ["credentialId"] = Guid.NewGuid().ToString(),
            ["tokenKind"] = "application",
            ["name"] = "Fixture Application"
        });
        Assert.NotNull(await HeimdallKeys.ApplicationTokens(o).ValidateAsync(token));
    }
    [UnitTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GivenOverlapSecretsConfigured_WhenValidatingLegacyHs256ApplicationToken_ThenAcceptCurrentAndPreviousSecret(bool previous)
    {
        var o = ApplicationAuthFixture.OverlapOptions();
        var p = ApplicationAuthFixture.Payload(o);
        var token = ApplicationAuthFixture.Hs256(p, previous ? o.AuthValidationSecretPrevious! : o.AuthValidationSecret!);
        var validator = HeimdallKeys.ApplicationTokens(o);
        var principal = await validator.ValidateAsync(token);
        Assert.NotNull(principal);
        Assert.Equal(p["id"], principal.FindFirst("id")!.Value);
        Assert.Equal(p["credentialId"], principal.FindFirst("credentialId")!.Value);
        Assert.Null(principal.FindFirst("roleId"));
        Assert.NotNull(await validator.ValidateAsync(ApplicationAuthFixture.Token(o, ApplicationAuthFixture.Payload(o))));
    }
    [UnitTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GivenNoOverlapSecretConfigured_WhenValidatingLegacyHs256ApplicationToken_ThenReject(bool previousLeftBehind)
    {
        var overlap = ApplicationAuthFixture.OverlapOptions();
        var o = ApplicationAuthFixture.Options();
        o.AuthValidationSecretPrevious = previousLeftBehind ? overlap.AuthValidationSecretPrevious : null;
        var validator = HeimdallKeys.ApplicationTokens(o);
        Assert.Null(await validator.ValidateAsync(ApplicationAuthFixture.Hs256(ApplicationAuthFixture.Payload(o), overlap.AuthValidationSecret!)));
        Assert.Null(await validator.ValidateAsync(ApplicationAuthFixture.Hs256(ApplicationAuthFixture.Payload(o), overlap.AuthValidationSecretPrevious!)));
        Assert.NotNull(await validator.ValidateAsync(ApplicationAuthFixture.Token(o, ApplicationAuthFixture.Payload(o))));
    }
    [UnitTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GivenForgedAlgorithmOnApplicationToken_WhenValidating_ThenTheAlgHeaderNeverSelectsTheKeyType(bool overlap)
    {
        var o = overlap ? ApplicationAuthFixture.OverlapOptions() : ApplicationAuthFixture.Options();
        var validator = HeimdallKeys.ApplicationTokens(o);
        Assert.NotNull(await validator.ValidateAsync(ApplicationAuthFixture.Token(o, ApplicationAuthFixture.Payload(o))));
        var payload = JsonSerializer.Serialize(ApplicationAuthFixture.Payload(o));
        // HS256 keyed with the published key; the published key's signature under an HS256 header; and, with the
        // overlap on, the shared secret's signature under an ES256 header.
        Assert.Null(await validator.ValidateAsync(HeimdallKeys.Current.ForgeHs256(payload)));
        Assert.Null(await validator.ValidateAsync(HeimdallKeys.Current.Sign(payload, JsonSerializer.Serialize(new { alg = "HS256", typ = "JWT", kid = HeimdallKeys.Current.Id }))));
        Assert.Null(await validator.ValidateAsync(HeimdallKeys.Hs256(payload, ApplicationAuthFixture.OverlapOptions().AuthValidationSecret!, HeimdallKeys.Current.Header())));
    }
    [UnitFact]
    public async Task GivenApplicationTokenNamingAnUnknownKey_WhenHeimdallPublishesIt_ThenRefreshAtMostOnceAMinuteAndVerify()
    {
        var o = ApplicationAuthFixture.Options();
        var clock = new SettableClock();
        var next = new HeimdallKey();
        var endpoint = new JwksEndpoint(HeimdallKeys.Current);
        var validator = HeimdallKeys.ApplicationTokens(o, endpoint, clock);
        Assert.NotNull(await validator.ValidateAsync(ApplicationAuthFixture.Token(o, ApplicationAuthFixture.Payload(o))));
        endpoint.Publish(next, HeimdallKeys.Current);
        var rotated = next.Sign(JsonSerializer.Serialize(ApplicationAuthFixture.Payload(o)));
        Assert.Null(await validator.ValidateAsync(rotated));
        Assert.Equal(1, endpoint.Fetches);
        clock.Advance(HeimdallJwks.MinimumRefreshInterval);
        Assert.NotNull(await validator.ValidateAsync(rotated));
        Assert.Equal(2, endpoint.Fetches);
    }
    [UnitFact]
    public async Task GivenEs256ApplicationTokenWithoutKeyId_WhenValidating_ThenRejectWithoutFetching()
    {
        var o = ApplicationAuthFixture.Options();
        var endpoint = new JwksEndpoint(HeimdallKeys.Current);
        var token = HeimdallKeys.Current.Sign(JsonSerializer.Serialize(ApplicationAuthFixture.Payload(o)), "{\"alg\":\"ES256\",\"typ\":\"JWT\"}");
        Assert.Null(await HeimdallKeys.ApplicationTokens(o, endpoint).ValidateAsync(token));
        Assert.Equal(0, endpoint.Fetches);
    }
    [UnitTheory]
    [InlineData("issuer")]
    [InlineData("audience")]
    [InlineData("personAudience")]
    [InlineData("scope")]
    [InlineData("application")]
    [InlineData("credential")]
    [InlineData("missingCredential")]
    [InlineData("missingKind")]
    [InlineData("kind")]
    [InlineData("roleId")]
    [InlineData("role")]
    [InlineData("roles")]
    [InlineData("ownedScopeIds")]
    [InlineData("mfaPending")]
    [InlineData("expired")]
    [InlineData("futureIssued")]
    [InlineData("futureNotBefore")]
    [InlineData("missingExpiry")]
    [InlineData("missingIssued")]
    [InlineData("missingNotBefore")]
    [InlineData("stringExpiry")]
    [InlineData("fractionalIssued")]
    [InlineData("expiryRange")]
    [InlineData("duplicateId")]
    [InlineData("duplicateKind")]
    [InlineData("duplicateAudience")]
    [InlineData("signature")]
    [InlineData("algorithm")]
    public async Task GivenUntrustedOrPersonAuthorityApplicationToken_WhenValidating_ThenReject(string kind)
    {
        var o = ApplicationAuthFixture.Options();
        var p = ApplicationAuthFixture.Payload(o);
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        switch (kind)
        {
            case "issuer":
                p["iss"] = "other";
                break;
            case "audience":
                p["aud"] = "other";
                break;
            case "personAudience":
                p["aud"] = o.AuthAudience!;
                break;
            case "scope":
                p["scopeId"] = Guid.NewGuid().ToString();
                break;
            case "application":
                p["id"] = Guid.Empty.ToString();
                break;
            case "credential":
                p["credentialId"] = Guid.Empty.ToString();
                break;
            case "missingCredential":
                p.Remove("credentialId");
                break;
            case "missingKind":
                p.Remove("tokenKind");
                break;
            case "kind":
                p["tokenKind"] = "person";
                break;
            case "roleId":
            case "role":
            case "roles":
            case "ownedScopeIds":
            case "mfaPending":
                p[kind] = "3";
                break;
            case "expired":
                p["exp"] = now - 1;
                break;
            case "futureIssued":
                p["iat"] = now + 30;
                break;
            case "futureNotBefore":
                p["nbf"] = now + 30;
                break;
            case "missingExpiry":
                p.Remove("exp");
                break;
            case "missingIssued":
                p.Remove("iat");
                break;
            case "missingNotBefore":
                p.Remove("nbf");
                break;
            case "stringExpiry":
                p["exp"] = (now + 60).ToString();
                break;
            case "expiryRange":
                p["exp"] = long.MaxValue;
                break;
            case "fractionalIssued":
                p["iat"] = now - 0.5;
                break;
        }
        var raw = JsonSerializer.Serialize(p);
        if (kind.StartsWith("duplicate", StringComparison.Ordinal))
        {
            raw = raw[..^1] + "," + JsonSerializer.Serialize(kind == "duplicateId" ? "id" : kind == "duplicateKind" ? "tokenKind" : "aud") + ":" + JsonSerializer.Serialize(kind == "duplicateId" ? Guid.NewGuid().ToString() : kind == "duplicateKind" ? "application" : o.AuthApplicationAudience) + "}";
        }

        var token = kind switch
        {
            // Another key's signature under the published key's id.
            "signature" => new HeimdallKey().Sign(raw, HeimdallKeys.Current.Header()),
            // The published key's own signature, under a header that names another algorithm.
            "algorithm" => HeimdallKeys.Current.Sign(raw, JsonSerializer.Serialize(new { alg = "ES384", typ = "JWT", kid = HeimdallKeys.Current.Id })),
            _ => HeimdallKeys.Current.Sign(raw)
        };
        Assert.Null(await HeimdallKeys.ApplicationTokens(o).ValidateAsync(token));
    }
    [UnitTheory]
    [InlineData("issuer")]
    [InlineData("personAudience")]
    [InlineData("scope")]
    [InlineData("missingKind")]
    [InlineData("roleId")]
    [InlineData("expired")]
    [InlineData("missingIssued")]
    [InlineData("duplicateId")]
    [InlineData("signature")]
    [InlineData("algorithm")]
    public async Task GivenUntrustedLegacyHs256ApplicationToken_WhenValidatingDuringTheOverlap_ThenEveryClaimCheckStillApplies(string kind)
    {
        var o = ApplicationAuthFixture.OverlapOptions();
        var p = ApplicationAuthFixture.Payload(o);
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        switch (kind)
        {
            case "issuer":
                p["iss"] = "other";
                break;
            case "personAudience":
                p["aud"] = o.AuthAudience!;
                break;
            case "scope":
                p["scopeId"] = Guid.NewGuid().ToString();
                break;
            case "missingKind":
                p.Remove("tokenKind");
                break;
            case "roleId":
                p[kind] = "3";
                break;
            case "expired":
                p["exp"] = now - 1;
                break;
            case "missingIssued":
                p.Remove("iat");
                break;
        }
        var raw = JsonSerializer.Serialize(p);
        if (kind == "duplicateId")
        {
            raw = raw[..^1] + ",\"id\":" + JsonSerializer.Serialize(Guid.NewGuid().ToString()) + "}";
        }

        var token = kind switch
        {
            "signature" => HeimdallKeys.Hs256(raw, new string('z', 40)),
            "algorithm" => ApplicationAuthFixture.Hs384(raw, o.AuthValidationSecret!),
            _ => HeimdallKeys.Hs256(raw, o.AuthValidationSecret!)
        };
        Assert.Null(await HeimdallKeys.ApplicationTokens(o).ValidateAsync(token));
    }
    [UnitTheory]
    [InlineData("missing")]
    [InlineData("same")]
    public async Task GivenMissingOrPersonAudienceConfiguration_WhenValidatingApplication_ThenFailClosed(string kind)
    {
        var o = ApplicationAuthFixture.Options();
        var token = ApplicationAuthFixture.Token(o, ApplicationAuthFixture.Payload(o));
        o.AuthApplicationAudience = kind == "missing" ? null : o.AuthAudience;
        Assert.Null(await HeimdallKeys.ApplicationTokens(o).ValidateAsync(token));
    }
    [UnitTheory]
    [InlineData("application")]
    [InlineData("person")]
    [InlineData("")]
    [InlineData(null)]
    public async Task GivenAnyTokenKindOnPersonOrServiceAudience_WhenValidating_ThenNeverAuthorizePersonOrService(string? tokenKind)
    {
        var o = ApplicationAuthFixture.Options();
        var p = ApplicationAuthFixture.Payload(o);
        p["aud"] = o.AuthAudience!;
        p["tokenKind"] = tokenKind!;
        p["roleId"] = "2";
        p["ownedScopeIds"] = o.HeimdallScopeId.ToString();
        var token = ApplicationAuthFixture.Token(o, p);
        var validator = HeimdallKeys.Tokens(o);
        Assert.Null(await validator.ValidateAsync(token));
        Assert.Null(await validator.ValidateServiceAsync(token));
    }
    [UnitFact]
    public async Task GivenPreviousKeyDuringRotation_WhenValidatingPerson_ThenRetainExistingPersonAuthority()
    {
        var o = ApplicationAuthFixture.OverlapOptions();
        var p = ApplicationAuthFixture.Payload(o);
        p["aud"] = o.AuthAudience!;
        p.Remove("tokenKind");
        p.Remove("credentialId");
        Assert.NotNull(await HeimdallKeys.Tokens(o).ValidateAsync(ApplicationAuthFixture.Hs256(p, o.AuthValidationSecretPrevious!)));
    }
}
internal static class ApplicationAuthFixture
{
    // Heimdall as it is since 3.0.0: ES256 tokens verified through its key set, and no shared secret.
    internal static CerberusOptions Options()
    { var o = CerberusOptionsValidatorTests.ValidOptions(); o.AuthApplicationAudience = "fixture-applications"; return o; }
    // The overlap: the shared secrets are still configured, so legacy HS256 tokens are still accepted.
    internal static CerberusOptions OverlapOptions()
    { var o = Options(); o.AuthValidationSecret = CerberusOptionsValidatorTests.OverlapSecret; o.AuthValidationSecretPrevious = "previous-fixture-signing-key-at-least-32-bytes"; return o; }
    internal static Dictionary<string, object> Payload(CerberusOptions o)
    { var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds(); return new Dictionary<string, object> { ["iss"] = o.AuthIssuer!, ["aud"] = o.AuthApplicationAudience!, ["id"] = Guid.NewGuid().ToString(), ["scopeId"] = o.HeimdallScopeId.ToString(), ["credentialId"] = Guid.NewGuid().ToString(), ["tokenKind"] = "application", ["name"] = "Fixture Application", ["iat"] = now - 1, ["nbf"] = now - 1, ["exp"] = now + 60 }; }
    internal static string Token(CerberusOptions o, Dictionary<string, object> payload) => HeimdallKeys.Current.Sign(JsonSerializer.Serialize(payload));
    internal static string Hs256(Dictionary<string, object> payload, string secret) => HeimdallKeys.Hs256(JsonSerializer.Serialize(payload), secret);
    internal static string Hs384(string payload, string secret)
    {
        var input = Microsoft.IdentityModel.Tokens.Base64UrlEncoder.Encode("{\"alg\":\"HS384\",\"typ\":\"JWT\"}") + "." + Microsoft.IdentityModel.Tokens.Base64UrlEncoder.Encode(payload);
        return input + "." + Microsoft.IdentityModel.Tokens.Base64UrlEncoder.Encode(System.Security.Cryptography.HMACSHA384.HashData(System.Text.Encoding.ASCII.GetBytes(secret), System.Text.Encoding.ASCII.GetBytes(input)));
    }
}
