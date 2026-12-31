using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Text.Json;
using ArturRios.Cerberus.Shared.Configuration;
using ArturRios.Cerberus.Shared.Identity;
using ArturRios.Cerberus.TestSupport;
using Microsoft.IdentityModel.Tokens;

namespace ArturRios.Cerberus.Shared.Tests;

public class HeimdallTokenValidatorTests
{
    private const string OverlapSecret = "overlap-only-ASCII-secret-at-least-32-bytes";
    private const string OverlapSecretPrevious = "previous-overlap-ASCII-secret-32-bytes-long";

    [UnitFact]
    public async Task GivenScopedValidToken_WhenValidating_ThenResolveOnlyThePublicIdentity()
    {
        var options = CerberusOptionsValidatorTests.ValidOptions();
        var identity = Guid.Parse("527a1001-8ef5-4c9b-a565-222222222222");
        var token = HeimdallKeys.Token(60, options.AuthIssuer!, options.AuthAudience!,
            new Dictionary<string, string> { ["id"] = identity.ToString(), ["scopeId"] = options.HeimdallScopeId.ToString() });
        var result = await HeimdallKeys.Tokens(options).ValidateAsync(token);
        Assert.NotNull(result);
        Assert.Equal(identity.ToString(), result.FindFirst("id")!.Value);
    }

    [UnitFact]
    public async Task GivenEs256TokenAndNoSharedSecret_WhenValidating_ThenVerifyItThroughTheKeySetHeimdallPublishes()
    {
        var options = CerberusOptionsValidatorTests.ValidOptions();
        Assert.Null(options.AuthValidationSecret);
        var endpoint = new JwksEndpoint(HeimdallKeys.Current);
        var validator = HeimdallKeys.Tokens(options, endpoint);
        var token = PersonToken(options);
        var header = new JwtSecurityTokenHandler().ReadJwtToken(token).Header;
        Assert.Equal("ES256", header.Alg);
        Assert.Equal(HeimdallKeys.Current.Id, header.Kid);

        Assert.NotNull(await validator.ValidateAsync(token));
        Assert.NotNull(await validator.ValidateAsync(PersonToken(options)));

        Assert.Equal(1, endpoint.Fetches);
        Assert.Equal(new Uri(options.HeimdallJwksUrl!), endpoint.LastRequest);
    }

    [UnitTheory]
    [InlineData("issuer")]
    [InlineData("audience")]
    [InlineData("signature")]
    [InlineData("scope")]
    [InlineData("challenge")]
    [InlineData("expired")]
    [InlineData("internal-id")]
    public async Task GivenUntrustedOrPendingToken_WhenValidating_ThenReject(string mutation)
    {
        var options = CerberusOptionsValidatorTests.ValidOptions();
        var claims = new Dictionary<string, string>
        {
            ["id"] = mutation == "internal-id" ? "123" : Guid.NewGuid().ToString(),
            ["scopeId"] = mutation == "scope" ? Guid.NewGuid().ToString() : options.HeimdallScopeId.ToString()
        };
        if (mutation == "challenge")
        {
            claims["mfaPending"] = "true";
        }

        var token = HeimdallKeys.Token(60,
            mutation == "issuer" ? "wrong-issuer" : options.AuthIssuer!,
            mutation == "audience" ? "wrong-audience" : options.AuthAudience!, claims);
        if (mutation == "signature")
        {
            // Another key's signature under the published key's id.
            token = new HeimdallKey().Sign(Payload(options), HeimdallKeys.Current.Header());
        }

        if (mutation == "expired")
        {
            token = new JwtSecurityTokenHandler().CreateEncodedJwt(new SecurityTokenDescriptor
            {
                Issuer = options.AuthIssuer,
                Audience = options.AuthAudience,
                Claims = claims.ToDictionary(pair => pair.Key, pair => (object)pair.Value),
                NotBefore = DateTime.UtcNow.AddMinutes(-2),
                Expires = DateTime.UtcNow.AddMinutes(-1),
                SigningCredentials = HeimdallKeys.Credentials
            });
        }
        Assert.Null(await HeimdallKeys.Tokens(options).ValidateAsync(token));
    }

    [UnitTheory]
    [InlineData("")]
    [InlineData("a.b.c")]
    [InlineData("not-a-token")]
    public async Task GivenMalformedToken_WhenValidating_ThenRejectWithoutThrowing(string token)
    {
        Assert.Null(await HeimdallKeys.Tokens(CerberusOptionsValidatorTests.ValidOptions()).ValidateAsync(token));
    }

