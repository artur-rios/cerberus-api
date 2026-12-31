using System.Net;
using System.Net.Http.Headers;
using ArturRios.Cerberus.TestSupport;
using Microsoft.AspNetCore.Mvc.Testing;

namespace ArturRios.Cerberus.WebApi.Tests;

// The whole pipeline with no shared secret configured, as against a Heimdall that holds none: a host of its own
// fetches the key set from the fixture's identity provider over HTTP, the way it does in production. A token that
// verifies reaches the identity provider for its live check (one identity call); a token that does not, never does.
[Collection("Registration host")]
public class HeimdallKeySetHttpTests(RegistrationApiFixture fixture)
{
    [FunctionalFact]
    public async Task GivenFreshHostWithoutSharedSecret_WhenTokensArrive_ThenVerifyEs256ThroughOneKeySetFetchAndRefuseTheRest()
    {
        Assert.Null(Environment.GetEnvironmentVariable("CERBERUS_AUTH_VALIDATION_SECRET"));
        Assert.Equal(fixture.KeySetUrl, Environment.GetEnvironmentVariable("CERBERUS_HEIMDALL_JWKS_URL"));
        using var host = new WebApplicationFactory<Program>();
        using var client = host.CreateClient();
        var fetched = fixture.KeySetCalls;
        var identityCalls = fixture.IdentityCalls;

        // No fetch at start-up, and none for a token that names no key: a legacy HS256 token is simply refused.
        var payload = "{\"iss\":\"fixture-issuer\",\"aud\":\"fixture-audience\",\"id\":\"" + Guid.NewGuid() + "\",\"roleId\":\"3\",\"scopeId\":\""
            + RegistrationApiFixture.Scope + "\",\"exp\":" + DateTimeOffset.UtcNow.AddMinutes(5).ToUnixTimeSeconds() + "}";
        Assert.Equal(HttpStatusCode.Unauthorized, await Read(client, HeimdallKeys.Hs256(payload, "fixture-only-signing-key-32-characters")));
        Assert.Equal(fetched, fixture.KeySetCalls);
        Assert.Equal(identityCalls, fixture.IdentityCalls);

        // ES256 under the published key: verified through one fetch, then checked live with the identity provider,
        // which does not know this identity.
        Assert.Equal(HttpStatusCode.Unauthorized, await Read(client, RegistrationApiFixture.Token(Guid.NewGuid())));
        Assert.Equal(fetched + 1, fixture.KeySetCalls);
        Assert.Equal(identityCalls + 1, fixture.IdentityCalls);
        Assert.Equal(HttpStatusCode.Unauthorized, await Read(client, RegistrationApiFixture.Token(Guid.NewGuid())));
        Assert.Equal(fetched + 1, fixture.KeySetCalls);
        Assert.Equal(identityCalls + 2, fixture.IdentityCalls);

        // A key Heimdall does not publish, the published key's id on another key's signature, and HS256 keyed with
        // the published key: refused before any identity call, and within the minute without another fetch.
        var stranger = new HeimdallKey();
        foreach (var forged in new[] { stranger.Sign(payload), stranger.Sign(payload, HeimdallKeys.Current.Header()), HeimdallKeys.Current.ForgeHs256(payload) })
        {
            Assert.Equal(HttpStatusCode.Unauthorized, await Read(client, forged));
        }

        Assert.Equal(fetched + 1, fixture.KeySetCalls);
        Assert.Equal(identityCalls + 2, fixture.IdentityCalls);
    }

    private static async Task<HttpStatusCode> Read(HttpClient client, string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/accounts/me");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await client.SendAsync(request);
        return response.StatusCode;
    }
}
