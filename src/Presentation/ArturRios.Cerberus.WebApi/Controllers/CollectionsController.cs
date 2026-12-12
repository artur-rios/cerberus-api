using System.Globalization;
using ArturRios.Cerberus.Command.Collections;
using ArturRios.Cerberus.Query.Collections;
using ArturRios.Cerberus.WebApi.Middleware;
using ArturRios.Mediator.Command;
using ArturRios.Mediator.Query;
using ArturRios.Output;
using ArturRios.Util.WebApi.AspNetCore;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;

namespace ArturRios.Cerberus.WebApi.Controllers;

[ApiController]
[Route("api/collections")]
public sealed class CollectionsController(CommandMediator commands, QueryMediator queries) : ControllerBase
{
    [HttpDelete("{id}/grants/{grantId}")]
    [VaultProofBody]
    [ProducesResponseType(typeof(DataOutput<RevokeCollectionAccessOutput>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProcessOutput), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProcessOutput), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProcessOutput), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProcessOutput), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProcessOutput), StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status413PayloadTooLarge)]
    [ProducesResponseType(typeof(ProcessOutput), StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult<DataOutput<RevokeCollectionAccessOutput?>>> RevokeAccess([FromRoute] string id,
        [FromRoute] string grantId, [FromBody] RevokeCollectionAccessCommand command,
        [FromHeader(Name = "X-Cerberus-Vault-Access")] string? vaultAccess, CancellationToken cancellationToken)
    {
        if (Request.Query.Count != 0 || Request.Headers["X-Cerberus-Vault-Access"].Count > 1
            || !Guid.TryParseExact(id, "D", out var collectionId) || collectionId == Guid.Empty || id != collectionId.ToString("D")
            || !Guid.TryParseExact(grantId, "D", out var parsedGrantId) || parsedGrantId == Guid.Empty || grantId != parsedGrantId.ToString("D"))
        {
            return BadRequest(ProcessOutput.New.WithError("validation_failed"));
        }

        if (!Guid.TryParse(User.FindFirst("id")?.Value, out var actor))
        {
            return Unauthorized(ProcessOutput.New.WithError("authentication_required"));
        }

        vaultAccess = Request.Headers.TryGetValue("X-Cerberus-Vault-Access", out var raw) ? raw.ToString() : null;
        command.SetContext(actor, vaultAccess, collectionId, parsedGrantId);
        var result = await commands.ExecuteCommandAsync<RevokeCollectionAccessCommand, RevokeCollectionAccessOutput>(command, cancellationToken);
        return result.ToActionResult(statusMap: CollectionGrantRevocationMessages.StatusCodes);
    }

    [HttpPut("{id}/grants/{grantId}")]
    [VaultProofBody]
    [ProducesResponseType(typeof(DataOutput<ChangeCollectionAccessOutput>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProcessOutput), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProcessOutput), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProcessOutput), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProcessOutput), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProcessOutput), StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status413PayloadTooLarge)]
    [ProducesResponseType(typeof(ProcessOutput), StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult<DataOutput<ChangeCollectionAccessOutput?>>> ChangeAccess([FromRoute] string id,
        [FromRoute] string grantId, [FromBody] ChangeCollectionAccessCommand command,
        [FromHeader(Name = "X-Cerberus-Vault-Access")] string? vaultAccess, CancellationToken cancellationToken)
    {
        if (Request.Query.Count != 0 || Request.Headers["X-Cerberus-Vault-Access"].Count > 1
            || !Guid.TryParseExact(id, "D", out var collectionId) || collectionId == Guid.Empty || id != collectionId.ToString("D")
            || !Guid.TryParseExact(grantId, "D", out var parsedGrantId) || parsedGrantId == Guid.Empty || grantId != parsedGrantId.ToString("D"))
        {
            return BadRequest(ProcessOutput.New.WithError("validation_failed"));
        }

        if (!Guid.TryParse(User.FindFirst("id")?.Value, out var actor))
        {
            return Unauthorized(ProcessOutput.New.WithError("authentication_required"));
        }

        vaultAccess = Request.Headers.TryGetValue("X-Cerberus-Vault-Access", out var raw) ? raw.ToString() : null;
        command.SetContext(actor, vaultAccess, collectionId, parsedGrantId);
        var result = await commands.ExecuteCommandAsync<ChangeCollectionAccessCommand, ChangeCollectionAccessOutput>(command, cancellationToken);
        return result.ToActionResult(statusMap: CollectionGrantChangeMessages.StatusCodes);
    }

    [HttpPost("{id}/grants")]
    [VaultProofBody]
    [ProducesResponseType(typeof(DataOutput<GrantCollectionAccessOutput>), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProcessOutput), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProcessOutput), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProcessOutput), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProcessOutput), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProcessOutput), StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status413PayloadTooLarge)]
    [ProducesResponseType(typeof(ProcessOutput), StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult<DataOutput<GrantCollectionAccessOutput?>>> GrantAccess([FromRoute] string id,
        [FromBody] GrantCollectionAccessCommand command,
        [FromHeader(Name = "X-Cerberus-Vault-Access")] string? vaultAccess, CancellationToken cancellationToken)
    {
        if (Request.Query.Count != 0 || Request.Headers["X-Cerberus-Vault-Access"].Count > 1
            || !Guid.TryParseExact(id, "D", out var collectionId) || collectionId == Guid.Empty || id != collectionId.ToString("D"))
        {
            return BadRequest(ProcessOutput.New.WithError("validation_failed"));
        }

        if (!Guid.TryParse(User.FindFirst("id")?.Value, out var actor))
        {
            return Unauthorized(ProcessOutput.New.WithError("authentication_required"));
        }

        vaultAccess = Request.Headers.TryGetValue("X-Cerberus-Vault-Access", out var raw) ? raw.ToString() : null;
        command.SetContext(actor, vaultAccess, collectionId);
        var result = await commands.ExecuteCommandAsync<GrantCollectionAccessCommand, GrantCollectionAccessOutput>(command, cancellationToken);
        return result.ToActionResult(statusMap: CollectionGrantMessages.StatusCodes);
    }

    [HttpPut("{id}/members")]
    [VaultProofBody]
    [ProducesResponseType(typeof(DataOutput<SetCollectionMembershipOutput>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProcessOutput), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProcessOutput), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProcessOutput), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProcessOutput), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProcessOutput), StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status413PayloadTooLarge)]
    [ProducesResponseType(typeof(ProcessOutput), StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult<DataOutput<SetCollectionMembershipOutput?>>> SetMembership([FromRoute] string id,
        [FromBody] SetCollectionMembershipCommand command,
        [FromHeader(Name = "X-Cerberus-Vault-Access")] string? vaultAccess, CancellationToken cancellationToken)
    {
        if (Request.Query.Count != 0 || Request.Headers["X-Cerberus-Vault-Access"].Count > 1
            || !Guid.TryParseExact(id, "D", out var collectionId) || collectionId == Guid.Empty || id != collectionId.ToString("D"))
        {
            return BadRequest(ProcessOutput.New.WithError("validation_failed"));
        }

        if (!Guid.TryParse(User.FindFirst("id")?.Value, out var actor))
        {
            return Unauthorized(ProcessOutput.New.WithError("authentication_required"));
        }

        vaultAccess = Request.Headers.TryGetValue("X-Cerberus-Vault-Access", out var raw) ? raw.ToString() : null;
        command.SetContext(actor, vaultAccess, collectionId);
        var result = await commands.ExecuteCommandAsync<SetCollectionMembershipCommand, SetCollectionMembershipOutput>(command, cancellationToken);
        return result.ToActionResult(statusMap: SetCollectionMembershipMessages.StatusCodes);
    }

    [HttpDelete("{id}")]
    [VaultProofBody]
    [ProducesResponseType(typeof(DataOutput<DeleteCollectionOutput>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProcessOutput), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProcessOutput), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProcessOutput), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProcessOutput), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProcessOutput), StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status413PayloadTooLarge)]
    [ProducesResponseType(typeof(ProcessOutput), StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult<DataOutput<DeleteCollectionOutput?>>> Delete([FromRoute] string id,
        [FromBody] DeleteCollectionCommand command,
        [FromHeader(Name = "X-Cerberus-Vault-Access")] string? vaultAccess, CancellationToken cancellationToken)
    {
        if (Request.Query.Count != 0 || Request.Headers["X-Cerberus-Vault-Access"].Count > 1
            || !Guid.TryParseExact(id, "D", out var collectionId) || collectionId == Guid.Empty || id != collectionId.ToString("D"))
        {
            return BadRequest(ProcessOutput.New.WithError("validation_failed"));
        }

        if (!Guid.TryParse(User.FindFirst("id")?.Value, out var actor))
        {
            return Unauthorized(ProcessOutput.New.WithError("authentication_required"));
        }

        vaultAccess = Request.Headers.TryGetValue("X-Cerberus-Vault-Access", out var raw) ? raw.ToString() : null;
        command.SetContext(actor, vaultAccess, collectionId);
        var result = await commands.ExecuteCommandAsync<DeleteCollectionCommand, DeleteCollectionOutput>(command, cancellationToken);
        return result.ToActionResult(statusMap: DeleteCollectionMessages.StatusCodes);
    }

    [HttpPut("{id}")]
    [VaultProofBody]
    [ProducesResponseType(typeof(DataOutput<UpdateCollectionOutput>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProcessOutput), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProcessOutput), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProcessOutput), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProcessOutput), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProcessOutput), StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status413PayloadTooLarge)]
    [ProducesResponseType(typeof(ProcessOutput), StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult<DataOutput<UpdateCollectionOutput?>>> Update([FromRoute] string id,
        [FromBody] UpdateCollectionCommand command,
        [FromHeader(Name = "X-Cerberus-Vault-Access")] string? vaultAccess, CancellationToken cancellationToken)
    {
        if (Request.Query.Count != 0 || Request.Headers["X-Cerberus-Vault-Access"].Count > 1
            || !Guid.TryParseExact(id, "D", out var collectionId) || collectionId == Guid.Empty || id != collectionId.ToString("D"))
        {
            return BadRequest(ProcessOutput.New.WithError("validation_failed"));
        }

        if (!Guid.TryParse(User.FindFirst("id")?.Value, out var actor))
        {
            return Unauthorized(ProcessOutput.New.WithError("authentication_required"));
        }

        vaultAccess = Request.Headers.TryGetValue("X-Cerberus-Vault-Access", out var raw) ? raw.ToString() : null;
        command.SetContext(actor, vaultAccess, collectionId);
        var result = await commands.ExecuteCommandAsync<UpdateCollectionCommand, UpdateCollectionOutput>(command, cancellationToken);
        return result.ToActionResult(statusMap: CollectionUpdateMessages.StatusCodes);
    }

    [HttpGet("{id}")]
    [ProducesResponseType(typeof(DataOutput<CollectionDetailsOutput>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProcessOutput), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProcessOutput), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProcessOutput), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProcessOutput), StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status413PayloadTooLarge)]
    [ProducesResponseType(typeof(ProcessOutput), StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult<DataOutput<CollectionDetailsOutput?>>> Get([FromRoute] string id,
        [FromHeader(Name = "X-Cerberus-Vault-Access")] string? vaultAccess, CancellationToken cancellationToken)
    {
        if (Request.Query.Count != 0 || HttpContext.Features.Get<IHttpRequestBodyDetectionFeature>()?.CanHaveBody == true
            || Request.ContentLength > 0 || Request.Headers.TransferEncoding.Count != 0
            || Request.Headers["X-Cerberus-Vault-Access"].Count > 1
            || !Guid.TryParseExact(id, "D", out var collectionId) || collectionId == Guid.Empty || id != collectionId.ToString("D"))
        {
            return BadRequest(ProcessOutput.New.WithError("validation_failed"));
        }

        vaultAccess = Request.Headers.TryGetValue("X-Cerberus-Vault-Access", out var rawAccess) ? rawAccess.ToString() : null;
        if (!Guid.TryParse(User.FindFirst("id")?.Value, out var actor))
        {
            return Unauthorized(ProcessOutput.New.WithError("authentication_required"));
        }

        var result = await queries.ExecuteQueryAsync<GetCollectionQuery, CollectionDetailsOutput>(new GetCollectionQuery(actor, vaultAccess, collectionId), cancellationToken);
        return result.ToActionResult(statusMap: CollectionReadMessages.StatusCodes);
    }

    [HttpGet]
    [ProducesResponseType(typeof(DataOutput<CollectionListOutput>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProcessOutput), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProcessOutput), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProcessOutput), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProcessOutput), StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status413PayloadTooLarge)]
    [ProducesResponseType(typeof(ProcessOutput), StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult<DataOutput<CollectionListOutput?>>> List(
        [FromQuery] string? pageSize, [FromQuery] string? cursor,
        [FromHeader(Name = "X-Cerberus-Vault-Access")] string? vaultAccess, CancellationToken cancellationToken)
    {
        if (Request.Query.Keys.Any(k => k is not "pageSize" and not "cursor")
            || Request.Query.Any(p => p.Value.Count != 1)
            || HttpContext.Features.Get<IHttpRequestBodyDetectionFeature>()?.CanHaveBody == true
            || Request.ContentLength > 0 || Request.Headers.TransferEncoding.Count != 0
            || Request.Headers["X-Cerberus-Vault-Access"].Count > 1)
        {
            return BadRequest(ProcessOutput.New.WithError("validation_failed"));
        }

        int? size = null;
        if (Request.Query.TryGetValue("pageSize", out var rawSize))
        {
            var text = rawSize.ToString();
            if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed)
                || parsed <= 0 || text != parsed.ToString(CultureInfo.InvariantCulture))
            {
                return BadRequest(ProcessOutput.New.WithError("validation_failed"));
            }

            size = parsed;
        }
        cursor = Request.Query.TryGetValue("cursor", out var rawCursor) ? rawCursor.ToString() : null;
        vaultAccess = Request.Headers.TryGetValue("X-Cerberus-Vault-Access", out var rawAccess) ? rawAccess.ToString() : null;
        if (!Guid.TryParse(User.FindFirst("id")?.Value, out var actor))
        {
            return Unauthorized(ProcessOutput.New.WithError("authentication_required"));
        }

        var result = await queries.ExecuteQueryAsync<ListCollectionsQuery, CollectionListOutput>(new ListCollectionsQuery(actor, vaultAccess, size, cursor), cancellationToken);
        return result.ToActionResult(statusMap: CollectionListMessages.StatusCodes);
    }

    [HttpPost]
    [VaultProofBody]
    [ProducesResponseType(typeof(DataOutput<CreateCollectionOutput>), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProcessOutput), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProcessOutput), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProcessOutput), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProcessOutput), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProcessOutput), StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status413PayloadTooLarge)]
    [ProducesResponseType(typeof(ProcessOutput), StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult<DataOutput<CreateCollectionOutput?>>> Create([FromBody] CreateCollectionCommand command,
        [FromHeader(Name = "X-Cerberus-Vault-Access")] string? vaultAccess, CancellationToken cancellationToken)
    {
        if (Request.Query.Count != 0 || Request.Headers["X-Cerberus-Vault-Access"].Count > 1)
        {
            return BadRequest(ProcessOutput.New.WithError("validation_failed"));
        }

        if (!Guid.TryParse(User.FindFirst("id")?.Value, out var actor))
        {
            return Unauthorized(ProcessOutput.New.WithError("authentication_required"));
        }

        vaultAccess = Request.Headers.TryGetValue("X-Cerberus-Vault-Access", out var raw) ? raw.ToString() : null;
        command.SetContext(actor, vaultAccess);
        var result = await commands.ExecuteCommandAsync<CreateCollectionCommand, CreateCollectionOutput>(command, cancellationToken);
        return result.ToActionResult(statusMap: CreateCollectionMessages.StatusCodes);
    }
}
