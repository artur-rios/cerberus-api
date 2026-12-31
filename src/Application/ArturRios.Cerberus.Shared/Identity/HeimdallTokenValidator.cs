using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using ArturRios.Cerberus.Shared.Configuration;

namespace ArturRios.Cerberus.Shared.Identity;

public sealed partial class HeimdallTokenValidator(CerberusOptions options, HeimdallJwks jwks)
{
    public async Task<ClaimsPrincipal?> ValidateAsync(string token)
    {
        var principal = await ValidateSignedAsync(token);
        if (principal is null || !Guid.TryParse(principal.FindFirst("scopeId")?.Value, out var scope) || scope != options.HeimdallScopeId)
        {
            return null;
        }

        return principal;
    }

    public async Task<ClaimsPrincipal?> ValidateServiceAsync(string token)
    {
        var principal = await ValidateSignedAsync(token);
        var owned = principal?.FindFirst("ownedScopeIds")?.Value.Split(',', StringSplitOptions.RemoveEmptyEntries);
        if (principal?.FindFirst("roleId")?.Value != "2" || owned is not { Length: 1 }
            || !Guid.TryParse(owned[0], out var scope) || scope != options.HeimdallScopeId)
        {
            return null;
        }

        return principal;
    }

    private async Task<ClaimsPrincipal?> ValidateSignedAsync(string token)
    {
        if (string.IsNullOrWhiteSpace(token)
            || await HeimdallSigningKeys.VerifyAsync(token, options.AuthAudience, options, jwks) is not { } verified)
        {
            return null;
        }

        var principal = verified.Principal;
        if (verified.Token is not JwtSecurityToken signed || signed.Payload.ContainsKey("tokenKind")
            || !Guid.TryParse(principal.FindFirst("id")?.Value, out var id) || id == Guid.Empty
            || principal.FindFirst("mfaPending") is not null)
        {
            return null;
        }

        return principal;
    }
}
