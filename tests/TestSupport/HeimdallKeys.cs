using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ArturRios.Cerberus.Shared.Configuration;
using ArturRios.Cerberus.Shared.Identity;
using ArturRios.Jwt;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.IdentityModel.Tokens;

namespace ArturRios.Cerberus.TestSupport;

// One P-256 key pair, as Heimdall holds its signing key: its tokens are ES256 and carry the key's RFC 7638
// thumbprint as their `kid`. Generated only in tests; no network is involved anywhere in this file.
internal sealed class HeimdallKey
{
    private readonly JwtKey _key = Generate();

    internal string Id => _key.Id;
    internal JwtKey Public => _key.ToPublicKey();

    // For tokens written with JwtSecurityTokenHandler: it stamps the key's id on the `kid` header.
    internal SigningCredentials Credentials => new(_key.ToSecurityKey(), SecurityAlgorithms.EcdsaSha256);

    // A token made the way Heimdall makes its own (ArturRios.Jwt, ES256, `kid`, `nbf`/`iat`/`exp`).
    internal string Token(double seconds, string issuer, string audience, Dictionary<string, string> claims) =>
        new JwtHandler().CreateToken(new JwtConfiguration(seconds, issuer, audience, string.Empty, claims)
        {
            Algorithm = JwtAlgorithms.ES256,
            Keys = [_key],
            SigningKeyId = _key.Id
        });

    // The usual header of one of this key's tokens, or the same header naming another `kid`.
    internal string Header(string? keyId = null) => JsonSerializer.Serialize(new { alg = "ES256", typ = "JWT", kid = keyId ?? Id });

    // A compact token over the payload exactly as written (duplicate members included), signed ES256 with this key.
    // The header is this key's unless one is given: a header without `kid`, or one naming another key or algorithm.
    internal string Sign(string payload, string? header = null)
    {
        var input = Base64UrlEncoder.Encode(header ?? Header()) + "." + Base64UrlEncoder.Encode(payload);
        var signature = ((ECDsaSecurityKey)_key.ToSecurityKey()).ECDsa.SignData(Encoding.ASCII.GetBytes(input), HashAlgorithmName.SHA256);
        return input + "." + Base64UrlEncoder.Encode(signature);
    }

    // The classic algorithm confusion: an HS256 token keyed with what this key publishes, under its `kid`.
    internal string ForgeHs256(string payload)
    {
        var header = JsonSerializer.Serialize(new { alg = "HS256", typ = "JWT", kid = Id });
        return HeimdallKeys.Hs256(payload, JwksDocument.From([Public]), header);
    }

    private static JwtKey Generate()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return JwtKey.FromEcPrivateKeyPem(key.ExportPkcs8PrivateKeyPem());
    }
}

// Heimdall's key set endpoint as a stub handler: answers each fetch from memory and counts the fetches.
internal sealed class JwksEndpoint : IHttpClientFactory
{
    private int _fetches;

    internal JwksEndpoint(params HeimdallKey[] keys) => Publish(keys);

    internal int Fetches => Volatile.Read(ref _fetches);
    internal Uri? LastRequest { get; private set; }
    internal Func<CancellationToken, Task<HttpResponseMessage>> Respond { get; set; } = null!;

    internal void Publish(params HeimdallKey[] keys) => Answer(HttpStatusCode.OK, JwksDocument.From(keys.Select(key => key.Public)));

    internal void Answer(HttpStatusCode status, string body) => Respond = _ =>
        Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });

    public HttpClient CreateClient(string name) => new(new Handler(this));

    private sealed class Handler(JwksEndpoint endpoint) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref endpoint._fetches);
            endpoint.LastRequest = request.RequestUri;
            return await endpoint.Respond(cancellationToken);
        }
    }
}

// The suite's Heimdall: one current signing key, published by a stub key set, and the validators that read it.
internal static class HeimdallKeys
{
    internal const string JwksUrl = "http://heimdall-api.test:8080/.well-known/jwks.json";
    internal static HeimdallKey Current { get; } = new();

    internal static SigningCredentials Credentials => Current.Credentials;

    internal static string Token(double seconds, string issuer, string audience, Dictionary<string, string> claims) =>
        Current.Token(seconds, issuer, audience, claims);

    internal static HeimdallJwks Jwks(CerberusOptions options, JwksEndpoint? endpoint = null, TimeProvider? clock = null, TimeSpan? fetchTimeout = null) =>
        new(endpoint ?? new JwksEndpoint(Current), options, clock ?? TimeProvider.System, NullLogger<HeimdallJwks>.Instance, fetchTimeout);

    internal static HeimdallTokenValidator Tokens(CerberusOptions options, JwksEndpoint? endpoint = null, TimeProvider? clock = null) =>
        new(options, Jwks(options, endpoint, clock));

    internal static HeimdallApplicationTokenValidator ApplicationTokens(CerberusOptions options, JwksEndpoint? endpoint = null, TimeProvider? clock = null) =>
        new(options, Jwks(options, endpoint, clock));

    // A compact HS256 token over the payload exactly as written: what Heimdall issued before 3.0.0, with no `kid`.
    internal static string Hs256(string payload, string secret, string? header = null)
    {
        var input = Base64UrlEncoder.Encode(header ?? "{\"alg\":\"HS256\",\"typ\":\"JWT\"}") + "." + Base64UrlEncoder.Encode(payload);
        return input + "." + Base64UrlEncoder.Encode(HMACSHA256.HashData(Encoding.ASCII.GetBytes(secret), Encoding.ASCII.GetBytes(input)));
    }
}

// A clock the test moves, so the once-a-minute rule needs no waiting.
internal sealed class SettableClock : TimeProvider
{
    private DateTimeOffset _now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => _now;
    internal void Advance(TimeSpan by) => _now += by;
}
