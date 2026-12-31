using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using ArturRios.Cerberus.Shared.Configuration;
using ArturRios.Jwt;
using Microsoft.IdentityModel.Tokens;

namespace ArturRios.Cerberus.Shared.Identity;

/// <summary>A token whose signature, issuer, audience and lifetime checked out, and the one algorithm it was verified under.</summary>
internal sealed record HeimdallVerifiedToken(ClaimsPrincipal Principal, SecurityToken Token, string Algorithm);

/// <summary>
///     Verifies the signature, issuer, audience and lifetime of a Heimdall token. The claims are the caller's to check.
/// </summary>
/// <remarks>
///     <para>
///         <b>ES256, through Heimdall's key set.</b> The token's <c>kid</c> names one published key
///         (<see cref="HeimdallJwks" />); the token is verified with that EC key under ES256 and nothing else. A
///         token with no <c>kid</c>, or naming a key Heimdall does not publish, is not verified this way.
///     </para>
///     <para>
///         <b>HS256, for the overlap only.</b> While <c>CERBERUS_AUTH_VALIDATION_SECRET</c> is configured, a token
///         the first pass did not verify gets a second pass of its own: the shared secrets only, under HS256 only.
///         With no secret configured there is no such pass.
///     </para>
///     <para>
///         The two passes never share keys or algorithms, and the token's <c>alg</c> header chooses neither: an
///         HS256 token keyed with a published public key fails both.
///     </para>
/// </remarks>
internal static class HeimdallSigningKeys
{
    private static readonly JwtHandler s_reader = new();

    internal static async Task<HeimdallVerifiedToken?> VerifyAsync(string token, string? audience, CerberusOptions options, HeimdallJwks jwks)
    {
        if (await PublishedKeyAsync(token, jwks) is { } published
            && Verify(token, audience, options, [published], SecurityAlgorithms.EcdsaSha256) is { } verified)
        {
            return verified;
        }

        var secrets = OverlapSecrets(options);
        return secrets.Count == 0 ? null : Verify(token, audience, options, secrets, SecurityAlgorithms.HmacSha256);
    }

    /// <summary>
    ///     The published key the token names, fetching the key set when the name is unknown (at most once a minute).
    ///     The name is read unverified and only selects a key: the signature still decides.
    /// </summary>
    private static async Task<SecurityKey?> PublishedKeyAsync(string token, HeimdallJwks jwks)
    {
        if (s_reader.GetKeyIdFromToken(token) is not { } keyId)
        {
            return null;
        }

        await jwks.EnsureKnownAsync(keyId, CancellationToken.None);
        return jwks.Keys.FirstOrDefault(key => key.Id == keyId && key.IsAsymmetric)?.ToSecurityKey();
    }

    /// <summary>The shared secrets of the overlap: none unless the current one is configured.</summary>
    private static List<SecurityKey> OverlapSecrets(CerberusOptions options)
    {
        var secrets = new List<SecurityKey>();
        if (string.IsNullOrWhiteSpace(options.AuthValidationSecret))
        {
            return secrets;
        }

        secrets.Add(new SymmetricSecurityKey(Encoding.ASCII.GetBytes(options.AuthValidationSecret)));
        if (!string.IsNullOrWhiteSpace(options.AuthValidationSecretPrevious))
        {
            secrets.Add(new SymmetricSecurityKey(Encoding.ASCII.GetBytes(options.AuthValidationSecretPrevious)));
        }

        return secrets;
    }

    /// <summary>One pass: keys of one kind, under the one algorithm that kind signs with.</summary>
    private static HeimdallVerifiedToken? Verify(string token, string? audience, CerberusOptions options, IReadOnlyList<SecurityKey> keys, string algorithm)
    {
        try
        {
            var handler = new JwtSecurityTokenHandler { MapInboundClaims = false };
            var principal = handler.ValidateToken(token, new TokenValidationParameters
            {
                ValidIssuer = options.AuthIssuer,
                ValidAudience = audience,
                IssuerSigningKeys = keys,
                ValidateIssuer = true,
                ValidateAudience = true,
                ValidateLifetime = true,
                ValidateIssuerSigningKey = true,
                RequireSignedTokens = true,
                RequireExpirationTime = true,
                ValidAlgorithms = [algorithm],
                ClockSkew = TimeSpan.Zero
            }, out var validated);
            return new HeimdallVerifiedToken(principal, validated, algorithm);
        }
        catch (Exception exception) when (exception is SecurityTokenException or ArgumentException)
        {
            return null;
        }
    }
}