    [UnitTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GivenHs256TokenKeyedWithThePublishedKey_WhenValidating_ThenTheAlgHeaderNeverSelectsTheKeyType(bool overlap)
    {
        var options = overlap ? OverlapOptions() : CerberusOptionsValidatorTests.ValidOptions();
        var validator = HeimdallKeys.Tokens(options);
        Assert.NotNull(await validator.ValidateAsync(PersonToken(options)));

        var forged = HeimdallKeys.Current.ForgeHs256(Payload(options));

        Assert.Equal("HS256", new JwtSecurityTokenHandler().ReadJwtToken(forged).Header.Alg);
        Assert.Null(await validator.ValidateAsync(forged));
        Assert.Null(await validator.ValidateServiceAsync(forged));
        Assert.Null(await validator.ValidateOperationalAsync(forged));
    }

    [UnitTheory]
    [InlineData("none")]
    [InlineData("ES384")]
    [InlineData("HS256")]
    [InlineData("RS256")]
    public async Task GivenPublishedKeySignatureUnderAnotherAlgHeader_WhenValidating_ThenOnlyEs256IsAccepted(string algorithm)
    {
        var options = OverlapOptions();
        var header = JsonSerializer.Serialize(new { alg = algorithm, typ = "JWT", kid = HeimdallKeys.Current.Id });
        var token = HeimdallKeys.Current.Sign(Payload(options), header);
        if (algorithm == "none")
        {
            token = token[..(token.LastIndexOf('.') + 1)];
        }

        var validator = HeimdallKeys.Tokens(options);
        Assert.Null(await validator.ValidateAsync(token));
        Assert.NotNull(await validator.ValidateAsync(HeimdallKeys.Current.Sign(Payload(options))));
    }

    [UnitFact]
    public async Task GivenSecretSignedTokenClaimingEs256_WhenValidating_ThenTheSecretNeverVerifiesAnEs256Token()
    {
        var options = OverlapOptions();
        var token = HeimdallKeys.Hs256(Payload(options), OverlapSecret, HeimdallKeys.Current.Header());

        Assert.Null(await HeimdallKeys.Tokens(options).ValidateAsync(token));
    }

    [UnitFact]
    public async Task GivenTokenNamingAnUnknownKey_WhenHeimdallPublishesIt_ThenRefreshTheKeySetAndVerify()
    {
        var options = CerberusOptionsValidatorTests.ValidOptions();
        var clock = new SettableClock();
        var next = new HeimdallKey();
        var endpoint = new JwksEndpoint(HeimdallKeys.Current);
        var validator = HeimdallKeys.Tokens(options, endpoint, clock);
        Assert.NotNull(await validator.ValidateAsync(PersonToken(options)));
        Assert.Equal(1, endpoint.Fetches);

        endpoint.Publish(next, HeimdallKeys.Current);
        var rotated = next.Sign(Payload(options));
        Assert.Null(await validator.ValidateAsync(rotated));
        Assert.Equal(1, endpoint.Fetches);

        clock.Advance(HeimdallJwks.MinimumRefreshInterval);
        Assert.NotNull(await validator.ValidateAsync(rotated));
        Assert.Equal(2, endpoint.Fetches);
        Assert.NotNull(await validator.ValidateAsync(PersonToken(options)));
        Assert.Equal(2, endpoint.Fetches);
    }

    [UnitFact]
    public async Task GivenTokensNamingInventedKeys_WhenValidating_ThenRejectAndFetchAtMostOnceAMinute()
    {
        var options = CerberusOptionsValidatorTests.ValidOptions();
        var clock = new SettableClock();
        var endpoint = new JwksEndpoint(HeimdallKeys.Current);
        var validator = HeimdallKeys.Tokens(options, endpoint, clock);

        for (var attempt = 0; attempt < 20; attempt++)
        {
            var stranger = new HeimdallKey();
            Assert.Null(await validator.ValidateAsync(stranger.Sign(Payload(options))));
            Assert.Null(await validator.ValidateAsync(HeimdallKeys.Current.Sign(Payload(options), HeimdallKeys.Current.Header("invented-" + attempt))));
        }

        Assert.Equal(1, endpoint.Fetches);
        clock.Advance(HeimdallJwks.MinimumRefreshInterval);
        Assert.Null(await validator.ValidateAsync(new HeimdallKey().Sign(Payload(options))));
        Assert.Null(await validator.ValidateAsync(new HeimdallKey().Sign(Payload(options))));
        Assert.Equal(2, endpoint.Fetches);
    }

    [UnitTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GivenEs256TokenWithoutKeyId_WhenValidating_ThenRejectWithoutFetching(bool known)
    {
        var options = CerberusOptionsValidatorTests.ValidOptions();
        var endpoint = new JwksEndpoint(HeimdallKeys.Current);
        var validator = HeimdallKeys.Tokens(options, endpoint);
        if (known)
        {
            Assert.NotNull(await validator.ValidateAsync(PersonToken(options)));
        }

        var fetches = endpoint.Fetches;
        Assert.Null(await validator.ValidateAsync(HeimdallKeys.Current.Sign(Payload(options), "{\"alg\":\"ES256\",\"typ\":\"JWT\"}")));
        Assert.Null(await validator.ValidateAsync(HeimdallKeys.Current.Sign(Payload(options), "{\"alg\":\"ES256\",\"typ\":\"JWT\",\"kid\":\"\"}")));
        Assert.Equal(fetches, endpoint.Fetches);
    }

    [UnitTheory]
    [InlineData("status")]
    [InlineData("unreachable")]
    public async Task GivenNoKeyKnownAndNoSharedSecret_WhenValidating_ThenTrustNoTokenWithoutThrowing(string failure)
    {
        var options = CerberusOptionsValidatorTests.ValidOptions();
        var endpoint = new JwksEndpoint(HeimdallKeys.Current);
        if (failure == "status")
        {
            endpoint.Answer(HttpStatusCode.ServiceUnavailable, string.Empty);
        }
        else
        {
            endpoint.Respond = _ => throw new HttpRequestException("refused");
        }

        var validator = HeimdallKeys.Tokens(options, endpoint);
        Assert.Null(await validator.ValidateAsync(PersonToken(options)));
        Assert.Null(await validator.ValidateOperationalAsync(PersonToken(options)));
        Assert.Null(await validator.ValidateAsync(HeimdallKeys.Hs256(Payload(options), OverlapSecret)));
        Assert.Equal(1, endpoint.Fetches);
    }

    [UnitTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GivenOverlapSecretsConfigured_WhenValidatingLegacyHs256Token_ThenAcceptCurrentAndPreviousSecret(bool previous)
    {
        var options = OverlapOptions();
        var endpoint = new JwksEndpoint(HeimdallKeys.Current);
        var validator = HeimdallKeys.Tokens(options, endpoint);
        var legacy = HeimdallKeys.Hs256(Payload(options), previous ? OverlapSecretPrevious : OverlapSecret);

        Assert.NotNull(await validator.ValidateAsync(legacy));
        Assert.Equal(0, endpoint.Fetches);
        Assert.NotNull(await validator.ValidateAsync(PersonToken(options)));
        Assert.Null(await validator.ValidateAsync(HeimdallKeys.Hs256(Payload(options), "another-ASCII-secret-of-at-least-32-bytes")));
    }

    [UnitTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GivenNoOverlapSecretConfigured_WhenValidatingLegacyHs256Token_ThenReject(bool previousLeftBehind)
    {
        var options = CerberusOptionsValidatorTests.ValidOptions();
        // A previous secret alone is refused at start-up; the validator still treats it as no overlap.
        options.AuthValidationSecretPrevious = previousLeftBehind ? OverlapSecretPrevious : null;
        var validator = HeimdallKeys.Tokens(options);

        Assert.Null(await validator.ValidateAsync(HeimdallKeys.Hs256(Payload(options), OverlapSecret)));
        Assert.Null(await validator.ValidateAsync(HeimdallKeys.Hs256(Payload(options), OverlapSecretPrevious)));
        Assert.Null(await validator.ValidateServiceAsync(HeimdallKeys.Hs256(Payload(options), OverlapSecret)));
        Assert.Null(await validator.ValidateOperationalAsync(HeimdallKeys.Hs256(Payload(options), OverlapSecret)));
        Assert.NotNull(await validator.ValidateAsync(PersonToken(options)));
    }

    [UnitFact]
    public async Task GivenOverlapSecretsConfigured_WhenLegacyTokenFailsAClaimCheck_ThenStillReject()
    {
        var options = OverlapOptions();
        var foreign = Payload(options, scope: Guid.NewGuid());

        Assert.Null(await HeimdallKeys.Tokens(options).ValidateAsync(HeimdallKeys.Hs256(foreign, OverlapSecret)));
    }

    private static CerberusOptions OverlapOptions()
    {
        var options = CerberusOptionsValidatorTests.ValidOptions();
        options.AuthValidationSecret = OverlapSecret;
        options.AuthValidationSecretPrevious = OverlapSecretPrevious;
        return options;
    }

    private static string PersonToken(CerberusOptions options) => HeimdallKeys.Token(60, options.AuthIssuer!, options.AuthAudience!,
        new Dictionary<string, string> { ["id"] = Guid.NewGuid().ToString(), ["roleId"] = "3", ["scopeId"] = options.HeimdallScopeId.ToString() });

    private static string Payload(CerberusOptions options, Guid? scope = null)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        return JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["iss"] = options.AuthIssuer!,
            ["aud"] = options.AuthAudience!,
            ["id"] = Guid.NewGuid().ToString(),
            ["roleId"] = "3",
            ["scopeId"] = (scope ?? options.HeimdallScopeId).ToString(),
            ["iat"] = now - 1,
            ["nbf"] = now - 1,
            ["exp"] = now + 60
        });
    }
}
